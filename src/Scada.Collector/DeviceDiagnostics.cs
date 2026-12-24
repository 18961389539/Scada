using Scada.Collector.Observability;
using Scada.Core.Acquisition;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Security;

namespace Scada.Collector;

// 采集/控制链路的四个可观测阶段：排队等待 → 传输往返 → 解码换算 → 写后回读。
internal enum CollectorStage { Queue, Transport, Decode, ReadBack }

// One tracker belongs to one worker generation. Snapshots never expose device credentials.
internal sealed class DeviceDiagnostics(Device device, IReadOnlyList<Tag> tags, ReadPlan plan, int configVersion, Action<DeviceStateChange>? onStateChanged = null)
{
    private const int StageWindow = 200;
    private readonly object _gate = new();
    // 统一设备状态机（评审项 05）：本采集任务代次内的每次状态切换都产出一条完整记录。
    private readonly DeviceStateTracker _stateTracker = new(!device.Enabled || tags.Count == 0 ? DeviceState.Disabled : DeviceState.Created,
        device.Id, device.Name, "collector", onStateChanged);
    private readonly long _startedTs = device.Enabled && tags.Count > 0 ? ScadaTime.NowMs() : 0;
    private readonly Queue<CollectorDiagnosticEvent> _events = new();
    private readonly Queue<CollectorPollSample> _samples = new();
    private readonly Queue<double>[] _stageSamples = [new(), new(), new(), new()];
    private readonly Dictionary<int, (TagValue Value, double? Raw, long? LastGood)> _points = new();
    private long _eventId, _connectAttempts, _connectFailures, _pollAttempts, _pollSuccesses, _pollFailures, _degradedPolls;
    private long _stateEventSequence;
    private long _commandsSucceeded, _commandsFailed, _commandsExpired, _commandsRejected;
    private long? _lastAttemptTs, _lastSuccessTs, _lastFailureTs, _nextRetryTs, _lastCommandTs;
    // 下标即 CollectorErrorKind；None 不计入任何分类。
    private readonly long[] _errorCounts = new long[Enum.GetValues<CollectorErrorKind>().Length];
    private CollectorErrorKind _lastErrorKind = CollectorErrorKind.None;
    private int _consecutiveFailures;
    private string _state = !device.Enabled ? "Disabled" : tags.Count == 0 ? "NoTags" : "Waiting";
    private string _operation = "Idle";
    private int? _operationTagId;
    private string? _error, _lastFailure;
    // 每个采集档位独立的实测周期/耗时/超时统计。断线、失败与存储故障会切断相邻成功样本的周期计算。
    private readonly Dictionary<int, LaneTracker> _lanes = new();
    private int _throttleFactor = 1;
    private string? _adaptiveReason;
    private int _reconnectBackoffMs;
    private long? _nextConnectTs;
    private const int LaneWindow = 60;

    private sealed class LaneTracker(int intervalMs)
    {
        public int IntervalMs { get; } = intervalMs;
        public long Successes, Failures, Timeouts;
        public readonly Queue<double> Durations = new();
        public readonly Queue<double> Intervals = new();
        private long? _lastSuccessTs;

        public void Success(long ts, double durationMs)
        {
            Successes++;
            if (_lastSuccessTs is { } previous)
            {
                var delta = ts - previous;
                if (delta > 0)
                {
                    Intervals.Enqueue(delta);
                    while (Intervals.Count > LaneWindow) Intervals.Dequeue();
                }
            }
            _lastSuccessTs = ts;
            Durations.Enqueue(double.IsFinite(durationMs) && durationMs >= 0 ? durationMs : 0);
            while (Durations.Count > LaneWindow) Durations.Dequeue();
        }

        public void Failed(CollectorErrorKind kind)
        {
            Failures++;
            if (kind == CollectorErrorKind.Timeout) Timeouts++;
            _lastSuccessTs = null;
        }

        public void BreakCycle() => _lastSuccessTs = null;

