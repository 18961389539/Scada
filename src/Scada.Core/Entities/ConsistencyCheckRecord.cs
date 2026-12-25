namespace Scada.Core.Entities;

/// <summary>
/// 跨库一致性检查结果与修复留痕；每个 (CheckKind, Scope) 只保留最新一行，
/// 修复动作幂等重复执行不产生重复记录，审计另写 OperationLog。
/// </summary>
public sealed class ConsistencyCheckRecord
{
    public long Id { get; set; }
    public string CheckKind { get; set; } = "";
    public string Scope { get; set; } = "";
    public string Status { get; set; } = "ok";
    public string Detail { get; set; } = "";
    public string CorrelationId { get; set; } = "";
    public long DetectedTs { get; set; }
    public long? RepairedTs { get; set; }
    public int RepairCount { get; set; }
}
