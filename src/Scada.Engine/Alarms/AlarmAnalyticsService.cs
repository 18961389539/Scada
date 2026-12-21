using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data;
using Scada.Engine.Calculations;

namespace Scada.Engine.Alarms;

public sealed record AlarmTrendPoint(long Ts, int Total, int Annunciated, int Info, int Warning, int Critical);

// 分析结果 + 数据来源说明：DetailFrom 之后用原始明细（抖动/洪水/关联/中位数等），之前用预聚合（只有计数、均值类指标）。
// MatchedTotal/LoadedRows 描述明细窗口：条件总数超过单次读取上限时，统计只覆盖最近的 LoadedRows 条。
public sealed record AlarmAnalyticsReport(
    AlarmAnalyticsResult Kpi, long DetailFrom, bool UsedRollups, bool Truncated,
    int MatchedTotal, int LoadedRows,
    IReadOnlyList<AlarmRateBucket> Rate10, IReadOnlyList<AlarmSuggestion> Suggestions, AlarmAnalyticsThresholds Thresholds);

public sealed record AlarmEventPage(int Total, int Returned, bool Partial, IReadOnlyList<AlarmSample> Items);

// 可下推到数据库的过滤条件：区域可见性/区域选择先收敛为测点与设备集合，等级/规则/类别直接下推。
// TagIds/DeviceIds 为 null 表示不做可见性限制；非 null 时：有测点按测点集合、无测点有设备按设备集合、
// 都没有的系统报警按 IncludeSystem。这样“先截最近 N 条再在内存里过滤”不会让其他区域占满读取额度。
public sealed record AlarmSampleFilter(
    int[]? TagIds, int[]? DeviceIds, bool IncludeSystem,
    int[]? Levels = null, int[]? Rules = null, int[]? Categories = null)
{
    public static readonly AlarmSampleFilter All = new(null, null, true);

    public IQueryable<AlarmEvent> Apply(IQueryable<AlarmEvent> q)
    {
        if (TagIds is not null || DeviceIds is not null)
        {
            var tags = TagIds ?? [];
            var devices = DeviceIds ?? [];
            q = q.Where(x =>
                (x.TagId != null && tags.Contains(x.TagId.Value)) ||
                (x.TagId == null && x.DeviceId != null && devices.Contains(x.DeviceId.Value)) ||
                (x.TagId == null && x.DeviceId == null && IncludeSystem));
        }
        if (Levels is { Length: > 0 }) { var levels = Levels; q = q.Where(x => levels.Contains((int)x.Level)); }
        if (Rules is { Length: > 0 }) { var rules = Rules; q = q.Where(x => x.RuleId != null && rules.Contains(x.RuleId.Value)); }
        if (Categories is { Length: > 0 }) { var categories = Categories; q = q.Where(x => categories.Contains((int)x.Category)); }
        return q;
    }
}

// 事件复盘：保留原始时间线（按开始时间、编号稳定排序，不合成/不改写事件），按设备把相邻报警聚合为报警群，
// 用群内首发事件（FirstOut/FirstUp/最早应报警）与同设备趋势解释报警群；报警活动时间线原样返回。
public sealed record AlarmTimelineEvent(
    int Id, int? RuleId, int? TagId, int? DeviceId, int? GatewayId, AlarmLevel Level, AlarmCategory Category,
    long StartTs, long? EndTs, long? AckTs, string? AckUser, bool Shelved, bool Suppressed, bool Chattering,
    bool FirstOut, bool FirstUp, double Value, string Message, string Source, bool Simulated);
public sealed record AlarmTimelineActivity(long Id, int AlarmEventId, long Ts, string? User, string Action, string? Note);
public sealed record AlarmDeviceTrendBucket(long StartTs, int Total, int Annunciated, int Critical, int Warning);
public sealed record AlarmReviewCluster(
    string Key, int? DeviceId, string? DeviceName, long StartTs, long EndTs, int Count, int Annunciated,
    int Critical, int Warning, int Info, AlarmTimelineEvent? FirstOut, IReadOnlyList<int> EventIds,
    IReadOnlyList<AlarmDeviceTrendBucket> DeviceTrend);
public sealed record AlarmReviewResult(
    long From, long To, int Total, int Loaded, bool Truncated,
    IReadOnlyList<AlarmTimelineEvent> Timeline, IReadOnlyList<AlarmTimelineActivity> Activities,
    IReadOnlyList<AlarmReviewCluster> Clusters);

public sealed record AlarmVerifyRange(long From, long To, int Total, int Annunciated, int Critical, int Fleeting, int ChatterEpisodes);
public sealed record AlarmVerifyResult(int RuleId, AlarmVerifyRange Before, AlarmVerifyRange After);

// 报警统计分析服务：取数（原始明细 + 预聚合）、阈值配置、下钻明细。include 由调用方提供，包含区域授权、区域/等级/规则过滤。
public sealed class AlarmAnalyticsService(IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtime, IOptions<ScadaSettings> options)
{
    public const long DayMs = 86_400_000L;
    private readonly ScadaSettings _settings = options.Value;

    public TimeZoneInfo Zone => CalcJobEngine.ResolveZone(_settings.ShiftTimeZone);

