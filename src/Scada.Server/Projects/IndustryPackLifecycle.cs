using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Scada.Server.Projects;

/// <summary>
/// 行业模板生命周期：升级迁移脚本、字段变更预览、现场覆盖项保护、
/// 升级后自动验收、批量升级进度/失败隔离与一键回滚快照。
/// 声明来自 template.json 的 lifecycle 节点，由 build.py 固化到 manifest.json / .scadapack。
/// </summary>
public sealed record IndustryPackMigrationStep(
    string Action, string Target, string? Source = null, JsonElement? Value = null, string? Description = null);

public sealed record IndustryPackMigration(
    string FromVersion, string ToVersion, string Description, IReadOnlyList<IndustryPackMigrationStep> Steps);

public sealed record IndustryPackLifecyclePolicy(
    IReadOnlyList<IndustryPackMigration> Migrations,
    IReadOnlyList<string> ProtectedParameters,
    IReadOnlyList<string> ProtectedFields,
    bool FieldPreviewEnabled,
    IReadOnlyList<string> FieldPreviewIncludeFields,
    IReadOnlyList<string> AcceptanceChecks,
    bool AcceptanceRequireAll,
    bool SnapshotBeforeUpgrade,
    bool PreserveOverrides,
    int MaxSnapshots,
    bool ContinueOnFailure,
    int MaxConcurrency,
    int ProgressEvery)
{
    public static readonly IndustryPackLifecyclePolicy Default = new(
        [], [], [], true, [], ["integrity", "dependencies", "tag-bindings", "alarm-bindings", "screen-bindings", "checksum"],
        true, true, true, 5, true, 1, 1);

    public static IndustryPackLifecyclePolicy FromJson(JsonElement? element)
    {
        if (element is null || element.Value.ValueKind != JsonValueKind.Object) return Default;
        var root = element.Value;
        var migrations = new List<IndustryPackMigration>();
        if (root.TryGetProperty("migrations", out var migArray) && migArray.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in migArray.EnumerateArray())
            {
                var steps = new List<IndustryPackMigrationStep>();
                if (item.TryGetProperty("steps", out var stepArray) && stepArray.ValueKind == JsonValueKind.Array)
                {
                    foreach (var step in stepArray.EnumerateArray())
                    {
                        var action = Text(step, "action");
                        var target = Text(step, "target");
                        if (string.IsNullOrWhiteSpace(action) || string.IsNullOrWhiteSpace(target)) continue;
                        steps.Add(new IndustryPackMigrationStep(action, target,
                            step.TryGetProperty("source", out var source) && source.ValueKind == JsonValueKind.String ? source.GetString() : null,
                            step.TryGetProperty("value", out var value) ? value.Clone() : null,
                            step.TryGetProperty("description", out var desc) && desc.ValueKind == JsonValueKind.String ? desc.GetString() : null));
                    }
                }
                if (steps.Count > 0) migrations.Add(new IndustryPackMigration(
                    Text(item, "fromVersion"), Text(item, "toVersion"), Text(item, "description"), steps));
            }
        }
        JsonElement? overrides = root.TryGetProperty("overrides", out var ov) && ov.ValueKind == JsonValueKind.Object ? ov : (JsonElement?)null;
        JsonElement? preview = root.TryGetProperty("fieldPreview", out var fp) && fp.ValueKind == JsonValueKind.Object ? fp : (JsonElement?)null;
        JsonElement? acceptance = root.TryGetProperty("acceptance", out var ac) && ac.ValueKind == JsonValueKind.Object ? ac : (JsonElement?)null;
        JsonElement? rollback = root.TryGetProperty("rollback", out var rb) && rb.ValueKind == JsonValueKind.Object ? rb : (JsonElement?)null;
        JsonElement? batch = root.TryGetProperty("batch", out var bt) && bt.ValueKind == JsonValueKind.Object ? bt : (JsonElement?)null;
        return new IndustryPackLifecyclePolicy(
            migrations,
            StringArray(overrides, "protectedParameters"),
            StringArray(overrides, "protectedFields"),
            !IsFalse(preview, "enabled"),
            StringArray(preview, "includeFields"),
            StringArray(acceptance, "checks").Count > 0 ? StringArray(acceptance, "checks") : Default.AcceptanceChecks,
            !IsFalse(acceptance, "requireAll"),
            !IsFalse(rollback, "snapshotBeforeUpgrade"),
            !IsFalse(rollback, "preserveOverrides"),
            TryGetNumber(rollback, "maxSnapshots", out var maxSnapshots) ? Math.Clamp(maxSnapshots, 1, 20) : Default.MaxSnapshots,
            !IsFalse(batch, "continueOnFailure"),
            TryGetNumber(batch, "maxConcurrency", out var concurrency) ? Math.Clamp(concurrency, 1, 8) : Default.MaxConcurrency,
            TryGetNumber(batch, "progressEvery", out var every) ? Math.Max(1, every) : Default.ProgressEvery);
    }

    private static bool IsFalse(JsonElement? obj, string name) =>
        obj is not null && obj.Value.ValueKind == JsonValueKind.Object &&
        obj.Value.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.False;

    private static bool TryGetNumber(JsonElement? obj, string name, out int value)
    {
        value = 0;
        if (obj is null || obj.Value.ValueKind != JsonValueKind.Object ||
            !obj.Value.TryGetProperty(name, out var raw) || raw.ValueKind != JsonValueKind.Number) return false;
        return raw.TryGetInt32(out value);
    }

    private static string Text(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? "" : "";

    private static List<string> StringArray(JsonElement? obj, string name)
    {
        var result = new List<string>();
        if (obj is null || !obj.Value.TryGetProperty(name, out var array) || array.ValueKind != JsonValueKind.Array) return result;
        foreach (var item in array.EnumerateArray())
            if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString())) result.Add(item.GetString()!);
        return result;
    }
}

