using System.Collections.Concurrent;
using Microsoft.Extensions.Options;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Server.Hubs;

namespace Scada.Server.Services;

/// <summary>逻辑实时会话（按 用户 + 客户端实例 标识）的连接绑定结果。</summary>
public sealed record RealtimeConnectionBinding(
    string SessionKey,
    string? ClientId,
    string? PreviousConnectionId,
    bool Resumed,
    long SubscriptionVersion,
    long LastSequence,
    long LastAcknowledgedSequence,
    long ServerTimestamp);

public sealed record RealtimePurgedSession(string SessionKey, string? ParkedConnectionId);

public sealed record RealtimeSessionInfo(
    string SessionKey,
    string? ClientId,
    int UserId,
    string? ConnectionId,
    string? ParkedConnectionId,
    long SubscriptionVersion,
    long LastSequence,
    long OldestAvailableSequence,
    long LastAcknowledgedSequence,
    long LastActivityAt,
    long LastHeartbeatAt,
    long? DisconnectedAt,
    long LastReclaimedAt,
    int BufferedEvents,
    int EvictedEvents,
    int ReclaimedSubscriptions);

/// <summary>
/// 单个逻辑客户端的连续性状态：订阅版本、全局事件序号、最后确认序号、有界补发环形缓冲、
/// 请求令牌桶以及断线期间停放的订阅集合。所有可变字段都由 <see cref="Sync"/> 保护。
/// </summary>
public sealed class RealtimeSessionState
{
    internal readonly object Sync = new();
    internal readonly Queue<RealtimeValueEvent> Replay = new();
    internal Action? Abort { get; set; }
    internal double RateTokens { get; set; }
    internal long RateUpdatedAt { get; set; }
    public string SessionKey { get; internal set; } = string.Empty;
    public string? ClientId { get; internal set; }
    public int UserId { get; internal set; }
    public string? SessionId { get; internal set; }
    public string? ConnectionId { get; internal set; }
    public string? ParkedConnectionId { get; internal set; }
    public long SubscriptionVersion { get; internal set; }
    public long LastSequence { get; internal set; }
    public long LastAcknowledgedSequence { get; internal set; }
    public long OldestAvailableSequence { get; internal set; } = 1;
    public long LastActivityAt { get; internal set; }
    public long LastHeartbeatAt { get; internal set; }
    public long? DisconnectedAt { get; internal set; }
    public long LastReclaimedAt { get; internal set; }
    public int EvictedEvents { get; internal set; }
    public int ReclaimedSubscriptions { get; internal set; }
    public bool Resumable => ClientId is not null;
}

/// <summary>
/// SignalR 实时连接连续性存储：为每个逻辑客户端维护订阅版本、单调事件序号、最后确认序号、
/// 有界事件补发缓冲、客户端请求令牌桶和空闲/断线时间戳。与 <see cref="RealtimeSubscriptionStore"/>
/// 配合：后者维护 连接 → 测点 反向索引，本存储维护跨物理连接的逻辑会话。
/// </summary>
public sealed class RealtimeContinuityStore
{
    private readonly ConcurrentDictionary<string, RealtimeSessionState> _sessions = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, RealtimeSessionState> _byConnection = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, RealtimeSessionState> _parkedByConnection = new(StringComparer.Ordinal);
    private readonly Func<long> _clock;

    public RealtimeContinuityStore(IOptions<ScadaSettings>? settings = null, Func<long>? clock = null)
    {
        var value = settings?.Value ?? new ScadaSettings();
        _clock = clock ?? ScadaTime.NowMs;
        MaxSubscriptions = Math.Max(1, value.RealtimeMaxSubscriptionsPerClient);
        RateLimitPerSecond = Math.Max(1, value.RealtimeClientRateLimitPerSecond);
        RateLimitBurst = Math.Max(1, value.RealtimeClientRateLimitBurst);
        EventBufferCapacity = Math.Max(1, value.RealtimeEventBufferCapacity);
        ResumeWindowMs = Math.Max(1, value.RealtimeResumeWindowMs);
        IdleTimeoutMs = Math.Max(1, value.RealtimeSubscriptionIdleTimeoutMs);
        HeartbeatIntervalMs = Math.Max(0, value.RealtimeHeartbeatMs);
        HeartbeatTimeoutMs = HeartbeatIntervalMs > 0 ? Math.Max(HeartbeatIntervalMs * 3, 15_000) : 0;
        SlowClientSendTimeoutMs = Math.Max(100, value.RealtimeSlowClientSendTimeoutMs);
        OutboundMaxPendingValues = Math.Max(1, value.RealtimeOutboundMaxPendingValues);
        OutboundBatchSize = Math.Max(1, value.RealtimeOutboundBatchSize);
        SweepIntervalMs = Math.Max(100, value.RealtimeSubscriptionSweepIntervalMs);
    }

