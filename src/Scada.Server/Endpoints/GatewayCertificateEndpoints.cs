using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Options;
using Scada.Core.Security;
using Scada.Data;
using Scada.Server.Auth;
using Scada.Server.Services;

namespace Scada.Server.Endpoints;

public sealed record GatewayCertificateSubmitRequest(string Certificate);
public sealed record GatewayRevocationVersionRequest(int Version);

/// <summary>网关客户端证书绑定、提前轮换、吊销与到期状态管理（配置写权限）。</summary>
public static class GatewayCertificateEndpoints
{
    public static void MapGatewayCertificateEndpoints(this IEndpointRouteBuilder app)
    {
        var admin = app.MapGroup("/api/gateways").RequireAuthorization(AccessPolicies.GlobalConfigure);

        admin.MapGet("/certificates", (GatewayMtlsTrustStore trust, GatewaySettings settings, HttpContext http) => GatewayEndpoints.Run(http, () =>
        {
            trust.Refresh();
            var snapshot = trust.Snapshot;
            var version = Math.Max(settings.RevocationVersion, snapshot.RevocationVersion);
            return Task.FromResult<IResult>(Results.Ok(new
            {
                mtlsMode = settings.MtlsMode.ToString(),
                effectiveRevocationVersion = version,
                configRevocationVersion = settings.RevocationVersion,
                trustPath = trust.TrustPath,
                trustRevocationVersion = snapshot.RevocationVersion,
                revokedThumbprints = snapshot.RevokedThumbprints.Count,
                gateways = snapshot.Gateways.Values.OrderBy(x => x.GatewayId).Select(x => Describe(x, version)).ToArray()
            }));
        })).MarkReadOnlyQuery();

        admin.MapPost("/certificates/revocation-version", (GatewayRevocationVersionRequest request, GatewayMtlsTrustStore trust,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, HttpContext http, CancellationToken ct) => GatewayEndpoints.Run(http, async () =>
        {
            if (request.Version < 1) throw new GatewayRequestException(400, "吊销版本号必须为正整数");
            await trust.SetRevocationVersionAsync(request.Version, ct);
            await AuditAsync(runtimeFactory, http, $"提升网关 mTLS 吊销版本至 {request.Version}", ct);
            return Results.Ok(new { effectiveRevocationVersion = trust.EffectiveRevocationVersion });
        })).MarkConfigurationWrite();

        admin.MapGet("/{id:int}/certificate", (int id, GatewayMtlsTrustStore trust, GatewaySettings settings, HttpContext http) => GatewayEndpoints.Run(http, () =>
        {
            trust.Refresh();
            var snapshot = trust.Snapshot;
            var version = Math.Max(settings.RevocationVersion, snapshot.RevocationVersion);
            return Task.FromResult(snapshot.Gateways.TryGetValue(id, out var binding)
                ? Results.Ok(Describe(binding, version))
                : Results.NotFound());
        })).MarkReadOnlyQuery();

        admin.MapPost("/{id:int}/certificate/bind", (int id, GatewayCertificateSubmitRequest request, GatewayCenterService center,
            GatewayMtlsTrustStore trust, IDbContextFactory<RuntimeDbContext> runtimeFactory, HttpContext http, CancellationToken ct) => GatewayEndpoints.Run(http, async () =>
        {
            await EnsureGatewayExistsAsync(center, id, ct);
            using var cert = ParseCertificate(request.Certificate);
            AssertDeclarationMatches(cert, id);
            await trust.BindCertificateAsync(id, cert, ct);
            await AuditAsync(runtimeFactory, http, $"绑定网关 #{id} 客户端证书（指纹 {cert.Thumbprint}，有效期至 {cert.NotAfter:yyyy-MM-dd}）", ct);
            return Results.Ok(Describe(trust.Snapshot.Gateways[id], trust.EffectiveRevocationVersion));
        })).MarkConfigurationWrite();

        admin.MapPost("/{id:int}/certificate/rotate", (int id, GatewayCertificateSubmitRequest request, GatewayCenterService center,
            GatewayMtlsTrustStore trust, IDbContextFactory<RuntimeDbContext> runtimeFactory, HttpContext http, CancellationToken ct) => GatewayEndpoints.Run(http, async () =>
        {
            await EnsureGatewayExistsAsync(center, id, ct);
            using var cert = ParseCertificate(request.Certificate);
            AssertDeclarationMatches(cert, id);
            await trust.StageRotationAsync(id, cert, ct);
            await AuditAsync(runtimeFactory, http, $"登记网关 #{id} 提前轮换证书（指纹 {cert.Thumbprint}）", ct);
            return Results.Ok(Describe(trust.Snapshot.Gateways[id], trust.EffectiveRevocationVersion));
        })).MarkConfigurationWrite();

        admin.MapPost("/{id:int}/certificate/rotate/cancel", (int id, GatewayMtlsTrustStore trust,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, HttpContext http, CancellationToken ct) => GatewayEndpoints.Run(http, async () =>
        {
            await trust.CancelRotationAsync(id, ct);
            await AuditAsync(runtimeFactory, http, $"取消网关 #{id} 证书轮换", ct);
            return Results.Ok(Describe(trust.Snapshot.Gateways[id], trust.EffectiveRevocationVersion));
        })).MarkConfigurationWrite();

        admin.MapPost("/{id:int}/certificate/rotate/promote", (int id, GatewayMtlsTrustStore trust,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, HttpContext http, CancellationToken ct) => GatewayEndpoints.Run(http, async () =>
        {
            await trust.PromotePendingAsync(id, null, ct);
            await AuditAsync(runtimeFactory, http, $"手动转正网关 #{id} 轮换证书", ct);
            return Results.Ok(Describe(trust.Snapshot.Gateways[id], trust.EffectiveRevocationVersion));
        })).MarkConfigurationWrite();

        admin.MapPost("/{id:int}/certificate/revoke", (int id, GatewayCenterService center,
            GatewayMtlsTrustStore trust, IDbContextFactory<RuntimeDbContext> runtimeFactory, HttpContext http, CancellationToken ct) => GatewayEndpoints.Run(http, async () =>
        {
            await EnsureGatewayExistsAsync(center, id, ct);
            await trust.RevokeAsync(id, ct);
            await AuditAsync(runtimeFactory, http, $"吊销网关 #{id} 客户端证书，吊销版本升至 {trust.Snapshot.RevocationVersion}", ct);
            return Results.Ok(new { gatewayId = id, revoked = true, revocationVersion = trust.EffectiveRevocationVersion });
        })).MarkConfigurationWrite();
    }

