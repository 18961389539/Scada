using System.Data.Common;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Configuration;
using Scada.Core.Licensing;
using Scada.Core.Models;
using Scada.Engine.OeeCost;
using Scada.Engine.Templates;
using Scada.Server.Endpoints;

namespace Scada.Server.Middleware;

// 兜底处理器：所有未处理异常统一映射为稳定错误码，并带 traceId/details/retryable。
// 规则与响应构造集中在 ApiProblem，避免各中间件各写一套 JSON 形状。
public sealed class UnhandledExceptionHandler(ILogger<UnhandledExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        if (httpContext.Response.HasStarted) return false;
        var traceId = RequestTrace.TraceId ?? RequestTrace.Resolve(httpContext);
        var method = httpContext.Request.Method;
        var path = httpContext.Request.Path;

        if (exception is LicenseQuotaException quota)
        {
            logger.LogWarning("授权容量拒绝 {Method} {Path}，追踪号 {TraceId}：{Reason}", method, path, traceId, quota.Message);
            var problem = ApiProblem.Create(
                StatusCodes.Status400BadRequest,
                ApiErrorCodes.LicenseQuotaExceeded,
                quota.Message,
                ScadaErrorCategory.Business,
                traceId: traceId,
                retryable: false);
            await problem.ExecuteAsync(httpContext);
            return true;
        }
        if (exception is PlatformNotSupportedException)
        {
            logger.LogWarning("请求命中当前平台不支持的能力 {Method} {Path}，追踪号 {TraceId}：{Reason}", method, path, traceId, exception.Message);
            var problem = ApiProblem.Create(
                StatusCodes.Status501NotImplemented,
                ApiErrorCodes.PlatformNotSupported,
                exception.Message,
                ScadaErrorCategory.Configuration,
                traceId: traceId,
                retryable: false);
            await problem.ExecuteAsync(httpContext);
            return true;
        }
        // 请求体 JSON 解析失败、Content-Type 不支持等模型绑定错误是客户端问题，不能吞成 500。
        if (exception is BadHttpRequestException badRequest)
        {
            var badRequestStatus = badRequest.StatusCode is >= 400 and < 500 ? badRequest.StatusCode : StatusCodes.Status400BadRequest;
            logger.LogWarning("请求格式无效 {Method} {Path}，追踪号 {TraceId}，状态 {Status}", method, path, traceId, badRequestStatus);
            var code = badRequestStatus switch
            {
                StatusCodes.Status413PayloadTooLarge => ApiErrorCodes.PayloadTooLarge,
                StatusCodes.Status415UnsupportedMediaType => ApiErrorCodes.UnsupportedMediaType,
                _ => ApiErrorCodes.BadRequest
            };
            var problem = ApiProblem.Create(
                badRequestStatus,
                code,
                "请求格式无效",
                ScadaErrorCategory.Business,
                traceId: traceId,
                details: new Dictionary<string, object?> { ["status"] = badRequestStatus });
            await problem.ExecuteAsync(httpContext);
            return true;
        }
        if (exception is OperationCanceledException && httpContext.RequestAborted.IsCancellationRequested)
        {
            logger.LogDebug("请求已被客户端取消 {Method} {Path}，追踪号 {TraceId}", method, path, traceId);
            return true;
        }
        if (exception is OperationCanceledException)
        {
            logger.LogWarning("请求处理超时 {Method} {Path}，追踪号 {TraceId}", method, path, traceId);
            var problem = ApiProblem.Create(
                StatusCodes.Status504GatewayTimeout,
                ApiErrorCodes.RequestTimeout,
                "请求处理超时，请稍后重试",
                ScadaErrorCategory.Communication,
                traceId: traceId,
                retryable: true);
            await problem.ExecuteAsync(httpContext);
            return true;
        }
        if (exception is ConfigRevisionConflictException)
        {
            logger.LogWarning("组态版本冲突 {Method} {Path}，追踪号 {TraceId}：{Reason}", method, path, traceId, exception.Message);
            var problem = ApiProblem.Create(
                StatusCodes.Status409Conflict,
                ApiErrorCodes.ConfigRevisionConflict,
                exception.Message,
                ScadaErrorCategory.Business,
                traceId: traceId,
                details: new Dictionary<string, object?> { ["field"] = ConfigRevision.Field },
                retryable: false);
            await problem.ExecuteAsync(httpContext);
            return true;
        }
        if (exception is OeeLossCostRevisionException oeeRevision)
        {
            logger.LogWarning("OEE 成本配置版本冲突 {Method} {Path}，追踪号 {TraceId}", method, path, traceId);
            var problem = ApiProblem.Create(
                StatusCodes.Status409Conflict,
                ApiErrorCodes.VersionConflict,
                exception.Message,
                ScadaErrorCategory.Business,
                traceId: traceId,
                details: new Dictionary<string, object?> { ["currentRevision"] = oeeRevision.CurrentRevision },
                retryable: false);
            await problem.ExecuteAsync(httpContext);
            return true;
        }
        if (exception is TemplateOperationException template)
        {
            var httpStatus = template.Status is >= 400 and < 500 ? template.Status : StatusCodes.Status400BadRequest;
            var code = httpStatus switch
            {
                StatusCodes.Status404NotFound => ApiErrorCodes.NotFound,
                StatusCodes.Status409Conflict => ApiErrorCodes.StateConflict,
                _ => ApiErrorCodes.ValidationFailed
            };
            logger.LogWarning("对象模板操作失败 {Method} {Path}，追踪号 {TraceId}，状态 {Status}", method, path, traceId, httpStatus);
            var problem = ApiProblem.Create(
                httpStatus,
                code,
                template.Message,
                ScadaErrorCategory.Business,
                traceId: traceId,
                details: template.Details);
            await problem.ExecuteAsync(httpContext);
            return true;
        }
        if (exception is DbUpdateConcurrencyException)
        {
            logger.LogWarning("数据库并发冲突 {Method} {Path}，追踪号 {TraceId}", method, path, traceId);
            var problem = ApiProblem.Create(
                StatusCodes.Status409Conflict,
                ApiErrorCodes.ConcurrencyConflict,
                "数据已被其他用户修改，请刷新后重试",
                ScadaErrorCategory.Business,
                traceId: traceId,
                details: new Dictionary<string, object?> { ["reason"] = "stale_write" },
                retryable: false);
            await problem.ExecuteAsync(httpContext);
            return true;
        }
        if ((exception is DbUpdateException update && IsTimeout(update))
            || (exception is DbException databaseException && IsTimeout(databaseException)))
        {
            logger.LogWarning("数据库写入超时 {Method} {Path}，追踪号 {TraceId}", method, path, traceId);
            var problem = ApiProblem.Create(
                StatusCodes.Status504GatewayTimeout,
                ApiErrorCodes.DatabaseTimeout,
                "数据库操作超时，请稍后重试",
                ScadaErrorCategory.Communication,
                traceId: traceId,
                retryable: true);
            await problem.ExecuteAsync(httpContext);
            return true;
        }
        if (exception is DbUpdateException or DbException)
        {
            logger.LogError(exception, "数据库异常 {Method} {Path}，追踪号 {TraceId}", method, path, traceId);
            var problem = ApiProblem.Create(
                StatusCodes.Status503ServiceUnavailable,
                ApiErrorCodes.DatabaseUnavailable,
                "数据库暂不可用，请稍后重试",
                ScadaErrorCategory.Communication,
                traceId: traceId,
                retryable: true);
            await problem.ExecuteAsync(httpContext);
            return true;
        }
        if (exception is TimeoutException)
        {
            logger.LogWarning("外部设备响应超时 {Method} {Path}，追踪号 {TraceId}", method, path, traceId);
            var problem = ApiProblem.Create(
                StatusCodes.Status504GatewayTimeout,
                ApiErrorCodes.ExternalDeviceTimeout,
                "外部设备响应超时，请稍后重试",
                ScadaErrorCategory.Communication,
                traceId: traceId,
                retryable: true);
            await problem.ExecuteAsync(httpContext);
            return true;
        }

        logger.LogError(exception, "未处理的异常 {Method} {Path}，追踪号 {TraceId}", method, path, traceId);
        const int statusCode = StatusCodes.Status500InternalServerError;
        var message = $"服务器内部错误，请稍后重试（追踪号 {traceId}）";
        var problemResult = ApiProblem.Create(
            statusCode,
            ApiErrorCodes.InternalError,
            message,
            ScadaErrorCategory.Communication,
            traceId: traceId,
            retryable: true);
        await problemResult.ExecuteAsync(httpContext);
        return true;
    }

    private static bool IsTimeout(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
            if (current is TimeoutException) return true;
        return false;
    }
}
