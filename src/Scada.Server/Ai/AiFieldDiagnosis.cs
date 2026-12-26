using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Engine.History;
using Scada.Engine.Oee;
using Scada.Engine.Traceability;
using Scada.Server.Endpoints;

namespace Scada.Server.Ai;

/// <summary>交班草稿生成时复用的诊断入参（与三类只读诊断查询的参数一一对应）。</summary>
public sealed record FieldDiagnosisQuery(
    string Source,
    int? LineId = null,
    int? AreaId = null,
    int? ShiftId = null,
    long? At = null,
    int? Top = null,
    int? AlarmId = null,
    int? WindowMinutes = null,
    string? Sn = null,
    int? JobId = null,
    long? From = null,
    long? To = null);

/// <summary>
/// 现场诊断三类只读查询（本班最久停机 / 报警发生前后 N 分钟 / 这个 SN 为什么判 NG）。
///
/// 约束：
/// - 只读取配置库、运行时库与历史库，不写任何表、不调用控制/写入接口。
/// - 所有数据按调用者的区域权限过滤；显式请求越权对象返回 403，不返回对象数据。
/// - 可验证的事实放 VerifiedSequence（带记录类型/记录 ID/原始记录链接），
///   待检查的原因放 CheckCandidates（带依据），数据缺口放 Gaps；没有数据就列出缺口，不编造原因。
/// </summary>
public static class AiFieldDiagnosis
{
    public const string SourceShiftDowntime = "shift-downtime";
    public const string SourceAlarmContext = "alarm-context";
    public const string SourceSnNg = "sn-ng";
    public const string DraftEndpoint = "/api/handover/drafts/from-diagnosis";

    private static readonly string[] Sources = [SourceShiftDowntime, SourceAlarmContext, SourceSnNg];

    // ── 公共入口（交班草稿复用）────────────────────────────────────────────────

    public static async Task<AiDiagnosisResult> RunAsync(FieldDiagnosisQuery query, AccessContext access, IServiceProvider sp, CancellationToken ct)
    {
        var source = NormalizeSource(query.Source);
        if (source is null) return AiDiagnosisResult.Fail(400, $"未知的诊断类型：{query.Source}（可选：shift-downtime / alarm-context / sn-ng）");
        return source switch
        {
            SourceShiftDowntime => await ShiftDowntimeAsync(query.LineId, query.AreaId, query.ShiftId,
                query.At is long at ? at.ToString(CultureInfo.InvariantCulture) : null, query.Top, access, sp, ct),
            SourceAlarmContext => await AlarmContextAsync(query.AlarmId, query.WindowMinutes, access, sp, ct),
            _ => await SnNgAsync(query.Sn, query.JobId,
                query.From is long from ? from.ToString(CultureInfo.InvariantCulture) : null,
                query.To is long to ? to.ToString(CultureInfo.InvariantCulture) : null, access, sp, ct)
        };
    }

    public static string? NormalizeSource(string? source)
    {
        var value = source?.Trim().ToLowerInvariant();
        return Sources.Contains(value) ? value : null;
    }

    // ── 本班最久停机 ───────────────────────────────────────────────────────────

    public static async Task<AiDiagnosisResult> ShiftDowntimeAsync(
        int? lineId, int? areaId, int? shiftId, string? at, int? top, AccessContext access, IServiceProvider sp, CancellationToken ct)
    {
        if (lineId is <= 0) return AiDiagnosisResult.Fail(400, "lineId 必须大于 0");
        if (areaId is <= 0) return AiDiagnosisResult.Fail(400, "areaId 必须大于 0");
        if (shiftId is <= 0) return AiDiagnosisResult.Fail(400, "shiftId 必须大于 0");

        var cfg = sp.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
        var runtimeFactory = sp.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();
        var oee = sp.GetRequiredService<OeeService>();
        var now = ScadaTime.NowMs();
        var atMs = EndpointHelpers.ParseTime(at, now);
        var take = Math.Clamp(top ?? 5, 1, 20);
        var zone = oee.Zone;

        await using var db = await cfg.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);

        if (areaId is int aid && !access.Has(Permission.View, aid)) return AiDiagnosisResult.Fail(403, $"无权访问区域：{aid}");

