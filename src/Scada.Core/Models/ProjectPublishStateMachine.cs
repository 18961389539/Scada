namespace Scada.Core.Models;

public enum ProjectPublishState
{
    Saved,
    ScenariosPassed,
    AlarmsClosed,
    RuntimeLoaded,
    Published,
    Blocked,
    Failed
}

public enum ProjectPublishEvent
{
    Start,
    ScenariosPassed,
    ScenariosBlocked,
    AlarmsClosed,
    AlarmsFailed,
    RuntimeLoaded,
    RuntimeFailed,
    PublishConfirmed,
    Retry
}

/// <summary>
/// 工程发布状态机：保存成功只代表 Saved；场景门禁、报警收口、运行时重载、发布确认逐阶段推进。
/// 进入 Blocked/Failed/Published 后迟到的旧阶段事件不得回退状态，只允许显式 Retry 或幂等重放。
/// </summary>
public static class ProjectPublishStateMachine
{
    public const string NameValue = "project-publish";

    public static IReadOnlyList<StateMachineTransitionRow> Table { get; } =
    [
        new(NameValue, "publish", nameof(ProjectPublishEvent.Start), nameof(ProjectPublishState.Saved), nameof(ProjectPublishState.Saved), "配置版本已保存：等待场景门禁"),
        new(NameValue, "publish", nameof(ProjectPublishEvent.ScenariosPassed), nameof(ProjectPublishState.Saved), nameof(ProjectPublishState.ScenariosPassed), "业务回归场景门禁通过"),
        new(NameValue, "publish", nameof(ProjectPublishEvent.ScenariosBlocked), nameof(ProjectPublishState.Saved), nameof(ProjectPublishState.Blocked), "业务回归场景阻断：配置已保存但运行时不发布"),
        new(NameValue, "publish", nameof(ProjectPublishEvent.AlarmsClosed), nameof(ProjectPublishState.ScenariosPassed), nameof(ProjectPublishState.AlarmsClosed), "关闭待处理/孤儿报警完成"),
        new(NameValue, "publish", nameof(ProjectPublishEvent.AlarmsFailed), nameof(ProjectPublishState.ScenariosPassed), nameof(ProjectPublishState.Failed), "关闭待处理报警失败：配置已保存，可重试"),
        new(NameValue, "publish", nameof(ProjectPublishEvent.RuntimeLoaded), nameof(ProjectPublishState.AlarmsClosed), nameof(ProjectPublishState.RuntimeLoaded), "运行时快照与计算引擎已重载"),
        new(NameValue, "publish", nameof(ProjectPublishEvent.RuntimeFailed), nameof(ProjectPublishState.AlarmsClosed), nameof(ProjectPublishState.Failed), "运行时重载失败：配置已保存，可重试"),
        new(NameValue, "publish", nameof(ProjectPublishEvent.PublishConfirmed), nameof(ProjectPublishState.RuntimeLoaded), nameof(ProjectPublishState.Published), "发布完成（网关应用状态另行判定）"),
        new(NameValue, "publish", nameof(ProjectPublishEvent.Retry), nameof(ProjectPublishState.Failed), nameof(ProjectPublishState.ScenariosPassed), "重试生效步骤：从场景门禁重新验证"),
        new(NameValue, "publish", nameof(ProjectPublishEvent.Retry), nameof(ProjectPublishState.Blocked), nameof(ProjectPublishState.ScenariosPassed), "阻断修复后重试"),
        new(NameValue, "publish", nameof(ProjectPublishEvent.Retry), nameof(ProjectPublishState.Saved), nameof(ProjectPublishState.ScenariosPassed), "首次重试"),
        new(NameValue, "publish", nameof(ProjectPublishEvent.PublishConfirmed), nameof(ProjectPublishState.Published), nameof(ProjectPublishState.Published), "重复发布确认：幂等保持"),
        new(NameValue, "publish", "LateStage", nameof(ProjectPublishState.Published), nameof(ProjectPublishState.Published), "已发布后迟到的阶段事件：拒绝回退", false, "project.publish.already_published", "工程版本已发布，迟到阶段事件不会回退状态"),
        new(NameValue, "publish", "LateStage", nameof(ProjectPublishState.Failed), nameof(ProjectPublishState.Failed), "失败后迟到的成功阶段事件：需显式 Retry", false, "project.publish.retry_required", "发布步骤已失败，需显式重试"),
        new(NameValue, "publish", "LateStage", nameof(ProjectPublishState.Blocked), nameof(ProjectPublishState.Blocked), "阻断后迟到的阶段事件：需修复后显式重试", false, "project.publish.blocked", "业务回归场景阻断发布")
    ];

