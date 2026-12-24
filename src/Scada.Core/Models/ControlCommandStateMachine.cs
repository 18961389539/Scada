using Scada.Core.Entities;

namespace Scada.Core.Models;

public enum LocalControlState
{
    Pending,
    Running,
    Completed,
    Unknown
}

public enum LocalControlEvent
{
    Claim,
    Complete,
    Timeout,
    Reconcile,
    Replay,
    RetryNotSent
}

public enum ControlApprovalEvent
{
    Approve,
    Reject,
    Withdraw,
    Expire,
    StartExecute,
    ExecuteSucceeded,
    ExecuteFailed,
    Timeout
}

public enum ControlRunEvent
{
    Start,
    Complete,
    Fail,
    Abort
}

/// <summary>
/// 控制命令状态机（本机命令账本、双人复核请求、顺控运行三张相关转换表）：
/// 账本 Running 只允许完成一次；终态 Unknown 不被迟到结果覆盖；失败未下发的命令允许用同编号重试；
/// 复核与运行终态不再接受新事件，每个拒绝给出稳定错误码。
/// </summary>
public static class ControlCommandStateMachine
{
    public const string NameValue = "control-command";
    public const string LocalScope = "local-command";
    public const string ApprovalScope = "approval";
    public const string RunScope = "sequence-run";

