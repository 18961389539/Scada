using Microsoft.AspNetCore.SignalR;
using Scada.Core.Security;
using Scada.Data;
using Scada.Server.Hubs;

namespace Scada.Server.Services;

public sealed record RealtimeJanitorResult(int PurgedSessions, int ReclaimedTags, int UnauthorizedRemovedTags, int NotifiedConnections);

/// <summary>
/// 实时订阅生命周期巡检：
/// 1) 长时间未使用（无订阅/快照/确认/心跳活动）的连接清空订阅并推进订阅版本，通知客户端重新申请；
/// 2) 权限已撤销的测点从运行中连接的订阅表清除，避免继续推送或进入重连补发；
/// 3) 超过恢复窗口仍断线的逻辑会话连同补发缓冲一起回收。
/// </summary>
public sealed class RealtimeSubscriptionJanitor : BackgroundService
{
    private readonly RealtimeSubscriptionStore _subscriptions;
    private readonly RealtimeContinuityStore _continuity;
    private readonly AccessModelProvider _access;
    private readonly IHubContext<RealtimeHub> _hub;
    private readonly ILogger<RealtimeSubscriptionJanitor> _logger;

    public RealtimeSubscriptionJanitor(
        RealtimeSubscriptionStore subscriptions,
        RealtimeContinuityStore continuity,
        AccessModelProvider access,
        IHubContext<RealtimeHub> hub,
        ILogger<RealtimeSubscriptionJanitor> logger)
    {
        _subscriptions = subscriptions;
        _continuity = continuity;
        _access = access;
        _hub = hub;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(_continuity.SweepIntervalMs));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    var result = await SweepAsync(cancellationToken: stoppingToken);
                    if (result.ReclaimedTags > 0 || result.UnauthorizedRemovedTags > 0)
                        _logger.LogInformation("实时订阅巡检：回收空闲测点 {Reclaimed} 个，清退无权限测点 {Unauthorized} 个，通知 {Notified} 个连接",
                            result.ReclaimedTags, result.UnauthorizedRemovedTags, result.NotifiedConnections);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "实时订阅巡检失败，下个周期重试");
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>执行一轮巡检；公开给自动化验收通过可控时钟直接驱动。</summary>
    public async Task<RealtimeJanitorResult> SweepAsync(long? now = null, CancellationToken cancellationToken = default)
    {
        var timestamp = now ?? _continuity.Clock();
        var purgedSessions = _continuity.PurgeExpired(timestamp);
        var purged = purgedSessions.Count;
        foreach (var expired in purgedSessions)
        {
            // 断线超过恢复窗口：清掉仍停放在订阅表里的索引，避免反向索引长期残留在已死的连接标识上。
            if (expired.ParkedConnectionId is { } parkedConnection)
                _subscriptions.Remove(parkedConnection);
        }
        var active = _continuity.ActiveConnections();
        if (active.Count == 0) return new RealtimeJanitorResult(purged, 0, 0, 0);

        var model = await _access.GetAsync(cancellationToken);
        var reclaimed = 0;
        var unauthorizedRemoved = 0;
        var notified = 0;

        foreach (var (connectionId, state) in active)
        {
            var info = _continuity.GetInfo(connectionId);
            if (info is null) continue;
            var tags = _subscriptions.TagsOf(connectionId);
            if (tags.Length == 0) continue;

            // 无权限订阅清理：权限在连接存活期间被撤销时， broadcaster 不再推送，
            // 这里把残留订阅从服务端索引移除并推进订阅版本。
            var userAccess = model.For(info.UserId);
            var denied = tags.Where(id => !userAccess.AllowsTag(AccessResource.Realtime, AccessAction.Subscribe, id)).ToArray();
            if (denied.Length > 0)
            {
                var removed = _subscriptions.Unsubscribe(connectionId, denied).Removed;
                if (removed.Length > 0)
                {
                    unauthorizedRemoved += removed.Length;
                    _continuity.BumpSubscriptionVersion(connectionId, "unauthorized_cleanup");
                    if (await NotifySessionAsync(connectionId, "unauthorized_cleanup", cancellationToken)) notified++;
                }
                tags = _subscriptions.TagsOf(connectionId);
            }

            if (tags.Length == 0) continue;
            // 长时间未使用订阅回收：连接超过空闲时限没有任何活动（客户端每心跳周期会续期，
            // 因此只会回收真正失活/半开或未运行心跳的客户端订阅）。
            var refreshed = _continuity.GetInfo(connectionId);
            if (refreshed is null || timestamp - refreshed.LastActivityAt <= _continuity.IdleTimeoutMs) continue;
            var cleared = _subscriptions.Clear(connectionId);
            if (cleared.Length == 0) continue;
            reclaimed += cleared.Length;
            _continuity.BumpSubscriptionVersion(connectionId, "idle_reclaim");
            _continuity.MarkReclaimed(state, cleared.Length, timestamp);
            if (await NotifySessionAsync(connectionId, "idle_reclaim", cancellationToken)) notified++;
        }

        return new RealtimeJanitorResult(purged, reclaimed, unauthorizedRemoved, notified);
    }

    private async Task<bool> NotifySessionAsync(string connectionId, string reason, CancellationToken cancellationToken)
    {
        try
        {
            var evt = _continuity.BuildSessionEvent(connectionId, reason, _subscriptions.CountOf(connectionId));
            await _hub.Clients.Client(connectionId).SendCoreAsync("session", [evt], cancellationToken)
                .WaitAsync(TimeSpan.FromSeconds(1), cancellationToken);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogDebug(ex, "实时会话清理通知发送失败：{ConnectionId} ({Reason})", connectionId, reason);
            return false;
        }
    }
}
