using System.Text.Json.Serialization;
using Scada.Core.Enums;
using Scada.Core.Security;

namespace Scada.Core.Entities;

public sealed class AcquisitionGateway
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public bool Enabled { get; set; } = true;
    [Sensitive]
    [JsonIgnore] public string TokenHash { get; set; } = "";
    [JsonIgnore] public Guid? SessionId { get; set; }
    [JsonIgnore] public Guid? InstanceId { get; set; }
    [JsonIgnore] public Guid? ActiveStreamId { get; set; }
    public long LeaseUntilTs { get; set; }
    public long LastSeenTs { get; set; }
    public string? AgentVersion { get; set; }
    public string CapabilitiesJson { get; set; } = "[]";
    public string? AppliedRevision { get; set; }
    public long PendingBatches { get; set; } = -1;
    public long PendingBytes { get; set; }
    public long? OldestPendingTs { get; set; }
    public string? LastError { get; set; }
    // 双阶段密钥轮换：第一阶段只登记待生效的新密钥（宽限期内旧密钥继续有效），
    // 目标机首次用新密钥通过认证（第二阶段）后才转正并作废旧密钥。
    [Sensitive]
    [JsonIgnore] public string? PendingTokenHash { get; set; }
    [JsonIgnore] public long PendingTokenExpiresTs { get; set; }
    [JsonIgnore] public long KeyRotationStartedTs { get; set; }
    [JsonIgnore] public string? KeyRotationStartedBy { get; set; }
    [JsonIgnore] public long? KeyRotationCompletedTs { get; set; }
    [JsonIgnore] public string? KeyRotationCompletedBy { get; set; }
}

public sealed class GatewayConfigurationRevision
{
    public int Id { get; set; }
    public int GatewayId { get; set; }
    public string Revision { get; set; } = "";
    public string SnapshotJson { get; set; } = "";
    public long CreatedTs { get; set; }
}

public sealed class GatewayDataStream
{
    public int GatewayId { get; set; }
    public Guid StreamId { get; set; }
    public long ReceivedThrough { get; set; }
    public string? LastPayloadHash { get; set; }
    public long ProcessedThrough { get; set; }
}

public sealed class GatewayInboxBatch
{
    public int GatewayId { get; set; }
    public Guid StreamId { get; set; }
    public long Sequence { get; set; }
    public Guid SessionId { get; set; }
    public int DeviceId { get; set; }
    public string Revision { get; set; } = "";
    public string PayloadJson { get; set; } = "";
    public string PayloadHash { get; set; } = "";
    public int PayloadBytes { get; set; }
    public long ReceivedTs { get; set; }
    public long NextAttemptTs { get; set; }
    public int Attempts { get; set; }
    // 非空表示该批次已被隔离为死信：不再参与处理，但保留原始载荷供管理员导出/清理。
    public long? DeadLetteredTs { get; set; }
    public string? ProcessingError { get; set; }
}

public sealed class GatewayArchiveCursor
{
    public int GatewayId { get; set; }
    public Guid StreamId { get; set; }
    public int TagId { get; set; }
    public long Ts { get; set; }
    public double Value { get; set; }
    public TagQuality Quality { get; set; }
    public string? Text { get; set; }
}

// 批次三阶段轨迹：网关提交（SubmittedTs = 网关批次时间）、中心收件（ReceivedTs）、历史完成（HistoryCompletedTs）。
// 只是最近批次的展示台账，收件、去重与序号推进仍以 GatewayInbox / GatewayDataStream 为准。
public sealed class GatewayBatchTrace
{
    public int GatewayId { get; set; }
    public Guid StreamId { get; set; }
    public long Sequence { get; set; }
    public int DeviceId { get; set; }
    public int PayloadBytes { get; set; }
    public long SubmittedTs { get; set; }
    public long ReceivedTs { get; set; }
    public long? HistoryCompletedTs { get; set; }
    public long? DeadLetteredTs { get; set; }
    public string? Failure { get; set; }
}

// 网关最近一次心跳上报的容量/暂停/命令日志快照（按网关覆盖保存 JSON）。
public sealed class GatewayStorageReportRow
{
    public int GatewayId { get; set; }
    public string ReportJson { get; set; } = "";
    public long UpdatedTs { get; set; }
}
