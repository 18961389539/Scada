namespace Scada.Core.Entities;

public class OperationLog
{
    public int Id { get; set; }
    public int? UserId { get; set; }
    public string UserName { get; set; } = string.Empty;
    public long Ts { get; set; }
    public string Action { get; set; } = string.Empty;
    public int? TagId { get; set; }
    public string? OldValue { get; set; }
    public string? NewValue { get; set; }
    public string Result { get; set; } = string.Empty;
    // 审计对象与字段差分（JSON），配置类变更填写。
    public string? TargetType { get; set; }
    public string? TargetId { get; set; }
    public string? Details { get; set; }
    // 统一操作记录字段：来源（http:ip/工作站、mcp、system 等）、原因、命令号（幂等键/请求号）。
    public string? Source { get; set; }
    public string? Reason { get; set; }
    public string? CommandId { get; set; }
    // 请求级关联号：同一次控制/操作的意图、结果、网关回执与审计共享同一编号。
    public string? CorrelationId { get; set; }
    // 控制审计事件阶段（Intent / Result / ApprovalRequest）：与 CommandId 组成幂等键，重复补偿不会写出第二条记录。
    public string? EventPhase { get; set; }
    // 由审计发件箱投递时记录发件箱行号：崩溃后重试不会写出两条一样的审计。
    public long? SourceId { get; set; }
}
