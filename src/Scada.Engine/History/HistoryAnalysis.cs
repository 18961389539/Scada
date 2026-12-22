using Scada.Core.Enums;
using Scada.Core.Models;

namespace Scada.Engine.History;

// 历史区间分析：采样值按“保持到下一次采样”处理，只有非仿真的 Good 质量进入时间加权均值/积分/极值和可用时间，
// 仿真时长单独列出；其余质量单独形成区间，便于现场区分“没有数据”和“数据不可信”。仿真缺口仍由调用方用 HistoryGapKind.Simulated 标注。
public static class HistoryAnalysis
{
    public const int MaxQualityIntervals = 2000;

    public static IReadOnlyList<HistoryTagAnalysis> Analyze(
        IReadOnlyList<HistorySeries> series,
        long from,
        long to,
        int maxIntervals = MaxQualityIntervals,
        IReadOnlyList<HistoryGap>? gaps = null,
        IReadOnlyList<HistoryHoldEvidence>? holds = null)
    {
        if (to <= from) return [];
        return series.Select(item => AnalyzeTag(item, from, to, maxIntervals, gaps, holds)).ToList();
    }

    private static HistoryTagAnalysis AnalyzeTag(HistorySeries series, long from, long to, int maxIntervals,
        IReadOnlyList<HistoryGap>? gaps = null, IReadOnlyList<HistoryHoldEvidence>? holds = null)
    {
        var points = series.Points.Where(p => p.Ts >= from && p.Ts <= to).OrderBy(p => p.Ts).ToList();
        var span = to - from;
        if (points.Count == 0)
        {
            // 仅变化归档在区间内可能没有任何新采样：由保持证据折算有效覆盖，而不是当作完全无数据。
            var held = holds?.Where(h => h.TagId == series.TagId && h.To > h.From).ToList();
            if (held is null || held.Count == 0)
                return new HistoryTagAnalysis(series.TagId, 0, 0, span, 0, 0, null, null, null, 0, [], false);
            var heldMs = held.Sum(h => h.To - h.From);
            var heldWeighted = held.Sum(h => h.Value * (h.To - h.From));
            return new HistoryTagAnalysis(series.TagId, 0, 0, span, heldMs, Math.Round(heldMs * 100d / span, 2),
                heldMs == 0 ? null : Math.Round(heldWeighted / heldMs, 4),
                Math.Round(held.Min(h => h.Value), 4), Math.Round(held.Max(h => h.Value), 4),
                Math.Round(heldWeighted / 3_600_000d, 4), [], false);
        }

        var intervals = new List<HistoryQualityInterval>();
        var weighted = 0d;
        var goodMs = 0L;
        var goodSamples = 0;
        var simulatedMs = 0L;
        double? min = null;
        double? max = null;
        var goodPoints = new List<HistoryPoint>();

        for (var i = 0; i < points.Count; i++)
        {
            var point = points[i];
            var end = i + 1 < points.Count ? points[i + 1].Ts : to;
            var duration = end - point.Ts;
            if (duration <= 0) continue;

            if (intervals.Count > 0 && intervals[^1].Quality == point.Quality && intervals[^1].Simulated == point.Simulated && intervals[^1].To == point.Ts)
            {
                intervals[^1] = intervals[^1] with { To = end };
            }
            else
            {
                intervals.Add(new HistoryQualityInterval(point.Quality, point.Ts, end, point.Simulated));
            }

            if (point.Simulated)
            {
                simulatedMs += duration;
                continue;
            }
            if (point.Quality != TagQuality.Good) continue;
            weighted += point.Value * duration;
            goodMs += duration;
            goodSamples++;
            goodPoints.Add(point);
            min = min is double lo ? Math.Min(lo, point.Value) : point.Value;
            max = max is double hi ? Math.Max(hi, point.Value) : point.Value;
        }

        // 失联、拒收、暂存丢弃与缺失区间不是有效保持时间：从有效时长/积分中扣除，避免恒定值把断线算成有效覆盖。
        if (gaps is { Count: > 0 } && goodMs > 0)
        {
            var windows = MergeWindows(gaps
                .Where(gap => (gap.TagId is null || gap.TagId == series.TagId)
                    && gap.RecoveryStatus != HistoryGapRecoveryStatus.Completed
                    && gap.Kind is HistoryGapKind.Disconnected or HistoryGapKind.DeviceOffline or HistoryGapKind.Rejected
                        or HistoryGapKind.SampleRejected or HistoryGapKind.SpoolDropped or HistoryGapKind.DatabaseFailure
                        or HistoryGapKind.Missing or HistoryGapKind.Quarantined)
                .Select(gap => (Math.Max(gap.From, from), Math.Min(gap.To, to)))
                .Where(pair => pair.Item2 > pair.Item1));
            var holdPoints = points.Where(p => p.Quality == TagQuality.Good && !p.Simulated).OrderBy(p => p.Ts).ToList();
            foreach (var (start, end) in windows)
            {
                var length = Math.Min(end, to) - Math.Max(start, from);
                if (length <= 0 || goodMs <= 0) continue;
                var held = holdPoints.LastOrDefault(p => p.Ts <= start) ?? holdPoints.FirstOrDefault();
                var deduct = Math.Min(length, goodMs);
                goodMs -= deduct;
                if (held is not null) weighted -= held.Value * deduct;
            }
        }

        double? stdDev = null, slopePerHour = null, maxRatePerMinute = null;
        if (goodPoints.Count > 1)
        {
            var mean = goodPoints.Average(point => point.Value);
            stdDev = Math.Sqrt(goodPoints.Sum(point => (point.Value - mean) * (point.Value - mean)) / goodPoints.Count);
            var averageTs = goodPoints.Average(point => (double)point.Ts);
            var denominator = goodPoints.Sum(point => (point.Ts - averageTs) * (point.Ts - averageTs));
            if (denominator > 0)
                slopePerHour = goodPoints.Sum(point => (point.Ts - averageTs) * (point.Value - mean)) / denominator * 3_600_000;
            for (var i = 1; i < goodPoints.Count; i++)
            {
                var minutes = (goodPoints[i].Ts - goodPoints[i - 1].Ts) / 60_000d;
                if (minutes <= 0) continue;
                var rate = Math.Abs(goodPoints[i].Value - goodPoints[i - 1].Value) / minutes;
                maxRatePerMinute = maxRatePerMinute is double rateMax ? Math.Max(rateMax, rate) : rate;
            }
        }

        var truncated = intervals.Count > maxIntervals;
        if (truncated) intervals = intervals.Take(maxIntervals).ToList();

        return new HistoryTagAnalysis(
            series.TagId,
            points.Count,
            goodSamples,
            span,
            goodMs,
            Math.Round(goodMs * 100d / span, 2),
            goodMs == 0 ? null : Math.Round(weighted / goodMs, 4),
            min is double minValue ? Math.Round(minValue, 4) : null,
            max is double maxValue ? Math.Round(maxValue, 4) : null,
            Math.Round(weighted / 3_600_000d, 4),
            intervals,
            truncated,
            simulatedMs,
            stdDev is double sd ? Math.Round(sd, 4) : null,
            slopePerHour is double slope ? Math.Round(slope, 4) : null,
            maxRatePerMinute is double rateValue ? Math.Round(rateValue, 4) : null);
    }
    private static List<(long From, long To)> MergeWindows(IEnumerable<(long From, long To)> windows)
    {
        var ordered = windows.OrderBy(x => x.From).ThenBy(x => x.To).ToList();
        var merged = new List<(long From, long To)>();
        foreach (var window in ordered)
        {
            if (merged.Count > 0 && window.From <= merged[^1].To)
                merged[^1] = (merged[^1].From, Math.Max(merged[^1].To, window.To));
            else merged.Add(window);
        }
        return merged;
    }

    // 官方越限时长：只统计非仿真 Good 保持段，口径与均值/可用时间一致。
    public static (long BelowMs, long AboveMs) OfficialLimitDurations(IReadOnlyList<HistoryPoint> points, long to, double? lowerLimit, double? upperLimit)
    {
        long below = 0, above = 0;
        for (var i = 0; i < points.Count; i++)
        {
            var point = points[i];
            if (point.Quality != TagQuality.Good || point.Simulated) continue;
            var end = i + 1 < points.Count ? points[i + 1].Ts : to;
            var duration = Math.Max(0, end - point.Ts);
            if (lowerLimit is double low && point.Value < low) below += duration;
            if (upperLimit is double high && point.Value > high) above += duration;
        }
        return (below, above);
    }
}
