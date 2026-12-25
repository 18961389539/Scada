using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;
using Scada.Server.Hubs;

namespace Scada.Server.Services;

public sealed record RealtimeOutboxMetrics(
    string ConnectionId,
    int PendingValues,
    bool InFlight,
    bool Closed,
    long CoalescedValues,
    long OverflowDropped,
    long SentValues,
    long SentBatches,
    long SentHeartbeats,
    long CoalescedHeartbeats,
    long SendTimeouts,
    long SendFailures,
    int MaxPendingValues,
    long LastSendLatencyMs);

/// <summary>
/// 每连接独立的有界出站泵与背压策略：
/// - 推送循环只做非阻塞入队；同一测点尚未发出的旧值被最新值覆盖（按测点合并），待发量因此受订阅数约束；
/// - 每连接同一时刻最多一个在途批次，慢客户端的 SendAsync 不会阻塞推送循环或其他客户端；
/// - 单次发送超过配置时限即取消并断开慢客户端，清空其待发队列，避免服务端为慢客户端无限堆积消息。
/// </summary>
public sealed class RealtimeOutboundDispatcher
{
    private readonly IHubContext<RealtimeHub> _hub;
    private readonly SessionRegistry _sessions;
    private readonly ILogger<RealtimeOutboundDispatcher> _logger;
    private readonly Func<long> _clock;
    private readonly int _maxPendingValues;
    private readonly int _batchSize;
    private readonly int _sendTimeoutMs;
    private readonly ConcurrentDictionary<string, Outbox> _outboxes = new(StringComparer.Ordinal);
    private long _coalescedTotal;
    private long _overflowDroppedTotal;
    private long _sendTimeoutsTotal;
    private long _sendFailuresTotal;
    private long _slowClientsAbortedTotal;

    public RealtimeOutboundDispatcher(
        IHubContext<RealtimeHub> hub,
        RealtimeContinuityStore continuity,
        SessionRegistry sessions,
        ILogger<RealtimeOutboundDispatcher>? logger = null,
        Func<long>? clock = null)
    {
        _hub = hub;
        _sessions = sessions;
        _logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<RealtimeOutboundDispatcher>.Instance;
        _clock = clock ?? continuity.Clock;
        _maxPendingValues = Math.Max(continuity.OutboundMaxPendingValues, continuity.MaxSubscriptions);
        _batchSize = Math.Max(1, continuity.OutboundBatchSize);
        _sendTimeoutMs = (int)Math.Clamp(continuity.SlowClientSendTimeoutMs, 100, 600_000);
    }

    public long CoalescedTotal => Interlocked.Read(ref _coalescedTotal);
    public long OverflowDroppedTotal => Interlocked.Read(ref _overflowDroppedTotal);
    public long SendTimeoutsTotal => Interlocked.Read(ref _sendTimeoutsTotal);
    public long SendFailuresTotal => Interlocked.Read(ref _sendFailuresTotal);
    public long SlowClientsAbortedTotal => Interlocked.Read(ref _slowClientsAbortedTotal);

    public void EnqueueValues(string connectionId, IReadOnlyList<RealtimeValueEvent> events)
    {
        if (events.Count == 0) return;
        var box = GetOrCreate(connectionId);
        var coalesced = 0;
        var overflow = 0;
        lock (box.Sync)
        {
            if (box.Closed) return;
            foreach (var evt in events)
            {
                if (box.PendingValues.ContainsKey(evt.TagId))
                {
                    box.PendingValues[evt.TagId] = evt;
                    box.CoalescedValues++;
                    coalesced++;
                }
                else if (box.PendingValues.Count >= _maxPendingValues)
                {
                    box.OverflowDropped++;
                    overflow++;
                }
                else
                {
                    box.PendingValues[evt.TagId] = evt;
                }
            }
            if (box.PendingValues.Count > box.MaxPendingValues) box.MaxPendingValues = box.PendingValues.Count;
            EnsurePumpLocked(box);
        }
        if (coalesced > 0) Interlocked.Add(ref _coalescedTotal, coalesced);
        if (overflow > 0) Interlocked.Add(ref _overflowDroppedTotal, overflow);
    }

    public void EnqueueHeartbeat(string connectionId, RealtimeHeartbeatEvent heartbeat)
    {
        var box = GetOrCreate(connectionId);
        var coalesced = false;
        lock (box.Sync)
        {
            if (box.Closed) return;
            if (box.PendingHeartbeat is not null)
            {
                box.CoalescedHeartbeats++;
                coalesced = true;
            }
            box.PendingHeartbeat = heartbeat;
            EnsurePumpLocked(box);
        }
        if (coalesced) Interlocked.Increment(ref _coalescedTotal);
    }

    public RealtimeOutboxMetrics? GetMetrics(string connectionId)
    {
        if (!_outboxes.TryGetValue(connectionId, out var box)) return null;
        lock (box.Sync) return SnapshotLocked(box);
    }

    public IReadOnlyList<RealtimeOutboxMetrics> SnapshotMetrics()
    {
        var list = new List<RealtimeOutboxMetrics>();
        foreach (var (connectionId, box) in _outboxes)
        {
            lock (box.Sync)
            {
                if (!box.Closed || box.PendingValues.Count > 0) list.Add(SnapshotLocked(box, connectionId));
            }
        }
        return list;
    }