    public AlarmAnalyticsThresholds Defaults() => new()
    {
        FloodStartPer10Min = Math.Max(_settings.AlarmFloodThreshold, 1),
        FloodEndPer10Min = Math.Max(1, Math.Min(Math.Max(_settings.AlarmFloodThreshold, 1), Math.Max(1, _settings.AlarmFloodThreshold / 2))),
        ChatterCount = Math.Max(_settings.AlarmChatterCount, 2),
        ChatterWindowSec = Math.Max(_settings.AlarmChatterWindowSec, 1),
        StandingHours = Math.Max(_settings.AlarmStandingHours, 1),
        StaleHours = Math.Max(_settings.AlarmStandingHours, 1)
    };

    public async Task<(AlarmAnalyticsThresholds Thresholds, long Revision)> GetThresholdsAsync(CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var row = await db.AlarmAnalyticsConfigs.AsNoTracking().FirstOrDefaultAsync(x => x.Id == 1, ct);
        return (Parse(row?.ThresholdsJson), row?.Revision ?? 0);
    }

    public AlarmAnalyticsThresholds Parse(string? json) => ThresholdsJson.Parse(json, Defaults(), t => t.Validate());

    public static string Serialize(AlarmAnalyticsThresholds thresholds) => ThresholdsJson.Serialize(thresholds);

    public long DayStart(long ts) => ZoneTime.DayStart(ts, Zone);

    public long NextDay(long dayStart) => ZoneTime.NextDay(dayStart, Zone);

    public long FloorHour(long ts) => ZoneTime.FloorHour(ts, Zone);

    private static IQueryable<AlarmSample> Project(IQueryable<AlarmEvent> q) =>
        q.Select(e => new AlarmSample(e.Id, e.RuleId, e.TagId, e.DeviceId, e.GatewayId, e.Level, e.StartTs, e.EndTs, e.AckTs, e.AckUser, e.Shelved, e.Suppressed, e.Chattering, e.Message, e.Category, e.Simulated));

    // 开始于 [from,to) 的报警 + 开始更早、在 from 时仍活动的报警（驻留/抑制时长需要）。
    // filter 先下推到数据库，再按 include 兜底；返回区间内符合条件总数，便于上层区分“总数”和“已读取条数”。
    public async Task<(List<AlarmSample> Samples, bool Truncated, int MatchedTotal)> LoadSamplesAsync(
        long from, long to, Func<AlarmSample, bool> include, CancellationToken ct,
        bool includeSimulated = false, AlarmSampleFilter? filter = null)
    {
        var max = Math.Max(1000, _settings.AlarmAnalyticsMaxRows);
        await using var db = await runtime.CreateDbContextAsync(ct);
        IQueryable<AlarmEvent> Base() => filter is null
            ? includeSimulated ? db.AlarmEvents.AsNoTracking() : db.AlarmEvents.AsNoTracking().Where(x => !x.Simulated)
            : filter.Apply(includeSimulated ? db.AlarmEvents.AsNoTracking() : db.AlarmEvents.AsNoTracking().Where(x => !x.Simulated));
        var window = Base().Where(x => x.StartTs >= from && x.StartTs < to);
        var inWindow = await Project(window.OrderByDescending(x => x.StartTs).ThenByDescending(x => x.Id)).Take(max + 1).ToListAsync(ct);
        var truncated = inWindow.Count > max;
        if (truncated) inWindow.RemoveAt(inWindow.Count - 1);
        var matched = truncated ? await window.CountAsync(ct) : inWindow.Count;
        // 遗留行同样按稳定键排序；超出单次上限的旧数据由 CountCarriedAsync 给出明确范围，不在这里静默混入截断结果。
        var carried = await Project(Base().Where(x => x.StartTs < from && (x.EndTs == null || x.EndTs > from))
            .OrderBy(x => x.StartTs).ThenBy(x => x.Id)).Take(50_000).ToListAsync(ct);
        var all = inWindow.Concat(carried).Where(include).OrderBy(x => x.StartTs).ThenBy(x => x.Id).ToList();
        return (all, truncated, matched);
    }

    public const int CarriedBatchSize = 2000;
    // 仅在无法把过滤谓词下推（filter 为空、只能内存 include）时生效的读取上限；下推路径精确计数、不截断。
    public const int CarriedReadCap = 50_000;

    public async Task<AlarmCarriedOverInfo> CountCarriedAsync(long from, Func<AlarmSample, bool> include, CancellationToken ct,
        AlarmSampleFilter? filter = null, int? maxRows = null)
    {
        await using var db = await runtime.CreateDbContextAsync(ct);
        IQueryable<AlarmEvent> Base()
        {
            var q = db.AlarmEvents.AsNoTracking().Where(x => !x.Simulated && x.StartTs < from && (x.EndTs == null || x.EndTs > from));
            return filter is null ? q : filter.Apply(q);
        }
        // 权限/区域/等级/规则/类别已由 filter 下推为数据库条件：直接 COUNT，不再把 5 万行拉进内存。
        if (filter is not null) return new AlarmCarriedOverInfo(await Base().CountAsync(ct), false, 0, null, null);

        // 旧调用只给了内存谓词：按 (StartTs, Id) 稳定键分批读取，最多扫描 cap 条；截断时给出实际覆盖的开始时间范围。
        var cap = Math.Max(1, maxRows ?? CarriedReadCap);
        var matched = 0; var scanned = 0; var truncated = false;
        long? rangeFrom = null, rangeTo = null; long? lastTs = null; int lastId = 0;
        while (true)
        {
            var take = Math.Min(CarriedBatchSize, cap + 1 - scanned);
            if (take <= 0) break;
            IQueryable<AlarmEvent> q = Base().OrderBy(x => x.StartTs).ThenBy(x => x.Id);
            if (lastTs is long ts) { var cursorTs = ts; var cursorId = lastId; q = q.Where(x => x.StartTs > cursorTs || (x.StartTs == cursorTs && x.Id > cursorId)); }
            var page = await Project(q.Take(take)).ToListAsync(ct);
            if (page.Count == 0) break;
            foreach (var row in page)
            {
                if (scanned >= cap) { truncated = true; break; }
                if (include(row)) matched++;
                rangeFrom = rangeFrom is null ? row.StartTs : Math.Min(rangeFrom.Value, row.StartTs);
                rangeTo = rangeTo is null ? row.StartTs : Math.Max(rangeTo.Value, row.StartTs);
                scanned++;
            }
            if (truncated || page.Count < take) break;
            lastTs = page[^1].StartTs; lastId = page[^1].Id;
        }
        return new AlarmCarriedOverInfo(matched, truncated, scanned, truncated ? rangeFrom : null, truncated ? rangeTo : null);
    }

