using Scada.Core.Security;
using Scada.Server.Mcp;

namespace Scada.Server.Auth;

/// <summary>
/// 把请求身份放进 <see cref="AuditContext"/>：拦截器和手工审计读同一个来源，
/// 不会出现「拦截器记 mcp:lan、手工记空用户名」这种同一操作两种身份的情况。
/// </summary>
public sealed class AuditActorMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext http)
    {
        // 每个请求一个独立键：过滤器在 next 之后按同一个键读取是否产生过审计行。
        using var request = AuditContext.BeginRequest();
        using var _ = AuditContext.Begin(Resolve(http));
        // 请求头里的原因/命令号对本次请求产生的所有审计生效（显式传参优先）。
        using var __ = AuditContext.WithMetadata(
            http.Request.Headers["X-Scada-Reason"].ToString(),
            http.Request.Headers["X-Scada-Command-Id"].ToString());
        await next(http);
    }

    private static AuditActor Resolve(HttpContext http)
    {
        // MCP 端点没有登录态（靠来源网段与写开关限制），身份固定 mcp:lan。
        if (http.Request.Path.StartsWithSegments(McpEndpoints.Path))
            return new AuditActor(null, McpActors.McpActorName, "mcp");
        if (http.User.Identity?.IsAuthenticated == true)
        {
            // 来源带上客户端地址与工位标识：自动审计（拦截器）与手工审计看到同一个来源。
            var source = "http";
            var address = http.Connection.RemoteIpAddress?.ToString();
            var workstation = http.Request.Headers["X-Scada-Workstation"].ToString();
            if (!string.IsNullOrWhiteSpace(address) || !string.IsNullOrWhiteSpace(workstation))
            {
                var detail = string.IsNullOrWhiteSpace(workstation) ? address : $"{address}/{workstation}";
                source = $"{source}:{detail}";
            }
            if (source.Length > 100) source = source[..100];
            return new AuditActor(http.User.GetUserId(), http.User.GetUserName(), source);
        }
        return AuditActor.Anonymous;
    }
}
