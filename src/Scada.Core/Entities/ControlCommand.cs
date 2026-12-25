using System.ComponentModel.DataAnnotations.Schema;

namespace Scada.Core.Entities;

/// <summary>
/// 控制命令的统一持久模型。HTTP/界面/自动化提交时先在这里占位，记录请求时的用户、设备、目标值和
/// 有效期，再在真正下发前（本机队列出队、网关授权）重新核对全部现场条件。状态与结果码只由
/// <see cref="Scada.Engine.Control.ControlExecutionGuard"/> 与 <see cref="Scada.Engine.Control.ControlCommandStore"/>
/// 推进，避免“入口校验通过、真正执行时条件已变化”的命令继续动作。
/// </summary>
public sealed class ControlCommand
{
    public Guid Id { get; set; }
    [NotMapped] public Guid CommandId { get => Id; set => Id = value; }
    public string IdempotencyKey { get; set; } = "";
    public string IdempotencyScope { get; set; } = "";
    public int? UserId { get; set; }
    public string UserName { get; set; } = "";
    public int DeviceId { get; set; }
    public int TagId { get; set; }
    public string PayloadType { get; set; } = "Number";
    public double RequestedValue { get; set; }
    public string? RequestedText { get; set; }
    public long RequestedAt { get; set; }
    public long ExpireAt { get; set; }
    /// <summary>请求时捕获或客户端指定的期望现场状态（设备统一状态与控制模式，格式 state|mode）。</summary>
    public string? ExpectedDeviceState { get; set; }
    /// <summary>请求时的联锁/许可表达式引用值与满足性快照（JSON），用于审计与事故复盘。</summary>
    public string? InterlockSnapshot { get; set; }
    public ControlCommandStatus Status { get; set; } = ControlCommandStatus.Pending;
    public long? ExecutedAt { get; set; }
    public long? CompletedAt { get; set; }
    public string? ResultCode { get; set; }
    public string? ResultMessage { get; set; }
    /// <summary>首次结果的完整回执 JSON；同幂等键重放时直接返回，不再次下发。</summary>
    public string? ResultJson { get; set; }
    public string? CorrelationId { get; set; }
    /// <summary>
    /// 执行槽位：开始执行时写入设备编号，完成/拒绝时清空。唯一索引使同一设备在同一时刻最多只有
    /// 一条 Executing 命令，跨进程也不会因并发提交同时动作。
    /// </summary>
    public string? ExecutionSlot { get; set; }
}

public enum ControlCommandStatus
{
    Pending = 0,
    Executing = 1,
    Completed = 2,
    Failed = 3,
    Rejected = 4,
    Expired = 5,
    Unknown = 6
}
