using System.Collections.Concurrent;
using System.Threading.Channels;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;

namespace Scada.Engine.Realtime;

public sealed class RealtimeBus : IRealtimeBus, IDisposable
{
    public const int SubscriberCapacity = 20_000;
    public const int HistoryCapacity = 100_000;
    public const int HistoryGapCapacity = 4_096;
    // 关键边沿日志容量：只存值/质量/文本/仿真标记/修订变化，正常情况下远大于一次背压期间的边沿数；
    // 被覆盖且未被消费的区段会被报警引擎记为明确的监控缺口，而不是悄悄丢失。
    public const int EdgeJournalCapacity = 65_536;
    // 历史队列满且配置了等待时，发布方把点放进这里后立即返回。这里也满了就立刻拒收。
    public const int HistoryDeferralCapacity = 4_096;

    // 历史队列满时的等待上限。默认 0（非阻塞）：发布方是采集与计算线程，
    // 为历史落盘让步会把磁盘抖动直接传导成采集延迟；历史链路本身有 HistorySpool 落盘兜底，
    // 丢掉一条实时点并计入 HistoryRejected，比拖慢采集更可接受。
    // 需要少丢点时把 ScadaSettings.RealtimeBusHistoryWaitMs 配成正数。等待发生在历史侧的单独线程上，
    // 发布方只做 TryWrite，不会在采集线程上 Wait。
    private readonly TimeSpan _historyWait;
    private readonly Channel<DeferredHistoryWrite>? _historyDeferral;
    private readonly CancellationTokenSource? _historyDeferralStop;
    private readonly Task? _historyDeferralPump;
    private readonly Func<long> _clock;
    private readonly ITagDiagnosticsRecorder? _tagDiagnostics;
    private int _disposed;

    // 三个消费者通道分开：报警严格 FIFO，界面允许合并中间值，历史单独大队列 + 缺口标记小队列。
    private readonly Lane _ui = new();
    private readonly Lane _alarm = new();
    private readonly Lane _history = new();
    private readonly Lane _historyGaps = new();
    private long _nextId;

    // 报警队列拒收时按测点合并的样本区间；只在拒收路径加锁，读取后清空。
    private readonly object _missedLock = new();
    private Dictionary<int, MissedEdgeAccumulator> _alarmMissed = new();

    // 关键边沿日志（可回放事件来源）：按测点记住上一条发布值，只在状态变化时追加连续序号与环形缓冲。
    private readonly object _edgeLock = new();
    private readonly Dictionary<int, TagValue> _edgeLast = new();
    private readonly ConcurrentDictionary<int, long> _lastEdgeIndexByTag = new();
    private readonly RealtimeEdge[] _edgeRing;
    private readonly int _edgeCapacity;
    private long _edgeCount;
    private long _edgeEvicted;

    public RealtimeBus(TimeSpan? historyBackpressureWait = null, Func<long>? clock = null, int edgeCapacity = EdgeJournalCapacity, ITagDiagnosticsRecorder? diagnostics = null)
    {
        _clock = clock ?? ScadaTime.NowMs;
        _tagDiagnostics = diagnostics;
        _edgeCapacity = Math.Max(1, edgeCapacity);
        _edgeRing = new RealtimeEdge[_edgeCapacity];
        _historyWait = historyBackpressureWait is { } wait && wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
        if (_historyWait <= TimeSpan.Zero) return;
        _historyDeferralStop = new CancellationTokenSource();
        _historyDeferral = Channel.CreateBounded<DeferredHistoryWrite>(new BoundedChannelOptions(HistoryDeferralCapacity)
        {
            // TryWrite 在满时返回 false。不要改成会阻塞写入方的模式。
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false
        });
        _historyDeferralPump = Task.Run(() => PumpHistoryDeferral(_historyDeferralStop.Token));
    }

    public int Backlog => _ui.Depth + _alarm.Depth + _history.Depth + _historyGaps.Depth + DeferredBacklog();
    public long DroppedTotal => Interlocked.Read(ref _ui.Rejected);
    public long HistoryRejected => Interlocked.Read(ref _history.Rejected);
    public long HistoryGapRejected => Interlocked.Read(ref _historyGaps.Rejected);
    public bool SupportsEdgeReplay => true;
    public long EdgeCount => Volatile.Read(ref _edgeCount);
    public long EdgeEvictedThrough => Volatile.Read(ref _edgeEvicted);