    public static IReadOnlyList<StateMachineRejectReason> Rejects { get; } =
    [
        new("project.publish.scenario_blocked", "业务回归场景未通过"),
        new("project.publish.alarms_failed", "关闭待处理报警失败"),
        new("project.publish.runtime_failed", "运行时重载失败"),
        new("project.publish.gateways_pending", "网关尚未应用当前配置版本"),
        new("project.publish.already_published", "工程版本已发布"),
        new("project.publish.retry_required", "发布步骤已失败，需显式重试"),
        new("project.publish.blocked", "业务回归场景阻断发布"),
        new("project.publish.invalid_transition", "当前发布阶段不接受该事件"),
        new(StateMachineRejectCodes.UnknownEvent, "未知工程发布事件")
    ];

    public static IReadOnlyList<string> States { get; } = Enum.GetNames<ProjectPublishState>();
    public static IReadOnlyList<string> Events { get; } = Enum.GetNames<ProjectPublishEvent>();
    public static IReadOnlyList<StateMachineTransitionRow> Transitions => Table;

    public static string? ErrorCodeForStage(string? stage) => stage switch
    {
        "scenarios" => "project.publish.scenario_blocked",
        "alarms" => "project.publish.alarms_failed",
        "runtime" => "project.publish.runtime_failed",
        "gateways" => "project.publish.gateways_pending",
        _ => null
    };

    public static string StateForStage(string stage, bool failed = false, bool gatewaysApplied = true) => (stage, failed) switch
    {
        (_, true) when stage == "scenarios" => nameof(ProjectPublishState.Blocked),
        (_, true) => nameof(ProjectPublishState.Failed),
        ("done", _) when !gatewaysApplied => nameof(ProjectPublishState.RuntimeLoaded),
        ("done", _) => nameof(ProjectPublishState.Published),
        ("runtime", _) => nameof(ProjectPublishState.AlarmsClosed),
        ("alarms", _) => nameof(ProjectPublishState.ScenariosPassed),
        _ => nameof(ProjectPublishState.Saved)
    };

