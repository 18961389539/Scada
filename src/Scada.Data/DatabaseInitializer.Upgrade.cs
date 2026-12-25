using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging;
using Scada.Core.Observability;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Data.Infrastructure;

namespace Scada.Data;

/// <summary>
/// 现场升级保障约定：升级前备份含已提交 WAL 页，故升级窗口内已提交数据 RPO 为 0；
/// 自动恢复/重启目标 RTO 为 15 分钟（其中自动回滚目标 5 分钟）。
/// </summary>
public static class DatabaseUpgradeContract
{
    public const int RpoSeconds = 0;
    public const int RtoSeconds = 900;
    public const int AutoRollbackTargetSeconds = 300;
    public const int MigrationLockTimeoutSeconds = 120;
}

public static class UpgradeStatuses
{
    public const string Planned = "planned";
    public const string Migrating = "migrating";
    public const string RollingBack = "rolling_back";
    public const string RolledBack = "rolled_back";
    public const string RollbackFailed = "rollback_failed";
    public const string Completed = "completed";
    public const string Recovered = "recovered";
}

public sealed class DatabaseUpgradePlanEntry
{
    public string Database { get; set; } = "";
    public string Path { get; set; } = "";
    public bool ExistedBefore { get; set; }
    public int PendingCount { get; set; }
    public List<string> PendingMigrations { get; set; } = [];
}

public sealed class DatabaseUpgradeBackupEntry
{
    public string Database { get; set; } = "";
    public string SourcePath { get; set; } = "";
    public string BackupPath { get; set; } = "";
    public long Bytes { get; set; }
    public string Sha256 { get; set; } = "";
    public int PendingCount { get; set; }
    public bool Verified { get; set; }
    public long CreatedTs { get; set; }
}

public sealed class DatabaseUpgradeLogEvent
{
    public long Ts { get; set; }
    public string Stage { get; set; } = "";
    public bool Ok { get; set; } = true;
    public string Message { get; set; } = "";
}

public sealed class DatabaseUpgradeMigrationTiming
{
    public string Database { get; set; } = "";
    public string MigrationId { get; set; } = "";
    public double DurationMs { get; set; }
    public long AppliedTs { get; set; }
}

public sealed class DatabaseUpgradeJournal
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public DateTimeOffset StartedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? CompletedAt { get; set; }
    public string Status { get; set; } = UpgradeStatuses.Planned;
    public string? Error { get; set; }
    public int RpoSeconds { get; set; } = DatabaseUpgradeContract.RpoSeconds;
    public int RtoSeconds { get; set; } = DatabaseUpgradeContract.RtoSeconds;
    public int AutoRollbackTargetSeconds { get; set; } = DatabaseUpgradeContract.AutoRollbackTargetSeconds;
    public List<DatabaseUpgradePlanEntry> Plan { get; set; } = [];
    public List<DatabaseUpgradeBackupEntry> Backups { get; set; } = [];
    public List<DatabaseUpgradeLogEvent> Events { get; set; } = [];
    public List<DatabaseUpgradeMigrationTiming> MigrationTimings { get; set; } = [];
}

internal sealed class DatabaseUpgradeProcessInterruptedException(string message) : Exception(message);

internal sealed record AppliedMigrationTiming(
    string Database,
    string MigrationId,
    double DurationMs,
    DateTimeOffset AppliedAt);

public static partial class DatabaseInitializer
{
    private static readonly JsonSerializerOptions UpgradeJson = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly AsyncLocal<Action<string>?> BeforeMigrationHook = new();
    private static readonly AsyncLocal<Action<string, string>?> AfterMigrationStepHook = new();
    /// <summary>仅测试注入升级失败点（runtime/config）；生产不设置。</summary>
    internal static Action<string>? BeforeMigrationForTest
    {
        get => BeforeMigrationHook.Value;
        set => BeforeMigrationHook.Value = value;
    }
    /// <summary>仅测试注入单条迁移完成后的进程中断；生产不设置。</summary>
    internal static Action<string, string>? AfterMigrationStepForTest
    {
        get => AfterMigrationStepHook.Value;
        set => AfterMigrationStepHook.Value = value;
    }

