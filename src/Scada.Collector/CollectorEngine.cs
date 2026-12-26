using System.Collections.Concurrent;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Scada.Core;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Core.Protocols;
using Scada.Core.Acquisition;
using Scada.Collector.Drivers;

namespace Scada.Collector;

public sealed class CollectorEngine : BackgroundService, ILocalCollector
{
    private const int TickMs = 1000;

    private readonly IConfigSnapshot _config;
    private readonly IDeviceDriverFactory _driverFactory;
    private readonly IReadPlanBuilder _planBuilder;
    private readonly IRealtimeCache _cache;
    private readonly IRealtimeBus _bus;
    private readonly IAlarmSink _alarmSink;
    private readonly IOptions<ScadaSettings> _settings;
    private readonly ILogger<CollectorEngine> _logger;
    private readonly ICollectorJournal? _journal;
    private readonly INodeRole _role;
    private readonly LivenessRegistry? _liveness;
    private readonly IDeviceAcquisitionPaths _paths;
    private readonly ITagDiagnosticsRecorder? _tagDiagnostics;
    private readonly IDeviceStateChangeSink? _stateSink;
    private long _loadedRoleGeneration = -1;

    // 统一设备状态变更记录（评审项 05）：最近 2000 条环形缓存 + 持久化接收端；每台设备最后状态用于诊断合成与去重。
    private readonly object _stateGate = new();
    private readonly Queue<DeviceStateChange> _stateChanges = new();
    private readonly Dictionary<int, DeviceState> _lastStates = new();
    private long _stateChangeSeq;
    private const int StateChangeRingCapacity = 2000;

    private readonly ConcurrentDictionary<int, DeviceWorker> _workers = new();
    private readonly ConcurrentDictionary<int, CollectorDeviceStatus> _statuses = new();
    // 每台设备当前有效的 worker 代次。放弃的旧 worker 仍可能在后台回调状态，
    // 用代次比对把它们挡在 _statuses 之外。
    private readonly ConcurrentDictionary<int, long> _statusEpochs = new();
    // 绑定通道的设备共用一条物理链路；未绑定通道的设备仍然一设备一连接。
    private readonly ChannelRegistry _channels;
    private readonly ConcurrentDictionary<int, Task> _workerTasks = new();
    // 停不下来的旧任务：超时先登记，仍不退出则强制关链路并放弃，避免设备永久停采。
    private readonly ConcurrentDictionary<Guid, RetiredWorker> _retiredTasks = new();
    // 每台设备一个 CTS：增量重建时只停掉配置真正变化的那几台，其余设备保持连接。
    private readonly ConcurrentDictionary<int, CancellationTokenSource> _workerCtsByDevice = new();
    // 设备 + 物理测点的采集指纹，用于判断"配置改了但连接参数没变"，避免无谓断线。
    private readonly ConcurrentDictionary<int, string> _workerFingerprints = new();
    // 启动失败的设备：诊断里直接显示原因，而不是每轮静默重试。
    private readonly ConcurrentDictionary<int, string> _startFailures = new();
    // 正在停机的设备。StopWorkerAsync 会先把任务从 _workerTasks 摘掉再等它退出，
    // 这期间不能报"已静止"：否则停机编排会以为旧 I/O 没了，提前释放安装租约或启动新任务。
    private readonly ConcurrentDictionary<int, byte> _stopping = new();
    private readonly ConcurrentDictionary<int, byte> _pathChangeStops = new();
    private CancellationTokenSource? _workerCts;
    private int _loadedCollectionVersion = -1;
    private volatile bool _reloadRequested;
    private int _reconcileFailures;
    private long _workerEpoch;

    private sealed record RetiredWorker(int DeviceId, Task Task, long SinceMs, DeviceWorker Worker);

    public CollectorEngine(
        IConfigSnapshot config,
        IDeviceDriverFactory driverFactory,
        IReadPlanBuilder planBuilder,
        IRealtimeCache cache,
        IRealtimeBus bus,
        IAlarmSink alarmSink,
        IOptions<ScadaSettings> settings,
        ILogger<CollectorEngine> logger,
        ICollectorJournal? journal = null,
        INodeRole? role = null,
        LivenessRegistry? liveness = null,
        IDeviceAcquisitionPaths? paths = null,
        ITagDiagnosticsRecorder? tagDiagnostics = null,
        IDeviceStateChangeSink? stateSink = null,
        DriverPluginCatalog? pluginCatalog = null)
    {
        _stateSink = stateSink;
        _tagDiagnostics = tagDiagnostics;
        _liveness = liveness;
        _role = role ?? new StandaloneNodeRole();
        _config = config;
        _driverFactory = driverFactory;
        _planBuilder = planBuilder;
        _cache = cache;
        _bus = bus;
        _alarmSink = alarmSink;
        _settings = settings;
        _logger = logger;
        _journal = journal;
        _channels = new ChannelRegistry(logger, Math.Max(settings.Value.CollectorBusDisposeGraceMs, 1));
        _paths = paths ?? PrimaryDeviceAcquisitionPaths.Instance;
        _paths.PathChanged += OnAcquisitionPathChanged;
        if (pluginCatalog is not null) pluginCatalog.Changed += RequestReload;
    }

