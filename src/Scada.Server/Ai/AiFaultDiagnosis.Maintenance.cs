using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Engine.Oee;
using Scada.Server.Endpoints;

namespace Scada.Server.Ai;

public static partial class AiFaultDiagnosis
{
    private sealed record TrendOwner(
        string OwnerType, // line / device
        int Id,
        string Name,
        string AreaName,
        int RecentCount,
        int PreviousCount,
        List<object> RecentEvents, // DowntimeEvent or AlarmEvent
        List<object> PreviousEvents,
        int RecentAllStops = 0,
        int PreviousAllStops = 0)
    {
        public int Delta => RecentCount - PreviousCount;
    }

    private static async Task<AiFaultDiagnosisResult> MaintenanceAsync(
        AiFaultDiagnosisRequest req, AccessContext access, IServiceProvider services, CancellationToken ct)
    {
        if (req.LineId is <= 0) return AiFaultDiagnosisResult.Fail(400, "lineId 必须大于 0");
        if (req.AreaId is <= 0) return AiFaultDiagnosisResult.Fail(400, "areaId 必须大于 0");
        var top = Math.Clamp(req.Top ?? 5, 1, 20);

        var oee = services.GetRequiredService<OeeService>();
        var zone = oee.Zone;
        var now = ScadaTime.NowMs();
        var defaultFrom = now - 7 * DayMs;
        var (from, to, timeErr) = ResolveRange(req.From, req.To, req.Date, defaultFrom, now, zone, null, MaxRangeDays);
        if (timeErr is not null) return AiFaultDiagnosisResult.Fail(400, timeErr);
        var span = to - from;
        var (prevFrom, prevTo, prevErr) = ResolveRange(req.CompareFrom, req.CompareTo, null, from - span, from, zone, null, MaxRangeDays);
        if (prevErr is not null) return AiFaultDiagnosisResult.Fail(400, $"compareFrom/compareTo 无效：{prevErr}");
        var basis = $"近期 {LocalTime(from, zone)} – {LocalTime(to, zone)} 对比上期 {LocalTime(prevFrom, zone)} – {LocalTime(prevTo, zone)}（等长 {Num2(span / 3600000.0)} 小时）；" +
                    "产线故障频率=已确认停机事件中状态为 Fault 的次数（按事件开始时间归属周期）；设备故障频率=非仿真报警事件次数";

        var cfgFactory = services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
        var rtFactory = services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();
        await using var cfg = await cfgFactory.CreateDbContextAsync(ct);
        await using var rt = await rtFactory.CreateDbContextAsync(ct);

        var (lines, linesErr) = await ResolveLinesAsync(req, access, cfg, ct);
        if (linesErr is not null) return linesErr;
        var b = new ReportBuilder(AiFaultDiagnosisKinds.Maintenance, req.Question!, Math.Min(prevFrom, from), Math.Max(prevTo, to), zone, now);
        var areaNames = await cfg.Areas.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        var allDevices = await cfg.Devices.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);
        var deviceById = allDevices.ToDictionary(x => x.Id);
        foreach (var line in lines)
            b.Device(new AiDiagnosisDevice(line.StateTagId, line.Name, line.AreaId, areaNames.GetValueOrDefault(line.AreaId), "production-line"));
        b.Source("产线配置", "config", lines.Count, "ProductionLines", "/api/oee/lines", "仅统计当前账号可见区域内的启用产线");

        if (lines.Count == 0)
        {
            b.Gap("no_production_lines", "当前账号可见范围内没有启用的产线配置，产线故障频率维度无法评估");
        }

