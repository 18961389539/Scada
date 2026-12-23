namespace Scada.Engine.ActionTiming;

/// <summary>
/// 动作耗时统计与异常发现。所有分位数与趋势都基于已观测的原始耗时，
/// 不插值、不补齐、不把超时阈值冒充完成耗时。
/// </summary>
public static class ActionTimingAnalytics
{
    public static IReadOnlyList<ActionTimingRecord> Window(
        IEnumerable<ActionTimingRecord> records, int windowSize) =>
        records.TakeLast(Math.Max(1, windowSize)).ToArray();

    public static ActionTimingStats ComputeStats(
        ActionDefinition def,
        IReadOnlyList<ActionTimingRecord> allRecords,
        ActionTimingOptions options)
    {
        var window = Window(allRecords, def.WindowSize);
        var completed = window.Where(x => x.Outcome is ActionOutcome.Normal or ActionOutcome.Warning)
            .Select(x => x.DurationMs).ToArray();
        var warningCount = window.Count(x => x.Outcome == ActionOutcome.Warning);
        var timeoutCount = window.Count(x => x.Outcome == ActionOutcome.Timeout);
        var abortedCount = window.Count(x => x.Outcome == ActionOutcome.Aborted);

        var mean = completed.Length > 0 ? completed.Average() : 0;
        var min = completed.Length > 0 ? completed.Min() : 0;
        var max = completed.Length > 0 ? completed.Max() : 0;
        var stdDev = completed.Length > 1
            ? Math.Sqrt(completed.Sum(x => (x - mean) * (x - mean)) / (completed.Length - 1))
            : 0;
        var p50 = Percentile(completed, 0.50);
        var p95 = Percentile(completed, 0.95);
        var p99 = Percentile(completed, 0.99);
        var latest = window.Count > 0 ? window[^1].DurationMs : 0;
        var latestOutcome = window.Count > 0 ? window[^1].Outcome : ActionOutcome.Normal;
        var latestDeviation = latestOutcome == ActionOutcome.Timeout ? 1 : (latest - def.StandardMs) / def.StandardMs;

        var trend = ComputeTrend(completed, def.StandardMs, options);
        var gaps = window.Where(x => x.GapBeforeMs is not null).Select(x => (double)x.GapBeforeMs!.Value).ToArray();
        var (gapTrend, _) = ComputeSlope(gaps, 0);
        var precision = new ActionTimingPrecision(
            def.TimeSource == ActionTimeSource.SourceTs ? ActionTimingRecord.SourceDeviceTs : ActionTimingRecord.SourceSampleTs,
            def.TimeSource == ActionTimeSource.SourceTs ? 0 : def.NominalPollIntervalMs,
            def.TimeSource == ActionTimeSource.SourceTs ? ActionTimingConfidence.Exact : ActionTimingConfidence.BoundedByPolling);

        return new ActionTimingStats(
            def.Id, def.Name, def.Category, def.Sequence,
            def.StandardMs, def.WarningMs, def.TimeoutMs, def.WindowSize,
            window.Count, mean, min, max, stdDev, p50, p95, p99,
            def.StandardMs > 0 ? (mean - def.StandardMs) / def.StandardMs : 0,
            latest, latestDeviation,
            warningCount, timeoutCount, abortedCount,
            BuildHistogram(completed, def, options.HistogramBuckets),
            trend, precision,
            gaps.Length > 0 ? gaps.Average() : null,
            gaps.Length >= options.MinTrendSamples ? gapTrend : null);
    }

