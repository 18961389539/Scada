using System.Threading.Channels;
using Scada.Core.Models;

namespace Scada.Core.Interfaces;

public interface IRealtimeCache
{
    void Set(TagValue value);
    void Remove(int tagId) { }
    TagValue? Get(int tagId);
    IReadOnlyList<TagValue> GetMany(IEnumerable<int> tagIds);
    IReadOnlyDictionary<int, TagValue> Snapshot();
}

/// <summary>订阅租约的自身指标：Dropped 只统计这个订阅队列被拒收的样本，不混入其他消费者。</summary>
public interface IRealtimeSubscription : IDisposable
{
    string Name { get; }
    string Lane { get; }
    int Capacity { get; }
    int Backlog { get; }
    long Dropped { get; }
}

public interface IRealtimeBus
{
    int Backlog { get; }
    // 订阅端积压到上限后被拒收的采集值累计数；用于让"丢数"可观测，而不是静默发生。
    long DroppedTotal { get; }
    // 历史订阅在短暂反压后仍写不进去的条数。普通订阅的丢弃不计入这里。
    long HistoryRejected => 0;
    long HistoryGapRejected => 0;

    // 按测点聚合的历史样本拒收明细（含真实样本时间范围与条数）；读取后清空。没有明细的替身返回空，由总数差额兜底。
    IReadOnlyList<RealtimeHistoryRejection> DrainHistoryRejections() => [];
    void Publish(TagValue value);
    ChannelReader<TagValue> Subscribe();

    // 每个订阅各自的积压与拒收量：先识别"报警订阅自己"被拒收了多少，不用全局计数猜。
    IReadOnlyList<RealtimeSubscriptionInfo> Subscriptions => [];

    // 关键边沿日志：只记录状态变化（值/质量/文本/仿真标记/修订），带连续序号，可回放。
    // 不支持回放的替身返回 false，报警引擎退回普通通道限量消费路径。
    bool SupportsEdgeReplay => false;
    long EdgeCount => 0;
    long EdgeEvictedThrough => 0;
    RealtimeEdgeReplay ReadEdgesSince(long afterIndex, int maxCount = int.MaxValue) => new(afterIndex + 1, 0, afterIndex, []);
    long LatestEdgeIndexForTag(int tagId) => 0;

    // 三条通道分开记账：队列深度、最老待处理时间/年龄与累计拒收数（历史通道包含缺口标记队列）。
    RealtimeLaneMetrics LaneMetrics(RealtimeLane lane) => new(
        lane, 0, 0, 0,
        lane switch
        {
            RealtimeLane.Ui => DroppedTotal,
            RealtimeLane.History => HistoryRejected + HistoryGapRejected,
            _ => 0
        });

    // 报警队列溢出时按测点合并记录被丢弃的样本区间，供报警引擎定位可能漏掉的边沿；读取后清空。
    IReadOnlyList<RealtimeMissedEdge> DrainMissedEdges() => [];

    // 报警通道：严格 FIFO，不合并、不挤掉已排队样本；满了记入报警通道拒收并留下漏边沿区间。
    IDisposable SubscribeAlarm(out ChannelReader<TagValue> reader)
    {
        reader = Subscribe();
        return EmptySubscription.Instance;
    }

    // 界面通道：允许合并中间值（最新值优先），丢弃量单独计入界面通道拒收数。
    IDisposable SubscribeUi(out ChannelReader<TagValue> reader)
    {
        reader = Subscribe();
        return EmptySubscription.Instance;
    }
    // 历史写入使用更大的队列，不和界面订阅互相挤掉。满了由历史侧短暂等待后再拒收，发布方不等待。
    ChannelReader<TagValue> SubscribeHistory() => Subscribe();
    // 历史队列满时产生的缺口标记走独立小队列，避免采集线程被落盘阻塞。
    ChannelReader<TagValue> SubscribeHistoryGaps() => Channel.CreateUnbounded<TagValue>().Reader;

    // 带租约的订阅：Dispose 后从总线移除。短生命周期消费者（按需聚合器、测试替身）必须用这个，
    // 否则每次订阅都会永久留下一个没人读的队列——缓冲满后每次发布都多一次失败写入，
    // 还会把 DroppedTotal 一起污染，掩盖真正的丢数。
    IDisposable Subscribe(out ChannelReader<TagValue> reader)
    {
        reader = Subscribe();
        return EmptySubscription.Instance;
    }

    // 具名订阅：诊断与丢包统计按名字区分各消费者；测试替身未实现时退化为匿名订阅。
    IDisposable Subscribe(string name, out ChannelReader<TagValue> reader)
    {
        reader = Subscribe();
        return EmptySubscription.Instance;
    }

    IDisposable SubscribeHistory(out ChannelReader<TagValue> reader)
    {
        reader = SubscribeHistory();
        return EmptySubscription.Instance;
    }

    IDisposable SubscribeHistoryGaps(out ChannelReader<TagValue> reader)
    {
        reader = SubscribeHistoryGaps();
        return EmptySubscription.Instance;
    }
}

// 接口默认实现用的空句柄：替身只实现无租约订阅时，租约退化为"不可退订"。
internal sealed class EmptySubscription : IDisposable
{
    public static readonly EmptySubscription Instance = new();
    public void Dispose() { }
}
