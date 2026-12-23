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
    private static async Task<AiFaultDiagnosisResult> AlarmAsync(
        AiFaultDiagnosisRequest req, AccessContext access, IServiceProvider services, CancellationToken ct)
    {
        if (req.AreaId is <= 0) return AiFaultDiagnosisResult.Fail(400, "areaId 必须大于 0");
        if (req.DeviceId is <= 0) return AiFaultDiagnosisResult.Fail(400, "deviceId 必须大于 0");
        var top = Math.Clamp(req.Top ?? 10, 1, 50);

        var oee = services.GetRequiredService<OeeService>();
        var zone = oee.Zone;
        var now = ScadaTime.NowMs();
        var defaultFrom = now - 7 * DayMs;
        var (from, to, timeErr) = ResolveRange(req.From, req.To, req.Date, defaultFrom, now, zone, null, MaxRangeDays);
        if (timeErr is not null) return AiFaultDiagnosisResult.Fail(400, timeErr);
        var basis = $"查询窗口 {LocalTime(from, zone)} – {LocalTime(to, zone)}（统计非仿真报警事件；仿真/演练报警单独列出不计入排名）";

        var cfgFactory = services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
        var rtFactory = services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();
        await using var cfg = await cfgFactory.CreateDbContextAsync(ct);
        await using var rt = await rtFactory.CreateDbContextAsync(ct);

        if (req.AreaId is int requestedArea && !access.Has(Permission.View, requestedArea))
            return AiFaultDiagnosisResult.Fail(403, $"无权访问区域：{requestedArea}");

        var devices = await cfg.Devices.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x, ct);
        Device? explicitDevice = null;
        if (req.DeviceId is int did)
        {
            devices.TryGetValue(did, out explicitDevice);
            if (explicitDevice is null) return AiFaultDiagnosisResult.Fail(404, $"设备不存在：{did}");
            if (!access.Has(Permission.View, explicitDevice.AreaId)) return AiFaultDiagnosisResult.Fail(403, $"无权访问设备：{did}");
        }

        var b = new ReportBuilder(AiFaultDiagnosisKinds.Alarm, req.Question!, from, to, zone, now);
        var areaNames = await cfg.Areas.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Name, ct);

        // 查询窗口内报警（上限 20 万条防止单次请求拖垮服务；正常窗口远低于上限）。
        var query = rt.AlarmEvents.AsNoTracking().Where(x => x.StartTs >= from && x.StartTs < to);
        if (req.DeviceId is int devId) query = query.Where(x => x.DeviceId == devId);
        var loaded = await query.OrderBy(x => x.StartTs).ThenBy(x => x.Id).Take(200_000).ToListAsync(ct);

        // 先按调用者区域权限过滤（与 /api/alarms 同一判定），再按 areaId 过滤。
        var tagIds = loaded.Where(x => x.TagId is not null).Select(x => x.TagId!.Value).Distinct().ToList();
        var tags = await cfg.Tags.AsNoTracking().Where(x => tagIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x, ct);
        int? AreaOfAlarm(AlarmEvent a)
        {
            if (a.DeviceId is int d && devices.TryGetValue(d, out var dev)) return dev.AreaId;
            if (a.TagId is int tid && tags.TryGetValue(tid, out var tag) && tag.DeviceId is int td && devices.TryGetValue(td, out var tdev)) return tdev.AreaId;
            return null;
        }
        var visible = loaded.Where(a => EndpointHelpers.CanAlarm(access, Permission.View, a)).ToList();
        if (req.AreaId is int areaFilter)
            visible = visible.Where(a => AreaOfAlarm(a) == areaFilter).ToList();
        if (req.DeviceId is int df) visible = visible.Where(a => a.DeviceId == df).ToList();

        var official = visible.Where(x => !x.Simulated).ToList();
        var simulated = visible.Where(x => x.Simulated).ToList();
        var annunciatedCount = official.Count(x => AlarmStates.Annunciated(x));
        var nonAnnunciated = official.Count - annunciatedCount;

        b.Source("报警事件", "runtime", visible.Count, "AlarmEvents", $"/api/alarms?from={from}&to={to}",
            $"窗口内可见报警 {visible.Count} 条：非仿真 {official.Count} 条（应报警 {annunciatedCount} 条），仿真 {simulated.Count} 条{(loaded.Count >= 200_000 ? "；达到 20 万条读取上限" : "")}");

        if (official.Count == 0)
        {
            if (simulated.Count > 0)
            {
                var eSim = b.Evidence($"窗口内只有 {simulated.Count} 条仿真/演练报警，没有可用于排名的正式报警记录。", "simulated_alarm_count",
                    simulated.Count, "条", "AlarmEvent", null, now, "/alarms", $"/api/alarms?from={from}&to={to}",
                    new Dictionary<string, double> { ["simulatedCount"] = simulated.Count }, null);
                b.Gap("simulated_alarms_only", $"窗口内有 {simulated.Count} 条仿真报警，但正式报警为 0 条；仿真报警不计入排名", eventId: simulated[0].Id);
                b.Confirm("确认是否存在正式报警", "窗口内只有仿真/演练报警；请确认报警规则是否启用、采集是否正常。", [eSim], "/alarms");
                return Insufficient(b, $"窗口内只有 {simulated.Count} 条仿真/演练报警，没有正式报警记录，数据不足，无法判断出现最多的故障。",
                    "no_official_alarms", "正式报警为 0 条", basis);
            }
            var e0 = b.Evidence($"窗口内 {from}–{to} 没有可见的报警记录（0 条）。", "alarm_count", 0, "条", "AlarmEvent", null, now,
                "/alarms", $"/api/alarms?from={from}&to={to}", new Dictionary<string, double> { ["alarmCount"] = 0 }, []);
            b.Finding("no_alarms", "insufficient", "窗口内没有报警记录", "没有报警记录可能是确实无故障，也可能是报警规则未配置、被抑制或采集缺失，无法据此判断故障排名。", e0);
            b.Confirm("确认报警配置与采集状态", "窗口内报警为 0 条；请确认相关设备已采集且报警规则已启用。", [e0], "/alarms");
            b.Step("检查窗口内设备在线状态与报警规则启用状态", "排除报警未采集或规则未启用的可能，再判断是否真的没有故障", [e0]);
            return Insufficient(b, "窗口内没有报警记录，数据不足，无法判断出现最多的故障（也可能是报警规则未配置或未采集）。",
                "no_alarms", "报警事件 0 条", basis);
        }

        var ruleIds = official.Where(x => x.RuleId is not null).Select(x => x.RuleId!.Value).Distinct().ToList();
        var rules = await cfg.AlarmRules.AsNoTracking().Where(x => ruleIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x, ct);
        var effectiveRules = await cfg.AlarmRules.AsNoTracking().CountAsync(ct);
        b.Source("报警规则", "config", effectiveRules, "AlarmRules", "/api/alarm-rules", "用于展示规则消息与参考原因/动作（未验证）");

        static string NormalizeMessage(string? message) => Regex.Replace((message ?? string.Empty).Trim(), @"\s+", " ");
        var groups = official
            .GroupBy(a => a.RuleId is int rid ? "R:" + rid.ToString(CultureInfo.InvariantCulture) : "M:" + NormalizeMessage(a.Message))
            .Select(g =>
            {
                var events = g.OrderBy(x => x.StartTs).ThenBy(x => x.Id).ToList();
                var first = events[0];
                AlarmRule? rule = first.RuleId is int rid2 && rules.TryGetValue(rid2, out var r0) ? r0 : null;
                var name = rule?.Message is { Length: > 0 } rm ? rm.Trim()
                    : !string.IsNullOrWhiteSpace(first.Message) ? NormalizeMessage(first.Message) : $"报警组 {g.Key}";
                var deviceIds = events.Where(x => x.DeviceId is not null).Select(x => x.DeviceId!.Value).Distinct().OrderBy(x => x).ToList();
                var annunciated = events.Count(x => AlarmStates.Annunciated(x));
                return new
                {
                    Key = g.Key, Name = name, Events = events, Rule = rule, DeviceIds = deviceIds,
                    FirstTs = first.StartTs, LastTs = events[^1].StartTs, Annunciated = annunciated,
                    Cause = rule?.Cause, Action = rule?.Action
                };
            })
            .OrderByDescending(g => g.Events.Count).ThenByDescending(g => g.Annunciated).ThenBy(g => g.FirstTs).ThenBy(g => g.Key, StringComparer.Ordinal)
            .ToList();

        static List<AiFaultDiagnosisRecordRef> Cap(List<AiFaultDiagnosisRecordRef> refs, out bool truncated)
        {
            truncated = refs.Count > MaxEvidenceRecords;
            return truncated ? refs.Take(MaxEvidenceRecords).ToList() : refs;
        }

        AiFaultDiagnosisRecordRef AlarmRef(AlarmEvent a, string? prefix = null)
        {
            var devName = a.DeviceId is int d && devices.TryGetValue(d, out var dev) ? dev.Name : null;
            return new AiFaultDiagnosisRecordRef("AlarmEvent", a.Id.ToString(CultureInfo.InvariantCulture), a.StartTs,
                $"{prefix ?? ""}{NormalizeMessage(a.Message)}{(devName is null ? "" : $"（{devName}）")}",
                $"/alarms?focus={a.Id}", $"/api/alarms?from={from}&to={to}");
        }

        var allRefs = Cap(official.Select(a => AlarmRef(a)).ToList(), out var allTrunc);
        var evTotal = b.Evidence(
            $"窗口内非仿真报警共 {official.Count} 条，其中应报警（未抑制、未暂挂、未抖动）{annunciatedCount} 条；另有仿真/演练报警 {simulated.Count} 条（不计入统计）。",
            "alarm_count", official.Count, "条", "AlarmEvent", null, from, "/alarms", $"/api/alarms?from={from}&to={to}",
            new Dictionary<string, double>
            {
                ["alarmCount"] = official.Count, ["annunciatedCount"] = annunciatedCount,
                ["nonAnnunciatedCount"] = nonAnnunciated, ["simulatedCount"] = simulated.Count
            }, allRefs, allTrunc ? $"明细仅列前 {MaxEvidenceRecords} 条" : null);

        var groupEv = new Dictionary<string, string>();
        foreach (var g in groups.Take(Math.Max(top, 5)))
        {
            var pct = official.Count > 0 ? g.Events.Count * 100.0 / official.Count : 0;
            var refs = Cap(g.Events.Select(a => AlarmRef(a)).ToList(), out var trunc);
            var devNames = g.DeviceIds.Select(id => devices.TryGetValue(id, out var d) ? d.Name : $"#{id}").Take(8).ToList();
            var levels = string.Join("/", g.Events.GroupBy(x => x.Level.ToString()).OrderByDescending(x => x.Count()).Select(x => $"{x.Key} {x.Count()}"));
            groupEv[g.Key] = b.Evidence(
                $"报警「{g.Name}」：{g.Events.Count} 条，占非仿真报警 {Pct(pct)}；应报警 {g.Annunciated} 条；涉及设备：{(devNames.Count > 0 ? string.Join("、", devNames) : "未关联设备")}；首次 {LocalTime(g.FirstTs, zone)}，最近 {LocalTime(g.LastTs, zone)}；等级分布 {levels}。",
                "alarm_group_count", g.Events.Count, "条", "AlarmEvent", null, g.FirstTs,
                $"/alarms?focus={g.Events[0].Id}", $"/api/alarms?from={from}&to={to}",
                new Dictionary<string, double>
                {
                    ["count"] = g.Events.Count, ["percent"] = Math.Round(pct, 2), ["annunciatedCount"] = g.Annunciated
                }, refs, trunc ? $"事件明细仅列前 {MaxEvidenceRecords} 条" : null);
        }

        var topGroup = groups[0];
        b.Finding("top_alarm", "warning", $"出现最多的故障/报警：{topGroup.Name}（{topGroup.Events.Count} 条）",
            $"窗口内非仿真报警共 {official.Count} 条；该报警 {topGroup.Events.Count} 条（占 {Pct(topGroup.Events.Count * 100.0 / official.Count)}，应报警 {topGroup.Annunciated} 条），涉及 {topGroup.DeviceIds.Count} 台设备；首次 {LocalTime(topGroup.FirstTs, zone)}，最近 {LocalTime(topGroup.LastTs, zone)}。",
            evTotal, groupEv[topGroup.Key]);

        if (groups.Count > 1)
        {
            var ranked = groups.Take(5).ToList();
            b.Finding("alarm_ranking", "info", "报警频次排名前 " + ranked.Count,
                string.Join("；", ranked.Select(g => $"「{g.Name}」{g.Events.Count} 条（{Pct(g.Events.Count * 100.0 / official.Count)}）")) + "。",
                ranked.Select(g => groupEv[g.Key]).Append(evTotal).ToArray());
        }

        if (nonAnnunciated > 0 || simulated.Count > 0)
            b.Finding("alarm_data_quality", "info", "报警数据口径提示",
                $"非仿真报警中 {nonAnnunciated} 条为抑制/暂挂/抖动（仍然记录但不发声）；仿真/演练报警 {simulated.Count} 条已从排名中排除。",
                evTotal);

        // 可能原因及排序：按出现次数排名，原因文本来自报警规则配置（标注未验证）。
        foreach (var g in groups.Take(Math.Clamp(req.Top ?? 5, 1, 20)))
        {
            var pct = g.Events.Count * 100.0 / official.Count;
            var hasCause = !string.IsNullOrWhiteSpace(g.Cause);
            var cause = hasCause
                ? $"「{g.Name}」规则配置的参考原因（未验证）：{g.Cause!.Trim()}"
                : $"报警「{g.Name}」频繁触发，需现场确认触发源";
            var causeBasis = $"窗口内出现 {g.Events.Count} 次（占非仿真报警 {Pct(pct)}，应报警 {g.Annunciated} 条，涉及 {g.DeviceIds.Count} 台设备）；" +
                        (string.IsNullOrWhiteSpace(g.Action) ? "规则未配置参考动作。" : $"规则配置参考动作：{g.Action!.Trim()}。") +
                        "排序依据：出现次数降序。";
            b.Cause(cause, causeBasis, "low", [groupEv[g.Key]],
                "未验证：原因文本与处置建议来自报警规则配置，不是经过现场验证的根本原因。", g.Rule?.Key);
        }

        if (nonAnnunciated > 0)
            b.Confirm("核实被抑制/暂挂/抖动报警", $"非仿真报警中有 {nonAnnunciated} 条非应报警状态；若其中包含真实的频繁故障，实际排名可能受影响。", [evTotal], "/alarms");
        if (simulated.Count > 0)
            b.Confirm("仿真报警未纳入统计", $"窗口内另有 {simulated.Count} 条仿真/演练报警已排除；如为真实故障演练请确认。", [evTotal], "/alarms");
        if (groups.Any(g => g.Rule is null && g.Rule?.Id is null && g.Events.All(e => e.RuleId is null)))
            b.Confirm("部分报警没有对应规则", "这些报警按事件消息归组，无法提供规则配置的参考原因/动作；请确认规则是否已删除或为手动/导入事件。", [evTotal], "/alarms");
        b.Confirm("核实首要报警的真实现场原因", $"「{topGroup.Name}」出现最多，需结合设备状态、工艺参数与维护记录确认是否由真实故障引起。", [groupEv[topGroup.Key]], "/alarms");

        var topDevNames = topGroup.DeviceIds.Select(id => devices.TryGetValue(id, out var d) ? d.Name : $"#{id}").ToList();
        b.Step($"查看「{topGroup.Name}」的报警原始记录与发生时间线", "确认报警频次、首次/最近发生时间及是否集中在某台设备或某个班次", [groupEv[topGroup.Key]], topGroup.Name);
        b.Step($"检查报警「{topGroup.Name}」对应的设备、测点与报警规则阈值",
            topGroup.Cause is { Length: > 0 } ? $"按规则参考原因（未验证：{topGroup.Cause.Trim()}）现场核查，并确认阈值/延时是否合理" : "确认触发源与规则阈值，排除误报与抖动",
            [groupEv[topGroup.Key]], topDevNames.Count > 0 ? string.Join("、", topDevNames) : topGroup.Name);
        b.Step("对比上一周期同类报警次数并查看报警趋势", "判断是持续上升的故障还是偶发/抖动报警", [evTotal, groupEv[topGroup.Key]], topGroup.Name);

        foreach (var g in groups.Take(3))
            foreach (var a in g.Events.Take(20))
                b.Event(new AiDiagnosisEvent(a.StartTs, "alarm", $"报警触发：{g.Name}",
                    $"事件 #{a.Id}，等级 {a.Level}，状态 {AlarmStates.Of(a)}，值 {Num(a.Value)}，设备 {(a.DeviceId is int d && devices.TryGetValue(d, out var dev) ? dev.Name : "未关联")}" +
                    (a.EndTs is long end ? $"，恢复 {LocalTime(end, zone)}" : "，未恢复") +
                    (AlarmStates.Annunciated(a) ? "" : "，非应报警（抑制/暂挂/抖动）"),
                    "AlarmEvent", a.Id.ToString(CultureInfo.InvariantCulture), $"/alarms?focus={a.Id}"));

        foreach (var id in groups.SelectMany(g => g.DeviceIds).Distinct().Take(20))
        {
            if (!devices.TryGetValue(id, out var d)) continue;
            b.Device(new AiDiagnosisDevice(d.Id, d.Name, d.AreaId, areaNames.GetValueOrDefault(d.AreaId), "alarm-source"));
        }

        b.Link("报警记录", $"/alarms?from={from}&to={to}", $"/api/alarms?from={from}&to={to}");
        var summary = $"窗口内非仿真报警共 {official.Count} 条，出现最多的是「{topGroup.Name}」{topGroup.Events.Count} 条（占 {Pct(topGroup.Events.Count * 100.0 / official.Count)}，应报警 {topGroup.Annunciated} 条）" +
                      (groups.Count > 1 ? $"；第二名「{groups[1].Name}」{groups[1].Events.Count} 条。" : "。") +
                      $"数字可在证据（{evTotal},{groupEv[topGroup.Key]}）与 AlarmEvents 原始记录中核对。";
        var verdict = nonAnnunciated > 0 || simulated.Count > 0 ? "partial" : "answered";
        return AiFaultDiagnosisResult.Ok(b.Build(verdict, true, summary, basis));
    }
}