namespace Scada.Core.Entities;

/// <summary>
/// 逐站发布回执：每次发布尝试（成功或失败）都会生成回执并保留目标站发布前快照。
/// 只有 Status=published 时 BaselineAdvanced 才为 true 并推进站点基线；失败站不推进基线。
/// </summary>
public sealed class SyncReceipt
{
    public int Id { get; set; }
    public string ReceiptId { get; set; } = "";
    public string PlanId { get; set; } = "";
    public string SiteId { get; set; } = "";
    public int BaselineId { get; set; }
    public int BaselineVersion { get; set; }
    public string BaselineSha256 { get; set; } = "";
    /// <summary>本次发布的目标包摘要（合并包内容哈希）。</summary>
    public string TargetSha256 { get; set; } = "";
    /// <summary>发布前目标站现场快照摘要与内容。</summary>
    public string SnapshotSha256 { get; set; } = "";
    public string SnapshotPackageJson { get; set; } = "{}";
    public int? RollbackBaselineId { get; set; }
    public int? RollbackBaselineVersion { get; set; }
    public string RollbackSha256 { get; set; } = "";
    /// <summary>离线变更包（目标站、基准摘要、依赖、风险、回退版本、目标工程包）。</summary>
    public string PackageJson { get; set; } = "{}";
    /// <summary>published / failed。</summary>
    public string Status { get; set; } = "published";
    public string? Error { get; set; }
    public bool BaselineAdvanced { get; set; }
    public string PublishedBy { get; set; } = "";
    public long PublishedTs { get; set; }
}
