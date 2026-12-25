using Scada.Core.Entities;
using Scada.Core.Enums;

namespace Scada.Server.Control.Dtos;

public sealed record ControlCheckRequest(int TagId, double Value);
public sealed record ControlTextCheckRequest(int TagId, string? Text);
public sealed record ControlPointRequest(bool RequireConfirm, bool RequireFreshReference, bool DualApproval, int ApprovalTimeoutSec, string? PermitExpression, string? PermitMessage,
    double? LimitMin, double? LimitMax, double? MaxStep, string? FeedbackExpression, int FeedbackTimeoutMs);
public sealed record DeviceModeRequest(DeviceControlMode Mode, string? Reason);
public sealed record LockoutRequest(int? DeviceId, int? TagId, ControlLockoutKind Kind, string? Reason);
public sealed record ReasonRequest(string? Reason);
public sealed record DecisionRequest(string? Comment);
public sealed record FieldCheckRequest(int StepIndex, string Resolution, string? Note);
public sealed record FieldCheckResponse(bool Ok, bool Recorded, string? Message = null);
public sealed record SequenceRequest(string Name, int AreaId, string? Description, bool DualApproval, List<ControlSequenceStep> Steps, long Revision = 0, int? UnitId = null);
public sealed record SequenceStartRequest(bool Confirmed, string? Challenge = null);

public sealed record ControlAuditItem(
    long Id, long Ts, string UserName, string Action, string Category, string? Result,
    int? AreaId, string? AreaName, string? TargetType, string? TargetId, string? OldValue, string? NewValue, string? Details);
public sealed record ControlAuditPage(int Total, int Page, int PageSize, IReadOnlyList<ControlAuditItem> Items);
