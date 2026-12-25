using System.Collections.Concurrent;
using Scada.Core.Models;

namespace Scada.Server.Services;

// 已建立实时连接的登记表：HTTP 令牌在每次请求都会被重新校验，
// 但长连接的声明在建立时就被固定，必须由这里主动断开才能真正撤销。
// 每条连接带节点标识与最后心跳，供跨节点撤销与心跳清理使用。
public sealed class SessionRegistry
{
    public sealed record Entry(int UserId, string Role, string CredentialsVersion, Action Abort,
        string AccessSignature = "", string? SessionId = null, string NodeId = "", long LastHeartbeatTs = 0);

    public sealed record Snapshot(string ConnectionId, string NodeId, int UserId, string Role,
        string CredentialsVersion, string AccessSignature, string? SessionId, long LastHeartbeatTs);

    private readonly ConcurrentDictionary<string, Entry> _sessions = new(StringComparer.Ordinal);

    public SessionRegistry(string? nodeId = null) =>
        NodeId = string.IsNullOrWhiteSpace(nodeId) ? "standalone-" + Environment.MachineName : nodeId;

    public string NodeId { get; }

    public int Count => _sessions.Count;

    public void Register(string connectionId, int userId, string? role, string? credentialsVersion, Action abort,
        string? accessSignature = null, string? sessionId = null, string? nodeId = null) =>
        _sessions[connectionId] = new Entry(userId, role ?? string.Empty, credentialsVersion ?? string.Empty, abort,
            accessSignature ?? string.Empty, sessionId, nodeId ?? NodeId, ScadaTime.NowMs());

    public int? UserOf(string connectionId) => _sessions.TryGetValue(connectionId, out var entry) ? entry.UserId : null;

    public IReadOnlyList<(string ConnectionId, int UserId)> Connections() => _sessions.Select(x => (x.Key, x.Value.UserId)).ToList();

    public IReadOnlyList<Snapshot> Snapshots() => _sessions
        .Select(x => new Snapshot(x.Key, x.Value.NodeId, x.Value.UserId, x.Value.Role, x.Value.CredentialsVersion,
            x.Value.AccessSignature, x.Value.SessionId, x.Value.LastHeartbeatTs))
        .ToList();

    public void Touch(string connectionId)
    {
        if (_sessions.TryGetValue(connectionId, out var entry))
            _sessions.TryUpdate(connectionId, entry with { LastHeartbeatTs = ScadaTime.NowMs() }, entry);
    }

    public void Unregister(string connectionId) => _sessions.TryRemove(connectionId, out _);

    /// <summary>主动终止单个实时连接（慢客户端保护/旧连接被新连接接管时使用）。</summary>
    public bool AbortConnection(string connectionId)
    {
        if (!_sessions.TryRemove(connectionId, out var entry)) return false;
        try { entry.Abort(); return true; } catch { return false; }
    }

    public int RevokeUser(int userId) => AbortWhere(entry => entry.UserId == userId);

    // 登出只断开当前令牌对应的连接；同一账号在其他终端上的会话不受影响。
    public int RevokeSession(string sessionId) =>
        string.IsNullOrWhiteSpace(sessionId) ? 0 : AbortWhere(entry => entry.SessionId == sessionId);

    // 续期轮换了令牌 jti：已建立的连接归属改挂到新 jti，登出时仍能按新会话断开它们。
    public void RenameSession(string? previousSessionId, string? newSessionId)
    {
        if (string.IsNullOrWhiteSpace(previousSessionId) || string.IsNullOrWhiteSpace(newSessionId) || previousSessionId == newSessionId) return;
        foreach (var (connectionId, entry) in _sessions)
        {
            if (entry.SessionId != previousSessionId) continue;
            _sessions.TryUpdate(connectionId, entry with { SessionId = newSessionId, LastHeartbeatTs = ScadaTime.NowMs() }, entry);
        }
    }

    public int AbortWhere(Func<Entry, bool> shouldAbort)
    {
        var aborted = 0;
        foreach (var (connectionId, entry) in _sessions)
        {
            bool revoke;
            try { revoke = shouldAbort(entry); }
            catch { revoke = false; }
            if (!revoke || !_sessions.TryRemove(connectionId, out var removed)) continue;
            aborted++;
            try { removed.Abort(); } catch { }
        }

        return aborted;
    }
}