    public static StateMachineDecision<ProjectPublishState> Decide(ProjectPublishState from, ProjectPublishEvent evt)
    {
        var reject = (string code, string why) => new StateMachineDecision<ProjectPublishState>(false, from, from, why, new(code, why));
        switch (evt)
        {
            case ProjectPublishEvent.Start:
                return from == ProjectPublishState.Saved
                    ? new(true, from, from, "配置版本已保存")
                    : reject("project.publish.invalid_transition", "只有已保存版本可开始发布");
            case ProjectPublishEvent.ScenariosPassed:
                return from switch
                {
                    ProjectPublishState.Saved => new(true, from, ProjectPublishState.ScenariosPassed, "业务回归场景门禁通过"),
                    ProjectPublishState.Failed => reject("project.publish.retry_required", "发布步骤已失败，需显式重试"),
                    ProjectPublishState.Blocked => reject("project.publish.blocked", "业务回归场景阻断发布"),
                    _ => KeepOrReject(from, "业务回归场景门禁通过的迟到重复事件")
                };
            case ProjectPublishEvent.ScenariosBlocked:
                return from switch
                {
                    ProjectPublishState.Saved or ProjectPublishState.ScenariosPassed =>
                        new(true, from, ProjectPublishState.Blocked, "业务回归场景阻断：配置已保存但运行时不发布"),
                    _ => KeepOrReject(from, "业务回归场景阻断的迟到重复事件")
                };
            case ProjectPublishEvent.AlarmsClosed:
                return from switch
                {
                    ProjectPublishState.ScenariosPassed =>
                        new(true, from, ProjectPublishState.AlarmsClosed, "关闭待处理/孤儿报警完成"),
                    ProjectPublishState.AlarmsClosed or ProjectPublishState.RuntimeLoaded or ProjectPublishState.Published =>
                        new(true, from, from, "报警收口阶段的迟到事件：状态保持"),
                    ProjectPublishState.Failed => reject("project.publish.retry_required", "发布步骤已失败，需显式重试"),
                    ProjectPublishState.Blocked => reject("project.publish.blocked", "业务回归场景阻断发布"),
                    _ => reject("project.publish.invalid_transition", "前序阶段未完成")
                };
            case ProjectPublishEvent.AlarmsFailed:
                return from switch
                {
                    ProjectPublishState.ScenariosPassed =>
                        new(true, from, ProjectPublishState.Failed, "关闭待处理报警失败：可重试"),
                    ProjectPublishState.Published => reject("project.publish.already_published", "工程版本已发布，迟到失败事件不会回退"),
                    ProjectPublishState.Failed => new(true, from, from, "失败状态保持：可显式重试"),
                    _ => reject("project.publish.invalid_transition", "当前阶段不接受报警失败事件")
                };
            case ProjectPublishEvent.RuntimeLoaded:
                return from switch
                {
                    ProjectPublishState.AlarmsClosed =>
                        new(true, from, ProjectPublishState.RuntimeLoaded, "运行时快照与计算引擎已重载"),
                    ProjectPublishState.RuntimeLoaded or ProjectPublishState.Published =>
                        new(true, from, from, "运行时加载的迟到重复事件：状态保持"),
                    ProjectPublishState.Failed => reject("project.publish.retry_required", "发布步骤已失败，需显式重试"),
                    ProjectPublishState.Blocked => reject("project.publish.blocked", "业务回归场景阻断发布"),
                    _ => reject("project.publish.invalid_transition", "前序阶段未完成")
                };
            case ProjectPublishEvent.RuntimeFailed:
                return from switch
                {
                    ProjectPublishState.AlarmsClosed =>
                        new(true, from, ProjectPublishState.Failed, "运行时重载失败：可重试"),
                    ProjectPublishState.Published => reject("project.publish.already_published", "工程版本已发布，迟到失败事件不会回退"),
                    ProjectPublishState.Failed => new(true, from, from, "失败状态保持：可显式重试"),
                    _ => reject("project.publish.invalid_transition", "当前阶段不接受运行时失败事件")
                };
            case ProjectPublishEvent.PublishConfirmed:
                return from switch
                {
                    ProjectPublishState.RuntimeLoaded => new(true, from, ProjectPublishState.Published, "发布完成"),
                    ProjectPublishState.Published => new(true, from, from, "重复发布确认：幂等保持"),
                    _ => reject("project.publish.invalid_transition", "运行时尚未加载，不能确认发布")
                };
            case ProjectPublishEvent.Retry:
                return from switch
                {
                    ProjectPublishState.Failed or ProjectPublishState.Blocked or ProjectPublishState.Saved =>
                        new(true, from, ProjectPublishState.ScenariosPassed, "重试生效步骤：重新验证场景门禁"),
                    ProjectPublishState.Published => new(true, from, from, "已发布：幂等保持"),
                    ProjectPublishState.ScenariosPassed or ProjectPublishState.AlarmsClosed or ProjectPublishState.RuntimeLoaded =>
                        new(true, from, from, "重试：保持当前阶段"),
                    _ => reject("project.publish.invalid_transition", "当前状态不能重试")
                };
            default:
                return reject(StateMachineRejectCodes.UnknownEvent, "未知工程发布事件");
        }
    }

    private static StateMachineDecision<ProjectPublishState> KeepOrReject(ProjectPublishState from, string why) => from switch
    {
        ProjectPublishState.Published => new(true, from, from, "已发布：迟到阶段事件幂等忽略"),
        ProjectPublishState.ScenariosPassed or ProjectPublishState.AlarmsClosed or ProjectPublishState.RuntimeLoaded =>
            new(true, from, from, $"{why}：阶段保持"),
        ProjectPublishState.Failed => new(false, from, from, "发布步骤已失败，需显式重试",
            new("project.publish.retry_required", "发布步骤已失败，需显式重试")),
        ProjectPublishState.Blocked => new(false, from, from, "业务回归场景阻断发布",
            new("project.publish.blocked", "业务回归场景阻断发布")),
        _ => new(false, from, from, "当前状态不接受该阶段事件",
            new("project.publish.invalid_transition", "当前状态不接受该阶段事件"))
    };
}

public enum ScriptTaskState
{
    Idle,
    Running,
    Completed,
    Failed,
    Cancelled,
    Disabled
}

public enum ScriptTaskEvent
{
    Start,
    Complete,
    Fail,
    Cancel,
    Disable,
    Enable,
    LateComplete
}

