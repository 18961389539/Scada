using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Versioning;

namespace Scada.Server.Projects;

public sealed record IndustryPackParameterChange(string Key, string Label, string Change, string? Before, string? After, bool Breaking);
public sealed record IndustryPackFieldChange(string Field, string? Before, string? After);
public sealed record IndustryPackSectionChange(string Section, string Key, IReadOnlyList<IndustryPackFieldChange> Fields);
public sealed record IndustryPackDependencyChange(string PackId, string? Before, string? After, string Change, bool Satisfied, string? InstalledVersion);

// 升级前兼容性差异：例如旧版 v1.0.0 已安装、新版 v1.1.0 调整了参数或对象，安装前先给出阻断项和逐项差异。
public sealed record IndustryPackCompatibilityReport
{
    public string PackId { get; init; } = "";
    public string Name { get; init; } = "";
    public bool Installed { get; init; }
    public bool Comparable { get; init; }
    public string? InstalledVersion { get; init; }
    public string TargetVersion { get; init; } = "";
    public string? InstalledChecksum { get; init; }
    public string? TargetChecksum { get; init; }
    // new | upgrade | reinstall | downgrade
    public string InstallKind { get; init; } = "new";
    public bool IsUpgrade { get; init; }
    public bool IsDowngrade { get; init; }
    public bool IsSameVersion { get; init; }
    public bool Compatible { get; init; }
    public bool CanInstall => Compatible;
    public int? FromSchemaVersion { get; init; }
    public int ToSchemaVersion { get; init; }
    public bool SchemaCompatible { get; init; }
    public string? FromMinProductVersion { get; init; }
    public string? ToMinProductVersion { get; init; }
    public bool MinProductVersionCompatible { get; init; }
    public string ProductVersion { get; init; } = Scada.Core.Versioning.ProductVersion.Current;
    public IReadOnlyList<string> Blockers { get; init; } = [];
    public IReadOnlyList<string> Warnings { get; init; } = [];
    public IReadOnlyList<IndustryPackParameterChange> ParameterChanges { get; init; } = [];
    public IReadOnlyList<IndustryPackSectionChange> Added { get; init; } = [];
    public IReadOnlyList<IndustryPackSectionChange> Removed { get; init; } = [];
    public IReadOnlyList<IndustryPackSectionChange> Changed { get; init; } = [];
    public IReadOnlyList<IndustryPackDependencyChange> DependencyChanges { get; init; } = [];
    public int AddedCount => Added.Count;
    public int RemovedCount => Removed.Count;
    public int ChangedCount => Changed.Count;
}

public static class IndustryPackCompatibility
{
    private static readonly string[] InternalIdFields = ["tagId", "alarmTagId", "screenId", "jobId", "lineId", "recipeId", "recipeSequence", "recipeTemplateId"];

    public static IndustryPackCompatibilityReport Compare(IndustryPackManifest? installed, IndustryPackManifest candidate,
        IReadOnlyDictionary<string, string>? installedVersions = null)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        var blockers = new List<string>();
        var warnings = new List<string>();
        var packId = candidate.PackId ?? "";
        var targetVersion = candidate.Version ?? "";
        var schemaCompatible = candidate.SchemaVersion == 1;
        if (!schemaCompatible) blockers.Add("资源包内容格式版本不支持");
        var minProductCompatible = true;
        if (!string.IsNullOrWhiteSpace(candidate.MinProductVersion))
        {
            if (!RegexMinProduct(candidate.MinProductVersion)) { minProductCompatible = false; blockers.Add("资源包最低产品版本格式无效"); }
            else if (!ProductVersion.IsCompatible(candidate.MinProductVersion))
            {
                minProductCompatible = false;
                blockers.Add($"资源包需要产品版本 {candidate.MinProductVersion} 或更高，当前为 {ProductVersion.Current}");
            }
        }
        if (candidate.Payload?.Sections is null || candidate.Payload.Sections.Count == 0) blockers.Add("资源包没有可安装内容");

        var installedVersionMap = installedVersions is null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : new Dictionary<string, string>(installedVersions, StringComparer.Ordinal);
        if (installed is not null && !string.IsNullOrWhiteSpace(installed.Version))
            installedVersionMap[installed.PackId ?? packId] = installed.Version;

