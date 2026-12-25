namespace Scada.Core.Entities;

/// <summary>
/// 本机设备的控制命令。与网关命令共用“先落库再下发”：相同编号只执行一次，结果未知时不再写。
/// 数值与文本命令共用同一张账本，用 PayloadType 区分载荷类型、ContentHash 比对内容标识；
/// 旧记录没有这两列，按数值解释。
/// </summary>
public sealed class LocalControlCommand
{
    public Guid Id { get; set; }
    public int DeviceId { get; set; }
    public int TagId { get; set; }
    public double Value { get; set; }
    public int? UserId { get; set; }
    public string UserName { get; set; } = "";
    public string? IdempotencyKey { get; set; }
    public string PayloadType { get; set; } = "Number";
    public string? Text { get; set; }
    public string? ContentHash { get; set; }
    public string? ExpectedDeviceState { get; set; }
    public string? InterlockSnapshot { get; set; }
    public long? ExpireAt { get; set; }
    public string State { get; set; } = "Pending";
    public int Attempt { get; set; }
    public string? ResultJson { get; set; }
    public string? ErrorCode { get; set; }
    public string? ResultCode { get; set; }
    public string? CorrelationId { get; set; }
    public long CreatedTs { get; set; }
    public long? ExecutedAt { get; set; }
    public long? CompletedTs { get; set; }
}
