using System.Collections.Concurrent;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Acquisition;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data;
using Scada.Data.Auditing;
using Scada.Engine.History;

namespace Scada.Server.Services;

public sealed class GatewayRequestException(int statusCode, string message, string code = "request_rejected") : Exception(message)
{ public int StatusCode { get; } = statusCode; public string Code { get; } = code; }
public sealed record GatewayCaller(int Id, string KeyStamp);
public sealed record GatewayAdminInfo(int Id, string Name, bool Enabled, bool Connected, long LastSeenTs, long LeaseUntilTs,
    string? AgentVersion, string? AppliedRevision, int DeviceCount, long PendingBatches, long PendingBytes, long? OldestPendingTs,
    long InboxBatches, long InboxBytes, string? Error, string CurrentRevision, bool ConfigurationConfirmed, int EnabledDeviceCount,
    IReadOnlyList<string> Capabilities, string AdminRevision, long ServerTs, string? ReportedError, string? InboxError,
    long DeadLetterBatches, long DeadLetterBytes, GatewayStorageReport? Storage = null,
    GatewayHostHealth? Health = null, GatewayKeyRotationInfo? KeyRotation = null);
public sealed record GatewayKeyRotationIssue(string Token, long ExpiresTs);
public sealed record GatewayDeadLetterInfo(int GatewayId, Guid StreamId, long Sequence, int DeviceId, string Revision,
    long ReceivedTs, long FailedTs, int Attempts, string? Error, int PayloadBytes, string? PayloadJson);
public sealed record GatewayAssignmentCondition(int? GatewayId, long DisabledSinceTs);
public sealed record GatewayAssignmentInfo(int DeviceId, string DeviceName, int? GatewayId, string? GatewayName, bool Enabled,
    long DisabledSinceTs, bool CanMove, string? BlockReason, int? ActiveGatewayId = null, string? ActiveGatewayName = null);
public sealed record GatewayManagedDevice(int Id, string Name, ProtocolType Protocol, bool Enabled, int TagCount, bool Online, string? Error, long LastPollTs, bool ConfiguredStandby = false,
    DeviceState? State = null, string? StateReason = null);

// 职责拆分：
//   .Catalog.cs   管理面网关 CRUD、设备分配、配置快照
//   .Sessions.cs  握手/配置下发/心跳/断开/数据包受理
//   .Ingest.cs    持久收件箱的认领、写历史、失败重试与死信
//   .Commands.cs  控制命令下发与确认
//   .Engineering.cs 工程调试请求与回复
//   .DeadLetterReplay.cs 死信重放预览与执行
//   .DeviceAlarms.cs 网关设备健康与报警联动
// 本文件只保留装配、生命周期、采集路径与共享状态。
public sealed partial class GatewayCenterService : BackgroundService, IGatewaySessionHealth
{
    private readonly IDbContextFactory<ConfigDbContext> _factory;
    private readonly IDbContextFactory<RuntimeDbContext> _runtime;
    private readonly IDeviceCredentials _credentials;
    private readonly IConfigSnapshot _config;
    private readonly IRealtimeCache _cache;
    private readonly IRealtimeBus _bus;
    private readonly IGatewayHistoryWriter _history;
    private readonly ILocalCollector _local;
    private readonly GatewaySettings _settings;
    private readonly ILogger<GatewayCenterService> _logger;
    private readonly TimeProvider _clock;
    private readonly IAlarmNotifier? _alarmNotifier;
    private readonly INodeRole? _role;
    private readonly IDeviceAcquisitionPaths _paths;
    private readonly IDeviceStateChangeSink? _stateSink;
    private readonly Scada.Server.Auth.GatewayMtlsTrustStore? _mtlsTrust;
    private readonly ConcurrentDictionary<int, DeviceStateTracker> _gatewayStateTrackers = new();
    private readonly bool _localCollectionEnabled;
    private readonly SemaphoreSlim _mutations = new(1, 1);
    private readonly ConcurrentDictionary<int, (Guid? SessionId, long Until, bool Enabled, string? Applied)> _leases = new();
    private readonly ConcurrentDictionary<int, (int Version, string Hash)> _revisions = new();
    private readonly ConcurrentDictionary<int, CollectorDeviceStatus> _deviceStatuses = new();
    private readonly GatewayDeadLetterService _deadLetters;
    private readonly Scada.Engine.Alarms.DeviceAlarmOccupancy? _occupancy;

