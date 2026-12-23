using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Engine.ActionTiming;

namespace Scada.Engine.Tests;

/// <summary>设备动作劣化预测验收：分工况基准、七类算法、健康评分、寿命外推与离线/实时路径。</summary>
public sealed class ActionDegradationTests
{
    private const long T0 = 1_800_000_000_000L;

    private static ActionDefinition Def(
        string id,
        double standard = 320,
        double warning = 600,
        double timeout = 1000,
        string? deviceModel = null) =>
        new(id, id,
            new ActionCondition(1, ActionConditionOperator.Rising, 1),
            new ActionCondition(2, ActionConditionOperator.Rising, 1),
            standard, warning, timeout,
            DeviceModel: deviceModel);

    private static ActionTimingRecord Rec(string id, double ms, long endTs, ActionOutcome outcome = ActionOutcome.Normal) =>
        new(id, id, 1, endTs - (long)Math.Round(ms), endTs, ms, 0, outcome,
            ActionTimingRecord.SourceSampleTs, ActionTimingConfidence.BoundedByPolling, 200, false, 1, 2, 0, 1);

    private static IReadOnlyList<ActionTimingRecord> Series(
        string id, IEnumerable<double> durations, long startTs = T0, long stepMs = 60_000)
    {
        var records = new List<ActionTimingRecord>();
        var ts = startTs;
        foreach (var duration in durations)
        {
            records.Add(Rec(id, duration, ts));
            ts += stepMs;
        }
        return records;
    }

    [Fact]
    public void DemoReport_MatchesSampleTableAndAlgorithmSignals()
    {
        var report = ActionPredictionService.BuildDemo(T0);

        Assert.Equal("demo-synthetic", report.Basis);
        Assert.True(report.ReadOnly);
        Assert.Equal(4, report.Items.Count);
        Assert.Equal(4, report.Summary.Total);
        Assert.Equal(2, report.Summary.Normal);
        Assert.Equal(2, report.Summary.Warning);

        var clamp = report.Items.Single(x => x.ActionId == "clamp-cylinder-extend");
        Assert.Equal("夹紧气缸伸出", clamp.ActionName);
        Assert.Equal(320, clamp.Baseline.BaselineMs, 1);
        Assert.Equal(431, clamp.CurrentMs, 1);
        Assert.Equal(34.7, clamp.DegradationPct, 1);
        Assert.Equal(ActionHealthStatus.Warning, clamp.Status);
        Assert.Equal(62, clamp.HealthScore);
        Assert.Equal(ActionBaselineMatchLevel.Exact, clamp.BaselineMatch);
        Assert.True(clamp.Signals.EwmaDrift);
        Assert.True(clamp.Signals.CusumAlarm);
        Assert.Empty(clamp.ChangePoints);
        Assert.Equal(2, clamp.FactorCorrelations.Count);
        Assert.Contains(clamp.FactorCorrelations, c => c.FactorName == "气源压力" && c.Direction == "negative" && c.Strength == "strong" && c.Significant);
        Assert.Contains(clamp.FactorCorrelations, c => c.FactorName == "驱动电流" && c.Direction == "positive" && c.Strength == "strong" && c.Significant);
        Assert.Equal(ActionDegradationForecast.NoteProjected, clamp.Forecast.Note);
        Assert.NotNull(clamp.Forecast.CyclesToWarning);
        Assert.True(clamp.Forecast.CyclesToWarning > 0);
        Assert.NotNull(clamp.Forecast.DaysToWarning);
        Assert.Equal(clamp.RecentDurationsMs.Count, clamp.EwmaSeriesMs.Count);

        var locate = report.Items.Single(x => x.ActionId == "locate-cylinder-extend");
        Assert.Equal(280, locate.Baseline.BaselineMs, 1);
        Assert.Equal(285, locate.CurrentMs, 1);
        Assert.Equal(1.8, locate.DegradationPct, 1);
        Assert.Equal(ActionHealthStatus.Normal, locate.Status);
        Assert.InRange(locate.HealthScore, 95, 100);

        var vacuum = report.Items.Single(x => x.ActionId == "vacuum-pick");
        Assert.Equal(650, vacuum.Baseline.BaselineMs, 1);
        Assert.Equal(820, vacuum.CurrentMs, 1);
        Assert.Equal(26.2, vacuum.DegradationPct, 1);
        Assert.Equal(ActionHealthStatus.Warning, vacuum.Status);
        Assert.InRange(vacuum.HealthScore, 69, 73);

        var servo = report.Items.Single(x => x.ActionId == "servo-home");
        Assert.Equal(1500, servo.Baseline.BaselineMs, 1);
        Assert.Equal(1512, servo.CurrentMs, 1);
        Assert.Equal(0.8, servo.DegradationPct, 1);
        Assert.Equal(ActionHealthStatus.Normal, servo.Status);
        Assert.InRange(servo.HealthScore, 95, 100);

        Assert.Equal("clamp-cylinder-extend", report.Summary.WorstActionId);
        Assert.True(report.Items.Single(x => x.ActionId == "clamp-cylinder-extend").ScorePenalties.Count(p => p.Points > 0) >= 2);
    }

