using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Engine.Control;
using Scada.Server.Auth;
using Scada.Server.Middleware;

namespace Scada.Server.Control;

/// <summary>控制类接口返回给前端的统一错误对象，字段与 ApiProblem 的核心字段保持一致。</summary>
public sealed record CommandErrorPayload(
    string Code,
    string Message,
    string TraceId,
    string Category,
    bool Retryable,
    IReadOnlyDictionary<string, object?> Details);

/// <summary>HTTP 到领域模型的薄适配层，避免业务规则直接依赖 HttpContext。</summary>
public static class ControlHttp
{
    public static ControlActor Actor(HttpContext http) => new(http.User.GetUserId(), http.User.GetUserName());

    /// <summary>
    /// 把控制闭环结果映射为统一错误对象。控制接口历史上以 HTTP 200 + success=false 返回拒绝/未知结果，
    /// 这里保留旧字段，同时补上稳定的 code/category/retryable/traceId/details，供 REST、MCP 与界面共用。
    /// </summary>
    public static CommandErrorPayload? MapError(HttpContext http, ControlSubmissionResult result, int tagId, IConfigSnapshot config)
    {
        var rawCode = string.IsNullOrWhiteSpace(result.ErrorCode) ? result.ResultCode : result.ErrorCode;
        if (result.Success || result.Pending || string.IsNullOrWhiteSpace(rawCode)) return null;
        var classification = result.ErrorClassification ?? ControlErrorClassifier.Classify(rawCode, result.Outcome);
        var traceId = RequestTrace.TraceId ?? RequestTrace.Resolve(http);
        var details = new Dictionary<string, object?>
        {
            ["tagId"] = tagId,
            ["commandId"] = result.CommandId?.ToString(),
            ["correlationId"] = result.CorrelationId,
            ["outcome"] = result.Outcome?.ToString(),
            ["requiresReconciliation"] = classification.RequiresReconciliation,
            ["deviceTimeout"] = classification.IsDeviceTimeout
        };
        if (config.TryGetTag(tagId, out var tag) && tag.DeviceId is int deviceId) details["deviceId"] = deviceId;
        if (classification.Code == ControlErrorClassifier.InterlockFailed || rawCode.Contains("emergency_stop", StringComparison.Ordinal))
            details["interlock"] = rawCode.Contains("emergency_stop", StringComparison.Ordinal)
                ? "EmergencyStop"
                : rawCode ?? classification.Code;
        return new CommandErrorPayload(
            classification.Code,
            result.Message,
            traceId,
            classification.CategoryName,
            classification.Retryable,
            details);
    }
}
