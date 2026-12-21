namespace Scada.Core.Entities;

public enum ShiftHandoverStatus
{
    Draft = 0,
    Submitted = 1,
    Accepted = 2
}

/// <summary>
/// 值班交接记录：草稿阶段可反复保存，提交时固化班次/区域/交班人/截止时间与事项快照；
/// 接班人按明确版本签收，签收只表示接手，不代表异常恢复或工单完成。
/// </summary>
public sealed class ShiftHandover
{
    public int Id { get; set; }
    public long Version { get; set; } = 1;
    public ShiftHandoverStatus Status { get; set; } = ShiftHandoverStatus.Draft;
    public string ShiftName { get; set; } = "";
    public int? AreaId { get; set; }
    public string AreaName { get; set; } = "";
    public string HandoverBy { get; set; } = "";
    public string CreatedBy { get; set; } = "";
    public long CreatedTs { get; set; }
    public long UpdatedTs { get; set; }
    public string UpdatedBy { get; set; } = "";
    public long? CutoffTs { get; set; }
    public long? SubmittedTs { get; set; }
    public string DraftJson { get; set; } = "{}";
    public string SnapshotJson { get; set; } = "{}";
    // 提交时由服务端自动生成的交班清单（含每条原始事件、负责人、截止时间）；提交后冻结，不随实时状态变化。
    public string ChecklistJson { get; set; } = "{}";
    // 签收时冻结的快照：交班快照 + 清单 + 签收时未结跟进事项，回看旧单仍保留签收时的条目数。
    public string? AcceptedSnapshotJson { get; set; }
    public long? AcceptedTs { get; set; }
    public string? AcceptedBy { get; set; }
    public long? AcceptedVersion { get; set; }
    public string? AcceptNote { get; set; }
}

public static class ShiftHandoverFollowUpStatus
{
    public const string Open = "Open";
    public const string Closed = "Closed";
}

/// <summary>
/// 跨班未结事项：只引用原记录（工单/质量记录/配方下发/点动/报警），不另建重复任务。
/// 记录谁接手、下一步核查什么、何时复核；未结项每班自动带入，显式关闭后才结束。
/// </summary>
public sealed class ShiftHandoverFollowUp
{
    public int Id { get; set; }
    public string SourceType { get; set; } = "";
    public string SourceId { get; set; } = "";
    public string Title { get; set; } = "";
    public string LinkPath { get; set; } = "";
    public string Owner { get; set; } = "";
    public string NextCheck { get; set; } = "";
    public long? ReviewDueTs { get; set; }
    public string Status { get; set; } = ShiftHandoverFollowUpStatus.Open;
    public int? OriginHandoverId { get; set; }
    public string CreatedBy { get; set; } = "";
    public long CreatedTs { get; set; }
    public string UpdatedBy { get; set; } = "";
    public long UpdatedTs { get; set; }
    public long? ClosedTs { get; set; }
    public string? ClosedBy { get; set; }
    public string? CloseNote { get; set; }
}
