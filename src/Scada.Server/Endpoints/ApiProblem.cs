using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Scada.Core.Models;
using Scada.Server.Middleware;

namespace Scada.Server.Endpoints;

/// <summary>
/// 统一的 API 错误响应：RFC 9457 ProblemDetails（type/title/status/detail）+ 稳定错误码（code）、
/// 错误大类（category）、追踪号（traceId）、可重试标记（retryable）与结构化详情（details）。
/// 同时保留历史字段 message / issues：前端 serverMessage 与既有测试按它们读取，旧调用方无需同步升级。
/// 额外扩展字段（如 revision、errors、references）通过 <c>extra</c> 保留原字段名与值；
/// 兼容历史调用方把 details 放在 extra 中，会统一收敛到顶层 details 对象。
/// </summary>
public static class ApiProblem
{
    public const string ContentType = "application/problem+json";
    public const string VersionHeader = "X-Scada-Api-Version";
    public const string CurrentApiVersion = "1";
    private static readonly HashSet<string> ProblemPropertyKeys = new(StringComparer.Ordinal)
    {
        "type", "title", "status", "detail", "instance"
    };
    private static readonly HashSet<string> ContractKeys = new(StringComparer.Ordinal)
    {
        "code", "category", "message", "traceId", "issues"
    };

    public static IResult Create(
        int status,
        string code,
        string message,
        ScadaErrorCategory category,
        object? issues = null,
        string? traceId = null,
        object? details = null,
        bool? retryable = null,
        params (string Key, object? Value)[] extra)
    {
        var problem = new ProblemDetails
        {
            Type = "about:blank",
            Title = message,
            Status = status,
            Detail = message,
        };
        problem.Extensions["code"] = code;
        problem.Extensions["category"] = ScadaError.NameOf(category);
        problem.Extensions["message"] = message;
        if (issues is not null) problem.Extensions["issues"] = issues;
        var extraDetails = extra.FirstOrDefault(x => string.Equals(x.Key, "details", StringComparison.Ordinal));
        if (details is null && !string.IsNullOrEmpty(extraDetails.Key)) details = extraDetails.Value;
        var detailMap = details as IDictionary<string, object?>;
        if (details is null)
        {
            detailMap = new Dictionary<string, object?>(StringComparer.Ordinal);
            details = detailMap;
        }
        var definition = ApiErrorCatalog.Find(code);
        var extraRetryable = extra.FirstOrDefault(x => string.Equals(x.Key, "retryable", StringComparison.Ordinal));
        var extraRetryableValue = extraRetryable.Value is bool flag ? flag : (bool?)null;
        var effectiveRetryable = retryable
            ?? extraRetryableValue
            ?? definition?.Retryable
            ?? ApiErrorCatalog.IsRetryableStatus(status);
        problem.Extensions["retryable"] = effectiveRetryable;
        // 所有统一错误响应（含 4xx 业务错误）都必须带 traceId，便于按追踪号在日志中定位同一次请求。
        traceId = !string.IsNullOrWhiteSpace(traceId)
            ? traceId
            : RequestTrace.TraceId
                ?? (Activity.Current?.TraceId.ToHexString() is { Length: > 0 } activityTrace ? activityTrace : Guid.NewGuid().ToString("N"));
        problem.Extensions["traceId"] = traceId;
        foreach (var (key, value) in extra)
        {
            if (string.Equals(key, "details", StringComparison.Ordinal)
                || string.Equals(key, "retryable", StringComparison.Ordinal)
                || ContractKeys.Contains(key))
                continue;
            // ProblemDetails 已有同名 CLR 属性，扩展数据不能重复写 type/title/status/detail/instance，
            // 否则会出现重复 JSON 字段。将它们收进 details，保留调用方上下文且不破坏统一 status 数值。
            if (ProblemPropertyKeys.Contains(key))
            {
                if (detailMap is not null) detailMap[key] = value;
                continue;
            }
            problem.Extensions[key] = value;
        }
        problem.Extensions["details"] = details ?? new Dictionary<string, object?>();
        // 自定义 IResult 直接写出，避免依赖 RequestServices（中间件单元测试使用裸 DefaultHttpContext）。
        return new ProblemResult(problem, status);
    }

