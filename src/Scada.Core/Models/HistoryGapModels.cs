using Scada.Core.Enums;

namespace Scada.Core.Models;

public enum HistoryGapKind
{
    BadQuality,
    Missing,
    Rejected,
    SpoolDropped,
    Simulated,
    Disconnected,
    /// <summary>
    /// 历史暂存中的损坏行/截断尾部已隔离保存。缺口范围取自损坏内容中可识别的时间戳与测点
    /// （估算）；丢失样本数未知，不能把隔离记录里的损坏行数当成丢失样本数。
    /// </summary>
    Quarantined
}

/// <summary>
/// 趋势或分析上需要画出的缺口。TagId 为空表示整库/总线级事件（拒收、暂存丢弃）。
/// </summary>
public sealed record HistoryGap(int? TagId, long From, long To, HistoryGapKind Kind, string? Detail = null);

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
