using System.IO.Compression;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Scada.Core.Enums;
using Scada.Data;
using Scada.Data.Infrastructure;
using Scada.Engine.History;

namespace Scada.Engine.Maintenance;

public sealed partial class BackupService
{
    private readonly SemaphoreSlim _restoreGate = new(1, 1);

    public async Task<BackupRestorePreview> PlanRestoreAsync(
        string fileName, string? targetRoot = null, CancellationToken cancellationToken = default)
    {
        _ = Resolve(fileName);
        var verification = await VerifyAsync(fileName, cancellationToken);
        BackupRestorePlan? plan = null;
        if (verification.Manifest is not null && verification.Compatibility is not null)
        {
            var counts = verification.Manifest.Counts ?? new BackupContentCounts(
                verification.Manifest.Devices, verification.Manifest.Tags, verification.Manifest.AlarmRules);
            plan = BuildRestorePlan(fileName, counts, verification.Compatibility, targetRoot);
        }
        return new BackupRestorePreview(
            fileName,
            verification.Valid && verification.Compatibility?.CanRestore == true,
            verification.Problems,
            plan,
            verification.Manifest,
            verification.Compatibility);
    }

    /// <summary>
    /// 带回滚点的恢复闭环。允许目标非空时先备份当前环境，再把新环境恢复到暂存目录、
    /// 完成迁移/数量关系校验/健康检查后切换；失败时自动恢复原环境并把结果写入恢复报告。
    /// </summary>
    public Task<RestoreReport> RestoreWithRecoveryAsync(
        string fileName,
        string targetRoot,
        RestoreExecutionOptions? options = null,
        IProgress<RestoreProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        RestoreCoreAsync(
            fileName,
            targetRoot,
            allowNonEmpty: options?.AllowNonEmptyTarget ?? true,
            options,
            progress,
            throwOnFailure: false,
            cancellationToken);

    private async Task<RestoreReport> RestoreCoreAsync(
        string fileName,
        string targetRoot,
        bool allowNonEmpty,
        RestoreExecutionOptions? options,
        IProgress<RestoreProgress>? progress,
        bool throwOnFailure,
        CancellationToken cancellationToken)
    {
        var started = Environment.TickCount64;
        var target = Path.GetFullPath(targetRoot);
        var tracker = new RestoreStepTracker(logger, progress);
        var deploymentRemaining = RecoveryChecklistBuilder.Build(_settings).RemainingDeployment;
        await _restoreGate.WaitAsync(cancellationToken);
        string? extract = null;
        string? envDir = null;
        string? oldDir = null;
        string? failedDir = null;
        string? rollbackZip = null;
        var swapped = false;
        var targetExistedNonEmpty = false;
        var targetExistedEmpty = false;
        var rollbackOk = true;
        var rollbackAttempted = false;
        BackupVerification? verification = null;
        BackupRestorePlan? plan = null;
        RestoreHealthCheck? health = null;
        var configMigrations = 0;
        var runtimeMigrations = 0;
        var historyMigrations = 0;
        try
        {
            // 1-4：读取 manifest → 版本 → 数据库兼容 → 完整性。复用校验器的分阶段回调。
            var stageOrders = new Dictionary<string, int>(StringComparer.Ordinal)
            {
                ["read-manifest"] = 1,
                ["check-version"] = 2,
                ["check-db-compatibility"] = 3,
                ["verify-integrity"] = 4
            };
            tracker.Begin(1, "读取备份包 manifest.json 与文件清单");
            verification = await VerifyCoreAsync(fileName, key =>
            {
                if (!stageOrders.TryGetValue(key, out var order)) return;
                tracker.Complete(order, StageDetail(key));
                if (order < 4) tracker.Begin(order + 1, StageDetail(StageKey(order + 1)));
            }, cancellationToken);

            if (!verification.Valid)
                throw new InvalidOperationException($"备份校验未通过，拒绝还原：{string.Join("；", verification.Problems)}");
            if (verification.Manifest is null || verification.Compatibility is null)
                throw new InvalidOperationException("备份校验未通过：缺少 manifest 或兼容性结论");

            var manifest = verification.Manifest;
            var compatibility = verification.Compatibility;
            var counts = manifest.Counts ?? new BackupContentCounts(manifest.Devices, manifest.Tags, manifest.AlarmRules);

            // 5：恢复预演（恢复计划、映射与健康检查项）。
            tracker.Begin(5, "生成并校验恢复预演计划");
            plan = BuildRestorePlan(fileName, counts, compatibility, target);
            tracker.Complete(5, $"计划 {plan.PlanId} 已生成：{plan.Mappings.Count} 项映射，状态 {compatibility.Status}");

            if (File.Exists(target))
                throw new InvalidOperationException($"目标路径是文件，拒绝覆盖：{target}");
            targetExistedNonEmpty = Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any();
            targetExistedEmpty = Directory.Exists(target) && !targetExistedNonEmpty;
            if (targetExistedNonEmpty && !allowNonEmpty)
                throw new InvalidOperationException($"目标目录非空，拒绝覆盖：{target}");

            // 6：备份当前环境（非空目标）。空白机恢复无需生成当前环境备份。
            tracker.Begin(6, "检查当前环境并生成回滚备份");
            if (targetExistedNonEmpty)
            {
                var rollbackRoot = string.IsNullOrWhiteSpace(options?.RollbackRoot)
                    ? Path.Combine(Root, "rollback")
                    : Path.GetFullPath(options!.RollbackRoot!);
                Directory.CreateDirectory(rollbackRoot);
                rollbackZip = Path.Combine(rollbackRoot,
                    $"pre-restore_{DateTime.UtcNow:yyyyMMdd_HHmmss}_{Guid.NewGuid():N}.zip");
                ZipFile.CreateFromDirectory(target, rollbackZip, CompressionLevel.Optimal, includeBaseDirectory: false);
                tracker.Complete(6, $"当前环境已备份：{rollbackZip}");
            }
            else
            {
                tracker.Skip(6, targetExistedEmpty ? "目标目录为空，无需备份当前环境" : "目标目录不存在，空白机恢复无需备份");
            }

            // 7：解包到暂存环境（不直接改目标目录）。
            tracker.Begin(7, "解包并准备新的运行环境");
            var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(target));
            if (string.IsNullOrWhiteSpace(parent)) throw new InvalidOperationException("目标目录无效，无法确定父目录");
            Directory.CreateDirectory(parent);
            envDir = Path.Combine(parent, "." + Path.GetFileName(Path.TrimEndingDirectorySeparator(target))
                + ".restore-" + Guid.NewGuid().ToString("N"));
            extract = Path.Combine(Path.GetTempPath(), "scada-restore-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(extract);
            await ExtractAsync(fileName, extract, cancellationToken);
            await StageEnvironmentAsync(extract, envDir, cancellationToken);
            tracker.Complete(7, $"新环境已准备到暂存目录（{manifest.Files.Count} 个清单文件）");

            // 8：对配置/运行/历史库执行向前迁移。
            tracker.Begin(8, "执行配置库、运行库与历史库迁移");
            var configPath = Path.Combine(envDir, "scada.db");
            configMigrations = await MigrateConfigDatabaseAsync(configPath, cancellationToken);
            var runtimePath = Path.Combine(envDir, "runtime.db");
            runtimeMigrations = File.Exists(runtimePath)
                ? await MigrateRuntimeDatabaseAsync(runtimePath, cancellationToken)
                : 0;
            historyMigrations = await MigrateHistoryDatabasesAsync(Path.Combine(envDir, "history"), cancellationToken);

            var packedReports = Directory.Exists(Path.Combine(envDir, "reports"));
            var reportProblems = new List<string>();
            if (File.Exists(runtimePath) && (packedReports || Directory.Exists(Path.Combine(envDir, "reports"))))
                RewriteReportRuns(runtimePath, Path.Combine(envDir, "reports"), reportProblems);
            if (packedReports && reportProblems.Count > 0)
                throw new InvalidOperationException("报表归档校验未通过，拒绝还原：" + string.Join("；", reportProblems));
            ClearStagingPools(envDir);
            tracker.Complete(8,
                $"迁移完成：配置库 {configMigrations} 项，运行库 {runtimeMigrations} 项，历史库 {historyMigrations} 项");

            // 9：迁移后再次校验数量、完整性、关键关系；失败发生在切换前，原目标保持不变。
            tracker.Begin(9, "校验恢复后数量、数据库完整性与关键关系");
            var validation = await VerifyRestoredEnvironmentAsync(envDir, manifest, cancellationToken);
            if (validation.Errors.Count > 0)
                throw new InvalidOperationException("恢复后数量/关键关系校验失败：" + string.Join("；", validation.Errors));
            tracker.Complete(9,
                $"设备 {validation.Devices}，测点 {validation.Tags}，报警规则 {validation.AlarmRules}，"
                + $"HMI 页面 {validation.HmiPages}，配方 {validation.Recipes}，用户 {validation.Users}");

            // 切换：先移走旧环境，再把暂存新环境原子移动到目标位置。
            if (targetExistedNonEmpty)
            {
                oldDir = Path.TrimEndingDirectorySeparator(target) + ".restore-rollback-" + Guid.NewGuid().ToString("N");
                Directory.Move(target, oldDir);
                swapped = true;
            }
            else if (targetExistedEmpty)
            {
                Directory.Delete(target);
                swapped = true;
            }
            Directory.Move(envDir, target);
            envDir = null;
            swapped = true;

            // 10：启动服务（可注入部署钩子；离线工具明确跳过并交给服务管理器）。
            tracker.Begin(10, "启动恢复后的服务");
            if (options?.StartServices is not null)
            {
                await options.StartServices(cancellationToken);
                tracker.Complete(10, "服务启动钩子已执行");
            }
            else
            {
                tracker.Skip(10, "离线恢复模式：由部署服务管理器在切换后启动服务");
            }

            // 11：自动健康检查（数据库、迁移、数量、关键关系、HMI/报警/配方/权限）。
            tracker.Begin(11, "执行恢复后自动健康检查");
            health = await RunRestoreHealthCheckAsync(target, manifest, cancellationToken);
            if (options?.ExternalHealthCheck is not null)
                health = await MergeExternalHealthAsync(health, target, options.ExternalHealthCheck, cancellationToken);
            if (!health.Ok)
                throw new InvalidOperationException("恢复后健康检查失败：" + string.Join("；", health.Errors));
            tracker.Complete(11, $"健康检查通过（{health.Checks.Count} 项，{health.Warnings.Count} 条提示）");

            if (oldDir is not null) TryDeleteDirectory(oldDir);
            oldDir = null;

            // 12：生成恢复报告。
            var restoredFiles = Directory.EnumerateFiles(target, "*", SearchOption.AllDirectories).Count();
            var reportPath = string.IsNullOrWhiteSpace(options?.ReportPath)
                ? Path.Combine(target, "restore-report.json")
                : Path.GetFullPath(options!.ReportPath!);
            tracker.Begin(12, "生成恢复报告");
            tracker.Complete(12, $"恢复报告已写入：{reportPath}");
            var finalHealth = health;
            var report = new RestoreReport(
                target,
                restoredFiles,
                validation.Devices,
                validation.Tags,
                validation.AlarmRules,
                Environment.TickCount64 - started,
                BackupSpotCheckRunner.FindLatestDataTs(target),
                deploymentRemaining,
                Ok: true,
                Status: BackupRestoreStatuses.Succeeded,
                PlanId: plan.PlanId,
                Compatibility: compatibility,
                Health: finalHealth,
                Steps: tracker.Snapshot(),
                RolledBack: false,
                RollbackBackupPath: rollbackZip,
                LogPath: reportPath,
                ConfigMigrationsApplied: configMigrations,
                RuntimeMigrationsApplied: runtimeMigrations,
                HistoryMigrationsApplied: historyMigrations,
                Warnings: finalHealth.Warnings);
            await WriteRestoreReportFileAsync(reportPath, report, cancellationToken);
            logger.LogWarning(
                "已从备份 {File} 恢复闭环到 {Target}，共 {Files} 个文件，健康检查 {Health}，耗时 {Ms} ms",
                fileName, target, restoredFiles, finalHealth.Ok ? "通过" : "失败", report.DurationMs);
            return report;
        }
        catch (Exception ex)
        {
            tracker.FailActive(ex.Message);
            if (swapped)
            {
                rollbackAttempted = true;
                try
                {
                    if (Directory.Exists(target))
                    {
                        failedDir = Path.TrimEndingDirectorySeparator(target) + ".restore-failed-" + Guid.NewGuid().ToString("N");
                        Directory.Move(target, failedDir);
                    }
                    if (oldDir is not null && Directory.Exists(oldDir))
                    {
                        Directory.Move(oldDir, target);
                        oldDir = null;
                    }
                    else if (targetExistedNonEmpty && rollbackZip is not null && File.Exists(rollbackZip))
                    {
                        Directory.CreateDirectory(target);
                        ZipFile.ExtractToDirectory(rollbackZip, target, overwriteFiles: true);
                    }
                    // 目标原先为空/不存在时，删除切换后的新环境即完成“回滚”到空白状态。
                    if (failedDir is not null && Directory.Exists(failedDir))
                    {
                        TryDeleteDirectory(failedDir);
                        failedDir = null;
                    }
                    rollbackOk = true;
                    logger.LogWarning("恢复失败，已回滚到原环境：{Target}（原因：{Reason}）", target, ex.Message);
                }
                catch (Exception rollbackError)
                {
                    rollbackOk = false;
                    logger.LogError(rollbackError, "恢复失败且自动回滚失败，原环境保留在 {OldDir}，回滚包 {RollbackZip}",
                        oldDir, rollbackZip);
                }
            }

            var failureReportPath = string.IsNullOrWhiteSpace(options?.ReportPath)
                ? Path.Combine(Root, "restore-logs", $"restore-failed_{DateTime.UtcNow:yyyyMMdd_HHmmss}_{Guid.NewGuid():N}.json")
                : Path.GetFullPath(options!.ReportPath!);
            var failureManifest = verification?.Manifest;
            var currentFiles = Directory.Exists(target)
                ? Directory.EnumerateFiles(target, "*", SearchOption.AllDirectories).Count()
                : 0;
            var failureReport = new RestoreReport(
                target,
                currentFiles,
                failureManifest?.Devices ?? 0,
                failureManifest?.Tags ?? 0,
                failureManifest?.AlarmRules ?? 0,
                Environment.TickCount64 - started,
                Directory.Exists(target) ? BackupSpotCheckRunner.FindLatestDataTs(target) : null,
                deploymentRemaining,
                Ok: false,
                Status: BackupRestoreStatuses.Failed,
                Error: ex.Message,
                PlanId: plan?.PlanId,
                Compatibility: verification?.Compatibility,
                Health: health,
                Steps: tracker.Snapshot(),
                RolledBack: rollbackAttempted && rollbackOk,
                RollbackBackupPath: rollbackZip,
                LogPath: failureReportPath,
                ConfigMigrationsApplied: configMigrations,
                RuntimeMigrationsApplied: runtimeMigrations,
                HistoryMigrationsApplied: historyMigrations,
                Warnings: health?.Warnings);
            try
            {
                await WriteRestoreReportFileAsync(failureReportPath, failureReport, CancellationToken.None);
            }
            catch (Exception writeError)
            {
                logger.LogWarning(writeError, "写入恢复失败报告失败：{Path}", failureReportPath);
                failureReport = failureReport with { LogPath = null };
            }
            logger.LogError(ex, "恢复闭环失败：{File} → {Target}", fileName, target);
            if (throwOnFailure || ex is OperationCanceledException) throw;
            return failureReport;
        }
        finally
        {
            if (!swapped && !rollbackAttempted)
            {
                // 未切换时目标未改动；清理暂存。若自动回滚失败则保留旧环境目录与失败目录供人工处理。
            }
            if (rollbackOk)
            {
                ClearStagingPools(envDir);
                if (envDir is not null) TryDeleteDirectory(envDir);
                if (oldDir is not null) TryDeleteDirectory(oldDir);
                if (failedDir is not null) TryDeleteDirectory(failedDir);
            }
            if (extract is not null) TryDeleteDirectory(extract);
            _restoreGate.Release();
        }
    }

    private static string StageKey(int order) => order switch
    {
        1 => "read-manifest",
        2 => "check-version",
        3 => "check-db-compatibility",
        4 => "verify-integrity",
        _ => ""
    };

    private static string StageDetail(string key) => key switch
    {
        "read-manifest" => "manifest.json 已读取",
        "check-version" => "包格式与程序版本兼容性检查通过",
        "check-db-compatibility" => "配置/运行/历史库迁移版本兼容性检查通过",
        "verify-integrity" => "文件校验和、清单哈希、数据库完整性与内容计数检查通过",
        _ => key
    };

    private async Task StageEnvironmentAsync(string extract, string envDir, CancellationToken cancellationToken)
    {
        var config = Path.Combine(extract, "config.db");
        if (!File.Exists(config)) throw new InvalidOperationException("备份中缺少 config.db");
        Directory.CreateDirectory(envDir);
        File.Copy(config, Path.Combine(envDir, "scada.db"), true);
        var runtime = Path.Combine(extract, "runtime.db");
        if (File.Exists(runtime)) File.Copy(runtime, Path.Combine(envDir, "runtime.db"), true);
        CopyTree(Path.Combine(extract, "history"), Path.Combine(envDir, "history"));
        var legacySpool = Path.Combine(envDir, "history", "history-spool.ndjson");
        if (File.Exists(legacySpool))
        {
            var spoolTarget = Path.Combine(envDir, "history", "_spool", "history-spool.ndjson");
            Directory.CreateDirectory(Path.GetDirectoryName(spoolTarget)!);
            File.Move(legacySpool, spoolTarget);
        }
        CopyTree(Path.Combine(extract, "keys"), Path.Combine(envDir, "keys"));
        CopyTree(Path.Combine(extract, "opc-pki"), Path.Combine(envDir, "opc-pki"));
        CopyTree(Path.Combine(extract, "reports"), Path.Combine(envDir, "reports"));
        foreach (var directory in RestorableContentDirectories)
            CopyTree(Path.Combine(extract, directory), Path.Combine(envDir, directory));
        await Task.CompletedTask;
        cancellationToken.ThrowIfCancellationRequested();
    }

    private static async Task<int> MigrateConfigDatabaseAsync(string path, CancellationToken cancellationToken)
    {
        var options = new DbContextOptionsBuilder<ConfigDbContext>()
            .UseSqlite($"Data Source={path};Pooling=False")
            .AddInterceptors(new SqlitePragmaInterceptor(fullDurability: true))
            .Options;
        await using var db = new ConfigDbContext(options);
        var pending = (await db.Database.GetPendingMigrationsAsync(cancellationToken)).ToList();
        if (pending.Count > 0) await db.Database.MigrateAsync(cancellationToken);
        var remaining = (await db.Database.GetPendingMigrationsAsync(cancellationToken)).ToList();
        if (remaining.Count > 0)
            throw new InvalidOperationException("配置库迁移后仍有待应用迁移：" + string.Join("、", remaining));
        var known = db.Database.GetMigrations().ToHashSet(StringComparer.Ordinal);
        var unknown = (await db.Database.GetAppliedMigrationsAsync(cancellationToken)).Where(x => !known.Contains(x)).ToList();
        if (unknown.Count > 0)
            throw new InvalidOperationException("配置库包含当前程序未知的迁移：" + unknown[^1]);
        var applied = pending.Count;
        await db.Database.CloseConnectionAsync();
        CheckpointDatabase(path);
        ClearStagingPools(Path.GetDirectoryName(path)!);
        return applied;
    }

    private static async Task<int> MigrateRuntimeDatabaseAsync(string path, CancellationToken cancellationToken)
    {
        if (!HasTable(path, "__EFMigrationsHistory")) return 0;
        var options = new DbContextOptionsBuilder<RuntimeDbContext>()
            .UseSqlite($"Data Source={path};Pooling=False")
            .AddInterceptors(new SqlitePragmaInterceptor(fullDurability: true))
            .Options;
        await using var db = new RuntimeDbContext(options);
        var pending = (await db.Database.GetPendingMigrationsAsync(cancellationToken)).ToList();
        if (pending.Count > 0) await db.Database.MigrateAsync(cancellationToken);
        var remaining = (await db.Database.GetPendingMigrationsAsync(cancellationToken)).ToList();
        if (remaining.Count > 0)
            throw new InvalidOperationException("运行库迁移后仍有待应用迁移：" + string.Join("、", remaining));
        var known = db.Database.GetMigrations().ToHashSet(StringComparer.Ordinal);
        var unknown = (await db.Database.GetAppliedMigrationsAsync(cancellationToken)).Where(x => !known.Contains(x)).ToList();
        if (unknown.Count > 0)
            throw new InvalidOperationException("运行库包含当前程序未知的迁移：" + unknown[^1]);
        var applied = pending.Count;
        await db.Database.CloseConnectionAsync();
        CheckpointDatabase(path);
        ClearStagingPools(Path.GetDirectoryName(path)!);
        return applied;
    }

    private static async Task<int> MigrateHistoryDatabasesAsync(string historyRoot, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(historyRoot)) return 0;
        var appliedTotal = 0;
        foreach (var path in Directory.EnumerateFiles(historyRoot, "*.db", SearchOption.TopDirectoryOnly)
                     .OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            // 旧式历史库（无 EF 迁移表，例如早期手工库/验收样本）不擅自迁移；兼容性结论中明确标为 unversioned。
            if (!HasTable(path, "__EFMigrationsHistory")) continue;
            var options = new DbContextOptionsBuilder<HistoryDbContext>()
                .UseSqlite($"Data Source={path};Pooling=False")
                .AddInterceptors(new SqlitePragmaInterceptor())
                .Options;
            await using var db = new HistoryDbContext(options);
            var pending = (await db.Database.GetPendingMigrationsAsync(cancellationToken)).ToList();
            if (pending.Count > 0) await db.Database.MigrateAsync(cancellationToken);
            var remaining = (await db.Database.GetPendingMigrationsAsync(cancellationToken)).ToList();
            if (remaining.Count > 0)
                throw new InvalidOperationException($"历史库 {Path.GetFileName(path)} 迁移后仍有待应用迁移：{string.Join("、", remaining)}");
            var known = db.Database.GetMigrations().ToHashSet(StringComparer.Ordinal);
            var unknown = (await db.Database.GetAppliedMigrationsAsync(cancellationToken)).Where(x => !known.Contains(x)).ToList();
            if (unknown.Count > 0)
                throw new InvalidOperationException($"历史库 {Path.GetFileName(path)} 包含当前程序未知的迁移：{unknown[^1]}");
            appliedTotal += pending.Count;
            await db.Database.CloseConnectionAsync();
            CheckpointDatabase(path);
        }
        ClearStagingPools(historyRoot);
        return appliedTotal;
    }