    private void OnAcquisitionPathChanged(int deviceId, AcquisitionPathKind path, string reason)
    {
        _pathChangeStops[deviceId] = 1;
        RequestReload();
    }

    public IReadOnlyList<CollectorDeviceStatus> GetStatuses() =>
        _statuses.Values.OrderBy(x => x.DeviceId).ToList();

    /// <summary>最近的统一设备状态变更（最新在前）。持久化副本由 IDeviceStateChangeSink 负责。</summary>
    public IReadOnlyList<DeviceStateChange> GetStateChanges(int? deviceId = null, int limit = 200) =>
        StateChangesInRing(deviceId, limit);

    private IReadOnlyList<DeviceStateChange> StateChangesInRing(int? deviceId, int limit)
    {
        if (limit <= 0) return [];
        lock (_stateGate)
            return _stateChanges.Where(x => deviceId is null || x.DeviceId == deviceId).Reverse().Take(Math.Min(limit, StateChangeRingCapacity)).ToList();
    }

    // 采集任务（DeviceWorker/DeviceDiagnostics）产出的状态变更。带 Id 后进入环形缓存并转交持久化接收端。
    private void PublishStateChange(DeviceStateChange change)
    {
        DeviceStateChange numbered;
        lock (_stateGate)
        {
            numbered = change with { Id = ++_stateChangeSeq };
            _lastStates[change.DeviceId] = change.CurrentState;
            _stateChanges.Enqueue(numbered);
            while (_stateChanges.Count > StateChangeRingCapacity) _stateChanges.Dequeue();
        }
        try { _stateSink?.Record(numbered); }
        catch { /* 状态记录旁路失败不能影响采集循环 */ }
    }

    // 采集引擎自身产生的状态（等待旧 I/O、启动失败、强制放弃旧任务、任务创建）：与 worker 共用同一套记录格式。
    private void RecordEngineState(int deviceId, string deviceName, DeviceState state, string trigger, string reason,
        string? error = null, string? recoveryAction = null, string? @operator = null)
    {
        DeviceStateChange? change = null;
        lock (_stateGate)
        {
            if (_lastStates.TryGetValue(deviceId, out var previous) && previous == state) return;
            // 没有历史时，按配置推断初始状态：停用/无测点从 Disabled 起步，否则从 Created 起步。
            if (!_lastStates.TryGetValue(deviceId, out previous))
                previous = !_config.TryGetDevice(deviceId, out var device) || !device.Enabled || _config.TagsOfDevice(deviceId).Count == 0
                    ? DeviceState.Disabled : DeviceState.Created;
            if (previous == state) return;
            change = new DeviceStateChange(deviceId, deviceName, "collector", trigger, reason, previous, state,
                ScadaTime.NowMs(), error ?? reason, recoveryAction, @operator ?? "system",
                CorrelationId: Scada.Core.Security.CorrelationContext.Current);
        }
        if (change is not null) PublishStateChange(change);
    }

    private static CollectorDeviceStatus WithState(CollectorDeviceStatus status, DeviceState state, string reason, string? recoveryAction = null)
    {
        var cause = status.Error is null ? DeviceErrorCause.None : DeviceErrorClassifier.Classify(status.Error);
        return status with
        {
            State = state, StateReason = reason, StateChangedTs = ScadaTime.NowMs(),
            RecoveryAction = recoveryAction, Operator = "system",
            ErrorCause = cause == DeviceErrorCause.None ? status.ErrorCause : cause
        };
    }

    public void RequestReload() => _reloadRequested = true;

    public bool IsDeviceQuiescent(int deviceId) => !_stopping.ContainsKey(deviceId)
        && (!_workerTasks.TryGetValue(deviceId, out var task) || task.IsCompleted)
        && !_retiredTasks.Values.Any(x => x.DeviceId == deviceId && !x.Task.IsCompleted);

