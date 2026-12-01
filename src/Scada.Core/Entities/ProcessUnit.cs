using System.Text.Json.Serialization;

namespace Scada.Core.Entities;

/// <summary>过程单元（过程单元/Process Cell）。配方和开批落到单元；单元下的设备模块名称仅用于组织和显示。</summary>
public sealed class ProcessUnit : IAuditedEntity
{
    public int Id { get; set; }
    public int AreaId { get; set; }
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    /// <summary>设备模块名称列表 JSON，例如 ["泵A","阀组1"]。不改变写值或顺控执行。</summary>
    public string EquipmentModulesJson { get; set; } = "[]";
    public long Revision { get; set; } = 1;
    public long UpdatedTs { get; set; }
    public string UpdatedBy { get; set; } = "";

    [JsonIgnore] public string AuditTargetType => "ProcessUnit";
    [JsonIgnore] public string AuditLabel => "过程单元";
    [JsonIgnore] public string AuditName => Name;
}
