namespace Scada.Core.Entities;

/// <summary>
/// 跨站同步的母版基线：同一 BaselineKey 表示同型号/同模板设备，每次发布基线生成不可变的新版本。
/// 包按工程包格式保存，内容摘要只覆盖配置内容（不含导出时间/操作者）。
/// </summary>
public sealed class SyncBaseline
{
    public int Id { get; set; }
    public string BaselineKey { get; set; } = "";
    public int Version { get; set; }
    public string Name { get; set; } = "";
    /// <summary>来源：template / current / upload。</summary>
    public string Source { get; set; } = "";
    public string PackageJson { get; set; } = "{}";
    public string ContentSha256 { get; set; } = "";
    public string SummaryJson { get; set; } = "{}";
    public string Note { get; set; } = "";
    public string CreatedBy { get; set; } = "";
    public long CreatedTs { get; set; }
}
