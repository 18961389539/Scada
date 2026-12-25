using Scada.Core.Versioning;

namespace Scada.Engine.Maintenance;

// 完整备份包的新增元数据均为追加字段并带默认值，旧包反序列化时保持兼容。
public sealed record BackupContentCounts(
    int Devices = 0,
    int Tags = 0,
    int AlarmRules = 0,
    int HmiPages = 0,
    int HmiResources = 0,
    int Recipes = 0,
    int RecipeTemplates = 0,
    int Scripts = 0,
    int ScriptLibraries = 0,
    int Templates = 0,
    int Drivers = 0,
    int ProtocolConfigs = 0,
    int Users = 0,
    int Roles = 0,
    int RoleAssignments = 0,
    int Areas = 0,
    int CertificateReferences = 0);

public sealed record BackupContentDescriptor(
    string Key,
    string Title,
    string Path,
    int Count,
    bool CanonicalInConfigDb = true);

public sealed record BackupSystemVersion(
    string Product,
    string Version,
    string Commit,
    string BuildTime,
    string AssemblyVersion,
    string? ConfigSchema = null,
    string? RuntimeSchema = null,
    string? HistorySchema = null,
    string? BuildVersion = null);

public sealed record BackupCertificateReference(
    string Kind,
    string Reference,
    long Bytes,
    string Sha256,
    bool Bundled = true,
    string? Note = null)
{
    public string Description => $"{Kind}: {Reference}（{(Sha256.Length > 12 ? Sha256[..12] : Sha256)}）";
}

public sealed record BackupDatabaseVersion(
    string Database,
    string File,
    bool Present,
    bool HasMigrationHistory,
    IReadOnlyList<string> AppliedMigrations,
    IReadOnlyList<string> KnownMigrations,
    IReadOnlyList<string> PendingMigrations,
    IReadOnlyList<string> UnknownMigrations,
    string? Error = null);

public sealed record BackupDatabaseVersions(
    BackupDatabaseVersion? Config,
    BackupDatabaseVersion? Runtime,
    IReadOnlyList<BackupDatabaseVersion> History);

public sealed record BackupDatabaseCompatibility(
    string Database,
    string File,
    bool Present,
    bool HasMigrationHistory,
    int AppliedCount,
    int KnownCount,
    IReadOnlyList<string> PendingMigrations,
    IReadOnlyList<string> UnknownMigrations,
    string Status,
    string? Detail = null);

public sealed record BackupCompatibilityCheck(
    string Status,
    bool CanRestore,
    bool RequiresMigration,
    bool LegacyPackage,
    int FormatVersion,
    string? BackupProductVersion,
    string CurrentProductVersion,
    IReadOnlyList<string> Reasons,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<BackupDatabaseCompatibility> Databases);

public static class BackupCompatibilityPolicy
{
    public const int CurrentFormatVersion = 1;
    public const string Compatible = "compatible";
    public const string MigrateForward = "migrate-forward";
    public const string Incompatible = "incompatible";
    public const string NotPresent = "not-present";
    public const string Unversioned = "unversioned";

