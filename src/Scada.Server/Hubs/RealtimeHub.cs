using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Core.Security;
using Scada.Data;
using Scada.Server.Auth;
using Scada.Server.Services;

namespace Scada.Server.Hubs;

[Authorize]
public sealed class RealtimeHub : Hub
{
    private readonly RealtimeSubscriptionStore _subscriptions;
    private readonly SessionRegistry _sessions;
    private readonly AccessModelProvider _access;
    private readonly IRealtimeCache _cache;
    private readonly RealtimeContinuityStore _continuity;
    private readonly RealtimeOutboundDispatcher? _dispatcher;
    private readonly ILogger<RealtimeHub>? _logger;
    private readonly int _maxSubscribeBatchSize;
    private readonly int _maxSnapshotBatchSize;

    public RealtimeHub(
        RealtimeSubscriptionStore subscriptions,
        SessionRegistry sessions,
        AccessModelProvider access,
        IRealtimeCache cache,
        IOptions<ScadaSettings>? settings = null,
        RealtimeContinuityStore? continuity = null,
        RealtimeOutboundDispatcher? dispatcher = null,
        ILogger<RealtimeHub>? logger = null)
    {
        _subscriptions = subscriptions;
        _sessions = sessions;
        _access = access;
        _cache = cache;
        var limits = settings?.Value ?? new ScadaSettings();
        _continuity = continuity ?? new RealtimeContinuityStore(settings);
        _dispatcher = dispatcher;
        _logger = logger;
        _maxSubscribeBatchSize = Math.Max(1, limits.RealtimeMaxSubscribeBatchSize);
        _maxSnapshotBatchSize = Math.Max(1, limits.RealtimeMaxSnapshotBatchSize);
    }

    public override async Task OnConnectedAsync()
    {
        // 长连接的身份在建立时被固定：这里登记快照（含授权指纹与令牌会话号），
        // 供管理操作、登出或周期检查主动断开。
        var userId = Context.User?.GetUserId() ?? 0;
        if (Context.User?.GetUserId() is int authenticatedUserId)
        {
            var access = await _access.ForUserAsync(authenticatedUserId);
            _sessions.Register(Context.ConnectionId, authenticatedUserId,
                Context.User.FindFirstValue(ClaimTypes.Role),
                Context.User.FindFirstValue("credentialsVersion"),
                Context.Abort,
                access.Signature,
                Context.User.GetSessionId());
        }

        // 按 用户 + 浏览器标签页 clientId 绑定逻辑会话：断线后在恢复窗口内重连时，
        // 服务端恢复停放的订阅（版本不跳变）、按最新权限清理无权限测点，并下发 session 能力信息。
        var clientId = Context.GetHttpContext()?.Request.Query["clientId"].FirstOrDefault();
        var binding = _continuity.Bind(Context.ConnectionId, userId, clientId, Context.Abort, Context.User?.GetSessionId());
        var reason = binding.Resumed ? "resumed" : "connected";
        var sessionAccess = await _access.ForUserAsync(userId);

        if (binding.PreviousConnectionId is { } previous && !string.Equals(previous, Context.ConnectionId, StringComparison.Ordinal))
        {
            // 旧传输仍在线（半开连接）或断线期间订阅索引停放在旧连接上：把订阅迁移到新连接。
            // 逻辑订阅集合未变时不推进订阅版本，使客户端携带的订阅版本仍然匹配、可以补发断线期间事件。
            var moved = _subscriptions.Transfer(previous, Context.ConnectionId);
            _dispatcher?.RemoveConnection(previous);
            _sessions.AbortConnection(previous);
            var denied = moved.Where(id => !sessionAccess.AllowsTag(AccessResource.Realtime, AccessAction.Subscribe, id)).ToArray();
            if (denied.Length > 0)
            {
                _subscriptions.Unsubscribe(Context.ConnectionId, denied);
                _continuity.BumpSubscriptionVersion(Context.ConnectionId, "unauthorized_cleanup");
                reason = "unauthorized_cleanup";
            }
            else if (moved.Length > 0)
            {
                reason = "resumed";
            }
        }

        await SendSessionEventAsync(reason);
        await base.OnConnectedAsync();
    }

    /// <summary>客户端主动心跳：刷新最后活跃/心跳时间，返回服务端序号、订阅版本与心跳参数。</summary>
    public Task<RealtimeHeartbeatInfo> Heartbeat()
    {
        var info = _continuity.Heartbeat(Context.ConnectionId, _subscriptions.CountOf(Context.ConnectionId));
        return Task.FromResult(info);
    }

