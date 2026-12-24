namespace Scada.Core.Models;

/// <summary>
/// 设备与采集的统一状态（评审项 05）。采集任务、本机诊断、网关代采设备与主备切换后的设备
/// 都只使用这一套状态表达，页面不再各自从 online/error 拼出不同的“在线/离线/故障/降级”。
/// </summary>
public enum DeviceState
{
    /// <summary>已创建（启用且有测点），采集任务尚未启动。</summary>
    Created,
    /// <summary>正在建立连接（首次连接或退避后的下一次连接尝试）。</summary>
    Connecting,
    /// <summary>连接已建立且最近一次采集全部测点质量正常。</summary>
    Connected,
    /// <summary>连接正常但存在质量异常测点，或被自适应降速隔离。</summary>
    Degraded,
    /// <summary>连接失败或采集中断，正在按退避自动重连。</summary>
    Disconnected,
    /// <summary>连接已恢复、任务重建、手动重连、路径切换或主备接管后，等待首次采集确认。</summary>
    Recovering,
    /// <summary>设备停用、无测点、本机停采（备机）或采集已交给网关。</summary>
    Disabled,
    /// <summary>配置/驱动启动失败、采集日志不可写等需要处理的故障；不会假装在线。</summary>
    Faulted
}

/// <summary>设备状态机的显式事件。每次状态变化都由一个事件触发，并随记录写入触发原因。</summary>
public enum DeviceStateEvent
{
    StartConnect,
    ConnectSucceeded,
    ConnectFailed,
    PollSucceeded,
    PollDegraded,
    PollFailed,
    BeginRecovery,
    Disable,
    Fault,
    Recover
}

/// <summary>状态转换表的一行：事件、起始状态、目标状态与效果说明。诊断接口与文档共用这张表。</summary>
public sealed record DeviceTransitionRow(DeviceStateEvent Event, string From, DeviceState To, string Effect,
    bool Allowed = true, string? RejectCode = null);

public sealed record DeviceStateDecision(
    bool Allowed,
    DeviceState From,
    DeviceState To,
    string Effect,
    string? RejectReason = null,
    string? RejectCode = null)
{
    public bool StateChanged => From != To;
}

/// <summary>
/// 一次设备状态变更的完整记录：触发原因、前一状态、当前状态、发生时间、相关错误、自动恢复动作、操作者。
/// 采集器、网关与当前节点都写入同一种记录，供设备详情、审计与故障复盘查询。
/// </summary>
public sealed record DeviceStateChange(
    int DeviceId,
    string DeviceName,
    string Source,
    string Trigger,
    string Reason,
    DeviceState PreviousState,
    DeviceState CurrentState,
    long OccurredTs,
    string? Error = null,
    string? RecoveryAction = null,
    string Operator = "system",
    long Id = 0,
    string? CorrelationId = null);

/// <summary>统一设备状态机：九态转换表 + 判定。运行时代码只通过 <see cref="DeviceStateTracker"/> 应用事件。</summary>
public static class DeviceStateMachine
{
    public const string NameValue = "device-connection";
    public const string InvalidTransitionCode = "device.invalid_transition";
    public const string StaleEventCode = "device.stale_event";
    public const string DuplicateEventCode = "device.duplicate_event";
    public const string UnknownEventCode = "device.unknown_event";

    public static IReadOnlyList<string> States { get; } = Enum.GetNames<DeviceState>();
    public static IReadOnlyList<string> Events { get; } = Enum.GetNames<DeviceStateEvent>();
    public static IReadOnlyList<StateMachineTransitionRow> Transitions => Table
        .Select(row => new StateMachineTransitionRow(NameValue, "device", row.Event.ToString(), row.From, row.To.ToString(), row.Effect,
            row.Allowed, row.RejectCode))
        .ToList();
    public static IReadOnlyList<StateMachineRejectReason> Rejects { get; } =
    [
        new(InvalidTransitionCode, "当前状态不接受该设备事件"),
        new(StaleEventCode, "乱序旧事件已忽略，状态不回退"),
        new(DuplicateEventCode, "重复事件已忽略，状态不变"),
        new(UnknownEventCode, "未知设备状态事件"),
        new("device.standby", "当前节点处于备机，不能执行设备操作"),
        new("device.disabled", "设备已停用，需先启用"),
        new("device.faulted", "设备处于故障状态，需先处理故障"),
        new("device.start_connect.rejected", "当前状态不接受开始连接事件"),
        new("device.connect_succeeded.rejected", "当前状态不接受连接成功事件"),
        new("device.connect_failed.rejected", "当前状态不接受连接失败事件"),
        new("device.poll_succeeded.rejected", "当前状态不接受读取成功事件"),
        new("device.poll_degraded.rejected", "当前状态不接受读取降级事件"),
        new("device.poll_failed.rejected", "当前状态不接受读取失败事件"),
        new("device.begin_recovery.rejected", "当前状态不接受恢复事件"),
        new("device.disable.rejected", "当前状态不能停用"),
        new("device.fault.rejected", "当前状态不能标记故障"),
        new("device.recover.rejected", "当前状态无需故障恢复")
    ];

