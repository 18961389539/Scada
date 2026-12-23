namespace Scada.Core.Entities;

/// <summary>按语言维护当前生效的文本资源版本指针；回退时仅切换本语言指针，不影响其他语言或工程配置。</summary>
public sealed class ProjectTextResourceState
{
    public int Id { get; set; }
    public string Locale { get; set; } = "";
    public int? ActiveVersionId { get; set; }
    public string UpdatedBy { get; set; } = "";
    public long UpdatedTs { get; set; }
}
