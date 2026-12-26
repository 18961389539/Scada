using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Protocols;
using Scada.Core.Security;
using Scada.Data;
using Scada.Data.Infrastructure;
using Scada.Engine.Traceability;
using Scada.Server.Auth;
using Scada.Server.Endpoints;
using Scada.Server.Traceability.Dtos;
using Scada.Server.Traceability.Mappers;
using Scada.Server.Traceability.Policies;
using Scada.Server.Semantics;

namespace Scada.Server.Traceability.Commands;

public static class TraceabilityJobCommands
{
    public static Task<IResult> CreateAsync(TraceabilityJobRequest request, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        TraceabilityService service, TraceabilityScannerHost scanners, IConfiguredSerialProfiles serialProfiles,
        BusinessSemanticsService semantics, CancellationToken ct) =>
        SaveAsync(null, request, http, factory, runtimeFactory, service, scanners, serialProfiles, semantics, ct);

    public static Task<IResult> UpdateAsync(int id, TraceabilityJobRequest request, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        TraceabilityService service, TraceabilityScannerHost scanners, IConfiguredSerialProfiles serialProfiles,
        BusinessSemanticsService semantics, CancellationToken ct) =>
        SaveAsync(id, request, http, factory, runtimeFactory, service, scanners, serialProfiles, semantics, ct);

    public static async Task<IResult> ScanAsync(int id, TraceabilityScanRequest request, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        TraceabilityService service, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var job = await db.TraceabilityJobs.AsNoTracking().SingleOrDefaultAsync(job => job.Id == id, ct);
        if (job is null) return TypedResults.NotFound();
        if (!TraceabilityAccessPolicy.CanScan(await http.GetAccessAsync(), job))
            return await Audit.ForbidAsync(http, "绑定追溯序列号", "需要控制权限", "TraceabilityJob", id);
        try
        {
            var status = await service.ScanAsync(id, request.Sn, request.RunKind, request.OriginalRecordId, request.CycleNo, ct);
            runtime.OperationLogs.Add(Audit.Change(http, "绑定追溯序列号", "TraceabilityJob", id, null,
                new { status.PendingSn, status.ScanExpiresTs, status.RunKind, status.OriginalRecordId, status.CycleNo, status.RawSn }));
            await db.SaveChangesAsync(ct);
            await runtime.SaveChangesAsync(ct);
            return TypedResults.Ok(status);
        }
        catch (InvalidOperationException ex) { return ApiProblem.Conflict(ex.Message); }
    }