    public CollectorDeviceDiagnostics? GetDiagnostics(int deviceId)
    {
        if (!_config.TryGetDevice(deviceId, out var device)) return null;
        // 按设备索引取测点：诊断会被 UI 与网关逐设备轮询，不能每次都全表扫描。
        var tags = _config.TagsOfDevice(deviceId);
        var pending = _reloadRequested || _config.CollectionVersion != _loadedCollectionVersion;
        if (device.Enabled && tags.Count > 0 && _workers.TryGetValue(deviceId, out var worker))
        {
            var snapshot = worker.Diagnostics(pending);
            return snapshot with { LoadForecast = ForecastFor(device, tags, snapshot.ScanLanes) };
        }
        var idle = new DeviceDiagnostics(device, tags, _planBuilder.Build(device, tags), _config.CollectionVersion).Snapshot(0, pending)
            with { LoadForecast = ForecastFor(device, tags, null) };
        // 启动失败要显式暴露，否则面板会一直显示"等待连接"，运维看不到真正的原因。
        if (!_settings.Value.LocalCollectionEnabled && _paths.Apply(device).GatewayId is null)
            return idle with { State = "Disabled", CurrentError = LocalCollection.DisabledMessage, DeviceState = DeviceState.Disabled, StateReason = LocalCollection.DisabledMessage };
        if (_paths.Apply(device).GatewayId is not null)
            return idle with { DeviceState = DeviceState.Disabled, StateReason = "采集路径为网关，本机不采集" };
        if (!_role.IsActive)
            return idle with { DeviceState = DeviceState.Disabled, StateReason = _role.StandbyMessage };
        if (!device.Enabled || tags.Count == 0)
            return idle with { DeviceState = DeviceState.Disabled, StateReason = !device.Enabled ? "设备已停用" : "设备未配置测点" };
        if (_startFailures.TryGetValue(deviceId, out var startError))
            return idle with { State = "Faulted", CurrentError = startError, DeviceState = DeviceState.Faulted, StateReason = startError, RecoveryAction = "下次采集任务重建时重试" };
        return !IsDeviceQuiescent(deviceId)
            ? idle with { State = "Stopping", CurrentError = "旧采集 I/O 尚未退出，暂不启动新任务", DeviceState = DeviceState.Recovering, StateReason = "旧采集 I/O 尚未退出，暂不启动新任务", RecoveryAction = "旧任务退出后自动启动采集" }
            : idle with { DeviceState = DeviceState.Created, StateReason = "等待采集任务启动" };
    }

    // 负载预测按当前生效采集路径计算：切到网关/备路径后通道归属与驱动能力随之变化。
    private AcquisitionLoadForecast ForecastFor(Device device, IReadOnlyList<Tag> tags, IReadOnlyList<CollectorScanLaneStats>? lanes)
    {
        var route = _paths.Resolve(device);
        var effective = DeviceAcquisitionRules.Apply(device, route);
        return AcquisitionLoadForecaster.Forecast(
            effective,
            tags,
            route,
            _driverFactory.GetCapabilities(effective),
            _settings.Value,
            (d, laneTags) => _planBuilder.Build(d, laneTags).Blocks.Count,
            lanes);
    }

    public CollectorReconnectResult RequestReconnect(int deviceId)
    {
        if (!_settings.Value.LocalCollectionEnabled) return CollectorReconnectResult.LocalCollectionOff;
        if (!_config.TryGetDevice(deviceId, out var device) || !device.Enabled || _config.TagsOfDevice(deviceId).Count == 0)
            return CollectorReconnectResult.ConfigurationChanged;
        if (_workers.TryGetValue(deviceId, out var worker)) worker.RequestReconnect();
        if (!_workerTasks.TryGetValue(deviceId, out var task) || task.IsCompleted) RequestReload();
        return CollectorReconnectResult.Ok;
    }

    public ChannelStatistics GetChannelStatistics(int channelId)
    {
        var buses = _channels.BusesOf(channelId);
        if (buses.Count == 0)
            return new ChannelStatistics(channelId, "", "", "", false, Environment.MachineName, false, 0, 0, 0, 0, 0, 0, 0, null, ScadaTime.NowMs(), []);

        // 正常情况一条通道只有一条链路。改端点或改绑时会短暂出现新旧两条，
        // 取成员最多的一条来报——把两边加起来会得到"两倍总线"的假数字。
        var bus = buses.OrderByDescending(x => x.LeaseCount).ThenByDescending(x => x.Transactions).First();
        var statistics = bus.Snapshot(DescribeDevice);
        // 按扫描周期分组的实际延迟来自各设备采集任务最近窗口的读取样本（多档位设备每个档位各一条）。
        var lanes = new List<ChannelScanCycleLane>();
        foreach (var member in statistics.Members)
            if (_workers.TryGetValue(member.DeviceId, out var worker)) lanes.AddRange(worker.LaneLatencies());
        var scanCycles = lanes.Count == 0 ? null : ChannelScanCycleLatencyBuilder.Build(lanes);
        return statistics with { Connections = buses.Count, ScanCycles = scanCycles, LoadForecast = ChannelForecastFor(channelId, statistics.Members) };
    }