public static class IndustryPackMigrationPlanner
{
    public static string Normalize(string version) => (version ?? "").Trim().TrimStart('v', 'V');

    public static int Compare(string left, string right)
    {
        var a = Normalize(left).Split('.');
        var b = Normalize(right).Split('.');
        for (var i = 0; i < Math.Max(a.Length, b.Length); i++)
        {
            var x = i < a.Length && int.TryParse(a[i], NumberStyles.None, CultureInfo.InvariantCulture, out var nx) ? nx : 0;
            var y = i < b.Length && int.TryParse(b[i], NumberStyles.None, CultureInfo.InvariantCulture, out var ny) ? ny : 0;
            if (x != y) return x.CompareTo(y);
        }
        return 0;
    }

    /// <summary>按版本顺序选取从 fromVersion 到 toVersion 的连续迁移链；断链时明确失败。</summary>
    public static List<IndustryPackMigration> Plan(IReadOnlyList<IndustryPackMigration> migrations, string fromVersion, string toVersion)
    {
        var from = Normalize(fromVersion);
        var to = Normalize(toVersion);
        if (Compare(to, from) <= 0) return [];
        var chain = migrations
            .Where(m => Compare(m.FromVersion, from) >= 0 && Compare(m.ToVersion, to) <= 0)
            .OrderBy(m => m.FromVersion, Comparer<string>.Create(Compare))
            .ThenBy(m => m.ToVersion, Comparer<string>.Create(Compare))
            .ToList();
        var cursor = from;
        var plan = new List<IndustryPackMigration>();
        foreach (var migration in chain)
        {
            if (Compare(migration.FromVersion, cursor) != 0) continue;
            plan.Add(migration);
            cursor = migration.ToVersion;
        }
        if (Compare(cursor, to) != 0)
            throw new ProjectException($"模板升级迁移链不连续：从 {from} 到 {to} 仅覆盖到 {cursor}");
        return plan;
    }
}

public sealed record IndustryPackOverrideEntry(string Section, string Key, string Field, JsonNode? ProtectedValue, JsonNode? TemplateValue);