        public double ActualIntervalAvgMs()
        {
            var intervals = Intervals.ToArray();
            return intervals.Length == 0 ? 0 : intervals.Average();
        }

        public CollectorScanLaneStats Snapshot(int throttleFactor)
        {
            var intervals = Intervals.Order().ToArray();
            var durations = Durations.Order().ToArray();
            var level = AcquisitionLevelPolicy.Classify(IntervalMs);
            var factor = Math.Max(1, throttleFactor);
            var applied = Math.Min(factor, AcquisitionLevelPolicy.ThrottleCeiling(level, factor));
            return new CollectorScanLaneStats(
                IntervalMs,
                level,
                intervals.Length == 0 ? 0 : intervals.Average(),
                intervals.Length == 0 ? 0 : intervals[(int)Math.Ceiling(intervals.Length * .95) - 1],
                durations.Length == 0 ? 0 : durations.Average(),
                durations.Length == 0 ? 0 : durations[(int)Math.Ceiling(durations.Length * .95) - 1],
                Successes, Timeouts, Failures, IntervalMs * applied, applied);
        }
    }

    private LaneTracker Lane(int intervalMs) =>
        _lanes.TryGetValue(intervalMs, out var lane) ? lane : _lanes[intervalMs] = new LaneTracker(intervalMs);

    public void Connecting()
    {
        lock (_gate) { _connectAttempts++; _operation = "Connecting"; _nextRetryTs = null; Event("Info", "Connecting", "开始连接"); RecordState(DeviceStateEvent.StartConnect, "connect_start", "开始连接"); }
    }
    public void Connected()
    {
        lock (_gate) { _operation = "Idle"; Event("Info", "Connected", "连接已建立，等待读取确认"); RecordState(DeviceStateEvent.ConnectSucceeded, "connect_succeeded", "连接已建立，等待读取确认"); }
    }
    public void ConnectionFailed(string error, CollectorErrorKind kind, int retryMs)
    {
        lock (_gate) { _connectFailures++; BreakLaneCycles(); Failure(error, kind, retryMs); Event("Error", "ConnectFailed", error); RecordState(DeviceStateEvent.ConnectFailed, "connect_failed", "连接失败", Trim(error), RetryAction(retryMs)); }
    }
    public void Polling()
    {
        lock (_gate) { _pollAttempts++; _lastAttemptTs = ScadaTime.NowMs(); _operation = "Reading"; }
    }
    public void Point(TagValue value, double? raw)
    {
        lock (_gate)
        {
            var old = _points.GetValueOrDefault(value.TagId);
            _points[value.TagId] = (value, raw is double number && double.IsFinite(number) ? number : null,
                value.Quality == TagQuality.Good ? value.Ts : old.LastGood);
            if (old.Value?.Quality != value.Quality && value.Quality != TagQuality.Good)
                Event("Warning", "QualityChanged", value.Error ?? value.Quality.ToString(), value.TagId);
            else if (old.Value is not null && old.Value.Quality != TagQuality.Good && value.Quality == TagQuality.Good)
                Event("Info", "QualityRecovered", "测点质量已恢复", value.TagId);
        }
    }
    public void Polled(double durationMs, string? error, int intervalMs = 0, int effectiveIntervalMs = 0, int throttleFactor = 1)
    {
        lock (_gate)
        {
            _pollSuccesses++;
            var ts = ScadaTime.NowMs(); var good = _points.Values.Count(x => x.Value.Quality == TagQuality.Good);
            var bad = tags.Count - good; var nextState = bad == 0 ? "Online" : "Degraded";
            if (_state != nextState) Event(bad == 0 ? "Info" : "Warning", "StateChanged", bad == 0 ? "采集已恢复正常" : $"连接正常，{bad} 个测点质量异常");
            _state = nextState; _operation = "Idle"; _error = Trim(error); _consecutiveFailures = 0; _nextRetryTs = null; _lastSuccessTs = ts;
            if (bad > 0) _degradedPolls++;
            if (intervalMs > 0) Lane(intervalMs).Success(ts, durationMs);
            Sample(new(ts, durationMs, true, good, bad, Trim(error), IntervalMs: intervalMs));
            if (bad == 0) RecordState(DeviceStateEvent.PollSucceeded, "poll_ok", "采集成功，全部测点质量正常", Trim(error));
            else RecordState(DeviceStateEvent.PollDegraded, "poll_degraded", $"连接正常，{bad} 个测点质量异常", Trim(error));
        }
    }
    public void PollFailed(double durationMs, string error, CollectorErrorKind kind, int retryMs, int intervalMs = 0)
    {
        lock (_gate)
        {
            _pollFailures++;
            if (intervalMs > 0) Lane(intervalMs).Failed(kind);
            else BreakLaneCycles();
            Failure(error, kind, retryMs);
            Sample(new(ScadaTime.NowMs(), durationMs, false, 0, tags.Count, Trim(error), kind, intervalMs));
            Event("Error", "ReadFailed", error);
            RecordState(DeviceStateEvent.PollFailed, "poll_failed", "采集读取失败", Trim(error), RetryAction(retryMs));
        }
    }

