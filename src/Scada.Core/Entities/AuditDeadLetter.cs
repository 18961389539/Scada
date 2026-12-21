namespace Scada.Core.Entities;

/// <summary>
/// 审计发件箱隔离区：无法反序列化的损坏记录不能直接丢弃，也不能留在发件箱里无限重试卡住后面的记录。
/// 投递器在同一个配置库事务里把损坏记录从发件箱移到本表，原始载荷、源发件箱行号与失败原因全部保留，
/// 等待管理员修复后重放；重放时继续用 <see cref="SourceId"/> 作为 OperationLog 的幂等键。
/// 隔离记录属于原始审计数据，只允许系统管理/维护通道访问，不进入普通操作日志查询。
/// </summary>
public sealed class AuditDeadLetter
{
    public long Id { get; set; }
    /// <summary>原发件箱行号（AuditOutbox.Id），也是重放时 OperationLog.SourceId 的幂等键。</summary>
    public long SourceId { get; set; }
    /// <summary>损坏记录的原始载荷，修复重放后也保留原文供追溯。</summary>
    public string Payload { get; set; } = "";
    /// <summary>最近一次反序列化/重放失败原因，最长 500 字符。</summary>
    public string ErrorMessage { get; set; } = "";
    /// <summary>移入隔离区的时间（毫秒时间戳）。</summary>
    public long FailedTs { get; set; }
    /// <summary>修复重放尝试次数。</summary>
    public int RetryCount { get; set; }
    /// <summary>是否已修复重放并写入操作日志；未处理的记录会触发健康告警。</summary>
    public bool Resolved { get; set; }
    /// <summary>处理完成时间（毫秒时间戳）；未处理为空。</summary>
    public long? ResolvedTs { get; set; }
}