    public static IReadOnlyList<DeviceTransitionRow> Table { get; } =
    [
        new(DeviceStateEvent.StartConnect, "Created", DeviceState.Connecting, "采集任务启动，开始建立连接"),
        new(DeviceStateEvent.StartConnect, "Disabled", DeviceState.Connecting, "设备重新启用或本机恢复采集，开始建立连接"),
        new(DeviceStateEvent.StartConnect, "Faulted", DeviceState.Connecting, "故障处理后重新尝试连接"),
        new(DeviceStateEvent.StartConnect, "Disconnected", DeviceState.Connecting, "退避期满，开始下一次连接尝试"),
        new(DeviceStateEvent.StartConnect, "Recovering", DeviceState.Connecting, "恢复阶段开始建立连接"),
        new(DeviceStateEvent.StartConnect, "Connecting", DeviceState.Connecting, "同一轮连接尝试中重复上报：幂等忽略"),

        new(DeviceStateEvent.ConnectSucceeded, "Connecting", DeviceState.Recovering, "连接已建立，等待首次读取确认"),
        new(DeviceStateEvent.ConnectSucceeded, "Disconnected", DeviceState.Recovering, "重连成功，等待首次读取确认"),
        new(DeviceStateEvent.ConnectSucceeded, "Recovering", DeviceState.Recovering, "恢复阶段再次确认连接：幂等忽略"),

        new(DeviceStateEvent.ConnectFailed, "Created", DeviceState.Disconnected, "首次连接失败或网关尚未连接"),
        new(DeviceStateEvent.ConnectFailed, "Connecting", DeviceState.Disconnected, "连接失败，按退避自动重试"),
        new(DeviceStateEvent.ConnectFailed, "Recovering", DeviceState.Disconnected, "恢复期间连接失败，回到断线重试"),
        new(DeviceStateEvent.ConnectFailed, "Connected", DeviceState.Disconnected, "连接中断"),
        new(DeviceStateEvent.ConnectFailed, "Degraded", DeviceState.Disconnected, "连接中断"),
        new(DeviceStateEvent.ConnectFailed, "Disconnected", DeviceState.Disconnected, "仍处于断线：幂等忽略，不重复记录状态切换"),

        new(DeviceStateEvent.PollSucceeded, "Connecting", DeviceState.Connected, "首次读取成功，全部测点质量正常"),
        new(DeviceStateEvent.PollSucceeded, "Recovering", DeviceState.Connected, "恢复确认成功，采集恢复正常"),
        new(DeviceStateEvent.PollSucceeded, "Connected", DeviceState.Connected, "持续正常：幂等忽略"),
        new(DeviceStateEvent.PollSucceeded, "Degraded", DeviceState.Connected, "异常测点全部恢复，回到正常"),
        new(DeviceStateEvent.PollSucceeded, "Disconnected", DeviceState.Connected, "读取已成功，连接与采集恢复正常"),

        new(DeviceStateEvent.PollDegraded, "Connecting", DeviceState.Degraded, "连接正常但部分测点质量异常"),
        new(DeviceStateEvent.PollDegraded, "Recovering", DeviceState.Degraded, "恢复读取成功但部分测点仍异常"),
        new(DeviceStateEvent.PollDegraded, "Connected", DeviceState.Degraded, "出现质量异常测点"),
        new(DeviceStateEvent.PollDegraded, "Degraded", DeviceState.Degraded, "仍处于降级：幂等忽略，不重复记录状态切换"),
        new(DeviceStateEvent.PollDegraded, "Disconnected", DeviceState.Degraded, "读取已成功但部分测点质量异常"),

        new(DeviceStateEvent.PollFailed, "Connecting", DeviceState.Disconnected, "读取失败，断开并按退避重连"),
        new(DeviceStateEvent.PollFailed, "Recovering", DeviceState.Disconnected, "恢复确认读取失败，回到断线重试"),
        new(DeviceStateEvent.PollFailed, "Connected", DeviceState.Disconnected, "采集中断，按退避自动重连"),
        new(DeviceStateEvent.PollFailed, "Degraded", DeviceState.Disconnected, "采集中断，按退避自动重连"),
        new(DeviceStateEvent.PollFailed, "Disconnected", DeviceState.Disconnected, "仍处于断线：幂等忽略，不重复记录状态切换"),

        new(DeviceStateEvent.BeginRecovery, "Created", DeviceState.Recovering, "采集任务重建，等待恢复采集"),
        new(DeviceStateEvent.BeginRecovery, "Connecting", DeviceState.Recovering, "重新建立连接（手动重连/任务重建/路径切换/主备接管）"),
        new(DeviceStateEvent.BeginRecovery, "Connected", DeviceState.Recovering, "手动重连/任务重建/路径切换/主备接管，等待恢复确认"),
        new(DeviceStateEvent.BeginRecovery, "Degraded", DeviceState.Recovering, "手动重连/任务重建/路径切换/主备接管，等待恢复确认"),
        new(DeviceStateEvent.BeginRecovery, "Disconnected", DeviceState.Recovering, "手动重连/路径切换/任务重建，提前结束退避等待恢复"),
        new(DeviceStateEvent.BeginRecovery, "Faulted", DeviceState.Recovering, "故障排除后手动重连，进入恢复确认"),
        new(DeviceStateEvent.BeginRecovery, "Recovering", DeviceState.Recovering, "已在恢复中：幂等忽略"),
        new(DeviceStateEvent.BeginRecovery, "Disabled", DeviceState.Disabled, "拒绝：设备已停用，需先启用", false, "device.begin_recovery.rejected"),

        new(DeviceStateEvent.Disable, "任意", DeviceState.Disabled, "设备停用、无测点、本机停采（备机）或采集路径切到网关"),
        new(DeviceStateEvent.Fault, "任意", DeviceState.Faulted, "启动失败、任务异常停止或采集日志不可写，需人工处理"),
        new(DeviceStateEvent.Recover, "Faulted", DeviceState.Recovering, "故障解除（如采集日志恢复），等待采集确认"),
        new(DeviceStateEvent.Recover, "Disabled", DeviceState.Recovering, "停用解除，等待采集确认"),
        new(DeviceStateEvent.Recover, "Disconnected", DeviceState.Recovering, "准备重连，等待采集确认")
    ];

