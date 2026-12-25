using Microsoft.EntityFrameworkCore;
using Scada.Core;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Engine.Traceability;
using Scada.Server.Auth;
using Scada.Server.Endpoints;
using Scada.Server.Infrastructure.Authorization;
using Scada.Server.Infrastructure.Paging;
using Scada.Server.Traceability.Dtos;
using Scada.Server.Traceability.Mappers;
using Scada.Server.Traceability.Policies;

namespace Scada.Server.Traceability.Queries;

public static class TraceabilityJobQueries
{
    public static async Task<IResult> ListJobsAsync(int? take, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        TraceabilityService service, TraceabilityScannerHost scanners, CancellationToken ct)
    {
        var access = await http.GetAccessAsync();
        var size = PageLimits.Resolve(access, take);
        await using var db = await factory.CreateDbContextAsync(ct);
        var page = await PagedQuery.ExecuteAsync(http,
            TagVisibility.WhereTagVisible(db.TraceabilityJobs.AsNoTracking(), access, job => job.TriggerTagId, Permission.View)
                .OrderBy(job => job.Name).ThenBy(job => job.Id),
            size, ct);
        return TypedResults.Ok(page.Items.Select(job => TraceabilityMapper.View(job, service, scanners, access)).ToList());
    }

    public static async Task<IResult> ListPendingScansAsync(HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        var access = await http.GetAccessAsync();
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var now = ScadaTime.NowMs();
        var size = PageLimits.MaxPageSize(access);
        var rows = await runtime.TraceabilityPendingScans.AsNoTracking().Where(row => row.ExpiresTs > now)
            .OrderByDescending(row => row.ExpiresTs).Take(size * 2).ToListAsync(ct);
        if (rows.Count == 0) return TypedResults.Ok(Array.Empty<TraceabilityPendingScanResponse>());
        var rowJobIds = rows.Select(row => row.JobId).Distinct().ToArray();
        var jobs = await db.TraceabilityJobs.AsNoTracking().Where(job => rowJobIds.Contains(job.Id))
            .ToDictionaryAsync(job => job.Id, ct);
        var triggerTagIds = jobs.Values.Select(job => job.TriggerTagId).Distinct().ToArray();
        var tags = await db.Tags.AsNoTracking().Where(tag => triggerTagIds.Contains(tag.Id))
            .ToDictionaryAsync(tag => tag.Id, ct);
        var deviceIds = tags.Values.Where(tag => tag.DeviceId is int).Select(tag => tag.DeviceId!.Value).Distinct().ToArray();
        var devices = await db.Devices.AsNoTracking().Where(device => deviceIds.Contains(device.Id))
            .ToDictionaryAsync(device => device.Id, ct);
        var result = new List<TraceabilityPendingScanResponse>();
        foreach (var row in rows)
        {
            if (!jobs.TryGetValue(row.JobId, out var job)) continue;
            if (!tags.TryGetValue(job.TriggerTagId, out var trigger) || trigger.DeviceId is not int deviceId
                || !devices.TryGetValue(deviceId, out var device) || !access.Has(Permission.View, device.AreaId)) continue;
            result.Add(new(row.JobId, job.Name, device.AreaId, row.Sn, DateTimeOffset.FromUnixTimeMilliseconds(row.ExpiresTs),
                row.RunKind, row.OriginalRecordId, trigger.Name, row.CycleNo,
                string.IsNullOrEmpty(row.RawSn) ? row.Sn : row.RawSn));
        }
        var hasMore = rows.Count > size;
        if (hasMore && result.Count > size) result.RemoveRange(size, result.Count - size);
        PageGovernance.Apply(http, size, result, hasMore);
        return TypedResults.Ok(result);
    }

    public static async Task<IResult> ListJobVersionsAsync(int id, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var job = await db.TraceabilityJobs.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, ct);
        if (job is null) return TypedResults.NotFound();
        var access = await http.GetAccessAsync();
        if (!TraceabilityAccessPolicy.CanConfigure(access, job))
            return await Audit.ForbidAsync(http, "查看追溯配置版本", "需要配置权限", "TraceabilityJob", id);
        var size = PageLimits.Resolve(access);
        var versions = await PagedQuery.ExecuteAsync(http,
            db.TraceabilityJobVersions.AsNoTracking().Where(row => row.JobId == id)
                .OrderByDescending(row => row.Revision), size, ct);
        return TypedResults.Ok(versions.Items.Select(TraceabilityMapper.VersionView).ToList());
    }

    public static async Task<IResult> GetHistoryAsync(string sn, long? from, long? to, long? beforeTs,
        string? beforeType, string? beforeEventKey, int? limit, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, TraceabilityHistoryService history, CancellationToken ct)
    {
        if (sn.Length is < 1 or > 200 || from > to)
            return ApiProblem.BadRequest("序列号或时间范围无效。");
        if (beforeType?.Length > 50 || beforeEventKey?.Length > 100)
            return ApiProblem.BadRequest("履历分页参数无效。");
        var access = await http.GetAccessAsync();
        var size = PageLimits.Resolve(access, limit ?? TraceabilityHistoryService.DefaultPageSize);
        await using var db = await factory.CreateDbContextAsync(ct);
        var areas = AreaVisibility.AllowedAreas(access, Permission.View)?.ToArray()
            ?? await db.Areas.AsNoTracking().Select(area => area.Id).ToArrayAsync(ct);
        var page = await history.GetAsync(sn, from, to, areas, ct, beforeTs, beforeType, beforeEventKey, size);
        PageGovernance.Apply(http, size, page.Events, page.Page.HasMore, setLegacyHeaders: false);
        return TypedResults.Ok(page);
    }
}
