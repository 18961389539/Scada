using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Data;

using static Scada.Server.Services.GatewayRules;

namespace Scada.Server.Services;

public sealed record GatewayUpgradeRequest(string ReleaseId, bool RollbackOnFailure = true);
public sealed record GatewayRollbackRequest(string? Reason = null);

/// <summary>网关级远程诊断聚合快照，不包含配置口令、会话令牌或证书私钥。</summary>
public sealed record GatewayDiagnosticReport(
    GatewayAdminInfo Gateway,
    GatewayRecoveryReport Recovery,
    GatewayConfigurationAuditReport Configuration,
    IReadOnlyList<GatewayReleaseOperationInfo> Releases,
    IReadOnlyList<GatewayDiagnosticWarning> Warnings,
    long GeneratedTs);

// 网关版本、配置审计、远程升级/回退与远程诊断。
// 发布包与操作队列落在文件存储中，避免为运维编排新增数据库迁移；审计仍进入统一 OperationLog。
public sealed partial class GatewayCenterService
{
    private static readonly JsonSerializerOptions AuditPayloadJson = new(JsonSerializerDefaults.Web);

    private GatewayReleaseStore RequireReleaseStore() =>
        _releases ?? throw new GatewayRequestException(503, "中心尚未配置网关发布包存储", "gateway.release_store_unavailable");

    public async Task<GatewayReleasePackageInfo> UploadReleaseAsync(Stream body, string version, string sha256, string userName, CancellationToken ct)
    {
        var store = RequireReleaseStore();
        var package = await store.SavePackageAsync(body, version, sha256, userName, ct);
        await using var runtime = await _runtime.CreateDbContextAsync(ct);
        runtime.OperationLogs.Add(new OperationLog
        {
            UserName = userName, Ts = Now, Action = $"上传网关发布包 {package.Version}（{package.Id[..8]}）",
            Result = "成功", TargetType = "GatewayRelease", TargetId = package.Id,
            Details = JsonSerializer.Serialize(new { package.Id, package.Version, package.Sha256, package.SizeBytes, package.FileCount }, GatewayProtocol.Json)
        });
        await runtime.SaveChangesAsync(ct);
        return package;
    }

    public Task<IReadOnlyList<GatewayReleasePackageInfo>> ListReleasesAsync(CancellationToken ct) =>
        RequireReleaseStore().ListPackagesAsync(ct);

    public Task<IReadOnlyList<GatewayReleaseOperationInfo>> ListReleaseOperationsAsync(int gatewayId, CancellationToken ct) =>
        RequireReleaseStore().ListOperationsAsync(gatewayId, ct);

    public async Task<GatewayReleaseOperationInfo> QueueUpgradeAsync(int gatewayId, GatewayUpgradeRequest request, int userId, string userName, CancellationToken ct)
    {
        var store = RequireReleaseStore();
        var package = await store.GetPackageAsync(request.ReleaseId, ct)
            ?? throw new GatewayRequestException(404, "网关发布包不存在", "gateway.release_package_not_found");
        string? fromVersion;
        await using (var db = await _factory.CreateDbContextAsync(ct))
        {
            var gateway = await db.Gateways.AsNoTracking().SingleOrDefaultAsync(x => x.Id == gatewayId, ct)
                ?? throw new GatewayRequestException(404, "网关不存在");
            if (!gateway.Enabled) throw new GatewayRequestException(409, "网关已停用，不能升级", "gateway.disabled");
            fromVersion = gateway.AgentVersion;
        }
        var operation = await store.CreateOperationAsync(gatewayId, GatewayReleaseOperationKinds.Upgrade, package.Version, package,
            fromVersion, request.RollbackOnFailure, userName, ct);
        await AuditReleaseOperationAsync(userId, userName, operation, $"排队网关 #{gatewayId} 升级到 {package.Version}", ct);
        return operation;
    }