    public static DeviceStateDecision Decide(DeviceState from, DeviceStateEvent evt)
    {
        (DeviceState? To, string? Reject) decision = evt switch
        {
            DeviceStateEvent.StartConnect => from is DeviceState.Created or DeviceState.Disabled or DeviceState.Faulted or DeviceState.Disconnected or DeviceState.Recovering or DeviceState.Connecting
                ? (DeviceState.Connecting, null) : (null, "当前状态无需开始连接"),
            DeviceStateEvent.ConnectSucceeded => from is DeviceState.Connecting or DeviceState.Disconnected or DeviceState.Recovering
                ? (DeviceState.Recovering, null) : (null, "当前状态不接受连接成功事件"),
            DeviceStateEvent.ConnectFailed => from is DeviceState.Created or DeviceState.Connecting or DeviceState.Recovering or DeviceState.Connected or DeviceState.Degraded or DeviceState.Disconnected
                ? (DeviceState.Disconnected, null) : (null, "当前状态不接受连接失败事件"),
            DeviceStateEvent.PollSucceeded => from is DeviceState.Connecting or DeviceState.Recovering or DeviceState.Connected or DeviceState.Degraded or DeviceState.Disconnected
                ? (DeviceState.Connected, null) : (null, "当前状态不接受读取成功事件"),
            DeviceStateEvent.PollDegraded => from is DeviceState.Connecting or DeviceState.Recovering or DeviceState.Connected or DeviceState.Degraded or DeviceState.Disconnected
                ? (DeviceState.Degraded, null) : (null, "当前状态不接受读取成功事件"),
            DeviceStateEvent.PollFailed => from is DeviceState.Connecting or DeviceState.Recovering or DeviceState.Connected or DeviceState.Degraded or DeviceState.Disconnected
                ? (DeviceState.Disconnected, null) : (null, "当前状态不接受读取失败事件"),
            DeviceStateEvent.BeginRecovery => from is DeviceState.Created or DeviceState.Connecting or DeviceState.Connected or DeviceState.Degraded or DeviceState.Disconnected or DeviceState.Faulted or DeviceState.Recovering
                ? (DeviceState.Recovering, null) : (null, "设备已停用，需先启用后才能重连"),
            DeviceStateEvent.Disable => (DeviceState.Disabled, null),
            DeviceStateEvent.Fault => (DeviceState.Faulted, null),
            DeviceStateEvent.Recover => from is DeviceState.Faulted or DeviceState.Disabled or DeviceState.Disconnected
                ? (DeviceState.Recovering, null) : (null, "当前状态无需故障恢复"),
            _ => (null, "未知设备状态事件")
        };
        if (decision.To is not { } to)
            return new(false, from, from, "拒绝的状态事件", decision.Reject, RejectCodeFor(evt));
        var effect = to == from ? "状态不变（幂等）" : Describe(evt, from, to);
        return new(true, from, to, effect);
    }