/// <summary>
/// 脚本任务状态机：脚本/C# 计算任务从 Idle 进入 Running 后只会收口为 Completed/Failed/Cancelled；
/// 终态不会被上一代迟到结果覆盖，需下一次明确 Start 才能进入新的一轮执行。
/// </summary>
public static class ScriptTaskStateMachine
{
    public const string NameValue = "script-task";
    public const string ScriptTerminationCompleted = "Completed";
    public const string ScriptTerminationCanceled = "Canceled";
    public const string ScriptTerminationTimeout = "Timeout";
    public const string ScriptTerminationCpuLimit = "CpuLimit";
    public const string ScriptTerminationMemoryLimit = "MemoryLimit";
    public const string ScriptTerminationWorkerExited = "WorkerExited";
    public const string ScriptTerminationCompileError = "CompileError";
    public const string ScriptTerminationPolicyRejected = "PolicyRejected";
    public const string ScriptTerminationLimits = "Limits";
    public const string ScriptTerminationProtocolError = "ProtocolError";
    public const string ScriptTerminationScriptError = "ScriptError";
    public const string ScriptTerminationDisabled = "Disabled";
    public const string ScriptTerminationBusy = "Busy";

    public static IReadOnlyList<StateMachineTransitionRow> Table { get; } =
    [
        new(NameValue, "task", nameof(ScriptTaskEvent.Start), nameof(ScriptTaskState.Idle), nameof(ScriptTaskState.Running), "到期或手动触发：开始执行"),
        new(NameValue, "task", nameof(ScriptTaskEvent.Start), nameof(ScriptTaskState.Completed), nameof(ScriptTaskState.Running), "上一轮完成后下一周期开始新执行"),
        new(NameValue, "task", nameof(ScriptTaskEvent.Start), nameof(ScriptTaskState.Failed), nameof(ScriptTaskState.Running), "上一轮失败后下一周期重新执行"),
        new(NameValue, "task", nameof(ScriptTaskEvent.Start), nameof(ScriptTaskState.Cancelled), nameof(ScriptTaskState.Running), "上一轮取消后新执行"),
        new(NameValue, "task", nameof(ScriptTaskEvent.Complete), nameof(ScriptTaskState.Running), nameof(ScriptTaskState.Completed), "脚本执行成功完成"),
        new(NameValue, "task", nameof(ScriptTaskEvent.Fail), nameof(ScriptTaskState.Running), nameof(ScriptTaskState.Failed), "脚本错误/超时/CPU/Worker 异常：明确终止原因"),
        new(NameValue, "task", nameof(ScriptTaskEvent.Cancel), nameof(ScriptTaskState.Running), nameof(ScriptTaskState.Cancelled), "任务取消或授权关闭"),
        new(NameValue, "task", nameof(ScriptTaskEvent.Disable), "任意非运行", nameof(ScriptTaskState.Disabled), "任务停用/未发布/授权关闭：不执行"),
        new(NameValue, "task", nameof(ScriptTaskEvent.Enable), nameof(ScriptTaskState.Disabled), nameof(ScriptTaskState.Idle), "任务启用且已发布：回到空闲"),
        new(NameValue, "task", nameof(ScriptTaskEvent.Start), nameof(ScriptTaskState.Running), nameof(ScriptTaskState.Running), "重复启动同一执行：拒绝重复并发", false, "script.task.already_running", "脚本任务正在执行"),
        new(NameValue, "task", nameof(ScriptTaskEvent.LateComplete), nameof(ScriptTaskState.Completed), nameof(ScriptTaskState.Completed), "迟到/重复完成事件：拒绝覆盖", false, "script.task.stale_result", "脚本任务已结束，迟到结果不会覆盖"),
        new(NameValue, "task", nameof(ScriptTaskEvent.LateComplete), nameof(ScriptTaskState.Failed), nameof(ScriptTaskState.Failed), "失败后迟到成功事件：拒绝覆盖", false, "script.task.stale_result", "脚本任务已终止，迟到结果不会覆盖"),
        new(NameValue, "task", nameof(ScriptTaskEvent.LateComplete), nameof(ScriptTaskState.Cancelled), nameof(ScriptTaskState.Cancelled), "取消后迟到完成事件：拒绝覆盖", false, "script.task.stale_result", "脚本任务已取消，迟到结果不会覆盖")
    ];

    public static IReadOnlyList<StateMachineRejectReason> Rejects { get; } =
    [
        new("script.task.already_running", "脚本任务正在执行"),
        new("script.task.stale_result", "脚本任务已结束，迟到结果不会覆盖"),
        new("script.timeout", "脚本超过执行时限"),
        new("script.cpu_limit", "脚本 CPU 时间超过上限"),
        new("script.worker_exited", "脚本工作进程退出或不可用"),
        new("script.compile_error", "脚本编译失败"),
        new("script.policy_rejected", "脚本超出执行策略"),
        new("script.limits", "脚本或输出超出限制"),
        new("script.protocol_error", "脚本工作进程协议错误"),
        new("script.canceled", "脚本执行已取消"),
        new("script.disabled", "脚本执行已关闭"),
        new("script.busy", "脚本工作进程全部忙碌"),
        new("script.error", "脚本执行失败"),
        new(StateMachineRejectCodes.UnknownEvent, "未知脚本任务事件")
    ];