    public void RemoveConnection(string connectionId)
    {
        if (!_outboxes.TryRemove(connectionId, out var box)) return;
        lock (box.Sync)
        {
            box.Closed = true;
            box.PendingValues.Clear();
            box.PendingHeartbeat = null;
        }
        try { box.Cts.Cancel(); } catch { /* connection already closed */ }
    }

    private Outbox GetOrCreate(string connectionId) =>
        _outboxes.GetOrAdd(connectionId, id => new Outbox(id));

    private static RealtimeOutboxMetrics SnapshotLocked(Outbox box, string? connectionId = null) =>
        new(connectionId ?? box.ConnectionId, box.PendingValues.Count, box.InFlight, box.Closed,
            box.CoalescedValues, box.OverflowDropped, box.SentValues, box.SentBatches,
            box.SentHeartbeats, box.CoalescedHeartbeats, box.SendTimeouts, box.SendFailures,
            box.MaxPendingValues, box.LastSendLatencyMs);

    private void EnsurePumpLocked(Outbox box)
    {
        if (box.Pumping || box.Closed) return;
        box.Pumping = true;
        _ = Task.Run(() => PumpAsync(box));
    }

    private async Task PumpAsync(Outbox box)
    {
        while (true)
        {
            List<RealtimeValueEvent>? batch = null;
            RealtimeHeartbeatEvent? heartbeat = null;
            lock (box.Sync)
            {
                if (box.Closed || (box.PendingValues.Count == 0 && box.PendingHeartbeat is null))
                {
                    box.Pumping = false;
                    return;
                }
                if (box.PendingValues.Count > 0)
                {
                    var take = Math.Min(_batchSize, box.PendingValues.Count);
                    batch = new List<RealtimeValueEvent>(take);
                    foreach (var key in box.PendingValues.Keys.Take(take).ToArray())
                    {
                        batch.Add(box.PendingValues[key]);
                        box.PendingValues.Remove(key);
                    }
                }
                if (box.PendingHeartbeat is { } pendingHeartbeat)
                {
                    heartbeat = pendingHeartbeat;
                    box.PendingHeartbeat = null;
                }
                box.InFlight = true;
            }

            var startedAt = _clock();
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(box.Cts.Token);
                timeout.CancelAfter(_sendTimeoutMs);
                var token = timeout.Token;
                var client = _hub.Clients.Client(box.ConnectionId);
                if (batch is { Count: > 0 })
                {
                    await client.SendCoreAsync("values", [batch], token).WaitAsync(token).ConfigureAwait(false);
                    Scada.Core.Observability.ScadaMetrics.SignalRMessage(inbound: false, batch.Count);
                    lock (box.Sync)
                    {
                        box.SentValues += batch.Count;
                        box.SentBatches++;
                    }
                }
                if (heartbeat is not null)
                {
                    await client.SendCoreAsync("heartbeat", [heartbeat], token).WaitAsync(token).ConfigureAwait(false);
                    Scada.Core.Observability.ScadaMetrics.SignalRMessage(inbound: false);
                    lock (box.Sync) box.SentHeartbeats++;
                }
                lock (box.Sync)
                {
                    box.InFlight = false;
                    box.LastSendLatencyMs = Math.Max(0, _clock() - startedAt);
                }
            }
            catch (OperationCanceledException) when (box.Cts.IsCancellationRequested)
            {
                lock (box.Sync) box.InFlight = false;
                return;
            }
            catch (OperationCanceledException)
            {
                AbortSlowClient(box);
                return;
            }
            catch (Exception ex)
            {
                lock (box.Sync)
                {
                    box.InFlight = false;
                    box.Closed = true;
                    box.SendFailures++;
                    box.PendingValues.Clear();
                    box.PendingHeartbeat = null;
                }
                Interlocked.Increment(ref _sendFailuresTotal);
                _logger.LogDebug(ex, "实时数据推送失败：{ConnectionId}", box.ConnectionId);
                return;
            }
        }
    }

    private void AbortSlowClient(Outbox box)
    {
        lock (box.Sync)
        {
            box.InFlight = false;
            box.Closed = true;
            box.SendTimeouts++;
            box.PendingValues.Clear();
            box.PendingHeartbeat = null;
        }
        Interlocked.Increment(ref _sendTimeoutsTotal);
        if (_sessions.AbortConnection(box.ConnectionId)) Interlocked.Increment(ref _slowClientsAbortedTotal);
        _logger.LogWarning("实时慢客户端发送超时，已断开连接 {ConnectionId} 并清空待发队列", box.ConnectionId);
        try { box.Cts.Cancel(); } catch { /* ignore */ }
    }

    private sealed class Outbox(string connectionId)
    {
        public string ConnectionId { get; } = connectionId;
        public object Sync { get; } = new();
        public Dictionary<int, RealtimeValueEvent> PendingValues { get; } = new();
        public RealtimeHeartbeatEvent? PendingHeartbeat { get; set; }
        public CancellationTokenSource Cts { get; } = new();
        public bool Pumping { get; set; }
        public bool InFlight { get; set; }
        public bool Closed { get; set; }
        public long CoalescedValues { get; set; }
        public long OverflowDropped { get; set; }
        public long SentValues { get; set; }
        public long SentBatches { get; set; }
        public long SentHeartbeats { get; set; }
        public long CoalescedHeartbeats { get; set; }
        public long SendTimeouts { get; set; }
        public long SendFailures { get; set; }
        public int MaxPendingValues { get; set; }
        public long LastSendLatencyMs { get; set; }
    }
}