    private static string RejectCodeFor(DeviceStateEvent evt) => evt switch
    {
        DeviceStateEvent.StartConnect => "device.start_connect.rejected",
        DeviceStateEvent.ConnectSucceeded => "device.connect_succeeded.rejected",
        DeviceStateEvent.ConnectFailed => "device.connect_failed.rejected",
        DeviceStateEvent.PollSucceeded => "device.poll_succeeded.rejected",
        DeviceStateEvent.PollDegraded => "device.poll_degraded.rejected",
        DeviceStateEvent.PollFailed => "device.poll_failed.rejected",
        DeviceStateEvent.BeginRecovery => "device.begin_recovery.rejected",
        DeviceStateEvent.Disable => "device.disable.rejected",
        DeviceStateEvent.Fault => "device.fault.rejected",
        DeviceStateEvent.Recover => "device.recover.rejected",
        _ => UnknownEventCode
    };

    /// <summary>为“期望到达的目标状态”挑选一个当前允许的事件，用于网关按快照归并状态等非事件驱动的场景。</summary>
    public static DeviceStateEvent? EventLeadingTo(DeviceState from, DeviceState target)
    {
        foreach (var evt in EventPriority)
        {
            var decision = Decide(from, evt);
            if (decision.Allowed && decision.To == target) return evt;
        }
        return null;
    }

    private static readonly DeviceStateEvent[] EventPriority =
    [
        DeviceStateEvent.Disable, DeviceStateEvent.Fault, DeviceStateEvent.BeginRecovery,
        DeviceStateEvent.ConnectSucceeded, DeviceStateEvent.StartConnect,
        DeviceStateEvent.PollSucceeded, DeviceStateEvent.PollDegraded,
        DeviceStateEvent.ConnectFailed, DeviceStateEvent.PollFailed, DeviceStateEvent.Recover
    ];

    public static bool IsOnline(DeviceState state) => state is DeviceState.Connected or DeviceState.Degraded;

    public static bool IsOperational(DeviceState state) => state is DeviceState.Connecting or DeviceState.Connected or DeviceState.Degraded or DeviceState.Disconnected or DeviceState.Recovering;

    /// <summary>页面与通知统一使用的中文状态名；英文界面按同一枚举自行翻译。</summary>
    public static string Label(DeviceState state) => state switch
    {
        DeviceState.Created => "已创建",
        DeviceState.Connecting => "连接中",
        DeviceState.Connected => "在线",
        DeviceState.Degraded => "降级",
        DeviceState.Disconnected => "离线",
        DeviceState.Recovering => "恢复中",
        DeviceState.Disabled => "已停用",
        DeviceState.Faulted => "故障",
        _ => state.ToString()
    };

    private static string Describe(DeviceStateEvent evt, DeviceState from, DeviceState to) => evt switch
    {
        DeviceStateEvent.StartConnect => "开始建立连接",
        DeviceStateEvent.ConnectSucceeded => "连接已建立，等待首次读取确认",
        DeviceStateEvent.ConnectFailed => "连接失败或中断，进入自动重连",
        DeviceStateEvent.PollSucceeded => "读取成功，全部测点质量正常",
        DeviceStateEvent.PollDegraded => "读取成功，但存在质量异常测点",
        DeviceStateEvent.PollFailed => "读取失败，进入自动重连",
        DeviceStateEvent.BeginRecovery => "进入恢复确认（手动重连/任务重建/路径切换/主备接管）",
        DeviceStateEvent.Disable => "停用或停采",
        DeviceStateEvent.Fault => "故障",
        DeviceStateEvent.Recover => "故障解除，进入恢复确认",
        _ => $"{from} → {to}"
    };
}