    /// <summary>记录采集循环当前的自适应状态：退避期限、降速倍数与慢设备隔离原因。</summary>
    public void Adaptive(int throttleFactor, bool isolated, string? reason, int reconnectBackoffMs, long? nextConnectTs)
    {
        lock (_gate)
        {
            _throttleFactor = Math.Max(1, throttleFactor);
            _adaptiveReason = isolated ? reason : null;
            _reconnectBackoffMs = Math.Max(0, reconnectBackoffMs);
            _nextConnectTs = nextConnectTs;
        }
    }

    private void BreakLaneCycles()
    {
        foreach (var lane in _lanes.Values) lane.BreakCycle();
    }

    /// <summary>各档位实测周期/耗时/超时统计快照（供通道负载预测等轻量读取，不构造全量测点诊断）。</summary>
    public IReadOnlyList<CollectorScanLaneStats> LaneStats()
    {
        lock (_gate)
            return _lanes.Values.OrderBy(x => x.IntervalMs).Select(x => x.Snapshot(Math.Max(1, _throttleFactor))).ToList();
    }

    /// <summary>状态上报用的轻量汇总：最快已测档位的实际采集周期均值，以及设备累计超时次数。</summary>
    public (double ActualCycleMs, long TimeoutCount) CycleSummary()
    {
        lock (_gate)
        {
            var lane = _lanes.Values
                .Where(x => x.Intervals.Count > 0)
                .OrderBy(x => x.IntervalMs)
                .FirstOrDefault();
            return (lane?.ActualIntervalAvgMs() ?? 0, _errorCounts[(int)CollectorErrorKind.Timeout]);
        }
    }

    /// <summary>记录一次阶段耗时样本（毫秒），供快照计算各阶段 P95。</summary>
    public void Stage(CollectorStage stage, double durationMs)
    {
        if (!double.IsFinite(durationMs) || durationMs < 0) durationMs = 0;
        lock (_gate)
        {
            var samples = _stageSamples[(int)stage];
            samples.Enqueue(durationMs);
            while (samples.Count > StageWindow) samples.Dequeue();
        }
        CollectorMetrics.Staged(device.Protocol, stage.ToString(), durationMs);
    }