    [Fact]
    public void Ewma_DetectsSlowDegradation_AndStaysQuietOnStableSeries()
    {
        var steady = Enumerable.Range(0, 40).Select(i => 320.0 + (i % 2 == 0 ? 1 : -1)).ToArray();
        var drifting = Enumerable.Range(0, 40).Select(i => 320.0 + i * 2.0).ToArray();

        var steadyResult = ActionTrendAnalyzer.Ewma(steady, 0.2);
        var driftResult = ActionTrendAnalyzer.Ewma(drifting, 0.2);

        Assert.InRange(steadyResult.LatestMs, 319, 321);
        Assert.True(driftResult.LatestMs > 380);
        // 稳态标准差倍数 λ=0.2 时应为 sqrt(0.2/1.8) ≈ 0.333。
        Assert.Equal(Math.Sqrt(0.2 / 1.8), driftResult.SigmaMultiplier, 3);
        Assert.Equal(40, driftResult.Series.Count);
    }

    [Fact]
    public void Cusum_DetectsPersistentShift_WithConfiguredAllowanceAndDecision()
    {
        var stable = Enumerable.Repeat(500.0, 20).ToArray();
        var shifted = Enumerable.Repeat(530.0, 20).ToArray();

        var quiet = ActionTrendAnalyzer.Cusum(stable, 500, 5, 0.5, 4);
        var alarm = ActionTrendAnalyzer.Cusum(shifted, 500, 5, 0.5, 4);

        Assert.False(quiet.UpperAlarm);
        Assert.Equal(2.5, quiet.AllowanceMs, 3);
        Assert.Equal(20, quiet.DecisionMs, 3);
        Assert.True(alarm.UpperAlarm);
        Assert.NotNull(alarm.FirstUpperAlarmIndex);
        Assert.Equal(0, alarm.FirstUpperAlarmIndex); // 每拍净增 30-2.5=27.5ms，首拍即超过 20ms 决策阈值。
        Assert.True(alarm.UpperValue > 20);
        Assert.Equal(0, alarm.LowerValue, 3);
    }

    [Fact]
    public void Mad_SuppressesOutlierInfluence_OnCurrentDurationAndBaseline()
    {
        var samples = Enumerable.Repeat(300.0, 12).Select((v, i) => v + (i % 2 == 0 ? 1 : -1)).ToArray();
        var options = new ActionPredictionOptions();
        var baselines = new ActionBaselineService(path: null, options);
        var profile = baselines.Establish("a1", "a1", new ActionOperatingContext("M1", "R1", "50%", "steady"), samples);
        Assert.Equal(300, profile.BaselineMs, 1);
        Assert.True(profile.MadMs > 0);

        var durations = Enumerable.Repeat(300.0, 15).Select((v, i) => v + (i % 2 == 0 ? 1 : -1)).ToList();
        durations.Add(1200); // 单次卡死尖峰不应把“当前耗时”整体拉高。
        var records = Series("a1", durations);
        var service = new ActionDegradationService(options);
        var item = service.Analyze(Def("a1"), records, new ActionOperatingContext("M1", "R1", "50%", "steady"),
            new ActionBaselineResolution(profile, ActionBaselineMatchLevel.Exact));

        Assert.InRange(item.CurrentMs, 299, 301);
        Assert.InRange(item.DegradationPct, -1, 1);
        Assert.Equal(ActionHealthStatus.Normal, item.Status);
        Assert.True(item.MadOutlierRatio > 0);
        Assert.True(item.CurrentP99Ms > 1000); // P99 仍能看到偶发卡顿。
    }

