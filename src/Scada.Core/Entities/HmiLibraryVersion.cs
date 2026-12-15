namespace Scada.Core.Entities;

// 图库项不可变发布版本：草稿仍是 HmiLibraryItem，发布后只读。
public sealed class HmiLibraryVersion
{
    public int Id { get; set; }
    public int ItemId { get; set; }
    public int Version { get; set; }
    public string Name { get; set; } = "";
    public string Category { get; set; } = "";
    public string Kind { get; set; } = "symbol";
    public string? Svg { get; set; }
    public string? DocumentJson { get; set; }
    public string PlaceholdersJson { get; set; } = "[]";
    public double Width { get; set; } = 140;
    public double Height { get; set; } = 112;
    public string Checksum { get; set; } = "";
    public string ChangeNote { get; set; } = "";
    public long CreatedTs { get; set; }
    public string CreatedBy { get; set; } = "";
    public long PublishedTs { get; set; }
    public string PublishedBy { get; set; } = "";
}