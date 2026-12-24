using System.Globalization;
using Scada.Core.Security;
using Scada.Server.Auth;
using Scada.Server.Services;

namespace Scada.Server.Endpoints;

/// <summary>把成本限制拒绝翻译成统一的 ProblemDetails（429 + Retry-After + 稳定错误码 + 扩展字段）。</summary>
public static class CostControlHttp
{
    public static IResult Problem(CostDenial denial, HttpResponse? response = null)
    {
        if (response is not null)
        {
            if (denial.Code is CostLimitCodes.UserConcurrency or CostLimitCodes.SiteConcurrency
                or CostLimitCodes.LaneConcurrency or CostLimitCodes.DailyQuota or CostLimitCodes.QueueLimit)
                response.Headers.RetryAfter = denial.RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
            response.Headers["X-Scada-Cost-Limit"] = denial.Code;
        }
        return ApiProblem.TooManyRequests(
            denial.Message,
            denial.Code,
            ("lane", CostControlService.LaneKey(denial.Lane)),
            ("scope", denial.Scope),
            ("limit", denial.Limit),
            ("active", denial.Active),
            ("retryAfterSeconds", denial.RetryAfterSeconds));
    }

    public static IResult Problem(CostLimitExceededException exception, HttpResponse? response = null) =>
        Problem(exception.Denial, response);
}

public static class CostControlEndpoints
{
    public static void MapCostControlEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/cost-control").RequireAuthorization();

        group.MapGet("/status", async (HttpContext http, CostControlService cost, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            if (!access.HasGlobal(Permission.System) && !access.HasGlobal(Permission.Configure))
                return ApiProblem.Forbidden("需要系统管理或配置权限才能查看成本限制状态");
            return Results.Ok(cost.Snapshot());
        })
            .WithName("GetCostControlStatus")
            .WithSummary("查看成本限制状态：各分区并发、单用户占用、当日配额与最近拒绝记录")
            .Produces<CostControlSnapshot>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden)
            .MarkReadOnlyQuery();
    }

    public static RouteHandlerBuilder WithCostControl(this RouteHandlerBuilder builder, CostLane lane) =>
        builder.AddEndpointFilter(new CostControlFilter(lane));
}

/// <summary>通用端点成本限制过滤器：按指定分区施加单用户/单站点并发、配额与优先级（Normal）。</summary>
public sealed class CostControlFilter(CostLane lane) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var cost = http.RequestServices.GetRequiredService<CostControlService>();
        if (!cost.TryAcquire(lane, CostControlIdentity.Resolve(http), CostTaskPriority.Normal, out var lease, out var denial))
            return CostControlHttp.Problem(denial!, http.Response);
        try
        {
            return await next(context);
        }
        finally
        {
            lease.Dispose();
        }
    }
}