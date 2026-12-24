using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Scada.Core.Options;

namespace Scada.Data;

public static partial class DatabaseInitializer
{
    /// <summary>每个库迁移前备份的保留份数（按库/文件前缀分别计数）。</summary>
    public const int PreMigrationBackupCount = 5;

    /// <summary>
    /// 配置库迁移前把原样库拷一份。SQLite 的单条迁移在事务里，但进程被杀、磁盘写满或后续迁移逻辑
    /// 出错时，现场库仍会停在“迁移到一半”的状态；有了这份拷贝可以整库还原，
    /// 不必从备份策略里反推哪一份对得上当前版本。
    /// </summary>
    /// <returns>备份文件路径；没有待应用迁移、或配置库尚不存在时返回 null。</returns>
    public static string? BackupBeforeMigration(
        ConfigDbContext db,
        ScadaSettings settings,
        string configPath,
        IReadOnlyList<string> pending,
        ILogger? logger)
    {
        if (pending.Count == 0 || !File.Exists(configPath) || new FileInfo(configPath).Length == 0) return null;

        // WAL 里可能还有未回写的数据：先 checkpoint 再拷，备份才是完整的。
        try
        {
            db.Database.ExecuteSqlRaw("PRAGMA wal_checkpoint(TRUNCATE);");
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "迁移前 WAL checkpoint 失败，改为直接拷贝主库文件");
        }