        var lineIds = lines.Select(x => x.Id).ToArray();
        List<DowntimeEvent> stopsAll = [];
        if (lineIds.Length > 0)
        {
            stopsAll = await rt.DowntimeEvents.AsNoTracking()
                .Where(x => lineIds.Contains(x.LineId) && ((x.StartTs >= prevFrom && x.StartTs < prevTo) || (x.StartTs >= from && x.StartTs < to)))
                .OrderBy(x => x.StartTs).ThenBy(x => x.Id).ToListAsync(ct);
        }
        var downRecent = stopsAll.Where(x => x.Confirmed && x.StartTs >= from && x.StartTs < to).ToList();
        var downPrev = stopsAll.Where(x => x.Confirmed && x.StartTs >= prevFrom && x.StartTs < prevTo).ToList();
        var unconfirmedRecent = stopsAll.Count(x => !x.Confirmed && x.StartTs >= from && x.StartTs < to);
        var unconfirmedPrev = stopsAll.Count(x => !x.Confirmed && x.StartTs >= prevFrom && x.StartTs < prevTo);
        b.Source("停机事件（近期）", "runtime", stopsAll.Count(x => x.StartTs >= from && x.StartTs < to), "DowntimeEvents",
            $"/api/oee/downtimes?from={from}&to={to}", $"已确认 {downRecent.Count} 条（其中 Fault {downRecent.Count(x => x.State == LineState.Fault)} 条），未确认 {unconfirmedRecent} 条", from, to);
        b.Source("停机事件（上期）", "runtime", stopsAll.Count(x => x.StartTs >= prevFrom && x.StartTs < prevTo), "DowntimeEvents",
            $"/api/oee/downtimes?from={prevFrom}&to={prevTo}", $"已确认 {downPrev.Count} 条（其中 Fault {downPrev.Count(x => x.State == LineState.Fault)} 条），未确认 {unconfirmedPrev} 条", prevFrom, prevTo);

        // 报警事件：可见性过滤 + 区域过滤；若指定了产线，则只统计这些产线所在区域的设备报警。
        var allAlarms = await rt.AlarmEvents.AsNoTracking()
            .Where(x => !x.Simulated && ((x.StartTs >= prevFrom && x.StartTs < prevTo) || (x.StartTs >= from && x.StartTs < to)))
            .OrderBy(x => x.StartTs).ThenBy(x => x.Id).Take(200_000).ToListAsync(ct);
        var visibleDevices = allDevices.Where(x => access.Has(Permission.View, x.AreaId)).ToList();
        if (req.AreaId is int areaFilter) visibleDevices = visibleDevices.Where(x => x.AreaId == areaFilter).ToList();
        var allowedLineAreas = lines.Count > 0 ? lines.Select(x => x.AreaId).ToHashSet() : null;
        if (req.LineId is int || !string.IsNullOrWhiteSpace(req.LineKeyword))
        {
            // 明确指定产线时，报警趋势只在该产线所属区域（若单产线则限定状态测点所属设备或其区域内的设备）
            if (lines.Count == 1)
            {
                var stateDeviceId = lines[0].StateTagId is int stid && cfg.Tags.AsNoTracking().Any(t => t.Id == stid)
                    ? cfg.Tags.AsNoTracking().Where(t => t.Id == stid).Select(t => t.DeviceId).FirstOrDefault() : null;
                if (stateDeviceId is int sd) allowedLineAreas = null;
            }
        }
        var areaAllowedDeviceIds = allowedLineAreas is null
            ? null
            : visibleDevices.Where(d => allowedLineAreas.Contains(d.AreaId)).Select(d => d.Id).ToHashSet();
        var lineScoped = req.LineId is int || !string.IsNullOrWhiteSpace(req.LineKeyword);
        int? explicitStateDevice = null;
        if (lineScoped && lines.Count == 1 && lines[0].StateTagId is int stateTagId)
            explicitStateDevice = await cfg.Tags.AsNoTracking().Where(t => t.Id == stateTagId).Select(t => t.DeviceId).FirstOrDefaultAsync(ct);

