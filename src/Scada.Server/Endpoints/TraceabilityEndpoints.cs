using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Interfaces;
using Scada.Core.Security;
using Scada.Data;
using Scada.Data.Infrastructure;
using Scada.Core.Protocols;
using Scada.Engine.Traceability;
using Scada.Server.Auth;

namespace Scada.Server.Endpoints;

public sealed record TraceabilityJobRequest(string Name, bool Enabled, int TriggerTagId, TraceabilitySnSource SnSource,
    TraceabilitySnFormat SnFormat, List<int>? SnTagIds, List<TraceabilityField>? Fields, int ScanExpirySeconds = 300, long Revision = 0,
    TraceabilityScannerOptions? Scanner = null, bool DuplicateCheckEnabled = false, int DuplicateCheckWindowDays = 10, bool AllowSimulated = false);
public sealed record TraceabilityScanRequest(string Sn, TraceabilityRunKind RunKind = TraceabilityRunKind.Normal, long? OriginalRecordId = null);
public sealed record TraceabilityJobResponse(int Id, string Name, bool Enabled, int TriggerTagId, TraceabilitySnSource SnSource,
    TraceabilitySnFormat SnFormat, IReadOnlyList<int> SnTagIds, IReadOnlyList<TraceabilityField> Fields, int ScanExpirySeconds,
    bool DuplicateCheckEnabled, long Revision, bool CanConfigure, bool CanScan, TraceabilityStatus Status, TraceabilityScannerOptions Scanner, TraceabilityScannerStatus ScannerStatus, int DuplicateCheckWindowDays, string? Warning, bool AllowSimulated = false);
/// <summary>A persisted capture with its original inspection outcome and independent PLC acknowledgement.</summary>
public sealed record TraceabilityRecordResponse(long Id, int JobId, string JobName, string Sn, DateTimeOffset CapturedAt,
    long? SampledAt, bool Acknowledged, TraceabilityOutcome Outcome, IReadOnlyList<TraceabilityValue> Values, bool Simulated = false,
    long JobRevision = 0, TraceabilitySnSource? SnSource = null, TraceabilityRunKind RunKind = TraceabilityRunKind.Normal,
    long? OriginalRecordId = null, int OccurrenceCount = 1);
public sealed record TraceabilityAttemptResponse(Guid Id, int JobId, string JobName, int AreaId, int? DeviceId, string? Sn,
    DateTimeOffset StartedAt, DateTimeOffset? ClosedAt, int Reply, bool Acknowledged, TraceabilityFailureKind FailureKind,
    bool AwaitingPlc, long? DuplicateOfRecordId, int? WindowDays, string? Error);
public sealed record TraceabilityJobVersionResponse(int JobId, long Revision, DateTimeOffset CreatedAt, string CreatedBy,
    JsonElement Snapshot);
public sealed record TraceabilityManualRecordRequest(string Sn, int JobId, long Ts, IReadOnlyList<TraceabilityValue>? Values,
    TraceabilityOutcome Outcome = TraceabilityOutcome.NotEvaluated, string Source = "Manual", string Reason = "",
    long? OriginalRecordId = null, Guid? AttemptId = null);
public sealed record TraceabilityManualRecordResponse(long Id, long? OriginalRecordId, Guid? AttemptId, int JobId, string JobName,
    string Sn, DateTimeOffset CapturedAt, TraceabilityOutcome Outcome, IReadOnlyList<TraceabilityValue> Values, string Source,
    string Reason, string OperatorUserId, string Operator, DateTimeOffset CreatedAt);
public sealed record TraceabilityAttemptPageResponse(int Total, int Page, int PageSize, IReadOnlyList<TraceabilityAttemptResponse> Items);
public sealed record TraceabilityManualRecordPageResponse(int Total, int Page, int PageSize, IReadOnlyList<TraceabilityManualRecordResponse> Items);
public sealed record TraceabilityPendingScanResponse(int JobId, string JobName, int AreaId, string Sn, DateTimeOffset ExpiresAt,
    TraceabilityRunKind RunKind, long? OriginalRecordId, string TriggerTagName);

