using Microsoft.EntityFrameworkCore;
using Scada.Core.Security;
using Scada.Data;
using Scada.Server.Auth;
using Scada.Server.Endpoints;

namespace Scada.Server.Semantics;

public static class BusinessSemanticsEndpoints
{
    public static void MapBusinessSemanticsEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/business-semantics").RequireAuthorization(AccessPolicies.View)
            .AddEndpointFilter<AuditFailuresFilter>();
        group.MapGet("/versions", ListVersionsAsync).Produces<IReadOnlyList<BusinessRuleVersionView>>();
        group.MapGet("/versions/{id:long}", GetVersionAsync)
            .Produces<BusinessRuleVersionView>().ProducesProblems(StatusCodes.Status404NotFound);
        group.MapGet("/calendar/versions", ListCalendarVersionsAsync).Produces<IReadOnlyList<FactoryCalendarVersionView>>();
        group.MapPost("/calendar/publish", PublishCalendarAsync)
            .RequireAuthorization(AccessPolicies.GlobalConfigure).MarkConfigurationWrite()
            .Produces<FactoryCalendarVersionView>();
        group.MapPost("/oee/rules/publish", PublishOeeRulesAsync)
            .RequireAuthorization(AccessPolicies.GlobalConfigure).MarkConfigurationWrite()
            .Produces<BusinessRuleVersionView>();
        group.MapPost("/spc/charts/{chartId:int}/publish", PublishSpcRulesAsync)
            .RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite()
            .Produces<BusinessRuleVersionView>().ProducesProblems(StatusCodes.Status404NotFound, StatusCodes.Status403Forbidden);
        group.MapPost("/traceability/jobs/{jobId:int}/publish", PublishTraceabilityRulesAsync)
            .RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite()
            .Produces<BusinessRuleVersionView>().ProducesProblems(StatusCodes.Status404NotFound, StatusCodes.Status403Forbidden);
        group.MapPost("/oee/recompute", RecomputeOeeAsync)
            .RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite()
            .Produces<RecomputeRunView>().ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status404NotFound);
        group.MapPost("/spc/recompute", RecomputeSpcAsync)
            .RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite()
            .Produces<RecomputeRunView>().ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status404NotFound, StatusCodes.Status403Forbidden);
        group.MapPost("/traceability/recompute", RecomputeTraceabilityAsync)
            .RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite()
            .Produces<RecomputeRunView>().ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status404NotFound, StatusCodes.Status403Forbidden);
        group.MapGet("/recompute-runs", ListRecomputeRunsAsync)
            .RequireAuthorization(AccessPolicies.GlobalConfigure)
            .Produces<IReadOnlyList<RecomputeRunView>>();
        group.MapGet("/recompute-runs/{id:long}", GetRecomputeRunAsync)
            .RequireAuthorization(AccessPolicies.GlobalConfigure)
            .Produces<RecomputeRunView>().ProducesProblems(StatusCodes.Status404NotFound);
    }

    private static async Task<IResult> ListVersionsAsync(string? domain, string? scope, int? take, BusinessSemanticsService service, CancellationToken ct) =>
        Results.Ok(await service.ListVersionsAsync(domain, scope, take ?? 100, ct));

    private static async Task<IResult> GetVersionAsync(long id, BusinessSemanticsService service, CancellationToken ct)
    {
        var version = await service.GetVersionAsync(id, ct);
        return version is null ? Results.NotFound() : Results.Ok(version);
    }

    private static async Task<IResult> ListCalendarVersionsAsync(int? take, BusinessSemanticsService service, CancellationToken ct) =>
        Results.Ok(await service.ListCalendarVersionsAsync(take ?? 50, ct));

    private static async Task<IResult> PublishCalendarAsync(CalendarVersionPublishRequest? request, HttpContext http,
        BusinessSemanticsService service, CancellationToken ct) =>
        Results.Ok(await service.CaptureCalendarVersionAsync(http.User.GetUserName(), request?.Note, ct));

    private static async Task<IResult> PublishOeeRulesAsync(RuleVersionPublishRequest? request, HttpContext http,
        BusinessSemanticsService service, CancellationToken ct) =>
        Results.Ok(await service.CaptureOeeRuleVersionAsync(http.User.GetUserName(), request?.Note, ct));

    private static async Task<IResult> PublishSpcRulesAsync(int chartId, RuleVersionPublishRequest? request, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, BusinessSemanticsService service, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var area = await db.SpcCharts.AsNoTracking().Where(x => x.Id == chartId).Select(x => (int?)x.AreaId).FirstOrDefaultAsync(ct);
        if (area is null) return Results.NotFound();
        var access = await http.GetAccessAsync();
        if (!access.Has(Permission.Configure, area.Value))
            return await Audit.ForbidAsync(http, "发布 SPC 口径版本", "无该区域配置权限", "SpcChart", chartId);
        return Results.Ok(await service.CaptureSpcRuleVersionAsync(chartId, http.User.GetUserName(), request?.Note, ct));
    }

    private static async Task<IResult> PublishTraceabilityRulesAsync(int jobId, RuleVersionPublishRequest? request, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, BusinessSemanticsService service, CancellationToken ct)
    {
        var area = await ResolveTraceabilityAreaAsync(factory, jobId, ct);
        if (area.NotFound) return Results.NotFound();
        var access = await http.GetAccessAsync();
        if (area.AreaId is int areaId && !access.Has(Permission.Configure, areaId))
            return await Audit.ForbidAsync(http, "发布追溯口径版本", "无该区域配置权限", "TraceabilityJob", jobId);
        var row = await service.EnsureTraceabilityVersionAsync(jobId, http.User.GetUserName(), ct);
        return Results.Ok(await service.GetVersionAsync(row.Id, ct));
    }

    private static async Task<IResult> RecomputeOeeAsync(OeeRecomputeRequest request, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, BusinessSemanticsService service, CancellationToken ct)
    {
        var access = await http.GetAccessAsync();
        int? area = request.AreaId;
        if (area is null && request.LineId is int lineId)
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            area = await db.ProductionLines.AsNoTracking().Where(x => x.Id == lineId).Select(x => (int?)x.AreaId).FirstOrDefaultAsync(ct);
        }
        if (area is int requested && !access.Has(Permission.Configure, requested))
            return await Audit.ForbidAsync(http, "重算 OEE 口径", "无该区域配置权限", "OeeRecompute", null);
        if (area is null && !access.HasGlobal(Permission.Configure))
            return await Audit.ForbidAsync(http, "重算 OEE 口径", "跨区域重算需全局配置权限", "OeeRecompute", null);
        return await RunAsync(() => service.RecomputeOeeAsync(request, http.User.GetUserName(), ct));
    }

    private static async Task<IResult> RecomputeSpcAsync(SpcRecomputeRequest request, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, BusinessSemanticsService service, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var area = await db.SpcCharts.AsNoTracking().Where(x => x.Id == request.ChartId).Select(x => (int?)x.AreaId).FirstOrDefaultAsync(ct);
        if (area is null) return Results.NotFound();
        var access = await http.GetAccessAsync();
        if (!access.Has(Permission.Configure, area.Value))
            return await Audit.ForbidAsync(http, "重算 SPC 口径", "无该区域配置权限", "SpcChart", request.ChartId);
        return await RunAsync(() => service.RecomputeSpcAsync(request, http.User.GetUserName(), ct));
    }

    private static async Task<IResult> RecomputeTraceabilityAsync(TraceabilityRecomputeRequest request, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, BusinessSemanticsService service, CancellationToken ct)
    {
        var area = await ResolveTraceabilityAreaAsync(factory, request.JobId, ct);
        if (area.NotFound) return Results.NotFound();
        var access = await http.GetAccessAsync();
        if (area.AreaId is int areaId && !access.Has(Permission.Configure, areaId))
            return await Audit.ForbidAsync(http, "重算追溯口径", "无该区域配置权限", "TraceabilityJob", request.JobId);
        return await RunAsync(() => service.RecomputeTraceabilityAsync(request, http.User.GetUserName(), ct));
    }

    private static async Task<IResult> ListRecomputeRunsAsync(string? domain, int? take, BusinessSemanticsService service, CancellationToken ct) =>
        Results.Ok(await service.ListRecomputeRunsAsync(domain, take ?? 100, ct));

    private static async Task<IResult> GetRecomputeRunAsync(long id, BusinessSemanticsService service, CancellationToken ct)
    {
        var run = await service.GetRecomputeRunAsync(id, ct);
        return run is null ? Results.NotFound() : Results.Ok(run);
    }

    private static async Task<IResult> RunAsync(Func<Task<RecomputeRunView>> action)
    {
        try { return Results.Ok(await action()); }
        catch (KeyNotFoundException) { return Results.NotFound(); }
        catch (ArgumentException ex) { return EndpointHelpers.BadRequest(ex.Message); }
    }

    private static async Task<(bool NotFound, int? AreaId)> ResolveTraceabilityAreaAsync(
        IDbContextFactory<ConfigDbContext> factory, int jobId, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var triggerTagId = await db.TraceabilityJobs.AsNoTracking().Where(x => x.Id == jobId).Select(x => (int?)x.TriggerTagId).FirstOrDefaultAsync(ct);
        if (triggerTagId is not int tagId) return (true, null);
        var deviceId = await db.Tags.AsNoTracking().Where(x => x.Id == tagId).Select(x => (int?)x.DeviceId).FirstOrDefaultAsync(ct);
        if (deviceId is not int device) return (false, null);
        return (false, await db.Devices.AsNoTracking().Where(x => x.Id == device).Select(x => (int?)x.AreaId).FirstOrDefaultAsync(ct));
    }
}