    /// <summary>客户端确认已处理到的事件序号（最后确认序列号），用于重连补发起点。</summary>
    public Task<long> Ack(long sequence)
    {
        return Task.FromResult(_continuity.Acknowledge(Context.ConnectionId, sequence));
    }

    // 订阅时即过滤无权测点，返回实际生效的测点；推送时还会按当前授权再过滤一次。
    // 权限位与作用域统一由 PermissionMatrix 的 Realtime × Subscribe 决定。
    // 返回值是客户端确认订阅状态的唯一依据：未出现在返回值里的测点视为拒绝（无权限或超过单客户端订阅上限）。
    public async Task<int[]> Subscribe(int[] tagIds)
    {
        EnsureRateLimit();
        var raw = tagIds ?? [];
        EnsureBatchSize(raw.Length, _maxSubscribeBatchSize, "Subscribe", "订阅", "Scada:RealtimeMaxSubscribeBatchSize");
        var requested = raw.Where(id => id > 0).Distinct().ToArray();
        var access = await _access.ForUserAsync(Context.User?.GetUserId());
        var allowedByAccess = new List<int>(requested.Length);
        var denied = new List<int>();
        foreach (var id in requested)
        {
            if (access.AllowsTag(AccessResource.Realtime, AccessAction.Subscribe, id)) allowedByAccess.Add(id);
            else denied.Add(id);
        }

        // 同一连接上再次申请却被拒绝的测点必须从服务端订阅表移除，
        // 避免权限撤销后旧订阅继续残留在订阅索引里。
        var deniedRemoved = denied.Count > 0 ? _subscriptions.Unsubscribe(Context.ConnectionId, denied).Removed : [];
        // 超过单客户端订阅总量上限的新测点不生效；重复申请已订阅测点幂等，不占新名额、不推进版本。
        var change = _subscriptions.Subscribe(Context.ConnectionId, allowedByAccess, _continuity.MaxSubscriptions, out var limitExceeded);
        var effective = allowedByAccess.Where(id => !limitExceeded.Contains(id)).ToArray();
        if (change.Added.Length > 0 || deniedRemoved.Length > 0)
        {
            var reason = deniedRemoved.Length > 0 && change.Added.Length == 0 ? "unauthorized_cleanup" : "subscribe";
            _continuity.BumpSubscriptionVersion(Context.ConnectionId, reason);
            await SendSessionEventAsync(reason);
        }
        return effective;
    }

    public void Unsubscribe(int[] tagIds)
    {
        EnsureRateLimit();
        var raw = tagIds ?? [];
        EnsureBatchSize(raw.Length, _maxSubscribeBatchSize, "Unsubscribe", "取消订阅", "Scada:RealtimeMaxSubscribeBatchSize");
        var change = _subscriptions.Unsubscribe(Context.ConnectionId, raw);
        if (change.Removed.Length == 0) return;
        _continuity.BumpSubscriptionVersion(Context.ConnectionId, "unsubscribe");
        _ = SendSessionEventAsync("unsubscribe");
    }

    // 重连对齐用：返回有权查看的测点当前最新缓存快照，每条都带采样时间戳与质量码。
    // 客户端在订阅恢复后先按快照时间戳对齐，再处理补发与缓冲的增量；早于快照的旧连接迟到消息不会让时间回退。
    public async Task<TagValue[]> Snapshot(int[] tagIds)
    {
        EnsureRateLimit();
        var raw = tagIds ?? [];
        EnsureBatchSize(raw.Length, _maxSnapshotBatchSize, "Snapshot", "快照", "Scada:RealtimeMaxSnapshotBatchSize");
        var ids = raw.Where(id => id > 0).Distinct().ToArray();
        if (ids.Length == 0) return [];
        var access = await _access.ForUserAsync(Context.User?.GetUserId());
        var allowed = ids.Where(id => access.AllowsTag(AccessResource.Realtime, AccessAction.Read, id)).ToArray();
        return allowed.Length == 0 ? [] : [.. _cache.GetMany(allowed)];
    }

