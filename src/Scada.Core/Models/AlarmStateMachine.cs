using Scada.Core.Entities;

namespace Scada.Core.Models;

/// <summary>ISA-18.2 报警基础生命周期状态；Shelved/Suppressed/Chattering 是与状态正交的标志位。</summary>
public enum AlarmLifecycleState
{
    Normal,
    Unack,
    Acked,
    RtnUnack
}

/// <summary>
/// 统一报警状态（P1-9）：覆盖未触发、活动、已确认、暂挂、抑制、停用、恢复未确认、升级与关闭归档。
/// 旧 ISA-18.2 四态（Unack/Acked/RtnUnack/Normal）保留为兼容投影，统一状态由 <see cref="AlarmStateMachine.StatusOf"/> 推导。
/// </summary>
public enum AlarmStatus
{
    Normal,
    Active,
    Acknowledged,
    Shelved,
    Suppressed,
    OutOfService,
    Returned,
    Escalated,
    Closed
}

/// <summary>报警生命周期事件，以及引擎/规则级的主备切换与重启事件。</summary>
public enum AlarmLifecycleEvent
{
    Raise,
    Recover,
    Ack,
    Shelve,
    Unshelve,
    ShelveExpire,
    OutOfService,
    ReturnToService,
    Suppress,
    Unsuppress,
    Escalate,
    Close,
    EnterStandby,
    BecomeActive,
    Restart
}

public enum AlarmEngineMode
{
    Standby,
    Active
}

/// <summary>状态转换表的一行：范围（alarm/engine）、事件、起始状态、目标状态与效果说明。</summary>
public sealed record AlarmTransitionRow(string Scope, AlarmLifecycleEvent Event, string From, string To, string Effect,
    bool Allowed = true, string? RejectCode = null);

public sealed record AlarmStateDecision(
    bool Allowed,
    AlarmLifecycleState From,
    AlarmLifecycleState To,
    string Effect,
    string? RejectReason = null,
    string? RejectCode = null)
{
    public bool StateChanged => From != To;
}

public sealed record AlarmModeDecision(
    bool Allowed,
    AlarmEngineMode From,
    AlarmEngineMode To,
    string Effect,
    string? RejectReason = null,
    string? RejectCode = null)
{
    public bool StateChanged => From != To;
}

public sealed record AlarmStatusDecision(
    bool Allowed,
    AlarmStatus From,
    AlarmStatus To,
    string Effect,
    string? RejectReason = null,
    string? RejectCode = null)
{
    public bool StateChanged => From != To;
}

/// <summary>
/// 报警状态转换表（显式）：覆盖确认、恢复、暂挂/到期、停用、主备切换与重启。
/// 判定路径、确认接口与暂挂服务都通过本表校验转移，诊断接口返回同一张表，避免文档与实现各说各话。
/// 规则级 Shelved 是正交修饰位：Shelve/Unshelve/ShelveExpire 不改变 Unack/Acked 基础状态。
/// </summary>
public static class AlarmStateMachine
{
    private const string Same = "不变";