    public IReadOnlyList<RealtimeSubscriptionInfo> Subscriptions
    {
        get
        {
            var result = new List<RealtimeSubscriptionInfo>();
            foreach (var (laneName, lane) in new[] { ("Ui", _ui), ("Alarm", _alarm), ("History", _history), ("HistoryGaps", _historyGaps) })
                foreach (var slot in lane.Slots.Values)
                    result.Add(new RealtimeSubscriptionInfo(slot.Name, slot.LaneName, slot.PendingCount, slot.Capacity, slot.Rejected));
            return result.OrderBy(x => x.Lane, StringComparer.Ordinal).ThenBy(x => x.Name, StringComparer.Ordinal).ToList();
        }
    }

    public RealtimeEdgeReplay ReadEdgesSince(long afterIndex, int maxCount = int.MaxValue)
    {
        lock (_edgeLock)
        {
            var latest = _edgeCount;
            var evicted = _edgeEvicted;
            var from = Math.Max(afterIndex + 1, evicted + 1);
            var available = from <= latest ? latest - from + 1 : 0;
            var count = (int)Math.Min(Math.Max(0, maxCount), available);
            var edges = count == 0 ? Array.Empty<RealtimeEdge>() : new RealtimeEdge[count];
            for (var i = 0; i < count; i++)
            {
                var index = from + i;
                edges[i] = _edgeRing[(int)((index - 1) % _edgeCapacity)];
            }
            return new RealtimeEdgeReplay(afterIndex + 1, evicted, latest, edges);
        }
    }

    public long LatestEdgeIndexForTag(int tagId) => _lastEdgeIndexByTag.TryGetValue(tagId, out var index) ? index : 0;

    public void Publish(TagValue value)
    {
        var now = _clock();
        // 先把状态变化写入可回放边沿日志，再唤醒订阅者：订阅者被唤醒时日志里一定已有对应边沿。
        RecordEdge(value);
        var uiRejected = false;
        foreach (var subscriber in _ui.Slots.Values)
        {
            // 严格订阅满即拒收并计数：宁可慢一拍被观测到，也不要悄悄挤掉已排队的数据。
            // 界面合并订阅由 DropOldest + itemDropped 回调在通道内部把丢弃数计入同一通道。
            if (!subscriber.TryWrite(value, now))
            {
                _ui.MarkRejected();
                subscriber.MarkRejected();
                uiRejected = true;
            }
        }
        if (uiRejected) NotifyUiRejected(value);
        foreach (var subscriber in _alarm.Slots.Values)
        {
            if (subscriber.TryWrite(value, now)) continue;
            // 报警队列不合并、不挤掉已排队样本；拒收时既记通道总量也记到该订阅自身，供报警引擎与诊断区分。
            _alarm.MarkRejected();
            subscriber.MarkRejected();
            RecordMissedEdge(value, now);
        }
        foreach (var subscriber in _history.Slots.Values)
        {
            if (subscriber.TryWrite(value, now)) continue;
            if (_historyDeferral is not null && _historyDeferral.Writer.TryWrite(new DeferredHistoryWrite(subscriber, value, now)))
                continue;
            RejectHistory(value, subscriber);
        }
    }

    public ChannelReader<TagValue> Subscribe() =>
        CreateSlot(_ui, "Ui", "ui-strict", SubscriberCapacity, BoundedChannelFullMode.Wait, out _).Reader;

    public ChannelReader<TagValue> SubscribeHistory() =>
        CreateSlot(_history, "History", "history", HistoryCapacity, BoundedChannelFullMode.Wait, out _).Reader;

    public ChannelReader<TagValue> SubscribeHistoryGaps() =>
        CreateSlot(_historyGaps, "HistoryGaps", "history-gaps", HistoryGapCapacity, BoundedChannelFullMode.Wait, out _).Reader;

    public IDisposable Subscribe(out ChannelReader<TagValue> reader) => Subscribe("ui-strict", out reader);

    // 同一通道上的多个订阅各自计数：用于区分是哪个订阅被拒收，而不是只看通道合计。
    public IDisposable Subscribe(string name, out ChannelReader<TagValue> reader)
    {
        var slot = CreateSlot(_ui, "Ui", name, SubscriberCapacity, BoundedChannelFullMode.Wait, out var id);
        reader = slot.Reader;
        return new Lease(_ui.Slots, id, slot);
    }

