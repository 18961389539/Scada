using System.Text.Json.Serialization;

namespace Scada.Core.Entities;

public enum QualityMatchSource { Manual = 0, Scan = 1, ScanFallback = 2 }

public sealed class QualitySnBinding
{
    public int Id { get; set; }
    public string Sn { get; set; } = "";
    public string BatchNo { get; set; } = "";
    public string Product { get; set; } = "";
    public int? ProductId { get; set; }
    public int AreaId { get; set; } = Area.DefaultId;
    public int? DeviceId { get; set; }
    public int? ProcessUnitId { get; set; }
    public bool Active { get; set; } = true;
    public string Source { get; set; } = "Manual";
    public string CreatedBy { get; set; } = "";
    public long CreatedTs { get; set; }
    public long UpdatedTs { get; set; }
}

public enum QualityDispositionStatus { Pending = 0, Rework = 1, Scrap = 2, Recheck = 3, Closed = 4 }

public enum QualityDispositionMethod { None = 0, Rework = 1, Scrap = 2 }

public sealed class QualityDisposition
{
    public int Id { get; set; }
    public int InspectionId { get; set; }
    public int Round { get; set; } = 1;
    public QualityDispositionStatus Status { get; set; }
    public QualityDispositionMethod Method { get; set; }
    public string Owner { get; set; } = "";
    public string Basis { get; set; } = "";
    public long OpenedTs { get; set; }
    public string OpenedBy { get; set; } = "";
    public long? DueTs { get; set; }
    public long? DecidedTs { get; set; }
    public string DecidedBy { get; set; } = "";
    public long? ClosedTs { get; set; }
    public string ClosedBy { get; set; } = "";
    public string CloseNote { get; set; } = "";
    public int? RecheckInspectionId { get; set; }
    public long UpdatedTs { get; set; }
}

public sealed class QualityDispositionEvent
{
    public long Id { get; set; }
    public int DispositionId { get; set; }
    public long Ts { get; set; }
    public string User { get; set; } = "";
    public string Action { get; set; } = "";
    public QualityDispositionStatus FromStatus { get; set; }
    public QualityDispositionStatus ToStatus { get; set; }
    public string Basis { get; set; } = "";
    public string Note { get; set; } = "";
}

public enum QualityStandardStatus { Draft = 0, Active = 1, Retired = 2 }

public sealed class QualityStandard : IAuditedEntity
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public int ProductId { get; set; }
    public int ProcessUnitId { get; set; }
    public int Version { get; set; } = 1;
    public QualityStandardStatus Status { get; set; } = QualityStandardStatus.Draft;
    public long? EffectiveFrom { get; set; }
    public long? EffectiveTo { get; set; }
    public string Description { get; set; } = "";
    public long Revision { get; set; } = 1;
    public long CreatedTs { get; set; }
    public long UpdatedTs { get; set; }
    public string CreatedBy { get; set; } = "";
    public string UpdatedBy { get; set; } = "";

    [JsonIgnore] public string AuditTargetType => "QualityStandard";
    [JsonIgnore] public string AuditLabel => "检验标准";
    [JsonIgnore] public string AuditName => Name;
}

public sealed class QualityStandardItem
{
    public int Id { get; set; }
    public int StandardId { get; set; }
    public int Seq { get; set; }
    public string Name { get; set; } = "";
    public string Unit { get; set; } = "";
    public double? Nominal { get; set; }
    public double? LowerTolerance { get; set; }
    public double? UpperTolerance { get; set; }
    public bool Required { get; set; } = true;
    public string Method { get; set; } = "";
    public int? TagId { get; set; }
    public string Description { get; set; } = "";
}

public sealed class QualityInspectionItem
{
    public long Id { get; set; }
    public int InspectionId { get; set; }
    public int? StandardItemId { get; set; }
    public int Seq { get; set; }
    public string Name { get; set; } = "";
    public string Unit { get; set; } = "";
    public double? Nominal { get; set; }
    public double? LowerTolerance { get; set; }
    public double? UpperTolerance { get; set; }
    public double? MeasuredValue { get; set; }
    // 原始读数（未换算/未修约）与测量仪器，随标准上下限、单位一并固化。
    public double? RawReading { get; set; }
    public string Instrument { get; set; } = "";
    public bool Passed { get; set; }
    public string Note { get; set; } = "";
}