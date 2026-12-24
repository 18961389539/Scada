using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json.Serialization;
using Scada.Core.Enums;

namespace Scada.Core.Entities;

public enum AssetStatus { InService = 0, Standby = 1, Maintenance = 2, Retired = 3 }
public enum WorkOrderType { Corrective = 0, Preventive = 1, Inspection = 2, Improvement = 3 }
public enum WorkOrderPriority { Low = 0, Normal = 1, High = 2, Urgent = 3 }
public enum WorkOrderStatus { Open = 0, InProgress = 1, OnHold = 2, Completed = 3, Cancelled = 4 }
public enum SparePartMovementType { In = 0, Out = 1, Adjust = 2 }
public enum AlarmWorkOrderCandidateStatus { Pending = 0, Converted = 1, Dismissed = 2 }

/// <summary>设备资产台账：可关联采集设备，也可独立登记电机、泵、阀等现场资产。</summary>
public sealed class Asset : IAuditedEntity
{
    public int Id { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string Category { get; set; } = "";
    public string Model { get; set; } = "";
    public string Manufacturer { get; set; } = "";
    public string SerialNumber { get; set; } = "";
    public string Location { get; set; } = "";
    public int AreaId { get; set; } = Area.DefaultId;
    public int? DeviceId { get; set; }
    public AssetStatus Status { get; set; } = AssetStatus.InService;
    public long? CommissionedTs { get; set; }
    public long? WarrantyUntilTs { get; set; }
    public string Description { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public long CreatedTs { get; set; }
    public long UpdatedTs { get; set; }
    public string UpdatedBy { get; set; } = "";
    /// <summary>乐观并发修订号：每次修改递增，更新语句以旧值为条件，冲突返回 409。</summary>
    public long Revision { get; set; } = 1;
    [NotMapped] public long Version => Revision;

    [JsonIgnore] public string AuditTargetType => "Asset";
    [JsonIgnore] public string AuditLabel => "设备资产";
    [JsonIgnore] public string AuditName => Name;
}

/// <summary>维护工单：故障、预防性维护、巡检与改进；状态流转和备件领用单独记录。</summary>
public sealed class MaintenanceWorkOrder : IAuditedEntity
{
    public int Id { get; set; }
    public string Number { get; set; } = "";
    public string Title { get; set; } = "";
    public int? AssetId { get; set; }
    public int? DeviceId { get; set; }
    public int AreaId { get; set; } = Area.DefaultId;
    public WorkOrderType Type { get; set; }
    public WorkOrderPriority Priority { get; set; } = WorkOrderPriority.Normal;
    public WorkOrderStatus Status { get; set; } = WorkOrderStatus.Open;
    public string Description { get; set; } = "";
    public string Assignee { get; set; } = "";
    public string Reporter { get; set; } = "";
    public long? PlannedStartTs { get; set; }
    public long? PlannedEndTs { get; set; }
    public long? StartedTs { get; set; }
    public long? CompletedTs { get; set; }
    public int DowntimeMinutes { get; set; }
    public string Resolution { get; set; } = "";
    /// <summary>故障码：用于报警候选合并和维修复发分析；手工工单可为空。</summary>
    public string FaultCode { get; set; } = "";
    /// <summary>关联的重复保养计划；完成时推进该计划的下次到期日。</summary>
    public int? PlanId { get; set; }
    public long CreatedTs { get; set; }
    public long UpdatedTs { get; set; }
    public string UpdatedBy { get; set; } = "";
    /// <summary>乐观并发修订号：每次修改递增，更新语句以旧值为条件，冲突返回 409。</summary>
    public long Revision { get; set; } = 1;
    [NotMapped] public long Version => Revision;

    [JsonIgnore] public string AuditTargetType => "MaintenanceWorkOrder";
    [JsonIgnore] public string AuditLabel => "维护工单";
    [JsonIgnore] public string AuditName => Number;
}

/// <summary>备件库存：库存数量使用小数，兼容按米、公斤和个数计量的备件。</summary>
public sealed class SparePart : IAuditedEntity
{
    public int Id { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string Specification { get; set; } = "";
    public string Unit { get; set; } = "";
    public double Stock { get; set; }
    public double MinStock { get; set; }
    public string Location { get; set; } = "";
    public string Supplier { get; set; } = "";
    public double? UnitPrice { get; set; }
    public string Description { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public long CreatedTs { get; set; }
    public long UpdatedTs { get; set; }
    /// <summary>乐观并发修订号：库存扣减与调整以旧值为条件更新，冲突返回 409。</summary>
    public long Revision { get; set; } = 1;
    [NotMapped] public long Version => Revision;

    [JsonIgnore] public string AuditTargetType => "SparePart";
    [JsonIgnore] public string AuditLabel => "备件";
    [JsonIgnore] public string AuditName => Name;
}

/// <summary>备件出入库流水；Adjust 表示盘点后直接设定结存。</summary>
public sealed class SparePartMovement
{
    public int Id { get; set; }
    public int PartId { get; set; }
    public SparePartMovementType Type { get; set; }
    public double Quantity { get; set; }
    public double BalanceAfter { get; set; }
    public int? WorkOrderId { get; set; }
    /// <summary>业务流水号：用于领料/出入库响应丢失后的幂等重放，防止重复扣减。</summary>
    public string? RequestNo { get; set; }
    public string Operator { get; set; } = "";
    public string Note { get; set; } = "";
    public long Ts { get; set; }
}

/// <summary>报警转工单候选：先按设备 + 故障码合并，再由人工确认转成正式工单。</summary>
public sealed class AlarmWorkOrderCandidate : IAuditedEntity
{
    public int Id { get; set; }
    public int? DeviceId { get; set; }
    public int? AssetId { get; set; }
    public int AreaId { get; set; } = Area.DefaultId;
    public string FaultCode { get; set; } = "";
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public string Message { get; set; } = "";
    public WorkOrderPriority Priority { get; set; } = WorkOrderPriority.Normal;
    public int AlarmCount { get; set; }
    public string AlarmEventIdsJson { get; set; } = "[]";
    public long FirstAlarmTs { get; set; }
    public long LastAlarmTs { get; set; }
    public AlarmLevel MaxAlarmLevel { get; set; }
    public AlarmWorkOrderCandidateStatus Status { get; set; } = AlarmWorkOrderCandidateStatus.Pending;
    public int? WorkOrderId { get; set; }
    public long CreatedTs { get; set; }
    public long UpdatedTs { get; set; }
    public string UpdatedBy { get; set; } = "";
    /// <summary>乐观并发修订号：每次修改递增，更新语句以旧值为条件，冲突返回 409。</summary>
    public long Revision { get; set; } = 1;
    [NotMapped] public long Version => Revision;

    [JsonIgnore] public string AuditTargetType => "AlarmWorkOrderCandidate";
    [JsonIgnore] public string AuditLabel => "报警工单候选";
    [JsonIgnore] public string AuditName => Title;
}

/// <summary>按日历周期重复的保养计划；完成关联工单后推进下次到期日。</summary>
public sealed class MaintenancePlan : IAuditedEntity
{
    public int Id { get; set; }
    public int AssetId { get; set; }
    public string Title { get; set; } = "";
    /// <summary>日历周期天数；完成后按下次完成时间加该天数计算到期。</summary>
    public int IntervalDays { get; set; } = 30;
    /// <summary>责任人（工单负责人默认值）。</summary>
    public string Owner { get; set; } = "";
    public long? LastCompletedTs { get; set; }
    public long? NextDueTs { get; set; }
    public bool Enabled { get; set; } = true;
    public long CreatedTs { get; set; }
    public long UpdatedTs { get; set; }
    public string UpdatedBy { get; set; } = "";
    /// <summary>乐观并发修订号：每次修改递增，更新语句以旧值为条件，冲突返回 409。</summary>
    public long Revision { get; set; } = 1;
    [NotMapped] public long Version => Revision;

    [System.Text.Json.Serialization.JsonIgnore] public string AuditTargetType => "MaintenancePlan";
    [System.Text.Json.Serialization.JsonIgnore] public string AuditLabel => "保养计划";
    [System.Text.Json.Serialization.JsonIgnore] public string AuditName => Title;
}
