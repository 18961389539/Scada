namespace Scada.Server.Auth;

/// <summary>刷新令牌存储抽象；内存实现用于单元替身，RuntimeDb 实现用于多节点/重启持久化。</summary>
public interface IRefreshTokenStore
{
    Task<RefreshIssue> IssueAsync(int userId, string credentialsVersion, bool sharedWorkstation, TimeSpan lifetime,
        string? familyId = null, string? accessSessionId = null, CancellationToken cancellationToken = default);

    Task<RefreshSession?> FindAsync(string? token, CancellationToken cancellationToken = default);

    Task<RefreshRotation> RotateAsync(string? token, TimeSpan lifetime, CancellationToken cancellationToken = default);

    Task BindAccessSessionAsync(string tokenHash, string accessSessionId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<string>> RevokeFamilyAsync(string? familyId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<string>> RevokeByAccessSessionAsync(string? accessSessionId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<string>> RevokeUserAsync(int userId, CancellationToken cancellationToken = default);
}

/// <summary>已撤销 Access Token jti 存储抽象；必须跨进程重启与主备节点共享。</summary>
public interface IRevokedSessionStore
{
    Task RevokeAsync(string? sessionId, DateTimeOffset? expiresAt = null, CancellationToken cancellationToken = default);

    Task<bool> IsRevokedAsync(string? sessionId, CancellationToken cancellationToken = default);
}

public sealed record SessionRevocationNotice(long Id, string Kind, string Target, string NodeId, long CreatedTs);

/// <summary>节点间撤销事件总线（首版基于 RuntimeDb 表轮询，无需额外中间件）。</summary>
public interface ISessionEventBus
{
    string NodeId { get; }

    Task PublishUserRevocationAsync(int userId, CancellationToken cancellationToken = default);

    Task PublishSessionRevocationsAsync(IEnumerable<string> sessionIds, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<SessionRevocationNotice>> ReadAfterAsync(long afterId, CancellationToken cancellationToken = default);
}
