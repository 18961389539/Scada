using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Engine.Oee;

namespace Scada.Server.Ai;

public static partial class AiFaultDiagnosis
{
    private static async Task<AiFaultDiagnosisResult> DowntimeAsync(
        AiFaultDiagnosisRequest req, AccessContext access, IServiceProvider services, CancellationToken ct)
    {
        if (req.LineId is <= 0) return AiFaultDiagnosisResult.Fail(400, "lineId 必须大于 0");
        if (req.AreaId is <= 0) return AiFaultDiagnosisResult.Fail(400, "areaId 必须大于 0");

        var oee = services.GetRequiredService<OeeService>();
        var zone = oee.Zone;
        var now = ScadaTime.NowMs();
        var todayStart = oee.DayStart(now);
        var (from, to, timeErr) = ResolveRange(req.From, req.To, req.Date, todayStart, now, zone, null, MaxRangeDays);
        if (timeErr is not null) return AiFaultDiagnosisResult.Fail(400, timeErr);
        var basis = $"查询窗口 {LocalTime(from, zone)} – {LocalTime(to, zone)}（非计划停机按已确认停机事件统计，事件裁剪到窗口内）";

        var cfgFactory = services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
        var rtFactory = services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();
        await using var cfg = await cfgFactory.CreateDbContextAsync(ct);
        await using var rt = await rtFactory.CreateDbContextAsync(ct);

        var (lines, linesErr) = await ResolveLinesAsync(req, access, cfg, ct);
        if (linesErr is not null) return linesErr;
        var b = new ReportBuilder(AiFaultDiagnosisKinds.Downtime, req.Question!, from, to, zone, now);
        var areaNames = await cfg.Areas.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        foreach (var line in lines)
            b.Device(new AiDiagnosisDevice(line.StateTagId, line.Name, line.AreaId, areaNames.GetValueOrDefault(line.AreaId), "production-line"));
        b.Source("产线配置", "config", lines.Count, "ProductionLines", "/api/oee/lines", "仅统计当前账号可见区域内的启用产线");

        if (lines.Count == 0)
            return Insufficient(b, "当前账号可见范围内没有启用的产线配置，无法分析停机。", "no_production_lines", "无可见产线", basis);

        var lineIds = lines.Select(x => x.Id).ToArray();
        var rawEvents = await rt.DowntimeEvents.AsNoTracking()
            .Where(x => lineIds.Contains(x.LineId) && x.StartTs < to && (x.EndTs == null || x.EndTs > from))
            .OrderBy(x => x.StartTs).ThenBy(x => x.Id).ToListAsync(ct);
        var reasonIds = rawEvents.Where(x => x.ReasonId is not null).Select(x => x.ReasonId!.Value).Distinct().ToList();
        var reasons = await cfg.DowntimeReasons.AsNoTracking().Where(x => reasonIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x, ct);
        var reasonTotal = await cfg.DowntimeReasons.AsNoTracking().CountAsync(ct);
        var lineById = lines.ToDictionary(x => x.Id);

        // 裁剪到窗口内；进行中的事件结束时间截到 min(to, now)，与 OEE 分析口径一致。
        List<(ProductionLine Line, DowntimeEvent Row, long ClippedStart, long ClippedEnd, long Ms)> clips = [];
        foreach (var ev in rawEvents)
        {
            var cs = Math.Max(ev.StartTs, from);
            var ce = Math.Min(ev.EndTs ?? Math.Min(to, now), to);
            if (ce <= cs) continue;
            if (!lineById.TryGetValue(ev.LineId, out var line)) continue;
            clips.Add((line, ev, cs, ce, ce - cs));
        }
        var confirmed = clips.Where(x => x.Row.Confirmed).ToList();
        var unconfirmed = clips.Where(x => !x.Row.Confirmed).ToList();

        var apiWindow = $"/api/oee/downtimes?from={from}&to={to}" +
                        (lines.Count == 1 ? $"&lineId={lines[0].Id}" : req.AreaId is int aid ? $"&areaId={aid}" : "");
        b.Source("停机事件", "runtime", rawEvents.Count, "DowntimeEvents", apiWindow,
            $"窗口内重叠事件 {rawEvents.Count} 条：已确认 {confirmed.Count} 条，未确认 {unconfirmed.Count} 条", from, to);
        b.Source("停机原因字典", "config", reasonTotal, "DowntimeReasons", "/api/oee/reasons");

        string ReasonName(DowntimeEvent ev) =>
            ev.ReasonId is int rid && reasons.TryGetValue(rid, out var r) ? string.IsNullOrWhiteSpace(r.Name) ? r.Code : r.Name : "未填写原因";

        AiFaultDiagnosisRecordRef DownRef(ProductionLine line, DowntimeEvent ev, long cs, long ce)
        {
            var c = clips.FirstOrDefault(x => x.Row.Id == ev.Id);
            return new AiFaultDiagnosisRecordRef("DowntimeEvent", ev.Id.ToString(CultureInfo.InvariantCulture), ev.StartTs,
                $"{line.Name} 停机事件 #{ev.Id}（{(c.Ms > 0 ? Num(Math.Round(c.Ms / 60000.0, 3)) + " 分钟" : "窗口内")}）",
                $"/oee?downtimeId={ev.Id}",
                $"/api/oee/downtimes?from={from}&to={to}&lineId={line.Id}");
        }

        static List<AiFaultDiagnosisRecordRef> Cap(List<AiFaultDiagnosisRecordRef> refs, out bool truncated)
        {
            truncated = refs.Count > MaxEvidenceRecords;
            return truncated ? refs.Take(MaxEvidenceRecords).ToList() : refs;
        }

        if (confirmed.Count == 0)
        {
            if (unconfirmed.Count == 0)
            {
                var e0 = b.Evidence($"窗口内 {lines.Count} 条产线共 0 次已确认停机事件。", "downtime_count", 0, "次",
                    "DowntimeEvent", null, now, "/oee", apiWindow, new Dictionary<string, double> { ["eventCount"] = 0, ["durationMinutes"] = 0 },
                    [], "窗口内没有停机事件记录");
                b.Finding("no_downtime", "info", "未发现已确认停机",
                    $"在 {LocalTime(from, zone)}–{LocalTime(to, zone)} 内，{lines.Count} 条可见产线没有已确认停机事件（0 次，累计 0 分钟）。", e0);
                b.Confirm("核实停机是否完整录入", "窗口内没有停机记录；若现场确有停机，可能是停机事件未录入或状态测点未配置停机判定。", [e0], "/oee");
                b.Step($"核对 {lines[0].Name} 的状态测点与停机事件录入情况", "确认窗口内确实没有停机，而不是记录缺失", [e0], lines[0].Name);
                b.Link("OEE 分析", $"/oee?from={from}&to={to}&lineId={lines[0].Id}", $"/api/oee/analytics?from={from}&to={to}&lineId={lines[0].Id}");
                return AiFaultDiagnosisResult.Ok(b.Build("answered", true,
                    $"窗口内没有已确认停机事件（0 次）；{lines[0].Name} 等 {lines.Count} 条可见产线未发现频繁停机。", basis));
            }

            var uRefs = Cap(unconfirmed.Select(x => DownRef(x.Line, x.Row, x.ClippedStart, x.ClippedEnd)).ToList(), out var uTrunc);
            var eu = b.Evidence($"窗口内没有已确认停机事件，仅有 {unconfirmed.Count} 条未确认停机候选（未确认事件不计入 KPI）。",
                "unconfirmed_downtime_count", unconfirmed.Count, "次", "DowntimeEvent", null, now, "/oee", apiWindow,
                new Dictionary<string, double> { ["unconfirmedCount"] = unconfirmed.Count }, uRefs, uTrunc ? $"明细仅列前 {MaxEvidenceRecords} 条" : null);
            foreach (var u in unconfirmed.Take(20))
                b.Gap("unconfirmed_downtime", $"未确认停机事件 #{u.Row.Id}（{u.Line.Name}，{LocalTime(u.ClippedStart, zone)} 起）未计入统计", eventId: u.Row.Id, lineId: u.Line.Id);
            b.Confirm("确认待确认的停机事件", $"窗口内有 {unconfirmed.Count} 条未确认停机候选，确认后才能判断是否频繁停机及原因。", [eu], "/oee");
            b.Step("由操作员确认未确认的停机事件并补填原因", "未确认事件当前不计入统计，无法据此判断停机原因", [eu], lines[0].Name);
            return Insufficient(b, $"窗口内没有已确认停机事件，仅有 {unconfirmed.Count} 条未确认停机候选，数据不足，无法判断是否频繁停机。",
                "unconfirmed_only", "仅有未确认停机事件", basis);
        }

        // 每条已确认停机事件一条证据（最多 200 条明细，其余在聚合证据中注明）。
        var eventEvidence = new Dictionary<long, string>();
        foreach (var c in confirmed.OrderBy(x => x.ClippedStart).ThenBy(x => x.Row.Id).Take(MaxEvidenceRecords))
        {
            var ev = c.Row;
            var durationMin = Math.Round(c.Ms / 60000.0, 3);
            var ongoing = ev.EndTs is null;
            var ui = $"/oee?downtimeId={ev.Id}";
            var api = $"/api/oee/downtimes?from={from}&to={to}&lineId={c.Line.Id}";
            eventEvidence[ev.Id] = b.Evidence(
                $"{c.Line.Name} 已确认停机事件 #{ev.Id}：{LocalTime(c.ClippedStart, zone)}–{LocalTime(c.ClippedEnd, zone)}，{Num(durationMin)} 分钟，状态 {ev.State}，原因「{ReasonName(ev)}」，来源 {ev.Source}{(ongoing ? "，事件仍在进行中（按窗口/当前时间截断）" : "")}。",
                "downtime_event_minutes", durationMin, "分钟", "DowntimeEvent", ev.Id.ToString(CultureInfo.InvariantCulture), ev.StartTs,
                ui, api, new Dictionary<string, double> { ["durationMinutes"] = durationMin, ["durationMs"] = c.Ms },
                [new AiFaultDiagnosisRecordRef("DowntimeEvent", ev.Id.ToString(CultureInfo.InvariantCulture), ev.StartTs,
                    $"{c.Line.Name} 停机事件 #{ev.Id}", ui, api)]);
        }

        // 产线汇总证据。
        var lineEvidence = new Dictionary<int, string>();
        var lineStats = new List<(ProductionLine Line, int Count, long TotalMs, int FaultCount, long LongestMs, long FirstTs)>();
        foreach (var line in lines)
        {
            var own = confirmed.Where(x => x.Line.Id == line.Id).OrderBy(x => x.ClippedStart).ThenBy(x => x.Row.Id).ToList();
            if (own.Count == 0) continue;
            var totalMs = own.Sum(x => x.Ms);
            var refs = Cap(own.Select(x => DownRef(x.Line, x.Row, x.ClippedStart, x.ClippedEnd)).ToList(), out var trunc);
            var evId = b.Evidence(
                $"{line.Name}：已确认停机 {own.Count} 次，累计 {Num(Math.Round(totalMs / 60000.0, 3))} 分钟（最长一次 {Num(Math.Round(own.Max(x => x.Ms) / 60000.0, 3))} 分钟，故障状态 {own.Count(x => x.Row.State == LineState.Fault)} 次）。",
                "downtime_count", own.Count, "次", "DowntimeEvent", null, own[0].Row.StartTs,
                $"/oee?from={from}&to={to}&lineId={line.Id}", $"/api/oee/downtimes?from={from}&to={to}&lineId={line.Id}",
                new Dictionary<string, double>
                {
                    ["eventCount"] = own.Count, ["durationMinutes"] = Math.Round(totalMs / 60000.0, 3),
                    ["faultCount"] = own.Count(x => x.Row.State == LineState.Fault), ["longestMinutes"] = Math.Round(own.Max(x => x.Ms) / 60000.0, 3)
                }, refs, trunc ? $"事件明细仅列前 {MaxEvidenceRecords} 条（按开始时间排序）" : null);
            lineEvidence[line.Id] = evId;
            lineStats.Add((line, own.Count, totalMs, own.Count(x => x.Row.State == LineState.Fault), own.Max(x => x.Ms), own.Min(x => x.ClippedStart)));
        }

        var primary = lineStats.OrderByDescending(x => x.Count).ThenByDescending(x => x.TotalMs).ThenBy(x => x.Line.Id).First();
        var primaryEvents = confirmed.Where(x => x.Line.Id == primary.Line.Id).ToList();
        var primaryDuration = primary.TotalMs;

        // 主要原因分组（主产线）。
        var groups = primaryEvents.Where(x => x.Row.ReasonId is not null)
            .GroupBy(x => x.Row.ReasonId!.Value)
            .Select(g =>
            {
                var reason = reasons.GetValueOrDefault(g.Key);
                var ms = g.Sum(x => x.Ms);
                return new
                {
                    ReasonId = g.Key,
                    Name = reason is null ? $"#{g.Key}" : string.IsNullOrWhiteSpace(reason.Name) ? reason.Code : reason.Name,
                    Code = reason?.Code ?? "",
                    Events = g.OrderBy(x => x.ClippedStart).ThenBy(x => x.Row.Id).ToList(),
                    Count = g.Count(), TotalMs = ms
                };
            })
            .OrderByDescending(x => x.Count).ThenByDescending(x => x.TotalMs).ThenBy(x => x.ReasonId).ToList();

        var groupEvidence = new Dictionary<int, string>();
        foreach (var g in groups)
        {
            var refs = Cap(g.Events.Select(x => DownRef(x.Line, x.Row, x.ClippedStart, x.ClippedEnd)).ToList(), out var trunc);
            var pct = primaryDuration > 0 ? g.TotalMs * 100.0 / primaryDuration : 0;
            groupEvidence[g.ReasonId] = b.Evidence(
                $"{primary.Line.Name} 已确认停机中记录原因为「{g.Name}」的共 {g.Count} 次、累计 {Num(Math.Round(g.TotalMs / 60000.0, 3))} 分钟，按时长占该产线已确认停机的 {Pct(pct)}。",
                "downtime_reason_count", g.Count, "次", "DowntimeEvent", null, g.Events.Min(x => x.Row.StartTs),
                $"/oee?from={from}&to={to}&lineId={primary.Line.Id}", $"/api/oee/downtimes?from={from}&to={to}&lineId={primary.Line.Id}",
                new Dictionary<string, double>
                {
                    ["count"] = g.Count, ["durationMinutes"] = Math.Round(g.TotalMs / 60000.0, 3), ["percentOfLineDowntime"] = Math.Round(pct, 2)
                }, refs, trunc ? $"事件明细仅列前 {MaxEvidenceRecords} 条" : null);
        }

        var primaryLineEv = lineEvidence[primary.Line.Id];
        var multiLine = lines.Count > 1;
        var finding1Detail = multiLine
            ? $"{primary.Line.Name} 在窗口内已确认停机 {primary.Count} 次（故障状态 {primary.FaultCount} 次），累计 {Num(Math.Round(primaryDuration / 60000.0, 3))} 分钟，是 {lineStats.Count} 条有停机记录的产线中次数最多的一条（共 {confirmed.Count} 次 / {Num(Math.Round(confirmed.Sum(x => x.Ms) / 60000.0, 3))} 分钟）。"
            : $"{primary.Line.Name} 在窗口内已确认停机 {primary.Count} 次（故障状态 {primary.FaultCount} 次），累计 {Num(Math.Round(primaryDuration / 60000.0, 3))} 分钟。";
        b.Finding("downtime_frequency", primary.Count >= 3 ? "critical" : "warning",
            $"停机最频繁：{primary.Line.Name} {primary.Count} 次、累计 {Num(Math.Round(primaryDuration / 60000.0, 3))} 分钟", finding1Detail, primaryLineEv);

        if (groups.Count > 0)
        {
            var top = groups.Take(3).ToList();
            var detail = string.Join("；", top.Select(g => $"「{g.Name}」{g.Count} 次 / {Num(Math.Round(g.TotalMs / 60000.0, 3))} 分钟（{Pct(primaryDuration > 0 ? g.TotalMs * 100.0 / primaryDuration : 0)}）"));
            b.Finding("downtime_reason_ranking", "info", $"主要停机原因（按记录）：{top[0].Name}",
                $"{primary.Line.Name} 已确认停机的原因分布（按次数降序）：{detail}。", top.Select(g => groupEvidence[g.ReasonId]).ToArray());
        }

        var missingReason = primaryEvents.Where(x => x.Row.ReasonId is null).ToList();
        if (missingReason.Count > 0)
            b.Finding("missing_reason", "info", "部分停机事件未填写原因",
                $"{primary.Line.Name} 有 {missingReason.Count} 条已确认停机事件未填写停机原因（事件 {string.Join(",", missingReason.Take(20).Select(x => "#" + x.Row.Id.ToString(CultureInfo.InvariantCulture)))}），无法参与原因排序。",
                primaryLineEv);

        // 可能原因及排序：按主产线已确认停机事件记录的停机原因，次数优先、时长其次。
        foreach (var g in groups.Take(Math.Clamp(req.Top ?? 5, 1, 20)))
        {
            var pct = primaryDuration > 0 ? g.TotalMs * 100.0 / primaryDuration : 0;
            b.Cause($"停机原因「{g.Name}」", $"已确认停机事件按记录原因归类：{g.Count} 次，累计 {Num(Math.Round(g.TotalMs / 60000.0, 3))} 分钟，按时长占 {Pct(pct)}；排序依据：次数降序、累计时长降序。",
                g.Count >= 3 ? "medium" : "low", [groupEvidence[g.ReasonId]],
                "原因来自现场停机事件记录（人工/报警导入），不等同于已验证的根本原因。", g.Code);
        }

        if (groups.Count == 0)
            b.Confirm("停机原因缺失", $"{primary.Line.Name} 的 {primaryEvents.Count} 条已确认停机事件均未填写停机原因，无法排序可能原因，请补录后重查。", [primaryLineEv], "/oee");

        if (missingReason.Count > 0)
        {
            b.Gap("missing_downtime_reason", $"{primary.Line.Name} 有 {missingReason.Count} 条已确认停机事件未填写原因（事件 {string.Join(",", missingReason.Take(20).Select(x => "#" + x.Row.Id.ToString(CultureInfo.InvariantCulture)))}）", eventId: missingReason[0].Row.Id, lineId: primary.Line.Id);
            b.Confirm("补全停机原因", $"{missingReason.Count} 条已确认停机事件未填写原因，未纳入原因排序。", [primaryLineEv], "/oee");
        }

        if (unconfirmed.Count > 0)
        {
            var uRefs = Cap(unconfirmed.Select(x => DownRef(x.Line, x.Row, x.ClippedStart, x.ClippedEnd)).ToList(), out var uTrunc);
            var eu = b.Evidence($"另有 {unconfirmed.Count} 条未确认停机候选，未计入 KPI 与原因排序。", "unconfirmed_downtime_count",
                unconfirmed.Count, "次", "DowntimeEvent", null, now, "/oee", apiWindow,
                new Dictionary<string, double> { ["unconfirmedCount"] = unconfirmed.Count }, uRefs, uTrunc ? $"明细仅列前 {MaxEvidenceRecords} 条" : null);
            foreach (var u in unconfirmed.Take(20))
                b.Gap("unconfirmed_downtime", $"未确认停机事件 #{u.Row.Id}（{u.Line.Name}，{LocalTime(u.ClippedStart, zone)} 起）未计入统计", eventId: u.Row.Id, lineId: u.Line.Id);
            b.Confirm("确认未确认的停机事件", $"窗口内有 {unconfirmed.Count} 条未确认停机候选，经操作员确认后才计入统计。", [eu], "/oee");
        }

        b.Confirm("核实主要原因是否为根因", "停机原因来自记录分类，请结合现场交接班记录、设备状态与报警记录确认。",
            groups.Count > 0 ? [groupEvidence[groups[0].ReasonId]] : [primaryLineEv], "/oee");

        var topGroup = groups.FirstOrDefault();
        b.Step($"回查 {primary.Line.Name} 的停机事件原始记录并与现场交接班记录核对",
            "确认停机次数、时长与原因口径（只统计已确认事件，事件裁剪到查询窗口内）", [primaryLineEv], primary.Line.Name);
        if (topGroup is not null)
            b.Step($"检查与停机原因「{topGroup.Name}」对应的设备、工位与工艺条件",
                "验证记录原因是否为主要根因，排查重复触发的设备/物料/程序问题", [groupEvidence[topGroup.ReasonId]], primary.Line.Name);
        if (missingReason.Count > 0 || unconfirmed.Count > 0)
            b.Step("补录或确认未填写原因/未确认的停机事件", "补齐原因分类后才能得到完整排序", [primaryLineEv], primary.Line.Name);
        b.Step($"对比 {primary.Line.Name} 上一周期或相邻班次的停机次数与原因分布", "判断停机频率是否异常升高以及是否集中在同一原因", [primaryLineEv], primary.Line.Name);

        // 验证事件顺序（按开始时间）。
        foreach (var c in confirmed.OrderBy(x => x.ClippedStart).ThenBy(x => x.Row.Id).Take(MaxEvidenceRecords))
            b.Event(new AiDiagnosisEvent(c.ClippedStart, "downtime", $"停机开始：{c.Line.Name}（{ReasonName(c.Row)}）",
                $"事件 #{c.Row.Id}，{LocalTime(c.ClippedStart, zone)}–{LocalTime(c.ClippedEnd, zone)}，{Num(Math.Round(c.Ms / 60000.0, 3))} 分钟，状态 {c.Row.State}，来源 {c.Row.Source}",
                "DowntimeEvent", c.Row.Id.ToString(CultureInfo.InvariantCulture), $"/oee?downtimeId={c.Row.Id}"));

        b.Link("OEE 停机分析", $"/oee?from={from}&to={to}&lineId={primary.Line.Id}", $"/api/oee/analytics?from={from}&to={to}&lineId={primary.Line.Id}");
        b.Link("停机事件列表", $"/oee?from={from}&to={to}&lineId={primary.Line.Id}", $"/api/oee/downtimes?from={from}&to={to}&lineId={primary.Line.Id}");

        var summary = $"{primary.Line.Name} 在 {LocalTime(from, zone)}–{LocalTime(to, zone)} 内已确认停机 {primary.Count} 次、累计 {Num(Math.Round(primaryDuration / 60000.0, 3))} 分钟" +
                      (multiLine ? $"，是 {lineStats.Count} 条有停机记录产线中最频繁的一条" : "") +
                      (topGroup is not null ? $"；记录原因中最多的是「{topGroup.Name}」（{topGroup.Count} 次）。" : "；已确认停机事件均未填写原因，无法排序可能原因。") +
                      $"所有数字均可在证据（{primaryLineEv}{(topGroup is not null ? "," + groupEvidence[topGroup.ReasonId] : "")}）与 DowntimeEvents 原始记录中核对。";
        var verdict = missingReason.Count > 0 || unconfirmed.Count > 0 ? "partial" : "answered";
        return AiFaultDiagnosisResult.Ok(b.Build(verdict, true, summary, basis));
    }

    private static async Task<(List<ProductionLine> Lines, AiFaultDiagnosisResult? Error)> ResolveLinesAsync(
        AiFaultDiagnosisRequest req, AccessContext access, ConfigDbContext cfg, CancellationToken ct)
    {
        var all = await cfg.ProductionLines.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);
        if (req.AreaId is int requestedArea && !access.Has(Permission.View, requestedArea))
            return ([], AiFaultDiagnosisResult.Fail(403, $"无权访问区域：{requestedArea}"));

        if (req.LineId is int lid)
        {
            var line = all.FirstOrDefault(x => x.Id == lid);
            if (line is null) return ([], AiFaultDiagnosisResult.Fail(404, $"产线不存在：{lid}"));
            if (!access.Has(Permission.View, line.AreaId)) return ([], AiFaultDiagnosisResult.Fail(403, $"无权访问产线：{lid}"));
            if (req.AreaId is int a && line.AreaId != a) return ([], AiFaultDiagnosisResult.Fail(404, $"产线 {lid} 不属于区域 {a}"));
            return ([line], null);
        }

        var visible = all.Where(x => x.Enabled && access.Has(Permission.View, x.AreaId)).ToList();
        if (req.AreaId is int area) visible = visible.Where(x => x.AreaId == area).ToList();
        if (!string.IsNullOrWhiteSpace(req.LineKeyword))
        {
            var kw = req.LineKeyword.Trim();
            var matched = visible.Where(x => x.Name.Contains(kw, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matched.Count == 0)
            {
                var hidden = all.FirstOrDefault(x => x.Name.Contains(kw, StringComparison.OrdinalIgnoreCase));
                if (hidden is not null && !access.Has(Permission.View, hidden.AreaId))
                    return ([], AiFaultDiagnosisResult.Fail(403, $"无权访问匹配的产线：{kw}"));
                return ([], AiFaultDiagnosisResult.Fail(404, $"未找到名称包含「{kw}」的产线"));
            }
            visible = matched;
        }
        return (visible, null);
    }
}