    public async Task<List<ShelveInterval>> LoadShelvesAsync(long from, long asOf, Func<AlarmSample, bool> include, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var rows = await db.AlarmShelves.AsNoTracking().Where(x => x.StartTs < asOf && (x.ClearedTs ?? x.UntilTs) > from)
            .Join(db.AlarmRules.AsNoTracking(), s => s.RuleId, r => r.Id, (s, r) => new { s.RuleId, s.StartTs, s.UntilTs, s.ClearedTs, r.TagId, r.Level, r.Category, Name = r.Message })
            .ToListAsync(ct);
        return rows.Where(x => include(new AlarmSample(0, x.RuleId, x.TagId, null, null, x.Level, x.StartTs, null, null, null, true, false, false, x.Name ?? "", x.Category)))
            .Select(x => new ShelveInterval(x.RuleId, x.StartTs, Math.Min(x.ClearedTs ?? x.UntilTs, x.UntilTs))).ToList();
    }

    public async Task<Dictionary<int, AlarmRuleConfig>> LoadRulesAsync(CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.AlarmRules.AsNoTracking().ToDictionaryAsync(r => r.Id, r => new AlarmRuleConfig(r.Id, r.Message ?? r.Key, r.Level, r.DelaySec, r.OffDelaySec, r.RecoverDeadband), ct);
    }

    public static AlarmSample FromRollup(AlarmRollup r) => new(0, r.RuleId, r.TagId, r.DeviceId, r.GatewayId, r.Level, r.BucketTs, null, null, null, false, false, false, r.Message, r.Category);

    public async Task<long?> WatermarkAsync(CancellationToken ct)
    {
        await using var db = await runtime.CreateDbContextAsync(ct);
        return (await db.AlarmRollupStates.AsNoTracking().FirstOrDefaultAsync(x => x.Id == 1, ct))?.WatermarkTs;
    }

    // 区间 [from,to) 的预聚合行（小时粒度优先；超出小时保留期的部分用日粒度）；预聚合尚未覆盖的部分用原始数据现算。
    public async Task<List<AlarmRollup>> RollupRowsAsync(long from, long to, Func<AlarmSample, bool> include, AlarmAnalyticsThresholds th, long now, CancellationToken ct, AlarmSampleFilter? filter = null)
    {
        var rows = new List<AlarmRollup>();
        if (to <= from) return rows;
        var watermark = await WatermarkAsync(ct) ?? from;
        var rolledTo = Math.Clamp(FloorHour(watermark), from, to);
        await using var db = await runtime.CreateDbContextAsync(ct);
        if (rolledTo > from)
        {
            // 中间的完整本地日用日行（行数少），首尾不足一天的部分用小时行；小时行超出保留期时整日用日行。
            var firstDay = DayStart(from);
            if (firstDay < from) firstDay = NextDay(firstDay);
            var lastDay = firstDay;
            while (NextDay(lastDay) <= rolledTo) lastDay = NextDay(lastDay);
            var hourlyKept = FloorHour(now - _settings.AlarmRollupHourlyRetentionDays * DayMs) + AlarmAnalytics.HourMs;
            async Task Hourly(long a, long b)
            {
                if (b <= a) return;
                if (a < hourlyKept)
                {
                    var d0 = DayStart(a);
                    rows.AddRange(await db.AlarmRollups.AsNoTracking().Where(x => x.Granularity == AlarmRollup.Day && x.BucketTs >= d0 && x.BucketTs < b).ToListAsync(ct));
                    return;
                }
                var h0 = FloorHour(a);
                rows.AddRange(await db.AlarmRollups.AsNoTracking().Where(x => x.Granularity == AlarmRollup.Hour && x.BucketTs >= h0 && x.BucketTs < b).ToListAsync(ct));
            }
            if (lastDay > firstDay)
            {
                await Hourly(from, firstDay);
                rows.AddRange(await db.AlarmRollups.AsNoTracking().Where(x => x.Granularity == AlarmRollup.Day && x.BucketTs >= firstDay && x.BucketTs < lastDay).ToListAsync(ct));
                await Hourly(lastDay, rolledTo);
            }
            else await Hourly(from, rolledTo);
        }
        if (rolledTo < to)
        {
            var (samples, _, _) = await LoadSamplesAsync(rolledTo, to, include, ct, filter: filter);
            rows.AddRange(AlarmAnalytics.Rollup(samples, rolledTo, to, AlarmRollup.Hour, FloorHour, th));
        }
        return rows.Where(r => include(FromRollup(r))).ToList();
    }