    // 界面订阅：允许合并中间值。队列满时通道丢弃最旧的一条、保留最新值，丢弃数计入界面通道拒收数与订阅自身。
    public IDisposable SubscribeUi(out ChannelReader<TagValue> reader)
    {
        var slot = CreateSlot(_ui, "Ui", "ui-coalesce", SubscriberCapacity, BoundedChannelFullMode.DropOldest, out var id);
        reader = slot.Reader;
        return new Lease(_ui.Slots, id, slot);
    }

    // 报警订阅：严格 FIFO，满时拒收新样本并记录漏边沿区间，不合并任何中间状态。
    public IDisposable SubscribeAlarm(out ChannelReader<TagValue> reader)
    {
        var slot = CreateSlot(_alarm, "Alarm", "alarm-engine", SubscriberCapacity, BoundedChannelFullMode.Wait, out var id);
        reader = slot.Reader;
        return new Lease(_alarm.Slots, id, slot);
    }

    public IDisposable SubscribeHistory(out ChannelReader<TagValue> reader)
    {
        var slot = CreateSlot(_history, "History", "history", HistoryCapacity, BoundedChannelFullMode.Wait, out var id);
        reader = slot.Reader;
        return new Lease(_history.Slots, id, slot);
    }

    public IDisposable SubscribeHistoryGaps(out ChannelReader<TagValue> reader)
    {
        var slot = CreateSlot(_historyGaps, "HistoryGaps", "history-gaps", HistoryGapCapacity, BoundedChannelFullMode.Wait, out var id);
        reader = slot.Reader;
        return new Lease(_historyGaps.Slots, id, slot);
    }

    public RealtimeLaneMetrics LaneMetrics(RealtimeLane lane)
    {
        var now = _clock();
        return lane switch
        {
            RealtimeLane.Alarm => Measure(RealtimeLane.Alarm, now, _alarm),
            RealtimeLane.Ui => Measure(RealtimeLane.Ui, now, _ui),
            _ => Measure(RealtimeLane.History, now, _history, _historyGaps)
        };
    }

