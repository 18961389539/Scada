using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Scada.Core;
using Scada.Core.Entities;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Data;
using Scada.Engine.Calculations;
using Scada.Engine.Oee;
using Scada.Engine.Semantics;
using Scada.Engine.Traceability;
using Scada.Server.Endpoints;

namespace Scada.Server.Semantics;

/// <summary>
/// 固化并重放业务口径：统一规则/班次版本库、来源指纹、OEE/SPC/追溯历史重算及前后差异报告。
/// 所有重算只读原始输入与快照，不直接改写生产记录或触发控制/报警。
/// </summary>
public sealed class BusinessSemanticsService(
    IDbContextFactory<ConfigDbContext> configFactory,
    IDbContextFactory<RuntimeDbContext> runtimeFactory,
    OeeService oee,
    IFactoryCalendar? calendar = null)
{
    private static readonly JsonSerializerOptions Json = BusinessSemanticsHash.Json;

    private static JsonElement Element(string? json)
    {
        try
        {
            using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            using var fallback = JsonDocument.Parse("{}");
            return fallback.RootElement.Clone();
        }
    }

    private static BusinessRuleVersionView View(BusinessRuleVersion row) => new(
        row.Id, row.Domain, row.Scope, row.Version, row.Status, row.DefinitionHash, row.CalendarVersion,
        row.TimeZoneId, row.EffectiveFromTs, row.EffectiveToTs, row.CreatedTs, row.CreatedBy, row.Note,
        Element(row.DefinitionJson));

    private static FactoryCalendarVersionView CalendarView(FactoryCalendarVersion row) => new(
        row.Id, row.Version, row.TimeZoneId, row.SourceRevision, row.DefinitionHash, row.CreatedTs,
        row.CreatedBy, row.Note, Element(row.ShiftsJson));

    private static RecomputeRunView RunView(BusinessRecomputeRun row)
    {
        IReadOnlyList<RecomputeDifference> differences;
        try
        {
            differences = JsonSerializer.Deserialize<List<RecomputeDifference>>(row.DiffJson, Json) ?? [];
        }
        catch (JsonException) { differences = []; }
        return new RecomputeRunView(row.Id, row.Domain, row.Scope, row.AreaId, row.FromTs, row.ToTs,
            row.BaselineVersionId, row.BaselineVersion, row.CandidateVersionId, row.CandidateVersion,
            row.CalendarVersion, row.TimeZoneId, row.InputDigest, row.BeforeHash, row.AfterHash,
            row.Summary, row.Status, row.CreatedBy, row.CreatedTs, row.DurationMs,
            Element(row.BeforeJson), Element(row.AfterJson), differences);
    }

    public async Task<IReadOnlyList<BusinessRuleVersionView>> ListVersionsAsync(string? domain, string? scope, int take, CancellationToken ct)
    {
        await using var db = await configFactory.CreateDbContextAsync(ct);
        var query = db.BusinessRuleVersions.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(domain)) query = query.Where(row => row.Domain == domain);
        if (!string.IsNullOrWhiteSpace(scope)) query = query.Where(row => row.Scope == scope);
        var rows = await query.OrderByDescending(row => row.CreatedTs).ThenByDescending(row => row.Version)
            .Take(Math.Clamp(take, 1, 500)).ToListAsync(ct);
        return rows.Select(View).ToList();
    }

    public async Task<BusinessRuleVersionView?> GetVersionAsync(long id, CancellationToken ct)
    {
        await using var db = await configFactory.CreateDbContextAsync(ct);
        var row = await db.BusinessRuleVersions.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        return row is null ? null : View(row);
    }

    public async Task<IReadOnlyList<FactoryCalendarVersionView>> ListCalendarVersionsAsync(int take, CancellationToken ct)
    {
        await using var db = await configFactory.CreateDbContextAsync(ct);
        var rows = await db.FactoryCalendarVersions.AsNoTracking()
            .OrderByDescending(row => row.Version).Take(Math.Clamp(take, 1, 200)).ToListAsync(ct);
        return rows.Select(CalendarView).ToList();
    }

    public async Task<FactoryCalendarVersionView> CaptureCalendarVersionAsync(string user, string? note, CancellationToken ct)
    {
        await using var db = await configFactory.CreateDbContextAsync(ct);
        var settings = await db.SiteOperationsSettings.AsNoTracking().SingleOrDefaultAsync(x => x.Id == SiteOperationsSettings.SingletonId, ct);
        var zone = calendar?.Zone ?? CalcJobEngine.ResolveZone(settings?.ShiftTimeZone);
        var shifts = await db.ProductionShifts.AsNoTracking().OrderBy(x => x.AreaId).ThenBy(x => x.StartMinute).ThenBy(x => x.Id)
            .Select(x => new OeeShiftRuleSnapshot(x.Id, x.Name, x.AreaId, x.StartMinute, x.EndMinute, x.Days, x.Enabled)).ToListAsync(ct);
        var shiftsJson = BusinessSemanticsHash.Serialize(shifts);
        var snapshotJson = BusinessSemanticsHash.Serialize(new
        {
            timeZoneId = zone.Id, sourceRevision = settings?.Revision ?? 0, shifts
        });
        var hash = BusinessSemanticsHash.Sha256(snapshotJson);
        var latest = await db.FactoryCalendarVersions.OrderByDescending(x => x.Version).FirstOrDefaultAsync(ct);
        if (latest is not null && latest.DefinitionHash == hash) return CalendarView(latest);
        var row = new FactoryCalendarVersion
        {
            Version = (latest?.Version ?? 0) + 1, TimeZoneId = zone.Id, SourceRevision = settings?.Revision ?? 0,
            ShiftsJson = shiftsJson, DefinitionHash = hash, CreatedTs = ScadaTime.NowMs(),
            CreatedBy = user, Note = Truncate(note, 500)
        };
        db.FactoryCalendarVersions.Add(row);
        await db.SaveChangesAsync(ct);
        return CalendarView(row);
    }

    public async Task<BusinessRuleVersionView> CaptureOeeRuleVersionAsync(string user, string? note, CancellationToken ct)
    {
        await using var db = await configFactory.CreateDbContextAsync(ct);
        var snapshot = await BuildOeeRuleSnapshotAsync(db, ct);
        var json = BusinessSemanticsHash.Serialize(snapshot);
        var row = await PublishRuleVersionAsync(db, BusinessRuleDomains.Oee, "global", null, json,
            BusinessSemanticsHash.OeeRuleHash(snapshot), snapshot.CalendarVersion, snapshot.TimeZoneId,
            user, note, save: true, ct);
        return View(row);
    }

    public async Task<BusinessRuleVersionView> CaptureSpcRuleVersionAsync(int chartId, string user, string? note, CancellationToken ct)
    {
        await using var db = await configFactory.CreateDbContextAsync(ct);
        var chart = await db.SpcCharts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == chartId, ct)
            ?? throw new KeyNotFoundException("SPC 控制图不存在");
        var snapshot = SpcRuleSnapshot.From(chart);
        var json = BusinessSemanticsHash.Serialize(snapshot);
        var row = await PublishRuleVersionAsync(db, BusinessRuleDomains.Spc, $"chart:{chartId}", chart.ConfigVersion,
            json, BusinessSemanticsHash.HashObject(snapshot), await CalendarVersionAsync(db, ct), oee.Zone.Id, user, note, save: true, ct);
        return View(row);
    }

    public async Task<BusinessRuleVersion> RecordTraceabilityVersionAsync(ConfigDbContext db, TraceabilityJob job,
        string user, string? note, CancellationToken ct)
    {
        var snapshot = TraceabilityRuleSnapshot.From(job);
        var json = BusinessSemanticsHash.Serialize(snapshot);
        return await PublishRuleVersionAsync(db, BusinessRuleDomains.Traceability, $"job:{job.Id}",
            (int)Math.Clamp(job.Revision, 1, int.MaxValue), json, BusinessSemanticsHash.HashObject(snapshot),
            await CalendarVersionAsync(db, ct), oee.Zone.Id, user, note, save: false, ct);
    }

    public async Task<BusinessRuleVersion> EnsureTraceabilityVersionAsync(int jobId, string user, CancellationToken ct)
    {
        await using var db = await configFactory.CreateDbContextAsync(ct);
        var job = await db.TraceabilityJobs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == jobId, ct)
            ?? throw new KeyNotFoundException("追溯任务不存在");
        var snapshot = TraceabilityRuleSnapshot.From(job);
        var json = BusinessSemanticsHash.Serialize(snapshot);
        var hash = BusinessSemanticsHash.HashObject(snapshot);
        var existing = await db.BusinessRuleVersions.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Domain == BusinessRuleDomains.Traceability && x.Scope == $"job:{jobId}" && x.Version == (int)job.Revision, ct);
        if (existing is not null && existing.DefinitionHash == hash) return existing;
        var row = await PublishRuleVersionAsync(db, BusinessRuleDomains.Traceability, $"job:{jobId}",
            (int)Math.Clamp(job.Revision, 1, int.MaxValue), json, hash, await CalendarVersionAsync(db, ct), oee.Zone.Id, user,
            "追溯任务配置快照", save: true, ct);
        return row;
    }

    private async Task<long> CalendarVersionAsync(ConfigDbContext db, CancellationToken ct)
    {
        var latest = await db.FactoryCalendarVersions.AsNoTracking()
            .OrderByDescending(x => x.Version).Select(x => (long?)x.Version).FirstOrDefaultAsync(ct) ?? 0;
        if (latest > 0) return latest;
        if (calendar is not null) return calendar.CalendarVersion;
        return await db.SiteOperationsSettings.AsNoTracking().Where(x => x.Id == SiteOperationsSettings.SingletonId)
            .Select(x => (long?)x.Revision).FirstOrDefaultAsync(ct) ?? 0;
    }

    private async Task<OeeRuleSnapshot> BuildOeeRuleSnapshotAsync(ConfigDbContext db, CancellationToken ct)
    {
        var config = await db.OeeConfigs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == 1, ct);
        var thresholds = oee.Parse(config?.ThresholdsJson);
        var lines = await db.ProductionLines.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);
        var products = await db.ProductionProducts.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);
        var reasons = await db.DowntimeReasons.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);
        var shifts = await db.ProductionShifts.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);
        var calendarVersion = await CalendarVersionAsync(db, ct);
        return new OeeRuleSnapshot(oee.Zone.Id, calendarVersion, thresholds,
            lines.Select(x => new OeeLineRuleSnapshot(x.Id, x.Name, x.AreaId, x.StateMapJson, x.StateMapStrict,
                x.StateFreshnessSec, x.CountFreshnessSec, x.CounterModulus, x.IdealCycleSec, x.RatedUnitsPerHour,
                x.TargetUnitsPerHour, x.ProductId, x.Enabled)).ToList(),
            products.Select(x => new OeeProductRuleSnapshot(x.Id, x.Name, x.IdealCycleSec, x.RatedUnitsPerHour)).ToList(),
            reasons.Select(x => new OeeReasonRuleSnapshot(x.Id, x.Code, x.Name, x.Category.ToString(), x.IsPlanned, x.Enabled)).ToList(),
            shifts.Select(x => new OeeShiftRuleSnapshot(x.Id, x.Name, x.AreaId, x.StartMinute, x.EndMinute, x.Days, x.Enabled)).ToList());
    }

    private async Task<BusinessRuleVersion> PublishRuleVersionAsync(ConfigDbContext db, string domain, string scope,
        int? explicitVersion, string definitionJson, string hash, long calendarVersion, string timeZoneId,
        string user, string? note, bool save, CancellationToken ct)
    {
        var existing = await db.BusinessRuleVersions.Where(x => x.Domain == domain && x.Scope == scope)
            .OrderByDescending(x => x.Version).ToListAsync(ct);
        var active = existing.FirstOrDefault(x => x.Status == BusinessRuleVersionStatuses.Active);
        if (active is not null && active.DefinitionHash == hash) return active;
        var version = explicitVersion is int requested && requested > 0 ? requested : (existing.FirstOrDefault()?.Version ?? 0) + 1;
        if (existing.Any(x => x.Version == version)) version = (existing.FirstOrDefault()?.Version ?? 0) + 1;
        var now = ScadaTime.NowMs();
        if (active is not null)
        {
            active.Status = BusinessRuleVersionStatuses.Superseded;
            active.EffectiveToTs = now;
        }
        var row = new BusinessRuleVersion
        {
            Domain = domain, Scope = scope, Version = version, Status = BusinessRuleVersionStatuses.Active,
            DefinitionJson = definitionJson, DefinitionHash = hash, CalendarVersion = calendarVersion,
            TimeZoneId = timeZoneId, EffectiveFromTs = now, CreatedTs = now, CreatedBy = user, Note = Truncate(note, 500)
        };
        db.BusinessRuleVersions.Add(row);
        if (save) await db.SaveChangesAsync(ct);
        return row;
    }

    private static string Truncate(string? value, int max) => string.IsNullOrWhiteSpace(value) ? "" : value.Trim().Length <= max ? value.Trim() : value.Trim()[..max];

    // ---- 历史重算与差异报告 ----

    public async Task<RecomputeRunView> RecomputeOeeAsync(OeeRecomputeRequest request, string user, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        var now = ScadaTime.NowMs();
        var to = EndpointHelpers.ParseTime(request.To, now);
        var from = EndpointHelpers.ParseTime(request.From, to - OeeService.DayMs);
        ValidateRange(from, to, OeeService.DayMs * 366);

        var candidateView = request.CandidateVersionId is long candidateId
            ? await GetVersionAsync(candidateId, ct) ?? throw new KeyNotFoundException("候选 OEE 口径版本不存在")
            : await CaptureOeeRuleVersionAsync(user, "历史重算候选口径", ct);
        if (candidateView.Domain != BusinessRuleDomains.Oee) throw new ArgumentException("候选版本不属于 OEE 口径");
        await using var db = await configFactory.CreateDbContextAsync(ct);
        var candidate = await db.BusinessRuleVersions.AsNoTracking().SingleAsync(x => x.Id == candidateView.Id, ct);
        BusinessRuleVersion baseline;
        if (request.BaselineVersionId is long baselineId)
        {
            baseline = await db.BusinessRuleVersions.AsNoTracking().SingleOrDefaultAsync(x => x.Id == baselineId, ct)
                ?? throw new KeyNotFoundException("基线 OEE 口径版本不存在");
            if (baseline.Domain != BusinessRuleDomains.Oee) throw new ArgumentException("基线版本不属于 OEE 口径");
        }
        else
        {
            baseline = await db.BusinessRuleVersions.AsNoTracking()
                .Where(x => x.Domain == BusinessRuleDomains.Oee && x.Scope == candidate.Scope && x.Version < candidate.Version)
                .OrderByDescending(x => x.Version).FirstOrDefaultAsync(ct) ?? candidate;
        }
        var beforeRules = JsonSerializer.Deserialize<OeeRuleSnapshot>(baseline.DefinitionJson, Json)
            ?? throw new ArgumentException("基线 OEE 口径版本无法解析");
        var afterRules = JsonSerializer.Deserialize<OeeRuleSnapshot>(candidate.DefinitionJson, Json)
            ?? throw new ArgumentException("候选 OEE 口径版本无法解析");
        var selectedLines = beforeRules.Lines.Concat(afterRules.Lines).Where(line =>
            (request.LineId is null || line.Id == request.LineId) && (request.AreaId is null || line.AreaId == request.AreaId))
            .Select(line => line.Id).ToHashSet();
        if (selectedLines.Count == 0) throw new ArgumentException("所选范围没有可重算的 OEE 产线");

        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var lineIds = selectedLines.ToArray();
        var events = await runtime.DowntimeEvents.AsNoTracking()
            .Where(x => lineIds.Contains(x.LineId) && x.StartTs < to && (x.EndTs == null || x.EndTs > from)).ToListAsync(ct);
        var anomalies = await runtime.OeeExcludedIntervals.AsNoTracking()
            .Where(x => lineIds.Contains(x.LineId) && x.StartTs < to && (x.EndTs == null || x.EndTs > from)).ToListAsync(ct);
        var corrections = await runtime.ProductionCountCorrections.AsNoTracking()
            .Where(x => lineIds.Contains(x.LineId) && x.PeriodFrom < to && x.PeriodTo > from
                && (x.Status == CorrectionApprovalStatuses.Approved || x.Status == "")).ToListAsync(ct);
        var rollups = await runtime.OeeRollups.AsNoTracking()
            .Where(x => lineIds.Contains(x.LineId) && x.Granularity != OeeRollup.Day && x.BucketTs >= from - OeeMath.HourMs && x.BucketTs < to)
            .ToListAsync(ct);
        var before = OeeRecomputeCalculator.Compute(beforeRules, from, to, now, selectedLines, events, anomalies, corrections, rollups);
        var after = OeeRecomputeCalculator.Compute(afterRules, from, to, now, selectedLines, events, anomalies, corrections, rollups);
        var differences = new List<RecomputeDifference>();
        AddOeeSummaryDiffs("overall", before, after, differences);
        foreach (var beforeLine in before.Lines)
        {
            var afterLine = after.Lines.FirstOrDefault(x => x.LineId == beforeLine.LineId);
            if (afterLine is not null) AddOeeLineDiffs(beforeLine, afterLine, differences);
        }
        AddOeeRuleDiffs(beforeRules, afterRules, differences);
        var inputDigest = BusinessSemanticsHash.HashObject(new
        {
            from, to, lineIds = lineIds.OrderBy(x => x).ToArray(),
            events = events.OrderBy(x => x.Id).Select(x => new { x.Id, x.LineId, x.StartTs, x.EndTs, x.ReasonId, x.State, x.Confirmed, x.RawCode }).ToList(),
            anomalies = anomalies.OrderBy(x => x.Id).Select(x => new { x.Id, x.LineId, x.StartTs, x.EndTs, x.Reason, x.RawCode }).ToList(),
            corrections = corrections.OrderBy(x => x.Id).Select(x => new { x.Id, x.LineId, x.PeriodFrom, x.PeriodTo, x.GoodDelta, x.RejectDelta, x.ScrapDelta, x.Status }).ToList(),
            rollups = rollups.OrderBy(x => x.Granularity).ThenBy(x => x.LineId).ThenBy(x => x.BucketTs)
                .Select(x => new { x.Granularity, x.BucketTs, x.LineId, x.ProductId, x.GoodCount, x.RejectCount, x.ScrapCount, x.RunMs, x.DownMs }).ToList()
        });
        var summary = $"OEE 重算 [{from},{to})：口径 v{baseline.Version}→v{candidate.Version}，{differences.Count(item => item.Before != item.After || item.BeforeText != item.AfterText)} 项差异；OEE {(before.Oee?.ToString("P2", CultureInfo.InvariantCulture) ?? "--")} → {(after.Oee?.ToString("P2", CultureInfo.InvariantCulture) ?? "--")}";
        return await SaveRunAsync(BusinessRuleDomains.Oee,
            request.LineId is int line ? $"line:{line}" : request.AreaId is int area ? $"area:{area}" : "all",
            request.AreaId, from, to, baseline, candidate, beforeRules.CalendarVersion, beforeRules.TimeZoneId,
            inputDigest, before, after, differences, summary, user, started, ct);
    }

    public async Task<RecomputeRunView> RecomputeSpcAsync(SpcRecomputeRequest request, string user, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        var now = ScadaTime.NowMs();
        var to = request.To ?? now;
        var from = request.From ?? to - 30 * OeeService.DayMs;
        ValidateRange(from, to, 366 * OeeService.DayMs);
        await using var db = await configFactory.CreateDbContextAsync(ct);
        var chart = await db.SpcCharts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == request.ChartId, ct)
            ?? throw new KeyNotFoundException("SPC 控制图不存在");
        var candidateView = request.CandidateVersionId is long cid
            ? await GetVersionAsync(cid, ct) ?? throw new KeyNotFoundException("候选 SPC 口径版本不存在")
            : await CaptureSpcRuleVersionAsync(chart.Id, user, "历史重算候选口径", ct);
        if (candidateView.Domain != BusinessRuleDomains.Spc) throw new ArgumentException("候选版本不属于 SPC 口径");
        var candidate = await db.BusinessRuleVersions.AsNoTracking().SingleAsync(x => x.Id == candidateView.Id, ct);
        BusinessRuleVersion baseline;
        if (request.BaselineVersionId is long bid)
        {
            baseline = await db.BusinessRuleVersions.AsNoTracking().SingleOrDefaultAsync(x => x.Id == bid, ct)
                ?? throw new KeyNotFoundException("基线 SPC 口径版本不存在");
            if (baseline.Domain != BusinessRuleDomains.Spc) throw new ArgumentException("基线版本不属于 SPC 口径");
        }
        else
        {
            baseline = await db.BusinessRuleVersions.AsNoTracking()
                .Where(x => x.Domain == BusinessRuleDomains.Spc && x.Scope == candidate.Scope && x.Version < candidate.Version)
                .OrderByDescending(x => x.Version).FirstOrDefaultAsync(ct) ?? candidate;
        }
        var beforeRules = JsonSerializer.Deserialize<SpcRuleSnapshot>(baseline.DefinitionJson, Json)
            ?? throw new ArgumentException("基线 SPC 口径版本无法解析");
        var afterRules = JsonSerializer.Deserialize<SpcRuleSnapshot>(candidate.DefinitionJson, Json)
            ?? throw new ArgumentException("候选 SPC 口径版本无法解析");
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var samples = await runtime.SpcSamples.AsNoTracking()
            .Where(x => x.ChartId == chart.Id && x.Revision == afterRules.Revision && x.Ts <= to)
            .OrderByDescending(x => x.Ts).Take(10_000).ToListAsync(ct);
        samples.Reverse();
        var result = SpcRecomputeCalculator.Compare(beforeRules, afterRules, samples, from, to);
        var differences = new List<RecomputeDifference>();
        foreach (var item in result.Differences)
        {
            differences.Add(new RecomputeDifference("sample", "RuleCodes", $"sample:{item.SampleId}",
                BeforeText: item.BeforeRules, AfterText: item.AfterRules,
                Detail: $"ts={item.Ts}")) ;
            if (!Same(item.BeforeCp, item.AfterCp))
                differences.Add(NumberDiff("sample", "Cp", $"sample:{item.SampleId}", item.BeforeCp, item.AfterCp));
            if (!Same(item.BeforeCpk, item.AfterCpk))
                differences.Add(NumberDiff("sample", "Cpk", $"sample:{item.SampleId}", item.BeforeCpk, item.AfterCpk));
        }
        AddSpcRuleDiffs(beforeRules, afterRules, differences);
        var beforeSummary = new { result.ChartId, SamplesEvaluated = result.SamplesEvaluated, ViolationSamples = result.BeforeViolationSamples, RuleVersion = baseline.Version };
        var afterSummary = new { result.ChartId, SamplesEvaluated = result.SamplesEvaluated, ViolationSamples = result.AfterViolationSamples, RuleVersion = candidate.Version };
        var inputDigest = BusinessSemanticsHash.HashObject(samples.Select(x => new { x.Id, x.Ts, x.Mean, x.Range, x.RuleCodes, x.Cp, x.Cpk }).ToList());
        var summary = $"SPC 重算 chart:{chart.Id} [{from},{to})：口径 v{baseline.Version}→v{candidate.Version}，样本 {result.SamplesEvaluated}，变化 {result.Differences.Count}，违例样本 {result.BeforeViolationSamples}→{result.AfterViolationSamples}";
        return await SaveRunAsync(BusinessRuleDomains.Spc, $"chart:{chart.Id}", chart.AreaId, from, to, baseline, candidate,
            await CalendarVersionAsync(db, ct), oee.Zone.Id, inputDigest, beforeSummary, afterSummary, differences, summary, user, started, ct);
    }

    public async Task<RecomputeRunView> RecomputeTraceabilityAsync(TraceabilityRecomputeRequest request, string user, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        var now = ScadaTime.NowMs();
        var to = request.To ?? now;
        var from = request.From ?? to - 30 * OeeService.DayMs;
        ValidateRange(from, to, 366 * OeeService.DayMs);
        var jobVersion = request.CandidateVersionId is long cid
            ? await GetVersionAsync(cid, ct) ?? throw new KeyNotFoundException("候选追溯口径版本不存在")
            : View(await EnsureTraceabilityVersionAsync(request.JobId, user, ct));
        if (jobVersion.Domain != BusinessRuleDomains.Traceability) throw new ArgumentException("候选版本不属于追溯口径");
        await using var db = await configFactory.CreateDbContextAsync(ct);
        var candidate = await db.BusinessRuleVersions.AsNoTracking().SingleAsync(x => x.Id == jobVersion.Id, ct);
        BusinessRuleVersion baseline;
        if (request.BaselineVersionId is long bid)
        {
            baseline = await db.BusinessRuleVersions.AsNoTracking().SingleOrDefaultAsync(x => x.Id == bid, ct)
                ?? throw new KeyNotFoundException("基线追溯口径版本不存在");
            if (baseline.Domain != BusinessRuleDomains.Traceability) throw new ArgumentException("基线版本不属于追溯口径");
        }
        else
        {
            baseline = await db.BusinessRuleVersions.AsNoTracking()
                .Where(x => x.Domain == BusinessRuleDomains.Traceability && x.Scope == candidate.Scope && x.Version < candidate.Version)
                .OrderByDescending(x => x.Version).FirstOrDefaultAsync(ct) ?? candidate;
        }
        var beforeRules = JsonSerializer.Deserialize<TraceabilityRuleSnapshot>(baseline.DefinitionJson, Json)
            ?? throw new ArgumentException("基线追溯口径版本无法解析");
        var afterRules = JsonSerializer.Deserialize<TraceabilityRuleSnapshot>(candidate.DefinitionJson, Json)
            ?? throw new ArgumentException("候选追溯口径版本无法解析");
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var records = await runtime.TraceabilityRecords.AsNoTracking()
            .Where(x => x.JobId == request.JobId && x.Ts >= from && x.Ts <= to)
            .OrderBy(x => x.Ts).ThenBy(x => x.Id).ToListAsync(ct);
        var result = TraceabilityRecomputeCalculator.Compute(beforeRules, afterRules, records, from, to);
        var differences = result.Differences.Select(item => new RecomputeDifference("record", "Outcome",
            $"record:{item.RecordId}", BeforeText: item.Before.ToString(), AfterText: item.After.ToString(),
            Detail: $"{item.Sn} ts={item.Ts}")).ToList();
        AddTraceabilityRuleDiffs(beforeRules, afterRules, differences);
        var inputDigest = BusinessSemanticsHash.HashObject(records.Select(x => new { x.Id, x.Ts, x.Outcome, x.JobRevision, x.RuleSnapshotHash, x.ValuesJson }).ToList());
        var summary = $"追溯重算 job:{request.JobId} [{from},{to})：口径 v{baseline.Version}→v{candidate.Version}，记录 {result.Summary.RecordsEvaluated}，变化 {result.Summary.ChangedRecords}，通过 {result.Summary.BeforePassed}→{result.Summary.AfterPassed}";
        var area = await ResolveJobAreaAsync(db, request.JobId, ct);
        var beforeSummary = new
        {
            result.Summary.JobId, result.Summary.RecordsEvaluated,
            Passed = result.Summary.BeforePassed, Failed = result.Summary.BeforeFailed,
            RuleVersion = baseline.Version
        };
        var afterSummary = new
        {
            result.Summary.JobId, result.Summary.RecordsEvaluated,
            Passed = result.Summary.AfterPassed, Failed = result.Summary.AfterFailed,
            RuleVersion = candidate.Version
        };
        return await SaveRunAsync(BusinessRuleDomains.Traceability, $"job:{request.JobId}", area, from, to, baseline, candidate,
            await CalendarVersionAsync(db, ct), oee.Zone.Id, inputDigest, beforeSummary, afterSummary, differences, summary, user, started, ct);
    }

    public async Task<IReadOnlyList<RecomputeRunView>> ListRecomputeRunsAsync(string? domain, int take, CancellationToken ct)
    {
        await using var db = await runtimeFactory.CreateDbContextAsync(ct);
        var query = db.BusinessRecomputeRuns.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(domain)) query = query.Where(x => x.Domain == domain);
        var rows = await query.OrderByDescending(x => x.CreatedTs).ThenByDescending(x => x.Id)
            .Take(Math.Clamp(take, 1, 200)).ToListAsync(ct);
        return rows.Select(RunView).ToList();
    }

    public async Task<RecomputeRunView?> GetRecomputeRunAsync(long id, CancellationToken ct)
    {
        await using var db = await runtimeFactory.CreateDbContextAsync(ct);
        var row = await db.BusinessRecomputeRuns.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        return row is null ? null : RunView(row);
    }

    private async Task<RecomputeRunView> SaveRunAsync<TBefore, TAfter>(string domain, string scope, int? areaId,
        long from, long to, BusinessRuleVersion baseline, BusinessRuleVersion candidate, long calendarVersion, string timeZoneId,
        string inputDigest, TBefore before, TAfter after, IReadOnlyList<RecomputeDifference> differences,
        string summary, string user, long started, CancellationToken ct)
    {
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var row = new BusinessRecomputeRun
        {
            Domain = domain, Scope = scope, AreaId = areaId, FromTs = from, ToTs = to,
            BaselineVersionId = baseline.Id, BaselineVersion = baseline.Version,
            CandidateVersionId = candidate.Id, CandidateVersion = candidate.Version,
            CalendarVersion = calendarVersion, TimeZoneId = timeZoneId, InputDigest = inputDigest,
            BeforeHash = BusinessSemanticsHash.HashObject(before), AfterHash = BusinessSemanticsHash.HashObject(after),
            BeforeJson = BusinessSemanticsHash.Serialize(before), AfterJson = BusinessSemanticsHash.Serialize(after),
            DiffJson = BusinessSemanticsHash.Serialize(differences), Summary = Truncate(summary, 1000),
            Status = "completed", CreatedBy = user, CreatedTs = ScadaTime.NowMs(),
            DurationMs = (long)Math.Round(Stopwatch.GetElapsedTime(started).TotalMilliseconds)
        };
        runtime.BusinessRecomputeRuns.Add(row);
        await runtime.SaveChangesAsync(ct);
        return RunView(row);
    }

    private static void ValidateRange(long from, long to, long maxRange)
    {
        if (to <= from) throw new ArgumentException("结束时间须晚于开始时间");
        if (to - from > maxRange) throw new ArgumentException("重算时间范围超过上限");
    }

    private static int? ResolveArea(ConfigDbContext db, int? lineId) =>
        lineId is int id ? db.ProductionLines.AsNoTracking().Where(x => x.Id == id).Select(x => (int?)x.AreaId).FirstOrDefault() : null;

    private static async Task<int?> ResolveJobAreaAsync(ConfigDbContext db, int jobId, CancellationToken ct)
    {
        var trigger = await db.TraceabilityJobs.AsNoTracking().Where(x => x.Id == jobId).Select(x => (int?)x.TriggerTagId).FirstOrDefaultAsync(ct);
        if (trigger is not int tagId) return null;
        var deviceId = await db.Tags.AsNoTracking().Where(x => x.Id == tagId).Select(x => (int?)x.DeviceId).FirstOrDefaultAsync(ct);
        return deviceId is int did ? await db.Devices.AsNoTracking().Where(x => x.Id == did).Select(x => (int?)x.AreaId).FirstOrDefaultAsync(ct) : null;
    }

    private static RecomputeDifference NumberDiff(string scope, string metric, string? key, double? before, double? after)
    {
        double? delta = before.HasValue && after.HasValue ? after - before : null;
        double? relative = delta.HasValue && before.HasValue && Math.Abs(before.Value) > 1e-12
            ? delta.Value / Math.Abs(before.Value) * 100 : null;
        return new RecomputeDifference(scope, metric, key, before, after, delta, relative);
    }

    private static bool Same(double? left, double? right) =>
        left.HasValue == right.HasValue && (!left.HasValue || Math.Abs(left.Value - right!.Value) < 1e-9);

    private static void AddOeeSummaryDiffs(string scope, OeeRecomputeSummary before, OeeRecomputeSummary after, List<RecomputeDifference> diffs)
    {
        void Add(string metric, double? left, double? right)
        {
            if (!Same(left, right)) diffs.Add(NumberDiff(scope, metric, null, left, right));
        }
        Add("availability", before.Availability, after.Availability);
        Add("performance", before.Performance, after.Performance);
        Add("quality", before.Quality, after.Quality);
        Add("oee", before.Oee, after.Oee);
        Add("plannedMs", before.PlannedMs, after.PlannedMs);
        Add("runMs", before.RunMs, after.RunMs);
        Add("downMs", before.DownMs, after.DownMs);
        Add("plannedDownMs", before.PlannedDownMs, after.PlannedDownMs);
        Add("faultMs", before.FaultMs, after.FaultMs);
        Add("setupMs", before.SetupMs, after.SetupMs);
        Add("excludedMs", before.ExcludedMs, after.ExcludedMs);
        Add("good", before.Good, after.Good);
        Add("reject", before.Reject, after.Reject);
        Add("scrap", before.Scrap, after.Scrap);
        Add("faultCount", before.FaultCount, after.FaultCount);
    }

    private static void AddOeeLineDiffs(OeeRecomputeLineSummary before, OeeRecomputeLineSummary after, List<RecomputeDifference> diffs)
    {
        var scope = $"line:{before.LineId}";
        void Add(string metric, double? left, double? right)
        {
            if (!Same(left, right)) diffs.Add(NumberDiff(scope, metric, null, left, right));
        }
        Add("availability", before.Availability, after.Availability);
        Add("performance", before.Performance, after.Performance);
        Add("quality", before.Quality, after.Quality);
        Add("oee", before.Oee, after.Oee);
        Add("plannedMs", before.PlannedMs, after.PlannedMs);
        Add("runMs", before.RunMs, after.RunMs);
        Add("downMs", before.DownMs, after.DownMs);
        Add("plannedDownMs", before.PlannedDownMs, after.PlannedDownMs);
        Add("good", before.Good, after.Good);
    }

    private static void AddOeeRuleDiffs(OeeRuleSnapshot before, OeeRuleSnapshot after, List<RecomputeDifference> diffs)
    {
        if (before.TimeZoneId != after.TimeZoneId)
            diffs.Add(new RecomputeDifference("rule", "TimeZoneId", BeforeText: before.TimeZoneId, AfterText: after.TimeZoneId));
        if (before.CalendarVersion != after.CalendarVersion)
            diffs.Add(NumberDiff("rule", "CalendarVersion", null, before.CalendarVersion, after.CalendarVersion));
        void Threshold(string metric, double? left, double? right)
        {
            if (!Same(left, right)) diffs.Add(NumberDiff("rule", $"thresholds.{metric}", null, left, right));
        }
        Threshold("targetAvailability", before.Thresholds.TargetAvailability, after.Thresholds.TargetAvailability);
        Threshold("targetPerformance", before.Thresholds.TargetPerformance, after.Thresholds.TargetPerformance);
        Threshold("targetQuality", before.Thresholds.TargetQuality, after.Thresholds.TargetQuality);
        Threshold("targetOee", before.Thresholds.TargetOee, after.Thresholds.TargetOee);
        Threshold("topN", before.Thresholds.TopN, after.Thresholds.TopN);
        Threshold("microStopMaxSec", before.Thresholds.MicroStopMaxSec, after.Thresholds.MicroStopMaxSec);
        if (before.Thresholds.ClampPerformance != after.Thresholds.ClampPerformance)
            diffs.Add(new RecomputeDifference("rule", "thresholds.clampPerformance", BeforeText: before.Thresholds.ClampPerformance.ToString(), AfterText: after.Thresholds.ClampPerformance.ToString()));
        foreach (var left in before.Reasons)
        {
            var right = after.Reasons.FirstOrDefault(x => x.Id == left.Id);
            if (right is null) { diffs.Add(new RecomputeDifference("rule", "reason.removed", $"reason:{left.Id}", Detail: left.Code)); continue; }
            if (left.IsPlanned != right.IsPlanned)
                diffs.Add(new RecomputeDifference("rule", "reason.isPlanned", $"reason:{left.Id}", Before: left.IsPlanned ? 1 : 0, After: right.IsPlanned ? 1 : 0, Detail: left.Code));
            if (left.Category != right.Category)
                diffs.Add(new RecomputeDifference("rule", "reason.category", $"reason:{left.Id}", BeforeText: left.Category, AfterText: right.Category));
        }
        foreach (var right in after.Reasons.Where(x => before.Reasons.All(y => y.Id != x.Id)))
            diffs.Add(new RecomputeDifference("rule", "reason.added", $"reason:{right.Id}", Detail: right.Code));
        foreach (var left in before.Shifts)
        {
            var right = after.Shifts.FirstOrDefault(x => x.Id == left.Id);
            if (right is null) { diffs.Add(new RecomputeDifference("rule", "shift.removed", $"shift:{left.Id}", Detail: left.Name)); continue; }
            if (left.StartMinute != right.StartMinute || left.EndMinute != right.EndMinute || left.Days != right.Days || left.Enabled != right.Enabled)
                diffs.Add(new RecomputeDifference("rule", "shift.window", $"shift:{left.Id}",
                    BeforeText: $"{left.StartMinute}-{left.EndMinute}/{left.Days}/{left.Enabled}",
                    AfterText: $"{right.StartMinute}-{right.EndMinute}/{right.Days}/{right.Enabled}", Detail: left.Name));
        }
        foreach (var right in after.Shifts.Where(x => before.Shifts.All(y => y.Id != x.Id)))
            diffs.Add(new RecomputeDifference("rule", "shift.added", $"shift:{right.Id}", Detail: right.Name));
        foreach (var left in before.Lines)
        {
            var right = after.Lines.FirstOrDefault(x => x.Id == left.Id);
            if (right is null)
            {
                diffs.Add(new RecomputeDifference("rule", "line.removed", $"line:{left.Id}", Detail: left.Name));
                continue;
            }
            if (left.StateMapStrict != right.StateMapStrict || left.StateMapJson != right.StateMapJson)
                diffs.Add(new RecomputeDifference("rule", "line.stateMap", $"line:{left.Id}",
                    BeforeText: $"{left.StateMapJson}/{left.StateMapStrict}", AfterText: $"{right.StateMapJson}/{right.StateMapStrict}", Detail: left.Name));
            if (!Same(left.IdealCycleSec, right.IdealCycleSec) || !Same(left.RatedUnitsPerHour, right.RatedUnitsPerHour)
                || !Same(left.TargetUnitsPerHour, right.TargetUnitsPerHour))
                diffs.Add(new RecomputeDifference("rule", "line.rate", $"line:{left.Id}",
                    BeforeText: $"{left.IdealCycleSec}/{left.RatedUnitsPerHour}/{left.TargetUnitsPerHour}",
                    AfterText: $"{right.IdealCycleSec}/{right.RatedUnitsPerHour}/{right.TargetUnitsPerHour}", Detail: left.Name));
            if (left.Enabled != right.Enabled)
                diffs.Add(new RecomputeDifference("rule", "line.enabled", $"line:{left.Id}",
                    Before: left.Enabled ? 1 : 0, After: right.Enabled ? 1 : 0, Detail: left.Name));
        }
        foreach (var right in after.Lines.Where(x => before.Lines.All(y => y.Id != x.Id)))
            diffs.Add(new RecomputeDifference("rule", "line.added", $"line:{right.Id}", Detail: right.Name));
        foreach (var left in before.Products)
        {
            var right = after.Products.FirstOrDefault(x => x.Id == left.Id);
            if (right is null)
            {
                diffs.Add(new RecomputeDifference("rule", "product.removed", $"product:{left.Id}", Detail: left.Name));
                continue;
            }
            if (!Same(left.IdealCycleSec, right.IdealCycleSec) || !Same(left.RatedUnitsPerHour, right.RatedUnitsPerHour))
                diffs.Add(new RecomputeDifference("rule", "product.rate", $"product:{left.Id}",
                    BeforeText: $"{left.IdealCycleSec}/{left.RatedUnitsPerHour}", AfterText: $"{right.IdealCycleSec}/{right.RatedUnitsPerHour}", Detail: left.Name));
        }
        foreach (var right in after.Products.Where(x => before.Products.All(y => y.Id != x.Id)))
            diffs.Add(new RecomputeDifference("rule", "product.added", $"product:{right.Id}", Detail: right.Name));
    }

    private static void AddSpcRuleDiffs(SpcRuleSnapshot before, SpcRuleSnapshot after, List<RecomputeDifference> diffs)
    {
        void Flags(string name, bool left, bool right)
        {
            if (left != right) diffs.Add(new RecomputeDifference("rule", name, Before: left ? 1 : 0, After: right ? 1 : 0));
        }
        Flags("ruleBeyond3Sigma", before.RuleBeyond3Sigma, after.RuleBeyond3Sigma);
        Flags("ruleTwoOfThreeBeyond2Sigma", before.RuleTwoOfThreeBeyond2Sigma, after.RuleTwoOfThreeBeyond2Sigma);
        Flags("ruleFourOfFiveBeyond1Sigma", before.RuleFourOfFiveBeyond1Sigma, after.RuleFourOfFiveBeyond1Sigma);
        Flags("ruleEightOnOneSide", before.RuleEightOnOneSide, after.RuleEightOnOneSide);
        Flags("ruleRangeBeyondLimit", before.RuleRangeBeyondLimit, after.RuleRangeBeyondLimit);
        if (!Same(before.CenterLine, after.CenterLine)) diffs.Add(NumberDiff("rule", "centerLine", null, before.CenterLine, after.CenterLine));
        if (!Same(before.UpperControlLimit, after.UpperControlLimit)) diffs.Add(NumberDiff("rule", "upperControlLimit", null, before.UpperControlLimit, after.UpperControlLimit));
        if (!Same(before.LowerControlLimit, after.LowerControlLimit)) diffs.Add(NumberDiff("rule", "lowerControlLimit", null, before.LowerControlLimit, after.LowerControlLimit));
        if (!Same(before.SpecUpperLimit, after.SpecUpperLimit)) diffs.Add(NumberDiff("rule", "specUpperLimit", null, before.SpecUpperLimit, after.SpecUpperLimit));
        if (!Same(before.SpecLowerLimit, after.SpecLowerLimit)) diffs.Add(NumberDiff("rule", "specLowerLimit", null, before.SpecLowerLimit, after.SpecLowerLimit));
        if (before.SubgroupSize != after.SubgroupSize) diffs.Add(NumberDiff("rule", "subgroupSize", null, before.SubgroupSize, after.SubgroupSize));
        if (before.BaselineSubgroups != after.BaselineSubgroups) diffs.Add(NumberDiff("rule", "baselineSubgroups", null, before.BaselineSubgroups, after.BaselineSubgroups));
        if (before.AutoLimits != after.AutoLimits)
            diffs.Add(new RecomputeDifference("rule", "autoLimits", Before: before.AutoLimits ? 1 : 0, After: after.AutoLimits ? 1 : 0));
        if (before.ChartType != after.ChartType)
            diffs.Add(new RecomputeDifference("rule", "chartType", BeforeText: before.ChartType.ToString(), AfterText: after.ChartType.ToString()));
    }

    private static void AddTraceabilityRuleDiffs(TraceabilityRuleSnapshot before, TraceabilityRuleSnapshot after, List<RecomputeDifference> diffs)
    {
        foreach (var left in before.Fields)
        {
            var right = after.Fields.FirstOrDefault(x => x.TagId == left.TagId || string.Equals(x.Name, left.Name, StringComparison.OrdinalIgnoreCase));
            if (right is null) { diffs.Add(new RecomputeDifference("rule", "field.removed", $"field:{left.TagId}", Detail: left.Name)); continue; }
            if (!Same(left.PassValue, right.PassValue) || !Same(left.FailValue, right.FailValue))
                diffs.Add(new RecomputeDifference("rule", "field.outcomeMapping", $"field:{left.TagId}",
                    BeforeText: $"{left.PassValue}/{left.FailValue}", AfterText: $"{right.PassValue}/{right.FailValue}", Detail: left.Name));
        }
        foreach (var right in after.Fields.Where(x => before.Fields.All(y => y.TagId != x.TagId && !string.Equals(y.Name, x.Name, StringComparison.OrdinalIgnoreCase))))
            diffs.Add(new RecomputeDifference("rule", "field.added", $"field:{right.TagId}", Detail: right.Name));
    }
}