    public async Task<AlarmAnalyticsReport> AnalyzeAsync(long from, long to, Func<AlarmSample, bool> include, long now,
        AlarmAnalyticsThresholds? thresholds = null, CancellationToken ct = default, AlarmSampleFilter? filter = null)
    {
        var th = thresholds ?? (await GetThresholdsAsync(ct)).Thresholds;
        if (to <= from) to = from + 1;
        var rawMax = Math.Max(1, _settings.AlarmAnalyticsRawMaxDays) * DayMs;
        var detailFrom = to - from > rawMax ? FloorHour(to - rawMax) : from;
        var (samples, truncated, matchedTotal) = await LoadSamplesAsync(detailFrom, to, include, ct, filter: filter);
        var shelves = await LoadShelvesAsync(from, Math.Min(to, now), include, ct);
        // 长区间：明细部分的坏分子不截断，与预聚合按源合并后再取 Top N（否则明细中排名靠后、预聚合中很多的源会漏算）。
        var detailTh = th;
        if (detailFrom > from) { detailTh = th.Clone(); detailTh.TopN = int.MaxValue; }
        var kpi = AlarmAnalytics.Analyze(samples, shelves, detailFrom, to, now, detailTh);
        var usedRollups = false;
        if (detailFrom > from)
        {
            usedRollups = true;
            var rollups = await RollupRowsAsync(from, detailFrom, include, th, now, ct, filter);
            kpi = Merge(kpi, rollups, from, to, now, th, shelves);
        }
        // “上班遗留”按整个统计期起点计算，不受明细窗口影响；filter 非空时精确 COUNT 下推，否则稳定分批读取并标注截断范围。
        var carried = await CountCarriedAsync(from, include, ct, filter);
        kpi = kpi with { CarriedOver = carried.Count, CarriedOverInfo = carried };
        var rules = await LoadRulesAsync(ct);
        var suggestions = AlarmAnalytics.Suggest(kpi, samples, rules, th);
        var rate10 = AlarmAnalytics.Buckets10(samples, detailFrom, to);
        var loadedRows = samples.Count(x => x.StartTs >= detailFrom && x.StartTs < to);
        return new AlarmAnalyticsReport(kpi, detailFrom, usedRollups, truncated, matchedTotal, loadedRows, rate10, suggestions, th);
    }

    // 长区间：把预聚合覆盖的较早部分并入计数/比例/均值类指标；峰值、洪水、中位数、抖动/关联只来自明细窗口。
    public static AlarmAnalyticsResult Merge(AlarmAnalyticsResult detail, IReadOnlyList<AlarmRollup> rollups, long from, long to, long now, AlarmAnalyticsThresholds th, IReadOnlyList<ShelveInterval> shelves)
    {
        var hours = (to - from) / (double)AlarmAnalytics.HourMs;
        var total = detail.Total + rollups.Sum(r => r.Count);
        var ann = detail.Annunciated + rollups.Sum(r => r.Annunciated);
        var positions = detail.OperatorPositions;
        var per10 = ann / ((to - from) / (double)AlarmAnalytics.Bucket10) / positions;
        double R(double v, int d = 2) => Math.Round(v, d, MidpointRounding.AwayFromZero);
        var ackCount = detail.AckCount + rollups.Sum(r => r.AckCount);
        var ackSum = (detail.AvgAckSec ?? 0) * detail.AckCount + rollups.Sum(r => r.AckSumMs) / 1000d;
        var clearCount = detail.ClearCount + rollups.Sum(r => r.ClearCount);
        var clearSum = (detail.AvgClearSec ?? 0) * detail.ClearCount + rollups.Sum(r => r.ClearSumMs) / 1000d;
        var annTotal = Math.Max(1, ann);
        var priority = detail.Priority.Select(p =>
        {
            var c = p.Count + rollups.Where(r => r.Level.ToString() == p.Level).Sum(r => r.Annunciated);
            return p with { Count = c, Percent = R(ann == 0 ? 0 : c * 100d / annTotal) };
        }).ToList();
        // Top N：明细中的坏分子 + 预聚合计数按源合并后重新排序。
        var bySource = new Dictionary<string, (AlarmBadActor Actor, int Count, int Ann, int Fleeting)>(StringComparer.Ordinal);
        foreach (var r in rollups)
        {
            var key = r.Source;
            var actor = bySource.TryGetValue(key, out var e) ? e.Actor : new AlarmBadActor(r.Source, r.RuleId, r.TagId, r.DeviceId, r.Message, r.Level.ToString(), 0, 0, 0, 0, 0, 0);
            bySource[key] = (actor, (e.Actor is null ? 0 : e.Count) + r.Count, (e.Actor is null ? 0 : e.Ann) + r.Annunciated, (e.Actor is null ? 0 : e.Fleeting) + r.Fleeting);
        }
        var merged = new List<AlarmBadActor>();
        foreach (var t in detail.Top)
        {
            var extra = bySource.Remove(t.Source, out var e) ? e : default;
            merged.Add(t with { Count = t.Count + extra.Count, Annunciated = t.Annunciated + extra.Ann, Fleeting = t.Fleeting + extra.Fleeting });
        }
        merged.AddRange(bySource.Values.Select(v => v.Actor with { Count = v.Count, Annunciated = v.Ann, Fleeting = v.Fleeting }));
        double cumulative = 0; var allCount = Math.Max(1, total);
        var top = merged.OrderByDescending(x => x.Count).ThenBy(x => x.Message, StringComparer.Ordinal).Take(th.TopN)
            .Select(x => { var pct = x.Count * 100d / allCount; cumulative += pct; return x with { Percent = R(pct), CumulativePercent = R(cumulative) }; }).ToList();
        var asOf = Math.Min(to, now);
        long Overlap(long a0, long a1) => Math.Max(0, Math.Min(a1, asOf) - Math.Max(a0, from));
        var shelveCount = shelves.Count(x => x.StartTs < asOf && x.EndTs > from);
        var shelvedHours = R(shelves.Sum(x => Overlap(x.StartTs, x.EndTs)) / (double)AlarmAnalytics.HourMs);
        var shelvedByRule = shelves.Where(x => x.StartTs < asOf && x.EndTs > from).GroupBy(x => x.RuleId)
            .Select(g => new AlarmShelveStat(g.Key, g.Count(), R(g.Sum(x => Overlap(x.StartTs, x.EndTs)) / (double)AlarmAnalytics.HourMs)))
            .OrderByDescending(x => x.Hours).ThenBy(x => x.RuleId).ToList();
        return detail with
        {
            From = from, Hours = R(hours, 3),
            Total = total, Annunciated = ann,
            Shelved = detail.Shelved + rollups.Sum(r => r.Shelved), Suppressed = detail.Suppressed + rollups.Sum(r => r.Suppressed), Chattering = detail.Chattering + rollups.Sum(r => r.Chattering),
            PerOperator10Min = R(per10, 3), PerOperatorHour = R(ann / hours / positions), PerOperatorDay = R(ann / hours * 24 / positions), Rating = AlarmAnalytics.RateRating(per10, th),
            AckCount = ackCount, AvgAckSec = ackCount == 0 ? null : R(ackSum / ackCount, 1),
            ClearCount = clearCount, AvgClearSec = clearCount == 0 ? null : R(clearSum / clearCount, 1),
            Priority = priority, Top = top,
            FleetingTotal = detail.FleetingTotal + rollups.Sum(r => r.Fleeting),
            ShelveCount = shelveCount, ShelvedHours = shelvedHours, ShelvedByRule = shelvedByRule
        };
    }

