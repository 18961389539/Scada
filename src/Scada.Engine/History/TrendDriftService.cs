using Microsoft.EntityFrameworkCore;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Data;

namespace Scada.Engine.History;

public sealed record TrendBaselineBatch(string BatchNumber, int Samples, double Mean, double StdDev, long From, long To);
public sealed record TrendDriftTag(int TagId, int BaselineSamples, double? BaselineMean, double? BaselineStdDev, int BaselineBatches,
    double? RecentMean, double? RecentSlopePerHour, double? RecentMaxRatePerMinute, double? ZScore, long SustainedOutMs,
    IReadOnlyList<TrendBaselineBatch> Batches);
public sealed record TrendAdvisory(int TagId, string Code, string Level, string Summary, IReadOnlyDictionary<string, double> Evidence,
    long From, long To);
public sealed record TrendDriftReport(long From, long To, int BaselineHours, int RecentHours, IReadOnlyList<TrendDriftTag> Tags,
    IReadOnlyList<TrendAdvisory> Advisories);
public sealed record TrendDriftValidationWindow(long From, long To, int Advisories, int ConfirmedByAlarm, int Unconfirmed);
public sealed record TrendDriftValidationReport(int Windows, int Advisories, int ConfirmedByAlarm, int Unconfirmed,
    double? PotentialFalsePositiveRate, string Note, IReadOnlyList<TrendDriftValidationWindow> Items);

public sealed class TrendDriftService(HistoryQueryService history, IDbContextFactory<RuntimeDbContext> runtimeFactory)
{
    public const int MinBaselineSamples = 20;
    public const long MinSustainedMs = 10 * 60_000;

