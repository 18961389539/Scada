using System.Globalization;

namespace Scada.Engine.LineTakt;

/// <summary>
/// 节拍周期分析（跨班次/跨日/跨月）。按工厂时区把时间范围切分为互不重叠的闭区间时间桶，
/// 每个桶复用 <see cref="LineTaktMath.Analyze"/> 的同一套过滤、去重与统计口径。
/// </summary>
public static class LineTaktPeriodMath
{
    private const long DayMs = 86_400_000L;

    private sealed record Bucket(string Key, string Label, long From, long To);

    public static LineTaktPeriodReport Analyze(
        IReadOnlyList<StationDefinition> definitions,
        IReadOnlyList<StationCycleSample> samples,
        long? from,
        long? to,
        string? granularity,
        string? timeZoneId,
        IReadOnlyList<LineTaktShiftDefinition>? shifts,
        long generatedTs,
        LineTaktOptions options)
    {
        var g = LineTaktGranularity.Normalize(granularity);
        if (!LineTaktGranularity.IsValid(g))
            throw new ArgumentException("分析粒度必须为 shift、day 或 month", nameof(granularity));
        var zone = ResolveZone(timeZoneId);
        var overall = LineTaktMath.Analyze(definitions, samples, from, to, generatedTs, options);
        var usedShifts = g == LineTaktGranularity.Shift ? ResolveShifts(shifts) : [];
        var buckets = BuildBuckets(g, overall.From, overall.To, zone, usedShifts, Math.Max(1, options.MaxPeriodBuckets));

        var inRange = LineTaktMath.FilterByRange(samples, overall.From, overall.To)
            .OrderBy(s => s.Ts).ToArray();
        var slices = new List<LineTaktPeriodSlice>(buckets.Count);
        var assigned = 0;
        foreach (var bucket in buckets)
        {
            var sliceSamples = SliceSorted(inRange, bucket.From, bucket.To);
            var report = LineTaktMath.Analyze(definitions, sliceSamples, bucket.From, bucket.To, generatedTs, options);
            assigned += report.TotalSamples;
            slices.Add(ToSlice(bucket, report));
        }

        var unassigned = Math.Max(0, overall.TotalSamples - assigned);
        return new LineTaktPeriodReport(
            overall.From, overall.To, generatedTs, g, zone.Id, usedShifts, overall, slices, unassigned,
            $"按工厂时区分桶（{zone.Id}）；日/月按本地零点切分，班次按开始日归属并支持跨零点；每个样本只归入一个时间桶，桶内统计与总体分析共用同一时间范围过滤与重复样本识别口径。");
    }