    // 趋势：≤ 2 天按小时，否则按本地日。原始明细可覆盖时直接现算，否则用预聚合。
    public async Task<(string Granularity, List<AlarmTrendPoint> Points)> TrendAsync(long from, long to, Func<AlarmSample, bool> include, long now,
        CancellationToken ct = default, AlarmSampleFilter? filter = null)
    {
        if (to <= from) to = from + 1;
        var hourly = to - from <= 2 * DayMs;
        Func<long, long> bucketOf = hourly ? FloorHour : DayStart;
        var th = (await GetThresholdsAsync(ct)).Thresholds;
        List<AlarmRollup> rows;
        if (to - from <= Math.Max(1, _settings.AlarmAnalyticsRawMaxDays) * DayMs)
        {
            var (samples, _, _) = await LoadSamplesAsync(from, to, include, ct, filter: filter);
            rows = AlarmAnalytics.Rollup(samples, from, to, hourly ? AlarmRollup.Hour : AlarmRollup.Day, bucketOf, th);
        }
        else rows = await RollupRowsAsync(from, to, include, th, now, ct, filter);
        var points = new List<AlarmTrendPoint>();
        var grouped = rows.GroupBy(r => bucketOf(r.BucketTs)).ToDictionary(g => g.Key, g => g.ToList());
        for (var b = bucketOf(from); b < to && points.Count < 2000; b = hourly ? b + AlarmAnalytics.HourMs : NextDay(b))
        {
            var g = grouped.GetValueOrDefault(b) ?? [];
            points.Add(new AlarmTrendPoint(b, g.Sum(r => r.Count), g.Sum(r => r.Annunciated),
                g.Where(r => r.Level == AlarmLevel.Info).Sum(r => r.Annunciated), g.Where(r => r.Level == AlarmLevel.Warning).Sum(r => r.Annunciated), g.Where(r => r.Level == AlarmLevel.Critical).Sum(r => r.Annunciated)));
        }
        return (hourly ? "hour" : "day", points);
    }

    // 下钻：开始于 [from,to) 的报警明细，可按报警源、种类（annunciated/fleeting/chattering/shelved/suppressed）过滤；
    // ids 指定时只取这些报警（跨时间窗，用于查看开始于区间之前的遗留报警）。
    public async Task<AlarmEventPage> EventsAsync(long from, long to, Func<AlarmSample, bool> include, string? source, string? kind,
        IReadOnlyCollection<int>? ids, int limit, CancellationToken ct = default, bool includeSimulated = false, AlarmSampleFilter? filter = null)
    {
        var th = (await GetThresholdsAsync(ct)).Thresholds;
        await using var db = await runtime.CreateDbContextAsync(ct);
        var q = db.AlarmEvents.AsNoTracking();
        if (ids is { Count: > 0 }) q = q.Where(x => ids.Contains(x.Id));
        else q = q.Where(x => x.StartTs >= from && x.StartTs < to);
        if (!includeSimulated) q = q.Where(x => !x.Simulated);
        if (filter is not null) q = filter.Apply(q);
        if (!string.IsNullOrEmpty(source)) q = ApplySource(q, source);
        q = kind switch
        {
            "annunciated" => q.Where(x => !x.Shelved && !x.Suppressed && !x.Chattering),
            "fleeting" => q.Where(x => x.EndTs != null && x.EndTs.Value - x.StartTs <= th.FleetingSec * 1000L
                && (x.AckTs == null || x.AckTs >= x.EndTs)),
            "chattering" => q.Where(x => x.Chattering),
            "shelved" => q.Where(x => x.Shelved),
            "suppressed" => q.Where(x => x.Suppressed),
            _ => q
        };
        var matched = filter is not null ? await q.CountAsync(ct) : -1;
        // 有可下推过滤时只按展示上限读取；历史调用方依赖 include 在内存中过滤，保留原来的读取上限语义。
        var take = filter is not null ? Math.Clamp(limit, 1, 2000) : Math.Max(1000, _settings.AlarmAnalyticsMaxRows);
        var rows = await Project(q.OrderByDescending(x => x.StartTs).ThenByDescending(x => x.Id)).Take(take).ToListAsync(ct);
        var list = rows.Where(include).ToList();
        var total = filter is not null ? Math.Max(matched, list.Count) : list.Count;
        var items = list.Take(Math.Clamp(limit, 1, 2000)).ToList();
        return new AlarmEventPage(total, items.Count, total > items.Count, items);
    }