/// <summary>
/// 单设备的线程安全状态跟踪器：应用事件、只在实际发生变化时产出一条 <see cref="DeviceStateChange"/>，
/// 并通过回调交给采集引擎/状态历史服务。同状态重复上报（重连多次失败、连续正常采集）不会产生重复记录。
/// </summary>
public sealed class DeviceStateTracker
{
    private readonly object _gate = new();
    private readonly int _deviceId;
    private readonly string _deviceName;
    private readonly string _source;
    private readonly Action<DeviceStateChange>? _onChanged;
    private readonly Func<long> _clock;
    private DeviceState _state;
    private DeviceStateChange? _lastChange;
    private DeviceStateDecision? _lastRejected;
    private long _lastEventSequence;

    public DeviceStateTracker(DeviceState initial, int deviceId = 0, string deviceName = "", string source = "collector",
        Action<DeviceStateChange>? onChanged = null, Func<long>? clock = null)
    {
        _state = initial;
        _deviceId = deviceId;
        _deviceName = deviceName;
        _source = source;
        _onChanged = onChanged;
        _clock = clock ?? ScadaTime.NowMs;
    }

    public DeviceState State { get { lock (_gate) return _state; } }
    public DeviceStateChange? LastChange { get { lock (_gate) return _lastChange; } }
    public DeviceStateDecision? LastRejected { get { lock (_gate) return _lastRejected; } }

    /// <summary>应用事件；状态未变化时返回 null。被转换表拒绝的事件也返回 null，并记入 LastRejected。</summary>
    public DeviceStateChange? Apply(DeviceStateEvent evt, string trigger, string reason, string? error = null,
        string? recoveryAction = null, string? @operator = null, long? occurredTs = null,
        long? eventSequence = null, string? correlationId = null)
    {
        DeviceStateChange? change;
        lock (_gate)
        {
            if (eventSequence is long sequence && sequence > 0)
            {
                if (sequence < _lastEventSequence)
                {
                    var stale = new DeviceStateDecision(false, _state, _state, "忽略乱序旧事件，状态不回退",
                        "乱序旧事件", DeviceStateMachine.StaleEventCode);
                    _lastRejected = stale;
                    return null;
                }
                if (sequence == _lastEventSequence && _lastEventSequence > 0)
                {
                    var duplicate = new DeviceStateDecision(false, _state, _state, "重复事件已忽略，状态不变",
                        "重复事件", DeviceStateMachine.DuplicateEventCode);
                    _lastRejected = duplicate;
                    return null;
                }
                _lastEventSequence = sequence;
            }
            var decision = DeviceStateMachine.Decide(_state, evt);
            if (!decision.Allowed) { _lastRejected = decision; return null; }
            if (!decision.StateChanged) return null;
            change = new DeviceStateChange(_deviceId, _deviceName, _source, trigger, reason,
                _state, decision.To, occurredTs ?? _clock(), error, recoveryAction, string.IsNullOrWhiteSpace(@operator) ? "system" : @operator!);
            change = change with { CorrelationId = StateMachineTimestamps.CorrelationOrFallback(correlationId, null) };
            _state = decision.To;
            _lastChange = change;
        }
        try { _onChanged?.Invoke(change); }
        catch { /* 状态记录旁路失败不能影响采集循环 */ }
        return change;
    }

    public void Reset(DeviceState state)
    {
        lock (_gate) { _state = state; _lastChange = null; _lastRejected = null; _lastEventSequence = 0; }
    }
}

/// <summary>
/// 旧数据（只有 online/error 或外部构造的状态）到统一状态的映射；新运行时必须显式写入 State。
/// </summary>
public static class DeviceStateProjection
{
    public static DeviceState FromLegacy(bool online, string? error, DeviceErrorCause cause = DeviceErrorCause.None, bool enabled = true, int tagCount = 1)
    {
        if (!enabled || tagCount == 0) return DeviceState.Disabled;
        if (online) return string.IsNullOrWhiteSpace(error) ? DeviceState.Connected : DeviceState.Degraded;
        // 兼容没有显式 State 的旧快照：通信类错误归为断线，其余错误（配置/存储/未知）保留“故障”口径。
        if (!string.IsNullOrWhiteSpace(error) && cause is not (DeviceErrorCause.Communication or DeviceErrorCause.GatewayQueueFull))
            return DeviceState.Faulted;
        return DeviceState.Disconnected;
    }

    public static DeviceState Resolve(CollectorDeviceStatus status) =>
        status.State ?? FromLegacy(status.Online, status.Error, status.ErrorCause, tagCount: Math.Max(1, status.TagCount));

    public static DeviceState Resolve(CollectorDeviceDiagnostics diagnostics) => diagnostics.DeviceState;
}
