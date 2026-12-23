using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;

namespace Scada.Server.Projects;

/// <summary>
/// 跨站同步（B3-07）：同型号母版基线版本、目标站现场状态、三方比较预览、离线升级包与现场应用回执确认。
/// 目标站通过离线工程包描述现场（L）；生成升级包只写待应用状态与回执，不推进已应用基线、不改写现场快照。
/// 只有现场回传应用回执且校验成功后才推进基线并更新现场快照；应用失败站保留原基线，可重新应用或回滚到原基线。
/// 预览后站点锁定字段发生变化会使旧预览计划与待应用升级包失效，必须重新预览。
/// </summary>
public sealed class ProjectSyncService(
    IDbContextFactory<ConfigDbContext> factory,
    IDbContextFactory<RuntimeDbContext> runtimeFactory,
    ProjectService projects)
{
    private const string BaselineCurrent = "current";
    private const string BaselineTemplate = "template";
    private const string BaselineUpload = "upload";
    private const string LockChangedReason = "站点锁定字段已变化，请重新预览";
    private const string LockInvalidatedReason = "同步计划已失效（锁定规则或站点配置已变化），请重新预览";
    private const string LockPendingInvalidatedReason = "站点锁定字段已变化，待应用升级包已失效，请重新预览并生成";

    public static string PlanId() => "SP-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(4));
    public static string ReceiptId() => "SR-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(4));

    public async Task<List<ProjectSyncBaselineView>> ListBaselinesAsync(string? baselineKey, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var query = db.SyncBaselines.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(baselineKey))
        {
            var key = baselineKey.Trim();
            query = query.Where(x => x.BaselineKey == key);
        }
        var rows = await query.OrderBy(x => x.BaselineKey).ThenByDescending(x => x.Version).ToListAsync(ct);
        return rows.Select(ToView).ToList();
    }

    public async Task<ProjectSyncBaselineDetail?> GetBaselineAsync(int id, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var row = await db.SyncBaselines.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        return row is null ? null : new ProjectSyncBaselineDetail(ToView(row), ParsePackage(row.PackageJson, "基线工程包损坏"));
    }

    public async Task<ProjectSyncBaselineView> CreateBaselineAsync(
        ProjectSyncBaselineRequest request, string userName, CancellationToken ct)
    {
        var key = Clean(request.BaselineKey, "基线键", 1, 100) ?? throw new ProjectException("请填写基线键（同型号标识）");
        var name = Clean(request.Name, "基线名称", 1, 200) ?? throw new ProjectException("请填写基线名称");
        var note = CleanOptional(request.Note, "基线说明", 500);
        ProjectPackage package;
        string source;
        if (request.Package is { ValueKind: JsonValueKind.Object } raw)
        {
            package = ParsePackage(raw.GetRawText(), "基线工程包格式无效");
            source = CleanOptional(request.Source, "基线来源", 32) ?? BaselineUpload;
        }
        else if (!string.IsNullOrWhiteSpace(request.PackId))
        {
            var manifest = BuiltInIndustryPacks.Find(request.PackId.Trim()) ?? throw new ProjectException("未找到行业模板", 404);
            if (IndustryPackService.Validate(manifest) is string invalid) throw new ProjectException(invalid);
            var values = IndustryPackService.ResolveParameters(manifest, request.Parameters);
            package = IndustryPackService.RenderPayload(manifest.Payload!, values, manifest.Parameters);
            source = CleanOptional(request.Source, "基线来源", 32) ?? BaselineTemplate;
        }
        else
        {
            package = await projects.ExportAsync(null, userName, ct);
            source = CleanOptional(request.Source, "基线来源", 32) ?? BaselineCurrent;
        }

        await using var db = await factory.CreateDbContextAsync(ct);
        var latest = await db.SyncBaselines.AsNoTracking().Where(x => x.BaselineKey == key)
            .MaxAsync(x => (int?)x.Version, ct) ?? 0;
        var entity = new SyncBaseline
        {
            BaselineKey = key,
            Version = latest + 1,
            Name = name,
            Source = source,
            PackageJson = SerializePackage(package),
            ContentSha256 = ProjectFormat.ContentHash(package),
            SummaryJson = JsonSerializer.Serialize(ProjectFormat.Summary(package), ProjectFormat.Json),
            Note = note ?? "",
            CreatedBy = string.IsNullOrWhiteSpace(userName) ? "unknown" : userName,
            CreatedTs = ScadaTime.NowMs()
        };
        db.SyncBaselines.Add(entity);
        await db.SaveChangesAsync(ct);
        return ToView(entity);
    }

    public async Task<List<ProjectSyncSiteView>> ListSitesAsync(CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var rows = await db.SiteSyncStates.AsNoTracking().OrderBy(x => x.SiteId).ToListAsync(ct);
        return rows.Select(ToView).ToList();
    }

    public async Task<ProjectSyncSiteView> RegisterSiteAsync(
        ProjectSyncSiteRequest request, string userName, CancellationToken ct)
    {
        var siteId = Clean(request.SiteId, "站点标识", 1, 100) ?? throw new ProjectException("请填写站点标识");
        var name = Clean(request.Name, "站点名称", 1, 200) ?? throw new ProjectException("请填写站点名称");
        var baselineKey = Clean(request.BaselineKey, "基线键", 1, 100) ?? throw new ProjectException("请填写站点所属基线键");
        await using var db = await factory.CreateDbContextAsync(ct);
        if (!await db.SyncBaselines.AsNoTracking().AnyAsync(x => x.BaselineKey == baselineKey, ct))
            throw new ProjectException($"基线键「{baselineKey}」尚无已发布母版基线，请先创建基线");

        var locks = NormalizeLocks(request.LockedFields);
        var locksJson = LocksSnapshotJson(locks);
        var existing = await db.SiteSyncStates.FirstOrDefaultAsync(x => x.SiteId == siteId, ct);
        var now = ScadaTime.NowMs();
        var operatorName = string.IsNullOrWhiteSpace(userName) ? "unknown" : userName;
        if (existing is null)
        {
            if (request.LivePackage is not { ValueKind: JsonValueKind.Object } raw)
                throw new ProjectException("请提供目标站现场工程包（livePackage）");
            var package = ParsePackage(raw.GetRawText(), "目标站现场工程包格式无效");
            existing = new SiteSyncState
            {
                SiteId = siteId,
                Name = name,
                BaselineKey = baselineKey,
                Enabled = request.Enabled ?? true,
                LivePackageJson = SerializePackage(package),
                LiveSha256 = ProjectFormat.ContentHash(package),
                LockedFieldsJson = locksJson,
                PublishState = ProjectSyncStatus.SiteIdle,
                UpdatedBy = operatorName,
                UpdatedTs = now
            };
            db.SiteSyncStates.Add(existing);
        }
        else
        {
            var baselineKeyChanged = !string.Equals(existing.BaselineKey, baselineKey, StringComparison.Ordinal);
            if (baselineKeyChanged)
            {
                existing.AppliedBaselineId = null;
                existing.AppliedBaselineVersion = null;
                existing.AppliedBaselineSha256 = "";
            }
            existing.Name = name;
            existing.BaselineKey = baselineKey;
            if (request.Enabled is bool enabled) existing.Enabled = enabled;
            var lockChanged = request.LockedFields is not null
                && !string.Equals(LocksSnapshotJson(ParseLocks(existing.LockedFieldsJson)), locksJson, StringComparison.Ordinal);
            if (request.LockedFields is not null) existing.LockedFieldsJson = locksJson;
            var snapshotChanged = false;
            var newLiveSha = existing.LiveSha256;
            if (request.LivePackage is { ValueKind: JsonValueKind.Object } raw)
            {
                var package = ParsePackage(raw.GetRawText(), "目标站现场工程包格式无效");
                newLiveSha = ProjectFormat.ContentHash(package);
                snapshotChanged = !string.Equals(newLiveSha, existing.LiveSha256, StringComparison.Ordinal);
                existing.LivePackageJson = SerializePackage(package);
                existing.LiveSha256 = newLiveSha;
            }
            if (baselineKeyChanged)
            {
                await InvalidatePreviewPlansAsync(db, existing.SiteId, "站点所属基线键已变化，请重新预览", ct);
                await InvalidatePendingAsync(db, existing, "站点所属基线键已变化，待应用升级包已失效，请重新预览并生成", ct);
            }
            if (lockChanged)
            {
                await InvalidatePreviewPlansAsync(db, existing.SiteId, LockChangedReason, ct);
                await InvalidatePendingAsync(db, existing, LockPendingInvalidatedReason, ct);
            }
            if (snapshotChanged && !string.IsNullOrWhiteSpace(existing.PendingReceiptId)
                && !string.Equals(newLiveSha, existing.PendingTargetSha256, StringComparison.OrdinalIgnoreCase))
                await InvalidatePendingAsync(db, existing, "现场快照已变化，待应用的升级包已失效，请重新预览并生成", ct);
            existing.UpdatedBy = operatorName;
            existing.UpdatedTs = now;
        }
        await db.SaveChangesAsync(ct);
        return ToView(existing);
    }

    public async Task<ProjectSyncSiteView> UpdateSnapshotAsync(
        string siteId, ProjectSyncSnapshotRequest request, string userName, CancellationToken ct)
    {
        var cleaned = Clean(siteId, "站点标识", 1, 100) ?? throw new ProjectException("缺少站点标识");
        if (request.Package is not { ValueKind: JsonValueKind.Object } raw)
            throw new ProjectException("请提供目标站现场工程包");
        var package = ParsePackage(raw.GetRawText(), "目标站现场工程包格式无效");
        await using var db = await factory.CreateDbContextAsync(ct);
        var state = await db.SiteSyncStates.FirstOrDefaultAsync(x => x.SiteId == cleaned, ct)
            ?? throw new ProjectException("目标站不存在", 404);
        var now = ScadaTime.NowMs();
        var newSha = ProjectFormat.ContentHash(package);
        // 现场快照已变化（且不等于待应用升级包本身）时，基于旧快照生成的待应用升级包不再安全，需重新预览生成。
        if (!string.IsNullOrWhiteSpace(state.PendingReceiptId)
            && !string.Equals(newSha, state.PendingTargetSha256, StringComparison.OrdinalIgnoreCase))
            await InvalidatePendingAsync(db, state, "现场快照已变化，待应用的升级包已失效，请重新预览并生成", ct);
        state.LivePackageJson = SerializePackage(package);
        state.LiveSha256 = newSha;
        state.UpdatedBy = string.IsNullOrWhiteSpace(userName) ? "unknown" : userName;
        state.UpdatedTs = now;
        await db.SaveChangesAsync(ct);
        return ToView(state);
    }

    public async Task<ProjectSyncSiteView> UpdateLocksAsync(string siteId, ProjectSyncLocksRequest request, string userName, CancellationToken ct)
    {
        var cleaned = Clean(siteId, "站点标识", 1, 100) ?? throw new ProjectException("缺少站点标识");
        var locks = NormalizeLocks(request.Fields);
        var locksJson = LocksSnapshotJson(locks);
        await using var db = await factory.CreateDbContextAsync(ct);
        var state = await db.SiteSyncStates.FirstOrDefaultAsync(x => x.SiteId == cleaned, ct)
            ?? throw new ProjectException("目标站不存在", 404);
        var now = ScadaTime.NowMs();
        var changed = !string.Equals(LocksSnapshotJson(ParseLocks(state.LockedFieldsJson)), locksJson, StringComparison.Ordinal);
        if (changed)
        {
            state.LockedFieldsJson = locksJson;
            // 预览合并结果依赖锁定规则：锁定字段一旦变化，旧的预览计划与待应用升级包全部失效。
            await InvalidatePreviewPlansAsync(db, state.SiteId, LockChangedReason, ct);
            await InvalidatePendingAsync(db, state, LockPendingInvalidatedReason, ct);
        }
        state.UpdatedBy = string.IsNullOrWhiteSpace(userName) ? "unknown" : userName;
        state.UpdatedTs = now;
        await db.SaveChangesAsync(ct);
        return ToView(state);
    }

    public async Task<ProjectSyncSiteView> SetEnabledAsync(string siteId, bool enabled, string userName, CancellationToken ct)
    {
        var cleaned = Clean(siteId, "站点标识", 1, 100) ?? throw new ProjectException("缺少站点标识");
        await using var db = await factory.CreateDbContextAsync(ct);
        var state = await db.SiteSyncStates.FirstOrDefaultAsync(x => x.SiteId == cleaned, ct)
            ?? throw new ProjectException("目标站不存在", 404);
        state.Enabled = enabled;
        state.UpdatedBy = string.IsNullOrWhiteSpace(userName) ? "unknown" : userName;
        state.UpdatedTs = ScadaTime.NowMs();
        await db.SaveChangesAsync(ct);
        return ToView(state);
    }

    public async Task<ProjectSyncPlanView> PreviewAsync(ProjectSyncPreviewRequest request, string userName, CancellationToken ct)
    {
        var siteId = Clean(request.SiteId, "站点标识", 1, 100) ?? throw new ProjectException("请选择目标站点");
        await using var db = await factory.CreateDbContextAsync(ct);
        var site = await db.SiteSyncStates.AsNoTracking().FirstOrDefaultAsync(x => x.SiteId == siteId, ct)
            ?? throw new ProjectException("目标站不存在", 404);
        var latest = await db.SyncBaselines.AsNoTracking().Where(x => x.BaselineKey == site.BaselineKey)
            .OrderByDescending(x => x.Version).FirstOrDefaultAsync(ct)
            ?? throw new ProjectException("该型号尚无母版基线，请先创建基线");
        SyncBaseline master;
        if (request.BaselineId is int requestedId)
        {
            master = await db.SyncBaselines.AsNoTracking().FirstOrDefaultAsync(x => x.Id == requestedId, ct)
                ?? throw new ProjectException("母版基线不存在", 404);
            if (!string.Equals(master.BaselineKey, site.BaselineKey, StringComparison.Ordinal))
                throw new ProjectException("所选基线不属于该站点的型号基线键");
            if (master.Version != latest.Version)
                throw new ProjectException($"所选基线不是最新母版（最新为 v{latest.Version}），请使用最新基线预览");
        }
        else master = latest;
        SyncBaseline? previous = null;
        if (site.AppliedBaselineId is int appliedId)
            previous = await db.SyncBaselines.AsNoTracking().FirstOrDefaultAsync(x => x.Id == appliedId, ct);

        var masterPackage = ParsePackage(master.PackageJson, "母版基线工程包损坏");
        var livePackage = ParsePackage(site.LivePackageJson, "目标站现场工程包损坏");
        var previousPackage = previous is null ? null : ParsePackage(previous.PackageJson, "上次母版基线工程包损坏");
        var siteLocks = ParseLocks(site.LockedFieldsJson);

        var merge = ProjectSyncPlanner.Merge(previousPackage, masterPackage, livePackage, siteLocks);
        var (dependencies, dependencyErrors) = ProjectSyncPlanner.CollectDependencies(merge.Merged);
        var risks = ProjectSyncPlanner.BuildRisks(merge);
        var errors = new List<string>(dependencyErrors);
        var warnings = new List<string>();
        if (!site.Enabled) errors.Add("站点未开放同步试点，请在站点设置中启用后再发布");
        if (merge.Conflicts > 0) warnings.Add($"存在 {merge.Conflicts} 项三方冲突，冲突字段已保留现场值，需在站点锁定规则中确认或由现场处理后重新预览");
        if (site.AppliedBaselineId is null) warnings.Add("该站点尚无已应用基线，本次为首次同步，回退将回到发布前现场快照");
        var mergedSha = ProjectFormat.ContentHash(merge.Merged);
        var summary = Summarize(merge.Changes, merge.Conflicts);
        var entity = new ProjectSyncPlan
        {
            PlanId = PlanId(),
            SiteId = site.SiteId,
            BaselineId = master.Id,
            BaselineVersion = master.Version,
            BaselineSha256 = master.ContentSha256,
            PreviousBaselineId = previous?.Id,
            PreviousBaselineVersion = previous?.Version,
            PreviousBaselineSha256 = previous?.ContentSha256 ?? "",
            LiveSha256 = site.LiveSha256,
            LockedFieldsJson = LocksSnapshotJson(siteLocks),
            MergedPackageJson = SerializePackage(merge.Merged),
            MergedSha256 = mergedSha,
            ChangesJson = JsonSerializer.Serialize(merge.Changes, ProjectFormat.Json),
            RisksJson = JsonSerializer.Serialize(risks, ProjectFormat.Json),
            DependenciesJson = JsonSerializer.Serialize(dependencies, ProjectFormat.Json),
            ErrorsJson = JsonSerializer.Serialize(errors, ProjectFormat.Json),
            WarningsJson = JsonSerializer.Serialize(warnings, ProjectFormat.Json),
            SummaryJson = JsonSerializer.Serialize(summary, ProjectFormat.Json),
            RollbackBaselineId = previous?.Id,
            RollbackBaselineVersion = previous?.Version,
            RollbackSha256 = previous?.ContentSha256 ?? "",
            RollbackSnapshotSha256 = site.LiveSha256,
            Ready = errors.Count == 0 && merge.Conflicts == 0,
            Status = "previewed",
            CreatedBy = string.IsNullOrWhiteSpace(userName) ? "unknown" : userName,
            CreatedTs = ScadaTime.NowMs()
        };
        db.ProjectSyncPlans.Add(entity);
        await db.SaveChangesAsync(ct);
        return ToView(entity);
    }

    public async Task<ProjectSyncPlanView?> GetPlanAsync(string planId, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var entity = await db.ProjectSyncPlans.AsNoTracking().FirstOrDefaultAsync(x => x.PlanId == planId, ct);
        return entity is null ? null : ToView(entity);
    }

    public async Task<ProjectSyncPublishResult> PublishAsync(string planId, string? note, string userName, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var plan = await db.ProjectSyncPlans.FirstOrDefaultAsync(x => x.PlanId == planId, ct)
            ?? throw new ProjectException("同步计划不存在", 404);
        if (plan.Status == ProjectSyncStatus.AwaitingApply)
            throw new ProjectException("该同步计划已生成升级包，正在等待现场应用回执，不能重复生成", 409);
        if (plan.Status == ProjectSyncStatus.Applied)
            throw new ProjectException("该同步计划已完成现场应用，不能重复生成", 409);
        var site = await db.SiteSyncStates.FirstOrDefaultAsync(x => x.SiteId == plan.SiteId, ct)
            ?? throw new ProjectException("目标站不存在", 404);
        var operatorName = string.IsNullOrWhiteSpace(userName) ? "unknown" : userName;
        var now = ScadaTime.NowMs();
        var errors = new List<string>();

        var latestVersion = await db.SyncBaselines.AsNoTracking().Where(x => x.BaselineKey == site.BaselineKey)
            .MaxAsync(x => (int?)x.Version, ct) ?? 0;
        if (!site.Enabled) errors.Add("站点未开放同步试点");
        if (plan.Status == ProjectSyncStatus.Invalidated) errors.Add(LockInvalidatedReason);
        else if (plan.Status != ProjectSyncStatus.Previewed || !plan.Ready)
            errors.Add("同步计划未就绪（存在未解决冲突或错误），请处理后重新预览");
        if (plan.BaselineVersion != latestVersion) errors.Add("已有更新母版基线，请重新预览后再发布");
        if (site.AppliedBaselineId != plan.PreviousBaselineId
            || site.AppliedBaselineVersion != plan.PreviousBaselineVersion
            || site.AppliedBaselineSha256 != plan.PreviousBaselineSha256)
            errors.Add("目标站已应用基线已变化，请重新预览");
        if (site.LiveSha256 != plan.LiveSha256)
            errors.Add("目标站现场快照已变化，请重新预览");
        if (!string.Equals(LocksSnapshotJson(ParseLocks(site.LockedFieldsJson)), plan.LockedFieldsJson, StringComparison.Ordinal))
            errors.Add(LockChangedReason);

        ProjectPackage? mergedPackage = null;
        if (errors.Count == 0)
        {
            try
            {
                mergedPackage = ParsePackage(plan.MergedPackageJson, "合并工程包损坏");
                if (ProjectFormat.ContentHash(mergedPackage) != plan.MergedSha256)
                    errors.Add("合并工程包完整性校验失败，请重新预览");
            }
            catch (ProjectException ex) { errors.Add(ex.Message); }
        }

        var snapshotPackage = site.LivePackageJson;
        var snapshotSha = site.LiveSha256;
        var receiptId = ReceiptId();
        var risks = Deserialize<List<ProjectSyncRisk>>(plan.RisksJson) ?? [];
        var dependencies = Deserialize<List<ProjectSyncDependency>>(plan.DependenciesJson) ?? [];
        if (errors.Count > 0)
        {
            var failed = new SyncReceipt
            {
                ReceiptId = receiptId,
                PlanId = plan.PlanId,
                SiteId = site.SiteId,
                BaselineId = plan.BaselineId,
                BaselineVersion = plan.BaselineVersion,
                BaselineSha256 = plan.BaselineSha256,
                TargetSha256 = plan.MergedSha256,
                SnapshotSha256 = snapshotSha,
                SnapshotPackageJson = snapshotPackage,
                RollbackBaselineId = plan.RollbackBaselineId,
                RollbackBaselineVersion = plan.RollbackBaselineVersion,
                RollbackSha256 = plan.RollbackSha256,
                PackageJson = JsonSerializer.Serialize(new
                {
                    targetSite = site.SiteId, siteName = site.Name, baselineKey = site.BaselineKey,
                    planId = plan.PlanId, receiptId,
                    baselineId = plan.BaselineId, baselineVersion = plan.BaselineVersion,
                    baselineSha256 = plan.BaselineSha256, targetSha256 = plan.MergedSha256,
                    rollbackBaselineId = plan.RollbackBaselineId, rollbackBaselineVersion = plan.RollbackBaselineVersion,
                    rollbackSha256 = plan.RollbackSha256, dependencies, risks,
                    targetPackage = (JsonNode?)null
                }, ProjectFormat.Json),
                Status = ProjectSyncStatus.Failed,
                Error = Truncate(string.Join("；", errors.Distinct(StringComparer.Ordinal)), 1000),
                BaselineAdvanced = false,
                PublishedBy = operatorName,
                PublishedTs = now
            };
            db.SyncReceipts.Add(failed);
            if (plan.Status != ProjectSyncStatus.Invalidated) plan.Status = ProjectSyncStatus.Failed;
            plan.PublishedBy = operatorName;
            plan.PublishedTs = now;
            plan.ReceiptId = receiptId;
            await db.SaveChangesAsync(ct);
            await AuditAsync(operatorName, failed, ct);
            return new ProjectSyncPublishResult(ToView(failed), ToView(site));
        }

        var mergedJson = SerializePackage(mergedPackage!);
        var envelope = new JsonObject
        {
            ["planId"] = plan.PlanId,
            ["receiptId"] = receiptId,
            ["issuedTs"] = now,
            ["targetSite"] = site.SiteId,
            ["siteName"] = site.Name,
            ["baselineKey"] = site.BaselineKey,
            ["baselineId"] = plan.BaselineId,
            ["baselineVersion"] = plan.BaselineVersion,
            ["baselineSha256"] = plan.BaselineSha256,
            ["targetSha256"] = plan.MergedSha256,
            ["snapshotSha256"] = snapshotSha,
            ["rollbackBaselineId"] = plan.RollbackBaselineId,
            ["rollbackBaselineVersion"] = plan.RollbackBaselineVersion,
            ["rollbackSha256"] = plan.RollbackSha256,
            ["dependencies"] = JsonSerializer.SerializeToNode(dependencies, ProjectFormat.Json),
            ["risks"] = JsonSerializer.SerializeToNode(risks, ProjectFormat.Json),
            ["note"] = CleanOptional(note, "发布备注", 500),
            ["targetPackage"] = JsonNode.Parse(mergedJson)
        };
        // 同一站点只保留一个待现场确认的升级包：新升级包生成后，旧的待应用回执自动失效。
        await InvalidatePendingAsync(db, site, "已被新的升级包替代，请使用最新升级包", ct);
        var receipt = new SyncReceipt
        {
            ReceiptId = receiptId,
            PlanId = plan.PlanId,
            SiteId = site.SiteId,
            BaselineId = plan.BaselineId,
            BaselineVersion = plan.BaselineVersion,
            BaselineSha256 = plan.BaselineSha256,
            TargetSha256 = plan.MergedSha256,
            SnapshotSha256 = snapshotSha,
            SnapshotPackageJson = snapshotPackage,
            RollbackBaselineId = plan.RollbackBaselineId,
            RollbackBaselineVersion = plan.RollbackBaselineVersion,
            RollbackSha256 = plan.RollbackSha256,
            PackageJson = envelope.ToJsonString(ProjectFormat.Json),
            Status = ProjectSyncStatus.AwaitingApply,
            Error = null,
            BaselineAdvanced = false,
            PublishedBy = operatorName,
            PublishedTs = now
        };
        db.SyncReceipts.Add(receipt);
        plan.Status = ProjectSyncStatus.AwaitingApply;
        plan.PublishedBy = operatorName;
        plan.PublishedTs = now;
        plan.ReceiptId = receiptId;

        // 只记录待应用升级包；已应用基线、现场快照保持不变，等现场回传应用回执并校验成功后再推进。
        site.PendingReceiptId = receiptId;
        site.PendingBaselineId = plan.BaselineId;
        site.PendingBaselineVersion = plan.BaselineVersion;
        site.PendingBaselineSha256 = plan.BaselineSha256;
        site.PendingTargetSha256 = plan.MergedSha256;
        site.PendingSinceTs = now;
        site.PublishState = ProjectSyncStatus.AwaitingApply;
        site.LastReceiptId = receiptId;
        site.UpdatedBy = operatorName;
        site.UpdatedTs = now;
        await db.SaveChangesAsync(ct);
        await AuditAsync(operatorName, receipt, ct);
        return new ProjectSyncPublishResult(ToView(receipt), ToView(site));
    }

    /// <summary>
    /// 现场应用回执确认：目标站导入离线升级包并校验后回传结果。
    /// 校验成功才推进已应用基线与现场快照；校验失败只记录失败并保留原基线与原现场快照，可重新应用；
    /// 同一回执重复导入不重复更新（返回 Duplicate=true）。
    /// </summary>
    public async Task<ProjectSyncApplyResult> ConfirmApplyAsync(
        string receiptId, ProjectSyncApplyReceiptRequest request, string userName, CancellationToken ct)
    {
        var cleanedReceiptId = Clean(receiptId, "回执编号", 1, 64) ?? throw new ProjectException("缺少回执编号");
        var bodyReceiptId = CleanOptional(request.ReceiptId, "回执编号", 64);
        if (bodyReceiptId is not null && !string.Equals(bodyReceiptId, cleanedReceiptId, StringComparison.Ordinal))
            throw new ProjectException("应用回执编号与请求路径不一致");
        var bodySiteId = CleanOptional(request.SiteId, "站点标识", 100);
        var bodyTargetSha = CleanOptional(request.TargetSha256, "目标包摘要", 128);
        await using var db = await factory.CreateDbContextAsync(ct);
        var receipt = await db.SyncReceipts.FirstOrDefaultAsync(x => x.ReceiptId == cleanedReceiptId, ct)
            ?? throw new ProjectException("同步回执不存在", 404);
        if (bodySiteId is not null && !string.Equals(bodySiteId, receipt.SiteId, StringComparison.Ordinal))
            throw new ProjectException("应用回执站点与升级包目标站不一致");
        var site = await db.SiteSyncStates.FirstOrDefaultAsync(x => x.SiteId == receipt.SiteId, ct)
            ?? throw new ProjectException("目标站不存在", 404);
        var operatorName = string.IsNullOrWhiteSpace(userName) ? "unknown" : userName;

        if (receipt.Status == ProjectSyncStatus.Applied)
        {
            if (request.Success == false)
                throw new ProjectException("该回执已确认应用成功，不能再次登记为失败", 409);
            if (request.BaselineVersion is int appliedVersion && appliedVersion != receipt.BaselineVersion)
                throw new ProjectException("该回执已确认应用成功，回执基线版本与升级包不一致", 409);
            if (bodyTargetSha is not null && !ShaEquals(bodyTargetSha, receipt.TargetSha256))
                throw new ProjectException("该回执已确认应用成功，回执摘要与升级包不一致", 409);
            return new ProjectSyncApplyResult(ToView(receipt), ToView(site), true);
        }
        if (receipt.Status == ProjectSyncStatus.Failed)
            throw new ProjectException("该回执未生成升级包（发布校验未通过），不能确认应用", 409);
        if (receipt.Status == ProjectSyncStatus.Superseded)
            throw new ProjectException("该升级包已失效（已被新升级包替代或站点配置已变化），请重新预览并生成", 409);
        if (receipt.Status is not (ProjectSyncStatus.AwaitingApply or ProjectSyncStatus.ApplyFailed))
            throw new ProjectException("该回执当前状态不能确认应用", 409);

        if (!string.Equals(site.PendingReceiptId, receipt.ReceiptId, StringComparison.Ordinal))
            throw new ProjectException("该回执不是目标站当前待应用的升级包，请重新预览并生成", 409);
        // 升级包基于生成时的已应用基线做三方合并；确认时目标站已应用基线必须仍是当时的回滚基线。
        if (site.AppliedBaselineId != receipt.RollbackBaselineId
            || site.AppliedBaselineVersion != receipt.RollbackBaselineVersion
            || site.AppliedBaselineSha256 != receipt.RollbackSha256)
            throw new ProjectException("目标站已应用基线已变化，该升级包已过期，请重新预览并生成", 409);

        var now = ScadaTime.NowMs();
        var errors = new List<string>();
        string? targetJson = null;
        try
        {
            var envelope = JsonNode.Parse(receipt.PackageJson) as JsonObject;
            if (envelope?["targetPackage"] is JsonNode targetNode)
            {
                targetJson = targetNode.ToJsonString(ProjectFormat.Json);
                var targetPackage = ParsePackage(targetJson, "升级包目标工程包损坏");
                if (!ShaEquals(ProjectFormat.ContentHash(targetPackage), receipt.TargetSha256))
                    errors.Add("升级包目标工程包摘要校验失败");
            }
            else errors.Add("升级包缺少目标工程包");
        }
        catch (Exception ex) when (ex is JsonException or ProjectException)
        {
            errors.Add("升级包内容损坏，无法确认应用");
        }

        if (request.Success is null) errors.Add("应用回执未声明校验结果");
        else if (request.Success == false)
        {
            var reason = CleanOptional(request.Error, "失败原因", 500);
            errors.Add(reason is null ? "现场应用校验失败" : $"现场应用校验失败：{reason}");
        }
        else
        {
            if (bodyTargetSha is null) errors.Add("应用回执缺少目标包摘要");
            else if (!ShaEquals(bodyTargetSha, receipt.TargetSha256)) errors.Add("应用回执目标包摘要与升级包不一致");
            if (request.BaselineVersion is int reportedVersion && reportedVersion != receipt.BaselineVersion)
                errors.Add($"应用回执基线版本 v{reportedVersion} 与升级包 v{receipt.BaselineVersion} 不一致");
        }

        var appliedBy = CleanOptional(request.AppliedBy, "现场确认人", 100) ?? operatorName;
        var reportedSha = bodyTargetSha ?? "";
        if (errors.Count > 0)
        {
            var message = Truncate(string.Join("；", errors.Distinct(StringComparer.Ordinal)), 1000);
            // 同一失败回执重复导入：结果完全一致时不重复更新次数、时间与审计。
            if (receipt.Status == ProjectSyncStatus.ApplyFailed
                && string.Equals(receipt.Error, message, StringComparison.Ordinal)
                && string.Equals(receipt.AppliedSha256, reportedSha, StringComparison.OrdinalIgnoreCase))
                return new ProjectSyncApplyResult(ToView(receipt), ToView(site), true);

            receipt.ApplyAttempts += 1;
            receipt.Status = ProjectSyncStatus.ApplyFailed;
            receipt.BaselineAdvanced = false;
            receipt.Error = message;
            receipt.AppliedSha256 = Truncate(reportedSha, 128);
            receipt.AppliedBy = appliedBy;
            receipt.AppliedTs = now;
            var failedPlan = await db.ProjectSyncPlans.FirstOrDefaultAsync(x => x.PlanId == receipt.PlanId, ct);
            if (failedPlan is not null && failedPlan.Status is ProjectSyncStatus.AwaitingApply or ProjectSyncStatus.ApplyFailed)
                failedPlan.Status = ProjectSyncStatus.ApplyFailed;
            // 失败站保留原已应用基线、原现场快照与待应用回执，便于重新应用同一升级包或回滚到原基线。
            site.PublishState = ProjectSyncStatus.SiteApplyFailed;
            site.LastReceiptId = receipt.ReceiptId;
            site.UpdatedBy = operatorName;
            site.UpdatedTs = now;
            await db.SaveChangesAsync(ct);
            await AuditAsync(operatorName, receipt, ct);
            return new ProjectSyncApplyResult(ToView(receipt), ToView(site), false);
        }

        receipt.ApplyAttempts += 1;
        receipt.Status = ProjectSyncStatus.Applied;
        receipt.BaselineAdvanced = true;
        receipt.Error = null;
        receipt.AppliedSha256 = receipt.TargetSha256;
        receipt.AppliedBy = appliedBy;
        receipt.AppliedTs = now;

        var appliedPlan = await db.ProjectSyncPlans.FirstOrDefaultAsync(x => x.PlanId == receipt.PlanId, ct);
        if (appliedPlan is not null)
        {
            appliedPlan.Status = ProjectSyncStatus.Applied;
            appliedPlan.AppliedBy = appliedBy;
            appliedPlan.AppliedTs = now;
        }

        site.AppliedBaselineId = receipt.BaselineId;
        site.AppliedBaselineVersion = receipt.BaselineVersion;
        site.AppliedBaselineSha256 = receipt.BaselineSha256;
        site.LivePackageJson = targetJson!;
        site.LiveSha256 = receipt.TargetSha256;
        site.PendingReceiptId = null;
        site.PendingBaselineId = null;
        site.PendingBaselineVersion = null;
        site.PendingBaselineSha256 = "";
        site.PendingTargetSha256 = "";
        site.PendingSinceTs = null;
        site.PublishState = ProjectSyncStatus.SiteIdle;
        site.LastReceiptId = receipt.ReceiptId;
        site.UpdatedBy = operatorName;
        site.UpdatedTs = now;
        await db.SaveChangesAsync(ct);
        await AuditAsync(operatorName, receipt, ct);
        return new ProjectSyncApplyResult(ToView(receipt), ToView(site), false);
    }

    public async Task<List<ProjectSyncReceiptView>> ListReceiptsAsync(string siteId, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var rows = await db.SyncReceipts.AsNoTracking().Where(x => x.SiteId == siteId)
            .OrderByDescending(x => x.PublishedTs).ThenByDescending(x => x.Id).Take(100).ToListAsync(ct);
        return rows.Select(ToView).ToList();
    }

    public async Task<(SyncReceipt Entity, ProjectPackage? Snapshot)?> GetReceiptAsync(string receiptId, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var row = await db.SyncReceipts.AsNoTracking().FirstOrDefaultAsync(x => x.ReceiptId == receiptId, ct);
        if (row is null) return null;
        ProjectPackage? snapshot = null;
        if (!string.IsNullOrWhiteSpace(row.SnapshotPackageJson) && row.SnapshotPackageJson != "{}")
        {
            try { snapshot = ParsePackage(row.SnapshotPackageJson, "现场快照损坏"); }
            catch (ProjectException) { snapshot = null; }
        }
        return (row, snapshot);
    }

    private async Task AuditAsync(string userName, SyncReceipt receipt, CancellationToken ct)
    {
        try
        {
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            runtime.OperationLogs.Add(new OperationLog
            {
                UserName = userName,
                Ts = receipt.AppliedTs ?? receipt.PublishedTs,
                Action = receipt.Status switch
                {
                    ProjectSyncStatus.AwaitingApply => "跨站同步生成升级包",
                    ProjectSyncStatus.Applied => "跨站同步应用确认",
                    ProjectSyncStatus.ApplyFailed => "跨站同步应用失败",
                    ProjectSyncStatus.Failed => "跨站同步发布失败",
                    _ => "跨站同步回执更新"
                },
                Result = $"站点 {receipt.SiteId} · 基线 v{receipt.BaselineVersion} · 回执 {receipt.ReceiptId} · 基线推进={(receipt.BaselineAdvanced ? "是" : "否")}"
                    + (string.IsNullOrWhiteSpace(receipt.Error) ? "" : $" · {receipt.Error}")
            });
            await runtime.SaveChangesAsync(ct);
        }
        catch (Exception) { /* 审计库不可用时不影响已落库的发布回执 */ }
    }

    private static ProjectSyncBaselineView ToView(SyncBaseline row) => new(
        row.Id, row.BaselineKey, row.Version, row.Name, row.Source, row.ContentSha256,
        Deserialize<Dictionary<string, int>>(row.SummaryJson) ?? [], row.Note, row.CreatedBy, row.CreatedTs);

    private static ProjectSyncSiteView ToView(SiteSyncState row) => new(
        row.Id, row.SiteId, row.Name, row.BaselineKey, row.Enabled,
        row.AppliedBaselineId, row.AppliedBaselineVersion, row.AppliedBaselineSha256,
        row.LiveSha256, ParseLocks(row.LockedFieldsJson), row.LastReceiptId, row.UpdatedBy, row.UpdatedTs,
        string.IsNullOrWhiteSpace(row.PublishState) ? ProjectSyncStatus.SiteIdle : row.PublishState,
        row.PendingReceiptId, row.PendingBaselineVersion, row.PendingTargetSha256);

    private static ProjectSyncReceiptView ToView(SyncReceipt row) => new(
        row.ReceiptId, row.PlanId, row.SiteId, row.BaselineId, row.BaselineVersion, row.BaselineSha256,
        row.TargetSha256, row.SnapshotSha256, row.RollbackBaselineId, row.RollbackBaselineVersion,
        row.RollbackSha256, row.Status, row.Error, row.BaselineAdvanced, row.PublishedBy, row.PublishedTs,
        row.AppliedSha256, row.AppliedBy, row.AppliedTs, row.ApplyAttempts);

    private static ProjectSyncPlanView ToView(ProjectSyncPlan row) => new(
        row.PlanId, row.SiteId, row.BaselineId, row.BaselineVersion, row.BaselineSha256,
        row.PreviousBaselineId, row.PreviousBaselineVersion, row.PreviousBaselineSha256,
        row.LiveSha256, row.MergedSha256, row.RollbackSha256, row.RollbackSnapshotSha256,
        row.RollbackBaselineId, row.RollbackBaselineVersion, row.Status, row.Ready,
        Deserialize<List<string>>(row.ErrorsJson) ?? [], Deserialize<List<string>>(row.WarningsJson) ?? [],
        Deserialize<List<ProjectSyncChangeRow>>(row.ChangesJson) ?? [],
        Deserialize<List<ProjectSyncRisk>>(row.RisksJson) ?? [],
        Deserialize<List<ProjectSyncDependency>>(row.DependenciesJson) ?? [],
        Deserialize<ProjectSyncSummary>(row.SummaryJson) ?? new ProjectSyncSummary(0, 0, 0, 0, 0, 0, 0, 0),
        row.CreatedBy, row.CreatedTs, row.PublishedBy, row.PublishedTs, row.ReceiptId,
        ParseLocks(row.LockedFieldsJson), row.AppliedBy, row.AppliedTs);

    private static bool ShaEquals(string? left, string? right) =>
        !string.IsNullOrWhiteSpace(left) && !string.IsNullOrWhiteSpace(right)
        && string.Equals(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase);

    private static string Truncate(string text, int max) => text.Length <= max ? text : text[..max];

    /// <summary>锁定字段规范化快照：排序后序列化，保证相同规则不同顺序生成同一摘要，便于比较失效。</summary>
    private static string LocksSnapshotJson(IEnumerable<string> locks) =>
        JsonSerializer.Serialize(locks.OrderBy(x => x, StringComparer.Ordinal).ToArray(), ProjectFormat.Json);

    private static async Task InvalidatePreviewPlansAsync(ConfigDbContext db, string siteId, string reason, CancellationToken ct)
    {
        var plans = await db.ProjectSyncPlans
            .Where(x => x.SiteId == siteId && x.Status == ProjectSyncStatus.Previewed).ToListAsync(ct);
        foreach (var plan in plans)
        {
            plan.Status = ProjectSyncStatus.Invalidated;
            plan.Ready = false;
            var errors = Deserialize<List<string>>(plan.ErrorsJson) ?? [];
            if (!errors.Contains(reason, StringComparer.Ordinal)) errors.Add(reason);
            plan.ErrorsJson = JsonSerializer.Serialize(errors, ProjectFormat.Json);
        }
    }

    private static async Task InvalidatePendingAsync(
        ConfigDbContext db, SiteSyncState site, string reason, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(site.PendingReceiptId)) return;
        var pendingReceiptId = site.PendingReceiptId;
        var receipt = await db.SyncReceipts.FirstOrDefaultAsync(x => x.ReceiptId == pendingReceiptId, ct);
        if (receipt is not null && receipt.Status is ProjectSyncStatus.AwaitingApply or ProjectSyncStatus.ApplyFailed)
        {
            var previous = string.IsNullOrWhiteSpace(receipt.Error) ? "" : receipt.Error + "；";
            receipt.Status = ProjectSyncStatus.Superseded;
            receipt.BaselineAdvanced = false;
            receipt.Error = Truncate(previous + reason, 1000);
            var plan = await db.ProjectSyncPlans.FirstOrDefaultAsync(x => x.PlanId == receipt.PlanId, ct);
            if (plan is not null && plan.Status is ProjectSyncStatus.AwaitingApply or ProjectSyncStatus.ApplyFailed)
                plan.Status = ProjectSyncStatus.Superseded;
        }
        site.PendingReceiptId = null;
        site.PendingBaselineId = null;
        site.PendingBaselineVersion = null;
        site.PendingBaselineSha256 = "";
        site.PendingTargetSha256 = "";
        site.PendingSinceTs = null;
        site.PublishState = ProjectSyncStatus.SiteIdle;
    }

    private static ProjectSyncSummary Summarize(IReadOnlyList<ProjectSyncChangeRow> rows, int conflicts) => new(
        rows.Count,
        rows.Count(x => x.Outcome == ProjectSyncPlanner.OutcomeMasterUpdated),
        rows.Count(x => x.Outcome == ProjectSyncPlanner.OutcomeAdded),
        rows.Count(x => x.Outcome == ProjectSyncPlanner.OutcomeRemoved),
        rows.Count(x => x.Outcome is ProjectSyncPlanner.OutcomeSiteKept or ProjectSyncPlanner.OutcomeSiteOnly),
        rows.Count(x => x.Outcome == ProjectSyncPlanner.OutcomeLocked),
        conflicts,
        rows.Count(x => x.Outcome == ProjectSyncPlanner.OutcomeSiteOnly));

    private static string? Clean(string? value, string field, int min, int max)
    {
        var text = (value ?? "").Trim();
        if (text.Length == 0) return min == 0 ? null : throw new ProjectException($"请填写{field}");
        if (text.Length > max) throw new ProjectException($"{field}不能超过 {max} 个字符");
        if (text.Any(char.IsControl)) throw new ProjectException($"{field}包含非法控制字符");
        return text;
    }

    private static string? CleanOptional(string? value, string field, int max)
    {
        var text = (value ?? "").Trim();
        if (text.Length == 0) return null;
        if (text.Length > max) throw new ProjectException($"{field}不能超过 {max} 个字符");
        return text;
    }

    private static IReadOnlyList<string> ParseLocks(string? json)
    {
        try { return JsonSerializer.Deserialize<List<string>>(string.IsNullOrWhiteSpace(json) ? "[]" : json, ProjectFormat.Json) ?? []; }
        catch (JsonException) { return []; }
    }

    private static IReadOnlyList<string> NormalizeLocks(IReadOnlyList<string>? fields)
    {
        var result = new List<string>();
        foreach (var field in fields ?? [])
        {
            var text = (field ?? "").Trim();
            if (text.Length == 0) continue;
            if (text.Length > 120) throw new ProjectException("锁定字段模式不能超过 120 个字符");
            if (!result.Contains(text, StringComparer.Ordinal)) result.Add(text);
            if (result.Count > 50) throw new ProjectException("锁定字段模式不能超过 50 条");
        }
        return result;
    }

    private static ProjectPackage ParsePackage(string json, string error)
    {
        try { return ProjectFormat.Parse(json); }
        catch (ProjectException) { throw new ProjectException(error); }
        catch (JsonException) { throw new ProjectException(error); }
    }

    private static string SerializePackage(ProjectPackage package) => JsonSerializer.Serialize(package, ProjectFormat.Json);

    private static T? Deserialize<T>(string json) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(string.IsNullOrWhiteSpace(json) ? "null" : json, ProjectFormat.Json); }
        catch (JsonException) { return null; }
    }
}