        var alarms = allAlarms.Where(a => EndpointHelpers.CanAlarm(access, Permission.View, a))
            .Where(a => a.DeviceId is int did && deviceById.TryGetValue(did, out var d) && access.Has(Permission.View, d.AreaId))
            .Where(a =>
            {
                if (a.DeviceId is not int did) return false;
                if (!visibleDevices.Any(d => d.Id == did)) return false;
                if (lineScoped)
                {
                    if (explicitStateDevice is int esd) return did == esd;
                    if (areaAllowedDeviceIds is not null) return areaAllowedDeviceIds.Contains(did);
                    return true;
                }
                return true;
            }).ToList();
        var alarmsRecent = alarms.Where(x => x.StartTs >= from && x.StartTs < to).ToList();
        var alarmsPrev = alarms.Where(x => x.StartTs >= prevFrom && x.StartTs < prevTo).ToList();
        var alarmsNoDevice = allAlarms.Count(a => a.DeviceId is null && EndpointHelpers.CanAlarm(access, Permission.View, a)
            && (req.AreaId is null || true) && a.StartTs >= from && a.StartTs < to);
        b.Source("报警事件（近期）", "runtime", alarmsRecent.Count, "AlarmEvents", $"/api/alarms?from={from}&to={to}",
            "非仿真报警事件；按设备归集（未关联设备的报警除外）", from, to);
        b.Source("报警事件（上期）", "runtime", alarmsPrev.Count, "AlarmEvents", $"/api/alarms?from={prevFrom}&to={prevTo}",
            "非仿真报警事件；按设备归集（未关联设备的报警除外）", prevFrom, prevTo);
        b.Source("设备配置", "config", visibleDevices.Count, "Devices", "/api/devices", "仅统计当前账号可见且启用的设备");

        var minWindowStart = Math.Min(prevFrom, from);
        var maxWindowEnd = Math.Max(prevTo, to);
        var anyEvents = stopsAll.Count > 0 || alarms.Count > 0;
        if (!anyEvents)
        {
            return Insufficient(b, "近期与上期两个周期内没有任何停机或报警记录，无法判断哪些设备的故障频率正在上升（也可能是记录缺失或设备未采集）。",
                "no_fault_history", "两个周期内停机事件与报警事件均为 0", basis);
        }

        // ── 产线故障频率趋势（已确认 Fault 停机次数）────────────────────────────────
        var lineTrends = new List<TrendOwner>();
        foreach (var line in lines)
        {
            var recentFaults = downRecent.Where(x => x.LineId == line.Id && x.State == LineState.Fault).Cast<object>().ToList();
            var prevFaults = downPrev.Where(x => x.LineId == line.Id && x.State == LineState.Fault).Cast<object>().ToList();
            lineTrends.Add(new TrendOwner("line", line.Id, line.Name, areaNames.GetValueOrDefault(line.AreaId) ?? "", recentFaults.Count, prevFaults.Count,
                recentFaults, prevFaults,
                downRecent.Count(x => x.LineId == line.Id), downPrev.Count(x => x.LineId == line.Id)));
        }

        // ── 设备报警频率趋势 ──────────────────────────────────────────────────────
        var deviceTrends = new List<TrendOwner>();
        var deviceIdsInAlarms = alarms.Where(a => a.DeviceId is not null).Select(a => a.DeviceId!.Value).Distinct().OrderBy(x => x).ToList();
        foreach (var did in deviceIdsInAlarms)
        {
            if (!deviceById.TryGetValue(did, out var dev)) continue;
            var recent = alarmsRecent.Where(a => a.DeviceId == did).Cast<object>().ToList();
            var prev = alarmsPrev.Where(a => a.DeviceId == did).Cast<object>().ToList();
            deviceTrends.Add(new TrendOwner("device", dev.Id, dev.Name, areaNames.GetValueOrDefault(dev.AreaId) ?? "", recent.Count, prev.Count, recent, prev));
        }

        var rising = lineTrends.Concat(deviceTrends).Where(x => x.Delta > 0 && x.RecentCount > 0)
            .OrderByDescending(x => x.Delta).ThenByDescending(x => x.RecentCount).ThenBy(x => x.OwnerType, StringComparer.Ordinal).ThenBy(x => x.Id).ToList();

        static List<AiFaultDiagnosisRecordRef> Cap(List<AiFaultDiagnosisRecordRef> refs, out bool truncated)
        {
            truncated = refs.Count > MaxEvidenceRecords;
            return truncated ? refs.Take(MaxEvidenceRecords).ToList() : refs;
        }