    [Fact]
    public void LinearRegression_ComputesExactSlopeAndForecast()
    {
        var ramp = Enumerable.Range(0, 41).Select(i => 500.0 + i * 2.0).ToArray();
        var trend = ActionTrendAnalyzer.LinearRegression(ramp);

        Assert.Equal(2, trend.SlopePerSample, 6);
        Assert.Equal(200, trend.SlopePer100, 6);
        Assert.Equal(1, trend.RSquared, 6);
        Assert.Equal(500, trend.Intercept, 6);

        var options = new ActionPredictionOptions();
        var baselines = new ActionBaselineService(path: null, options);
        var profile = baselines.Establish("ramp", "ramp", new ActionOperatingContext("M1"), Enumerable.Repeat(500.0, 10).ToArray());
        var item = new ActionDegradationService(options).Analyze(
            Def("ramp", 500, 600, 1000), Series("ramp", ramp), new ActionOperatingContext("M1"),
            new ActionBaselineResolution(profile, ActionBaselineMatchLevel.Exact));

        Assert.Equal(ActionDegradationForecast.NoteProjected, item.Forecast.Note);
        // 当前水平为最近 10 次均值 571ms，斜率 2ms/次，距预警 600ms 约 15 次。
        Assert.NotNull(item.Forecast.CyclesToWarning);
        Assert.InRange(item.Forecast.CyclesToWarning!.Value, 14, 16);
        Assert.NotNull(item.Forecast.CyclesToTimeout);
        Assert.True(item.Forecast.CyclesToTimeout > item.Forecast.CyclesToWarning);
    }

    [Fact]
    public void ChangePointDetection_FindsStepButIgnoresGradualRamp()
    {
        var step = new List<double>();
        for (var i = 0; i < 20; i++) step.Add(300 + (i % 2 == 0 ? 1 : -1));
        for (var i = 0; i < 15; i++) step.Add(390 + (i % 2 == 0 ? 1 : -1));
        var timestamps = step.Select((_, i) => T0 + i * 60_000L).ToArray();

        var points = ActionTrendAnalyzer.DetectChangePoints(step, timestamps, 10, 4, 5, 3);

        var point = Assert.Single(points);
        Assert.Equal(20, point.Index);
        Assert.Equal(T0 + 20 * 60_000L, point.Ts);
        Assert.InRange(point.DeltaPct, 28, 32);
        Assert.True(point.TStatistic >= 4);

        var ramp = Enumerable.Range(0, 50).Select(i => 300.0 + i * 2.0).ToArray();
        Assert.Empty(ActionTrendAnalyzer.DetectChangePoints(ramp, null, 10, 4, 5, 3));
    }

    [Fact]
    public void MultivariateCorrelation_FindsPressureTemperatureAndCurrentLinks()
    {
        var durations = Enumerable.Range(0, 30).Select(i => 300.0 + i * 4.0).ToList();
        var pressure = Enumerable.Range(0, 30).Select(i => 6.5 - i * 0.05).ToList();

        var negative = ActionTrendAnalyzer.Correlate(pressure, durations);
        Assert.True(negative.Significant);
        Assert.Equal("negative", negative.Direction);
        Assert.Equal("strong", negative.Strength);
        Assert.True(negative.PearsonR < -0.99);
        Assert.True(negative.SpearmanRho < -0.99);

        var temperature = Enumerable.Range(0, 30).Select(i => 22.0 + i * 0.2).ToList();
        var positive = ActionTrendAnalyzer.Correlate(temperature, durations);
        Assert.True(positive.Significant);
        Assert.Equal("positive", positive.Direction);
        Assert.True(positive.PearsonR > 0.99);

        var random = Enumerable.Range(0, 30).Select(i => i % 2 == 0 ? 1.0 : -1.0).ToList();
        var unrelated = ActionTrendAnalyzer.Correlate(random, durations);
        Assert.False(unrelated.Significant);
    }

