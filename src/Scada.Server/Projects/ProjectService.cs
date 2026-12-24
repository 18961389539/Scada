using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Core.Security;
using Scada.Data;
using Scada.Data.Auditing;
using Scada.Data.Infrastructure;
using Scada.Engine.Calculations;
using Scada.Engine.Health;
using Scada.Engine.Maintenance;
using Scada.Server.Services;

namespace Scada.Server.Projects;

public sealed record ProjectPublishInfo(string Stage, string? Error, ProjectPublishStatus? Status = null,
    string? ErrorCode = null, string? CorrelationId = null);
public sealed record ProjectApplyResult(ProjectPlan Plan, string BaseSha, IReadOnlyList<string> Errors, IReadOnlyList<string> Forbidden, IReadOnlyList<string> Warnings, int? VersionId, string? PreviewToken = null, ProjectPublishInfo? Publish = null, ProjectRollbackVerification? Verification = null, IndustryPackVerification? Pack = null,
    IReadOnlyList<ProjectDeletedTagReference>? DeletedTagReferences = null, IReadOnlyList<string>? CompatibilityUpgrades = null, string? VersionIntegrityError = null, string? ChangeReason = null, string? Operator = null, ProjectPrecheck? Precheck = null,
    IReadOnlyDictionary<string, string>? TemplateParameters = null);

// 工程管理：导出、导入（预览/应用）、版本快照、版本比较与回滚。
// 预览与应用走同一段代码：预览在事务内完整执行后回滚，因此预览通过即应用通过（除非期间配置被他人修改，用 baseSha 检测）。
public sealed class ProjectService(IDbContextFactory<ConfigDbContext> factory, ConfigVersionStore versions, IDbContextFactory<RuntimeDbContext> runtime, AccessModelProvider models, CalcJobConfiguration jobs, ConfigReloader reloader, CalcJobEngine engine, ILogger<ProjectService> logger, Microsoft.Extensions.Options.IOptions<Scada.Core.Options.ScadaSettings> settings, Scada.Core.Interfaces.IProtocolDriverAvailability drivers, IConfiguredSerialProfiles serialProfiles, Scada.Engine.Control.MomentaryControlService? momentary = null, GatewayCenterService? gateways = null, IConfigSnapshot? snapshot = null, ICollectorControl? collector = null, Microsoft.Extensions.Options.IOptionsMonitor<ExternalIntegrationOptions>? external = null, BusinessScenarioService? scenarios = null) : IHealthContributor
{
    private readonly SemaphoreSlim Gate = new(1, 1);
    private volatile string? _snapshotFailure;

