using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Data;

namespace Scada.Server.Auth;

/// <summary>基于 RuntimeDb 的已撤销 Access Token jti 表：重启与多节点共享。</summary>
public sealed class PersistentRevokedSessionStore(
    IDbContextFactory<RuntimeDbContext> factory,
    TimeProvider? clock = null) : IRevokedSessionStore
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public async Task RevokeAsync(string? sessionId, DateTimeOffset? expiresAt = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sessionId)) return;
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        if (await db.AuthRevokedSessions.AnyAsync(x => x.SessionId == sessionId, cancellationToken)) return;
        db.AuthRevokedSessions.Add(new AuthRevokedSession
        {
            SessionId = sessionId,
            ExpiresTs = (expiresAt ?? _clock.GetUtcNow().AddDays(1)).ToUnixTimeMilliseconds()
        });
        try { await db.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateException ex) when (ex.InnerException is SqliteException { SqliteErrorCode: 19 })
        {
            // 另一个节点同时写入同一 jti：撤销语义幂等，忽略唯一键冲突。
        }
    }

    public async Task<bool> IsRevokedAsync(string? sessionId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sessionId)) return false;
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var row = await db.AuthRevokedSessions.FirstOrDefaultAsync(x => x.SessionId == sessionId, cancellationToken);
        if (row is null) return false;
        if (row.ExpiresTs > _clock.GetUtcNow().ToUnixTimeMilliseconds()) return true;
        db.AuthRevokedSessions.Remove(row);
        try { await db.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateException) { }
        return false;
    }
}