public static class TraceabilityEndpoints
{
    public static void MapTraceabilityEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/traceability").RequireAuthorization().AddEndpointFilter<AuditFailuresFilter>();
        group.MapGet("/jobs", async (HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, TraceabilityService service, TraceabilityScannerHost scanners, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            await using var db = await factory.CreateDbContextAsync(ct);
            var jobs = await db.TraceabilityJobs.AsNoTracking().OrderBy(job => job.Name).ToListAsync(ct);
            return TypedResults.Ok(jobs.Where(job => access.CanTag(Permission.View, job.TriggerTagId)).Select(job => View(job, service, scanners, access)).ToList());
        });
        group.MapGet("/pending-scans", async Task<IResult> (HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var now = ScadaTime.NowMs();
            var rows = await runtime.TraceabilityPendingScans.AsNoTracking().Where(row => row.ExpiresTs > now).ToListAsync(ct);
            if (rows.Count == 0) return TypedResults.Ok(Array.Empty<TraceabilityPendingScanResponse>());
            var jobs = await db.TraceabilityJobs.AsNoTracking().ToDictionaryAsync(job => job.Id, ct);
            var tags = await db.Tags.AsNoTracking().ToDictionaryAsync(tag => tag.Id, ct);
            var devices = await db.Devices.AsNoTracking().ToDictionaryAsync(device => device.Id, ct);
            var result = new List<TraceabilityPendingScanResponse>();
            foreach (var row in rows)
            {
                if (!jobs.TryGetValue(row.JobId, out var job)) continue;
                if (!tags.TryGetValue(job.TriggerTagId, out var trigger) || trigger.DeviceId is not int deviceId
                    || !devices.TryGetValue(deviceId, out var device) || !access.Has(Permission.View, device.AreaId)) continue;
                result.Add(new(row.JobId, job.Name, device.AreaId, row.Sn, DateTimeOffset.FromUnixTimeMilliseconds(row.ExpiresTs),
                    row.RunKind, row.OriginalRecordId, trigger.Name));
            }
            return TypedResults.Ok(result);
        }).Produces<IReadOnlyList<TraceabilityPendingScanResponse>>();
        group.MapPost("/jobs", (TraceabilityJobRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, TraceabilityService service, TraceabilityScannerHost scanners, IConfiguredSerialProfiles serialProfiles, CancellationToken ct)
            => SaveAsync(null, request, http, factory, runtimeFactory, service, scanners, serialProfiles, ct)).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();
        group.MapPut("/jobs/{id:int}", (int id, TraceabilityJobRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, TraceabilityService service, TraceabilityScannerHost scanners, IConfiguredSerialProfiles serialProfiles, CancellationToken ct)
            => SaveAsync(id, request, http, factory, runtimeFactory, service, scanners, serialProfiles, ct)).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();
        group.MapPost("/jobs/{id:int}/scan", async Task<IResult> (int id, TraceabilityScanRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, TraceabilityService service, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var job = await db.TraceabilityJobs.AsNoTracking().SingleOrDefaultAsync(job => job.Id == id, ct);
            if (job is null) return TypedResults.NotFound();
            if (!(await http.GetAccessAsync()).CanTag(Permission.Control, job.TriggerTagId)) return await Audit.ForbidAsync(http, "绑定追溯序列号", "需要控制权限", "TraceabilityJob", id);
            try
            {
                var status = await service.ScanAsync(id, request.Sn, request.RunKind, request.OriginalRecordId, ct);
                runtime.OperationLogs.Add(Audit.Change(http, "绑定追溯序列号", "TraceabilityJob", id, null,
                    new { status.PendingSn, status.ScanExpiresTs, status.RunKind, status.OriginalRecordId }));
                await db.SaveChangesAsync(ct);
                await runtime.SaveChangesAsync(ct);
                return TypedResults.Ok(status);
            }
            catch (InvalidOperationException ex) { return TypedResults.Conflict(new { message = ex.Message }); }
        }).RequireAuthorization(AccessPolicies.Control).RequireControlSession();
        group.MapDelete("/jobs/{id:int}/scan", async Task<IResult> (int id, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, TraceabilityService service, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var job = await db.TraceabilityJobs.AsNoTracking().SingleOrDefaultAsync(job => job.Id == id, ct);
            if (job is null) return TypedResults.NotFound();
            if (!(await http.GetAccessAsync()).CanTag(Permission.Control, job.TriggerTagId)) return await Audit.ForbidAsync(http, "清除追溯序列号", "需要控制权限", "TraceabilityJob", id);
            await service.ClearScanAsync(id, ct);
            runtime.OperationLogs.Add(Audit.Change(http, "清除追溯序列号", "TraceabilityJob", id, null, null));
            await db.SaveChangesAsync(ct);
            await runtime.SaveChangesAsync(ct);
            return TypedResults.NoContent();
        }).RequireAuthorization(AccessPolicies.Control).RequireControlSession();
        group.MapGet("/records", async Task<IResult> (string? sn, int? jobId, long? from, long? to, int? page, int? pageSize, TraceabilityOutcome? outcome,
            bool? includeSimulated, bool? duplicateOnly, bool? repeatedOnly,
            HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            if (sn?.Length > 200 || from > to) return TypedResults.BadRequest(new { message = "序列号或时间范围无效。" });
            if (outcome.HasValue && !Enum.IsDefined(outcome.Value)) return TypedResults.BadRequest(new { message = "检验结果无效。" });
            var access = await http.GetAccessAsync();
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var areas = (await db.Areas.AsNoTracking().ToListAsync(ct)).Where(area => access.Has(Permission.View, area.Id)).Select(area => area.Id).ToArray();
            var query = runtime.TraceabilityRecords.AsNoTracking().Where(record => areas.Contains(record.AreaId));
            if (!string.IsNullOrWhiteSpace(sn)) query = query.Where(record => record.Sn == sn.Trim());
            if (jobId is int id) query = query.Where(record => record.JobId == id);
            if (from is long start) query = query.Where(record => record.Ts >= start);
            if (to is long end) query = query.Where(record => record.Ts <= end);
            if (outcome is { } inspectionOutcome) query = query.Where(record => record.Outcome == inspectionOutcome);
            if (includeSimulated != true) query = query.Where(record => !record.Simulated);
            if (duplicateOnly == true || repeatedOnly == true)
            {
                var repeated = query.GroupBy(record => new { record.Sn, record.JobId }).Where(group => group.Count() > 1)
                    .Select(group => new { group.Key.Sn, group.Key.JobId });
                query = query.Where(record => repeated.Any(key => key.Sn == record.Sn && key.JobId == record.JobId));
            }
            var currentPage = Math.Clamp(page ?? 1, 1, 100000);
            var size = Math.Clamp(pageSize ?? 50, 1, 200);
            var total = await query.CountAsync(ct);
            var records = await query.OrderByDescending(record => record.Ts).ThenByDescending(record => record.Id).Skip((currentPage - 1) * size).Take(size).ToListAsync(ct);
            var pageSns = records.Select(record => record.Sn).Distinct().ToList();
            var pageJobs = records.Select(record => record.JobId).Distinct().ToList();
            var counts = await runtime.TraceabilityRecords.AsNoTracking()
                .Where(record => areas.Contains(record.AreaId) && pageSns.Contains(record.Sn) && pageJobs.Contains(record.JobId))
                .GroupBy(record => new { record.Sn, record.JobId })
                .Select(group => new { group.Key.Sn, group.Key.JobId, Count = group.Count() })
                .ToListAsync(ct);
            var countMap = counts.ToDictionary(item => (item.Sn, item.JobId), item => item.Count);
            return TypedResults.Ok(new { total, page = currentPage, pageSize = size,
                items = records.Select(record => RecordView(record, countMap.GetValueOrDefault((record.Sn, record.JobId), 1))).ToList() });
        }).WithName("GetTraceabilityRecords")
            .WithSummary("Query permitted captures by SN, time, job and saved inspection outcome.");