    // 共享通道负载预测：把同通道成员设备的预测占用相加，标明哪些成员已饱和。
    private ChannelLoadForecast ChannelForecastFor(int channelId, IReadOnlyList<ChannelMemberStatistics> members)
    {
        var forecasts = new List<AcquisitionLoadForecast>();
        foreach (var member in members)
        {
            if (!_config.TryGetDevice(member.DeviceId, out var device)) continue;
            var tags = _config.TagsOfDevice(device.Id);
            var lanes = _workers.TryGetValue(device.Id, out var worker) ? worker.LaneStats() : null;
            forecasts.Add(ForecastFor(device, tags, lanes));
        }
        return AcquisitionLoadForecaster.ForecastChannel(channelId, forecasts, _settings.Value);
    }

    private (string Name, int Station) DescribeDevice(int deviceId) =>
        _config.TryGetDevice(deviceId, out var device) ? (device.Name, device.StationNumber) : ($"#{deviceId}", 0);

    public Task<IReadOnlyList<TagValue>> ReadAsync(int deviceId, IReadOnlyList<int> tagIds, CancellationToken cancellationToken = default)
    {
        if (!_role.IsActive) throw new InvalidOperationException(_role.StandbyMessage);
        if (!_settings.Value.LocalCollectionEnabled) throw new InvalidOperationException(LocalCollection.DisabledMessage);
        if (_config.CollectionVersion != _loadedCollectionVersion)
            throw new InvalidOperationException("采集配置正在重新加载，请稍后重试");
        if (HasStuckIo(deviceId))
            throw new InvalidOperationException("旧采集 I/O 尚未退出，暂不接受读取请求");
        if (!_workers.TryGetValue(deviceId, out var worker)) throw new InvalidOperationException("设备未启用或不可用");
        return worker.ExecuteReadAsync(tagIds, cancellationToken);
    }

    public async Task<CollectorProbeResult?> ProbeAsync(int deviceId, Tag tag, CancellationToken cancellationToken = default)
    {
        if (!_role.IsActive) throw new InvalidOperationException(_role.StandbyMessage);
        if (!_settings.Value.LocalCollectionEnabled) throw new InvalidOperationException(LocalCollection.DisabledMessage);
        return _workers.TryGetValue(deviceId, out var worker) ? await worker.ProbeAsync(tag, cancellationToken) : null;
    }

    public Task<CommandExecutionResult> WriteAsync(
        int deviceId,
        Tag tag,
        double value,
        CancellationToken cancellationToken = default) =>
        WriteCoreAsync(deviceId, tag, value, null, cancellationToken);

    public async Task<CommandExecutionResult> WriteIdentifiedAsync(
        int deviceId,
        Tag tag,
        double value,
        CollectorCommandContext context,
        CancellationToken cancellationToken = default)
    {
        var result = await WriteCoreAsync(deviceId, tag, value, context.RequestId, cancellationToken, context.Priority, context);
        // 原命令编号一路带到采集任务与只读复核事件；调用方已给出的编号不再改写。
        return context.RequestId is { } id && result.CommandId is null ? result with { CommandId = id } : result;
    }

    private async Task<CommandExecutionResult> WriteCoreAsync(
        int deviceId,
        Tag tag,
        double value,
        Guid? commandId,
        CancellationToken cancellationToken,
        bool priority = false,
        CollectorCommandContext? context = null)
    {
        if (tag.Kind != TagKind.Physical || tag.DeviceId != deviceId) return CommandResults.Of(GatewayCommandOutcome.NotSent, "测点不是该设备的物理测点");
        if (!_role.IsActive) return CommandResults.Of(GatewayCommandOutcome.NotSent, _role.StandbyMessage);
        if (!_settings.Value.LocalCollectionEnabled) return CommandResults.Of(GatewayCommandOutcome.NotSent, LocalCollection.DisabledMessage);
        if (_config.CollectionVersion != _loadedCollectionVersion)
            return CommandResults.Of(GatewayCommandOutcome.NotSent, "采集配置正在重新加载，请稍后重试");
        if (HasStuckIo(deviceId))
            return CommandResults.Of(GatewayCommandOutcome.NotSent, "旧采集 I/O 尚未退出，暂不接受控制");
        if (!_workers.TryGetValue(deviceId, out var worker))
        {
            return CommandResults.Of(GatewayCommandOutcome.NotSent, "设备不存在或未启用");
        }

        return await worker.ExecuteWriteAsync(tag, value, cancellationToken, commandId, priority, context);
    }

