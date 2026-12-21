using Scada.Collector.Observability;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;

namespace Scada.Collector;

// 采集/控制链路的四个可观测阶段：排队等待 → 传输往返 → 解码换算 → 写后回读。
internal enum CollectorStage { Queue, Transport, Decode, ReadBack }

// One tracker belongs to one worker generation. Snapshots never expose device credentials.
internal sealed class DeviceDiagnostics(Device device, IReadOnlyList<Tag> tags, ReadPlan plan, int configVersion)
{
    private const int StageWindow = 200;
    private readonly object _gate = new();
    private readonly long _startedTs = device.Enabled && tags.Count > 0 ? ScadaTime.NowMs() : 0;
    private readonly Queue<CollectorDiagnosticEvent> _events = new();
    private readonly Queue<CollectorPollSample> _samples = new();
    private readonly Queue<double>[] _stageSamples = [new(), new(), new(), new()];
    private readonly Dictionary<int, (TagValue Value, double? Raw, long? LastGood)> _points = new();
    private long _eventId, _connectAttempts, _connectFailures, _pollAttempts, _pollSuccesses, _pollFailures, _degradedPolls;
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

    public void Connecting()
    {
        lock (_gate) { _connectAttempts++; _operation = "Connecting"; _nextRetryTs = null; Event("Info", "Connecting", "开始连接"); }
    }
    public void Connected()
    {
        lock (_gate) { _operation = "Idle"; Event("Info", "Connected", "连接已建立，等待读取确认"); }
    }
    public void ConnectionFailed(string error, CollectorErrorKind kind, int retryMs)
    {
        lock (_gate) { _connectFailures++; Failure(error, kind, retryMs); Event("Error", "ConnectFailed", error); }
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
    public void Polled(double durationMs, string? error, int intervalMs = 0)
    {
        lock (_gate)
        {
            _pollSuccesses++;
            var ts = ScadaTime.NowMs(); var good = _points.Values.Count(x => x.Value.Quality == TagQuality.Good);
            var bad = tags.Count - good; var nextState = bad == 0 ? "Online" : "Degraded";
            if (_state != nextState) Event(bad == 0 ? "Info" : "Warning", "StateChanged", bad == 0 ? "采集已恢复正常" : $"连接正常，{bad} 个测点质量异常");
            _state = nextState; _operation = "Idle"; _error = Trim(error); _consecutiveFailures = 0; _nextRetryTs = null; _lastSuccessTs = ts;
            if (bad > 0) _degradedPolls++;
            Sample(new(ts, durationMs, true, good, bad, Trim(error), IntervalMs: intervalMs));
        }
    }
    public void PollFailed(double durationMs, string error, CollectorErrorKind kind, int retryMs, int intervalMs = 0)
    {
        lock (_gate) { _pollFailures++; Failure(error, kind, retryMs); Sample(new(ScadaTime.NowMs(), durationMs, false, 0, tags.Count, Trim(error), kind, intervalMs)); Event("Error", "ReadFailed", error); }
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
        lock (_gate) { _state = "Waiting"; _error = null; _nextRetryTs = null; Event("Info", "Reconnecting", "执行手动重连"); }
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
        lock (_gate) { _state = error is null ? "Stopped" : "Faulted"; _operation = "Idle"; _operationTagId = null; _error = Trim(error); _nextRetryTs = null; Event(error is null ? "Info" : "Error", "WorkerStopped", error ?? "采集任务已停止"); }
    }

    /// <summary>
    /// 采集日志（网关缓冲/落盘）失败：数据没进历史，采集必须停住，但现场设备本身是好的。
    /// 状态沿用 Faulted（面板与网关都按"采集暂停"处理），事件类型单列，避免被当成通信故障排查。
    /// </summary>
    public void StorageFaulted(string error)
    {
        lock (_gate) { _state = "Faulted"; _operation = "Idle"; _operationTagId = null; _error = Trim(error); _nextRetryTs = null; Event("Error", "StorageFaulted", error); }
    }

    public void StorageRecovered()
    {
        lock (_gate) { _error = null; Event("Info", "StorageRecovered", "采集日志已恢复，继续发布数据"); }
    }

    public CollectorDeviceDiagnostics Snapshot(int pendingCommands, bool configurationPending)
    {
        lock (_gate)
        {
            var now = ScadaTime.NowMs();
            // 多档位：按最慢的有效周期判定陈旧，否则慢档测点会被持续误标超时。
            var slowestMs = Scada.Core.Entities.ScanCadence.SlowestEffective(device, tags);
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
                durations.Length == 0 ? 0 : durations[(int)Math.Ceiling(durations.Length * .95) - 1], durations.Length,
                errors, _lastErrorKind, stages);
            IReadOnlyList<CollectorReadGroup> groups = device.Protocol == ProtocolType.OpcUa || Scada.Core.Protocols.ProtocolCatalog.IsTextAddress(device.Protocol)
                ? plan.Tags.Chunk(100).Select((batch, i) => new CollectorReadGroup(i + 1, device.Protocol == ProtocolType.OpcUa ? "OpcNode" : "Address", null, null, batch.Length, "节点", batch.Select(x => x.Id).ToArray())).ToArray()
                : plan.Blocks.Select((block, i) => new CollectorReadGroup(i + 1, block.Area.ToString(), device.Protocol == ProtocolType.SiemensS7 && block.Area == TagArea.DataBlock ? block.DbNumber : null,
                    block.StartAddress, block.Length, device.Protocol == ProtocolType.SiemensS7 ? "字节" : block.Area is TagArea.Coil or TagArea.DiscreteInput ? "位" : "寄存器", block.Tags.Select(x => x.TagId).ToArray())).ToArray();
            return new(device.Id, device.Name, device.Protocol.ToString(), Connection(device), _state, _operation, _operationTagId, _error,
                device.Enabled, configurationPending, configVersion, now, _startedTs, device.PollIntervalMs, device.TimeoutMs, staleAfter, pendingCommands,
                tags.Count, quality, metrics, groups, points, _events.Reverse().ToArray(), _samples.Reverse().ToArray(),
                CurrentErrorCause: _error is null ? DeviceErrorCause.None : DeviceErrorClassifier.Classify(_error));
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
        var sorted = samples.Order().ToArray();
        return sorted[(int)Math.Ceiling(sorted.Length * .95) - 1];
    }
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