        var lineIdsByName = lines.ToDictionary(x => x.Id, x => x.Name);
        AiFaultDiagnosisRecordRef EventRef(object ev)
        {
            if (ev is DowntimeEvent d)
            {
                var ln = lineIdsByName.GetValueOrDefault(d.LineId) ?? $"#{d.LineId}";
                return new AiFaultDiagnosisRecordRef("DowntimeEvent", d.Id.ToString(CultureInfo.InvariantCulture), d.StartTs,
                    $"{ln} 故障停机 #{d.Id}（{d.State}）", $"/oee?downtimeId={d.Id}",
                    $"/api/oee/downtimes?from={minWindowStart}&to={maxWindowEnd}&lineId={d.LineId}");
            }
            var a = (AlarmEvent)ev;
            var devName = a.DeviceId is int did && deviceById.TryGetValue(did, out var dev) ? dev.Name : $"#{a.DeviceId}";
            return new AiFaultDiagnosisRecordRef("AlarmEvent", a.Id.ToString(CultureInfo.InvariantCulture), a.StartTs,
                $"{devName} 报警 #{a.Id}：{NormalizeAlarmMessage(a.Message)}", $"/alarms?focus={a.Id}",
                $"/api/alarms?from={minWindowStart}&to={maxWindowEnd}");
        }
        static string NormalizeAlarmMessage(string? message) => Regex.Replace((message ?? "").Trim(), @"\s+", " ");

        // 汇总证据（用于“未发现上升”或整体对比）。
        var recentFaultAll = lineTrends.Sum(x => x.RecentCount);
        var prevFaultAll = lineTrends.Sum(x => x.PreviousCount);
        var refsAll = Cap(lineTrends.SelectMany(x => x.RecentEvents.Concat(x.PreviousEvents).Select(EventRef)).ToList(), out var allTrunc);
        var evTotals = b.Evidence(
            $"全部 {lines.Count} 条可见产线：近期确认故障停机 {recentFaultAll} 次（确认停机总数 {downRecent.Count} 次），上期 {prevFaultAll} 次（确认停机总数 {downPrev.Count} 次）；" +
            $"按设备归集的非仿真报警：近期 {alarmsRecent.Count} 条，上期 {alarmsPrev.Count} 条。",
            "fault_frequency_totals", recentFaultAll, "次", "DowntimeEvent", null, from, "/oee", $"/api/oee/downtimes?from={from}&to={to}",
            new Dictionary<string, double>
            {
                ["recentLineFaults"] = recentFaultAll, ["previousLineFaults"] = prevFaultAll,
                ["recentAllStops"] = downRecent.Count, ["previousAllStops"] = downPrev.Count,
                ["recentAlarms"] = alarmsRecent.Count, ["previousAlarms"] = alarmsPrev.Count
            }, refsAll, allTrunc ? $"明细仅列前 {MaxEvidenceRecords} 条" : null);

