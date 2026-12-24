using System.Collections.Concurrent;
using System.Threading.Channels;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Observability;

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
    private readonly ConcurrentQueue<long> _deferredPendingTs = new();
    private readonly object _deferralPendingLock = new();
    private readonly RealtimeBusCapacities _capacities;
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
    // 历史样本拒收时按测点合并真实样本时间范围；供缺口日志区分“实际丢失样本”与缺口标记诊断事件。
    private readonly object _historyRejectionLock = new();
    private readonly Dictionary<int, HistoryRejectionAccumulator> _historyRejections = new();

    // 关键边沿日志（可回放事件来源）：按测点记住上一条发布值，只在状态变化时追加连续序号与环形缓冲。
    private readonly object _edgeLock = new();
    private readonly Dictionary<int, TagValue> _edgeLast = new();
    private readonly ConcurrentDictionary<int, long> _lastEdgeIndexByTag = new();
    private readonly RealtimeEdge[] _edgeRing;
    private readonly int _edgeCapacity;
    private readonly RateWindow _edgeRates = new();
    private long _edgeCount;
    private long _edgeEvicted;

    public RealtimeBus(TimeSpan? historyBackpressureWait = null, Func<long>? clock = null, int edgeCapacity = EdgeJournalCapacity, ITagDiagnosticsRecorder? diagnostics = null)
        : this(new RealtimeBusCapacities(SubscriberCapacity, HistoryCapacity, HistoryGapCapacity, Math.Max(1, edgeCapacity), HistoryDeferralCapacity),
            historyBackpressureWait, clock, diagnostics)
    {
    }

    public RealtimeBus(RealtimeBusCapacities capacities, TimeSpan? historyBackpressureWait = null, Func<long>? clock = null, ITagDiagnosticsRecorder? diagnostics = null)
    {
        _capacities = capacities.Clamped();
        _clock = clock ?? ScadaTime.NowMs;
        _tagDiagnostics = diagnostics;
        _edgeCapacity = _capacities.EdgeJournal;
        _edgeRing = new RealtimeEdge[_edgeCapacity];
        _historyWait = historyBackpressureWait is { } wait && wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
        if (_historyWait <= TimeSpan.Zero) return;
        _historyDeferralStop = new CancellationTokenSource();
        _historyDeferral = Channel.CreateBounded<DeferredHistoryWrite>(new BoundedChannelOptions(_capacities.HistoryDeferral)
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
        RecordEdge(value, now);
        var uiRejected = false;
        foreach (var subscriber in _ui.Slots.Values)
        {
            _ui.RecordProduced(now);
            // 严格订阅满即拒收并计数：宁可慢一拍被观测到，也不要悄悄挤掉已排队的数据。
            // 界面合并订阅在 CoalescingSlot 内部挤掉同测点最旧中间值时同样计入通道与订阅拒收。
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
            _alarm.RecordProduced(now);
            if (subscriber.TryWrite(value, now)) continue;
            // 报警队列不合并、不挤掉已排队样本；拒收时既记通道总量也记到该订阅自身，供报警引擎与诊断区分。
            _alarm.MarkRejected();
            subscriber.MarkRejected();
            ScadaMetrics.AlarmQueueRejected();
            RecordMissedEdge(value, now);
        }
        foreach (var subscriber in _history.Slots.Values)
        {
            _history.RecordProduced(now);
            if (subscriber.TryWrite(value, now)) continue;
            if (TryDefer(subscriber, value, now)) continue;
            RejectHistory(value, subscriber);
        }
    }

    public ChannelReader<TagValue> Subscribe() =>
        CreateSlot(_ui, "Ui", "ui-strict", _capacities.Subscriber, BoundedChannelFullMode.Wait, out _).Reader;

    public ChannelReader<TagValue> SubscribeHistory() =>
        CreateSlot(_history, "History", "history", _capacities.History, BoundedChannelFullMode.Wait, out _).Reader;

    public ChannelReader<TagValue> SubscribeHistoryGaps() =>
        CreateSlot(_historyGaps, "HistoryGaps", "history-gaps", _capacities.HistoryGap, BoundedChannelFullMode.Wait, out _).Reader;

    public IDisposable Subscribe(out ChannelReader<TagValue> reader) => Subscribe("ui-strict", out reader);

    // 同一通道上的多个订阅各自计数：用于区分是哪个订阅被拒收，而不是只看通道合计。
    public IDisposable Subscribe(string name, out ChannelReader<TagValue> reader)
    {
        var slot = CreateSlot(_ui, "Ui", name, _capacities.Subscriber, BoundedChannelFullMode.Wait, out var id);
        reader = slot.Reader;
        return new Lease(_ui.Slots, id, slot);
    }

    // 界面订阅：队列满时合并相同测点的中间值（挤掉该测点最旧的待读样本、保留最新值），
    // 丢弃数计入界面通道拒收数与订阅自身；队列里没有同测点样本时才拒收新样本。
    public IDisposable SubscribeUi(out ChannelReader<TagValue> reader)
    {
        var slot = CreateSlot(_ui, "Ui", "ui-coalesce", _capacities.Subscriber, BoundedChannelFullMode.DropOldest, out var id);
        reader = slot.Reader;
        return new Lease(_ui.Slots, id, slot);
    }

    // 报警订阅：严格 FIFO，满时拒收新样本并记录漏边沿区间，不合并任何中间状态。
    public IDisposable SubscribeAlarm(out ChannelReader<TagValue> reader)
    {
        var slot = CreateSlot(_alarm, "Alarm", "alarm-engine", _capacities.Subscriber, BoundedChannelFullMode.Wait, out var id);
        reader = slot.Reader;
        return new Lease(_alarm.Slots, id, slot);
    }

    public IDisposable SubscribeHistory(out ChannelReader<TagValue> reader)
    {
        var slot = CreateSlot(_history, "History", "history", _capacities.History, BoundedChannelFullMode.Wait, out var id);
        reader = slot.Reader;
        return new Lease(_history.Slots, id, slot);
    }

    public IDisposable SubscribeHistoryGaps(out ChannelReader<TagValue> reader)
    {
        var slot = CreateSlot(_historyGaps, "HistoryGaps", "history-gaps", _capacities.HistoryGap, BoundedChannelFullMode.Wait, out var id);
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

    public IReadOnlyList<RealtimeHistoryRejection> DrainHistoryRejections()
    {
        lock (_historyRejectionLock)
        {
            if (_historyRejections.Count == 0) return [];
            var rows = _historyRejections
                .OrderBy(pair => pair.Value.FromTs)
                .ThenBy(pair => pair.Key)
                .Select(pair => pair.Value.ToRejection(pair.Key))
                .ToArray();
            _historyRejections.Clear();
            return rows;
        }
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
            slot.Complete();
        _ui.Slots.Clear();
        _alarm.Slots.Clear();
        _history.Slots.Clear();
        _historyGaps.Slots.Clear();
    }

    private RealtimeLaneMetrics Measure(RealtimeLane lane, long now, params Lane[] lanes)
    {
        var depth = 0;
        var capacity = 0;
        var oldest = 0L;
        var rejected = 0L;
        double producedPerSecond = 0;
        double consumedPerSecond = 0;
        foreach (var part in lanes)
        {
            rejected += Interlocked.Read(ref part.Rejected);
            var (produced, consumed) = part.Rates.Rates(now);
            producedPerSecond += produced;
            consumedPerSecond += consumed;
            foreach (var slot in part.Slots.Values)
            {
                capacity += slot.Capacity;
                var count = slot.PendingCount;
                if (count <= 0) continue;
                depth += count;
                var ts = slot.OldestPendingTs;
                if (ts > 0 && (oldest == 0 || ts < oldest)) oldest = ts;
            }
        }

        // 历史通道把延迟写入队列也计入占用：发布方已经接受的样本仍在内存里等待历史侧补入。
        if (lane == RealtimeLane.History && _historyDeferral is not null)
        {
            var deferred = DeferredBacklog();
            capacity += _capacities.HistoryDeferral;
            depth += deferred;
            if (deferred > 0 && _deferredPendingTs.TryPeek(out var deferredTs) && deferredTs > 0 && (oldest == 0 || deferredTs < oldest))
                oldest = deferredTs;
        }

        var usage = capacity > 0 ? Math.Min(1d, (double)depth / capacity) : 0;
        double? estimatedFull = null;
        if (capacity > 0)
        {
            if (depth >= capacity) estimatedFull = 0;
            else
            {
                var net = producedPerSecond - consumedPerSecond;
                if (net > 0.0001) estimatedFull = Math.Round((capacity - depth) / net, 2);
            }
        }

        var edgeCapacity = lane == RealtimeLane.Alarm ? _edgeCapacity : 0;
        var edgeDepth = lane == RealtimeLane.Alarm ? (int)Math.Min(EdgeCount, _edgeCapacity) : 0;
        return new RealtimeLaneMetrics(
            lane, depth, oldest, oldest > 0 ? Math.Max(0, now - oldest) : 0, rejected,
            capacity, usage, producedPerSecond, consumedPerSecond, estimatedFull,
            RealtimeCapacityPolicy.Classify(usage), edgeCapacity, edgeDepth);
    }

    private void RecordHistoryRejection(TagValue value)
    {
        lock (_historyRejectionLock)
        {
            if (_historyRejections.TryGetValue(value.TagId, out var accumulator))
            {
                accumulator.Add(value.Ts);
                return;
            }
            if (_historyRejections.Count < 4096)
                _historyRejections[value.TagId] = new HistoryRejectionAccumulator(value.Ts);
        }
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

    private bool TryDefer(Slot slot, TagValue value, long now)
    {
        if (_historyDeferral is null) return false;
        // 通道写入与入队时间戳在同一把锁内完成，保证延迟队列深度与最老待处理时间对齐。
        lock (_deferralPendingLock)
        {
            if (!_historyDeferral.Writer.TryWrite(new DeferredHistoryWrite(slot, value, now))) return false;
            _deferredPendingTs.Enqueue(now);
            return true;
        }
    }

    private bool TryReadDeferred(ChannelReader<DeferredHistoryWrite> reader, out DeferredHistoryWrite pending)
    {
        lock (_deferralPendingLock)
        {
            if (!reader.TryRead(out pending)) return false;
            _deferredPendingTs.TryDequeue(out _);
            return true;
        }
    }

    private async Task PumpHistoryDeferral(CancellationToken stopping)
    {
        var reader = _historyDeferral!.Reader;
        try
        {
            while (await reader.WaitToReadAsync(stopping).ConfigureAwait(false))
            {
                while (TryReadDeferred(reader, out var pending))
                    await AdmitOrRejectAsync(pending, stopping).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
        }

        while (TryReadDeferred(reader, out var pending))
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
        RecordHistoryRejection(value);
        var gap = value with { Ts = _clock(), Quality = TagQuality.Uncertain, Error = "历史写入队列已满，数据点已丢弃" };
        var now = _clock();
        foreach (var gaps in _historyGaps.Slots.Values)
        {
            _historyGaps.RecordProduced(now);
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
        Slot created = fullMode == BoundedChannelFullMode.DropOldest
            ? new CoalescingSlot(name, laneName, capacity, lane, _clock)
            : new StrictSlot(name, laneName, capacity, lane, _clock);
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

    private void RecordEdge(TagValue value, long now)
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
            _edgeRates.Record(now, 1, 0);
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
            slot.Complete();
        }
    }

    private sealed class Lane
    {
        public readonly ConcurrentDictionary<long, Slot> Slots = new();
        public readonly RateWindow Rates = new();
        public long Rejected;
        public int Depth => Slots.Values.Sum(x => x.PendingCount);
        public void MarkRejected() => Interlocked.Increment(ref Rejected);
        public void RecordProduced(long now) => Rates.Record(now, 1, 0);
        public void RecordConsumed(long now) => Rates.Record(now, 0, 1);
    }

    // 最近 10 秒滑动窗口的入队/出队速率：按整秒分桶，桶满复用；不保留无界历史，反复背压恢复也不会增长内存。
    private sealed class RateWindow
    {
        private const int WindowSeconds = 10;
        private readonly object _sync = new();
        private readonly long[] _bucketSecond = new long[WindowSeconds];
        private readonly long[] _produced = new long[WindowSeconds];
        private readonly long[] _consumed = new long[WindowSeconds];
        private long _firstSecond = long.MaxValue;

        public RateWindow() => Array.Fill(_bucketSecond, long.MinValue);

        public void Record(long nowMs, long produced, long consumed)
        {
            var second = FloorSecond(nowMs);
            lock (_sync)
            {
                var index = (int)(((second % WindowSeconds) + WindowSeconds) % WindowSeconds);
                if (_bucketSecond[index] != second)
                {
                    _bucketSecond[index] = second;
                    _produced[index] = 0;
                    _consumed[index] = 0;
                }
                _produced[index] += produced;
                _consumed[index] += consumed;
                if (second < _firstSecond) _firstSecond = second;
            }
        }

        public (double ProducedPerSecond, double ConsumedPerSecond) Rates(long nowMs)
        {
            var second = FloorSecond(nowMs);
            lock (_sync)
            {
                if (_firstSecond == long.MaxValue || second < _firstSecond) return (0, 0);
                var from = Math.Max(_firstSecond, second - WindowSeconds + 1);
                long produced = 0;
                long consumed = 0;
                for (var i = 0; i < WindowSeconds; i++)
                {
                    var bucket = _bucketSecond[i];
                    if (bucket < from || bucket > second) continue;
                    produced += _produced[i];
                    consumed += _consumed[i];
                }
                var span = Math.Max(1, second - from + 1);
                return ((double)produced / span, (double)consumed / span);
            }
        }

        private static long FloorSecond(long ms) => ms >= 0 ? ms / 1000 : (ms - 999) / 1000;
    }

    // 队列槽公共骨架：严格 FIFO 与同测点合并两种实现共享容量/拒收计数与读取端包装。
    private abstract class Slot(string name, string laneName, int capacity, Lane lane, Func<long> clock)
    {
        private long _rejected;

        public string Name { get; } = name;
        public string LaneName { get; } = laneName;
        public int Capacity { get; } = capacity;
        protected Lane Lane { get; } = lane;
        protected Func<long> Clock { get; } = clock;
        public long Rejected => Interlocked.Read(ref _rejected);
        public void MarkRejected() => Interlocked.Increment(ref _rejected);

        public abstract ChannelWriter<TagValue> Writer { get; }
        public abstract ChannelReader<TagValue> Reader { get; }
        public abstract int PendingCount { get; }
        public abstract long OldestPendingTs { get; }
        public abstract Task Completion { get; }
        public abstract bool TryWrite(TagValue value, long enqueuedMs);
        public abstract bool TryRead(out TagValue value);
        public abstract ValueTask<TagValue> ReadAsync(CancellationToken cancellationToken);
        public abstract ValueTask<bool> WaitToReadAsync(CancellationToken cancellationToken);
        public abstract void Complete();
    }

    // 严格 FIFO 队列槽：基于有界 Channel；另记每条待读样本的入队时间，用于给出最老待处理时间与等待时长。
    private sealed class StrictSlot : Slot
    {
        private readonly object _sync = new();
        private readonly ConcurrentQueue<long> _pending = new();
        private readonly Channel<TagValue> _channel;
        private readonly SlotReader _reader;

        public StrictSlot(string name, string laneName, int capacity, Lane lane, Func<long> clock)
            : base(name, laneName, capacity, lane, clock)
        {
            _channel = Channel.CreateBounded<TagValue>(new BoundedChannelOptions(capacity)
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleReader = true,
                SingleWriter = false
            });
            Writer = _channel.Writer;
            _reader = new SlotReader(this);
        }

        public override ChannelWriter<TagValue> Writer { get; }
        public override ChannelReader<TagValue> Reader => _reader;
        public override Task Completion => _channel.Reader.Completion;

        public override int PendingCount
        {
            get
            {
                lock (_sync) return _channel.Reader.CanCount ? _channel.Reader.Count : _pending.Count;
            }
        }

        public override long OldestPendingTs
        {
            get
            {
                lock (_sync) return _pending.TryPeek(out var ts) ? ts : 0;
            }
        }

        public override bool TryWrite(TagValue value, long enqueuedMs)
        {
            lock (_sync)
            {
                if (!Writer.TryWrite(value)) return false;
                _pending.Enqueue(enqueuedMs);
                return true;
            }
        }

        public override bool TryRead(out TagValue value)
        {
            lock (_sync)
            {
                if (!_channel.Reader.TryRead(out value!)) return false;
                _pending.TryDequeue(out _);
            }
            Lane.RecordConsumed(Clock());
            return true;
        }

        public override async ValueTask<TagValue> ReadAsync(CancellationToken cancellationToken)
        {
            // 不持锁等待；拿到值后与写入方按锁串行出队对应时间戳，避免读到值后才补记的并发错位。
            var value = await _channel.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
            lock (_sync) _pending.TryDequeue(out _);
            Lane.RecordConsumed(Clock());
            return value;
        }

        public override ValueTask<bool> WaitToReadAsync(CancellationToken cancellationToken) =>
            _channel.Reader.WaitToReadAsync(cancellationToken);

        public override void Complete() => Writer.TryComplete();
    }

    // 界面合并队列槽：队列满时不丢弃其他测点的数据，而是挤掉同一测点最旧的中间待读样本再放入最新值；
    // 被合并的样本与严格队列拒收一样计入通道/订阅拒收计数。队列里没有同测点样本时才拒收新样本。
    private sealed class CoalescingSlot : Slot
    {
        private readonly object _sync = new();
        private readonly LinkedList<Entry> _items = new();
        private readonly Dictionary<int, Queue<LinkedListNode<Entry>>> _byTag = new();
        private readonly LinkedList<TaskCompletionSource<bool>> _waiters = new();
        private readonly TaskCompletionSource<bool> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly SlotReader _reader;
        private readonly CoalescingWriter _writer;
        private bool _completed;

        private readonly record struct Entry(TagValue Value, long EnqueuedMs);

        public CoalescingSlot(string name, string laneName, int capacity, Lane lane, Func<long> clock)
            : base(name, laneName, capacity, lane, clock)
        {
            _reader = new SlotReader(this);
            _writer = new CoalescingWriter(this);
        }

        public override ChannelWriter<TagValue> Writer => _writer;
        public override ChannelReader<TagValue> Reader => _reader;
        public override Task Completion => _completion.Task;
        public bool IsCompleted { get { lock (_sync) return _completed; } }
        public override int PendingCount { get { lock (_sync) return _items.Count; } }
        public override long OldestPendingTs { get { lock (_sync) return _items.First?.Value.EnqueuedMs ?? 0; } }

        public override bool TryWrite(TagValue value, long enqueuedMs)
        {
            TaskCompletionSource<bool>? signal = null;
            lock (_sync)
            {
                if (_completed) return false;
                var coalesced = false;
                if (_items.Count >= Capacity)
                {
                    if (!_byTag.TryGetValue(value.TagId, out var same) || same.Count == 0) return false;
                    var victim = same.Dequeue();
                    _items.Remove(victim);
                    coalesced = true;
                }
                var node = _items.AddLast(new Entry(value, enqueuedMs));
                if (!_byTag.TryGetValue(value.TagId, out var queue))
                    _byTag[value.TagId] = queue = new Queue<LinkedListNode<Entry>>();
                queue.Enqueue(node);
                if (coalesced)
                {
                    Lane.MarkRejected();
                    MarkRejected();
                }
                if (_waiters.First is { } first)
                {
                    signal = first.Value;
                    _waiters.RemoveFirst();
                }
            }
            signal?.TrySetResult(true);
            return true;
        }

        public override bool TryRead(out TagValue value)
        {
            lock (_sync)
            {
                if (!TryTakeLocked(out value)) return false;
            }
            Lane.RecordConsumed(Clock());
            return true;
        }

        public override async ValueTask<TagValue> ReadAsync(CancellationToken cancellationToken)
        {
            while (true)
            {
                TaskCompletionSource<bool> waiter;
                LinkedListNode<TaskCompletionSource<bool>> waiterNode;
                lock (_sync)
                {
                    if (TryTakeLocked(out var value))
                    {
                        Lane.RecordConsumed(Clock());
                        return value;
                    }
                    if (_completed) throw new ChannelClosedException();
                    waiter = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    waiterNode = _waiters.AddLast(waiter);
                }
                try
                {
                    if (!await waiter.Task.WaitAsync(cancellationToken).ConfigureAwait(false)) throw new ChannelClosedException();
                }
                catch (OperationCanceledException)
                {
                    lock (_sync) { if (waiterNode.List is not null) _waiters.Remove(waiterNode); }
                    throw;
                }
            }
        }

        public override ValueTask<bool> WaitToReadAsync(CancellationToken cancellationToken)
        {
            lock (_sync)
            {
                if (_items.Count > 0) return new ValueTask<bool>(true);
                if (_completed) return new ValueTask<bool>(false);
                if (cancellationToken.IsCancellationRequested) return ValueTask.FromCanceled<bool>(cancellationToken);
                var waiter = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var node = _waiters.AddLast(waiter);
                return new ValueTask<bool>(WaitCoreAsync(waiter, node, cancellationToken));
            }
        }

        private async Task<bool> WaitCoreAsync(TaskCompletionSource<bool> waiter, LinkedListNode<TaskCompletionSource<bool>> node, CancellationToken cancellationToken)
        {
            try
            {
                return await waiter.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                lock (_sync) { if (node.List is not null) _waiters.Remove(node); }
                throw;
            }
        }

        public override void Complete()
        {
            List<TaskCompletionSource<bool>>? pending = null;
            lock (_sync)
            {
                if (_completed) return;
                _completed = true;
                if (_waiters.Count > 0)
                {
                    pending = new List<TaskCompletionSource<bool>>(_waiters.Count);
                    foreach (var waiter in _waiters) pending.Add(waiter);
                    _waiters.Clear();
                }
                if (_items.Count == 0) _completion.TrySetResult(true);
            }
            if (pending is not null)
                foreach (var waiter in pending) waiter.TrySetResult(false);
        }

        private bool TryTakeLocked(out TagValue value)
        {
            var first = _items.First;
            if (first is null)
            {
                value = default!;
                return false;
            }
            _items.RemoveFirst();
            var tagId = first.Value.Value.TagId;
            if (_byTag.TryGetValue(tagId, out var queue))
            {
                queue.Dequeue();
                if (queue.Count == 0) _byTag.Remove(tagId);
            }
            value = first.Value.Value;
            if (_completed && _items.Count == 0) _completion.TrySetResult(true);
            return true;
        }

        private sealed class CoalescingWriter(CoalescingSlot slot) : ChannelWriter<TagValue>
        {
            public override bool TryWrite(TagValue item) => slot.TryWrite(item, slot.Clock());

            public override ValueTask<bool> WaitToWriteAsync(CancellationToken cancellationToken = default)
            {
                if (cancellationToken.IsCancellationRequested) return ValueTask.FromCanceled<bool>(cancellationToken);
                return new ValueTask<bool>(!slot.IsCompleted && slot.PendingCount < slot.Capacity);
            }

            public override bool TryComplete(Exception? error = null)
            {
                slot.Complete();
                return true;
            }
        }
    }

    private sealed class SlotReader(Slot slot) : ChannelReader<TagValue>
    {
        public override bool CanCount => true;
        public override int Count => slot.PendingCount;
        public override Task Completion => slot.Completion;

        public override bool TryRead(out TagValue item) => slot.TryRead(out item);

        public override ValueTask<TagValue> ReadAsync(CancellationToken cancellationToken = default) =>
            slot.ReadAsync(cancellationToken);

        public override ValueTask<bool> WaitToReadAsync(CancellationToken cancellationToken = default) =>
            slot.WaitToReadAsync(cancellationToken);
    }

    private sealed class HistoryRejectionAccumulator(long firstTs)
    {
        private long _fromTs = firstTs;
        private long _toTs = firstTs;
        private long _count = 1;

        public long FromTs => _fromTs;

        public void Add(long ts)
        {
            if (ts < _fromTs) _fromTs = ts;
            if (ts > _toTs) _toTs = ts;
            _count++;
        }

        public RealtimeHistoryRejection ToRejection(int tagId) => new(tagId, _fromTs, _toTs, _count);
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
