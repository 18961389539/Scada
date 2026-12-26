using Scada.Core.Entities;
using Scada.Engine.Oee;

namespace Scada.Server.Oee.Dtos;

public sealed record OeeThresholdsRequest(OeeThresholds Thresholds, long Revision = 0);
public sealed record OeeRollupRebuildRequest(int Days);
public sealed record ProductionLineRequest(string Name, int AreaId, string? Description, int? StateTagId, string? StateMapJson,
    int? GoodCountTagId, int? RejectCountTagId, int? TotalCountTagId, int? ProductId,
    double IdealCycleSec, double? RatedUnitsPerHour, double? TargetUnitsPerHour, bool Enabled, long Revision = 0,
    bool? StateMapStrict = null, int? StateFreshnessSec = null, int? CountFreshnessSec = null, long? CounterModulus = null);
public sealed record CounterResetRequest(int LineId, string? Note, long? Ts = null);
public sealed record CounterResetView(long Id, int LineId, string? LineName, long DeclaredTs, string DeclaredBy, string? Note, long? ConsumedTs, double? PrevValue, double? NewValue);
public sealed record CounterEventView(long Id, int LineId, string? LineName, long Ts, string Counter, string Kind, double PrevValue, double CurValue, double Delta, string? Note);
public sealed record ProductionProductRequest(string Name, string? Code, int? AreaId, double IdealCycleSec, double? RatedUnitsPerHour, string? Description, long Revision = 0);
public sealed record ProductionShiftRequest(string Name, int AreaId, int StartMinute, int EndMinute, int Days, bool Enabled, long Revision = 0);
public sealed record DowntimeReasonRequest(string Code, string Name, int? AreaId, OeeLossCategory Category, bool IsPlanned, bool Enabled, long Revision = 0);
public sealed record DowntimeEventRequest(int LineId, long StartTs, long? EndTs, int? ReasonId, LineState State, string? Note, bool Confirmed = true);
public sealed record DowntimeConfirmRequest(int ReasonId);
public sealed record CountCorrectionRequest(int LineId, int? ProductId, long PeriodFrom, long PeriodTo, double GoodDelta, double RejectDelta, double ScrapDelta, string Reason,
    string? ReasonCode = null, bool RequireApproval = false);
public sealed record CountCorrectionView(long Id, int LineId, string? LineName, int? ProductId, long PeriodFrom, long PeriodTo,
    double GoodDelta, double RejectDelta, double ScrapDelta, string Reason, string CreatedBy, long CreatedTs,
    string ReasonCode = "Other", string Status = "Approved", bool RequiresApproval = false,
    string? ApprovedBy = null, long? ApprovedTs = null, string? ApprovalNote = null, long? RuleVersionId = null);
public sealed record CorrectionDecisionRequest(string? Note);
