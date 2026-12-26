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
    private static string Signed(double value, string format = "0.###") =>
        (value >= 0 ? "+" : "") + value.ToString(format, CultureInfo.InvariantCulture);

    private static string Minutes(long ms) => Num(Math.Round(ms / 60000.0, 3));

    private sealed record OutputAgg(
        double Good, double Reject, double Scrap, double Total,
        long PlannedMs, long RunMs, long DownMs, long FaultMs, long SetupMs, long PlannedDownMs, long ExcludedMs, int FaultCount)
    {
        public bool HasData => Total > 0 || PlannedMs > 0 || RunMs > 0 || DownMs > 0 || PlannedDownMs > 0;
        public static OutputAgg From(OeeKpiResult k) => new(k.Good, k.Reject, k.Scrap, k.Total, k.PlannedMs, k.RunMs, k.DownMs,
            k.FaultMs, k.SetupMs, k.PlannedDownMs, k.ExcludedMs, k.FaultCount);
    }

    private sealed record OutputPeriodLine(ProductionLine Line, string ShiftName, int? ShiftId, long From, long To, OeeReport Report);

    private static async Task<AiFaultDiagnosisResult> OutputAsync(
        AiFaultDiagnosisRequest req, AccessContext access, IServiceProvider services, CancellationToken ct)
    {
        if (req.LineId is <= 0) return AiFaultDiagnosisResult.Fail(400, "lineId 必须大于 0");
        if (req.AreaId is <= 0) return AiFaultDiagnosisResult.Fail(400, "areaId 必须大于 0");
        if (req.ShiftId is <= 0 || req.CompareShiftId is <= 0) return AiFaultDiagnosisResult.Fail(400, "shiftId 必须大于 0");

        var oee = services.GetRequiredService<OeeService>();
        var zone = oee.Zone;
        var now = ScadaTime.NowMs();
        var todayStart = oee.DayStart(now);

        var cfgFactory = services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
        var rtFactory = services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();
        await using var cfg = await cfgFactory.CreateDbContextAsync(ct);
        await using var rt = await rtFactory.CreateDbContextAsync(ct);

        var (lines, linesErr) = await ResolveLinesAsync(req, access, cfg, ct);
        if (linesErr is not null) return linesErr;
        var areaNames = await cfg.Areas.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Name, ct);

        var hasWindowParams = !string.IsNullOrWhiteSpace(req.From) || !string.IsNullOrWhiteSpace(req.To)
            || !string.IsNullOrWhiteSpace(req.CompareFrom) || !string.IsNullOrWhiteSpace(req.CompareTo);
        var hasShiftParams = !string.IsNullOrWhiteSpace(req.Date) || !string.IsNullOrWhiteSpace(req.Shift)
            || req.ShiftId is int || !string.IsNullOrWhiteSpace(req.CompareShift) || req.CompareShiftId is int;
        if (hasWindowParams && hasShiftParams)
            return AiFaultDiagnosisResult.Fail(400, "请使用 date+shift/compareShift 或 from/to+compareFrom/compareTo 其中一种参数组合");
        var shiftMode = !hasWindowParams;

        ReportBuilder MakeBuilder(long from, long to) =>
            new(AiFaultDiagnosisKinds.Output, req.Question!, from, to, zone, now);
        void AddLines(ReportBuilder b)
        {
            foreach (var line in lines)
                b.Device(new AiDiagnosisDevice(line.StateTagId, line.Name, line.AreaId, areaNames.GetValueOrDefault(line.AreaId), "production-line"));
            b.Source("产线配置", "config", lines.Count, "ProductionLines", "/api/oee/lines", "仅统计当前账号可见区域内的启用产线");
        }

        if (lines.Count == 0)
        {
            var b0 = MakeBuilder(todayStart, now);
            AddLines(b0);
            return Insufficient(b0, "当前账号可见范围内没有启用的产线配置，无法分析产量差异。", "no_production_lines", "无可见产线",
                "产量分析按班次/时段对比 OEE 良品产量");
        }

        var lineIds = lines.Select(x => x.Id).ToArray();
        var thresholds = (await oee.GetThresholdsAsync(ct)).Thresholds;
        List<OutputPeriodLine> periodB = [];
        List<OutputPeriodLine> periodA = [];
        string? shiftNameB = null, shiftNameA = null;
        long fromA, toA, fromB, toB;
        string timeBasis;

        if (shiftMode)
        {
            var dateText = string.IsNullOrWhiteSpace(req.Date)
                ? LocalDate(now, zone).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : req.Date.Trim();
            if (!DateOnly.TryParseExact(dateText, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                return AiFaultDiagnosisResult.Fail(400, $"date 须为 yyyy-MM-dd 格式：{req.Date}");
            var dayStart = LocalDateStart(date, zone);
            var dayEnd = LocalDateStart(date.AddDays(1), zone);
            var b0 = MakeBuilder(dayStart, dayEnd);
            AddLines(b0);

            var allShifts = await cfg.ProductionShifts.AsNoTracking().Where(x => x.Enabled).OrderBy(x => x.StartMinute).ThenBy(x => x.Id).ToListAsync(ct);
            // 显式指定的班次必须存在且可见。
            if (req.ShiftId is int sid)
            {
                var s = await cfg.ProductionShifts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == sid, ct);
                if (s is null) return AiFaultDiagnosisResult.Fail(404, $"班次不存在：{sid}");
                if (!access.Has(Permission.View, s.AreaId)) return AiFaultDiagnosisResult.Fail(403, $"无权访问班次：{sid}");
            }
            if (req.CompareShiftId is int csid)
            {
                var s = await cfg.ProductionShifts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == csid, ct);
                if (s is null) return AiFaultDiagnosisResult.Fail(404, $"班次不存在：{csid}");
                if (!access.Has(Permission.View, s.AreaId)) return AiFaultDiagnosisResult.Fail(403, $"无权访问班次：{csid}");
            }

            foreach (var line in lines)
            {
                var candidates = allShifts.Where(x => x.AreaId == line.AreaId).ToList();
                if (candidates.Count == 0)
                {
                    // 多产线汇总时跳过未配置班次的产线并显式记录缺口；若所选产线全部无班次，下面统一返回数据不足。
                    b0.Gap("shift_not_configured", $"{line.Name} 所在区域未配置启用的班次，未纳入本次班次对比", lineId: line.Id);
                    continue;
                }
                var (shiftB, shiftA, pairErr, pairStatus) = ResolveShiftPair(req, candidates, line, date);
                if (pairErr is not null)
                {
                    if (pairStatus == 200)
                        return Insufficient(b0, pairErr, "shift_not_available", pairErr, $"日期 {dateText} 班次对比");
                    return AiFaultDiagnosisResult.Fail(pairStatus, pairErr);
                }
                var winsB = ShiftWindowsOn(oee, shiftB!, date, zone);
                var winsA = ShiftWindowsOn(oee, shiftA!, date, zone);
                if (winsB.Count == 0 || winsA.Count == 0)
                {
                    var missing = winsB.Count == 0 ? shiftB!.Name : shiftA!.Name;
                    return Insufficient(b0, $"班次「{missing}」在 {dateText} 未排班（Days 掩码不含当日），无法比较产量。",
                        "shift_not_scheduled", $"班次「{missing}」在 {dateText} 没有生效窗口", $"日期 {dateText} 班次对比");
                }
                var wb = winsB[0];
                var wa = winsA[0];
                var rb = await oee.AnalyzeAsync(wb.StartTs, wb.EndTs, [line.Id], null, shiftB!.Id, now, thresholds, ct);
                var ra = await oee.AnalyzeAsync(wa.StartTs, wa.EndTs, [line.Id], null, shiftA!.Id, now, thresholds, ct);
                periodB.Add(new OutputPeriodLine(line, shiftB.Name, shiftB.Id, wb.StartTs, wb.EndTs, rb));
                periodA.Add(new OutputPeriodLine(line, shiftA.Name, shiftA.Id, wa.StartTs, wa.EndTs, ra));
            }
            if (periodB.Count == 0 || periodA.Count == 0)
                return Insufficient(b0, $"所选产线所在区域未配置启用的班次，无法判断 {dateText} 的班次产量差异。",
                    "shift_not_configured", "班次配置缺失", $"日期 {dateText} 班次对比");
            fromB = periodB.Min(x => x.From); toB = periodB.Max(x => x.To);
            fromA = periodA.Min(x => x.From); toA = periodA.Max(x => x.To);
            shiftNameB = string.Join("/", periodB.Select(x => x.ShiftName).Distinct());
            shiftNameA = string.Join("/", periodA.Select(x => x.ShiftName).Distinct());
            timeBasis = $"按班次对比：{shiftNameB}（{LocalTime(fromB, zone)} – {LocalTime(toB, zone)}） vs {shiftNameA}（{LocalTime(fromA, zone)} – {LocalTime(toA, zone)}），日期 {dateText}";
        }
        else
        {
            var yesterdayStart = LocalDateStart(LocalDate(now, zone).AddDays(-1), zone);
            var (bf, bt, errB) = ResolveRange(req.From, req.To, null, yesterdayStart, todayStart, zone, null, MaxRangeDays);
            if (errB is not null) return AiFaultDiagnosisResult.Fail(400, errB);
            var span = bt - bf;
            var defaultAF = bf - span;
            var (af, at, errA) = ResolveRange(req.CompareFrom, req.CompareTo, null, defaultAF, bf, zone, null, MaxRangeDays);
            if (errA is not null) return AiFaultDiagnosisResult.Fail(400, $"compareFrom/compareTo 无效：{errA}");
            fromB = bf; toB = bt; fromA = af; toA = at;
            timeBasis = $"按时段对比：本期 {LocalTime(fromB, zone)} – {LocalTime(toB, zone)} vs 对比期 {LocalTime(fromA, zone)} – {LocalTime(toA, zone)}";
            foreach (var line in lines)
            {
                var rb = await oee.AnalyzeAsync(fromB, toB, [line.Id], null, req.ShiftId, now, thresholds, ct);
                var ra = await oee.AnalyzeAsync(fromA, toA, [line.Id], null, req.CompareShiftId ?? req.ShiftId, now, thresholds, ct);
                periodB.Add(new OutputPeriodLine(line, "本期", req.ShiftId, fromB, toB, rb));
                periodA.Add(new OutputPeriodLine(line, "对比期", req.CompareShiftId ?? req.ShiftId, fromA, toA, ra));
            }
            shiftNameB = "本期"; shiftNameA = "对比期";
        }

        var b = MakeBuilder(Math.Min(fromA, fromB), Math.Max(toA, toB));
        AddLines(b);
        var labelB = shiftMode ? shiftNameB! : "本期";
        var labelA = shiftMode ? shiftNameA! : "对比期";

        var aggB = new OutputAgg(periodB.Sum(x => x.Report.Kpi.Good), periodB.Sum(x => x.Report.Kpi.Reject), periodB.Sum(x => x.Report.Kpi.Scrap),
            periodB.Sum(x => x.Report.Kpi.Total), periodB.Sum(x => x.Report.Kpi.PlannedMs), periodB.Sum(x => x.Report.Kpi.RunMs),
            periodB.Sum(x => x.Report.Kpi.DownMs), periodB.Sum(x => x.Report.Kpi.FaultMs), periodB.Sum(x => x.Report.Kpi.SetupMs),
            periodB.Sum(x => x.Report.Kpi.PlannedDownMs), periodB.Sum(x => x.Report.Kpi.ExcludedMs), periodB.Sum(x => x.Report.Kpi.FaultCount));
        var aggA = new OutputAgg(periodA.Sum(x => x.Report.Kpi.Good), periodA.Sum(x => x.Report.Kpi.Reject), periodA.Sum(x => x.Report.Kpi.Scrap),
            periodA.Sum(x => x.Report.Kpi.Total), periodA.Sum(x => x.Report.Kpi.PlannedMs), periodA.Sum(x => x.Report.Kpi.RunMs),
            periodA.Sum(x => x.Report.Kpi.DownMs), periodA.Sum(x => x.Report.Kpi.FaultMs), periodA.Sum(x => x.Report.Kpi.SetupMs),
            periodA.Sum(x => x.Report.Kpi.PlannedDownMs), periodA.Sum(x => x.Report.Kpi.ExcludedMs), periodA.Sum(x => x.Report.Kpi.FaultCount));

        if (!aggB.HasData || !aggA.HasData)
        {
            var missing = !aggB.HasData && !aggA.HasData ? "两个对比时段" : !aggB.HasData ? $"「{labelB}」" : $"「{labelA}」";
            return Insufficient(b, $"{missing}内没有可见的产量或运行记录（产量修正、预聚合与停机记录均为空），数据不足，无法判断产量差异。",
                "no_output_data", $"{missing}没有 OEE 产量/时间记录", timeBasis);
        }

        // ── 证据：先逐产线逐时段列出 OEE KPI 与原始记录，再给出合计与差异 ─────────────
        async Task<(List<AiFaultDiagnosisRecordRef> Refs, bool Truncated, int Corrections, int DowntimeEvents, int Rollups)> LoadRefsAsync(
            int lineId, long f, long t, bool usedRollups)
        {
            var refs = new List<AiFaultDiagnosisRecordRef>();
            var corrections = await rt.ProductionCountCorrections.AsNoTracking()
                .Where(x => x.LineId == lineId && x.PeriodFrom < t && x.PeriodTo > f
                    && (x.Status == CorrectionApprovalStatuses.Approved || x.Status == ""))
                .OrderBy(x => x.PeriodFrom).ThenBy(x => x.Id).Take(MaxEvidenceRecords + 1).ToListAsync(ct);
            foreach (var c in corrections.Take(MaxEvidenceRecords))
                refs.Add(new AiFaultDiagnosisRecordRef("ProductionCountCorrection", c.Id.ToString(CultureInfo.InvariantCulture), c.PeriodFrom,
                    $"产量修正 #{c.Id}（良品 {Signed(c.GoodDelta)}，不良 {Signed(c.RejectDelta)}，报废 {Signed(c.ScrapDelta)}，{c.Reason}）",
                    $"/oee?from={f}&to={t}&lineId={lineId}", $"/api/oee/corrections?from={f}&to={t}&lineId={lineId}"));
            var downs = await rt.DowntimeEvents.AsNoTracking()
                .Where(x => x.LineId == lineId && x.Confirmed && x.StartTs < t && (x.EndTs == null || x.EndTs > f))
                .OrderBy(x => x.StartTs).ThenBy(x => x.Id).Take(MaxEvidenceRecords + 1).ToListAsync(ct);
            foreach (var d in downs.Take(MaxEvidenceRecords))
                refs.Add(new AiFaultDiagnosisRecordRef("DowntimeEvent", d.Id.ToString(CultureInfo.InvariantCulture), d.StartTs,
                    $"停机事件 #{d.Id}（{d.State}，{LocalTime(d.StartTs, zone)} 起）",
                    $"/oee?downtimeId={d.Id}", $"/api/oee/downtimes?from={f}&to={t}&lineId={lineId}"));
            var rollups = 0;
            if (usedRollups)
            {
                var rows = await rt.OeeRollups.AsNoTracking()
                    .Where(x => x.LineId == lineId && x.BucketTs >= f && x.BucketTs < t)
                    .OrderBy(x => x.BucketTs).Take(MaxEvidenceRecords + 1).ToListAsync(ct);
                rollups = rows.Count;
                foreach (var r in rows.Take(MaxEvidenceRecords))
                    refs.Add(new AiFaultDiagnosisRecordRef("OeeRollup", $"{r.LineId}:{r.Granularity}:{r.BucketTs}", r.BucketTs,
                        $"OEE 预聚合桶（粒度 {r.Granularity}，良品 {Num(r.GoodCount)}）",
                        $"/oee?from={f}&to={t}&lineId={lineId}", $"/api/oee/analytics?from={f}&to={t}&lineId={lineId}"));
            }
            var truncated = refs.Count > MaxEvidenceRecords || corrections.Count > MaxEvidenceRecords || downs.Count > MaxEvidenceRecords;
            if (refs.Count > MaxEvidenceRecords) refs = refs.Take(MaxEvidenceRecords).ToList();
            return (refs, truncated, corrections.Count, downs.Count, rollups);
        }

        var lineBEv = new Dictionary<int, string>();
        var lineAEv = new Dictionary<int, string>();
        var refsAllB = new List<AiFaultDiagnosisRecordRef>();
        var refsAllA = new List<AiFaultDiagnosisRecordRef>();
        int corrCount = 0, downCount = 0, rollupCount = 0;
        var anyRollup = false;

        async Task<string> AddLineEvidenceAsync(OutputPeriodLine p, string label, Dictionary<int, string> target, List<AiFaultDiagnosisRecordRef> allRefs)
        {
            var k = p.Report.Kpi;
            var (refs, trunc, corr, down, roll) = await LoadRefsAsync(p.Line.Id, p.From, p.To, p.Report.UsedRollups);
            refsAllB.AddRange(refs);
            corrCount += corr; downCount += down; rollupCount += roll;
            if (p.Report.UsedRollups) anyRollup = true;
            var id = b.Evidence(
                $"{p.Line.Name}「{label}」({LocalTime(p.From, zone)}–{LocalTime(p.To, zone)})：良品 {Num(k.Good)} 件、不良 {Num(k.Reject)} 件、报废 {Num(k.Scrap)} 件、总产量 {Num(k.Total)} 件；计划 {Minutes(k.PlannedMs)} 分钟、运行 {Minutes(k.RunMs)} 分钟、停机 {Minutes(k.DownMs)} 分钟（故障 {Minutes(k.FaultMs)}、换型 {Minutes(k.SetupMs)}）、排除 {Minutes(k.ExcludedMs)} 分钟。",
                "line_period_kpi", k.Good, "件", "OeeKpi",
                $"{p.Line.Id}:{p.ShiftId?.ToString(CultureInfo.InvariantCulture) ?? "-"}:{p.From}-{p.To}", p.From,
                $"/oee?from={p.From}&to={p.To}&lineId={p.Line.Id}{(p.ShiftId is int s ? $"&shiftId={s}" : "")}",
                $"/api/oee/analytics?from={p.From}&to={p.To}&lineId={p.Line.Id}{(p.ShiftId is int s2 ? $"&shiftId={s2}" : "")}",
                new Dictionary<string, double>
                {
                    ["good"] = k.Good, ["reject"] = k.Reject, ["scrap"] = k.Scrap, ["total"] = k.Total,
                    ["plannedMinutes"] = Math.Round(k.PlannedMs / 60000.0, 3), ["runMinutes"] = Math.Round(k.RunMs / 60000.0, 3),
                    ["downMinutes"] = Math.Round(k.DownMs / 60000.0, 3), ["faultMinutes"] = Math.Round(k.FaultMs / 60000.0, 3),
                    ["setupMinutes"] = Math.Round(k.SetupMs / 60000.0, 3), ["excludedMinutes"] = Math.Round(k.ExcludedMs / 60000.0, 3),
                    ["faultCount"] = k.FaultCount
                }, refs, trunc ? $"原始记录明细仅列前 {MaxEvidenceRecords} 条" : null);
            target[p.Line.Id] = id;
            return id;
        }

        foreach (var p in periodB) await AddLineEvidenceAsync(p, labelB, lineBEv, refsAllB);
        foreach (var p in periodA) await AddLineEvidenceAsync(p, labelA, lineAEv, refsAllA);
        // 上面 AddLineEvidenceAsync 总是把 refs 加到 refsAllB；分别重算更清晰：直接重新收集各自引用。
        refsAllB = refsAllB.Where(r => periodB.Any(p => r.Label != null && r.RecordType != null)).ToList();
        // 重新按周期收集（不依赖上面副作用）。
        refsAllB.Clear(); refsAllA.Clear();
        foreach (var p in periodB)
        {
            var (refs, _, _, _, _) = await LoadRefsAsync(p.Line.Id, p.From, p.To, p.Report.UsedRollups);
            refsAllB.AddRange(refs);
        }
        foreach (var p in periodA)
        {
            var (refs, _, _, _, _) = await LoadRefsAsync(p.Line.Id, p.From, p.To, p.Report.UsedRollups);
            refsAllA.AddRange(refs);
        }
        static List<AiFaultDiagnosisRecordRef> DedupCap(IEnumerable<AiFaultDiagnosisRecordRef> refs, out bool truncated)
        {
            var all = refs.GroupBy(r => r.RecordType + ":" + r.RecordId).Select(g => g.First()).ToList();
            truncated = all.Count > MaxEvidenceRecords;
            return truncated ? all.Take(MaxEvidenceRecords).ToList() : all;
        }
        var refsB = DedupCap(refsAllB, out var truncB);
        var refsA = DedupCap(refsAllA, out var truncA);

        var apiB = $"/api/oee/analytics?from={fromB}&to={toB}" + (lines.Count == 1 ? $"&lineId={lines[0].Id}" : "");
        var apiA = $"/api/oee/analytics?from={fromA}&to={toA}" + (lines.Count == 1 ? $"&lineId={lines[0].Id}" : "");
        var uiB = $"/oee?from={fromB}&to={toB}" + (lines.Count == 1 ? $"&lineId={lines[0].Id}" : "");
        var uiA = $"/oee?from={fromA}&to={toA}" + (lines.Count == 1 ? $"&lineId={lines[0].Id}" : "");

        var metricsB = new Dictionary<string, double>
        {
            ["good"] = aggB.Good, ["reject"] = aggB.Reject, ["scrap"] = aggB.Scrap, ["total"] = aggB.Total,
            ["plannedMinutes"] = Math.Round(aggB.PlannedMs / 60000.0, 3), ["runMinutes"] = Math.Round(aggB.RunMs / 60000.0, 3),
            ["downMinutes"] = Math.Round(aggB.DownMs / 60000.0, 3), ["faultMinutes"] = Math.Round(aggB.FaultMs / 60000.0, 3),
            ["setupMinutes"] = Math.Round(aggB.SetupMs / 60000.0, 3), ["plannedDownMinutes"] = Math.Round(aggB.PlannedDownMs / 60000.0, 3),
            ["excludedMinutes"] = Math.Round(aggB.ExcludedMs / 60000.0, 3), ["faultCount"] = aggB.FaultCount
        };
        var metricsA = new Dictionary<string, double>
        {
            ["good"] = aggA.Good, ["reject"] = aggA.Reject, ["scrap"] = aggA.Scrap, ["total"] = aggA.Total,
            ["plannedMinutes"] = Math.Round(aggA.PlannedMs / 60000.0, 3), ["runMinutes"] = Math.Round(aggA.RunMs / 60000.0, 3),
            ["downMinutes"] = Math.Round(aggA.DownMs / 60000.0, 3), ["faultMinutes"] = Math.Round(aggA.FaultMs / 60000.0, 3),
            ["setupMinutes"] = Math.Round(aggA.SetupMs / 60000.0, 3), ["plannedDownMinutes"] = Math.Round(aggA.PlannedDownMs / 60000.0, 3),
            ["excludedMinutes"] = Math.Round(aggA.ExcludedMs / 60000.0, 3), ["faultCount"] = aggA.FaultCount
        };

        var evGoodB = b.Evidence(
            $"「{labelB}」{lines.Count} 条可见产线合计良品 {Num(aggB.Good)} 件（总产量 {Num(aggB.Total)} 件，不良 {Num(aggB.Reject)} 件，报废 {Num(aggB.Scrap)} 件）。",
            "good_count", aggB.Good, "件", "OeeKpi", $"B:{fromB}-{toB}", fromB, uiB, apiB, metricsB, refsB,
            truncB || corrCount > MaxEvidenceRecords || downCount > MaxEvidenceRecords ? $"原始记录明细仅列前 {MaxEvidenceRecords} 条" : null);
        var evGoodA = b.Evidence(
            $"「{labelA}」{lines.Count} 条可见产线合计良品 {Num(aggA.Good)} 件（总产量 {Num(aggA.Total)} 件，不良 {Num(aggA.Reject)} 件，报废 {Num(aggA.Scrap)} 件）。",
            "good_count", aggA.Good, "件", "OeeKpi", $"A:{fromA}-{toA}", fromA, uiA, apiA, metricsA, refsA,
            truncA ? $"原始记录明细仅列前 {MaxEvidenceRecords} 条" : null);

        var dGood = aggB.Good - aggA.Good;
        var dReject = aggB.Reject - aggA.Reject;
        var dScrap = aggB.Scrap - aggA.Scrap;
        var dTotal = aggB.Total - aggA.Total;
        var dRunMs = aggB.RunMs - aggA.RunMs;
        var dDownMs = aggB.DownMs - aggA.DownMs;
        var dFaultMs = aggB.FaultMs - aggA.FaultMs;
        var dSetupMs = aggB.SetupMs - aggA.SetupMs;
        var dPlannedMs = aggB.PlannedMs - aggA.PlannedMs;
        var dExcludedMs = aggB.ExcludedMs - aggA.ExcludedMs;

        var evDelta = b.Evidence(
            $"「{labelB}」较「{labelA}」良品差 {Signed(dGood)} 件（{labelB} − {labelA}）。",
            "good_delta", dGood, "件", "OeeKpi", $"B-A:{fromB}-{toB}", fromB, uiB, apiB,
            new Dictionary<string, double> { ["goodB"] = aggB.Good, ["goodA"] = aggA.Good, ["goodDelta"] = dGood, ["totalDelta"] = dTotal },
            null);
        var evBreakdown = b.Evidence(
            $"差异构成（{labelB} − {labelA}）：良品 {Signed(dGood)} 件，总产量 {Signed(dTotal)} 件，不良 {Signed(dReject)} 件，报废 {Signed(dScrap)} 件；运行 {Signed(dRunMs / 60000.0)} 分钟，停机 {Signed(dDownMs / 60000.0)} 分钟（故障 {Signed(dFaultMs / 60000.0)}、换型 {Signed(dSetupMs / 60000.0)}），计划生产时间 {Signed(dPlannedMs / 60000.0)} 分钟，排除时长 {Signed(dExcludedMs / 60000.0)} 分钟。",
            "output_gap_breakdown", dGood, "件", "OeeKpi", $"B-A:{fromB}-{toB}", fromB, uiB, apiB,
            new Dictionary<string, double>
            {
                ["goodDelta"] = dGood, ["totalDelta"] = dTotal, ["rejectDelta"] = dReject, ["scrapDelta"] = dScrap,
                ["runMinutesDelta"] = Math.Round(dRunMs / 60000.0, 3), ["downMinutesDelta"] = Math.Round(dDownMs / 60000.0, 3),
                ["faultMinutesDelta"] = Math.Round(dFaultMs / 60000.0, 3), ["setupMinutesDelta"] = Math.Round(dSetupMs / 60000.0, 3),
                ["plannedMinutesDelta"] = Math.Round(dPlannedMs / 60000.0, 3), ["excludedMinutesDelta"] = Math.Round(dExcludedMs / 60000.0, 3)
            }, null);

        // ── 停机原因差异（两个周期各自的已确认停机事件）──────────────────────────────
        var sharedBFrom = periodB.Min(x => x.From); var sharedBTo = periodB.Max(x => x.To);
        var sharedAFrom = periodA.Min(x => x.From); var sharedATo = periodA.Max(x => x.To);
        var downsB = await rt.DowntimeEvents.AsNoTracking()
            .Where(x => lineIds.Contains(x.LineId) && x.Confirmed && x.StartTs < sharedBTo && (x.EndTs == null || x.EndTs > sharedBFrom))
            .OrderBy(x => x.StartTs).ThenBy(x => x.Id).ToListAsync(ct);
        var downsA = await rt.DowntimeEvents.AsNoTracking()
            .Where(x => lineIds.Contains(x.LineId) && x.Confirmed && x.StartTs < sharedATo && (x.EndTs == null || x.EndTs > sharedAFrom))
            .OrderBy(x => x.StartTs).ThenBy(x => x.Id).ToListAsync(ct);
        var reasonIds = downsB.Concat(downsA).Where(x => x.ReasonId is not null).Select(x => x.ReasonId!.Value).Distinct().ToList();
        var reasons = await cfg.DowntimeReasons.AsNoTracking().Where(x => reasonIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        long ClipMs(DowntimeEvent e, long f, long t) => Math.Max(0, Math.Min(e.EndTs ?? Math.Min(t, now), t) - Math.Max(e.StartTs, f));
        string RName(int? id) => id is int rid && reasons.TryGetValue(rid, out var r) ? (string.IsNullOrWhiteSpace(r.Name) ? r.Code : r.Name) : "未填写原因";
        var downReasonGroups = downsB.Concat(downsA)
            .Where(x => x.ReasonId is not null)
            .GroupBy(x => x.ReasonId!.Value)
            .Select(g =>
            {
                var evB = g.Where(x => downsB.Any(y => y.Id == x.Id)).ToList();
                var evA = g.Where(x => downsA.Any(y => y.Id == x.Id)).ToList();
                var msB = evB.Sum(x => ClipMs(x, sharedBFrom, sharedBTo));
                var msA = evA.Sum(x => ClipMs(x, sharedAFrom, sharedATo));
                return new { ReasonId = g.Key, Name = RName(g.Key), EventsB = evB, EventsA = evA, MsB = msB, MsA = msA, DeltaMs = msB - msA };
            })
            .OrderByDescending(x => x.DeltaMs).ThenByDescending(x => x.MsB).ThenBy(x => x.ReasonId).ToList();

        var downReasonEv = new Dictionary<int, string>();
        foreach (var g in downReasonGroups.Where(x => x.DeltaMs > 0 || x.MsB > 0).Take(5))
        {
            var records = new List<AiFaultDiagnosisRecordRef>();
            foreach (var d in g.EventsB.OrderBy(x => x.StartTs).Take(100))
                records.Add(new AiFaultDiagnosisRecordRef("DowntimeEvent", d.Id.ToString(CultureInfo.InvariantCulture), d.StartTs,
                    $"{labelB} 停机事件 #{d.Id}（{RName(d.ReasonId)}）", $"/oee?downtimeId={d.Id}", $"/api/oee/downtimes?from={sharedBFrom}&to={sharedBTo}&lineId={d.LineId}"));
            foreach (var d in g.EventsA.OrderBy(x => x.StartTs).Take(100))
                records.Add(new AiFaultDiagnosisRecordRef("DowntimeEvent", d.Id.ToString(CultureInfo.InvariantCulture), d.StartTs,
                    $"{labelA} 停机事件 #{d.Id}（{RName(d.ReasonId)}）", $"/oee?downtimeId={d.Id}", $"/api/oee/downtimes?from={sharedAFrom}&to={sharedATo}&lineId={d.LineId}"));
            if (records.Count > MaxEvidenceRecords) records = records.Take(MaxEvidenceRecords).ToList();
            downReasonEv[g.ReasonId] = b.Evidence(
                $"停机原因「{g.Name}」：{labelB} {g.EventsB.Count} 次 / {Minutes(g.MsB)} 分钟，{labelA} {g.EventsA.Count} 次 / {Minutes(g.MsA)} 分钟，时长差 {Signed(g.DeltaMs / 60000.0)} 分钟。",
                "downtime_reason_minutes_delta", Math.Round(g.DeltaMs / 60000.0, 3), "分钟", "DowntimeEvent", $"R{g.ReasonId}:{sharedBFrom}-{sharedBTo}",
                g.EventsB.Concat(g.EventsA).Select(x => x.StartTs).DefaultIfEmpty(sharedBFrom).Min(), uiB, "/api/oee/downtimes?from=" + sharedAFrom + "&to=" + sharedBTo,
                new Dictionary<string, double>
                {
                    ["countB"] = g.EventsB.Count, ["minutesB"] = Math.Round(g.MsB / 60000.0, 3),
                    ["countA"] = g.EventsA.Count, ["minutesA"] = Math.Round(g.MsA / 60000.0, 3),
                    ["deltaMinutes"] = Math.Round(g.DeltaMs / 60000.0, 3)
                }, records);
        }

        var increasedReasons = downReasonGroups.Where(x => x.DeltaMs > 0).Take(3).ToList();

        // ── 发现的问题 ────────────────────────────────────────────────────────────
        var word = dGood < 0 ? "少" : dGood > 0 ? "多" : "持平";
        var f1Title = dGood == 0
            ? $"产量无差异：{labelB}与{labelA}良品均为 {Num(aggB.Good)} 件"
            : $"产量差异：{labelB}比{labelA}{word} {Num(Math.Abs(dGood))} 件（良品）";
        b.Finding("output_gap", dGood == 0 ? "info" : "warning", f1Title,
            $"{labelB}良品 {Num(aggB.Good)} 件（总产量 {Num(aggB.Total)} 件，不良 {Num(aggB.Reject)} 件，报废 {Num(aggB.Scrap)} 件）；{labelA}良品 {Num(aggA.Good)} 件（总产量 {Num(aggA.Total)} 件，不良 {Num(aggA.Reject)} 件，报废 {Num(aggA.Scrap)} 件）。良品差 {Signed(dGood)} 件。",
            evGoodB, evGoodA, evDelta);

        b.Finding("output_gap_breakdown", "info", "差异构成（时间与质量）",
            $"{labelB}较{labelA}：运行 {Signed(dRunMs / 60000.0)} 分钟，停机 {Signed(dDownMs / 60000.0)} 分钟（故障 {Signed(dFaultMs / 60000.0)}、换型 {Signed(dSetupMs / 60000.0)}），计划生产时间 {Signed(dPlannedMs / 60000.0)} 分钟，排除 {Signed(dExcludedMs / 60000.0)} 分钟；不良 {Signed(dReject)} 件，报废 {Signed(dScrap)} 件，总产量 {Signed(dTotal)} 件。",
            evBreakdown);

        if (increasedReasons.Count > 0)
        {
            var top = increasedReasons[0];
            b.Finding("downtime_reason_delta", "info", $"停机原因差异（按记录）：{top.Name} 增加最多",
                $"{top.Name} 停机时长{labelB}比{labelA}增加 {Minutes(top.DeltaMs)} 分钟（{top.EventsB.Count} 次 vs {top.EventsA.Count} 次）；" +
                string.Join("；", increasedReasons.Select(x => $"「{x.Name}」{Signed(x.DeltaMs / 60000.0)} 分钟")),
                increasedReasons.Select(x => downReasonEv[x.ReasonId]).ToArray());
        }

        if (lines.Count > 1)
            b.Finding("line_output_breakdown", "info", "分产线良品差",
                string.Join("；", periodB.Zip(periodA, (pb, pa) =>
                    $"{pb.Line.Name}：{labelB} {Num(pb.Report.Kpi.Good)} 件 vs {labelA} {Num(pa.Report.Kpi.Good)} 件（差 {Signed(pb.Report.Kpi.Good - pa.Report.Kpi.Good)} 件）")),
                periodB.Select(x => lineBEv[x.Line.Id]).Concat(periodA.Select(x => lineAEv[x.Line.Id])).ToArray());

        // ── 可能原因及排序：按理想节拍折算各因素对良品差的贡献 ────────────────────────
        var cycles = new List<(double Cycle, double Weight)>();
        foreach (var p in periodB.Concat(periodA))
        {
            var c = p.Report.Kpi.IdealCycleSec;
            if (c is > 0) cycles.Add((c.Value, Math.Max(1, p.Report.Kpi.Total)));
        }
        var idealCycle = cycles.Count > 0 ? cycles.Sum(x => x.Cycle * x.Weight) / cycles.Sum(x => x.Weight) : lines.Average(x => x.IdealCycleSec > 0 ? x.IdealCycleSec : 60);
        if (idealCycle <= 0) idealCycle = 60;
        var idealSource = cycles.Count > 0 ? "OEE 报告的理想节拍" : "产线配置的默认理想节拍";

        var dQualityUnits = -(dReject + dScrap);
        var factors = new List<(string Key, string Name, double Contribution, string Basis, string[] EvidenceIds)>();
        if (Math.Sign(dGood) != 0)
        {
            var dir = Math.Sign(dGood);
            void AddTimeFactor(string key, string label, long deltaMs)
            {
                if (deltaMs == 0) return;
                var contribution = key == "downtime" || key == "excluded"
                    ? -(deltaMs / 1000.0) / idealCycle
                    : (deltaMs / 1000.0) / idealCycle;
                if (contribution * dir <= 1e-9) return;
                var name = key switch
                {
                    "downtime" => deltaMs > 0 ? "停机时长增加" : "停机时长减少",
                    "run" => deltaMs > 0 ? "运行时间增加" : "运行时间减少",
                    "planned" => deltaMs > 0 ? "计划生产时间增加" : "计划生产时间减少",
                    _ => deltaMs > 0 ? "数据排除时长增加" : "数据排除时长减少"
                };
                var basis = key switch
                {
                    "downtime" => $"{labelB}停机 {Minutes(aggB.DownMs)} 分钟，{labelA} {Minutes(aggA.DownMs)} 分钟，差 {Signed(deltaMs / 60000.0)} 分钟（其中故障 {Signed(dFaultMs / 60000.0)} 分钟、换型 {Signed(dSetupMs / 60000.0)} 分钟）；按理想节拍 {Num(idealCycle)} 秒/件折算约影响 {Num(Math.Abs(contribution))} 件。",
                    "run" => $"{labelB}运行 {Minutes(aggB.RunMs)} 分钟，{labelA} {Minutes(aggA.RunMs)} 分钟，差 {Signed(deltaMs / 60000.0)} 分钟；按理想节拍 {Num(idealCycle)} 秒/件折算约影响 {Num(Math.Abs(contribution))} 件。",
                    "planned" => $"{labelB}计划生产时间 {Minutes(aggB.PlannedMs)} 分钟，{labelA} {Minutes(aggA.PlannedMs)} 分钟，差 {Signed(deltaMs / 60000.0)} 分钟；按理想节拍 {Num(idealCycle)} 秒/件折算约影响 {Num(Math.Abs(contribution))} 件。",
                    _ => $"{labelB}排除时长 {Minutes(aggB.ExcludedMs)} 分钟，{labelA} {Minutes(aggA.ExcludedMs)} 分钟，差 {Signed(deltaMs / 60000.0)} 分钟；按理想节拍 {Num(idealCycle)} 秒/件折算约影响 {Num(Math.Abs(contribution))} 件。"
                };
                var evIds = key == "downtime" && increasedReasons.Count > 0
                    ? new[] { evBreakdown }.Concat(increasedReasons.Select(x => downReasonEv[x.ReasonId])).ToArray()
                    : [evBreakdown];
                factors.Add((key, name, contribution, basis, evIds));
            }
            AddTimeFactor("downtime", "停机时长", dDownMs);
            AddTimeFactor("run", "运行时间", dRunMs);
            AddTimeFactor("planned", "计划生产时间", dPlannedMs);
            AddTimeFactor("excluded", "排除时长", dExcludedMs);
            if (dQualityUnits * dir > 1e-9)
                factors.Add(("quality", dReject + dScrap > 0 ? "不良与报废增加" : "不良与报废减少", dQualityUnits,
                    $"{labelB}不良+报废 {Num(aggB.Reject + aggB.Scrap)} 件，{labelA} {Num(aggA.Reject + aggA.Scrap)} 件，差 {Signed(dReject + dScrap)} 件（不良 {Signed(dReject)}、报废 {Signed(dScrap)}）；按件数直接计入，影响 {Num(Math.Abs(dQualityUnits))} 件。",
                    [evBreakdown]));
        }

        foreach (var f in factors.OrderByDescending(x => Math.Abs(x.Contribution)).ThenBy(x => x.Key, StringComparer.Ordinal)
                     .Take(Math.Clamp(req.Top ?? 5, 1, 10)))
        {
            b.Cause(f.Name, f.Basis + $"（排序依据：按 {idealSource} {Num(idealCycle)} 秒/件折算的影响量绝对值降序）",
                "medium", f.EvidenceIds,
                "按理想节拍折算的差异来源估算（非严格相加、非因果验证），用于确定排查顺序，不是已验证根因。");
        }
        if (Math.Sign(dGood) != 0 && factors.Count == 0)
        {
            b.Confirm("差异无法由时间/质量拆分解释", "时间与不良/报废的变化方向不能解释良品差，可能来自计数口径、产量修正或预聚合边界，请核对原始记录。", [evBreakdown, evDelta], "/oee");
            b.Cause("有效产出效率或产量计数异常（未能由时间/质量构成解释）",
                $"时间构成与质量损失均无法解释良品差 {Signed(dGood)} 件；按理想节拍 {Num(idealCycle)} 秒/件计算，需核对是否存在实际节拍变慢、待料/空转未记停机、产量计数修正或班次归属错误。",
                "low", [evBreakdown, evDelta],
                "这是残差项的兜底解释，未定位到具体因素，不是已验证根因；请按建议步骤核对产量修正记录、班次窗口与现场实际节拍。");
        }

        // ── 数据缺口与确认事项 ────────────────────────────────────────────────────
        foreach (var p in periodB.Concat(periodA))
        {
            if (p.Report.Kpi.DataGaps is null) continue;
            foreach (var g in p.Report.Kpi.DataGaps)
                b.Gap("oee_data_gap", $"{p.Line.Name}（{(p.ShiftName == labelA ? labelA : labelB)}）{g.Metric}：{g.Reason}", g.From, g.To, lineId: g.LineId ?? p.Line.Id);
        }
        if (shiftMode && (periodB.Select(x => (x.From, x.To)).Distinct().Count() > 1 || periodA.Select(x => (x.From, x.To)).Distinct().Count() > 1))
            b.Gap("shift_windows_differ", "所选产线在各区域生效的班次时间窗口不完全一致，合计值由各产线各自班次窗口的 OEE 结果相加得到。");
        if (anyRollup)
            b.Gap("used_rollups", "对比区间超过了逐条现算范围，部分时段使用 OEE 预聚合桶（粒度见证据中的 OeeRollup 记录），指标可能受预聚合影响。");

        foreach (var p in periodB.Concat(periodA))
        {
            var label = p.ShiftName == labelA ? labelA : labelB;
            if (p.Report.Kpi.Total == 0)
                b.Confirm($"核对 {p.Line.Name}「{label}」产量记录", $"{p.Line.Name} 在「{label}」的 OEE 总产量为 0；若现场实际有生产，请检查产量修正记录与计数配置。",
                    [p.ShiftName == labelA ? lineAEv[p.Line.Id] : lineBEv[p.Line.Id]], "/oee");
        }
        b.Confirm("核对班次口径与原始记录", "OEE 产量按班次窗口内产量切片计算（班次外产量不计入），停机只计已确认事件；请以证据中的原始记录与 OEE 分析接口复核。", [evGoodB, evGoodA, evDelta], "/oee");

        var firstLine = lines[0];
        b.Step($"核对「{labelB}」与「{labelA}」的产量修正/预聚合原始记录和班次排班", "确认良品与总产量口径、班次窗口和修正记录", periodB.Select(x => lineBEv[x.Line.Id]).Concat(periodA.Select(x => lineAEv[x.Line.Id])).ToArray(), firstLine.Name);
        if (increasedReasons.Count > 0)
            b.Step($"检查停机增加最多的原因「{increasedReasons[0].Name}」对应的设备与工位", "确认停机增加是否为主因，并排除重复故障", increasedReasons.Select(x => downReasonEv[x.ReasonId]).ToArray(), firstLine.Name);
        if (dReject + dScrap > 0)
            b.Step("检查不良/报废增加的产品批次与检验记录", "确认质量损失是否解释了产量差，并追溯相关工艺参数", [evBreakdown], firstLine.Name);
        b.Step($"检查「{labelB}」相对「{labelA}」的换型、计划停机与故障停机差异", "区分计划因素与非计划损失，确定改善优先级", [evBreakdown], firstLine.Name);

        // ── 数据来源 ──────────────────────────────────────────────────────────────
        b.Source("OEE 分析（" + labelB + "）", "computed", lines.Count, "OeeService.AnalyzeAsync", apiB, $"区间 {LocalTime(fromB, zone)} – {LocalTime(toB, zone)}", fromB, toB);
        b.Source("OEE 分析（" + labelA + "）", "computed", lines.Count, "OeeService.AnalyzeAsync", apiA, $"区间 {LocalTime(fromA, zone)} – {LocalTime(toA, zone)}", fromA, toA);
        b.Source("产量修正记录", "runtime", corrCount, "ProductionCountCorrections", $"/api/oee/corrections?from={fromA}&to={toB}", "两个对比时段内的产量修正记录数", fromA, toB);
        b.Source("停机事件", "runtime", downCount, "DowntimeEvents", $"/api/oee/downtimes?from={fromA}&to={toB}", "两个对比时段内已确认停机事件数", fromA, toB);
        if (rollupCount > 0)
            b.Source("OEE 预聚合桶", "runtime", rollupCount, "OeeRollups", apiB, "仅在分析区间超过现算上限时使用", fromA, toB);
        b.Source("班次配置", "config", shiftMode ? 1 : 0, "ProductionShifts", "/api/oee/shifts", shiftMode ? "班次窗口由 ProductionShifts 与 ShiftTimeZone 展开" : "按时段对比，不使用班次");

        b.Link("OEE 分析（" + labelB + "）", uiB, apiB);
        b.Link("OEE 分析（" + labelA + "）", uiA, apiA);

        var summary = dGood == 0
            ? $"「{labelB}」与「{labelA}」良品均为 {Num(aggB.Good)} 件，总产量分别为 {Num(aggB.Total)} 件与 {Num(aggA.Total)} 件，无良品产量差。"
            : $"「{labelB}」良品 {Num(aggB.Good)} 件，「{labelA}」良品 {Num(aggA.Good)} 件，{labelB}比{labelA}{word} {Num(Math.Abs(dGood))} 件；" +
              (factors.Count > 0
                  ? $"按理想节拍折算，首要差异来源为「{factors.OrderByDescending(x => Math.Abs(x.Contribution)).First().Name}」。"
                  : "时间与质量构成未能解释全部差异，需核对计数口径。") +
              $"数字均可在证据（{evGoodB},{evGoodA},{evDelta}）与 OEE 原始记录中核对。";
        var verdict = b.Gaps.Count > 0 ? "partial" : "answered";
        return AiFaultDiagnosisResult.Ok(b.Build(verdict, true, summary, timeBasis,
            shiftId: shiftMode ? periodB[0].ShiftId : req.ShiftId,
            shiftName: shiftMode ? shiftNameB : null));
    }

    private static List<OeeShiftWindow> ShiftWindowsOn(OeeService oee, ProductionShift shift, DateOnly date, TimeZoneInfo zone)
    {
        var from = LocalDateStart(date.AddDays(-1), zone);
        var to = LocalDateStart(date.AddDays(2), zone);
        return oee.ExpandShifts([shift], from, to)
            .Where(w => w.ShiftId == shift.Id && LocalDate(w.StartTs, zone) == date)
            .OrderBy(w => w.StartTs).ToList();
    }

    private static (ProductionShift? ShiftB, ProductionShift? ShiftA, string? Error, int Status) ResolveShiftPair(
        AiFaultDiagnosisRequest req, List<ProductionShift> candidates, ProductionLine line, DateOnly date)
    {
        ProductionShift? FindShift(int? id, string? name, string role, out string? error, out int status)
        {
            error = null; status = 200;
            if (id is int sid)
            {
                var byId = candidates.FirstOrDefault(x => x.Id == sid);
                if (byId is null)
                {
                    error = $"班次 {sid} 不存在、已停用或不属于产线 {line.Name} 所在区域";
                    status = 400;
                }
                return byId;
            }
            if (!string.IsNullOrWhiteSpace(name))
            {
                var want = name.Trim();
                var exact = candidates.Where(x => string.Equals(x.Name.Trim(), want, StringComparison.OrdinalIgnoreCase)).ToList();
                var hits = exact.Count > 0 ? exact : candidates.Where(x => x.Name.Contains(want, StringComparison.OrdinalIgnoreCase)).ToList();
                if (hits.Count == 0)
                {
                    error = $"未找到班次「{want}」（产线 {line.Name} 所在区域）";
                    status = 404;
                    return null;
                }
                if (hits.Count > 1)
                {
                    error = $"班次名称「{want}」匹配到多个班次，请改用 shiftId/compareShiftId";
                    status = 400;
                    return null;
                }
                return hits[0];
            }
            return null;
        }

        var hasExplicitB = req.ShiftId is int || !string.IsNullOrWhiteSpace(req.Shift);
        var hasExplicitA = req.CompareShiftId is int || !string.IsNullOrWhiteSpace(req.CompareShift);
        var sB = FindShift(req.ShiftId, req.Shift, "B", out var errB, out var stB);
        if (errB is not null) return (null, null, errB, stB);
        var sA = FindShift(req.CompareShiftId, req.CompareShift, "A", out var errA, out var stA);
        if (errA is not null) return (null, null, errA, stA);

        if (sB is null)
        {
            var scheduled = candidates.Where(x => (x.Days & (1 << (int)date.DayOfWeek)) != 0).ToList();
            var pool = scheduled.Count > 0 ? scheduled : candidates;
            if (pool.Count < 2)
                return (null, null, $"产线 {line.Name} 所在区域可用班次不足两个，无法自动选择对比班次；请指定 shift/compareShift 或使用 from/to 参数。", 400);
            var night = pool.FirstOrDefault(x => x.Name.Contains('夜') || x.Name.Contains('晚')) ?? pool.OrderBy(x => x.StartMinute).ThenBy(x => x.Id).Last();
            sB = night;
            if (sA is null)
                sA = pool.FirstOrDefault(x => x.Id != night.Id && (x.Name.Contains('白') || x.Name.Contains('早')))
                     ?? pool.Where(x => x.Id != night.Id).OrderBy(x => x.StartMinute).ThenBy(x => x.Id).First();
        }
        else if (sA is null)
        {
            var isNight = sB.Name.Contains('夜') || sB.Name.Contains('晚');
            sA = candidates.FirstOrDefault(x => x.Id != sB.Id && (isNight ? x.Name.Contains('白') || x.Name.Contains('早') : x.Name.Contains('夜') || x.Name.Contains('晚')))
                 ?? candidates.Where(x => x.Id != sB.Id).OrderBy(x => x.StartMinute).ThenBy(x => x.Id).FirstOrDefault();
            if (sA is null)
                return (null, null, $"无法为班次「{sB.Name}」确定对比班次，请指定 compareShift/compareShiftId。", 400);
        }

        if (sB.Id == sA.Id)
            return (null, null, "当前班次与对比班次不能相同", 400);
        if (hasExplicitA is false && hasExplicitB is false && sB is null) { /* unreachable */ }
        return (sB, sA, null, 200);
    }
}