        group.MapGet("/attempts", async Task<IResult> (string? sn, int? jobId, int? deviceId, long? from, long? to, TraceabilityFailureKind? kind,
            Guid? attemptId, bool? pendingOnly, int? page, int? pageSize,
            HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            if (sn?.Length > 200 || from > to) return TypedResults.BadRequest(new { message = "序列号或时间范围无效。" });
            if (kind.HasValue && !Enum.IsDefined(kind.Value)) return TypedResults.BadRequest(new { message = "采集异常原因无效。" });
            var access = await http.GetAccessAsync();
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var areas = (await db.Areas.AsNoTracking().ToListAsync(ct)).Where(area => access.Has(Permission.View, area.Id)).Select(area => area.Id).ToArray();
            var query = runtime.TraceabilityAttempts.AsNoTracking().Where(attempt => areas.Contains(attempt.AreaId));
            if (attemptId is Guid attemptGuid) query = query.Where(attempt => attempt.Id == attemptGuid);
            if (!string.IsNullOrWhiteSpace(sn)) query = query.Where(attempt => attempt.Sn == sn.Trim());
            if (jobId is int id) query = query.Where(attempt => attempt.JobId == id);
            if (deviceId is int device) query = query.Where(attempt => attempt.DeviceId == device);
            if (from is long start) query = query.Where(attempt => attempt.StartedTs >= start);
            if (to is long end) query = query.Where(attempt => attempt.StartedTs <= end);
            if (kind == TraceabilityFailureKind.AwaitingPlc)
                query = query.Where(attempt => attempt.Reply == 0 && attempt.ClosedTs == null);
            else if (kind is { } failureKind)
                query = query.Where(attempt => attempt.FailureKind == failureKind);
            query = pendingOnly == true
                ? query.Where(attempt => attempt.Reply == 0 && attempt.ClosedTs == null)
                : query.Where(attempt => attempt.Reply != 2 || attempt.Error != null);
            var currentPage = Math.Clamp(page ?? 1, 1, 100000);
            var size = Math.Clamp(pageSize ?? 50, 1, 200);
            var total = await query.CountAsync(ct);
            var attempts = await query.OrderByDescending(attempt => attempt.StartedTs).ThenBy(attempt => attempt.Id)
                .Skip((currentPage - 1) * size).Take(size).ToListAsync(ct);
            return TypedResults.Ok(new TraceabilityAttemptPageResponse(total, currentPage, size, attempts.Select(AttemptView).ToList()));
        }).WithName("GetTraceabilityAttempts")
            .WithSummary("Query failed capture attempts and PLC-pending attempts without a stored record.")
            .Produces<TraceabilityAttemptPageResponse>();

