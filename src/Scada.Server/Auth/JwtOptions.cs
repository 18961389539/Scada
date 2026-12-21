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
    public int ExpireHours { get; set; } = 8;
    /// <summary>多人共用/公共工位上的会话保留上限（分钟）：比普通会话短，降低离岗后被继续使用的风险。</summary>
    public int SharedWorkstationExpireMinutes { get; set; } = 30;
}

public sealed class JwtTokenService
{
    private readonly JwtOptions _options;

    public JwtTokenService(Microsoft.Extensions.Options.IOptions<JwtOptions> options)
    {
        _options = options.Value;
    }

    public (string Token, DateTimeOffset ExpiresAt) Create(User user, bool sharedWorkstation = false)
    {
        var regularMinutes = Math.Max(_options.ExpireHours, 1) * 60;
        var sharedMinutes = Math.Max(_options.SharedWorkstationExpireMinutes, 1);
        var lifetime = sharedWorkstation ? Math.Min(sharedMinutes, regularMinutes) : regularMinutes;
        var expires = DateTimeOffset.UtcNow.AddMinutes(lifetime);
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
}
