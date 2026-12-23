namespace Scada.Core.Entities;

/// <summary>
/// 目标站的同步现场状态（SiteOverride）：保存现场快照、上次成功应用的基线以及站点额外锁定字段。
/// AppliedBaselineId 只在发布成功后推进；发布失败时保留原基线，便于重试与回退。
/// </summary>
public sealed class SiteSyncState
{
    public int Id { get; set; }
    public string SiteId { get; set; } = "";
    public string Name { get; set; } = "";
    public string BaselineKey { get; set; } = "";
    /// <summary>是否开放该站同步（试点单站放开）；关闭时预览为未就绪、发布记失败回执且不推进基线。</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>B：上次成功应用（基线）的基线版本；首次同步前为空。</summary>
    public int? AppliedBaselineId { get; set; }
    public int? AppliedBaselineVersion { get; set; }
    public string AppliedBaselineSha256 { get; set; } = "";
    /// <summary>L：目标站现场快照（最近一次上报或上次成功发布后的内容）。</summary>
    public string LivePackageJson { get; set; } = "{}";
    public string LiveSha256 { get; set; } = "";
    /// <summary>站点额外锁定字段模式（JSON 字符串数组），叠加在默认锁定字段之上。</summary>
    public string LockedFieldsJson { get; set; } = "[]";
    public string? LastReceiptId { get; set; }
    public string UpdatedBy { get; set; } = "";
    public long UpdatedTs { get; set; }
}
