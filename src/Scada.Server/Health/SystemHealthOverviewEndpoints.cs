using System.Globalization;
using Scada.Core.Security;
using Scada.Server.Auth;

namespace Scada.Server.Health;

/// <summary>
/// 统一运行健康中心接口。任何具备查看权限的账号均可读取聚合结果；
/// 只有具备全局系统管理权限的账号才会拿到路径、原始错误等敏感配置与诊断细节，普通操作员得到脱敏后的同一份结构。
/// </summary>
public static class SystemHealthOverviewEndpoints
{
    public static void MapSystemHealthOverviewEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/system-health").RequireAuthorization(AccessPolicies.View);

        group.MapGet("/overview", async (HttpContext http, SystemHealthOverviewService service, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            var overview = await service.CollectAsync(access.HasGlobal(Permission.System), ct);
            return Results.Ok(overview);
        }).WithName("GetSystemHealthOverview")
            .WithSummary("Unified runtime health overview with per-module sampling times and isolated timeouts")
            .Produces<SystemHealthOverview>()
            .Produces(401).Produces(403)
            .MarkReadOnlyQuery();

        group.MapGet("/export", async (HttpContext http, SystemHealthOverviewService service, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            var includeSensitive = access.HasGlobal(Permission.System);
            var overview = await service.CollectAsync(includeSensitive, ct);
            var report = new SystemHealthReport(
                1,
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                overview.Redacted,
                overview.ViewerScope,
                overview.RefreshIntervalSeconds,
                overview.ModuleTimeoutMs,
                overview);
            var stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            http.Response.Headers.ContentDisposition = $"attachment; filename=\"system-health-{stamp}.json\"";
            return Results.Json(report);
        }).WithName("ExportSystemHealthReport")
            .WithSummary("Export a diagnostic health report; sensitive configuration stays redacted for non-system users")
            .Produces<SystemHealthReport>()
            .Produces(401).Produces(403)
            .MarkReadOnlyQuery();
    }
}