namespace Scada.Core.Entities;

// 已安装的行业资源包；Payload 只记录清单与校验和，实际资源已落到各业务表。
public sealed class InstalledIndustryPack
{
    public int Id { get; set; }
    public string PackId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string Checksum { get; set; } = "";
    public string ManifestJson { get; set; } = "{}";
    public long InstalledTs { get; set; }
    public string InstalledBy { get; set; } = "";
}