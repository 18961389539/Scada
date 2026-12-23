namespace Scada.Core.Entities;

/// <summary>
/// 项目文本资源版本（多语言翻译）：保存一次导入/发布的稳定文本目录条目与译文。
/// 运行时、离线包与手册共用当前生效版本指针（ProjectTextResourceState.ActiveVersionId），可按语言单独回退。
/// </summary>
public sealed class ProjectTextResourceVersion
{
    public int Id { get; set; }
    public string Locale { get; set; } = "en-US";
    public int Version { get; set; }
    /// <summary>draft / published / retired。</summary>
    public string Status { get; set; } = "draft";
    /// <summary>excel / manual。</summary>
    public string Source { get; set; } = "excel";
    /// <summary>提取目录时的工程包文本目录摘要，用于发布前确认目录未变化。</summary>
    public string CatalogSha256 { get; set; } = "";
    /// <summary>条目 JSON：textId/section/objectKey/fieldPath/sourceText/translation/critical。</summary>
    public string EntriesJson { get; set; } = "[]";
    public string SummaryJson { get; set; } = "{}";
    public string ContentSha256 { get; set; } = "";
    public string ReviewedTextIdsJson { get; set; } = "[]";
    public string Note { get; set; } = "";
    public string CreatedBy { get; set; } = "";
    public long CreatedTs { get; set; }
    public string? PublishedBy { get; set; }
    public long? PublishedTs { get; set; }
}
