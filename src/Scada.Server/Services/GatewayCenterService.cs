using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Acquisition;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data;
using Scada.Data.Infrastructure;
using Scada.Engine.History;
using HistoryValue = Scada.Core.Models.HistoryValue;

using static Scada.Server.Services.GatewayRules;

namespace Scada.Server.Services;

public sealed class GatewayRequestException(int statusCode, string message, string code = "request_rejected") : Exception(message)
{ public int StatusCode { get; } = statusCode; public string Code { get; } = code; }
public sealed record GatewayCaller(int Id, string KeyStamp);
public sealed record GatewayAdminInfo(int Id, string Name, bool Enabled, bool Connected, long LastSeenTs, long LeaseUntilTs,
    string? AgentVersion, string? AppliedRevision, int DeviceCount, long PendingBatches, long PendingBytes, long? OldestPendingTs,
    long InboxBatches, long InboxBytes, string? Error, string CurrentRevision, bool ConfigurationConfirmed, int EnabledDeviceCount,
    IReadOnlyList<string> Capabilities, string AdminRevision, long ServerTs, string? ReportedError, string? InboxError,
    long DeadLetterBatches, long DeadLetterBytes);
public sealed record GatewayDeadLetterInfo(int GatewayId, Guid StreamId, long Sequence, int DeviceId, string Revision,
    long ReceivedTs, long FailedTs, int Attempts, string? Error, int PayloadBytes, string? PayloadJson);
public sealed record GatewayAssignmentCondition(int? GatewayId, long DisabledSinceTs);
public sealed record GatewayAssignmentInfo(int DeviceId, string DeviceName, int? GatewayId, string? GatewayName, bool Enabled,
    long DisabledSinceTs, bool CanMove, string? BlockReason, int? ActiveGatewayId = null, string? ActiveGatewayName = null);