    public static IResult BadRequest(string message, object? issues = null, string code = "bad_request", params (string Key, object? Value)[] extra) =>
        Create(StatusCodes.Status400BadRequest, code, message, ScadaErrorCategory.Business, issues, extra: extra);

    public static IResult ValidationFailed(object issues, string message, object? details = null) =>
        Create(StatusCodes.Status400BadRequest, ApiErrorCodes.ValidationFailed, message, ScadaErrorCategory.Business, issues, details: details);

    public static IResult Unauthorized(string message, string code = "unauthorized", params (string Key, object? Value)[] extra) =>
        Create(StatusCodes.Status401Unauthorized, code, message, ScadaErrorCategory.Business, extra: extra);

    public static IResult Forbidden(string message, string code = "forbidden", params (string Key, object? Value)[] extra) =>
        Create(StatusCodes.Status403Forbidden, code, message, ScadaErrorCategory.Business, extra: extra);

    public static IResult NotFound(string message, string code = "not_found", params (string Key, object? Value)[] extra) =>
        Create(StatusCodes.Status404NotFound, code, message, ScadaErrorCategory.Business, extra: extra);

    public static IResult MethodNotAllowed(string message, string code = "method_not_allowed", params (string Key, object? Value)[] extra) =>
        Create(StatusCodes.Status405MethodNotAllowed, code, message, ScadaErrorCategory.Business, extra: extra);

    public static IResult Conflict(string message, object? issues = null, string code = "conflict", params (string Key, object? Value)[] extra)
    {
        // 组态修订号冲突是高频且前端需要特殊处理的场景：即使旧调用方没有显式传 code，
        // 也统一升级为配置版本冲突错误码；issues 内仍保留旧的 config.revision.conflict 供兼容。
        if (string.Equals(code, "conflict", StringComparison.Ordinal)
            && (string.Equals(message, Scada.Core.Configuration.ConfigRevision.ConflictMessage, StringComparison.Ordinal)
                || ContainsConfigRevisionConflict(issues)))
            code = ApiErrorCodes.ConfigRevisionConflict;
        return Create(StatusCodes.Status409Conflict, code, message, ScadaErrorCategory.Business, issues, extra: extra);
    }

    public static IResult Gone(string message, string code = "gone", params (string Key, object? Value)[] extra) =>
        Create(StatusCodes.Status410Gone, code, message, ScadaErrorCategory.Business, extra: extra);

    public static IResult TooManyRequests(string message, string code = "rate_limited", params (string Key, object? Value)[] extra) =>
        Create(StatusCodes.Status429TooManyRequests, code, message, ScadaErrorCategory.Communication, extra: extra);

    public static IResult InternalError(string message, string code = "internal_error", params (string Key, object? Value)[] extra) =>
        Create(StatusCodes.Status500InternalServerError, code, message, ScadaErrorCategory.Communication, extra: extra);

    public static IResult BadGateway(string message, string code = "bad_gateway", params (string Key, object? Value)[] extra) =>
        Create(StatusCodes.Status502BadGateway, code, message, ScadaErrorCategory.Communication, extra: extra);

    public static IResult ServiceUnavailable(string message, string code = "service_unavailable", params (string Key, object? Value)[] extra) =>
        Create(StatusCodes.Status503ServiceUnavailable, code, message, ScadaErrorCategory.Communication, extra: extra);

    public static IResult GatewayTimeout(string message, string code = "gateway_timeout", params (string Key, object? Value)[] extra) =>
        Create(StatusCodes.Status504GatewayTimeout, code, message, ScadaErrorCategory.Communication, extra: extra);