    [Fact]
    public void FactorSeries_AlignsToActionTimestamps_AndFeedsCorrelation()
    {
        var options = new ActionPredictionOptions();
        var baselines = new ActionBaselineService(path: null, options);
        var ctx = new ActionOperatingContext("M1", "R1", "60%", "steady");
        var profile = baselines.Establish("vac", "vac", ctx, Enumerable.Repeat(600.0, 10).ToArray());
        var durations = Enumerable.Range(0, 20).Select(i => 600.0 + i * 5.0).ToList();
        var records = Series("vac", durations);
        var tempSamples = records.Select((r, i) => new ActionFactorSample(r.EndTs, 24 + i * 0.3)).ToArray();
        var factors = new List<ActionFactorSeries> { new("环境温度", "°C", tempSamples, "vac") };

        var item = new ActionDegradationService(options).Analyze(
            Def("vac", 600, 900, 1400), records, ctx, new ActionBaselineResolution(profile, ActionBaselineMatchLevel.Exact), factors);

        var corr = Assert.Single(item.FactorCorrelations);
        Assert.Equal("环境温度", corr.FactorName);
        Assert.Equal("°C", corr.Unit);
        Assert.Equal(20, corr.SampleCount);
        Assert.True(corr.Significant);
        Assert.Equal("positive", corr.Direction);
        Assert.True(corr.PearsonR > 0.99);
    }

