using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using System.Security.Cryptography;
using Microsoft.IdentityModel.Tokens;
using Scada.Core.Entities;

namespace Scada.Server.Auth;

public sealed class JwtOptions
{
    public string Issuer { get; set; } = "ScadaServer";
    public string Audience { get; set; } = "ScadaWeb";
    public string Key { get; set; } = string.Empty;
    /// <summary>浏览器内存态短期 Access Token 有效期（分钟）：泄露窗口从小时级收敛到分钟级。</summary>
    public int AccessExpireMinutes { get; set; } = 15;
    /// <summary>公共工位内存态 Access Token 有效期（分钟）。</summary>
    public int SharedWorkstationAccessExpireMinutes { get; set; } = 5;
    /// <summary>HttpOnly Refresh Cookie 有效期（小时），每次续期滑动轮换。</summary>
    public int RefreshExpireHours { get; set; } = 8;
    /// <summary>公共工位 Refresh Cookie 有效期（分钟）。</summary>
    public int SharedWorkstationRefreshExpireMinutes { get; set; } = 30;
    /// <summary>桌面原生客户端（X-Scada-Client: desktop）长会话有效期（小时），仅用于可信本机进程。</summary>
    public int DesktopExpireHours { get; set; } = 8;
    /// <summary>HTTPS 部署可强制 Cookie 带 Secure；未开启时按请求协议自动决定，兼容局域网明文 HTTP。</summary>
    public bool RequireSecureCookies { get; set; }
    /// <summary>桌面原生会话的公共工位上限（分钟），兼容旧配置。</summary>
    public int SharedWorkstationExpireMinutes { get; set; } = 30;
    /// <summary>兼容旧配置：桌面原生会话有效期（小时）。</summary>
    public int ExpireHours { get; set; } = 8;
}

public sealed class JwtTokenService
{
    private readonly JwtOptions _options;

    public JwtTokenService(Microsoft.Extensions.Options.IOptions<JwtOptions> options)
    {
        _options = options.Value;
    }

    public (string Token, DateTimeOffset ExpiresAt) Create(User user, bool sharedWorkstation = false, bool desktopSession = false)
    {
        double lifetimeMinutes;
        if (desktopSession)
        {
            var regularMinutes = Math.Max(_options.DesktopExpireHours > 0 ? _options.DesktopExpireHours : _options.ExpireHours, 1) * 60;
            var sharedMinutes = Math.Max(_options.SharedWorkstationExpireMinutes, 1);
            lifetimeMinutes = sharedWorkstation ? Math.Min(sharedMinutes, regularMinutes) : regularMinutes;
        }
        else
        {
            var regularMinutes = Math.Max(_options.AccessExpireMinutes, 1);
            var sharedMinutes = Math.Max(_options.SharedWorkstationAccessExpireMinutes, 1);
            lifetimeMinutes = sharedWorkstation ? Math.Min(sharedMinutes, regularMinutes) : regularMinutes;
        }
        var expires = DateTimeOffset.UtcNow.AddMinutes(lifetimeMinutes);
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(ClaimTypes.Name, user.UserName),
            new(ClaimTypes.Role, user.Role.ToString()),
            new("credentialsVersion", CredentialsVersion(user)),
            new("displayName", user.DisplayName),
            // 令牌里带一份快照：中间件据此在改密前拦住其余接口，不必每个请求都回查数据库。
            new("mustChangePassword", user.MustChangePassword ? "true" : "false")
        };
        if (sharedWorkstation) claims.Add(new Claim("sharedWorkstation", "true"));
        if (desktopSession) claims.Add(new Claim("desktopSession", "true"));

        var credentials = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_options.Key)),
            SecurityAlgorithms.HmacSha256);

        var token = new JwtSecurityToken(
            issuer: _options.Issuer,
            audience: _options.Audience,
            claims: claims,
            notBefore: DateTime.UtcNow,
            expires: expires.UtcDateTime,
            signingCredentials: credentials);

        return (new JwtSecurityTokenHandler().WriteToken(token), expires);
    }

    public static string CredentialsVersion(User user) => CredentialsVersion(user.PasswordHash);

    public static string CredentialsVersion(string passwordHash) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(passwordHash)));
}

public static class ClaimsPrincipalExtensions
{
    public static int? GetUserId(this ClaimsPrincipal user) =>
        int.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    public static string GetUserName(this ClaimsPrincipal user) =>
        user.FindFirstValue(ClaimTypes.Name) ?? "unknown";

    public static string? GetSessionId(this ClaimsPrincipal user)
    {
        var jti = user.FindFirstValue(JwtRegisteredClaimNames.Jti);
        return string.IsNullOrWhiteSpace(jti) ? null : jti;
    }

    public static long? GetTokenExpiresTs(this ClaimsPrincipal user)
    {
        var exp = user.FindFirstValue(JwtRegisteredClaimNames.Exp);
        return long.TryParse(exp, out var seconds) ? seconds * 1000L : null;
    }

    public static bool GetSharedWorkstation(this ClaimsPrincipal user) =>
        string.Equals(user.FindFirstValue("sharedWorkstation"), "true", StringComparison.OrdinalIgnoreCase);

    public static bool GetDesktopSession(this ClaimsPrincipal user) =>
        string.Equals(user.FindFirstValue("desktopSession"), "true", StringComparison.OrdinalIgnoreCase);
}