    public static IReadOnlyList<StateMachineTransitionRow> Table { get; } =
    [
        new(NameValue, LocalScope, nameof(LocalControlEvent.Claim), nameof(LocalControlState.Pending), nameof(LocalControlState.Running), "首次占位：命令进入执行中"),
        new(NameValue, LocalScope, nameof(LocalControlEvent.Complete), nameof(LocalControlState.Running), nameof(LocalControlState.Completed), "执行返回：写入首次结果并进入完成态"),
        new(NameValue, LocalScope, nameof(LocalControlEvent.Timeout), nameof(LocalControlState.Running), nameof(LocalControlState.Unknown), "执行超时/进程退出：结果未知，不再自动重发"),
        new(NameValue, LocalScope, nameof(LocalControlEvent.Timeout), nameof(LocalControlState.Pending), nameof(LocalControlState.Unknown), "未开始即超时：结果未知"),
        new(NameValue, LocalScope, nameof(LocalControlEvent.Reconcile), nameof(LocalControlState.Running), nameof(LocalControlState.Unknown), "启动/接管对账：滞留 Running 收口为结果未知"),
        new(NameValue, LocalScope, nameof(LocalControlEvent.Reconcile), nameof(LocalControlState.Pending), nameof(LocalControlState.Unknown), "启动/接管对账：滞留 Pending 收口为结果未知"),
        new(NameValue, LocalScope, nameof(LocalControlEvent.Replay), nameof(LocalControlState.Completed), nameof(LocalControlState.Completed), "同编号同内容重试：幂等重放首次结果"),
        new(NameValue, LocalScope, nameof(LocalControlEvent.Replay), nameof(LocalControlState.Unknown), nameof(LocalControlState.Unknown), "同编号重试结果未知：明确未知，不自动重发"),
        new(NameValue, LocalScope, nameof(LocalControlEvent.RetryNotSent), nameof(LocalControlState.Completed), nameof(LocalControlState.Running), "上次明确未下发（NotSent）：允许同编号重新执行"),
        new(NameValue, LocalScope, nameof(LocalControlEvent.Replay), nameof(LocalControlState.Running), nameof(LocalControlState.Running), "并发同编号：返回执行中/结果未知，不重复下发", true),
        new(NameValue, LocalScope, nameof(LocalControlEvent.Complete), nameof(LocalControlState.Completed), nameof(LocalControlState.Completed), "迟到/重复完成回执：拒绝覆盖首次结果", false, "control.command.already_terminal", "命令已结束，迟到回执不会覆盖首次结果"),
        new(NameValue, LocalScope, nameof(LocalControlEvent.Complete), nameof(LocalControlState.Unknown), nameof(LocalControlState.Unknown), "结果未知后到达的完成回执：拒绝回退", false, "control.command.result_unknown", "命令结果未知，迟到回执不会覆盖未知状态"),
        new(NameValue, LocalScope, nameof(LocalControlEvent.Timeout), nameof(LocalControlState.Completed), nameof(LocalControlState.Completed), "已完成命令不接受超时事件", false, "control.command.already_terminal", "命令已完成"),
        new(NameValue, LocalScope, nameof(LocalControlEvent.Claim), nameof(LocalControlState.Running), nameof(LocalControlState.Running), "重复占位：已在执行中", false, "control.command.in_progress", "同编号命令正在执行"),
        new(NameValue, LocalScope, nameof(LocalControlEvent.Claim), nameof(LocalControlState.Completed), nameof(LocalControlState.Completed), "已完成命令不接受重复占位", false, "control.command.already_terminal", "同编号命令已完成"),
        new(NameValue, LocalScope, nameof(LocalControlEvent.Claim), nameof(LocalControlState.Unknown), nameof(LocalControlState.Unknown), "结果未知命令不接受重复占位", false, "control.command.result_unknown", "同编号命令结果未知，不自动重发"),

        new(NameValue, ApprovalScope, nameof(ControlApprovalEvent.Approve), nameof(ControlRequestStatus.Pending), nameof(ControlRequestStatus.Executing), "批准：抢占为执行中并立即下发/启动"),
        new(NameValue, ApprovalScope, nameof(ControlApprovalEvent.Reject), nameof(ControlRequestStatus.Pending), nameof(ControlRequestStatus.Rejected), "驳回：进入驳回终态"),
        new(NameValue, ApprovalScope, nameof(ControlApprovalEvent.Withdraw), nameof(ControlRequestStatus.Pending), nameof(ControlRequestStatus.Cancelled), "申请人撤回：进入撤销终态"),
        new(NameValue, ApprovalScope, nameof(ControlApprovalEvent.Expire), nameof(ControlRequestStatus.Pending), nameof(ControlRequestStatus.Expired), "超时未复核：进入过期终态"),
        new(NameValue, ApprovalScope, nameof(ControlApprovalEvent.StartExecute), nameof(ControlRequestStatus.Pending), nameof(ControlRequestStatus.Executing), "进入执行阶段"),
        new(NameValue, ApprovalScope, nameof(ControlApprovalEvent.ExecuteSucceeded), nameof(ControlRequestStatus.Executing), nameof(ControlRequestStatus.Executed), "执行成功：进入已执行终态"),
        new(NameValue, ApprovalScope, nameof(ControlApprovalEvent.ExecuteFailed), nameof(ControlRequestStatus.Executing), nameof(ControlRequestStatus.Failed), "执行失败或中断：进入失败终态"),
        new(NameValue, ApprovalScope, nameof(ControlApprovalEvent.Timeout), nameof(ControlRequestStatus.Executing), nameof(ControlRequestStatus.Failed), "执行超时：收口为失败并提示核对现场"),
        new(NameValue, ApprovalScope, "AnyTerminal", "Executed/Failed/Rejected/Expired/Cancelled", "不变", "终态请求不接受新事件", false, "control.approval.already_terminal", "请求已处理"),

        new(NameValue, RunScope, nameof(ControlRunEvent.Complete), nameof(ControlRunStatus.Running), nameof(ControlRunStatus.Completed), "顺控执行完成：进入完成终态"),
        new(NameValue, RunScope, nameof(ControlRunEvent.Fail), nameof(ControlRunStatus.Running), nameof(ControlRunStatus.Failed), "顺控失败、中断或超时：进入失败终态"),
        new(NameValue, RunScope, nameof(ControlRunEvent.Abort), nameof(ControlRunStatus.Running), nameof(ControlRunStatus.Aborted), "操作员/系统中止：进入中止终态"),
        new(NameValue, RunScope, "AnyTerminal", "Completed/Failed/Aborted", "不变", "终态运行不接受迟到完成事件", false, "control.run.already_terminal", "顺控运行已结束")
    ];

