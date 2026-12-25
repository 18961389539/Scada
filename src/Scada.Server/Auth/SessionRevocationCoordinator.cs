using Scada.Server.Services;

namespace Scada.Server.Auth;

/// <summary>
/// 统一撤销入口：本地作废 jti、断开本节点 SignalR 连接，并向其它节点广播撤销事件。
/// 所有吊销动作幂等，可重复执行而不产生重复数据。
/// </summary>
public sealed class SessionRevocationCoordinator(
    IRevokedSessionStore revokedSessions,
    ISessionEventBus eventBus,
    SessionRegistry sessions)
{
    public async Task<IReadOnlyList<string>> RevokeJtisAsync(IEnumerable<string> jtis,
        DateTimeOffset? expiresAt = null, CancellationToken cancellationToken = default)
    {
        var ids = jtis.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.Ordinal).ToArray();
        if (ids.Length == 0) return [];
        foreach (var id in ids)
        {
            await revokedSessions.RevokeAsync(id, expiresAt, cancellationToken);
            sessions.RevokeSession(id);
        }
        await eventBus.PublishSessionRevocationsAsync(ids, cancellationToken);
        return ids;
    }

    public async Task RevokeUserAsync(int userId, CancellationToken cancellationToken = default)
    {
        sessions.RevokeUser(userId);
        await eventBus.PublishUserRevocationAsync(userId, cancellationToken);
    }
}
