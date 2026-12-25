using Microsoft.AspNetCore.Diagnostics;
using Scada.Core.Models;
using Scada.Engine.History;
using Scada.Server.Endpoints;

namespace Scada.Server.Middleware;

public sealed class HistoryQueryExceptionHandler(ILogger<HistoryQueryExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        if (exception is not HistoryQueryException query) return false;
        var status = query.Code switch
        {
            "history_query_busy" => StatusCodes.Status503ServiceUnavailable,
            "history_query_timeout" => StatusCodes.Status504GatewayTimeout,
            _ => StatusCodes.Status422UnprocessableEntity
        };
        var traceId = RequestTrace.TraceId ?? RequestTrace.Resolve(httpContext);
        logger.LogWarning("History query rejected: {Code} {Method} {Path}, traceId={TraceId}",
            query.Code, httpContext.Request.Method, httpContext.Request.Path, traceId);
        if (status == StatusCodes.Status503ServiceUnavailable) httpContext.Response.Headers.RetryAfter = "5";
        var category = status is StatusCodes.Status503ServiceUnavailable or StatusCodes.Status504GatewayTimeout
            ? ScadaErrorCategory.Communication
            : ScadaErrorCategory.Business;
        var result = ApiProblem.Create(
            status,
            query.Code,
            query.Message,
            category,
            traceId: traceId,
            details: new Dictionary<string, object?> { ["scope"] = "history_query" },
            retryable: category == ScadaErrorCategory.Communication);
        await result.ExecuteAsync(httpContext);
        return true;
    }
}