    public Task<CommandExecutionResult> WriteTextAsync(
        int deviceId,
        Tag tag,
        string text,
        CancellationToken cancellationToken = default) =>
        WriteTextCoreAsync(deviceId, tag, text, null, cancellationToken);

    public async Task<CommandExecutionResult> WriteTextIdentifiedAsync(
        int deviceId,
        Tag tag,
        string text,
        CollectorCommandContext context,
        CancellationToken cancellationToken = default)
    {
        var result = await WriteTextCoreAsync(deviceId, tag, text, context.RequestId, cancellationToken, context);
        return context.RequestId is { } id && result.CommandId is null ? result with { CommandId = id } : result;
    }

    private async Task<CommandExecutionResult> WriteTextCoreAsync(
        int deviceId,
        Tag tag,
        string text,
        Guid? commandId,
        CancellationToken cancellationToken,
        CollectorCommandContext? context = null)
    {
        if (tag.Kind != TagKind.Physical || tag.DeviceId != deviceId) return CommandResults.Of(GatewayCommandOutcome.NotSent, "测点不是该设备的物理测点");
        if (tag.DataType != TagDataType.String) return CommandResults.Of(GatewayCommandOutcome.NotSent, "测点不是字符串类型");
        if (!_role.IsActive) return CommandResults.Of(GatewayCommandOutcome.NotSent, _role.StandbyMessage);
        if (!_settings.Value.LocalCollectionEnabled) return CommandResults.Of(GatewayCommandOutcome.NotSent, LocalCollection.DisabledMessage);
        if (_config.CollectionVersion != _loadedCollectionVersion)
            return CommandResults.Of(GatewayCommandOutcome.NotSent, "采集配置正在重新加载，请稍后重试");
        if (HasStuckIo(deviceId))
            return CommandResults.Of(GatewayCommandOutcome.NotSent, "旧采集 I/O 尚未退出，暂不接受控制");
        if (!_workers.TryGetValue(deviceId, out var worker))
        {
            return CommandResults.Of(GatewayCommandOutcome.NotSent, "设备不存在或未启用");
        }

        return await worker.ExecuteWriteTextAsync(tag, text, cancellationToken, commandId, context);
    }