    [Fact]
    public void BaselineResolvesByContextHierarchy_AndPersistsRoundTrip()
    {
        var path = Path.Combine(Path.GetTempPath(), $"scada-action-baselines-{Guid.NewGuid():N}.json");
        try
        {
            var options = new ActionPredictionOptions();
            var service = new ActionBaselineService(path, options);
            var steady80 = new ActionOperatingContext("SC50-100", "R-2026-A", "80%", "steady");
            var heavy80 = new ActionOperatingContext("SC50-100", "R-2026-B", "80%", "steady");
            var samplesA = Enumerable.Range(0, 12).Select(i => 300.0 + (i % 2 == 0 ? 1 : -1));
            var samplesB = Enumerable.Range(0, 12).Select(i => 340.0 + (i % 2 == 0 ? 1 : -1));

            var p1 = service.Establish("clamp", "夹紧气缸伸出", steady80, samplesA.ToArray(), 320, 1000);
            var p2 = service.Establish("clamp", "夹紧气缸伸出", heavy80, samplesB.ToArray(), 320, 2000);
            Assert.Equal(300, p1.BaselineMs, 1);
            Assert.Equal(340, p2.BaselineMs, 1);
            Assert.Equal(1000, p1.EstablishedTs);
            Assert.Equal(2000, p2.EstablishedTs);

            var exact = service.Resolve("clamp", steady80, 320, "夹紧气缸伸出", 3000);
            Assert.Equal(ActionBaselineMatchLevel.Exact, exact.MatchLevel);
            Assert.Equal(300, exact.Profile.BaselineMs, 1);

            var otherRecipe = service.Resolve("clamp", new ActionOperatingContext("SC50-100", "R-2026-C", "80%", "steady"), 320, "夹紧气缸伸出", 3000);
            Assert.Equal(ActionBaselineMatchLevel.DeviceModelLoadCondition, otherRecipe.MatchLevel);
            Assert.Equal(340, otherRecipe.Profile.BaselineMs, 1);

            var otherLoad = service.Resolve("clamp", new ActionOperatingContext("SC50-100", "R-2026-C", "40%", "steady"), 320, "夹紧气缸伸出", 3000);
            Assert.Equal(ActionBaselineMatchLevel.DeviceModelCondition, otherLoad.MatchLevel);

            var otherCondition = service.Resolve("clamp", new ActionOperatingContext("SC50-100", "R-2026-C", "40%", "cold"), 320, "夹紧气缸伸出", 3000);
            Assert.Equal(ActionBaselineMatchLevel.DeviceModel, otherCondition.MatchLevel);

            var otherModel = service.Resolve("clamp", new ActionOperatingContext("SC63-125", "R", "50%", "steady"), 320, "夹紧气缸伸出", 3000);
            Assert.Equal(ActionBaselineMatchLevel.AnyForAction, otherModel.MatchLevel);

            var standard = service.Resolve("unknown", new ActionOperatingContext("M1"), 500, "unknown", 3000);
            Assert.Equal(ActionBaselineMatchLevel.Standard, standard.MatchLevel);
            Assert.Equal(ActionBaselineProfile.SourceConfiguredStandard, standard.Profile.Source);
            Assert.Equal(500, standard.Profile.BaselineMs, 1);

            // 重新加载：基准落盘且按动作 + 工况键恢复。
            var reloaded = new ActionBaselineService(path, options);
            Assert.Equal(2, reloaded.List("clamp").Count);
            var restored = reloaded.Resolve("clamp", steady80, 320, "夹紧气缸伸出", 3000);
            Assert.Equal(ActionBaselineMatchLevel.Exact, restored.MatchLevel);
            Assert.Equal(300, restored.Profile.BaselineMs, 1);

            Assert.True(reloaded.Remove("clamp", steady80));
            Assert.False(reloaded.Remove("clamp", steady80));
            Assert.Single(reloaded.List("clamp"));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + ".tmp")) File.Delete(path + ".tmp");
        }
    }

    [Fact]
    public void HealthScorer_ClassifiesStatusesAndExplainsPenalties()
    {
        var noData = ActionHealthScorer.Score(new ActionHealthInput(300, 0, 600, 1000, 0, 0, 300, 300, 0, 0, false, false, 0, 0, 0, 0, 0));
        Assert.Equal(ActionHealthStatus.NoData, noData.Status);
        Assert.Equal(0, noData.Score);

        var healthy = ActionHealthScorer.Score(new ActionHealthInput(300, 302, 600, 1000, 305, 308, 305, 308, 0, 0, false, false, 0, 0.01, 0, 30, 30));
        Assert.Equal(ActionHealthStatus.Normal, healthy.Status);
        Assert.True(healthy.Score >= 98);

        var watch = ActionHealthScorer.Score(new ActionHealthInput(300, 360, 600, 1000, 360, 365, 305, 308, 0, 0, false, false, 0, 0.01, 0, 30, 30));
        Assert.Equal(ActionHealthStatus.Watch, watch.Status);
        Assert.InRange(watch.Score, 75, 84);

        var warning = ActionHealthScorer.Score(new ActionHealthInput(300, 405, 600, 1000, 410, 420, 305, 308, 60, 0.9, true, true, 0, 0.1, 0, 30, 30));
        Assert.Equal(ActionHealthStatus.Warning, warning.Status);
        Assert.Contains(warning.Penalties, p => p.Code == "degradation");
        Assert.Contains(warning.Penalties, p => p.Code == "trend");
        Assert.Contains(warning.Penalties, p => p.Code == "shift");

        var critical = ActionHealthScorer.Score(new ActionHealthInput(300, 510, 600, 1000, 520, 700, 305, 308, 80, 0.9, true, true, 2, 0.1, 3, 30, 33));
        Assert.Equal(ActionHealthStatus.Critical, critical.Status);
        Assert.True(critical.Score < 50);
        Assert.Contains(critical.Penalties, p => p.Code == "timeout");
    }

    [Fact]
    public void TailJitter_P99RaisesTailPenalty_WithoutChangingCurrentLevel()
    {
        var options = new ActionPredictionOptions();
        var baselines = new ActionBaselineService(path: null, options);
        var ctx = new ActionOperatingContext("M1");
        var profile = baselines.Establish("jam", "jam", ctx, Enumerable.Repeat(300.0, 10).ToArray());
        var durations = new List<double>(Enumerable.Repeat(300.0, 28));
        durations.Add(450);
        durations.Add(450); // 偶发卡顿：P99 越过预警 400ms，但半数以上仍为 300ms。
        var item = new ActionDegradationService(options).Analyze(
            Def("jam", 300, 400, 1000), Series("jam", durations), ctx,
            new ActionBaselineResolution(profile, ActionBaselineMatchLevel.Exact));

        Assert.True(item.CurrentP99Ms > 400);
        Assert.InRange(item.CurrentMs, 320, 340);
        Assert.Contains(item.ScorePenalties, p => p.Code == "tail");
    }

    [Fact]
    public void BaselineValidation_RejectsTooFewSamplesAndInvalidContext()
    {
        var service = new ActionBaselineService(path: null, new ActionPredictionOptions());
        var tooFew = Assert.Throws<ArgumentException>(() =>
            service.Establish("a", "a", new ActionOperatingContext("M1"), [300, 301, 302]));
        Assert.Contains("基准样本不足", tooFew.Message);

        var empty = Assert.Throws<ArgumentException>(() =>
            service.Establish("a", "a", new ActionOperatingContext("M1"), []));
        Assert.Contains("基准样本不能为空", empty.Message);

        var invalid = Assert.Throws<ArgumentException>(() =>
            service.Establish("a", "a", new ActionOperatingContext(new string('x', 65)), Enumerable.Repeat(300.0, 10).ToArray()));
        Assert.Contains("不能超过 64", invalid.Message);

        Assert.Throws<ArgumentException>(() =>
            service.Establish("", "a", new ActionOperatingContext("M1"), Enumerable.Repeat(300.0, 10).ToArray()));
    }

    [Fact]
    public void OfflineAnalyze_AppliesContextAndBaselineAndReportsNoData()
    {
        var def = Def("a1", 300, 600, 1000, "M1");
        var records = Series("a1", Enumerable.Range(0, 20).Select(i => 300.0 + i));
        var baselines = new List<ActionBaselineProfile>
        {
            new("a1", "a1", new ActionOperatingContext("M1", "R1", "50%", "steady"),
                300, 300, 2, 1.5, 305, 306, 10, 0, ActionBaselineProfile.SourceMeasured, T0, T0)
        };
        var contexts = new Dictionary<string, ActionOperatingContext>
        {
            ["a1"] = new("M1", "R1", "50%", "steady")
        };

        var report = ActionPredictionService.AnalyzeOffline([def], records, baselines, null, contexts, T0 + 1);

        Assert.Equal("offline", report.Basis);
        var item = Assert.Single(report.Items);
        Assert.Equal(ActionBaselineMatchLevel.Exact, item.BaselineMatch);
        Assert.Equal(20, item.RecentSampleCount);
        Assert.True(item.DegradationPct > 0);
        Assert.Equal("projected", item.Forecast.Note);

        // 无记录时输出 NoData，而不是伪造 0% 劣化或正常状态。
        var noData = ActionPredictionService.AnalyzeOffline([def], [], null, null, null, T0);
        var emptyItem = Assert.Single(noData.Items);
        Assert.Equal(ActionHealthStatus.NoData, emptyItem.Status);
        Assert.Equal(ActionBaselineMatchLevel.Standard, emptyItem.BaselineMatch);
        Assert.Equal(1, noData.Summary.NoData);
    }

    [Fact]
    public void AnalyzeLive_UsesRecorderHistoryAndStoredBaseline()
    {
        var options = new ActionPredictionOptions();
        var def = Def("clamp", 320, 600, 1000, "SC50-100");
        var recorder = new ActionTimingRecorder();
        recorder.LoadDefinitions([def]);
        var ctx = new ActionOperatingContext("SC50-100", "R-2026-A", "80%", "steady");
        var baselines = new ActionBaselineService(path: null, options);
        baselines.Establish("clamp", def.Name, ctx, Enumerable.Repeat(320.0, 12).ToArray(), 320, T0);

        var t = T0 + 100_000;
        for (var i = 0; i < 20; i++)
        {
            var duration = 320 + i * 3;
            var start = t;
            recorder.Observe(new TagValue(1, 0, TagQuality.Good, start - 200));
            recorder.Observe(new TagValue(2, 0, TagQuality.Good, start - 200));
            recorder.Observe(new TagValue(1, 1, TagQuality.Good, start));
            recorder.Observe(new TagValue(2, 1, TagQuality.Good, start + duration));
            t += duration + 5000;
        }

        Assert.Equal(20, recorder.GetHistory("clamp").Count);
        var prediction = new ActionPredictionService(
            recorder, baselines, new ActionDegradationService(options), options);
        var report = prediction.AnalyzeLive(context: ctx, nowTs: t);
        var item = Assert.Single(report.Items);

        Assert.Equal("live", report.Basis);
        Assert.Equal(ActionBaselineMatchLevel.Exact, item.BaselineMatch);
        Assert.Equal(320, item.Baseline.BaselineMs, 1);
        Assert.Equal(20, item.CompletedSampleCount);
        Assert.True(item.DegradationPct > 0);
        Assert.True(item.HealthScore < 100);
    }
}