    public static IReadOnlyList<StateMachineRejectReason> Rejects { get; } =
    [
        new("control.command.in_progress", "同编号命令正在执行"),
        new("control.command.already_terminal", "同编号命令已完成"),
        new("control.command.result_unknown", "同编号命令结果未知，不自动重发"),
        new("control.command.payload_conflict", "相同命令编号的账户或内容不一致"),
        new("control.approval.already_terminal", "复核请求已处理"),
        new("control.approval.self_approval", "双人复核须由另一位用户批准"),
        new("control.approval.reason_required", "驳回或撤回必须填写原因"),
        new("control.approval.invalid_transition", "当前复核状态不接受该事件"),
        new("control.run.already_terminal", "顺控运行已结束"),
        new("control.run.already_running", "该顺控正在运行"),
        new(StateMachineRejectCodes.UnknownEvent, "未知控制事件")
    ];

    public static IReadOnlyList<string> States { get; } =
    [
        nameof(LocalControlState.Pending), nameof(LocalControlState.Running), nameof(LocalControlState.Completed), nameof(LocalControlState.Unknown),
        nameof(ControlRequestStatus.Executing), nameof(ControlRequestStatus.Executed), nameof(ControlRequestStatus.Failed),
        nameof(ControlRequestStatus.Rejected), nameof(ControlRequestStatus.Expired), nameof(ControlRequestStatus.Cancelled),
        nameof(ControlRunStatus.Aborted)
    ];
    public static IReadOnlyList<string> Events { get; } =
    [
        nameof(LocalControlEvent.Claim), nameof(LocalControlEvent.Complete), nameof(LocalControlEvent.Timeout),
        nameof(LocalControlEvent.Reconcile), nameof(LocalControlEvent.Replay), nameof(LocalControlEvent.RetryNotSent),
        nameof(ControlApprovalEvent.Approve), nameof(ControlApprovalEvent.Reject), nameof(ControlApprovalEvent.Withdraw),
        nameof(ControlApprovalEvent.Expire), nameof(ControlApprovalEvent.StartExecute), nameof(ControlApprovalEvent.ExecuteSucceeded),
        nameof(ControlApprovalEvent.ExecuteFailed), nameof(ControlRunEvent.Start), nameof(ControlRunEvent.Complete),
        nameof(ControlRunEvent.Fail), nameof(ControlRunEvent.Abort)
    ];
    public static IReadOnlyList<StateMachineTransitionRow> Transitions => Table;

    public static LocalControlState Parse(string? state) => state switch
    {
        nameof(LocalControlState.Pending) => LocalControlState.Pending,
        nameof(LocalControlState.Running) => LocalControlState.Running,
        nameof(LocalControlState.Completed) => LocalControlState.Completed,
        nameof(LocalControlState.Unknown) => LocalControlState.Unknown,
        _ => LocalControlState.Pending
    };

    public static string ToStateString(LocalControlState state) => state.ToString();

