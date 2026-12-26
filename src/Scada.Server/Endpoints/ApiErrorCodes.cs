using System.Collections.Frozen;
using Scada.Core.Models;

namespace Scada.Server.Endpoints;

/// <summary>
/// 跨 REST / MCP / 后台任务复用的稳定错误码。错误码只使用小写蛇形命名，
/// 一旦发布不得改名；展示文案与错误码分离，前端和脚本只按 code/category/retryable 判断。
/// </summary>
public static class ApiErrorCodes
{
    public const string BadRequest = "bad_request";
    public const string InvalidArgument = "invalid_argument";
    public const string ValidationFailed = "validation_failed";
    public const string InvalidCursor = "invalid_cursor";
    public const string InvalidTraceId = "invalid_trace_id";
    public const string UnsupportedApiVersion = "unsupported_api_version";
    public const string ApiVersionSunset = "api_version_sunset";
    public const string InvalidIdempotencyKey = "invalid_idempotency_key";
    public const string InvalidPrecondition = "invalid_precondition";
    public const string PayloadTooLarge = "payload_too_large";
    public const string RequestTooLarge = "request_too_large";
    public const string UnsupportedMediaType = "unsupported_media_type";

    public const string Unauthorized = "unauthorized";
    public const string InvalidCredentials = "invalid_credentials";
    public const string Forbidden = "forbidden";
    public const string CsrfInvalid = "csrf_invalid";
    public const string LicenseBlocked = "license_blocked";
    public const string LicenseQuotaExceeded = "license_quota_exceeded";
    public const string MustChangePassword = "must_change_password";

    public const string NotFound = "not_found";
    public const string RouteNotFound = "route_not_found";
    public const string MethodNotAllowed = "method_not_allowed";
    public const string Gone = "gone";

    public const string Conflict = "conflict";
    public const string StateConflict = "state_conflict";
    public const string ConfigRevisionConflict = "config_revision_conflict";
    public const string VersionConflict = "version_conflict";
    public const string ConcurrencyConflict = "concurrency_conflict";
    public const string DatabaseConflict = "database_conflict";
    public const string IdempotencyKeyConflict = "idempotency_key_conflict";
    public const string IdempotencyInProgress = "idempotency_in_progress";

    public const string DatabaseUnavailable = "database_unavailable";
    public const string DatabaseTimeout = "database_timeout";
    public const string DeviceTimeout = "device_timeout";
    public const string ExternalDeviceTimeout = "external_device_timeout";
    public const string RequestTimeout = "request_timeout";
    public const string GatewayTimeout = "gateway_timeout";
    public const string BadGateway = "bad_gateway";
    public const string ServiceUnavailable = "service_unavailable";
    public const string StandbyReadOnly = "standby_read_only";
    public const string RateLimited = "rate_limited";
    public const string InternalError = "internal_error";
    public const string PlatformNotSupported = "platform_not_supported";
    public const string NotImplemented = "not_implemented";
    public const string UnprocessableEntity = "unprocessable_entity";

    public const string BusinessRuleFailed = "business_rule_failed";
    public const string ControlInterlockFailed = "control_interlock_failed";
    public const string ControlFeedbackTimeout = "control.feedback_timeout";
    public const string ControlCommandResultUnknown = "control.command.result_unknown";
    public const string ControlDeviceLocal = "control.device_local";
    public const string ControlLockoutNoOperate = "control.lockout_no_operate";
    public const string ControlLockoutMaintenance = "control.lockout_maintenance";
    public const string ControlConfirmRequired = "control.confirm_required";
    public const string ControlTagNotFound = "control.tag_not_found";
    public const string ControlOutputsDisabled = "control.outputs_disabled";
    public const string ControlStandby = "control.standby";

    public const string QueryBudgetExhausted = "query_budget_exhausted";
    public const string HistoryQueryBusy = "history_query_busy";
    public const string HistoryQueryTimeout = "history_query_timeout";
    public const string HistoryQueryReadLimit = "history_query_read_limit";
    public const string ExportRowLimitExceeded = "export_row_limit_exceeded";
    public const string OutputLimitExceeded = "output_limit_exceeded";
}

/// <summary>错误码元数据：HTTP 状态码、错误大类与是否可安全重试。</summary>
public sealed record ApiErrorDefinition(string Code, int Status, ScadaErrorCategory Category, bool Retryable);