        var ownerEv = new Dictionary<string, (string RecentEv, string PrevEv, string DeltaEv)>();
        foreach (var o in rising.Take(Math.Max(top, 5)))
        {
            var recentRefs = Cap(o.RecentEvents.Select(EventRef).ToList(), out var rTrunc);
            var prevRefs = Cap(o.PreviousEvents.Select(EventRef).ToList(), out var pTrunc);
            var noun = o.OwnerType == "line" ? "确认故障停机" : "非仿真报警";
            var extra = o.OwnerType == "line" ? $"（同周期全部已确认停机 {o.RecentAllStops} 次 vs {o.PreviousAllStops} 次）" : "";
            var recentEv = b.Evidence(
                $"「{o.Name}」近期（{LocalTime(from, zone)}–{LocalTime(to, zone)}）{noun} {o.RecentCount} 次{extra}。",
                o.OwnerType == "line" ? "line_fault_count" : "device_alarm_count", o.RecentCount, "次",
                o.OwnerType == "line" ? "DowntimeEvent" : "AlarmEvent", null, from,
                o.OwnerType == "line" ? "/oee" : "/alarms", o.OwnerType == "line" ? $"/api/oee/downtimes?from={from}&to={to}&lineId={o.Id}" : $"/api/alarms?from={from}&to={to}",
                new Dictionary<string, double> { ["count"] = o.RecentCount }, recentRefs, rTrunc ? $"明细仅列前 {MaxEvidenceRecords} 条" : null);
            var prevEv = b.Evidence(
                $"「{o.Name}」上期（{LocalTime(prevFrom, zone)}–{LocalTime(prevTo, zone)}）{noun} {o.PreviousCount} 次" +
                (o.OwnerType == "line" ? $"（同周期全部已确认停机 {o.PreviousAllStops} 次）" : "") + "。",
                o.OwnerType == "line" ? "line_fault_count" : "device_alarm_count", o.PreviousCount, "次",
                o.OwnerType == "line" ? "DowntimeEvent" : "AlarmEvent", null, prevFrom,
                o.OwnerType == "line" ? "/oee" : "/alarms", o.OwnerType == "line" ? $"/api/oee/downtimes?from={prevFrom}&to={prevTo}&lineId={o.Id}" : $"/api/alarms?from={prevFrom}&to={prevTo}",
                new Dictionary<string, double> { ["count"] = o.PreviousCount }, prevRefs, pTrunc ? $"明细仅列前 {MaxEvidenceRecords} 条" : null);
            var deltaEv = b.Evidence(
                $"「{o.Name}」{noun}较上期增加 {o.Delta} 次（近期 {o.RecentCount} − 上期 {o.PreviousCount}）。",
                o.OwnerType == "line" ? "line_fault_delta" : "device_alarm_delta", o.Delta, "次",
                o.OwnerType == "line" ? "DowntimeEvent" : "AlarmEvent", null, from, "/maintenance",
                o.OwnerType == "line" ? $"/api/oee/downtimes?from={from}&to={to}&lineId={o.Id}" : $"/api/alarms?from={from}&to={to}",
                new Dictionary<string, double> { ["recentCount"] = o.RecentCount, ["previousCount"] = o.PreviousCount, ["delta"] = o.Delta },
                recentRefs.Concat(prevRefs).ToList());
            ownerEv[o.OwnerType + ":" + o.Id] = (recentEv, prevEv, deltaEv);
        }

        // ── 发现的问题 ────────────────────────────────────────────────────────────
        if (rising.Count > 0)
        {
            var topOwner = rising[0];
            var topEv = ownerEv[topOwner.OwnerType + ":" + topOwner.Id];
            var noun = topOwner.OwnerType == "line" ? "确认故障停机" : "非仿真报警";
            b.Finding("fault_frequency_rising", "warning", $"故障频率上升最多：{topOwner.Name}（+{topOwner.Delta} 次）",
                $"「{topOwner.Name}」({topOwner.AreaName}) 近期{noun} {topOwner.RecentCount} 次，上期 {topOwner.PreviousCount} 次，增加 {topOwner.Delta} 次" +
                (topOwner.OwnerType == "line" ? $"（近期全部已确认停机 {topOwner.RecentAllStops} 次 vs 上期 {topOwner.PreviousAllStops} 次）" : "") + "。",
                topEv.RecentEv, topEv.PrevEv, topEv.DeltaEv, evTotals);
            if (rising.Count > 1)
            {
                var ranked = rising.Take(Math.Min(top, rising.Count)).ToList();
                b.Finding("fault_frequency_ranking", "info", $"故障频率上升的设备/产线（前 {ranked.Count}）",
                    string.Join("；", ranked.Select(x => $"{(x.OwnerType == "line" ? "产线" : "设备")}「{x.Name}」{x.RecentCount} 次 vs 上期 {x.PreviousCount} 次（+{x.Delta}）")),
                    ranked.Select(x => ownerEv[x.OwnerType + ":" + x.Id].DeltaEv).Append(evTotals).ToArray());
            }
        }
        else
        {
            b.Finding("fault_frequency_stable", "info", "未发现故障频率上升的设备/产线",
                $"评估了 {lines.Count} 条产线（近期确认故障停机 {recentFaultAll} 次 vs 上期 {prevFaultAll} 次）与 {deviceTrends.Count} 台有报警的设备（近期报警 {alarmsRecent.Count} 条 vs 上期 {alarmsPrev.Count} 条）；没有任何产线或设备的近期故障次数高于上期。",
                evTotals);
        }

