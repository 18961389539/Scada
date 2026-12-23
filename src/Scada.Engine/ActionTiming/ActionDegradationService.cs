namespace Scada.Engine.ActionTiming;

/// <summary>
/// 设备动作劣化服务：把一次动作的完成记录与工况基准对齐，输出 EWMA / CUSUM / MAD / 线性回归 /
/// P95/P99 / 变化点 / 多变量相关与健康评分。纯内存只读计算，不触碰 PLC、总线或数据库。
/// </summary>
public sealed class ActionDegradationService
{
    private readonly ActionPredictionOptions _options;

    public ActionDegradationService(ActionPredictionOptions? options = null) =>
        _options = options ?? new ActionPredictionOptions();

    public ActionPredictionOptions Options => _options;

    public ActionDegradationItem Analyze(
        ActionDefinition def,
        IReadOnlyList<ActionTimingRecord> records,
        ActionOperatingContext? context,
        ActionBaselineResolution baselineResolution,
        IReadOnlyList<ActionFactorSeries>? factors = null,
        long? nowTs = null)
    {
        var ctx = (context ?? new ActionOperatingContext(DeviceModel: def.DeviceModel)).Normalized();
        var baseline = baselineResolution.Profile;
        var all = (records ?? [])
            .OrderBy(r => r.EndTs)
            .ThenBy(r => r.StartTs)
            .ToArray();
        var timeoutCount = all.Count(r => r.Outcome == ActionOutcome.Timeout);
        var abortedCount = all.Count(r => r.Outcome == ActionOutcome.Aborted);
        var completed = all
            .Where(r => r.Outcome is ActionOutcome.Normal or ActionOutcome.Warning &&
                        double.IsFinite(r.DurationMs) && r.DurationMs > 0)
            .ToList();
        var recent = completed
            .TakeLast(Math.Max(1, _options.RecentWindowSize))
            .ToArray();
        var durations = recent.Select(r => r.DurationMs).ToArray();
        var timestamps = recent.Select(r => r.EndTs).ToArray();

        if (durations.Length == 0)
        {
            var emptyForecast = new ActionDegradationForecast(0, 0, 0, null, null, null, null,
                ActionDegradationForecast.NoteInsufficient);
            var emptySignals = new ActionDegradationSignals(
                baseline.BaselineMs, 0, 0, baseline.BaselineMs, false, 0, 0, 0, 0, false, null, 0,
                baseline.MadMs, 0);
            return new ActionDegradationItem(
                def.Id, def.Name, def.DeviceId, def.Sequence, ctx, baseline, baselineResolution.MatchLevel,
                completed.Count, 0, timeoutCount, abortedCount,
                0, 0, 0, 0, 0, baseline.P95Ms, baseline.P99Ms,
                0, 0, 0, 0,
                emptySignals, [], [], emptyForecast,
                0, ActionHealthStatus.NoData, [], [], []);
        }

        // 当前耗时取最近 CurrentWindowSize 个完成样本的 MAD 过滤均值；历史爬坡段只用于趋势/偏移检测。
        var currentSlice = durations.TakeLast(Math.Max(1, Math.Min(_options.CurrentWindowSize, durations.Length))).ToArray();
        var currentRobust = ActionTrendAnalyzer.RobustStats(currentSlice, _options.MadOutlierZ);
        var currentMs = currentRobust.Inliers.Count > 0 ? currentRobust.Inliers.Average() : currentSlice.Average();
        var degradationPct = baseline.BaselineMs > 0 ? (currentMs - baseline.BaselineMs) / baseline.BaselineMs * 100 : 0;

        var p95 = ActionTrendAnalyzer.Percentile(durations, 0.95);
        var p99 = ActionTrendAnalyzer.Percentile(durations, 0.99);
        var recentRobust = ActionTrendAnalyzer.RobustStats(durations, _options.MadOutlierZ);
        // 离散度看当前窗口的短时波动，避免把缓慢爬坡本身当成“不稳定”。
        var madCv = baseline.BaselineMs > 0 ? currentRobust.Mad / baseline.BaselineMs : 0;
        var outlierRatio = durations.Length > 0 ? (double)recentRobust.OutlierIndices.Count / durations.Length : 0;
        var sigma = BaselineSigma(baseline);

        // EWMA：检测缓慢劣化。
        var ewma = ActionTrendAnalyzer.Ewma(durations, _options.EwmaLambda);
        var ewmaDenominator = sigma * ewma.SigmaMultiplier;
        var ewmaZ = ewmaDenominator > 1e-9 ? (ewma.LatestMs - baseline.BaselineMs) / ewmaDenominator : 0;
        var ewmaLimit = baseline.BaselineMs + _options.EwmaControlSigmas * ewmaDenominator;
        var ewmaDrift = ewmaZ > _options.EwmaControlSigmas;

        // CUSUM：检测持续性偏移（向上=劣化，向下=改善）。
        var cusum = ActionTrendAnalyzer.Cusum(
            durations, baseline.BaselineMs, sigma, _options.CusumSlackSigmas, _options.CusumDecisionSigmas);
        var robustZ = sigma > 1e-9 ? (currentMs - baseline.BaselineMs) / sigma : 0;

        // 线性回归：趋势斜率与拟合度；时间维度斜率用于预测到达阈值的天数。
        var trend = ActionTrendAnalyzer.LinearRegression(durations);
        var enoughForTrend = durations.Length >= Math.Max(3, _options.MinTrendSamples);
        var slopeMsPer100 = enoughForTrend ? trend.SlopePer100 : 0;
        var slopePctPer100 = enoughForTrend && baseline.BaselineMs > 0 ? slopeMsPer100 / baseline.BaselineMs * 100 : 0;
        var trendR2 = enoughForTrend ? trend.RSquared : 0;
        var timeTrend = TimeBasedTrend(recent, durations);

        // 变化点检测：只有局部突变才计入，缓慢爬坡不算状态突变。
        var changePoints = enoughForTrend
            ? ActionTrendAnalyzer.DetectChangePoints(
                durations, timestamps, _options.ChangePointMinDeltaPct, _options.ChangePointThreshold,
                _options.ChangePointMinSegment, _options.MaxChangePoints)
            : [];

        // 多变量相关性：把气压 / 温度 / 电流等外部因素对齐到每个完成样本时刻。
        var correlations = BuildCorrelations(def, timestamps, durations, factors);

        var signals = new ActionDegradationSignals(
            ewma.LatestMs, baseline.BaselineMs > 0 ? (ewma.LatestMs - baseline.BaselineMs) / baseline.BaselineMs * 100 : 0,
            ewmaZ, ewmaLimit, ewmaDrift,
            cusum.UpperValue, cusum.LowerValue, cusum.AllowanceMs, cusum.DecisionMs,
            cusum.UpperAlarm, cusum.FirstUpperAlarmIndex,
            robustZ, recentRobust.Mad, outlierRatio);

        var forecast = BuildForecast(
            def, recent, durations, trend, timeTrend, currentMs, enoughForTrend);
        var health = ActionHealthScorer.Score(new ActionHealthInput(
            baseline.BaselineMs, currentMs, def.WarningMs, def.TimeoutMs,
            p95, p99, baseline.P95Ms, baseline.P99Ms,
            slopePctPer100, trendR2, ewmaDrift, cusum.UpperAlarm, changePoints.Count,
            madCv, timeoutCount, completed.Count, all.Length));

        return new ActionDegradationItem(
            def.Id, def.Name, def.DeviceId, def.Sequence, ctx, baseline, baselineResolution.MatchLevel,
            completed.Count, durations.Length, timeoutCount, abortedCount,
            Round2(currentMs), Round2(ewma.LatestMs), Round2(degradationPct),
            Round2(p95), Round2(p99), Round2(baseline.P95Ms), Round2(baseline.P99Ms),
            Round2(slopeMsPer100), Round2(slopePctPer100), Round2(trendR2), Round2(outlierRatio),
            signals, changePoints, correlations, forecast,
            health.Score, health.Status, health.Penalties,
            durations.Select(Round2).ToArray(), ewma.Series.Select(Round2).ToArray());
    }

