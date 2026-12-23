namespace Scada.Core.Entities;

/// <summary>
/// 跨站同步计划：保存三方比较（B 上次母版 / N 新母版 / L 现场）结果、合并后的目标包、
/// 依赖与风险、回退基线与发布凭据；发布前必须先通过预览生成。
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
    /// <summary>previewed / published / failed。</summary>
    public string Status { get; set; } = "previewed";
    public string CreatedBy { get; set; } = "";
    public long CreatedTs { get; set; }
    public string? PublishedBy { get; set; }
    public long? PublishedTs { get; set; }
    public string? ReceiptId { get; set; }
}