    public static IReadOnlyList<AlarmTransitionRow> Table { get; } =
    [
        new("alarm", AlarmLifecycleEvent.Raise, "Normal", "Unack", "新建活动报警：写 raise 活动并外发（受暂挂/抑制/抖动标志约束）"),
        new("alarm", AlarmLifecycleEvent.Raise, "RtnUnack", "Unack", "上一段恢复未确认保留为独立历史，新建活动报警"),
        new("alarm", AlarmLifecycleEvent.Raise, "Unack", "Unack", "重复触发：复用未结束事件，不重复建事件（边沿重放/主备接管保护）", false, AlreadyActiveCode),
        new("alarm", AlarmLifecycleEvent.Raise, "Acked", "Acked", "重复触发：复用未结束事件，不重复建事件（边沿重放/主备接管保护）", false, AlreadyActiveCode),
        new("alarm", AlarmLifecycleEvent.Recover, "Unack", "RtnUnack", "写 EndTs/EndReason，解除洪水抑制，写 recover 活动；保持未确认"),
        new("alarm", AlarmLifecycleEvent.Recover, "Acked", "Normal", "写 EndTs/EndReason，解除洪水抑制，写 recover 活动；已确认过直接正常"),
        new("alarm", AlarmLifecycleEvent.Recover, "RtnUnack", "RtnUnack", "无活动报警：幂等忽略", false, "alarm.not_active"),
        new("alarm", AlarmLifecycleEvent.Recover, "Normal", "Normal", "无活动报警：幂等忽略", false, "alarm.not_active"),
        new("alarm", AlarmLifecycleEvent.Ack, "Unack", "Acked", "写首次确认人/时间，写 ack 活动并外发，停止声光"),
        new("alarm", AlarmLifecycleEvent.Ack, "RtnUnack", "Normal", "写首次确认人/时间，写 ack 活动并外发，关闭恢复未确认"),
        new("alarm", AlarmLifecycleEvent.Ack, "Acked", "Acked", "不改首次确认人/时间；有备注时追加 comment"),
        new("alarm", AlarmLifecycleEvent.Ack, "Normal", "Normal", "已恢复且已确认；有备注时追加 comment"),
        new("alarm", AlarmLifecycleEvent.Shelve, "Unack", "Unack", "规则级暂挂：活动报警标记 Shelved 并静默，写 shelve 活动"),
        new("alarm", AlarmLifecycleEvent.Shelve, "Acked", "Acked", "规则级暂挂：活动报警标记 Shelved 并静默，写 shelve 活动"),
        new("alarm", AlarmLifecycleEvent.Shelve, "RtnUnack", "RtnUnack", "暂挂规则；已恢复事件状态不变"),
        new("alarm", AlarmLifecycleEvent.Shelve, "Normal", "Normal", "暂挂规则；已结束事件状态不变"),
        new("alarm", AlarmLifecycleEvent.Unshelve, "Unack", "Unack", "清除 Shelved；仍活动且未确认则重新发声（写 unshelve 活动）"),
        new("alarm", AlarmLifecycleEvent.Unshelve, "Acked", "Acked", "清除 Shelved；已确认报警不重复发声"),
        new("alarm", AlarmLifecycleEvent.Unshelve, "RtnUnack", "RtnUnack", "清除 Shelved（事件已恢复）"),
        new("alarm", AlarmLifecycleEvent.Unshelve, "Normal", "Normal", "清除 Shelved（事件已结束）"),
        new("alarm", AlarmLifecycleEvent.ShelveExpire, "Unack", "Unack", "到期自动解除暂挂：清除 Shelved 并重新外发（备注：暂挂到期自动解除）"),
        new("alarm", AlarmLifecycleEvent.ShelveExpire, "Acked", "Acked", "到期自动解除暂挂：清除 Shelved，不重复发声"),
        new("alarm", AlarmLifecycleEvent.ShelveExpire, "RtnUnack", "RtnUnack", "到期自动解除暂挂（事件已恢复）"),
        new("alarm", AlarmLifecycleEvent.ShelveExpire, "Normal", "Normal", "到期自动解除暂挂（事件已结束）"),
        new("alarm", AlarmLifecycleEvent.OutOfService, "Unack", "RtnUnack", "规则停用：EndReason=停用：原因，结束活动事件并停止评估与新建"),
        new("alarm", AlarmLifecycleEvent.OutOfService, "Acked", "Normal", "规则停用：EndReason=停用：原因，结束活动事件并停止评估与新建"),
        new("alarm", AlarmLifecycleEvent.OutOfService, "RtnUnack", "RtnUnack", "规则停用：停止评估，不再产生新报警"),
        new("alarm", AlarmLifecycleEvent.OutOfService, "Normal", "Normal", "规则停用：停止评估，不再产生新报警"),
        new("alarm", AlarmLifecycleEvent.ReturnToService, "任意", "不变", "规则恢复投运：下一拍按当前缓存重评，条件仍成立则新建报警"),
        new("engine", AlarmLifecycleEvent.EnterStandby, "Active", "Standby", "主机→备机：停止判定/写库/定时，排空唤醒队列，边沿游标追平，未结缺口交接管方"),
        new("engine", AlarmLifecycleEvent.EnterStandby, "Standby", "Standby", "拒绝：已是备机", false, "alarm.engine.already_standby"),
        new("engine", AlarmLifecycleEvent.BecomeActive, "Standby", "Active", "备机→主机：恢复未结束报警与暂挂，关闭上一任未结缺口，缓存重评，游标定位最新不重放备机历史"),
        new("engine", AlarmLifecycleEvent.BecomeActive, "Active", "Active", "拒绝：已是主机", false, "alarm.engine.already_active"),
        new("engine", AlarmLifecycleEvent.Restart, "任意", "按角色恢复", "进程重启：从运行库恢复未结束事件与任务，洪水抑制不跨重启保留，陈旧暂挂到期自动解除，复用未结束事件不重复 raise")
    ];

