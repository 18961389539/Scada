using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Scada.Core.Acquisition;
using Scada.Core;
using Scada.Core.Options;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Data;

namespace Scada.Engine.Acquisition;

public sealed class DeviceAcquisitionPathService(
    IDbContextFactory<RuntimeDbContext> runtimeFactory,
    IConfigSnapshot config,
    IRealtimeCache cache,
    ILogger<DeviceAcquisitionPathService> logger,
    INodeRole? role = null,
    IDeviceDriverFactory? drivers = null,
    IReadPlanBuilder? plans = null,
    IServiceProvider? services = null,
    IOptions<ScadaSettings>? settings = null) : BackgroundService, IDeviceAcquisitionPaths
{
    private readonly INodeRole _role = role ?? new StandaloneNodeRole();
    private readonly IOptions<ScadaSettings>? _settings = settings;
    private const int MaxEvidenceValues = 8;
    private readonly ConcurrentDictionary<int, int> _active = new();
    private readonly ConcurrentDictionary<int, AcquisitionSwitchEvidence> _evidence = new();
    private readonly ConcurrentDictionary<(int DeviceId, int PathId), RouteProbe> _probes = new();
    private readonly ConcurrentDictionary<(int DeviceId, int PathId), byte> _probing = new();
    private readonly SemaphoreSlim _probeGate = new(2, 2);
    private readonly object _loadLock = new();
    private long _loadedGeneration = long.MinValue;
    private int _version;
    public int Version => Volatile.Read(ref _version);
    public event Action<int, AcquisitionPathKind, string>? PathChanged;
    private IRealtimeBus? Bus => services?.GetService(typeof(IRealtimeBus)) as IRealtimeBus;

    public int CurrentPathId(int deviceId)
    {
        EnsureFresh();
        return _active.TryGetValue(deviceId, out var path) ? path : DeviceAcquisitionRules.PrimaryPathId;
    }

    public AcquisitionPathKind Current(int deviceId) =>
        CurrentPathId(deviceId) == DeviceAcquisitionRules.PrimaryPathId ? AcquisitionPathKind.Primary : AcquisitionPathKind.Standby;

    public bool HasStandby(Device device) => DeviceAcquisitionRules.HasStandby(device);

    public DeviceAcquisitionRoute Resolve(Device device)
    {
        if (!DeviceAcquisitionRules.HasStandby(device))
            return DeviceAcquisitionRules.PrimaryOf(device);
        var pathId = CurrentPathId(device.Id);
        return DeviceAcquisitionRules.FindRoute(device, pathId) ?? DeviceAcquisitionRules.PrimaryOf(device);
    }

    public Device Apply(Device device) => DeviceAcquisitionRules.Apply(device, Resolve(device));

    public AcquisitionSwitchEvidence? SwitchEvidence(int deviceId)
    {
        if (!_evidence.TryGetValue(deviceId, out var evidence)) return null;
        if (evidence.NewPathFirstFrame is not null || !config.TryGetDevice(deviceId, out var device)) return evidence;
        var updated = TryCaptureFirstFrame(device, evidence);
        if (!ReferenceEquals(updated, evidence))
        {
            _evidence.TryUpdate(deviceId, updated, evidence);
            return _evidence.TryGetValue(deviceId, out var current) ? current : updated;
        }
        return evidence;
    }

    public AcquisitionSwitchbackCondition? SwitchbackCondition(Device device, DeviceAcquisitionState? state)
    {
        if (!DeviceAcquisitionRules.HasStandby(device)) return null;
        var activeId = DeviceAcquisitionRules.ResolveStatePathId(device, state);
        if (_active.TryGetValue(device.Id, out var live)) activeId = live;
        var onPrimary = activeId == DeviceAcquisitionRules.PrimaryPathId;
        var hold = DeviceAcquisitionRules.EffectiveSwitchbackHoldMs(device);
        var localCollectionEnabled = _settings?.Value.LocalCollectionEnabled ?? true;
        var blockedByLocal = !localCollectionEnabled && DeviceAcquisitionRules.RouteIsLocal(device, DeviceAcquisitionRules.PrimaryPathId);
        var manualLock = state?.ManualLock == true;
        var allowed = !manualLock && !blockedByLocal;
        long? since = onPrimary ? null : state?.PrimaryHealthySince;
        long? eligibleAt = allowed && since is long healthySince ? healthySince + hold : null;
        return new AcquisitionSwitchbackCondition(onPrimary, allowed, manualLock, blockedByLocal, hold, since, eligibleAt);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await LoadAsync(stoppingToken);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        do
        {
            if (_loadedGeneration != _role.Generation)
                await LoadAsync(stoppingToken);
            if (_role.IsActive)
                await TickAsync(stoppingToken);
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    internal async Task LoadAsync(CancellationToken ct)
    {
        try
        {
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var rows = await runtime.DeviceAcquisitionStates.AsNoTracking().ToListAsync(ct);
            List<PathChange> raised;
            lock (_loadLock)
            {
                raised = ApplyRows(rows);
                _loadedGeneration = _role.Generation;
            }
            NotifyPathChanges(raised);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "加载设备采集路径失败");
        }
    }

    // 写值路由在升主后可能立刻到来，不能等下一轮 Tick。角色任期变化时同步从已同步的运行库重载。
    internal void EnsureFresh()
    {
        var generation = _role.Generation;
        if (generation == _loadedGeneration) return;
        List<PathChange> raised = [];
        lock (_loadLock)
        {
            if (generation == _loadedGeneration) return;
            try
            {
                using var runtime = runtimeFactory.CreateDbContext();
                raised = ApplyRows(runtime.DeviceAcquisitionStates.AsNoTracking().ToList());
                _loadedGeneration = generation;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "角色切换后重载设备采集路径失败");
            }
        }
        NotifyPathChanges(raised);
    }

    private List<PathChange> ApplyRows(IReadOnlyList<DeviceAcquisitionState> rows)
    {
        var raised = new List<PathChange>();
        var keep = new HashSet<int>();
        foreach (var row in rows)
        {
            var pathId = ResolvedPathId(row);
            var had = _active.TryGetValue(row.DeviceId, out var previous);
            _active[row.DeviceId] = pathId;
            keep.Add(row.DeviceId);
            if (had && previous != pathId)
                raised.Add(new PathChange(row.DeviceId, previous, pathId, row.Reason ?? "采集路径已与运行库对账",
                    string.IsNullOrWhiteSpace(row.ChangedBy) ? "system" : row.ChangedBy!, row.ChangedTs > 0 ? row.ChangedTs : ScadaTime.NowMs(), row.ManualLock));
        }
        foreach (var key in _active.Keys)
            if (!keep.Contains(key)) _active.TryRemove(key, out _);
        Interlocked.Increment(ref _version);
        return raised;
    }

    private int ResolvedPathId(DeviceAcquisitionState row)
    {
        if (config.TryGetDevice(row.DeviceId, out var device))
            return DeviceAcquisitionRules.ResolveStatePathId(device, row);
        if (row.ActivePathId != DeviceAcquisitionRules.PrimaryPathId) return row.ActivePathId;
        return row.ActivePath == AcquisitionPathKind.Standby ? DeviceAcquisitionRules.LegacyStandbyPathId : DeviceAcquisitionRules.PrimaryPathId;
    }

    private void NotifyPathChanges(IReadOnlyList<PathChange> changes)
    {
        foreach (var change in changes)
        {
            // 切换时分配一个代次屏障：它大于旧 worker 的代次，新 worker 重建后会拿到更大的代次。
            // 旧路径在途回包因代次更旧会被 TagValueOrdering 拒绝，不能覆盖不确定态或新路径的值。
            var barrier = SourceGeneration.Next();
            if (change.FromPathId != change.ToPathId)
            {
                RecordEvidence(change, barrier);
                if (config.TryGetDevice(change.DeviceId, out var device)) StartFirstFrameWatch(device, change.ChangedTs);
            }
            MarkOfficialUncertain(change.DeviceId, change.Reason, barrier);
            var kind = change.ToPathId == DeviceAcquisitionRules.PrimaryPathId ? AcquisitionPathKind.Primary : AcquisitionPathKind.Standby;
            PathChanged?.Invoke(change.DeviceId, kind, change.Reason);
        }
    }

    private void MarkOfficialUncertain(int deviceId, string reason, long barrier)
    {
        var now = ScadaTime.NowMs();
        foreach (var tag in config.TagsOfDevice(deviceId))
        {
            var previous = cache.Get(tag.Id);
            // 保留上一份样本的来源、文本与序号，代次换成切换屏障；新代次 worker 的样本仍可正常覆盖。
            var value = TagValueFactory.Uncertain(previous, tag, deviceId, now, reason, barrier);
            if (!TagValueOrdering.ShouldAccept(previous, value)) continue;
            cache.Set(value);
            Bus?.Publish(value);
        }
    }

    private void RecordEvidence(PathChange change, long barrier)
    {
        var device = config.TryGetDevice(change.DeviceId, out var found) ? found : null;
        var evidence = new AcquisitionSwitchEvidence(
            change.DeviceId,
            change.FromPathId,
            change.ToPathId,
            LabelFor(device, change.FromPathId),
            LabelFor(device, change.ToPathId),
            change.Reason,
            change.ChangedBy,
            change.ChangedTs,
            change.ManualLock,
            device is null ? null : CaptureOldPathLastValid(device),
            null,
            barrier);
        _evidence[change.DeviceId] = evidence;
    }

    private static string LabelFor(Device? device, int pathId) =>
        device is null ? pathId == DeviceAcquisitionRules.PrimaryPathId ? "主路径" : $"路径 #{pathId}" : PathLabel(device, pathId);

    private AcquisitionOldPathLastValid CaptureOldPathLastValid(Device device)
    {
        var physical = config.TagsOfDevice(device.Id).Where(x => x.Kind == TagKind.Physical).ToList();
        var good = new List<AcquisitionValueSnapshot>();
        long? lastGoodTs = null;
        foreach (var tag in physical)
        {
            var value = cache.Get(tag.Id);
            if (value is null || value.Quality != TagQuality.Good) continue;
            good.Add(Snapshot(tag, value));
            lastGoodTs = lastGoodTs is long stamp ? Math.Max(stamp, value.Ts) : value.Ts;
        }
        var values = good.OrderByDescending(x => x.Ts).ThenBy(x => x.TagId).Take(MaxEvidenceValues).ToList();
        return new AcquisitionOldPathLastValid(good.Count, physical.Count, lastGoodTs, values);
    }

    private AcquisitionSwitchEvidence TryCaptureFirstFrame(Device device, AcquisitionSwitchEvidence evidence)
    {
        if (evidence.NewPathFirstFrame is not null) return evidence;
        var physical = config.TagsOfDevice(device.Id).Where(x => x.Kind == TagKind.Physical).ToList();
        if (physical.Count == 0) return evidence;
        var good = new List<AcquisitionValueSnapshot>();
        var frameTs = long.MinValue;
        foreach (var tag in physical)
        {
            var value = cache.Get(tag.Id);
            if (value is null || value.Quality != TagQuality.Good || value.Ts <= evidence.ChangedTs) continue;
            // 切换屏障之前的样本属于旧路径（或未经代次标记的遗留样本），不能当作新路径首帧。
            if (evidence.BarrierGeneration > 0 && value.SourceGeneration is long generation && generation < evidence.BarrierGeneration) continue;
            good.Add(Snapshot(tag, value));
            if (value.Ts > frameTs) frameTs = value.Ts;
        }
        if (!IsSampleHealthy(physical.Count, good.Count)) return evidence;
        var values = good.OrderByDescending(x => x.Ts).ThenBy(x => x.TagId).Take(MaxEvidenceValues).ToList();
        return evidence with
        {
            NewPathFirstFrame = new AcquisitionNewPathFirstFrame(frameTs, Math.Max(0, frameTs - evidence.ChangedTs), good.Count, physical.Count, values)
        };
    }

    private static AcquisitionValueSnapshot Snapshot(Tag tag, TagValue value) =>
        new(tag.Id, tag.Name, value.Value, value.Text, string.IsNullOrWhiteSpace(value.Unit) ? tag.Unit : value.Unit, value.Quality, value.Ts);

    private void UpdateFirstFrames()
    {
        foreach (var (deviceId, evidence) in _evidence)
        {
            if (evidence.NewPathFirstFrame is not null || !config.TryGetDevice(deviceId, out var device)) continue;
            var updated = TryCaptureFirstFrame(device, evidence);
            if (!ReferenceEquals(updated, evidence)) _evidence.TryUpdate(deviceId, updated, evidence);
        }
    }

    // 切换后 100ms 粒度观察新路径首帧，避免 1 秒 Tick 把首帧延迟记成多轮之后；最多观察 10 秒，下一次切换会顶掉旧观察。
    private void StartFirstFrameWatch(Device device, long changedTs)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                for (var i = 0; i < 100; i++)
                {
                    await Task.Delay(100).ConfigureAwait(false);
                    if (!_evidence.TryGetValue(device.Id, out var evidence) || evidence.ChangedTs != changedTs) return;
                    var updated = TryCaptureFirstFrame(device, evidence);
                    if (updated.NewPathFirstFrame is null) continue;
                    _evidence.TryUpdate(device.Id, updated, evidence);
                    return;
                }
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "等待设备 {Device} 新路径首帧失败", device.Name);
            }
        });
    }

    private string ActiveHealthDetail(Device device, long now, int throttleFactor = 1)
    {
        var physical = config.TagsOfDevice(device.Id).Where(x => x.Kind == TagKind.Physical).ToList();
        if (physical.Count == 0) return "（未配置物理测点）";
        var good = 0;
        long? lastGoodTs = null;
        var staleMs = StaleMs(device, throttleFactor);
        foreach (var tag in physical)
        {
            var value = cache.Get(tag.Id);
            if (value is null) continue;
            if (value.Quality == TagQuality.Good)
            {
                lastGoodTs = lastGoodTs is long stamp ? Math.Max(stamp, value.Ts) : value.Ts;
                if (now - value.Ts <= staleMs) good++;
            }
        }
        return lastGoodTs is long last
            ? $"（良好 {good}/{physical.Count} 点，最后有效值 {Math.Max(0, now - last)} 毫秒前）"
            : $"（良好 {good}/{physical.Count} 点，无有效样本）";
    }

    private readonly record struct PathChange(int DeviceId, int FromPathId, int ToPathId, string Reason, string ChangedBy, long ChangedTs, bool ManualLock);

    internal async Task TickAsync(CancellationToken ct)
    {
        UpdateFirstFrames();
        var enabled = config.Devices.Where(x => x.Enabled).ToList();
        // 没有备路径时这一轮不会改运行库。跳过上下文，也不要空转版本号：
        // 历史归档用版本号判断路径是否变化，每秒加一会使它每秒重载测点归属。
        if (!enabled.Any(DeviceAcquisitionRules.HasStandby))
            return;
        var now = ScadaTime.NowMs();
        try
        {
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var raised = new List<PathChange>();
            var localCollectionEnabled = _settings?.Value.LocalCollectionEnabled ?? true;
            foreach (var group in DeviceAcquisitionRules.SharedBusGroups(enabled))
                await TickGroupAsync(runtime, group, raised, now, localCollectionEnabled, ct);
            if (runtime.ChangeTracker.HasChanges())
                await runtime.SaveChangesAsync(ct);
            if (raised.Count == 0)
                return;
            Interlocked.Increment(ref _version);
            NotifyPathChanges(raised);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "评估设备采集路径失败");
        }
    }

    public static (int PathId, string Reason)? Evaluate(
        Device device, DeviceAcquisitionState state, bool activeHealthy, bool primaryHealthy, long now,
        bool localCollectionEnabled = true, Func<int, bool>? isCandidateUnhealthy = null, string? healthDetail = null)
    {
        if (!DeviceAcquisitionRules.HasStandby(device)) return null;
        var failover = DeviceAcquisitionRules.EffectiveFailoverHoldMs(device);
        var switchback = DeviceAcquisitionRules.EffectiveSwitchbackHoldMs(device);
        var current = DeviceAcquisitionRules.ResolveStatePathId(device, state);

        if (activeHealthy) state.ActiveUnhealthySince = null;
        else state.ActiveUnhealthySince ??= now;

        if (current != DeviceAcquisitionRules.PrimaryPathId && primaryHealthy) state.PrimaryHealthySince ??= now;
        else if (!primaryHealthy) state.PrimaryHealthySince = null;

        (int PathId, string Reason)? next = null;
        if (state.ActiveUnhealthySince is long badSince && now - badSince >= failover)
        {
            var candidate = NextHealthyCandidate(device, current, localCollectionEnabled, isCandidateUnhealthy);
            if (candidate is int pathId)
            {
                var label = PathLabel(device, pathId);
                // 把切换时刻的健康明细写进原因：运维只看原因就能判断是线路离线、还是个别/全部测点坏品质。
                next = (pathId, $"当前采集路径持续离线或坏品质超过 {failover} 毫秒{healthDetail}，切到{label}");
            }
        }
        if (next is null
            && current != DeviceAcquisitionRules.PrimaryPathId
            && !state.ManualLock
            && state.PrimaryHealthySince is long goodSince
            && now - goodSince >= switchback)
        {
            if (localCollectionEnabled || !DeviceAcquisitionRules.RouteIsLocal(device, DeviceAcquisitionRules.PrimaryPathId))
                next = (DeviceAcquisitionRules.PrimaryPathId, $"主路径恢复并保持 {switchback} 毫秒，自动切回");
        }

        return next;
    }

    private static int? NextHealthyCandidate(Device device, int currentPathId, bool localCollectionEnabled, Func<int, bool>? isCandidateUnhealthy)
    {
        var cursor = currentPathId;
        for (var i = 0; i < DeviceAcquisitionRules.MaxStandbyPaths + 1; i++)
        {
            var next = DeviceAcquisitionRules.NextFailoverPathId(device, cursor, localCollectionEnabled);
            if (next is not int pathId) return null;
            if (isCandidateUnhealthy?.Invoke(pathId) == true)
            {
                cursor = pathId;
                continue;
            }
            return pathId;
        }
        return null;
    }

    public static string PathLabel(Device device, int pathId)
    {
        if (pathId == DeviceAcquisitionRules.PrimaryPathId) return "主路径";
        var route = DeviceAcquisitionRules.FindRoute(device, pathId);
        return route is null ? "备路径" : $"第 {route.SortOrder} 条备路径";
    }

    public Task SwitchManualAsync(int deviceId, AcquisitionPathKind path, string reason, string user, CancellationToken ct)
    {
        if (!config.TryGetDevice(deviceId, out var device))
            return SwitchManualAsync(deviceId, path == AcquisitionPathKind.Primary ? DeviceAcquisitionRules.PrimaryPathId : DeviceAcquisitionRules.LegacyStandbyPathId, reason, user, ct);
        var pathId = path == AcquisitionPathKind.Primary
            ? DeviceAcquisitionRules.PrimaryPathId
            : DeviceAcquisitionRules.FirstStandbyPathId(device);
        return SwitchManualAsync(deviceId, pathId, reason, user, ct);
    }

    public async Task SwitchManualAsync(int deviceId, int pathId, string reason, string user, CancellationToken ct)
    {
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        if (!config.TryGetDevice(deviceId, out var device))
            throw new InvalidOperationException("设备不存在");
        var target = DeviceAcquisitionRules.FindRoute(device, pathId);
        if (pathId != DeviceAcquisitionRules.PrimaryPathId && (target is null || !DeviceAcquisitionRules.HasStandby(device)))
            throw new InvalidOperationException("该设备未配置这条采集备路径");
        if (target is { Enabled: false })
            throw new InvalidOperationException("不能切到已停用的采集路径");
        if (device.SimulationEnabled)
            throw new InvalidOperationException("仿真设备不能切换采集路径");
        if (!_role.IsActive)
            throw new InvalidOperationException("备机不能切换采集路径");
        var localCollectionEnabled = _settings?.Value.LocalCollectionEnabled ?? true;
        if (!localCollectionEnabled && DeviceAcquisitionRules.RouteIsLocal(device, pathId))
            throw new InvalidOperationException("本机采集已关闭，不能切到本机备路径");
        var peers = BusPeers(device);
        if (peers.Any(peer => peer.Id != device.Id && !DeviceAcquisitionRules.SameStandbyRoute(device, peer)))
            throw new InvalidOperationException(DeviceAcquisitionRules.SharedBusStandbyMismatch);
        var now = ScadaTime.NowMs();
        var text = string.IsNullOrWhiteSpace(reason) ? "人工切换" : reason;
        var raised = new List<PathChange>();
        foreach (var peer in peers)
        {
            if (pathId != DeviceAcquisitionRules.PrimaryPathId && !DeviceAcquisitionRules.HasStandby(peer))
                throw new InvalidOperationException("共享通道上仍有设备未配置相同备路径，不能单独切换");
            var peerTarget = pathId == DeviceAcquisitionRules.PrimaryPathId
                ? DeviceAcquisitionRules.PrimaryPathId
                : DeviceAcquisitionRules.FindRoute(peer, pathId)?.PathId
                    ?? DeviceAcquisitionRules.AllRoutes(peer).FirstOrDefault(x => x.SortOrder == (target?.SortOrder ?? 1))?.PathId
                    ?? pathId;
            var state = await LoadStateAsync(runtime, peer, now, ct);
            var reasonText = peer.Id == device.Id ? text : text + "（共享通道一并切换）";
            if (Switch(runtime, peer, state, peerTarget, reasonText, user, now) is { } change)
                raised.Add(change);
        }
        await runtime.SaveChangesAsync(ct);
        if (raised.Count > 0)
        {
            Interlocked.Increment(ref _version);
            NotifyPathChanges(raised);
        }
    }

    public async Task ResumeAutoAsync(int deviceId, string user, CancellationToken ct)
    {
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        if (!config.TryGetDevice(deviceId, out var device))
            throw new InvalidOperationException("设备不存在");
        if (!_role.IsActive)
            throw new InvalidOperationException("备机不能切换采集路径");
        var now = ScadaTime.NowMs();
        var unlocked = false;
        foreach (var peer in BusPeers(device))
        {
            var state = await LoadStateAsync(runtime, peer, now, ct);
            if (!state.ManualLock) continue;
            state.ManualLock = false;
            state.PrimaryHealthySince = null;
            state.ChangedTs = now;
            state.ChangedBy = user;
            state.Reason = peer.Id == device.Id ? "恢复自动回切" : "恢复自动回切（共享通道一并解锁）";
            runtime.OperationLogs.Add(new OperationLog
            {
                UserName = user, Ts = now,
                Action = $"设备 {peer.Name} 采集路径恢复自动回切",
                Result = state.Reason, TargetType = "DeviceAcquisition", TargetId = peer.Id.ToString()
            });
            logger.LogInformation("设备 {Device} 采集路径恢复自动回切", peer.Name);
            unlocked = true;
        }
        if (unlocked) await runtime.SaveChangesAsync(ct);
    }

    private IReadOnlyList<Device> BusPeers(Device device) =>
        config.Devices.Where(x => x.Enabled && (x.Id == device.Id || DeviceAcquisitionRules.SharesBusWith(device, x))).ToList();

    private async Task<DeviceAcquisitionState> LoadStateAsync(RuntimeDbContext runtime, Device device, long now, CancellationToken ct) =>
        await runtime.DeviceAcquisitionStates.SingleOrDefaultAsync(x => x.DeviceId == device.Id, ct)
        ?? runtime.DeviceAcquisitionStates.Add(new DeviceAcquisitionState
        {
            DeviceId = device.Id, ActivePath = AcquisitionPathKind.Primary, ActivePathId = DeviceAcquisitionRules.PrimaryPathId, ChangedTs = now, Reason = "默认主路径"
        }).Entity;

    private async Task TickGroupAsync(RuntimeDbContext runtime, List<Device> group,
        List<PathChange> raised, long now, bool localCollectionEnabled, CancellationToken ct)
    {
        var members = group.Where(DeviceAcquisitionRules.HasStandby).ToList();
        if (members.Count == 0) return;
        var shared = group.Count > 1;
        if (shared && group.Any(x => !DeviceAcquisitionRules.SameStandbyRoute(members[0], x)))
            return;

        var decisions = new List<(Device Device, DeviceAcquisitionState State, (int PathId, string Reason)? Next)>();
        // 慢设备隔离降速期间实际采集周期被拉长：路径健康陈旧阈值同步放宽，
        // 避免把“采集器主动限速”误判为线路离线而触发无谓的备路径切换。
        var throttleFactors = CollectorThrottleFactors();
        foreach (var device in members)
        {
            var state = await LoadStateAsync(runtime, device, now, ct);
            var current = DeviceAcquisitionRules.ResolveStatePathId(device, state);
            state.ActivePathId = current;
            state.ActivePath = current == DeviceAcquisitionRules.PrimaryPathId ? AcquisitionPathKind.Primary : AcquisitionPathKind.Standby;
            _active[device.Id] = current;
            var throttle = throttleFactors.GetValueOrDefault(device.Id, 1);
            var activeHealthy = IsRouteHealthy(device, now, throttle);
            if (current != DeviceAcquisitionRules.PrimaryPathId)
                RequestProbe(device, DeviceAcquisitionRules.PrimaryPathId, ct);
            var nextId = DeviceAcquisitionRules.NextFailoverPathId(device, current, localCollectionEnabled);
            if (nextId is int candidate) RequestProbe(device, candidate, ct);
            var primaryHealthy = current == DeviceAcquisitionRules.PrimaryPathId ? activeHealthy : IsProbedHealthy(device.Id, DeviceAcquisitionRules.PrimaryPathId, now);
            var next = Evaluate(device, state, activeHealthy, primaryHealthy, now, localCollectionEnabled,
                pathId => IsProbedUnhealthy(device.Id, pathId, now), ActiveHealthDetail(device, now, throttle));
            decisions.Add((device, state, next));
        }

        if (!shared)
        {
            foreach (var (device, state, next) in decisions)
            {
                if (next is null) continue;
                if (Switch(runtime, device, state, next.Value.PathId, next.Value.Reason, "system", now) is { } change)
                    raised.Add(change);
            }
            return;
        }

        if (decisions.Any(x => x.State.ManualLock)) return;
        var failovers = decisions.Where(x => x.Next is { PathId: not DeviceAcquisitionRules.PrimaryPathId }).ToList();
        if (failovers.Count > 0)
        {
            var chosen = failovers
                .Select(x => x.Next!.Value)
                .OrderBy(x => DeviceAcquisitionRules.FindRoute(members[0], x.PathId)?.SortOrder ?? int.MaxValue)
                .First();
            var reason = chosen.Reason + "（共享通道一并切换）";
            foreach (var (device, state, _) in decisions)
            {
                var peerPath = DeviceAcquisitionRules.FindRoute(device, chosen.PathId)?.PathId
                    ?? DeviceAcquisitionRules.AllRoutes(device).FirstOrDefault(x => x.SortOrder == (DeviceAcquisitionRules.FindRoute(members[0], chosen.PathId)?.SortOrder ?? 1))?.PathId
                    ?? chosen.PathId;
                if (Switch(runtime, device, state, peerPath, reason, "system", now) is { } change)
                    raised.Add(change);
            }
            return;
        }

        if (decisions.All(x => x.Next is { PathId: DeviceAcquisitionRules.PrimaryPathId }))
        {
            var reason = decisions[0].Next!.Value.Reason + "（共享通道一并切换）";
            foreach (var (device, state, _) in decisions)
                if (Switch(runtime, device, state, DeviceAcquisitionRules.PrimaryPathId, reason, "system", now) is { } change)
                    raised.Add(change);
        }
    }

    private PathChange? Switch(RuntimeDbContext runtime, Device device, DeviceAcquisitionState state, int pathId, string reason, string user, long now)
    {
        var locking = pathId != DeviceAcquisitionRules.PrimaryPathId && !string.Equals(user, "system", StringComparison.Ordinal);
        var current = DeviceAcquisitionRules.ResolveStatePathId(device, state);
        if (current == pathId && _active.TryGetValue(device.Id, out var known) && known == pathId && state.ManualLock == locking)
            return null;
        var from = current;
        state.ActivePathId = pathId;
        state.ActivePath = pathId == DeviceAcquisitionRules.PrimaryPathId ? AcquisitionPathKind.Primary : AcquisitionPathKind.Standby;
        state.ChangedTs = now;
        state.ChangedBy = user;
        state.Reason = reason.Length > 1000 ? reason[..1000] : reason;
        state.ActiveUnhealthySince = null;
        state.PrimaryHealthySince = pathId == DeviceAcquisitionRules.PrimaryPathId ? now : null;
        state.ManualLock = locking;
        _active[device.Id] = pathId;
        var label = PathLabel(device, pathId);
        runtime.OperationLogs.Add(new OperationLog
        {
            UserName = user, Ts = now,
            Action = pathId == DeviceAcquisitionRules.PrimaryPathId ? $"设备 {device.Name} 采集切回主路径" : $"设备 {device.Name} 采集切到{label}",
            Result = state.Reason ?? reason, TargetType = "DeviceAcquisition", TargetId = device.Id.ToString()
        });
        logger.LogInformation("设备 {Device} 采集路径 {From} → {To}：{Reason}", device.Name, PathLabel(device, from), label, state.Reason);
        return new PathChange(device.Id, from, pathId, state.Reason ?? reason, user, now, locking);
    }

    internal static int StaleMs(Device device) => Math.Max(device.PollIntervalMs * 3, 3_000);

    // 隔离降速中的设备实际采集周期按倍数拉长，健康判定阈值同步放大。
    internal static int StaleMs(Device device, int throttleFactor)
    {
        var baseline = StaleMs(device);
        var factor = Math.Clamp(throttleFactor, 1, 16);
        return factor <= 1 ? baseline : baseline * factor;
    }

    private Dictionary<int, int> CollectorThrottleFactors()
    {
        var statuses = (services?.GetService(typeof(ILocalCollector)) as ILocalCollector)?.GetStatuses();
        if (statuses is null || statuses.Count == 0) return [];
        var map = new Dictionary<int, int>();
        foreach (var status in statuses)
            if (status.ThrottleFactor > 1) map[status.DeviceId] = Math.Clamp(status.ThrottleFactor, 1, 16);
        return map;
    }

    internal static bool IsSampleHealthy(int physicalCount, int goodCount) =>
        physicalCount > 0 && goodCount * 2 >= physicalCount;

    private bool IsRouteHealthy(Device device, long now, int throttleFactor = 1)
    {
        var physical = config.TagsOfDevice(device.Id).Where(x => x.Kind == TagKind.Physical).ToList();
        if (physical.Count == 0) return false;
        var staleMs = StaleMs(device, throttleFactor);
        var healthy = 0;
        foreach (var tag in physical)
        {
            var value = cache.Get(tag.Id);
            if (value is null) continue;
            if (value.Quality == TagQuality.Good && now - value.Ts <= staleMs) healthy++;
        }
        return IsSampleHealthy(physical.Count, healthy);
    }

    private bool IsProbedHealthy(int deviceId, int pathId, long now) =>
        _probes.TryGetValue((deviceId, pathId), out var probe) && now - probe.Ts <= ProbeStaleMs(deviceId) && probe.Healthy;

    private bool IsProbedUnhealthy(int deviceId, int pathId, long now) =>
        _probes.TryGetValue((deviceId, pathId), out var probe) && now - probe.Ts <= ProbeStaleMs(deviceId) && !probe.Healthy;

    private int ProbeStaleMs(int deviceId) =>
        config.TryGetDevice(deviceId, out var device) ? StaleMs(device) : 3_000;

    private void RequestProbe(Device device, int pathId, CancellationToken ct)
    {
        var key = (device.Id, pathId);
        if (!_probing.TryAdd(key, 0)) return;
        _ = ProbeRouteAsync(device, pathId, ct);
    }

    private async Task ProbeRouteAsync(Device device, int pathId, CancellationToken ct)
    {
        var key = (device.Id, pathId);
        try
        {
            await _probeGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var route = DeviceAcquisitionRules.FindRoute(device, pathId) ?? DeviceAcquisitionRules.PrimaryOf(device);
                var healthy = await MeasureRouteHealthAsync(device, route, ct).ConfigureAwait(false);
                _probes[key] = new RouteProbe(healthy, ScadaTime.NowMs());
            }
            finally { _probeGate.Release(); }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _probes[key] = new RouteProbe(false, ScadaTime.NowMs());
            logger.LogDebug(ex, "采集路径探活失败：{Device} {Path}", device.Name, PathLabel(device, pathId));
        }
        finally { _probing.TryRemove(key, out _); }
    }

    // 回切与切出使用同一套品质门槛。官方缓存在备路径运行时反映的是当前活动路径，
    // 因此对非活动路径做短时、非发布的协议读取；路径走网关时改看网关租约/会话，主机不对 PLC 做 TCP 探活。
    // 探活在评估循环之外异步进行，不会拖死 1 秒 Tick。并发不超过 2。
    private async Task<bool> MeasureRouteHealthAsync(Device device, DeviceAcquisitionRoute route, CancellationToken ct)
    {
        if (route.GatewayId is int gatewayId)
        {
            var health = services?.GetService(typeof(IGatewaySessionHealth)) as IGatewaySessionHealth;
            return health?.IsHealthy(gatewayId) == true;
        }
        if (drivers is null || plans is null) return false;
        var applied = DeviceAcquisitionRules.Apply(device, route);
        var tags = config.TagsOfDevice(device.Id).Where(x => x.Kind == TagKind.Physical).ToList();
        if (tags.Count == 0) return false;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Math.Clamp(applied.TimeoutMs, 500, 5_000));
        await using var driver = drivers.Create(applied);
        await driver.ConnectAsync(applied, timeout.Token);
        var values = await driver.ReadAsync(applied, plans.Build(applied, tags), timeout.Token);
        var byId = values.ToDictionary(x => x.TagId);
        var good = 0;
        foreach (var tag in tags)
        {
            if (byId.TryGetValue(tag.Id, out var value) && value.Quality == TagQuality.Good)
                good++;
        }
        return IsSampleHealthy(tags.Count, good);
    }

    private readonly record struct RouteProbe(bool Healthy, long Ts);
}