    // 旧工作实例退出前保持写入保护：停机宽限期内（_stopping）与宽限超时后被放弃但仍在运行的旧任务（_retiredTasks）都算。
    private bool HasStuckIo(int deviceId) =>
        _stopping.ContainsKey(deviceId)
        || _retiredTasks.Values.Any(x => x.DeviceId == deviceId && !x.Task.IsCompleted);

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        // 阻塞式驱动事务按线程计价：设备多时预热门槛可避免线程注入延迟（约 1 个/500ms）拖慢首轮采集。
        if (_settings.Value.CollectorMinWorkerThreads is > 0 and var minThreads)
        {
            ThreadPool.GetMinThreads(out var workers, out var io);
            if (workers < minThreads) ThreadPool.SetMinThreads(minThreads, io);
        }
        return base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // 首次重建也要保护：配置库里一台坏设备（协议不支持、插件构造抛异常、测点重复）
        // 曾让异常逃出 BackgroundService，按默认 StopHost 把整个网关/内嵌服务一起停掉。
        await ReconcileGuardedAsync(stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            _liveness?.Beat("collector");
            try
            {
                await Task.Delay(TickMs, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            var retiredChanged = SweepRetiredWorkers();
            if (!retiredChanged && !_reloadRequested && _config.CollectionVersion == _loadedCollectionVersion && _role.Generation == _loadedRoleGeneration)
                continue;

            if (_config.CollectionVersion != _loadedCollectionVersion || _role.Generation != _loadedRoleGeneration)
            {
                // 只改报警规则、画面或报表时 CollectionVersion 不变，这里不做任何重建：
                // 现场设备不会因为一次无关保存而断线重连。
                _logger.LogInformation("采集配置发生变化，按设备差异重建采集任务");
            }
            await ReconcileGuardedAsync(stoppingToken);
        }
    }

    private async Task ReconcileGuardedAsync(CancellationToken cancellationToken)
    {
        _reloadRequested = false;
        try
        {
            await ReconcileWorkersAsync(cancellationToken);
            _reconcileFailures = 0;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // 配置枚举/角色切换这类整体失败：记录并退避重试，绝不让异常结束采集服务。
            _reconcileFailures++;
            if (_reconcileFailures == 1 || _reconcileFailures % 60 == 0)
                _logger.LogError(ex, "采集任务重建失败（连续 {Count} 次），稍后重试", _reconcileFailures);
            else
                _logger.LogDebug(ex, "采集任务重建失败（连续 {Count} 次）", _reconcileFailures);
            _reloadRequested = true;
            try { await Task.Delay(5000, cancellationToken); }
            catch (OperationCanceledException) { }
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await StopWorkersAsync();
        // 所有 worker 停完，通道租约已归零；这里兜底释放可能残留的共享链路（例如放弃等待的旧任务）。
        await _channels.DisposeAllAsync();
        await base.StopAsync(cancellationToken);
    }

    /// <summary>
    /// 扫一遍"停不下来的旧任务"：已退出的移除并触发一次重建；超过宽限仍未退出的强制关链路并放弃。
    /// 返回是否需要重建采集任务。
    /// </summary>
    private bool SweepRetiredWorkers()
    {
        var reload = false;
        var graceSeconds = _settings.Value.CollectorStuckIoGraceSeconds;
        var now = ScadaTime.NowMs();
        foreach (var (key, retired) in _retiredTasks)
        {
            if (retired.Task.IsCompleted)
            {
                if (_retiredTasks.TryRemove(key, out _)) reload = true;
                continue;
            }
            // 0 表示永不放弃：保持旧行为，只在诊断里提示，不自动重启。
            if (graceSeconds <= 0 || now - retired.SinceMs < graceSeconds * 1000L) continue;
            if (!_retiredTasks.TryRemove(key, out var abandoned)) continue;
            AbandonStuckWorker(abandoned, graceSeconds);
            reload = true;
        }
        return reload;
    }

    private void AbandonStuckWorker(RetiredWorker retired, int graceSeconds)
    {
        var name = _config.TryGetDevice(retired.DeviceId, out var device) ? device.Name : $"#{retired.DeviceId}";
        var message = $"旧采集 I/O 超过 {graceSeconds} 秒未退出，已强制断开连接并放弃该任务；设备将重新建链";
        _logger.LogError("设备 {Device} 的旧采集任务 {Grace} 秒内未退出（驱动可能卡在阻塞读上），强制断开连接并放弃", name, graceSeconds);

        // 最后手段：关掉套接字/串口让卡住的读返回；共享链路同样强拆，否则同通道设备一起陪葬。
        retired.Worker.ForceClose();
        if (device?.ChannelId is int channelId) _channels.ForceClose(channelId);

        _startFailures[retired.DeviceId] = message;
        _statuses[retired.DeviceId] = new(retired.DeviceId, name, false, message, 0, 0, 0, 0, 0, null,
            DeviceErrorCause.None, 0, 0, 1, DeviceState.Faulted, message, ScadaTime.NowMs(), "强制断开旧连接并重新建链", "system");
        RecordEngineState(retired.DeviceId, name, DeviceState.Faulted, "stuck_io_abandoned", message, message, "强制断开旧连接并重新建链");
    }

    // 把运行中的 worker 调整到与当前配置一致：新增设备启动、删除/禁用设备停止、
    // 连接参数或测点变化的设备重建，其余设备保持原连接不动。
    private async Task ReconcileWorkersAsync(CancellationToken cancellationToken)
    {
        var roleChanged = _role.Generation != _loadedRoleGeneration;
        if (roleChanged)
        {
            _loadedRoleGeneration = _role.Generation;
            var reason = _role.IsActive ? "本机刚接管，正在重新启动采集" : "本机已停采";
            foreach (var worker in _workers.Values)
                worker.SuppressOfflineAlarmOnStop(reason);
            await StopWorkersAsync();
        }
        _workerCts ??= CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        // 备机不采集：不建立任何设备连接，避免与主机同时轮询现场（部分设备只允许单连接）。
        var enabledDevices = _role.IsActive && _settings.Value.LocalCollectionEnabled ? _config.Devices.Where(x => x.Enabled && _paths.Apply(x).GatewayId == null).ToList() : [];
        if (!_role.IsActive) { _statuses.Clear(); _statusEpochs.Clear(); }

        var wanted = new Dictionary<int, (Device Device, IReadOnlyList<Tag> Tags, string Fingerprint)>();
        foreach (var device in enabledDevices)
        {
            var tags = _config.TagsOfDevice(device.Id).Where(x => x.Kind == TagKind.Physical).ToList();
            var effective = _paths.Apply(device);
            if (tags.Count > 0) wanted[device.Id] = (effective, tags, CollectionFingerprint.OfDevice(effective, tags));
        }

        // 先停掉不再需要采集的设备（已删除、已禁用、已交给网关）。
        foreach (var id in _workers.Keys.Where(id => !wanted.ContainsKey(id)).ToList())
        {
            PreparePathChangeStop(id);
            await StopWorkerAsync(id);
        }

        var waitingIds = new HashSet<int>();
        // 启动失败的设备要留在 active 集合里：否则下面的状态清理会把它刚写进去的失败原因一起抹掉，
        // 面板又回到"等待连接"，运维永远看不到真正的原因。
        var failedIds = new HashSet<int>();
        foreach (var (deviceId, target) in wanted)
        {
            var sameConfig = _workerFingerprints.TryGetValue(deviceId, out var fingerprint) && fingerprint == target.Fingerprint;
            var running = _workerTasks.TryGetValue(deviceId, out var task) && !task.IsCompleted;
            if (sameConfig && running) continue;

            // 先停旧任务：正常退出的直接释放；卡在 I/O 的进入放弃名单。
            // 旧任务尚未退出时保持写入保护（HasStuckIo），也不得启动新任务，等 SweepRetiredWorkers 发现退出后重建。
            PreparePathChangeStop(deviceId);
            await StopWorkerAsync(deviceId);

            if (!IsDeviceQuiescent(deviceId))
            {
                waitingIds.Add(deviceId);
                _statuses[deviceId] = new(deviceId, target.Device.Name, false, "旧采集 I/O 尚未退出，暂不启动新任务", 0, 0, target.Tags.Count, 0, 0, null,
                    DeviceErrorCause.None, 0, 0, 1, DeviceState.Recovering, "旧采集 I/O 尚未退出，暂不启动新任务", ScadaTime.NowMs(), "旧任务退出后自动启动采集", "system");
                RecordEngineState(deviceId, target.Device.Name, DeviceState.Recovering, "worker_wait_stuck_io", "旧采集 I/O 尚未退出，暂不启动新任务", null, "旧任务退出后自动启动采集");
                continue;
            }

            try
            {
                await StartWorkerAsync(target.Device, target.Tags, target.Fingerprint, _workerCts.Token);
                _startFailures.TryRemove(deviceId, out _);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // 一台设备的驱动/插件问题不能拖垮其余设备，也不能让异常逃出宿主。
                // 这里落到 Faulted 状态：面板显示原因，网关据此暂停对这台设备下发命令。
                var message = $"采集任务启动失败：{ex.Message}";
                _startFailures[deviceId] = message;
                failedIds.Add(deviceId);
                _statuses[deviceId] = new(deviceId, target.Device.Name, false, message, 0, 0, target.Tags.Count, 0, 0, null,
                    DeviceErrorCause.ConfigurationMismatch, 0, 0, 1, DeviceState.Faulted, message, ScadaTime.NowMs(), "下次采集任务重建时重试", "system");
                RecordEngineState(deviceId, target.Device.Name, DeviceState.Faulted, "worker_start_failed", message, message, "下次采集任务重建时重试");
                _logger.LogError(ex, "设备 {Device} 的采集任务启动失败，其余设备继续运行", target.Device.Name);
            }
        }

        var activeIds = _workers.Keys.Concat(waitingIds).Concat(failedIds).ToHashSet();
        foreach (var id in _statuses.Keys.Where(id => !activeIds.Contains(id)).ToList())
        {
            _statuses.TryRemove(id, out _);
            _statusEpochs.TryRemove(id, out _);
            _startFailures.TryRemove(id, out _);
        }

        _loadedCollectionVersion = _config.CollectionVersion;
    }

    private async Task StartWorkerAsync(Device device, IReadOnlyList<Tag> tags, string fingerprint, CancellationToken serviceToken)
    {
        var epoch = Interlocked.Increment(ref _workerEpoch);
        _statusEpochs[device.Id] = epoch;
        // 绑定通道的设备取共享链路租约；未绑定通道时依旧一设备一驱动。
        var driver = _channels.Acquire(device, _driverFactory.Create);
        var cts = CancellationTokenSource.CreateLinkedTokenSource(serviceToken);
        DeviceWorker worker;
        try
        {
            worker = new DeviceWorker(
                new DeviceWorkerContext(
                    device,
                    tags,
                    _cache,
                    _bus,
                    _alarmSink,
                    _settings.Value,
                    _logger,
                    _config.CollectionVersion,
                    _journal,
                    _driverFactory.GetCapabilities(device),
                    _tagDiagnostics),
                driver,
                _planBuilder,
                // 只接受当前代次的状态：旧 worker 在 5 秒放弃后仍可能回调，
                // 否则会把新 worker 已恢复的"在线"覆盖成旧的"离线/错误"。
                status =>
                {
                    if (_statusEpochs.TryGetValue(device.Id, out var current) && current == epoch) _statuses[device.Id] = status;
                },
                change => PublishStateChange(change));
        }
        catch
        {
            // 构造失败（重复测点、地址非法）时必须归还租约，否则端口会被一条没人用的连接一直占着。
            cts.Dispose();
            await driver.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        _workers[device.Id] = worker;
        _workerCtsByDevice[device.Id] = cts;
        _workerFingerprints[device.Id] = fingerprint;
        _statuses[device.Id] = new CollectorDeviceStatus(
            device.Id, device.Name, false, "等待连接", 0, 0, tags.Count, 0, 0, null, DeviceErrorCause.None, 0, 0, 1,
            DeviceState.Created, "采集任务已创建，等待连接", ScadaTime.NowMs(), null, "system");
        RecordEngineState(device.Id, device.Name, DeviceState.Created, "worker_created", "采集任务已创建，等待连接");
        var workerToken = cts.Token;
        _workerTasks[device.Id] = Task.Run(() => worker.RunAsync(workerToken), CancellationToken.None);
    }

    private void PreparePathChangeStop(int deviceId)
    {
        var pathChange = _pathChangeStops.TryRemove(deviceId, out _);
        if (!pathChange && _config.TryGetDevice(deviceId, out var device) && device.Enabled && _paths.Apply(device).GatewayId is not null)
            pathChange = true;
        if (pathChange && _workers.TryGetValue(deviceId, out var worker))
            worker.SuppressPathChangeOnStop("采集路径已切换");
    }

    private async Task StopWorkerAsync(int deviceId)
    {
        _stopping[deviceId] = 0;
        try
        {
            await StopWorkerCoreAsync(deviceId);
        }
        finally
        {
            _stopping.TryRemove(deviceId, out _);
        }
    }

    private async Task StopWorkerCoreAsync(int deviceId)
    {
        var worker = _workers.TryRemove(deviceId, out var existing) ? existing : null;
        var task = _workerTasks.TryRemove(deviceId, out var running) ? running : null;
        _workerFingerprints.TryRemove(deviceId, out _);
        _statusEpochs.TryRemove(deviceId, out _);
        var cts = _workerCtsByDevice.TryRemove(deviceId, out var source) ? source : null;

        if (cts is not null)
        {
            try { await cts.CancelAsync(); }
            catch (ObjectDisposedException) { /* 已停过 */ }
        }

        if (task is not null)
        {
            var graceMs = Math.Max(_settings.Value.CollectorWorkerStopGraceMs, 1);
            try { await task.WaitAsync(TimeSpan.FromMilliseconds(graceMs)); }
            catch (TimeoutException) { /* 阻塞的驱动调用留给放弃名单处理 */ }
            catch (Exception) { /* worker 自身的异常已在内部记录 */ }
            if (!task.IsCompleted && worker is not null)
            {
                // 卡住的调用可能永远不返回：登记后由 SweepRetiredWorkers 定时升级，不能让设备静默停采。
                _retiredTasks[Guid.NewGuid()] = new RetiredWorker(deviceId, task, ScadaTime.NowMs(), worker);
                worker = null;
            }
        }

        // 只有确定任务已退出才释放 CTS：还在跑的 worker 会用它派生 linked token。
        if ((task is null || task.IsCompleted) && cts is not null) cts.Dispose();
        if (worker is not null) await DisposeWorkerAsync(worker, deviceId);
    }

    private async Task DisposeWorkerAsync(DeviceWorker worker, int deviceId)
    {
        // 驱动释放也可能卡（Disconnect 里等内核/串口）：限时，超时只记日志，不拖住停机。
        var graceMs = Math.Max(_settings.Value.CollectorWorkerStopGraceMs, 1);
        try { await worker.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromMilliseconds(graceMs)); }
        catch (TimeoutException) { _logger.LogWarning("设备 #{DeviceId} 的驱动释放超过 {Grace}ms，已放弃等待", deviceId, graceMs); }
        catch (Exception ex) { _logger.LogWarning(ex, "设备 #{DeviceId} 的驱动释放失败", deviceId); }
    }

    private async Task StopWorkersAsync()
    {
        var ids = _workers.Keys.Concat(_workerCtsByDevice.Keys).Distinct().ToList();
        // 串行停 100 台设备最坏要等 100 × 5 秒，必然超过宿主停机预算：并行执行，每台各自限时。
        await Parallel.ForEachAsync(ids, new ParallelOptions { MaxDegreeOfParallelism = 8 }, async (deviceId, _) => await StopWorkerAsync(deviceId));

        // 先摘掉字段再取消：重建与停机可能同时走到这里，避免第二个调用把字段置空后第一个调用 Dispose 到 null。
        var workerCts = _workerCts;
        _workerCts = null;
        if (workerCts is not null)
        {
            try { await workerCts.CancelAsync(); }
            catch (ObjectDisposedException) { }
            workerCts.Dispose();
        }

        _workers.Clear();
        _workerTasks.Clear();
        _workerFingerprints.Clear();
        foreach (var cts in _workerCtsByDevice.Values) cts.Dispose();
        _workerCtsByDevice.Clear();
    }
}
