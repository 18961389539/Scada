namespace Scada.Core.Entities;

/// <summary>
/// 目标站的同步现场状态（SiteOverride）：保存现场快照、上次确认应用的基线、待现场导入的升级包与站点额外锁定字段。
/// 生成离线升级包只记录 Pending*，不推进基线；只有现场回传应用回执并校验成功后才更新 AppliedBaseline* 与现场快照。
/// </summary>
public sealed class SiteSyncState
{
    public int Id { get; set; }
    public string SiteId { get; set; } = "";
    public string Name { get; set; } = "";
    public string BaselineKey { get; set; } = "";
    /// <summary>是否开放该站同步（试点单站放开）；关闭时预览为未就绪、发布记失败回执且不推进基线。</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>B：上次现场确认应用成功的基线版本；首次同步或应用失败前为空/保持原值。</summary>
    public int? AppliedBaselineId { get; set; }
    public int? AppliedBaselineVersion { get; set; }
    public string AppliedBaselineSha256 { get; set; } = "";
    /// <summary>L：目标站现场快照（最近一次上报或应用回执确认成功后的内容）。</summary>
    public string LivePackageJson { get; set; } = "{}";
    public string LiveSha256 { get; set; } = "";
    /// <summary>站点额外锁定字段模式（JSON 字符串数组），叠加在默认锁定字段之上。</summary>
    public string LockedFieldsJson { get; set; } = "[]";
    /// <summary>最近一次生成/确认的同步回执号。</summary>
    public string? LastReceiptId { get; set; }
    /// <summary>当前等待现场导入并确认的升级包回执；仅生成升级包或应用失败时保留。</summary>
    public string? PendingReceiptId { get; set; }
    public int? PendingBaselineId { get; set; }
    public int? PendingBaselineVersion { get; set; }
    public string PendingBaselineSha256 { get; set; } = "";
    public string PendingTargetSha256 { get; set; } = "";
    public long? PendingSinceTs { get; set; }
    /// <summary>发布状态：idle / awaiting-apply / apply-failed。</summary>
    public string PublishState { get; set; } = "idle";
    public string UpdatedBy { get; set; } = "";
    public long UpdatedTs { get; set; }
}
