using Scada.Core.Models;

namespace Scada.Core.Entities;

/// <summary>
/// 统一设备状态变更记录（运行库，只追加）。每次状态切换保存触发原因、前后状态、发生时间、
/// 相关错误、自动恢复动作与操作者，供设备状态历史接口、审计与故障复盘使用。
/// </summary>
public class DeviceStateTransition
{
    public long Id { get; set; }
    public int DeviceId { get; set; }
    public string DeviceName { get; set; } = "";
    /// <summary>collector（本机采集）或 gateway（网关代采）。</summary>
    public string Source { get; set; } = "collector";
    /// <summary>触发事件短码，如 connect_failed / poll_ok / manual_reconnect。</summary>
    public string Trigger { get; set; } = "";
    /// <summary>触发原因（人类可读）。</summary>
    public string Reason { get; set; } = "";
    public DeviceState PreviousState { get; set; }
    public DeviceState CurrentState { get; set; }
    public long OccurredTs { get; set; }
    public string? Error { get; set; }
    public string? RecoveryAction { get; set; }
    public string Operator { get; set; } = "system";
    public string? CorrelationId { get; set; }
}