    public async Task<GatewayReleaseOperationInfo> QueueRollbackAsync(int gatewayId, GatewayRollbackRequest request, int userId, string userName, CancellationToken ct)
    {
        var store = RequireReleaseStore();
        string? fromVersion;
        await using (var db = await _factory.CreateDbContextAsync(ct))
        {
            var gateway = await db.Gateways.AsNoTracking().SingleOrDefaultAsync(x => x.Id == gatewayId, ct)
                ?? throw new GatewayRequestException(404, "网关不存在");
            if (!gateway.Enabled) throw new GatewayRequestException(409, "网关已停用，不能回退", "gateway.disabled");
            fromVersion = gateway.AgentVersion;
        }
        var reason = string.IsNullOrWhiteSpace(request.Reason) ? "管理员请求回退到上一版本" : request.Reason.Trim();
        if (reason.Length > 300) throw new GatewayRequestException(400, "回退原因最多 300 个字符");
        var operation = await store.CreateOperationAsync(gatewayId, GatewayReleaseOperationKinds.Rollback, "previous", null,
            fromVersion, false, userName, ct);
        await AuditReleaseOperationAsync(userId, userName, operation, $"排队网关 #{gatewayId} 回退（{reason}）", ct);
        return operation;
    }

    public async Task<GatewayReleaseOffer> ReleaseOfferAsync(GatewayCaller caller, Guid sessionId, Guid? active, CancellationToken ct)
    {
        var store = RequireReleaseStore();
        await _mutations.WaitAsync(ct);
        try
        {
            await using var db = await OpenAsync(ct);
            var gateway = await SessionAsync(db, caller, sessionId, ct);
            var operation = await store.GetActiveOperationAsync(caller.Id, ct);
            if (operation is null) return new(Now, null, active);
            var capabilities = JsonSerializer.Deserialize<string[]>(gateway.CapabilitiesJson, GatewayProtocol.Json) ?? [];
            if (!capabilities.Contains(GatewayProtocol.UpgradeCapability))
                // 旧版网关尚未声明 upgrade-v1：不提供操作也不以 409 中断其正常连接，操作保留到超时或人工取消。
                return new(Now, null, active);
            if (active is not null && active != operation.Id) return new(Now, null, active);
            if (operation.State == GatewayReleaseOperationStates.Pending)
                operation = (await store.UpdateOperationAsync(operation.Id, x => x with { State = GatewayReleaseOperationStates.Offered }, ct))!;
            var download = operation.Kind == GatewayReleaseOperationKinds.Upgrade && operation.ReleaseId is not null
                ? $"releases/{operation.ReleaseId}/download" : null;
            var payload = new GatewayReleaseOperation(operation.Id, operation.Kind, operation.TargetVersion, operation.ReleaseId,
                operation.Sha256, operation.SizeBytes, download,
                operation.CreatedTs + _settings.ReleaseOperationTimeoutSeconds * 1000L, operation.RollbackOnFailure, operation.FromVersion);
            return new(Now, payload, operation.Id);
        }
        finally { _mutations.Release(); }
    }

    public async Task<string> ReleaseDownloadPathAsync(GatewayCaller caller, Guid sessionId, string releaseId, CancellationToken ct)
    {
        var store = RequireReleaseStore();
        await _mutations.WaitAsync(ct);
        try
        {
            await using var db = await OpenAsync(ct);
            await SessionAsync(db, caller, sessionId, ct);
            var operation = await store.GetActiveOperationAsync(caller.Id, ct);
            if (operation is null || operation.Kind != GatewayReleaseOperationKinds.Upgrade || operation.ReleaseId != releaseId
                || GatewayReleaseOperationStates.IsTerminal(operation.State))
                throw new GatewayRequestException(403, "没有待执行且引用该发布包的升级操作", "gateway.release_not_authorized");
            var path = store.PackageFilePath(releaseId);
            if (!File.Exists(path)) throw new GatewayRequestException(404, "网关发布包文件不存在", "gateway.release_package_not_found");
            return path;
        }
        finally { _mutations.Release(); }
    }

    public async Task<GatewayReleaseAcknowledgement> ReceiveReleaseReportAsync(GatewayCaller caller, Guid sessionId, GatewayReleaseReport report, CancellationToken ct)
    {
        if (report.OperationId == Guid.Empty || !IsReleasePhase(report.Phase) || report.Message?.Length > 1000
            || report.ErrorCode?.Length > 64 || report.CurrentVersion?.Length > 64)
            throw new GatewayRequestException(400, "网关升级回执参数无效");
        var store = RequireReleaseStore();
        await _mutations.WaitAsync(ct);
        try
        {
            await using var db = await OpenAsync(ct);
            await SessionAsync(db, caller, sessionId, ct);
            var operation = await store.GetOperationAsync(report.OperationId, ct)
                ?? throw new GatewayRequestException(404, "升级操作不存在", "gateway.release_operation_not_found");
            if (operation.GatewayId != caller.Id) throw new GatewayRequestException(403, "升级操作不属于此网关");
            if (GatewayReleaseOperationStates.IsTerminal(operation.State)) return new(operation.Id, operation.State);

            var next = NextReleaseOperation(operation, report);
            if (next is not null)
                operation = (await store.UpdateOperationAsync(operation.Id, _ => next, ct))!;
            if (GatewayReleaseOperationStates.IsTerminal(operation.State))
            {
                await AuditReleaseOperationAsync(0, "gateway", operation,
                    $"网关 #{caller.Id} 升级操作 {operation.Id:D} 结束：{operation.State}", ct);
            }
            return new(operation.Id, operation.State);
        }
        finally { _mutations.Release(); }
    }