/// <summary>
/// 稳定错误码目录。已知错误码按目录给出统一的 category/retryable；
/// 业务模块自定义的错误码仍可透传，默认按 HTTP 状态码（4xx 不可重试、5xx/429 可重试）兜底。
/// 文档位置：docs/api-errors.md#错误码目录。
/// </summary>
public static class ApiErrorCatalog
{
    private static readonly FrozenDictionary<string, ApiErrorDefinition> Definitions = Build();

    public static IReadOnlyDictionary<string, ApiErrorDefinition> All => Definitions;

    public static bool TryGet(string? code, out ApiErrorDefinition definition)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            definition = default!;
            return false;
        }
        return Definitions.TryGetValue(code, out definition!);
    }

    public static ApiErrorDefinition? Find(string? code) =>
        !string.IsNullOrWhiteSpace(code) && Definitions.TryGetValue(code, out var definition) ? definition : null;

    public static bool IsRetryableStatus(int status) =>
        status is StatusCodes.Status408RequestTimeout
            or StatusCodes.Status429TooManyRequests
            or StatusCodes.Status502BadGateway
            or StatusCodes.Status503ServiceUnavailable
            or StatusCodes.Status504GatewayTimeout;

    private static FrozenDictionary<string, ApiErrorDefinition> Build()
    {
        var definitions = new List<ApiErrorDefinition>
        {
            New(ApiErrorCodes.BadRequest, 400, ScadaErrorCategory.Business),
            New(ApiErrorCodes.InvalidArgument, 400, ScadaErrorCategory.Configuration),
            New(ApiErrorCodes.ValidationFailed, 400, ScadaErrorCategory.Business),
            New(ApiErrorCodes.InvalidCursor, 400, ScadaErrorCategory.Business),
            New(ApiErrorCodes.InvalidTraceId, 400, ScadaErrorCategory.Business),
            New(ApiErrorCodes.UnsupportedApiVersion, 400, ScadaErrorCategory.Configuration),
            New(ApiErrorCodes.ApiVersionSunset, 410, ScadaErrorCategory.Configuration),
            New(ApiErrorCodes.InvalidIdempotencyKey, 400, ScadaErrorCategory.Business),
            New(ApiErrorCodes.InvalidPrecondition, 400, ScadaErrorCategory.Business),
            New(ApiErrorCodes.PayloadTooLarge, 413, ScadaErrorCategory.Business),
            New(ApiErrorCodes.RequestTooLarge, 413, ScadaErrorCategory.Business),
            New(ApiErrorCodes.UnsupportedMediaType, 415, ScadaErrorCategory.Business),

            New(ApiErrorCodes.Unauthorized, 401, ScadaErrorCategory.Business),
            New(ApiErrorCodes.InvalidCredentials, 401, ScadaErrorCategory.Business),
            New(ApiErrorCodes.Forbidden, 403, ScadaErrorCategory.Business),
            New(ApiErrorCodes.CsrfInvalid, 403, ScadaErrorCategory.Business),
            New(ApiErrorCodes.LicenseBlocked, 403, ScadaErrorCategory.Business),
            New(ApiErrorCodes.LicenseQuotaExceeded, 400, ScadaErrorCategory.Business),
            New(ApiErrorCodes.MustChangePassword, 428, ScadaErrorCategory.Business),

            New(ApiErrorCodes.NotFound, 404, ScadaErrorCategory.Business),
            New(ApiErrorCodes.RouteNotFound, 404, ScadaErrorCategory.Business),
            New(ApiErrorCodes.MethodNotAllowed, 405, ScadaErrorCategory.Business),
            New(ApiErrorCodes.Gone, 410, ScadaErrorCategory.Business),

            New(ApiErrorCodes.Conflict, 409, ScadaErrorCategory.Business),
            New(ApiErrorCodes.StateConflict, 409, ScadaErrorCategory.Business),
            New(ApiErrorCodes.ConfigRevisionConflict, 409, ScadaErrorCategory.Business),
            New(ApiErrorCodes.VersionConflict, 409, ScadaErrorCategory.Business),
            New(ApiErrorCodes.ConcurrencyConflict, 409, ScadaErrorCategory.Business),
            New(ApiErrorCodes.DatabaseConflict, 409, ScadaErrorCategory.Business),
            New(ApiErrorCodes.IdempotencyKeyConflict, 409, ScadaErrorCategory.Business),
            New(ApiErrorCodes.IdempotencyInProgress, 409, ScadaErrorCategory.Communication, retryable: true),

            New(ApiErrorCodes.DatabaseUnavailable, 503, ScadaErrorCategory.Communication, retryable: true),
            New(ApiErrorCodes.DatabaseTimeout, 504, ScadaErrorCategory.Communication, retryable: true),
            New(ApiErrorCodes.DeviceTimeout, 504, ScadaErrorCategory.Communication, retryable: true),
            New(ApiErrorCodes.ExternalDeviceTimeout, 504, ScadaErrorCategory.Communication, retryable: true),
            New(ApiErrorCodes.RequestTimeout, 504, ScadaErrorCategory.Communication, retryable: true),
            New(ApiErrorCodes.GatewayTimeout, 504, ScadaErrorCategory.Communication, retryable: true),
            New(ApiErrorCodes.BadGateway, 502, ScadaErrorCategory.Communication, retryable: true),
            New(ApiErrorCodes.ServiceUnavailable, 503, ScadaErrorCategory.Communication, retryable: true),
            New(ApiErrorCodes.StandbyReadOnly, 503, ScadaErrorCategory.Communication, retryable: true),
            New(ApiErrorCodes.RateLimited, 429, ScadaErrorCategory.Communication, retryable: true),
            New(ApiErrorCodes.InternalError, 500, ScadaErrorCategory.Communication, retryable: true),
            New(ApiErrorCodes.PlatformNotSupported, 501, ScadaErrorCategory.Configuration),
            New(ApiErrorCodes.NotImplemented, 501, ScadaErrorCategory.Configuration),
            New(ApiErrorCodes.UnprocessableEntity, 422, ScadaErrorCategory.Business),

            New(ApiErrorCodes.BusinessRuleFailed, 422, ScadaErrorCategory.Business),
            // 控制反馈超时属于通信超时，传输层可重试；控制命令本身必须先核对现场结果，
            // 因此 details.requiresReconciliation=true，前端不会自动重发。
            New(ApiErrorCodes.ControlFeedbackTimeout, 504, ScadaErrorCategory.Communication, retryable: true),
            New(ApiErrorCodes.ControlCommandResultUnknown, 504, ScadaErrorCategory.Communication, retryable: true),
            New(ApiErrorCodes.ControlInterlockFailed, 409, ScadaErrorCategory.Business),
            New(ApiErrorCodes.ControlDeviceLocal, 409, ScadaErrorCategory.Business),
            New(ApiErrorCodes.ControlLockoutNoOperate, 409, ScadaErrorCategory.Business),
            New(ApiErrorCodes.ControlLockoutMaintenance, 409, ScadaErrorCategory.Business),
            New(ApiErrorCodes.ControlConfirmRequired, 409, ScadaErrorCategory.Business),
            New(ApiErrorCodes.ControlTagNotFound, 404, ScadaErrorCategory.Business),
            New(ApiErrorCodes.ControlOutputsDisabled, 503, ScadaErrorCategory.Business),
            New(ApiErrorCodes.ControlStandby, 409, ScadaErrorCategory.Business),

            New(ApiErrorCodes.QueryBudgetExhausted, 503, ScadaErrorCategory.Communication, retryable: true),
            New(ApiErrorCodes.HistoryQueryBusy, 503, ScadaErrorCategory.Communication, retryable: true),
            New(ApiErrorCodes.HistoryQueryTimeout, 504, ScadaErrorCategory.Communication, retryable: true),
            New(ApiErrorCodes.HistoryQueryReadLimit, 422, ScadaErrorCategory.Business),
            New(ApiErrorCodes.ExportRowLimitExceeded, 422, ScadaErrorCategory.Business),
            New(ApiErrorCodes.OutputLimitExceeded, 413, ScadaErrorCategory.Business),
        };
        return definitions.ToFrozenDictionary(x => x.Code, StringComparer.Ordinal);
    }

    private static ApiErrorDefinition New(string code, int status, ScadaErrorCategory category, bool retryable = false) =>
        new(code, status, category, retryable);
}