        group.MapGet("/jobs/{id:int}/versions", async Task<IResult> (int id, HttpContext http,
            IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var job = await db.TraceabilityJobs.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, ct);
            if (job is null) return TypedResults.NotFound();
            var access = await http.GetAccessAsync();
            if (!access.CanTag(Permission.Configure, job.TriggerTagId))
                return await Audit.ForbidAsync(http, "查看追溯配置版本", "需要配置权限", "TraceabilityJob", id);
            var versions = await db.TraceabilityJobVersions.AsNoTracking().Where(row => row.JobId == id)
                .OrderByDescending(row => row.Revision).ToListAsync(ct);
            return TypedResults.Ok(versions.Select(row => new TraceabilityJobVersionResponse(row.JobId, row.Revision,
                DateTimeOffset.FromUnixTimeMilliseconds(row.CreatedTs), row.CreatedBy,
                JsonSerializer.Deserialize<JsonElement>(row.SnapshotJson))).ToList());
        }).RequireAuthorization(AccessPolicies.Configure).Produces<IReadOnlyList<TraceabilityJobVersionResponse>>();

        group.MapGet("/sn/{sn}/history", async Task<IResult> (string sn, long? from, long? to, long? beforeTs,
            string? beforeType, string? beforeEventKey, int? limit, HttpContext http,
            IDbContextFactory<ConfigDbContext> factory, TraceabilityHistoryService history, CancellationToken ct) =>
        {
            if (sn.Length is < 1 or > 200 || from > to)
                return TypedResults.BadRequest(new { message = "序列号或时间范围无效。" });
            if (beforeType?.Length > 50 || beforeEventKey?.Length > 100 || limit is < 1 or > TraceabilityHistoryService.MaxPageSize)
                return TypedResults.BadRequest(new { message = "履历分页参数无效。" });
            var access = await http.GetAccessAsync();
            await using var db = await factory.CreateDbContextAsync(ct);
            var areas = (await db.Areas.AsNoTracking().ToListAsync(ct))
                .Where(area => access.Has(Permission.View, area.Id)).Select(area => area.Id).ToArray();
            return TypedResults.Ok(await history.GetAsync(sn, from, to, areas, ct, beforeTs, beforeType, beforeEventKey, limit));
        }).WithName("GetTraceabilityHistory")
            .WithSummary("Build a product history for one SN from captures, failures, inspections and dispositions.")
            .Produces<TraceabilityHistoryResponse>();

        group.MapPost("/manual-records", async Task<IResult> (TraceabilityManualRecordRequest request, HttpContext http,
            IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            if (ValidateManual(request) is { } message) return TypedResults.BadRequest(new { message });
            var access = await http.GetAccessAsync();
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var job = await db.TraceabilityJobs.AsNoTracking().SingleOrDefaultAsync(row => row.Id == request.JobId, ct);
            if (job is null) return TypedResults.NotFound();
            if (!access.CanTag(Permission.Control, job.TriggerTagId))
                return await Audit.ForbidAsync(http, "人工补录追溯记录", "需要控制权限", "TraceabilityJob", request.JobId);
            var sn = request.Sn.Trim();
            if (request.OriginalRecordId is long originalId)
            {
                var original = await runtime.TraceabilityRecords.AsNoTracking().SingleOrDefaultAsync(row => row.Id == originalId, ct);
                if (original is null || original.Sn != sn)
                    return TypedResults.BadRequest(new { message = "补录关联的原始记录不存在或 SN 不匹配。" });
            }
            if (request.AttemptId is Guid attemptId)
            {
                var attempt = await runtime.TraceabilityAttempts.AsNoTracking().SingleOrDefaultAsync(row => row.Id == attemptId, ct);
                if (attempt is null || attempt.JobId != request.JobId || attempt.Sn is not null && attempt.Sn != sn)
                    return TypedResults.BadRequest(new { message = "补录关联的采集尝试不存在或与任务/SN 不匹配。" });
            }
            var row = new TraceabilityManualRecord
            {
                OriginalRecordId = request.OriginalRecordId, AttemptId = request.AttemptId, JobId = job.Id, AreaId = jobArea(job, db),
                JobName = job.Name, Sn = sn, Ts = request.Ts,
                ValuesJson = JsonSerializer.Serialize(request.Values, TraceabilityService.Json), Outcome = request.Outcome,
                Source = request.Source, Reason = request.Reason.Trim(),
                OperatorUserId = http.User.GetUserId()?.ToString() ?? "",
                Operator = http.User.GetUserName(), CreatedTs = ScadaTime.NowMs()
            };
            runtime.TraceabilityManualRecords.Add(row);
            await runtime.SaveChangesAsync(ct);
            runtime.OperationLogs.Add(Audit.Change(http, "人工补录追溯记录", "TraceabilityManualRecord", row.Id, null,
                new { row.Sn, row.JobId, row.Reason, row.Source }));
            await runtime.SaveChangesAsync(ct);
            return TypedResults.Created($"/api/traceability/manual-records/{row.Id}", ManualView(row));
        }).RequireAuthorization(AccessPolicies.Control).MarkConfigurationWrite().Produces<TraceabilityManualRecordResponse>();

        group.MapGet("/manual-records", async Task<IResult> (string? sn, int? jobId, long? from, long? to, int? page, int? pageSize,
            HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            if (sn?.Length > 200 || from > to) return TypedResults.BadRequest(new { message = "序列号或时间范围无效。" });
            var access = await http.GetAccessAsync();
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var areas = (await db.Areas.AsNoTracking().ToListAsync(ct))
                .Where(area => access.Has(Permission.View, area.Id)).Select(area => area.Id).ToArray();
            var query = runtime.TraceabilityManualRecords.AsNoTracking().Where(row => areas.Contains(row.AreaId));
            if (!string.IsNullOrWhiteSpace(sn)) query = query.Where(row => row.Sn == sn.Trim());
            if (jobId is int id) query = query.Where(row => row.JobId == id);
            if (from is long start) query = query.Where(row => row.Ts >= start);
            if (to is long end) query = query.Where(row => row.Ts <= end);
            var currentPage = Math.Clamp(page ?? 1, 1, 100000);
            var size = Math.Clamp(pageSize ?? 50, 1, 200);
            var total = await query.CountAsync(ct);
            var rows = await query.OrderByDescending(row => row.Ts).ThenByDescending(row => row.Id)
                .Skip((currentPage - 1) * size).Take(size).ToListAsync(ct);
            return TypedResults.Ok(new TraceabilityManualRecordPageResponse(total, currentPage, size, rows.Select(ManualView).ToList()));
        }).WithName("GetTraceabilityManualRecords")
            .WithSummary("Query manual traceability records, which never overwrite automatic captures.")
            .Produces<TraceabilityManualRecordPageResponse>();
    }

    private static int jobArea(TraceabilityJob job, ConfigDbContext db)
    {
        var deviceId = db.Tags.AsNoTracking().Where(row => row.Id == job.TriggerTagId)
            .Select(row => (int?)row.DeviceId).FirstOrDefault();
        if (deviceId is not int id) return Area.DefaultId;
        return db.Devices.AsNoTracking().Where(row => row.Id == id)
            .Select(row => (int?)row.AreaId).FirstOrDefault() ?? Area.DefaultId;
    }

    private static string? ValidateManual(TraceabilityManualRecordRequest request)
    {
        var sn = request.Sn?.Trim() ?? "";
        if (sn.Length is < 1 or > 200) return "SN 长度须为 1～200 个字符。";
        if (request.Reason is null || request.Reason.Trim().Length is < 1 or > 500) return "补录原因必填，且不超过 500 个字符。";
        if (request.Source is not ("Manual" or "Import" or "DeviceRecovery")) return "补录来源无效。";
        if (!Enum.IsDefined(request.Outcome)) return "补录判定结果无效。";
        if (request.Values is null || request.Values.Count is < 1 or > 64) return "补录至少需要 1～64 个采集值。";
        if (request.Values.Any(value => value is null || string.IsNullOrWhiteSpace(value.Name) || value.Name.Length > 100
            || value.TagId <= 0 || !double.IsFinite(value.Value))) return "补录采集值无效。";
        return request.Ts <= 0 ? "补录时间无效。" : null;
    }

    private static TraceabilityManualRecordResponse ManualView(TraceabilityManualRecord row) => new(row.Id, row.OriginalRecordId,
        row.AttemptId, row.JobId, row.JobName, row.Sn, DateTimeOffset.FromUnixTimeMilliseconds(row.Ts), row.Outcome,
        JsonSerializer.Deserialize<List<TraceabilityValue>>(row.ValuesJson, TraceabilityService.Json) ?? [], row.Source,
        row.Reason, row.OperatorUserId, row.Operator, DateTimeOffset.FromUnixTimeMilliseconds(row.CreatedTs));

    private static async Task<IResult> SaveAsync(int? id, TraceabilityJobRequest request, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, TraceabilityService service, TraceabilityScannerHost scanners, IConfiguredSerialProfiles serialProfiles, CancellationToken ct)
    {
        if (request.SnTagIds is null || request.Fields is null || request.Fields.Any(field => field is null))
            return TypedResults.BadRequest(new { message = "请选择 SN 寄存器并至少配置一个采集字段" });
        return await service.ExclusiveAsync<IResult>(async () =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var access = await http.GetAccessAsync();
            var job = id is int existingId ? await db.TraceabilityJobs.SingleOrDefaultAsync(job => job.Id == existingId, ct) : new TraceabilityJob();
            if (job is null) return TypedResults.NotFound();
            if (id.HasValue && !access.CanTag(Permission.Configure, job.TriggerTagId)) return await Audit.ForbidAsync(http, "配置追溯任务", "无权配置该追溯任务", "TraceabilityJob", id);
            if (!access.CanTag(Permission.Configure, request.TriggerTagId) || !access.CanTag(Permission.Control, request.TriggerTagId))
                return await Audit.ForbidAsync(http, "配置追溯任务", "触发测点需要配置权限和控制权限", "Tag", request.TriggerTagId);
            if (id.HasValue && job.Revision != request.Revision) return TypedResults.Conflict(new { message = "配置已变化，请重新加载后再保存。" });
            if (id.HasValue && await runtime.TraceabilityAttempts.AnyAsync(attempt => attempt.JobId == job.Id && attempt.ClosedTs == null, ct))
                return TypedResults.Conflict(new { message = "有一次采集正在等待确认，不能更改其配置。" });
            job.Name = request.Name?.Trim() ?? ""; job.Enabled = request.Enabled; job.TriggerTagId = request.TriggerTagId;
            job.SnSource = request.SnSource; job.SnFormat = request.SnFormat; job.ScanExpirySeconds = request.ScanExpirySeconds;
            job.DuplicateCheckEnabled = request.DuplicateCheckEnabled;
            job.AllowSimulated = request.AllowSimulated;
            job.DuplicateCheckWindowDays = request.DuplicateCheckWindowDays > 0 ? request.DuplicateCheckWindowDays : 10;
            job.SnTagIdsJson = JsonSerializer.Serialize(request.SnTagIds, TraceabilityService.Json);
            job.FieldsJson = JsonSerializer.Serialize(request.Fields, TraceabilityService.Json);
            job.ScannerOptionsJson = JsonSerializer.Serialize(request.Scanner ?? new(), TraceabilityService.Json);
            var errors = service.Validate(job);
            if (errors.Count > 0) return TypedResults.BadRequest(new { message = string.Join(" ", errors) });
            if (request.SnTagIds.Concat(request.Fields.Select(field => field.TagId)).Any(tagId => !access.CanTag(Permission.View, tagId)))
                return await Audit.ForbidAsync(http, "配置追溯任务", "每个采集字段都需要查看权限", "TraceabilityJob", id);
            if (await db.TraceabilityJobs.AnyAsync(other => other.TriggerTagId == job.TriggerTagId && other.Id != job.Id, ct))
                return TypedResults.Conflict(new { message = "该触发测点已分配给另一个追溯任务。" });
            if (job.Enabled && job.SnSource is TraceabilitySnSource.Tcp or TraceabilitySnSource.Serial)
            {
                var options = TraceabilityService.ScannerOptions(job);
                var others = await db.TraceabilityJobs.AsNoTracking().Where(other => other.Enabled && other.Id != job.Id && other.SnSource == job.SnSource).ToListAsync(ct);
                foreach (var other in others)
                {
                    var existing = TraceabilityService.ScannerOptions(other);
                    var conflict = job.SnSource == TraceabilitySnSource.Serial
                        ? string.Equals(options.SerialPort, existing.SerialPort, StringComparison.OrdinalIgnoreCase)
                        : options.Port == existing.Port && options.TcpMode == existing.TcpMode &&
                            (options.TcpMode == TraceabilityTcpMode.Server || string.Equals(options.Host, existing.Host, StringComparison.OrdinalIgnoreCase));
                    if (conflict) return TypedResults.Conflict(new { message = "该扫码枪连接已分配给另一个已启用的任务。" });
                }
                if (job.SnSource == TraceabilitySnSource.Serial)
                {
                    var owners = await SerialPortOccupancyQuery.LoadAsync(db, serialProfiles, ct, exceptJobId: job.Id);
                    if (SerialPortOccupancy.Conflict(owners, options.SerialPort) is { } occupied)
                        return TypedResults.Conflict(new { message = occupied });
                }
            }
            job.Revision = id.HasValue ? job.Revision + 1 : 1;
            if (!id.HasValue) db.TraceabilityJobs.Add(job);
            var snapshot = JsonSerializer.Serialize(new
            {
                job.Name, job.Enabled, job.TriggerTagId, job.SnSource, job.SnFormat, job.SnTagIdsJson, job.FieldsJson,
                job.ScannerOptionsJson, job.ScanExpirySeconds, job.DuplicateCheckEnabled, job.DuplicateCheckWindowDays,
                job.AllowSimulated
            }, TraceabilityService.Json);
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            try
            {
                await db.SaveChangesAsync(ct);
                db.TraceabilityJobVersions.Add(new TraceabilityJobVersion
                {
                    JobId = job.Id, Revision = job.Revision, SnapshotJson = snapshot,
                    CreatedTs = ScadaTime.NowMs(), CreatedBy = http.User.GetUserName()
                });
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
            }
            catch (DbUpdateConcurrencyException) { return TypedResults.Conflict(new { message = "配置已变化，请重新加载后再保存。" }); }
            service.ResetScan(job.Id);
            var response = View(job, service, scanners, access);
            return id.HasValue ? TypedResults.Ok(response) : TypedResults.Created($"/api/traceability/jobs/{job.Id}", response);
        }, ct);
    }

    private static TraceabilityJobResponse View(TraceabilityJob job, TraceabilityService service, TraceabilityScannerHost scanners, AccessContext access) => new(
        job.Id, job.Name, job.Enabled, job.TriggerTagId, job.SnSource, job.SnFormat, TraceabilityService.SnTags(job), TraceabilityService.Fields(job),
        job.ScanExpirySeconds, job.DuplicateCheckEnabled, job.Revision,
        access.CanTag(Permission.Configure, job.TriggerTagId) && access.CanTag(Permission.Control, job.TriggerTagId),
        access.CanTag(Permission.Control, job.TriggerTagId), service.Status(job.Id), TraceabilityService.ScannerOptions(job), scanners.Status(job.Id), TraceabilityService.WindowDays(job), TraceabilityService.ListenWarning(job), job.AllowSimulated);

    private static TraceabilityRecordResponse RecordView(TraceabilityRecord record, int occurrenceCount = 1) => new(record.Id, record.JobId,
        record.JobName, record.Sn, DateTimeOffset.FromUnixTimeMilliseconds(record.Ts), record.SampledTs,
        record.Acknowledged, record.Outcome, TraceabilityService.Values(record), record.Simulated,
        record.JobRevision, record.SnSource, record.RunKind, record.OriginalRecordId, occurrenceCount);

    private static TraceabilityAttemptResponse AttemptView(TraceabilityAttempt attempt) => new(attempt.Id, attempt.JobId, attempt.JobName,
        attempt.AreaId, attempt.DeviceId, attempt.Sn, DateTimeOffset.FromUnixTimeMilliseconds(attempt.StartedTs),
        attempt.ClosedTs is long closed ? DateTimeOffset.FromUnixTimeMilliseconds(closed) : null,
        attempt.Reply, attempt.Acknowledged, attempt.FailureKind, attempt.Reply == 0 && attempt.ClosedTs == null,
        attempt.DuplicateOfRecordId, attempt.WindowDays, attempt.Error);
}