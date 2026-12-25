using Scada.Core.Security;

namespace Scada.Core.Entities;

/// <summary>登录风险统计维度的取值，与 LoginRiskRecord.Scope 对应。</summary>
public static class LoginRiskScopes
{
    /// <summary>账户维度：同一用户名跨节点、跨来源的累计失败。</summary>
    public const string Account = "account";

    /// <summary>来源 IP 维度：同一客户端地址对任意用户名的累计失败。</summary>
    public const string Ip = "ip";

    /// <summary>账户 + 来源 IP 联合维度：与原登录限速口径一致的精细统计。</summary>
    public const string Pair = "pair";
}

/// <summary>
/// 登录风险记录：按 账户 / 来源 IP / 账户 + IP 三个维度持久化失败次数与锁定时间。
/// 存放在运行库，多节点共享同一份计数，节点重启后锁定状态不丢失。
/// 同一维度以 (Scope, AccountKey, ClientIp) 唯一，未使用的维度字段留空字符串。
/// </summary>
public sealed class LoginRiskRecord
{
    public long Id { get; set; }
    /// <summary>见 <see cref="LoginRiskScopes"/>。</summary>
    public string Scope { get; set; } = "";
    /// <summary>账户维度与联合维度填写归一化后的用户名，IP 维度留空。</summary>
    public string AccountKey { get; set; } = "";
    /// <summary>IP 维度与联合维度填写归一化后的客户端地址（未知时为 "-"），账户维度留空。</summary>
    public string ClientIp { get; set; } = "";
    public string DeviceFingerprint { get; set; } = "";
    public int FailureCount { get; set; }
    public long FirstFailureTs { get; set; }
    public long LastFailureTs { get; set; }
    /// <summary>锁定截止时刻；0 表示当前未锁定。</summary>
    public long LockedUntilTs { get; set; }
    public string LastFailureReason { get; set; } = "";
    public string LastUserAgent { get; set; } = "";
    /// <summary>累计锁定次数，供管理员判断风险等级。</summary>
    public int LockCount { get; set; }
    /// <summary>最近一次触发登录攻击告警的时刻；0 表示尚未告警，用于同窗口内去重。</summary>
    public long AlarmRaisedTs { get; set; }
    public long UpdatedTs { get; set; }
}

/// <summary>
/// 多因素认证待验证票据：主键是票据（短期 JWT）的 SHA-256 摘要，库中不保存明文。
/// 票据只能消费一次，消费后写 ConsumedTs；重新登录会产生新的票据。
/// </summary>
public sealed class AuthMfaTicket
{
    public string TicketHash { get; set; } = "";
    public int UserId { get; set; }
    /// <summary>verify（已开启 MFA 的账号二次验证）或 enroll（管理员要求强制登记）。</summary>
    public string Stage { get; set; } = "";
    public string ClientIp { get; set; } = "";
    public long IssuedTs { get; set; }
    public long ExpiresTs { get; set; }
    public long? ConsumedTs { get; set; }
    public int FailedAttempts { get; set; }
}

/// <summary>MFA 票据的阶段取值。</summary>
public static class MfaTicketStages
{
    public const string Verify = "verify";
    public const string Enroll = "enroll";
}

/// <summary>
/// 密码历史：保存仍处于禁止复用期内的历史口令哈希（只存哈希，不存明文）。
/// UserId 不建外键导航，删除账号时由清理逻辑一并移除。
/// </summary>
public sealed class UserPasswordHistory
{
    public long Id { get; set; }
    public int UserId { get; set; }
    [Sensitive]
    public string PasswordHash { get; set; } = "";
    public long CreatedTs { get; set; }
}
