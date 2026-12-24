using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace Scada.Server.Auth;

/// <summary>
/// 浏览器会话 Cookie 签发与清除。
/// Refresh Cookie 只走 HttpOnly + SameSite=Strict（HTTPS 或强制策略下带 Secure），
/// 且 Path 限定 /api/auth，减少暴露面；CSRF Cookie 非 HttpOnly，供前端在同源下读取并回送自定义头。
/// 现场大量内网部署仍是明文 HTTP，Secure 按请求协议自动决定；需要强制 HTTPS 的部署设置 Jwt:RequireSecureCookies=true。
/// </summary>
public static class SessionCookies
{
    public static bool RequireSecure(HttpContext http, IOptions<JwtOptions> options) =>
        http.Request.IsHttps || options.Value.RequireSecureCookies;

    public static void IssueRefresh(HttpContext http, string token, DateTimeOffset expiresAt, bool secure)
    {
        http.Response.Cookies.Append(RefreshTokenStore.CookieName, token, new CookieOptions
        {
            HttpOnly = true,
            Secure = secure,
            SameSite = SameSiteMode.Strict,
            Path = "/api/auth",
            Expires = expiresAt,
            IsEssential = true
        });
    }

    public static void IssueCsrf(HttpContext http, string token, bool secure)
    {
        http.Response.Cookies.Append(RefreshTokenStore.CsrfCookieName, token, new CookieOptions
        {
            HttpOnly = false,
            Secure = secure,
            SameSite = SameSiteMode.Strict,
            Path = "/",
            IsEssential = true
        });
    }

    public static void Clear(HttpContext http, bool secure)
    {
        http.Response.Cookies.Delete(RefreshTokenStore.CookieName, new CookieOptions
        {
            HttpOnly = true, Secure = secure, SameSite = SameSiteMode.Strict, Path = "/api/auth"
        });
        http.Response.Cookies.Delete(RefreshTokenStore.CsrfCookieName, new CookieOptions
        {
            HttpOnly = false, Secure = secure, SameSite = SameSiteMode.Strict, Path = "/"
        });
    }
}