    public int MaxSubscriptions { get; }
    public int RateLimitPerSecond { get; }
    public int RateLimitBurst { get; }
    public int EventBufferCapacity { get; }
    public long ResumeWindowMs { get; }
    public long IdleTimeoutMs { get; }
    public long HeartbeatIntervalMs { get; }
    public long HeartbeatTimeoutMs { get; }
    public long SlowClientSendTimeoutMs { get; }
    public int OutboundMaxPendingValues { get; }
    public int OutboundBatchSize { get; }
    public int SweepIntervalMs { get; }
    public Func<long> Clock => _clock;

    public static string? NormalizeClientId(string? clientId)
    {
        if (string.IsNullOrWhiteSpace(clientId)) return null;
        var trimmed = clientId.Trim();
        if (trimmed.Length is < 1 or > 64) return null;
        foreach (var ch in trimmed)
        {
            if (char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_') continue;
            return null;
        }
        return trimmed;
    }

    public static string SessionKeyFor(int userId, string? normalizedClientId, string connectionId) =>
        normalizedClientId is null ? $"conn:{connectionId}" : $"u{userId}:c{normalizedClientId}";

    /// <summary>
    /// 绑定物理连接到逻辑会话。同一 用户 + clientId 再次连接时返回旧连接（仍在线的半开连接，
    /// 或断线期间仍保留订阅索引的停放连接），调用方把订阅索引迁移到新连接；订阅版本保持不变。
    /// </summary>
    public RealtimeConnectionBinding Bind(string connectionId, int userId, string? clientId, Action? abort, string? sessionId = null)
    {
        var now = _clock();
        var normalized = NormalizeClientId(clientId);
        var key = SessionKeyFor(userId, normalized, connectionId);

        // 同一物理连接若此前以临时连接键登记过（例如发布侧先创建），先解除旧映射，避免重复路由。
        if (_byConnection.TryGetValue(connectionId, out var existing) && !string.Equals(existing.SessionKey, key, StringComparison.Ordinal))
        {
            _byConnection.TryRemove(new KeyValuePair<string, RealtimeSessionState>(connectionId, existing));
            lock (existing.Sync)
            {
                if (ReferenceEquals(existing.ConnectionId, connectionId)) existing.ConnectionId = null;
            }
        }

        var state = _sessions.GetOrAdd(key, k => CreateState(k, normalized, userId, now));
        string? previousConnection;
        bool resumed;
        lock (state.Sync)
        {
            resumed = state.LastActivityAt != 0 || state.LastSequence > 0 || state.SubscriptionVersion > 0
                || state.DisconnectedAt is not null || state.ConnectionId is not null || state.ParkedConnectionId is not null;
            var previousActive = state.ConnectionId;
            var previousParked = state.ParkedConnectionId;
            previousConnection = previousActive is not null && !string.Equals(previousActive, connectionId, StringComparison.Ordinal)
                ? previousActive
                : previousParked is not null && !string.Equals(previousParked, connectionId, StringComparison.Ordinal)
                    ? previousParked
                    : null;
            state.ParkedConnectionId = null;
            state.ClientId = normalized;
            state.UserId = userId;
            state.SessionId = sessionId ?? state.SessionId;
            state.Abort = abort;
            state.ConnectionId = connectionId;
            state.DisconnectedAt = null;
            if (state.LastActivityAt == 0)
            {
                state.RateTokens = RateLimitBurst;
                state.RateUpdatedAt = now;
                state.LastHeartbeatAt = now;
                state.OldestAvailableSequence = 1;
            }
            state.LastActivityAt = now;
            _byConnection[connectionId] = state;
            if (previousConnection is not null)
            {
                if (_byConnection.TryGetValue(previousConnection, out var oldState) && ReferenceEquals(oldState, state))
                    _byConnection.TryRemove(new KeyValuePair<string, RealtimeSessionState>(previousConnection, oldState));
                if (_parkedByConnection.TryGetValue(previousConnection, out var parkedState) && ReferenceEquals(parkedState, state))
                    _parkedByConnection.TryRemove(new KeyValuePair<string, RealtimeSessionState>(previousConnection, parkedState));
            }
        }

        lock (state.Sync)
        {
            return new RealtimeConnectionBinding(
                state.SessionKey, state.ClientId, previousConnection, resumed,
                state.SubscriptionVersion, state.LastSequence, state.LastAcknowledgedSequence, now);
        }
    }

    private static RealtimeSessionState CreateState(string key, string? clientId, int userId, long now) => new()
    {
        SessionKey = key,
        ClientId = clientId,
        UserId = userId,
        LastActivityAt = 0,
        RateUpdatedAt = now
    };

    public RealtimeSessionState? Get(string connectionId) =>
        _byConnection.TryGetValue(connectionId, out var state) ? state : null;

    /// <summary>按物理连接标识查找逻辑会话：包括在线绑定与断线后保留订阅索引的停放连接。</summary>
    public RealtimeSessionState? Resolve(string connectionId) =>
        _byConnection.TryGetValue(connectionId, out var state) ? state
        : _parkedByConnection.TryGetValue(connectionId, out var parked) ? parked : null;

    public bool IsActive(string connectionId) => _byConnection.ContainsKey(connectionId);

    public int? UserIdFor(string connectionId)
    {
        var state = Resolve(connectionId);
        if (state is null) return null;
        lock (state.Sync) return state.UserId;
    }

    public RealtimeSessionState? GetByKey(string sessionKey) =>
        _sessions.TryGetValue(sessionKey, out var state) ? state : null;

    /// <summary>发布侧兜底：为尚未经过 OnConnected 的连接创建临时会话（单位测试/异常顺序）。</summary>
    public RealtimeSessionState EnsureConnection(string connectionId, int userId = 0)
    {
        if (_byConnection.TryGetValue(connectionId, out var existing)) return existing;
        if (_parkedByConnection.TryGetValue(connectionId, out var parked)) return parked;
        var now = _clock();
        var key = $"conn:{connectionId}";
        var state = _sessions.GetOrAdd(key, k => CreateState(k, null, userId, now));
        lock (state.Sync)
        {
            if (state.LastActivityAt == 0)
            {
                state.RateTokens = RateLimitBurst;
                state.RateUpdatedAt = now;
                state.LastHeartbeatAt = now;
                state.LastActivityAt = now;
            }
            state.ConnectionId ??= connectionId;
        }
        _byConnection[connectionId] = state;
        return state;
    }

    /// <summary>
    /// 解绑物理连接。可恢复会话保留逻辑状态、补发缓冲，并把该连接记作停放连接，
    /// 使停放在订阅表里的索引在恢复窗口内仍能被发布侧生成补发事件；临时会话立即移除。
    /// </summary>
    public RealtimeSessionState? Unbind(string connectionId)
    {
        if (!_byConnection.TryRemove(connectionId, out var state)) return null;
        var now = _clock();
        lock (state.Sync)
        {
            if (!string.Equals(state.ConnectionId, connectionId, StringComparison.Ordinal)) return null;
            state.ConnectionId = null;
            state.Abort = null;
            state.DisconnectedAt = now;
            if (state.Resumable)
            {
                state.ParkedConnectionId = connectionId;
                _parkedByConnection[connectionId] = state;
            }
            else
            {
                state.ParkedConnectionId = null;
                _sessions.TryRemove(new KeyValuePair<string, RealtimeSessionState>(state.SessionKey, state));
            }
        }
        return state;
    }

    public bool TouchActivity(string connectionId, bool heartbeat = false)
    {
        var state = Resolve(connectionId);
        if (state is null) return false;
        var now = _clock();
        lock (state.Sync)
        {
            state.LastActivityAt = now;
            if (heartbeat) state.LastHeartbeatAt = now;
        }
        return true;
    }

    /// <summary>订阅集合真实变化时推进订阅版本，供事件标注与客户端识别旧版本事件。</summary>
    public long BumpSubscriptionVersion(string connectionId, string? reason = null)
    {
        var state = Resolve(connectionId);
        if (state is null) return 0;
        lock (state.Sync)
        {
            state.SubscriptionVersion++;
            return state.SubscriptionVersion;
        }
    }

    public long SubscriptionVersionOf(string connectionId)
    {
        var state = Resolve(connectionId);
        if (state is null) return 0;
        lock (state.Sync) return state.SubscriptionVersion;
    }

    public long LastSequenceOf(string connectionId)
    {
        var state = Resolve(connectionId);
        if (state is null) return 0;
        lock (state.Sync) return state.LastSequence;
    }

    public long LastAcknowledgedSequenceOf(string connectionId)
    {
        var state = Resolve(connectionId);
        if (state is null) return 0;
        lock (state.Sync) return state.LastAcknowledgedSequence;
    }

    /// <summary>客户端请求令牌桶：按配置速率补充，消费失败返回建议重试等待毫秒。</summary>
    public bool TryConsumeRateLimit(string connectionId, out int retryAfterMs)
    {
        retryAfterMs = 0;
        var state = Resolve(connectionId);
        if (state is null) return true;
        var now = _clock();
        lock (state.Sync)
        {
            var elapsed = Math.Max(0, now - state.RateUpdatedAt);
            var refilled = state.RateTokens + elapsed / 1000d * RateLimitPerSecond;
            state.RateTokens = Math.Min(RateLimitBurst, refilled);
            state.RateUpdatedAt = now;
            if (state.RateTokens >= 1)
            {
                state.RateTokens -= 1;
                state.LastActivityAt = now;
                return true;
            }
            var missing = 1 - state.RateTokens;
            retryAfterMs = Math.Max(1, (int)Math.Ceiling(missing / RateLimitPerSecond * 1000d));
            return false;
        }
    }

    /// <summary>
    /// 为一批测点值分配单调事件序号、写入补发缓冲并返回对外推送事件。
    /// 每个事件都带当前订阅版本、采样时间戳与服务端发送时间。
    /// </summary>
    public RealtimeValueEvent[] AppendValues(string connectionId, IReadOnlyList<TagValue> values, long serverTimestamp)
    {
        if (values.Count == 0) return [];
        var state = EnsureConnection(connectionId);
        lock (state.Sync)
        {
            var events = new RealtimeValueEvent[values.Count];
            for (var i = 0; i < values.Count; i++)
            {
                var value = values[i];
                state.LastSequence++;
                var evt = RealtimeValueEvent.FromTagValue(value, state.LastSequence, serverTimestamp, state.SubscriptionVersion);
                events[i] = evt;
                state.Replay.Enqueue(evt);
                while (state.Replay.Count > EventBufferCapacity)
                {
                    state.Replay.Dequeue();
                    state.EvictedEvents++;
                }
            }
            state.OldestAvailableSequence = state.Replay.Count > 0 ? state.Replay.Peek().Sequence : state.LastSequence + 1;
            return events;
        }
    }

    /// <summary>记录客户端最后确认（已处理）的事件序号；不会超过服务端已产生的最大序号。</summary>
    public long Acknowledge(string connectionId, long sequence)
    {
        var state = Resolve(connectionId);
        if (state is null) return 0;
        var now = _clock();
        lock (state.Sync)
        {
            state.LastActivityAt = now;
            if (sequence <= 0) return state.LastAcknowledgedSequence;
            var effective = Math.Min(sequence, state.LastSequence);
            if (effective > state.LastAcknowledgedSequence) state.LastAcknowledgedSequence = effective;
            return state.LastAcknowledgedSequence;
        }
    }

    /// <summary>
    /// 按最后确认序号收集补发事件。仅当客户端已知订阅版本与服务端一致、
    /// 且所需区间未被环形缓冲淘汰时才可用；返回的事件按原事件序号升序。
    /// 当前仍有权订阅的测点集合由调用方通过 <paramref name="allowedTags"/> 传入，无权测点绝不进入补发。
    /// </summary>
    public RealtimeResumeResult CollectResume(
        string connectionId,
        long lastAcknowledgedSequence,
        long knownSubscriptionVersion,
        IReadOnlySet<int>? allowedTags = null)
    {
        var state = EnsureConnection(connectionId);
        var now = _clock();
        lock (state.Sync)
        {
            state.LastActivityAt = now;
            state.LastHeartbeatAt = now;
            var version = state.SubscriptionVersion;
            var lastSequence = state.LastSequence;
            var oldest = state.Replay.Count > 0 ? state.Replay.Peek().Sequence : lastSequence + 1;
            var versionMatches = knownSubscriptionVersion == version;
            var replay = new List<RealtimeValueEvent>();
            var truncated = !versionMatches;

            if (lastAcknowledgedSequence > 0 && lastSequence > 0)
            {
                if (oldest > lastAcknowledgedSequence + 1) truncated = true;
                foreach (var evt in state.Replay)
                {
                    if (evt.Sequence <= lastAcknowledgedSequence) continue;
                    if (!versionMatches || evt.SubscriptionVersion != version) continue;
                    if (allowedTags is not null && !allowedTags.Contains(evt.TagId)) continue;
                    replay.Add(evt);
                }
            }
            else if (lastAcknowledgedSequence <= 0 && lastSequence > 0)
            {
                // 未确认过任何事件的新会话不需要补发；保留空结果并依赖 Snapshot 对齐。
                replay.Clear();
            }

            if (!versionMatches) replay.Clear();
            return new RealtimeResumeResult(
                version,
                state.LastAcknowledgedSequence,
                lastSequence,
                now,
                versionMatches,
                truncated,
                oldest,
                [.. replay],
                HeartbeatIntervalMs,
                HeartbeatTimeoutMs,
                IdleTimeoutMs,
                MaxSubscriptions,
                RateLimitPerSecond);
        }
    }

    public RealtimeHeartbeatInfo Heartbeat(string connectionId, int activeSubscriptions)
    {
        var state = EnsureConnection(connectionId);
        var now = _clock();
        lock (state.Sync)
        {
            state.LastActivityAt = now;
            state.LastHeartbeatAt = now;
            return new RealtimeHeartbeatInfo(
                now,
                state.LastSequence,
                state.SubscriptionVersion,
                state.LastAcknowledgedSequence,
                activeSubscriptions,
                HeartbeatIntervalMs,
                HeartbeatTimeoutMs,
                IdleTimeoutMs,
                MaxSubscriptions,
                RateLimitPerSecond);
        }
    }

    /// <summary>更新会话最后活跃时间为当前时间（空闲回收后重置计时，避免每个巡检周期重复回收）。</summary>
    public void MarkReclaimed(RealtimeSessionState state, int removedCount, long? now = null)
    {
        lock (state.Sync)
        {
            state.LastReclaimedAt = now ?? _clock();
            state.ReclaimedSubscriptions += removedCount;
            state.LastActivityAt = state.LastReclaimedAt;
        }
    }

    public void MarkActivity(RealtimeSessionState state, long now)
    {
        lock (state.Sync)
        {
            state.LastActivityAt = now;
            if (state.ConnectionId is not null) state.LastHeartbeatAt = now;
        }
    }

    public long SubscriptionVersionOf(RealtimeSessionState state)
    {
        lock (state.Sync) return state.SubscriptionVersion;
    }

    /// <summary>
    /// 清理超过恢复窗口仍处于断线状态的逻辑会话，释放补发缓冲并返回被清理会话的停放连接标识，
    /// 调用方据此清掉订阅表中仍在停放的订阅索引。
    /// </summary>
    public IReadOnlyList<RealtimePurgedSession> PurgeExpired(long now, long? resumeWindowMs = null)
    {
        var window = resumeWindowMs ?? ResumeWindowMs;
        var removed = new List<RealtimePurgedSession>();
        foreach (var (key, state) in _sessions)
        {
            bool expired;
            string? parkedConnection;
            lock (state.Sync)
            {
                expired = state.ConnectionId is null
                    && (state.DisconnectedAt is long disconnected && now - disconnected > window || !state.Resumable);
                parkedConnection = state.ParkedConnectionId;
            }
            if (!expired) continue;
            if (!_sessions.TryRemove(new KeyValuePair<string, RealtimeSessionState>(key, state))) continue;
            if (parkedConnection is not null)
                _parkedByConnection.TryRemove(new KeyValuePair<string, RealtimeSessionState>(parkedConnection, state));
            removed.Add(new RealtimePurgedSession(key, parkedConnection));
        }
        return removed;
    }

    public IReadOnlyList<(string ConnectionId, RealtimeSessionState State)> ActiveConnections()
    {
        var result = new List<(string, RealtimeSessionState)>();
        foreach (var (connectionId, state) in _byConnection)
        {
            lock (state.Sync)
            {
                if (string.Equals(state.ConnectionId, connectionId, StringComparison.Ordinal)) result.Add((connectionId, state));
            }
        }
        return result;
    }

    public IReadOnlyList<RealtimeSessionInfo> Snapshot()
    {
        var result = new List<RealtimeSessionInfo>();
        foreach (var state in _sessions.Values)
        {
            lock (state.Sync)
            {
                result.Add(new RealtimeSessionInfo(
                    state.SessionKey, state.ClientId, state.UserId, state.ConnectionId, state.ParkedConnectionId,
                    state.SubscriptionVersion, state.LastSequence, state.OldestAvailableSequence,
                    state.LastAcknowledgedSequence, state.LastActivityAt, state.LastHeartbeatAt,
                    state.DisconnectedAt, state.LastReclaimedAt, state.Replay.Count, state.EvictedEvents, state.ReclaimedSubscriptions));
            }
        }
        return result;
    }

    public RealtimeSessionInfo? GetInfo(string connectionId)
    {
        var state = Get(connectionId);
        if (state is null) return null;
        lock (state.Sync)
        {
            return new RealtimeSessionInfo(
                state.SessionKey, state.ClientId, state.UserId, state.ConnectionId, state.ParkedConnectionId,
                state.SubscriptionVersion, state.LastSequence, state.OldestAvailableSequence,
                state.LastAcknowledgedSequence, state.LastActivityAt, state.LastHeartbeatAt,
                state.DisconnectedAt, state.LastReclaimedAt, state.Replay.Count, state.EvictedEvents, state.ReclaimedSubscriptions);
        }
    }

    /// <summary>构建会话状态事件（session），供 Hub 与回收巡检推送。</summary>
    public RealtimeSessionEvent BuildSessionEvent(string connectionId, string reason, int activeSubscriptions, long? serverTimestamp = null)
    {
        var state = EnsureConnection(connectionId);
        var now = serverTimestamp ?? _clock();
        lock (state.Sync)
        {
            return new RealtimeSessionEvent(
                state.ClientId,
                state.SubscriptionVersion,
                state.LastSequence,
                state.LastAcknowledgedSequence,
                activeSubscriptions,
                now,
                HeartbeatIntervalMs,
                HeartbeatTimeoutMs,
                IdleTimeoutMs,
                MaxSubscriptions,
                RateLimitPerSecond,
                reason);
        }
    }

    public RealtimeHeartbeatEvent BuildHeartbeatEvent(string connectionId, int activeSubscriptions, long? serverTimestamp = null)
    {
        var state = EnsureConnection(connectionId);
        var now = serverTimestamp ?? _clock();
        lock (state.Sync)
        {
            return new RealtimeHeartbeatEvent(now, state.LastSequence, state.SubscriptionVersion, activeSubscriptions);
        }
    }
}