    /// <summary>
    /// 版本与数据库兼容策略（备份、校验、恢复预演共用同一实现）：
    /// - 包格式高于当前程序、备份产品版本高于当前程序、或数据库含当前不认识的迁移 → 拒绝；
    /// - 旧版本/旧包且迁移记录是当前已知迁移链的子集 → 允许恢复并自动向前迁移；
    /// - 旧包（FormatVersion=0）没有 checksums/restore-plan 时按兼容模式处理；
    /// - 非配置库没有迁移记录（例如旧式手工历史库）时标记 unversioned，不阻断恢复，但明确提示无法自动迁移。
    /// </summary>
    public static BackupCompatibilityCheck Evaluate(
        int formatVersion,
        string? backupProductVersion,
        string? backupAppVersion,
        BackupDatabaseVersions? databases,
        string? currentProductVersion = null)
    {
        currentProductVersion ??= ProductVersion.Current;
        var reasons = new List<string>();
        var warnings = new List<string>();
        var databaseResults = new List<BackupDatabaseCompatibility>();
        var incompatible = false;
        var migrateForward = false;
        var legacy = formatVersion == 0;

        if (formatVersion < 0 || formatVersion > CurrentFormatVersion)
        {
            incompatible = true;
            reasons.Add($"备份包格式版本 {formatVersion} 高于当前支持版本 {CurrentFormatVersion}");
        }
        else if (legacy)
        {
            warnings.Add("旧格式备份包：未包含 checksums.sha256 与 restore-plan.json，按兼容模式校验");
        }
        else if (formatVersion < CurrentFormatVersion)
        {
            migrateForward = true;
            reasons.Add($"备份包格式版本 {formatVersion} 低于当前版本 {CurrentFormatVersion}，将按当前格式恢复");
        }

        var versionText = string.IsNullOrWhiteSpace(backupProductVersion) ? backupAppVersion : backupProductVersion;
        if (!string.IsNullOrWhiteSpace(versionText))
        {
            if (!AppVersionRule.TryParse(versionText, out var backupVersion)
                || !AppVersionRule.TryParse(currentProductVersion, out var currentVersion))
            {
                if (formatVersion >= 1)
                {
                    incompatible = true;
                    reasons.Add($"无法识别备份版本号：{versionText}");
                }
                else
                {
                    warnings.Add($"旧包版本号无法解析（{versionText}），跳过版本比较");
                }
            }
            else if (backupVersion > currentVersion)
            {
                incompatible = true;
                reasons.Add($"备份来自更新版本（{versionText} > {currentProductVersion}），当前程序不能直接还原");
            }
            else if (backupVersion < currentVersion)
            {
                migrateForward = true;
                reasons.Add($"备份版本 {versionText} 早于当前版本 {currentProductVersion}，恢复后按当前版本接管并向前迁移");
            }
        }

        AddDatabase("config", databases?.Config, required: true);
        AddDatabase("runtime", databases?.Runtime, required: false);
        foreach (var history in databases?.History ?? [])
            AddDatabase(history.Database, history, required: false);

        var status = incompatible ? Incompatible : migrateForward ? MigrateForward : Compatible;
        return new BackupCompatibilityCheck(
            status,
            !incompatible,
            migrateForward,
            legacy,
            formatVersion,
            versionText,
            currentProductVersion,
            reasons,
            warnings,
            databaseResults);

        void AddDatabase(string name, BackupDatabaseVersion? state, bool required)
        {
            if (state is null)
            {
                if (required)
                {
                    incompatible = true;
                    reasons.Add("缺少配置数据库的版本/迁移信息");
                }
                databaseResults.Add(new BackupDatabaseCompatibility(
                    name, "", false, false, 0, 0, [], [], required ? Incompatible : NotPresent,
                    required ? "缺少数据库版本信息" : "备份中不包含该数据库"));
                return;
            }

            var applied = state.AppliedMigrations ?? [];
            var pending = state.PendingMigrations ?? [];
            var unknown = state.UnknownMigrations ?? [];
            var databaseStatus = Compatible;
            string? detail = null;

            if (!state.Present)
            {
                databaseStatus = required ? Incompatible : NotPresent;
                detail = state.Error ?? "数据库不存在";
                if (required)
                {
                    incompatible = true;
                    reasons.Add($"缺少必需的 {name} 数据库");
                }
            }
            else if (!string.IsNullOrWhiteSpace(state.Error))
            {
                databaseStatus = Incompatible;
                detail = state.Error;
                incompatible = true;
                reasons.Add($"{name} 数据库无法读取：{state.Error}");
            }
            else if (!state.HasMigrationHistory)
            {
                if (required)
                {
                    databaseStatus = Incompatible;
                    detail = "缺少 EF 迁移记录表 __EFMigrationsHistory";
                    incompatible = true;
                    reasons.Add($"{name} 数据库缺少迁移记录，无法判断结构兼容性");
                }
                else
                {
                    databaseStatus = Unversioned;
                    detail = "未发现迁移记录，按未版本化数据库处理，无法自动向前迁移";
                    warnings.Add($"{name} 数据库（{state.File}）没有迁移记录，按未版本化数据处理");
                }
            }
            else if (unknown.Count > 0)
            {
                databaseStatus = Incompatible;
                detail = $"含当前程序未知的迁移：{unknown[^1]}";
                incompatible = true;
                reasons.Add($"{name} 数据库结构比当前程序新（{unknown[^1]}），当前版本不能直接还原");
            }
            else if (applied.Count == 0 && state.KnownMigrations is { Count: > 0 })
            {
                databaseStatus = Incompatible;
                detail = "迁移记录为空";
                incompatible = true;
                reasons.Add($"{name} 数据库的 EF 迁移记录为空");
            }
            else if (pending.Count > 0)
            {
                databaseStatus = MigrateForward;
                detail = $"需要执行 {pending.Count} 个迁移，最新：{pending[^1]}";
                migrateForward = true;
                reasons.Add($"{name} 数据库需要向前迁移 {pending.Count} 项（最新：{pending[^1]}）");
            }
            else
            {
                detail = $"迁移记录 {applied.Count}/{state.KnownMigrations?.Count ?? applied.Count}";
            }

            databaseResults.Add(new BackupDatabaseCompatibility(
                name,
                state.File,
                state.Present,
                state.HasMigrationHistory,
                applied.Count,
                state.KnownMigrations?.Count ?? 0,
                pending,
                unknown,
                databaseStatus,
                detail));
        }
    }
}

