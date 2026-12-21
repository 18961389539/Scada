namespace Scada.Core.Entities;

/// <summary>
/// 报警监控缺口：当报警订阅自身发生拒收、且关键边沿日志的环形窗口已把未消费区段覆盖（无法回放）时留下的显式记录。
/// EndTs 为空表示缺口仍未追平；EndTs 有值表示引擎已用当前缓存对齐状态，但缺口区段内仍可能有未还原的报警边沿。
/// </summary>
public class AlarmMonitoringGap
{
    public long Id { get; set; }
    public long StartTs { get; set; }
    public long? EndTs { get; set; }
    // 丢失的边沿序号区段（闭区间）；订阅拒收但没有边沿日志时两者为 0。
    public long FromEdge { get; set; }
    public long ToEdge { get; set; }
    public long LostEdges { get; set; }
    // 记录时报警订阅自身累计被拒收的采样数。
    public long SubscriptionDropped { get; set; }
    public string Reason { get; set; } = string.Empty;
    // 涉及规则所在区域（逗号分隔，空表示未知/全部）。
    public string? AreaIds { get; set; }
    // 同一时段总线上按测点合并的漏样本区间摘要（诊断用，不含凭据）。
    public string? Detail { get; set; }
    public string? EndNote { get; set; }
}