    // 统一 9 态完整转换表（由 DecideStatus 机械生成，保证状态机文档与实现单一来源）。
    public static IReadOnlyList<AlarmTransitionRow> UnifiedTable { get; } = BuildUnifiedTable();

    public const string NameValue = "alarm";
    public const string StaleEventCode = "alarm.stale_event";
    public const string AlreadyActiveCode = "alarm.already_active";
    public const string AlreadyAcknowledgedCode = "alarm.already_acknowledged";
    public const string NotActiveCode = "alarm.not_active";
    public const string EscalationBlockedCode = "alarm.escalation_blocked";
    public const string NotCloseReadyCode = "alarm.not_close_ready";
    public const string OutOfServiceCode = "alarm.out_of_service";
    public static IReadOnlyList<string> States { get; } = Enum.GetNames<AlarmLifecycleState>()
        .Concat(Enum.GetNames<AlarmEngineMode>())
        .Concat(Enum.GetNames<AlarmStatus>()).Distinct().ToList();
    public static IReadOnlyList<string> Events { get; } = Enum.GetNames<AlarmLifecycleEvent>();
    public static IReadOnlyList<StateMachineTransitionRow> Transitions => Table
        .Concat(UnifiedTable)
        .Select(row => new StateMachineTransitionRow(NameValue, row.Scope, row.Event.ToString(), row.From, row.To, row.Effect,
            row.Allowed, row.RejectCode))
        .ToList();
    public static IReadOnlyList<StateMachineRejectReason> Rejects { get; } =
    [
        new(AlreadyActiveCode, "复用既有未结束事件，不重复创建"),
        new(StaleEventCode, "乱序旧边沿已忽略，报警状态不回退"),
        new("alarm.not_active", "无活动报警：幂等忽略"),
        new("alarm.wrong_scope", "引擎事件不适用于单个报警生命周期"),
        new("alarm.engine.already_standby", "已是备机"),
        new("alarm.engine.already_active", "已是主机"),
        new("alarm.unsupported_event", "不支持的角色事件"),
        new(AlreadyAcknowledgedCode, "报警已确认，不再升级"),
        new(EscalationBlockedCode, "暂挂/抑制中的报警不参与升级"),
        new(NotCloseReadyCode, "报警尚未确认或尚未恢复，不能直接关闭归档"),
        new(OutOfServiceCode, "报警规则已停用")
    ];

    /// <summary>
    /// 统一状态推导（与事件字段单一来源）：
    /// 活动期间按 Shelved > Suppressed > Acknowledged > Escalated > Active 优先级投影；
    /// 已恢复（EndTs 非空）后未确认按 OutOfService/Returned 区分，确认后 Closed。
    /// </summary>
    public static AlarmStatus StatusOf(AlarmEvent alarm)
    {
        if (alarm.EndTs is null)
        {
            if (alarm.Shelved) return AlarmStatus.Shelved;
            if (alarm.Suppressed) return AlarmStatus.Suppressed;
            if (alarm.AckTs is not null) return AlarmStatus.Acknowledged;
            if (alarm.Escalated) return AlarmStatus.Escalated;
            return AlarmStatus.Active;
        }
        if (alarm.AckTs is not null) return AlarmStatus.Closed;
        return alarm.OutOfService ? AlarmStatus.OutOfService : AlarmStatus.Returned;
    }

