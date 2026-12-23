using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Server.Projects;
using Scada.Server.Services;
using Scada.Data;

namespace Scada.Server.Generation;

/// <summary>
/// 工程配置智能批量生成：解析多源输入 → 生成设备/资产/测点/报警/画面/维护计划/回归用例 →
/// 差异预览与冲突检查 → 应用（生成前后配置版本快照）→ 批次级回退。
/// </summary>
public sealed class ProjectGenerationService(
    IDbContextFactory<ConfigDbContext> configFactory,
    IDbContextFactory<RuntimeDbContext> runtimeFactory,
    ProjectService projectService,
    ConfigReloader reloader,
    IOptions<ScadaSettings> options,
    ILogger<ProjectGenerationService>? logger = null)
{
    private const long PreviewTtlMs = 30 * 60 * 1000;
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private readonly ConcurrentDictionary<string, GenerationPreviewState> _previews = new(StringComparer.Ordinal);
    private static readonly JsonSerializerOptions FileJson = new(ProjectFormat.Json) { WriteIndented = true };

    private string DataRoot => Path.GetDirectoryName(Path.GetFullPath(options.Value.ConfigDbPath))!;
    private string BatchesRoot => Path.Combine(DataRoot, "project-generation", "batches");

    public IReadOnlyList<GenerationTemplate> Templates() => GenerationParser.Templates();

    public async Task<GenerationPreview> PreviewAsync(int owner, IReadOnlyList<GenerationInputFile> files, string strategyText, string note, CancellationToken ct)
    {
        if (files.Count == 0) throw new GenerationConflictException("请至少上传一个输入文件");
        if (files.Count > 20) throw new GenerationConflictException("一次最多上传 20 个输入文件");
        var strategy = GenerationPlanner.StrategyOrSkip(strategyText);
        var parsed = GenerationParser.Parse(files);
        if (parsed.Points.Count == 0 && parsed.Bom.Count == 0 && parsed.Alarms.Count == 0 && parsed.Flow.Count == 0)
        {
            var errors = parsed.Conflicts.Where(x => x.Severity == "error").Take(8).Select(x => x.Message).ToList();
            throw new GenerationConflictException(errors.Count > 0 ? string.Join("；", errors) : "没有识别到可生成的输入数据");
        }
        var snapshot = await LoadSnapshotAsync(ct);
        var plan = GenerationPlanner.Build(snapshot, parsed, strategy);
        var token = Guid.NewGuid().ToString("N");
        var expiresAt = ScadaTime.NowMs() + PreviewTtlMs;
        foreach (var (key, value) in _previews)
            if (value.ExpiresAt < ScadaTime.NowMs()) _previews.TryRemove(key, out _);
        _previews[token] = new GenerationPreviewState
        {
            Owner = owner, ExpiresAt = expiresAt, Strategy = strategy, Fingerprint = snapshot.Fingerprint,
            Sources = parsed, Note = string.IsNullOrWhiteSpace(note) ? "工程配置智能批量生成" : note.Trim()
        };
        var hasErrors = plan.Conflicts.Any(x => x.Severity == "error");
        var preview = new GenerationPreview(
            token, expiresAt, snapshot.Fingerprint, !hasErrors && plan.WriteCount > 0,
            plan.Planned, plan.Actions, plan.Sources, plan.Sections, plan.Conflicts, plan.Warnings,
            plan.Sections.Any(x => x.Truncated));
        return preview;
    }

    public async Task<GenerationApplyResult> ApplyAsync(int owner, int? userId, string userName, string token, string? reason, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token) || !_previews.TryGetValue(token, out var state))
            throw new GenerationConflictException("预览已过期或不存在，请重新上传文件并预览");
        if (state.Owner != owner)
            throw new GenerationConflictException("只能应用当前用户创建的预览", 403);
        if (state.ExpiresAt < ScadaTime.NowMs())
        {
            _previews.TryRemove(token, out _);
            throw new GenerationConflictException("预览已过期，请重新上传文件并预览");
        }
        await Gate.WaitAsync(ct);
        try
        {
            var snapshot = await LoadSnapshotAsync(ct);
            if (!string.Equals(snapshot.Fingerprint, state.Fingerprint, StringComparison.Ordinal))
                throw new GenerationConflictException("预览之后工程配置已发生变化，请重新预览", 409);
            var plan = GenerationPlanner.Build(snapshot, state.Sources, state.Strategy);
            var errors = plan.Conflicts.Where(x => x.Severity == "error").ToList();
            if (errors.Count > 0)
                throw new GenerationConflictException("存在未解决的冲突，不能应用：" + string.Join("；", errors.Take(6).Select(x => $"{x.Target} {x.Message}")));
            if (plan.WriteCount == 0)
                throw new GenerationConflictException("没有可应用的变更（全部与现有配置一致或被跳过）");
            var note = state.Note;
            var effectiveReason = string.IsNullOrWhiteSpace(reason) ? note : reason.Trim();
            var beforeVersion = await projectService.SnapshotAsync("pre-generation", $"批量生成前快照：{note}", userId, userName, ct, effectiveReason);
            var batchId = $"GEN-{DateTimeOffset.FromUnixTimeMilliseconds(ScadaTime.NowMs()):yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}";
            var batch = new GenerationBatch
            {
                Id = batchId, CreatedTs = ScadaTime.NowMs(), CreatedBy = userName, Note = note, Strategy = state.Strategy,
                Planned = plan.Planned, Actions = plan.Actions, VersionBeforeId = beforeVersion.Id
            };
            var warnings = plan.Warnings.ToList();
            await WriteEntitiesAsync(plan, batch, userId, userName, ct);
            try
            {
                var afterVersion = await projectService.SnapshotAsync("generation", $"批量生成：{note}", userId, userName, ct, effectiveReason);
                batch.VersionAfterId = afterVersion.Id;
            }
            catch (Exception ex)
            {
                logger?.LogError(ex, "批量生成后创建版本快照失败");
                warnings.Add($"配置已写入，但创建生成后版本快照失败：{ex.Message}");
            }
            try
            {
                await reloader.ReloadAsync(ct);
                batch.RuntimeReloaded = true;
            }
            catch (Exception ex)
            {
                logger?.LogError(ex, "批量生成后重载运行时失败");
                batch.ReloadWarning = ex.Message;
                warnings.Add($"配置已写入，但运行时重载失败：{ex.Message}");
            }
            await WriteBatchAsync(batch, ct);
            await AuditAsync(userId, userName, "工程配置智能批量生成", new
            {
                batchId, strategy = state.Strategy, plan.Planned, plan.Actions, versionBeforeId = batch.VersionBeforeId,
                versionAfterId = batch.VersionAfterId, files = state.Sources.Summaries.Select(x => new { x.FileName, x.Kind, x.Accepted }).ToArray()
            }, ct);
            _previews.TryRemove(token, out _);
            return new GenerationApplyResult(batch.ToView(), warnings.Distinct().ToList());
        }
        finally
        {
            Gate.Release();
        }
    }

    public GenerationBatchView? GetBatch(string id)
    {
        var batch = ReadBatch(id);
        return batch?.ToView();
    }

    public IReadOnlyList<GenerationBatchView> ListBatches(int limit = 30)
    {
        if (!Directory.Exists(BatchesRoot)) return [];
        var list = new List<GenerationBatch>();
        foreach (var file in Directory.EnumerateFiles(BatchesRoot, "*.json").OrderByDescending(x => x, StringComparer.Ordinal))
        {
            var batch = ReadBatch(Path.GetFileNameWithoutExtension(file));
            if (batch is not null) list.Add(batch);
            if (list.Count >= Math.Clamp(limit, 1, 200)) break;
        }
        return list.OrderByDescending(x => x.CreatedTs).ThenByDescending(x => x.Id, StringComparer.Ordinal).Select(x => x.ToView()).ToList();
    }

    public async Task<GenerationBatchView> RollbackAsync(string batchId, int? userId, string userName, string? reason, CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try
        {
            var batch = ReadBatch(batchId) ?? throw new GenerationConflictException("生成批次不存在", 404);
            if (batch.RolledBackTs is not null) throw new GenerationConflictException("该批次已经回退，不能重复回退", 409);
            var snapshot = await LoadSnapshotAsync(ct);
            var restored = await RestoreEntitiesAsync(batch, batchId, userId, userName, ct);
            var rollbackVersion = await projectService.SnapshotAsync("generation-rollback", $"回退批量生成：{batch.Note}",
                userId, userName, ct, string.IsNullOrWhiteSpace(reason) ? $"回退批量生成 {batchId}" : reason.Trim());
            batch.RolledBackTs = ScadaTime.NowMs();
            batch.RolledBackBy = userName;
            batch.RollbackVersionId = rollbackVersion.Id;
            await WriteBatchAsync(batch, ct);
            try { await reloader.ReloadAsync(ct); }
            catch (Exception ex) { logger?.LogError(ex, "批量生成回退后重载运行时失败"); }
            await AuditAsync(userId, userName, "回退工程配置批量生成", new
            {
                batchId, rollbackVersionId = rollbackVersion.Id, restored.CreatedRemoved, restored.UpdatedRestored,
                fingerprintBefore = snapshot.Fingerprint
            }, ct);
            return batch.ToView();
        }
        finally
        {
            Gate.Release();
        }
    }

    private sealed record RollbackCounts(int CreatedRemoved, int UpdatedRestored);

    private async Task<RollbackCounts> RestoreEntitiesAsync(GenerationBatch batch, string batchId, int? userId, string userName, CancellationToken ct)
    {
        await using var db = await configFactory.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        try
        {
            var createdRemoved = 0;
            createdRemoved += await DeleteCreatedAsync(db, batch.Backup.CreatedIds.GetValueOrDefault("scenarios"), ids => db.ProjectBusinessScenarios.Where(x => ids.Contains(x.Id)));
            createdRemoved += await DeleteCreatedAsync(db, batch.Backup.CreatedIds.GetValueOrDefault("maintenancePlans"), ids => db.MaintenancePlans.Where(x => ids.Contains(x.Id)));
            createdRemoved += await DeleteCreatedAsync(db, batch.Backup.CreatedIds.GetValueOrDefault("screens"), ids => db.ProcessScreens.Where(x => ids.Contains(x.Id)));
            createdRemoved += await DeleteCreatedAsync(db, batch.Backup.CreatedIds.GetValueOrDefault("alarmRules"), ids => db.AlarmRules.Where(x => ids.Contains(x.Id)));
            createdRemoved += await DeleteCreatedAsync(db, batch.Backup.CreatedIds.GetValueOrDefault("tags"), ids => db.Tags.Where(x => ids.Contains(x.Id)));
            createdRemoved += await DeleteCreatedAsync(db, batch.Backup.CreatedIds.GetValueOrDefault("assets"), ids => db.Assets.Where(x => ids.Contains(x.Id)));
            createdRemoved += await DeleteCreatedAsync(db, batch.Backup.CreatedIds.GetValueOrDefault("devices"), ids => db.Devices.Where(x => ids.Contains(x.Id)));
            // 先落库删除，避免后续恢复既有行时与唯一索引/外键冲突。
            await db.SaveChangesAsync(ct);

            var restored = 0;
            restored += await RestoreUpdatedAsync<Device>(db, batch.Backup.UpdatedBefore.GetValueOrDefault("devices"), x => db.Devices.FirstOrDefault(y => y.Id == x.Id));
            restored += await RestoreUpdatedAsync<Asset>(db, batch.Backup.UpdatedBefore.GetValueOrDefault("assets"), x => db.Assets.FirstOrDefault(y => y.Id == x.Id));
            restored += await RestoreUpdatedAsync<Tag>(db, batch.Backup.UpdatedBefore.GetValueOrDefault("tags"), x => db.Tags.FirstOrDefault(y => y.Id == x.Id));
            restored += await RestoreUpdatedAsync<AlarmRule>(db, batch.Backup.UpdatedBefore.GetValueOrDefault("alarmRules"), x => db.AlarmRules.FirstOrDefault(y => y.Id == x.Id));
            restored += await RestoreUpdatedAsync<ProcessScreen>(db, batch.Backup.UpdatedBefore.GetValueOrDefault("screens"), x => db.ProcessScreens.FirstOrDefault(y => y.Id == x.Id));
            restored += await RestoreUpdatedAsync<MaintenancePlan>(db, batch.Backup.UpdatedBefore.GetValueOrDefault("maintenancePlans"), x => db.MaintenancePlans.FirstOrDefault(y => y.Id == x.Id));
            restored += await RestoreUpdatedAsync<ProjectBusinessScenario>(db, batch.Backup.UpdatedBefore.GetValueOrDefault("scenarios"), x => db.ProjectBusinessScenarios.FirstOrDefault(y => y.Id == x.Id));
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return new RollbackCounts(createdRemoved, restored);
        }
        catch (Exception ex) when (ex is DbUpdateException or InvalidOperationException or JsonException)
        {
            await transaction.RollbackAsync(ct);
            throw new GenerationConflictException($"回退失败：{ex.Message}", 409);
        }
    }

    private static async Task<int> DeleteCreatedAsync<T>(ConfigDbContext db, List<int>? ids, Func<HashSet<int>, IQueryable<T>> query) where T : class
    {
        if (ids is null || ids.Count == 0) return 0;
        var set = ids.ToHashSet();
        var rows = await query(set).ToListAsync();
        if (rows.Count == 0) return 0;
        db.RemoveRange(rows);
        return rows.Count;
    }

    private static async Task<int> RestoreUpdatedAsync<T>(ConfigDbContext db, List<JsonElement>? snapshots,
        Func<T, T?> find) where T : class
    {
        if (snapshots is null || snapshots.Count == 0) return 0;
        var count = 0;
        foreach (var element in snapshots)
        {
            var restored = element.Deserialize<T>(ProjectFormat.Json);
            if (restored is null) continue;
            var current = find(restored);
            if (current is null)
            {
                db.Add(restored);
                count++;
                continue;
            }
            db.Entry(current).CurrentValues.SetValues(restored);
            count++;
        }
        return count;
    }

    private async Task WriteEntitiesAsync(GenerationPlan plan, GenerationBatch batch, int? userId, string userName, CancellationToken ct)
    {
        var now = ScadaTime.NowMs();
        var deviceMap = new Dictionary<int, int>();
        var assetMap = new Dictionary<int, int>();
        var tagMap = new Dictionary<int, int>();
        var ruleMap = new Dictionary<int, int>();
        await using var db = await configFactory.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        try
        {
            // 1. 设备
            foreach (var entry in plan.Devices.Where(x => x.Action is "add" or "update" or "rename"))
            {
                if (entry.Action == "update")
                {
                    var current = await db.Devices.FirstOrDefaultAsync(x => x.Id == entry.ExistingId, ct)
                        ?? throw new GenerationConflictException($"设备 #{entry.ExistingId} 已不存在，请重新预览", 409);
                    BackupUpdated(batch, "devices", current);
                    var desired = entry.Spec;
                    db.Entry(current).CurrentValues.SetValues(desired);
                    current.Id = entry.ExistingId!.Value;
                    current.Revision = Math.Max(desired.Revision, 1) + 1;
                    current.DisabledSinceTs = 0;
                }
                else
                {
                    var device = entry.Spec;
                    device.Id = 0;
                    device.Name = entry.Name;
                    device.Revision = 1;
                    device.DisabledSinceTs = 0;
                    device.AcquisitionPaths = new List<DeviceAcquisitionPath>();
                    db.Devices.Add(device);
                }
            }
            await db.SaveChangesAsync(ct);
            foreach (var entry in plan.Devices.Where(x => x.Action is "add" or "rename"))
            {
                var created = db.Devices.Local.FirstOrDefault(x => string.Equals(x.Name, entry.Name, StringComparison.OrdinalIgnoreCase));
                if (created is null) continue;
                if (entry.TempId is int temp) deviceMap[temp] = created.Id;
                Created(batch, "devices", created.Id);
            }

            // 2. 资产
            foreach (var entry in plan.Assets.Where(x => x.Action is "add" or "update" or "rename"))
            {
                if (entry.Action == "update")
                {
                    var current = await db.Assets.FirstOrDefaultAsync(x => x.Id == entry.ExistingId, ct)
                        ?? throw new GenerationConflictException($"资产 #{entry.ExistingId} 已不存在，请重新预览", 409);
                    BackupUpdated(batch, "assets", current);
                    db.Entry(current).CurrentValues.SetValues(entry.Spec);
                    current.Id = entry.ExistingId!.Value;
                    current.DeviceId = MapRef(entry.Spec.DeviceId, deviceMap);
                    current.AreaId = entry.Spec.AreaId > 0 ? entry.Spec.AreaId : Area.DefaultId;
                    current.UpdatedTs = now;
                    current.UpdatedBy = userName;
                }
                else
                {
                    var asset = entry.Spec;
                    asset.Id = 0;
                    asset.Code = entry.Code;
                    asset.DeviceId = MapRef(asset.DeviceId, deviceMap);
                    asset.AreaId = asset.AreaId > 0 ? asset.AreaId : Area.DefaultId;
                    asset.CreatedTs = now;
                    asset.UpdatedTs = now;
                    asset.UpdatedBy = userName;
                    db.Assets.Add(asset);
                }
            }
            await db.SaveChangesAsync(ct);
            foreach (var entry in plan.Assets.Where(x => x.Action is "add" or "rename"))
            {
                var created = db.Assets.Local.FirstOrDefault(x => string.Equals(x.Code, entry.Code, StringComparison.OrdinalIgnoreCase));
                if (created is null) continue;
                if (entry.TempId is int temp) assetMap[temp] = created.Id;
                Created(batch, "assets", created.Id);
            }

            // 3. 测点
            foreach (var entry in plan.Tags.Where(x => x.Action is "add" or "update" or "rename"))
            {
                if (entry.Action == "update")
                {
                    var current = await db.Tags.FirstOrDefaultAsync(x => x.Id == entry.ExistingId, ct)
                        ?? throw new GenerationConflictException($"测点 #{entry.ExistingId} 已不存在，请重新预览", 409);
                    BackupUpdated(batch, "tags", current);
                    var desired = entry.Spec;
                    db.Entry(current).CurrentValues.SetValues(desired);
                    current.Id = entry.ExistingId!.Value;
                    current.DeviceId = MapRef(desired.DeviceId, deviceMap);
                    current.Kind = TagKind.Physical;
                    current.CalculationRevision = Math.Max(desired.CalculationRevision, 1) + 1;
                }
                else
                {
                    var tag = entry.Spec;
                    tag.Id = 0;
                    tag.DeviceId = MapRef(tag.DeviceId, deviceMap);
                    tag.Kind = TagKind.Physical;
                    tag.Name = entry.Name;
                    tag.CalculationRevision = 1;
                    tag.CalculationEnabled = true;
                    tag.CalculationIntervalMs = 1000;
                    tag.InputMaxAgeMs = 15000;
                    tag.Expression = "";
                    tag.JobId = null;
                    tag.JobOutput = null;
                    db.Tags.Add(tag);
                }
            }
            await db.SaveChangesAsync(ct);
            foreach (var entry in plan.Tags.Where(x => x.Action is "add" or "rename"))
            {
                var deviceId = MapRef(entry.Spec.DeviceId, deviceMap);
                var created = db.Tags.Local.FirstOrDefault(x => x.DeviceId == deviceId && string.Equals(x.Name, entry.Name, StringComparison.OrdinalIgnoreCase));
                if (created is null) continue;
                if (entry.TempId is int temp) tagMap[temp] = created.Id;
                Created(batch, "tags", created.Id);
            }

            // 4. 报警规则
            foreach (var entry in plan.Rules.Where(x => x.Action is "add" or "update" or "rename"))
            {
                if (entry.Action == "update")
                {
                    var current = await db.AlarmRules.FirstOrDefaultAsync(x => x.Id == entry.ExistingId, ct)
                        ?? throw new GenerationConflictException($"报警规则 #{entry.ExistingId} 已不存在，请重新预览", 409);
                    BackupUpdated(batch, "alarmRules", current);
                    var desired = entry.Spec;
                    db.Entry(current).CurrentValues.SetValues(desired);
                    current.Id = entry.ExistingId!.Value;
                    current.TagId = MapRef(desired.TagId, tagMap);
                    current.Key = string.IsNullOrWhiteSpace(current.Key) ? entry.Key : current.Key;
                    current.Revision = Math.Max(desired.Revision, 1) + 1;
                }
                else
                {
                    var rule = entry.Spec;
                    rule.Id = 0;
                    rule.TagId = MapRef(rule.TagId, tagMap);
                    rule.Key = entry.Key;
                    rule.Revision = 1;
                    rule.ActiveWhen = rule.ActiveWhen;
                    rule.SuppressMode = rule.SuppressMode;
                    rule.OutOfService = false;
                    rule.OutOfServiceReason = null;
                    db.AlarmRules.Add(rule);
                }
            }
            await db.SaveChangesAsync(ct);
            foreach (var entry in plan.Rules.Where(x => x.Action is "add" or "rename"))
            {
                var tagId = MapRef(entry.Spec.TagId, tagMap);
                var created = db.AlarmRules.Local.FirstOrDefault(x => x.TagId == tagId && x.Key == entry.Key);
                if (created is null) continue;
                if (entry.TempId is int temp) ruleMap[temp] = created.Id;
                Created(batch, "alarmRules", created.Id);
            }

            // 5. 画面
            foreach (var entry in plan.Screens.Where(x => x.Action is "add" or "update" or "rename"))
            {
                var json = RewriteScreenJson(entry.Json, tagMap);
                if (entry.Action == "update")
                {
                    var current = await db.ProcessScreens.FirstOrDefaultAsync(x => x.Id == entry.ExistingId, ct)
                        ?? throw new GenerationConflictException($"画面 #{entry.ExistingId} 已不存在，请重新预览", 409);
                    BackupUpdated(batch, "screens", current);
                    current.DraftJson = json;
                    current.PublishedJson = json;
                    current.PublishedName = current.Name;
                    current.Revision++;
                    current.PublishedRevision = current.Revision;
                    current.DraftDirty = false;
                    current.UpdatedTs = now;
                    current.UpdatedBy = userName;
                    if (current.AreaId is null && entry.AreaId is int areaId) current.AreaId = areaId;
                }
                else
                {
                    db.ProcessScreens.Add(new ProcessScreen
                    {
                        Name = entry.Name, AreaId = entry.AreaId, DraftJson = json, PublishedJson = json,
                        PublishedName = entry.Name, Revision = 1, PublishedRevision = 1, DraftDirty = false,
                        UpdatedTs = now, UpdatedBy = userName
                    });
                }
            }
            await db.SaveChangesAsync(ct);
            foreach (var entry in plan.Screens.Where(x => x.Action is "add" or "rename"))
            {
                var created = db.ProcessScreens.Local.FirstOrDefault(x => string.Equals(x.Name, entry.Name, StringComparison.OrdinalIgnoreCase));
                if (created is not null) Created(batch, "screens", created.Id);
            }

            // 6. 维护计划
            foreach (var entry in plan.Plans.Where(x => x.Action is "add" or "update" or "rename"))
            {
                if (entry.Action == "update")
                {
                    var current = await db.MaintenancePlans.FirstOrDefaultAsync(x => x.Id == entry.ExistingId, ct)
                        ?? throw new GenerationConflictException($"维护计划 #{entry.ExistingId} 已不存在，请重新预览", 409);
                    BackupUpdated(batch, "maintenancePlans", current);
                    db.Entry(current).CurrentValues.SetValues(entry.Spec);
                    current.Id = entry.ExistingId!.Value;
                    current.AssetId = MapRef(entry.Spec.AssetId, assetMap);
                    current.Title = entry.Title;
                    current.NextDueTs = entry.Spec.NextDueTs > 0 ? entry.Spec.NextDueTs : now + (long)Math.Max(1, entry.Spec.IntervalDays) * 86_400_000L;
                    current.UpdatedTs = now;
                    current.UpdatedBy = userName;
                }
                else
                {
                    var planEntry = entry.Spec;
                    planEntry.Id = 0;
                    planEntry.AssetId = MapRef(planEntry.AssetId, assetMap);
                    planEntry.Title = entry.Title;
                    planEntry.NextDueTs = now + (long)Math.Max(1, planEntry.IntervalDays) * 86_400_000L;
                    planEntry.CreatedTs = now;
                    planEntry.UpdatedTs = now;
                    planEntry.UpdatedBy = userName;
                    db.MaintenancePlans.Add(planEntry);
                }
            }
            await db.SaveChangesAsync(ct);
            foreach (var entry in plan.Plans.Where(x => x.Action is "add" or "rename"))
            {
                var assetId = MapRef(entry.Spec.AssetId, assetMap);
                var created = db.MaintenancePlans.Local.FirstOrDefault(x => x.AssetId == assetId && string.Equals(x.Title, entry.Title, StringComparison.OrdinalIgnoreCase));
                if (created is not null) Created(batch, "maintenancePlans", created.Id);
            }

            // 7. 回归测试用例
            foreach (var entry in plan.Scenarios.Where(x => x.Action is "add" or "update" or "rename"))
            {
                var steps = entry.Steps.Select(x => x with
                {
                    TagId = MapNullableRef(x.TagId, tagMap), DeviceId = MapNullableRef(x.DeviceId, deviceMap)
                }).ToList();
                var assertions = entry.Assertions.Select(x => x with
                {
                    RuleId = MapNullableRef(x.RuleId, ruleMap), TagId = MapNullableRef(x.TagId, tagMap)
                }).ToList();
                var stepsJson = JsonSerializer.Serialize(steps, BusinessScenarioJson.Options);
                var assertionsJson = JsonSerializer.Serialize(assertions, BusinessScenarioJson.Options);
                if (entry.Action == "update")
                {
                    var current = await db.ProjectBusinessScenarios.FirstOrDefaultAsync(x => x.Id == entry.ExistingId, ct)
                        ?? throw new GenerationConflictException($"回归用例 #{entry.ExistingId} 已不存在，请重新预览", 409);
                    BackupUpdated(batch, "scenarios", current);
                    current.Name = entry.Name;
                    current.Description = entry.Description;
                    current.Enabled = entry.Enabled;
                    current.BlockPublish = entry.BlockPublish;
                    current.StepsJson = stepsJson;
                    current.AssertionsJson = assertionsJson;
                    current.UpdatedTs = now;
                    current.UpdatedBy = userName;
                }
                else
                {
                    db.ProjectBusinessScenarios.Add(new ProjectBusinessScenario
                    {
                        Name = entry.Name, Description = entry.Description, Enabled = entry.Enabled,
                        BlockPublish = entry.BlockPublish, StepsJson = stepsJson, AssertionsJson = assertionsJson,
                        UpdatedTs = now, UpdatedBy = userName
                    });
                }
            }
            await db.SaveChangesAsync(ct);
            foreach (var entry in plan.Scenarios.Where(x => x.Action is "add" or "rename"))
            {
                var created = db.ProjectBusinessScenarios.Local.FirstOrDefault(x => string.Equals(x.Name, entry.Name, StringComparison.OrdinalIgnoreCase));
                if (created is not null) Created(batch, "scenarios", created.Id);
            }
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException ex)
        {
            await transaction.RollbackAsync(ct);
            logger?.LogError(ex, "批量生成写入配置失败");
            throw new GenerationConflictException($"写入配置失败：{ex.InnerException?.Message ?? ex.Message}", 400);
        }
        catch
        {
            await transaction.RollbackAsync(ct);
            throw;
        }
    }

    private static void BackupUpdated<T>(GenerationBatch batch, string table, T entity)
    {
        if (!batch.Backup.UpdatedBefore.TryGetValue(table, out var list))
            batch.Backup.UpdatedBefore[table] = list = [];
        list.Add(JsonSerializer.SerializeToElement(entity, ProjectFormat.Json));
    }

    private static void Created(GenerationBatch batch, string table, int id)
    {
        if (!batch.Backup.CreatedIds.TryGetValue(table, out var list))
            batch.Backup.CreatedIds[table] = list = [];
        if (!list.Contains(id)) list.Add(id);
    }

    private static int MapRef(int id, Dictionary<int, int> map) => id < 0 ? map.TryGetValue(id, out var real) ? real : throw new GenerationConflictException($"内部引用解析失败：{id}") : id;
    private static int? MapRef(int? id, Dictionary<int, int> map) => id is int value ? MapRef(value, map) : null;
    private static int? MapNullableRef(int? id, Dictionary<int, int> map) => id is int value ? MapRef(value, map) : null;

    private static string RewriteScreenJson(string json, Dictionary<int, int> tagMap)
    {
        if (string.IsNullOrWhiteSpace(json)) return json;
        var node = JsonNode.Parse(json);
        RewriteNode(node, tagMap);
        return node?.ToJsonString(ProjectFormat.Json) ?? json;
    }

    private static void RewriteNode(JsonNode? node, Dictionary<int, int> tagMap)
    {
        if (node is JsonObject obj)
        {
            foreach (var key in obj.Select(x => x.Key).ToList())
            {
                var value = obj[key];
                if (key is "tagId" or "alarmTagId" && value is JsonValue v && v.TryGetValue<int>(out var tagId) && tagId < 0 && tagMap.TryGetValue(tagId, out var mapped))
                    obj[key] = mapped;
                else if (key == "tags" && value is JsonArray array)
                {
                    for (var i = 0; i < array.Count; i++)
                        if (array[i] is JsonValue item && item.TryGetValue<int>(out var itemId) && itemId < 0 && tagMap.TryGetValue(itemId, out var mappedTag))
                            array[i] = mappedTag;
                }
                else if (value is JsonObject or JsonArray) RewriteNode(value, tagMap);
            }
        }
        else if (node is JsonArray array)
        {
            foreach (var item in array) RewriteNode(item, tagMap);
        }
    }

    private async Task<GenerationSnapshot> LoadSnapshotAsync(CancellationToken ct)
    {
        await using var db = await configFactory.CreateDbContextAsync(ct);
        var snapshot = new GenerationSnapshot
        {
            Areas = await db.Areas.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct),
            Devices = await db.Devices.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct),
            Tags = await db.Tags.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct),
            AlarmRules = await db.AlarmRules.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct),
            Screens = await db.ProcessScreens.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct),
            Assets = await db.Assets.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct),
            MaintenancePlans = await db.MaintenancePlans.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct),
            Scenarios = await db.ProjectBusinessScenarios.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct)
        };
        snapshot.Fingerprint = Fingerprint(snapshot);
        return snapshot;
    }

    private static string Fingerprint(GenerationSnapshot snapshot)
    {
        var relevant = new
        {
            areas = snapshot.Areas.Select(x => new { x.Id, x.Name }).ToList(),
            devices = snapshot.Devices.Select(x => new { x.Id, x.Name, x.Protocol, x.Host, x.Port, x.StationNumber, x.AreaId, x.Enabled, x.OpcEndpointUrl, x.Revision }).ToList(),
            tags = snapshot.Tags.Select(x => new { x.Id, x.DeviceId, x.Name, x.Area, x.Address, x.DbNumber, x.BitOffset, x.NodeId, x.DataType, x.TextLength, x.Scale, x.Offset, x.Unit, x.Writable, x.ArchiveMode, x.Deadband, x.ArchivePeriodSec, x.MinValue, x.MaxValue, x.ScanRateMs, x.Description, x.CalculationRevision }).ToList(),
            rules = snapshot.AlarmRules.Select(x => new { x.Id, x.Key, x.TagId, x.Type, x.ActiveWhen, x.Threshold, x.Level, x.Category, x.Consequence, x.DelaySec, x.RecoverDeadband, x.OffDelaySec, x.Message, x.Cause, x.Action, x.Enabled, x.BitIndex, x.Expression, x.Revision }).ToList(),
            screens = snapshot.Screens.Select(x => new { x.Id, x.Name, x.AreaId, x.Revision, x.DraftJson }).ToList(),
            assets = snapshot.Assets.Select(x => new { x.Id, x.Code, x.Name, x.Category, x.Model, x.Manufacturer, x.SerialNumber, x.Location, x.AreaId, x.DeviceId, x.Description }).ToList(),
            plans = snapshot.MaintenancePlans.Select(x => new { x.Id, x.AssetId, x.Title, x.IntervalDays, x.Owner, x.Enabled, x.NextDueTs }).ToList(),
            scenarios = snapshot.Scenarios.Select(x => new { x.Id, x.Name, x.Description, x.Enabled, x.BlockPublish, x.StepsJson, x.AssertionsJson }).ToList()
        };
        var json = JsonSerializer.Serialize(relevant, ProjectFormat.Json);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant();
    }

    private async Task WriteBatchAsync(GenerationBatch batch, CancellationToken ct)
    {
        Directory.CreateDirectory(BatchesRoot);
        var path = Path.Combine(BatchesRoot, batch.Id + ".json");
        var temp = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(batch, FileJson), ct);
        File.Move(temp, path, true);
    }

    private GenerationBatch? ReadBatch(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return null;
        var path = Path.Combine(BatchesRoot, id + ".json");
        if (!File.Exists(path)) return null;
        try
        {
            return JsonSerializer.Deserialize<GenerationBatch>(File.ReadAllText(path), ProjectFormat.Json);
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            logger?.LogWarning(ex, "读取批量生成批次失败：{Path}", path);
            return null;
        }
    }

    private async Task AuditAsync(int? userId, string userName, string action, object details, CancellationToken ct)
    {
        try
        {
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            runtime.OperationLogs.Add(new OperationLog
            {
                UserId = userId, UserName = userName, Ts = ScadaTime.NowMs(), Action = action, Result = "成功",
                TargetType = "ProjectGeneration", Details = JsonSerializer.Serialize(details, ProjectFormat.Json)
            });
            await runtime.SaveChangesAsync(ct);
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "写入批量生成审计失败");
        }
    }
}
