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
    private static async Task<AiFaultDiagnosisResult> DailyReportAsync(
        AiFaultDiagnosisRequest req, AccessContext access, IServiceProvider services, CancellationToken ct)
    {
        if (req.AreaId is <= 0) return AiFaultDiagnosisResult.Fail(400, "areaId 必须大于 0");

        var oee = services.GetRequiredService<OeeService>();
        var zone = oee.Zone;
        var now = ScadaTime.NowMs();
        var today = LocalDate(now, zone);
        var todayStart = LocalDateStart(today, zone);
        var yesterdayStart = LocalDateStart(today.AddDays(-1), zone);
        var (from, to, timeErr) = ResolveRange(req.From, req.To, req.Date, yesterdayStart, todayStart, zone, null, MaxRangeDays);
        if (timeErr is not null) return AiFaultDiagnosisResult.Fail(400, timeErr);
        var basis = $"日报周期 {LocalTime(from, zone)} – {LocalTime(to, zone)}（按班次时区本地日界；默认昨天全天，未传 date 时取昨天）";

        var cfgFactory = services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
        var rtFactory = services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();
        await using var cfg = await cfgFactory.CreateDbContextAsync(ct);
        await using var rt = await rtFactory.CreateDbContextAsync(ct);

        var (lines, linesErr) = await ResolveLinesAsync(req, access, cfg, ct);
        if (linesErr is not null) return linesErr;
        var b = new ReportBuilder(AiFaultDiagnosisKinds.DailyReport, req.Question!, from, to, zone, now);
        var areaNames = await cfg.Areas.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        foreach (var line in lines)
            b.Device(new AiDiagnosisDevice(line.StateTagId, line.Name, line.AreaId, areaNames.GetValueOrDefault(line.AreaId), "production-line"));
        b.Source("产线配置", "config", lines.Count, "ProductionLines", "/api/oee/lines", "仅统计当前账号可见区域内的启用产线");
        if (lines.Count == 0)
            return Insufficient(b, "当前账号可见范围内没有启用的产线，数据不足，无法生成生产与异常日报。", "no_production_lines", "无可见产线", basis);

        var lineIds = lines.Select(x => x.Id).ToArray();
        var thresholds = (await oee.GetThresholdsAsync(ct)).Thresholds;
        var lineReports = new List<(ProductionLine Line, OeeReport Report)>();
        foreach (var line in lines)
            lineReports.Add((line, await oee.AnalyzeAsync(from, to, [line.Id], null, null, now, thresholds, ct)));
        var kpis = lineReports.Select(x => x.Report.Kpi).ToList();
        var hasProdData = kpis.Any(k => k.Total > 0 || k.PlannedMs > 0 || k.RunMs > 0 || k.DownMs > 0 || k.PlannedDownMs > 0);
        var good = kpis.Sum(k => k.Good); var reject = kpis.Sum(k => k.Reject); var scrap = kpis.Sum(k => k.Scrap); var totalOut = kpis.Sum(k => k.Total);
        var plannedMs = kpis.Sum(k => k.PlannedMs); var runMs = kpis.Sum(k => k.RunMs); var downMs = kpis.Sum(k => k.DownMs);
        var faultMs = kpis.Sum(k => k.FaultMs); var setupMs = kpis.Sum(k => k.SetupMs); var excludedMs = kpis.Sum(k => k.ExcludedMs);
        var faultCount = kpis.Sum(k => k.FaultCount);
        var apiOee = $"/api/oee/analytics?from={from}&to={to}" + (lines.Count == 1 ? $"&lineId={lines[0].Id}" : "");
        b.Source("OEE 生产分析", "computed", lines.Count, "OeeService.AnalyzeAsync", apiOee, $"区间 {LocalTime(from, zone)} – {LocalTime(to, zone)}", from, to);

        static List<AiFaultDiagnosisRecordRef> Cap(List<AiFaultDiagnosisRecordRef> refs, out bool truncated)
        {
            truncated = refs.Count > MaxEvidenceRecords;
            return truncated ? refs.Take(MaxEvidenceRecords).ToList() : refs;
        }
        int corrCount = 0, rollupCount = 0;
        var usedRollups = lineReports.Any(x => x.Report.UsedRollups);

        // ── 逐产线生产证据（含原始记录引用）──────────────────────────────────────────
        var lineEv = new Dictionary<int, string>();
        var allKpiRefs = new List<AiFaultDiagnosisRecordRef>();
        foreach (var (line, report) in lineReports)
        {
            var k = report.Kpi;
            var refs = new List<AiFaultDiagnosisRecordRef>();
            var corrections = await rt.ProductionCountCorrections.AsNoTracking()
                .Where(x => x.LineId == line.Id && x.PeriodFrom < to && x.PeriodTo > from
                    && (x.Status == CorrectionApprovalStatuses.Approved || x.Status == ""))
                .OrderBy(x => x.PeriodFrom).ThenBy(x => x.Id).Take(MaxEvidenceRecords + 1).ToListAsync(ct);
            corrCount += corrections.Count;
            foreach (var c in corrections.Take(MaxEvidenceRecords))
                refs.Add(new AiFaultDiagnosisRecordRef("ProductionCountCorrection", c.Id.ToString(CultureInfo.InvariantCulture), c.PeriodFrom,
                    $"产量修正 #{c.Id}（良品 {Signed(c.GoodDelta)}，不良 {Signed(c.RejectDelta)}，报废 {Signed(c.ScrapDelta)}）",
                    $"/oee?from={from}&to={to}&lineId={line.Id}", $"/api/oee/corrections?from={from}&to={to}&lineId={line.Id}"));
            var downs = await rt.DowntimeEvents.AsNoTracking()
                .Where(x => x.LineId == line.Id && x.Confirmed && x.StartTs < to && (x.EndTs == null || x.EndTs > from))
                .OrderBy(x => x.StartTs).ThenBy(x => x.Id).Take(MaxEvidenceRecords + 1).ToListAsync(ct);
            foreach (var d in downs.Take(MaxEvidenceRecords))
                refs.Add(new AiFaultDiagnosisRecordRef("DowntimeEvent", d.Id.ToString(CultureInfo.InvariantCulture), d.StartTs,
                    $"停机事件 #{d.Id}（{d.State}）", $"/oee?downtimeId={d.Id}", $"/api/oee/downtimes?from={from}&to={to}&lineId={line.Id}"));
            if (report.UsedRollups)
            {
                var rolls = await rt.OeeRollups.AsNoTracking().Where(x => x.LineId == line.Id && x.BucketTs >= from && x.BucketTs < to)
                    .OrderBy(x => x.BucketTs).Take(MaxEvidenceRecords + 1).ToListAsync(ct);
                rollupCount += rolls.Count;
                foreach (var r in rolls.Take(MaxEvidenceRecords))
                    refs.Add(new AiFaultDiagnosisRecordRef("OeeRollup", $"{r.LineId}:{r.Granularity}:{r.BucketTs}", r.BucketTs,
                        $"OEE 预聚合桶（良品 {Num(r.GoodCount)}）", $"/oee?from={from}&to={to}&lineId={line.Id}", apiOee));
            }
            var trunc = refs.Count > MaxEvidenceRecords || corrections.Count > MaxEvidenceRecords || downs.Count > MaxEvidenceRecords;
            if (refs.Count > MaxEvidenceRecords) refs = refs.Take(MaxEvidenceRecords).ToList();
            allKpiRefs.AddRange(refs);
            var lineApi = $"/api/oee/analytics?from={from}&to={to}&lineId={line.Id}";
            lineEv[line.Id] = b.Evidence(
                $"{line.Name}：良品 {Num(k.Good)} 件、不良 {Num(k.Reject)} 件、报废 {Num(k.Scrap)} 件、总产量 {Num(k.Total)} 件；计划 {Minutes(k.PlannedMs)} 分钟、运行 {Minutes(k.RunMs)} 分钟、停机 {Minutes(k.DownMs)} 分钟（故障 {Minutes(k.FaultMs)}、换型 {Minutes(k.SetupMs)}）；OEE {PctOf(k.Oee)}、可用率 {PctOf(k.Availability)}、性能 {PctOf(k.Performance)}、质量 {PctOf(k.Quality)}。",
                "line_daily_kpi", k.Good, "件", "OeeKpi", $"D:{line.Id}:{from}-{to}", from,
                $"/oee?from={from}&to={to}&lineId={line.Id}", lineApi,
                new Dictionary<string, double>
                {
                    ["good"] = k.Good, ["reject"] = k.Reject, ["scrap"] = k.Scrap, ["total"] = k.Total,
                    ["plannedMinutes"] = Math.Round(k.PlannedMs / 60000.0, 3), ["runMinutes"] = Math.Round(k.RunMs / 60000.0, 3),
                    ["downMinutes"] = Math.Round(k.DownMs / 60000.0, 3), ["faultMinutes"] = Math.Round(k.FaultMs / 60000.0, 3),
                    ["setupMinutes"] = Math.Round(k.SetupMs / 60000.0, 3), ["excludedMinutes"] = Math.Round(k.ExcludedMs / 60000.0, 3),
                    ["faultCount"] = k.FaultCount, ["oee"] = k.Oee ?? -1
                }, refs, trunc ? $"原始记录明细仅列前 {MaxEvidenceRecords} 条" : null);
        }
        var refsAllKpi = Cap(allKpiRefs.GroupBy(r => r.RecordType + ":" + r.RecordId).Select(g => g.First()).ToList(), out var kpiTrunc);
        var evProd = b.Evidence(
            hasProdData
                ? $"窗口内 {lines.Count} 条可见产线合计：良品 {Num(good)} 件、不良 {Num(reject)} 件、报废 {Num(scrap)} 件、总产量 {Num(totalOut)} 件；计划 {Minutes(plannedMs)} 分钟、运行 {Minutes(runMs)} 分钟、停机 {Minutes(downMs)} 分钟（故障 {Minutes(faultMs)}、换型 {Minutes(setupMs)}）、排除 {Minutes(excludedMs)} 分钟；故障停机 {faultCount} 次。"
                : $"窗口内 {lines.Count} 条可见产线没有产量或运行记录（总产量 0 件，计划/运行/停机时长均为 0）。",
            "good_count", good, "件", "OeeKpi", $"D:{from}-{to}", from,
            $"/oee?from={from}&to={to}", apiOee,
            new Dictionary<string, double>
            {
                ["good"] = good, ["reject"] = reject, ["scrap"] = scrap, ["total"] = totalOut,
                ["plannedMinutes"] = Math.Round(plannedMs / 60000.0, 3), ["runMinutes"] = Math.Round(runMs / 60000.0, 3),
                ["downMinutes"] = Math.Round(downMs / 60000.0, 3), ["faultMinutes"] = Math.Round(faultMs / 60000.0, 3),
                ["setupMinutes"] = Math.Round(setupMs / 60000.0, 3), ["excludedMinutes"] = Math.Round(excludedMs / 60000.0, 3),
                ["faultCount"] = faultCount
            }, refsAllKpi, kpiTrunc ? "原始记录明细仅列前 200 条" : null);

        // ── 停机（确认/未确认/原因）──────────────────────────────────────────────
        var rawStops = await rt.DowntimeEvents.AsNoTracking()
            .Where(x => lineIds.Contains(x.LineId) && x.StartTs < to && (x.EndTs == null || x.EndTs > from))
            .OrderBy(x => x.StartTs).ThenBy(x => x.Id).ToListAsync(ct);
        var clips = new List<(DowntimeEvent Row, long Cs, long Ce, long Ms)>();
        foreach (var e in rawStops)
        {
            var cs = Math.Max(e.StartTs, from);
            var ce = Math.Min(e.EndTs ?? Math.Min(to, now), to);
            if (ce > cs) clips.Add((e, cs, ce, ce - cs));
        }
        var confirmedStops = clips.Where(x => x.Row.Confirmed).ToList();
        var unconfirmedStops = clips.Where(x => !x.Row.Confirmed).ToList();
        var stopReasonIds = confirmedStops.Where(x => x.Row.ReasonId is not null).Select(x => x.Row.ReasonId!.Value).Distinct().ToList();
        var stopReasons = stopReasonIds.Count > 0
            ? await cfg.DowntimeReasons.AsNoTracking().Where(x => stopReasonIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x, ct)
            : new Dictionary<int, DowntimeReason>();
        string StopReasonName(DowntimeEvent e) => e.ReasonId is int rid && stopReasons.TryGetValue(rid, out var r)
            ? (string.IsNullOrWhiteSpace(r.Name) ? r.Code : r.Name) : "未填写原因";
        var lineNameById = lines.ToDictionary(x => x.Id, x => x.Name);
        AiFaultDiagnosisRecordRef StopRef(DowntimeEvent e)
        {
            var ln = lineNameById.GetValueOrDefault(e.LineId) ?? $"#{e.LineId}";
            return new AiFaultDiagnosisRecordRef("DowntimeEvent", e.Id.ToString(CultureInfo.InvariantCulture), e.StartTs,
                $"{ln} 停机 #{e.Id}（{e.State}，{StopReasonName(e)}）", $"/oee?downtimeId={e.Id}", $"/api/oee/downtimes?from={from}&to={to}&lineId={e.LineId}");
        }
        var confirmedStopRefs = Cap(confirmedStops.Select(x => StopRef(x.Row)).ToList(), out var stopTrunc);
        var confirmedStopMs = confirmedStops.Sum(x => x.Ms);
        var evDowntime = b.Evidence(
            $"已确认停机 {confirmedStops.Count} 次，累计 {Minutes(confirmedStopMs)} 分钟；未确认停机候选 {unconfirmedStops.Count} 条（不计入统计）。",
            "downtime_count", confirmedStops.Count, "次", "DowntimeEvent", null, from, "/oee",
            $"/api/oee/downtimes?from={from}&to={to}",
            new Dictionary<string, double>
            {
                ["eventCount"] = confirmedStops.Count, ["durationMinutes"] = Math.Round(confirmedStopMs / 60000.0, 3),
                ["unconfirmedCount"] = unconfirmedStops.Count, ["faultStops"] = confirmedStops.Count(x => x.Row.State == LineState.Fault)
            }, confirmedStopRefs, stopTrunc ? $"明细仅列前 {MaxEvidenceRecords} 条" : null);
        b.Source("停机事件", "runtime", rawStops.Count, "DowntimeEvents", $"/api/oee/downtimes?from={from}&to={to}",
            $"窗口内重叠 {rawStops.Count} 条：已确认 {confirmedStops.Count}、未确认 {unconfirmedStops.Count}", from, to);

        var stopGroups = confirmedStops.Where(x => x.Row.ReasonId is not null)
            .GroupBy(x => x.Row.ReasonId!.Value)
            .Select(g => new
            {
                ReasonId = g.Key, Name = StopReasonName(g.First().Row), Events = g.OrderBy(x => x.Cs).ToList(),
                Count = g.Count(), Ms = g.Sum(x => x.Ms)
            })
            .OrderByDescending(x => x.Ms).ThenByDescending(x => x.Count).ThenBy(x => x.ReasonId).ToList();
        var stopGroupEv = new Dictionary<int, string>();
        foreach (var g in stopGroups.Take(5))
        {
            var refs = Cap(g.Events.Select(x => StopRef(x.Row)).ToList(), out var trunc);
            stopGroupEv[g.ReasonId] = b.Evidence(
                $"已确认停机原因「{g.Name}」：{g.Count} 次，累计 {Minutes(g.Ms)} 分钟，按时长占已确认停机的 {(confirmedStopMs > 0 ? Pct(g.Ms * 100.0 / confirmedStopMs) : "0%")}。",
                "downtime_reason_count", g.Count, "次", "DowntimeEvent", null, g.Events.Min(x => x.Row.StartTs),
                "/oee", $"/api/oee/downtimes?from={from}&to={to}",
                new Dictionary<string, double> { ["count"] = g.Count, ["durationMinutes"] = Math.Round(g.Ms / 60000.0, 3) },
                refs, trunc ? $"明细仅列前 {MaxEvidenceRecords} 条" : null);
        }

        // ── 报警 ──────────────────────────────────────────────────────────────────
        var alarmsRaw = await rt.AlarmEvents.AsNoTracking().Where(x => x.StartTs >= from && x.StartTs < to)
            .OrderBy(x => x.StartTs).ThenBy(x => x.Id).Take(200_000).ToListAsync(ct);
        var alarmsVisible = alarmsRaw.Where(a => EndpointHelpers.CanAlarm(access, Permission.View, a)).ToList();
        if (req.AreaId is int alarmArea)
        {
            var alarmDeviceIds = await cfg.Devices.AsNoTracking().Where(x => x.AreaId == alarmArea).Select(x => x.Id).ToListAsync(ct);
            var alarmTagIds = await cfg.Tags.AsNoTracking().Where(x => x.DeviceId != null && alarmDeviceIds.Contains(x.DeviceId.Value)).Select(x => x.Id).ToListAsync(ct);
            alarmsVisible = alarmsVisible.Where(a => (a.DeviceId is int dd && alarmDeviceIds.Contains(dd)) || (a.TagId is int tt && alarmTagIds.Contains(tt))).ToList();
        }
        var officialAlarms = alarmsVisible.Where(x => !x.Simulated).ToList();
        var simulatedAlarms = alarmsVisible.Count(x => x.Simulated);
        var annunciatedAlarms = officialAlarms.Count(x => AlarmStates.Annunciated(x));
        var alarmRuleIds = officialAlarms.Where(x => x.RuleId is not null).Select(x => x.RuleId!.Value).Distinct().ToList();
        var alarmRules = alarmRuleIds.Count > 0
            ? await cfg.AlarmRules.AsNoTracking().Where(x => alarmRuleIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x, ct)
            : new Dictionary<int, AlarmRule>();
        static string Nrm(string? m) => Regex.Replace((m ?? "").Trim(), @"\s+", " ");
        var alarmGroups = officialAlarms.GroupBy(a => a.RuleId is int rid ? "R:" + rid.ToString(CultureInfo.InvariantCulture) : "M:" + Nrm(a.Message))
            .Select(g =>
            {
                var evs = g.OrderBy(x => x.StartTs).ThenBy(x => x.Id).ToList();
                var first = evs[0];
                AlarmRule? rule = first.RuleId is int rid2 && alarmRules.TryGetValue(rid2, out var r) ? r : null;
                var name = rule?.Message is { Length: > 0 } rm ? rm.Trim() : !string.IsNullOrWhiteSpace(first.Message) ? Nrm(first.Message) : "未命名报警";
                return new { Key = g.Key, Name = name, Events = evs, Rule = rule };
            })
            .OrderByDescending(g => g.Events.Count).ThenBy(g => g.Events[0].StartTs).ThenBy(g => g.Key, StringComparer.Ordinal).ToList();

        AiFaultDiagnosisRecordRef AlarmRef(AlarmEvent a) => new("AlarmEvent", a.Id.ToString(CultureInfo.InvariantCulture), a.StartTs,
            $"{Nrm(a.Message)}（{a.Level}，{AlarmStates.Of(a)}）", $"/alarms?focus={a.Id}", $"/api/alarms?from={from}&to={to}");
        var alarmRefs = Cap(officialAlarms.Select(AlarmRef).ToList(), out var alarmTrunc);
        var evAlarms = b.Evidence(
            $"非仿真报警 {officialAlarms.Count} 条（其中应报警 {annunciatedAlarms} 条），仿真/演练报警 {simulatedAlarms} 条（不计入）。",
            "alarm_count", officialAlarms.Count, "条", "AlarmEvent", null, from, "/alarms", $"/api/alarms?from={from}&to={to}",
            new Dictionary<string, double>
            {
                ["alarmCount"] = officialAlarms.Count, ["annunciatedCount"] = annunciatedAlarms, ["simulatedCount"] = simulatedAlarms
            }, alarmRefs, alarmTrunc ? $"明细仅列前 {MaxEvidenceRecords} 条" : null);
        b.Source("报警事件", "runtime", alarmsVisible.Count, "AlarmEvents", $"/api/alarms?from={from}&to={to}",
            $"窗口内可见 {alarmsVisible.Count} 条：非仿真 {officialAlarms.Count}、仿真 {simulatedAlarms}", from, to);

        var alarmGroupEv = new Dictionary<string, string>();
        foreach (var g in alarmGroups.Take(5))
        {
            var refs = Cap(g.Events.Select(AlarmRef).ToList(), out var trunc);
            alarmGroupEv[g.Key] = b.Evidence(
                $"报警「{g.Name}」：{g.Events.Count} 条，占非仿真报警 {(officialAlarms.Count > 0 ? Pct(g.Events.Count * 100.0 / officialAlarms.Count) : "0%")}；应报警 {g.Events.Count(x => AlarmStates.Annunciated(x))} 条。",
                "alarm_group_count", g.Events.Count, "条", "AlarmEvent", null, g.Events[0].StartTs, $"/alarms?focus={g.Events[0].Id}",
                $"/api/alarms?from={from}&to={to}",
                new Dictionary<string, double> { ["count"] = g.Events.Count }, refs, trunc ? $"明细仅列前 {MaxEvidenceRecords} 条" : null);
        }

        // ── 质量 ──────────────────────────────────────────────────────────────────
        var qQuery = rt.QualityInspections.AsNoTracking().Where(x => x.DeletedTs == null && x.Ts >= from && x.Ts < to);
        if (req.AreaId is int qa) qQuery = qQuery.Where(x => x.AreaId == qa);
        var inspections = (await qQuery.OrderBy(x => x.Ts).ThenBy(x => x.Id).Take(200_000).ToListAsync(ct))
            .Where(x => access.Has(Permission.View, x.AreaId)).ToList();
        var ngCount = inspections.Count(x => x.Result != QualityResult.Passed);
        var ngRate = inspections.Count > 0 ? ngCount * 100.0 / inspections.Count : 0;
        var qRefs = Cap(inspections.Select(i => new AiFaultDiagnosisRecordRef("QualityInspection", i.Id.ToString(CultureInfo.InvariantCulture), i.Ts,
            $"质检 #{i.Id}（SN {i.Sn}，{i.Result}）", $"/quality?focus={i.Id}", $"/api/quality/inspections?from={from}&to={to}")).ToList(), out var qTrunc);
        var evQuality = b.Evidence(
            inspections.Count > 0
                ? $"质检记录 {inspections.Count} 条，其中不良（非 Passed）{ngCount} 条，不良率 {Pct(ngRate)}。"
                : "窗口内没有可见的质检记录（0 条），无法评估质量异常。",
            "ng_rate", Math.Round(ngRate, 4), "%", "QualityInspection", null, from, $"/quality?from={from}&to={to}",
            $"/api/quality/inspections?from={from}&to={to}",
            new Dictionary<string, double> { ["total"] = inspections.Count, ["ng"] = ngCount, ["ngRate"] = Math.Round(ngRate, 4) },
            qRefs, qTrunc ? $"明细仅列前 {MaxEvidenceRecords} 条" : null);
        b.Source("质检记录", "runtime", inspections.Count, "QualityInspections", $"/api/quality/inspections?from={from}&to={to}",
            "未删除且当前账号可见；不良=非 Passed（Failed/Rework/Scrap）", from, to);
        if (corrCount > 0 || rollupCount > 0)
            b.Source("产量修正/预聚合", "runtime", corrCount + rollupCount, "ProductionCountCorrections/OeeRollups", apiOee,
                $"产量修正 {corrCount} 条，预聚合桶 {rollupCount} 条", from, to);

        // ── 数据是否足够 ──────────────────────────────────────────────────────────
        var hasExceptions = confirmedStops.Count > 0 || unconfirmedStops.Count > 0 || officialAlarms.Count > 0 || simulatedAlarms > 0 || inspections.Count > 0;
        if (!hasProdData && !hasExceptions)
        {
            return Insufficient(b, "窗口内没有可见的生产、停机、报警或质检记录，数据不足，无法生成生产与异常日报。",
                "no_daily_data", "窗口内生产/停机/报警/质检记录均为 0", basis);
        }

        // ── 发现的问题 ────────────────────────────────────────────────────────────
        if (hasProdData)
        {
            b.Finding("production_overview", "info", $"生产概况：良品 {Num(good)} 件，总产量 {Num(totalOut)} 件，停机 {Minutes(downMs)} 分钟",
                $"良品 {Num(good)} 件、不良 {Num(reject)} 件、报废 {Num(scrap)} 件、总产量 {Num(totalOut)} 件；计划 {Minutes(plannedMs)} 分钟、运行 {Minutes(runMs)} 分钟、停机 {Minutes(downMs)} 分钟（故障 {Minutes(faultMs)}、换型 {Minutes(setupMs)}）、排除 {Minutes(excludedMs)} 分钟；故障停机 {faultCount} 次。",
                evProd, evDowntime);
        }
        else
        {
            b.Finding("production_data_missing", "insufficient", "生产数据不足，无法判断生产概况",
                $"窗口内 {lines.Count} 条可见产线没有 OEE 产量或运行记录（总产量 0 件，计划/运行/停机时长均为 0）；如现场实际生产，请检查产量修正、计数采集与班次配置。",
                evProd);
            b.Gap("no_production_data", "窗口内没有可见的 OEE 产量或运行记录，无法判断生产概况");
            b.Confirm("核对生产数据采集", "窗口内没有产量/运行记录，生产概况与 OEE 无法评估；请确认设备是否采集、产量修正是否录入。", [evProd], "/oee");
        }

        if (hasExceptions || hasProdData)
        {
            var excTitle = $"异常概况：报警 {officialAlarms.Count} 条、已确认停机 {confirmedStops.Count} 次、质检不良 {ngCount} 条";
            var excDetail = $"报警：非仿真 {officialAlarms.Count} 条（应报警 {annunciatedAlarms} 条，仿真 {simulatedAlarms} 条）" +
                            (alarmGroups.Count > 0 ? $"，最多为「{alarmGroups[0].Name}」{alarmGroups[0].Events.Count} 条" : "") +
                            $"；停机：已确认 {confirmedStops.Count} 次 / {Minutes(confirmedStopMs)} 分钟（未确认 {unconfirmedStops.Count} 条）" +
                            (stopGroups.Count > 0 ? $"，首要原因「{stopGroups[0].Name}」{Minutes(stopGroups[0].Ms)} 分钟" : "") +
                            $"；质检：{inspections.Count} 条，不良 {ngCount} 条（{Pct(ngRate)}）" +
                            (inspections.Count == 0 ? "，无质检记录无法评估质量异常" : "") + "。";
            b.Finding("exception_overview", (officialAlarms.Count > 0 || confirmedStops.Count > 0) ? "warning" : "info", excTitle, excDetail,
                evAlarms, evDowntime, evQuality);
        }

        if (lines.Count > 1)
        {
            var detail = string.Join("；", lineReports.Select(x =>
                $"{x.Line.Name}：良品 {Num(x.Report.Kpi.Good)} 件、总产量 {Num(x.Report.Kpi.Total)} 件、停机 {Minutes(x.Report.Kpi.DownMs)} 分钟" +
                (x.Report.Kpi.Oee is double oeeV ? $"，OEE {Pct(oeeV * 100)}" : "")));
            b.Finding("line_breakdown", "info", "分产线概况",
                detail, lineReports.Select(x => lineEv[x.Line.Id]).ToArray());
        }

        var oeeGaps = lineReports.SelectMany(x => (x.Report.Kpi.DataGaps ?? []).Select(g => (x.Line, Gap: g))).ToList();
        if (oeeGaps.Count > 0)
        {
            foreach (var (line, g) in oeeGaps)
                b.Gap("oee_data_gap", $"{line.Name}：{g.Metric}（{g.Reason}）", g.From, g.To, lineId: g.LineId ?? line.Id);
            b.Finding("oee_data_gaps", "info", "OEE 数据缺口",
                $"共 {oeeGaps.Count} 处 OEE 数据缺口（涉及 {oeeGaps.Select(x => x.Line.Name).Distinct().Count()} 条产线），相关指标可能不完整。",
                lineReports.Select(x => lineEv[x.Line.Id]).ToArray());
        }

        // ── 可能原因及排序 ────────────────────────────────────────────────────────
        foreach (var g in stopGroups.Take(3))
        {
            var share = confirmedStopMs > 0 ? g.Ms * 100.0 / confirmedStopMs : 0;
            b.Cause($"停机原因「{g.Name}」", $"日报周期内已确认停机中记录该原因 {g.Count} 次、累计 {Minutes(g.Ms)} 分钟，按时长占 {Pct(share)}；" +
                                           "排序依据：先按停机时长降序列停机原因，再按报警出现次数降序列报警组。",
                g.Count >= 2 ? "medium" : "low", [stopGroupEv[g.ReasonId]],
                "原因来自现场停机事件记录，不是已验证根因。");
        }
        foreach (var g in alarmGroups.Take(2))
        {
            var hasCause = !string.IsNullOrWhiteSpace(g.Rule?.Cause);
            b.Cause(hasCause ? $"报警「{g.Name}」规则配置的参考原因（未验证）：{g.Rule!.Cause!.Trim()}" : $"报警「{g.Name}」频繁触发",
                $"日报周期内非仿真报警 {g.Events.Count} 条（占 {(officialAlarms.Count > 0 ? Pct(g.Events.Count * 100.0 / officialAlarms.Count) : "0%")}）；" +
                (string.IsNullOrWhiteSpace(g.Rule?.Action) ? "规则未配置参考动作。" : $"规则参考动作：{g.Rule!.Action!.Trim()}。") +
                "排序依据：停机原因按时长、报警组按次数。",
                "low", [alarmGroupEv[g.Key]], "来自报警规则配置文本，不是已验证根因。");
        }

        // ── 确认事项 ──────────────────────────────────────────────────────────────
        if (unconfirmedStops.Count > 0)
        {
            b.Gap("unconfirmed_downtime", $"日报周期内有 {unconfirmedStops.Count} 条未确认停机候选未计入");
            b.Confirm("确认未确认停机", $"日报周期内有 {unconfirmedStops.Count} 条未确认停机候选，确认后才计入停机统计。", [evDowntime], "/oee");
        }
        var missingReasonCount = confirmedStops.Count(x => x.Row.ReasonId is null);
        if (missingReasonCount > 0)
        {
            b.Gap("missing_downtime_reason", $"有 {missingReasonCount} 条已确认停机事件未填写原因，未参与原因排序");
            b.Confirm("补全停机原因", $"{missingReasonCount} 条已确认停机事件未填写原因，未参与原因排序。", [evDowntime], "/oee");
        }
        if (officialAlarms.Count - annunciatedAlarms > 0)
            b.Confirm("核实非应报警状态报警", $"非仿真报警中有 {officialAlarms.Count - annunciatedAlarms} 条为抑制/暂挂/抖动状态，请确认是否合理。", [evAlarms], "/alarms");
        if (simulatedAlarms > 0)
            b.Confirm("仿真报警已排除", $"窗口内 {simulatedAlarms} 条仿真/演练报警已从统计中排除。", [evAlarms], "/alarms");
        if (inspections.Count == 0)
            b.Confirm("质量数据缺失", "窗口内没有质检记录，无法评估质量异常；请确认是否未检验或记录未录入。", [evQuality], "/quality");
        b.Confirm("核对 OEE 产量与班次口径", "产量按班次窗口切片，停机只计已确认事件；请以证据中的原始记录与 OEE 接口复核。", [evProd], "/oee");
        if (usedRollups)
            b.Confirm("部分 OEE 数据来自预聚合桶", "日报周期超出逐条现算范围，部分数据使用 OeeRollups 预聚合桶。", lineReports.Select(x => lineEv[x.Line.Id]).ToArray(), "/oee");

        // ── 建议检查步骤 ──────────────────────────────────────────────────────────
        b.Step("核对日报中的产量、停机、报警与质检原始记录", "确认日报数字可追溯到原始记录且口径一致", lineReports.Select(x => lineEv[x.Line.Id]).Append(evProd).ToArray());
        if (stopGroups.Count > 0)
            b.Step($"复盘首要停机原因「{stopGroups[0].Name}」对应的停机事件", "确认停机原因与现场记录一致，排查重复发生的设备/工艺问题", [stopGroupEv[stopGroups[0].ReasonId], evDowntime], lines[0].Name);
        if (alarmGroups.Count > 0)
            b.Step($"复盘出现最多的报警「{alarmGroups[0].Name}」", "确认报警是否对应真实异常，检查规则阈值及关联设备", [alarmGroupEv[alarmGroups[0].Key], evAlarms], alarmGroups[0].Name);
        if (ngCount > 0)
            b.Step("抽检不良记录并追溯对应批次与过程参数", "确认质量异常原因，评估对产量与交付的影响", [evQuality], "QualityInspection");
        if (unconfirmedStops.Count > 0 || missingReasonCount > 0)
            b.Step("补录/确认未确认或未填写原因的停机事件", "完善异常记录以便后续分析", [evDowntime], lines[0].Name);

        foreach (var c in confirmedStops.OrderBy(x => x.Cs).Take(20))
            b.Event(new AiDiagnosisEvent(c.Cs, "downtime", $"停机：{lineNameById.GetValueOrDefault(c.Row.LineId)}（{StopReasonName(c.Row)}）",
                $"事件 #{c.Row.Id}，{LocalTime(c.Cs, zone)}–{LocalTime(c.Ce, zone)}，{Minutes(c.Ms)} 分钟，状态 {c.Row.State}",
                "DowntimeEvent", c.Row.Id.ToString(CultureInfo.InvariantCulture), $"/oee?downtimeId={c.Row.Id}"));

        b.Link("OEE 日报数据", $"/oee?from={from}&to={to}", apiOee);
        b.Link("报警记录", $"/alarms?from={from}&to={to}", $"/api/alarms?from={from}&to={to}");
        b.Link("质检记录", $"/quality?from={from}&to={to}", $"/api/quality/inspections?from={from}&to={to}");

        if (!hasProdData)
        {
            // 有异常记录但无生产数据：明确说明生产概况无法判断，同时保留异常信息。
            var partialSummary = $"数据不足，无法判断生产概况：窗口内没有可见的 OEE 产量/运行记录；异常方面：非仿真报警 {officialAlarms.Count} 条、已确认停机 {confirmedStops.Count} 次、质检 {inspections.Count} 条（不良 {ngCount} 条）。数字可在证据（{evProd},{evDowntime},{evAlarms},{evQuality}）中核对。";
            return AiFaultDiagnosisResult.Ok(b.Build("insufficient_data", false, partialSummary, basis));
        }

        var shortSummary = $"日报（{LocalTime(from, zone)}–{LocalTime(to, zone)}）：良品 {Num(good)} 件、总产量 {Num(totalOut)} 件、不良 {Num(reject)} 件、报废 {Num(scrap)} 件、停机 {Minutes(downMs)} 分钟；非仿真报警 {officialAlarms.Count} 条、已确认停机 {confirmedStops.Count} 次、质检 {inspections.Count} 条（不良 {ngCount} 条，{Pct(ngRate)}）。" +
                           (stopGroups.Count > 0 ? $"停机首要原因「{stopGroups[0].Name}」（{Minutes(stopGroups[0].Ms)} 分钟）。" : "") +
                           (alarmGroups.Count > 0 ? $"最多报警「{alarmGroups[0].Name}」{alarmGroups[0].Events.Count} 条。" : "") +
                           $"数字均可在证据（{evProd},{evDowntime},{evAlarms},{evQuality}）与原始记录中核对。";
        var verdict = b.Gaps.Count > 0 ? "partial" : "answered";
        return AiFaultDiagnosisResult.Ok(b.Build(verdict, true, shortSummary, basis));
    }

    private static string PctOf(double? ratio) => ratio is double v ? Pct(v * 100) : "—";
}
