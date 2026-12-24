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

    public const string NameValue = "alarm";
    public const string StaleEventCode = "alarm.stale_event";
    public const string AlreadyActiveCode = "alarm.already_active";
    public static IReadOnlyList<string> States { get; } = Enum.GetNames<AlarmLifecycleState>()
        .Concat(Enum.GetNames<AlarmEngineMode>()).Distinct().ToList();
    public static IReadOnlyList<string> Events { get; } = Enum.GetNames<AlarmLifecycleEvent>();
    public static IReadOnlyList<StateMachineTransitionRow> Transitions => Table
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
        new("alarm.unsupported_event", "不支持的角色事件")
    ];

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
