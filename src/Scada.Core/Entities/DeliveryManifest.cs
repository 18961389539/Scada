namespace Scada.Core.Entities;

/// <summary>
/// 交付清单：一次工程交付所绑定的站点、工程、版本与内容摘要。
/// 与工程包分开保存，避免为了补充交付元数据而改写旧工程包；生成时间与操作者不参与摘要计算。
/// </summary>
public sealed class DeliveryManifest
{
    public int Id { get; set; }

    /// <summary>一次交付的唯一编号（DeliveryId），关联该次交付的所有生成物。</summary>
    public string DeliveryId { get; set; } = "";
    public string SiteId { get; set; } = "";
    public string ProjectId { get; set; } = "";
    public string ProjectName { get; set; } = "";
    public string ProductVersion { get; set; } = "";
    public string ConfigVersion { get; set; } = "";
    public string ConfigContentHash { get; set; } = "";
    /// <summary>工程包格式版本（如 format=1），用于旧客户端/旧工程兼容判断。</summary>
    public string PackageFormat { get; set; } = "";
    public string TemplateVersion { get; set; } = "";
    public string BrandVersion { get; set; } = "";
    public string LanguagePackVersion { get; set; } = "";

    /// <summary>稳定内容摘要（见 DeliveryManifestDigest），不含生成时间与操作者。</summary>
    public string ContentDigest { get; set; } = "";

    public long GeneratedTs { get; set; }
    public string SiteTimeZone { get; set; } = "";
    public string GeneratedBy { get; set; } = "";
}
