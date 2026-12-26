using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Options;
using Scada.Data;
using Scada.Engine.Calculations;
using Scada.Engine.Semantics;

namespace Scada.Engine.Oee;

// 未映射状态码汇总：严格模式下计入排除时长，宽松模式下按旧口径 0=停止/非 0=运行。
public sealed record OeeUnmappedCode(string RawCode, long Ms, int Count, bool StrictExcluded, int? LineId = null, string? LineName = null);

// 报表口径摘要（严格/宽松并排比较）。
public sealed record OeeCaliberSummary(
    string Mode, double? Availability, double? Performance, double? Quality, double? Oee,
    long PlannedMs, long RunMs, long DownMs, long ExcludedMs,
    double Good, double Reject, double Scrap, double Total, double IdealSeconds, double? IdealCycleSec);

public sealed record OeeStrictComparison(string CurrentMode, OeeCaliberSummary Strict, OeeCaliberSummary Loose);

public sealed record OeeCounterEventRow(long Id, int LineId, string? LineName, long Ts, string Counter, string Kind, double PrevValue, double CurValue, double Delta, string? Note);

public sealed record OeeReport(
    OeeKpiResult Kpi, long DetailFrom, bool UsedRollups,
    IReadOnlyList<OeeBreakdownRow> Trend, OeeThresholds Thresholds, bool FaultCountsStored = false,
    IReadOnlyList<OeeUnmappedCode>? UnmappedCodes = null,
    IReadOnlyList<OeeCounterEventRow>? CounterEvents = null,
    OeeStrictComparison? StrictComparison = null,
    OeeProvenance? Provenance = null);

// 计算结果来源：返回本次 OEE 查询使用的口径版本、日历/时区、输入摘要与结果摘要，页面/报表可按此复核。
public sealed record OeeProvenance(
    string TimeZoneId, long CalendarVersion, string RuleSetHash, string InputDigest, string ResultHash,
    long ComputedAtTs, int DowntimeEventCount, int ExcludedIntervalCount, int CorrectionCount, int RollupCount);

// 状态映射解析结果：是否配置了映射、是否命中、原始码与错误，供严格模式与原始码追溯使用。
public sealed record OeeStateMapResult(LineState State, bool Configured, bool Matched, string? RawCode, string? Error);

