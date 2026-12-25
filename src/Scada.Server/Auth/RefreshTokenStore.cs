using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace Scada.Server.Auth;

/// <summary>一条服务端刷新会话；明文令牌不落内存，只保留 SHA-256 摘要。</summary>
public sealed record RefreshSession(
    string TokenHash,
    int UserId,
    string FamilyId,
    string AccessSessionId,
    string CsrfToken,
    string CredentialsVersion,
    bool SharedWorkstation,
    DateTimeOffset ExpiresAt);

public sealed record RefreshIssue(string Token, RefreshSession Session);
public sealed record RefreshRotation(RefreshIssue? Issue, IReadOnlyList<string> RevokedAccessSessions);

/// <summary>
/// 浏览器刷新令牌存储：只存 SHA-256 摘要，单次轮换，重用检测命中即整族吊销。
/// 与 JWT 签名密钥分离：即便签名密钥泄露，没有这里的摘要也无法续期出新会话。
/// </summary>
public sealed class RefreshTokenStore(TimeProvider? clock = null) : IRefreshTokenStore
{
    public const string CookieName = "scada_refresh";
    public const string CsrfCookieName = "scada_csrf";
    public const string CsrfHeaderName = "X-Scada-CSRF";

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly ConcurrentDictionary<string, RefreshSession> _active = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (string FamilyId, DateTimeOffset ExpiresAt)> _rotated = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, List<string>> _accessByFamily = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _familyByAccess = new(StringComparer.Ordinal);
    private long _nextPruneTs;

    public int Count => _active.Count;

    public RefreshIssue Issue(int userId, string credentialsVersion, bool sharedWorkstation, TimeSpan lifetime,
        string? familyId = null, string? accessSessionId = null)
    {
        Prune();
        var family = familyId ?? Guid.NewGuid().ToString("N");
        var issue = NewSession(userId, credentialsVersion, sharedWorkstation, lifetime, family, accessSessionId);
        _active[issue.Session.TokenHash] = issue.Session;
        Bind(accessSessionId, family);
        return issue;
    }

    public RefreshSession? Find(string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        var session = _active.GetValueOrDefault(Hash(token));
        if (session is null || session.ExpiresAt <= _clock.GetUtcNow()) return null;
        return session;
    }

    /// <summary>校验并单轮换刷新令牌；命中重用检测时返回吊销的 Access Token jti 列表，供调用方同步作废活令牌。</summary>
    public RefreshRotation Rotate(string? token, TimeSpan lifetime)
    {
        Prune();
        if (string.IsNullOrWhiteSpace(token)) return new RefreshRotation(null, []);
        var hash = Hash(token);
        // 已轮换过的令牌再次出现 = 旧 Cookie 被复制到别处重放，整族吊销（含最新令牌）。
        if (_rotated.TryGetValue(hash, out var rotated))
            return new RefreshRotation(null, RevokeFamily(rotated.FamilyId));
        if (!_active.TryRemove(hash, out var current)) return new RefreshRotation(null, []);
        if (current.ExpiresAt <= _clock.GetUtcNow()) return new RefreshRotation(null, []);

        _rotated[hash] = (current.FamilyId, current.ExpiresAt);
        var issue = NewSession(current.UserId, current.CredentialsVersion, current.SharedWorkstation,
            lifetime, current.FamilyId, accessSessionId: null);
        _active[issue.Session.TokenHash] = issue.Session;
        return new RefreshRotation(issue, []);
    }

    /// <summary>签发新 Access Token 后，把它的 jti 绑定到刚轮换出的刷新会话，供登出与重用吊销联动。</summary>
    public void BindAccessSession(string tokenHash, string accessSessionId)
    {
        if (!_active.TryGetValue(tokenHash, out var session)) return;
        _active[tokenHash] = session with { AccessSessionId = accessSessionId };
        Bind(accessSessionId, session.FamilyId);
    }

    /// <summary>吊销某会话家族，并返回需要同步作废的 Access Token jti 列表。</summary>
    public IReadOnlyList<string> RevokeFamily(string? familyId)
    {
        if (string.IsNullOrWhiteSpace(familyId)) return [];
        Prune();
        var revoked = new List<string>();
        foreach (var (hash, session) in _active)
        {
            if (!string.Equals(session.FamilyId, familyId, StringComparison.Ordinal)) continue;
            _active.TryRemove(hash, out _);
            if (!string.IsNullOrEmpty(session.AccessSessionId)) revoked.Add(session.AccessSessionId);
        }
        if (_accessByFamily.TryRemove(familyId, out var known))
            foreach (var id in known.Where(x => !revoked.Contains(x, StringComparer.Ordinal))) revoked.Add(id);
        return revoked;
    }

