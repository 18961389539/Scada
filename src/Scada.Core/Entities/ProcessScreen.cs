namespace Scada.Core.Entities;

public sealed class ProcessScreen
{
    public int Id { get; set; }
    /// <summary>画面所属区域。空表示跨区域画面，只有全局组态可以编辑。</summary>
    public int? AreaId { get; set; }
    /// <summary>所属画面文件夹。空表示在区域根下。</summary>
    public int? FolderId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string DraftJson { get; set; } = "{}";
    public string? PublishedName { get; set; }
    public string? PublishedJson { get; set; }
    public int Revision { get; set; } = 1;
    public int? PublishedRevision { get; set; }
    public bool DraftDirty { get; set; } = true;
    public long UpdatedTs { get; set; }
    public string UpdatedBy { get; set; } = string.Empty;
}