        if (installed is null)
        {
            var dependencyChangesFresh = CompareDependencies([], candidate.Dependencies, installedVersionMap, targetVersion);
            foreach (var dependency in dependencyChangesFresh)
                if (dependency.Change != "unchanged" && !dependency.Satisfied)
                    blockers.Add(DependencyBlocker(dependency, candidate.Dependencies));
            return new IndustryPackCompatibilityReport
            {
                PackId = packId, Name = candidate.Name ?? "", Installed = false, Comparable = false,
                TargetVersion = targetVersion, TargetChecksum = candidate.Checksum,
                InstallKind = "new", Compatible = blockers.Count == 0,
                ToSchemaVersion = candidate.SchemaVersion, SchemaCompatible = schemaCompatible,
                ToMinProductVersion = candidate.MinProductVersion, MinProductVersionCompatible = minProductCompatible,
                Blockers = blockers.Distinct(StringComparer.Ordinal).ToList(), Warnings = warnings,
                DependencyChanges = dependencyChangesFresh
            };
        }

        var oldVersion = installed.Version ?? "";
        var versionComparison = CompareVersions(targetVersion, oldVersion);
        var isDowngrade = versionComparison < 0;
        var isSame = versionComparison == 0;
        var isUpgrade = versionComparison > 0;
        var installKind = isDowngrade ? "downgrade" : isSame ? "reinstall" : "upgrade";
        if (!StrictVersion(targetVersion)) blockers.Add("资源包版本须为 x.y.z");
        if (isDowngrade) blockers.Add($"不能降级安装：已安装版本 {oldVersion}，候选版本 {targetVersion}");
        if (isSame) warnings.Add("目标版本与已安装版本相同，将按同版本重装（保留已有对象与现场修改）");

        if (candidate.SchemaVersion < installed.SchemaVersion)
        {
            schemaCompatible = false;
            blockers.Add($"内容格式版本从 {installed.SchemaVersion} 降为 {candidate.SchemaVersion}，不兼容");
        }
        var dependencyChanges = CompareDependencies(installed.Dependencies ?? [], candidate.Dependencies ?? [], installedVersionMap, packId);
        foreach (var dependency in dependencyChanges)
        {
            if (dependency.Change == "unchanged") continue;
            if (dependency.Change is "added" or "changed" && !dependency.Satisfied)
                blockers.Add(DependencyBlocker(dependency, candidate.Dependencies ?? []));
        }
        var parameterChanges = CompareParameters(installed.Parameters ?? [], candidate.Parameters ?? [], blockers, warnings);
        var (added, removed, changed) = ComparePayload(installed.Payload, candidate.Payload);