    private IReadOnlyList<ActionFactorCorrelation> BuildCorrelations(
        ActionDefinition def,
        IReadOnlyList<long> timestamps,
        IReadOnlyList<double> durations,
        IReadOnlyList<ActionFactorSeries>? factors)
    {
        if (factors is null || factors.Count == 0 || timestamps.Count < _options.MinFactorSamples) return [];
        var result = new List<ActionFactorCorrelation>();
        foreach (var factor in factors)
        {
            if (factor is null || string.IsNullOrWhiteSpace(factor.Name) || factor.Samples.Count == 0) continue;
            if (!string.IsNullOrWhiteSpace(factor.ActionId) &&
                !string.Equals(factor.ActionId.Trim(), def.Id, StringComparison.OrdinalIgnoreCase)) continue;
            var aligned = ActionTrendAnalyzer.AlignFactor(timestamps, factor.Samples, _options.FactorMatchWindowMs);
            if (aligned.Count < _options.MinFactorSamples) continue;
            var ys = new double[aligned.Count];
            var xs = new double[aligned.Count];
            for (var i = 0; i < aligned.Count; i++)
            {
                xs[i] = aligned[i].Value;
                ys[i] = durations[aligned[i].Index];
            }
            var corr = ActionTrendAnalyzer.Correlate(
                xs, ys, _options.FactorSignificantAbsR, _options.FactorMinTStatistic, _options.MinFactorSamples);
            result.Add(new ActionFactorCorrelation(
                factor.Name.Trim(), factor.Unit, corr.SampleCount,
                Round3(corr.PearsonR), Round3(corr.SpearmanRho), Round3(corr.RSquared), Round2(corr.TStatistic),
                corr.Significant, corr.Direction, corr.Strength));
        }
        return result;
    }