        if (unconfirmedRecent + unconfirmedPrev > 0)
        {
            b.Gap("unconfirmed_downtime_excluded", $"两个周期内共有 {unconfirmedRecent + unconfirmedPrev} 条未确认停机事件（近期 {unconfirmedRecent}、上期 {unconfirmedPrev}）未计入故障频率");
            b.Confirm("确认未确认的停机事件", "未确认停机事件不计入故障频率；确认后可能改变趋势排名。", [evTotals], "/oee");
        }
        if (alarmsNoDevice > 0)
            b.Confirm("部分报警未关联设备", $"近期有 {alarmsNoDevice} 条报警未关联设备（或设备已删除），无法计入设备故障频率趋势。", [evTotals], "/alarms");
        if (lines.Count == 0)
            b.Confirm("产线数据缺失", "当前账号可见范围内没有启用的产线配置，本次只能根据设备报警判断趋势。", [evTotals], "/oee");

        // ── 可能原因及排序 ────────────────────────────────────────────────────────
        var reasonIdsUsed = downRecent.Concat(downPrev).Where(x => x.ReasonId is not null).Select(x => x.ReasonId!.Value).Distinct().ToList();
        var reasons = reasonIdsUsed.Count > 0
            ? await cfg.DowntimeReasons.AsNoTracking().Where(x => reasonIdsUsed.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x, ct)
            : new Dictionary<int, DowntimeReason>();
        string ReasonName(int? id) => id is int rid && reasons.TryGetValue(rid, out var r) ? (string.IsNullOrWhiteSpace(r.Name) ? r.Code : r.Name) : "未填写原因";

        var alarmRuleIds = alarms.Select(a => a.RuleId).Where(x => x is not null).Select(x => x!.Value).Distinct().ToList();
        var alarmRules = alarmRuleIds.Count > 0
            ? await cfg.AlarmRules.AsNoTracking().Where(x => alarmRuleIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x, ct)
            : new Dictionary<int, AlarmRule>();
        string AlarmGroupName(AlarmEvent a) =>
            a.RuleId is int rid && alarmRules.TryGetValue(rid, out var r) && !string.IsNullOrWhiteSpace(r.Message) ? r.Message.Trim()
            : !string.IsNullOrWhiteSpace(a.Message) ? NormalizeAlarmMessage(a.Message) : "未命名报警";

