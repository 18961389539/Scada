using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Scada.Core.Interfaces;
using Scada.Core.Models;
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

    public RealtimeHub(RealtimeSubscriptionStore subscriptions, SessionRegistry sessions, AccessModelProvider access, IRealtimeCache cache)
    {
        _subscriptions = subscriptions;
        _sessions = sessions;
        _access = access;
        _cache = cache;
    }

    public override async Task OnConnectedAsync()
    {
        // 长连接的身份在建立时被固定：这里登记快照（含授权指纹与令牌会话号），
        // 供管理操作、登出或周期检查主动断开。
        if (Context.User?.GetUserId() is int userId)
        {
            var access = await _access.ForUserAsync(userId);
            _sessions.Register(Context.ConnectionId, userId,
                Context.User.FindFirstValue(ClaimTypes.Role),
                Context.User.FindFirstValue("credentialsVersion"),
                Context.Abort,
                access.Signature,
                Context.User.GetSessionId());
        }

        await base.OnConnectedAsync();
    }

    // 订阅时即过滤无权测点，返回实际生效的测点；推送时还会按当前授权再过滤一次。
    // 权限位与作用域统一由 PermissionMatrix 的 Realtime × Subscribe 决定。
    public async Task<int[]> Subscribe(int[] tagIds)
    {
        var access = await _access.ForUserAsync(Context.User?.GetUserId());
        var allowed = (tagIds ?? []).Where(id => access.AllowsTag(AccessResource.Realtime, AccessAction.Subscribe, id)).Distinct().ToArray();
        _subscriptions.Subscribe(Context.ConnectionId, allowed);
        return allowed;
    }

    public void Unsubscribe(int[] tagIds) => _subscriptions.Unsubscribe(Context.ConnectionId, tagIds);

    // 重连对齐用：返回有权查看的测点当前最新缓存快照，每条都带采样时间戳。
    // 客户端在订阅恢复后先按快照时间戳对齐，再处理缓冲的增量；早于快照的旧连接迟到消息不会让时间回退。
    public async Task<TagValue[]> Snapshot(int[] tagIds)
    {
        var ids = (tagIds ?? []).Where(id => id > 0).Distinct().ToArray();
        if (ids.Length == 0) return [];
        var access = await _access.ForUserAsync(Context.User?.GetUserId());
        var allowed = ids.Where(id => access.AllowsTag(AccessResource.Realtime, AccessAction.Read, id)).ToArray();
        return allowed.Length == 0 ? [] : [.. _cache.GetMany(allowed)];
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        _sessions.Unregister(Context.ConnectionId);
        _subscriptions.Remove(Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }
}