    // 自动快照失败（例如画面发布后）：发布本身已生效，但版本线缺一版，需在 /health 可见，直到下一次快照成功。
    public IReadOnlyList<string> Warnings() => _snapshotFailure is string message ? [message] : [];
    // 健康聚合通过接口收集；代码值沿用 /health 客户端已有的分类。
    IEnumerable<SystemWarning> IHealthContributor.HealthWarnings() =>
        Warnings().Select(message => new SystemWarning("config_snapshot_failed", message));
    public void ReportSnapshotFailure(string what, Exception ex)
    {
        _snapshotFailure = $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss} {what}后自动创建配置快照失败：{ex.Message}";
        logger.LogError(ex, "{What}后自动创建配置快照失败", what);
    }

    public async Task<ProjectPackage> ExportAsync(Func<string, int[], bool>? include, string exportedBy, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await ProjectExporter.ExportAsync(db, await models.GetAsync(ct), include, exportedBy, ct);
    }

    public async Task<ConfigVersion?> GetVersionAsync(int id, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.ConfigVersions.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
    }

    public async Task<ProjectPackage> PackageOfAsync(string reference, CancellationToken ct)
    {
        if (reference == "current") return await ExportAsync(null, "system", ct);
        if (!int.TryParse(reference, out var id) || await GetVersionAsync(id, ct) is not ConfigVersion version) throw new ProjectException("版本不存在", 404);
        var package = ProjectFormat.Parse(version.PackageJson);
        await using var db = await factory.CreateDbContextAsync(ct);
        ProjectFormat.UpgradeLegacyRules(package, await ProjectExporter.LegacyRuleKeysAsync(db, ct));
        return package;
    }

    public async Task<ConfigVersion> SnapshotAsync(string kind, string note, int? userId, string userName, CancellationToken ct, string? changeReason = null)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var package = await ProjectExporter.ExportAsync(db, await models.GetAsync(ct), null, userName, ct);
        var reason = string.IsNullOrWhiteSpace(changeReason) ? note : changeReason.Trim();
        var version = await versions.AppendAsync(db, new ConfigVersionDraft(
            kind, note, reason, userId, userName,
            JsonSerializer.Serialize(package, ProjectFormat.Json), ProjectFormat.ContentHash(package),
            JsonSerializer.Serialize(ProjectFormat.Summary(package))), ct);
        AuditOutbox.Enqueue(db, new OperationLog
        {
            UserId = userId, UserName = userName, Ts = version.CreatedTs, Action = $"创建配置快照：{note}", Result = "成功", TargetType = "ConfigVersion",
            Reason = version.ChangeReason,
            Details = JsonSerializer.Serialize(new
            {
                kind, sha256 = version.ContentSha256, changeReason = version.ChangeReason, previousVersionId = version.PreviousVersionId,
                operatorName = userName, summary = ProjectFormat.Summary(package)
            }, ProjectFormat.Json)
        }, () => version.Id);
        await db.SaveChangesAsync(ct);
        _snapshotFailure = null;
        return version;
    }

    // 版本完整性：保存时的内容哈希与包内容不一致（被篡改/损坏）时阻止回滚。
    public static string? VersionIntegrityError(ConfigVersion version)
    {
        var rawHash = ProjectFormat.RawContentHash(version.PackageJson);
        if (rawHash is null) return "目标版本内容无法解析，版本可能已损坏";
        if (!string.Equals(rawHash, version.ContentSha256, StringComparison.OrdinalIgnoreCase))
            return "目标版本内容校验失败：SHA-256 与保存时不一致，版本可能被篡改或损坏";
        return null;
    }

    public static string NormalizeChangeReason(string? changeReason, string label) =>
        string.IsNullOrWhiteSpace(changeReason) ? label : changeReason.Trim() is { Length: > 500 } longReason ? longReason[..500] : changeReason.Trim();

    // 事务提交之后才允许触碰运行时：重载配置快照与采集（同时让授权模型失效、触发实时推送），并让计算引擎重载。
    // ProjectApplier 只接收 DbContext 与纯校验服务，预览路径（含失败回滚）不会到达这里，因此没有事务外副作用：
    // 不改内存缓存、不重载运行时、不推送实时消息、不下发网关配置（网关按已提交配置拉取）、不写审计（审计与快照都在事务内，随回滚撤销）。
    private async Task PublishRuntimeAsync()
    {
        await reloader.ReloadAsync(CancellationToken.None);
        engine.RequestReload();
    }

    // mirror=false：导入；mirror=true：回滚到目标包。dryRun=true 只预览。
    // 预览也会在事务内真实写入再回滚，SQLite 同一时刻只允许一个写事务：预览与发布统一串行，
    // 避免并发预览/安装互相等锁超时变成 500，也避免预览读到另一个工站安装中的半成品。
    public async Task<ProjectApplyResult> RunAsync(ProjectPackage target, bool mirror, ConflictResolution resolution,
        IReadOnlyDictionary<string, ConflictResolution>? overrides, string? expectedBaseSha, string? expectedPreviewToken,
        bool dryRun, AccessContext access, int? userId, string userName, string label, CancellationToken ct,
        string? changeReason = null, string? versionIntegrityError = null,
        Func<ConfigDbContext, CancellationToken, Task>? beforeCommit = null)
    {
        await Gate.WaitAsync(ct);
        try
        {
            var effectiveReason = NormalizeChangeReason(changeReason, label);
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var model = await models.GetAsync(ct);
            var current = await ProjectExporter.ExportAsync(db, model, null, userName, ct);
            var beforeSite = SiteFingerprint();
            var beforeCredentials = await CredentialFingerprintAsync(db, ct);
            var baseSha = ProjectFormat.ContentHash(current);
            ProjectFormat.UpgradeLegacyRules(target, await ProjectExporter.LegacyRuleKeysAsync(db, ct));
            var upgrades = target.CompatibilityUpgrades.Distinct().ToList();
            var previewToken = PreviewToken(baseSha, target, mirror, resolution, overrides);
            if (!dryRun)
            {
                if (string.IsNullOrWhiteSpace(expectedPreviewToken)) throw new ProjectException("请先预览再发布（缺少预览凭据）", 400);
                if (expectedBaseSha is not null && expectedBaseSha != baseSha) throw new ProjectException("预览之后工程配置已被修改，请重新预览", 409);
                if (!string.Equals(expectedPreviewToken, previewToken, StringComparison.OrdinalIgnoreCase))
                    throw new ProjectException("预览之后工程包或冲突策略已变化，请重新预览", 409);
            }
            var plan = ProjectPlanner.Build(current, target, mirror, resolution, overrides);
            var applier = new ProjectApplier(db, jobs, access, userId, userName, runtime, settings.Value, drivers,
                serialProfiles, momentary, dryRun);
            var errors = new List<string>(); var forbidden = new List<string>();
            // 目标版本完整性不通过时直接拒绝，不把损坏/被篡改的包应用到配置库。
            if (!string.IsNullOrEmpty(versionIntegrityError)) errors.Add(versionIntegrityError);
            else if (plan.Effective.Any())
                try { await applier.ApplyAsync(plan, ct); }
                catch (ProjectApplyException ex) { errors.AddRange(ex.Errors); forbidden.AddRange(ex.Forbidden); }
            var deletedRefs = applier.DeletedTagReferences.Count > 0 ? applier.DeletedTagReferences.ToList() : null;
            var warnings = plan.Warnings.Concat(applier.Warnings).Distinct().ToList();
            if (dryRun || errors.Count > 0 || forbidden.Count > 0 || !plan.Effective.Any())
            {
                await transaction.RollbackAsync(ct);
                var preview = new ProjectApplyResult(plan, baseSha, errors, forbidden, warnings, null, previewToken,
                    DeletedTagReferences: deletedRefs, CompatibilityUpgrades: upgrades, VersionIntegrityError: versionIntegrityError,
                    ChangeReason: effectiveReason, Operator: userName);
                return preview with { Precheck = ProjectPrecheckBuilder.Build(preview, mirror, effectiveReason) };
            }
            // 发布：同一事务内记录“变更前”与“变更后”两个快照，并写差分审计（含操作人与变更原因）。
            db.ChangeTracker.Clear();
            var after = await ProjectExporter.ExportAsync(db, model, null, userName, ct);
            var latest = await versions.LatestContentShaAsync(db, ct);
            int? preVersionId = null;
            if (latest != baseSha)
            {
                var pre = await versions.AppendAsync(db, new ConfigVersionDraft(
                    mirror ? "pre-rollback" : "pre-import", $"{label}之前", $"发布前自动快照：{effectiveReason}", userId, userName,
                    JsonSerializer.Serialize(current, ProjectFormat.Json), ProjectFormat.ContentHash(current),
                    JsonSerializer.Serialize(ProjectFormat.Summary(current))), ct);
                // 先落库拿到发布前快照版本号，发布后版本的版本链才能指向它。
                await db.SaveChangesAsync(ct);
                preVersionId = pre.Id;
            }
            var version = await versions.AppendAsync(db, new ConfigVersionDraft(
                mirror ? "rollback" : "import", label, effectiveReason, userId, userName,
                JsonSerializer.Serialize(after, ProjectFormat.Json), ProjectFormat.ContentHash(after),
                JsonSerializer.Serialize(ProjectFormat.Summary(after))), ct);
            var changeRows = ProjectDiffRows.Build(plan.Effective);
            AuditOutbox.Enqueue(db, new OperationLog
            {
                UserId = userId, UserName = userName, Ts = ScadaTime.NowMs(), Action = label, Result = "成功", TargetType = "Project",
                Reason = effectiveReason, CorrelationId = CorrelationContext.Current,
                Details = JsonSerializer.Serialize(new
                {
                    operatorName = userName, changeReason = effectiveReason,
                    baseSha, afterSha = version.ContentSha256,
                    previousVersionId = version.PreviousVersionId, preVersionId,
                    compatibilityUpgrades = upgrades,
                    changes = plan.Effective.Take(1000).Select(x => new
                    {
                        section = x.Section, key = x.FinalKey, action = x.Action,
                        changes = x.Changes.ToDictionary(c => c.Field, c => new { old = c.Old, @new = c.New })
                    }),
                    changeRows = changeRows.Take(500),
                    truncated = plan.Effective.Count() > 1000
                }, ProjectFormat.Json)
            });
            if (beforeCommit is not null) await beforeCommit(db, ct);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            _snapshotFailure = null;
            logger.LogInformation("{Label}：{Count} 项变更", label, plan.Effective.Count());
            var publish = await ApplyPublishedAsync(applier, version.Id, ct);
            // 回滚后核对运行快照、设备连接、网关版本以及站点监听地址/本机凭据是否保持原值。
            var verification = mirror && publish.Status is { RuntimeLoaded: true }
                ? await VerifyRollbackAsync(version.Id, beforeSite, beforeCredentials, ct)
                : null;
            var saved = new ProjectApplyResult(plan, baseSha, [], [], warnings, version.Id, previewToken, publish, verification,
                DeletedTagReferences: null, CompatibilityUpgrades: upgrades, VersionIntegrityError: null,
                ChangeReason: effectiveReason, Operator: userName);
            return saved with { Precheck = ProjectPrecheckBuilder.Build(saved, mirror, effectiveReason) };
        }
        finally { Gate.Release(); }
    }

    // 配置事务已经提交，后续运行时步骤失败不能再说“全部回滚”：返回已保存的版本与失败阶段，供页面重试。
    private async Task<ProjectPublishInfo> ApplyPublishedAsync(ProjectApplier applier, int versionId, CancellationToken ct)
    {
        var correlationId = CorrelationContext.Current ?? CorrelationContext.NewId();
        using var correlationScope = CorrelationContext.With(correlationId);
        await AdvancePublishAsync(versionId, ProjectPublishEvent.Start, correlationId, null, ct);
        // 业务场景回归门禁：任一启用的阻断型场景失败时不发布运行时（配置版本已保存，修复后可重试）。
        if (await BusinessScenarioGateAsync(versionId, correlationId, ct) is { } scenarioBlocked) return scenarioBlocked;
        try
        {
            await applier.ClosePendingAlarmsAsync(ct);
            await AdvancePublishAsync(versionId, ProjectPublishEvent.AlarmsClosed, correlationId, null, ct);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "配置已保存，但关闭待处理告警失败");
            await AdvancePublishAsync(versionId, ProjectPublishEvent.AlarmsFailed, correlationId, "project.publish.alarms_failed", ct);
            return await PublishInfoAsync("alarms", ex.Message, versionId, correlationId, ct);
        }
        try
        {
            await PublishRuntimeAsync();
            await AdvancePublishAsync(versionId, ProjectPublishEvent.RuntimeLoaded, correlationId, null, ct);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "配置已保存，但运行时重载失败");
            await AdvancePublishAsync(versionId, ProjectPublishEvent.RuntimeFailed, correlationId, "project.publish.runtime_failed", ct);
            return await PublishInfoAsync("runtime", ex.Message, versionId, correlationId, ct);
        }
        return await PublishInfoAsync("done", null, versionId, correlationId, ct);
    }

    // 重试生效步骤：配置版本已保存，只需重新收尾运行时。关闭孤儿报警可重复执行，服务重启后仍能按当前测点集合推导。
    public async Task<ProjectPublishInfo> RetryPublishAsync(int versionId, CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try
        {
            var correlationId = CorrelationContext.Current ?? CorrelationContext.NewId();
            using var correlationScope = CorrelationContext.With(correlationId);
            await using var db = await factory.CreateDbContextAsync(ct);
            var existing = await db.ConfigVersions.AsNoTracking().Where(x => x.Id == versionId)
                .Select(x => new { x.PublishState }).SingleOrDefaultAsync(ct);
            if (existing is null)
                throw new ProjectException("版本不存在", 404);
            if (ParsePublishState(existing.PublishState) == ProjectPublishState.Published)
                return await PublishInfoAsync("done", null, versionId, correlationId, ct);
            var retried = await AdvancePublishAsync(versionId, ProjectPublishEvent.Retry, correlationId, null, ct);
            if (!retried.Allowed)
                return await PublishInfoAsync("runtime", retried.Reject?.Message ?? "当前发布状态不能重试", versionId, correlationId, ct);
            if (await BusinessScenarioGateAsync(versionId, correlationId, ct) is { } scenarioBlocked) return scenarioBlocked;
            try
            {
                await CloseOrphanedAlarmsAsync(ct);
                await AdvancePublishAsync(versionId, ProjectPublishEvent.AlarmsClosed, correlationId, null, ct);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "重试版本 #{VersionId}：关闭待处理告警失败", versionId);
                await AdvancePublishAsync(versionId, ProjectPublishEvent.AlarmsFailed, correlationId, "project.publish.alarms_failed", ct);
                return await PublishInfoAsync("alarms", ex.Message, versionId, correlationId, ct);
            }
            try
            {
                await PublishRuntimeAsync();
                await AdvancePublishAsync(versionId, ProjectPublishEvent.RuntimeLoaded, correlationId, null, ct);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "重试版本 #{VersionId}：运行时重载失败", versionId);
                await AdvancePublishAsync(versionId, ProjectPublishEvent.RuntimeFailed, correlationId, "project.publish.runtime_failed", ct);
                return await PublishInfoAsync("runtime", ex.Message, versionId, correlationId, ct);
            }
            return await PublishInfoAsync("done", null, versionId, correlationId, ct);
        }
        finally { Gate.Release(); }
    }

    // 业务回归场景门禁：无场景或全部通过返回 null；失败时返回 stage=scenarios 的发布结果，不阻断已保存的配置版本。
    private async Task<ProjectPublishInfo?> BusinessScenarioGateAsync(int versionId, string correlationId, CancellationToken ct)
    {
        if (scenarios is null)
        {
            await AdvancePublishAsync(versionId, ProjectPublishEvent.ScenariosPassed, correlationId, null, ct);
            return null;
        }
        try
        {
            var suite = await scenarios.RunEnabledAsync("system:publish", blockPublishOnly: true, ct);
            if (suite.AllPassed)
            {
                await AdvancePublishAsync(versionId, ProjectPublishEvent.ScenariosPassed, correlationId, null, ct);
                return null;
            }
            var failed = string.Join("；", suite.Runs.Where(x => !x.Passed).Take(10).Select(x => $"{x.ScenarioName}：{x.Summary}"));
            await AdvancePublishAsync(versionId, ProjectPublishEvent.ScenariosBlocked, correlationId, "project.publish.scenario_blocked", ct);
            return await PublishInfoAsync("scenarios", $"业务回归场景未通过：{failed}", versionId, correlationId, ct);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "配置已保存，但业务回归场景执行失败");
            await AdvancePublishAsync(versionId, ProjectPublishEvent.ScenariosBlocked, correlationId, "project.publish.scenario_blocked", ct);
            return await PublishInfoAsync("scenarios", "业务回归场景执行失败：" + ex.Message, versionId, correlationId, ct);
        }
    }

    // 配置已保存 / 运行时已加载 / 网关已应用三个阶段分别给出状态，互不替代。
    private async Task<ProjectPublishInfo> PublishInfoAsync(string stage, string? error, int versionId, string correlationId, CancellationToken ct)
    {
        var gatewayStatuses = await GatewayStatusesAsync(ct);
        var runtimeLoaded = stage == "done";
        var gatewaysApplied = gatewayStatuses.All(x => x.Applied);
        var errorCode = error is not null ? ProjectPublishStateMachine.ErrorCodeForStage(stage)
            : runtimeLoaded && !gatewaysApplied ? "project.publish.gateways_pending" : null;
        if (runtimeLoaded)
        {
            if (gatewaysApplied)
                await AdvancePublishAsync(versionId, ProjectPublishEvent.PublishConfirmed, correlationId, null, ct);
            else
                await SetPublishErrorAsync(versionId, errorCode, correlationId, ct);
        }
        await using var db = await factory.CreateDbContextAsync(ct);
        var persisted = await db.ConfigVersions.AsNoTracking().Where(x => x.Id == versionId)
            .Select(x => new { x.PublishState, x.PublishErrorCode, x.PublishCorrelationId }).SingleOrDefaultAsync(ct);
        var state = persisted is null ? ProjectPublishState.Saved.ToString() : ParsePublishState(persisted.PublishState).ToString();
        var effectiveCorrelationId = persisted?.PublishCorrelationId ?? correlationId;
        var status = new ProjectPublishStatus(true, versionId, runtimeLoaded, runtimeLoaded ? null : error,
            gatewaysApplied, gatewayStatuses, state, persisted?.PublishErrorCode ?? errorCode, effectiveCorrelationId);
        return new(stage, error, status, errorCode, effectiveCorrelationId);
    }

    private static ProjectPublishState ParsePublishState(string? state) =>
        Enum.TryParse<ProjectPublishState>(state, ignoreCase: true, out var parsed) ? parsed : ProjectPublishState.Saved;

    private async Task<StateMachineDecision<ProjectPublishState>> AdvancePublishAsync(int versionId, ProjectPublishEvent evt,
        string correlationId, string? errorCode, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var raw = await db.ConfigVersions.AsNoTracking().Where(x => x.Id == versionId)
            .Select(x => x.PublishState).SingleOrDefaultAsync(ct);
        var current = ParsePublishState(raw);
        var decision = ProjectPublishStateMachine.Decide(current, evt);
        if (!decision.Allowed) return decision;
        // 同一阶段重复事件（尤其已发布后的重试）保持首次状态、错误码与关联号，不能覆盖首次发布结果。
        if (raw is not null && !decision.StateChanged && decision.To == current) return decision;
        var now = ScadaTime.NowMs();
        await db.ConfigVersions.Where(x => x.Id == versionId).ExecuteUpdateAsync(set => set
            .SetProperty(x => x.PublishState, decision.To.ToString())
            .SetProperty(x => x.PublishErrorCode, errorCode)
            .SetProperty(x => x.PublishCorrelationId, correlationId)
            .SetProperty(x => x.PublishUpdatedTs, now), ct);
        return decision;
    }

    private async Task SetPublishErrorAsync(int versionId, string? errorCode, string correlationId, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        // 已发布状态的错误码与关联号不因后来网关离线被改写；网关阶段由 status.gatewaysApplied 单列。
        await db.ConfigVersions.Where(x => x.Id == versionId && x.PublishState != nameof(ProjectPublishState.Published)).ExecuteUpdateAsync(set => set
            .SetProperty(x => x.PublishErrorCode, errorCode)
            .SetProperty(x => x.PublishCorrelationId, correlationId)
            .SetProperty(x => x.PublishUpdatedTs, ScadaTime.NowMs()), ct);
    }

    private async Task<IReadOnlyList<ProjectGatewayApplyStatus>> GatewayStatusesAsync(CancellationToken ct)
    {
        if (gateways is null) return [];
        try
        {
            var list = await gateways.ListAsync(ct);
            return list.Select(x => new ProjectGatewayApplyStatus(x.Id, x.Name, x.Enabled, x.Connected, x.AgentVersion,
                x.CurrentRevision, x.AppliedRevision, !x.Enabled || x.ConfigurationConfirmed, x.LastSeenTs,
                x.Error ?? x.ReportedError)).ToList();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to read gateway configuration apply status");
            return [];
        }
    }

    private string SiteFingerprint()
    {
        if (external is null) return string.Empty;
        var o = external.CurrentValue;
        return string.Join("|", o.Tcp.Enabled, o.Tcp.ListenAddress, o.Tcp.Port,
            o.ModbusSlave.Enabled, o.ModbusSlave.ListenAddress, o.ModbusSlave.Port,
            o.Iec104Server.Enabled, o.Iec104Server.ListenAddress, o.Iec104Server.Port,
            o.OpcUa.Enabled, o.OpcUa.EndpointUrl);
    }

    private IReadOnlyList<string> ListenAddresses()
    {
        if (external is null) return [];
        var o = external.CurrentValue;
        return [$"tcp {o.Tcp.ListenAddress}:{o.Tcp.Port}", $"opcua {o.OpcUa.EndpointUrl}",
            $"modbusSlave {o.ModbusSlave.ListenAddress}:{o.ModbusSlave.Port}",
            $"iec104 {o.Iec104Server.ListenAddress}:{o.Iec104Server.Port}"];
    }

    private static async Task<Dictionary<string, string?>> CredentialFingerprintAsync(ConfigDbContext db, CancellationToken ct)
    {
        var result = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var device in await db.Devices.AsNoTracking().Select(x => new { x.Id, x.OpcPasswordProtected }).ToListAsync(ct))
            result[$"device:{device.Id}"] = device.OpcPasswordProtected;
        foreach (var channel in await db.NotificationChannels.AsNoTracking().Select(x => new { x.Id, x.SecretProtected }).ToListAsync(ct))
            result[$"channel:{channel.Id}"] = channel.SecretProtected;
        return result;
    }

    private async Task<ProjectRollbackVerification> VerifyRollbackAsync(int versionId, string beforeSite,
        Dictionary<string, string?> beforeCredentials, CancellationToken ct)
    {
        var collectorStatuses = collector?.GetStatuses() ?? [];
        var statusByDevice = collectorStatuses.ToDictionary(x => x.DeviceId);
        await using var db = await factory.CreateDbContextAsync(ct);
        var devices = await db.Devices.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);
        var connections = devices.Select(device =>
        {
            statusByDevice.TryGetValue(device.Id, out var status);
            return new ProjectDeviceConnectionState(device.Id, device.Name, device.Enabled, status?.Online ?? false,
                status?.Error, device.GatewayId);
        }).ToList();
        var afterCredentials = await CredentialFingerprintAsync(db, ct);
        var credentialsPreserved = beforeCredentials.All(pair =>
            !afterCredentials.TryGetValue(pair.Key, out var after) || after == pair.Value);
        var gatewayStatuses = await GatewayStatusesAsync(ct);
        var snap = snapshot;
        var runtimeInfo = new ProjectRuntimeSnapshotInfo(snap?.Version ?? 0, snap?.CollectionVersion ?? 0, snap?.LoadedAt ?? 0,
            snap?.Devices.Count ?? devices.Count, snap?.Tags.Count ?? 0, snap?.AlarmRules.Count ?? 0);
        return new ProjectRollbackVerification(versionId, runtimeInfo, connections, gatewayStatuses,
            gatewayStatuses.All(x => x.Applied), SiteFingerprint() == beforeSite, credentialsPreserved, ListenAddresses());
    }

    private async Task CloseOrphanedAlarmsAsync(CancellationToken ct)
    {
        await using var config = await factory.CreateDbContextAsync(ct);
        var live = (await config.Tags.AsNoTracking().Select(x => x.Id).ToListAsync(ct)).ToHashSet();
        await using var runtimeDb = await runtime.CreateDbContextAsync(ct);
        var active = await runtimeDb.AlarmEvents.AsNoTracking().Where(x => x.EndTs == null)
            .Select(x => new { x.Id, x.TagId }).ToListAsync(ct);
        var orphanIds = active.Where(x => x.TagId is int tagId && !live.Contains(tagId)).Select(x => x.Id).ToList();
        if (orphanIds.Count == 0) return;
        var now = ScadaTime.NowMs();
        foreach (var ids in orphanIds.Chunk(500))
            await runtimeDb.AlarmEvents.Where(x => ids.Contains(x.Id)).ExecuteUpdateAsync(
                s => s.SetProperty(x => x.EndTs, now).SetProperty(x => x.EndReason, "发布重试：测点已不存在"), ct);
    }

    // 预览凭据同时绑定现场基线、工程包内容、方向与冲突策略；任一项变化都必须重新预览。
    public static string PreviewToken(string baseSha, ProjectPackage target, bool mirror, ConflictResolution resolution,
        IReadOnlyDictionary<string, ConflictResolution>? overrides)
    {
        var overrideText = overrides is null ? "" : string.Join("\n",
            overrides.OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => $"{x.Key}={x.Value}"));
        var raw = string.Join("\n", "scada-project-preview-v1", mirror ? "mirror" : "import",
            resolution.ToString(), overrideText, baseSha, ProjectFormat.ContentHash(target));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
    }
}
