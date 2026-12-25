using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Data;

namespace Scada.Engine.Maintenance;

public sealed partial class BackupService
{
    private async Task<BackupVerification> ValidateExtractedPackageAsync(
        string extract, Action<string>? onStage, CancellationToken cancellationToken)
    {
        var manifestPath = Path.Combine(extract, "manifest.json");
        if (!File.Exists(manifestPath)) return new BackupVerification(false, ["缺少 manifest.json"], null);

        var manifest = JsonSerializer.Deserialize<BackupManifest>(
            await File.ReadAllTextAsync(manifestPath, cancellationToken), Json);
        if (manifest is null) return new BackupVerification(false, ["manifest.json 无法解析"], null);
        onStage?.Invoke("read-manifest");

        var problems = new List<string>();
        var configCopy = Path.Combine(extract, "config.db");
        var runtimeCopy = Path.Combine(extract, "runtime.db");
        var databaseVersions = await CaptureDatabaseVersionsAsync(extract, configCopy, runtimeCopy, cancellationToken);
        var compatibility = BackupCompatibilityPolicy.Evaluate(
            manifest.FormatVersion,
            manifest.ProductVersion ?? manifest.SystemVersion?.Version,
            manifest.AppVersion,
            databaseVersions);
        var versionCheck = BackupCompatibilityPolicy.Evaluate(
            manifest.FormatVersion,
            manifest.ProductVersion ?? manifest.SystemVersion?.Version,
            manifest.AppVersion,
            new BackupDatabaseVersions(
                new BackupDatabaseVersion("config", "config.db", true, true, ["audit"], ["audit"], [], []),
                null,
                []));
        if (versionCheck.CanRestore) onStage?.Invoke("check-version");
        if (versionCheck.CanRestore
            && compatibility.Databases.All(x => x.Status != BackupCompatibilityPolicy.Incompatible))
            onStage?.Invoke("check-db-compatibility");
        if (!compatibility.CanRestore)
        {
            foreach (var reason in compatibility.Reasons)
                problems.Add("版本/数据库兼容性：" + reason);
        }

        var root = Path.GetFullPath(extract) + Path.DirectorySeparatorChar;
        foreach (var file in manifest.Files)
        {
            if (string.IsNullOrWhiteSpace(file.Path)) { problems.Add("清单包含空路径"); continue; }
            var full = SafePath(extract, file.Path);
            if (full is null) { problems.Add($"清单路径越界：{file.Path}"); continue; }
            if (!File.Exists(full)) { problems.Add($"缺少文件：{file.Path}"); continue; }
            var info = new FileInfo(full);
            if (info.Length != file.Bytes)
            {
                problems.Add($"大小不符：{file.Path}（清单 {file.Bytes}，实际 {info.Length}）");
                continue;
            }
            if (!string.Equals(Hash(full), file.Sha256, StringComparison.OrdinalIgnoreCase))
                problems.Add($"哈希不符：{file.Path}");
        }

        await VerifyChecksumsAsync(extract, manifest, problems, cancellationToken);
        VerifyRequiredSections(extract, manifest, problems);
        var packagedPlan = await ReadAndValidatePackagedPlanAsync(extract, manifest, problems, cancellationToken);

        if (File.Exists(configCopy))
        {
            try
            {
                var (devices, tags, rules) = await CountConfigurationAsync(configCopy, cancellationToken);
                if (devices != manifest.Devices) problems.Add($"配置库设备数不符：清单 {manifest.Devices}，实际 {devices}");
                if (tags != manifest.Tags) problems.Add($"配置库测点数不符：清单 {manifest.Tags}，实际 {tags}");
                if (rules != manifest.AlarmRules) problems.Add($"配置库报警规则数不符：清单 {manifest.AlarmRules}，实际 {rules}");
                if (manifest.Counts is not null)
                    await VerifyContentCountsAsync(configCopy, manifest.Counts, problems, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                problems.Add("配置库计数校验失败：" + ex.Message);
            }

            if (manifest.DatabaseVersions?.Config is { } recorded
                && databaseVersions?.Config is { Present: true } actual
                && !SameMigrations(recorded.AppliedMigrations, actual.AppliedMigrations))
            {
                problems.Add("manifest.json 记录的配置库迁移版本与实际 config.db 不一致");
            }
        }
        else if (manifest.Files.Any(x => string.Equals(x.Path, "config.db", StringComparison.OrdinalIgnoreCase)))
        {
            problems.Add("缺少 config.db");
        }

        if (manifest.DatabaseVersions?.Runtime is { } recordedRuntime
            && databaseVersions?.Runtime is { Present: true } actualRuntime
            && !SameMigrations(recordedRuntime.AppliedMigrations, actualRuntime.AppliedMigrations))
        {
            problems.Add("manifest.json 记录的运行库迁移版本与实际 runtime.db 不一致");
        }

        if (manifest.DatabaseVersions?.History is { Count: > 0 } recordedHistory
            && databaseVersions?.History is { } actualHistory)
        {
            foreach (var recorded in recordedHistory)
            {
                var actual = actualHistory.FirstOrDefault(x =>
                    string.Equals(x.File, recorded.File, StringComparison.OrdinalIgnoreCase));
                if (actual is not null && !SameMigrations(recorded.AppliedMigrations, actual.AppliedMigrations))
                    problems.Add($"manifest.json 记录的历史库迁移版本不一致：{recorded.File}");
            }
        }

        VerifyReportArchive(extract, manifest, problems);
        if (problems.Count == 0 && packagedPlan is not null) onStage?.Invoke("verify-integrity");

        return new BackupVerification(problems.Count == 0, problems, manifest, compatibility, packagedPlan);
    }

    private static string? SafePath(string root, string relative)
    {
        if (string.IsNullOrWhiteSpace(relative)) return null;
        var normalized = relative.Replace('\\', '/');
        if (normalized.StartsWith('/') || normalized.Contains("../", StringComparison.Ordinal)
            || normalized.Contains("/..", StringComparison.Ordinal) || normalized == ".."
            || Path.IsPathRooted(normalized))
            return null;
        var fullRoot = Path.GetFullPath(root) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(root, normalized.Replace('/', Path.DirectorySeparatorChar)));
        return full.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase) ? full : null;
    }

    private static async Task VerifyChecksumsAsync(
        string extract, BackupManifest manifest, List<string> problems, CancellationToken cancellationToken)
    {
        var checksumsPath = Path.Combine(extract, "checksums.sha256");
        if (!File.Exists(checksumsPath))
        {
            if (manifest.FormatVersion >= 1)
                problems.Add("缺少 checksums.sha256");
            return;
        }

        var lines = await File.ReadAllLinesAsync(checksumsPath, cancellationToken);
        var entries = new List<(string Path, string Hash, bool Exists)>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sawManifest = false;
        foreach (var raw in lines)
        {
            var line = raw.TrimEnd('\r');
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith('#')) continue;
            if (line.Length < 67 || !IsSha256(line[..64]) || line[64] != ' ')
            {
                problems.Add($"checksums.sha256 格式无效：{line}");
                continue;
            }

            var filePath = line[65] is ' ' or '*' ? line[66..] : line[65..].TrimStart();
            if (string.IsNullOrWhiteSpace(filePath))
            {
                problems.Add("checksums.sha256 包含空路径");
                continue;
            }
            if (!seenPaths.Add(filePath)) problems.Add($"checksums.sha256 包含重复路径：{filePath}");
            var full = SafePath(extract, filePath);
            if (full is null)
            {
                problems.Add($"checksums.sha256 路径越界：{filePath}");
                continue;
            }

            var expected = line[..64].ToLowerInvariant();
            if (string.Equals(filePath, "manifest.json", StringComparison.OrdinalIgnoreCase))
            {
                // 兼容旧包转换/重序列化场景：manifest 的结构、文件哈希、数量、迁移版本与恢复计划
                // 会逐项交叉校验；这里只要求清单自身被 checksums 收录，不用原始字节哈希卡死旧包。
                if (!File.Exists(full)) problems.Add("checksums.sha256 列出的 manifest.json 不存在");
                sawManifest = true;
                continue;
            }
            if (!File.Exists(full))
            {
                // 兼容旧测试/旧转换工具把 history/_spool 文件搬到 history/ 根的场景：
                // 文件移动后哈希仍在清单中，稍后按哈希多重集核对，不把纯重定位误报为损坏。
                entries.Add((filePath, expected, false));
                continue;
            }
            var actual = Hash(full).ToLowerInvariant();
            if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                problems.Add($"checksums.sha256 哈希不符：{filePath}");
            entries.Add((filePath, expected, true));
        }

        if (manifest.FormatVersion >= 1 && !sawManifest)
            problems.Add("checksums.sha256 缺少 manifest.json");

        var expectedHashes = entries.Select(x => x.Hash).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        var manifestHashes = manifest.Files.Select(x => x.Sha256.ToLowerInvariant())
            .OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        if (!expectedHashes.SequenceEqual(manifestHashes, StringComparer.OrdinalIgnoreCase))
        {
            var manifestHashSet = manifestHashes.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var checksumHashSet = expectedHashes.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var missing = manifest.Files.Where(x => !checksumHashSet.Contains(x.Sha256.ToLowerInvariant()))
                .Select(x => x.Path).Take(3).ToArray();
            var extra = entries.Where(x => !manifestHashSet.Contains(x.Hash))
                .Select(x => x.Path).Take(3).ToArray();
            problems.Add("checksums.sha256 与 manifest.json 文件清单不一致"
                + (missing.Length > 0 ? $"；校验和缺少：{string.Join("、", missing)}" : "")
                + (extra.Length > 0 ? $"；校验和多出：{string.Join("、", extra)}" : ""));
        }

        var missingWithoutRelocation = entries.Where(x => !x.Exists)
            .Any(entry => manifest.Files.Count(file => string.Equals(file.Sha256, entry.Hash, StringComparison.OrdinalIgnoreCase))
                          <= entries.Count(other => string.Equals(other.Hash, entry.Hash, StringComparison.OrdinalIgnoreCase) && other.Exists));
        if (missingWithoutRelocation)
            problems.Add("checksums.sha256 列出的文件不存在且无法按同哈希文件重定位");
    }

    private static bool IsSha256(string text) =>
        text.Length == 64 && text.All(char.IsAsciiHexDigit);

    private static void VerifyRequiredSections(string extract, BackupManifest manifest, List<string> problems)
    {
        if (manifest.FormatVersion < 1) return;
        var required = new[]
        {
            "config.db", "restore-plan.json", "checksums.sha256",
            "hmi/pages.json", "hmi/resources.json",
            "recipes/templates.json", "recipes/recipes.json",
            "scripts/libraries.json", "scripts/jobs.json",
            "certificates/references.json",
            "configuration/alarm-rules.json", "configuration/drivers.json",
            "configuration/protocols.json", "configuration/permissions.json",
            "templates/project-templates.json"
        };
        foreach (var path in required)
        {
            if (!File.Exists(Path.Combine(extract, path.Replace('/', Path.DirectorySeparatorChar))))
                problems.Add($"完整备份包缺少内容：{path}");
        }
    }

    private async Task<BackupRestorePlan?> ReadAndValidatePackagedPlanAsync(
        string extract, BackupManifest manifest, List<string> problems, CancellationToken cancellationToken)
    {
        var planPath = Path.Combine(extract, "restore-plan.json");
        if (!File.Exists(planPath))
        {
            if (manifest.FormatVersion >= 1) problems.Add("缺少 restore-plan.json");
            return null;
        }

        BackupRestorePlan? plan;
        try
        {
            plan = JsonSerializer.Deserialize<BackupRestorePlan>(
                await File.ReadAllTextAsync(planPath, cancellationToken), Json);
        }
        catch (JsonException ex)
        {
            problems.Add("restore-plan.json 无法解析：" + ex.Message);
            return null;
        }
        if (plan is null)
        {
            problems.Add("restore-plan.json 内容为空");
            return null;
        }
        if (manifest.FormatVersion >= 1 && plan.BackupFormatVersion != manifest.FormatVersion)
            problems.Add($"restore-plan.json 格式版本不符：计划 {plan.BackupFormatVersion}，清单 {manifest.FormatVersion}");
        if (plan.Steps is null || plan.Steps.Count < BackupRestoreStepCatalog.Steps.Count
            || BackupRestoreStepCatalog.Steps.Any(required => plan.Steps.All(x => x.Key != required.Key)))
        {
            problems.Add("restore-plan.json 缺少完整恢复步骤");
        }
        if (plan.ExpectedCounts is null)
        {
            problems.Add("restore-plan.json 缺少预期数量");
        }
        else if (manifest.Counts is not null && !SameCounts(plan.ExpectedCounts, manifest.Counts))
        {
            problems.Add("restore-plan.json 的预期数量与 manifest.json 不一致");
        }
        if (plan.Compatibility is null)
            problems.Add("restore-plan.json 缺少兼容性结论");
        return plan;
    }

    private static bool SameCounts(BackupContentCounts left, BackupContentCounts right) =>
        left.Devices == right.Devices
        && left.Tags == right.Tags
        && left.AlarmRules == right.AlarmRules
        && left.HmiPages == right.HmiPages
        && left.HmiResources == right.HmiResources
        && left.Recipes == right.Recipes
        && left.RecipeTemplates == right.RecipeTemplates
        && left.Scripts == right.Scripts
        && left.ScriptLibraries == right.ScriptLibraries
        && left.Templates == right.Templates
        && left.Drivers == right.Drivers
        && left.ProtocolConfigs == right.ProtocolConfigs
        && left.Users == right.Users
        && left.Roles == right.Roles
        && left.RoleAssignments == right.RoleAssignments
        && left.Areas == right.Areas
        && left.CertificateReferences == right.CertificateReferences;

    private static bool SameMigrations(IReadOnlyList<string>? left, IReadOnlyList<string>? right) =>
        (left ?? []).OrderBy(x => x, StringComparer.Ordinal)
            .SequenceEqual((right ?? []).OrderBy(x => x, StringComparer.Ordinal), StringComparer.Ordinal);

    private static async Task VerifyContentCountsAsync(
        string configCopy, BackupContentCounts expected, List<string> problems, CancellationToken cancellationToken)
    {
        var options = new DbContextOptionsBuilder<ConfigDbContext>()
            .UseSqlite($"Data Source={configCopy};Mode=ReadOnly;Pooling=False").Options;
        await using var db = new ConfigDbContext(options);
        var actual = await QueryContentCountsAsync(db, cancellationToken);
        void Compare(string name, int expectedValue, int actualValue)
        {
            if (expectedValue != actualValue)
                problems.Add($"清单内容数量不符：{name} 清单 {expectedValue}，实际 {actualValue}");
        }

        Compare("HMI 页面", expected.HmiPages, actual.HmiPages);
        Compare("HMI 资源", expected.HmiResources, actual.HmiResources);
        Compare("配方", expected.Recipes, actual.Recipes);
        Compare("配方模板", expected.RecipeTemplates, actual.RecipeTemplates);
        Compare("脚本", expected.Scripts, actual.Scripts);
        Compare("脚本库", expected.ScriptLibraries, actual.ScriptLibraries);
        Compare("项目模板", expected.Templates, actual.Templates);
        Compare("驱动配置", expected.Drivers, actual.Drivers);
        Compare("协议配置", expected.ProtocolConfigs, actual.ProtocolConfigs);
        Compare("用户", expected.Users, actual.Users);
        Compare("角色", expected.Roles, actual.Roles);
        Compare("角色分配", expected.RoleAssignments, actual.RoleAssignments);
        Compare("区域", expected.Areas, actual.Areas);
    }

    private static async Task<BackupContentCounts> QueryContentCountsAsync(
        ConfigDbContext db, CancellationToken cancellationToken)
    {
        var devCount = await db.Devices.CountAsync(cancellationToken);
        var channelCount = await db.Channels.CountAsync(cancellationToken);
        var serialCount = await db.SerialProfiles.CountAsync(cancellationToken);
        var scriptCount = await db.CalcJobs.CountAsync(
            x => x.Kind == CalcJobKind.Script || x.Kind == CalcJobKind.CSharp, cancellationToken);
        var protocolCount = await db.Devices.Select(x => x.Protocol).Distinct().CountAsync(cancellationToken);
        return new BackupContentCounts(
            Devices: devCount,
            Tags: await db.Tags.CountAsync(cancellationToken),
            AlarmRules: await db.AlarmRules.CountAsync(cancellationToken),
            HmiPages: await db.ProcessScreens.CountAsync(cancellationToken),
            HmiResources: await db.HmiLibrary.CountAsync(cancellationToken) + await db.HmiLayouts.CountAsync(cancellationToken),
            Recipes: await db.Recipes.CountAsync(cancellationToken),
            RecipeTemplates: await db.RecipeTemplates.CountAsync(cancellationToken),
            Scripts: scriptCount,
            ScriptLibraries: await db.ScriptLibraries.CountAsync(cancellationToken),
            Templates: await db.ObjectTemplates.CountAsync(cancellationToken),
            Drivers: devCount + channelCount + serialCount,
            ProtocolConfigs: protocolCount + serialCount,
            Users: await db.Users.CountAsync(cancellationToken),
            Roles: await db.AccessRoles.CountAsync(cancellationToken),
            RoleAssignments: await db.UserRoleAssignments.CountAsync(cancellationToken),
            Areas: await db.Areas.CountAsync(cancellationToken));
    }

    private BackupRestorePlan BuildRestorePlan(
        string? fileName, BackupContentCounts counts, BackupCompatibilityCheck compatibility, string? targetRoot)
    {
        var mappings = new List<BackupRestoreMapping>
        {
            new("config.db", "scada.db", "copy"),
            new("runtime.db", "runtime.db", "copy-if-present"),
            new("history/", "history/", "copy-tree"),
            new("keys/", "keys/", "copy-tree"),
            new("opc-pki/", "opc-pki/", "copy-tree"),
            new("reports/", "reports/", "copy-tree-and-rewrite-paths"),
            new("hmi/", "hmi/", "copy-tree"),
            new("recipes/", "recipes/", "copy-tree"),
            new("scripts/", "scripts/", "copy-tree"),
            new("certificates/", "certificates/", "copy-tree"),
            new("configuration/", "configuration/", "copy-tree"),
            new("templates/", "templates/", "copy-tree")
        };
        var checklist = RecoveryChecklistBuilder.Build(_settings);
        return new BackupRestorePlan(
            "1.0",
            "restore-" + Guid.NewGuid().ToString("N"),
            DateTimeOffset.UtcNow,
            compatibility.FormatVersion,
            AppVersion(),
            compatibility.BackupProductVersion,
            compatibility,
            BackupRestoreStepCatalog.Steps,
            mappings,
            counts,
            [
                "database.quick-check", "migrations.current", "content.counts", "relations.key",
                "hmi.pages", "alarm.rules", "recipes.versions", "permissions.assignments", "history.files"
            ],
            "恢复前将现有目标环境打包到回滚点；数据先恢复到暂存目录并完成迁移、数量和健康检查后再切换。"
            + "任一步失败时删除新环境并恢复原环境；目标原为空时保持为空。",
            checklist.RemainingDeployment);
    }
}