    // 报警源键（r1/t2/d3/g4/m:消息）解析为数据库条件；无法解析时不返回任何行。
    private static IQueryable<AlarmEvent> ApplySource(IQueryable<AlarmEvent> q, string source)
    {
        if (source.Length > 1 && int.TryParse(source[1..], out var id))
        {
            return source[0] switch
            {
                'r' => q.Where(x => x.RuleId == id),
                't' => q.Where(x => x.TagId == id),
                'd' => q.Where(x => x.DeviceId == id),
                'g' => q.Where(x => x.GatewayId == id),
                _ => q.Where(x => false)
            };
        }
        if (source.StartsWith("m:", StringComparison.Ordinal))
        {
            var text = source[2..];
            var prefix = text.Length > 100 ? text[..100] : text;
            return q.Where(x => x.RuleId == null && x.TagId == null && x.DeviceId == null && x.GatewayId == null
                && x.Message.StartsWith(prefix));
        }
        return q.Where(x => false);
    }

    // 事件复盘：原始时间线 + 原始活动时间线 + 报警群（同设备按间隔切分，首发事件与同设备趋势解释）。
    public async Task<AlarmReviewResult> ReviewAsync(long from, long to, Func<AlarmSample, bool> include, long now,
        CancellationToken ct = default, AlarmSampleFilter? filter = null, bool includeSimulated = false,
        int gapMinutes = 5, int? bucketMinutes = null)
    {
        if (to <= from) to = from + 1;
        var max = Math.Max(1000, _settings.AlarmAnalyticsMaxRows);
        await using var runtimeDb = await runtime.CreateDbContextAsync(ct);
        IQueryable<AlarmEvent> Base() => includeSimulated ? runtimeDb.AlarmEvents.AsNoTracking() : runtimeDb.AlarmEvents.AsNoTracking().Where(x => !x.Simulated);
        var q = Base().Where(x => x.StartTs >= from && x.StartTs < to);
        if (filter is not null) q = filter.Apply(q);
        var total = await q.CountAsync(ct);
        var rows = await q.OrderBy(x => x.StartTs).ThenBy(x => x.Id).Take(max + 1).ToListAsync(ct);
        var truncated = rows.Count > max;
        if (truncated) rows.RemoveAt(rows.Count - 1);
        var timeline = rows.Where(x => include(AlarmSample.From(x))).Select(x => new AlarmTimelineEvent(
            x.Id, x.RuleId, x.TagId, x.DeviceId, x.GatewayId, x.Level, x.Category, x.StartTs, x.EndTs, x.AckTs, x.AckUser,
            x.Shelved, x.Suppressed, x.Chattering, x.FirstOut, x.FirstUp, x.Value, x.Message,
            AlarmSample.SourceOf(x.RuleId, x.TagId, x.DeviceId, x.GatewayId, x.Message), x.Simulated)).ToList();

        var ids = timeline.Select(x => x.Id).ToList();
        var activities = ids.Count == 0
            ? []
            : (await runtimeDb.AlarmActivities.AsNoTracking().Where(x => ids.Contains(x.AlarmEventId)).ToListAsync(ct))
                .OrderBy(x => x.Ts).ThenBy(x => x.Id)
                .Select(x => new AlarmTimelineActivity(x.Id, x.AlarmEventId, x.Ts, x.User, x.Action, x.Note)).ToList();

        var deviceIds = timeline.Where(x => x.DeviceId is not null).Select(x => x.DeviceId!.Value).Distinct().ToList();
        Dictionary<int, string> names;
        if (deviceIds.Count == 0) names = [];
        else
        {
            await using var configDb = await factory.CreateDbContextAsync(ct);
            names = await configDb.Devices.AsNoTracking().Where(x => deviceIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        }

        var gapMs = Math.Clamp(gapMinutes, 1, 120) * 60_000L;
        var bucketsByDevice = timeline.Where(x => x.DeviceId is not null).GroupBy(x => x.DeviceId!.Value)
            .ToDictionary(g => g.Key, g => BuildDeviceTrend(g.ToList(), from, to, bucketMinutes));
        var clusters = new List<AlarmReviewCluster>();
        foreach (var group in timeline.GroupBy(x => x.DeviceId).OrderBy(g => g.Min(x => x.StartTs)).ThenBy(g => g.Key ?? int.MaxValue))
        {
            var list = group.OrderBy(x => x.StartTs).ThenBy(x => x.Id).ToList();
            var start = 0;
            for (var i = 1; i <= list.Count; i++)
            {
                if (i < list.Count && list[i].StartTs - list[i - 1].StartTs <= gapMs) continue;
                var slice = list.GetRange(start, i - start);
                clusters.Add(BuildCluster(slice, group.Key, group.Key is int id && names.TryGetValue(id, out var name) ? name : null,
                    group.Key is int d && bucketsByDevice.TryGetValue(d, out var trend) ? trend : []));
                start = i;
            }
        }
        return new AlarmReviewResult(from, to, total, timeline.Count, truncated, timeline, activities, clusters);
    }

    private static AlarmReviewCluster BuildCluster(IReadOnlyList<AlarmTimelineEvent> slice, int? deviceId, string? deviceName,
        IReadOnlyList<AlarmDeviceTrendBucket> trend)
    {
        var first = slice.FirstOrDefault(x => x.FirstOut) ?? slice.FirstOrDefault(x => x.FirstUp)
            ?? slice.FirstOrDefault(x => !x.Shelved && !x.Suppressed && !x.Chattering) ?? slice[0];
        var annunciated = slice.Count(x => !x.Shelved && !x.Suppressed && !x.Chattering);
        return new AlarmReviewCluster(
            $"{deviceId?.ToString() ?? "sys"}:{slice[0].StartTs}:{slice[0].Id}",
            deviceId, deviceName, slice[0].StartTs, slice.Max(x => x.EndTs ?? x.StartTs),
            slice.Count, annunciated, slice.Count(x => x.Level == AlarmLevel.Critical),
            slice.Count(x => x.Level == AlarmLevel.Warning), slice.Count(x => x.Level == AlarmLevel.Info),
            first, slice.Select(x => x.Id).ToList(), trend);
    }

    private static List<AlarmDeviceTrendBucket> BuildDeviceTrend(IReadOnlyList<AlarmTimelineEvent> events, long from, long to, int? bucketMinutes)
    {
        var span = to - from;
        var bucketMs = bucketMinutes is > 0 ? Math.Clamp(bucketMinutes.Value, 1, 1440) * 60_000L
            : span <= 3_600_000L ? 60_000L
            : span <= 12 * 3_600_000L ? 5 * 60_000L
            : span <= 2 * DayMs ? 3_600_000L
            : DayMs;
        var counts = events.GroupBy(e => (e.StartTs / bucketMs) * bucketMs)
            .ToDictionary(g => g.Key, g => new { Total = g.Count(), Ann = g.Count(x => !x.Shelved && !x.Suppressed && !x.Chattering), Critical = g.Count(x => x.Level == AlarmLevel.Critical), Warning = g.Count(x => x.Level == AlarmLevel.Warning) });
        var buckets = new List<AlarmDeviceTrendBucket>();
        for (var b = (from / bucketMs) * bucketMs; b < to && buckets.Count < 2000; b += bucketMs)
        {
            if (counts.TryGetValue(b, out var c))
                buckets.Add(new AlarmDeviceTrendBucket(b, c.Total, c.Ann, c.Critical, c.Warning));
            else buckets.Add(new AlarmDeviceTrendBucket(b, 0, 0, 0, 0));
        }
        return buckets;
    }

    // 治理效果验证：同一规则、同一区域与筛选条件，比较两个等长时段的抖动次数与严重报警是否仍正常报出。
    public async Task<AlarmVerifyResult> VerifyRuleAsync(int ruleId, long beforeFrom, long beforeTo, long afterFrom, long afterTo,
        Func<AlarmSample, bool> include, CancellationToken ct = default, AlarmSampleFilter? filter = null)
    {
        var th = (await GetThresholdsAsync(ct)).Thresholds;
        async Task<AlarmVerifyRange> Window(long from, long to)
        {
            await using var db = await runtime.CreateDbContextAsync(ct);
            var q = db.AlarmEvents.AsNoTracking()
                .Where(x => !x.Simulated && x.RuleId == ruleId && x.StartTs >= from && x.StartTs < to);
            if (filter is not null) q = filter.Apply(q);
            var rows = (await Project(q.OrderBy(x => x.StartTs).ThenBy(x => x.Id)).ToListAsync(ct)).Where(include).ToList();
            var (episodes, _) = AlarmAnalytics.ChatterEpisodes(rows.Select(x => x.StartTs).ToList(), th.ChatterCount, th.ChatterWindowSec * 1000L);
            return new AlarmVerifyRange(from, to, rows.Count, rows.Count(x => x.Annunciated),
                rows.Count(x => x.Annunciated && x.Level == AlarmLevel.Critical),
                rows.Count(x => AlarmAnalytics.IsFleeting(x, th)), episodes);
        }
        return new AlarmVerifyResult(ruleId, await Window(beforeFrom, beforeTo), await Window(afterFrom, afterTo));
    }
}

// 报警预聚合后台任务：每 AlarmRollupIntervalSec 秒汇总到最近整点；首次回补 AlarmRollupBackfillDays 天；每轮重算最近
// AlarmRollupRecomputeHours 小时（迟到的确认/恢复）；按保留期清理。备机不运行。
public sealed class AlarmRollupService(IServiceProvider services, IDbContextFactory<RuntimeDbContext> factory, IOptions<ScadaSettings> options, ILogger<AlarmRollupService> logger) : BackgroundService
{
    private readonly ScadaSettings _settings = options.Value;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<int> RunOnceAsync(long now, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try { return await RunCoreAsync(now, ct); }
        finally { _gate.Release(); }
    }