    private static string ResolveBackupRoot(InitContext ctx)
    {
        if (!string.IsNullOrWhiteSpace(ctx.Settings.BackupRoot)) return Path.GetFullPath(ctx.Settings.BackupRoot);
        return Path.Combine(Path.GetDirectoryName(Path.GetFullPath(ctx.ConfigPath))!, "backups");
    }

    private static string JournalPath(InitContext ctx) => Path.Combine(ResolveBackupRoot(ctx), "upgrade-journal.json");

    private static void AddEvent(DatabaseUpgradeJournal journal, string stage, string message, bool ok = true) =>
        journal.Events.Add(new DatabaseUpgradeLogEvent
        {
            Ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), Stage = stage, Ok = ok, Message = message
        });

    private static async Task<DatabaseUpgradeJournal> BeginUpgradeAsync(InitContext ctx)
    {
        var configPath = Path.GetFullPath(ctx.ConfigPath);
        var runtimePath = Path.GetFullPath(DataServiceCollectionExtensions.ResolveRuntimePath(ctx.Settings));
        var configExisted = File.Exists(configPath) && new FileInfo(configPath).Length > 0;
        var runtimeExisted = File.Exists(runtimePath) && new FileInfo(runtimePath).Length > 0;

        List<string> configPending;
        await using (var config = new ConfigDbContext(new DbContextOptionsBuilder<ConfigDbContext>()
            .UseSqlite(DataServiceCollectionExtensions.ConfigConnectionString(ctx.Settings, pooling: false))
            .Options))
        {
            configPending = (await config.Database.GetPendingMigrationsAsync(ctx.Ct)).ToList();
        }
        await using var runtime = await ctx.RuntimeFactory.CreateDbContextAsync(ctx.Ct);
        var runtimePending = (await runtime.Database.GetPendingMigrationsAsync(ctx.Ct)).ToList();

        var journal = new DatabaseUpgradeJournal();
        journal.Plan.Add(new DatabaseUpgradePlanEntry
        {
            Database = "runtime", Path = runtimePath, ExistedBefore = runtimeExisted,
            PendingCount = runtimePending.Count, PendingMigrations = runtimePending
        });
        journal.Plan.Add(new DatabaseUpgradePlanEntry
        {
            Database = "config", Path = configPath, ExistedBefore = configExisted,
            PendingCount = configPending.Count, PendingMigrations = configPending
        });
        if (!string.IsNullOrWhiteSpace(ctx.Settings.HistoryRoot) && Directory.Exists(ctx.Settings.HistoryRoot))
        {
            foreach (var path in Directory.EnumerateFiles(ctx.Settings.HistoryRoot, "*.db").Order(StringComparer.Ordinal))
            {
                var name = Path.GetFileName(path);
                if (!name.StartsWith("raw_", StringComparison.OrdinalIgnoreCase)
                    && !name.StartsWith("agg_", StringComparison.OrdinalIgnoreCase)) continue;
                var pending = new List<string>();
                try
                {
                    await using var history = new HistoryDbContext(new DbContextOptionsBuilder<HistoryDbContext>()
                        .UseSqlite($"Data Source={path};Mode=ReadOnly;Pooling=False").Options);
                    pending = (await history.Database.GetPendingMigrationsAsync(ctx.Ct)).ToList();
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    ctx.Logger?.LogDebug(ex, "生成历史库迁移计划失败，将由历史库打开时按文件处理：{Path}", path);
                }
                journal.Plan.Add(new DatabaseUpgradePlanEntry
                {
                    Database = "history:" + name, Path = Path.GetFullPath(path), ExistedBefore = true,
                    PendingCount = pending.Count, PendingMigrations = pending
                });
            }
        }
        AddEvent(journal, "plan", $"生成迁移计划：运行库 {runtimePending.Count} 条、配置库 {configPending.Count} 条，RPO={journal.RpoSeconds}s / RTO={journal.RtoSeconds}s");
        if (runtimePending.Count == 0 && configPending.Count == 0)
        {
            // 没有待升级的运行库/配置库时不覆盖上一次升级日志，也不写“升级完成”操作日志，避免每次正常启动制造噪声。
            journal.Status = UpgradeStatuses.Completed;
            journal.CompletedAt = DateTimeOffset.UtcNow;
            return journal;
        }
        await SaveJournalAsync(ctx, journal, archive: false);
        ctx.Logger?.LogInformation("数据库升级计划 {UpgradeId}：运行库 {RuntimeCount} 条、配置库 {ConfigCount} 条，已写入 {Journal}",
            journal.Id, runtimePending.Count, configPending.Count, JournalPath(ctx));
        return journal;
    }

    private static async Task RecordBackupAsync(InitContext ctx, DatabaseUpgradeJournal journal, string database, string sourcePath,
        string? backupPath, int pendingCount)
    {
        if (string.IsNullOrWhiteSpace(backupPath)) return;
        var info = new FileInfo(backupPath);
        journal.Backups.Add(new DatabaseUpgradeBackupEntry
        {
            Database = database, SourcePath = Path.GetFullPath(sourcePath), BackupPath = Path.GetFullPath(backupPath),
            Bytes = info.Length, Sha256 = Sha256File(backupPath), PendingCount = pendingCount, Verified = true,
            CreatedTs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        });
        AddEvent(journal, "backup", $"{database} 已备份并完成 integrity_check：{Path.GetFileName(backupPath)}（{info.Length} 字节）");
        await SaveJournalAsync(ctx, journal, archive: false);
    }

    private static async Task RecordStageAsync(InitContext ctx, DatabaseUpgradeJournal journal, string stage, string message)
    {
        if (journal.Status == UpgradeStatuses.Planned) journal.Status = UpgradeStatuses.Migrating;
        AddEvent(journal, stage, message);
        await SaveJournalAsync(ctx, journal, archive: false);
    }

    private static async Task CompleteUpgradeAsync(InitContext ctx, DatabaseUpgradeJournal journal)
    {
        var upgradeEntries = journal.Plan.Where(x => x.Database is "runtime" or "config").ToList();
        if (upgradeEntries.Sum(x => x.PendingCount) == 0) return;
        journal.Status = UpgradeStatuses.Completed;
        journal.CompletedAt = DateTimeOffset.UtcNow;
        AddEvent(journal, "completed", "全部数据库迁移完成，升级前副本保留在备份目录");
        await SaveJournalAsync(ctx, journal, archive: true);
        if (upgradeEntries.Any(x => x.ExistedBefore))
            await TryWriteOperationLogAsync(ctx, journal.Id, "数据库升级完成",
                $"升级 {journal.Id} 完成：{upgradeEntries.Sum(x => x.PendingCount)} 个待应用迁移，备份 {journal.Backups.Count} 份；RPO={journal.RpoSeconds}s，RTO 目标={journal.RtoSeconds}s",
                "成功");
    }

    private static async Task<bool> RollbackUpgradeAsync(InitContext ctx, DatabaseUpgradeJournal journal, Exception failure)
    {
        journal.Status = UpgradeStatuses.RollingBack;
        journal.Error = failure.Message;
        AddEvent(journal, "failed", "迁移失败：" + failure.Message, ok: false);
        await SaveJournalAsync(ctx, journal, archive: false);
        var allRestored = true;
        foreach (var backup in journal.Backups.AsEnumerable().Reverse())
        {
            try
            {
                RestoreBackupFile(backup.BackupPath, backup.SourcePath);
                AddEvent(journal, "restored", $"{backup.Database} 已自动恢复到升级前副本 {Path.GetFileName(backup.BackupPath)}");
            }
            catch (Exception restoreError)
            {
                allRestored = false;
                AddEvent(journal, "restore-failed", $"{backup.Database} 自动恢复失败：{restoreError.Message}", ok: false);
                ctx.Logger?.LogError(restoreError, "数据库升级失败后恢复 {Database} 失败，请使用 {Backup} 手工恢复", backup.Database, backup.BackupPath);
            }
        }
        journal.Status = allRestored ? UpgradeStatuses.RolledBack : UpgradeStatuses.RollbackFailed;
        journal.CompletedAt = DateTimeOffset.UtcNow;
        AddEvent(journal, allRestored ? "rolled-back" : "rollback-failed",
            allRestored ? "迁移失败，所有已备份数据库已恢复到升级前状态" : "迁移失败且部分数据库未能自动恢复，请立即人工处理", ok: allRestored);
        await SaveJournalAsync(ctx, journal, archive: true);
        await TryWriteOperationLogAsync(ctx, journal.Id, "数据库升级失败并自动恢复",
            journal.Error + "；" + (allRestored ? "已恢复升级前数据库" : "自动恢复未全部成功，请人工处理"), allRestored ? "已恢复" : "恢复失败");
        return allRestored;
    }

    private static async Task RecoverInterruptedUpgradeAsync(InitContext ctx)
    {
        var path = JournalPath(ctx);
        if (!File.Exists(path)) return;
        DatabaseUpgradeJournal? journal;
        try
        {
            journal = JsonSerializer.Deserialize<DatabaseUpgradeJournal>(await File.ReadAllTextAsync(path, ctx.Ct), UpgradeJson);
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            var corrupt = path + ".corrupt-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture);
            try { File.Move(path, corrupt, overwrite: true); } catch { }
            ctx.Logger?.LogWarning(ex, "升级日志损坏，已移至 {Path}，将重新生成升级计划", corrupt);
            return;
        }
        if (journal is null || journal.Status is UpgradeStatuses.Completed or UpgradeStatuses.RolledBack or UpgradeStatuses.Recovered) return;
        ctx.Logger?.LogWarning("检测到上次升级中断（{Status}），开始恢复升级前数据库副本", journal.Status);
        foreach (var backup in journal.Backups.AsEnumerable().Reverse())
        {
            RestoreBackupFile(backup.BackupPath, backup.SourcePath);
            AddEvent(journal, "recovered", $"{backup.Database} 已从升级前副本恢复（中断恢复）");
        }
        journal.Status = UpgradeStatuses.Recovered;
        journal.CompletedAt = DateTimeOffset.UtcNow;
        AddEvent(journal, "recovered-complete", "上次升级中断已恢复，继续执行本次启动升级");
        await SaveJournalAsync(ctx, journal, archive: true);
    }

    private static async Task SaveJournalAsync(InitContext ctx, DatabaseUpgradeJournal journal, bool archive)
    {
        var root = ResolveBackupRoot(ctx);
        Directory.CreateDirectory(root);
        var path = JournalPath(ctx);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(journal, UpgradeJson), ctx.Ct);
        File.Move(temp, path, overwrite: true);
        if (!archive) return;
        var logs = Path.Combine(root, "upgrade-logs");
        Directory.CreateDirectory(logs);
        var archived = Path.Combine(logs,
            $"upgrade-{journal.StartedAt.UtcDateTime:yyyyMMdd-HHmmss}-{journal.Id[..Math.Min(8, journal.Id.Length)]}.json");
        await File.WriteAllTextAsync(archived, JsonSerializer.Serialize(journal, UpgradeJson), ctx.Ct);
    }

    private static async Task TryWriteOperationLogAsync(InitContext ctx, string upgradeId, string action, string result, string outcome)
    {
        try
        {
            await using var runtime = await ctx.RuntimeFactory.CreateDbContextAsync(ctx.Ct);
            runtime.OperationLogs.Add(new OperationLog
            {
                UserName = "system",
                Ts = ScadaTime.NowMs(),
                Action = action,
                Result = result.Length > 1000 ? result[..1000] : result,
                TargetType = "DatabaseUpgrade",
                TargetId = upgradeId,
                Details = JsonSerializer.Serialize(new { status = outcome, rpoSeconds = DatabaseUpgradeContract.RpoSeconds, rtoSeconds = DatabaseUpgradeContract.RtoSeconds })
            });
            await runtime.SaveChangesAsync(ctx.Ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ctx.Logger?.LogWarning(ex, "数据库升级操作日志写入运行库失败，升级日志文件仍已保留");
        }
    }

    private static async Task RecordMigrationTimingAsync(
        InitContext ctx, DatabaseUpgradeJournal journal, AppliedMigrationTiming timing)
    {
        if (journal.Status == UpgradeStatuses.Planned) journal.Status = UpgradeStatuses.Migrating;
        journal.MigrationTimings.Add(new DatabaseUpgradeMigrationTiming
        {
            Database = timing.Database,
            MigrationId = timing.MigrationId,
            DurationMs = timing.DurationMs,
            AppliedTs = timing.AppliedAt.ToUnixTimeMilliseconds()
        });
        AddEvent(journal, "migration-applied",
            $"{timing.Database} {timing.MigrationId} 应用完成，耗时 {timing.DurationMs:0.0} ms");
        await SaveJournalAsync(ctx, journal, archive: false);
    }

    /// <summary>
    /// 逐条应用待执行迁移并记录每条耗时：把繁琐的多步升级拆成每条迁移一个事务边界，
    /// 同时让 DatabaseMetrics、upgrade journal 与 MigrationTelemetry 都能定位到具体迁移。
    /// </summary>
    internal static async Task<IReadOnlyList<AppliedMigrationTiming>> ApplyPendingMigrationsWithTimingAsync<TContext>(
        TContext db,
        string database,
        IReadOnlyList<string> pending,
        Func<AppliedMigrationTiming, Task>? onApplied,
        CancellationToken cancellationToken)
        where TContext : DbContext
    {
        if (pending.Count == 0) return [];
        var migrator = db.GetService<IMigrator>();
        var timings = new List<AppliedMigrationTiming>(pending.Count);
        foreach (var migrationId in pending)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var started = Stopwatch.GetTimestamp();
            try
            {
                await migrator.MigrateAsync(migrationId, cancellationToken);
            }
            catch
            {
                DatabaseMetrics.Record(DatabaseMetrics.MigrationApply, false,
                    Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                throw;
            }

            var timing = new AppliedMigrationTiming(
                database,
                migrationId,
                Stopwatch.GetElapsedTime(started).TotalMilliseconds,
                DateTimeOffset.UtcNow);
            DatabaseMetrics.Record(DatabaseMetrics.MigrationApply, true, timing.DurationMs);
            timings.Add(timing);
            if (onApplied is not null) await onApplied(timing);
            AfterMigrationStepForTest?.Invoke(database, migrationId);
        }
        return timings;
    }

    internal static IReadOnlyList<AppliedMigrationTiming> ApplyPendingMigrationsWithTiming<TContext>(
        TContext db,
        string database,
        IReadOnlyList<string> pending,
        CancellationToken cancellationToken)
        where TContext : DbContext
    {
        if (pending.Count == 0) return [];
        var migrator = db.GetService<IMigrator>();
        var timings = new List<AppliedMigrationTiming>(pending.Count);
        foreach (var migrationId in pending)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var started = Stopwatch.GetTimestamp();
            try
            {
                migrator.Migrate(migrationId);
            }
            catch
            {
                DatabaseMetrics.Record(DatabaseMetrics.MigrationApply, false,
                    Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                throw;
            }
            var timing = new AppliedMigrationTiming(
                database,
                migrationId,
                Stopwatch.GetElapsedTime(started).TotalMilliseconds,
                DateTimeOffset.UtcNow);
            DatabaseMetrics.Record(DatabaseMetrics.MigrationApply, true, timing.DurationMs);
            timings.Add(timing);
        }
        return timings;
    }

    internal static MigrationRunTiming BuildMigrationRunTiming(
        string database,
        int pending,
        int total,
        double durationSeconds,
        IReadOnlyList<AppliedMigrationTiming> timings) =>
        new(
            database,
            pending,
            timings.Count,
            total,
            durationSeconds,
            timings.Select(x => new MigrationStepTiming(x.MigrationId, x.DurationMs, x.AppliedAt)).ToArray(),
            DateTimeOffset.UtcNow);

}
