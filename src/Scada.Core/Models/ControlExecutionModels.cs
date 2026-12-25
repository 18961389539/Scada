namespace Scada.Core.Models;

/// <summary>
/// 控制命令最终执行校验与控制命令账本共用的稳定结果码。
/// 入口校验、本机队列出队、网关授权、设备实际写入前都返回同一套码，调用方不需要按中文文案判断原因。
/// </summary>
public static class ControlResultCodes
{
    public const string Ok = "control.ok";
    public const string UserInvalid = "control.user_invalid";
    public const string UserDisabled = "control.user_disabled";
    public const string PermissionRevoked = "control.permission_revoked";
    public const string DeviceUnavailable = "control.device_unavailable";
    public const string DeviceOffline = "control.device_offline";
    public const string DeviceStateBlocked = "control.device_state_blocked";
    public const string DeviceLocal = "control.device_local";
    public const string DeviceBusy = "control.device_busy";
    public const string DeviceStateChanged = "control.device_state_changed";
    public const string EmergencyStop = "control.emergency_stop";
    public const string EmergencyStopUnknown = "control.emergency_stop_unknown";
    public const string InterlockUnmet = "control.interlock_unmet";
    public const string ReferenceUnavailable = "control.reference_unavailable";
    public const string CommandExpired = "control.command_expired";
    public const string CommandInProgress = "control.command.in_progress";
    public const string CommandAlreadyTerminal = "control.command.already_terminal";
    public const string CommandResultUnknown = "control.command.result_unknown";
    public const string PayloadConflict = "control.command.payload_conflict";
    public const string ValidationUnavailable = "control.validation_unavailable";
    public const string TagNotFound = "control.tag_not_found";
    public const string TagNotPhysical = "control.tag_not_physical";
    public const string TagNotWritable = "control.tag_not_writable";
    public const string ValueInvalid = "control.value_invalid";
    public const string LimitExceeded = "control.limit_exceeded";
    public const string RateExceeded = "control.rate_exceeded";
    public const string LockoutNoOperate = "control.lockout_no_operate";
    public const string LockoutMaintenance = "control.lockout_maintenance";
    public const string NodeStandby = "control.standby";
    public const string AuditUnavailable = "control.audit_unavailable";
}

/// <summary>
/// 最终执行前校验的结果。Allowed=false 时 ResultCode 必为稳定错误码；Allowed=true 时携带本次校验时
/// 的设备状态描述与联锁快照，供命令账本持久化。
/// </summary>
public sealed record ControlGuardDecision(
    bool Allowed,
    string? ResultCode,
    string? Message,
    string? DeviceStateDescriptor = null,
    string? InterlockSnapshot = null)
{
    public static ControlGuardDecision Allow(string? deviceStateDescriptor = null, string? interlockSnapshot = null) =>
        new(true, ControlResultCodes.Ok, null, deviceStateDescriptor, interlockSnapshot);

    public static ControlGuardDecision Deny(string resultCode, string message) =>
        new(false, resultCode, message);
}

/// <summary>执行前校验所需的最小命令上下文；由 ControlSubmission / 本机账本 / 网关命令表统一构造。</summary>
public sealed record ControlExecutionRequest(
    Guid CommandId,
    string IdempotencyKey,
    int? UserId,
    string UserName,
    int DeviceId,
    int TagId,
    double Value,
    string? Text,
    long RequestedAt,
    long ExpireAt,
    string? ExpectedDeviceState = null,
    string? InterlockSnapshot = null,
    bool Service = false,
    bool SkipBusyCheck = false);

/// <summary>控制命令账本的一次占位/重放结果。</summary>
public sealed record ControlCommandReservation(
    bool Proceed,
    bool Replay,
    Guid CommandId,
    Scada.Core.Entities.ControlCommand? Command = null,
    ControlGuardDecision? ReplayDecision = null,
    string? ResultCode = null,
    string? Message = null,
    GatewayCommandResult? Result = null,
    string? CorrelationId = null);

public sealed record ControlCommandDraft(
    Guid CommandId,
    string IdempotencyKey,
    string IdempotencyScope,
    int? UserId,
    string UserName,
    int DeviceId,
    int TagId,
    string PayloadType,
    double Value,
    string? Text,
    long RequestedAt,
    long ExpireAt,
    string? ExpectedDeviceState,
    string? InterlockSnapshot,
    string? CorrelationId);
