namespace Scada.Engine.ActionTiming;

/// <summary>EWMA 计算结果。</summary>
public sealed record ActionEwmaResult(
    double LatestMs,
    IReadOnlyList<double> Series,
    double SigmaMultiplier,
    double Lambda);

/// <summary>CUSUM 计算结果。Upper 检测耗时上升（劣化），Lower 检测耗时下降（改善/恢复）。</summary>
public sealed record ActionCusumResult(
    double UpperValue,
    double LowerValue,
    IReadOnlyList<double> UpperSeries,
    IReadOnlyList<double> LowerSeries,
    double AllowanceMs,
    double DecisionMs,
    bool UpperAlarm,
    int? FirstUpperAlarmIndex,
    bool LowerAlarm,
    int? FirstLowerAlarmIndex);

/// <summary>最小二乘线性回归结果。SlopePerSample 为每个动作的斜率，SlopePer100 为每 100 次动作的斜率。</summary>
public sealed record ActionLinearTrend(
    double SlopePerSample,
    double SlopePer100,
    double Intercept,
    double RSquared,
    double SlopeStdError,
    double TStatistic,
    int SampleCount);

/// <summary>MAD 稳健统计结果。</summary>
public sealed record ActionRobustStats(
    double Median,
    double Mad,
    double RobustSigma,
    IReadOnlyList<double> Inliers,
    IReadOnlyList<int> OutlierIndices);

/// <summary>两序列相关性结果。</summary>
public sealed record ActionCorrelationResult(
    int SampleCount,
    double PearsonR,
    double SpearmanRho,
    double RSquared,
    double TStatistic,
    bool Significant,
    string Direction,
    string Strength);

/// <summary>
/// 动作劣化趋势分析算法集合（纯函数）：EWMA、CUSUM、MAD、线性回归、P95/P99、变化点检测与相关性。
/// 不插值、不补齐缺失样本，所有输入均按时间顺序排列。
/// </summary>
public static class ActionTrendAnalyzer
{
    public static double Median(IReadOnlyList<double> values)
    {
        if (values.Count == 0) return 0;
        var sorted = values.OrderBy(x => x).ToArray();
        var mid = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2.0;
    }

    /// <summary>线性插值分位数，与 <see cref="ActionTimingAnalytics.Percentile"/> 口径一致。</summary>
    public static double Percentile(IReadOnlyList<double> values, double probability)
    {
        if (values.Count == 0) return 0;
        var sorted = values.OrderBy(x => x).ToArray();
        if (sorted.Length == 1) return sorted[0];
        var pos = (sorted.Length - 1) * Math.Clamp(probability, 0, 1);
        var lo = (int)Math.Floor(pos);
        var hi = (int)Math.Ceiling(pos);
        return sorted[lo] + (sorted[hi] - sorted[lo]) * (pos - lo);
    }

    /// <summary>MAD 稳健统计：中位数、绝对中位差、1.4826×MAD 稳健标准差与离群点索引。</summary>
    public static ActionRobustStats RobustStats(IReadOnlyList<double> values, double outlierZ = 3.5)
    {
        if (values.Count == 0) return new ActionRobustStats(0, 0, 0, [], []);
        var median = Median(values);
        var deviations = values.Select(x => Math.Abs(x - median)).ToArray();
        var mad = Median(deviations);
        var robustSigma = mad * 1.4826;
        var outliers = new List<int>();
        // 样本过少时不做剔除，避免把正常波动误判成异常。
        if (values.Count >= 5 && robustSigma > 1e-9)
        {
            var limit = outlierZ * robustSigma;
            for (var i = 0; i < values.Count; i++)
                if (Math.Abs(values[i] - median) > limit) outliers.Add(i);
        }
        var outlierSet = outliers.ToHashSet();
        var inliers = new List<double>(values.Count - outliers.Count);
        for (var i = 0; i < values.Count; i++)
            if (!outlierSet.Contains(i)) inliers.Add(values[i]);
        if (inliers.Count == 0) inliers.AddRange(values);
        return new ActionRobustStats(median, mad, robustSigma, inliers, outliers);
    }