    /// <summary>发现五类异常：动作速度异常、逐渐变慢、等待增加、传感器响应延迟、工序间异常空闲。</summary>
    public static IReadOnlyList<ActionAnomaly> DetectAnomalies(
        ActionDefinition def,
        ActionTimingStats stats,
        IReadOnlyList<ActionTimingRecord> allRecords,
        long nowTs,
        ActionTimingOptions options)
    {
        var result = new List<ActionAnomaly>();
        var window = Window(allRecords, def.WindowSize);
        var completed = window.Where(x => x.Outcome is ActionOutcome.Normal or ActionOutcome.Warning).ToArray();
        // 最近一次有效结果：废弃样本（坏质量/仿真）不得盖掉前一次超时或超预警事实。
        var last = window.LastOrDefault(x => x.Outcome != ActionOutcome.Aborted);

        // 单次明显超差：传感器类归因为信号响应延迟，其余归因为动作速度异常。
        if (last is not null && last.DurationMs > def.WarningMs)
        {
            var isSensor = def.Category == ActionTimingCategory.Sensor;
            var isTimeout = last.Outcome == ActionOutcome.Timeout;
            var pct = (last.DurationMs - def.StandardMs) / def.StandardMs * 100;
            result.Add(new ActionAnomaly(
                isSensor ? ActionAnomalyKinds.SensorDelay : ActionAnomalyKinds.SpeedAnomaly,
                isTimeout ? ActionAnomaly.SeverityCritical : ActionAnomaly.SeverityWarning,
                def.Id, def.Name, last.EndTs,
                isSensor ? $"{def.Name} 传感器响应延迟" : $"{def.Name} 速度异常",
                $"本次 {last.DurationMs:F0}ms，标准 {def.StandardMs:F0}ms，偏差 {pct:+0.0;-0.0;0}%",
                ActionAnomaly.BasisObserved,
                last.DurationMs, def.StandardMs, pct,
                isSensor ? def.EndCondition.TagId : null));
        }

        // 分布尾部超差：单次未超预警，但 P95/P99 已越过阈值，说明稳定性在恶化。
        if (completed.Length >= Math.Max(10, options.MinTrendSamples / 2))
        {
            if (stats.P95Ms > def.WarningMs && (last is null || last.DurationMs <= def.WarningMs))
            {
                var pct = (stats.P95Ms - def.StandardMs) / def.StandardMs * 100;
                result.Add(new ActionAnomaly(
                    def.Category == ActionTimingCategory.Sensor ? ActionAnomalyKinds.SensorDelay : ActionAnomalyKinds.SpeedAnomaly,
                    stats.P99Ms > def.TimeoutMs ? ActionAnomaly.SeverityCritical : ActionAnomaly.SeverityWarning,
                    def.Id, def.Name, last?.EndTs ?? nowTs,
                    $"{def.Name} 耗时分布尾部超差",
                    $"P95 {stats.P95Ms:F0}ms、P99 {stats.P99Ms:F0}ms，预警 {def.WarningMs:F0}ms，超时 {def.TimeoutMs:F0}ms",
                    ActionAnomaly.BasisObserved, stats.P95Ms, def.StandardMs, pct));
            }
        }

        if (stats.Trend.Degrading)
        {
            var pct = (stats.Trend.SegmentMeansMs[^1] - stats.Trend.SegmentMeansMs[0]) /
                      Math.Max(1, stats.Trend.SegmentMeansMs[0]) * 100;
            result.Add(new ActionAnomaly(
                ActionAnomalyKinds.Degrading,
                stats.Trend.SlopePctPer100OfStandard >= options.TrendSlopePctPer100 * 2
                    ? ActionAnomaly.SeverityCritical : ActionAnomaly.SeverityWarning,
                def.Id, def.Name, last?.EndTs ?? nowTs,
                $"{def.Name} 动作逐渐变慢",
                $"窗口均值 {stats.MeanMs:F0}ms，趋势 +{stats.Trend.SlopePctPer100OfStandard:F1}%/100次，首尾段变化 {pct:+0.0;-0.0;0}%",
                ActionAnomaly.BasisTrend,
                stats.Trend.SegmentMeansMs[^1], stats.Trend.SegmentMeansMs[0], pct));
        }

        var gaps = window.Where(x => x.GapBeforeMs is not null).ToArray();
        if (gaps.Length >= options.MinTrendSamples)
        {
            var gapValues = gaps.Select(x => (double)x.GapBeforeMs!.Value).ToArray();
            var (slopePer100, _) = ComputeSlope(gapValues, 0);
            var segments = SegmentMeans(gapValues, options.TrendBuckets);
            if (slopePer100 >= options.WaitingSlopeMsPer100 &&
                segments.Count > 1 && segments[^1] > segments[0] * 1.05)
            {
                result.Add(new ActionAnomaly(
                    ActionAnomalyKinds.WaitingIncrease,
                    ActionAnomaly.SeverityWarning,
                    def.Id, def.Name, last?.EndTs ?? nowTs,
                    $"{def.Name} 前序等待时间增加",
                    $"相邻工序间隔趋势 +{slopePer100:F0}ms/100次，最近段均值 {segments[^1]:F0}ms",
                    ActionAnomaly.BasisTrend,
                    segments[^1], segments[0],
                    (segments[^1] - segments[0]) / Math.Max(1, segments[0]) * 100));
            }
        }

        if (def.IdleGapThresholdMs > 0)
        {
            var idle = gaps.LastOrDefault(x => x.GapBeforeMs!.Value > def.IdleGapThresholdMs);
            if (idle is not null)
            {
                result.Add(new ActionAnomaly(
                    ActionAnomalyKinds.IdleGap,
                    ActionAnomaly.SeverityWarning,
                    def.Id, def.Name, idle.StartTs,
                    $"{idle.PreviousActionId ?? "前序工序"} → {def.Name} 出现异常空闲",
                    $"间隔 {idle.GapBeforeMs:F0}ms，阈值 {def.IdleGapThresholdMs}ms",
                    ActionAnomaly.BasisObserved,
                    idle.GapBeforeMs, def.IdleGapThresholdMs,
                    (idle.GapBeforeMs!.Value - def.IdleGapThresholdMs) / Math.Max(1, def.IdleGapThresholdMs) * 100,
                    RelatedActionId: idle.PreviousActionId));
            }
        }

        return result;
    }