        return new IndustryPackCompatibilityReport
        {
            PackId = packId, Name = candidate.Name ?? "", Installed = true, Comparable = true,
            InstalledVersion = oldVersion, TargetVersion = targetVersion,
            InstalledChecksum = installed.Checksum, TargetChecksum = candidate.Checksum,
            InstallKind = installKind, IsUpgrade = isUpgrade, IsDowngrade = isDowngrade, IsSameVersion = isSame,
            Compatible = blockers.Count == 0, FromSchemaVersion = installed.SchemaVersion, ToSchemaVersion = candidate.SchemaVersion,
            SchemaCompatible = schemaCompatible,
            FromMinProductVersion = installed.MinProductVersion, ToMinProductVersion = candidate.MinProductVersion,
            MinProductVersionCompatible = minProductCompatible,
            Blockers = blockers.Distinct(StringComparer.Ordinal).ToList(),
            Warnings = warnings.Distinct(StringComparer.Ordinal).ToList(),
            ParameterChanges = parameterChanges, Added = added, Removed = removed, Changed = changed,
            DependencyChanges = dependencyChanges
        };
    }

    private static string DependencyBlocker(IndustryPackDependencyChange change, IReadOnlyList<IndustryPackDependency> candidateDependencies)
    {
        var required = candidateDependencies.FirstOrDefault(x => x?.PackId == change.PackId)?.Version ?? change.After ?? "";
        if (string.IsNullOrWhiteSpace(change.InstalledVersion)) return $"缺少依赖包 {change.PackId} {required}";
        if (!VersionAtLeast(change.InstalledVersion, required)) return $"依赖包 {change.PackId} 版本过低：需要 {required}，已安装 {change.InstalledVersion}";
        return $"依赖包 {change.PackId} 不满足版本要求 {required}";
    }

    private static IReadOnlyList<IndustryPackDependencyChange> CompareDependencies(IReadOnlyList<IndustryPackDependency> oldDeps,
        IReadOnlyList<IndustryPackDependency> newDeps, IReadOnlyDictionary<string, string> installedVersions, string packId)
    {
        var oldMap = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var dep in oldDeps) if (!string.IsNullOrWhiteSpace(dep?.PackId)) oldMap[dep.PackId] = dep.Version ?? "";
        var newMap = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var dep in newDeps) if (!string.IsNullOrWhiteSpace(dep?.PackId)) newMap[dep.PackId] = dep.Version ?? "";
        var keys = oldMap.Keys.Concat(newMap.Keys).Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal);
        var changes = new List<IndustryPackDependencyChange>();
        foreach (var key in keys)
        {
            var had = oldMap.TryGetValue(key, out var before);
            var has = newMap.TryGetValue(key, out var after);
            var change = had && has ? (before == after ? "unchanged" : "changed") : has ? "added" : "removed";
            if (change == "removed" && key == packId) change = "removed";
            installedVersions.TryGetValue(key, out var installedVersion);
            var required = has ? after ?? "" : "";
            var satisfied = !has || (installedVersion is not null && VersionAtLeast(installedVersion, required));
            changes.Add(new IndustryPackDependencyChange(key, had ? before : null, has ? after : null, change, satisfied, installedVersion));
        }
        return changes;
    }

    private static IReadOnlyList<IndustryPackParameterChange> CompareParameters(IReadOnlyList<IndustryPackParameter> oldParams,
        IReadOnlyList<IndustryPackParameter> newParams, List<string> blockers, List<string> warnings)
    {
        var oldMap = new Dictionary<string, IndustryPackParameter>(StringComparer.Ordinal);
        foreach (var p in oldParams) if (!string.IsNullOrWhiteSpace(p?.Key)) oldMap[p.Key] = p;
        var newMap = new Dictionary<string, IndustryPackParameter>(StringComparer.Ordinal);
        foreach (var p in newParams) if (!string.IsNullOrWhiteSpace(p?.Key)) newMap[p.Key] = p;
        var keys = oldMap.Keys.Concat(newMap.Keys).Distinct(StringComparer.Ordinal)
            .OrderBy(key => ParameterOrder(key, oldParams, newParams)).ThenBy(key => key, StringComparer.Ordinal);
        var changes = new List<IndustryPackParameterChange>();
        foreach (var key in keys)
        {
            var had = oldMap.TryGetValue(key, out var before);
            var has = newMap.TryGetValue(key, out var after);
            if (!had && has)
            {
                var breaking = after!.Required && string.IsNullOrWhiteSpace(after.Default);
                changes.Add(new IndustryPackParameterChange(key, after.Label ?? key, "added", null, DescribeParameter(after), breaking));
                if (breaking) warnings.Add($"新增必填参数 {key} 没有默认值，安装时必须填写");
            }
            else if (had && !has)
            {
                changes.Add(new IndustryPackParameterChange(key, before!.Label ?? key, "removed", DescribeParameter(before), null, true));
                warnings.Add($"模板移除了参数 {key}，升级后将不再接受该参数");
            }
            else if (had && has)
            {
                var beforeSig = DescribeParameter(before!);
                var afterSig = DescribeParameter(after!);
                if (beforeSig == afterSig) continue;
                var breaking = IsBreakingParameterChange(before!, after!);
                changes.Add(new IndustryPackParameterChange(key, after!.Label ?? key, "changed", beforeSig, afterSig, breaking));
                if (breaking) warnings.Add($"参数 {key} 的定义发生了不兼容变化，升级后需检查参数值");
            }
        }
        _ = blockers;
        return changes;
    }

    private static int ParameterOrder(string key, IReadOnlyList<IndustryPackParameter> oldParams, IReadOnlyList<IndustryPackParameter> newParams)
    {
        for (var i = 0; i < newParams.Count; i++) if (newParams[i]?.Key == key) return i;
        for (var i = 0; i < oldParams.Count; i++) if (oldParams[i]?.Key == key) return 1000 + i;
        return 2000;
    }

    private static string DescribeParameter(IndustryPackParameter p)
    {
        var parts = new List<string> { $"type={p.Type}", $"required={(p.Required ? "true" : "false")}" };
        if (!string.IsNullOrEmpty(p.Default)) parts.Add($"default={p.Default}");
        if (p.MaxLength is int maxLength) parts.Add($"maxLength={maxLength.ToString(CultureInfo.InvariantCulture)}");
        if (p.Min is double min) parts.Add($"min={min.ToString("R", CultureInfo.InvariantCulture)}");
        if (p.Max is double max) parts.Add($"max={max.ToString("R", CultureInfo.InvariantCulture)}");
        if (!string.IsNullOrEmpty(p.Pattern)) parts.Add($"pattern={p.Pattern}");
        return string.Join("; ", parts);
    }

    private static bool IsBreakingParameterChange(IndustryPackParameter before, IndustryPackParameter after)
    {
        if (before.Type != after.Type) return true;
        if (after.Required && string.IsNullOrWhiteSpace(after.Default)) return true;
        var sample = !string.IsNullOrWhiteSpace(after.Default) ? after.Default : before.Default;
        if (string.IsNullOrWhiteSpace(sample)) return after.Required;
        // 旧默认值/旧取值在新规则下是否仍然合法：不合法说明依赖旧值的自动化会失败。
        try
        {
            if (after.Type == "number")
            {
                if (!double.TryParse(sample, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number)) return true;
                if (after.Min is double min && number < min) return true;
                if (after.Max is double max && number > max) return true;
            }
            else
            {
                if (after.MaxLength is int maxLength && sample.Length > maxLength) return true;
                if (!string.IsNullOrEmpty(after.Pattern) && !System.Text.RegularExpressions.Regex.IsMatch(sample, after.Pattern, System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1))) return true;
            }
        }
        catch (ArgumentException) { return true; }
        catch (System.Text.RegularExpressions.RegexMatchTimeoutException) { return true; }
        return false;
    }

    private static (IReadOnlyList<IndustryPackSectionChange> Added, IReadOnlyList<IndustryPackSectionChange> Removed, IReadOnlyList<IndustryPackSectionChange> Changed)
        ComparePayload(ProjectPackage? oldPayload, ProjectPackage? newPayload)
    {
        var added = new List<IndustryPackSectionChange>();
        var removed = new List<IndustryPackSectionChange>();
        var changed = new List<IndustryPackSectionChange>();
        if (oldPayload?.Sections is null || newPayload?.Sections is null) return (added, removed, changed);
        var sections = ProjectFormat.Sections.Concat(oldPayload.Sections.Keys).Concat(newPayload.Sections.Keys).Distinct(StringComparer.Ordinal);
        foreach (var section in sections)
        {
            var oldItems = oldPayload.Sections.TryGetValue(section, out var oldList) && oldList is not null
                ? oldList.Where(x => x is not null).GroupBy(x => x.Key ?? "").ToDictionary(g => g.Key, g => g.First().Data, StringComparer.Ordinal)
                : new Dictionary<string, JsonObject>(StringComparer.Ordinal);
            var newItems = newPayload.Sections.TryGetValue(section, out var newList) && newList is not null
                ? newList.Where(x => x is not null).GroupBy(x => x.Key ?? "").ToDictionary(g => g.Key, g => g.First().Data, StringComparer.Ordinal)
                : new Dictionary<string, JsonObject>(StringComparer.Ordinal);
            foreach (var key in newItems.Keys.OrderBy(x => x, StringComparer.Ordinal))
                if (!oldItems.ContainsKey(key)) added.Add(new IndustryPackSectionChange(section, key, []));
            foreach (var key in oldItems.Keys.OrderBy(x => x, StringComparer.Ordinal))
                if (!newItems.ContainsKey(key)) removed.Add(new IndustryPackSectionChange(section, key, []));
            foreach (var key in oldItems.Keys.Intersect(newItems.Keys, StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal))
            {
                var fields = DiffData(oldItems[key], newItems[key]);
                if (fields.Count > 0) changed.Add(new IndustryPackSectionChange(section, key, fields));
            }
        }
        return (added, removed, changed);
    }

    private static IReadOnlyList<IndustryPackFieldChange> DiffData(JsonObject? before, JsonObject? after)
    {
        if (before is null && after is null) return [];
        if (before is null || after is null)
            return [new IndustryPackFieldChange("data", Shorten(Canonical(before)), Shorten(Canonical(after)))];
        var fields = before.Select(x => x.Key).Concat(after.Select(x => x.Key)).Distinct(StringComparer.Ordinal)
            .Where(field => !InternalIdFields.Contains(field, StringComparer.Ordinal))
            .OrderBy(x => x, StringComparer.Ordinal);
        var changes = new List<IndustryPackFieldChange>();
        foreach (var field in fields)
        {
            var oldText = Canonical(before[field]);
            var newText = Canonical(after[field]);
            if (oldText == newText) continue;
            changes.Add(new IndustryPackFieldChange(field, Shorten(oldText), Shorten(newText)));
        }
        return changes;
    }

    private static string Canonical(JsonNode? node)
    {
        if (node is null) return "null";
        if (node is JsonObject obj)
        {
            var sorted = new JsonObject();
            foreach (var pair in obj.OrderBy(x => x.Key, StringComparer.Ordinal)) sorted[pair.Key] = JsonNode.Parse(Canonical(pair.Value));
            return sorted.ToJsonString();
        }
        if (node is JsonArray array)
            return "[" + string.Join(",", array.Select(Canonical)) + "]";
        return node.ToJsonString();
    }

    private static string? Shorten(string? text, int max = 240)
    {
        if (text is null) return null;
        return text.Length <= max ? text : text[..max] + "…";
    }

    private static bool StrictVersion(string value) => System.Text.RegularExpressions.Regex.IsMatch(value, "^(0|[1-9]\\d*)\\.(0|[1-9]\\d*)\\.(0|[1-9]\\d*)$");
    private static bool RegexMinProduct(string value) => System.Text.RegularExpressions.Regex.IsMatch(value, "^\\d{4}\\.(0[1-9]|1[0-2])$");

    private static int CompareVersions(string left, string right)
    {
        var a = left.Split('.'); var b = right.Split('.');
        for (var i = 0; i < 3; i++)
        {
            var av = i < a.Length && int.TryParse(a[i], NumberStyles.None, CultureInfo.InvariantCulture, out var x) ? x : 0;
            var bv = i < b.Length && int.TryParse(b[i], NumberStyles.None, CultureInfo.InvariantCulture, out var y) ? y : 0;
            if (av != bv) return av > bv ? 1 : -1;
        }
        return 0;
    }

    private static bool VersionAtLeast(string actual, string required) => CompareVersions(actual, required) >= 0;
}

