using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Acquisition;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Data.Auditing;
using Scada.Data.Infrastructure;

using static Scada.Server.Services.GatewayRules;

namespace Scada.Server.Services;

// 管理面目录：网关 CRUD、设备分配、网关配置快照与设备清单。
// 这些入口都受管理权限保护，与网关协议会话和收件箱消费分开。
public sealed partial class GatewayCenterService
{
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
        var storageReports = await LoadStorageReportsAsync(runtime, ct);
        var activeReleases = await LoadActiveReleasesAsync(ct); var now = Now;
        var result = gateways.Select(x =>
        {
            var assigned = ActiveDevicesFor(devices, x.Id).ToArray(); var revision = ConfigurationMetadata(assigned, assigned.SelectMany(d => tagGroups[d.Id]).OrderBy(t => t.Id).ToArray()).Revision;
            var connected = x.Enabled && x.SessionId != null && x.LeaseUntilTs > now;
            var storage = storageReports.GetValueOrDefault(x.Id); var health = HostHealthFor(x, connected, revision, now);
            var lifecycle = ApplyReleaseLifecycle(LifecycleFor(x, connected, revision, health, storage, now),
                activeReleases.GetValueOrDefault(x.Id));
            var certificate = _certificateReports?.Get(x.Id, now, _settings.LeaseSeconds * 1000L);
            return new GatewayAdminInfo(x.Id, x.Name, x.Enabled, connected, x.LastSeenTs, x.LeaseUntilTs, x.AgentVersion, x.AppliedRevision,
                assigned.Length, x.PendingBatches, x.PendingBytes, x.OldestPendingTs, inbox.GetValueOrDefault(x.Id)?.Count ?? 0, inbox.GetValueOrDefault(x.Id)?.Bytes ?? 0,
                failures.GetValueOrDefault(x.Id) ?? x.LastError, revision, connected && x.AppliedRevision == revision, assigned.Count(d => d.Enabled),
                JsonSerializer.Deserialize<string[]>(x.CapabilitiesJson, GatewayProtocol.Json) ?? [], AdminRevision(x), now, x.LastError, failures.GetValueOrDefault(x.Id),
                deadLetters.GetValueOrDefault(x.Id)?.Count ?? 0, deadLetters.GetValueOrDefault(x.Id)?.Bytes ?? 0, storage,
                health, KeyRotationInfo(x, now), lifecycle, certificate);
        }).ToArray();
        await transaction.CommitAsync(ct); return result;
    }

    public async Task<(int Id, string Token)> CreateAsync(string name, int userId, string userName, CancellationToken ct)
    {
        name = Name(name); var token = NewToken(); await _mutations.WaitAsync(ct);
        try
        {
            await using var db = await OpenAsync(ct); await using var tx = await db.Database.BeginTransactionAsync(ct);
            if (await db.Gateways.AnyAsync(x => x.Name == name, ct)) throw new GatewayRequestException(409, "网关名称已存在");
            var gateway = new AcquisitionGateway { Name = name, TokenHash = TokenHash(token) }; db.Gateways.Add(gateway);
            AuditChange(db, userId, userName, $"创建采集网关：{name}"); await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return (gateway.Id, token);
        }
        finally { _mutations.Release(); }
    }

    // 双阶段令牌轮换：rotateKey 只发起第一阶段——登记待生效的新密钥，旧密钥在宽限期内继续有效，
    // 不清会话、不打断正在工作的网关；目标机首次用新密钥通过认证（AuthorizedAsync）才完成第二阶段并作废旧密钥。
    public async Task<GatewayKeyRotationIssue?> ChangeAsync(int id, string? name, bool? enabled, bool rotateKey, bool release, int userId, string userName, CancellationToken ct, string? expectedRevision = null)
    {
        if (name is not null) name = Name(name);
        await _mutations.WaitAsync(ct);
        try
        {
            await using var db = await OpenAsync(ct); await using var tx = await db.Database.BeginTransactionAsync(ct);
            var gateway = await db.Gateways.SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new GatewayRequestException(404, "网关不存在");
            if (expectedRevision is not null && expectedRevision != AdminRevision(gateway)) throw new GatewayRequestException(409, "网关管理状态已变化，请刷新并重新核对", "gateway_changed");
            if (name is not null && await db.Gateways.AnyAsync(x => x.Id != id && x.Name == name, ct)) throw new GatewayRequestException(409, "网关名称已存在");
            GatewayKeyRotationIssue? issued = null;
            if (rotateKey && KeyRotationPending(gateway, Now)) throw new GatewayRequestException(409, "此网关已有进行中的密钥轮换，请先取消或等待其完成", "key_rotation_pending");
            if (name is not null) gateway.Name = name; if (enabled is not null) gateway.Enabled = enabled.Value;
            if (rotateKey)
            {
                var token = NewToken();
                issued = new GatewayKeyRotationIssue(token, Now + _settings.KeyRotationGraceSeconds * 1000L);
                gateway.PendingTokenHash = TokenHash(token); gateway.KeyRotationStartedTs = Now; gateway.KeyRotationStartedBy = userName;
                gateway.PendingTokenExpiresTs = issued.ExpiresTs; gateway.KeyRotationCompletedTs = null; gateway.KeyRotationCompletedBy = null;
            }
            if (release || enabled == false)
            {
                gateway.SessionId = null; gateway.InstanceId = null; gateway.ActiveStreamId = null; gateway.LeaseUntilTs = 0; gateway.AppliedRevision = null;
                // 停用/释放会话时同时撤销未完成的轮换，避免重新启用后还留着一条旧的待生效密钥。
                gateway.PendingTokenHash = null; gateway.PendingTokenExpiresTs = 0; gateway.KeyRotationStartedTs = 0; gateway.KeyRotationStartedBy = null;
                gateway.KeyRotationCompletedTs = null; gateway.KeyRotationCompletedBy = null;
                ForgetSessionState(id);
            }
            var action = rotateKey
                ? $"发起网关密钥轮换（第一阶段）：#{id} {gateway.Name}，旧密钥在宽限期内继续有效，待新密钥首次认证后生效"
                : release ? $"释放网关会话：#{id} {gateway.Name}" : $"修改采集网关：#{id} {gateway.Name}";
            AuditChange(db, userId, userName, action);
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); Remember(gateway); return issued;
        }
        finally { _mutations.Release(); }
    }


    public async Task AssignAsync(int deviceId, int? gatewayId, int userId, string userName, CancellationToken ct, GatewayAssignmentCondition? condition = null)
    {
        await _mutations.WaitAsync(ct);
        try
        {
            await using var db = await OpenAsync(ct); await using var tx = await db.Database.BeginTransactionAsync(ct);
            var device = await db.Devices.Include(x => x.AcquisitionPaths).SingleOrDefaultAsync(x => x.Id == deviceId, ct) ?? throw new GatewayRequestException(404, "设备不存在");
            if (condition is not null && (condition.GatewayId != device.GatewayId || condition.DisabledSinceTs != device.DisabledSinceTs))
                throw new GatewayRequestException(409, "设备采集位置或停用状态已变化，请刷新后重新核对", "assignment_changed");
            if (device.GatewayId == gatewayId) return;
            if (gatewayId is not null && device.SimulationEnabled) throw new GatewayRequestException(409, "仿真设备不能分配给网关，请先关闭仿真");
            var block = await AssignmentBlockAsync(db, device, ct); if (block is not null) throw new GatewayRequestException(409, block);
            if (gatewayId is not null && !await db.Gateways.AnyAsync(x => x.Id == gatewayId && x.Enabled, ct)) throw new GatewayRequestException(409, "目标网关不存在或已停用");
            var beforeGateway = device.GatewayId;
            device.GatewayId = gatewayId;
            // Device 实现 IAuditedEntity：不抑制会再多一条「修改设备」，同一次切换出现两行。
            // 保留带目标和前后值的业务化审计，关掉自动那条。
            AuditOutbox.Enqueue(db, new OperationLog
            {
                UserId = userId, UserName = userName, Ts = Now,
                Action = $"切换设备采集位置：#{deviceId} → {(gatewayId is null ? "本地" : $"网关 #{gatewayId}")}",
                Result = "成功", TargetType = "Device", TargetId = deviceId.ToString(),
                Details = AuditDiff.Compute(new { gatewayId = beforeGateway }, new { gatewayId })
            });
            using (AuditContext.Suppress()) await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            _deviceStatuses.TryRemove(deviceId, out _);
        }
        finally { _mutations.Release(); }
    }

    private async Task<GatewayConfiguration> BuildConfigurationAsync(ConfigDbContext db, int gatewayId, CancellationToken ct, bool recordRevision = true)
    {
        var devices = ActiveDevicesFor(await db.Devices.AsNoTracking().IncludeAcquisitionPaths().UsingGateway(gatewayId).ToListAsync(ct), gatewayId); var ids = devices.Select(x => x.Id).ToArray();
        var tags = await db.Tags.AsNoTracking().Where(x => x.DeviceId.HasValue && ids.Contains(x.DeviceId.Value)).OrderBy(x => x.Id).ToListAsync(ct);
        var configuration = ConfigurationMetadata(devices, tags); var revision = configuration.Revision;
        if (recordRevision && !await db.GatewayConfigurations.AnyAsync(x => x.GatewayId == gatewayId && x.Revision == revision, ct)) {
            db.GatewayConfigurations.Add(new() { GatewayId = gatewayId, Revision = revision, SnapshotJson = JsonSerializer.Serialize(configuration, GatewayProtocol.Json), CreatedTs = Now });
            RecordConfigurationGenerationAudit(db, gatewayId, configuration, revision); }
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
                x.Enabled && status?.Online == true, x.Enabled ? status?.Error : null, status?.LastPollTs ?? 0, standby,
                x.Enabled ? status?.State : DeviceState.Disabled, x.Enabled ? status?.StateReason : "设备已停用");
        }).ToArray();
    }
}