    /// <summary>登出：按当前 Access Token 的 jti 找到对应刷新会话并整族吊销。</summary>
    public IReadOnlyList<string> RevokeByAccessSession(string? accessSessionId)
    {
        if (string.IsNullOrWhiteSpace(accessSessionId)) return [];
        return _familyByAccess.TryGetValue(accessSessionId, out var family)
            ? RevokeFamily(family)
            : [];
    }

    /// <summary>改密/停用/删号：吊销该用户所有刷新会话。</summary>
    public IReadOnlyList<string> RevokeUser(int userId)
    {
        Prune();
        var families = _active.Values.Where(x => x.UserId == userId).Select(x => x.FamilyId).Distinct(StringComparer.Ordinal).ToArray();
        return families.SelectMany(RevokeFamily).Distinct(StringComparer.Ordinal).ToArray();
    }

    public static string Hash(string token) => Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(token)));

    private RefreshIssue NewSession(int userId, string credentialsVersion, bool sharedWorkstation,
        TimeSpan lifetime, string familyId, string? accessSessionId)
    {
        var token = RandomToken();
        var csrf = RandomToken();
        return new RefreshIssue(token, new RefreshSession(
            Hash(token), userId, familyId, accessSessionId ?? string.Empty, csrf,
            credentialsVersion, sharedWorkstation, _clock.GetUtcNow().Add(lifetime)));
    }

    private void Bind(string? accessSessionId, string familyId)
    {
        if (string.IsNullOrWhiteSpace(accessSessionId)) return;
        _familyByAccess[accessSessionId] = familyId;
        var list = _accessByFamily.GetOrAdd(familyId, _ => []);
        lock (list) if (!list.Contains(accessSessionId, StringComparer.Ordinal)) list.Add(accessSessionId);
    }

    Task<RefreshIssue> IRefreshTokenStore.IssueAsync(int userId, string credentialsVersion, bool sharedWorkstation,
        TimeSpan lifetime, string? familyId, string? accessSessionId, CancellationToken cancellationToken) =>
        Task.FromResult(Issue(userId, credentialsVersion, sharedWorkstation, lifetime, familyId, accessSessionId));

    Task<RefreshSession?> IRefreshTokenStore.FindAsync(string? token, CancellationToken cancellationToken) =>
        Task.FromResult(Find(token));

    Task<RefreshRotation> IRefreshTokenStore.RotateAsync(string? token, TimeSpan lifetime, CancellationToken cancellationToken) =>
        Task.FromResult(Rotate(token, lifetime));

    Task IRefreshTokenStore.BindAccessSessionAsync(string tokenHash, string accessSessionId, CancellationToken cancellationToken)
    {
        BindAccessSession(tokenHash, accessSessionId);
        return Task.CompletedTask;
    }

    Task<IReadOnlyList<string>> IRefreshTokenStore.RevokeFamilyAsync(string? familyId, CancellationToken cancellationToken) =>
        Task.FromResult(RevokeFamily(familyId));

    Task<IReadOnlyList<string>> IRefreshTokenStore.RevokeByAccessSessionAsync(string? accessSessionId, CancellationToken cancellationToken) =>
        Task.FromResult(RevokeByAccessSession(accessSessionId));

    Task<IReadOnlyList<string>> IRefreshTokenStore.RevokeUserAsync(int userId, CancellationToken cancellationToken) =>
        Task.FromResult(RevokeUser(userId));

    private static string RandomToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private void Prune()
    {
        var now = _clock.GetUtcNow().ToUnixTimeMilliseconds();
        var next = Interlocked.Read(ref _nextPruneTs);
        if (next > now) return;
        if (Interlocked.CompareExchange(ref _nextPruneTs, now + 60_000, next) != next) return;
        var cutoff = _clock.GetUtcNow();
        foreach (var (hash, session) in _active)
            if (session.ExpiresAt <= cutoff) _active.TryRemove(hash, out _);
        foreach (var (hash, entry) in _rotated)
            if (entry.ExpiresAt <= cutoff) _rotated.TryRemove(hash, out _);
    }
}
