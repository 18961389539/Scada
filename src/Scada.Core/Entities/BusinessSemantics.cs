namespace Scada.Core.Entities;

/// <summary>
/// 统一业务口径版本：OEE（阈值/停机分类/微停/班次/时区）、SPC（判异规则/控制限/基线）和
/// 追溯（字段映射/判定映射/重码策略）每次规则变化都固化为不可变版本，历史结果可回指版本并重算。
/// </summary>
public sealed class BusinessRuleVersion
{
    public long Id { get; set; }
    public string Domain { get; set; } = "";
    public string Scope { get; set; } = "global";
    public int Version { get; set; }
    public string Status { get; set; } = BusinessRuleVersionStatuses.Active;
    public string DefinitionJson { get; set; } = "{}";
    public string DefinitionHash { get; set; } = "";
    public long CalendarVersion { get; set; }
    public string TimeZoneId { get; set; } = "";
    public long EffectiveFromTs { get; set; }
    public long? EffectiveToTs { get; set; }
    public long CreatedTs { get; set; }
    public string CreatedBy { get; set; } = "";
    public string Note { get; set; } = "";
}

public static class BusinessRuleDomains
{
    public const string Oee = "oee";
    public const string Spc = "spc";
    public const string Traceability = "traceability";
    public const string Calendar = "calendar";
}

public static class BusinessRuleVersionStatuses
{
    public const string Active = "active";
    public const string Superseded = "superseded";
}

/// <summary>工厂日历/班次快照：固化时区与班次表，按版本单调递增，重算按快照展开班次窗口。</summary>
public sealed class FactoryCalendarVersion
{
    public long Id { get; set; }
    public long Version { get; set; }
    public string TimeZoneId { get; set; } = "";
    public long SourceRevision { get; set; }
    public string ShiftsJson { get; set; } = "[]";
    public string DefinitionHash { get; set; } = "";
    public long CreatedTs { get; set; }
    public string CreatedBy { get; set; } = "";
    public string Note { get; set; } = "";
}

public static class CorrectionApprovalStatuses
{
    public const string Pending = "Pending";
    public const string Approved = "Approved";
    public const string Rejected = "Rejected";
}

public static class CorrectionReasonCodes
{
    public static readonly IReadOnlyList<string> All =
        ["ManualCount", "SensorFault", "CounterReset", "Rework", "ScrapReclassification", "Other"];

    public static bool IsValid(string? value) =>
        !string.IsNullOrWhiteSpace(value) && All.Contains(value.Trim(), StringComparer.Ordinal);
}

/// <summary>历史重算任务与前后差异报告；保存输入/规则指纹和逐项差异，支持跨页面统一复核。</summary>
public sealed class BusinessRecomputeRun
{
    public long Id { get; set; }
    public string Domain { get; set; } = "";
    public string Scope { get; set; } = "";
    public int? AreaId { get; set; }
    public long FromTs { get; set; }
    public long ToTs { get; set; }
    public long? BaselineVersionId { get; set; }
    public int? BaselineVersion { get; set; }
    public long? CandidateVersionId { get; set; }
    public int? CandidateVersion { get; set; }
    public long CalendarVersion { get; set; }
    public string TimeZoneId { get; set; } = "";
    public string InputDigest { get; set; } = "";
    public string BeforeHash { get; set; } = "";
    public string AfterHash { get; set; } = "";
    public string BeforeJson { get; set; } = "{}";
    public string AfterJson { get; set; } = "{}";
    public string DiffJson { get; set; } = "[]";
    public string Summary { get; set; } = "";
    public string Status { get; set; } = "completed";
    public string CreatedBy { get; set; } = "";
    public long CreatedTs { get; set; }
    public long DurationMs { get; set; }
}
