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
    private readonly ConcurrentDictionary<int, int> _active = new();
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
            List<(int DeviceId, int PathId, string Reason)> raised;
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
        List<(int DeviceId, int PathId, string Reason)> raised = [];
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

    private List<(int DeviceId, int PathId, string Reason)> ApplyRows(IReadOnlyList<DeviceAcquisitionState> rows)
    {
        var raised = new List<(int DeviceId, int PathId, string Reason)>();
        var keep = new HashSet<int>();
        foreach (var row in rows)
        {
            var pathId = ResolvedPathId(row);
            var had = _active.TryGetValue(row.DeviceId, out var previous);
            _active[row.DeviceId] = pathId;
            keep.Add(row.DeviceId);
            if (had && previous != pathId)
                raised.Add((row.DeviceId, pathId, row.Reason ?? "采集路径已与运行库对账"));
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

    private void NotifyPathChanges(IEnumerable<(int DeviceId, int PathId, string Reason)> changes)
    {
        foreach (var change in changes)
        {
            MarkOfficialUncertain(change.DeviceId, change.Reason);
            var kind = change.PathId == DeviceAcquisitionRules.PrimaryPathId ? AcquisitionPathKind.Primary : AcquisitionPathKind.Standby;
            PathChanged?.Invoke(change.DeviceId, kind, change.Reason);
        }
    }

    private void MarkOfficialUncertain(int deviceId, string reason)
    {
        var now = ScadaTime.NowMs();
        foreach (var tag in config.TagsOfDevice(deviceId))
        {
            var previous = cache.Get(tag.Id);
            var value = new TagValue(tag.Id, previous?.Value ?? 0, TagQuality.Uncertain, now, previous?.SourceTs, reason, tag.CalculationRevision, previous?.Text, previous?.Simulated ?? false,
                previous?.DataType ?? tag.DataType, previous?.Unit ?? tag.Unit, previous?.Source ?? $"device:{deviceId}", previous?.Sequence);
            cache.Set(value);
            Bus?.Publish(value);
        }
    }

    internal async Task TickAsync(CancellationToken ct)
    {
        var enabled = config.Devices.Where(x => x.Enabled).ToList();
        // 没有备路径时这一轮不会改运行库。跳过上下文，也不要空转版本号：
        // 历史归档用版本号判断路径是否变化，每秒加一会使它每秒重载测点归属。
        if (!enabled.Any(DeviceAcquisitionRules.HasStandby))
            return;
        var now = ScadaTime.NowMs();
        try
        {
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var raised = new List<(int DeviceId, int PathId, string Reason)>();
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
        bool localCollectionEnabled = true, Func<int, bool>? isCandidateUnhealthy = null)
    {
        if (!DeviceAcquisitionRules.HasStandby(device)) return null;
        var failover = Math.Clamp(device.FailoverHoldMs <= 0 ? DeviceAcquisitionRules.DefaultFailoverHoldMs : device.FailoverHoldMs,
            DeviceAcquisitionRules.MinHoldMs, DeviceAcquisitionRules.MaxHoldMs);
        var switchback = Math.Max(failover, device.SwitchbackHoldMs <= 0 ? DeviceAcquisitionRules.DefaultSwitchbackHoldMs : device.SwitchbackHoldMs);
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
                next = (pathId, $"当前采集路径持续离线或坏品质超过 {failover} 毫秒，切到{label}");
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
        var raised = new List<(int DeviceId, int PathId, string Reason)>();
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
            if (Switch(runtime, peer, state, peerTarget, reasonText, user, now))
                raised.Add((peer.Id, peerTarget, state.Reason ?? reasonText));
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
        List<(int DeviceId, int PathId, string Reason)> raised, long now, bool localCollectionEnabled, CancellationToken ct)
    {
        var members = group.Where(DeviceAcquisitionRules.HasStandby).ToList();
        if (members.Count == 0) return;
        var shared = group.Count > 1;
        if (shared && group.Any(x => !DeviceAcquisitionRules.SameStandbyRoute(members[0], x)))
            return;

        var decisions = new List<(Device Device, DeviceAcquisitionState State, (int PathId, string Reason)? Next)>();
        foreach (var device in members)
        {
            var state = await LoadStateAsync(runtime, device, now, ct);
            var current = DeviceAcquisitionRules.ResolveStatePathId(device, state);
            state.ActivePathId = current;
            state.ActivePath = current == DeviceAcquisitionRules.PrimaryPathId ? AcquisitionPathKind.Primary : AcquisitionPathKind.Standby;
            _active[device.Id] = current;
            var activeHealthy = IsRouteHealthy(device, now);
            if (current != DeviceAcquisitionRules.PrimaryPathId)
                RequestProbe(device, DeviceAcquisitionRules.PrimaryPathId, ct);
            var nextId = DeviceAcquisitionRules.NextFailoverPathId(device, current, localCollectionEnabled);
            if (nextId is int candidate) RequestProbe(device, candidate, ct);
            var primaryHealthy = current == DeviceAcquisitionRules.PrimaryPathId ? activeHealthy : IsProbedHealthy(device.Id, DeviceAcquisitionRules.PrimaryPathId, now);
            var next = Evaluate(device, state, activeHealthy, primaryHealthy, now, localCollectionEnabled,
                pathId => IsProbedUnhealthy(device.Id, pathId, now));
            decisions.Add((device, state, next));
        }

        if (!shared)
        {
            foreach (var (device, state, next) in decisions)
            {
                if (next is null) continue;
                if (Switch(runtime, device, state, next.Value.PathId, next.Value.Reason, "system", now))
                    raised.Add((device.Id, next.Value.PathId, next.Value.Reason));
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
                if (Switch(runtime, device, state, peerPath, reason, "system", now))
                    raised.Add((device.Id, peerPath, reason));
            }
            return;
        }

        if (decisions.All(x => x.Next is { PathId: DeviceAcquisitionRules.PrimaryPathId }))
        {
            var reason = decisions[0].Next!.Value.Reason + "（共享通道一并切换）";
            foreach (var (device, state, _) in decisions)
                if (Switch(runtime, device, state, DeviceAcquisitionRules.PrimaryPathId, reason, "system", now))
                    raised.Add((device.Id, DeviceAcquisitionRules.PrimaryPathId, reason));
        }
    }

    private bool Switch(RuntimeDbContext runtime, Device device, DeviceAcquisitionState state, int pathId, string reason, string user, long now)
    {
        var locking = pathId != DeviceAcquisitionRules.PrimaryPathId && !string.Equals(user, "system", StringComparison.Ordinal);
        var current = DeviceAcquisitionRules.ResolveStatePathId(device, state);
        if (current == pathId && _active.TryGetValue(device.Id, out var known) && known == pathId && state.ManualLock == locking)
            return false;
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
        return true;
    }

    internal static int StaleMs(Device device) => Math.Max(device.PollIntervalMs * 3, 3_000);

    internal static bool IsSampleHealthy(int physicalCount, int goodCount) =>
        physicalCount > 0 && goodCount * 2 >= physicalCount;

    private bool IsRouteHealthy(Device device, long now)
    {
        var physical = config.TagsOfDevice(device.Id).Where(x => x.Kind == TagKind.Physical).ToList();
        if (physical.Count == 0) return false;
        var staleMs = StaleMs(device);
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