public static class IndustryPackLifecycleEngine
{
    /// <summary>执行声明式迁移步骤；target 支持 section/key.field 或 section.*.field。</summary>
    public static List<string> ApplyMigrations(ProjectPackage package, IReadOnlyList<IndustryPackMigration> migrations,
        IReadOnlyList<string> protectedFields)
    {
        var applied = new List<string>();
        foreach (var migration in migrations)
        {
            foreach (var step in migration.Steps)
            {
                var dot = step.Target.LastIndexOf('.');
                if (dot <= 0) throw new ProjectException($"迁移步骤目标无效：{step.Target}");
                var path = step.Target[..dot];
                var field = step.Target[(dot + 1)..];
                string section, key;
                if (path.Contains('/'))
                {
                    var parts = path.Split('/');
                    if (parts.Length != 2) throw new ProjectException($"迁移步骤目标格式无效：{step.Target}");
                    section = parts[0]; key = parts[1];
                }
                else
                {
                    var separator = path.IndexOf('.');
                    if (separator <= 0) throw new ProjectException($"迁移步骤目标格式无效：{step.Target}");
                    section = path[..separator]; key = path[(separator + 1)..];
                }
                if (!package.Sections.TryGetValue(section, out var items))
                    throw new ProjectException($"迁移步骤目标分区不存在：{step.Target}");
                var matched = key == "*" ? items : items.Where(x => x.Key == key).ToList();
                if (matched.Count == 0) throw new ProjectException($"迁移步骤目标对象不存在：{step.Target}");
                foreach (var item in matched)
                {
                    var protectedByField = protectedFields.Any(p =>
                        p.Equals($"{section}.{field}", StringComparison.OrdinalIgnoreCase) ||
                        p.Equals($"{section}.{item.Key}.{field}", StringComparison.OrdinalIgnoreCase));
                    var sourceField = step.Source;
                    if (sourceField is not null && (sourceField.Contains('/') || sourceField.Contains('.')))
                        sourceField = sourceField[(Math.Max(sourceField.LastIndexOf('/'), sourceField.LastIndexOf('.')) + 1)..];
                    switch (step.Action)
                    {
                        case "copyField":
                            if (string.IsNullOrEmpty(sourceField) || !item.Data.TryGetPropertyValue(sourceField, out var sourceValue))
                                throw new ProjectException($"迁移 copyField 缺少源字段：{step.Source}");
                            if (!protectedByField) item.Data[field] = sourceValue?.DeepClone();
                            break;
                        case "renameField":
                            if (string.IsNullOrEmpty(sourceField) || !item.Data.TryGetPropertyValue(sourceField, out var oldValue))
                                throw new ProjectException($"迁移 renameField 缺少源字段：{step.Source}");
                            if (!protectedByField) item.Data[field] = oldValue?.DeepClone();
                            item.Data.Remove(sourceField);
                            break;
                        case "setDefault":
                            if (!protectedByField && (!item.Data.TryGetPropertyValue(field, out var existing) || existing is null))
                                item.Data[field] = step.Value is { } defaultValue ? JsonNode.Parse(defaultValue.GetRawText()) : null;
                            break;
                        case "preserveOverride":
                            // 明确保护：只记录，不改写现场值。
                            break;
                        case "validate":
                            if (!item.Data.TryGetPropertyValue(field, out var required) || required is null)
                                throw new ProjectException($"迁移 validate 失败，缺少字段：{step.Target}");
                            break;
                        default:
                            throw new ProjectException($"不支持的迁移步骤：{step.Action}");
                    }
                }
                applied.Add($"{migration.FromVersion}->{migration.ToVersion}:{step.Action}:{step.Target}");
            }
        }
        return applied;
    }

    /// <summary>识别现场覆盖项：白名单字段中，当前值与模板渲染值不同即视为现场覆盖。</summary>
    public static List<IndustryPackOverrideEntry> DetectOverrides(ProjectPackage current, ProjectPackage rendered,
        IReadOnlyList<string> protectedFields)
    {
        var result = new List<IndustryPackOverrideEntry>();
        if (protectedFields.Count == 0) return result;
        foreach (var (section, items) in current.Sections)
        {
            if (!rendered.Sections.TryGetValue(section, out var targetItems)) continue;
            var targetByKey = targetItems.ToDictionary(x => x.Key, x => x.Data);
            foreach (var item in items)
            {
                if (!targetByKey.TryGetValue(item.Key, out var templateData)) continue;
                foreach (var field in item.Data)
                {
                    var path = $"{section}.{field.Key}";
                    if (!protectedFields.Any(p => p.Equals(path, StringComparison.OrdinalIgnoreCase) ||
                        p.Equals($"{section}.{item.Key}.{field.Key}", StringComparison.OrdinalIgnoreCase))) continue;
                    templateData.TryGetPropertyValue(field.Key, out var templateValue);
                    if (!JsonNode.DeepEquals(field.Value, templateValue))
                        result.Add(new IndustryPackOverrideEntry(section, item.Key, field.Key, field.Value?.DeepClone(), templateValue?.DeepClone()));
                }
            }
        }
        return result;
    }

    /// <summary>把受保护的现场覆盖值回填到渲染后的目标工程包，避免升级覆盖现场配置。</summary>
    public static int RestoreOverrides(ProjectPackage target, IReadOnlyList<IndustryPackOverrideEntry> overrides)
    {
        var restored = 0;
        foreach (var entry in overrides)
        {
            if (entry.ProtectedValue is null || !target.Sections.TryGetValue(entry.Section, out var items)) continue;
            var item = items.FirstOrDefault(x => x.Key == entry.Key);
            if (item is null) continue;
            item.Data[entry.Field] = entry.ProtectedValue.DeepClone();
            restored++;
        }
        return restored;
    }

