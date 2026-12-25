using Scada.Core.Entities;
using Scada.Core.Enums;

namespace Scada.Server.Assets.Dtos;

public sealed record AssetRequest(
    string Code, string Name, string? Category, string? Model, string? Manufacturer, string? SerialNumber,
    string? Location, int? AreaId, int? DeviceId, AssetStatus Status, long? CommissionedTs, long? WarrantyUntilTs,
    string? Description, bool Enabled = true, string? StatusReason = null,
    long? Revision = null, long? ExpectedRevision = null, long? Version = null, long? ExpectedVersion = null, long? ExpectedUpdatedTs = null);

public sealed record WorkOrderRequest(
    string Title, int? AssetId, int? DeviceId, int? AreaId, WorkOrderType Type, WorkOrderPriority Priority,
    string? Description, string? Assignee, string? Reporter, long? PlannedStartTs, long? PlannedEndTs,
    int? PlanId = null, string? FaultCode = null,
    long? Revision = null, long? ExpectedRevision = null, long? Version = null, long? ExpectedVersion = null, long? ExpectedUpdatedTs = null);

// RestoreStatus 只由「完工」显式传入：不传就保持当前资产状态，绝不由工单状态推断设备已恢复。
public sealed record WorkOrderStatusRequest(
    WorkOrderStatus Status, string? Resolution, int? DowntimeMinutes, string? Note, AssetStatus? RestoreStatus = null,
    long? Revision = null, long? ExpectedRevision = null, long? Version = null, long? ExpectedVersion = null, long? ExpectedUpdatedTs = null);

public sealed record WorkOrderPartRequest(int PartId, double Quantity, string? Note,
    string? RequestNo = null, string? BizNo = null,
    long? Revision = null, long? ExpectedRevision = null, long? Version = null, long? ExpectedVersion = null, long? ExpectedUpdatedTs = null);

public sealed record WorkOrderPartIssueResult(
    int PartId, double Stock, double BalanceAfter, string RequestNo, int MovementId, bool Reused);

public sealed record MaintenancePlanRequest(
    string Title, int IntervalDays, string? Owner, long? NextDueTs, bool Enabled = true,
    long? Revision = null, long? ExpectedRevision = null, long? Version = null, long? ExpectedVersion = null, long? ExpectedUpdatedTs = null);

public sealed record AssetPartUsage(
    long Ts, int PartId, string PartCode, string PartName, string Unit,
    double Quantity, string? OrderNumber, string Operator, string Note, string? RequestNo = null);

public sealed record AssetMaintenanceView(
    List<MaintenanceWorkOrder> OpenOrders,
    List<MaintenanceWorkOrder> RecentOrders,
    List<AssetPartUsage> PartUsages,
    List<MaintenancePlan> Plans);

public sealed record GeneratedWorkOrder(int OrderId, bool Reused);

public sealed record SparePartRequest(
    string Code, string Name, string? Specification, string? Unit, double Stock, double MinStock,
    string? Location, string? Supplier, double? UnitPrice, string? Description, bool Enabled = true,
    string? StockReason = null,
    long? Revision = null, long? ExpectedRevision = null, long? Version = null, long? ExpectedVersion = null, long? ExpectedUpdatedTs = null);

public sealed record SparePartMovementRequest(SparePartMovementType Type, double Quantity, string? Note, int? WorkOrderId,
    string? RequestNo = null,
    long? Revision = null, long? ExpectedRevision = null, long? Version = null, long? ExpectedVersion = null, long? ExpectedUpdatedTs = null);

public sealed record WorkOrderConsumableView(
    long Ts, int PartId, string PartCode, string PartName, string Specification, string Unit,
    double Quantity, string Operator, string Note, string? RequestNo);

public sealed record WorkOrderRecurrenceView(
    int WorkOrderId, string Number, string Title, string FaultCode, string Resolution,
    int DowntimeMinutes, long? CompletedTs, int? DaysBetween);

public sealed record WorkOrderCompletionReviewView(
    int WorkOrderId, string Number, string Title, int? AssetId, int? DeviceId, int AreaId,
    WorkOrderType Type, WorkOrderStatus Status, WorkOrderPriority Priority, string FaultCode,
    string Description, long? StartedTs, long? CompletedTs, int DowntimeMinutes, int? ElapsedMinutes,
    string Reason, string Resolution, string Assignee, string Reporter,
    IReadOnlyList<WorkOrderConsumableView> Consumables,
    bool IsRecurrence, int RecurrenceCount, IReadOnlyList<WorkOrderRecurrenceView> PreviousOrders);

public sealed record AlarmWorkOrderCandidateRequest(
    IReadOnlyList<int>? AlarmEventIds = null, int? AlarmEventId = null, string? FaultCode = null,
    string? Title = null, string? Description = null, WorkOrderPriority? Priority = null, int? AssetId = null);

public sealed record AlarmWorkOrderCandidateView(
    int Id, int? DeviceId, int? AssetId, int AreaId, string FaultCode, string Title, string Description,
    string Message, WorkOrderPriority Priority, int AlarmCount, IReadOnlyList<int> AlarmEventIds,
    long FirstAlarmTs, long LastAlarmTs, AlarmLevel MaxAlarmLevel, AlarmWorkOrderCandidateStatus Status,
    int? WorkOrderId, long CreatedTs, long UpdatedTs);

public sealed record AlarmWorkOrderCandidateBatchResult(
    IReadOnlyList<AlarmWorkOrderCandidateView> Items, int Created, int Merged);

public sealed record AlarmWorkOrderCandidateConvertResult(
    int CandidateId, int OrderId, bool Reused);
