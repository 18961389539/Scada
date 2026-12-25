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
    private readonly int _maxSubscribeBatchSize;
    private readonly int _maxSnapshotBatchSize;

    public RealtimeHub(RealtimeSubscriptionStore subscriptions, SessionRegistry sessions, AccessModelProvider access, IRealtimeCache cache, IOptions<ScadaSettings>? settings = null)
    {
        _subscriptions = subscriptions;
        _sessions = sessions;
        _access = access;
        _cache = cache;
        var limits = settings?.Value ?? new ScadaSettings();
        _maxSubscribeBatchSize = Math.Max(1, limits.RealtimeMaxSubscribeBatchSize);
        _maxSnapshotBatchSize = Math.Max(1, limits.RealtimeMaxSnapshotBatchSize);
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
    // 返回值是客户端确认订阅状态的唯一依据：未出现在返回值里的测点视为拒绝。
    public void Heartbeat() => _sessions.Touch(Context.ConnectionId);

    public async Task<int[]> Subscribe(int[] tagIds)
    {
        _sessions.Touch(Context.ConnectionId);
        var raw = tagIds ?? [];
        EnsureBatchSize(raw.Length, _maxSubscribeBatchSize, "Subscribe", "订阅", "Scada:RealtimeMaxSubscribeBatchSize");
        var requested = raw.Where(id => id > 0).Distinct().ToArray();
        var access = await _access.ForUserAsync(Context.User?.GetUserId());
        var allowed = new List<int>(requested.Length);
        var denied = new List<int>();
        foreach (var id in requested)
        {
            if (access.AllowsTag(AccessResource.Realtime, AccessAction.Subscribe, id)) allowed.Add(id);
            else denied.Add(id);
        }
        // 同一连接上再次申请却被拒绝的测点必须从服务端订阅表移除，
        // 避免权限撤销后旧订阅继续残留在订阅索引里。
        if (denied.Count > 0) _subscriptions.Unsubscribe(Context.ConnectionId, denied);
        _subscriptions.Subscribe(Context.ConnectionId, allowed);
        return [.. allowed];
    }

    public void Unsubscribe(int[] tagIds)
    {
        var raw = tagIds ?? [];
        EnsureBatchSize(raw.Length, _maxSubscribeBatchSize, "Unsubscribe", "取消订阅", "Scada:RealtimeMaxSubscribeBatchSize");
        _subscriptions.Unsubscribe(Context.ConnectionId, raw);
    }

    // 重连对齐用：返回有权查看的测点当前最新缓存快照，每条都带采样时间戳。
    // 客户端在订阅恢复后先按快照时间戳对齐，再处理缓冲的增量；早于快照的旧连接迟到消息不会让时间回退。
    public async Task<TagValue[]> Snapshot(int[] tagIds)
    {
        var raw = tagIds ?? [];
        EnsureBatchSize(raw.Length, _maxSnapshotBatchSize, "Snapshot", "快照", "Scada:RealtimeMaxSnapshotBatchSize");
        var ids = raw.Where(id => id > 0).Distinct().ToArray();
        if (ids.Length == 0) return [];
        var access = await _access.ForUserAsync(Context.User?.GetUserId());
        var allowed = ids.Where(id => access.AllowsTag(AccessResource.Realtime, AccessAction.Read, id)).ToArray();
        return allowed.Length == 0 ? [] : [.. _cache.GetMany(allowed)];
    }

    // 单次请求规模限制：返回可识别的错误码、请求数量、上限与配置键，客户端据此调整分批参数。
    private static void EnsureBatchSize(int requested, int limit, string method, string label, string settingKey)
    {
        if (requested <= limit) return;
        var code = $"realtime_{method.ToLowerInvariant()}_batch_too_large";
        throw new HubException($"{code}: 单次{label}最多 {limit} 个测点，本次请求 {requested} 个，请按 {settingKey} 分批请求");
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        _sessions.Unregister(Context.ConnectionId);
        _subscriptions.Remove(Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }
}
