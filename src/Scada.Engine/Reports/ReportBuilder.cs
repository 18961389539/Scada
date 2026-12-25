using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Scada.Core.Calculations;
using Scada.Core.Options;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Data;
using Scada.Engine.History;

namespace Scada.Engine.Reports;

// TagId/JobId 随表头一起归档：预览与归档查看时能把“哪一列缺数”直接定位到测点或计算任务。
// ContainsEstimate 仅对计算快照列有意义：该列计入的周期里含估算（保持/按零）或跳过成分，报表据此在列上标注。
public sealed record ReportColumnHeader(string Key, string Title, string? Unit, int Decimals, ReportColumnKind Kind, int? TagId = null, int? JobId = null, bool ContainsEstimate = false);
public sealed record ReportRow(string Label, long From, long To, double?[] Values);
public sealed record ReportColumnCoverage(string Key, double Ratio, bool Incomplete, int ExpectedHours, int CoveredHours, double? EffectiveRatio = null, double? EffectiveHours = null);
public sealed record ReportRowCoverage(string Label, long From, long To, double Ratio, bool Incomplete, int ExpectedHours, int CoveredHours, double? EffectiveRatio = null, double? EffectiveHours = null);
public sealed record ReportCoverage(double Ratio, bool Incomplete, int ExpectedHours, int CoveredHours, IReadOnlyList<ReportColumnCoverage> Columns, IReadOnlyList<ReportRowCoverage> Rows, double? EffectiveRatio = null, double? EffectiveHours = null)
{
    public static ReportCoverage None { get; } = new(1, false, 0, 0, [], [], 1, 0);
}
public sealed record ReportTable(string Title, string PeriodKey, ReportPeriod Period, long From, long To, IReadOnlyList<ReportColumnHeader> Columns, IReadOnlyList<ReportRow> Rows, ReportRow Summary, long GeneratedTs, ReportCoverage? Coverage = null, IReadOnlyList<HistoryGap>? Gaps = null, long? AggregateUpdatedTs = null);
public sealed class ReportTemplateException(string message) : Exception(message);

public static class ReportCultures
{
    // 周期键要落库并参与查找，必须是公历。行标签和导出时间跟随报表语言，不跟随操作系统日历。
    public static CultureInfo Display(string? reportLocale) =>
        reportLocale is not null && reportLocale.StartsWith("en", StringComparison.OrdinalIgnoreCase)
            ? CultureInfo.GetCultureInfo("en-US")
            : CultureInfo.GetCultureInfo("zh-CN");
}

public static class ReportPeriods
{
    // 返回包含 at 的报表周期：标识、起止（UTC 毫秒）。时区取 ShiftTimeZone。
    public static (string Key, long From, long To) Range(ReportPeriod period, string shiftStarts, long at, TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(at), zone).DateTime;
        DateTime start, end; string key;
        switch (period)
        {
            case ReportPeriod.Month:
                start = new DateTime(local.Year, local.Month, 1); end = start.AddMonths(1); key = start.ToString("yyyy-MM", CultureInfo.InvariantCulture); break;
            case ReportPeriod.Shift:
                var shifts = CalcJobMath.ParseShifts(shiftStarts);
                var tod = local.TimeOfDay;
                var index = shifts.ToList().FindLastIndex(x => x <= tod);
                start = index < 0 ? local.Date.AddDays(-1) + shifts[^1] : local.Date + shifts[index];
                var nextIndex = (index < 0 ? shifts.Count - 1 : index) + 1;
                end = nextIndex < shifts.Count ? start.Date + shifts[nextIndex] : start.Date.AddDays(1) + shifts[0];
                key = start.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture); break;
            default:
                start = local.Date; end = start.AddDays(1); key = start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); break;
        }
        return (key, ToUtc(start, zone), ToUtc(end, zone));
    }

    public static (string Key, long From, long To) Previous(ReportPeriod period, string shiftStarts, long at, TimeZoneInfo zone)
        => Range(period, shiftStarts, Range(period, shiftStarts, at, zone).From - 1, zone);

    public static long ToUtc(DateTime local, TimeZoneInfo zone) => new DateTimeOffset(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), zone.GetUtcOffset(local)).ToUnixTimeMilliseconds();

    // 行：班报/日报按小时，月报按天（均按本地时间边界）。
    public static IReadOnlyList<(string Label, long From, long To)> Rows(ReportPeriod period, long from, long to, TimeZoneInfo zone, CultureInfo? labels = null)
    {
        labels ??= ReportCultures.Display(null);
        var rows = new List<(string, long, long)>();
        var cursor = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(from), zone).DateTime;
        while (true)
        {
            var start = ToUtc(cursor, zone); if (start >= to) break;
            var next = period == ReportPeriod.Month ? cursor.Date.AddDays(1) : cursor.AddHours(1);
            var end = Math.Min(ToUtc(next, zone), to);
            rows.Add((period == ReportPeriod.Month ? cursor.ToString("MM-dd", labels) : cursor.ToString("HH:00", labels), start, end));
            cursor = next;
            if (rows.Count > 800) break;
        }
        return rows;
    }
}

