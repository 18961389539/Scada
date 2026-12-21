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
/// 单条通道的队列健康度。<see cref="OldestPendingTs"/> 是最老未读样本进入队列的墙钟时间（毫秒，空队列为 0），
/// <see cref="OldestPendingAgeMs"/> 是它已经等待的时长；<see cref="Rejected"/> 是该通道累计拒收/合并丢弃数。
/// </summary>
public sealed record RealtimeLaneMetrics(RealtimeLane Lane, int Depth, long OldestPendingTs, long OldestPendingAgeMs, long Rejected);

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