    private static void CheckpointDatabase(string path)
    {
        if (!File.Exists(path)) return;
        try
        {
            using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA wal_checkpoint(TRUNCATE)";
            command.ExecuteScalar();
        }
        catch (SqliteException)
        {
            // 检查点失败不影响已提交数据；后续打开仍会按 WAL 恢复。
        }
    }

    private async Task<RestoreEnvironmentCheck> VerifyRestoredEnvironmentAsync(
        string envDir, BackupManifest manifest, CancellationToken cancellationToken)
    {
        var errors = new List<string>();
        var warnings = new List<string>();
        var configPath = Path.Combine(envDir, "scada.db");
        var runtimePath = Path.Combine(envDir, "runtime.db");
        var historyRoot = Path.Combine(envDir, "history");

        CheckSqliteIntegrity(configPath, "配置库", errors);
        if (File.Exists(runtimePath)) CheckSqliteIntegrity(runtimePath, "运行库", errors);
        if (Directory.Exists(historyRoot))
        {
            foreach (var file in Directory.EnumerateFiles(historyRoot, "*.db", SearchOption.TopDirectoryOnly))
                CheckSqliteIntegrity(file, "历史库 " + Path.GetFileName(file), errors);
            foreach (var pg in Directory.EnumerateFiles(historyRoot, "*" + PostgresHistoryBackupService.BackupSuffix))
            {
                var verify = await PostgresHistoryBackupService.VerifyFileAsync(pg, cancellationToken);
                if (!verify.Ok)
                    errors.AddRange(verify.Problems.Select(x => $"PostgreSQL 历史备份 {Path.GetFileName(pg)}：{x}"));
            }
        }

        var (devices, tags, rules) = await CountConfigurationAsync(configPath, cancellationToken);
        if (devices != manifest.Devices) errors.Add($"恢复后设备数不符：清单 {manifest.Devices}，实际 {devices}");
        if (tags != manifest.Tags) errors.Add($"恢复后测点数不符：清单 {manifest.Tags}，实际 {tags}");
        if (rules != manifest.AlarmRules) errors.Add($"恢复后报警规则数不符：清单 {manifest.AlarmRules}，实际 {rules}");
        if (manifest.Counts is not null)
            await VerifyContentCountsAsync(configPath, manifest.Counts, errors, cancellationToken);

        var relations = await CheckRelationsAsync(configPath, cancellationToken);
        errors.AddRange(relations.Errors);
        warnings.AddRange(relations.Warnings);
        var content = await QueryContentCountsForHealthAsync(configPath, cancellationToken);
        return new RestoreEnvironmentCheck(
            errors, warnings, devices, tags, rules,
            content.HmiPages, content.Recipes, content.Users,
            relations.Screens, relations.PublishedScreens, relations.Layouts, relations.PublishedLayouts);
    }

