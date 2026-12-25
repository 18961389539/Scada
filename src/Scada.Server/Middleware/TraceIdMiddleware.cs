namespace Scada.Server.Middleware;

/// <summary>为每个 HTTP 请求建立、回写并透传 32 位十六进制 X-Trace-Id；静态资源、健康检查与错误响应同样适用。</summary>
public sealed class TraceIdMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var traceId = RequestTrace.Resolve(context);
        context.TraceIdentifier = traceId;
        using var scope = RequestTrace.Begin(traceId);
        context.Response.OnStarting(() =>
        {
            context.Response.Headers[RequestTrace.HeaderName] = traceId;
            return Task.CompletedTask;
        });
        context.Response.Headers[RequestTrace.HeaderName] = traceId;
        await next(context);
    }
}