    public async Task<TrendDriftReport> AnalyzeAsync(IReadOnlyCollection<int> tagIds, long from, long to, int baselineHours,
        int recentHours, int minSamples, CancellationToken ct)
    {
        baselineHours = Math.Clamp(baselineHours, 1, 24 * 14);
        recentHours = Math.Clamp(recentHours, 1, 24 * 7);
        minSamples = Math.Clamp(minSamples, 5, 1000);
        var baselineFrom = from - baselineHours * 3_600_000L;
        var raw = await history.QueryRawExactAsync(tagIds, baselineFrom, to, ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var batches = await runtime.ProductionBatches.AsNoTracking()
            .Where(row => row.StartedTs <= to && (row.EndedTs == null || row.EndedTs >= baselineFrom))
            .OrderBy(row => row.StartedTs).ToListAsync(ct);
        var tags = new List<TrendDriftTag>();
        var advisories = new List<TrendAdvisory>();
        foreach (var series in raw)
        {
            var points = series.Points.Where(point => point.Quality == TagQuality.Good && !point.Simulated)
                .OrderBy(point => point.Ts).ToList();
            var baselinePoints = points.Where(point => point.Ts < from).ToList();
            var recentPoints = points.Where(point => point.Ts >= from).ToList();
            var batchBaselines = new List<TrendBaselineBatch>();
            foreach (var batch in batches)
            {
                var end = Math.Min(batch.EndedTs ?? to, from);
                if (end <= batch.StartedTs) continue;
                var batchPoints = baselinePoints.Where(point => point.Ts >= batch.StartedTs && point.Ts <= end).ToList();
                if (batchPoints.Count < 5) continue;
                var stats = Stats(batchPoints);
                batchBaselines.Add(new TrendBaselineBatch(batch.BatchNumber, batchPoints.Count, stats.Mean, stats.StdDev,
                    batch.StartedTs, end));
            }
            double? baselineMean, baselineStd;
            var baselineSamples = baselinePoints.Count;
            if (batchBaselines.Count >= 2)
            {
                var means = batchBaselines.Select(batch => batch.Mean).ToList();
                baselineMean = means.Average();
                var between = Math.Sqrt(means.Sum(mean => (mean - baselineMean.Value) * (mean - baselineMean.Value)) / means.Count);
                var within = Math.Sqrt(batchBaselines.Average(batch => batch.StdDev * batch.StdDev));
                baselineStd = Math.Max(between, within);
            }
            else if (baselinePoints.Count >= minSamples)
            {
                var stats = Stats(baselinePoints);
                baselineMean = stats.Mean;
                baselineStd = stats.StdDev;
            }
            else
            {
                baselineMean = null;
                baselineStd = null;
            }
            var recentStats = recentPoints.Count > 0 ? Stats(recentPoints) : ((double Mean, double StdDev)?)null;
            var recentMean = recentStats?.Mean;
            var slope = SlopePerHour(recentPoints);
            var maxRate = MaxRatePerMinute(recentPoints);
            var sustained = baselineMean is double mean && baselineStd is double std ? SustainedOutMs(recentPoints, mean, std, to) : 0;
            var z = baselineMean is double baseMean && baselineStd is double baseStd && baseStd > 1e-9 && recentMean is double recent
                ? (recent - baseMean) / baseStd
                : (double?)null;
            tags.Add(new TrendDriftTag(series.TagId, baselineSamples, Round(baselineMean), Round(baselineStd), batchBaselines.Count,
                Round(recentMean), Round(slope), Round(maxRate), Round(z), sustained, batchBaselines));
            if (baselineMean is not double rootMean || baselineStd is not double rootStd || rootStd <= 1e-9
                || recentPoints.Count < 10 || sustained < MinSustainedMs || z is not double score || Math.Abs(score) < 2) continue;
            if (slope is double slopeValue && Math.Sign(slopeValue) != Math.Sign(recentMean!.Value - rootMean)) continue;
            var evidence = new Dictionary<string, double>
            {
                ["baselineMean"] = Math.Round(rootMean, 4),
                ["baselineStdDev"] = Math.Round(rootStd, 4),
                ["recentMean"] = Math.Round(recentMean!.Value, 4),
                ["zScore"] = Math.Round(score, 4),
                ["sustainedMinutes"] = Math.Round(sustained / 60_000d, 1),
                ["slopePerHour"] = Math.Round(slope ?? 0, 4),
                ["maxRatePerMinute"] = Math.Round(maxRate ?? 0, 4)
            };
            advisories.Add(new TrendAdvisory(series.TagId, "baselineDeviation", "Observation",
                $"近 {recentHours} 小时均值偏离同工况基线 {Math.Round(Math.Abs(score), 2)}σ，持续 {Math.Round(sustained / 60_000d, 1)} 分钟",
                evidence, from, to));
        }
        return new TrendDriftReport(from, to, baselineHours, recentHours, tags, advisories);
    }

    public async Task<TrendDriftValidationReport> ValidateAsync(IReadOnlyCollection<int> tagIds, long from, long to,
        int baselineHours, int recentHours, int minSamples, CancellationToken ct)
    {
        recentHours = Math.Clamp(recentHours, 1, 24 * 7);
        var step = recentHours * 3_600_000L;
        var items = new List<TrendDriftValidationWindow>();
        var total = 0;
        var confirmed = 0;
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        for (var start = from; start + step <= to; start += step)
        {
            var report = await AnalyzeAsync(tagIds, start, start + step, baselineHours, recentHours, minSamples, ct);
            var alarms = await runtime.AlarmEvents.AsNoTracking()
                .Where(row => row.StartTs >= start && row.StartTs <= start + step && row.TagId != null
                    && tagIds.Contains(row.TagId.Value))
                .Select(row => row.TagId!.Value).Distinct().ToListAsync(ct);
            var hit = report.Advisories.Count(advisory => alarms.Contains(advisory.TagId));
            total += report.Advisories.Count;
            confirmed += hit;
            items.Add(new TrendDriftValidationWindow(start, start + step, report.Advisories.Count, hit,
                report.Advisories.Count - hit));
        }
        var unconfirmed = total - confirmed;
        return new TrendDriftValidationReport(items.Count, total, confirmed, unconfirmed,
            total > 0 ? Math.Round(unconfirmed / (double)total, 4) : null,
            "未关联报警数只是待人工复核的疑似误报，不等于已确认误报；阈值需结合现场标注后再转正。", items);
    }

    private static (double Mean, double StdDev) Stats(IReadOnlyList<HistoryPoint> points)
    {
        var mean = points.Average(point => point.Value);
        var variance = points.Sum(point => (point.Value - mean) * (point.Value - mean)) / points.Count;
        return (mean, Math.Sqrt(variance));
    }

    private static double? SlopePerHour(IReadOnlyList<HistoryPoint> points)
    {
        if (points.Count < 2) return null;
        var averageTs = points.Average(point => (double)point.Ts);
        var averageValue = points.Average(point => point.Value);
        var denominator = points.Sum(point => (point.Ts - averageTs) * (point.Ts - averageTs));
        return denominator <= 0 ? null : points.Sum(point => (point.Ts - averageTs) * (point.Value - averageValue)) / denominator * 3_600_000;
    }

    private static double? MaxRatePerMinute(IReadOnlyList<HistoryPoint> points)
    {
        double? max = null;
        for (var index = 1; index < points.Count; index++)
        {
            var minutes = (points[index].Ts - points[index - 1].Ts) / 60_000d;
            if (minutes <= 0) continue;
            var rate = Math.Abs(points[index].Value - points[index - 1].Value) / minutes;
            max = max is double current ? Math.Max(current, rate) : rate;
        }
        return max;
    }

    private static long SustainedOutMs(IReadOnlyList<HistoryPoint> points, double mean, double std, long to)
    {
        long best = 0, start = 0;
        var tracking = false;
        foreach (var point in points)
        {
            var outside = Math.Abs(point.Value - mean) > 2 * std;
            if (outside && !tracking) { tracking = true; start = point.Ts; }
            if (!outside && tracking) { best = Math.Max(best, point.Ts - start); tracking = false; }
        }
        if (tracking && points.Count > 0) best = Math.Max(best, to - start);
        return best;
    }

    private static double? Round(double? value) => value is double number ? Math.Round(number, 4) : null;
}