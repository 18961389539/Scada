using Scada.Core.Enums;
using System.Text.Json.Serialization;

namespace Scada.Core.Entities;

public enum TraceabilitySnSource { Plc = 0, WebScan = 1, Tcp = 2, Serial = 3 }
public enum TraceabilitySnFormat { Numeric = 0, AsciiLowByteFirst = 1, AsciiHighByteFirst = 2 }
public enum TraceabilityTcpMode { Client = 0, Server = 1 }
public enum TraceabilityScanTerminator { CrLf = 0, Lf = 1, Cr = 2 }
public enum TraceabilityScanEncoding { Utf8 = 0, Ascii = 1 }
public enum TraceabilityOutcome { NotEvaluated = 0, Passed = 1, Failed = 2, Unknown = 3 }
public enum TraceabilityRunKind { Normal = 0, Rework = 1, Retest = 2 }
public enum TraceabilityAttemptKind { Capture = 0, Retry = 1, ReplyRetry = 2, Rework = 3, Retest = 4 }
public enum TraceabilityFailureKind
{
    None = 0,
    MissingSn = 1,
    Duplicate = 2,
    ReadFailed = 3,
    AwaitingPlc = 4,
    PersistenceFailed = 5,
    Interrupted = 6,
    Other = 99
}

public sealed record TraceabilityScannerOptions
{
    public TraceabilityTcpMode TcpMode { get; init; }
    public string Host { get; init; } = "127.0.0.1";
    public int Port { get; init; } = 9004;
    public string SerialPort { get; init; } = "COM1";
    public int BaudRate { get; init; } = 9600;
    public int DataBits { get; init; } = 8;
    public SerialParity Parity { get; init; }
    public SerialStopBits StopBits { get; init; } = SerialStopBits.One;
    public TraceabilityScanTerminator Terminator { get; init; }
    public TraceabilityScanEncoding Encoding { get; init; }
    // TCP Server 模式的来源 IP 允许名单（地址或 CIDR）。空表示不限制。
    public IReadOnlyList<string> AllowedSources { get; init; } = [];
}

public sealed class TraceabilityJob : IAuditedEntity
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public bool Enabled { get; set; }
    public int TriggerTagId { get; set; }
    // 可选工位循环号/设备事务号寄存器：同循环重试复用原记录，新循环（含返工）追加。
    public int? CycleTagId { get; set; }
    public TraceabilitySnSource SnSource { get; set; }
    public TraceabilitySnFormat SnFormat { get; set; }
    public string SnTagIdsJson { get; set; } = "[]";
    public string ScannerOptionsJson { get; set; } = "{}";
    public string FieldsJson { get; set; } = "[]";
    public int ScanExpirySeconds { get; set; } = 300;
    // 启用后，同一任务在 DuplicateCheckWindowDays 内已采集过的 SN 视为重码：拒绝采集并应答 PLC 3。
    public bool DuplicateCheckEnabled { get; set; }
    public int DuplicateCheckWindowDays { get; set; } = 10;
    // 默认拒绝仿真值入库；开启后演练采集须打上 Simulated，且不得进入正式检索默认视图。
    public bool AllowSimulated { get; set; }
    public long Revision { get; set; } = 1;

    [JsonIgnore] public string AuditTargetType => "TraceabilityJob";
    [JsonIgnore] public string AuditLabel => "追溯任务";
    [JsonIgnore] public string AuditName => Name;
}

/// <summary>Maps a captured inspection value to a product outcome, independently of PLC acknowledgement.</summary>
public sealed record TraceabilityOutcomeMapping(double PassValue, double FailValue)
{
    public TraceabilityOutcome Evaluate(double value) =>
        value == PassValue ? TraceabilityOutcome.Passed : value == FailValue ? TraceabilityOutcome.Failed : TraceabilityOutcome.Unknown;
}

public sealed record TraceabilityField(string Name, int TagId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TraceabilityOutcomeMapping? OutcomeMapping = null);
public sealed record TraceabilityValue(string Name, int TagId, double Value, string? Unit,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TraceabilityOutcome? Outcome = null,
    long? Ts = null, long? SourceTs = null, TagQuality? Quality = null, bool? Simulated = null);

public sealed class TraceabilityRecord
{
    public long Id { get; set; }
    public Guid CycleId { get; set; }
    public int JobId { get; set; }
    public int AreaId { get; set; }
    public string JobName { get; set; } = "";
    public string Sn { get; set; } = "";
    // 原始 SN 与规范化结果分列保留；带前导零或超长 SN 走文本路径，不转数值。
    public string RawSn { get; set; } = "";
    public string NormalizedSn { get; set; } = "";
    public string SnPath { get; set; } = "";
    public string CycleNo { get; set; } = "";
    public long Ts { get; set; }
    public long? SampledTs { get; set; }
    public string ValuesJson { get; set; } = "[]";
    public TraceabilityOutcome Outcome { get; set; }
    public bool Acknowledged { get; set; }
    public bool Simulated { get; set; }
    public long JobRevision { get; set; }
    public TraceabilitySnSource? SnSource { get; set; }
    public TraceabilityRunKind RunKind { get; set; }
    public long? OriginalRecordId { get; set; }
    // 追溯任务规则快照指纹（字段映射/判定映射/重码策略的版本化依据）。
    public string RuleSnapshotHash { get; set; } = "";
}