    /// <summary>按扫描周期档位汇总最近窗口的读取耗时，供通道诊断做“按扫描周期分组的实际延迟”。</summary>
    public IReadOnlyList<(int IntervalMs, double[] Durations, long Failures)> LatencyByInterval()
    {
        lock (_gate)
        {
            return _samples.Where(x => x.IntervalMs > 0)
                .GroupBy(x => x.IntervalMs)
                .OrderBy(group => group.Key)
                .Select(group => (group.Key, group.Select(x => x.DurationMs).ToArray(), (long)group.Count(x => !x.Success)))
                .ToList();
        }
    }
    public void ReconnectRequested()
    {
        lock (_gate) Event("Info", "ReconnectRequested", "管理员请求重连，将在当前采集及排队命令结束后执行");
    }
    public void Reconnecting()
    {
        lock (_gate)
        {
            BreakLaneCycles(); _state = "Waiting"; _error = null; _nextRetryTs = null; Event("Info", "Reconnecting", "执行手动重连");
            RecordState(DeviceStateEvent.BeginRecovery, "manual_reconnect", "执行手动重连", null, "重新建立连接并等待首次采集确认", "operator");
        }
    }
    public void CommandStarted(int tagId)
    {
        lock (_gate) { _operation = "Writing"; _operationTagId = tagId; _lastCommandTs = ScadaTime.NowMs(); }
    }
    public void CommandCompleted(int tagId, bool success, string message, Guid? commandId = null)
    {
        lock (_gate)
        {
            if (success) _commandsSucceeded++; else _commandsFailed++;
            _operation = "Idle"; _operationTagId = null;
            Event(success ? "Info" : "Warning", "CommandResult", message, tagId, commandId);
        }
    }
    public void CommandNotSent(int tagId, string message, bool expired = false, Guid? commandId = null)
    {
        lock (_gate) { if (expired) _commandsExpired++; else _commandsRejected++; Event("Warning", expired ? "CommandExpired" : "CommandRejected", message, tagId, commandId); }
    }
    /// <summary>
    /// 写入后的回读尚未到位：只记录只读复核事件，不改变命令编号，也不会再次下发写操作。
    /// </summary>
    public void CommandReadbackRecheck(Guid? commandId, int tagId, int attempt, double elapsedMs, int windowMs)
    {
        lock (_gate)
            Event("Info", "CommandReadbackRecheck",
                $"回读尚未到位（已等待 {elapsedMs:0}ms / 窗口 {windowMs}ms），第 {attempt} 次只读复核；命令号保持不变", tagId, commandId);
    }
    public void Stopped(string? error = null)
    {
        lock (_gate)
        {
            BreakLaneCycles(); _state = error is null ? "Stopped" : "Faulted"; _operation = "Idle"; _operationTagId = null; _error = Trim(error); _nextRetryTs = null;
            Event(error is null ? "Info" : "Error", "WorkerStopped", error ?? "采集任务已停止");
            if (error is null) RecordState(DeviceStateEvent.Disable, "worker_stopped", "采集任务已停止");
            else RecordState(DeviceStateEvent.Fault, "worker_stopped", "采集任务异常停止", Trim(error), "自动重启采集任务");
        }
    }

    /// <summary>
    /// 采集日志（网关缓冲/落盘）失败：数据没进历史，采集必须停住，但现场设备本身是好的。
    /// 状态沿用 Faulted（面板与网关都按"采集暂停"处理），事件类型单列，避免被当成通信故障排查。
    /// </summary>
    public void StorageFaulted(string error)
    {
        lock (_gate)
        {
            BreakLaneCycles(); _state = "Faulted"; _operation = "Idle"; _operationTagId = null; _error = Trim(error); _nextRetryTs = null; Event("Error", "StorageFaulted", error);
            RecordState(DeviceStateEvent.Fault, "storage_fault", "采集日志写入失败，采集暂停", Trim(error), "每 5 秒自动重试写入采集日志");
        }
    }

    public void StorageRecovered()
    {
        lock (_gate)
        {
            _error = null; Event("Info", "StorageRecovered", "采集日志已恢复，继续发布数据");
            RecordState(DeviceStateEvent.Recover, "storage_recovered", "采集日志已恢复，继续发布数据", null, "等待下一次采集确认");
        }
    }

    /// <summary>统一状态机当前状态与最近一次变更，状态上报时原样带给 /api/health 与设备列表。</summary>
    public DeviceState CurrentState => _stateTracker.State;
    public DeviceStateChange? LastStateChange => _stateTracker.LastChange;