    public static StateMachineDecision<LocalControlState> Decide(LocalControlState from, LocalControlEvent evt, bool lastOutcomeNotSent = false)
    {
        var reject = (string code, string why) => new StateMachineDecision<LocalControlState>(false, from, from, why, new(code, why));
        return evt switch
        {
            LocalControlEvent.Claim => from switch
            {
                LocalControlState.Pending => Allowed(from, LocalControlState.Running, "首次占位：命令进入执行中"),
                LocalControlState.Running => reject("control.command.in_progress", "同编号命令正在执行"),
                LocalControlState.Completed => reject("control.command.already_terminal", "同编号命令已完成"),
                _ => reject("control.command.result_unknown", "同编号命令结果未知，不自动重发")
            },
            LocalControlEvent.Complete => from switch
            {
                LocalControlState.Running => Allowed(from, LocalControlState.Completed, "执行返回：写入首次结果并进入完成态"),
                LocalControlState.Completed => reject("control.command.already_terminal", "命令已结束，迟到回执不会覆盖首次结果"),
                _ => reject("control.command.result_unknown", "命令结果未知，迟到回执不会覆盖未知状态")
            },
            LocalControlEvent.Timeout or LocalControlEvent.Reconcile => from switch
            {
                LocalControlState.Running or LocalControlState.Pending => Allowed(from, LocalControlState.Unknown,
                    evt == LocalControlEvent.Timeout ? "执行超时：结果未知，不再自动重发" : "启动/接管对账：滞留命令收口为结果未知"),
                LocalControlState.Completed => reject("control.command.already_terminal", "命令已完成"),
                _ => new StateMachineDecision<LocalControlState>(true, from, from, "结果已是未知：幂等保持")
            },
            LocalControlEvent.Replay => from switch
            {
                LocalControlState.Completed => new(true, from, from, "同编号同内容重试：幂等重放首次结果"),
                LocalControlState.Unknown => new(true, from, from, "同编号重试结果未知：明确未知，不自动重发"),
                LocalControlState.Running => reject("control.command.in_progress", "同编号命令正在执行"),
                _ => reject("control.command.in_progress", "命令尚未完成")
            },
            LocalControlEvent.RetryNotSent => from == LocalControlState.Completed && lastOutcomeNotSent
                ? Allowed(from, LocalControlState.Running, "上次明确未下发（NotSent）：允许同编号重新执行")
                : reject("control.command.already_terminal", "只有明确未下发的命令允许同编号重试"),
            _ => reject(StateMachineRejectCodes.UnknownEvent, "未知命令事件")
        };
    }

    public static StateMachineDecision<ControlRequestStatus> DecideApproval(ControlRequestStatus from, ControlApprovalEvent evt)
    {
        ControlRequestStatus? to = evt switch
        {
            ControlApprovalEvent.Approve or ControlApprovalEvent.StartExecute when from == ControlRequestStatus.Pending => ControlRequestStatus.Executing,
            ControlApprovalEvent.Reject when from == ControlRequestStatus.Pending => ControlRequestStatus.Rejected,
            ControlApprovalEvent.Withdraw when from == ControlRequestStatus.Pending => ControlRequestStatus.Cancelled,
            ControlApprovalEvent.Expire when from == ControlRequestStatus.Pending => ControlRequestStatus.Expired,
            ControlApprovalEvent.ExecuteSucceeded when from == ControlRequestStatus.Executing => ControlRequestStatus.Executed,
            ControlApprovalEvent.ExecuteFailed or ControlApprovalEvent.Timeout when from == ControlRequestStatus.Executing => ControlRequestStatus.Failed,
            _ => null
        };
        if (to is ControlRequestStatus target)
            return new(true, from, target, $"{evt}: {from} → {target}");
        if (from != ControlRequestStatus.Pending && from != ControlRequestStatus.Executing)
            return new(false, from, from, "请求已处理", new("control.approval.already_terminal", "请求已处理"));
        return new(false, from, from, "当前状态不接受该复核事件", new("control.approval.invalid_transition",
            $"当前状态 {from} 不接受事件 {evt}"));
    }

    public static StateMachineDecision<ControlRunStatus> DecideRun(ControlRunStatus from, ControlRunEvent evt)
    {
        if (from != ControlRunStatus.Running)
            return new(false, from, from, "顺控运行已结束", new("control.run.already_terminal", "顺控运行已结束"));
        var to = evt switch
        {
            ControlRunEvent.Start => ControlRunStatus.Running,
            ControlRunEvent.Complete => ControlRunStatus.Completed,
            ControlRunEvent.Fail => ControlRunStatus.Failed,
            ControlRunEvent.Abort => ControlRunStatus.Aborted,
            _ => ControlRunStatus.Failed
        };
        return new(true, from, to, evt == ControlRunEvent.Start ? "运行启动/心跳" : $"顺控{evt}: {from} → {to}");
    }

    private static StateMachineDecision<LocalControlState> Allowed(LocalControlState from, LocalControlState to, string effect) =>
        new(true, from, to, effect);
}