    /// <summary>
    /// 统一状态转换判定：acknowledged/recovered 上下文用于处理 Shelved/Suppressed 解除后回到
    /// Acknowledged 还是 Active、Shelved 恢复时进入 Returned 还是 Closed。
    /// </summary>
    public static AlarmStatusDecision DecideStatus(AlarmStatus from, AlarmLifecycleEvent evt, bool acknowledged = false, bool recovered = false)
    {
        var ackState = acknowledged ? AlarmStatus.Acknowledged : (recovered ? AlarmStatus.Returned : AlarmStatus.Active);
        switch (evt)
        {
            case AlarmLifecycleEvent.Raise:
                return from is AlarmStatus.Normal or AlarmStatus.Closed or AlarmStatus.Returned
                    ? new(true, from, AlarmStatus.Active, from == AlarmStatus.Returned ? "上一段恢复未确认保留为历史，新建活动报警" : "新建活动报警")
                    : new(false, from, from, "复用既有未结束报警，不重复创建", "already-active", AlreadyActiveCode);
            case AlarmLifecycleEvent.Ack:
                return from switch
                {
                    AlarmStatus.Active or AlarmStatus.Escalated => new(true, from, AlarmStatus.Acknowledged, "写首次确认人/时间/处理说明，停止声光并外发 ack"),
                    AlarmStatus.Returned or AlarmStatus.OutOfService => new(true, from, AlarmStatus.Closed, "确认恢复/停用未确认报警，关闭归档"),
                    AlarmStatus.Shelved => new(true, from, from, "记录确认人/时间，保持暂挂状态，解除暂挂后按已确认处理"),
                    AlarmStatus.Suppressed => new(true, from, from, "记录确认人/时间，保持抑制状态"),
                    AlarmStatus.Acknowledged or AlarmStatus.Closed => new(true, from, from, "已确认：仅追加处理备注，不改首次确认人/时间"),
                    _ => new(true, from, from, "无活动报警：仅追加备注")
                };
            case AlarmLifecycleEvent.Recover:
                return from switch
                {
                    AlarmStatus.Active or AlarmStatus.Escalated or AlarmStatus.Suppressed => new(true, from, AlarmStatus.Returned, "写 EndTs/EndReason，保持恢复未确认（Returned）"),
                    AlarmStatus.Acknowledged => new(true, from, AlarmStatus.Closed, "写 EndTs/EndReason，已确认直接关闭归档（Closed）"),
                    AlarmStatus.Shelved => new(true, from, acknowledged ? AlarmStatus.Closed : AlarmStatus.Returned, "暂挂期间恢复：清除活动标记，按确认状态进入 Closed/Returned"),
                    AlarmStatus.OutOfService => new(false, from, from, "停用结束的报警不再恢复", "not-active", NotActiveCode),
                    _ => new(false, from, from, "无活动报警：幂等忽略", "not-active", NotActiveCode)
                };
            case AlarmLifecycleEvent.Shelve:
                return from is AlarmStatus.Active or AlarmStatus.Acknowledged or AlarmStatus.Escalated or AlarmStatus.Suppressed or AlarmStatus.Shelved
                    ? new(true, from, AlarmStatus.Shelved, "规则级暂挂：标记 Shelved 并静默声光/外发")
                    : new(false, from, from, "已恢复/关闭/停用的报警不可暂挂", "not-active", NotActiveCode);
            case AlarmLifecycleEvent.Unshelve:
            case AlarmLifecycleEvent.ShelveExpire:
                return from == AlarmStatus.Shelved
                    ? new(true, from, ackState, evt == AlarmLifecycleEvent.ShelveExpire
                        ? "暂挂到期自动解除：清除 Shelved，按确认状态恢复 Active/Acknowledged/Returned/Closed"
                        : "解除暂挂：清除 Shelved，按确认状态恢复 Active/Acknowledged/Returned/Closed")
                    : new(true, from, from, "未处于暂挂：幂等忽略");
            case AlarmLifecycleEvent.Suppress:
                return from switch
                {
                    AlarmStatus.Active or AlarmStatus.Acknowledged or AlarmStatus.Escalated or AlarmStatus.Suppressed =>
                        new(true, from, AlarmStatus.Suppressed, "标记 Suppressed 并静默声光/外发，记录抑制来源与原因"),
                    AlarmStatus.Shelved => new(true, from, AlarmStatus.Shelved, "标记抑制但保持 Shelved 优先显示"),
                    _ => new(false, from, from, "已恢复/关闭/停用的报警不可抑制", "not-active", NotActiveCode)
                };
            case AlarmLifecycleEvent.Unsuppress:
                return from == AlarmStatus.Suppressed
                    ? new(true, from, ackState, "解除抑制：清除 Suppressed，按确认状态恢复 Active/Acknowledged/Returned/Closed")
                    : new(true, from, from, "未处于抑制或暂挂：幂等忽略");
            case AlarmLifecycleEvent.Escalate:
                return from switch
                {
                    AlarmStatus.Active => new(true, from, AlarmStatus.Escalated, "未确认超时或人工升级：标记 Escalated 并记录升级活动"),
                    AlarmStatus.Escalated => new(true, from, from, "再次升级：累加升级次数"),
                    AlarmStatus.Acknowledged => new(false, from, from, "报警已确认，不再升级", "already-acknowledged", AlreadyAcknowledgedCode),
                    AlarmStatus.Shelved or AlarmStatus.Suppressed => new(false, from, from, "暂挂/抑制中的报警不参与升级", "escalation-blocked", EscalationBlockedCode),
                    _ => new(false, from, from, "无活动报警：不可升级", "not-active", NotActiveCode)
                };
            case AlarmLifecycleEvent.OutOfService:
                return from switch
                {
                    AlarmStatus.Normal => new(true, from, from, "规则停用：停止评估，不再产生新报警"),
                    AlarmStatus.OutOfService => new(true, from, from, "规则保持停用"),
                    AlarmStatus.Closed => new(false, from, from, "已关闭报警保持历史", "not-active", NotActiveCode),
                    _ => new(true, from, AlarmStatus.OutOfService, "规则停用：结束活动报警并标记 OutOfService")
                };
            case AlarmLifecycleEvent.ReturnToService:
                return from == AlarmStatus.OutOfService
                    ? new(true, from, AlarmStatus.Normal, "规则恢复投运：已停用事件保留历史，下一拍按当前条件重评，条件成立时新建报警")
                    : new(true, from, from, "规则恢复投运：下一拍按当前缓存重评");
            case AlarmLifecycleEvent.Close:
                return from switch
                {
                    AlarmStatus.Acknowledged => new(true, from, AlarmStatus.Closed, "已确认且已恢复的报警关闭归档"),
                    AlarmStatus.Closed => new(true, from, from, "已关闭：幂等忽略"),
                    _ => new(false, from, from, "报警尚未确认或尚未恢复，不能直接关闭归档", "not-close-ready", NotCloseReadyCode)
                };
            default:
                return new(false, from, from, "引擎事件不适用于单个报警统一状态", "wrong-scope", "alarm.wrong_scope");
        }
    }