    public static async Task<IResult> ClearScanAsync(int id, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        TraceabilityService service, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var job = await db.TraceabilityJobs.AsNoTracking().SingleOrDefaultAsync(job => job.Id == id, ct);
        if (job is null) return TypedResults.NotFound();
        if (!TraceabilityAccessPolicy.CanScan(await http.GetAccessAsync(), job))
            return await Audit.ForbidAsync(http, "清除追溯序列号", "需要控制权限", "TraceabilityJob", id);
        await service.ClearScanAsync(id, ct);
        runtime.OperationLogs.Add(Audit.Change(http, "清除追溯序列号", "TraceabilityJob", id, null, null));
        await db.SaveChangesAsync(ct);
        await runtime.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> SaveAsync(int? id, TraceabilityJobRequest request, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        TraceabilityService service, TraceabilityScannerHost scanners, IConfiguredSerialProfiles serialProfiles,
        BusinessSemanticsService semantics, CancellationToken ct)
    {
        if (request.SnTagIds is null || request.Fields is null || request.Fields.Any(field => field is null))
            return ApiProblem.BadRequest("请选择 SN 寄存器并至少配置一个采集字段");
        return await service.ExclusiveAsync<IResult>(async () =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var access = await http.GetAccessAsync();
            var job = id is int existingId ? await db.TraceabilityJobs.SingleOrDefaultAsync(job => job.Id == existingId, ct) : new TraceabilityJob();
            if (job is null) return TypedResults.NotFound();
            if (id.HasValue && !TraceabilityAccessPolicy.CanConfigure(access, job))
                return await Audit.ForbidAsync(http, "配置追溯任务", "无权配置该追溯任务", "TraceabilityJob", id);
            if (!access.CanTag(Permission.Configure, request.TriggerTagId) || !access.CanTag(Permission.Control, request.TriggerTagId))
                return await Audit.ForbidAsync(http, "配置追溯任务", "触发测点需要配置权限和控制权限", "Tag", request.TriggerTagId);
            if (id.HasValue && job.Revision != request.Revision) return ApiProblem.Conflict("配置已变化，请重新加载后再保存。");
            if (id.HasValue && await runtime.TraceabilityAttempts.AnyAsync(attempt => attempt.JobId == job.Id && attempt.ClosedTs == null, ct))
                return ApiProblem.Conflict("有一次采集正在等待确认，不能更改其配置。");
            job.Name = request.Name?.Trim() ?? ""; job.Enabled = request.Enabled; job.TriggerTagId = request.TriggerTagId;
            job.CycleTagId = request.CycleTagId;
            job.SnSource = request.SnSource; job.SnFormat = request.SnFormat; job.ScanExpirySeconds = request.ScanExpirySeconds;
            job.DuplicateCheckEnabled = request.DuplicateCheckEnabled;
            job.AllowSimulated = request.AllowSimulated;
            job.DuplicateCheckWindowDays = request.DuplicateCheckWindowDays > 0 ? request.DuplicateCheckWindowDays : 10;
            job.SnTagIdsJson = JsonSerializer.Serialize(request.SnTagIds, TraceabilityService.Json);
            job.FieldsJson = JsonSerializer.Serialize(request.Fields, TraceabilityService.Json);
            job.ScannerOptionsJson = JsonSerializer.Serialize(request.Scanner ?? new(), TraceabilityService.Json);
            var errors = service.Validate(job);
            if (errors.Count > 0) return ApiProblem.BadRequest(string.Join(" ", errors));
            var configuredTagIds = request.SnTagIds.Concat(request.Fields.Select(field => field.TagId));
            if (request.CycleTagId is int cycleTagIdForAccess) configuredTagIds = configuredTagIds.Append(cycleTagIdForAccess);
            if (configuredTagIds.Any(tagId => !access.CanTag(Permission.View, tagId)))
                return await Audit.ForbidAsync(http, "配置追溯任务", "每个采集字段都需要查看权限", "TraceabilityJob", id);
            if (await db.TraceabilityJobs.AnyAsync(other => other.TriggerTagId == job.TriggerTagId && other.Id != job.Id, ct))
                return ApiProblem.Conflict("该触发测点已分配给另一个追溯任务。");
            if (job.Enabled && job.SnSource is TraceabilitySnSource.Tcp or TraceabilitySnSource.Serial)
            {
                var options = TraceabilityService.ScannerOptions(job);
                var others = await db.TraceabilityJobs.AsNoTracking()
                    .Where(other => other.Enabled && other.Id != job.Id && other.SnSource == job.SnSource).ToListAsync(ct);
                foreach (var other in others)
                {
                    var existing = TraceabilityService.ScannerOptions(other);
                    var conflict = job.SnSource == TraceabilitySnSource.Serial
                        ? string.Equals(options.SerialPort, existing.SerialPort, StringComparison.OrdinalIgnoreCase)
                        : options.Port == existing.Port && options.TcpMode == existing.TcpMode &&
                            (options.TcpMode == TraceabilityTcpMode.Server || string.Equals(options.Host, existing.Host, StringComparison.OrdinalIgnoreCase));
                    if (conflict) return ApiProblem.Conflict("该扫码枪连接已分配给另一个已启用的任务。");
                }
                if (job.SnSource == TraceabilitySnSource.Serial)
                {
                    var owners = await SerialPortOccupancyQuery.LoadAsync(db, serialProfiles, ct, exceptJobId: job.Id);
                    if (SerialPortOccupancy.Conflict(owners, options.SerialPort) is { } occupied)
                        return ApiProblem.Conflict(occupied);
                }
            }
            job.Revision = id.HasValue ? job.Revision + 1 : 1;
            if (!id.HasValue) db.TraceabilityJobs.Add(job);
            var snapshot = JsonSerializer.Serialize(new
            {
                job.Name, job.Enabled, job.TriggerTagId, job.CycleTagId, job.SnSource, job.SnFormat,
                job.SnTagIdsJson, job.FieldsJson, job.ScannerOptionsJson, job.ScanExpirySeconds,
                job.DuplicateCheckEnabled, job.DuplicateCheckWindowDays, job.AllowSimulated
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
                await semantics.RecordTraceabilityVersionAsync(db, job, http.User.GetUserName(), "追溯任务配置版本", ct);
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
            }
            catch (DbUpdateConcurrencyException) { return ApiProblem.Conflict("配置已变化，请重新加载后再保存。"); }
            service.ResetScan(job.Id);
            var response = TraceabilityMapper.View(job, service, scanners, access);
            return id.HasValue
                ? TypedResults.Ok(response)
                : TypedResults.Created($"/api/traceability/jobs/{job.Id}", response);
        }, ct);
    }
}