    /// <summary>按 HTTP 状态码给出默认稳定错误码；调用方显式传入 code 时以传入值为准。</summary>
    public static string CodeForStatus(int status) => status switch
    {
        StatusCodes.Status400BadRequest => "bad_request",
        StatusCodes.Status401Unauthorized => "unauthorized",
        StatusCodes.Status403Forbidden => "forbidden",
        StatusCodes.Status404NotFound => "not_found",
        StatusCodes.Status405MethodNotAllowed => "method_not_allowed",
        StatusCodes.Status408RequestTimeout => "request_timeout",
        StatusCodes.Status409Conflict => "conflict",
        StatusCodes.Status410Gone => "gone",
        StatusCodes.Status413PayloadTooLarge => "payload_too_large",
        StatusCodes.Status415UnsupportedMediaType => "unsupported_media_type",
        StatusCodes.Status422UnprocessableEntity => "unprocessable_entity",
        StatusCodes.Status428PreconditionRequired => "must_change_password",
        StatusCodes.Status429TooManyRequests => "rate_limited",
        StatusCodes.Status500InternalServerError => "internal_error",
        StatusCodes.Status501NotImplemented => "not_implemented",
        StatusCodes.Status502BadGateway => "bad_gateway",
        StatusCodes.Status503ServiceUnavailable => "service_unavailable",
        StatusCodes.Status504GatewayTimeout => "gateway_timeout",
        _ => "error",
    };

    /// <summary>状态码为运行期表达式（如 ex.Status）时使用：按状态码推导错误码与错误大类。</summary>
    public static IResult FromStatus(int status, string message, string? code = null, object? issues = null, params (string Key, object? Value)[] extra)
    {
        var effectiveCode = string.IsNullOrWhiteSpace(code) ? CodeForStatus(status) : code!;
        var category = ApiErrorCatalog.Find(effectiveCode)?.Category
            ?? (status >= 500 ? ScadaErrorCategory.Communication : ScadaErrorCategory.Business);
        return Create(status, effectiveCode, message, category, issues, extra: extra);
    }

