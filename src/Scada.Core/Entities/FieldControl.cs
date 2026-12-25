namespace Scada.Core.Entities;

// 现场操作控制闭环（路线图第 7 项）。控制点配置按测点；挂牌、就地/远程按设备或测点；双人复核与顺控都有持久记录。

// 测点的控制策略。没有配置的可写测点沿用基础校验（量程、类型、回读）。
public class ControlPoint
{
    public int Id { get; set; }
    public int TagId { get; set; }
    // 服务端要求请求携带 confirmed=true（界面一律先弹确认，此项防止绕过界面直接调接口）。
    public bool RequireConfirm { get; set; } = true;
    // 关键点保护：参考值必须存在、质量良好且未过期，否则拒绝下发。
    public bool RequireFreshReference { get; set; }
    // 双人复核：发起后进入待复核，由另一位对该测点有控制权限的用户批准后才执行。
    public bool DualApproval { get; set; }
    public int ApprovalTimeoutSec { get; set; } = 300;
    // 许可/互锁条件：受限数值表达式，结果非 0 才允许；引用的测点无有效值时视为不满足。
    public string? PermitExpression { get; set; }
    public string? PermitMessage { get; set; }
    // 限幅（比测点量程更严格的操作范围）与单次变化率限制（相对当前实时值的最大变化量）。
    public double? LimitMin { get; set; }
    public double? LimitMax { get; set; }
    public double? MaxStep { get; set; }
    // 独立反馈：写入并同点回读成功后，在超时内等待该表达式为真（例如阀位反馈到位），超时判失败。
    public string? FeedbackExpression { get; set; }
    public int FeedbackTimeoutMs { get; set; } = 10000;
    public long UpdatedTs { get; set; }
    public string? UpdatedBy { get; set; }
}

public enum DeviceControlMode { Remote = 0, Local = 1 }

// 设备的就地/远程控制权：就地（现场接管）时拒绝一切中心下发。没有记录即远程。
public class DeviceControlState
{
    public int DeviceId { get; set; }
    public DeviceControlMode Mode { get; set; }
    public string? Reason { get; set; }
    public long ChangedTs { get; set; }
    public string? ChangedBy { get; set; }
}

// NoOperate 拒绝任何人；Maintenance 仅挂牌人可操作；EmergencyStop 表示设备/测点急停状态，
// 与现场急停测点同时作为最终执行校验的硬拒绝条件。
public enum ControlLockoutKind { NoOperate = 0, Maintenance = 1, EmergencyStop = 2 }

// 操作挂牌：禁止操作牌拒绝任何人；检修牌只允许挂牌人本人操作（检修调试）。摘牌保留记录。
public class ControlLockout
{
    public int Id { get; set; }
    public int? DeviceId { get; set; }
    public int? TagId { get; set; }
    public ControlLockoutKind Kind { get; set; }
    public string Reason { get; set; } = "";
    public int? PlacedByUserId { get; set; }
    public string PlacedBy { get; set; } = "";
    public long PlacedTs { get; set; }
    public long? RemovedTs { get; set; }
    public string? RemovedBy { get; set; }
    public string? RemoveReason { get; set; }
}

// Executing = 已由一个复核人抢占、正在执行。并发批准时只有一个人能把 Pending 改成 Executing，
// 另一个人拿到 0 行后返回 409。执行完转 Executed/Failed；进程崩溃留下的 Executing 由超时回收转 Failed。
public enum ControlRequestStatus { Pending = 0, Executed = 1, Failed = 2, Rejected = 3, Expired = 4, Cancelled = 5, Executing = 6 }

// 待双人复核的控制请求（单点写入或启动顺控）。
public class ControlRequest
{
    public Guid Id { get; set; }
    public string Kind { get; set; } = "command"; // command | sequence | recipe
    public int? TagId { get; set; }
    public double? Value { get; set; }
    // 字符串测点双人复核时保存待下发文本；数值命令为 null。
    public string? Text { get; set; }
    public int? SequenceId { get; set; }
    // 配方下发（Kind = recipe）：对应的下发记录。
    public int? RecipeDownloadId { get; set; }
    public string Source { get; set; } = "";
    public int RequestedByUserId { get; set; }
    public string RequestedBy { get; set; } = "";
    public long RequestedTs { get; set; }
    public long ExpiresTs { get; set; }
    public ControlRequestStatus Status { get; set; }
    public int? DecidedByUserId { get; set; }
    public string? DecidedBy { get; set; }
    public long? DecidedTs { get; set; }
    public string? Comment { get; set; }
    public string? ResultMessage { get; set; }
    public int? RunId { get; set; }
    public string? CorrelationId { get; set; }
    public string? ErrorCode { get; set; }
}

// 预置批量操作/顺控：步骤 JSON 为 ControlSequenceStep 数组。
public class ControlSequence
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public int AreaId { get; set; } = Area.DefaultId;
    /// <summary>可选绑定的过程单元，仅用于组织和开批校验。</summary>
    public int? UnitId { get; set; }
    public string? Description { get; set; }
    public bool DualApproval { get; set; }
    public string StepsJson { get; set; } = "[]";
    public long Revision { get; set; } = 1;
    public long UpdatedTs { get; set; }
    public string? UpdatedBy { get; set; }
}