    public static double Percentile(IReadOnlyList<double> sortedValues, double probability)
    {
        if (sortedValues.Count == 0) return 0;
        var sorted = sortedValues.OrderBy(x => x).ToArray();
        if (sorted.Length == 1) return sorted[0];
        var pos = (sorted.Length - 1) * probability;
        var lo = (int)Math.Floor(pos);
        var hi = (int)Math.Ceiling(pos);
        return sorted[lo] + (sorted[hi] - sorted[lo]) * (pos - lo);
    }

    private static ActionTrend ComputeTrend(IReadOnlyList<double> values, double standardMs, ActionTimingOptions options)
    {
        var segments = SegmentMeans(values, options.TrendBuckets);
        var (slopePer100, _) = ComputeSlope(values, 0);
        var slopePct = standardMs > 0 ? slopePer100 / standardMs * 100 : 0;
        var degrading = values.Count >= options.MinTrendSamples &&
                        slopePct >= options.TrendSlopePctPer100 &&
                        segments.Count > 1 && segments[^1] > segments[0] * 1.03;
        var note = values.Count < options.MinTrendSamples
            ? $"样本不足 {options.MinTrendSamples} 次，不出趋势结论"
            : degrading
                ? $"线性趋势 +{slopePct:F1}%/100次（阈值 +{options.TrendSlopePctPer100:F1}%）"
                : $"线性趋势 {slopePct:+0.0;-0.0;0}%/100次，未触发逐渐变慢判定";
        return new ActionTrend(segments, slopePer100, slopePct, degrading, note);
    }

    /// <summary>最小二乘线性回归，x 为动作序号，返回每 100 次动作的斜率与截距。</summary>
    private static (double SlopePer100, double Intercept) ComputeSlope(IReadOnlyList<double> values, double offset)
    {
        if (values.Count < 2) return (0, values.Count == 1 ? values[0] + offset : 0);
        var n = values.Count;
        var meanX = (n - 1) / 2.0;
        var meanY = values.Average();
        double num = 0, den = 0;
        for (var i = 0; i < n; i++)
        {
            num += (i - meanX) * (values[i] + offset - meanY);
            den += (i - meanX) * (i - meanX);
        }
        var slope = den > 0 ? num / den : 0;
        return (slope * 100, meanY - slope * meanX - offset);
    }

    private static IReadOnlyList<double> SegmentMeans(IReadOnlyList<double> values, int bucketCount)
    {
        if (values.Count == 0) return [];
        var count = Math.Min(Math.Max(1, bucketCount), values.Count);
        var result = new List<double>(count);
        for (var b = 0; b < count; b++)
        {
            var from = b * values.Count / count;
            var to = (b + 1) * values.Count / count;
            var slice = values.Skip(from).Take(Math.Max(1, to - from)).ToArray();
            result.Add(slice.Length > 0 ? slice.Average() : 0);
        }
        return result;
    }

    private static IReadOnlyList<ActionHistogramBucket> BuildHistogram(
        IReadOnlyList<double> values, ActionDefinition def, int bucketCount)
    {
        var count = Math.Max(2, bucketCount);
        if (values.Count == 0)
            return [new ActionHistogramBucket(0, def.StandardMs, 0)];

        var from = Math.Min(values.Min(), def.StandardMs * 0.5);
        var to = Math.Max(values.Max(), def.WarningMs * 1.2);
        if (to <= from) to = from + 1;
        var step = (to - from) / count;
        var buckets = Enumerable.Range(0, count)
            .Select(i => new ActionHistogramBucket(from + i * step, from + (i + 1) * step, 0))
            .ToArray();
        foreach (var v in values)
        {
            var index = Math.Min(count - 1, Math.Max(0, (int)Math.Floor((v - from) / step)));
            buckets[index] = buckets[index] with { Count = buckets[index].Count + 1 };
        }
        return buckets;
    }
}