    public static AlarmStatusDecision DecideStatus(AlarmEvent alarm, AlarmLifecycleEvent evt) =>
        DecideStatus(StatusOf(alarm), evt, alarm.AckTs is not null, alarm.EndTs is not null);

    private static IReadOnlyList<AlarmTransitionRow> BuildUnifiedTable()
    {
        var rows = new List<AlarmTransitionRow>();
        foreach (var state in Enum.GetValues<AlarmStatus>())
        {
            foreach (var evt in Enum.GetValues<AlarmLifecycleEvent>())
            {
                var decision = DecideStatus(state, evt);
                rows.Add(new AlarmTransitionRow("alarm-unified", evt, state.ToString(), decision.To.ToString(),
                    decision.Effect, decision.Allowed, decision.RejectCode));
            }
        }
        return rows;
    }

    public static AlarmLifecycleState LifecycleOf(AlarmEvent alarm) => alarm.EndTs is null
        ? alarm.AckTs is null ? AlarmLifecycleState.Unack : AlarmLifecycleState.Acked
        : alarm.AckTs is null ? AlarmLifecycleState.RtnUnack : AlarmLifecycleState.Normal;

    public static AlarmStateDecision Decide(AlarmLifecycleState from, AlarmLifecycleEvent evt)
    {
        switch (evt)
        {
            case AlarmLifecycleEvent.Raise:
                return from is AlarmLifecycleState.Normal or AlarmLifecycleState.RtnUnack
                    ? new(true, from, AlarmLifecycleState.Unack, "新建活动报警")
                    : new(false, from, from, "复用既有未结束事件，不重复创建", "already-active", "alarm.already_active");
            case AlarmLifecycleEvent.Recover:
                return from switch
                {
                    AlarmLifecycleState.Unack => new(true, from, AlarmLifecycleState.RtnUnack, "写 EndTs/EndReason，保持未确认（RTN 未确认）"),
                    AlarmLifecycleState.Acked => new(true, from, AlarmLifecycleState.Normal, "写 EndTs/EndReason，已确认直接正常"),
                    _ => new(false, from, from, "无活动报警：幂等忽略", "not-active", "alarm.not_active")
                };
            case AlarmLifecycleEvent.Ack:
                return from switch
                {
                    AlarmLifecycleState.Unack => new(true, from, AlarmLifecycleState.Acked, "首次确认：写确认人/时间并外发 ack"),
                    AlarmLifecycleState.RtnUnack => new(true, from, AlarmLifecycleState.Normal, "首次确认：关闭恢复未确认并外发 ack"),
                    AlarmLifecycleState.Acked => new(true, from, from, "已确认：仅可追加备注"),
                    _ => new(true, from, from, "已恢复且已确认：仅可追加备注")
                };
            case AlarmLifecycleEvent.Shelve:
            case AlarmLifecycleEvent.Unshelve:
            case AlarmLifecycleEvent.ShelveExpire:
                return new(true, from, from, evt switch
                {
                    AlarmLifecycleEvent.Shelve => "规则级暂挂：活动报警标记 Shelved 并静默",
                    AlarmLifecycleEvent.ShelveExpire => "暂挂到期自动解除：清除 Shelved，活动且未确认报警重新外发",
                    _ => "解除暂挂：清除 Shelved，活动且未确认报警重新外发"
                });
            case AlarmLifecycleEvent.OutOfService:
                return from switch
                {
                    AlarmLifecycleState.Unack => new(true, from, AlarmLifecycleState.RtnUnack, "规则停用：结束活动报警（停用：原因），保持未确认"),
                    AlarmLifecycleState.Acked => new(true, from, AlarmLifecycleState.Normal, "规则停用：结束活动报警（停用：原因），已确认直接正常"),
                    _ => new(true, from, from, "规则停用：停止评估，不再产生新报警")
                };
            case AlarmLifecycleEvent.ReturnToService:
                return new(true, from, from, "规则恢复投运：下一拍按当前缓存重评");
            default:
                return new(false, from, from, "引擎事件不适用于单个报警生命周期", "wrong-scope", "alarm.wrong_scope");
        }
    }

    public static AlarmModeDecision DecideMode(AlarmEngineMode from, AlarmLifecycleEvent evt) => evt switch
    {
        AlarmLifecycleEvent.EnterStandby => from == AlarmEngineMode.Active
            ? new(true, from, AlarmEngineMode.Standby, "停止判定/写库/定时，排空唤醒队列，边沿游标追平")
            : new(false, from, from, "拒绝：已是备机", "already-standby", "alarm.engine.already_standby"),
        AlarmLifecycleEvent.BecomeActive => from == AlarmEngineMode.Standby
            ? new(true, from, AlarmEngineMode.Active, "恢复未结束报警与暂挂，关闭上一任未结缺口，缓存重评，边沿游标定位最新")
            : new(false, from, from, "拒绝：已是主机", "already-active", "alarm.engine.already_active"),
        AlarmLifecycleEvent.Restart => new(true, from, from, "从运行库恢复未结束报警；洪水抑制不跨重启保留；陈旧暂挂到期自动解除"),
        _ => new(false, from, from, "不支持的角色事件", "unsupported-event", "alarm.unsupported_event")
    };
}