public sealed partial class IndustryPackService
{
    // 查询最新已安装版本并计算候选包兼容性差异：同一模板升级前展示，文件导入时判断是否覆盖升级。
    public async Task<IndustryPackCompatibilityReport> CompatibilityAsync(IndustryPackManifest candidate, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var rows = await db.InstalledIndustryPacks.AsNoTracking().OrderByDescending(x => x.InstalledTs).ThenByDescending(x => x.Id).ToListAsync(ct);
        var installedVersions = rows.GroupBy(x => x.PackId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.InstalledTs).ThenByDescending(x => x.Id).First().Version, StringComparer.Ordinal);
        var row = rows.Where(x => x.PackId == candidate.PackId).OrderByDescending(x => x.InstalledTs).ThenByDescending(x => x.Id).FirstOrDefault();
        IndustryPackManifest? oldManifest = null;
        if (row is not null)
        {
            try { oldManifest = JsonSerializer.Deserialize<IndustryPackManifest>(row.ManifestJson, ProjectFormat.Json); }
            catch (JsonException) { }
            oldManifest ??= new IndustryPackManifest { PackId = row.PackId, Name = row.Name, Version = row.Version, SchemaVersion = 1 };
            oldManifest.Version = row.Version;
            if (string.IsNullOrWhiteSpace(oldManifest.Checksum)) oldManifest.Checksum = row.Checksum;
        }
        var report = IndustryPackCompatibility.Compare(oldManifest, candidate, installedVersions);
        if (row is not null && string.IsNullOrWhiteSpace(report.InstalledChecksum))
            report = report with { InstalledChecksum = row.Checksum };
        return report;
    }
}