public sealed record BackupRestoreStepDefinition(
    int Order,
    string Key,
    string Title,
    string Description,
    bool Required = true);

public sealed record BackupRestoreMapping(string Source, string Target, string Mode);

public static class BackupRestoreStepCatalog
{
    public static readonly IReadOnlyList<BackupRestoreStepDefinition> Steps =
    [
        new(1, "read-manifest", "读取 manifest", "读取备份包清单、包格式和内容索引"),
        new(2, "check-version", "校验版本", "比较备份格式版本、备份产品版本与当前程序版本"),
        new(3, "check-db-compatibility", "校验数据库兼容性", "核对配置库/运行库/历史库已应用迁移与当前程序迁移链"),
        new(4, "verify-integrity", "校验文件完整性", "核对 checksums.sha256、清单大小/哈希、数据库 quick_check 与内容计数"),
        new(5, "preview-restore-plan", "预演恢复计划", "生成并校验文件映射、迁移步骤、健康检查与回滚策略"),
        new(6, "backup-current-environment", "备份当前环境", "恢复前对现有环境打包回滚点"),
        new(7, "restore-data", "恢复数据", "解包并将数据库、历史、密钥、HMI、配方、脚本与证书引用写入新环境"),
        new(8, "run-migrations", "执行迁移", "对配置库、运行库和历史库执行向前迁移"),
        new(9, "verify-counts-and-relations", "校验数量和关键关系", "核对实体数量、外键关系、HMI/报警/配方/权限一致性"),
        new(10, "start-services", "启动服务", "调用部署服务启动钩子；离线工具明确标记由服务管理器启动"),
        new(11, "health-check", "执行健康检查", "检查数据库完整性、迁移完成度、内容数量和关键关系"),
        new(12, "generate-report", "生成恢复报告", "写入包含步骤、耗时、迁移、健康与回滚信息的恢复报告")
    ];
}

public sealed record BackupRestorePlan(
    string PlanVersion,
    string PlanId,
    DateTimeOffset GeneratedAt,
    int BackupFormatVersion,
    string? ApplicationVersion,
    string? ProductVersion,
    BackupCompatibilityCheck Compatibility,
    IReadOnlyList<BackupRestoreStepDefinition> Steps,
    IReadOnlyList<BackupRestoreMapping> Mappings,
    BackupContentCounts ExpectedCounts,
    IReadOnlyList<string> HealthChecks,
    string RollbackStrategy,
    IReadOnlyList<string> RemainingDeployment);

public sealed record BackupRestorePreview(
    string FileName,
    bool Ready,
    IReadOnlyList<string> Problems,
    BackupRestorePlan? Plan,
    BackupManifest? Manifest,
    BackupCompatibilityCheck? Compatibility);

public sealed record RestoreStep(
    int Order,
    string Key,
    string Title,
    string Status,
    string Detail,
    DateTimeOffset? StartedAt = null,
    DateTimeOffset? CompletedAt = null,
    long DurationMs = 0);

public sealed record RestoreProgress(
    int Order,
    int Total,
    string Key,
    string Title,
    string Status,
    string Detail,
    DateTimeOffset Timestamp);

public sealed record RestoreHealthItem(
    string Key,
    string Title,
    bool Ok,
    string Detail,
    IReadOnlyList<string>? Warnings = null);

public sealed record RestoreHealthCheck(
    bool Ok,
    DateTimeOffset CheckedAt,
    long DurationMs,
    IReadOnlyList<RestoreHealthItem> Checks,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> Errors);

public sealed class RestoreExecutionOptions
{
    public bool AllowNonEmptyTarget { get; set; } = true;
    public string? RollbackRoot { get; set; }
    public string? ReportPath { get; set; }
    public Func<CancellationToken, Task>? StartServices { get; set; }
    public Func<string, CancellationToken, Task<RestoreHealthCheck>>? ExternalHealthCheck { get; set; }
}
