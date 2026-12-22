using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Channels;
using Scada.Core.Entities;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Engine.Realtime;

namespace Scada.Endurance.Tests;

/// <summary>
/// RealtimeBus 测量装饰器：在 Publish 入口记录发布时刻，订阅端消费到同一条样本时计算
/// “发布 → 订阅端消费”耗时，用于精确统计总线延迟（不含采集耗时、SignalR、浏览器与渲染）。
/// </summary>
internal sealed class LatencyProbeBus : IRealtimeBus
{
    private readonly IRealtimeBus _inner;
    private readonly ConcurrentDictionary<(int TagId, long Ts), long> _publishedAtTicks = new();
    private long _publishCount;

    public LatencyProbeBus(IRealtimeBus inner) => _inner = inner;

    public int Backlog => _inner.Backlog;
    public long DroppedTotal => _inner.DroppedTotal;
    public long HistoryRejected => _inner.HistoryRejected;
    public long HistoryGapRejected => _inner.HistoryGapRejected;
    public IReadOnlyList<RealtimeHistoryRejection> DrainHistoryRejections() => _inner.DrainHistoryRejections();
    public IReadOnlyList<RealtimeSubscriptionInfo> Subscriptions => _inner.Subscriptions;
    public bool SupportsEdgeReplay => _inner.SupportsEdgeReplay;
    public long EdgeCount => _inner.EdgeCount;
    public long EdgeEvictedThrough => _inner.EdgeEvictedThrough;
    public RealtimeEdgeReplay ReadEdgesSince(long afterIndex, int maxCount = int.MaxValue) => _inner.ReadEdgesSince(afterIndex, maxCount);
    public long LatestEdgeIndexForTag(int tagId) => _inner.LatestEdgeIndexForTag(tagId);
    public RealtimeLaneMetrics LaneMetrics(RealtimeLane lane) => _inner.LaneMetrics(lane);
    public IReadOnlyList<RealtimeMissedEdge> DrainMissedEdges() => _inner.DrainMissedEdges();
    public ChannelReader<TagValue> Subscribe() => _inner.Subscribe();
    public ChannelReader<TagValue> SubscribeHistory() => _inner.SubscribeHistory();
    public ChannelReader<TagValue> SubscribeHistoryGaps() => _inner.SubscribeHistoryGaps();
    public IDisposable SubscribeAlarm(out ChannelReader<TagValue> reader) => _inner.SubscribeAlarm(out reader);
    public IDisposable SubscribeUi(out ChannelReader<TagValue> reader) => _inner.SubscribeUi(out reader);
    public IDisposable Subscribe(out ChannelReader<TagValue> reader) => _inner.Subscribe(out reader);
    public IDisposable Subscribe(string name, out ChannelReader<TagValue> reader) =>
        _inner is RealtimeBus bus ? bus.Subscribe(name, out reader) : _inner.Subscribe(out reader);
    public IDisposable SubscribeHistory(out ChannelReader<TagValue> reader) => _inner.SubscribeHistory(out reader);
    public IDisposable SubscribeHistoryGaps(out ChannelReader<TagValue> reader) => _inner.SubscribeHistoryGaps(out reader);

    public void Publish(TagValue value)
    {
        var ticks = Stopwatch.GetTimestamp();
        _publishedAtTicks[(value.TagId, value.Ts)] = ticks;
        // 防止异常路径下未消费条目长期堆积：超过上限时清理 60 秒前的时间戳。
        if ((Interlocked.Increment(ref _publishCount) & 0x3FF) == 0 && _publishedAtTicks.Count > 200_000)
        {
            var cutoff = ticks - Stopwatch.Frequency * 60;
            foreach (var pair in _publishedAtTicks)
                if (pair.Value < cutoff) _publishedAtTicks.TryRemove(pair.Key, out _);
        }
        _inner.Publish(value);
    }

    /// <summary>订阅端消费到样本时调用：返回该样本从 Publish 入口到当前时刻的毫秒耗时。</summary>
    public double? ConsumeLatencyMs(TagValue value)
    {
        if (!_publishedAtTicks.TryRemove((value.TagId, value.Ts), out var publishedAt)) return null;
        return Math.Max(0, Stopwatch.GetElapsedTime(publishedAt).TotalMilliseconds);
    }
}

/// <summary>驱动读取计时装饰器：测量 ReadAsync 调用开始到返回（采集完成）的耗时，用于采集延迟。</summary>
internal sealed class TimingDriverFactory(IDeviceDriverFactory inner, Action<double> onReadMilliseconds) : IDeviceDriverFactory
{
    public IDeviceDriver Create(Device device) => new TimingDriver(inner.Create(device), onReadMilliseconds);

    public DriverCapabilities GetCapabilities(Device device) => inner.GetCapabilities(device);
}

internal sealed class TimingDriver(IDeviceDriver inner, Action<double> onReadMilliseconds) : IDeviceDriver
{
    public bool IsConnected => inner.IsConnected;

    public string? LastError => inner.LastError;

    public Task ConnectAsync(Device device, CancellationToken cancellationToken = default) =>
        inner.ConnectAsync(device, cancellationToken);

    public void Disconnect() => inner.Disconnect();

    public async Task<IReadOnlyList<RawTagValue>> ReadAsync(Device device, ReadPlan plan, CancellationToken cancellationToken = default)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            return await inner.ReadAsync(device, plan, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            onReadMilliseconds(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
    }

    public Task WriteAsync(Device device, Tag tag, double value, CancellationToken cancellationToken = default) =>
        inner.WriteAsync(device, tag, value, cancellationToken);

    public Task WriteTextAsync(Device device, Tag tag, string value, CancellationToken cancellationToken = default) =>
        inner.WriteTextAsync(device, tag, value, cancellationToken);

    public ValueTask DisposeAsync() => inner.DisposeAsync();
}