    private async Task<int> RunCoreAsync(long now, CancellationToken ct)
    {
        var analytics = services.GetRequiredService<AlarmAnalyticsService>();
        var th = (await analytics.GetThresholdsAsync(ct)).Thresholds;
        await using var db = await factory.CreateDbContextAsync(ct);
        var state = await db.AlarmRollupStates.FirstOrDefaultAsync(x => x.Id == 1, ct);
        if (state is null) { state = new AlarmRollupState { Id = 1 }; db.AlarmRollupStates.Add(state); }
        var closed = analytics.FloorHour(now);
        long start;
        if (state.WatermarkTs is long w) start = Math.Max(0, w - Math.Max(1, _settings.AlarmRollupRecomputeHours) * AlarmAnalytics.HourMs);
        else
        {
            var earliest = await db.AlarmEvents.AsNoTracking().MinAsync(x => (long?)x.StartTs, ct) ?? closed;
            start = Math.Max(earliest, closed - Math.Max(1, _settings.AlarmRollupBackfillDays) * AlarmAnalyticsService.DayMs);
        }
        if (state.RebuildFromTs is long rebuild) start = Math.Min(start, rebuild);
        var hourCut = closed - Math.Max(1, _settings.AlarmRollupHourlyRetentionDays) * AlarmAnalyticsService.DayMs;
        var dayCut = closed - Math.Max(1, _settings.AlarmRollupDailyRetentionDays) * AlarmAnalyticsService.DayMs;
        start = Math.Max(start, dayCut);
        var written = 0;
        // 按本地日处理：重算该日内到 closed 为止的小时行与日行（日行含当天已结束的部分小时）。
        for (var day = analytics.DayStart(start); day < closed; day = analytics.NextDay(day))
        {
            ct.ThrowIfCancellationRequested();
            var dayEnd = Math.Min(analytics.NextDay(day), closed);
            var hourFrom = Math.Max(day, analytics.FloorHour(start));
            var samples = await db.AlarmEvents.AsNoTracking().Where(x => x.StartTs >= day && x.StartTs < dayEnd && !x.Simulated)
                .Select(e => new AlarmSample(e.Id, e.RuleId, e.TagId, e.DeviceId, e.GatewayId, e.Level, e.StartTs, e.EndTs, e.AckTs, e.AckUser, e.Shelved, e.Suppressed, e.Chattering, e.Message, e.Category, e.Simulated))
                .ToListAsync(ct);
            // 超出小时保留期的日子只生成日行（回补很久以前的数据时避免写入随即被清理的小时行）。
            var hourly = dayEnd <= hourCut ? [] : AlarmAnalytics.Rollup(samples, hourFrom, dayEnd, AlarmRollup.Hour, analytics.FloorHour, th);
            var daily = AlarmAnalytics.Rollup(samples, day, dayEnd, AlarmRollup.Day, _ => day, th);
            await db.AlarmRollups.Where(x => x.Granularity == AlarmRollup.Hour && x.BucketTs >= hourFrom && x.BucketTs < dayEnd).ExecuteDeleteAsync(ct);
            await db.AlarmRollups.Where(x => x.Granularity == AlarmRollup.Day && x.BucketTs == day).ExecuteDeleteAsync(ct);
            db.AlarmRollups.AddRange(hourly); db.AlarmRollups.AddRange(daily);
            written += hourly.Count + daily.Count;
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
            db.Attach(state);
        }
        // 保留期清理：小时行早于 hourCut、日行早于 dayCut（均由上面 AlarmRollupHourlyRetentionDays /
        // AlarmRollupDailyRetentionDays 算出）一律删除，不可恢复；start 已按 dayCut 截断，不会删掉后又要回补的数据。
        await db.AlarmRollups.Where(x => x.Granularity == AlarmRollup.Hour && x.BucketTs < hourCut).ExecuteDeleteAsync(ct);
        await db.AlarmRollups.Where(x => x.Granularity == AlarmRollup.Day && x.BucketTs < dayCut).ExecuteDeleteAsync(ct);
        state.WatermarkTs = closed; state.LastRunTs = now; state.RebuildFromTs = null; state.LastError = null;
        await db.SaveChangesAsync(ct);
        return written;
    }