    /// <summary>EWMA 平滑序列；初值取首个样本。稳态标准差倍数 = sqrt(λ / (2-λ))。</summary>
    public static ActionEwmaResult Ewma(IReadOnlyList<double> values, double lambda = 0.2)
    {
        var a = Math.Clamp(lambda, 0.01, 1.0);
        if (values.Count == 0) return new ActionEwmaResult(0, [], Math.Sqrt(a / (2 - a)), a);
        var series = new double[values.Count];
        var current = values[0];
        series[0] = current;
        for (var i = 1; i < values.Count; i++)
        {
            current = a * values[i] + (1 - a) * current;
            series[i] = current;
        }
        return new ActionEwmaResult(current, series, Math.Sqrt(a / (2 - a)), a);
    }

    /// <summary>双侧 CUSUM：x̄ 高于基准 + k 时向上累积（劣化），低于基准 - k 时向下累积（改善）。</summary>
    public static ActionCusumResult Cusum(
        IReadOnlyList<double> values,
        double baselineMean,
        double sigma,
        double slackSigmas = 0.5,
        double decisionSigmas = 4.0)
    {
        var safeSigma = sigma > 1e-9 ? sigma : Math.Max(1.0, Math.Abs(baselineMean) * 0.02);
        var allowance = slackSigmas * safeSigma;
        var decision = decisionSigmas * safeSigma;
        var upperSeries = new double[values.Count];
        var lowerSeries = new double[values.Count];
        double upper = 0, lower = 0;
        int? firstUpper = null, firstLower = null;
        for (var i = 0; i < values.Count; i++)
        {
            upper = Math.Max(0, upper + (values[i] - baselineMean - allowance));
            lower = Math.Max(0, lower + (baselineMean - values[i] - allowance));
            upperSeries[i] = upper;
            lowerSeries[i] = lower;
            if (firstUpper is null && upper > decision) firstUpper = i;
            if (firstLower is null && lower > decision) firstLower = i;
        }
        return new ActionCusumResult(
            upper, lower, upperSeries, lowerSeries, allowance, decision,
            firstUpper is not null || upper > decision, firstUpper,
            firstLower is not null || lower > decision, firstLower);
    }

    /// <summary>按动作顺序做最小二乘线性回归，返回每样本 / 每 100 次斜率、截距、R² 与斜率 t 统计量。</summary>
    public static ActionLinearTrend LinearRegression(IReadOnlyList<double> values)
    {
        var xs = new double[values.Count];
        for (var i = 0; i < xs.Length; i++) xs[i] = i;
        return LinearRegression(xs, values);
    }

    /// <summary>按给定 x（动作序号、天等）做最小二乘线性回归。</summary>
    public static ActionLinearTrend LinearRegression(IReadOnlyList<double> xs, IReadOnlyList<double> ys)
    {
        var n = Math.Min(xs.Count, ys.Count);
        if (n < 2) return new ActionLinearTrend(0, 0, n == 1 ? ys[0] : 0, 0, 0, 0, n);
        double meanX = 0, meanY = 0;
        for (var i = 0; i < n; i++) { meanX += xs[i]; meanY += ys[i]; }
        meanX /= n;
        meanY /= n;
        double sxx = 0, sxy = 0, syy = 0;
        for (var i = 0; i < n; i++)
        {
            var dx = xs[i] - meanX;
            var dy = ys[i] - meanY;
            sxx += dx * dx;
            sxy += dx * dy;
            syy += dy * dy;
        }
        var slope = sxx > 1e-12 ? sxy / sxx : 0;
        var intercept = meanY - slope * meanX;
        var r2 = syy > 1e-12 && sxx > 1e-12 ? (sxy * sxy) / (sxx * syy) : 0;
        r2 = Math.Clamp(r2, 0, 1);
        double sse = 0;
        for (var i = 0; i < n; i++)
        {
            var residual = ys[i] - (intercept + slope * xs[i]);
            sse += residual * residual;
        }
        var se = n > 2 && sxx > 1e-12 ? Math.Sqrt(sse / (n - 2) / sxx) : 0;
        var t = se > 1e-12 ? slope / se : 0;
        return new ActionLinearTrend(slope, slope * 100, intercept, r2, se, t, n);
    }

