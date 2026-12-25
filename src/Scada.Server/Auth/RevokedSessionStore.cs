using System.Collections.Concurrent;

namespace Scada.Server.Auth;

// 服务端会话撤销表：续期后旧令牌立即失效（防重放），登出后当前令牌立即失效。
// 只保存令牌自身的 jti 与到期时间，条目在令牌自然过期后自动清理。
public sealed class RevokedSessionStore(TimeProvider? clock = null) : IRevokedSessionStore
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly ConcurrentDictionary<string, long> _revoked = new(StringComparer.Ordinal);
    private long _nextPruneTs;

    public int Count => _revoked.Count;

    public void Revoke(string? sessionId, DateTimeOffset? expiresAt = null)
    {
        if (string.IsNullOrWhiteSpace(sessionId)) return;
        var now = _clock.GetUtcNow().ToUnixTimeMilliseconds();
        Prune(now);
        _revoked[sessionId] = expiresAt?.ToUnixTimeMilliseconds() ?? long.MaxValue;
    }

    public bool IsRevoked(string? sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId)) return false;
        if (!_revoked.TryGetValue(sessionId, out var expiresTs)) return false;
        if (expiresTs > _clock.GetUtcNow().ToUnixTimeMilliseconds()) return true;
        _revoked.TryRemove(sessionId, out _);
        return false;
    }

    Task IRevokedSessionStore.RevokeAsync(string? sessionId, DateTimeOffset? expiresAt, CancellationToken cancellationToken)
    {
        Revoke(sessionId, expiresAt);
        return Task.CompletedTask;
    }

    Task<bool> IRevokedSessionStore.IsRevokedAsync(string? sessionId, CancellationToken cancellationToken) =>
        Task.FromResult(IsRevoked(sessionId));

    private void Prune(long now)
    {
        var next = Interlocked.Read(ref _nextPruneTs);
        if (next > now) return;
        if (Interlocked.CompareExchange(ref _nextPruneTs, now + 60_000, next) != next) return;
        foreach (var (id, expiresTs) in _revoked)
            if (expiresTs <= now) _revoked.TryRemove(id, out _);
    }
}