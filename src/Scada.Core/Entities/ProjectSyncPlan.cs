namespace Scada.Core.Entities;

/// <summary>
/// 跨站同步计划：保存三方比较（B 上次母版 / N 新母版 / L 现场）结果、预览时锁定字段快照、
/// 合并后的目标包、依赖与风险、回退基线与发布凭据；发布前必须先通过预览生成。
/// 状态：previewed（待生成升级包）/ invalidated（锁定规则等已变化，须重新预览）/ failed（生成升级包校验失败）/
/// awaiting-apply（已生成离线升级包，等待现场导入并回传应用回执）/ applied（现场确认成功）/
/// apply-failed（现场应用校验失败，保留原基线，可重新应用）/ superseded（被新升级包替代）。
/// </summary>
public sealed class ProjectSyncPlan
{
    public int Id { get; set; }
    public string PlanId { get; set; } = "";
    public string SiteId { get; set; } = "";
    public int BaselineId { get; set; }
    public int BaselineVersion { get; set; }
    public string BaselineSha256 { get; set; } = "";
    public int? PreviousBaselineId { get; set; }
    public int? PreviousBaselineVersion { get; set; }
    public string PreviousBaselineSha256 { get; set; } = "";
    public string LiveSha256 { get; set; } = "";
    /// <summary>预览合并时使用的站点锁定字段快照（规范化 JSON）；与站点当前锁定规则不一致时计划失效。</summary>
    public string LockedFieldsJson { get; set; } = "[]";
    public string MergedPackageJson { get; set; } = "{}";
    public string MergedSha256 { get; set; } = "";
    public string ChangesJson { get; set; } = "[]";
    public string RisksJson { get; set; } = "[]";
    public string DependenciesJson { get; set; } = "[]";
    public string ErrorsJson { get; set; } = "[]";
    public string WarningsJson { get; set; } = "[]";
    public string SummaryJson { get; set; } = "{}";
    public int? RollbackBaselineId { get; set; }
    public int? RollbackBaselineVersion { get; set; }
    public string RollbackSha256 { get; set; } = "";
    public string RollbackSnapshotSha256 { get; set; } = "";
    public bool Ready { get; set; }
    /// <summary>previewed / invalidated / failed / awaiting-apply / applied / apply-failed / superseded。</summary>
    public string Status { get; set; } = "previewed";
    public string CreatedBy { get; set; } = "";
    public long CreatedTs { get; set; }
    public string? PublishedBy { get; set; }
    public long? PublishedTs { get; set; }
    public string? ReceiptId { get; set; }
    /// <summary>现场应用回执确认成功的时间与确认人。</summary>
    public string? AppliedBy { get; set; }
    public long? AppliedTs { get; set; }
}