    private async Task<RestoreHealthCheck> RunRestoreHealthCheckAsync(
        string restoredRoot, BackupManifest manifest, CancellationToken cancellationToken)
    {
        var started = Environment.TickCount64;
        var checks = new List<RestoreHealthItem>();
        var warnings = new List<string>();
        var errors = new List<string>();
        var configPath = Path.Combine(restoredRoot, "scada.db");
        var runtimePath = Path.Combine(restoredRoot, "runtime.db");
        var historyRoot = Path.Combine(restoredRoot, "history");

        void Add(string key, string title, IReadOnlyList<string> itemErrors, IReadOnlyList<string>? itemWarnings = null, string? okDetail = null)
        {
            if (itemErrors.Count == 0)
            {
                checks.Add(new RestoreHealthItem(key, title, true, okDetail ?? "通过", itemWarnings));
                if (itemWarnings is not null) warnings.AddRange(itemWarnings);
            }
            else
            {
                errors.AddRange(itemErrors);
                checks.Add(new RestoreHealthItem(key, title, false, string.Join("；", itemErrors), itemWarnings));
                if (itemWarnings is not null) warnings.AddRange(itemWarnings);
            }
        }

        var configIssues = new List<string>();
        CheckSqliteIntegrity(configPath, "配置库", configIssues);
        Add("database.config.integrity", "配置库完整性", configIssues, okDetail: "PRAGMA quick_check = ok");

        var runtimeIssues = new List<string>();
        if (File.Exists(runtimePath)) CheckSqliteIntegrity(runtimePath, "运行库", runtimeIssues);
        Add("database.runtime.integrity", "运行库完整性", runtimeIssues,
            okDetail: File.Exists(runtimePath) ? "PRAGMA quick_check = ok" : "备份不含运行库");

        var historyIssues = new List<string>();
        if (Directory.Exists(historyRoot))
        {
            var historyFileCount = 0;
            foreach (var file in Directory.EnumerateFiles(historyRoot, "*.db", SearchOption.TopDirectoryOnly))
            {
                historyFileCount++;
                CheckSqliteIntegrity(file, "历史库 " + Path.GetFileName(file), historyIssues);
            }
            foreach (var pg in Directory.EnumerateFiles(historyRoot, "*" + PostgresHistoryBackupService.BackupSuffix))
            {
                var verify = await PostgresHistoryBackupService.VerifyFileAsync(pg, cancellationToken);
                if (!verify.Ok) historyIssues.AddRange(verify.Problems);
            }
            Add("database.history.integrity", "历史库完整性", historyIssues, okDetail: $"检查 {historyFileCount} 个 SQLite 历史库");
        }
        else
        {
            Add("database.history.integrity", "历史库完整性", [], okDetail: "备份不含历史库目录");
        }

        var migrationIssues = new List<string>();
        var migrationWarnings = new List<string>();
        var configState = await InspectDatabaseAsync(
            "config", "scada.db", configPath,
            path => new ConfigDbContext(new DbContextOptionsBuilder<ConfigDbContext>()
                .UseSqlite($"Data Source={path};Mode=ReadOnly;Pooling=False").Options),
            cancellationToken);
        CheckMigrationState(configState, required: true, migrationIssues, migrationWarnings);
        if (File.Exists(runtimePath))
        {
            var runtimeState = await InspectDatabaseAsync(
                "runtime", "runtime.db", runtimePath,
                path => new RuntimeDbContext(new DbContextOptionsBuilder<RuntimeDbContext>()
                    .UseSqlite($"Data Source={path};Mode=ReadOnly;Pooling=False").Options),
                cancellationToken);
            CheckMigrationState(runtimeState, required: false, migrationIssues, migrationWarnings);
        }
        if (Directory.Exists(historyRoot))
        {
            foreach (var file in Directory.EnumerateFiles(historyRoot, "*.db", SearchOption.TopDirectoryOnly))
            {
                var state = await InspectDatabaseAsync(
                    "history:" + Path.GetFileName(file), "history/" + Path.GetFileName(file), file,
                    path => new HistoryDbContext(new DbContextOptionsBuilder<HistoryDbContext>()
                        .UseSqlite($"Data Source={path};Mode=ReadOnly;Pooling=False").Options),
                    cancellationToken);
                CheckMigrationState(state, required: false, migrationIssues, migrationWarnings);
            }
        }
        Add("migrations.current", "数据库迁移完成", migrationIssues, migrationWarnings, "所有已版本化数据库均已到当前迁移");

        var countIssues = new List<string>();
        var (devices, tags, rules) = await CountConfigurationAsync(configPath, cancellationToken);
        if (devices != manifest.Devices) countIssues.Add($"设备数 {devices} ≠ 清单 {manifest.Devices}");
        if (tags != manifest.Tags) countIssues.Add($"测点数 {tags} ≠ 清单 {manifest.Tags}");
        if (rules != manifest.AlarmRules) countIssues.Add($"报警规则数 {rules} ≠ 清单 {manifest.AlarmRules}");
        if (manifest.Counts is not null)
            await VerifyContentCountsAsync(configPath, manifest.Counts, countIssues, cancellationToken);
        Add("content.counts", "内容数量一致", countIssues,
            okDetail: $"设备 {devices}，测点 {tags}，报警规则 {rules}");

        var relations = await CheckRelationsAsync(configPath, cancellationToken);
        Add("relations.key", "关键关系完整", relations.GeneralErrors, relations.Warnings,
            "外键与跨表引用检查通过");
        Add("hmi.pages", "HMI 页面与布局", relations.HmiErrors, relations.HmiWarnings,
            $"画面 {relations.Screens}（已发布 {relations.PublishedScreens}），布局 {relations.Layouts}（已发布 {relations.PublishedLayouts}）");
        Add("alarm.rules", "报警规则", relations.AlarmErrors, okDetail: $"规则 {relations.AlarmRuleCount} 条，引用有效");
        Add("recipes.versions", "配方与版本", relations.RecipeErrors, okDetail: $"配方 {relations.RecipeCount} 个，版本关系有效");
        Add("permissions.assignments", "用户、角色与区域权限", relations.PermissionErrors, relations.PermissionWarnings,
            $"用户 {relations.Users}，角色 {relations.Roles}，角色分配 {relations.Assignments}");

        var ok = errors.Count == 0 && checks.All(x => x.Ok);
        return new RestoreHealthCheck(
            ok,
            DateTimeOffset.UtcNow,
            Environment.TickCount64 - started,
            checks,
            warnings.Distinct(StringComparer.Ordinal).ToArray(),
            errors.Distinct(StringComparer.Ordinal).ToArray());
    }

