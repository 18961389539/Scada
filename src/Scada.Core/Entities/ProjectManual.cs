namespace Scada.Core.Entities;

/// <summary>
/// 按岗位角色生成的操作手册：自动提取内容与人工补充内容分开保存，重新生成时自动内容变化会标记冲突，
/// 发布前必须逐项确认。快照字段保存隔离副本截图与模拟值说明，不包含现场实时数据。
/// </summary>
public class ProjectManual
{
    public int Id { get; set; }
    public string Role { get; set; } = "operator";
    public string Title { get; set; } = "";
    public string Status { get; set; } = "draft";
    public int Version { get; set; } = 1;
    public string ProductVersion { get; set; } = "";
    public string ConfigVersion { get; set; } = "";
    public string ConfigContentHash { get; set; } = "";
    public string AutoSectionsJson { get; set; } = "[]";
    public string HumanEditsJson { get; set; } = "{}";
    public string ConflictsJson { get; set; } = "[]";
    public string ScreenshotsJson { get; set; } = "[]";
    public string SourceHash { get; set; } = "";
    public string CreatedBy { get; set; } = "";
    public long CreatedTs { get; set; }
    public string UpdatedBy { get; set; } = "";
    public long UpdatedTs { get; set; }
    public string? PublishedBy { get; set; }
    public long? PublishedTs { get; set; }
}
