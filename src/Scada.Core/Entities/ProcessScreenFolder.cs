using System.Text.Json.Serialization;

namespace Scada.Core.Entities;

/// <summary>画面在所属区域下的文件夹。跨区域（AreaId 为空）的文件夹只有全局组态可以编辑。</summary>
public sealed class ProcessScreenFolder : IAuditedEntity
{
    public int Id { get; set; }
    public int? AreaId { get; set; }
    public int? ParentId { get; set; }
    public string Name { get; set; } = "";
    public int SortOrder { get; set; }
    public long Revision { get; set; } = 1;

    [JsonIgnore] public string AuditTargetType => "ProcessScreenFolder";
    [JsonIgnore] public string AuditLabel => "画面文件夹";
    [JsonIgnore] public string AuditName => Name;
}
