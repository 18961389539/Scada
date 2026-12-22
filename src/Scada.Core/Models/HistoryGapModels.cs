using Scada.Core.Enums;

namespace Scada.Core.Models;

public enum HistoryGapKind
{
    // 旧值序号保持不变：历史缺口日志按数值持久化，追加新分类只能往后排。
    BadQuality = 0,
    Missing = 1,
    /// <summary>旧版把样本拒收与缺口标记拒收合并记在这一类；新记录不再写入，读取旧数据时保留。</summary>
    Rejected = 2,
    SpoolDropped = 3,
    Simulated = 4,
    /// <summary>旧版设备失联分类；新记录使用 DeviceOffline，读取旧数据时保留。</summary>
    Disconnected = 5,
    Quarantined = 6,
    /// <summary>实际历史样本被总线队列拒收（实际丢失，按样本条数统计）。</summary>
    SampleRejected = 7,
    /// <summary>用于描述数据丢失的缺口标记本身被拒收（诊断事件，不计入实际丢失样本数）。</summary>
    GapMarkerRejected = 8,
    /// <summary>数据库写入/暂存异常（诊断与待恢复事件，不计入实际丢失样本数）。</summary>
    DatabaseFailure = 9,
    /// <summary>设备离线期间没有采样（设备级缺口）。</summary>
    DeviceOffline = 10,
    /// <summary>采样质量非 Good（质量异常区间）。</summary>
    InvalidQuality = 11,
    /// <summary>等待恢复/补传的状态事件。</summary>
    RecoveryPending = 12,
    /// <summary>补传完成、缺口已恢复的状态事件；缺口发生记录仍保留。</summary>
    RecoveryCompleted = 13
}

/// <summary>缺口时间范围可信度：精确来自真实样本/标记时间戳，估算来自冲洗周期等近似窗口。</summary>
public enum HistoryGapRangeConfidence
{
    Exact = 0,
    Estimated = 1
}

/// <summary>缺口恢复状态：无（不可恢复/不适用）、等待恢复补传、补传完成。</summary>
public enum HistoryGapRecoveryStatus
{
    None = 0,
    Pending = 1,
    Completed = 2
}

/// <summary>
/// 趋势或分析上需要画出的缺口。TagId 为空表示整库/总线级事件（拒收、暂存丢弃）。
/// DeviceId / EventId 用于定位设备与一次具体的丢失/恢复事件；RangeConfidence 标明时间范围为精确值还是估算值。
/// </summary>
public sealed record HistoryGap(
    int? TagId,
    long From,
    long To,
    HistoryGapKind Kind,
    string? Detail = null,
    int? DeviceId = null,
    string? EventId = null,
    HistoryGapRangeConfidence RangeConfidence = HistoryGapRangeConfidence.Exact,
    HistoryGapRecoveryStatus RecoveryStatus = HistoryGapRecoveryStatus.None,
    long? LostSamples = null,
    long? DiagnosticEvents = null,
    long? RecoveredTs = null)
{
    public bool RangeEstimated => RangeConfidence == HistoryGapRangeConfidence.Estimated;
    public bool Recovered => RecoveryStatus == HistoryGapRecoveryStatus.Completed;
}

/// <summary>总线历史样本拒收的按测点聚合明细：供缺口日志记录精确的测点与时间范围。</summary>
public sealed record RealtimeHistoryRejection(int TagId, long From, long To, long Count);

/// <summary>单类缺口的统计口径：实际丢失样本数（仅真实丢失类）与诊断事件数分开累计。</summary>
public sealed record HistoryLossKindSummary(
    HistoryGapKind Kind,
    int Windows,
    long ActualLostSamples,
    long DiagnosticEvents,
    int EstimatedRangeWindows,
    int RecoveryPendingWindows,
    int RecoveryCompletedWindows);

/// <summary>
/// 历史缺口汇总：ActualLostSamples 只汇总真实丢失样本（样本拒收/暂存丢弃），
/// DiagnosticEvents 汇总缺口标记拒收、数据库异常等诊断事件，两者不能相加成“实际丢失”。
/// </summary>
public sealed record HistoryLossSummary(
    long ActualLostSamples,
    long DiagnosticEvents,
    int Windows,
    int EstimatedRangeWindows,
    int RecoveryPendingWindows,
    int RecoveryCompletedWindows,
    int UnknownLossWindows,
    IReadOnlyList<HistoryLossKindSummary> ByKind);

/// <summary>
/// 恒定保持证据：仅变化归档（含开关量）的测点在一段时间内没有新采样，但设备在线、
/// 无拒收/暂存丢失、无坏质量/仿真覆盖，说明“长时间未变化”而非“中途失联”。
/// </summary>
public sealed record HistoryHoldEvidence(
    int TagId,
    long From,
    long To,
    double Value,
    long SampleTs,
    string ArchiveMode);

/// <summary>
/// 趋势分析所需的测点归档语义：用于区分仅变化归档的恒定保持与周期归档的采样缺失。
/// </summary>
public sealed record HistoryArchiveSemantics(
    int TagId,
    ArchiveMode ArchiveMode,
    TagDataType DataType,
    int ArchivePeriodSec,
    int? DeviceId,
    string? DeviceName = null,
    HistoryPoint? PriorSample = null)
{
    /// <summary>仅变化归档语义：开关量即使配置为周期也只在变化时落库。</summary>
    public bool HoldUntilChange => ArchiveMode == ArchiveMode.OnChange
        || (DataType == TagDataType.Bool && ArchiveMode != ArchiveMode.None);
}

/// <summary>设备失联窗口：来自设备离线报警（诊断类、无测点的设备级事件）。</summary>
public sealed record HistoryOfflineWindow(int DeviceId, long From, long To, string? Detail = null);

/// <summary>趋势/分析接口统一返回的缺口与保持证据。</summary>
public sealed record HistoryGapAnalysis(IReadOnlyList<HistoryGap> Gaps, IReadOnlyList<HistoryHoldEvidence> Holds);