    public GatewayCenterService(IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, IDeviceCredentials credentials, IConfigSnapshot config,
        IRealtimeCache cache, IRealtimeBus bus, IGatewayHistoryWriter history, ILocalCollector local, IOptions<GatewaySettings> settings,
        ILogger<GatewayCenterService> logger, TimeProvider? clock = null, IAlarmNotifier? alarmNotifier = null, INodeRole? role = null, IDeviceAcquisitionPaths? paths = null,
        IOptions<ScadaSettings>? scadaSettings = null, Scada.Engine.Alarms.DeviceAlarmOccupancy? occupancy = null, IDeviceStateChangeSink? stateSink = null,
        Scada.Server.Auth.GatewayMtlsTrustStore? mtlsTrust = null)
    { _mtlsTrust = mtlsTrust; _stateSink = stateSink; _role = role; _paths = paths ?? PrimaryDeviceAcquisitionPaths.Instance; _factory = factory; _deadLetters = new GatewayDeadLetterService(factory, runtimeFactory); _occupancy = occupancy;
        _runtime = runtimeFactory; _credentials = credentials; _config = config; _cache = cache; _bus = bus; _history = history; _local = local; _settings = settings.Value; _logger = logger; _clock = clock ?? TimeProvider.System; _alarmNotifier = alarmNotifier;
        _localCollectionEnabled = scadaSettings?.Value.LocalCollectionEnabled ?? true;
        _paths.PathChanged += OnAcquisitionPathChanged; }
    private void OnAcquisitionPathChanged(int deviceId, AcquisitionPathKind path, string reason)
    {
        _local.RequestReload();
        _ = RefreshAcquisitionAssignmentsAsync(deviceId);
        _ = SettleCommandsAfterPathChangeAsync(deviceId);
        _ = SettleEngineeringAfterPathChangeAsync(deviceId);
    }
    public async Task RefreshAcquisitionAssignmentsAsync(int deviceId, CancellationToken ct = default)
    {
        try
        {
            if (!_config.TryGetDevice(deviceId, out var device)) return;
            var ids = new HashSet<int>();
            if (device.GatewayId is int g) ids.Add(g);
            foreach (var path in DeviceAcquisitionRules.ExtraPaths(device))
                if (path.GatewayId is int s) ids.Add(s);
            if (ids.Count == 0) return;
            await _mutations.WaitAsync(ct);
            try
            {
                await using var db = await _factory.CreateDbContextAsync(ct);
                foreach (var id in ids) await BuildConfigurationAsync(db, id, ct, recordRevision: true);
                await db.SaveChangesAsync(ct);
            }
            finally { _mutations.Release(); }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "刷新设备 {DeviceId} 采集路径后的网关配置失败", deviceId);
        }
    }
    private List<Device> ActiveDevicesFor(IEnumerable<Device> candidates, int gatewayId) =>
        candidates.Where(x => _paths.Resolve(x).GatewayId == gatewayId).Select(x => _paths.Apply(x)).OrderBy(x => x.Id).ToList();
    private long Now => _clock.GetUtcNow().ToUnixTimeMilliseconds();
    // 实现已移到 GatewayRules；保留这个公开入口是因为测试与外部调用方按类名引用它。
    public static string TokenHash(string token) => GatewayRules.TokenHash(token);
    private static string NewToken() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public Task<(IReadOnlyList<GatewayDeadLetterInfo> Items, bool HasMore)> ListDeadLettersAsync(int gatewayId, CancellationToken ct,
        long? beforeTs = null, long? beforeSequence = null, Guid? beforeStream = null, int? take = null) =>
        _deadLetters.ListAsync(gatewayId, ct, beforeTs, beforeSequence, beforeStream, take);

    // 排序是失败时间、序号、数据流。同一时间同一序号时，数据流按文本序接在后面，避免翻页时漏掉或重复。

    public Task<GatewayDeadLetterInfo?> GetDeadLetterAsync(int gatewayId, Guid streamId, long sequence, CancellationToken ct) =>
        _deadLetters.GetAsync(gatewayId, streamId, sequence, ct);

    public async Task DiscardDeadLetterAsync(int gatewayId, Guid streamId, long sequence, int userId, string userName, CancellationToken ct)
    {
        await _mutations.WaitAsync(ct);
        try
        {
            await using var runtime = await OpenRuntimeAsync(ct); await using var runtimeTx = await runtime.Database.BeginTransactionAsync(ct);
            var row = await runtime.GatewayInbox.FirstOrDefaultAsync(x => x.GatewayId == gatewayId && x.StreamId == streamId && x.Sequence == sequence, ct);
            if (row is null) throw new GatewayRequestException(404, "死信不存在");
            if (row.DeadLetteredTs is null) throw new GatewayRequestException(409, "该批次不是死信，不能在此删除");
            runtime.GatewayInbox.Remove(row);
            // 死信与审计都在运行库：同一个事务提交，不会出现「已删除但审计没写」，
            // 也不再为此另开配置库写事务（配置库被锁时会让删除已生效却对调用方报错）。
            runtime.OperationLogs.Add(new OperationLog
            {
                UserId = userId, UserName = userName, Ts = Now, Action = $"删除网关 #{gatewayId} 死信：数据流 {streamId:N} 序号 {sequence}",
                Result = "成功", TargetType = "GatewayInbox", TargetId = $"{streamId:N}/{sequence}",
                CorrelationId = Scada.Core.Security.CorrelationContext.Current
            });
            await runtime.SaveChangesAsync(ct); await runtimeTx.CommitAsync(ct);
        }
        finally { _mutations.Release(); }
    }

    public IReadOnlyList<CollectorDeviceStatus> GetStatuses()
    {
        var now = Now;
        return _config.Devices.Where(x => x.Enabled && _paths.Resolve(x).GatewayId != null).Select(device =>
        {
            var tags = _config.Tags.Where(x => x.DeviceId == device.Id).ToList();
            var gatewayId = _paths.Resolve(device).GatewayId!.Value;
            _leases.TryGetValue(gatewayId, out var lease); _revisions.TryGetValue(gatewayId, out var revision);
            _deviceStatuses.TryGetValue(device.Id, out var reported);
            _deviceHealth.TryGetValue(device.Id, out var health);
            var connected = lease.Enabled && lease.SessionId != null && lease.Until > now;
            var ready = connected && revision.Version == _config.Version && lease.Applied == revision.Hash;
            var online = ready && health?.GatewayId == gatewayId && health.SessionId == lease.SessionId && health.ObservedRevision == revision.Hash
                && Fresh(health.ReceivedTs, now, _settings.LeaseSeconds * 1000L) && health.ObservedTs <= now + 1000 && Healthy(health, device);
            var freshHealth = connected && ready && health is not null && health.GatewayId == gatewayId && health.SessionId == lease.SessionId
                && health.ObservedRevision == revision.Hash && Fresh(health.ReceivedTs, now, _settings.LeaseSeconds * 1000L) && health.ObservedTs <= now + 1000;
            var error = online ? health?.Error
                : !connected ? "网关未连接或租约已过期"
                : !ready ? "等待网关确认当前配置"
                : health?.Error ?? "等待当前会话的新鲜设备状态";
            // 把通讯中断、网关配置未确认与网关队列满分开：网关队列满通常出现在已连接设备的健康报错里。
            var cause = online
                ? DeviceErrorClassifier.Classify(health?.Error)
                : !connected ? DeviceErrorCause.Communication
                : !ready ? DeviceErrorCause.ConfigurationMismatch
                : DeviceErrorClassifier.Classify(error);
            // 统一设备状态（评审项 05）：网关代采设备与本地采集设备使用同一套九态表达和同一种变更记录。
            DeviceState state; string trigger, reason; string? recoveryAction;
            if (!connected) { state = DeviceState.Disconnected; trigger = "gateway_disconnected"; reason = "网关未连接或租约已过期"; recoveryAction = "等待网关重新连接并续租"; }
            else if (!ready) { state = DeviceState.Recovering; trigger = "gateway_config_unconfirmed"; reason = "等待网关确认当前配置"; recoveryAction = "网关确认配置后恢复设备判定"; }
            else if (online)
            {
                if (string.IsNullOrWhiteSpace(health?.Error)) { state = DeviceState.Connected; trigger = "gateway_poll_ok"; reason = "网关代采正常"; recoveryAction = null; }
                else { state = DeviceState.Degraded; trigger = "gateway_poll_degraded"; reason = "网关代采存在告警：" + health!.Error; recoveryAction = null; }
            }
            else if (!freshHealth) { state = DeviceState.Recovering; trigger = "awaiting_fresh_health"; reason = "等待当前会话的新鲜设备状态"; recoveryAction = "等待网关下一次心跳上报设备状态"; }
            else if (cause is DeviceErrorCause.Storage or DeviceErrorCause.GatewayQueueFull) { state = DeviceState.Degraded; trigger = "gateway_storage_paused"; reason = "网关存储暂停或队列积压，设备采集暂缓"; recoveryAction = "网关存储恢复后自动继续"; }
            else if (cause == DeviceErrorCause.ConfigurationMismatch) { state = DeviceState.Faulted; trigger = "gateway_config_mismatch"; reason = "设备配置与网关确认的配置不一致"; recoveryAction = "核对设备配置并等待网关确认"; }
            else { state = DeviceState.Disconnected; trigger = "gateway_device_offline"; reason = error ?? "设备通信中断"; recoveryAction = "等待网关自动重连设备"; }
            var status = new CollectorDeviceStatus(device.Id, device.Name, online, error,
                health?.LastPollTs ?? 0, reported?.LastCycleMs ?? 0, tags.Count, reported?.ReconnectAttempts ?? 0, reported?.CommFailures ?? 0,
                health?.ObservedTs, cause, State: state, StateReason: reason, StateChangedTs: now, RecoveryAction: recoveryAction, Operator: "system");
            if (tags.Count > 0) TrackGatewayState(device, state, trigger, reason, error, recoveryAction, now);
            return status;
        }).Where(x => x.TagCount > 0).ToList();
    }

    // 网关代采状态由快照归并得到：只在状态真正变化时由状态机产出记录，重复心跳不会产生重复状态变更。
    private void TrackGatewayState(Device device, DeviceState target, string trigger, string reason, string? error, string? recoveryAction, long now)
    {
        var tracker = _gatewayStateTrackers.GetOrAdd(device.Id, id => new DeviceStateTracker(DeviceState.Created, id, device.Name, "gateway", change =>
        {
            try { _stateSink?.Record(change); }
            catch { /* 状态记录旁路失败不能影响网关状态查询 */ }
        }));
        if (tracker.State == target) return;
        var evt = DeviceStateMachine.EventLeadingTo(tracker.State, target);
        if (evt is null && tracker.State == DeviceState.Disabled)
        {
            tracker.Reset(DeviceState.Created);
            evt = DeviceStateMachine.EventLeadingTo(DeviceState.Created, target);
        }
        if (evt is { } e) tracker.Apply(e, trigger, reason, error, recoveryAction, "system", now);
    }

    private async Task<ConfigDbContext> OpenAsync(CancellationToken ct)
    {
        var db = await _factory.CreateDbContextAsync(ct);
        try { await db.Database.OpenConnectionAsync(ct); await db.Database.ExecuteSqlRawAsync("PRAGMA synchronous=FULL", ct); return db; }
        catch { await db.DisposeAsync(); throw; }
    }
    private async Task<RuntimeDbContext> OpenRuntimeAsync(CancellationToken ct)
    {
        var db = await _runtime.CreateDbContextAsync(ct);
        try { await db.Database.OpenConnectionAsync(ct); await db.Database.ExecuteSqlRawAsync("PRAGMA synchronous=FULL", ct); return db; }
        catch { await db.DisposeAsync(); throw; }
    }
    public bool IsHealthy(int gatewayId) =>
        _leases.TryGetValue(gatewayId, out var lease) && lease.Enabled && lease.SessionId is not null && lease.Until > Now;

    private void Remember(AcquisitionGateway gateway) => _leases[gateway.Id] = (gateway.SessionId, gateway.LeaseUntilTs, gateway.Enabled, gateway.AppliedRevision);
    private static string Name(string? name) => name?.Trim() is string value && value.Length is > 0 and <= 100 ? value : throw new GatewayRequestException(400, "网关名称须为 1～100 个字符");
    private void Audit(RuntimeDbContext runtime, int id, string name, string action, string? commandId = null) =>
        runtime.OperationLogs.Add(new()
        {
            UserId = id, UserName = name, Ts = Now, Action = action, Result = "成功", CommandId = commandId,
            CorrelationId = Scada.Core.Security.CorrelationContext.Current
        });
    // 管理面配置写入的审计：随配置事务一起提交。原先写运行库、提交后再存审计，
    // 运行库被锁时接口返回失败但网关已经改好，重试还会撞「名称已存在」。
    private void AuditChange(ConfigDbContext db, int id, string name, string action) =>
        AuditOutbox.Enqueue(db, new OperationLog
        {
            UserId = id, UserName = name, Ts = Now, Action = action, Result = "成功",
            CorrelationId = Scada.Core.Security.CorrelationContext.Current
        });

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.WhenAll(ProcessInboxAsync(stoppingToken), MonitorDeviceAlarmsAsync(stoppingToken));
}