        var causeCandidates = new List<(TrendOwner Owner, int Support, string Cause, string Basis, string Confidence, string[] EvIds, string Caveat)>();
        foreach (var o in rising.Take(5))
        {
            if (o.OwnerType == "line")
            {
                var evs = o.RecentEvents.Cast<DowntimeEvent>().ToList();
                var prevEvs = o.PreviousEvents.Cast<DowntimeEvent>().ToList();
                var named = evs.Where(x => x.ReasonId is not null).GroupBy(x => x.ReasonId!.Value)
                    .Select(g => new { ReasonId = g.Key, Count = g.Count(), PrevCount = prevEvs.Count(x => x.ReasonId == g.Key) })
                    .OrderByDescending(x => x.Count).ThenByDescending(x => x.PrevCount).ThenBy(x => x.ReasonId).ToList();
                var missing = evs.Count(x => x.ReasonId is null);
                if (named.Count == 0)
                {
                    b.Confirm($"「{o.Name}」近期故障缺少停机原因", $"该产线近期 {evs.Count} 次确认故障停机均未填写停机原因，无法给出原因排序，请补录后复查。", [ownerEv[o.OwnerType + ":" + o.Id].RecentEv], "/oee");
                    continue;
                }
                var topReason = named[0];
                var reasonEvents = evs.Where(x => x.ReasonId == topReason.ReasonId).ToList();
                var refs = Cap(reasonEvents.Select(e => EventRef(e)).ToList(), out var trunc);
                var reasonEv = b.Evidence(
                    $"「{o.Name}」近期 {evs.Count} 次确认故障停机中，原因「{ReasonName(topReason.ReasonId)}」{topReason.Count} 次（上期同原因 {topReason.PrevCount} 次）。",
                    "line_fault_reason_count", topReason.Count, "次", "DowntimeEvent", null, from, "/oee",
                    $"/api/oee/downtimes?from={from}&to={to}&lineId={o.Id}",
                    new Dictionary<string, double> { ["recentCount"] = topReason.Count, ["previousCount"] = topReason.PrevCount }, refs,
                    trunc ? $"明细仅列前 {MaxEvidenceRecords} 条" : null);
                causeCandidates.Add((o, o.Delta, $"产线「{o.Name}」近期故障集中于停机原因「{ReasonName(topReason.ReasonId)}」",
                    $"该产线近期确认故障停机 {evs.Count} 次（较上期 +{o.Delta} 次），其中记录原因「{ReasonName(topReason.ReasonId)}」{topReason.Count} 次（上期 {topReason.PrevCount} 次）" +
                    (missing > 0 ? $"；另有 {missing} 次未填写原因" : "") + "。排序依据：所属产线/设备的故障次数增幅降序，其次按原因出现次数降序。",
                    topReason.Count >= 2 ? "medium" : "low", [ownerEv[o.OwnerType + ":" + o.Id].DeltaEv, reasonEv],
                    "停机原因来自现场事件记录，未验证根本原因。"));
            }
            else
            {
                var evs = o.RecentEvents.Cast<AlarmEvent>().ToList();
                var prevEvs = o.PreviousEvents.Cast<AlarmEvent>().ToList();
                var groups = evs.GroupBy(AlarmGroupName)
                    .Select(g => new { Name = g.Key, Events = g.OrderBy(x => x.StartTs).ToList(), PrevCount = prevEvs.Count(p => AlarmGroupName(p) == g.Key) })
                    .OrderByDescending(x => x.Events.Count).ThenByDescending(x => x.PrevCount).ThenBy(x => x.Name, StringComparer.Ordinal).ToList();
                if (groups.Count == 0) continue;
                var topGroup = groups[0];
                var rule = topGroup.Events.Select(x => x.RuleId).Where(x => x is not null).Select(x => x!.Value).Distinct()
                    .Where(alarmRules.ContainsKey).Select(x => alarmRules[x]).FirstOrDefault();
                var refs = Cap(topGroup.Events.Select(e => EventRef(e)).ToList(), out var trunc);
                var groupEv = b.Evidence(
                    $"设备「{o.Name}」近期 {evs.Count} 条非仿真报警中，「{topGroup.Name}」{topGroup.Events.Count} 条（上期同组 {topGroup.PrevCount} 条）。",
                    "device_alarm_rule_count", topGroup.Events.Count, "条", "AlarmEvent", null, from, "/alarms",
                    $"/api/alarms?from={from}&to={to}",
                    new Dictionary<string, double> { ["recentCount"] = topGroup.Events.Count, ["previousCount"] = topGroup.PrevCount }, refs,
                    trunc ? $"明细仅列前 {MaxEvidenceRecords} 条" : null);
                var causeText = $"设备「{o.Name}」近期报警集中于「{topGroup.Name}」" +
                                (!string.IsNullOrWhiteSpace(rule?.Cause) ? $"（规则参考原因，未验证：{rule!.Cause!.Trim()}）" : "");
                causeCandidates.Add((o, o.Delta, causeText,
                    $"该设备近期非仿真报警 {evs.Count} 条（较上期 +{o.Delta} 条），其中「{topGroup.Name}」{topGroup.Events.Count} 条（上期 {topGroup.PrevCount} 条）；" +
                    (string.IsNullOrWhiteSpace(rule?.Action) ? "规则未配置参考动作。" : $"规则参考动作：{rule!.Action!.Trim()}。") +
                    "排序依据：所属产线/设备的故障次数增幅降序，其次按报警组出现次数降序。",
                    topGroup.Events.Count >= 2 ? "medium" : "low", [ownerEv[o.OwnerType + ":" + o.Id].DeltaEv, groupEv],
                    "报警分组与规则参考原因来自报警记录及规则配置，未验证根本原因。"));
            }
        }
        foreach (var c in causeCandidates.OrderByDescending(x => x.Owner.Delta).ThenByDescending(x => x.Support).ThenBy(x => x.Owner.OwnerType, StringComparer.Ordinal).ThenBy(x => x.Owner.Id).Take(8))
            b.Cause(c.Cause, c.Basis, c.Confidence, c.EvIds, c.Caveat);

