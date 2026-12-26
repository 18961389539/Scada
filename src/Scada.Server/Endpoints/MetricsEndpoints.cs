using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Core.Security;
using Scada.Data;
using Scada.Server.Auth;
using Scada.Server.Services;

namespace Scada.Server.Endpoints;

// Prometheus 文本格式指标。鉴权：Scada:MetricsToken 作为 Bearer 令牌，或具有系统权限的登录令牌。
// 渲染逻辑在 MetricsReport（构造函数注入依赖）；这里只保留鉴权与内容协商。
public static class MetricsEndpoints
{
    public static void MapMetricsEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/metrics", async (HttpContext http, IOptions<ScadaSettings> settings, Reports.MetricsReport report, IDbContextFactory<RuntimeDbContext> runtime, CancellationToken ct) =>
        {
            if (!await AllowedAsync(http, settings.Value)) return ApiProblem.FromStatus(401, "需要指标令牌或系统权限");
            return Results.Text(await report.RenderAsync(settings.Value, runtime, ct), "text/plain; version=0.0.4; charset=utf-8");
        }).AllowAnonymous();

        var governance = app.MapGroup("/api/metrics").RequireAuthorization(AccessPolicies.GlobalSystem);
        governance.MapGet("/thresholds", async (MetricAlertService alerts, CancellationToken ct) =>
            Results.Ok(await alerts.GetThresholdsAsync(ct)))
            .Produces<MetricThresholdDocument>().MarkReadOnlyQuery();
        governance.MapPut("/thresholds", async (MetricThresholdUpdateRequest request, MetricAlertService alerts, HttpContext http, CancellationToken ct) =>
        {
            try
            {
                var updated = await alerts.UpdateThresholdsAsync(request.Revision, request.Rules ?? [],
                    http.User.GetUserId()!.Value, http.User.GetUserName(), ct);
                return Results.Ok(updated);
            }
            catch (MetricThresholdException ex)
            {
                return ApiProblem.Create(ex.StatusCode, ex.Code, ex.Message, ScadaErrorCategory.Configuration);
            }
        }).Produces<MetricThresholdDocument>().MarkConfigurationWrite();
        governance.MapGet("/alerts", async (MetricAlertService alerts, CancellationToken ct) =>
            Results.Ok(alerts.Latest ?? await alerts.EvaluateAsync(ct)))
            .Produces<MetricAlertEvaluation>().MarkReadOnlyQuery();
        governance.MapGet("/slos", async (MetricAlertService alerts, CancellationToken ct) =>
        {
            var evaluation = alerts.Latest ?? await alerts.EvaluateAsync(ct);
            return Results.Ok(SloCatalog.Report(evaluation));
        }).Produces<SloReport>().MarkReadOnlyQuery();

        // 处理手册：告警/ SLO 中的 runbookUrl 指向这里；登录用户（含值班操作员）可读，便于现场按步骤处置。
        app.MapGet("/api/metrics/runbooks", () => Results.Ok(new
            {
                diagnosticBundleUrl = OperationalRunbooks.DiagnosticBundleUrl,
                traceLookupUrlTemplate = OperationalRunbooks.TraceLookupUrlTemplate,
                runbooks = OperationalRunbooks.All
            }))
            .RequireAuthorization()
            .Produces(StatusCodes.Status200OK).MarkReadOnlyQuery();
        app.MapGet("/api/metrics/runbooks/{id}", (string id) =>
            OperationalRunbooks.All.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase)) is { } runbook
                ? Results.Ok(runbook)
                : ApiProblem.NotFound($"未找到处理手册 {id}", code: "runbook_not_found"))
            .RequireAuthorization()
            .Produces<RunbookEntry>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status404NotFound).MarkReadOnlyQuery();
    }

    private static async Task<bool> AllowedAsync(HttpContext http, ScadaSettings settings)
    {
        var header = http.Request.Headers.Authorization.ToString();
        if (!string.IsNullOrEmpty(settings.MetricsToken) && header.StartsWith("Bearer ", StringComparison.Ordinal))
        {
            var given = Encoding.UTF8.GetBytes(header[7..].Trim());
            if (CryptographicOperations.FixedTimeEquals(given, Encoding.UTF8.GetBytes(settings.MetricsToken))) return true;
        }
        if (http.User.Identity?.IsAuthenticated != true || http.User.GetUserId() is null) return false;
        return (await http.GetAccessAsync()).HasGlobal(Permission.System);
    }
}