    /// <summary>
    /// 变化点检测（二分分割）：在每段内寻找使左右局部窗口差异最大的切分点。
    /// 用局部窗口（而非整段均值）计算跳变幅度，只有突变才计入，缓慢爬坡不算状态突变。
    /// </summary>
    public static IReadOnlyList<ActionChangePoint> DetectChangePoints(
        IReadOnlyList<double> values,
        IReadOnlyList<long>? timestamps = null,
        double minDeltaPct = 10.0,
        double tThreshold = 4.0,
        int minSegment = 5,
        int maxPoints = 3)
    {
        if (values.Count < minSegment * 2 || maxPoints <= 0) return [];
        var found = new List<ActionChangePoint>();
        Search(0, values.Count);
        found.Sort((a, b) => a.Index.CompareTo(b.Index));
        return found;

        void Search(int lo, int hi)
        {
            if (found.Count >= maxPoints || hi - lo < minSegment * 2) return;
            var bestIndex = -1;
            var bestT = 0.0;
            double bestBefore = 0, bestAfter = 0;
            for (var k = lo + minSegment; k <= hi - minSegment; k++)
            {
                var preFrom = Math.Max(lo, k - minSegment);
                var postTo = Math.Min(hi, k + minSegment);
                var before = Mean(values, preFrom, k);
                var after = Mean(values, k, postTo);
                var deltaPct = before > 1e-9 ? (after - before) / before * 100 : 0;
                if (Math.Abs(deltaPct) < minDeltaPct) continue;

                var nL = k - preFrom;
                var nR = postTo - k;
                var varL = Variance(values, preFrom, k, before);
                var varR = Variance(values, k, postTo, after);
                var pooled = Math.Sqrt(((nL - 1) * varL + (nR - 1) * varR) / Math.Max(1, nL + nR - 2));
                if (pooled <= 1e-9) pooled = Math.Max(1e-6, Math.Abs(after - before) * 0.01);
                var t = Math.Abs(after - before) / (pooled * Math.Sqrt(1.0 / nL + 1.0 / nR));
                if (t >= tThreshold && t > bestT)
                {
                    bestT = t;
                    bestIndex = k;
                    bestBefore = before;
                    bestAfter = after;
                }
            }
            if (bestIndex < 0) return;
            var delta = bestAfter - bestBefore;
            found.Add(new ActionChangePoint(
                bestIndex,
                timestamps is not null && bestIndex < timestamps.Count ? timestamps[bestIndex] : 0,
                bestBefore, bestAfter, delta,
                bestBefore > 1e-9 ? delta / bestBefore * 100 : 0,
                bestT));
            if (found.Count >= maxPoints) return;
            Search(lo, bestIndex);
            Search(bestIndex, hi);
        }
    }

    /// <summary>Pearson + Spearman 相关分析，用于耗时与气压 / 温度 / 电流等外部因素的关联。</summary>
    public static ActionCorrelationResult Correlate(
        IReadOnlyList<double> xs,
        IReadOnlyList<double> ys,
        double minAbsR = 0.5,
        double minTStatistic = 2.0,
        int minSamples = 3)
    {
        var n = Math.Min(xs.Count, ys.Count);
        if (n < 3) return new ActionCorrelationResult(n, 0, 0, 0, 0, false, "none", "none");
        double meanX = 0, meanY = 0;
        for (var i = 0; i < n; i++) { meanX += xs[i]; meanY += ys[i]; }
        meanX /= n;
        meanY /= n;
        double sxx = 0, syy = 0, sxy = 0;
        for (var i = 0; i < n; i++)
        {
            var dx = xs[i] - meanX;
            var dy = ys[i] - meanY;
            sxx += dx * dx;
            syy += dy * dy;
            sxy += dx * dy;
        }
        var pearson = sxx > 1e-12 && syy > 1e-12 ? Math.Clamp(sxy / Math.Sqrt(sxx * syy), -1, 1) : 0;
        var rx = AverageRanks(xs);
        var ry = AverageRanks(ys);
        var spearman = Pearson(rx, ry);
        var absR = Math.Abs(pearson);
        var r2 = pearson * pearson;
        var t = absR >= 0.999999 ? Math.Sign(pearson) * 999 : pearson * Math.Sqrt((n - 2) / Math.Max(1e-12, 1 - r2));
        var significant = n >= minSamples && absR >= minAbsR && Math.Abs(t) >= minTStatistic;
        var direction = absR < 0.05 ? "none" : pearson > 0 ? "positive" : "negative";
        var strength = absR >= 0.8 ? "strong" : absR >= 0.5 ? "moderate" : absR >= 0.3 ? "weak" : "none";
        return new ActionCorrelationResult(n, pearson, spearman, r2, t, significant, direction, strength);
    }

