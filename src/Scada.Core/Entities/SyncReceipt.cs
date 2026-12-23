namespace Scada.Core.Entities;

/// <summary>
/// 逐站同步回执：每次生成升级包（状态 awaiting-apply）、现场应用确认（applied / apply-failed）、
/// 发布校验失败（failed）或被新包替代（superseded）都会保留一条回执与目标站发布前快照。
/// 只有现场回传应用回执并校验通过后 Status=applied 且 BaselineAdvanced=true 才推进站点已应用基线；
/// 生成升级包或应用失败都不会推进基线，也不会覆盖现场快照。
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
    /// <summary>本次升级包的目标包摘要（合并包内容哈希）。</summary>
    public string TargetSha256 { get; set; } = "";
    /// <summary>发布前目标站现场快照摘要与内容。</summary>
    public string SnapshotSha256 { get; set; } = "";
    public string SnapshotPackageJson { get; set; } = "{}";
    public int? RollbackBaselineId { get; set; }
    public int? RollbackBaselineVersion { get; set; }
    public string RollbackSha256 { get; set; } = "";
    /// <summary>离线变更包（目标站、回执号、基准摘要、依赖、风险、回退版本、目标工程包）。</summary>
    public string PackageJson { get; set; } = "{}";
    /// <summary>awaiting-apply / applied / apply-failed / failed / superseded。</summary>
    public string Status { get; set; } = "awaiting-apply";
    public string? Error { get; set; }
    public bool BaselineAdvanced { get; set; }
    public string PublishedBy { get; set; } = "";
    public long PublishedTs { get; set; }
    /// <summary>现场应用回执中声明的已应用目标包摘要（校验通过后等于 TargetSha256）。</summary>
    public string AppliedSha256 { get; set; } = "";
    public string? AppliedBy { get; set; }
    public long? AppliedTs { get; set; }
    /// <summary>应用回执确认/失败登记的累计次数；成功后的重复导入不再增加。</summary>
    public int ApplyAttempts { get; set; }
}