    /// <summary>把未写入响应体的 4xx/5xx 状态码补成统一错误体，覆盖 Results.NotFound() 等历史空响应。</summary>
    public static async Task HandleStatusCodeAsync(StatusCodeContext context)
    {
        var http = context.HttpContext;
        var status = http.Response.StatusCode;
        if (status is < 400 or >= 600 || http.Response.HasStarted) return;
        var endpoint = http.GetEndpoint();
        var routeMissing = status == StatusCodes.Status404NotFound && endpoint is null;
        var (code, message, category, details) = status switch
        {
            StatusCodes.Status400BadRequest => (ApiErrorCodes.BadRequest, "请求参数无效", ScadaErrorCategory.Business, Details()),
            StatusCodes.Status401Unauthorized => (ApiErrorCodes.Unauthorized, "请先登录或提供有效凭据", ScadaErrorCategory.Business, Details()),
            StatusCodes.Status403Forbidden => (ApiErrorCodes.Forbidden, "当前账号无权执行该操作", ScadaErrorCategory.Business, Details()),
            StatusCodes.Status404NotFound when routeMissing => (ApiErrorCodes.RouteNotFound, "接口不存在", ScadaErrorCategory.Business, Details(("path", http.Request.Path.Value))),
            StatusCodes.Status404NotFound => (ApiErrorCodes.NotFound, "请求的资源不存在", ScadaErrorCategory.Business, Details()),
            StatusCodes.Status405MethodNotAllowed => (ApiErrorCodes.MethodNotAllowed, "请求方法不被允许", ScadaErrorCategory.Business, Details(("method", http.Request.Method))),
            StatusCodes.Status408RequestTimeout => (ApiErrorCodes.RequestTimeout, "请求处理超时，请稍后重试", ScadaErrorCategory.Communication, Details()),
            StatusCodes.Status409Conflict => (ApiErrorCodes.Conflict, "操作与当前状态冲突，请刷新后重试", ScadaErrorCategory.Business, Details()),
            StatusCodes.Status410Gone => (ApiErrorCodes.Gone, "请求的资源已不可用", ScadaErrorCategory.Business, Details()),
            StatusCodes.Status413PayloadTooLarge => (ApiErrorCodes.PayloadTooLarge, "请求体超过大小上限", ScadaErrorCategory.Business, Details()),
            StatusCodes.Status415UnsupportedMediaType => (ApiErrorCodes.UnsupportedMediaType, "不支持的请求内容类型", ScadaErrorCategory.Business, Details()),
            StatusCodes.Status422UnprocessableEntity => (ApiErrorCodes.UnprocessableEntity, "请求无法处理", ScadaErrorCategory.Business, Details()),
            StatusCodes.Status428PreconditionRequired => (ApiErrorCodes.MustChangePassword, "首次登录或密码已被重置，请先修改密码", ScadaErrorCategory.Business, Details()),
            StatusCodes.Status429TooManyRequests => (ApiErrorCodes.RateLimited, "请求过于频繁，请稍后重试", ScadaErrorCategory.Communication, Details()),
            StatusCodes.Status500InternalServerError => (ApiErrorCodes.InternalError, "服务器内部错误，请稍后重试", ScadaErrorCategory.Communication, Details()),
            StatusCodes.Status501NotImplemented => (ApiErrorCodes.NotImplemented, "请求的能力暂未实现", ScadaErrorCategory.Configuration, Details()),
            StatusCodes.Status502BadGateway => (ApiErrorCodes.BadGateway, "上游服务响应异常，请稍后重试", ScadaErrorCategory.Communication, Details()),
            StatusCodes.Status503ServiceUnavailable => (ApiErrorCodes.ServiceUnavailable, "服务暂不可用，请稍后重试", ScadaErrorCategory.Communication, Details()),
            StatusCodes.Status504GatewayTimeout => (ApiErrorCodes.RequestTimeout, "请求处理超时，请稍后重试", ScadaErrorCategory.Communication, Details()),
            _ => (CodeForStatus(status), "请求处理失败", status >= 500 ? ScadaErrorCategory.Communication : ScadaErrorCategory.Business, Details(("status", status)))
        };
        var result = Create(status, code, message, category, details: details);
        await result.ExecuteAsync(http);
    }

    private static Dictionary<string, object?> Details(params (string Key, object? Value)[] values) =>
        values.ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal);

    private static bool ContainsConfigRevisionConflict(object? issues)
    {
        if (issues is not System.Collections.IEnumerable enumerable || issues is string) return false;
        foreach (var item in enumerable)
        {
            var code = item switch
            {
                EndpointHelpers.ApiIssue issue => issue.Code,
                ValidationIssue issue => issue.Code,
                _ => item?.GetType().GetProperty("Code")?.GetValue(item) as string
            };
            if (string.Equals(code, Scada.Core.Configuration.ConfigRevision.ConflictCode, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private sealed class ProblemResult(ProblemDetails problem, int status) : IResult, IStatusCodeHttpResult
    {
        private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            Converters = { new JsonStringEnumConverter() }
        };

        public int? StatusCode => status;

        public Task ExecuteAsync(HttpContext httpContext)
        {
            httpContext.Response.StatusCode = status;
            return httpContext.Response.WriteAsJsonAsync(problem, JsonOptions, ContentType, httpContext.RequestAborted);
        }
    }
}

public static class ApiProblemEndpointExtensions
{
    /// <summary>一次性为端点声明多个 ProblemDetails 失败响应，补齐 OpenAPI 契约中的失败类型。</summary>
    public static RouteHandlerBuilder ProducesProblems(this RouteHandlerBuilder builder, params int[] statusCodes)
    {
        foreach (var statusCode in statusCodes) builder = builder.ProducesProblem(statusCode);
        return builder;
    }

    public static RouteGroupBuilder ProducesProblems(this RouteGroupBuilder builder, params int[] statusCodes)
    {
        foreach (var statusCode in statusCodes) builder = builder.ProducesProblem(statusCode);
        return builder;
    }
}
