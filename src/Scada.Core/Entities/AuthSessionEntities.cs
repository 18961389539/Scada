using Scada.Core.Security;

namespace Scada.Core.Entities;

/// <summary>
/// 持久化刷新会话：主键是令牌的 SHA-256 摘要，库中永不保存明文刷新令牌。
/// RotatedTs 不为空表示已轮换，再次出现即判定为重放并吊销整个 Family。
/// </summary>
public sealed class AuthRefreshSession
{
    [Sensitive]
    public string TokenHash { get; set; } = "";
    public int UserId { get; set; }
    public string FamilyId { get; set; } = "";
    public string AccessSessionId { get; set; } = "";
    [Sensitive]
    public string CsrfToken { get; set; } = "";
    public string CredentialsVersion { get; set; } = "";
    public bool SharedWorkstation { get; set; }
    public long IssuedTs { get; set; }
    public long ExpiresTs { get; set; }
    public long? RotatedTs { get; set; }
    public long? RevokedTs { get; set; }
}

/// <summary>Access Token jti 与刷新会话家族的映射，供登出与重放吊销联动。</summary>
public sealed class AuthAccessSession
{
    public string SessionId { get; set; } = "";
    public string FamilyId { get; set; } = "";
    public long ExpiresTs { get; set; }
}

/// <summary>服务端撤销的 Access Token jti；跨节点共享，重启后依然有效。</summary>
public sealed class AuthRevokedSession
{
    public string SessionId { get; set; } = "";
    public long ExpiresTs { get; set; }
}

/// <summary>实时长连接登记：带节点标识与最后心跳，供跨节点撤销时定位目标连接。</summary>
public sealed class AuthRealtimeConnection
{
    public string ConnectionId { get; set; } = "";
    public string NodeId { get; set; } = "";
    public int UserId { get; set; }
    public string Role { get; set; } = "";
    public string CredentialsVersion { get; set; } = "";
    public string AccessSignature { get; set; } = "";
    public string? SessionId { get; set; }
    public long LastHeartbeatTs { get; set; }
}

/// <summary>节点间撤销事件：由发起撤销的节点写入，其余节点按 2 秒周期消费并断开本地连接。</summary>
public sealed class AuthSessionRevocationEvent
{
    public long Id { get; set; }
    public string NodeId { get; set; } = "";
    /// <summary>user（按用户 ID）或 session（按 Access Token jti）。</summary>
    public string Kind { get; set; } = "";
    public string Target { get; set; } = "";
    public long CreatedTs { get; set; }
}
