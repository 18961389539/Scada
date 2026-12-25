using System.Diagnostics;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace Scada.Server.Middleware;

// 兜底处理器：业务未处理的异常统一记录日志并返回带追踪号的中文提示，避免默认英文 500 页面。
public sealed class UnhandledExceptionHandler(ILogger<UnhandledExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        if (httpContext.Response.HasStarted) return false;
        var traceId = RequestTrace.TraceId ?? RequestTrace.Resolve(httpContext);
        if (exception is Scada.Core.Licensing.LicenseQuotaException quota)
        {
            httpContext.Response.StatusCode = StatusCodes.Status400BadRequest;
            await httpContext.Response.WriteAsJsonAsync(new { code = "license_quota_exceeded", message = quota.Message, traceId }, cancellationToken);
            return true;
        }
        if (exception is PlatformNotSupportedException)
        {
            logger.LogWarning("请求命中当前平台不支持的能力 {Method} {Path}，追踪号 {TraceId}：{Reason}",
                httpContext.Request.Method, httpContext.Request.Path, traceId, exception.Message);
            httpContext.Response.StatusCode = StatusCodes.Status501NotImplemented;
            await httpContext.Response.WriteAsJsonAsync(new ProblemDetails
            {
                Status = StatusCodes.Status501NotImplemented,
                Title = "当前平台不支持该协议或能力",
                Detail = exception.Message,
                Instance = httpContext.Request.Path,
                Extensions = { ["code"] = "platform_not_supported", ["message"] = exception.Message, ["traceId"] = traceId }
            }, options: (System.Text.Json.JsonSerializerOptions?)null, contentType: "application/problem+json", cancellationToken: cancellationToken);
            return true;
        }
        if (exception is OperationCanceledException && httpContext.RequestAborted.IsCancellationRequested)
        {
            logger.LogDebug("请求已被客户端取消 {Method} {Path}，追踪号 {TraceId}", httpContext.Request.Method, httpContext.Request.Path, traceId);
            return true;
        }

        logger.LogError(exception, "未处理的异常 {Method} {Path}，追踪号 {TraceId}", httpContext.Request.Method, httpContext.Request.Path, traceId);
        const int status = StatusCodes.Status500InternalServerError;
        httpContext.Response.StatusCode = status;
        var message = $"服务器内部错误，请稍后重试（追踪号 {traceId}）";
        await httpContext.Response.WriteAsJsonAsync(new ProblemDetails
        {
            Status = status,
            Title = message,
            Instance = httpContext.Request.Path,
            Extensions = { ["code"] = "internal_error", ["message"] = message, ["traceId"] = traceId }
        }, options: (System.Text.Json.JsonSerializerOptions?)null, contentType: "application/problem+json", cancellationToken: cancellationToken);
        return true;
    }
}
