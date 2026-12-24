using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Options;
using Scada.Core.Options;
using Scada.Core.Security;

namespace Scada.Server.Auth;

public sealed record GatewayCertificateResult(
    bool Succeeded,
    int GatewayId,
    string? KeyStamp,
    string? Failure,
    bool PromotedPending = false)
{
    public static GatewayCertificateResult Reject(string reason) => new(false, 0, null, reason);
}

/// <summary>
/// 网关客户端证书校验：有效期、EKU、根 CA 链、证书与网关 ID 绑定、吊销列表/版本号、双阶段提前轮换。
/// 任何一步失败都不回落到令牌认证，避免降级攻击。
/// </summary>
public sealed class GatewayClientCertificateValidator(
    IOptions<GatewaySettings> settings,
    GatewayMtlsTrustStore trust,
    TimeProvider? clock = null)
{
    public const string GatewayUriPrefix = GatewayCertificateIds.GatewayUriPrefix;
    public const string ClientAuthOid = GatewayCertificateIds.ClientAuthOid;
    public const string AnyEkuOid = GatewayCertificateIds.AnyEkuOid;
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public static int? TryExtractGatewayId(X509Certificate2 cert) => GatewayCertificateIds.TryExtractGatewayId(cert);

    public static bool HasClientAuthEku(X509Certificate2 cert) => GatewayCertificateIds.HasClientAuthEku(cert);

    public async Task<GatewayCertificateResult> ValidateAsync(X509Certificate2 cert, CancellationToken ct = default)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        // X509Certificate2.NotBefore/NotAfter 返回本地时间，必须转换到 UTC 再比较。
        if (cert.NotBefore.ToUniversalTime() > now || cert.NotAfter.ToUniversalTime() < now)
            return GatewayCertificateResult.Reject("网关客户端证书不在有效期内");
        if (!GatewayCertificateIds.HasClientAuthEku(cert))
            return GatewayCertificateResult.Reject("网关客户端证书缺少客户端认证用途");
        trust.Refresh();
        if (trust.IsRevoked(cert))
            return GatewayCertificateResult.Reject("网关客户端证书已吊销");

        var trustRoot = settings.Value.ClientCertificateCaPath;
        if (!string.IsNullOrWhiteSpace(trustRoot) && !IsChainTrusted(cert, trustRoot))
            return GatewayCertificateResult.Reject("网关客户端证书链不受信任");

        var snapshot = trust.Snapshot;
        var declared = GatewayCertificateIds.TryExtractGatewayId(cert);
        var binding = snapshot.Gateways.Values.FirstOrDefault(x =>
            x.MatchesActive(cert) ||
            (x.PendingThumbprint is { Length: > 0 } pending
                && string.Equals(pending, cert.Thumbprint, StringComparison.OrdinalIgnoreCase)
                && (string.IsNullOrEmpty(x.PendingSerialNumber) || string.Equals(x.PendingSerialNumber, cert.SerialNumber, StringComparison.OrdinalIgnoreCase))));
        if (binding is null)
            return GatewayCertificateResult.Reject("网关客户端证书未绑定到网关编号");
        if (declared is int embedded && embedded != binding.GatewayId)
            return GatewayCertificateResult.Reject("证书声明的网关编号与绑定不一致");

        var isPending = !binding.MatchesActive(cert);
        var issuedVersion = isPending ? binding.PendingIssuedVersion : binding.IssuedVersion;
        if (issuedVersion < trust.EffectiveRevocationVersion)
            return GatewayCertificateResult.Reject("网关客户端证书已被吊销版本作废");
        if (isPending)
        {
            if (binding.PendingExpiresTs <= _clock.GetUtcNow().ToUnixTimeMilliseconds())
                return GatewayCertificateResult.Reject("提前轮换宽限期已过，请重新登记证书");
            await trust.PromotePendingAsync(binding.GatewayId, cert.Thumbprint, ct).ConfigureAwait(false);
            return new GatewayCertificateResult(true, binding.GatewayId, "cert:" + cert.Thumbprint, null, true);
        }
        return new GatewayCertificateResult(true, binding.GatewayId, "cert:" + cert.Thumbprint, null);
    }

    private static bool IsChainTrusted(X509Certificate2 cert, string caPath)
    {
        try
        {
            var roots = new X509Certificate2Collection();
            roots.ImportFromPemFile(caPath);
            if (roots.Count == 0) return false;
            using var chain = new X509Chain();
            chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            chain.ChainPolicy.CustomTrustStore.AddRange(roots);
            // 吊销由网关自己的吊销版本与 CRL 管理，不走操作系统 CRL/OCSP 网络请求。
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            chain.ChainPolicy.VerificationFlags = X509VerificationFlags.NoFlag;
            return chain.Build(cert);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            return false;
        }
    }
}
