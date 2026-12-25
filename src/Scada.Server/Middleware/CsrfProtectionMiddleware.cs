using System.Security.Cryptography;
using System.Text;
using Scada.Server.Auth;
using Scada.Server.Endpoints;

namespace Scada.Server.Middleware;

/// <summary>
/// 写操作 CSRF 防护（双重提交 Cookie + 自定义头 + Origin/Referer 同源校验）。
///
/// 触发条件：请求携带浏览器会话 Cookie（scada_csrf / scada_refresh）且方法为非安全方法。
/// 外部 REST（/api/v1）、MCP（/api/mcp）、网关代理认证（Gateway 方案或 mTLS 客户端证书）
/// 使用各自的独立凭据，不走浏览器 Cookie，因此不纳入本中间件。
/// 仅携带 Authorization: Bearer 的原生客户端与测试注入凭据属于显式凭据，不存在跨站自动附带的风险。
/// </summary>
public sealed class CsrfProtectionMiddleware(
    RequestDelegate next,
    IRefreshTokenStore refreshTokens,
    ILogger<CsrfProtectionMiddleware> logger)
{
    private static readonly PathString[] ExemptPrefixes =
    [
        "/api/v1",
        "/api/mcp",
        // 登录/演示会话建立新会话，不消费已有 Cookie；口令本身就是凭据。
        "/api/auth/login",
        "/api/auth/demo-session",
        "/api/auth/site-info"
    ];

    public async Task InvokeAsync(HttpContext http)
    {
        if (HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method)
            || HttpMethods.IsOptions(http.Request.Method) || HttpMethods.IsTrace(http.Request.Method)
            || !http.Request.Path.StartsWithSegments("/api")
            || ExemptPrefixes.Any(prefix => http.Request.Path.StartsWithSegments(prefix))
            || IsGatewayAgent(http))
        {
            await next(http);
            return;
        }

        var csrfCookie = http.Request.Cookies[RefreshTokenStore.CsrfCookieName];
        var refreshCookie = http.Request.Cookies[RefreshTokenStore.CookieName];
        // 没有浏览器会话 Cookie：请求凭据只能是显式的 Bearer/API Key，CSRF 不适用。
        if (string.IsNullOrEmpty(csrfCookie) && string.IsNullOrEmpty(refreshCookie))
        {
            await next(http);
            return;
        }

        var header = http.Request.Headers[RefreshTokenStore.CsrfHeaderName].ToString();
        var session = await refreshTokens.FindAsync(refreshCookie, http.RequestAborted);
        var sessionBound = session is null || FixedTimeEquals(header, session.CsrfToken);
        // 已轮换/失效的 Refresh Cookie 不在这里 403 截断：让 /api/auth/refresh 继续执行重用检测并整族吊销。
        if (string.IsNullOrEmpty(header)
            || !FixedTimeEquals(header, csrfCookie)
            || !sessionBound
            || !OriginAllowed(http))
        {
            logger.LogWarning("CSRF 校验拒绝：{Method} {Path}", http.Request.Method, http.Request.Path);
            await ApiProblem.Create(
                StatusCodes.Status403Forbidden,
                ApiErrorCodes.CsrfInvalid,
                "CSRF 校验失败，请刷新页面后重试",
                Scada.Core.Models.ScadaErrorCategory.Business,
                retryable: false).ExecuteAsync(http);
            return;
        }

        await next(http);
    }

    private static bool IsGatewayAgent(HttpContext http)
    {
        var auth = http.Request.Headers.Authorization.ToString();
        return auth.StartsWith("Gateway ", StringComparison.OrdinalIgnoreCase)
            || http.Connection.ClientCertificate is not null;
    }

    private static bool FixedTimeEquals(string? a, string? b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
        var left = SHA256.HashData(Encoding.UTF8.GetBytes(a));
        var right = SHA256.HashData(Encoding.UTF8.GetBytes(b));
        return CryptographicOperations.FixedTimeEquals(left, right);
    }

    private static bool OriginAllowed(HttpContext http)
    {
        var origin = http.Request.Headers.Origin.ToString();
        if (string.IsNullOrWhiteSpace(origin) || string.Equals(origin, "null", StringComparison.OrdinalIgnoreCase))
        {
            var referer = http.Request.Headers.Referer.ToString();
            if (!Uri.TryCreate(referer, UriKind.Absolute, out var refererUri))
                // 没有 Origin/Referer 的非浏览器客户端仍须通过双重提交头校验。
                return true;
            origin = refererUri.GetLeftPart(UriPartial.Authority);
        }
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri)) return false;
        var source = uri.GetLeftPart(UriPartial.Authority);
        var self = $"{http.Request.Scheme}://{http.Request.Host}";
        if (string.Equals(source, self, StringComparison.OrdinalIgnoreCase)) return true;
        // 与 CORS "web" 策略保持一致：Vite 开发服务器的两个同源入口。
        return string.Equals(source, "http://localhost:5173", StringComparison.OrdinalIgnoreCase)
            || string.Equals(source, "http://127.0.0.1:5173", StringComparison.OrdinalIgnoreCase);
    }
}