    private static void CheckMigrationState(
        BackupDatabaseVersion state, bool required, List<string> errors, List<string> warnings)
    {
        if (!state.Present)
        {
            if (required) errors.Add($"{state.Database} 数据库缺失");
            return;
        }
        if (!string.IsNullOrWhiteSpace(state.Error))
        {
            errors.Add($"{state.Database} 无法读取：{state.Error}");
            return;
        }
        if (!state.HasMigrationHistory)
        {
            if (required) errors.Add($"{state.Database} 缺少迁移记录");
            else warnings.Add($"{state.Database}（{state.File}）没有迁移记录，按未版本化数据处理");
            return;
        }
        if (state.UnknownMigrations.Count > 0)
            errors.Add($"{state.Database} 含未知迁移：{state.UnknownMigrations[^1]}");
        if (state.PendingMigrations.Count > 0)
            errors.Add($"{state.Database} 仍有待应用迁移：{state.PendingMigrations[0]}");
    }

    private async Task<RestoreHealthCheck> MergeExternalHealthAsync(
        RestoreHealthCheck current, string targetRoot,
        Func<string, CancellationToken, Task<RestoreHealthCheck>> healthCheck,
        CancellationToken cancellationToken)
    {
        var external = await healthCheck(targetRoot, cancellationToken);
        return new RestoreHealthCheck(
            current.Ok && external.Ok,
            DateTimeOffset.UtcNow,
            current.DurationMs + external.DurationMs,
            current.Checks.Concat(external.Checks).ToArray(),
            current.Warnings.Concat(external.Warnings).Distinct(StringComparer.Ordinal).ToArray(),
            current.Errors.Concat(external.Errors).Distinct(StringComparer.Ordinal).ToArray());
    }