        if (rising.Count == 0)
            b.Confirm("继续观察更长周期", "当前两个对比周期内没有故障频率上升的产线/设备；若事件总量较少，趋势可能受偶发事件影响，建议下个周期复查。", [evTotals], "/maintenance");

        // ── 建议检查步骤 ──────────────────────────────────────────────────────────
        if (rising.Count > 0)
        {
            var topOwner = rising[0];
            var topEv = ownerEv[topOwner.OwnerType + ":" + topOwner.Id];
            b.Step($"调阅「{topOwner.Name}」近期与上期的故障/报警原始记录，确认时间分布与重复模式",
                "核实故障频率上升是否真实，排除重复报警、补录或统计口径影响", [topEv.RecentEv, topEv.PrevEv, topEv.DeltaEv], topOwner.Name);
            b.Step($"检查「{topOwner.Name}」对应设备的机械/电气状态、易损件与近期维护工单",
                "判断故障频率上升是否与设备磨损、松动、污染或维护不足有关", [topEv.DeltaEv], topOwner.Name);
            if (causeCandidates.Count > 0)
                b.Step($"针对主要上升原因/报警组核查现场条件：{causeCandidates[0].Cause}", "验证原因排序中的首要项，制定针对性维护措施", causeCandidates[0].EvIds, topOwner.Name);
            b.Step($"为「{topOwner.Name}」安排预防性检查并在下一周期复查故障频率", "验证维护措施是否有效，形成闭环", [topEv.DeltaEv, evTotals], topOwner.Name);
        }
        else
        {
            b.Step("核对周期内停机与报警记录的完整性", "确认“未上升”不是由于记录缺失或设备未采集造成的", [evTotals]);
            b.Step("对故障次数绝对量较高但未上升的设备按计划执行维护", "防止高发故障进一步恶化", [evTotals]);
        }

        b.Link("维护中心", "/maintenance", "/api/maintenance/plans");
        b.Link("停机事件", $"/oee?from={prevFrom}&to={to}", $"/api/oee/downtimes?from={prevFrom}&to={to}");
        b.Link("报警记录", $"/alarms?from={prevFrom}&to={to}", $"/api/alarms?from={prevFrom}&to={to}");

        var summary = rising.Count > 0
            ? $"对比 {LocalTime(prevFrom, zone)}–{LocalTime(prevTo, zone)} 与 {LocalTime(from, zone)}–{LocalTime(to, zone)}：共有 {rising.Count} 个产线/设备故障频率上升，最高为「{rising[0].Name}」（{rising[0].RecentCount} 次 vs 上期 {rising[0].PreviousCount} 次，+{rising[0].Delta} 次）。数字可在证据（{evTotals},{ownerEv[rising[0].OwnerType + ":" + rising[0].Id].DeltaEv}）与原始记录中核对。"
            : $"对比上期与近期：{lines.Count} 条产线的确认故障停机 {recentFaultAll} 次 vs {prevFaultAll} 次，{deviceTrends.Count} 台有报警的设备报警 {alarmsRecent.Count} 条 vs {alarmsPrev.Count} 条，未发现故障频率上升的产线或设备。";
        var verdict = b.Gaps.Count > 0 ? "partial" : "answered";
        return AiFaultDiagnosisResult.Ok(b.Build(verdict, true, summary, basis));
    }
}