public sealed record GatewayManagedDevice(int Id, string Name, ProtocolType Protocol, bool Enabled, int TagCount, bool Online, string? Error, long LastPollTs, bool ConfiguredStandby = false);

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
        IOptions<ScadaSettings>? scadaSettings = null, Scada.Engine.Alarms.DeviceAlarmOccupancy? occupancy = null)
    { _role = role; _paths = paths ?? PrimaryDeviceAcquisitionPaths.Instance; _factory = factory; _deadLetters = new GatewayDeadLetterService(factory, runtimeFactory); _occupancy = occupancy;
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

    public async Task<IReadOnlyList<GatewayAdminInfo>> ListAsync(CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        await db.Database.OpenConnectionAsync(ct);
        await using var transaction = SqliteTx.BeginDeferred(db);
        await db.Database.UseTransactionAsync(transaction, ct);
        var gateways = await db.Gateways.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);
        var devices = await db.Devices.AsNoTracking().IncludeAcquisitionPaths().Where(x => x.GatewayId != null || x.AcquisitionPaths.Any(path => path.GatewayId != null)).OrderBy(x => x.Id).ToListAsync(ct);
        var ids = devices.Select(x => x.Id).ToArray();
        var tags = await db.Tags.AsNoTracking().Where(x => x.DeviceId.HasValue && ids.Contains(x.DeviceId.Value)).OrderBy(x => x.Id).ToListAsync(ct);
        var tagGroups = tags.ToLookup(x => x.DeviceId);
        await using var runtime = await _runtime.CreateDbContextAsync(ct);
        var inbox = await runtime.GatewayInbox.Where(x => x.DeadLetteredTs == null).GroupBy(x => x.GatewayId)
            .Select(g => new { Id = g.Key, Count = g.LongCount(), Bytes = g.Sum(x => (long)x.PayloadBytes) }).ToDictionaryAsync(x => x.Id, ct);
        var failures = (await runtime.GatewayInbox.Where(x => x.DeadLetteredTs == null && x.ProcessingError != null)
            .Select(x => new { x.GatewayId, x.ProcessingError }).ToListAsync(ct)).GroupBy(x => x.GatewayId).ToDictionary(x => x.Key, x => x.First().ProcessingError);
        var deadLetters = await runtime.GatewayInbox.Where(x => x.DeadLetteredTs != null).GroupBy(x => x.GatewayId)
            .Select(g => new { Id = g.Key, Count = g.LongCount(), Bytes = g.Sum(x => (long)x.PayloadBytes) }).ToDictionaryAsync(x => x.Id, ct);
        var now = Now;
        var result = gateways.Select(x =>
        {
            var assigned = ActiveDevicesFor(devices, x.Id).ToArray(); var revision = ConfigurationMetadata(assigned, assigned.SelectMany(d => tagGroups[d.Id]).OrderBy(t => t.Id).ToArray()).Revision;
            var connected = x.Enabled && x.SessionId != null && x.LeaseUntilTs > now;
            return new GatewayAdminInfo(x.Id, x.Name, x.Enabled, connected, x.LastSeenTs, x.LeaseUntilTs, x.AgentVersion, x.AppliedRevision,
                assigned.Length, x.PendingBatches, x.PendingBytes, x.OldestPendingTs, inbox.GetValueOrDefault(x.Id)?.Count ?? 0, inbox.GetValueOrDefault(x.Id)?.Bytes ?? 0,
                failures.GetValueOrDefault(x.Id) ?? x.LastError, revision, connected && x.AppliedRevision == revision, assigned.Count(d => d.Enabled),
                JsonSerializer.Deserialize<string[]>(x.CapabilitiesJson, GatewayProtocol.Json) ?? [], AdminRevision(x), now, x.LastError, failures.GetValueOrDefault(x.Id),
                deadLetters.GetValueOrDefault(x.Id)?.Count ?? 0, deadLetters.GetValueOrDefault(x.Id)?.Bytes ?? 0);
        }).ToArray();
        await transaction.CommitAsync(ct); return result;
    }

    public async Task<(int Id, string Token)> CreateAsync(string name, int userId, string userName, CancellationToken ct)
    {
        name = Name(name); var token = NewToken(); await _mutations.WaitAsync(ct);
        try
        {
            await using var db = await OpenAsync(ct); await using var tx = await db.Database.BeginTransactionAsync(ct);
            await using var runtime = await _runtime.CreateDbContextAsync(ct);
            if (await db.Gateways.AnyAsync(x => x.Name == name, ct)) throw new GatewayRequestException(409, "网关名称已存在");
            var gateway = new AcquisitionGateway { Name = name, TokenHash = TokenHash(token) }; db.Gateways.Add(gateway);
            Audit(runtime, userId, userName, $"创建采集网关：{name}"); await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); await runtime.SaveChangesAsync(ct); return (gateway.Id, token);
        }
        finally { _mutations.Release(); }
    }

    public async Task<string?> ChangeAsync(int id, string? name, bool? enabled, bool rotateKey, bool release, int userId, string userName, CancellationToken ct, string? expectedRevision = null)
    {
        if (name is not null) name = Name(name);
        await _mutations.WaitAsync(ct);
        try
        {
            await using var db = await OpenAsync(ct); await using var tx = await db.Database.BeginTransactionAsync(ct);
            await using var runtime = await _runtime.CreateDbContextAsync(ct);
            var gateway = await db.Gateways.SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new GatewayRequestException(404, "网关不存在");
            if (expectedRevision is not null && expectedRevision != AdminRevision(gateway)) throw new GatewayRequestException(409, "网关管理状态已变化，请刷新并重新核对", "gateway_changed");
            if (name is not null && await db.Gateways.AnyAsync(x => x.Id != id && x.Name == name, ct)) throw new GatewayRequestException(409, "网关名称已存在");
            if (name is not null) gateway.Name = name; if (enabled is not null) gateway.Enabled = enabled.Value;
            string? token = null;
            if (rotateKey) { token = NewToken(); gateway.TokenHash = TokenHash(token); }
            if (rotateKey || release || enabled == false)
            { gateway.SessionId = null; gateway.InstanceId = null; gateway.ActiveStreamId = null; gateway.LeaseUntilTs = 0; gateway.AppliedRevision = null; }
            Audit(runtime, userId, userName, $"{(rotateKey ? "轮换网关密钥" : release ? "释放网关会话" : "修改采集网关")}：#{id} {gateway.Name}");
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); await runtime.SaveChangesAsync(ct); Remember(gateway); return token;
        }
        finally { _mutations.Release(); }
    }

    public async Task AssignAsync(int deviceId, int? gatewayId, int userId, string userName, CancellationToken ct, GatewayAssignmentCondition? condition = null)
    {
        await _mutations.WaitAsync(ct);
        try
        {
            await using var db = await OpenAsync(ct); await using var tx = await db.Database.BeginTransactionAsync(ct);
            await using var runtime = await _runtime.CreateDbContextAsync(ct);
            var device = await db.Devices.Include(x => x.AcquisitionPaths).SingleOrDefaultAsync(x => x.Id == deviceId, ct) ?? throw new GatewayRequestException(404, "设备不存在");
            if (condition is not null && (condition.GatewayId != device.GatewayId || condition.DisabledSinceTs != device.DisabledSinceTs))
                throw new GatewayRequestException(409, "设备采集位置或停用状态已变化，请刷新后重新核对", "assignment_changed");
            if (device.GatewayId == gatewayId) return;
            if (gatewayId is not null && device.SimulationEnabled) throw new GatewayRequestException(409, "仿真设备不能分配给网关，请先关闭仿真");
            var block = await AssignmentBlockAsync(db, device, ct); if (block is not null) throw new GatewayRequestException(409, block);
            if (gatewayId is not null && !await db.Gateways.AnyAsync(x => x.Id == gatewayId && x.Enabled, ct)) throw new GatewayRequestException(409, "目标网关不存在或已停用");
            device.GatewayId = gatewayId; Audit(runtime, userId, userName, $"切换设备采集位置：#{deviceId} → {(gatewayId is null ? "本地" : $"网关 #{gatewayId}")}");
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); await runtime.SaveChangesAsync(ct);
            _deviceStatuses.TryRemove(deviceId, out _);
        }
        finally { _mutations.Release(); }
    }

    public async Task<GatewaySession> HelloAsync(GatewayCaller caller, GatewayHello hello, CancellationToken ct)
    {
        if (hello.Version != GatewayProtocol.Version || hello.InstanceId == Guid.Empty || hello.StreamId == Guid.Empty || string.IsNullOrWhiteSpace(hello.AgentVersion) || hello.AgentVersion.Length > 64
            || !GatewayProtocol.ValidCapabilities(hello.Capabilities))
            throw new GatewayRequestException(400, "网关版本、进程或数据流标识无效");
        await _mutations.WaitAsync(ct);
        try
        {
            await using var db = await OpenAsync(ct); await using var tx = await db.Database.BeginTransactionAsync(ct); var gateway = await AuthorizedAsync(db, caller, ct);
            await using var runtime = await _runtime.CreateDbContextAsync(ct);
            var now = Now;
            if (gateway.SessionId is not null && gateway.LeaseUntilTs > now)
            {
                if (gateway.InstanceId != hello.InstanceId || gateway.ActiveStreamId != hello.StreamId) throw new GatewayRequestException(409, "此网关已有活动进程，请等待租约到期或由管理员释放会话", "session_in_use");
            }
            else { gateway.SessionId = Guid.NewGuid(); gateway.AppliedRevision = null; }
            gateway.InstanceId = hello.InstanceId; gateway.ActiveStreamId = hello.StreamId; gateway.AgentVersion = hello.AgentVersion;
            gateway.CapabilitiesJson = JsonSerializer.Serialize((hello.Capabilities ?? []).Distinct().OrderBy(x => x, StringComparer.Ordinal), GatewayProtocol.Json);
            gateway.LastSeenTs = now; gateway.LeaseUntilTs = now + _settings.LeaseSeconds * 1000L;
            var stream = await runtime.GatewayStreams.FindAsync([caller.Id, hello.StreamId], ct);
            if (stream is null) { stream = new GatewayDataStream { GatewayId = caller.Id, StreamId = hello.StreamId }; runtime.GatewayStreams.Add(stream); }
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); Remember(gateway);
            await runtime.SaveChangesAsync(ct);
            return new(GatewayProtocol.Version, gateway.SessionId!.Value, now, gateway.LeaseUntilTs, stream.ReceivedThrough, [GatewayProtocol.EngineeringCapability]);
        }
        finally { _mutations.Release(); }
    }

    public async Task<GatewayConfiguration> ConfigurationAsync(GatewayCaller caller, Guid sessionId, CancellationToken ct)
        => await ConfigurationUpdateAsync(caller, sessionId, null, ct) ?? throw new InvalidOperationException("配置响应为空");

    public async Task<GatewayConfiguration?> ConfigurationUpdateAsync(GatewayCaller caller, Guid sessionId, string? knownRevision, CancellationToken ct)
    {
        await _mutations.WaitAsync(ct);
        try
        {
            await using var db = await OpenAsync(ct); await using var tx = await db.Database.BeginTransactionAsync(ct);
            await using var runtime = await _runtime.CreateDbContextAsync(ct);
            await SessionAsync(db, caller, sessionId, ct); var configuration = await BuildConfigurationAsync(db, caller.Id, ct);
            if (configuration.Revision == knownRevision)
            { await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return null; }
            var devices = ActiveDevicesFor(await db.Devices.AsNoTracking().IncludeAcquisitionPaths().UsingGateway(caller.Id).ToListAsync(ct), caller.Id);
            var secrets = devices.ToDictionary(x => x.Id, x => !UsesCredentials(x.Protocol) || x.OpcPasswordProtected is null ? null : _credentials.Unprotect(x.OpcPasswordProtected));
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
            return configuration with { Devices = configuration.Devices.Select(x => x with { OpcPassword = secrets[x.Device.Id] }).ToArray() };
        }
        finally { _mutations.Release(); }
    }

    public async Task<GatewaySession> HeartbeatAsync(GatewayCaller caller, Guid sessionId, GatewayHeartbeat heartbeat, CancellationToken ct)
    {
        if (heartbeat.PendingBatches < 0 || heartbeat.PendingBytes < 0 || heartbeat.OldestPendingTs is < 1 || heartbeat.Error?.Length > 1000
            || heartbeat.AppliedRevision is not null && !GatewayProtocol.IsRevision(heartbeat.AppliedRevision) || heartbeat.Devices?.Count > 5000 || !GatewayProtocol.ValidCapabilities(heartbeat.Capabilities))
            throw new GatewayRequestException(400, "网关心跳参数无效");
        await _mutations.WaitAsync(ct);
        try
        {
            await using var db = await OpenAsync(ct); await using var tx = await db.Database.BeginTransactionAsync(ct); var gateway = await SessionAsync(db, caller, sessionId, ct);
            await using var runtime = await _runtime.CreateDbContextAsync(ct);
            if (heartbeat.AppliedRevision is not null && !await db.GatewayConfigurations.AnyAsync(x => x.GatewayId == caller.Id && x.Revision == heartbeat.AppliedRevision, ct))
                throw new GatewayRequestException(409, "配置版本尚未下发给此网关");
            var owned = ActiveDevicesFor(await db.Devices.AsNoTracking().IncludeAcquisitionPaths().UsingGateway(caller.Id).ToListAsync(ct), caller.Id).ToDictionary(x => x.Id);
            if (heartbeat.Devices is not null && (heartbeat.Devices.Any(x => x is null || !owned.ContainsKey(x.DeviceId) || x.LastPollTs < 0 || x.LastPollTs > Now + 120000 || x.StatusTs is < 1 || x.StatusTs > Now + 120000 || !double.IsFinite(x.LastCycleMs) || x.LastCycleMs < 0 || x.ReconnectAttempts < 0 || x.CommFailures < 0 || x.Error?.Length > 1000)
                || heartbeat.Devices.Select(x => x.DeviceId).Distinct().Count() != heartbeat.Devices.Count)) throw new GatewayRequestException(400, "心跳包含无效或不属于此网关的设备状态");
            gateway.AppliedRevision = heartbeat.AppliedRevision; gateway.PendingBatches = heartbeat.PendingBatches; gateway.PendingBytes = heartbeat.PendingBytes;
            if (heartbeat.Capabilities is not null) gateway.CapabilitiesJson = JsonSerializer.Serialize(heartbeat.Capabilities.Distinct().OrderBy(x => x, StringComparer.Ordinal), GatewayProtocol.Json);
            gateway.OldestPendingTs = heartbeat.OldestPendingTs; gateway.LastError = heartbeat.Error; gateway.LastSeenTs = Now; gateway.LeaseUntilTs = Now + _settings.LeaseSeconds * 1000L;
            var stream = await runtime.GatewayStreams.FindAsync([caller.Id, gateway.ActiveStreamId!.Value], ct);
            var health = new List<GatewayDeviceHealth>();
            if (heartbeat.AppliedRevision is not null && heartbeat.Devices?.Count > 0)
            {
                var current = await BuildConfigurationAsync(db, caller.Id, ct, recordRevision: false);
                if (heartbeat.AppliedRevision == current.Revision)
                {
                    var populated = current.Tags.Select(x => x.DeviceId).ToHashSet();
                    foreach (var status in heartbeat.Devices.Where(x => owned[x.DeviceId].Enabled && populated.Contains(x.DeviceId)))
                    {
                        var device = owned[status.DeviceId]; var stale = status.Online && !Fresh(status.LastPollTs, Now, SampleFreshness(device));
                        health.Add(await ObserveAsync(runtime, device, gateway, current.Revision, stale ? Now : status.StatusTs ?? Now,
                            status.Online && !stale, status.LastPollTs, stale ? "网关报告的采集结果已过期" : status.Error, ct));
                    }
                }
            }
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); Remember(gateway);
            await runtime.SaveChangesAsync(ct);
            RememberHealth(health);
            foreach (var status in heartbeat.Devices ?? []) _deviceStatuses[status.DeviceId] = status with { Name = owned[status.DeviceId].Name };
            return new(GatewayProtocol.Version, sessionId, Now, gateway.LeaseUntilTs, stream!.ReceivedThrough, [GatewayProtocol.EngineeringCapability]);
        }
        finally { _mutations.Release(); }
    }

    public async Task<GatewayAcknowledgement> GoodbyeAsync(GatewayCaller caller, Guid sessionId, CancellationToken ct)
    {
        await _mutations.WaitAsync(ct);
        try
        {
            await using var db = await OpenAsync(ct); await using var tx = await db.Database.BeginTransactionAsync(ct);
            var gateway = await SessionAsync(db, caller, sessionId, ct); var stream = gateway.ActiveStreamId!.Value;
            gateway.SessionId = null; gateway.InstanceId = null; gateway.ActiveStreamId = null; gateway.LeaseUntilTs = 0;
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); Remember(gateway); return new(stream, 0);
        }
        finally { _mutations.Release(); }
    }

    public async Task<GatewayAcknowledgement> AcceptAsync(GatewayCaller caller, Guid sessionId, string payload, string expectedHash, CancellationToken ct)
    {
        if (Encoding.UTF8.GetByteCount(payload) > GatewaySettings.MaxPacketBytes) throw new GatewayRequestException(413, "网关数据包过大");
        var actualHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));
        if (!GatewayProtocol.IsRevision(expectedHash) || !string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase)) throw new GatewayRequestException(400, "网关数据摘要不匹配");
        var packet = JsonSerializer.Deserialize<GatewayTelemetry>(payload, GatewayProtocol.Json) ?? throw new GatewayRequestException(400, "网关数据为空"); ValidatePacket(packet, Now);
        await _mutations.WaitAsync(ct);
        try
        {
            await using var db = await OpenAsync(ct); await using var tx = await db.Database.BeginTransactionAsync(ct); var gateway = await SessionAsync(db, caller, sessionId, ct);
            await using var runtime = await OpenRuntimeAsync(ct);
            if (gateway.ActiveStreamId != packet.StreamId) throw new GatewayRequestException(409, "数据流不属于当前会话", "session_expired");
            var stream = await runtime.GatewayStreams.FindAsync([caller.Id, packet.StreamId], ct) ?? throw new GatewayRequestException(409, "数据流尚未注册");
            if (packet.Sequence <= stream.ReceivedThrough)
            {
                if (packet.Sequence == stream.ReceivedThrough && stream.LastPayloadHash != actualHash) throw new GatewayRequestException(409, "相同数据序号的内容已变化");
                return new(packet.StreamId, packet.Sequence);
            }
            if (packet.Sequence > stream.ReceivedThrough + 1 && _role?.ConsumeFailoverGap(caller.Id, packet.StreamId) == true)
            {
                // 主备切换后本机复制的接收序号可能落后于网关已确认的序号：缺口内的数据已在原主机入库并经历史复制同步，这里记审计后接续。
                _logger.LogWarning("主备切换后网关 {Gateway} 数据流序号跳跃：{From} → {To}", caller.Id, stream.ReceivedThrough + 1, packet.Sequence);
                runtime.OperationLogs.Add(new() { UserName = "system", Ts = Now, Result = "成功", Action = $"主备切换后网关 #{caller.Id} 数据序号接续：{stream.ReceivedThrough + 1}～{packet.Sequence - 1} 由原主机接收" });
            }
            else if (packet.Sequence != stream.ReceivedThrough + 1) throw new GatewayRequestException(409, $"数据包乱序，期望序号 {stream.ReceivedThrough + 1}");
            var revision = await db.GatewayConfigurations.AsNoTracking().SingleOrDefaultAsync(x => x.GatewayId == caller.Id && x.Revision == packet.ConfigurationRevision, ct)
                ?? throw new GatewayRequestException(409, "此网关未取得该配置版本");
            var configuration = JsonSerializer.Deserialize<GatewayConfiguration>(revision.SnapshotJson, GatewayProtocol.Json)!;
            var tags = configuration.Tags.Where(x => x.DeviceId == packet.DeviceId).Select(x => x.Id).ToHashSet();
            if (!configuration.Devices.Any(x => x.Device.Id == packet.DeviceId) || packet.Values.Any(x => !tags.Contains(x.TagId))) throw new GatewayRequestException(403, "数据包含未分配给此网关的设备或测点");
            await using var runtimeTx = await runtime.Database.BeginTransactionAsync(ct);
            var bytes = Encoding.UTF8.GetByteCount(payload); var pending = await runtime.GatewayInbox.Where(x => x.DeadLetteredTs == null).SumAsync(x => (long?)x.PayloadBytes, ct) ?? 0;
            if (bytes > _settings.MaxInboxPendingBytes - pending) throw new GatewayRequestException(429, "中心持久收件箱已满，请保留网关数据并稍后重试");
            runtime.GatewayInbox.Add(new() { GatewayId = caller.Id, StreamId = packet.StreamId, Sequence = packet.Sequence, SessionId = sessionId, DeviceId = packet.DeviceId,
                Revision = packet.ConfigurationRevision, PayloadJson = payload, PayloadHash = actualHash, PayloadBytes = bytes, ReceivedTs = Now });
            stream.ReceivedThrough = packet.Sequence; stream.LastPayloadHash = actualHash;
            await runtime.SaveChangesAsync(ct); await runtimeTx.CommitAsync(ct);
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); Remember(gateway); return new(packet.StreamId, packet.Sequence);
        }
        finally { _mutations.Release(); }
    }

    private sealed record PlannedCursor(int TagId, long Ts, double Value, TagQuality Quality, string? Text);
    private sealed record PreparedIngest(GatewayInboxBatch Batch, string Claim, List<HistoryValue> History, List<PlannedCursor> Cursors, GatewayTelemetry Packet);

    public async Task<bool> ProcessOneAsync(CancellationToken ct)
    {
        await _mutations.WaitAsync(ct);
        GatewayInboxBatch? selected = null;
        PreparedIngest? prepared = null;
        var holding = true;
        try
        {
            prepared = await ClaimIngestAsync(ct);
            if (prepared is null) return false;
            selected = prepared.Batch;
            _mutations.Release();
            holding = false;
            await _history.WriteGatewayHistoryAsync(prepared.History, ct);
            await _mutations.WaitAsync(ct);
            holding = true;
            return await FinishIngestAsync(prepared, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (!holding)
            {
                await _mutations.WaitAsync(CancellationToken.None);
                holding = true;
            }
            if (selected is not null && await RecordFailureAsync(selected, ex, ct)) return true;
            throw;
        }
        finally { if (holding) _mutations.Release(); }
    }

    private async Task<PreparedIngest?> ClaimIngestAsync(CancellationToken ct)
    {
        await using var runtime = await OpenRuntimeAsync(ct);
        // 空收件箱是常态：先只读确认有没有待处理批次，再决定要不要拿写锁。
        // 原实现每 200 毫秒无条件 BEGIN IMMEDIATE，等于长期和所有业务写入抢运行库的同一把写锁。
        if (!await runtime.GatewayInbox.AsNoTracking().AnyAsync(x => x.NextAttemptTs <= Now && x.DeadLetteredTs == null, ct))
            return null;
        await using var runtimeTx = await runtime.Database.BeginTransactionAsync(ct);
        // 收件箱在运行库，流进度在配置库，不能跨库 join。先按原来的时间、序号取出可尝试批次，再按 GatewayId+StreamId 对上进度。
        var ready = await runtime.GatewayInbox.AsNoTracking()
            .Where(x => x.NextAttemptTs <= Now && x.DeadLetteredTs == null)
            .OrderBy(x => x.ReceivedTs).ThenBy(x => x.Sequence)
            .Select(x => new { x.GatewayId, x.StreamId, x.Sequence })
            .ToListAsync(ct);
        if (ready.Count == 0) return null;
        await using var db = await OpenAsync(ct);
        var streams = await runtime.GatewayStreams.AsNoTracking().ToListAsync(ct);
        var progress = streams.ToDictionary(x => (x.GatewayId, x.StreamId));
        var chosen = ready.FirstOrDefault(inbox => progress.TryGetValue((inbox.GatewayId, inbox.StreamId), out var matched) && inbox.Sequence == matched.ProcessedThrough + 1);
        if (chosen is null) return null;
        var batch = await runtime.GatewayInbox.FindAsync([chosen.GatewayId, chosen.StreamId, chosen.Sequence], ct);
        if (batch is null) return null;
        var stream = await runtime.GatewayStreams.FindAsync([batch.GatewayId, batch.StreamId], ct) ?? throw new InvalidDataException("网关收件箱数据流缺失");
        if (batch.Sequence != stream.ProcessedThrough + 1) throw new InvalidDataException("网关收件箱处理序号不连续");
        if (TokenHash(batch.PayloadJson) != batch.PayloadHash) throw new InvalidDataException("网关收件箱数据校验失败");
        var packet = JsonSerializer.Deserialize<GatewayTelemetry>(batch.PayloadJson, GatewayProtocol.Json)!;
        var revision = await db.GatewayConfigurations.AsNoTracking().SingleAsync(x => x.GatewayId == batch.GatewayId && x.Revision == batch.Revision, ct);
        var metadata = JsonSerializer.Deserialize<GatewayConfiguration>(revision.SnapshotJson, GatewayProtocol.Json)!;
        var tags = metadata.Tags.ToDictionary(x => x.Id);
        var stored = await runtime.GatewayArchiveCursors.Where(x => x.GatewayId == batch.GatewayId && x.StreamId == batch.StreamId).ToDictionaryAsync(x => x.TagId, ct);
        var working = stored.ToDictionary(x => x.Key, x => new ArchiveState(x.Value.Ts, x.Value.Value, x.Value.Quality, x.Value.Text));
        var history = new List<HistoryValue>();
        var planned = new Dictionary<int, PlannedCursor>();
        var official = _config.TryGetDevice(packet.DeviceId, out var live) && live.Enabled && _paths.Resolve(live).GatewayId == batch.GatewayId;
        if (official)
        {
        foreach (var value in packet.Values)
        {
            var tag = tags[value.TagId];
            working.TryGetValue(value.TagId, out var cursor);
            // 未来时标不进历史。更早的补数仍要留下，实时缓存继续用新鲜度窗口丢掉它。
            if (tag.ArchiveMode == ArchiveMode.None || value.Ts > Now + 1000 || cursor is not null && value.Ts == cursor.Ts
                || cursor is not null && value.Ts > cursor.Ts && !ArchivePolicy.ShouldStore(tag, value, cursor, value.Ts)) continue;
            history.Add(new(value.TagId, value.Ts, value.Value, value.Quality, value.Text));
            if (cursor is null || value.Ts >= cursor.Ts)
            {
                working[value.TagId] = new ArchiveState(value.Ts, value.Value, value.Quality, value.Text);
                planned[value.TagId] = new PlannedCursor(value.TagId, value.Ts, value.Value, value.Quality, value.Text);
            }
        }
        }
        var claim = "claim:" + Guid.NewGuid().ToString("N");
        batch.ProcessingError = claim;
        batch.NextAttemptTs = Now + 120_000;
        await runtime.SaveChangesAsync(ct); await runtimeTx.CommitAsync(ct);
        return new PreparedIngest(batch, claim, history, planned.Values.ToList(), packet);
    }

    private async Task<bool> FinishIngestAsync(PreparedIngest prepared, CancellationToken ct)
    {
        var batchKey = prepared.Batch;
        var packet = prepared.Packet;
        await using var runtime = await OpenRuntimeAsync(ct); await using var runtimeTx = await runtime.Database.BeginTransactionAsync(ct);
        var batch = await runtime.GatewayInbox.FindAsync([batchKey.GatewayId, batchKey.StreamId, batchKey.Sequence], ct);
        if (batch is null || batch.ProcessingError != prepared.Claim) return false;
        await using var db = await OpenAsync(ct); await using var tx = await db.Database.BeginTransactionAsync(ct);
        var stream = await runtime.GatewayStreams.FindAsync([batch.GatewayId, batch.StreamId], ct) ?? throw new InvalidDataException("网关收件箱数据流缺失");
        foreach (var cursor in prepared.Cursors)
        {
            var row = await runtime.GatewayArchiveCursors.FindAsync([batch.GatewayId, batch.StreamId, cursor.TagId], ct);
            if (row is null)
                runtime.GatewayArchiveCursors.Add(new GatewayArchiveCursor { GatewayId = batch.GatewayId, StreamId = batch.StreamId, TagId = cursor.TagId, Ts = cursor.Ts, Value = cursor.Value, Quality = cursor.Quality, Text = cursor.Text });
            else if (cursor.Ts >= row.Ts) { row.Ts = cursor.Ts; row.Value = cursor.Value; row.Quality = cursor.Quality; row.Text = cursor.Text; }
        }
        var gateway = await db.Gateways.SingleAsync(x => x.Id == batch.GatewayId, ct);
        var current = await BuildConfigurationAsync(db, batch.GatewayId, ct, recordRevision: false);
        GatewayDeviceHealth? health = null;
        if (gateway.Enabled && gateway.LeaseUntilTs > Now && gateway.SessionId == batch.SessionId && gateway.AppliedRevision == current.Revision && packet.ConfigurationRevision == current.Revision)
        {
            var device = current.Devices.FirstOrDefault(x => x.Device.Id == packet.DeviceId)?.Device;
            if (device?.Enabled == true && _config.TryGetDevice(device.Id, out var observed) && _paths.Resolve(observed).GatewayId == gateway.Id && observed.Enabled)
            {
                var fresh = packet.Values.Where(x => Fresh(x.Ts, Now, SampleFreshness(device))).ToArray();
                if (fresh.Length > 0) health = await ObserveAsync(runtime, device, gateway, current.Revision, fresh.Max(x => x.Ts),
                    fresh.Any(x => x.Quality != TagQuality.CommFailure), fresh.Max(x => x.Ts), fresh.FirstOrDefault(x => x.Error is not null)?.Error, ct);
            }
        }
        stream.ProcessedThrough = batch.Sequence;
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        await runtime.SaveChangesAsync(ct);
        runtime.GatewayInbox.Remove(batch);
        await runtime.SaveChangesAsync(ct); await runtimeTx.CommitAsync(ct); Remember(gateway);
        if (health is not null) RememberHealth([health]);
        if (gateway.Enabled && gateway.LeaseUntilTs > Now && gateway.SessionId == batch.SessionId && gateway.AppliedRevision == current.Revision && packet.ConfigurationRevision == current.Revision)
        {
            var device = current.Devices.FirstOrDefault(x => x.Device.Id == packet.DeviceId)?.Device;
            if (device?.Enabled == true && _config.TryGetDevice(device.Id, out var observed) && _paths.Resolve(observed).GatewayId == batch.GatewayId && observed.Enabled)
            {
                var cutoff = Math.Max(3000L, Math.Max(device.PollIntervalMs * 3L, device.PollIntervalMs + (long)device.TimeoutMs));
                foreach (var point in packet.Values)
                {
                    var old = _cache.Get(point.TagId);
                    if (!Fresh(point.Ts, Now, cutoff) || old is not null && point.Ts <= old.Ts) continue;
                    var stamped = _config.TryGetTag(point.TagId, out var live) ? point with { DefinitionRevision = live.CalculationRevision } : point;
                    _cache.Set(stamped); if (old is null || old.Value != stamped.Value || old.Text != stamped.Text || old.Quality != stamped.Quality) _bus.Publish(stamped);
                }
            }
        }
        return true;
    }

    // 失败分类：数据库忙/IO/超时只退避重试；解析、配置缺失、数据无效等永久错误累计到上限后转死信。
    // 死信保留原始载荷并推进处理序号，避免单个坏包永久阻塞该网关的后续数据。
    private async Task<bool> RecordFailureAsync(GatewayInboxBatch selected, Exception failure, CancellationToken ct)
    {
        try
        {
            await using var runtime = await OpenRuntimeAsync(ct);
            await using var runtimeTx = await runtime.Database.BeginTransactionAsync(ct);
            var batch = await runtime.GatewayInbox.FindAsync([selected.GatewayId, selected.StreamId, selected.Sequence], ct);
            if (batch is null) return false;
            var attempts = batch.Attempts + 1;
            var transient = IsTransient(failure);
            var max = Math.Max(_settings.MaxInboxAttempts, 1);
            batch.Attempts = attempts;
            if (!transient && attempts >= max)
            {
                batch.DeadLetteredTs = Now;
                batch.NextAttemptTs = 0;
                batch.ProcessingError = Truncate($"已转死信（尝试 {attempts}/{max}）：{failure.Message}", 500);
                await using var retry = await OpenAsync(ct);
                await using var tx = await retry.Database.BeginTransactionAsync(ct);
                var stream = await runtime.GatewayStreams.FindAsync([batch.GatewayId, batch.StreamId], ct);
                if (stream is not null && stream.ProcessedThrough < batch.Sequence) stream.ProcessedThrough = batch.Sequence;
                runtime.OperationLogs.Add(new OperationLog
                {
                    UserName = "system", Ts = Now, Action = $"网关 #{batch.GatewayId} 收件箱序号 {batch.Sequence} 转死信",
                    Result = "失败", TargetType = "GatewayInbox", TargetId = $"{batch.StreamId:N}/{batch.Sequence}",
                    Details = Truncate(failure.Message, 1000)
                });
                await retry.SaveChangesAsync(ct); await tx.CommitAsync(ct);
                await runtime.SaveChangesAsync(ct);
                await runtime.SaveChangesAsync(ct); await runtimeTx.CommitAsync(ct);
                _logger.LogError(failure, "网关 {Gateway} 数据流 {Stream} 序号 {Sequence} 处理失败 {Attempts}/{Max} 次，已转死信并跳过；原始载荷保留待管理员处理",
                    batch.GatewayId, batch.StreamId, batch.Sequence, attempts, max);
                return true;
            }
            batch.NextAttemptTs = Now + RetryDelayMs(_settings, attempts);
            batch.ProcessingError = Truncate($"{(transient ? "临时" : "永久")}错误（尝试 {attempts}/{max}）：{failure.Message}", 500);
            await runtime.SaveChangesAsync(ct); await runtimeTx.CommitAsync(ct);
            _logger.LogWarning(failure, "网关 {Gateway} 数据流 {Stream} 序号 {Sequence} 处理失败，保留待重试（{Attempts}/{Max}）",
                batch.GatewayId, batch.StreamId, batch.Sequence, attempts, max);
            return false;
        }
        catch (Exception recordError)
        {
            if (recordError is OperationCanceledException && ct.IsCancellationRequested) throw;
            _logger.LogError(recordError, "无法记录网关收件箱失败进度，原始数据仍保留");
            return false;
        }
    }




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
            await runtime.SaveChangesAsync(ct); await runtimeTx.CommitAsync(ct);
            await using var db = await OpenAsync(ct); await using var tx = await db.Database.BeginTransactionAsync(ct);
            runtime.OperationLogs.Add(new OperationLog
            {
                UserId = userId, UserName = userName, Ts = Now, Action = $"删除网关 #{gatewayId} 死信：数据流 {streamId:N} 序号 {sequence}",
                Result = "成功", TargetType = "GatewayInbox", TargetId = $"{streamId:N}/{sequence}"
            });
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
            await runtime.SaveChangesAsync(ct);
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
            return new CollectorDeviceStatus(device.Id, device.Name, online, online ? health?.Error : !connected ? "网关未连接或租约已过期" : !ready ? "等待网关确认当前配置" : health?.Error ?? "等待当前会话的新鲜设备状态",
                health?.LastPollTs ?? 0, reported?.LastCycleMs ?? 0, tags.Count, reported?.ReconnectAttempts ?? 0, reported?.CommFailures ?? 0, health?.ObservedTs);
        }).Where(x => x.TagCount > 0).ToList();
    }

    private async Task<GatewayConfiguration> BuildConfigurationAsync(ConfigDbContext db, int gatewayId, CancellationToken ct, bool recordRevision = true)
    {
        var devices = ActiveDevicesFor(await db.Devices.AsNoTracking().IncludeAcquisitionPaths().UsingGateway(gatewayId).ToListAsync(ct), gatewayId); var ids = devices.Select(x => x.Id).ToArray();
        var tags = await db.Tags.AsNoTracking().Where(x => x.DeviceId.HasValue && ids.Contains(x.DeviceId.Value)).OrderBy(x => x.Id).ToListAsync(ct);
        var configuration = ConfigurationMetadata(devices, tags); var revision = configuration.Revision;
        if (recordRevision && !await db.GatewayConfigurations.AnyAsync(x => x.GatewayId == gatewayId && x.Revision == revision, ct))
            db.GatewayConfigurations.Add(new() { GatewayId = gatewayId, Revision = revision, SnapshotJson = JsonSerializer.Serialize(configuration, GatewayProtocol.Json), CreatedTs = Now });
        _revisions[gatewayId] = (_config.Version, revision); return configuration;
    }
    private async Task<string?> AssignmentBlockAsync(ConfigDbContext db, Device device, CancellationToken ct)
    {
        if (device.Enabled || !_local.IsDeviceQuiescent(device.Id)) return "请先停用设备并等待原采集任务完全退出，再切换采集位置";
        // 停用确认看当前活动采集方，配置主网关只表示主路径偏好。
        if (_paths.Resolve(device).GatewayId is not int activeId) return null;
        var active = await db.Gateways.AsNoTracking().SingleAsync(x => x.Id == activeId, ct);
        var applied = active.AppliedRevision is null ? null : await db.GatewayConfigurations.AsNoTracking().SingleOrDefaultAsync(x => x.GatewayId == activeId && x.Revision == active.AppliedRevision, ct);
        var metadata = applied is null ? null : JsonSerializer.Deserialize<GatewayConfiguration>(applied.SnapshotJson, GatewayProtocol.Json);
        return active.LastSeenTs < device.DisabledSinceTs || metadata?.Devices.Any(x => x.Device.Id == device.Id && !x.Device.Enabled) != true
            ? $"当前活动采集网关尚未确认停用配置，暂不能迁移设备（网关 #{activeId} · {active.Name}）" : null;
    }
    public async Task<GatewayAssignmentInfo> AssignmentInfoAsync(int deviceId, CancellationToken ct)
    {
        await _mutations.WaitAsync(ct);
        try
        {
            await using var db = await _factory.CreateDbContextAsync(ct);
            var device = await db.Devices.AsNoTracking().IncludeAcquisitionPaths().SingleOrDefaultAsync(x => x.Id == deviceId, ct) ?? throw new GatewayRequestException(404, "设备不存在");
            var name = device.GatewayId is int gatewayId ? await db.Gateways.Where(x => x.Id == gatewayId).Select(x => x.Name).SingleAsync(ct) : null;
            var route = _paths.Resolve(device);
            string? activeName = route.GatewayId is int activeId
                ? activeId == device.GatewayId ? name : await db.Gateways.Where(x => x.Id == activeId).Select(x => x.Name).SingleOrDefaultAsync(ct)
                : null;
            var reason = await AssignmentBlockAsync(db, device, ct);
            return new(device.Id, device.Name, device.GatewayId, name, device.Enabled, device.DisabledSinceTs, reason is null, reason, route.GatewayId, activeName);
        }
        finally { _mutations.Release(); }
    }
    public async Task<IReadOnlyList<GatewayManagedDevice>> ManagedDevicesAsync(int gatewayId, CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        if (!await db.Gateways.AnyAsync(x => x.Id == gatewayId, ct)) throw new GatewayRequestException(404, "网关不存在");
        var candidates = await db.Devices.AsNoTracking().IncludeAcquisitionPaths().UsingGateway(gatewayId).OrderBy(x => x.Id).ToListAsync(ct);
        var devices = ActiveDevicesFor(candidates, gatewayId);
        var ids = devices.Select(x => x.Id).ToArray();
        var counts = await db.Tags.Where(x => x.DeviceId.HasValue && ids.Contains(x.DeviceId.Value)).GroupBy(x => x.DeviceId!.Value).Select(x => new { Id = x.Key, Count = x.Count() }).ToDictionaryAsync(x => x.Id, x => x.Count, ct);
        var statuses = GetStatuses().ToDictionary(x => x.DeviceId);
        var configured = candidates.ToDictionary(x => x.Id);
        return devices.Select(x =>
        {
            var raw = configured.GetValueOrDefault(x.Id);
            var standby = raw is not null && raw.GatewayId != gatewayId
                && DeviceAcquisitionRules.ExtraPaths(raw).Any(path => path.GatewayId == gatewayId);
            var status = statuses.GetValueOrDefault(x.Id);
            return new GatewayManagedDevice(x.Id, x.Name, x.Protocol, x.Enabled, counts.GetValueOrDefault(x.Id),
                x.Enabled && status?.Online == true, x.Enabled ? status?.Error : null, status?.LastPollTs ?? 0, standby);
        }).ToArray();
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
    private static async Task<AcquisitionGateway> AuthorizedAsync(ConfigDbContext db, GatewayCaller caller, CancellationToken ct)
    {
        var gateway = await db.Gateways.SingleOrDefaultAsync(x => x.Id == caller.Id, ct);
        if (gateway is null || !gateway.Enabled || gateway.TokenHash != caller.KeyStamp) throw new GatewayRequestException(401, "网关身份已失效", "identity_revoked"); return gateway;
    }
    private async Task<AcquisitionGateway> SessionAsync(ConfigDbContext db, GatewayCaller caller, Guid sessionId, CancellationToken ct)
    {
        var gateway = await AuthorizedAsync(db, caller, ct);
        if (sessionId == Guid.Empty || gateway.SessionId != sessionId || gateway.LeaseUntilTs <= Now) throw new GatewayRequestException(409, "网关会话已失效，请重新握手", "session_expired"); return gateway;
    }
    public bool IsHealthy(int gatewayId) =>
        _leases.TryGetValue(gatewayId, out var lease) && lease.Enabled && lease.SessionId is not null && lease.Until > Now;

    private void Remember(AcquisitionGateway gateway) => _leases[gateway.Id] = (gateway.SessionId, gateway.LeaseUntilTs, gateway.Enabled, gateway.AppliedRevision);
    private static string Name(string? name) => name?.Trim() is string value && value.Length is > 0 and <= 100 ? value : throw new GatewayRequestException(400, "网关名称须为 1～100 个字符");
    private void Audit(RuntimeDbContext runtime, int id, string name, string action) => runtime.OperationLogs.Add(new() { UserId = id, UserName = name, Ts = Now, Action = action, Result = "成功" });

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.WhenAll(ProcessInboxAsync(stoppingToken), MonitorDeviceAlarmsAsync(stoppingToken));
    private async Task ProcessInboxAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { if (!await ProcessOneAsync(stoppingToken)) await Task.Delay(200, stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { _logger.LogError(ex, "网关持久收件箱处理失败，数据保留待重试"); try { await Task.Delay(100, stoppingToken); } catch (OperationCanceledException) { break; } }
        }
    }
}
