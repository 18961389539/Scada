using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Data;

namespace Scada.Server.Auth;

/// <summary>
/// 基于 RuntimeDb 的浏览器刷新令牌存储：库中只落 SHA-256 摘要，轮换与重放检测在单事务内完成。
/// 唯一主键 TokenHash + 条件 UPDATE（RotatedTs IS NULL）保证两个节点并发刷新同一令牌时只有一个成功。
/// </summary>
public sealed class PersistentRefreshTokenStore(
    IDbContextFactory<RuntimeDbContext> factory,
    TimeProvider? clock = null) : IRefreshTokenStore
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public async Task<RefreshIssue> IssueAsync(int userId, string credentialsVersion, bool sharedWorkstation,
        TimeSpan lifetime, string? familyId = null, string? accessSessionId = null,
        CancellationToken cancellationToken = default)
    {
        var family = familyId ?? Guid.NewGuid().ToString("N");
        var token = RandomToken();
        var csrf = RandomToken();
        var now = _clock.GetUtcNow();
        var session = new RefreshSession(
            RefreshTokenStore.Hash(token), userId, family, accessSessionId ?? string.Empty, csrf,
            credentialsVersion, sharedWorkstation, now.Add(lifetime));

        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        db.AuthRefreshSessions.Add(new AuthRefreshSession
        {
            TokenHash = session.TokenHash,
            UserId = session.UserId,
            FamilyId = family,
            AccessSessionId = session.AccessSessionId,
            CsrfToken = csrf,
            CredentialsVersion = credentialsVersion,
            SharedWorkstation = sharedWorkstation,
            IssuedTs = now.ToUnixTimeMilliseconds(),
            ExpiresTs = session.ExpiresAt.ToUnixTimeMilliseconds()
        });
        if (!string.IsNullOrWhiteSpace(accessSessionId))
            db.AuthAccessSessions.Add(new AuthAccessSession
            {
                SessionId = accessSessionId,
                FamilyId = family,
                ExpiresTs = session.ExpiresAt.ToUnixTimeMilliseconds()
            });
        await db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return new RefreshIssue(token, session);
    }

    public async Task<RefreshSession?> FindAsync(string? token, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        var hash = RefreshTokenStore.Hash(token);
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var row = await db.AuthRefreshSessions.AsNoTracking()
            .FirstOrDefaultAsync(x => x.TokenHash == hash, cancellationToken);
        if (row is null || row.RotatedTs is not null || row.RevokedTs is not null) return null;
        var expiresAt = DateTimeOffset.FromUnixTimeMilliseconds(row.ExpiresTs);
        if (expiresAt <= _clock.GetUtcNow()) return null;
        return new RefreshSession(row.TokenHash, row.UserId, row.FamilyId, row.AccessSessionId,
            row.CsrfToken, row.CredentialsVersion, row.SharedWorkstation, expiresAt);
    }

    public async Task<RefreshRotation> RotateAsync(string? token, TimeSpan lifetime, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(token)) return new RefreshRotation(null, []);
        var hash = RefreshTokenStore.Hash(token);
        var now = _clock.GetUtcNow();
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var row = await db.AuthRefreshSessions.FirstOrDefaultAsync(x => x.TokenHash == hash, cancellationToken);
        if (row is null) return new RefreshRotation(null, []);
        // 仅自然过期不触发整族吊销；已轮换或已吊销的令牌再次出现 = 重放，整族吊销。
        if (row.RotatedTs is not null || row.RevokedTs is not null)
            return new RefreshRotation(null, await RevokeFamilyCoreAsync(db, row.FamilyId, now, cancellationToken));
        if (DateTimeOffset.FromUnixTimeMilliseconds(row.ExpiresTs) <= now) return new RefreshRotation(null, []);

        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        var rotatedTs = now.ToUnixTimeMilliseconds();
        var affected = await db.AuthRefreshSessions
            .Where(x => x.TokenHash == hash && x.RotatedTs == null && x.RevokedTs == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.RotatedTs, rotatedTs), cancellationToken);
        if (affected != 1)
        {
            // 另一个节点抢先完成了轮换：按重放处理并吊销整个令牌族。
            await tx.RollbackAsync(cancellationToken);
            return new RefreshRotation(null, await RevokeFamilyCoreAsync(db, row.FamilyId, now, cancellationToken));
        }

        var newToken = RandomToken();
        var newCsrf = RandomToken();
        var newExpires = now.Add(lifetime);
        var issue = new RefreshIssue(newToken, new RefreshSession(
            RefreshTokenStore.Hash(newToken), row.UserId, row.FamilyId, string.Empty, newCsrf,
            row.CredentialsVersion, row.SharedWorkstation, newExpires));
        db.AuthRefreshSessions.Add(new AuthRefreshSession
        {
            TokenHash = issue.Session.TokenHash,
            UserId = row.UserId,
            FamilyId = row.FamilyId,
            AccessSessionId = string.Empty,
            CsrfToken = newCsrf,
            CredentialsVersion = row.CredentialsVersion,
            SharedWorkstation = row.SharedWorkstation,
            IssuedTs = rotatedTs,
            ExpiresTs = newExpires.ToUnixTimeMilliseconds()
        });
        await db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return new RefreshRotation(issue, []);
    }

    public async Task BindAccessSessionAsync(string tokenHash, string accessSessionId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(tokenHash) || string.IsNullOrWhiteSpace(accessSessionId)) return;
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var row = await db.AuthRefreshSessions.FirstOrDefaultAsync(x => x.TokenHash == tokenHash, cancellationToken);
        if (row is null || row.RotatedTs is not null || row.RevokedTs is not null) return;
        row.AccessSessionId = accessSessionId;
        if (!await db.AuthAccessSessions.AnyAsync(x => x.SessionId == accessSessionId, cancellationToken))
            db.AuthAccessSessions.Add(new AuthAccessSession
            {
                SessionId = accessSessionId,
                FamilyId = row.FamilyId,
                ExpiresTs = row.ExpiresTs
            });
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<string>> RevokeFamilyAsync(string? familyId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(familyId)) return [];
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        return await RevokeFamilyCoreAsync(db, familyId, _clock.GetUtcNow(), cancellationToken);
    }

    public async Task<IReadOnlyList<string>> RevokeByAccessSessionAsync(string? accessSessionId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(accessSessionId)) return [];
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var family = await db.AuthAccessSessions.AsNoTracking()
            .Where(x => x.SessionId == accessSessionId)
            .Select(x => x.FamilyId)
            .FirstOrDefaultAsync(cancellationToken);
        return family is null ? [] : await RevokeFamilyCoreAsync(db, family, _clock.GetUtcNow(), cancellationToken);
    }

    public async Task<IReadOnlyList<string>> RevokeUserAsync(int userId, CancellationToken cancellationToken = default)
    {
        var now = _clock.GetUtcNow();
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var families = await db.AuthRefreshSessions.AsNoTracking()
            .Where(x => x.UserId == userId && x.RotatedTs == null && x.RevokedTs == null)
            .Select(x => x.FamilyId)
            .Distinct()
            .ToListAsync(cancellationToken);
        var revoked = new List<string>();
        foreach (var family in families)
            revoked.AddRange(await RevokeFamilyCoreAsync(db, family, now, cancellationToken));
        return revoked.Distinct(StringComparer.Ordinal).ToArray();
    }

    private static async Task<IReadOnlyList<string>> RevokeFamilyCoreAsync(RuntimeDbContext db, string familyId,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        var nowTs = now.ToUnixTimeMilliseconds();
        var active = await db.AuthRefreshSessions
            .Where(x => x.FamilyId == familyId && x.RotatedTs == null && x.RevokedTs == null)
            .ToListAsync(cancellationToken);
        foreach (var row in active) row.RevokedTs = nowTs;

        var bindings = await db.AuthAccessSessions
            .Where(x => x.FamilyId == familyId)
            .ToListAsync(cancellationToken);
        var jtis = bindings.Select(x => x.SessionId)
            .Concat(active.Where(x => !string.IsNullOrEmpty(x.AccessSessionId)).Select(x => x.AccessSessionId))
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (jtis.Length > 0)
        {
            var existing = await db.AuthRevokedSessions
                .Where(x => jtis.Contains(x.SessionId))
                .Select(x => x.SessionId)
                .ToListAsync(cancellationToken);
            db.AuthRevokedSessions.AddRange(jtis
                .Where(id => !existing.Contains(id, StringComparer.Ordinal))
                .Select(id => new AuthRevokedSession { SessionId = id, ExpiresTs = now.AddDays(1).ToUnixTimeMilliseconds() }));
        }
        db.AuthAccessSessions.RemoveRange(bindings);
        await db.SaveChangesAsync(cancellationToken);
        return jtis;
    }

    private static string RandomToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