    /// <summary>把外部因素采样对齐到动作完成时刻（取匹配窗口内最近样本），返回 (动作索引, 因素值)。</summary>
    public static IReadOnlyList<(int Index, double Value)> AlignFactor(
        IReadOnlyList<long> actionTimestamps,
        IReadOnlyList<ActionFactorSample> samples,
        long maxDistanceMs)
    {
        if (actionTimestamps.Count == 0 || samples.Count == 0) return [];
        var ordered = samples.Where(x => double.IsFinite(x.Value)).OrderBy(x => x.Ts).ToArray();
        if (ordered.Length == 0) return [];
        var result = new List<(int Index, double Value)>();
        var pointer = 0;
        for (var i = 0; i < actionTimestamps.Count; i++)
        {
            var ts = actionTimestamps[i];
            // 动作按时间升序；即使乱序，也向后推进到最近邻后再回看一次。
            while (pointer + 1 < ordered.Length &&
                   Math.Abs(ordered[pointer + 1].Ts - ts) <= Math.Abs(ordered[pointer].Ts - ts))
                pointer++;
            if (Math.Abs(ordered[pointer].Ts - ts) <= maxDistanceMs)
                result.Add((i, ordered[pointer].Value));
        }
        return result;
    }

    private static double Mean(IReadOnlyList<double> values, int from, int toExclusive)
    {
        if (toExclusive <= from) return 0;
        double sum = 0;
        for (var i = from; i < toExclusive; i++) sum += values[i];
        return sum / (toExclusive - from);
    }

    private static double Variance(IReadOnlyList<double> values, int from, int toExclusive, double mean)
    {
        var n = toExclusive - from;
        if (n <= 1) return 0;
        double sum = 0;
        for (var i = from; i < toExclusive; i++)
        {
            var d = values[i] - mean;
            sum += d * d;
        }
        return sum / (n - 1);
    }

    private static double Pearson(IReadOnlyList<double> xs, IReadOnlyList<double> ys)
    {
        var n = Math.Min(xs.Count, ys.Count);
        if (n < 3) return 0;
        double meanX = 0, meanY = 0;
        for (var i = 0; i < n; i++) { meanX += xs[i]; meanY += ys[i]; }
        meanX /= n;
        meanY /= n;
        double sxx = 0, syy = 0, sxy = 0;
        for (var i = 0; i < n; i++)
        {
            var dx = xs[i] - meanX;
            var dy = ys[i] - meanY;
            sxx += dx * dx;
            syy += dy * dy;
            sxy += dx * dy;
        }
        return sxx > 1e-12 && syy > 1e-12 ? Math.Clamp(sxy / Math.Sqrt(sxx * syy), -1, 1) : 0;
    }

    private static IReadOnlyList<double> AverageRanks(IReadOnlyList<double> values)
    {
        var n = values.Count;
        var order = Enumerable.Range(0, n).OrderBy(i => values[i]).ToArray();
        var ranks = new double[n];
        var i = 0;
        while (i < n)
        {
            var j = i;
            while (j + 1 < n && Math.Abs(values[order[j + 1]] - values[order[i]]) < 1e-12) j++;
            var averageRank = (i + j) / 2.0 + 1;
            for (var k = i; k <= j; k++) ranks[order[k]] = averageRank;
            i = j + 1;
        }
        return ranks;
    }
}