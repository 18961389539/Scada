using System.Globalization;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Scada.Core.Options;
using Scada.Data;
using Scada.Server.Services;

namespace Scada.Server.Auth;

public sealed class GatewayAuthenticationHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder,
    IDbContextFactory<ConfigDbContext> factory, IOptions<GatewaySettings> settings, IOptions<ScadaSettings> scada, TimeProvider? clock = null)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "GatewayAgent";
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.IsHttps && !(settings.Value.AllowLoopbackHttp && Context.Connection.RemoteIpAddress is { } address && IPAddress.IsLoopback(address)))
            return AuthenticateResult.Fail("网关连接必须使用 HTTPS");

        var (certificate, owned, certificateError) = ResolveClientCertificate();
        if (certificateError is not null) return AuthenticateResult.Fail(certificateError);

        // 呈现了证书或已进入 Strict 模式时，一律走 mTLS 路径；校验失败绝不静默回落到令牌。
        if (certificate is not null || settings.Value.MtlsMode == GatewayMtlsMode.Strict)
        {
            if (certificate is null) return AuthenticateResult.Fail("网关连接必须提供客户端证书");
            try
            {
                var validator = Context.RequestServices.GetService<GatewayClientCertificateValidator>();
                if (validator is null) return AuthenticateResult.Fail("网关客户端证书校验器未就绪");
                var result = await validator.ValidateAsync(certificate, Context.RequestAborted);
                if (!result.Succeeded) return AuthenticateResult.Fail(result.Failure ?? "网关客户端证书无效");
                await using var db = await factory.CreateDbContextAsync(Context.RequestAborted);
                var gateway = await db.Gateways.AsNoTracking().SingleOrDefaultAsync(x => x.Id == result.GatewayId && x.Enabled, Context.RequestAborted);
                if (gateway is null) return AuthenticateResult.Fail("网关身份不存在或已停用");
                var claims = new[]
                {
                    new Claim("gateway-id", result.GatewayId.ToString(CultureInfo.InvariantCulture)),
                    new Claim("gateway-key-stamp", result.KeyStamp!),
                    new Claim("gateway-auth", "mtls")
                };
                return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims, SchemeName)), SchemeName));
            }
            finally { if (owned) certificate.Dispose(); }
        }

        // 过渡方案：既有 Authorization: Gateway <gatewayId>:<token> 在 Transition 模式下继续有效。
        var header = Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Gateway ", StringComparison.OrdinalIgnoreCase)) return AuthenticateResult.NoResult();
        if (header.Length > 300) return AuthenticateResult.Fail("网关身份无效");
        var parts = header[8..].Split(':', 2);
        if (parts.Length != 2 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id < 1
            || parts[1].Length is < 40 or > 256 || parts[1].Any(x => !char.IsAsciiLetterOrDigit(x) && x is not ('-' or '_'))) return AuthenticateResult.Fail("网关身份无效");
        await using var tokenDb = await factory.CreateDbContextAsync(Context.RequestAborted);
        var tokenGateway = await tokenDb.Gateways.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && x.Enabled, Context.RequestAborted);
        if (tokenGateway is null || tokenGateway.TokenHash.Length != 64 || !tokenGateway.TokenHash.All(Uri.IsHexDigit))
            return AuthenticateResult.Fail("网关身份无效或已停用");
        var presented = GatewayCenterService.TokenHash(parts[1]);
        // 双阶段轮换：宽限期内的待生效密钥与当前密钥一样可以通过认证；转正（作废旧密钥）发生在首次成功认证的业务入口。
        var pendingValid = tokenGateway.PendingTokenHash is { Length: 64 } pending && pending.All(Uri.IsHexDigit)
            && tokenGateway.PendingTokenExpiresTs > (clock ?? TimeProvider.System).GetUtcNow().ToUnixTimeMilliseconds();
        var current = CryptographicOperations.FixedTimeEquals(Convert.FromHexString(tokenGateway.TokenHash), Convert.FromHexString(presented));
        var pendingMatch = pendingValid && CryptographicOperations.FixedTimeEquals(Convert.FromHexString(tokenGateway.PendingTokenHash!), Convert.FromHexString(presented));
        if (!current && !pendingMatch) return AuthenticateResult.Fail("网关身份无效或已停用");
        var stamp = current ? tokenGateway.TokenHash : tokenGateway.PendingTokenHash!;
        var tokenClaims = new[] { new Claim("gateway-id", id.ToString(CultureInfo.InvariantCulture)), new Claim("gateway-key-stamp", stamp) };
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(tokenClaims, SchemeName)), SchemeName));
    }

    private (X509Certificate2? Certificate, bool Owned, string? Error) ResolveClientCertificate()
    {
        if (Context.Connection.ClientCertificate is { } direct) return (direct, false, null);
        var config = settings.Value;
        if (!config.TrustProxyClientCert) return (null, false, null);
        var headerName = string.IsNullOrWhiteSpace(config.ProxyClientCertHeader) ? "X-Scada-Client-Cert" : config.ProxyClientCertHeader;
        if (!Request.Headers.TryGetValue(headerName, out var header) || string.IsNullOrWhiteSpace(header.ToString()))
            return (null, false, null);
        var remote = Context.Connection.RemoteIpAddress;
        var known = scada.Value.ReverseProxy.KnownProxies;
        if (remote is null || known.Length == 0 || !known.Any(x => IPAddress.TryParse(x.Trim(), out var proxy) && proxy.Equals(remote)))
            return (null, false, "不可信代理转发的客户端证书被拒绝");
        var encoded = header.ToString().Trim();
        if (encoded.Length > 16 * 1024) return (null, false, "代理转发的客户端证书过大");
        try
        {
            var data = Convert.FromBase64String(encoded);
            return (X509CertificateLoader.LoadCertificate(data), true, null);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            return (null, false, "代理转发的客户端证书格式无效");
        }
    }
}