    private void RecordState(DeviceStateEvent evt, string trigger, string reason, string? error = null, string? recoveryAction = null, string? @operator = null) =>
        _stateTracker.Apply(evt, trigger, reason, error, recoveryAction, @operator, ScadaTime.NowMs(),
            eventSequence: ++_stateEventSequence, correlationId: CorrelationContext.Current);

    private static string RetryAction(int retryMs) => retryMs > 0 ? $"自动重连（{retryMs} ms 后）" : "自动重连";

    public CollectorDeviceDiagnostics Snapshot(int pendingCommands, bool configurationPending)
    {
        lock (_gate)
        {
            var now = ScadaTime.NowMs();
            // 多档位：按最慢的有效周期判定陈旧，否则慢档测点会被持续误标超时；
            // 慢设备被自适应降速（隔离）时同步放宽陈旧阈值，避免隔离本身被误判成测点失联。
            var slowestMs = Scada.Core.Entities.ScanCadence.SlowestEffective(device, tags) * Math.Max(1, _throttleFactor);
            var staleAfter = Math.Max(3000L, Math.Max(slowestMs * 3L, slowestMs + (long)device.TimeoutMs));
            var points = tags.Select(tag =>
            {
                var found = _points.TryGetValue(tag.Id, out var point); long? age = found ? Math.Max(0, now - point.Value.Ts) : null;
                return new CollectorTagDiagnostic(tag.Id, tag.Name, Address(device, tag), tag.DataType.ToString(), point.Raw,
                    found && point.LastGood is not null ? point.Value.Value : null, found ? point.Value.Quality : null, found ? point.Value.Ts : null,
                    found ? point.Value.SourceTs : null, point.LastGood, age, age > staleAfter, found ? point.Value.Error : null);
            }).ToList();
            var quality = new CollectorQualityCounts(points.Count(x => x.Quality == TagQuality.Good), points.Count(x => x.Quality == TagQuality.Bad),
                points.Count(x => x.Quality == TagQuality.Uncertain), points.Count(x => x.Quality == TagQuality.CommFailure), points.Count(x => x.Quality is null), points.Count(x => x.Stale));
            var durations = _samples.Select(x => x.DurationMs).Order().ToArray();
            var windowP50 = Percentile(durations, .50);
            var windowP95 = Percentile(durations, .95);
            var windowP99 = Percentile(durations, .99);
            var errors = new CollectorErrorCounts(
                _errorCounts[(int)CollectorErrorKind.Timeout], _errorCounts[(int)CollectorErrorKind.Connection],
                _errorCounts[(int)CollectorErrorKind.Protocol], _errorCounts[(int)CollectorErrorKind.Authorization],
                _errorCounts[(int)CollectorErrorKind.Configuration], _errorCounts[(int)CollectorErrorKind.Io],
                _errorCounts[(int)CollectorErrorKind.Unknown]);
            var stages = new CollectorStageMetrics(
                P95(_stageSamples[(int)CollectorStage.Queue]), P95(_stageSamples[(int)CollectorStage.Transport]),
                P95(_stageSamples[(int)CollectorStage.Decode]), P95(_stageSamples[(int)CollectorStage.ReadBack]),
                _stageSamples[(int)CollectorStage.Queue].Count, _stageSamples[(int)CollectorStage.Transport].Count,
                _stageSamples[(int)CollectorStage.Decode].Count, _stageSamples[(int)CollectorStage.ReadBack].Count);
            var metrics = new CollectorDiagnosticMetrics(_connectAttempts, _connectFailures, _pollAttempts, _pollSuccesses, _pollFailures, _degradedPolls,
                _consecutiveFailures, _lastAttemptTs, _lastSuccessTs, _lastFailureTs, _nextRetryTs, _lastFailure,
                _commandsSucceeded, _commandsFailed, _commandsExpired, _commandsRejected, _lastCommandTs,
                _samples.LastOrDefault()?.DurationMs ?? 0, durations.Length == 0 ? 0 : durations.Average(), durations.LastOrDefault(),
                windowP95, durations.Length, errors, _lastErrorKind, stages, windowP50, windowP99);
            IReadOnlyList<CollectorReadGroup> groups = device.Protocol == ProtocolType.OpcUa || Scada.Core.Protocols.ProtocolCatalog.IsTextAddress(device.Protocol)
                ? plan.Tags.Chunk(100).Select((batch, i) => new CollectorReadGroup(i + 1, device.Protocol == ProtocolType.OpcUa ? "OpcNode" : "Address", null, null, batch.Length, "节点", batch.Select(x => x.Id).ToArray())).ToArray()
                : plan.Blocks.Select((block, i) => new CollectorReadGroup(i + 1, block.Area.ToString(), device.Protocol == ProtocolType.SiemensS7 && block.Area == TagArea.DataBlock ? block.DbNumber : null,
                    block.StartAddress, block.Length, device.Protocol == ProtocolType.SiemensS7 ? "字节" : block.Area is TagArea.Coil or TagArea.DiscreteInput ? "位" : "寄存器", block.Tags.Select(x => x.TagId).ToArray())).ToArray();
            var laneStats = _lanes.Values.OrderBy(x => x.IntervalMs)
                .Select(x => x.Snapshot(Math.Max(1, _throttleFactor))).ToList();
            var adaptive = new CollectorAdaptiveState(
                Math.Max(1, _throttleFactor), Math.Max(1, _throttleFactor) > 1, _adaptiveReason, _reconnectBackoffMs, _nextConnectTs);
            var stateChange = _stateTracker.LastChange;
            return new(device.Id, device.Name, device.Protocol.ToString(), Connection(device), _state, _operation, _operationTagId, _error,
                device.Enabled, configurationPending, configVersion, now, _startedTs, device.PollIntervalMs, device.TimeoutMs, staleAfter, pendingCommands,
                tags.Count, quality, metrics, groups, points, _events.Reverse().ToArray(), _samples.Reverse().ToArray(),
                CurrentErrorCause: _error is null ? DeviceErrorCause.None : DeviceErrorClassifier.Classify(_error),
                ScanLanes: laneStats, Adaptive: adaptive,
                DeviceState: _stateTracker.State, StateReason: stateChange?.Reason, StateChangedTs: stateChange?.OccurredTs,
                RecoveryAction: stateChange?.RecoveryAction, Operator: stateChange?.Operator);
        }
    }
    private void Failure(string error, CollectorErrorKind kind, int retryMs)
    {
        if (kind != CollectorErrorKind.None) { _errorCounts[(int)kind]++; _lastErrorKind = kind; }
        _state = "Offline"; _operation = "Idle"; _consecutiveFailures++; _error = _lastFailure = Trim(error);
        _lastFailureTs = ScadaTime.NowMs(); _nextRetryTs = _lastFailureTs + retryMs;
    }
    private static double P95(Queue<double> samples)
    {
        if (samples.Count == 0) return 0;
        return Percentile(samples.Order().ToArray(), .95);
    }

    private static double Percentile(double[] sorted, double percentile) =>
        sorted.Length == 0 ? 0 : sorted[Math.Clamp((int)Math.Ceiling(sorted.Length * percentile) - 1, 0, sorted.Length - 1)];
    private void Event(string level, string kind, string message, int? tagId = null, Guid? commandId = null)
    {
        _events.Enqueue(new(++_eventId, ScadaTime.NowMs(), level, kind, Trim(message)!, tagId, commandId));
        while (_events.Count > 200) _events.Dequeue();
    }
    private void Sample(CollectorPollSample sample) { _samples.Enqueue(sample); while (_samples.Count > 120) _samples.Dequeue(); }
    private static string? Trim(string? text) => text?.Length > 1000 ? text[..1000] : text;
    private static string Connection(Device device) => Scada.Core.Protocols.DeviceLink.From(device).Describe();
    private static string Address(Device device, Tag tag) => Scada.Core.Protocols.PointAddress.Display(device.Protocol, tag);
}