    /// <summary>字段级升级预览：复用兼容性差异，并标注哪些字段受现场覆盖保护。</summary>
    public static IReadOnlyList<IndustryPackFieldPreviewItem> PreviewFields(
        IndustryPackCompatibilityReport compatibility, IndustryPackLifecyclePolicy policy,
        IReadOnlyList<IndustryPackOverrideEntry> overrides)
    {
        var protectedSet = new HashSet<string>(policy.ProtectedFields, StringComparer.OrdinalIgnoreCase);
        var items = new List<IndustryPackFieldPreviewItem>();
        foreach (var change in compatibility.ParameterChanges)
        {
            var field = $"parameters.{change.Key}";
            items.Add(new IndustryPackFieldPreviewItem(field, change.Change, change.Before, change.After, change.Breaking,
                policy.ProtectedParameters.Contains(change.Key, StringComparer.OrdinalIgnoreCase) ||
                overrides.Any(o => o.Section == "parameters" && o.Key == change.Key)));
        }
        foreach (var section in compatibility.Changed)
            foreach (var field in section.Fields)
            {
                var path = $"{section.Section}.{section.Key}.{field.Field}";
                items.Add(new IndustryPackFieldPreviewItem(path, "changed", field.Before, field.After, false,
                    protectedSet.Contains($"{section.Section}.{field.Field}") || protectedSet.Contains(path) ||
                    overrides.Any(o => o.Section == section.Section && o.Key == section.Key && o.Field == field.Field)));
            }
        foreach (var section in compatibility.Added)
            foreach (var field in section.Fields)
                items.Add(new IndustryPackFieldPreviewItem($"{section.Section}.{section.Key}.{field.Field}", "added", null, field.After, false, false));
        foreach (var section in compatibility.Removed)
            foreach (var field in section.Fields)
                items.Add(new IndustryPackFieldPreviewItem($"{section.Section}.{section.Key}.{field.Field}", "removed", field.Before, null, true, false));
        if (policy.FieldPreviewIncludeFields.Count > 0)
            items = items.Where(x => policy.FieldPreviewIncludeFields.Any(f =>
                x.Field.EndsWith('.' + f, StringComparison.OrdinalIgnoreCase))).ToList();
        return items;
    }

    /// <summary>升级后自动验收：按模板声明的检查项逐项核对。</summary>
    public static IndustryPackAcceptanceResult VerifyAcceptance(IndustryPackManifest manifest, ProjectPackage rendered,
        IReadOnlyList<string> checks, bool requireAll)
    {
        var results = new List<IndustryPackAcceptanceItem>();
        foreach (var check in checks)
        {
            var (ok, detail) = check switch
            {
                "integrity" => (!string.IsNullOrWhiteSpace(manifest.Checksum), "清单校验和存在"),
                "checksum" => (!string.IsNullOrWhiteSpace(manifest.Checksum) &&
                    manifest.Checksum.Equals(IndustryPackService.Checksum(rendered), StringComparison.OrdinalIgnoreCase),
                    "载荷校验和与清单一致"),
                "dependencies" => (manifest.Dependencies.All(d => !string.IsNullOrWhiteSpace(d.PackId) && !string.IsNullOrWhiteSpace(d.Version)),
                    "依赖声明完整"),
                "tag-bindings" => (RenderedRefsValid(rendered, "alarmRules", "alarmTagRef", "tags"), "报警测点引用存在"),
                "alarm-bindings" => (RenderedRefsValid(rendered, "screens", "alarmRuleRefs", "alarmRules"), "画面报警引用存在"),
                "screen-bindings" => (rendered.Sections.ContainsKey("screens") && rendered.Section("screens").Count > 0, "画面对象存在"),
                _ => (false, $"未知检查项 {check}")
            };
            results.Add(new IndustryPackAcceptanceItem(check, ok, detail));
        }
        return new IndustryPackAcceptanceResult(requireAll ? results.All(x => x.Ok) : results.Any(x => x.Ok), results);
    }

    private static bool RenderedRefsValid(ProjectPackage package, string sourceSection, string refField, string targetSection)
    {
        if (!package.Sections.TryGetValue(targetSection, out var targets)) return false;
        var keys = targets.Select(x => x.Key).ToHashSet(StringComparer.Ordinal);
        if (!package.Sections.TryGetValue(sourceSection, out var sources)) return true;
        foreach (var item in sources)
        {
            if (!item.Data.TryGetPropertyValue(refField, out var node)) continue;
            if (node is JsonValue value && value.TryGetValue<string>(out var single) && !keys.Contains(single)) return false;
            if (node is JsonArray array && array.OfType<JsonValue>().Any(v => v.TryGetValue<string>(out var s) && !keys.Contains(s))) return false;
        }
        return true;
    }
}

