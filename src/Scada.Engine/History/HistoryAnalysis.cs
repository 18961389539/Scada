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
        int maxIntervals = MaxQualityIntervals)
    {
        if (to <= from) return [];
        return series.Select(item => AnalyzeTag(item, from, to, maxIntervals)).ToList();
    }

    private static HistoryTagAnalysis AnalyzeTag(HistorySeries series, long from, long to, int maxIntervals)
    {
        var points = series.Points.Where(p => p.Ts >= from && p.Ts <= to).OrderBy(p => p.Ts).ToList();
        var span = to - from;
        if (points.Count == 0)
        {
            return new HistoryTagAnalysis(series.TagId, 0, 0, span, 0, 0, null, null, null, 0, [], false);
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