        return CopyBeforeMigration(configPath, settings, "config", "配置库", pending.Count, logger,
            fallbackDirectory: Path.Combine(Path.GetDirectoryName(Path.GetFullPath(configPath))!, "backups"));
    }

    /// <summary>
    /// 运行库迁移前备份。运行库承载报警、命令回执与审计，升级失败时同样需要一份可整库还原的副本。
    /// 没有待应用迁移、或运行库尚不存在（新装）时返回 null。
    /// </summary>
    public static string? BackupRuntimeBeforeMigration(
        ScadaSettings settings,
        string runtimePath,
        IReadOnlyList<string> pending,
        ILogger? logger)
    {
        if (pending.Count == 0 || !File.Exists(runtimePath) || new FileInfo(runtimePath).Length == 0) return null;
        return CopyBeforeMigration(runtimePath, settings, "runtime", "运行库", pending.Count, logger,
            fallbackDirectory: Path.Combine(Path.GetDirectoryName(Path.GetFullPath(runtimePath))!, "backups"));
    }

    /// <summary>
    /// 历史库文件迁移前备份。历史库按月分文件（raw_YYYYMM / agg_YYYY），
    /// 每个文件的备份名前缀带上文件名，保留策略互不挤占。
    /// </summary>
    public static string? BackupHistoryBeforeMigration(
        ScadaSettings settings,
        string historyPath,
        IReadOnlyList<string> pending,
        ILogger? logger)
    {
        if (pending.Count == 0 || !File.Exists(historyPath) || new FileInfo(historyPath).Length == 0) return null;
        var name = Path.GetFileNameWithoutExtension(historyPath);
        var historyRoot = string.IsNullOrWhiteSpace(settings.HistoryRoot)
            ? Path.GetDirectoryName(Path.GetFullPath(historyPath))!
            : Path.GetFullPath(settings.HistoryRoot);
        return CopyBeforeMigration(historyPath, settings, $"history-{name}", "历史库", pending.Count, logger,
            fallbackDirectory: Path.Combine(Path.GetDirectoryName(historyRoot)!, "backups"));
    }

    private static string CopyBeforeMigration(
        string sourcePath,
        ScadaSettings settings,
        string label,
        string displayName,
        int pendingCount,
        ILogger? logger,
        string fallbackDirectory)
    {
        var fullSource = Path.GetFullPath(sourcePath);
        var directory = string.IsNullOrWhiteSpace(settings.BackupRoot)
            ? fallbackDirectory
            : Path.GetFullPath(settings.BackupRoot);
        var prefix = $"pre-migrate-{label}";
        string? target = null;
        try
        {
            Directory.CreateDirectory(directory);
            var stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            target = Path.Combine(directory, $"{prefix}-{stamp}.db");
            for (var i = 2; File.Exists(target); i++)
            {
                target = Path.Combine(directory, $"{prefix}-{stamp}-{i}.db");
            }
            // 用 SQLite 在线备份接口而不是 File.Copy：WAL 中已提交但未 checkpoint 的页也会一并复制，
            // 且复制过程拿到一致快照，不会拷到另一个连接正在写一半的库。
            using var source = Open(fullSource, SqliteOpenMode.ReadWrite);
            source.Open();
            using (var busy = source.CreateCommand())
            {
                busy.CommandText = "PRAGMA busy_timeout = 3000;";
                busy.ExecuteNonQuery();
            }
            using (var destination = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = target, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false
            }.ToString()))
            {
                destination.Open();
                source.BackupDatabase(destination);
            }
            // 备份必须可读且通过 SQLite 完整性检查后才能作为升级回滚点使用。
            VerifyBackupFile(target);
        }
        catch (Exception ex)
        {
            try { if (target is not null && File.Exists(target)) File.Delete(target); } catch { }
            // 备份失败就不迁移：带着“没有回滚点”的状态升级，比直接不启动更危险。
            throw new InvalidOperationException($"迁移前备份{displayName}失败，已中止启动：{ex.Message}", ex);
        }

        if (target is null) throw new InvalidOperationException($"迁移前备份{displayName}失败，未生成备份文件");
        Prune(directory, prefix, logger);
        logger?.LogInformation("{Database}待应用迁移 {Count} 条，已备份到 {Path}", displayName, pendingCount, target);
        return target;
    }

    /// <summary>校验一个 SQLite 数据库文件可读且通过完整 integrity_check；失败抛出异常。</summary>
    public static void VerifyBackupFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            throw new InvalidOperationException("备份文件不存在。");
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.GetFullPath(path), Mode = SqliteOpenMode.ReadOnly, Pooling = false
        }.ToString());
        try
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA integrity_check;";
            command.CommandTimeout = 30;
            var result = command.ExecuteScalar()?.ToString();
            if (!string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(result) ? "integrity_check 未返回 ok" : $"integrity_check 失败：{result}");
        }
        catch (Exception ex) when (ex is SqliteException or IOException)
        {
            throw new InvalidOperationException($"integrity_check 失败：{ex.Message}", ex);
        }
    }

    /// <summary>把升级前备份整库还原到原路径；必须先关闭所有连接并清理 WAL/SHM，避免恢复出半旧半新的库。</summary>
    public static void RestoreBackupFile(string backupPath, string targetPath)
    {
        if (!File.Exists(backupPath))
            throw new FileNotFoundException("升级前备份不存在，无法自动恢复", backupPath);
        VerifyBackupFile(backupPath);
        var fullTarget = Path.GetFullPath(targetPath);
        SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "-wal", "-shm", "-journal" })
        {
            var sidecar = fullTarget + suffix;
            try { if (File.Exists(sidecar)) File.Delete(sidecar); } catch (IOException) { }
        }
        File.Copy(backupPath, fullTarget, overwrite: true);
    }

    public static string Sha256File(string path)
    {
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));
    }

    private static SqliteConnection Open(string path, SqliteOpenMode mode) =>
        new(new SqliteConnectionStringBuilder { DataSource = path, Mode = mode, Pooling = false }.ToString());

    private static void Prune(string directory, string prefix, ILogger? logger)
    {
        try
        {
            var stale = new DirectoryInfo(directory)
                .GetFiles($"{prefix}-*.db")
                .OrderByDescending(x => x.LastWriteTimeUtc)
                .Skip(PreMigrationBackupCount)
                .ToArray();
            foreach (var file in stale) file.Delete();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 清理失败不影响本次启动：多留几份备份比启动失败划算。
            logger?.LogWarning(ex, "清理旧的迁移前备份失败：{Directory}", directory);
        }
    }
}