    // 请求重算（阈值变更或手动回补）：下一轮从 fromTs 起重算。
    public async Task RequestRebuildAsync(long fromTs, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var state = await db.AlarmRollupStates.FirstOrDefaultAsync(x => x.Id == 1, ct);
        if (state is null) { state = new AlarmRollupState { Id = 1 }; db.AlarmRollupStates.Add(state); }
        state.RebuildFromTs = state.RebuildFromTs is long r ? Math.Min(r, fromTs) : fromTs;
        await db.SaveChangesAsync(ct);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_settings.AlarmRollupEnabled) return;
        await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken).ContinueWith(_ => { });
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(10, _settings.AlarmRollupIntervalSec)));
        do
        {
            if (stoppingToken.IsCancellationRequested) break;
            if (services.GetService<INodeRole>() is { IsActive: false }) continue;
            try { await RunOnceAsync(ScadaTime.NowMs(), stoppingToken); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "报警预聚合失败");
                try
                {
                    await using var db = await factory.CreateDbContextAsync(stoppingToken);
                    var state = await db.AlarmRollupStates.FirstOrDefaultAsync(x => x.Id == 1, stoppingToken);
                    if (state is not null) { state.LastError = ex.Message.Length > 500 ? ex.Message[..500] : ex.Message; await db.SaveChangesAsync(stoppingToken); }
                }
                catch (Exception) when (!stoppingToken.IsCancellationRequested) { }
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