    private static async Task EnsureGatewayExistsAsync(GatewayCenterService center, int id, CancellationToken ct)
    {
        var items = await center.ListAsync(ct);
        if (!items.Any(x => x.Id == id)) throw new GatewayRequestException(404, "网关不存在");
    }

    private static void AssertDeclarationMatches(X509Certificate2 cert, int gatewayId)
    {
        if (GatewayCertificateIds.TryExtractGatewayId(cert) is int declared && declared != gatewayId)
            throw new GatewayRequestException(400, $"证书声明的网关编号为 {declared}，与路径中的 #{gatewayId} 不一致");
    }

    private static X509Certificate2 ParseCertificate(string? input)
    {
        var text = input?.Trim() ?? "";
        if (text.Length is < 64 or > 32768) throw new GatewayRequestException(400, "证书内容为空或过大");
        try
        {
            if (text.Contains("-----BEGIN CERTIFICATE-----", StringComparison.Ordinal))
            {
                var begin = text.IndexOf("-----BEGIN CERTIFICATE-----", StringComparison.Ordinal) + "-----BEGIN CERTIFICATE-----".Length;
                var end = text.IndexOf("-----END CERTIFICATE-----", begin, StringComparison.Ordinal);
                if (end < begin) throw new GatewayRequestException(400, "证书 PEM 格式无效");
                var body = new string(text[begin..end].Where(c => !char.IsWhiteSpace(c)).ToArray());
                return X509CertificateLoader.LoadCertificate(Convert.FromBase64String(body));
            }
            return X509CertificateLoader.LoadCertificate(Convert.FromBase64String(text));
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            throw new GatewayRequestException(400, "证书格式无效，请提供 PEM 或 Base64 DER");
        }
    }

    private static object Describe(GatewayCertificateBinding binding, int effectiveRevocationVersion)
    {
        var now = DateTime.Now;
        return new
        {
            binding.GatewayId,
            binding.Thumbprint,
            binding.SerialNumber,
            binding.Subject,
            binding.NotAfter,
            binding.IssuedVersion,
            expired = binding.NotAfter <= now,
            expiringSoon = binding.NotAfter <= now.AddDays(30),
            revoked = binding.IssuedVersion < effectiveRevocationVersion,
            effectiveRevocationVersion,
            pendingThumbprint = binding.PendingThumbprint,
            pendingNotAfter = binding.PendingNotAfter,
            pendingIssuedVersion = binding.PendingIssuedVersion,
            pendingExpiresTs = binding.PendingExpiresTs
        };
    }

    private static async Task AuditAsync(IDbContextFactory<RuntimeDbContext> runtimeFactory, HttpContext http, string action, CancellationToken ct)
    {
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        runtime.OperationLogs.Add(Audit.Change(http, action, "GatewayCertificate", null, null, null));
        await runtime.SaveChangesAsync(ct);
    }
}