public sealed record IndustryPackFieldPreviewItem(string Field, string Change, string? Before, string? After, bool Breaking, bool ProtectedOverride);
public sealed record IndustryPackAcceptanceItem(string Check, bool Ok, string Detail);
public sealed record IndustryPackAcceptanceResult(bool AllPassed, IReadOnlyList<IndustryPackAcceptanceItem> Items);
public sealed record IndustryPackRollbackSnapshot(
    string TargetId, string PackId, string FromVersion, string ToVersion, string BaseSha,
    ProjectPackage BeforePackage, IReadOnlyList<IndustryPackOverrideEntry> Overrides, string CreatedAtUtc,
    IndustryPackManifest? BeforeManifest = null);

public sealed record IndustryPackBatchTargetResult(
    string TargetId, bool Succeeded, string? Error, IndustryPackRollbackSnapshot? Snapshot,
    IndustryPackAcceptanceResult? Acceptance, bool RolledBack = false);

public sealed record IndustryPackBatchProgress(
    int Total, int Completed, int Succeeded, int Failed, double Percent,
    string? CurrentTarget, bool Finished, IReadOnlyList<IndustryPackBatchTargetResult> Items);

/// <summary>
/// 批量升级编排器：逐台保存升级前快照、执行升级与自动验收；
/// 单台失败后按 continueOnFailure 继续处理其他设备，并支持对任意成功目标一键回滚。
/// </summary>
public sealed class IndustryPackBatchRunner(IndustryPackLifecyclePolicy policy)
{
    public async Task<IndustryPackBatchProgress> RunAsync(
        IReadOnlyList<string> targets,
        Func<string, CancellationToken, Task<IndustryPackRollbackSnapshot>> snapshotFactory,
        Func<string, CancellationToken, Task<IndustryPackAcceptanceResult>> upgradeAndAccept,
        Func<IndustryPackRollbackSnapshot, CancellationToken, Task> rollback,
        Action<IndustryPackBatchProgress>? onProgress = null,
        CancellationToken ct = default)
    {
        var results = new List<IndustryPackBatchTargetResult>();
        var succeeded = 0;
        var failed = 0;
        for (var i = 0; i < targets.Count; i++)
        {
            var target = targets[i];
            IndustryPackRollbackSnapshot? snapshot = null;
            IndustryPackBatchTargetResult result;
            try
            {
                if (policy.SnapshotBeforeUpgrade) snapshot = await snapshotFactory(target, ct);
                var acceptance = await upgradeAndAccept(target, ct);
                if (!acceptance.AllPassed) throw new ProjectException("升级后自动验收未通过：" +
                    string.Join("；", acceptance.Items.Where(x => !x.Ok).Select(x => x.Check)));
                succeeded++;
                result = new IndustryPackBatchTargetResult(target, true, null, snapshot, acceptance);
            }
            catch (Exception ex)
            {
                failed++;
                var rolledBack = false;
                if (snapshot is not null)
                {
                    try { await rollback(snapshot, ct); rolledBack = true; }
                    catch (Exception rollbackError) { ex = new ProjectException($"{ex.Message}；自动回滚失败：{rollbackError.Message}"); }
                }
                result = new IndustryPackBatchTargetResult(target, false, ex.Message, snapshot, null, rolledBack);
            }
            results.Add(result);
            var progress = new IndustryPackBatchProgress(targets.Count, i + 1, succeeded, failed,
                Math.Round((i + 1) * 100.0 / Math.Max(1, targets.Count), 2), target, i + 1 == targets.Count, results);
            if (policy.ContinueOnFailure || result.Succeeded || i + 1 == targets.Count) onProgress?.Invoke(progress);
            if (!policy.ContinueOnFailure && !result.Succeeded) break;
        }
        return new IndustryPackBatchProgress(targets.Count, results.Count, succeeded, failed,
            results.Count == targets.Count ? 100 : Math.Round(results.Count * 100.0 / Math.Max(1, targets.Count), 2),
            null, true, results);
    }

    public static async Task<int> RollbackAsync(IReadOnlyList<IndustryPackRollbackSnapshot> snapshots,
        Func<IndustryPackRollbackSnapshot, CancellationToken, Task> restore, CancellationToken ct = default)
    {
        var count = 0;
        foreach (var snapshot in snapshots)
        {
            await restore(snapshot, ct);
            count++;
        }
        return count;
    }
}