    public IReadOnlyList<RealtimeMissedEdge> DrainMissedEdges()
    {
        lock (_missedLock)
        {
            if (_alarmMissed.Count == 0) return [];
            var edges = _alarmMissed.Values
                .Select(x => x.ToEdge())
                .OrderBy(x => x.FromTs)
                .ThenBy(x => x.TagId)
                .ToArray();
            _alarmMissed = new Dictionary<int, MissedEdgeAccumulator>();
            return edges;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _historyDeferralStop?.Cancel();
        _historyDeferral?.Writer.TryComplete();
        try { _historyDeferralPump?.Wait(TimeSpan.FromSeconds(2)); }
        catch (AggregateException) { }
        foreach (var slot in _ui.Slots.Values.Concat(_alarm.Slots.Values).Concat(_history.Slots.Values).Concat(_historyGaps.Slots.Values))
            slot.Writer.TryComplete();
        _ui.Slots.Clear();
        _alarm.Slots.Clear();
        _history.Slots.Clear();
        _historyGaps.Slots.Clear();
    }

    private static RealtimeLaneMetrics Measure(RealtimeLane lane, long now, params Lane[] lanes)
    {
        var depth = 0;
        var oldest = 0L;
        var rejected = 0L;
        foreach (var part in lanes)
        {
            rejected += Interlocked.Read(ref part.Rejected);
            foreach (var slot in part.Slots.Values)
            {
                var count = slot.PendingCount;
                if (count <= 0) continue;
                depth += count;
                var ts = slot.OldestPendingTs;
                if (ts > 0 && (oldest == 0 || ts < oldest)) oldest = ts;
            }
        }

        return new RealtimeLaneMetrics(lane, depth, oldest, oldest > 0 ? Math.Max(0, now - oldest) : 0, rejected);
    }

    private void RecordMissedEdge(TagValue value, long now)
    {
        lock (_missedLock)
        {
            if (!_alarmMissed.TryGetValue(value.TagId, out var accumulator))
                _alarmMissed[value.TagId] = accumulator = new MissedEdgeAccumulator(value.TagId);
            accumulator.Add(value.Ts, now);
        }
    }

    private async Task PumpHistoryDeferral(CancellationToken stopping)
    {
        var reader = _historyDeferral!.Reader;
        try
        {
            while (await reader.WaitToReadAsync(stopping).ConfigureAwait(false))
            {
                while (reader.TryRead(out var pending))
                    await AdmitOrRejectAsync(pending, stopping).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
        }

        while (reader.TryRead(out var pending))
            RejectHistory(pending.Value, pending.Slot);
    }

    private async Task AdmitOrRejectAsync(DeferredHistoryWrite pending, CancellationToken stopping)
    {
        if (stopping.IsCancellationRequested)
        {
            RejectHistory(pending.Value, pending.Slot);
            return;
        }
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        wait.CancelAfter(_historyWait);
        while (!wait.IsCancellationRequested)
        {
            if (pending.Slot.TryWrite(pending.Value, pending.EnqueuedMs)) return;
            try
            {
                if (!await pending.Slot.Writer.WaitToWriteAsync(wait.Token).ConfigureAwait(false))
                    break;
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
        RejectHistory(pending.Value, pending.Slot);
    }

    private void RejectHistory(TagValue value, Slot? slot = null)
    {
        _history.MarkRejected();
        slot?.MarkRejected();
        var gap = value with { Ts = _clock(), Quality = TagQuality.Uncertain, Error = "历史写入队列已满，数据点已丢弃" };
        var now = _clock();
        foreach (var gaps in _historyGaps.Slots.Values)
        {
            if (gaps.TryWrite(gap, now)) continue;
            _historyGaps.MarkRejected();
            gaps.MarkRejected();
        }
        NotifyHistoryRejected(value, gap.Error!);
    }

    // 诊断旁路：只在该测点正在录制时回填"归档失败/推送失败"，其余情况只做一次布尔判断，不分配对象。
    private void NotifyUiRejected(TagValue value)
    {
        var diagnostics = _tagDiagnostics;
        if (diagnostics is null || !diagnostics.HasActiveSessions) return;
        try
        {
            if (diagnostics.IsRecording(value.TagId))
                diagnostics.RecordPush(value.TagId, value.Ts, TagDiagnosticsPushStatus.Failed, 0, _clock(), "实时推送队列已满，样本被丢弃");
        }
        catch { }
    }

    private void NotifyHistoryRejected(TagValue value, string error)
    {
        var diagnostics = _tagDiagnostics;
        if (diagnostics is null || !diagnostics.HasActiveSessions) return;
        try
        {
            if (diagnostics.IsRecording(value.TagId))
                diagnostics.RecordArchive(value.TagId, value.Ts, TagDiagnosticsArchiveStatus.Failed, null, error, "历史写入队列已满");
        }
        catch { }
    }

    private int DeferredBacklog()
    {
        var reader = _historyDeferral?.Reader;
        return reader is { CanCount: true } ? reader.Count : 0;
    }

    private Slot CreateSlot(Lane lane, string laneName, string name, int capacity, BoundedChannelFullMode fullMode, out long id)
    {
        var options = new BoundedChannelOptions(capacity)
        {
            FullMode = fullMode,
            SingleReader = true,
            SingleWriter = false
        };
        Slot? created = null;
        var channel = fullMode == BoundedChannelFullMode.DropOldest
            ? Channel.CreateBounded<TagValue>(options, _ =>
            {
                // DropOldest 在通道内部挤掉最旧值时回调：通道合计与订阅自身都要计数。
                lane.MarkRejected();
                created?.MarkRejected();
            })
            : Channel.CreateBounded<TagValue>(options);
        created = new Slot(channel, name, laneName, capacity);
        id = Interlocked.Increment(ref _nextId);
        lane.Slots[id] = created;
        return created;
    }

    // 只把值或质量/文本/仿真/定义修订的变化当作关键边沿；时间戳推进但状态相同的重复采样不占日志容量。
    private static bool IsStateChange(TagValue previous, TagValue current) =>
        BitConverter.DoubleToInt64Bits(previous.Value) != BitConverter.DoubleToInt64Bits(current.Value)
        || previous.Quality != current.Quality
        || !string.Equals(previous.Text, current.Text, StringComparison.Ordinal)
        || previous.Simulated != current.Simulated
        || previous.DefinitionRevision != current.DefinitionRevision;

    private void RecordEdge(TagValue value)
    {
        lock (_edgeLock)
        {
            if (_edgeLast.TryGetValue(value.TagId, out var previous) && !IsStateChange(previous, value))
            {
                _edgeLast[value.TagId] = value;
                return;
            }
            _edgeLast[value.TagId] = value;
            var index = _edgeCount + 1;
            _edgeRing[(int)((index - 1) % _edgeCapacity)] = new RealtimeEdge(index, value);
            _lastEdgeIndexByTag[value.TagId] = index;
            var evicted = index - _edgeCapacity;
            Volatile.Write(ref _edgeCount, index);
            if (evicted > _edgeEvicted) Volatile.Write(ref _edgeEvicted, evicted);
        }
    }

    // 订阅租约：释放时把队列从总线摘掉，并完成写入端让仍在读的消费者看到 EOF；同时暴露该订阅自己的拒收量。
    private sealed class Lease(ConcurrentDictionary<long, Slot> target, long id, Slot slot) : IRealtimeSubscription
    {
        private int _disposed;

        public string Name => slot.Name;
        public string Lane => slot.LaneName;
        public int Capacity => slot.Capacity;
        public int Backlog => slot.PendingCount;
        public long Dropped => slot.Rejected;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            target.TryRemove(id, out _);
            slot.Writer.TryComplete();
        }
    }

    private sealed class Lane
    {
        public readonly ConcurrentDictionary<long, Slot> Slots = new();
        public long Rejected;
        public int Depth => Slots.Values.Sum(x => x.PendingCount);
        public void MarkRejected() => Interlocked.Increment(ref Rejected);
    }

    // 队列槽：除通道本身外，另记每条待读样本的入队时间，用于给出最老待处理时间与等待时长。
    private sealed class Slot
    {
        private readonly object _sync = new();
        private readonly ConcurrentQueue<long> _pending = new();
        private long _rejected;

        public Slot(Channel<TagValue> channel, string name, string laneName, int capacity)
        {
            Channel = channel;
            Writer = channel.Writer;
            Reader = new SlotReader(this, channel.Reader);
            Name = name;
            LaneName = laneName;
            Capacity = capacity;
        }

        public string Name { get; }
        public string LaneName { get; }
        public int Capacity { get; }
        public long Rejected => Interlocked.Read(ref _rejected);
        public void MarkRejected() => Interlocked.Increment(ref _rejected);

        public Channel<TagValue> Channel { get; }
        public ChannelWriter<TagValue> Writer { get; }
        public ChannelReader<TagValue> Reader { get; }

        public int PendingCount
        {
            get
            {
                lock (_sync) return Channel.Reader.CanCount ? Channel.Reader.Count : _pending.Count;
            }
        }

        public long OldestPendingTs
        {
            get
            {
                lock (_sync) return _pending.TryPeek(out var ts) ? ts : 0;
            }
        }

        public bool TryWrite(TagValue value, long enqueuedMs)
        {
            lock (_sync)
            {
                if (!Writer.TryWrite(value)) return false;
                _pending.Enqueue(enqueuedMs);
                return true;
            }
        }

        public bool TryRead(out TagValue value)
        {
            lock (_sync)
            {
                if (!Channel.Reader.TryRead(out value!)) return false;
                _pending.TryDequeue(out _);
                return true;
            }
        }

        public async ValueTask<TagValue> ReadAsync(CancellationToken cancellationToken)
        {
            // 不持锁等待；拿到值后与写入方按锁串行出队对应时间戳，避免读到值后才补记的并发错位。
            var value = await Channel.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
            lock (_sync) _pending.TryDequeue(out _);
            return value;
        }
    }

    private sealed class SlotReader(Slot slot, ChannelReader<TagValue> inner) : ChannelReader<TagValue>
    {
        public override bool CanCount => inner.CanCount;
        public override int Count => inner.CanCount ? inner.Count : 0;
        public override Task Completion => inner.Completion;

        public override bool TryRead(out TagValue item) => slot.TryRead(out item);

        public override ValueTask<TagValue> ReadAsync(CancellationToken cancellationToken = default) =>
            slot.ReadAsync(cancellationToken);

        public override ValueTask<bool> WaitToReadAsync(CancellationToken cancellationToken = default) =>
            inner.WaitToReadAsync(cancellationToken);
    }

    private sealed class MissedEdgeAccumulator(int tagId)
    {
        private long _fromTs = long.MaxValue;
        private long _toTs = long.MinValue;
        private int _dropped;
        private long _detectedTs;

        public void Add(long ts, long now)
        {
            if (ts < _fromTs) _fromTs = ts;
            if (ts > _toTs) _toTs = ts;
            _dropped++;
            if (_detectedTs == 0) _detectedTs = now;
        }

        public RealtimeMissedEdge ToEdge() => new(
            tagId,
            _fromTs == long.MaxValue ? 0 : _fromTs,
            _toTs == long.MinValue ? 0 : _toTs,
            _dropped,
            _detectedTs);
    }

    private readonly record struct DeferredHistoryWrite(Slot Slot, TagValue Value, long EnqueuedMs);
}