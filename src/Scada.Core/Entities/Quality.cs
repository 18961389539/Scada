using System.Text.Json.Serialization;

namespace Scada.Core.Entities;

public enum QualityResult { Passed = 0, Failed = 1, Rework = 2, Scrap = 3 }

/// <summary>缺陷代码字典：质量分析的 Pareto 与根因统计按该字典分类。</summary>
public sealed class QualityDefectCode : IAuditedEntity
{
    public int Id { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string Category { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public string Description { get; set; } = "";
    public long CreatedTs { get; set; }
    public long UpdatedTs { get; set; }

    [JsonIgnore] public string AuditTargetType => "QualityDefectCode";
    [JsonIgnore] public string AuditLabel => "缺陷代码";
    [JsonIgnore] public string AuditName => Name;
}

/// <summary>质量检验记录：一条记录代表一个被检验对象，可按 SN/批次、产品、设备与缺陷代码统计。</summary>
public sealed class QualityInspection
{
    public int Id { get; set; }
    public string Sn { get; set; } = "";
    public string BatchNo { get; set; } = "";
    public string Product { get; set; } = "";
    public int AreaId { get; set; } = Area.DefaultId;
    public int? DeviceId { get; set; }
    // 可选的过程测点：用于从缺陷记录直接下钻到检验时刻附近的趋势曲线。
    public int? TagId { get; set; }
    public QualityResult Result { get; set; }
    public int? DefectCodeId { get; set; }
    public string Inspector { get; set; } = "";
    // 检验仪器与原始读数快照：后续标准变更或量具更换不影响历史记录的展示与追溯。
    public string Instrument { get; set; } = "";
    public long Ts { get; set; }
    public string Note { get; set; } = "";
    public int? RecheckOfId { get; set; }
    public int? ProductId { get; set; }
    public int? ProcessUnitId { get; set; }
    public int? StandardId { get; set; }
    public int? StandardVersion { get; set; }
    public QualityMatchSource MatchSource { get; set; } = QualityMatchSource.Manual;
    public int? SnBindingId { get; set; }
    public long Version { get; set; } = 1;
    public long CreatedTs { get; set; }
    public long UpdatedTs { get; set; }
    public string CreatedBy { get; set; } = "";
    public string UpdatedBy { get; set; } = "";
    public string AmendmentReason { get; set; } = "";
    public long? DeletedTs { get; set; }
    public string? DeletedBy { get; set; }
    public string? DeleteReason { get; set; }
}

public sealed class QualityInspectionRevision
{
    public long Id { get; set; }
    public int InspectionId { get; set; }
    public long Ts { get; set; }
    public string User { get; set; } = "";
    public string Reason { get; set; } = "";
    public string Action { get; set; } = "";
    public string? BeforeJson { get; set; }
    public string? AfterJson { get; set; }
}
