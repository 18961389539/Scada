using Scada.Core.Enums;

namespace Scada.Core.Acquisition;

/// <summary>切换现场的一份测点快照：只带展示需要的字段，不携带凭据或原始帧。</summary>
public sealed record AcquisitionValueSnapshot(int TagId, string Name, double Value, string? Text, string? Unit, TagQuality Quality, long Ts);

/// <summary>
/// 切换前旧采集路径上的最后一批有效值（Quality=Good）。没有有效值也算一份证据（GoodCount=0），
/// 说明切换是因为旧路径从未读到好数据，而不是值被谁覆盖了。
/// </summary>
public sealed record AcquisitionOldPathLastValid(int GoodCount, int TotalCount, long? LastGoodTs, IReadOnlyList<AcquisitionValueSnapshot> Values);

/// <summary>
/// 切换后新采集路径的首帧：第一条落在新代次上的合格样本批次。
/// <see cref="LatencyMs"/> 是新路径首帧采样时间与切换时刻之差，用来判断备路径接管是否及时。
/// </summary>
public sealed record AcquisitionNewPathFirstFrame(long Ts, long LatencyMs, int GoodCount, int TotalCount, IReadOnlyList<AcquisitionValueSnapshot> Values);

/// <summary>
/// 一次采集路径切换的证据：旧路径最后有效值、新路径首帧与（由 <see cref="AcquisitionSwitchbackCondition"/> 描述的）回切条件。
/// </summary>
/// <param name="BarrierGeneration">切换时分配给旧样本“质量不确定”标记的来源代次；新路径的 worker 代次必然大于它，
/// 旧路径的迟到回包代次小于它，因而无法覆盖新路径的值。</param>
public sealed record AcquisitionSwitchEvidence(
    int DeviceId,
    int FromPathId,
    int ToPathId,
    string FromLabel,
    string ToLabel,
    string Reason,
    string ChangedBy,
    long ChangedTs,
    bool ManualLock,
    AcquisitionOldPathLastValid? OldPathLastValid,
    AcquisitionNewPathFirstFrame? NewPathFirstFrame,
    long BarrierGeneration = 0);

/// <summary>
/// 回切到主路径的当前条件：是否允许自动回切、被什么挡住、还需主路径连续健康多久。
/// </summary>
/// <param name="OnPrimary">当前是否已经在主路径（此时不存在“回切”）。</param>
/// <param name="AutoSwitchbackAllowed">自动回切是否被允许：人工锁定或主路径是本机路径而本机采集关闭时不允许。</param>
/// <param name="ManualLock">人工切换到备路径后锁定，需人工执行「恢复自动回切」。</param>
/// <param name="BlockedByLocalCollection">主路径是本机路径但本机采集已关闭，自动回切不可用。</param>
/// <param name="HoldMs">生效的回切保持时间（不短于切到备路径的保持时间）。</param>
/// <param name="PrimaryHealthySince">主路径连续健康的起点；尚未探测到健康或中途反复时为 null。</param>
/// <param name="EligibleAtTs">按当前连续健康起点推算的最早自动回切时刻；条件不满足时为 null。</param>
public sealed record AcquisitionSwitchbackCondition(
    bool OnPrimary,
    bool AutoSwitchbackAllowed,
    bool ManualLock,
    bool BlockedByLocalCollection,
    int HoldMs,
    long? PrimaryHealthySince,
    long? EligibleAtTs);