    /// <summary>
    /// 断线重连补发：按客户端最后确认序号与已知订阅版本返回未收到的保留事件。
    /// 补发前先按最新权限清理无权限订阅；版本不一致、缓冲已淘汰或测点已无权时只返回可补发部分并标记截断，
    /// 客户端随后以 Snapshot 补齐关键状态。
    /// </summary>
    public async Task<RealtimeResumeResult> Resume(long lastAcknowledgedSequence, long knownSubscriptionVersion, int[]? desiredTagIds = null)
    {
        EnsureRateLimit();
        var userId = Context.User?.GetUserId() ?? _continuity.Get(Context.ConnectionId)?.UserId ?? 0;
        var access = await _access.ForUserAsync(userId);
        var changed = false;
        var unauthorizedRemoved = false;
        var current = _subscriptions.TagsOf(Context.ConnectionId);
        var unauthorized = current.Where(id => !access.AllowsTag(AccessResource.Realtime, AccessAction.Subscribe, id)).ToArray();
        if (unauthorized.Length > 0)
        {
            var removed = _subscriptions.Unsubscribe(Context.ConnectionId, unauthorized).Removed;
            if (removed.Length > 0)
            {
                changed = true;
                unauthorizedRemoved = true;
            }
        }
        if (desiredTagIds is not null)
        {
            // 客户端携带当前期望订阅集合：回收断线期间已释放的停放订阅（例如断线时页面卸载/切换了画面）。
            var desired = desiredTagIds.Where(id => id > 0).ToHashSet();
            var extra = _subscriptions.TagsOf(Context.ConnectionId).Where(id => !desired.Contains(id)).ToArray();
            if (extra.Length > 0)
            {
                var removed = _subscriptions.Unsubscribe(Context.ConnectionId, extra).Removed;
                if (removed.Length > 0) changed = true;
            }
        }
        if (changed)
        {
            var reason = unauthorizedRemoved ? "unauthorized_cleanup" : "resync";
            _continuity.BumpSubscriptionVersion(Context.ConnectionId, reason);
            await SendSessionEventAsync(reason);
        }

        if (lastAcknowledgedSequence > 0) _continuity.Acknowledge(Context.ConnectionId, lastAcknowledgedSequence);
        var allowed = _subscriptions.TagsOf(Context.ConnectionId)
            .Where(id => access.AllowsTag(AccessResource.Realtime, AccessAction.Subscribe, id))
            .ToHashSet();
        return _continuity.CollectResume(Context.ConnectionId, lastAcknowledgedSequence, knownSubscriptionVersion, allowed);
    }

    // 单次请求规模限制：返回可识别的错误码、请求数量、上限与配置键，客户端据此调整分批参数。
    private static void EnsureBatchSize(int requested, int limit, string method, string label, string settingKey)
    {
        if (requested <= limit) return;
        var code = $"realtime_{method.ToLowerInvariant()}_batch_too_large";
        throw new HubException($"{code}: 单次{label}最多 {limit} 个测点，本次请求 {requested} 个，请按 {settingKey} 分批请求");
    }

    private void EnsureRateLimit()
    {
        _continuity.EnsureConnection(Context.ConnectionId, Context.User?.GetUserId() ?? 0);
        if (_continuity.TryConsumeRateLimit(Context.ConnectionId, out var retryAfterMs)) return;
        throw new HubException($"realtime_rate_limited: 客户端请求过于频繁，请在 {retryAfterMs}ms 后重试");
    }

    private async Task SendSessionEventAsync(string reason)
    {
        try
        {
            var clients = Clients;
            if (clients is null) return;
            var evt = _continuity.BuildSessionEvent(Context.ConnectionId, reason, _subscriptions.CountOf(Context.ConnectionId));
            await clients.Caller.SendAsync("session", evt);
        }
        catch (Exception ex)
        {
            // session 通知是能力协商的加速信息，丢失时客户端仍可走 Subscribe + Snapshot 兼容路径。
            _logger?.LogDebug(ex, "实时会话状态通知发送失败：{ConnectionId}", Context.ConnectionId);
        }
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        // 可恢复会话（带 clientId）断线后保留订阅索引但改由停放映射解析：发布侧继续把断线期间的
        // 事件写入其有界补发缓冲而不发送；恢复窗口内重连迁移回新连接（版本不变），超时由巡检清理。
        // 旧客户端（无 clientId）的临时会话立即移除订阅，行为与之前一致。
        var state = _continuity.Unbind(Context.ConnectionId);
        if (state is null || !state.Resumable) _subscriptions.Remove(Context.ConnectionId);
        _dispatcher?.RemoveConnection(Context.ConnectionId);
        _sessions.Unregister(Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }
}