    private static bool IsReleasePhase(string phase) => phase is GatewayReleaseReportPhases.Accepted
        or GatewayReleaseReportPhases.Staging or GatewayReleaseReportPhases.Applying or GatewayReleaseReportPhases.RollingBack
        or GatewayReleaseReportPhases.Succeeded or GatewayReleaseReportPhases.RolledBack or GatewayReleaseReportPhases.Failed;

    private static GatewayReleaseOperationInfo? NextReleaseOperation(GatewayReleaseOperationInfo operation, GatewayReleaseReport report) =>
        report.Phase switch
        {
            GatewayReleaseReportPhases.Accepted or GatewayReleaseReportPhases.Staging =>
                operation.State is GatewayReleaseOperationStates.Pending or GatewayReleaseOperationStates.Offered
                    ? operation with { State = GatewayReleaseOperationStates.Downloading }
                    : null,
            GatewayReleaseReportPhases.Applying when operation.Kind == GatewayReleaseOperationKinds.Upgrade =>
                operation with { State = GatewayReleaseOperationStates.Applying, Error = ClipMessage(report.Message) },
            GatewayReleaseReportPhases.RollingBack =>
                operation with { State = GatewayReleaseOperationStates.RollingBack, Error = ClipMessage(report.Message) },
            GatewayReleaseReportPhases.Succeeded =>
                operation with
                {
                    State = GatewayReleaseOperationStates.Succeeded,
                    ResultVersion = report.CurrentVersion ?? (operation.Kind == GatewayReleaseOperationKinds.Rollback ? operation.FromVersion : operation.TargetVersion),
                    Error = null, ErrorCode = null
                },
            GatewayReleaseReportPhases.RolledBack =>
                operation with
                {
                    State = GatewayReleaseOperationStates.RolledBack,
                    ResultVersion = report.CurrentVersion ?? operation.FromVersion,
                    Error = ClipMessage(report.Message) ?? "升级失败，已自动回退到上一版本",
                    ErrorCode = report.ErrorCode ?? "gateway.release_rolled_back"
                },
            GatewayReleaseReportPhases.Failed =>
                operation with
                {
                    State = GatewayReleaseOperationStates.Failed,
                    Error = ClipMessage(report.Message) ?? "网关升级或回退失败",
                    ErrorCode = report.ErrorCode ?? "gateway.release_failed"
                },
            _ => null
        };

