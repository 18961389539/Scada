using Scada.Core.Security;

namespace Scada.Server.Middleware;

/// <summary>
/// 请求级 CorrelationId：优先沿用调用方传入的 X-Correlation-Id / X-Scada-Correlation-Id / Correlation-Id，
/// 写请求未提供时生成一个稳定关联号并回写响应头，供控制审计、命令账本、网关回执与日志查询串起全链路。
/// </summary>
public sealed class CorrelationMiddleware(RequestDelegate next)
{
    private static readonly string[] HeaderNames =
    [
        CorrelationContext.HeaderName,
        CorrelationContext.ScadaHeaderName,
        "Correlation-Id",
        "X-Request-Id"
    ];

    public async Task InvokeAsync(HttpContext http)
    {
        string? correlationId = null;
        foreach (var name in HeaderNames)
        {
            if (!http.Request.Headers.TryGetValue(name, out var values)) continue;
            correlationId = CorrelationContext.Normalize(values.ToString());
            if (correlationId is not null) break;
        }
        // 没有显式关联号时沿用当前 OTel TraceId：日志按 TraceId、审计按 CorrelationId
        // 查到的就是同一次请求，不再各生成一套编号。
        correlationId ??= CorrelationContext.CurrentTraceId;
        // 外部 REST 等在更外层已生成请求追踪号并写入响应头；沿用同一个编号，避免
        // X-Trace-Id 与 X-Correlation-Id 分叉。
        if (correlationId is null && RequestTrace.TraceId is { Length: 32 } requestTrace)
            correlationId = requestTrace;
        if (correlationId is null && IsWriteRequest(http))
            correlationId = CorrelationContext.NewId();
        using var scope = CorrelationContext.With(correlationId);
        if (correlationId is not null)
        {
            http.Response.OnStarting(() =>
            {
                http.Response.Headers[CorrelationContext.HeaderName] = correlationId;
                return Task.CompletedTask;
            });
            http.Response.Headers[CorrelationContext.HeaderName] = correlationId;
        }
        await next(http);
    }

    private static bool IsWriteRequest(HttpContext http) =>
        !HttpMethods.IsGet(http.Request.Method)
        && !HttpMethods.IsHead(http.Request.Method)
        && !HttpMethods.IsOptions(http.Request.Method)
        && !HttpMethods.IsTrace(http.Request.Method);
}
