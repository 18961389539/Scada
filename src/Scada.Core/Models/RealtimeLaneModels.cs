namespace Scada.Core.Models;

/// <summary>
/// 实时总线的三类消费者。三类消费者对"丢样本"的容忍度不同：
/// 报警不能悄悄漏掉边沿，界面允许合并中间值，历史侧另有拒收与缺口标记。
/// 指标按通道分别统计，避免界面订阅积压掩盖报警或历史队列的问题。
/// </summary>
public enum RealtimeLane
{
    Alarm,
    Ui,
    History
}

/// <summary>
/// 队列使用率分级：&lt;60% 正常，60%～80% 关注，80%～95% 警告，≥95% 严重。
/// 固定阈值是运维口径的一部分，所有通道共用，避免各处自行解释"高水位"。
/// </summary>
public enum RealtimeCapacityLevel
{
    Normal = 0,
    Attention = 1,
    Warning = 2,
    Critical = 3
}

public static class RealtimeCapacityPolicy
{
    public const double AttentionThreshold = 0.60;
    public const double WarningThreshold = 0.80;
    public const double CriticalThreshold = 0.95;

    public static RealtimeCapacityLevel Classify(double usageRatio) =>
        !double.IsFinite(usageRatio) || usageRatio < AttentionThreshold ? RealtimeCapacityLevel.Normal
        : usageRatio >= CriticalThreshold ? RealtimeCapacityLevel.Critical
        : usageRatio >= WarningThreshold ? RealtimeCapacityLevel.Warning
        : RealtimeCapacityLevel.Attention;

    public static string Describe(RealtimeCapacityLevel level) => level switch
    {
        RealtimeCapacityLevel.Attention => "关注",
        RealtimeCapacityLevel.Warning => "警告",
        RealtimeCapacityLevel.Critical => "严重",
        _ => "正常"
    };
}

/// <summary>
/// 实时总线主要队列的容量配置（默认值即历史固定值）。旧配置没有这些键时按默认值启动。
/// </summary>
public sealed record RealtimeBusCapacities(int Subscriber, int History, int HistoryGap, int EdgeJournal, int HistoryDeferral)
{
    public static RealtimeBusCapacities Default { get; } = new(20_000, 100_000, 4_096, 65_536, 4_096);

    /// <summary>非法值（≤0）按 1 兜底，保证旧配置与手写错误配置不会让总线构造抛异常。</summary>
    public RealtimeBusCapacities Clamped() => new(
        Math.Max(1, Subscriber),
        Math.Max(1, History),
        Math.Max(1, HistoryGap),
        Math.Max(1, EdgeJournal),
        Math.Max(1, HistoryDeferral));
}

/// <summary>
/// 单条通道的队列健康度。<see cref="OldestPendingTs"/> 是最老未读样本进入队列的墙钟时间（毫秒，空队列为 0），
/// <see cref="OldestPendingAgeMs"/> 是它已经等待的时长；<see cref="Rejected"/> 是该通道累计拒收/合并丢弃数。
/// <see cref="Capacity"/> 是该通道所有订阅队列（历史通道含缺口队列与延迟写入队列）容量之和，
/// <see cref="UsageRatio"/> = Depth / Capacity（0～1）；<see cref="ProducedPerSecond"/> /
/// <see cref="ConsumedPerSecond"/> 是最近最多 10 秒滑动窗口的平均入队/出队速率；
/// <see cref="EstimatedFullSeconds"/> 是按当前净流入速率预计占满队列的秒数（净流入≤0 为 null，已满为 0）。
/// <see cref="CapacityLevel"/> 由 <see cref="RealtimeCapacityPolicy.Classify"/> 按使用率分级；
/// <see cref="EdgeJournalCapacity"/>/<see cref="EdgeJournalDepth"/> 仅报警通道填充，表示可回放边沿日志的容量与当前留存条数。
/// </summary>
public sealed record RealtimeLaneMetrics(
    RealtimeLane Lane, int Depth, long OldestPendingTs, long OldestPendingAgeMs, long Rejected,
    int Capacity = 0,
    double UsageRatio = 0,
    double ProducedPerSecond = 0,
    double ConsumedPerSecond = 0,
    double? EstimatedFullSeconds = null,
    RealtimeCapacityLevel CapacityLevel = RealtimeCapacityLevel.Normal,
    int EdgeJournalCapacity = 0,
    int EdgeJournalDepth = 0);

/// <summary>
/// 报警订阅队列满时被丢弃的一段样本。报警引擎用它定位可能漏掉的边沿：
/// 在 <see cref="FromTs"/>～<see cref="ToTs"/> 之间该测点共有 <see cref="Dropped"/> 条采样没能进入报警队列。
/// </summary>
public sealed record RealtimeMissedEdge(int TagId, long FromTs, long ToTs, int Dropped, long DetectedTs);

/// <summary>
/// 关键边沿：值、质量、文本、仿真标记或定义修订相对该测点上一条发布值发生变化时记录的一条可回放样本。
/// <see cref="Index"/> 从 1 连续递增；通道拒收后报警引擎按序号补放，短越限与恢复都能按原顺序还原。
/// </summary>
public sealed record RealtimeEdge(long Index, TagValue Value);

/// <summary>
/// 从边沿日志按序号读取的一段回放结果。<see cref="RequestedFrom"/> 是请求的起始序号（afterIndex + 1），
/// <see cref="EvictedThrough"/> 是因环形容量被覆盖而无法回放的最高序号（0 表示无淘汰），
/// <see cref="LatestIndex"/> 是当前日志最新序号。RequestedFrom..EvictedThrough 即为明确丢失区段。
/// </summary>
public sealed record RealtimeEdgeReplay(long RequestedFrom, long EvictedThrough, long LatestIndex, IReadOnlyList<RealtimeEdge> Edges);

/// <summary>单个订阅自己的队列深度、容量与累计拒收数（不与其他消费者混计）。</summary>
public sealed record RealtimeSubscriptionInfo(string Name, string Lane, int Backlog, int Capacity, long Dropped);