    private static string? ClipMessage(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Length <= 1000 ? value : value[..1000];

    // 新版本进程握手/心跳上报的目标版本已生效时，即使旧进程在发送最终升级回执前被重启，也把 Applying 幂等收敛为 Succeeded。
    private async Task ReconcileReleaseOnHeartbeatAsync(RuntimeDbContext runtime, int gatewayId, string? agentVersion, CancellationToken ct)
    {
        if (_releases is null || string.IsNullOrWhiteSpace(agentVersion)) return;
        var operation = await _releases.GetActiveOperationAsync(gatewayId, ct);
        if (operation is null || operation.Kind != GatewayReleaseOperationKinds.Upgrade
            || operation.State != GatewayReleaseOperationStates.Applying
            || !string.Equals(operation.TargetVersion, agentVersion, StringComparison.Ordinal)) return;
        var updated = await _releases.UpdateOperationAsync(operation.Id, x => x with
        {
            State = GatewayReleaseOperationStates.Succeeded,
            ResultVersion = agentVersion,
            Error = null,
            ErrorCode = null
        }, ct);
        if (updated is null) return;
        runtime.OperationLogs.Add(new OperationLog
        {
            UserName = "system", Ts = Now,
            Action = $"网关 #{gatewayId} 升级操作 {updated.Id:D} 结束：{updated.State}",
            Result = "新版本首次心跳确认，补报升级成功", TargetType = "GatewayReleaseOperation",
            TargetId = updated.Id.ToString("D"), NewValue = agentVersion,
            Details = JsonSerializer.Serialize(new { updated.Id, updated.GatewayId, updated.Kind, updated.TargetVersion, updated.State, updated.ResultVersion }, GatewayProtocol.Json)
        });
    }

    private async Task AuditReleaseOperationAsync(int userId, string userName, GatewayReleaseOperationInfo operation,
        string action, CancellationToken ct)
    {
        await using var runtime = await _runtime.CreateDbContextAsync(ct);
        runtime.OperationLogs.Add(new OperationLog
        {
            UserId = userId > 0 ? userId : null, UserName = userName, Ts = Now, Action = action,
            Result = operation.State, TargetType = "GatewayReleaseOperation", TargetId = operation.Id.ToString("D"),
            NewValue = operation.ResultVersion ?? operation.TargetVersion,
            Details = JsonSerializer.Serialize(new
            {
                operation.Id, operation.GatewayId, operation.Kind, operation.TargetVersion, operation.FromVersion,
                operation.ReleaseId, operation.State, operation.Error, operation.ErrorCode
            }, GatewayProtocol.Json)
        });
        await runtime.SaveChangesAsync(ct);
    }

    public async Task<GatewayConfigurationAuditReport> GetConfigurationAuditAsync(int gatewayId, int take, CancellationToken ct)
    {
        take = Math.Clamp(take, 1, 200);
        await using var db = await _factory.CreateDbContextAsync(ct);
        var gateway = await db.Gateways.AsNoTracking().SingleOrDefaultAsync(x => x.Id == gatewayId, ct)
            ?? throw new GatewayRequestException(404, "网关不存在");
        var current = (await BuildConfigurationAsync(db, gatewayId, ct, recordRevision: false)).Revision;
        var revisions = await db.GatewayConfigurations.AsNoTracking().Where(x => x.GatewayId == gatewayId)
            .OrderByDescending(x => x.CreatedTs).ThenByDescending(x => x.Id).Take(take).ToListAsync(ct);
        var revisionRows = new List<GatewayConfigurationRevisionInfo>(revisions.Count);
        foreach (var row in revisions)
        {
            var deviceCount = 0; var enabledCount = 0; var tagCount = 0;
            try
            {
                var config = JsonSerializer.Deserialize<GatewayConfiguration>(row.SnapshotJson, GatewayProtocol.Json);
                if (config is not null)
                {
                    deviceCount = config.Devices.Count;
                    enabledCount = config.Devices.Count(x => x.Device.Enabled);
                    tagCount = config.Tags.Count;
                }
            }
            catch (JsonException) { /* 历史损坏快照仍展示修订标识 */ }
            revisionRows.Add(new(row.Revision, row.CreatedTs, deviceCount, enabledCount, tagCount,
                row.Revision == current, row.Revision == gateway.AppliedRevision));
        }

        var outboxIds = new HashSet<long>();
        var audit = new List<GatewayConfigurationAuditEntry>();
        var pending = await db.Set<AuditOutboxEntry>().AsNoTracking()
            .Where(x => x.Payload.Contains("GatewayConfiguration"))
            .OrderByDescending(x => x.Id).Take(1000).ToListAsync(ct);
        foreach (var row in pending)
        {
            try
            {
                var log = JsonSerializer.Deserialize<OperationLog>(row.Payload, AuditPayloadJson);
                if (log is null || !MatchesConfigurationTarget(log, gatewayId)) continue;
                outboxIds.Add(row.Id);
                audit.Add(ToAuditEntry(log, pendingDelivery: true));
            }
            catch (JsonException) { /* 损坏发件箱行由审计隔离机制处理 */ }
        }
        await using var runtime = await _runtime.CreateDbContextAsync(ct);
        var delivered = await runtime.OperationLogs.AsNoTracking()
            .Where(x => x.TargetType == "GatewayConfiguration" && x.TargetId == gatewayId.ToString())
            .OrderByDescending(x => x.Id).Take(take).ToListAsync(ct);
        foreach (var log in delivered)
        {
            if (log.SourceId is long source && outboxIds.Contains(source)) continue;
            audit.Add(ToAuditEntry(log, pendingDelivery: false));
        }
        return new GatewayConfigurationAuditReport(gatewayId, current, gateway.AppliedRevision, revisionRows,
            audit.DistinctBy(x => (x.Ts, x.Action, x.Revision, x.UserName)).OrderByDescending(x => x.Ts).Take(take).ToArray());
    }

    private static bool MatchesConfigurationTarget(OperationLog log, int gatewayId) =>
        log.TargetType == "GatewayConfiguration" && log.TargetId == gatewayId.ToString();

    private static GatewayConfigurationAuditEntry ToAuditEntry(OperationLog log, bool pendingDelivery)
    {
        string? revision = GatewayProtocol.IsRevision(log.NewValue) ? log.NewValue : null;
        if (revision is null && !string.IsNullOrWhiteSpace(log.Details))
        {
            try
            {
                using var details = JsonDocument.Parse(log.Details);
                if (details.RootElement.TryGetProperty("revision", out var property) && property.ValueKind == JsonValueKind.String
                    && GatewayProtocol.IsRevision(property.GetString()))
                    revision = property.GetString();
            }
            catch (JsonException) { }
        }
        return new(log.Ts, log.Action, log.UserName, log.Result, revision,
            log.Details?.Length <= 2000 ? log.Details : null, pendingDelivery);
    }

    public async Task<GatewayDiagnosticReport> GetDiagnosticReportAsync(int gatewayId, CancellationToken ct)
    {
        var gateway = (await ListAsync(ct)).SingleOrDefault(x => x.Id == gatewayId)
            ?? throw new GatewayRequestException(404, "网关不存在");
        var recovery = await GetRecoveryReportAsync(gatewayId, ct);
        var configuration = await GetConfigurationAuditAsync(gatewayId, 100, ct);
        var releases = await ListReleaseOperationsAsync(gatewayId, ct);
        var warnings = new List<GatewayDiagnosticWarning>();
        if (gateway.Certificate is { } cert)
        {
            if (cert.Expired) warnings.Add(new("certificate_expired", cert.Warning ?? $"网关客户端证书已于 {DateTimeOffset.FromUnixTimeMilliseconds(cert.NotAfterTs):u} 过期", "Error"));
            else if (cert.ExpiringSoon) warnings.Add(new("certificate_expiring", cert.Warning ?? $"网关客户端证书将在 {cert.DaysRemaining} 天后过期，请提前轮换"));
        }
        if (gateway.Storage is { } storage)
        {
            if (storage.Level == GatewayCapacityLevels.Full) warnings.Add(new("storage_full", "网关本地缓存已满，采集暂停", "Error"));
            else if (storage.Level == GatewayCapacityLevels.Warning) warnings.Add(new("storage_warning", "网关本地缓存接近容量上限"));
            if (storage.ActivePause is not null) warnings.Add(new("storage_paused", $"网关本地缓存当前处于暂停状态：{storage.ActivePause.Reason}", "Error"));
        }
        if (gateway.Lifecycle is { State: GatewayLifecycleStates.Failed or GatewayLifecycleStates.Degraded } lifecycle)
            warnings.Add(new($"gateway_{lifecycle.State.ToLowerInvariant()}", lifecycle.Reason ?? $"网关处于 {lifecycle.State} 状态",
                lifecycle.State == GatewayLifecycleStates.Failed ? "Error" : "Warning"));
        if (!string.IsNullOrWhiteSpace(gateway.Error)) warnings.Add(new("gateway_error", gateway.Error!));
        if (gateway.InboxBatches > 0) warnings.Add(new("center_inbox_pending", $"中心收件箱尚有 {gateway.InboxBatches} 批待处理", "Info"));
        if (gateway.DeadLetterBatches > 0) warnings.Add(new("center_dead_letters", $"中心存在 {gateway.DeadLetterBatches} 批死信待处理"));
        var latestRelease = releases.FirstOrDefault();
        if (latestRelease is { State: GatewayReleaseOperationStates.Failed or GatewayReleaseOperationStates.RolledBack })
            warnings.Add(new("release_failed", latestRelease.Error ?? $"最近一次升级操作 {latestRelease.State}"));
        if (!gateway.ConfigurationConfirmed && gateway.Connected)
            warnings.Add(new("configuration_pending", "网关尚未确认当前配置，命令下发已禁用"));
        return new GatewayDiagnosticReport(gateway, recovery, configuration, releases, warnings, Now);
    }
}
