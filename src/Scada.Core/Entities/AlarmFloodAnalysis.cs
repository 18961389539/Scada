using System.Text.Json.Serialization;

namespace Scada.Core.Entities;

/// <summary>
/// 设备上下游依赖：<see cref="UpstreamDeviceId"/> 是原因侧，<see cref="DownstreamDeviceId"/> 是受影响侧。
/// 面向维修人员的报警洪水分析据此把跨设备的连锁报警归为同一关联组，并区分可能的根因报警与衍生报警。
/// </summary>
public sealed class DeviceDependency : IAuditedEntity
{
    public int Id { get; set; }
    public int UpstreamDeviceId { get; set; }
    public int DownstreamDeviceId { get; set; }
    /// <summary>上下游关系说明（如“供气”“物料”“供电”）。</summary>
    public string Relation { get; set; } = "";
    public string Note { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public long UpdatedTs { get; set; }
    public string UpdatedBy { get; set; } = "";

    [JsonIgnore] public string AuditTargetType => "DeviceDependency";
    [JsonIgnore] public string AuditLabel => "设备依赖";
    [JsonIgnore] public string AuditName => $"{UpstreamDeviceId}->{DownstreamDeviceId}";
}

/// <summary>
/// 维修知识：按报警规则、设备或消息关键词匹配报警，为维修人员提供可能原因、处理建议与参考资料。
/// 报警洪水分析会把匹配到的知识附在原始报警与首发原因上，不改写原始报警记录。
/// </summary>
public sealed class MaintenanceKnowledge : IAuditedEntity
{
    public int Id { get; set; }
    public string Title { get; set; } = "";
    public int? DeviceId { get; set; }
    public int? RuleId { get; set; }
    /// <summary>逗号/分号分隔的报警消息关键词，任一命中即算匹配。</summary>
    public string Keywords { get; set; } = "";
    public string Cause { get; set; } = "";
    public string Action { get; set; } = "";
    /// <summary>维修手册、图纸编号或链接等参考资料。</summary>
    public string Reference { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public long UpdatedTs { get; set; }
    public string UpdatedBy { get; set; } = "";

    [JsonIgnore] public string AuditTargetType => "MaintenanceKnowledge";
    [JsonIgnore] public string AuditLabel => "维修知识";
    [JsonIgnore] public string AuditName => Title;
}