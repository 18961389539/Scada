using Scada.Core.Models;

namespace Scada.Engine.Control;

/// <summary>
/// 控制结果的统一错误分类。只依赖错误码和结果状态，不依赖 HTTP 或界面文案，
/// 因此 REST、MCP、脚本和后台任务可以复用同一套“设备超时 / 业务拒绝”判断。
/// </summary>
public sealed record ControlErrorClassification(
    string Code,
    ScadaErrorCategory Category,
    bool Retryable,
    bool RequiresReconciliation,
    bool IsDeviceTimeout)
{
    public string CategoryName => ScadaError.NameOf(Category);
    public bool IsBusinessRejection => Category == ScadaErrorCategory.Business;
}

public static class ControlErrorClassifier
{
    public const string InterlockFailed = "control_interlock_failed";
    public const string FeedbackTimeout = "control.feedback_timeout";
    public const string CommandResultUnknown = "control.command.result_unknown";
    public const string DeviceLocal = "control.device_local";
    public const string LockoutNoOperate = "control.lockout_no_operate";
    public const string LockoutMaintenance = "control.lockout_maintenance";
    public const string ConfirmRequired = "control.confirm_required";

    public static ControlErrorClassification Classify(string? errorCode, GatewayCommandOutcome? outcome = null)
    {
        var raw = string.IsNullOrWhiteSpace(errorCode) ? null : errorCode.Trim();
        var code = Normalize(raw);
        if (code is null)
        {
            return outcome == GatewayCommandOutcome.Unknown
                ? new(CommandResultUnknown, ScadaErrorCategory.Communication, Retryable: true, RequiresReconciliation: true, IsDeviceTimeout: false)
                : new("control.rejected", ScadaErrorCategory.Business, Retryable: false, RequiresReconciliation: false, IsDeviceTimeout: false);
        }

        if (code is FeedbackTimeout)
            return new(code, ScadaErrorCategory.Communication, Retryable: true, RequiresReconciliation: true, IsDeviceTimeout: true);

        if (code is CommandResultUnknown or "control.release.unknown" or "control.command.reconcile_unknown" or "control.emergency_stop_unknown")
            return new(code, ScadaErrorCategory.Communication, Retryable: true, RequiresReconciliation: true, IsDeviceTimeout: false);

        if (code is "control.feedback_quality" or "control.feedback_stale" or "control.feedback_cancelled" or "control.feedback_unknown")
            return new(code, ScadaErrorCategory.Communication, Retryable: false, RequiresReconciliation: true, IsDeviceTimeout: false);

        if (code is "control.execution_exception" or "control.momentary.persistence_failed" or "control.momentary.lease_leftover"
            or "control.momentary.release_failed" or "control.validation_unavailable" or "control.audit_unavailable")
            return new(code, ScadaErrorCategory.Communication, Retryable: true, RequiresReconciliation: true, IsDeviceTimeout: false);

        if (code is "control.standby" or "control.command_in_progress" or "control.command.in_progress"
            or "control.device_busy" or "control.device_offline")
            return new(code, ScadaErrorCategory.Communication, Retryable: true, RequiresReconciliation: false, IsDeviceTimeout: false);

        // 其余控制错误均为业务规则拒绝：命令未下发，重试同一命令不会自动成功。
        return new(code, ScadaErrorCategory.Business, Retryable: false, RequiresReconciliation: false, IsDeviceTimeout: false);
    }

    private static string? Normalize(string? raw) => raw switch
    {
        null or "" => null,
        "permit.condition" or "control.interlock_unmet" => InterlockFailed,
        "control.emergency_stop" => InterlockFailed,
        "lockout.noOperate" => LockoutNoOperate,
        "lockout.maintenance" => LockoutMaintenance,
        "device.local" => DeviceLocal,
        "control.confirm_required" => ConfirmRequired,
        "tag.readonly" => "control.tag_not_physical",
        "tag.notWritable" => "control.tag_not_writable",
        "tag.notString" => "control.use_text_write",
        "device.disabled" => "control.device_unavailable",
        "node.standby" => "control.standby",
        "quality.unavailable" => "control.quality_unavailable",
        "quality.simulated" => "control.quality_simulated",
        "value.invalid" or "value.textEmpty" => "control.value_invalid",
        "value.textTooLong" => "control.value_too_long",
        "limit.range" => "control.limit_range",
        "limit.step" => "control.limit_step",
        "reference.unavailable" => "control.reference_unavailable",
        _ => raw
    };
}