        var allLines = await db.ProductionLines.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);
        ProductionLine? requestedLine = null;
        if (lineId is int lid)
        {
            requestedLine = allLines.FirstOrDefault(x => x.Id == lid);
            if (requestedLine is null) return AiDiagnosisResult.Fail(404, $"产线不存在：{lid}");
            if (!access.Has(Permission.View, requestedLine.AreaId)) return AiDiagnosisResult.Fail(403, $"无权访问产线：{lid}");
        }
        var lines = allLines.Where(x => access.Has(Permission.View, x.AreaId)
            && (requestedLine is null || x.Id == requestedLine.Id)
            && (areaId is null || x.AreaId == areaId)).ToList();

        var shiftsAll = await db.ProductionShifts.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);
        if (shiftId is int sid)
        {
            var requested = shiftsAll.FirstOrDefault(x => x.Id == sid);
            if (requested is null) return AiDiagnosisResult.Fail(404, $"班次不存在：{sid}");
            if (!access.Has(Permission.View, requested.AreaId)) return AiDiagnosisResult.Fail(403, $"无权访问班次：{sid}");
            if (!requested.Enabled) return AiDiagnosisResult.Fail(400, $"班次 {sid} 已停用，不能用于本班诊断");
        }
        var enabledShifts = shiftsAll.Where(x => x.Enabled).ToList();
        var reasons = await db.DowntimeReasons.AsNoTracking().ToDictionaryAsync(x => x.Id, ct);
        var areaNames = await db.Areas.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Name, ct);

        var nowLocal = LocalTime(now, zone);
        var gaps = new List<AiDiagnosisGap>();
        var events = new List<AiDowntimeItem>();
        var verified = new List<AiDiagnosisEvent>();
        var checks = new List<AiDiagnosisCheckCandidate>();
        var devices = new List<AiDiagnosisDevice>();
        var rawLinks = new List<AiDiagnosisRawLink>();
        var lineWindows = new Dictionary<int, OeeShiftWindow>();
        var unconfirmedCount = 0;
        var lineCountWithoutShift = 0;

        foreach (var line in lines)
        {
            devices.Add(new AiDiagnosisDevice(line.Id, line.Name, line.AreaId, areaNames.GetValueOrDefault(line.AreaId), "productionLine"));
            var candidates = enabledShifts.Where(s => s.AreaId == line.AreaId && (shiftId is null || s.Id == shiftId)).ToList();
            var windows = oee.ExpandShifts(candidates, atMs - 2 * OeeService.DayMs, atMs + 2 * OeeService.DayMs);
            var covering = windows.Where(w => w.StartTs <= atMs && atMs < w.EndTs)
                .OrderByDescending(w => w.StartTs).ThenBy(w => w.ShiftId).ToList();
            if (covering.Count == 0)
            {
                lineCountWithoutShift++;
                gaps.Add(new AiDiagnosisGap("no_shift_configured",
                    $"产线「{line.Name}」在参考时间 {LocalTime(atMs, zone)} 不处于任何已启用的班次内，无法确定本班",
                    LineId: line.Id));
                continue;
            }
            if (covering.Count > 1)
                gaps.Add(new AiDiagnosisGap("shift_overlap",
                    $"产线「{line.Name}」在参考时间同时落在 {covering.Count} 个班次内（{string.Join("、", covering.Select(w => w.ShiftName))}）；已按开始时间最晚的班次「{covering[0].ShiftName}」计算",
                    LineId: line.Id));
            var win = covering[0];
            lineWindows[line.Id] = win;

            verified.Add(new AiDiagnosisEvent(win.StartTs, "shift_start", $"本班开始：{win.ShiftName}",
                $"产线「{line.Name}」班次窗口 {LocalTime(win.StartTs, zone)} – {LocalTime(win.EndTs, zone)}"));

            var lineEvents = await runtime.DowntimeEvents.AsNoTracking()
                .Where(x => x.LineId == line.Id && x.StartTs < atMs && (x.EndTs == null || x.EndTs > win.StartTs))
                .OrderBy(x => x.StartTs).ThenBy(x => x.Id).ToListAsync(ct);

            foreach (var e in lineEvents)
            {
                var a = Math.Max(e.StartTs, win.StartTs);
                var b = Math.Min(e.EndTs ?? atMs, atMs);
                if (b <= a) continue;
                var ongoing = e.EndTs is null || e.EndTs > atMs;
                var clipped = e.StartTs < win.StartTs || (e.EndTs is long endTs && endTs > atMs);
                reasons.TryGetValue(e.ReasonId ?? 0, out var r);
                var kind = r?.IsPlanned == true ? OeeStateKind.PlannedDown : OeeService.ToKind(e.State, false);
                if (r?.Category == OeeLossCategory.Performance && e.State != LineState.Fault) kind = OeeStateKind.Setup;
                if (kind == OeeStateKind.Running) continue;

                var duration = b - a;
                var ui = $"/oee?from={win.StartTs}&to={atMs}&lineId={line.Id}&shiftId={win.ShiftId}&areaId={line.AreaId}";
                var api = $"/api/oee/downtimes?from={win.StartTs}&to={atMs}&lineId={line.Id}";

                if (!e.Confirmed)
                {
                    unconfirmedCount++;
                    gaps.Add(new AiDiagnosisGap("unconfirmed_downtime",
                        $"停机事件 #{e.Id}（产线「{line.Name}」，{LocalTime(a, zone)}–{(ongoing ? "未恢复" : LocalTime(b, zone))}，{Minutes(duration)} 分钟）是未确认候选，OEE 报表不计入，已从本次排名排除",
                        a, b, LineId: line.Id, EventId: e.Id));
                    continue;
                }

                events.Add(new AiDowntimeItem(e.Id, line.Id, line.Name, line.AreaId, win.ShiftId, win.ShiftName,
                    e.StartTs, e.EndTs, a, b, duration, Math.Round(duration / 60000.0, 2), ongoing, clipped,
                    e.State.ToString(), kind.ToString(), e.Source, true,
                    e.ReasonId, r?.Code, r?.Name, r?.IsPlanned ?? false, r?.Category.ToString(),
                    e.AlarmEventId, e.Note, ui, api));

                var reasonText = r?.Name ?? (e.ReasonId is null ? "未填写原因" : $"原因 #{e.ReasonId}（已删除）");
                var recordId = e.Id.ToString(CultureInfo.InvariantCulture);
                verified.Add(new AiDiagnosisEvent(a, "downtime_start", $"停机开始 · {line.Name}（{reasonText}）",
                    $"停机事件 #{e.Id}，状态 {e.State}，来源 {e.Source}，已确认{(clipped ? "；事件跨越班次/诊断边界，已按时窗裁剪" : "")}",
                    "DowntimeEvent", recordId, api));
                if (ongoing)
                    verified.Add(new AiDiagnosisEvent(b, "downtime_ongoing", $"截至参考时间仍停机 · {line.Name}",
                        $"停机事件 #{e.Id} 在 {LocalTime(atMs, zone)} 尚未恢复，已按截至参考时间计 {Minutes(duration)} 分钟",
                        "DowntimeEvent", recordId, api));
                else
                    verified.Add(new AiDiagnosisEvent(b, "downtime_end", $"停机结束 · {line.Name}（{reasonText}）",
                        $"停机事件 #{e.Id} 恢复，持续 {Minutes(duration)} 分钟", "DowntimeEvent", recordId, api));

                if (e.ReasonId is null)
                    gaps.Add(new AiDiagnosisGap("missing_reason",
                        $"停机事件 #{e.Id}（产线「{line.Name}」，{Minutes(duration)} 分钟）已确认但未填写停机原因，原因未知（未作推断）",
                        a, b, LineId: line.Id, EventId: e.Id));
                else if (r is null)
                    gaps.Add(new AiDiagnosisGap("missing_reason",
                        $"停机事件 #{e.Id}（产线「{line.Name}」，{Minutes(duration)} 分钟）引用的停机原因 #{e.ReasonId} 不存在或已删除，原因未知（未作推断）",
                        a, b, LineId: line.Id, EventId: e.Id));
            }
        }

        var ordered = events.OrderByDescending(x => x.DurationMs).ThenBy(x => x.ClippedStartTs).ThenBy(x => x.EventId).ToList();
        var longest = ordered.FirstOrDefault();
        var topItems = ordered.Take(take).ToList();
        var primaryLineId = longest?.LineId ?? lineWindows.Keys.OrderBy(x => x).Cast<int?>().FirstOrDefault();
        var primaryWindow = primaryLineId is int plid && lineWindows.TryGetValue(plid, out var pw) ? pw : null;
        var primaryLine = primaryLineId is int pline ? lines.FirstOrDefault(x => x.Id == pline) : null;

        verified.Add(new AiDiagnosisEvent(atMs, "measured_to", "诊断截止（参考时间）",
            "本班停机按 [班次开始, 参考时间) 内已确认的停机事件裁剪计时；未确认候选不计入"));

        // 待检查的原因（不是结论）：针对最久事件与重复发生的原因给出核查方向。
        if (longest is not null)
        {
            var longestLink = longest.UiPath;
            var longestId = longest.EventId.ToString(CultureInfo.InvariantCulture);
            if (longest.ReasonName is not null)
                checks.Add(new AiDiagnosisCheckCandidate("停机根因",
                    $"核对停机原因「{longest.ReasonName}」是否属实，并排查具体根因",
                    $"停机事件 #{longest.EventId}（来源 {longest.Source}，状态 {longest.State}，已确认）记录的是停机原因分类，不是根因结论",
                    longestLink, "DowntimeEvent", longestId));
            else
                checks.Add(new AiDiagnosisCheckCandidate("停机原因",
                    $"核实停机事件 #{longest.EventId} 的实际停机原因并补录（当前未填写原因）",
                    $"停机事件 #{longest.EventId} 已确认并计入停机时长，但未关联有效停机原因，原因未知",
                    longestLink, "DowntimeEvent", longestId));
            if (longest.AlarmEventId is int alarmId)
                checks.Add(new AiDiagnosisCheckCandidate("关联报警",
                    $"检查关联报警 #{alarmId} 的触发原因与规则说明",
                    $"停机事件 #{longest.EventId} 的 AlarmEventId 指向报警 #{alarmId}（记录字段，未经现场核实）",
                    $"/alarms?focus={alarmId}"));
            foreach (var group in ordered.Where(x => x.ReasonName is not null).GroupBy(x => x.ReasonId).Where(g => g.Count() >= 2).Take(3))
            {
                var ids = string.Join("、", group.Select(x => $"#{x.EventId}"));
                checks.Add(new AiDiagnosisCheckCandidate("重复停机",
                    $"同一停机原因「{group.First().ReasonName}」本班已发生 {group.Count()} 次，建议检查上次处理后是否真正消除",
                    $"停机事件 {ids}（已确认）在班次窗口内重复出现",
                    group.First().UiPath));
            }
        }
        else if (unconfirmedCount > 0)
        {
            checks.Add(new AiDiagnosisCheckCandidate("未确认停机",
                "核实未确认的停机候选事件的实际原因，确认后才会计入 OEE",
                $"本班存在 {unconfirmedCount} 条未确认停机候选（见 gaps.unconfirmed_downtime）"));
        }
        if (lineCountWithoutShift > 0)
            checks.Add(new AiDiagnosisCheckCandidate("班次配置",
                "检查 OEE 班次配置（区域、星期、时间段与启用状态），补齐后才能在对应班次确定本班",
                $"有 {lineCountWithoutShift} 条产线在参考时间没有可用班次（见 gaps.no_shift_configured）",
                "/oee"));
        if (longest is null && unconfirmedCount == 0 && lineWindows.Count > 0)
        {
            var stateLine = lines.FirstOrDefault(x => lineWindows.ContainsKey(x.Id) && x.StateTagId is not null);
            if (stateLine is not null)
                checks.Add(new AiDiagnosisCheckCandidate("停机采集",
                    $"若现场确有停机，核对产线「{stateLine.Name}」状态测点 #{stateLine.StateTagId} 的状态映射与事件采集",
                    "本班没有已确认的停机事件"));
        }

        var sortedVerified = SortEvents(verified);
        if (primaryWindow is not null && primaryLine is not null)
        {
            foreach (var item in topItems)
                rawLinks.Add(new AiDiagnosisRawLink("downtimeEvent", item.EventId.ToString(CultureInfo.InvariantCulture),
                    $"停机事件 #{item.EventId} · {item.LineName}", item.UiPath, item.ApiPath));
        }

        var shiftText = primaryWindow is not null ? $"班次「{primaryWindow.ShiftName}」" : "本班";
        string summary;
        bool hasAnswer = lineWindows.Count > 0;
        if (lines.Count == 0)
            summary = areaId is int noArea ? $"当前账号在区域 {noArea} 下没有可见的产线，无法回答本班最久停机。" : "当前账号没有可见的产线，无法回答本班最久停机。";
        else if (!hasAnswer)
            summary = $"无法确定本班：参考时间 {LocalTime(atMs, zone)} 不在任何可见产线的已启用班次内（见 gaps），未给出停机结论。";
        else if (longest is not null)
        {
            var endText = longest.Ongoing ? "截至参考时间未恢复" : LocalTime(longest.ClippedEndTs, zone);
            var reasonText = longest.ReasonName is not null ? $"「{longest.ReasonName}」" : "未填写原因的停机";
            var plannedText = longest.IsPlanned ? "（计划停机）" : "";
            var partial = lineCountWithoutShift > 0 ? $"另有 {lineCountWithoutShift} 条产线无可用班次未纳入统计。" : "";
            summary = $"本班（{shiftText}，{LocalTime(primaryWindow!.StartTs, zone)}–{LocalTime(primaryWindow.EndTs, zone)}，截至 {LocalTime(atMs, zone)}）已确认停机事件 {ordered.Count} 条；" +
                      $"最久一次为产线「{longest.LineName}」的{reasonText}{plannedText}：{Minutes(longest.DurationMs)} 分钟（{LocalTime(longest.ClippedStartTs, zone)}–{endText}，事件 #{longest.EventId}）。{partial}";
        }
        else
        {
            var tail = unconfirmedCount > 0 ? $"另有 {unconfirmedCount} 条未确认停机候选未计入（见 gaps）。" : "";
            var partial = lineCountWithoutShift > 0 ? $"另有 {lineCountWithoutShift} 条产线无可用班次未纳入统计。" : "";
            summary = $"本班（{shiftText}，截至 {LocalTime(atMs, zone)}）没有已确认的停机事件。{tail}{partial}";
        }

        var qualityStatus = lines.Count == 0 || !hasAnswer ? "insufficient" : gaps.Count > 0 ? "partial" : "complete";
        var qualitySummary = qualityStatus switch
        {
            "insufficient" => "没有可用的班次窗口，无法确定本班。",
            "partial" => $"发现 {gaps.Count} 项数据缺口/未计入项（见 gaps），结论只基于已确认且在班次窗口内的记录。",
            _ => "已确认停机事件均来自停机记录，未发现数据缺口。"
        };

        AiDiagnosisTimeRange range = primaryWindow is not null
            ? new AiDiagnosisTimeRange(primaryWindow.StartTs, atMs, atMs, primaryWindow.EndTs, primaryWindow.ShiftId, primaryWindow.ShiftName, null,
                "班次窗口 [ShiftStart, ShiftEnd)，截至于参考时间 at")
            : new AiDiagnosisTimeRange(atMs, atMs, atMs, null, null, null, null, "参考时间不在任何已启用班次内，未能确定时间范围");
        AiDiagnosisReportLink? report = primaryWindow is not null && primaryLine is not null
            ? new AiDiagnosisReportLink("OEE 分析报表（同口径核对）",
                $"/oee?from={primaryWindow.StartTs}&to={atMs}&lineId={primaryLine.Id}&shiftId={primaryWindow.ShiftId}&areaId={primaryLine.AreaId}",
                $"/api/oee/analytics?from={primaryWindow.StartTs}&to={atMs}&lineId={primaryLine.Id}&shiftId={primaryWindow.ShiftId}")
            : null;

        var body = new Dictionary<string, object?>(StringComparer.Ordinal) { ["source"] = SourceShiftDowntime };
        if (lineId is int bl) body["lineId"] = bl;
        if (areaId is int ba) body["areaId"] = ba;
        if (shiftId is int bs) body["shiftId"] = bs;
        body["at"] = atMs;
        body["top"] = take;

        var answer = new AiShiftDowntimeAnswer(
            SourceShiftDowntime, "本班最久停机", now, range,
            new AiShiftDowntimeConclusion(hasAnswer, summary, longest, topItems, ordered.Count, unconfirmedCount, lines.Count, lineCountWithoutShift, atMs),
            devices, sortedVerified, checks,
            new AiDiagnosisQuality(qualityStatus, qualitySummary, gaps.Count),
            gaps, new AiDiagnosisLinks(rawLinks, report, new AiDiagnosisDraftLink("POST", DraftEndpoint, body)));
        return AiDiagnosisResult.Ok(answer);
    }

    // ── 报警发生前后 N 分钟 ─────────────────────────────────────────────────────

    public static async Task<AiDiagnosisResult> AlarmContextAsync(int? alarmId, int? windowMinutes, AccessContext access, IServiceProvider sp, CancellationToken ct)
    {
        if (alarmId is null or <= 0) return AiDiagnosisResult.Fail(400, "请指定有效的 alarmId");
        var windowMin = Math.Clamp(windowMinutes ?? 5, 1, 30);
        var windowMs = windowMin * 60_000L;

        var cfg = sp.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
        var runtimeFactory = sp.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();
        var history = sp.GetRequiredService<HistoryQueryService>();
        var collector = sp.GetService(typeof(ICollectorControl)) as ICollectorControl;
        var oee = sp.GetRequiredService<OeeService>();
        var ai = sp.GetRequiredService<IOptions<AiOptions>>().Value;
        var now = ScadaTime.NowMs();
        var zone = oee.Zone;

        await using var db = await cfg.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);

        var alarm = await runtime.AlarmEvents.AsNoTracking().SingleOrDefaultAsync(x => x.Id == alarmId.Value, ct);
        if (alarm is null) return AiDiagnosisResult.Fail(404, $"报警不存在：{alarmId}");

        // 区域判定：DeviceId → TagId.DeviceId → Device.AreaId；无设备信息的系统报警按全局 View 判定。
        var devices = await db.Devices.AsNoTracking().Select(x => new { x.Id, x.Name, x.AreaId }).ToListAsync(ct);
        var deviceById = devices.ToDictionary(x => x.Id);
        var tagDevice = await db.Tags.AsNoTracking().Where(x => x.DeviceId != null).Select(x => new { x.Id, DeviceId = x.DeviceId!.Value }).ToDictionaryAsync(x => x.Id, x => x.DeviceId, ct);
        var areaNames = await db.Areas.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        var primaryTag = alarm.TagId is int ptid ? await db.Tags.AsNoTracking().SingleOrDefaultAsync(x => x.Id == ptid, ct) : null;
        var deviceId = alarm.DeviceId ?? (primaryTag is not null && primaryTag.DeviceId is int d ? d : null);
        int? deviceArea = deviceId is int did && deviceById.TryGetValue(did, out var dev) ? dev.AreaId
            : primaryTag is not null ? (primaryTag.AreaId is int ta ? ta : null) : null;
        var visible = deviceArea is int da ? access.Has(Permission.View, da) : access.HasAny(Permission.View);
        if (!visible) return AiDiagnosisResult.Fail(403, $"无权访问报警：{alarmId}");

        var from = alarm.StartTs - windowMs;
        var to = alarm.EndTs is long alarmEnd
            ? Math.Max(alarmEnd, alarm.StartTs) + windowMs
            : Math.Min(Math.Max(now, alarm.StartTs), alarm.StartTs + windowMs);
        var gaps = new List<AiDiagnosisGap>();
        var maxRangeMs = (long)TimeSpan.FromDays(Math.Clamp(ai.MaxRangeDays, 1, 366)).TotalMilliseconds;
        if (to - from > maxRangeMs)
        {
            to = from + maxRangeMs;
            gaps.Add(new AiDiagnosisGap("window_truncated", $"报警持续过长，窗口已截断为 {ai.MaxRangeDays} 天以内", from, to));
        }
        if (alarm.EndTs is null)
            gaps.Add(new AiDiagnosisGap("alarm_still_active", $"报警在数据时刻 {LocalTime(now, zone)} 尚未恢复，无法确认恢复时刻；窗口按开始时刻 + {windowMin} 分钟截断", alarm.StartTs, now));

        bool AlarmVisible(AlarmEvent a)
        {
            if (a.TagId is int t && tagDevice.TryGetValue(t, out var td) && deviceById.TryGetValue(td, out var dv))
                return access.Has(Permission.View, dv.AreaId);
            if (a.DeviceId is int ad && deviceById.TryGetValue(ad, out var dv2))
                return access.Has(Permission.View, dv2.AreaId);
            return access.HasAny(Permission.View);
        }
        bool TagVisible(Tag t)
        {
            if (t.DeviceId is int td && deviceById.TryGetValue(td, out var dv))
                return access.Has(Permission.View, dv.AreaId);
            return t.AreaId is int ta ? access.Has(Permission.View, ta) : access.HasAny(Permission.View);
        }

        // 相关报警：与窗口重叠、当前账号可见、排除本次报警本身；跨区域报警不返回（也不计入数量）。
        var overlapping = await runtime.AlarmEvents.AsNoTracking()
            .Where(x => x.Id != alarm.Id && x.StartTs <= to && (x.EndTs == null || x.EndTs >= from))
            .OrderBy(x => x.StartTs).ThenBy(x => x.Id).Take(200).ToListAsync(ct);
        var relatedVisible = overlapping.Where(AlarmVisible).Take(50).ToList();

        var ruleIds = relatedVisible.Select(x => x.RuleId).Append(alarm.RuleId).Where(x => x != null).Select(x => x!.Value).Distinct().ToList();
        var rules = ruleIds.Count == 0
            ? new Dictionary<int, AlarmRule>()
            : await db.AlarmRules.AsNoTracking().Where(x => ruleIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        rules.TryGetValue(alarm.RuleId ?? 0, out var primaryRule);

        // 设备信息与在线状态
        var deviceItems = new List<AiDiagnosisDevice>();
        if (deviceId is int dvid && deviceById.TryGetValue(dvid, out var devInfo))
        {
            var st = collector?.GetStatuses().FirstOrDefault(x => x.DeviceId == dvid);
            deviceItems.Add(new AiDiagnosisDevice(devInfo.Id, devInfo.Name, devInfo.AreaId, areaNames.GetValueOrDefault(devInfo.AreaId), "alarmSourceDevice",
                st?.Online, st?.LastPollTs, st?.Error));
        }

        // 需要读取趋势的测点：报警测点 + 同设备其他测点（最多 6 个）
        var signalTags = new List<Tag>();
        if (primaryTag is not null && TagVisible(primaryTag)) signalTags.Add(primaryTag);
        if (deviceId is int sigDev)
        {
            var devTags = await db.Tags.AsNoTracking().Where(t => t.DeviceId == sigDev).OrderBy(t => t.Id).Take(12).ToListAsync(ct);
            foreach (var t in devTags)
                if (signalTags.Count < 6 && signalTags.All(x => x.Id != t.Id) && TagVisible(t)) signalTags.Add(t);
        }
        if (alarm.TagId is not null && signalTags.All(x => x.Id != alarm.TagId))
            gaps.Add(new AiDiagnosisGap("alarm_tag_missing",
                $"报警 #{alarm.Id} 关联的测点 #{alarm.TagId} 不存在、已删除或当前账号无权查看，无法读取前后趋势", TagId: alarm.TagId));

        HistoryQueryResult? historyResult = null;
        if (signalTags.Count > 0)
        {
            try { historyResult = await history.QueryRawExactResultAsync(signalTags.Select(t => t.Id).ToArray(), from, to, ct); }
            catch (HistoryQueryException ex)
            {
                gaps.Add(new AiDiagnosisGap("history_rejected", $"历史查询被拒绝：{ex.Message}（{ex.Code}）", from, to));
            }
        }

        var tagNames = signalTags.ToDictionary(t => t.Id, t => t.Name);
        string TagLabel(int? tagId) => tagId is int id && tagNames.TryGetValue(id, out var n) ? $"#{id}（{n}）" : $"#{tagId}";

        // 历史缺口（缺失区间 / 非 Good 质量 / 拒收 / 丢弃 / 仿真）
        var historyGapsByTag = new Dictionary<int, List<AiDiagnosisGap>>();
        foreach (var g in historyResult?.Gaps ?? [])
        {
            var kind = g.Kind switch
            {
                HistoryGapKind.Missing => "missing_history",
                HistoryGapKind.BadQuality or HistoryGapKind.InvalidQuality => "bad_quality",
                HistoryGapKind.Rejected or HistoryGapKind.SampleRejected => "history_rejected",
                HistoryGapKind.GapMarkerRejected => "history_gap_marker_rejected",
                HistoryGapKind.SpoolDropped => "history_spool_dropped",
                HistoryGapKind.DatabaseFailure or HistoryGapKind.RecoveryPending or HistoryGapKind.RecoveryCompleted => "history_database_failure",
                HistoryGapKind.Quarantined => "history_quarantined",
                HistoryGapKind.Disconnected or HistoryGapKind.DeviceOffline => "device_offline",
                HistoryGapKind.Simulated => "simulated_data",
                _ => "history_gap"
            };
            var kindText = g.Kind switch
            {
                HistoryGapKind.Missing => "区间内无采样数据",
                HistoryGapKind.BadQuality or HistoryGapKind.InvalidQuality => "采样质量为非 Good",
                HistoryGapKind.Rejected or HistoryGapKind.SampleRejected => "历史写入被拒绝",
                HistoryGapKind.GapMarkerRejected => "缺口标记队列溢出（诊断事件）",
                HistoryGapKind.SpoolDropped => "历史暂存被丢弃",
                HistoryGapKind.DatabaseFailure => g.RecoveryStatus == HistoryGapRecoveryStatus.Completed ? "数据库异常（已补传恢复）" : "数据库异常（等待补传恢复）",
                HistoryGapKind.RecoveryPending => "等待补传恢复",
                HistoryGapKind.RecoveryCompleted => "补传完成",
                HistoryGapKind.Quarantined => "历史损坏数据已隔离",
                HistoryGapKind.Disconnected or HistoryGapKind.DeviceOffline => "设备离线",
                HistoryGapKind.Simulated => "仿真数据区间",
                _ => "历史缺口"
            };
            var detail = g.TagId is int gTag ? $"测点 {TagLabel(gTag)}：{g.Detail ?? kindText}" : $"历史库级缺口：{g.Detail ?? kindText}";
            var gap = new AiDiagnosisGap(kind, detail, g.From, g.To, g.TagId);
            gaps.Add(gap);
            if (g.TagId is int gt)
            {
                if (!historyGapsByTag.TryGetValue(gt, out var list)) historyGapsByTag[gt] = list = [];
                list.Add(gap);
            }
        }

        // 报警监控缺口（报警订阅漏样本/拒收导致边沿可能缺失）
        var monitoringGaps = await runtime.AlarmMonitoringGaps.AsNoTracking()
            .Where(x => x.StartTs <= to && (x.EndTs == null || x.EndTs >= from))
            .OrderBy(x => x.StartTs).ThenBy(x => x.Id).Take(50).ToListAsync(ct);
        foreach (var mg in monitoringGaps)
        {
            var areasOfGap = ParseAreaIds(mg.AreaIds);
            var gapVisible = areasOfGap.Count == 0 ? access.HasGlobal(Permission.View) : areasOfGap.Any(a => access.Has(Permission.View, a));
            if (!gapVisible) continue;
            var gf = Math.Max(mg.StartTs, from);
            var gt = Math.Min(mg.EndTs ?? to, to);
            if (gt < gf) continue;
            gaps.Add(new AiDiagnosisGap("alarm_monitoring_gap",
                $"报警监控缺口：{mg.Reason}（丢失边沿 {mg.LostEdges} 条，{mg.Detail ?? "区间内报警边沿可能不完整"}）", gf, gt));
        }
        if (alarm.Simulated)
            gaps.Add(new AiDiagnosisGap("simulated_alarm", $"报警 #{alarm.Id} 是仿真/演练报警，不代表真实现场事件", alarm.StartTs, alarm.EndTs));
        if (alarm.RuleId is null || primaryRule is null)
            gaps.Add(new AiDiagnosisGap("alarm_rule_missing",
                alarm.RuleId is null ? $"报警 #{alarm.Id} 未关联报警规则，无规则级原因/处置说明可参考（未作原因推断）" : $"报警 #{alarm.Id} 的规则 #{alarm.RuleId} 不存在或已删除，无规则级原因/处置说明可参考（未作原因推断）"));

        // 信号摘要 + 质量变化事件
        var seriesByTag = historyResult?.Series.ToDictionary(s => s.TagId) ?? new Dictionary<int, HistorySeries>();
        var signals = new List<AiAlarmContextSignal>();
        var verified = new List<AiDiagnosisEvent>();
        var primaryHasData = false;
        foreach (var tag in signalTags)
        {
            seriesByTag.TryGetValue(tag.Id, out var series);
            var pts = series?.Points.OrderBy(p => p.Ts).ToList() ?? [];
            // 历史查询对完全没有采样的测点不返回序列，GapFinder 也就不会产生缺口；这里显式补一条，
            // 避免“窗口内一条数据都没有”被静默当成正常。
            if (historyResult is not null && pts.Count == 0
                && !(historyGapsByTag.TryGetValue(tag.Id, out var existingGaps) && existingGaps.Any(g => g.Kind == "missing_history")))
            {
                var noDataGap = new AiDiagnosisGap("missing_history", $"测点 {TagLabel(tag.Id)}：查询区间内没有采样数据（历史库未返回该测点的任何采样点）", from, to, tag.Id);
                gaps.Add(noDataGap);
                if (!historyGapsByTag.TryGetValue(tag.Id, out var tagGaps)) historyGapsByTag[tag.Id] = tagGaps = [];
                tagGaps.Add(noDataGap);
            }
            var isPrimary = tag.Id == alarm.TagId;
            var first = pts.Count > 0 ? pts[0] : null;
            var last = pts.Count > 0 ? pts[^1] : null;
            var good = pts.Count(p => p.Quality == TagQuality.Good);
            var bad = pts.Count - good;
            var sim = pts.Count(p => p.Simulated);
            var ui = $"/trends?tagId={tag.Id}&from={from}&to={to}&tab=history";
            var api = $"/api/history?tagIds={tag.Id}&from={from}&to={to}&resolution=Raw";
            signals.Add(new AiAlarmContextSignal(tag.Id, tag.Name, tag.Unit, isPrimary, pts.Count, good, bad, sim,
                first?.Ts, last?.Ts,
                pts.Count > 0 ? pts.Min(p => p.Value) : null,
                pts.Count > 0 ? pts.Max(p => p.Value) : null,
                first?.Value, last?.Value, pts.Count > 0,
                historyGapsByTag.TryGetValue(tag.Id, out var tg) ? tg : [], ui, api));
            if (isPrimary) primaryHasData = pts.Count > 0;

            // 主测点的质量变化（可验证事件）；最多 40 条，避免刷屏。
            if (isPrimary)
            {
                var qualityEvents = 0;
                TagQuality? prev = null;
                foreach (var p in pts)
                {
                    if (prev == p.Quality) continue;
                    if (prev is not null && qualityEvents < 40)
                    {
                        verified.Add(new AiDiagnosisEvent(p.Ts, "quality_change", $"{tag.Name} 数据质量变为 {p.Quality}",
                            $"采样值 {Num(p.Value)}{tag.Unit}，原始质量 {p.Quality}，仿真 {(p.Simulated ? "是" : "否")}", "HistoryPoint", p.Ts.ToString(CultureInfo.InvariantCulture), api));
                        qualityEvents++;
                    }
                    prev = p.Quality;
                }
            }
        }

        // 报警生命周期事件（主报警 + 窗口内的相关报警）
        var alarmApi = $"/api/alarms/{alarm.Id}/timeline";
        verified.Add(new AiDiagnosisEvent(alarm.StartTs, "alarm_raised", $"报警触发：{alarm.Message}",
            $"报警 #{alarm.Id}，等级 {alarm.Level}，值 {Num(alarm.Value)}，状态 {AlarmStates.Of(alarm)}，仿真 {(alarm.Simulated ? "是" : "否")}",
            "AlarmEvent", alarm.Id.ToString(CultureInfo.InvariantCulture), alarmApi));
        if (alarm.AckTs is long ackTs && ackTs >= from && ackTs <= to)
            verified.Add(new AiDiagnosisEvent(ackTs, "alarm_acked", $"报警已确认：{alarm.Message}",
                $"确认人 {alarm.AckUser ?? "-"}", "AlarmEvent", alarm.Id.ToString(CultureInfo.InvariantCulture), alarmApi));
        if (alarm.EndTs is long endTs && endTs >= from && endTs <= to)
            verified.Add(new AiDiagnosisEvent(endTs, "alarm_recovered", $"报警恢复：{alarm.Message}",
                $"恢复原因 {alarm.EndReason ?? "-"}", "AlarmEvent", alarm.Id.ToString(CultureInfo.InvariantCulture), alarmApi));

        var relatedItems = new List<AiAlarmContextItem>();
        foreach (var ra in relatedVisible)
        {
            relatedItems.Add(ToAlarmItem(ra, false, rules.GetValueOrDefault(ra.RuleId ?? 0), tagNames, deviceById.ToDictionary(x => x.Key, x => x.Value.Name)));
            var raApi = $"/api/alarms/{ra.Id}/timeline";
            if (ra.StartTs >= from && ra.StartTs <= to)
                verified.Add(new AiDiagnosisEvent(ra.StartTs, "related_alarm_raised", $"其他报警触发：{ra.Message}",
                    $"报警 #{ra.Id}，等级 {ra.Level}，状态 {AlarmStates.Of(ra)}", "AlarmEvent", ra.Id.ToString(CultureInfo.InvariantCulture), raApi));
            if (ra.EndTs is long raEnd && raEnd >= from && raEnd <= to)
                verified.Add(new AiDiagnosisEvent(raEnd, "related_alarm_recovered", $"其他报警恢复：{ra.Message}",
                    $"报警 #{ra.Id}", "AlarmEvent", ra.Id.ToString(CultureInfo.InvariantCulture), raApi));
        }
        var primaryItem = ToAlarmItem(alarm, true, primaryRule, tagNames, deviceById.ToDictionary(x => x.Key, x => x.Value.Name));
        var sortedVerified = SortEvents(verified);

        // 待检查的原因：规则文本只是配置参考，不是已验证结论。
        var checks = new List<AiDiagnosisCheckCandidate>();
        if (primaryRule is not null)
        {
            var ruleLink = $"/config/rules";
            if (!string.IsNullOrWhiteSpace(primaryRule.Cause))
                checks.Add(new AiDiagnosisCheckCandidate("报警原因", primaryRule.Cause!,
                    $"报警规则 #{primaryRule.Id} 配置的「原因」说明（配置文本，未经现场确认，不是已验证结论）", ruleLink, "AlarmRule", primaryRule.Id.ToString(CultureInfo.InvariantCulture)));
            if (!string.IsNullOrWhiteSpace(primaryRule.Action))
                checks.Add(new AiDiagnosisCheckCandidate("处置建议", primaryRule.Action!,
                    $"报警规则 #{primaryRule.Id} 配置的「处置」说明（配置文本，按现场实际核实）", ruleLink, "AlarmRule", primaryRule.Id.ToString(CultureInfo.InvariantCulture)));
            if (string.IsNullOrWhiteSpace(primaryRule.Cause) && string.IsNullOrWhiteSpace(primaryRule.Action))
                checks.Add(new AiDiagnosisCheckCandidate("报警原因", "报警规则未配置原因/处置说明，需结合现场排查",
                    $"报警规则 #{primaryRule.Id} 的 Cause/Action 为空", ruleLink, "AlarmRule", primaryRule.Id.ToString(CultureInfo.InvariantCulture)));
        }
        else
        {
            checks.Add(new AiDiagnosisCheckCandidate("报警原因", "无报警规则说明可参考，需结合现场排查报警原因",
                $"报警 #{alarm.Id} 未关联有效的报警规则（RuleId 为空或规则已删除），未作原因推断"));
        }
        if (relatedItems.Count > 0)
            checks.Add(new AiDiagnosisCheckCandidate("报警关联性",
                $"窗口内另有 {relatedItems.Count} 条报警同时发生（{string.Join("、", relatedItems.Take(3).Select(x => $"#{x.Id} {x.Message}"))}），需要核对是否存在先后因果或共同诱因",
                "同一时间窗内的报警记录（先后顺序见 verifiedSequence，仅为共现事实，不代表因果）"));
        if (alarm.TagId is not null && signalTags.Any(t => t.Id == alarm.TagId) && !primaryHasData)
            checks.Add(new AiDiagnosisCheckCandidate("数据采集",
                $"核对测点 {TagLabel(alarm.TagId)} 在 {LocalTime(from, zone)}–{LocalTime(to, zone)} 的采集、归档配置与设备在线状态（窗口内无任何历史采样）",
                "历史查询对该测点返回 0 个采样点（见 gaps.missing_history）",
                $"/trends?tagId={alarm.TagId}&from={from}&to={to}&tab=history"));
        if (signals.Any(s => s.BadSamples > 0))
            checks.Add(new AiDiagnosisCheckCandidate("数据质量",
                "窗口内存在非 Good 质量采样，判读数值前先核实采集链路（见 gaps.bad_quality）",
                $"窗口内 {signals.Sum(s => s.BadSamples)} 个非 Good 采样点"));

        var primarySamples = signals.FirstOrDefault(s => s.IsPrimary);
        var badTotal = signals.Sum(s => s.BadSamples);
        var simTotal = signals.Sum(s => s.SimulatedSamples);
        var sampleTotal = signals.Sum(s => s.Samples);
        var deviceName = deviceItems.FirstOrDefault()?.Name ?? "未知设备";
        var activeText = alarm.EndTs is null ? "仍未恢复" : $"已恢复（{LocalTime(alarm.EndTs.Value, zone)}）";
        var summary = $"报警 #{alarm.Id}「{alarm.Message}」（{alarm.Level} 级）于 {LocalTime(alarm.StartTs, zone)} 在设备「{deviceName}」触发，{activeText}，当前状态 {AlarmStates.Of(alarm)}；" +
                      $"查询窗口 {LocalTime(from, zone)}–{LocalTime(to, zone)}（报警发生前后 {windowMin} 分钟）。" +
                      $"窗口内：测点 {signals.Count} 个共 {sampleTotal} 个采样（非 Good {badTotal} 个，仿真 {simTotal} 个），其他报警 {relatedItems.Count} 条，数据缺口 {gaps.Count} 项（见 gaps）。";

        var qualityStatus = signals.Count == 0 ? "insufficient" : gaps.Count > 0 ? "partial" : "complete";
        var qualitySummary = qualityStatus switch
        {
            "insufficient" => "报警未关联可读取的历史测点，无法给出前后趋势（见 gaps）。",
            "partial" => $"发现 {gaps.Count} 项数据缺口/质量异常（见 gaps），未编造缺失区间内的数值或原因。",
            _ => "窗口内历史采样质量均为 Good，未发现数据缺口。"
        };

        var range = new AiDiagnosisTimeRange(from, to, alarm.StartTs, null, null, null, windowMin,
            "窗口 = [报警开始 − N 分钟, max(报警结束, 报警开始) + N 分钟]；未恢复时截至 min(now, 开始 + N 分钟)");
        var rawLinks = new List<AiDiagnosisRawLink>
        {
            new("alarmEvent", alarm.Id.ToString(CultureInfo.InvariantCulture), $"报警 #{alarm.Id} · {alarm.Message}", $"/alarms?focus={alarm.Id}", alarmApi)
        };
        var si = 0;
        foreach (var sig in signals.Take(6))
        {
            si++;
            if (sig.IsPrimary || si <= 2)
                rawLinks.Add(new AiDiagnosisRawLink("tagHistory", sig.TagId.ToString(CultureInfo.InvariantCulture), $"测点 #{sig.TagId} · {sig.Name} 历史采样", sig.UiPath, sig.ApiPath));
        }
        var relatedReport = new AiDiagnosisReportLink("报警列表（前后窗口）",
            $"/alarms?focus={alarm.Id}", $"/api/alarms/page?from={from}&to={to}&limit=50");
        var body = new Dictionary<string, object?>(StringComparer.Ordinal) { ["source"] = SourceAlarmContext, ["alarmId"] = alarm.Id, ["windowMinutes"] = windowMin };

        var answer = new AiAlarmContextAnswer(SourceAlarmContext, "这次报警发生前后五分钟", now, range,
            new AiAlarmContextConclusion(true, summary, primaryItem, windowMin),
            deviceItems, relatedItems, signals, sortedVerified, checks,
            new AiDiagnosisQuality(qualityStatus, qualitySummary, gaps.Count, signals.Select(s => new AiDiagnosisTagQuality(s.TagId, s.Name, s.Samples, s.GoodSamples, s.BadSamples, s.SimulatedSamples, s.FirstTs, s.LastTs, s.Min, s.Max, s.LastValue)).ToList()),
            gaps, new AiDiagnosisLinks(rawLinks, relatedReport, new AiDiagnosisDraftLink("POST", DraftEndpoint, body)));
        return AiDiagnosisResult.Ok(answer);
    }

    // ── 这个 SN 为什么判 NG ─────────────────────────────────────────────────────

    public static async Task<AiDiagnosisResult> SnNgAsync(string? sn, int? jobId, string? from, string? to, AccessContext access, IServiceProvider sp, CancellationToken ct)
    {
        var snValue = sn?.Trim();
        if (string.IsNullOrEmpty(snValue)) return AiDiagnosisResult.Fail(400, "请指定 sn");
        if (snValue.Length > 128) return AiDiagnosisResult.Fail(400, "sn 长度不能超过 128");
        if (jobId is <= 0) return AiDiagnosisResult.Fail(400, "jobId 必须大于 0");

        var cfg = sp.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
        var runtimeFactory = sp.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();
        var oee = sp.GetRequiredService<OeeService>();
        var ai = sp.GetRequiredService<IOptions<AiOptions>>().Value;
        var now = ScadaTime.NowMs();
        var zone = oee.Zone;
        var maxDays = Math.Clamp(ai.MaxRangeDays, 1, 366);
        var toMs = EndpointHelpers.ParseTime(to, now);
        var fromMs = EndpointHelpers.ParseTime(from, toMs - Math.Min(30, maxDays) * OeeService.DayMs);
        if (fromMs >= toMs) return AiDiagnosisResult.Fail(400, "结束时间须晚于开始时间");
        if (toMs - fromMs > maxDays * OeeService.DayMs) return AiDiagnosisResult.Fail(400, $"查询跨度不能超过 {maxDays} 天");

        await using var db = await cfg.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);

        if (jobId is int jid && !await db.TraceabilityJobs.AsNoTracking().AnyAsync(x => x.Id == jid, ct))
            return AiDiagnosisResult.Fail(404, $"追溯任务不存在：{jid}");

        var recordsQuery = runtime.TraceabilityRecords.AsNoTracking().Where(x => x.Sn == snValue && x.Ts >= fromMs && x.Ts <= toMs);
        if (jobId is int jf) recordsQuery = recordsQuery.Where(x => x.JobId == jf);
        var recordsAll = await recordsQuery.OrderByDescending(x => x.Ts).ThenByDescending(x => x.Id).Take(200).ToListAsync(ct);

        var manualsQuery = runtime.TraceabilityManualRecords.AsNoTracking().Where(x => x.Sn == snValue && x.Ts >= fromMs && x.Ts <= toMs
            && (x.Status == CorrectionApprovalStatuses.Approved || x.Status == ""));
        if (jobId is int jf2) manualsQuery = manualsQuery.Where(x => x.JobId == jf2);
        var manualsAll = await manualsQuery.OrderByDescending(x => x.Ts).ThenByDescending(x => x.Id).Take(100).ToListAsync(ct);

        var attemptsQuery = runtime.TraceabilityAttempts.AsNoTracking().Where(x => x.Sn == snValue && x.StartedTs >= fromMs && x.StartedTs <= toMs);
        if (jobId is int jf3) attemptsQuery = attemptsQuery.Where(x => x.JobId == jf3);
        var attemptsAll = await attemptsQuery.OrderByDescending(x => x.StartedTs).ThenByDescending(x => x.Id).Take(100).ToListAsync(ct);

        var scansQuery = runtime.TraceabilityScanEvents.AsNoTracking().Where(x => x.Sn == snValue && x.Ts >= fromMs && x.Ts <= toMs);
        if (jobId is int jf4) scansQuery = scansQuery.Where(x => x.JobId == jf4);
        var scansAll = await scansQuery.OrderBy(x => x.Ts).ThenBy(x => x.Id).Take(100).ToListAsync(ct);

        var inspectionsAll = await runtime.QualityInspections.AsNoTracking()
            .Where(x => x.Sn == snValue && x.Ts >= fromMs && x.Ts <= toMs)
            .OrderByDescending(x => x.Ts).ThenByDescending(x => x.Id).Take(100).ToListAsync(ct);
        var bindingsAll = await runtime.QualitySnBindings.AsNoTracking().Where(x => x.Sn == snValue).OrderByDescending(x => x.UpdatedTs).ThenByDescending(x => x.Id).Take(10).ToListAsync(ct);

        bool Vis(int? area) => area is int a ? access.Has(Permission.View, a) : access.HasAny(Permission.View);
        var records = recordsAll.Where(x => Vis(x.AreaId)).ToList();
        var manuals = manualsAll.Where(x => Vis(x.AreaId)).ToList();
        var attempts = attemptsAll.Where(x => Vis(x.AreaId)).ToList();
        var scans = scansAll.Where(x => Vis(x.AreaId)).ToList();
        var inspections = inspectionsAll.Where(x => Vis(x.AreaId)).ToList();
        var bindings = bindingsAll.Where(x => Vis(x.AreaId)).ToList();
        var visibleCount = records.Count + manuals.Count + attempts.Count + scans.Count + inspections.Count + bindings.Count;
        var hiddenCount = (recordsAll.Count - records.Count) + (manualsAll.Count - manuals.Count) + (attemptsAll.Count - attempts.Count) + (scansAll.Count - scans.Count) + (inspectionsAll.Count - inspections.Count) + (bindingsAll.Count - bindings.Count);
        if (hiddenCount > 0 && visibleCount == 0) return AiDiagnosisResult.Fail(403, "无权访问该 SN 的追溯记录");

        var gaps = new List<AiDiagnosisGap>();
        var verified = new List<AiDiagnosisEvent>();
        var checks = new List<AiDiagnosisCheckCandidate>();
        if (hiddenCount > 0)
            gaps.Add(new AiDiagnosisGap("partial_area_visibility", $"该 SN 在其他区域也有 {hiddenCount} 条记录，当前账号无权查看；结论仅基于可见区域"));

        // 任务、测点、设备与区域名称
        var jobIds = records.Select(x => x.JobId).Concat(manuals.Select(x => x.JobId)).Distinct().ToList();
        var jobs = jobIds.Count == 0 ? new Dictionary<int, TraceabilityJob>() : await db.TraceabilityJobs.AsNoTracking().Where(x => jobIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        var triggerTagIds = jobs.Values.Select(x => x.TriggerTagId).Distinct().ToList();
        var triggerTags = triggerTagIds.Count == 0 ? new Dictionary<int, Tag>() : await db.Tags.AsNoTracking().Where(x => triggerTagIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        var involvedDeviceIds = triggerTags.Values.Where(x => x.DeviceId is not null).Select(x => x.DeviceId!.Value).Distinct().ToList();
        foreach (var ins in inspections.Where(x => x.DeviceId is not null)) if (!involvedDeviceIds.Contains(ins.DeviceId!.Value)) involvedDeviceIds.Add(ins.DeviceId.Value);
        var involvedDevices = involvedDeviceIds.Count == 0 ? new Dictionary<int, Device>() : await db.Devices.AsNoTracking().Where(x => involvedDeviceIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        var areaNames = await db.Areas.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        var tagIds = records.SelectMany(r => ParseValuesSafe(r.ValuesJson).Select(v => v.TagId))
            .Concat(manuals.SelectMany(m => ParseValuesSafe(m.ValuesJson).Select(v => v.TagId)))
            .Distinct().ToList();
        var valueTags = tagIds.Count == 0 ? new Dictionary<int, Tag>() : await db.Tags.AsNoTracking().Where(x => tagIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        var defectIds = inspections.Where(x => x.DefectCodeId is not null).Select(x => x.DefectCodeId!.Value).Distinct().ToList();
        var defects = defectIds.Count == 0 ? new Dictionary<int, QualityDefectCode>() : await db.QualityDefectCodes.AsNoTracking().Where(x => defectIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        var inspIds = inspections.Select(x => x.Id).ToList();
        var allItems = inspIds.Count == 0 ? [] : await runtime.QualityInspectionItems.AsNoTracking().Where(x => inspIds.Contains(x.InspectionId)).OrderBy(x => x.Seq).ThenBy(x => x.Id).ToListAsync(ct);

        var uiTrace = $"/traceability?sn={Enc(snValue)}&from={fromMs}&to={toMs}";
        var uiQuality = $"/quality?tab=records&sn={Enc(snValue)}";
        var apiHistory = $"/api/traceability/sn/{Enc(snValue)}/history?from={fromMs}&to={toMs}";

        var failedCapture = records.FirstOrDefault(x => x.Outcome == TraceabilityOutcome.Failed);
        var latestCapture = records.FirstOrDefault();
        var failedManual = manuals.FirstOrDefault(x => x.Outcome == TraceabilityOutcome.Failed);
        var latestManual = manuals.FirstOrDefault();
        var failedInspectionEntity = inspections.FirstOrDefault(x => x.Result != QualityResult.Passed);
        var latestInspectionEntity = inspections.FirstOrDefault();

        AiSnNgRecord BuildRecord(long id, string source, int jobIdValue, string jobName, long ts, TraceabilityOutcome outcome,
            bool acknowledged, bool simulated, TraceabilityRunKind runKind, long? sampledTs, long? originalRecordId, string valuesJson, string? uiOverride = null, string? apiOverride = null)
        {
            jobs.TryGetValue(jobIdValue, out var job);
            var defs = job is null ? [] : TraceabilityService.Fields(job);
            var values = ParseValuesSafe(valuesJson);
            var fields = new List<AiSnNgField>(values.Count);
            foreach (var v in values)
            {
                var def = defs.FirstOrDefault(d => string.Equals(d.Name, v.Name, StringComparison.OrdinalIgnoreCase));
                var mapping = def?.OutcomeMapping;
                var unit = string.IsNullOrEmpty(v.Unit) ? "" : v.Unit;
                string? explanation = null;
                if (v.Outcome == TraceabilityOutcome.Failed)
                {
                    explanation = mapping is null
                        ? $"采集值 {Num(v.Value)}{unit} 被记录为 Failed（当前任务配置中未找到该字段的判定映射）"
                        : $"采集值 {Num(v.Value)}{unit} 命中不合格映射值 FailValue={Num(mapping.FailValue)}（PassValue={Num(mapping.PassValue)}）";
                    if (mapping is null)
                        gaps.Add(new AiDiagnosisGap("mapping_missing", $"字段「{v.Name}」判定为 Failed，但追溯任务当前配置中找不到该字段的判定映射（可能配置已变更）", TagId: v.TagId));
                }
                else if (v.Outcome == TraceabilityOutcome.Unknown)
                {
                    explanation = mapping is null
                        ? $"采集值 {Num(v.Value)}{unit} 被记录为 Unknown"
                        : $"采集值 {Num(v.Value)}{unit} 既不等于 PassValue={Num(mapping.PassValue)} 也不等于 FailValue={Num(mapping.FailValue)}，判定为 Unknown";
                    gaps.Add(new AiDiagnosisGap("field_outcome_unknown", $"字段「{v.Name}」判定为 Unknown：{explanation}", v.Ts, v.Ts, v.TagId));
                }
                else if (v.Outcome == TraceabilityOutcome.Passed && mapping is not null)
                    explanation = $"采集值 {Num(v.Value)}{unit} 命中合格映射值 PassValue={Num(mapping.PassValue)}";

                if (v.Quality is TagQuality quality && quality != TagQuality.Good)
                    gaps.Add(new AiDiagnosisGap("field_bad_quality", $"采集字段「{v.Name}」（测点 #{v.TagId}）质量为 {quality}，数值可信度不足", v.Ts, v.Ts, v.TagId));
                if (v.Simulated == true)
                    gaps.Add(new AiDiagnosisGap("field_simulated_data", $"采集字段「{v.Name}」为仿真数据，不代表真实采集", v.Ts, v.Ts, v.TagId));

                fields.Add(new AiSnNgField(v.Name, v.TagId, valueTags.GetValueOrDefault(v.TagId)?.Name, v.Value, v.Unit,
                    v.Outcome?.ToString(), mapping?.PassValue, mapping?.FailValue, v.Ts, v.Quality?.ToString(), v.Simulated, explanation));
            }
            var failedFields = fields.Where(f => f.Outcome == nameof(TraceabilityOutcome.Failed)).ToList();
            return new AiSnNgRecord(id, source, jobIdValue, jobName, snValue, ts, outcome.ToString(), acknowledged, simulated,
                runKind.ToString(), sampledTs, originalRecordId, fields, failedFields,
                uiOverride ?? uiTrace,
                apiOverride ?? $"/api/traceability/records?sn={Enc(snValue)}&page=1&pageSize=20");
        }

        AiSnNgRecord? targetRecord = null;
        if (failedCapture is not null)
            targetRecord = BuildRecord(failedCapture.Id, "capture", failedCapture.JobId, failedCapture.JobName, failedCapture.Ts, failedCapture.Outcome,
                failedCapture.Acknowledged, failedCapture.Simulated, failedCapture.RunKind, failedCapture.SampledTs, failedCapture.OriginalRecordId, failedCapture.ValuesJson);
        else if (failedManual is not null)
            targetRecord = BuildRecord(failedManual.Id, "manual", failedManual.JobId, failedManual.JobName, failedManual.Ts, failedManual.Outcome,
                false, false, TraceabilityRunKind.Normal, null, failedManual.OriginalRecordId, failedManual.ValuesJson,
                apiOverride: apiHistory);
        else if (latestCapture is not null)
            targetRecord = BuildRecord(latestCapture.Id, "capture", latestCapture.JobId, latestCapture.JobName, latestCapture.Ts, latestCapture.Outcome,
                latestCapture.Acknowledged, latestCapture.Simulated, latestCapture.RunKind, latestCapture.SampledTs, latestCapture.OriginalRecordId, latestCapture.ValuesJson);
        else if (latestManual is not null)
            targetRecord = BuildRecord(latestManual.Id, "manual", latestManual.JobId, latestManual.JobName, latestManual.Ts, latestManual.Outcome,
                false, false, TraceabilityRunKind.Normal, null, latestManual.OriginalRecordId, latestManual.ValuesJson,
                apiOverride: apiHistory);

        // 记录级数据缺口：判 NG 但无字段级证据、未评价、仿真等。
        if (targetRecord is not null)
        {
            var target = targetRecord;
            if (target.Outcome == nameof(TraceabilityOutcome.Failed) && target.FailedFields.Count == 0)
                gaps.Add(new AiDiagnosisGap("failed_without_failed_field",
                    $"采集记录 #{target.Id} 判定为 Failed，但字段级结果中没有 Failed 项（判定映射可能已变更或采集数据不完整），无法从记录中给出字段级原因",
                    target.Ts, target.Ts, EventId: target.Id));
            if (target.Outcome == nameof(TraceabilityOutcome.NotEvaluated))
                gaps.Add(new AiDiagnosisGap("outcome_not_evaluated",
                    $"采集记录 #{target.Id} 的结果为 NotEvaluated（任务未配置或未执行检验结果字段的判定映射），无法判定 NG/合格",
                    target.Ts, target.Ts, EventId: target.Id));
            if (target.Outcome == nameof(TraceabilityOutcome.Unknown) && target.Fields.All(f => f.Outcome != nameof(TraceabilityOutcome.Unknown)))
                gaps.Add(new AiDiagnosisGap("outcome_unknown",
                    $"采集记录 #{target.Id} 的结果为 Unknown，字段级没有可解释的判定结果", target.Ts, target.Ts, EventId: target.Id));
            if (target.Simulated)
                gaps.Add(new AiDiagnosisGap("simulated_record", $"采集记录 #{target.Id} 是仿真数据，不代表真实生产判定", target.Ts, target.Ts, EventId: target.Id));
        }

        // 质检单
        AiSnNgInspection ToInspection(QualityInspection ins)
        {
            defects.TryGetValue(ins.DefectCodeId ?? 0, out var defect);
            var failedItems = new List<AiSnNgQualityItem>();
            foreach (var it in allItems.Where(x => x.InspectionId == ins.Id))
            {
                var outOfTolerance = it.MeasuredValue is double mv && ((it.LowerTolerance is double lo && mv < lo) || (it.UpperTolerance is double hi && mv > hi));
                if (it.Passed && !outOfTolerance) continue;
                string? explanation = null;
                if (it.MeasuredValue is double measured)
                {
                    var parts = new List<string>();
                    if (it.LowerTolerance is double low && measured < low) parts.Add($"低于下限 {Num(low)}");
                    if (it.UpperTolerance is double high && measured > high) parts.Add($"高于上限 {Num(high)}");
                    if (parts.Count > 0)
                        explanation = $"实测 {Num(measured)}{it.Unit} {string.Join("，", parts)}（下限 {Fmt(it.LowerTolerance)}，上限 {Fmt(it.UpperTolerance)}）";
                    else if (!it.Passed)
                        explanation = $"实测 {Num(measured)}{it.Unit} 被判定为不合格" + (string.IsNullOrWhiteSpace(it.Note) ? "" : $"（备注：{it.Note}）");
                }
                if (explanation is null && !it.Passed)
                    explanation = string.IsNullOrWhiteSpace(it.Note) ? "检验项标记为不合格" : $"检验项标记为不合格（备注：{it.Note}）";
                failedItems.Add(new AiSnNgQualityItem(it.Id, it.Seq, it.Name, it.Unit, it.Nominal, it.LowerTolerance, it.UpperTolerance, it.MeasuredValue, it.Passed, it.Note, explanation));
            }
            return new AiSnNgInspection(ins.Id, ins.Ts, ins.Inspector, ins.Result.ToString(), defect?.Code, defect?.Name, ins.Note, failedItems,
                uiQuality, $"/api/quality/inspections/{ins.Id}/context");
        }
        var inspectionsView = inspections.Take(10).Select(ToInspection).ToList();
        var failedInspection = failedInspectionEntity is null ? null : inspectionsView.FirstOrDefault(x => x.Id == failedInspectionEntity.Id);
        if (failedInspectionEntity is not null && failedInspection is not null && failedInspection.FailedItems.Count == 0)
            gaps.Add(new AiDiagnosisGap("quality_inspection_without_items",
                $"质检单 #{failedInspection.Id} 结论为 {failedInspection.Result}，但没有不合格检验项明细，无法给出不合格项数值依据",
                failedInspection.Ts, failedInspection.Ts, EventId: failedInspection.Id));

        // 判定结论
        string verdict;
        if (failedCapture is not null || failedManual is not null || failedInspectionEntity is not null) verdict = "ng";
        else if (latestCapture is not null)
            verdict = latestCapture.Outcome switch { TraceabilityOutcome.Passed => "passed", TraceabilityOutcome.Failed => "ng", _ => "not_judged" };
        else if (latestManual is not null)
            verdict = latestManual.Outcome switch { TraceabilityOutcome.Passed => "passed", TraceabilityOutcome.Failed => "ng", _ => "not_judged" };
        else if (latestInspectionEntity is not null)
            verdict = latestInspectionEntity.Result == QualityResult.Passed ? "passed" : "ng";
        else verdict = "no_record";

        if (verdict == "no_record")
        {
            gaps.Add(new AiDiagnosisGap("no_record",
                $"在 {LocalTime(fromMs, zone)}–{LocalTime(toMs, zone)} 内没有找到 SN {snValue} 的追溯采集、人工补录或质检记录",
                fromMs, toMs));
            if (access.AreasWith(Permission.View) is not null)
                gaps.Add(new AiDiagnosisGap("partial_area_visibility", "当前账号只可见部分区域，其他区域可能还有该 SN 的记录（未查询/未返回）", fromMs, toMs));
            checks.Add(new AiDiagnosisCheckCandidate("记录缺失",
                "核对 SN 是否正确、扫码/触发是否到达追溯工位，以及是否在查询时间范围内",
                "查询范围内没有该 SN 的采集、人工补录或质检记录（见 gaps.no_record）"));
        }

        // 可验证的事件顺序
        foreach (var r in records.OrderBy(x => x.Ts).ThenBy(x => x.Id))
            verified.Add(new AiDiagnosisEvent(r.Ts, "capture", $"自动采集判 {OutcomeZh(r.Outcome)} · {r.JobName}",
                $"采集记录 #{r.Id}，SN {snValue}，运行类型 {r.RunKind}，已应答 {(r.Acknowledged ? "是" : "否")}，仿真 {(r.Simulated ? "是" : "否")}",
                "TraceabilityRecord", r.Id.ToString(CultureInfo.InvariantCulture), $"/api/traceability/records?sn={Enc(snValue)}&page=1&pageSize=20"));
        foreach (var m in manuals.OrderBy(x => x.Ts).ThenBy(x => x.Id))
            verified.Add(new AiDiagnosisEvent(m.Ts, "manual_record", $"人工补录判 {OutcomeZh(m.Outcome)} · {m.JobName}",
                $"补录记录 #{m.Id}，原因：{(string.IsNullOrWhiteSpace(m.Reason) ? "-" : m.Reason)}，操作人 {(string.IsNullOrWhiteSpace(m.Operator) ? "-" : m.Operator)}",
                "TraceabilityManualRecord", m.Id.ToString(CultureInfo.InvariantCulture), apiHistory));
        foreach (var a in attempts.Where(x => x.Reply != 2 || x.FailureKind != TraceabilityFailureKind.None || !string.IsNullOrWhiteSpace(x.Error)).TakeLast(50))
            verified.Add(new AiDiagnosisEvent(a.StartedTs, "capture_failed", $"采集失败 · {a.JobName}（{a.FailureKind}）",
                $"采集尝试 {a.Id}，应答 {a.Reply}，错误：{(string.IsNullOrWhiteSpace(a.Error) ? a.FailureKind.ToString() : a.Error)}",
                "TraceabilityAttempt", a.Id.ToString(), apiHistory));
        foreach (var s in scans.Take(50))
            verified.Add(new AiDiagnosisEvent(s.Ts, "scan", $"扫码事件 · {s.Kind}",
                $"SN {snValue}，任务 {s.JobName}，运行类型 {s.RunKind}{(string.IsNullOrWhiteSpace(s.Detail) ? "" : $"，{s.Detail}")}",
                "TraceabilityScanEvent", s.Id.ToString(CultureInfo.InvariantCulture), apiHistory));
        foreach (var ins in inspections.Take(20))
            verified.Add(new AiDiagnosisEvent(ins.Ts, "quality_inspection", $"质量检验 · {ins.Result}",
                $"质检单 #{ins.Id}，检验员 {(string.IsNullOrWhiteSpace(ins.Inspector) ? "-" : ins.Inspector)}，缺陷 {(ins.DefectCodeId is null ? "-" : $"#{ins.DefectCodeId}")}{(string.IsNullOrWhiteSpace(ins.Note) ? "" : $"，备注：{ins.Note}")}",
                "QualityInspection", ins.Id.ToString(CultureInfo.InvariantCulture), $"/api/quality/inspections/{ins.Id}/context"));
        var sortedVerified = SortEvents(verified);

        // 待检查的原因（不编造根因）
        if (targetRecord is not null)
        {
            foreach (var f in targetRecord.FailedFields.Take(5))
                checks.Add(new AiDiagnosisCheckCandidate($"字段判定：{f.Name}",
                    $"排查测点「{f.TagName ?? $"#{f.TagId}"}」为何在该时刻采集到 {Num(f.Value)}{f.Unit}（命中不合格映射值 FailValue={(f.FailValue is double fv ? Num(fv) : "?")}）",
                    $"采集记录 #{targetRecord.Id} 的字段级判定（已验证事实）；具体根因需现场核查",
                    $"/trends?tagId={f.TagId}&from={Math.Max(fromMs, targetRecord.Ts - 10 * 60_000L)}&to={Math.Min(toMs, targetRecord.Ts + 10 * 60_000L)}",
                    "TraceabilityRecord", targetRecord.Id.ToString(CultureInfo.InvariantCulture)));
            if (targetRecord.Outcome == nameof(TraceabilityOutcome.Failed) && targetRecord.FailedFields.Count == 0)
                checks.Add(new AiDiagnosisCheckCandidate("NG 判定依据",
                    $"采集记录 #{targetRecord.Id} 判为 Failed，但字段级没有 Failed 项，需核对检验结果字段的判定映射（PassValue/FailValue）与采集时刻的实际值",
                    "记录 Outcome=Failed 与字段判定不一致（见 gaps.failed_without_failed_field），未推断原因",
                    uiTrace, "TraceabilityRecord", targetRecord.Id.ToString(CultureInfo.InvariantCulture)));
        }
        if (failedInspection is not null)
        {
            foreach (var it in failedInspection.FailedItems.Where(x => x.Explanation is not null).Take(5))
                checks.Add(new AiDiagnosisCheckCandidate($"质检不合格项：{it.Name}",
                    $"核对检验项「{it.Name}」不合格的原因与测量过程（{it.Explanation}）",
                    $"质检单 #{failedInspection.Id}（结论 {failedInspection.Result}）检验项 #{it.ItemId}",
                    uiQuality, "QualityInspection", failedInspection.Id.ToString(CultureInfo.InvariantCulture)));
        }
        var failedAttempt = attempts.FirstOrDefault(x => x.FailureKind != TraceabilityFailureKind.None || !string.IsNullOrWhiteSpace(x.Error));
        if (failedAttempt is not null && records.Count == 0)
            checks.Add(new AiDiagnosisCheckCandidate("采集失败",
                $"检查采集失败原因：{(string.IsNullOrWhiteSpace(failedAttempt.Error) ? failedAttempt.FailureKind.ToString() : failedAttempt.Error)}",
                $"采集尝试 {failedAttempt.Id}（{failedAttempt.StartedTs}）记录 FailureKind={failedAttempt.FailureKind}，应答 {failedAttempt.Reply}",
                apiHistory, "TraceabilityAttempt", failedAttempt.Id.ToString()));

        // 汇总
        var latestOutcomeText = latestCapture is not null ? OutcomeZh(latestCapture.Outcome)
            : latestManual is not null ? OutcomeZh(latestManual.Outcome)
            : latestInspectionEntity is not null ? latestInspectionEntity.Result.ToString() : "无记录";
        string summary;
        if (verdict == "no_record")
            summary = $"在 {LocalTime(fromMs, zone)}–{LocalTime(toMs, zone)} 内没有找到 SN {snValue} 的可见追溯记录（未判定 NG，见 gaps）。" +
                      (attempts.Count > 0 ? $"窗口内有 {attempts.Count} 条采集尝试记录。" : "");
        else if (verdict == "ng")
        {
            var parts = new List<string> { $"SN {snValue} 被判 NG（最新可见记录结论：{latestOutcomeText}）" };
            if (failedCapture is not null)
            {
                var failedText = failedCapture.Outcome == TraceabilityOutcome.Failed && targetRecord is not null && targetRecord.FailedFields.Count > 0
                    ? "不合格字段：" + string.Join("；", targetRecord.FailedFields.Select(f => $"{f.Name}={Num(f.Value)}{f.Unit}" + (f.FailValue is double x ? $"（不合格值 {Num(x)}）" : "")))
                    : "判定 Failed 但字段级没有 Failed 项（见 gaps）";
                parts.Add($"最新 NG 采集记录 #{failedCapture.Id}（{failedCapture.JobName}，{LocalTime(failedCapture.Ts, zone)}）{failedText}");
            }
            else if (failedManual is not null)
                parts.Add($"最新 NG 来自人工补录 #{failedManual.Id}（{failedManual.JobName}，{LocalTime(failedManual.Ts, zone)}）");
            if (failedInspection is not null)
            {
                var defectText = string.IsNullOrWhiteSpace(failedInspection.DefectName) ? "" : $"，缺陷「{failedInspection.DefectName}」";
                var itemText = failedInspection.FailedItems.Count > 0
                    ? "，不合格项：" + string.Join("；", failedInspection.FailedItems.Select(i => $"{i.Name}：{i.Explanation ?? "不合格"}"))
                    : "，无不合格项明细（见 gaps）";
                parts.Add($"质检单 #{failedInspection.Id} 结论 {failedInspection.Result}{defectText}{itemText}");
            }
            if (latestCapture is not null && failedCapture is not null && latestCapture.Id != failedCapture.Id)
                parts.Add($"其后最新采集记录 #{latestCapture.Id} 结论为 {OutcomeZh(latestCapture.Outcome)}");
            summary = string.Join("；", parts) + "。可验证事实见 verifiedSequence，待检查原因见 checkCandidates。";
        }
        else if (verdict == "passed")
            summary = $"SN {snValue} 在可见记录中未被判 NG：最新记录结论为 {latestOutcomeText}" +
                      (latestCapture is not null ? $"（采集记录 #{latestCapture.Id}，{LocalTime(latestCapture.Ts, zone)}）" : "") +
                      (latestInspectionEntity is not null ? $"；最新质检单 #{latestInspectionEntity.Id} 结论 {latestInspectionEntity.Result}" : "") + "。";
        else
            summary = $"SN {snValue} 的记录存在，但结论为 {latestOutcomeText}（未完成合格/不合格判定，见 gaps），无法解释为判 NG。";

        // 设备（追溯任务触发点所在设备 + 质检设备）
        var deviceList = new List<AiDiagnosisDevice>();
        foreach (var job in jobs.Values)
        {
            if (triggerTags.TryGetValue(job.TriggerTagId, out var tt) && tt.DeviceId is int td && involvedDevices.TryGetValue(td, out var dv))
                if (deviceList.All(x => x.Id != dv.Id))
                    deviceList.Add(new AiDiagnosisDevice(dv.Id, dv.Name, dv.AreaId, areaNames.GetValueOrDefault(dv.AreaId), "traceabilityJobDevice"));
        }
        foreach (var ins in inspections.Where(x => x.DeviceId is not null).Take(5))
            if (involvedDevices.TryGetValue(ins.DeviceId!.Value, out var dv) && deviceList.All(x => x.Id != dv.Id))
                deviceList.Add(new AiDiagnosisDevice(dv.Id, dv.Name, dv.AreaId, areaNames.GetValueOrDefault(dv.AreaId), "qualityInspectionDevice"));

        // 原始记录链接
        var rawLinks = new List<AiDiagnosisRawLink>();
        if (targetRecord is not null)
            rawLinks.Add(new AiDiagnosisRawLink(targetRecord.Source == "manual" ? "traceabilityManualRecord" : "traceabilityRecord",
                targetRecord.Id.ToString(CultureInfo.InvariantCulture),
                $"{(targetRecord.Source == "manual" ? "补录记录" : "采集记录")} #{targetRecord.Id} · {targetRecord.JobName}（{targetRecord.Outcome}）",
                targetRecord.UiPath, targetRecord.ApiPath));
        foreach (var r in records.Where(r => targetRecord is null || r.Id != targetRecord.Id).Take(4))
            rawLinks.Add(new AiDiagnosisRawLink("traceabilityRecord", r.Id.ToString(CultureInfo.InvariantCulture),
                $"采集记录 #{r.Id} · {r.JobName}（{r.Outcome}）", uiTrace, $"/api/traceability/records?sn={Enc(snValue)}&page=1&pageSize=20"));
        foreach (var ins in inspections.Take(3))
            rawLinks.Add(new AiDiagnosisRawLink("qualityInspection", ins.Id.ToString(CultureInfo.InvariantCulture),
                $"质检单 #{ins.Id}（{ins.Result}）", uiQuality, $"/api/quality/inspections/{ins.Id}/context"));

        var qualityStatus = verdict == "no_record" ? "insufficient" : gaps.Count > 0 ? "partial" : "complete";
        var qualitySummary = qualityStatus switch
        {
            "insufficient" => "查询范围内没有该 SN 的可见记录，无法回答判 NG 的原因。",
            "partial" => $"发现 {gaps.Count} 项数据缺口（见 gaps），结论只基于记录中可验证的字段与检验项。",
            _ => "记录字段与检验项完整，未发现数据缺口。"
        };

        var range = new AiDiagnosisTimeRange(fromMs, toMs, null, null, null, null, null, "默认查询最近 30 天（不超过 AI 只读跨度上限）");
        var report = new AiDiagnosisReportLink("质量检验记录（同 SN）", uiQuality, $"/api/quality/inspections?sn={Enc(snValue)}");
        var body = new Dictionary<string, object?>(StringComparer.Ordinal) { ["source"] = SourceSnNg, ["sn"] = snValue, ["from"] = fromMs, ["to"] = toMs };
        if (jobId is int bj) body["jobId"] = bj;

        var answer = new AiSnNgAnswer(SourceSnNg, "这个 SN 为什么判 NG", now, range,
            new AiSnNgConclusion(verdict != "no_record", summary, verdict, targetRecord, records.Count, targetRecord?.FailedFields.Count ?? 0, failedInspection, inspectionsView),
            deviceList, sortedVerified, checks,
            new AiDiagnosisQuality(qualityStatus, qualitySummary, gaps.Count, (IReadOnlyList<AiDiagnosisTagQuality>?)null),
            gaps.Distinct().ToList(), new AiDiagnosisLinks(rawLinks, report, new AiDiagnosisDraftLink("POST", DraftEndpoint, body)));
        return AiDiagnosisResult.Ok(answer);
    }

    // ── 通用小工具 ─────────────────────────────────────────────────────────────

    private static string Enc(string value) => Uri.EscapeDataString(value);

    private static string LocalTime(long ts, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(ts), zone).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    private static string Num(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private static string Fmt(double? value) => value is double v ? Num(v) : "-";

    private static string Minutes(long ms) => (ms / 60000.0).ToString("0.#", CultureInfo.InvariantCulture);

    private static string OutcomeZh(TraceabilityOutcome outcome) => outcome switch
    {
        TraceabilityOutcome.Passed => "合格（Passed）",
        TraceabilityOutcome.Failed => "不合格（Failed）",
        TraceabilityOutcome.Unknown => "未知（Unknown）",
        _ => "未评价（NotEvaluated）"
    };

    private static List<int> ParseAreaIds(string? text)
    {
        var result = new List<int>();
        if (string.IsNullOrWhiteSpace(text)) return result;
        foreach (var part in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id)) result.Add(id);
        return result;
    }

    private static List<TraceabilityValue> ParseValuesSafe(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try { return JsonSerializer.Deserialize<List<TraceabilityValue>>(json, TraceabilityService.Json) ?? []; }
        catch (JsonException) { return []; }
    }

    private static int KindRank(string kind) => kind switch
    {
        "shift_start" => 0,
        "alarm_raised" => 1,
        "related_alarm_raised" => 2,
        "scan" => 3,
        "capture_failed" => 4,
        "capture" => 5,
        "manual_record" => 6,
        "alarm_acked" => 7,
        "quality_inspection" => 8,
        "downtime_start" => 9,
        "downtime_end" => 10,
        "downtime_ongoing" => 11,
        "alarm_recovered" => 12,
        "related_alarm_recovered" => 13,
        "quality_change" => 14,
        "measured_to" => 99,
        _ => 50
    };

    private static List<AiDiagnosisEvent> SortEvents(List<AiDiagnosisEvent> events) =>
        events.OrderBy(e => e.Ts).ThenBy(e => KindRank(e.Kind)).ThenBy(e => e.RecordId, StringComparer.Ordinal).Take(200).ToList();

    private static AiAlarmContextItem ToAlarmItem(AlarmEvent a, bool primary, AlarmRule? rule, Dictionary<int, string> tagNames, Dictionary<int, string> deviceNames) =>
        new(a.Id, primary, a.TagId, a.TagId is int t ? tagNames.GetValueOrDefault(t) : null,
            a.DeviceId, a.DeviceId is int d ? deviceNames.GetValueOrDefault(d) : null,
            a.Message, a.Level.ToString(), AlarmStates.Of(a), a.Value, a.StartTs, a.EndTs, a.AckTs, a.AckUser, a.EndReason,
            a.Shelved, a.Suppressed, a.Simulated, a.RuleId, rule?.Cause, rule?.Action,
            $"/alarms?focus={a.Id}", $"/api/alarms/{a.Id}/timeline");
}