    public static TimeZoneInfo ResolveZone(string? timeZoneId)
    {
        if (string.IsNullOrWhiteSpace(timeZoneId)) return TimeZoneInfo.Local;
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            throw new ArgumentException($"时区名称无法识别：{timeZoneId}", nameof(timeZoneId));
        }
    }

    private static IReadOnlyList<LineTaktShiftDefinition> ResolveShifts(IReadOnlyList<LineTaktShiftDefinition>? shifts)
    {
        var list = shifts is { Count: > 0 } ? shifts : LineTaktShiftDefinition.Defaults();
        var errors = list.Select(x => x.Validate()).Where(x => x.Length > 0).ToArray();
        if (errors.Length > 0) throw new ArgumentException(string.Join("；", errors));
        var enabled = list.Where(x => x.Enabled).ToArray();
        if (enabled.Select(x => x.Id).Distinct(StringComparer.Ordinal).Count() != enabled.Length)
            throw new ArgumentException("班次编号不能重复");
        return list;
    }

    private static List<Bucket> BuildBuckets(
        string granularity, long from, long to, TimeZoneInfo zone,
        IReadOnlyList<LineTaktShiftDefinition> shifts, int maxBuckets)
    {
        var buckets = new List<Bucket>();
        var localFrom = LocalDate(from, zone);
        var localTo = LocalDate(to, zone);

        void Add(string key, string label, long start, long end)
        {
            if (end <= start) return;
            var a = Math.Max(start, from);
            var b = Math.Min(end - 1, to);
            if (a > b) return;
            buckets.Add(new Bucket(key, label, a, b));
            if (buckets.Count > maxBuckets)
                throw new ArgumentException($"周期数量超过上限 {maxBuckets}，请缩小时间范围或改用更粗粒度");
        }

        switch (granularity)
        {
            case LineTaktGranularity.Day:
                for (var date = localFrom; date <= localTo; date = date.AddDays(1))
                {
                    var start = LocalToUnix(date, zone);
                    var end = LocalToUnix(date.AddDays(1), zone);
                    if (end <= start) end = start + DayMs;
                    Add($"day:{date:yyyy-MM-dd}", date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), start, end);
                }
                break;

            case LineTaktGranularity.Month:
                var firstMonth = new DateTime(localFrom.Year, localFrom.Month, 1);
                var lastMonth = new DateTime(localTo.Year, localTo.Month, 1);
                for (var month = firstMonth; month <= lastMonth; month = month.AddMonths(1))
                {
                    var start = LocalToUnix(month, zone);
                    var end = LocalToUnix(month.AddMonths(1), zone);
                    if (end <= start) end = start + DayMs;
                    Add($"month:{month:yyyy-MM}", month.ToString("yyyy-MM", CultureInfo.InvariantCulture), start, end);
                }
                break;

            case LineTaktGranularity.Shift:
                // 从 from 前一天开始展开，覆盖跨零点且开始于前一天的班次。
                for (var date = localFrom.AddDays(-1); date <= localTo; date = date.AddDays(1))
                {
                    var dow = (int)date.DayOfWeek; // 0=Sun，与 ProductionShift 位掩码一致
                    foreach (var shift in shifts.Where(x => x.Enabled && (x.Days & (1 << dow)) != 0))
                    {
                        var startLocal = date.AddMinutes(shift.StartMinute);
                        var endLocal = shift.EndMinute > shift.StartMinute
                            ? date.AddMinutes(shift.EndMinute)
                            : date.AddDays(1).AddMinutes(shift.EndMinute);
                        var start = LocalToUnix(startLocal, zone);
                        var end = LocalToUnix(endLocal, zone);
                        Add($"shift:{date:yyyy-MM-dd}:{shift.Id}",
                            $"{date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)} {shift.Name}", start, end);
                    }
                }
                buckets.Sort((a, b) => a.From.CompareTo(b.From));
                break;
        }
        return buckets;
    }

    private static LineTaktPeriodSlice ToSlice(Bucket bucket, LineTaktReport report)
    {
        var withData = report.Stats.Where(s => s.SampleCount > 0).ToArray();
        return new LineTaktPeriodSlice(
            bucket.Key, bucket.Label, bucket.From, bucket.To,
            report.TotalSamples, report.RejectedSamples, report.DuplicateSamples, report.ConflictingDuplicateGroups,
            withData.Length > 0 ? withData.Max(s => s.MeanCycleMs) : null,
            withData.Length > 0 ? withData.Max(s => s.P95CycleMs) : null,
            withData.Length > 0 ? withData.Max(s => s.MeanOccupiedCycleMs) : null,
            report.Bottleneck.ConstraintStationId, report.Bottleneck.ConstraintStationName,
            report.Stats.Select(s => new LineTaktPeriodStation(
                s.StationId, s.Name, s.SampleCount, s.MeanCycleMs, s.P95CycleMs, s.MeanOccupiedCycleMs, s.Judgement)).ToArray());
    }

    private static DateTime LocalDate(long ts, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(ts), zone).DateTime.Date;

    private static long LocalToUnix(DateTime local, TimeZoneInfo zone)
    {
        var unspecified = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        return new DateTimeOffset(unspecified, zone.GetUtcOffset(unspecified)).ToUnixTimeMilliseconds();
    }

    private static ArraySegment<StationCycleSample> SliceSorted(StationCycleSample[] sortedByTs, long from, long to)
    {
        var lo = LowerBound(sortedByTs, from);
        var hi = UpperBound(sortedByTs, to);
        return new ArraySegment<StationCycleSample>(sortedByTs, lo, Math.Max(0, hi - lo));
    }

    private static int LowerBound(StationCycleSample[] sorted, long ts)
    {
        int lo = 0, hi = sorted.Length;
        while (lo < hi)
        {
            var mid = lo + (hi - lo) / 2;
            if (sorted[mid].Ts < ts) lo = mid + 1; else hi = mid;
        }
        return lo;
    }

    private static int UpperBound(StationCycleSample[] sorted, long ts)
    {
        int lo = 0, hi = sorted.Length;
        while (lo < hi)
        {
            var mid = lo + (hi - lo) / 2;
            if (sorted[mid].Ts <= ts) lo = mid + 1; else hi = mid;
        }
        return lo;
    }
}