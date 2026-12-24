using Scada.Core.Security;

namespace Scada.Core.Models;

/// <summary>状态机动作发起者：谁触发了这次事件（操作员、系统、外部通道）。</summary>
public sealed record StateMachineActor(int? UserId, string Name, string Source = "")
{
    public static StateMachineActor System { get; } = new(null, "system", "system");
    public static StateMachineActor Anonymous { get; } = new(null, "anonymous", "http");

    public static StateMachineActor Of(AuditActor actor) => new(actor.UserId, actor.UserName, actor.Source);
    public static StateMachineActor From(int? userId, string? name, string? source = null) =>
        new(userId, string.IsNullOrWhiteSpace(name) ? "system" : name!, source ?? "");
}

/// <summary>状态机拒绝原因：稳定错误码 + 人类可读说明。每个拒绝分支都必须有非空 Code。</summary>
public sealed record StateMachineRejectReason(string Code, string Message)
{
    public const string InvalidTransition = "invalid_transition";
    public const string StaleEvent = "stale_event";
    public const string DuplicateEvent = "duplicate_event";
    public const string AlreadyTerminal = "already_terminal";
    public const string UnknownEvent = "unknown_event";
    public const string InProgress = "in_progress";
    public const string PayloadConflict = "payload_conflict";
    public const string InvalidTransitionCode = "invalid_transition";

    public static StateMachineRejectReason Of(string code, string message) => new(code, message);
}

/// <summary>状态转换表中的一行，供接口与文档展示。</summary>
public sealed record StateMachineTransitionRow(
    string Machine,
    string Scope,
    string Event,
    string From,
    string To,
    string Effect,
    bool Allowed = true,
    string? RejectCode = null,
    string? RejectReason = null);

/// <summary>一次状态机判定的统一结果。</summary>
public sealed record StateMachineDecision<TState>(
    bool Allowed,
    TState From,
    TState To,
    string Effect,
    StateMachineRejectReason? Reject = null)
{
    public bool StateChanged => !EqualityComparer<TState>.Default.Equals(From, To);
}

/// <summary>
/// 状态变更流水：与业务写入同源记录事件、前后状态、动作发起者与关联号，
/// 同一次操作的所有链路（控制、审批、网关、审计）可凭 CorrelationId 串起来。
/// </summary>
public sealed record StateMachineTransitionRecord(
    string Machine,
    string Scope,
    string? EntityId,
    string Event,
    string From,
    string To,
    string Effect,
    bool Allowed,
    string? RejectCode,
    string? RejectReason,
    StateMachineActor? Actor,
    string? CorrelationId,
    long OccurredTs);

/// <summary>统一状态机目录条目：设备/报警/控制/网关/工程发布/脚本任务共用同一种可查询描述。</summary>
public interface IStateMachineCatalogEntry
{
    string Name { get; }
    IReadOnlyList<string> States { get; }
    IReadOnlyList<string> Events { get; }
    IReadOnlyList<StateMachineTransitionRow> Transitions { get; }
    IReadOnlyList<StateMachineRejectReason> Rejects { get; }
}

/// <summary>跨领域通用拒绝码；具体状态机可再给出更精确的细分码。</summary>
public static class StateMachineRejectCodes
{
    public const string InvalidTransition = "invalid_transition";
    public const string StaleEvent = "stale_event";
    public const string DuplicateEvent = "duplicate_event";
    public const string AlreadyTerminal = "already_terminal";
    public const string UnknownEvent = "unknown_event";
    public const string InProgress = "in_progress";
    public const string PayloadConflict = "payload_conflict";
}

public static class StateMachineTimestamps
{
    public static long Now => ScadaTime.NowMs();
    public static string? CorrelationOrFallback(string? explicitId, string? fallback) =>
        !string.IsNullOrWhiteSpace(explicitId) ? explicitId.Trim()
        : !string.IsNullOrWhiteSpace(CorrelationContext.Current) ? CorrelationContext.Current!.Trim()
        : string.IsNullOrWhiteSpace(fallback) ? null : fallback.Trim();
}

/// <summary>六类显式状态机的统一目录：状态、事件、转换表与全部拒绝码。</summary>
public static class StateMachineCatalog
{
    public static IReadOnlyList<IStateMachineCatalogEntry> All { get; } =
    [
        new Entry(DeviceStateMachine.NameValue, DeviceStateMachine.States, DeviceStateMachine.Events, DeviceStateMachine.Transitions, DeviceStateMachine.Rejects),
        new Entry(AlarmStateMachine.NameValue, AlarmStateMachine.States, AlarmStateMachine.Events, AlarmStateMachine.Transitions, AlarmStateMachine.Rejects),
        new Entry(ControlCommandStateMachine.NameValue, ControlCommandStateMachine.States, ControlCommandStateMachine.Events, ControlCommandStateMachine.Transitions, ControlCommandStateMachine.Rejects),
        new Entry(GatewayCommandStateMachine.NameValue, GatewayCommandStateMachine.States, GatewayCommandStateMachine.Events, GatewayCommandStateMachine.Transitions, GatewayCommandStateMachine.Rejects),
        new Entry(ProjectPublishStateMachine.NameValue, ProjectPublishStateMachine.States, ProjectPublishStateMachine.Events, ProjectPublishStateMachine.Transitions, ProjectPublishStateMachine.Rejects),
        new Entry(ScriptTaskStateMachine.NameValue, ScriptTaskStateMachine.States, ScriptTaskStateMachine.Events, ScriptTaskStateMachine.Transitions, ScriptTaskStateMachine.Rejects)
    ];

    private sealed class Entry(
        string name,
        IReadOnlyList<string> states,
        IReadOnlyList<string> events,
        IReadOnlyList<StateMachineTransitionRow> transitions,
        IReadOnlyList<StateMachineRejectReason> rejects) : IStateMachineCatalogEntry
    {
        public string Name { get; } = name;
        public IReadOnlyList<string> States { get; } = states;
        public IReadOnlyList<string> Events { get; } = events;
        public IReadOnlyList<StateMachineTransitionRow> Transitions { get; } = transitions;
        public IReadOnlyList<StateMachineRejectReason> Rejects { get; } = rejects;
    }
}
