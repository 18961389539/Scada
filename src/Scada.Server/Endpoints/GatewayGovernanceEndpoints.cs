using System.Security.Claims;
using Scada.Core.Models;
using Scada.Server.Auth;
using Scada.Server.Services;

namespace Scada.Server.Endpoints;

/// <summary>网关配置审计、版本发布、远程升级/回退与网关级远程诊断端点。</summary>
public static class GatewayGovernanceEndpoints
{
    public const string ReleaseVersionHeader = "X-Scada-Release-Version";
    public const string ReleaseSha256Header = "X-Scada-Release-Sha256";

    public static void MapGatewayGovernanceEndpoints(this IEndpointRouteBuilder app)
    {
        var admin = app.MapGroup("/api/gateways").RequireAuthorization(AccessPolicies.GlobalConfigure);

        admin.MapGet("/{id:int}/configuration-audit", (int id, int? take, GatewayCenterService service, HttpContext http, CancellationToken ct) =>
            GatewayEndpoints.Run(http, async () => Results.Ok(await service.GetConfigurationAuditAsync(id, take ?? 100, ct))))
            .Produces<GatewayConfigurationAuditReport>().MarkReadOnlyQuery();

        admin.MapGet("/{id:int}/diagnostics", (int id, GatewayCenterService service, HttpContext http, CancellationToken ct) =>
            GatewayEndpoints.Run(http, async () => Results.Ok(await service.GetDiagnosticReportAsync(id, ct))))
            .Produces<GatewayDiagnosticReport>().MarkReadOnlyQuery();

        admin.MapGet("/releases", (GatewayCenterService service, HttpContext http, CancellationToken ct) =>
            GatewayEndpoints.Run(http, async () => Results.Ok(await service.ListReleasesAsync(ct))))
            .Produces<IReadOnlyList<GatewayReleasePackageInfo>>().MarkReadOnlyQuery();

        // 发布包通过原始二进制体上传，版本与 SHA-256 走请求头；服务端保存前重新计算摘要并校验 ZIP 结构。
        admin.MapPost("/releases", (GatewayCenterService service, HttpContext http, CancellationToken ct) =>
            GatewayEndpoints.Run(http, async () =>
            {
                if (http.Request.ContentLength is > 2L * 1024 * 1024 * 1024) throw new GatewayRequestException(413, "网关发布包超过大小限制");
                var version = http.Request.Headers[ReleaseVersionHeader].ToString();
                var sha = http.Request.Headers[ReleaseSha256Header].ToString();
                var package = await service.UploadReleaseAsync(http.Request.Body, version, sha,
                    http.User.GetUserName(), ct);
                return Results.Created($"/api/gateways/releases/{package.Id}", package);
            })).Accepts<string>("application/zip").Produces<GatewayReleasePackageInfo>(StatusCodes.Status201Created).MarkConfigurationWrite();

        admin.MapGet("/{id:int}/release-operations", (int id, GatewayCenterService service, HttpContext http, CancellationToken ct) =>
            GatewayEndpoints.Run(http, async () => Results.Ok(await service.ListReleaseOperationsAsync(id, ct))))
            .Produces<IReadOnlyList<GatewayReleaseOperationInfo>>().MarkReadOnlyQuery();

        admin.MapPost("/{id:int}/upgrade", (int id, GatewayUpgradeRequest request, GatewayCenterService service, HttpContext http, CancellationToken ct) =>
            GatewayEndpoints.Run(http, async () => Results.Ok(await service.QueueUpgradeAsync(id, request,
                http.User.GetUserId()!.Value, http.User.GetUserName(), ct))))
            .Produces<GatewayReleaseOperationInfo>().MarkConfigurationWrite();

        admin.MapPost("/{id:int}/rollback", (int id, GatewayRollbackRequest? request, GatewayCenterService service, HttpContext http, CancellationToken ct) =>
            GatewayEndpoints.Run(http, async () => Results.Ok(await service.QueueRollbackAsync(id, request ?? new(),
                http.User.GetUserId()!.Value, http.User.GetUserName(), ct))))
            .Produces<GatewayReleaseOperationInfo>().MarkConfigurationWrite();

        var agent = app.MapGroup("/api/gateway-agent").RequireAuthorization("GatewayAgent");
        agent.MapGet("/release-operation", (Guid? active, GatewayCenterService service, HttpContext http, CancellationToken ct) =>
            GatewayEndpoints.Run(http, async () => Results.Ok(await service.ReleaseOfferAsync(Caller(http), Session(http), active, ct))))
            .Produces<GatewayReleaseOffer>();

        agent.MapGet("/releases/{releaseId}/download", (string releaseId, GatewayCenterService service, HttpContext http, CancellationToken ct) =>
            GatewayEndpoints.Run(http, async () =>
            {
                var path = await service.ReleaseDownloadPathAsync(Caller(http), Session(http), releaseId, ct);
                return Results.File(path, "application/zip", $"scada-gateway-release-{releaseId[..8]}.zip", enableRangeProcessing: false);
            })).Produces<byte[]>(StatusCodes.Status200OK, "application/zip");

        agent.MapPost("/release-results", (GatewayReleaseReport report, GatewayCenterService service, HttpContext http, CancellationToken ct) =>
            GatewayEndpoints.Run(http, async () => Results.Ok(await service.ReceiveReleaseReportAsync(Caller(http), Session(http), report, ct))))
            .Produces<GatewayReleaseAcknowledgement>().MarkConfigurationWrite();
    }

    private static GatewayCaller Caller(HttpContext http) =>
        new(int.Parse(http.User.FindFirstValue("gateway-id")!), http.User.FindFirstValue("gateway-key-stamp")!);

    private static Guid Session(HttpContext http) =>
        Guid.TryParse(http.Request.Headers["X-Scada-Session"], out var value) && value != Guid.Empty
            ? value : throw new GatewayRequestException(409, "缺少有效的网关会话，请先握手", "session_expired");
}
