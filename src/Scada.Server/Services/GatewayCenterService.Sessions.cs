using System.Security.Cryptography;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Core.Observability;
using Scada.Core.Options;
using Scada.Data;

using static Scada.Server.Services.GatewayRules;

namespace Scada.Server.Services;

// 网关协议会话面：握手、配置下发、心跳、断开、数据包受理。
// 与收件箱处理、管理面 CRUD 分开，避免一个文件同时承担协议状态机与后台批处理。
public sealed partial class GatewayCenterService
{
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
            else { gateway.SessionId = Guid.NewGuid(); gateway.AppliedRevision = null; ForgetHostHealth(caller.Id); }
            gateway.InstanceId = hello.InstanceId; gateway.ActiveStreamId = hello.StreamId; gateway.AgentVersion = hello.AgentVersion;
            gateway.CapabilitiesJson = JsonSerializer.Serialize((hello.Capabilities ?? []).Distinct().OrderBy(x => x, StringComparer.Ordinal), GatewayProtocol.Json);
            gateway.LastSeenTs = now; gateway.LeaseUntilTs = now + _settings.LeaseSeconds * 1000L;
            var stream = await runtime.GatewayStreams.FindAsync([caller.Id, hello.StreamId], ct);
            if (stream is null) { stream = new GatewayDataStream { GatewayId = caller.Id, StreamId = hello.StreamId }; runtime.GatewayStreams.Add(stream); }
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); Remember(gateway);
            await runtime.SaveChangesAsync(ct);
            return new(GatewayProtocol.Version, gateway.SessionId!.Value, now, gateway.LeaseUntilTs, stream.ReceivedThrough,
                [GatewayProtocol.EngineeringCapability], await ServerLoadAsync(ct));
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
            || heartbeat.AppliedRevision is not null && !GatewayProtocol.IsRevision(heartbeat.AppliedRevision) || heartbeat.Devices?.Count > 5000 || !GatewayProtocol.ValidCapabilities(heartbeat.Capabilities)
            || !ValidStorageReport(heartbeat.Storage, Now) || heartbeat.Health is not null && !GatewayHostHealthRules.IsWellFormed(heartbeat.Health))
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
            ScadaMetrics.RecordGatewayBacklog(caller.Id, heartbeat.PendingBatches, heartbeat.PendingBytes);
            if (heartbeat.Capabilities is not null) gateway.CapabilitiesJson = JsonSerializer.Serialize(heartbeat.Capabilities.Distinct().OrderBy(x => x, StringComparer.Ordinal), GatewayProtocol.Json);
            gateway.OldestPendingTs = heartbeat.OldestPendingTs; gateway.LastError = heartbeat.Error; gateway.LastSeenTs = Now; gateway.LeaseUntilTs = Now + _settings.LeaseSeconds * 1000L;
            var stream = await runtime.GatewayStreams.FindAsync([caller.Id, gateway.ActiveStreamId!.Value], ct);
            if (heartbeat.Storage is not null) SaveStorageReport(runtime, caller.Id, heartbeat.Storage);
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
            // 五态随心跳一起上报：属于当前会话才记入展示，旧会话残留的五态在下次握手/断开时清除。
            if (heartbeat.Health is not null) RememberHostHealth(caller.Id, sessionId, heartbeat.Health); else ForgetHostHealth(caller.Id);
            foreach (var status in heartbeat.Devices ?? []) _deviceStatuses[status.DeviceId] = status with { Name = owned[status.DeviceId].Name };
            return new(GatewayProtocol.Version, sessionId, Now, gateway.LeaseUntilTs, stream!.ReceivedThrough,
                [GatewayProtocol.EngineeringCapability], await ServerLoadAsync(ct));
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
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); Remember(gateway); ForgetHostHealth(caller.Id); return new(stream, 0);
        }
        finally { _mutations.Release(); }
    }

    public async Task<GatewayAcknowledgement> AcceptAsync(GatewayCaller caller, Guid sessionId, string payload, string expectedHash, CancellationToken ct, string? skippedSequences = null)
    {
        if (Encoding.UTF8.GetByteCount(payload) > GatewaySettings.MaxPacketBytes) throw new GatewayRequestException(413, "网关数据包过大");
        var actualHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));
        if (!GatewayProtocol.IsRevision(expectedHash) || !string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase)) throw new GatewayRequestException(400, "网关数据摘要不匹配");
        var packet = JsonSerializer.Deserialize<GatewayTelemetry>(payload, GatewayProtocol.Json) ?? throw new GatewayRequestException(400, "网关数据为空"); ValidatePacket(packet, Now);
        using var activity = ScadaTelemetry.StartActivity(ScadaTelemetry.Gateway, "gateway.inbox.accept", ActivityKind.Server);
        activity?.SetTag("scada.gateway_id", caller.Id);
        activity?.SetTag("scada.device_id", packet.DeviceId);
        activity?.SetTag("scada.sequence", packet.Sequence);
        var skipped = ParseSkippedSequences(skippedSequences);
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
            var expectedSequence = stream.ReceivedThrough + 1;
            if (packet.Sequence != expectedSequence)
            {
                if (packet.Sequence > expectedSequence && skipped.Length > 0 && SkippedMatchesRange(skipped, expectedSequence, packet.Sequence - 1))
                    RecordQuarantineSkipAudit(runtime, caller.Id, expectedSequence, packet.Sequence - 1);
                else if (packet.Sequence > expectedSequence && _role?.ConsumeFailoverGap(caller.Id, packet.StreamId) == true)
                    RecordFailoverGapAudit(runtime, caller.Id, expectedSequence, packet.Sequence - 1);
                else throw new GatewayRequestException(409, $"数据包乱序，期望序号 {expectedSequence}");
            }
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
            RecordAcceptedTrace(runtime, caller.Id, packet, bytes, Now);
            stream.ReceivedThrough = packet.Sequence; stream.LastPayloadHash = actualHash;
            var dbStarted = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                await runtime.SaveChangesAsync(ct); await runtimeTx.CommitAsync(ct);
                DatabaseMetrics.Record(DatabaseMetrics.GatewayInbox, true,
                    System.Diagnostics.Stopwatch.GetElapsedTime(dbStarted).TotalMilliseconds);
            }
            catch (Exception ex)
            {
                DatabaseMetrics.Record(DatabaseMetrics.GatewayInbox, false,
                    System.Diagnostics.Stopwatch.GetElapsedTime(dbStarted).TotalMilliseconds);
                activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
                throw;
            }
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); Remember(gateway);
            activity?.SetStatus(ActivityStatusCode.Ok);
            return new(packet.StreamId, packet.Sequence);
        }
        finally { _mutations.Release(); }
    }

    private async Task<AcquisitionGateway> AuthorizedAsync(ConfigDbContext db, GatewayCaller caller, CancellationToken ct)
    {
        var gateway = await db.Gateways.SingleOrDefaultAsync(x => x.Id == caller.Id, ct);
        if (gateway is null || !gateway.Enabled) throw new GatewayRequestException(401, "网关身份已失效", "identity_revoked");
        // mTLS 身份在业务入口复核最新信任库：认证通过后若证书已被吊销，立即拒绝，不等会话过期。
        if (caller.KeyStamp.StartsWith("cert:", StringComparison.Ordinal))
        {
            if (_mtlsTrust?.IsAuthorizedStamp(gateway.Id, caller.KeyStamp) != true)
                throw new GatewayRequestException(401, "网关客户端证书已吊销或未绑定", "identity_revoked");
            return gateway;
        }
        if (gateway.TokenHash == caller.KeyStamp) return gateway;
        // 双阶段轮换第二阶段：目标机首次用宽限期内的新密钥通过认证，才把新密钥转正、作废旧密钥，并结束旧会话。
        if (!KeyRotationPending(gateway, Now) || gateway.PendingTokenHash != caller.KeyStamp)
            throw new GatewayRequestException(401, "网关身份已失效", "identity_revoked");
        gateway.TokenHash = gateway.PendingTokenHash!;
        gateway.PendingTokenHash = null; gateway.PendingTokenExpiresTs = 0;
        gateway.KeyRotationCompletedTs = Now; gateway.KeyRotationCompletedBy = "目标机新密钥首次认证";
        gateway.SessionId = null; gateway.InstanceId = null; gateway.ActiveStreamId = null; gateway.LeaseUntilTs = 0; gateway.AppliedRevision = null;
        AuditChange(db, 0, "gateway", $"完成网关密钥轮换（第二阶段）：#{gateway.Id} {gateway.Name} 新密钥首次通过认证，旧密钥作废");
        await db.SaveChangesAsync(ct);
        Remember(gateway); ForgetHostHealth(gateway.Id);
        return gateway;
    }
    private async Task<AcquisitionGateway> SessionAsync(ConfigDbContext db, GatewayCaller caller, Guid sessionId, CancellationToken ct)
    {
        var gateway = await AuthorizedAsync(db, caller, ct);
        if (sessionId == Guid.Empty || gateway.SessionId != sessionId || gateway.LeaseUntilTs <= Now) throw new GatewayRequestException(409, "网关会话已失效，请重新握手", "session_expired"); return gateway;
    }
}