// 顺控步骤。类型：
//   write     写测点（默认，兼容旧的线性步骤）：TagId/Value，可选完成条件 ConfirmExpression、TimeoutMs、DelayMs；
//   wait      等待条件 Expression 在 TimeoutMs 内成立；
//   condition 条件分支：Expression 成立走 Then，否则走 Else（为空则顺延下一步）；引用测点无有效值按失败处理；
//   parallel  并行：Branches 为各分支首步编号，所有分支须汇合到 Join（join 步骤）；
//   join      汇合：JoinMode all（全部分支成功）/ any（任一分支成功，其余分支在当前步骤结束后停止）；
//   jump      跳转/循环：转到 Target，最多 MaxIterations 次（循环上限，超过判失败）；
//   end       结束本次运行（成功）。
// Next 为空时顺延列表中的下一步（最后一步之后结束）。失败处理 OnFailure：stop（默认，停止）/ continue（记失败后继续）/ goto（转到 OnFailureGoto，如安全停机步骤）。
public sealed class ControlSequenceStep
{
    public string? Id { get; set; }
    public string Type { get; set; } = "write";
    public string Name { get; set; } = "";
    public int? TagId { get; set; }
    public double Value { get; set; }
    // write：写入成功后在超时内等待其为真；为空则以写入及回读（及控制点反馈）成功为完成。
    public string? ConfirmExpression { get; set; }
    public int TimeoutMs { get; set; } = 10000;
    public int DelayMs { get; set; }
    public string? Expression { get; set; }
    public string? Next { get; set; }
    public string? Then { get; set; }
    public string? Else { get; set; }
    public List<string>? Branches { get; set; }
    public string? Join { get; set; }
    public string? JoinMode { get; set; }
    public string? Target { get; set; }
    public int? MaxIterations { get; set; }
    public string? OnFailure { get; set; }
    public string? OnFailureGoto { get; set; }
    // 图形编辑器中的节点位置（仅用于显示，不影响执行；为空时前端自动布局）。
    public double? X { get; set; }
    public double? Y { get; set; }
}

public enum ControlRunStatus { Running = 0, Completed = 1, Failed = 2, Aborted = 3 }

public class ControlSequenceRun
{
    public int Id { get; set; }
    public int SequenceId { get; set; }
    public string SequenceName { get; set; } = "";
    public int AreaId { get; set; }
    public ControlRunStatus Status { get; set; }
    public long StartedTs { get; set; }
    public long? EndedTs { get; set; }
    public int? StartedByUserId { get; set; }
    public string StartedBy { get; set; } = "";
    public string? ApprovedBy { get; set; }
    public string StepsJson { get; set; } = "[]"; // ControlStepResult 数组
    // 启动时的步骤定义（规范化后的 ControlSequenceStep 数组）。空表示这次运行早于快照，流程图回退到当前定义。
    public string? DefinitionJson { get; set; }
    public string? Message { get; set; }
    public string? CorrelationId { get; set; }
    public string? ErrorCode { get; set; }
}

public sealed class ControlStepResult
{
    public int Index { get; set; }
    public string? StepId { get; set; }
    public string Type { get; set; } = "write";
    public string Name { get; set; } = "";
    public int? TagId { get; set; }
    public double Value { get; set; }
    public string Status { get; set; } = "pending"; // pending | running | done | failed | skipped
    public string? Message { get; set; }
    public long? StartedTs { get; set; }
    public long? EndedTs { get; set; }
    // 执行次数（循环中同一步骤可执行多次；结果为最后一次）。
    public int Executions { get; set; }
    // 这一次执行离开本步时走的边。循环只保留最后一次；没离开（失败停止、结束、仍在执行）则为空。
    // next 下一步 / then 成立 / else 否则 / target 跳转 / fail 失败转向 / join 并行汇合。
    public string? ExitKind { get; set; }
    public string? ExitTo { get; set; }
    // 最近若干次执行。总次数仍看 Executions；这里不追加每一次，避免运行记录随循环无限变大。
    public List<ControlStepPass> Recent { get; set; } = [];
    // 当前这一次执行的时间线：前置条件、已发命令、回读、反馈、超时、退出原因。随 StepsJson 持久化。
    public List<Scada.Core.Models.ControlStepEvent> Events { get; set; } = [];
    // 本步结果是否不确定（断线、切备、挂牌、反馈迟到等）：必须现场核对，禁止自动重复触发。
    public bool NeedsFieldCheck { get; set; }
    // 有权继续的人：原申请人、批准人，或区域控制权限持有者；界面据此提示。
    public string? ContinueAuthority { get; set; }
    // 现场核对结论：只记录核对，不恢复运行、不自动重发。
    public string? FieldCheckBy { get; set; }
    public long? FieldCheckTs { get; set; }
    public string? FieldCheckResolution { get; set; }
    public string? FieldCheckNote { get; set; }
}

public sealed class ControlStepPass
{
    public int Execution { get; set; }
    public string Status { get; set; } = "done";
    public string? Message { get; set; }
    public long? StartedTs { get; set; }
    public long? EndedTs { get; set; }
    public string? ExitKind { get; set; }
    public string? ExitTo { get; set; }
    public List<Scada.Core.Models.ControlStepEvent> Events { get; set; } = [];
    public bool NeedsFieldCheck { get; set; }
}
