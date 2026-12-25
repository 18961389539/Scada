namespace Scada.Core.Entities;

/// <summary>
/// 授权模型数据版本（单行，Id = 1）。权限、用户、角色、区域、设备、测点与测点依赖
/// 在同一事务内由数据库触发器递增 Version，所有节点据此判断内存缓存是否过期。
/// </summary>
public sealed class AuthorizationModelVersion
{
    public const int SingletonId = 1;

    public int Id { get; set; } = SingletonId;
    public long Version { get; set; }
    /// <summary>最近一次变更的 UTC Unix 毫秒。</summary>
    public long ChangedAt { get; set; }
    public string ChangedBy { get; set; } = "system";
    /// <summary>触发本次变更的来源，例如 UserRoleAssignment:Insert、User:Update、init。</summary>
    public string ChangeType { get; set; } = "init";
}

/// <summary>
/// 跨节点失效通知表：每个数据版本至多一条记录（Version 唯一），供 Redis Pub/Sub、
/// 网关广播或管理端订阅；数据库轮询兜底直接读 <see cref="AuthorizationModelVersion"/>。
/// </summary>
public sealed class AuthorizationModelChangeEvent
{
    public long Id { get; set; }
    public long Version { get; set; }
    public long ChangedAt { get; set; }
    public string ChangedBy { get; set; } = "system";
    public string ChangeType { get; set; } = "init";
    public string SourceNodeId { get; set; } = "unknown";
}