public sealed class TraceabilityAttempt
{
    public Guid Id { get; set; }
    public int JobId { get; set; }
    public string JobName { get; set; } = "";
    public int AreaId { get; set; }
    public int? DeviceId { get; set; }
    public string? Sn { get; set; }
    public string RawSn { get; set; } = "";
    public string NormalizedSn { get; set; } = "";
    public string SnPath { get; set; } = "";
    public string CycleNo { get; set; } = "";
    public TraceabilityAttemptKind Kind { get; set; }
    public Guid? RetryOfAttemptId { get; set; }
    public long? RetryOfRecordId { get; set; }
    public long? RecordId { get; set; }
    public int RetryCount { get; set; }
    public string Reason { get; set; } = "";
    public long StartedTs { get; set; }
    public long? ClosedTs { get; set; }
    public int Reply { get; set; }
    public bool Acknowledged { get; set; }
    public TraceabilityFailureKind FailureKind { get; set; }
    public long? DuplicateOfRecordId { get; set; }
    public int? WindowDays { get; set; }
    public string? Error { get; set; }
}

// 待用 SN：扫码后到 PLC 触发前的绑定。写入运行库，进程重启后可恢复，避免只存在内存里丢失。
public sealed class TraceabilityPendingScan
{
    public int JobId { get; set; }
    public string Sn { get; set; } = "";
    public string RawSn { get; set; } = "";
    public string? CycleNo { get; set; }
    public long ExpiresTs { get; set; }
    public long Revision { get; set; }
    public TraceabilityRunKind RunKind { get; set; }
    public long? OriginalRecordId { get; set; }
}

public enum TraceabilityScanEventKind { Received = 0, Triggered = 1, Expired = 2, Cleared = 3, Rejected = 4 }

// 扫码接收流水：记录每次扫码的到达、触发、过期与清除，供「查不到记录」诊断长期追溯。
public sealed class TraceabilityScanEvent
{
    public long Id { get; set; }
    public int JobId { get; set; }
    public string JobName { get; set; } = "";
    public int AreaId { get; set; }
    public string Sn { get; set; } = "";
    public string? CycleNo { get; set; }
    public TraceabilityScanEventKind Kind { get; set; }
    public TraceabilityRunKind RunKind { get; set; }
    public long Ts { get; set; }
    public string? Detail { get; set; }
}

public sealed class TraceabilityJobVersion
{
    public int JobId { get; set; }
    public long Revision { get; set; }
    public string SnapshotJson { get; set; } = "{}";
    public long CreatedTs { get; set; }
    public string CreatedBy { get; set; } = "";
}

public sealed class TraceabilityManualRecord
{
    public long Id { get; set; }
    public long? OriginalRecordId { get; set; }
    public Guid? AttemptId { get; set; }
    public int JobId { get; set; }
    public int AreaId { get; set; }
    public string JobName { get; set; } = "";
    public string Sn { get; set; } = "";
    public string RawSn { get; set; } = "";
    public string NormalizedSn { get; set; } = "";
    public string? CycleNo { get; set; }
    public long Ts { get; set; }
    public string ValuesJson { get; set; } = "[]";
    public TraceabilityOutcome Outcome { get; set; }
    public string Source { get; set; } = "Manual";
    public string Reason { get; set; } = "";
    public string Status { get; set; } = CorrectionApprovalStatuses.Approved;
    public bool RequiresApproval { get; set; }
    public string OperatorUserId { get; set; } = "";
    public string Operator { get; set; } = "";
    public long CreatedTs { get; set; }
    public string? ApprovedBy { get; set; }
    public long? ApprovedTs { get; set; }
    public string? ApprovalNote { get; set; }
}

// 原材料批次：单件生产全过程视图按产品 SN 关联原材料批次，并支持批次反查受影响产品。
public sealed class TraceabilityMaterialLot
{
    public int Id { get; set; }
    public int AreaId { get; set; } = Area.DefaultId;
    public string LotNo { get; set; } = "";
    public string MaterialCode { get; set; } = "";
    public string MaterialName { get; set; } = "";
    public string Supplier { get; set; } = "";
    public string CreatedBy { get; set; } = "";
    public long CreatedTs { get; set; }
    public long UpdatedTs { get; set; }
}

// 原材料批次与产品 SN 的投料绑定：一条记录代表一次投料/绑定事件，只追加不覆盖。
public sealed class TraceabilityMaterialBinding
{
    public long Id { get; set; }
    public int LotId { get; set; }
    public string Sn { get; set; } = "";
    public int AreaId { get; set; } = Area.DefaultId;
    public int? JobId { get; set; }
    public string JobName { get; set; } = "";
    public double? Quantity { get; set; }
    public string Unit { get; set; } = "";
    public string Operator { get; set; } = "";
    public string Source { get; set; } = "Manual";
    public string Note { get; set; } = "";
    public long BoundTs { get; set; }
    public string CreatedBy { get; set; } = "";
    public long CreatedTs { get; set; }
}