    public static IReadOnlyList<string> States { get; } = Enum.GetNames<ScriptTaskState>();
    public static IReadOnlyList<string> Events { get; } = Enum.GetNames<ScriptTaskEvent>();
    public static IReadOnlyList<StateMachineTransitionRow> Transitions => Table;

    public static string? ErrorCodeFor(string? terminationReason) => terminationReason switch
    {
        ScriptTerminationTimeout => "script.timeout",
        ScriptTerminationCpuLimit => "script.cpu_limit",
        ScriptTerminationMemoryLimit => "script.memory_limit",
        ScriptTerminationWorkerExited => "script.worker_exited",
        ScriptTerminationCompileError => "script.compile_error",
        ScriptTerminationPolicyRejected => "script.policy_rejected",
        ScriptTerminationLimits => "script.limits",
        ScriptTerminationProtocolError => "script.protocol_error",
        ScriptTerminationCanceled => "script.canceled",
        ScriptTerminationDisabled => "script.disabled",
        ScriptTerminationBusy => "script.busy",
        ScriptTerminationScriptError => "script.error",
        _ => null
    };

    public static ScriptTaskState StateFor(bool isRunning, string? lastTerminationReason, string? error, bool disabled = false)
    {
        if (isRunning) return ScriptTaskState.Running;
        if (disabled) return ScriptTaskState.Disabled;
        if (!string.IsNullOrEmpty(error) || lastTerminationReason is not null and not ScriptTerminationCompleted and not ScriptTerminationCanceled)
            return ScriptTaskState.Failed;
        return lastTerminationReason switch
        {
            ScriptTerminationCompleted => ScriptTaskState.Completed,
            ScriptTerminationCanceled => ScriptTaskState.Cancelled,
            _ => ScriptTaskState.Idle
        };
    }

    public static StateMachineDecision<ScriptTaskState> Decide(ScriptTaskState from, ScriptTaskEvent evt)
    {
        var reject = (string code, string why) => new StateMachineDecision<ScriptTaskState>(false, from, from, why, new(code, why));
        switch (evt)
        {
            case ScriptTaskEvent.Start:
                return from switch
                {
                    ScriptTaskState.Running => reject("script.task.already_running", "脚本任务正在执行"),
                    ScriptTaskState.Disabled => reject("script.disabled", "脚本任务已停用或未发布"),
                    _ => new(true, from, ScriptTaskState.Running, "开始执行")
                };
            case ScriptTaskEvent.Complete:
            case ScriptTaskEvent.LateComplete:
                if (evt == ScriptTaskEvent.LateComplete && from != ScriptTaskState.Running)
                    return reject("script.task.stale_result", "脚本任务已结束，迟到结果不会覆盖");
                return from == ScriptTaskState.Running
                    ? new(true, from, ScriptTaskState.Completed, "脚本执行成功完成")
                    : reject("script.task.stale_result", "脚本任务已结束，迟到结果不会覆盖");
            case ScriptTaskEvent.Fail:
                return from == ScriptTaskState.Running
                    ? new(true, from, ScriptTaskState.Failed, "脚本执行失败并记录终止原因")
                    : reject("script.task.stale_result", "脚本任务已结束，迟到失败不会覆盖");
            case ScriptTaskEvent.Cancel:
                return from is ScriptTaskState.Running or ScriptTaskState.Idle
                    ? new(true, from, ScriptTaskState.Cancelled, "脚本执行已取消")
                    : new(true, from, from, "已结束：保持");
            case ScriptTaskEvent.Disable:
                return from == ScriptTaskState.Running
                    ? reject("script.task.already_running", "脚本任务仍在执行，需先取消")
                    : new(true, from, ScriptTaskState.Disabled, "脚本任务停用/未发布");
            case ScriptTaskEvent.Enable:
                return from == ScriptTaskState.Disabled
                    ? new(true, from, ScriptTaskState.Idle, "脚本任务启用")
                    : new(true, from, from, "已启用：保持");
            default:
                return reject(StateMachineRejectCodes.UnknownEvent, "未知脚本任务事件");
        }
    }
}