public static class ReportTemplates
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };
    private static readonly Regex KeyPattern = new("^[A-Za-z][A-Za-z0-9_]{0,31}$");

    public static List<ReportColumn> Columns(string json)
    {
        try { return JsonSerializer.Deserialize<List<ReportColumn>>(string.IsNullOrWhiteSpace(json) ? "[]" : json, Json) ?? []; }
        catch (JsonException ex) { throw new ReportTemplateException("列定义 JSON 无效：" + ex.Message); }
    }

    // 结构校验（不查库）。返回公式编译结果，键为列键（小写）。
    public static Dictionary<string, TagExpression> Validate(ReportTemplate template, IReadOnlyList<ReportColumn> columns)
    {
        void Fail(string message) => throw new ReportTemplateException(message);
        if (template.Name.Trim().Length is 0 or > 100) Fail("名称须为 1～100 个字符");
        if (!Enum.IsDefined(template.Period)) Fail("报表周期无效");
        if (template.Period == ReportPeriod.Shift)
            try { CalcJobMath.ParseShifts(template.ShiftStarts); } catch (TagExpressionException ex) { Fail(ex.Message); }
        if (template.ScheduleDelayMin is < 0 or > 1440) Fail("生成延迟须为 0～1440 分钟");
        if (template.EmailChannelId is not null && NotificationRecipients(template.EmailRecipients).Count == 0) Fail("启用邮件投递时须填写收件人");
        if (columns.Count is 0 or > 40) Fail("列数须为 1～40");
        var seen = new HashSet<string>(); var formulas = new Dictionary<string, TagExpression>();
        foreach (var column in columns)
        {
            var label = string.IsNullOrWhiteSpace(column.Title) ? column.Key : column.Title;
            if (!KeyPattern.IsMatch(column.Key ?? "")) Fail($"列键须为字母开头的字母数字下划线（≤32）：{column.Key}");
            if (!seen.Add(column.Key!.ToLowerInvariant())) Fail($"列键重复：{column.Key}");
            if (string.IsNullOrWhiteSpace(column.Title) || column.Title.Length > 60) Fail($"列 {column.Key} 标题须为 1～60 个字符");
            if (column.Decimals is < 0 or > 6) Fail($"列 {label} 小数位须为 0～6");
            if (!double.IsFinite(column.Factor) || column.Factor == 0) Fail($"列 {label} 系数无效");
            switch (column.Kind)
            {
                case ReportColumnKind.TagAvg or ReportColumnKind.TagMax or ReportColumnKind.TagMin or ReportColumnKind.TagDiff or ReportColumnKind.TagSum:
                    if (column.TagId is not > 0) Fail($"列 {label} 须选择测点"); break;
                case ReportColumnKind.CalcSnapshot:
                    if (column.JobId is not > 0 || string.IsNullOrWhiteSpace(column.Output)) Fail($"列 {label} 须选择计算任务与输出"); break;
                case ReportColumnKind.AlarmCount:
                    if (column.MinLevel is < 0 or > 3) Fail($"列 {label} 最低等级无效"); break;
                case ReportColumnKind.AlarmKpi:
                    if (!AlarmKpiMetrics.Contains(column.Output ?? "")) Fail($"列 {label} 须选择报警 KPI 指标"); break;
                case ReportColumnKind.OeeKpi:
                    if (!OeeKpiMetrics.Contains(column.Output ?? "")) Fail($"列 {label} 须选择 OEE KPI 指标"); break;
                case ReportColumnKind.Formula:
                    TagExpression expression = null!;
                    try { expression = TagExpression.Compile(column.Formula ?? "", allowVariables: true); }
                    catch (TagExpressionException ex) { Fail($"列 {label} 公式错误：{ex.Message}"); }
                    if (expression.Dependencies.Count > 0) Fail($"列 {label} 公式只能用 $列键 引用本行其他列，不能直接引用测点");
                    foreach (var v in expression.Variables)
                        if (!seen.Contains(v) || v == column.Key.ToLowerInvariant()) Fail($"列 {label} 公式引用的 ${v} 须是排在它前面的列");
                    formulas[column.Key.ToLowerInvariant()] = expression; break;
                default: Fail($"列 {label} 类型无效"); break;
            }
        }
        return formulas;
    }

    // 报警 KPI 列可用的指标键。
    public static readonly IReadOnlyList<string> AlarmKpiMetrics =
    [
        "total", "annunciated", "perOperator10Min", "perOperatorHour", "peak10Min", "floodPercent", "floods",
        "avgAckSec", "medianAckSec", "avgClearSec", "medianClearSec", "chatterEpisodes", "fleeting", "standing", "stale",
        "shelvedHours", "suppressedHours", "highPercent"
    ];

    public static double? AlarmKpiValue(Scada.Engine.Alarms.AlarmAnalyticsResult k, string metric) => metric switch
    {
        "total" => k.Total, "annunciated" => k.Annunciated, "perOperator10Min" => k.PerOperator10Min, "perOperatorHour" => k.PerOperatorHour,
        "peak10Min" => k.Peak10Min, "floodPercent" => k.PercentTimeInFlood, "floods" => k.Floods.Count,
        "avgAckSec" => k.AvgAckSec, "medianAckSec" => k.MedianAckSec, "avgClearSec" => k.AvgClearSec, "medianClearSec" => k.MedianClearSec,
        "chatterEpisodes" => k.ChatteringSources.Sum(x => x.Episodes), "fleeting" => k.FleetingTotal, "standing" => k.Standing.Count, "stale" => k.Stale.Count,
        "shelvedHours" => k.ShelvedHours, "suppressedHours" => k.SuppressedHours,
        "highPercent" => k.Priority.FirstOrDefault(p => p.Band == "high")?.Percent,
        _ => null
    };

    public static readonly IReadOnlyList<string> OeeKpiMetrics =
    [
        "availability", "performance", "quality", "oee", "plannedHours", "runHours", "downHours",
        "good", "reject", "scrap", "total", "scrapRate", "mtbfHours", "mttrHours", "faultCount",
        "productionVsTarget", "target"
    ];

    public static double? OeeKpiValue(Scada.Engine.Oee.OeeKpiResult k, string metric) => metric switch
    {
        "availability" => k.Availability, "performance" => k.Performance, "quality" => k.Quality, "oee" => k.Oee,
        "plannedHours" => k.PlannedMs / (double)Scada.Engine.Oee.OeeMath.HourMs,
        "runHours" => k.RunMs / (double)Scada.Engine.Oee.OeeMath.HourMs,
        "downHours" => k.DownMs / (double)Scada.Engine.Oee.OeeMath.HourMs,
        "good" => k.Good, "reject" => k.Reject, "scrap" => k.Scrap, "total" => k.Total, "scrapRate" => k.ScrapRate,
        "mtbfHours" => k.MtbfHours, "mttrHours" => k.MttrHours, "faultCount" => k.FaultCount,
        "productionVsTarget" => k.ProductionVsTargetPercent, "target" => k.Target,
        _ => null
    };

    public static IReadOnlyList<string> NotificationRecipients(string? text) =>
        (text ?? "").Split([',', ';', '\n', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
}

// 差值（表底/计数器）与累计（时间加权积分）的纯函数，便于单测。
public static class ReportMath
{
    public const long EdgeMs = 3_600_000; // 边界取值与桥接的最大间隔：1 小时

    // 边界值：t 前 1 小时内最后一个样本；没有则取 t 后 1 小时内第一个。
    public static double? ValueAt(IReadOnlyList<HistoryPoint> good, long t)
    {
        HistoryPoint? before = null, after = null;
        foreach (var p in good)
        {
            if (p.Ts <= t) { if (p.Ts >= t - EdgeMs) before = p; }
            else { if (p.Ts <= t + EdgeMs) after = p; break; }
        }
        return (before ?? after)?.Value;
    }

    // 计数器增量：从起点边界值开始逐点累加，读数回落视为表底复位（复位后从 0 起算，计入新读数）。
    public static double? CounterDelta(IReadOnlyList<HistoryPoint> good, long from, long to)
    {
        if (ValueAt(good, from) is not double previous || ValueAt(good, to) is not double end) return null;
        var total = 0.0;
        foreach (var p in good)
        {
            if (p.Ts <= from) continue;
            if (p.Ts > to) break;
            total += p.Value >= previous ? p.Value - previous : p.Value;
            previous = p.Value;
        }
        // 终点前 1 小时内无样本时终点值取自区间之后的样本，补上最后一段（与下一行起点取值一致，逐行之和等于整期）。
        if (!good.Any(p => p.Ts <= to && p.Ts >= to - EdgeMs)) total += end >= previous ? end - previous : end;
        return total;
    }

    // 梯形时间加权积分（单位：值 × 小时）。相邻样本间隔超过 1 小时不桥接；区间边界按线性插值截断。无覆盖返回 null。
    public static double? Integrate(IReadOnlyList<HistoryPoint> good, long from, long to)
    {
        double total = 0; var covered = false;
        for (var i = 1; i < good.Count; i++)
        {
            var a = good[i - 1]; var b = good[i];
            if (b.Ts <= from || a.Ts >= to || b.Ts - a.Ts > EdgeMs || b.Ts == a.Ts) continue;
            double At(long t) => a.Value + (b.Value - a.Value) * (t - a.Ts) / (b.Ts - a.Ts);
            var s = Math.Max(a.Ts, from); var e = Math.Min(b.Ts, to);
            total += (At(s) + At(e)) / 2 * (e - s) / 3_600_000.0; covered = true;
        }
        return covered ? total : null;
    }
}

// 报表计算：只读历史库、计算任务快照与报警表，结果为纯数据表；渲染（Excel/PDF）在服务端完成。
public sealed class ReportBuilder(ReportService history, IDbContextFactory<ConfigDbContext> factory, AccessModelProvider access, IDbContextFactory<RuntimeDbContext> runtimeFactory, Scada.Engine.Alarms.AlarmAnalyticsService? alarmAnalytics = null, Scada.Engine.Oee.OeeService? oeeService = null, IOptions<ScadaSettings>? settings = null)
{
    public async Task<ReportTable> BuildAsync(ReportTemplate template, string periodKey, long from, long to, TimeZoneInfo zone, CancellationToken ct,
        Action<int, string>? progress = null)
    {
        ct.ThrowIfCancellationRequested();
        progress?.Invoke(5, "building");
        var columns = ReportTemplates.Columns(template.ColumnsJson);
        var formulas = ReportTemplates.Validate(template, columns);
        var rows = ReportPeriods.Rows(template.Period, from, to, zone, ReportCultures.Display(settings?.Value.ReportLocale));
        var tagIds = columns.Where(c => c.TagId is int && c.Kind <= ReportColumnKind.TagSum).Select(c => c.TagId!.Value).Distinct().ToArray();
        var hourly = tagIds.Length == 0 ? [] : await history.HourlyAsync(tagIds, from, to, ct);
        ct.ThrowIfCancellationRequested();
        progress?.Invoke(25, "history");
        var hourlyByTag = hourly.GroupBy(point => point.TagId)
            .ToDictionary(group => group.Key, group => group.OrderBy(point => point.Ts).ToList());

        // 差值与累计都基于原始样本（只取好质量、有限值），一次取整期 ±1 小时。
        var rawTags = columns.Where(c => c.Kind is ReportColumnKind.TagDiff or ReportColumnKind.TagSum).Select(c => c.TagId!.Value).Distinct().ToArray();
        var raw = new Dictionary<int, List<HistoryPoint>>();
        var gapSeries = new List<HistorySeries>();
        if (rawTags.Length > 0)
            await foreach (var series in history.RawStreamAsync(rawTags, from - ReportMath.EdgeMs, to + ReportMath.EdgeMs, ct).WithCancellation(ct))
            {
                gapSeries.Add(series);
                raw[series.TagId] = series.Points.Where(p => p.Quality == TagQuality.Good && !p.Simulated && double.IsFinite(p.Value)).OrderBy(p => p.Ts).ToList();
            }

        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var jobIds = columns.Where(c => c.Kind == ReportColumnKind.CalcSnapshot).Select(c => c.JobId!.Value).Distinct().ToArray();
        var snapshots = jobIds.Length == 0 ? [] : (await runtime.CalcJobSnapshots.AsNoTracking().Where(x => jobIds.Contains(x.JobId) && x.PeriodStartTs >= from && x.PeriodStartTs < to).ToListAsync(ct))
            .Select(x => (x.JobId, x.PeriodStartTs, x.IncludesSimulation, x.HoldSec, x.ZeroSec, x.SkipSec, Values: JsonSerializer.Deserialize<Dictionary<string, double>>(x.ValuesJson) ?? new())).ToList();
        var snapshotsByJob = snapshots.GroupBy(snapshot => snapshot.JobId)
            .ToDictionary(group => group.Key, group => group.OrderBy(snapshot => snapshot.PeriodStartTs).ToList());
        List<(long StartTs, AlarmLevel Level, int? TagId, int? DeviceId, bool Simulated)> alarms = [];
        if (columns.Any(c => c.Kind == ReportColumnKind.AlarmCount))
        {
            alarms = (await runtime.AlarmEvents.AsNoTracking().Where(x => x.StartTs >= from && x.StartTs < to).Select(x => new { x.StartTs, x.Level, x.TagId, x.DeviceId, x.Simulated }).ToListAsync(ct))
                .Select(x => (x.StartTs, x.Level, x.TagId, x.DeviceId, x.Simulated)).ToList();
        }
        var alarmsOrdered = alarms.OrderBy(alarm => alarm.StartTs).ToList();
        var model = await access.GetAsync(ct);
        bool InArea(int? tagId, int? deviceId) =>
            tagId is int t ? model.AreasOfTag(t).Contains(template.AreaId)
            : deviceId is int d ? model.DeviceAreas.GetValueOrDefault(d, Area.DefaultId) == template.AreaId
            : template.AreaId == Area.DefaultId;

        // 报警 KPI：一次取整期样本（含开始前仍活动的），按行区间分别计算；同一区间只算一次。
        List<Scada.Engine.Alarms.AlarmSample> kpiSamples = []; List<Scada.Engine.Alarms.ShelveInterval> kpiShelves = [];
        Scada.Engine.Alarms.AlarmAnalyticsThresholds? kpiThresholds = null;
        var kpiCache = new Dictionary<(long, long), Scada.Engine.Alarms.AlarmAnalyticsResult>();
        var now = ScadaTime.NowMs();
        if (columns.Any(c => c.Kind == ReportColumnKind.AlarmKpi))
        {
            if (alarmAnalytics is null) throw new ReportTemplateException("报警 KPI 列不可用");
            bool Include(Scada.Engine.Alarms.AlarmSample s) => InArea(s.TagId, s.DeviceId);
            kpiThresholds = (await alarmAnalytics.GetThresholdsAsync(ct)).Thresholds;
            kpiSamples = (await alarmAnalytics.LoadSamplesAsync(from, to, Include, ct)).Samples;
            kpiShelves = await alarmAnalytics.LoadShelvesAsync(from, Math.Min(to, now), Include, ct);
        }
        double? Kpi(string metric, long rf, long rt)
        {
            if (!kpiCache.TryGetValue((rf, rt), out var k))
                kpiCache[(rf, rt)] = k = Scada.Engine.Alarms.AlarmAnalytics.Analyze(kpiSamples, kpiShelves, rf, rt, now, kpiThresholds!);
            return ReportTemplates.AlarmKpiValue(k, metric);
        }

        var oeeCache = new Dictionary<(long, long), Scada.Engine.Oee.OeeKpiResult>();
        List<int> oeeLineIds = [];
        Scada.Engine.Oee.OeeThresholds? oeeTh = null;
        if (columns.Any(c => c.Kind == ReportColumnKind.OeeKpi))
        {
            if (oeeService is null) throw new ReportTemplateException("OEE KPI 列不可用");
            oeeTh = (await oeeService.GetThresholdsAsync(ct)).Thresholds;
            oeeLineIds = await db.ProductionLines.AsNoTracking().Where(x => x.AreaId == template.AreaId && x.Enabled).Select(x => x.Id).ToListAsync(ct);
        }
        double? OeeKpi(string metric, long rf, long rt)
        {
            if (oeeLineIds.Count == 0 || !oeeCache.TryGetValue((rf, rt), out var k)) return null;
            return ReportTemplates.OeeKpiValue(k, metric);
        }

        double? Cell(ReportColumn c, long rf, long rt)
        {
            switch (c.Kind)
            {
                case ReportColumnKind.TagDiff:
                    return ReportMath.CounterDelta(raw.GetValueOrDefault(c.TagId!.Value) ?? [], rf, rt) * c.Factor;
                case ReportColumnKind.TagSum:
                    return ReportMath.Integrate(raw.GetValueOrDefault(c.TagId!.Value) ?? [], rf, rt) * c.Factor;
                case ReportColumnKind.CalcSnapshot:
                    var matched = Slice(snapshotsByJob.GetValueOrDefault(c.JobId!.Value), s => s.PeriodStartTs, rf, rt)
                        .Where(s => s.Values.ContainsKey(c.Output!) && (c.IncludeSimulated || !s.IncludesSimulation)).ToList();
                    return matched.Count == 0 ? null : matched.Sum(s => s.Values[c.Output!]) * c.Factor;
                case ReportColumnKind.AlarmCount:
                    return Slice(alarmsOrdered, a => a.StartTs, rf, rt)
                        .Count(a => (int)a.Level >= (c.MinLevel ?? 0) && InArea(a.TagId, a.DeviceId)
                            && (c.IncludeSimulated || !a.Simulated));
                case ReportColumnKind.AlarmKpi:
                    return Kpi(c.Output!, rf, rt) * c.Factor;
                case ReportColumnKind.OeeKpi:
                    return OeeKpi(c.Output!, rf, rt) * c.Factor;
                case ReportColumnKind.Formula: return null; // 稍后按行求值
            }
            var points = Slice(hourlyByTag.GetValueOrDefault(c.TagId!.Value), p => p.Ts, rf, rt)
                .Where(p => p.Count > 0).ToList();
            if (points.Count == 0) return null;
            return c.Kind switch
            {
                ReportColumnKind.TagAvg => points.Sum(p => p.Avg * p.Count) / points.Sum(p => p.Count) * c.Factor,
                ReportColumnKind.TagMax => points.Max(p => p.Max) * c.Factor,
                _ => points.Min(p => p.Min) * c.Factor
            };
        }

        // 计算快照列：该列计入的周期里只要有一个含估算（保持/按零）或跳过成分，就在列头标注“含估算/跳过”。
        bool ColumnContainsEstimate(ReportColumn c) => c.Kind == ReportColumnKind.CalcSnapshot
            && (snapshotsByJob.GetValueOrDefault(c.JobId!.Value) ?? [])
                .Any(s => s.Values.ContainsKey(c.Output!) && (c.IncludeSimulated || !s.IncludesSimulation)
                    && (s.HoldSec > 0 || s.ZeroSec > 0 || s.SkipSec > 0));

        void ApplyFormulas(double?[] values)
        {
            for (var i = 0; i < columns.Count; i++)
            {
                if (columns[i].Kind != ReportColumnKind.Formula) continue;
                var vars = new Dictionary<string, double?>();
                for (var j = 0; j < i; j++) vars[columns[j].Key.ToLowerInvariant()] = values[j];
                try
                {
                    values[i] = formulas[columns[i].Key.ToLowerInvariant()].Evaluate(new ExpressionContext(_ => throw new TagExpressionException("公式不能引用测点"),
                        name => vars.GetValueOrDefault(name) ?? throw new TagExpressionException("缺数据"), 10_000)) * columns[i].Factor;
                }
                catch (TagExpressionException) { values[i] = null; } // 缺数据或除零：该格留空
            }
        }

        if (oeeLineIds.Count > 0 && oeeService is not null)
        {
            var ranges = rows.Select(r => (r.From, r.To)).Append((rows.Count > 0 ? rows[0].From : from, rows.Count > 0 ? rows[^1].To : to)).Distinct().ToList();
            foreach (var (rf, rt) in ranges)
            {
                if (oeeCache.ContainsKey((rf, rt))) continue;
                if (rt <= rf) throw new ReportTemplateException("结束时间须晚于开始时间");
                var report = await oeeService.AnalyzeAsync(rf, rt, oeeLineIds, null, null, now, oeeTh!, ct);
                oeeCache[(rf, rt)] = report.Kpi;
            }
        }

        progress?.Invoke(45, "calculating");
        var result = new List<ReportRow>();
        foreach (var (label, rf, rt) in rows)
        {
            ct.ThrowIfCancellationRequested();
            var values = columns.Select(c => Cell(c, rf, rt)).ToArray();
            ApplyFormulas(values); result.Add(new ReportRow(label, rf, rt, values));
        }
        ct.ThrowIfCancellationRequested();
        progress?.Invoke(75, "coverage");
        // 汇总行：均值按样本加权（用整期重新计算），极值取整期，差值/累计/快照/报警数求和，公式按汇总值再算。
        var summary = columns.Select(c => c.Kind switch
        {
            ReportColumnKind.TagAvg or ReportColumnKind.TagMax or ReportColumnKind.TagMin or ReportColumnKind.TagDiff or ReportColumnKind.AlarmKpi or ReportColumnKind.OeeKpi => Cell(c, rows.Count > 0 ? rows[0].From : from, rows.Count > 0 ? rows[^1].To : to),
            ReportColumnKind.Formula => null,
            _ => result.Any(r => r.Values[columns.IndexOf(c)] is not null) ? result.Sum(r => r.Values[columns.IndexOf(c)] ?? 0) : (double?)null
        }).ToArray();
        ApplyFormulas(summary);
        var headers = columns.Select(c => new ReportColumnHeader(c.Key, c.Title, c.Unit, c.Decimals, c.Kind, c.TagId, c.JobId, ColumnContainsEstimate(c))).ToList();
        var coverage = MeasureCoverage(columns, result, from, to, zone, hourlyByTag, raw);
        var rawTagIds = gapSeries.Select(s => s.TagId).ToHashSet();
        var averageTags = columns.Where(c => c.TagId is int && c.Kind is ReportColumnKind.TagAvg or ReportColumnKind.TagMax or ReportColumnKind.TagMin)
            .Select(c => c.TagId!.Value).ToHashSet();
        var simulated = HistoryGapFinder.FromSimulatedAggregates(
            hourly.Where(p => averageTags.Contains(p.TagId) && !rawTagIds.Contains(p.TagId)), from, to, HistoryResolution.Hour);
        var gaps = HistoryGapFinder.Merge(HistoryGapFinder.FromSeries(gapSeries, from, to, HistoryResolution.Hour).Concat(simulated));
        var aggregateUpdatedTs = tagIds.Length == 0 ? null : await history.LatestAggregateUpdatedTsAsync(tagIds, from, to, ct);
        ct.ThrowIfCancellationRequested();
        progress?.Invoke(90, "table-ready");
        return new ReportTable(template.Name, periodKey, template.Period, from, to, headers, result, new ReportRow("合计/汇总", from, to, summary), ScadaTime.NowMs(), coverage, gaps, aggregateUpdatedTs);
    }

    // 有样本小时数 / 周期小时数。缺测不改均值或积分公式，只把覆盖情况写入结果。
    internal static ReportCoverage MeasureCoverage(
        IReadOnlyList<ReportColumn> columns, IReadOnlyList<ReportRow> rows, long from, long to, TimeZoneInfo zone,
        IReadOnlyDictionary<int, List<AggregatePoint>> hourlyByTag, IReadOnlyDictionary<int, List<HistoryPoint>> raw)
    {
        var tagColumns = columns.Where(c => c.TagId is not null && c.Kind is (ReportColumnKind.TagAvg or ReportColumnKind.TagMax or ReportColumnKind.TagMin or ReportColumnKind.TagDiff or ReportColumnKind.TagSum)).ToList();
        if (tagColumns.Count == 0 || to <= from) return ReportCoverage.None;

        var hours = ReportPeriods.Rows(ReportPeriod.Day, from, to, zone);
        if (hours.Count == 0) return ReportCoverage.None;

        bool Covered(ReportColumn column, long rf, long rt)
        {
            var tagId = column.TagId!.Value;
            if (column.Kind is ReportColumnKind.TagDiff or ReportColumnKind.TagSum)
                return Slice(raw.GetValueOrDefault(tagId), p => p.Ts, rf, rt)
                    .Any(p => p.Quality == TagQuality.Good && !p.Simulated && double.IsFinite(p.Value));
            return Slice(hourlyByTag.GetValueOrDefault(tagId), p => p.Ts, rf, rt).Any(p => p.Count > 0);
        }

        // 有效覆盖率：小时内有有效样本的比例。仅有坏质量/仿真样本或只有部分有效样本的小时按有效占比折算，
        // 与 Covered（是否出现过有效样本）配合，避免“有一两个点就算整小时已覆盖”。
        double EffectiveShare(ReportColumn column, long rf, long rt)
        {
            var tagId = column.TagId!.Value;
            if (column.Kind is ReportColumnKind.TagDiff or ReportColumnKind.TagSum)
                return Covered(column, rf, rt) ? 1d : 0d;
            var rowsInHour = Slice(hourlyByTag.GetValueOrDefault(tagId), p => p.Ts, rf, rt)
                .Where(p => p.Count > 0 || p.BadCount > 0 || p.SimulatedCount > 0).ToList();
            if (rowsInHour.Count == 0) return 0d;
            var good = rowsInHour.Sum(p => p.Count);
            var total = rowsInHour.Sum(p => p.Count + p.BadCount + p.SimulatedCount);
            return total <= 0 ? 0d : Math.Min(1d, good / (double)total);
        }

        var columnCover = tagColumns.Select(c =>
        {
            var covered = hours.Count(h => Covered(c, h.From, h.To));
            var expected = hours.Count;
            var ratio = expected == 0 ? 1 : covered / (double)expected;
            var effectiveHours = Math.Round(hours.Sum(h => EffectiveShare(c, h.From, h.To)), 4);
            var effectiveRatio = expected == 0 ? 1 : Math.Round(effectiveHours / expected, 6);
            return new ReportColumnCoverage(c.Key, ratio, covered < expected, expected, covered, effectiveRatio, effectiveHours);
        }).ToList();

        var rowCover = rows.Select(r =>
        {
            var buckets = hours.Where(h => h.From < r.To && h.To > r.From).ToList();
            var expected = buckets.Count * tagColumns.Count;
            var covered = buckets.Sum(h => tagColumns.Count(c => Covered(c, h.From, h.To)));
            var ratio = expected == 0 ? 1 : covered / (double)expected;
            var effectiveHours = Math.Round(buckets.Sum(h => tagColumns.Sum(c => EffectiveShare(c, h.From, h.To))), 4);
            var effectiveRatio = expected == 0 ? 1 : Math.Round(effectiveHours / expected, 6);
            return new ReportRowCoverage(r.Label, r.From, r.To, ratio, covered < expected, expected, covered, effectiveRatio, effectiveHours);
        }).ToList();

        var expectedHours = columnCover.Sum(c => c.ExpectedHours);
        var coveredHours = columnCover.Sum(c => c.CoveredHours);
        var ratio = expectedHours == 0 ? 1 : coveredHours / (double)expectedHours;
        var totalEffectiveHours = Math.Round(columnCover.Sum(c => c.EffectiveHours ?? 0), 4);
        var effectiveRatio = expectedHours == 0 ? 1 : Math.Round(totalEffectiveHours / expectedHours, 6);
        return new ReportCoverage(ratio, coveredHours < expectedHours, expectedHours, coveredHours, columnCover, rowCover, effectiveRatio, totalEffectiveHours);
    }

    private static List<T> Slice<T>(List<T>? items, Func<T, long> timestamp, long from, long to)
    {
        if (items is null || items.Count == 0 || to <= from) return [];
        var start = LowerBound(items, timestamp, from);
        var end = LowerBound(items, timestamp, to);
        return start >= end ? [] : items.GetRange(start, end - start);
    }

    private static int LowerBound<T>(List<T> items, Func<T, long> timestamp, long value)
    {
        var low = 0;
        var high = items.Count;
        while (low < high)
        {
            var middle = low + (high - low) / 2;
            if (timestamp(items[middle]) < value) low = middle + 1;
            else high = middle;
        }
        return low;
    }
}