    private static void CheckSqliteIntegrity(string path, string label, List<string> errors)
    {
        if (!File.Exists(path))
        {
            errors.Add($"{label}不存在：{path}");
            return;
        }
        try
        {
            var result = QuickCheck(path);
            if (!string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase))
                errors.Add($"{label}完整性检查失败：{result}");
        }
        catch (Exception ex) when (ex is SqliteException or IOException)
        {
            errors.Add($"{label}完整性检查异常：{ex.Message}");
        }
    }

    private static async Task<RelationCheckResult> CheckRelationsAsync(string configDb, CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        var hmiErrors = new List<string>();
        var alarmErrors = new List<string>();
        var recipeErrors = new List<string>();
        var permissionErrors = new List<string>();
        var generalErrors = new List<string>();
        var hmiWarnings = new List<string>();
        var permissionWarnings = new List<string>();
        var warnings = new List<string>();

        using var conn = new SqliteConnection($"Data Source={configDb};Mode=ReadOnly;Pooling=False");
        conn.Open();

        var fk = CountWhere(conn, "PRAGMA foreign_key_check", null, out var fkError);
        if (fkError is not null) generalErrors.Add("外键检查失败：" + fkError);
        else if (fk > 0) generalErrors.Add($"存在 {fk} 条外键约束冲突");

        var alarmOrphans = OrphanCount(conn, "AlarmRule", "TagId", "Tag", "报警规则引用不存在的测点", alarmErrors);
        if (alarmOrphans >= 0) { /* detail kept in errors */ }
        _ = OrphanCount(conn, "Recipe", "TemplateId", "RecipeTemplate", "配方引用不存在的模板", recipeErrors);
        _ = OrphanCount(conn, "RecipeVersion", "RecipeId", "Recipe", "配方版本引用不存在的配方", recipeErrors);
        _ = OrphanCount(conn, "ProcessScreenVersion", "ScreenId", "ProcessScreen", "画面版本引用不存在的画面", hmiErrors);
        _ = OrphanCount(conn, "HmiLibraryVersion", "ItemId", "HmiLibrary", "图库版本引用不存在的图库项", hmiErrors);
        _ = OrphanCount(conn, "HmiLayoutVersion", "LayoutId", "HmiLayout", "布局版本引用不存在的布局", hmiErrors);
        _ = OrphanCount(conn, "DeviceAcquisitionPath", "DeviceId", "Device", "采集备路径引用不存在的设备", generalErrors);
        _ = OrphanCount(conn, "UserRoleAssignment", "UserId", "User", "角色分配引用不存在的用户", permissionErrors);
        _ = OrphanCount(conn, "UserRoleAssignment", "RoleId", "AccessRole", "角色分配引用不存在的角色", permissionErrors);

        if (ColumnExists(conn, "UserRoleAssignment", "AreaId"))
        {
            var areaOrphans = CountWhere(conn,
                "SELECT COUNT(*) FROM UserRoleAssignment WHERE AreaId IS NOT NULL AND AreaId NOT IN (SELECT Id FROM Area)",
                null, out var areaError);
            if (areaError is not null) permissionErrors.Add("区域授权检查失败：" + areaError);
            else if (areaOrphans > 0) permissionErrors.Add($"有 {areaOrphans} 条角色分配引用不存在的区域");
        }
        if (ColumnExists(conn, "ProcessScreen", "FolderId"))
        {
            var folderOrphans = CountWhere(conn,
                "SELECT COUNT(*) FROM ProcessScreen WHERE FolderId IS NOT NULL AND FolderId NOT IN (SELECT Id FROM ProcessScreenFolder)",
                null, out var folderError);
            if (folderError is not null) hmiErrors.Add("画面文件夹检查失败：" + folderError);
            else if (folderOrphans > 0) hmiErrors.Add($"有 {folderOrphans} 个画面引用不存在的文件夹");
        }
        if (ColumnExists(conn, "ProcessScreenFolder", "ParentId"))
        {
            var parentOrphans = CountWhere(conn,
                "SELECT COUNT(*) FROM ProcessScreenFolder WHERE ParentId IS NOT NULL AND ParentId NOT IN (SELECT Id FROM ProcessScreenFolder)",
                null, out var parentError);
            if (parentError is not null) hmiErrors.Add("画面文件夹层级检查失败：" + parentError);
            else if (parentOrphans > 0) hmiErrors.Add($"有 {parentOrphans} 个画面文件夹引用不存在的父文件夹");
        }

        var screens = TableCount(conn, "ProcessScreen");
        var publishedScreens = ColumnExists(conn, "ProcessScreen", "PublishedRevision")
            ? (int)CountWhere(conn, "SELECT COUNT(*) FROM ProcessScreen WHERE PublishedRevision IS NOT NULL OR PublishedJson IS NOT NULL", null, out _)
            : 0;
        var layouts = TableCount(conn, "HmiLayout");
        var publishedLayouts = ColumnExists(conn, "HmiLayout", "PublishedRevision")
            ? (int)CountWhere(conn, "SELECT COUNT(*) FROM HmiLayout WHERE PublishedRevision IS NOT NULL OR PublishedJson IS NOT NULL", null, out _)
            : 0;
        var users = TableCount(conn, "User");
        var roles = TableCount(conn, "AccessRole");
        var assignments = TableCount(conn, "UserRoleAssignment");
        if (screens > 0 && publishedScreens == 0) hmiWarnings.Add($"{screens} 个画面没有任何已发布版本");
        if (layouts > 0 && publishedLayouts == 0) hmiWarnings.Add($"{layouts} 个运行布局没有任何已发布版本");
        if (users == 0) permissionWarnings.Add("没有任何用户，无法登录");
        warnings.AddRange(hmiWarnings);
        warnings.AddRange(permissionWarnings);

        return new RelationCheckResult(
            hmiErrors, alarmErrors, recipeErrors, permissionErrors, generalErrors,
            hmiWarnings, permissionWarnings, warnings,
            screens, publishedScreens, layouts, publishedLayouts, users, roles, assignments,
            TableCount(conn, "AlarmRule"), TableCount(conn, "Recipe"));
    }

    private static int OrphanCount(SqliteConnection conn, string table, string column, string parentTable,
        string message, List<string> errors)
    {
        if (!TableExists(conn, table) || !TableExists(conn, parentTable) || !ColumnExists(conn, table, column))
            return -1;
        var count = CountWhere(conn,
            $"SELECT COUNT(*) FROM \"{table}\" WHERE \"{column}\" IS NOT NULL AND \"{column}\" NOT IN (SELECT \"Id\" FROM \"{parentTable}\")",
            null, out var error);
        if (error is not null) errors.Add(message + "检查失败：" + error);
        else if (count > 0) errors.Add($"{message}：{count} 条");
        return (int)count;
    }

    private static int TableCount(SqliteConnection conn, string table)
    {
        if (!TableExists(conn, table)) return 0;
        return (int)CountWhere(conn, $"SELECT COUNT(*) FROM \"{table}\"", null, out _);
    }

    private static long CountWhere(SqliteConnection conn, string sql, (string Name, object Value)? parameter, out string? error)
    {
        error = null;
        try
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            if (parameter is { } p) cmd.Parameters.AddWithValue(p.Name, p.Value);
            var value = cmd.ExecuteScalar();
            return value is null or DBNull ? 0 : Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (SqliteException ex)
        {
            error = ex.Message;
            return 0;
        }
    }

    private static bool TableExists(SqliteConnection conn, string table)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name=$name";
        cmd.Parameters.AddWithValue("$name", table);
        return cmd.ExecuteScalar() is not null;
    }

    private static bool ColumnExists(SqliteConnection conn, string table, string column)
    {
        if (!TableExists(conn, table)) return false;
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"PRAGMA table_info(\"{table}\")";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static async Task<BackupContentCounts> QueryContentCountsForHealthAsync(
        string configDb, CancellationToken cancellationToken)
    {
        var options = new DbContextOptionsBuilder<ConfigDbContext>()
            .UseSqlite($"Data Source={configDb};Mode=ReadOnly;Pooling=False").Options;
        await using var db = new ConfigDbContext(options);
        return await QueryContentCountsAsync(db, cancellationToken);
    }

    private static async Task WriteRestoreReportFileAsync(
        string path, RestoreReport report, CancellationToken cancellationToken)
    {
        var full = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(full);
        if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
        var temp = full + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(report, Json), cancellationToken);
            File.Move(temp, full, true);
        }
        finally
        {
            if (File.Exists(temp)) try { File.Delete(temp); } catch { }
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private sealed record RestoreEnvironmentCheck(
        IReadOnlyList<string> Errors,
        IReadOnlyList<string> Warnings,
        int Devices,
        int Tags,
        int AlarmRules,
        int HmiPages,
        int Recipes,
        int Users,
        int Screens,
        int PublishedScreens,
        int Layouts,
        int PublishedLayouts);

    private sealed record RelationCheckResult(
        IReadOnlyList<string> HmiErrors,
        IReadOnlyList<string> AlarmErrors,
        IReadOnlyList<string> RecipeErrors,
        IReadOnlyList<string> PermissionErrors,
        IReadOnlyList<string> GeneralErrors,
        IReadOnlyList<string> HmiWarnings,
        IReadOnlyList<string> PermissionWarnings,
        IReadOnlyList<string> Warnings,
        int Screens,
        int PublishedScreens,
        int Layouts,
        int PublishedLayouts,
        int Users,
        int Roles,
        int Assignments,
        int AlarmRuleCount,
        int RecipeCount)
    {
        public IReadOnlyList<string> Errors =>
            HmiErrors.Concat(AlarmErrors).Concat(RecipeErrors).Concat(PermissionErrors).Concat(GeneralErrors).ToArray();
    }

    private sealed class RestoreStepTracker(ILogger logger, IProgress<RestoreProgress>? progress)
    {
        private readonly List<StepState> _states = BackupRestoreStepCatalog.Steps
            .Select(x => new StepState(x.Order, x.Key, x.Title))
            .ToList();
        private int _activeOrder;

        public void Begin(int order, string detail)
        {
            var state = Find(order);
            state.Status = "running";
            state.Detail = detail;
            state.StartedAt = DateTimeOffset.UtcNow;
            state.StartedTicks = Environment.TickCount64;
            _activeOrder = order;
            Report(state, "running", detail);
            logger.LogInformation("恢复步骤 {Order}/{Total} 开始：{Title} - {Detail}", order, _states.Count, state.Title, detail);
        }

        public void Complete(int order, string detail)
        {
            var state = Find(order);
            if (state.StartedAt is null)
            {
                state.StartedAt = DateTimeOffset.UtcNow;
                state.StartedTicks = Environment.TickCount64;
            }
            state.Status = "succeeded";
            state.Detail = detail;
            state.CompletedAt = DateTimeOffset.UtcNow;
            state.DurationMs = Math.Max(0, Environment.TickCount64 - state.StartedTicks);
            if (_activeOrder == order) _activeOrder = 0;
            Report(state, "succeeded", detail);
            logger.LogInformation("恢复步骤 {Order}/{Total} 完成：{Title} - {Detail}", order, _states.Count, state.Title, detail);
        }

        public void Skip(int order, string detail)
        {
            var state = Find(order);
            state.Status = "skipped";
            state.Detail = detail;
            state.CompletedAt = DateTimeOffset.UtcNow;
            if (_activeOrder == order) _activeOrder = 0;
            Report(state, "skipped", detail);
            logger.LogInformation("恢复步骤 {Order}/{Total} 跳过：{Title} - {Detail}", order, _states.Count, state.Title, detail);
        }

        public void FailActive(string detail)
        {
            if (_activeOrder is < 1 or > 12) return;
            var state = Find(_activeOrder);
            if (state.Status != "running") return;
            state.Status = "failed";
            state.Detail = detail;
            state.CompletedAt = DateTimeOffset.UtcNow;
            state.DurationMs = Math.Max(0, Environment.TickCount64 - state.StartedTicks);
            try { Report(state, "failed", detail); }
            catch { /* 进度回调本身可能用于故障注入；失败处理阶段不能再让回调阻断回滚。 */ }
            logger.LogError("恢复步骤 {Order}/{Total} 失败：{Title} - {Detail}", state.Order, _states.Count, state.Title, detail);
            _activeOrder = 0;
        }

        public IReadOnlyList<RestoreStep> Snapshot() =>
            _states.Select(x => new RestoreStep(
                x.Order, x.Key, x.Title, x.Status, x.Detail, x.StartedAt, x.CompletedAt, x.DurationMs)).ToArray();

        private StepState Find(int order) => _states.Single(x => x.Order == order);

        private void Report(StepState state, string status, string detail)
        {
            progress?.Report(new RestoreProgress(
                state.Order, _states.Count, state.Key, state.Title, status, detail, DateTimeOffset.UtcNow));
        }

        private sealed class StepState(int order, string key, string title)
        {
            public int Order { get; } = order;
            public string Key { get; } = key;
            public string Title { get; } = title;
            public string Status { get; set; } = "pending";
            public string Detail { get; set; } = "";
            public DateTimeOffset? StartedAt { get; set; }
            public DateTimeOffset? CompletedAt { get; set; }
            public long StartedTicks { get; set; }
            public long DurationMs { get; set; }
        }
    }
}