// OEE 查询与配置：班次展开、停机/产量装载、短区间现算、长区间走预聚合。
public sealed class OeeService(IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
    IOptions<ScadaSettings> options, IFactoryCalendar? calendar = null)
{
    public const long DayMs = OeeMath.DayMs;
    private readonly ScadaSettings _settings = options.Value;

    public TimeZoneInfo Zone => calendar?.Zone ?? CalcJobEngine.ResolveZone(_settings.ShiftTimeZone);
    public long CalendarVersion => calendar?.CalendarVersion ?? 0;

    public OeeThresholds Defaults() => new();

    public async Task<(OeeThresholds Thresholds, long Revision)> GetThresholdsAsync(CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var row = await db.OeeConfigs.AsNoTracking().FirstOrDefaultAsync(x => x.Id == 1, ct);
        return (Parse(row?.ThresholdsJson), row?.Revision ?? 0);
    }

    public OeeThresholds Parse(string? json) => ThresholdsJson.Parse(json, Defaults(), t => t.Validate());

    public static string Serialize(OeeThresholds t) => ThresholdsJson.Serialize(t);

    public long DayStart(long ts) => ZoneTime.DayStart(ts, Zone);

    public long NextDay(long dayStart) => ZoneTime.NextDay(dayStart, Zone);

    public static long FloorMinute(long ts) => ts / OeeMath.MinuteMs * OeeMath.MinuteMs;
    public long FloorHour(long ts) => ZoneTime.FloorHour(ts, Zone);

    // 展开 [from,to) 内落在指定区域的班次窗口（支持跨零点）。
    public List<OeeShiftWindow> ExpandShifts(IReadOnlyList<ProductionShift> shifts, long from, long to)
        => ExpandShifts(shifts, from, to, Zone);

    public static List<OeeShiftWindow> ExpandShifts(IReadOnlyList<ProductionShift> shifts, long from, long to, TimeZoneInfo zone)
    {
        var result = new List<OeeShiftWindow>();
        if (to <= from || shifts.Count == 0) return result;
        var cursor = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(from - DayMs), zone).Date;
        var endLocal = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(to + DayMs), zone).Date;
        for (var day = cursor; day <= endLocal; day = day.AddDays(1))
        {
            var dow = (int)day.DayOfWeek; // 0=Sun
            foreach (var s in shifts.Where(x => x.Enabled && (x.Days & (1 << dow)) != 0))
            {
                var startLocal = day.AddMinutes(s.StartMinute);
                var endLocalT = s.EndMinute > s.StartMinute ? day.AddMinutes(s.EndMinute) : day.AddDays(1).AddMinutes(s.EndMinute);
                var start = new DateTimeOffset(DateTime.SpecifyKind(startLocal, DateTimeKind.Unspecified), zone.GetUtcOffset(startLocal)).ToUnixTimeMilliseconds();
                var end = new DateTimeOffset(DateTime.SpecifyKind(endLocalT, DateTimeKind.Unspecified), zone.GetUtcOffset(endLocalT)).ToUnixTimeMilliseconds();
                var a = Math.Max(start, from); var b = Math.Min(end, to);
                if (b > a) result.Add(new OeeShiftWindow(a, b, s.Id, s.Name));
            }
        }
        return result.OrderBy(x => x.StartTs).ToList();
    }

    public static LineState MapState(string stateMapJson, double? value) => MapStateDetailed(stateMapJson, value, out _);

    /// <summary>
    /// 与 <see cref="MapState"/> 相同，但把"状态映射配置解析失败"通过 <paramref name="error"/> 交回调用方。
    /// 原先 JSON 写错时静默回退到 0/非 0 判定，看似能跑、实际语义已经错了，且没有任何痕迹。
    /// </summary>
    public static LineState MapStateDetailed(string stateMapJson, double? value, out string? error)
    {
        var result = MapStateResult(stateMapJson, value);
        error = result.Error;
        return result.State;
    }

    // 区分「未配置映射」「配置了但原始码未命中」「命中」；严格模式只把配置了却未命中的码当作未知。
    public static OeeStateMapResult MapStateResult(string stateMapJson, double? value)
    {
        if (value is null || !double.IsFinite(value.Value)) return new OeeStateMapResult(LineState.Unknown, false, true, null, null);
        var key = Math.Abs(value.Value - Math.Round(value.Value)) < 1e-9
            ? ((long)Math.Round(value.Value)).ToString(CultureInfo.InvariantCulture)
            : value.Value.ToString("G", CultureInfo.InvariantCulture);
        var configured = !string.IsNullOrWhiteSpace(stateMapJson) && stateMapJson != "{}";
        var fallback = Math.Abs(value.Value) < 1e-9 ? LineState.Stopped : LineState.Running;
        if (!configured) return new OeeStateMapResult(fallback, false, true, key, null);
        try
        {
            using var doc = JsonDocument.Parse(stateMapJson);
            if (doc.RootElement.TryGetProperty(key, out var mapped) && mapped.GetString() is string name
                && Enum.TryParse<LineState>(name, true, out var st))
                return new OeeStateMapResult(st, true, true, key, null);
            // 映射表存在但该原始码未配置：交回调用方决定按旧口径猜测还是严格计入未知。
            return new OeeStateMapResult(fallback, true, false, key, null);
        }
        catch (JsonException ex)
        {
            // 配置写坏按旧口径兜底并带回错误，不把配置错误误判为"新增故障码"。
            return new OeeStateMapResult(fallback, true, true, key, ex.Message);
        }
    }

    public static OeeStateKind ToKind(LineState state, bool planned) => state switch
    {
        LineState.Running => OeeStateKind.Running,
        LineState.Fault => OeeStateKind.Fault,
        LineState.Setup => OeeStateKind.Setup,
        LineState.Stopped when planned => OeeStateKind.PlannedDown,
        LineState.Stopped => OeeStateKind.Stopped,
        LineState.Unknown => OeeStateKind.Unknown,
        _ => OeeStateKind.Stopped
    };

    private static bool IsZeroRaw(string? rawCode) =>
        !string.IsNullOrWhiteSpace(rawCode) && double.TryParse(rawCode, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && Math.Abs(v) < 1e-9;

    private static string ExcludedReasonName(string reason) => reason switch
    {
        "state_stale" => "状态测点断线超时",
        "state_simulated" => "状态测点为仿真值",
        "state_bad_quality" => "状态测点质量无效",
        _ => reason
    };

    // 停机事件 → 区间；无事件的空隙视为 Running（半开）。
    // anomalies 为采集器记录的未映射状态/断线冻结区间：严格模式把未映射码与状态断线计入排除时长；
    // 宽松模式忽略未映射码（旧口径 0=停止/非 0=运行），但状态断线仍排除，避免空隙被误算成运行。
    public static List<OeeInterval> BuildIntervals(long from, long to, IReadOnlyList<DowntimeEvent> events,
        IReadOnlyDictionary<int, DowntimeReason> reasons, IReadOnlyList<OeeExcludedInterval>? anomalies = null, bool strict = false)
    {
        var usableEvents = strict
            ? events.Where(e => !(e.Source == "tag" && !string.IsNullOrEmpty(e.RawCode)))
            : events;
        var clipped = usableEvents
            .Where(e => e.Confirmed && e.StartTs < to && (e.EndTs ?? long.MaxValue) > from)
            .OrderBy(e => e.StartTs).ThenBy(e => e.Id)
            .Select(e =>
            {
                reasons.TryGetValue(e.ReasonId ?? -1, out var r);
                var planned = r?.IsPlanned == true || (r?.Category == OeeLossCategory.Availability && r.IsPlanned);
                var kind = r?.IsPlanned == true ? OeeStateKind.PlannedDown : ToKind(e.State, false);
                if (r?.Category == OeeLossCategory.Performance && e.State != LineState.Fault) kind = OeeStateKind.Setup;
                return new OeeInterval(Math.Max(e.StartTs, from), Math.Min(e.EndTs ?? to, to), kind, e.ReasonId, r?.Code, r?.Name ?? e.State.ToString(), r?.IsPlanned == true, e.RawCode,
                    e.Id, e.Source, e.Note, [e.Id]);
            })
            .Where(i => i.EndTs > i.StartTs)
            .ToList();

        if (anomalies is { Count: > 0 })
        {
            var extra = new List<OeeInterval>();
            foreach (var a in anomalies)
            {
                if (a.StartTs >= to || (a.EndTs ?? long.MaxValue) <= from) continue;
                var aStart = Math.Max(a.StartTs, from);
                var aEnd = Math.Min(a.EndTs ?? to, to);
                if (aEnd <= aStart) continue;
                if (a.Reason == "unmapped_state")
                {
                    if (strict)
                        extra.Add(new OeeInterval(aStart, aEnd, OeeStateKind.Unknown, null, a.RawCode, $"未映射状态码 {a.RawCode}", false, a.RawCode));
                    else if (IsZeroRaw(a.RawCode))
                    {
                        // 旧口径：0 视为停机。若采集器已按旧口径落了 tag 停机事件则不再重复叠加。
                        var covered = clipped.Any(e => e.StartTs < aEnd && e.EndTs > aStart && e.RawCode == a.RawCode);
                        if (!covered)
                            extra.Add(new OeeInterval(aStart, aEnd, OeeStateKind.Stopped, null, a.RawCode, $"未映射状态码 {a.RawCode}", false, a.RawCode));
                    }
                    // 非 0 未映射码在旧口径下即 Running，空隙默认 Running，无需额外区间。
                }
                else if (a.Reason is "state_stale" or "state_simulated" or "state_bad_quality")
                {
                    extra.Add(new OeeInterval(aStart, aEnd, OeeStateKind.Unknown, null, a.Reason, ExcludedReasonName(a.Reason)));
                }
            }
            if (extra.Count > 0)
                clipped = clipped.Concat(extra).OrderBy(i => i.StartTs).ThenBy(i => i.Kind == OeeStateKind.Unknown ? 0 : 1).ToList();
        }

        var result = new List<OeeInterval>();
        var cursor = from;
        foreach (var iv in clipped)
        {
            if (iv.StartTs > cursor) result.Add(new OeeInterval(cursor, iv.StartTs, OeeStateKind.Running));
            result.Add(iv);
            cursor = Math.Max(cursor, iv.EndTs);
        }
        if (cursor < to) result.Add(new OeeInterval(cursor, to, OeeStateKind.Running));
        // 重叠停机（tag 事件 + 手工事件、多条未映射码区间等）按状态优先级归一化，避免时长/次数重复累计。
        return OeeMath.ResolveOverlaps(from, to, result);
    }

    public async Task<OeeReport> AnalyzeAsync(long from, long to, IReadOnlyList<int> lineIds, int? productId, int? shiftId, long now, OeeThresholds th, CancellationToken ct)
    {
        if (to <= from) throw new ArgumentException("结束时间须晚于开始时间");
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        // 来源指纹必须使用全局口径版本，而不是当前筛选后的子集；否则同一版规则在按线/全厂页面会得到不同哈希。
        var calendarVersion = await db.FactoryCalendarVersions.AsNoTracking()
            .OrderByDescending(x => x.Version).Select(x => (long?)x.Version).FirstOrDefaultAsync(ct) ?? 0;
        if (calendarVersion <= 0) calendarVersion = CalendarVersion;
        if (calendarVersion <= 0)
            calendarVersion = await db.SiteOperationsSettings.AsNoTracking()
                .Select(x => (long?)x.Revision).FirstOrDefaultAsync(ct) ?? 0;
        var allLines = await db.ProductionLines.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);
        var lines = allLines.Where(x => lineIds.Contains(x.Id)).ToList();
        if (lines.Count == 0)
            return new OeeReport(Empty(from, to, now), from, false, [], th, Provenance: new OeeProvenance(
                Zone.Id, calendarVersion, BusinessSemanticsHash.Sha256("empty-oee-rules"),
                BusinessSemanticsHash.Sha256($"{from}|{to}|empty"), BusinessSemanticsHash.Sha256("empty-oee-result"),
                now, 0, 0, 0, 0));

        var areaIds = lines.Select(l => l.AreaId).Distinct().ToList();
        var allShifts = await db.ProductionShifts.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);
        var shifts = allShifts.Where(x => x.Enabled && areaIds.Contains(x.AreaId)).ToList();
        if (shiftId is int sid) shifts = shifts.Where(s => s.Id == sid).ToList();
        // 每条产线只遵循「自己所属区域」的排班。原先把所有区域的班次合并成一套窗口套到所有产线上，
        // 会让 A 区的线在 B 区的班次里被算作生产时间，跨区域查询时 OEE 凭空变化。
        var shiftsByArea = shifts.GroupBy(s => s.AreaId).ToDictionary(g => g.Key, g => g.ToList());

        var reasons = await db.DowntimeReasons.AsNoTracking().ToDictionaryAsync(x => x.Id, ct);
        var events = await runtime.DowntimeEvents.AsNoTracking()
            .Where(x => lineIds.Contains(x.LineId) && x.StartTs < to && (x.EndTs == null || x.EndTs > from))
            .ToListAsync(ct);
        var anomalies = await runtime.OeeExcludedIntervals.AsNoTracking()
            .Where(x => lineIds.Contains(x.LineId) && x.StartTs < to && (x.EndTs == null || x.EndTs > from))
            .ToListAsync(ct);
        var counterEvents = await runtime.OeeCounterEvents.AsNoTracking()
            .Where(x => lineIds.Contains(x.LineId) && x.Ts >= from && x.Ts < to)
            .OrderBy(x => x.Ts).ThenBy(x => x.Id)
            .ToListAsync(ct);
        var lineNames = lines.ToDictionary(x => x.Id, x => x.Name);
        var lineStrict = lines.ToDictionary(x => x.Id, x => x.StateMapStrict);
        var unmappedCodes = anomalies
            .Where(a => a.Reason == "unmapped_state" && !string.IsNullOrEmpty(a.RawCode))
            .Select(a =>
            {
                var s = Math.Max(a.StartTs, from); var e = Math.Min(a.EndTs ?? to, to);
                return (a.LineId, RawCode: a.RawCode!, Ms: Math.Max(0, e - s), Valid: e > s);
            })
            .Where(x => x.Valid)
            .GroupBy(x => new { x.LineId, x.RawCode })
            .Select(g => new OeeUnmappedCode(g.Key.RawCode, g.Sum(x => x.Ms), g.Count(), lineStrict.GetValueOrDefault(g.Key.LineId), g.Key.LineId, lineNames.GetValueOrDefault(g.Key.LineId)))
            .OrderByDescending(x => x.Ms)
            .ToList();

        var products = await db.ProductionProducts.AsNoTracking().ToDictionaryAsync(x => x.Id, ct);
        var corrections = await runtime.ProductionCountCorrections.AsNoTracking()
            .Where(x => lineIds.Contains(x.LineId) && x.PeriodFrom < to && x.PeriodTo > from
                && (x.Status == CorrectionApprovalStatuses.Approved || x.Status == ""))
            .ToListAsync(ct);
        if (productId is int pid) corrections = corrections.Where(c => c.ProductId == pid).ToList();

        // 短区间：逐产线现算后合并；长区间：预聚合 + 最近 rawMax 天现算。
        var rawMax = Math.Max(1, _settings.OeeAnalyticsRawMaxDays) * DayMs;
        var detailFrom = to - from <= rawMax ? from : Math.Max(from, to - rawMax);
        var usedRollups = detailFrom > from;

        var storedKnown = true;

        var hourlyTrend = to - from <= 2 * DayMs;
        var hourRows = new List<OeeBreakdownRow>();
        var labels = Scada.Engine.Reports.ReportCultures.Display(_settings.ReportLocale);
        string HourLabel(long ts) => TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(ts), Zone).ToString("MM-dd HH:mm", labels);
        var parts = new List<OeeKpiResult>();
        var strictParts = new List<OeeKpiResult>();
        var looseParts = new List<OeeKpiResult>();
        // 预聚合只覆盖 detailFrom 之前的部分。一次查全部产线再分组：原来在 lines 循环里逐产线往返（N+1），
        // 多产线长区间报表会按产线数线性放大查询次数。
        var rollupsByLine = new Dictionary<int, List<OeeRollup>>();
        if (usedRollups)
        {
            await using var rollupDb = await runtimeFactory.CreateDbContextAsync(ct);
            var rollups = await rollupDb.OeeRollups.AsNoTracking()
                .Where(x => lineIds.Contains(x.LineId) && x.Granularity == OeeRollup.Hour && x.BucketTs >= from && x.BucketTs < detailFrom)
                .ToListAsync(ct);
            if (productId is int filterPid) rollups = rollups.Where(x => x.ProductId == filterPid).ToList();
            rollupsByLine = rollups.GroupBy(x => x.LineId).ToDictionary(g => g.Key, g => g.ToList());
        }
        foreach (var line in lines)
        {
            var lineEvents = events.Where(e => e.LineId == line.Id).ToList();
            var lineAnomalies = anomalies.Where(a => a.LineId == line.Id).ToList();
            var detailStrict = BuildIntervals(detailFrom, to, lineEvents, reasons, lineAnomalies, true);
            var detailLoose = BuildIntervals(detailFrom, to, lineEvents, reasons, lineAnomalies, false);
            var detailIntervals = (line.StateMapStrict ? detailStrict : detailLoose).ToList();
            var intervals = detailIntervals.ToList();
            var rollupIntervals = new List<OeeInterval>();
            // 本产线所属区域的排班窗口，供该产线的计划时间/班次裁剪使用。
            var windows = ExpandShifts(shiftsByArea.GetValueOrDefault(line.AreaId) ?? [], from, to);
            var lineCorrections = corrections.Where(c => c.LineId == line.Id).ToList();
            var counts = new List<OeeCountSlice>();
            foreach (var c in lineCorrections)
            {
                var ideal = line.ProductId is int p0 && products.TryGetValue(c.ProductId ?? p0, out var prod)
                    ? OeeMath.EffectiveIdealCycleSec(prod.RatedUnitsPerHour, prod.IdealCycleSec)
                    : OeeMath.EffectiveIdealCycleSec(line.RatedUnitsPerHour, line.IdealCycleSec);
                if (c.ProductId is int cp && products.TryGetValue(cp, out var p1))
                    ideal = OeeMath.EffectiveIdealCycleSec(p1.RatedUnitsPerHour, p1.IdealCycleSec);
                var target = line.TargetUnitsPerHour ?? 0;
                counts.Add(new OeeCountSlice(c.PeriodFrom, c.PeriodTo, c.GoodDelta, c.RejectDelta, c.ScrapDelta, ideal, target, c.ProductId,
                    c.ProductId is int id && products.TryGetValue(id, out var pn) ? pn.Name : null));
            }
            var lineRollups = rollupsByLine.GetValueOrDefault(line.Id) ?? [];
            if (usedRollups)
            {
                if (lineRollups.Any(r => r.FaultCount is null)) storedKnown = false;
                foreach (var r in lineRollups)
                    counts.Add(new OeeCountSlice(r.BucketTs, r.BucketTs + OeeMath.HourMs, r.GoodCount, r.RejectCount, r.ScrapCount, r.IdealCycleSec, r.TargetCount > 0 ? r.TargetCount : 0, r.ProductId));
                // 把预聚合时间合成伪区间（按 Run/Down/Fault/Setup/PlannedDown/Unknown）。
                foreach (var r in lineRollups)
                {
                    long t = r.BucketTs;
                    void Add(long ms, OeeStateKind k) { if (ms > 0) { rollupIntervals.Add(new OeeInterval(t, t + ms, k)); t += ms; } }
                    // 顺序近似：计划停机 → 故障 → 换型 → 停机 → 排除 → 运行（足以汇总时长）。
                    Add(r.PlannedDownMs, OeeStateKind.PlannedDown);
                    Add(r.FaultMs, OeeStateKind.Fault);
                    Add(r.SetupMs, OeeStateKind.Setup);
                    Add(r.DownMs - r.FaultMs - r.SetupMs, OeeStateKind.Stopped);
                    Add(r.UnknownMs, OeeStateKind.Unknown);
                    Add(r.RunMs, OeeStateKind.Running);
                }
                intervals.AddRange(rollupIntervals);
            }

            string DayLabel(long ts)
            {
                var local = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(ts), Zone);
                return local.ToString("yyyy-MM-dd", Scada.Engine.Reports.ReportCultures.Display(_settings.ReportLocale));
            }
            // 按本地日切分 byDay
            var dayRows = new List<OeeBreakdownRow>();
            for (var d = DayStart(from); d < to; d = NextDay(d))
            {
                var de = Math.Min(NextDay(d), to);
                if (de <= Math.Max(d, from)) continue;
                var a = Math.Max(d, from);
                var row = OeeMath.ComputeBucket(a, de, DayLabel(d), intervals, counts, OeeMath.PlannedSegments(a, de, windows), th, line.Id, line.Name);
                var hours = lineRollups.Where(r => r.BucketTs >= a && r.BucketTs < de).ToList();
                if (hours.Count > 0 && hours.All(r => r.FaultCount is not null))
                {
                    var detailCount = de > detailFrom
                        ? OeeMath.ComputeBucket(Math.Max(a, detailFrom), de, "", detailIntervals, [], OeeMath.PlannedSegments(Math.Max(a, detailFrom), de, windows), th, line.Id, line.Name).FaultCount
                        : 0;
                    var count = hours.Sum(r => r.FaultCount!.Value) + detailCount;
                    row = row with
                    {
                        FaultCount = count,
                        MtbfHours = count > 0 && row.RunMs > 0 ? row.RunMs / (double)count / OeeMath.HourMs : null,
                        MttrHours = count > 0 ? row.FaultMs / (double)count / OeeMath.HourMs : null
                    };
                }
                dayRows.Add(row);
            }

            // 小时趋势与 KPI 同口径：逐产线用本产线的区间与产量（含各自理想节拍）切小时，再跨产线合并
            if (hourlyTrend)
                for (var h = FloorHour(from); h < to; h += OeeMath.HourMs)
                {
                    var hs = Math.Max(h, from); var he = Math.Min(h + OeeMath.HourMs, to);
                    hourRows.Add(OeeMath.ComputeBucket(hs, he, HourLabel(h), intervals, counts, OeeMath.PlannedSegments(hs, he, windows), th, line.Id, line.Name));
                }
            // 先保留全部停机原因，合并后再取前 N，否则多产线合并时占比按截断后的总时长算
            var kpi = OeeMath.Analyze(from, to, now, intervals, counts, windows, th, line.Id, line.Name, fullPareto: true);
            if (usedRollups && lineRollups.All(r => r.FaultCount is not null))
            {
                var detailCount = OeeMath.ComputeBucket(detailFrom, to, "", detailIntervals, [], OeeMath.PlannedSegments(detailFrom, to, windows), th, line.Id, line.Name).FaultCount;
                var count = lineRollups.Sum(r => r.FaultCount!.Value) + detailCount;
                kpi = kpi with
                {
                    FaultCount = count,
                    MtbfHours = count > 0 && kpi.RunMs > 0 ? kpi.RunMs / (double)count / OeeMath.HourMs : null,
                    MttrHours = count > 0 ? kpi.FaultMs / (double)count / OeeMath.HourMs : null
                };
            }
            // 用时区日覆盖默认 UTC 日切
            kpi = kpi with { ByDay = dayRows };
            parts.Add(kpi);
            // 口径对比：同一批采集数据分别按严格与宽松口径各算一次，供旧站点确认后再切换。
            strictParts.Add(OeeMath.Analyze(from, to, now, detailStrict.Concat(rollupIntervals).ToList(), counts, windows, th, line.Id, line.Name));
            looseParts.Add(OeeMath.Analyze(from, to, now, detailLoose.Concat(rollupIntervals).ToList(), counts, windows, th, line.Id, line.Name));
        }

        var merged = MergeParts(parts, from, to, now, th, storedKnown);
        if (usedRollups && storedKnown)
        {
            var count = parts.Sum(p => p.FaultCount);
            merged = merged with
            {
                FaultCount = count,
                MtbfHours = count > 0 && merged.RunMs > 0 ? merged.RunMs / (double)count / OeeMath.HourMs : null,
                MttrHours = count > 0 ? merged.FaultMs / (double)count / OeeMath.HourMs : null
            };
        }
        // 趋势：≤2 天按小时，否则按本地日。
        var trend = hourlyTrend
            ? hourRows.GroupBy(r => r.From).OrderBy(g => g.Key).Select(g => SumDay(g.ToList(), th, storedKnown)).ToList()
            : merged.ByDay.ToList();

        var counterRows = counterEvents
            .Select(e => new OeeCounterEventRow(e.Id, e.LineId, lineNames.GetValueOrDefault(e.LineId), e.Ts, e.Counter, e.Kind, e.PrevValue, e.CurValue, e.Delta, e.Note))
            .ToList();
        var abnormalGaps = counterEvents
            .Where(e => e.Kind == "abnormal_decrease")
            .Select(e => new OeeDataGap(e.LineId, lineNames.GetValueOrDefault(e.LineId), e.Counter.ToLowerInvariant(), e.Ts, e.Ts, "counter_abnormal_decrease"))
            .ToList();
        if (abnormalGaps.Count > 0)
            merged = merged with { DataGaps = (merged.DataGaps ?? []).Concat(abnormalGaps).ToList() };

        var currentMode = lines.All(x => x.StateMapStrict) ? "strict" : lines.Any(x => x.StateMapStrict) ? "mixed" : "loose";
        var comparison = new OeeStrictComparison(currentMode,
            Summary("strict", MergeParts(strictParts, from, to, now, th, storedKnown)),
            Summary("loose", MergeParts(looseParts, from, to, now, th, storedKnown)));
        var ruleSnapshot = new OeeRuleSnapshot(
            Zone.Id, calendarVersion, th,
            allLines.Select(x => new OeeLineRuleSnapshot(x.Id, x.Name, x.AreaId, x.StateMapJson,
                x.StateMapStrict, x.StateFreshnessSec, x.CountFreshnessSec, x.CounterModulus, x.IdealCycleSec,
                x.RatedUnitsPerHour, x.TargetUnitsPerHour, x.ProductId, x.Enabled)).ToList(),
            products.Values.OrderBy(x => x.Id).Select(x => new OeeProductRuleSnapshot(x.Id, x.Name, x.IdealCycleSec, x.RatedUnitsPerHour)).ToList(),
            reasons.Values.OrderBy(x => x.Id).Select(x => new OeeReasonRuleSnapshot(x.Id, x.Code, x.Name, x.Category.ToString(),
                x.IsPlanned, x.Enabled)).ToList(),
            allShifts.Select(x => new OeeShiftRuleSnapshot(x.Id, x.Name, x.AreaId, x.StartMinute,
                x.EndMinute, x.Days, x.Enabled)).ToList());
        var rollupCount = rollupsByLine.Values.Sum(x => x.Count);
        var inputDigest = BusinessSemanticsHash.HashObject(new
        {
            from, to, lineIds = lineIds.OrderBy(x => x).ToArray(),
            events = events.OrderBy(x => x.Id).Select(x => new { x.Id, x.LineId, x.StartTs, x.EndTs, x.ReasonId, x.State, x.Confirmed, x.RawCode, x.Source }).ToList(),
            anomalies = anomalies.OrderBy(x => x.Id).Select(x => new { x.Id, x.LineId, x.StartTs, x.EndTs, x.Reason, x.RawCode }).ToList(),
            corrections = corrections.OrderBy(x => x.Id).Select(x => new { x.Id, x.LineId, x.ProductId, x.PeriodFrom, x.PeriodTo, x.GoodDelta, x.RejectDelta, x.ScrapDelta, x.Status }).ToList(),
            counters = counterEvents.OrderBy(x => x.Id).Select(x => new { x.Id, x.LineId, x.Ts, x.Counter, x.Kind, x.PrevValue, x.CurValue, x.Delta }).ToList(),
            rollups = rollupsByLine.Values.SelectMany(x => x).OrderBy(x => x.Granularity).ThenBy(x => x.LineId).ThenBy(x => x.BucketTs)
                .Select(x => new { x.Granularity, x.BucketTs, x.LineId, x.ProductId, x.PlannedMs, x.RunMs, x.DownMs, x.PlannedDownMs, x.FaultMs, x.FaultCount, x.SetupMs, x.UnknownMs, x.GoodCount, x.RejectCount, x.ScrapCount, x.IdealCycleSec, x.TargetCount }).ToList()
        });
        var resultHash = BusinessSemanticsHash.HashObject(new { merged, trend, comparison, unmappedCodes, counterRows });
        var provenance = new OeeProvenance(Zone.Id, calendarVersion, BusinessSemanticsHash.OeeRuleHash(ruleSnapshot),
            inputDigest, resultHash, now, events.Count, anomalies.Count, corrections.Count, rollupCount);
        return new OeeReport(merged, detailFrom, usedRollups, trend, th, !usedRollups || storedKnown,
            unmappedCodes, counterRows, comparison, provenance);
    }

    private static OeeCaliberSummary Summary(string mode, OeeKpiResult k) => new(mode,
        k.Availability, k.Performance, k.Quality, k.Oee,
        k.PlannedMs, k.RunMs, k.DownMs, k.ExcludedMs,
        k.Good, k.Reject, k.Scrap, k.Total, k.IdealSeconds, k.IdealCycleSec);

    // 多产线合并：汇总时间与产量后重算 A/P/Q。抽成静态方法是为了让故障计数是否可信
    // （faultCountsKnown）成为显式入参，而不是捕获一个在循环里被改写的局部变量。
    private static OeeKpiResult MergeParts(IReadOnlyList<OeeKpiResult> list, long from, long to, long now,
        OeeThresholds th, bool faultCountsKnown)
    {
        if (list.Count == 0) return Empty(from, to, now);
        if (list.Count == 1)
        {
            var one = list[0];
            var all = one.DowntimeParetoAll ?? one.DowntimePareto;
            return one with
            {
                DowntimePareto = OeeMath.Pareto(all.Where(x => !x.IsPlanned), th.TopN),
                DowntimeParetoAll = OeeMath.Pareto(all, th.TopN)
            };
        }
        long planned = 0, run = 0, down = 0, pdown = 0, fault = 0, setup = 0, outside = 0, excluded = 0;
        double good = 0, reject = 0, scrap = 0, target = 0, idealW = 0, idealT = 0, idealSeconds = 0;
        var pareto = new Dictionary<string, OeeDowntimeItem>();
        var faults = new List<OeeFaultItem>();
        var dataGaps = new List<OeeDataGap>();
        foreach (var p in list)
        {
            planned += p.PlannedMs; run += p.RunMs; down += p.DownMs; pdown += p.PlannedDownMs; fault += p.FaultMs; setup += p.SetupMs; outside += p.OutsideMs; excluded += p.ExcludedMs;
            good += p.Good; reject += p.Reject; scrap += p.Scrap; target += p.Target;
            idealSeconds += p.IdealSeconds;
            if (p.IdealCycleSec is > 0 && p.RunMs > 0) { idealW += p.IdealCycleSec.Value * p.RunMs; idealT += p.RunMs; }
            // 合并必须用「全部停机」这一份，否则计划停机在单线 fullPareto 阶段被保留、却在这里被漏掉。
            foreach (var d in p.DowntimeParetoAll ?? p.DowntimePareto)
            {
                var key = d.ReasonId?.ToString(CultureInfo.InvariantCulture) ?? d.Code;
                if (!pareto.TryGetValue(key, out var cur)) pareto[key] = d;
                else pareto[key] = d with { Ms = cur.Ms + d.Ms, Hours = cur.Hours + d.Hours, Count = cur.Count + d.Count };
            }
            faults.AddRange(p.Faults);
            if (p.DataGaps is { Count: > 0 }) dataGaps.AddRange(p.DataGaps);
        }
        var total = good + reject + scrap;
        var ideal = idealT > 0 ? idealW / idealT : (double?)null;
        var avail = planned > 0 ? run / (double)planned : (double?)null;
        double? perf = null, perfRaw = null; var over = false; var clamped = false;
        if (run > 0 && idealSeconds > 0 && total > 0)
        {
            perfRaw = idealSeconds / (run / 1000.0);
            perf = perfRaw;
            if (perf > 1) { over = true; if (th.ClampPerformance) { perf = 1; clamped = true; } }
        }
        else if (run > 0 && total == 0) perf = 0;
        var quality = total > 0 ? good / total : (double?)null;
        double? oee = avail is double a && perf is double p0 && quality is double q ? a * p0 * q : null;
        var allPareto = OeeMath.Pareto(pareto.Values, th.TopN);
        var paretoList = OeeMath.Pareto(pareto.Values.Where(x => !x.IsPlanned), th.TopN);
        double? mtbf = faults.Count > 0 && run > 0 ? run / (double)faults.Count / OeeMath.HourMs : null;
        double? mttr = faults.Count > 0 ? faults.Average(f => f.Ms) / OeeMath.HourMs : null;
        return new OeeKpiResult(from, to, now, (to - from) / (double)OeeMath.HourMs,
            planned, run, down, pdown, fault, setup, outside, good, reject, scrap, total,
            avail, perf, quality, oee, ideal, target, target > 0 ? total / target * 100 : null,
            total > 0 ? (reject + scrap) / total : null, mtbf, mttr, faults.Count, over, clamped,
            paretoList, faults, list.SelectMany(x => x.ByShift).ToList(), list.SelectMany(x => x.ByProduct).ToList(),
            list.SelectMany(x => x.ByDay).GroupBy(d => d.From).Select(g => SumDay(g.ToList(), th, faultCountsKnown)).ToList(),
            idealSeconds, perfRaw, allPareto, dataGaps, excluded);
    }

    private static OeeBreakdownRow SumDay(List<OeeBreakdownRow> rows, OeeThresholds t, bool faultCountsKnown)
    {
        if (rows.Count == 1) return rows[0];
        var counts = faultCountsKnown ? rows.Select(r => (int?)r.FaultCount).ToList() : null;
        return OeeMath.FromRollups(rows[0].From, rows[0].To, rows[0].Label,
            rows.Select(r => (r.PlannedMs, r.RunMs, r.DownMs, r.PlannedDownMs, r.FaultMs, r.SetupMs, r.Good, r.Reject, r.Scrap, r.IdealCycleSec ?? 0, r.Target)), t,
            faultCounts: counts, excludedMs: rows.Sum(r => r.ExcludedMs));
    }

    private static OeeKpiResult Empty(long from, long to, long now) => new(
        from, to, now, (to - from) / (double)OeeMath.HourMs,
        0, 0, 0, 0, 0, 0, to - from, 0, 0, 0, 0,
        null, null, null, null, null, 0, 0, 0, null, null, 0, false, false,
        [], [], [], [], []);
}