    private static ActionDegradationForecast BuildForecast(
        ActionDefinition def,
        IReadOnlyList<ActionTimingRecord> recent,
        IReadOnlyList<double> durations,
        ActionLinearTrend trend,
        ActionLinearTrend timeTrend,
        double currentMs,
        bool enoughForTrend)
    {
        if (!enoughForTrend || trend.SlopePerSample <= 1e-9)
        {
            return new ActionDegradationForecast(
                Round3(enoughForTrend ? trend.SlopePerSample : 0),
                Round3(timeTrend.SlopePerSample),
                Round3(enoughForTrend ? trend.RSquared : 0),
                null, null, null, null,
                enoughForTrend ? ActionDegradationForecast.NoteNotDegrading : ActionDegradationForecast.NoteInsufficient);
        }

        var slope = trend.SlopePerSample;
        var meanIntervalMs = MeanIntervalMs(recent);
        double? DaysFromCycles(int? cycles) =>
            cycles is not null && meanIntervalMs is > 0 ? cycles.Value * meanIntervalMs.Value / 86_400_000.0 : null;

        if (currentMs >= def.TimeoutMs)
        {
            return new ActionDegradationForecast(
                Round3(slope), Round3(timeTrend.SlopePerSample), Round3(trend.RSquared),
                0, 0, 0, 0, ActionDegradationForecast.NoteAlreadyTimeout);
        }
        if (currentMs >= def.WarningMs)
        {
            var toTimeout = CyclesTo(currentMs, def.TimeoutMs, slope);
            return new ActionDegradationForecast(
                Round3(slope), Round3(timeTrend.SlopePerSample), Round3(trend.RSquared),
                0, 0, toTimeout, DaysFromCycles(toTimeout), ActionDegradationForecast.NoteAlreadyWarning);
        }

        var toWarning = CyclesTo(currentMs, def.WarningMs, slope);
        var toTimeoutCycles = CyclesTo(currentMs, def.TimeoutMs, slope);
        return new ActionDegradationForecast(
            Round3(slope), Round3(timeTrend.SlopePerSample), Round3(trend.RSquared),
            toWarning, DaysFromCycles(toWarning),
            toTimeoutCycles, DaysFromCycles(toTimeoutCycles),
            ActionDegradationForecast.NoteProjected);
    }

    private static int? CyclesTo(double currentMs, double thresholdMs, double slopeMsPerSample)
    {
        if (thresholdMs <= currentMs) return 0;
        if (slopeMsPerSample <= 1e-9) return null;
        return (int)Math.Ceiling((thresholdMs - currentMs) / slopeMsPerSample);
    }

    private static double? MeanIntervalMs(IReadOnlyList<ActionTimingRecord> recent)
    {
        if (recent.Count < 2) return null;
        double total = 0;
        var count = 0;
        for (var i = 1; i < recent.Count; i++)
        {
            var delta = recent[i].EndTs - recent[i - 1].EndTs;
            if (delta <= 0) continue;
            total += delta;
            count++;
        }
        return count > 0 ? total / count : null;
    }

    private static ActionLinearTrend TimeBasedTrend(IReadOnlyList<ActionTimingRecord> recent, IReadOnlyList<double> durations)
    {
        if (recent.Count < 2 || recent.Count != durations.Count) return new ActionLinearTrend(0, 0, 0, 0, 0, 0, 0);
        var first = recent[0].EndTs;
        var span = recent[^1].EndTs - first;
        if (span <= 0) return new ActionLinearTrend(0, 0, 0, 0, 0, 0, recent.Count);
        var xs = new double[recent.Count];
        for (var i = 0; i < xs.Length; i++) xs[i] = (recent[i].EndTs - first) / 86_400_000.0;
        return ActionTrendAnalyzer.LinearRegression(xs, durations);
    }

    private double BaselineSigma(ActionBaselineProfile baseline)
    {
        if (baseline.MadMs > 1e-9) return baseline.MadMs * 1.4826;
        if (baseline.StdDevMs > 1e-9) return baseline.StdDevMs;
        return Math.Max(_options.FallbackSigmaMinMs, Math.Abs(baseline.BaselineMs) * _options.FallbackSigmaRatio);
    }

    private static double Round2(double value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);
    private static double Round3(double value) => Math.Round(value, 3, MidpointRounding.AwayFromZero);
}