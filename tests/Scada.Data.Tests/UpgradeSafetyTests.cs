using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Interfaces;
using Scada.Core.Options;
using Scada.Data;

namespace Scada.Data.Tests;

/// <summary>
/// P1-05 现场升级保障：升级前备份完整性、迁移失败自动恢复、进程中断恢复、
/// 数据库锁与 I/O 写失败不破坏原始库，以及升级计划/全过程日志与 RPO/RTO 记录。
/// </summary>
public sealed class UpgradeSafetyTests
{
    [Fact]
    public void BackupIntegrityCheckRejectsCorruptFileAndAcceptsValidBackup()
    {
        using var root = new TempRoot();
        var db = root.Path("valid.db");
        using (var connection = new SqliteConnection($"Data Source={db};Pooling=False"))
        {
            connection.Open();
            TempRoot.Exec(connection, "CREATE TABLE Marker(Value TEXT); INSERT INTO Marker VALUES ('ok');");
        }
        DatabaseInitializer.VerifyBackupFile(db);

        var corrupt = root.Path("corrupt.db");
        File.WriteAllText(corrupt, "not a sqlite database");
        var error = Assert.Throws<InvalidOperationException>(() => DatabaseInitializer.VerifyBackupFile(corrupt));
        Assert.Contains("integrity_check", error.Message);
    }

    [Fact]
    public async Task MigrationFailureRestoresAllDatabasesAndWritesUpgradeJournal()
    {
        using var root = new TempRoot();
        var settings = Settings(root);
        var configPath = settings.ConfigDbPath;
        var runtimePath = settings.RuntimeDbPath;
        await CreateOldConfigAsync(configPath, "old-config");
        await CreateOldRuntimeAsync(runtimePath, "old-runtime");

        using var services = BuildServices(settings);
        DatabaseInitializer.BeforeMigrationForTest = stage =>
        {
            if (stage == "config") throw new InvalidOperationException("simulated config migration failure");
        };
        try
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => DatabaseInitializer.InitializeAsync(services));
            Assert.Contains("simulated config migration failure", error.Message);
        }
        finally { DatabaseInitializer.BeforeMigrationForTest = null; }

        await AssertMarkerAsync(configPath, "Area", "old-config");
        await AssertMarkerAsync(runtimePath, "LocalControlCommand", "old-runtime");
        await using (var config = OpenConfig(configPath))
            Assert.Single(await config.Database.GetAppliedMigrationsAsync());
        await using (var runtime = OpenRuntime(runtimePath))
            Assert.Single(await runtime.Database.GetAppliedMigrationsAsync());

        var journal = ReadJournal(settings);
        Assert.Equal(UpgradeStatuses.RolledBack, journal.Status);
        Assert.Equal(2, journal.Backups.Count);
        Assert.All(journal.Backups, backup =>
        {
            Assert.True(backup.Verified);
            Assert.True(File.Exists(backup.BackupPath));
            DatabaseInitializer.VerifyBackupFile(backup.BackupPath);
            Assert.Equal(backup.Sha256, DatabaseInitializer.Sha256File(backup.BackupPath));
        });
        Assert.Contains(journal.Events, x => x.Stage == "plan");
        Assert.Contains(journal.Events, x => x.Stage == "backup");
        Assert.Contains(journal.Events, x => x.Stage == "failed" && !x.Ok);
        Assert.Contains(journal.Events, x => x.Stage == "restored");
        Assert.Equal(DatabaseUpgradeContract.RpoSeconds, journal.RpoSeconds);
        Assert.Equal(DatabaseUpgradeContract.RtoSeconds, journal.RtoSeconds);
        Assert.NotEmpty(Directory.GetFiles(Path.Combine(settings.BackupRoot, "upgrade-logs"), "upgrade-*.json"));
    }

    [Fact]
    public async Task InterruptedMigrationIsRecoveredFromBackupBeforeUpgradeContinues()
    {
        using var root = new TempRoot();
        var settings = Settings(root);
        var configPath = settings.ConfigDbPath;
        var runtimePath = settings.RuntimeDbPath;
        await CreateOldConfigAsync(configPath, "survives-interruption");
        await CreateOldRuntimeAsync(runtimePath, "survives-interruption");

        await using (var config = OpenConfig(configPath))
        {
            var pending = (await config.Database.GetPendingMigrationsAsync()).ToList();
            var backup = DatabaseInitializer.BackupBeforeMigration(config, settings, configPath, pending, null);
            Assert.NotNull(backup);
            await SeedInterruptedJournalAsync(settings, configPath, runtimePath, backup!);
        }
        // 模拟上次进程在迁移中途退出：源库结构已被部分改写（多出临时表），必须由启动恢复回滚。
        await ExecuteRawAsync(configPath, "CREATE TABLE PartialUpgradeMarker(Id INTEGER PRIMARY KEY);");
        await ExecuteRawAsync(runtimePath, "CREATE TABLE PartialUpgradeMarker(Id INTEGER PRIMARY KEY);");

        using var services = BuildServices(settings);
        await DatabaseInitializer.InitializeAsync(services);

        await AssertMarkerAsync(configPath, "Area", "survives-interruption");
        await AssertMarkerAsync(runtimePath, "LocalControlCommand", "survives-interruption");
        Assert.Equal(0, await TableCountAsync(configPath, "PartialUpgradeMarker"));
        Assert.Equal(0, await TableCountAsync(runtimePath, "PartialUpgradeMarker"));
        await using (var config = OpenConfig(configPath))
            Assert.Empty(await config.Database.GetPendingMigrationsAsync());
        await using (var runtime = OpenRuntime(runtimePath))
            Assert.Empty(await runtime.Database.GetPendingMigrationsAsync());

        var archived = Directory.GetFiles(Path.Combine(settings.BackupRoot, "upgrade-logs"), "upgrade-*.json")
            .Select(path => JsonSerializer.Deserialize<DatabaseUpgradeJournal>(File.ReadAllText(path),
                new JsonSerializerOptions(JsonSerializerDefaults.Web)))
            .Where(x => x is not null).ToList();
        Assert.Contains(archived, x => x!.Events.Any(e => e.Stage == "recovered"));
        Assert.Contains(archived, x => x!.Status == UpgradeStatuses.Completed);
        Assert.All(archived, x => Assert.Equal(0, x!.RpoSeconds));
    }

    [Fact]
    public async Task BackupWriteFailureAndDatabaseLockDoNotModifyOriginalDatabase()
    {
        using var root = new TempRoot();
        var runtimePath = root.Path("runtime.db");
        CreateMarkerDb(runtimePath, "locked-original");
        var before = DatabaseInitializer.Sha256File(runtimePath);

        // 等价于磁盘满/目录不可写的 I/O 失败：BackupRoot 指向一个普通文件，无法创建备份目录。
        var blocker = root.Path("backup-root-is-file");
        File.WriteAllText(blocker, "block");
        var failedSettings = new ScadaSettings { BackupRoot = blocker, HistoryRoot = root.Path("history") };
        var writeError = Assert.Throws<InvalidOperationException>(() =>
            DatabaseInitializer.BackupRuntimeBeforeMigration(failedSettings, runtimePath, ["m"], null));
        Assert.Contains("迁移前备份", writeError.Message);
        Assert.Equal(before, DatabaseInitializer.Sha256File(runtimePath));
        Assert.Equal("locked-original", ReadMarker(runtimePath));
        DatabaseInitializer.VerifyBackupFile(runtimePath);

        // 数据库被独占锁定时，备份要么得到一致快照，要么明确失败；绝不改写源库。
        using var lockConnection = new SqliteConnection($"Data Source={runtimePath};Pooling=False");
        lockConnection.Open();
        TempRoot.Exec(lockConnection, "BEGIN EXCLUSIVE; INSERT INTO Marker VALUES ('uncommitted');");
        try
        {
            var lockedSettings = new ScadaSettings { BackupRoot = root.Path("backups"), HistoryRoot = root.Path("history") };
            try
            {
                var backup = DatabaseInitializer.BackupRuntimeBeforeMigration(lockedSettings, runtimePath, ["m"], null);
                if (backup is not null) DatabaseInitializer.VerifyBackupFile(backup);
            }
            catch (InvalidOperationException)
            {
                // 锁冲突时明确中止升级；源库未发生任何写入。
            }
        }
        finally { TempRoot.Exec(lockConnection, "ROLLBACK;"); }
        Assert.Equal(before, DatabaseInitializer.Sha256File(runtimePath));
        Assert.Equal("locked-original", ReadMarker(runtimePath));
        DatabaseInitializer.VerifyBackupFile(runtimePath);
    }

    private static ScadaSettings Settings(TempRoot root) => new()
    {
        ConfigDbPath = root.Path("config.db"),
        RuntimeDbPath = root.Path("runtime.db"),
        HistoryRoot = root.Path("history"),
        BackupRoot = root.Path("backups"),
        SeedDemoData = false,
        RequirePasswordChangeOnFirstLogin = false
    };

    private static ServiceProvider BuildServices(ScadaSettings settings) =>
        new ServiceCollection()
            .AddSingleton<IDbContextFactory<ConfigDbContext>>(new ConfigFileFactory(settings.ConfigDbPath))
            .AddSingleton<IDbContextFactory<RuntimeDbContext>>(new RuntimeFileFactory(settings.RuntimeDbPath))
            .AddSingleton<IConfigSnapshot, NoopSnapshot>()
            .AddSingleton<IOptions<ScadaSettings>>(Options.Create(settings))
            .BuildServiceProvider();

    private static async Task CreateOldConfigAsync(string path, string marker)
    {
        await using var db = OpenConfig(path);
        var first = db.Database.GetMigrations().First();
        await db.GetService<IMigrator>().MigrateAsync(first);
        await db.Database.ExecuteSqlRawAsync(
            "INSERT INTO \"Area\" (Id, Name, Description, Revision) VALUES (10, {0}, '升级安全测试', 1)", marker);
    }

    private static async Task CreateOldRuntimeAsync(string path, string marker)
    {
        await using var db = OpenRuntime(path);
        var first = db.Database.GetMigrations().First();
        await db.GetService<IMigrator>().MigrateAsync(first);
        await db.Database.ExecuteSqlRawAsync(
            "INSERT INTO \"LocalControlCommand\" (Id, DeviceId, TagId, Value, UserId, UserName, State, Attempt, CreatedTs) " +
            "VALUES ('33333333-3333-3333-3333-333333333333', 20, 21, 1.5, 12, {0}, 'Pending', 1, 1000)", marker);
    }

    private static async Task SeedInterruptedJournalAsync(ScadaSettings settings, string configPath, string runtimePath, string configBackup)
    {
        await using var runtime = OpenRuntime(runtimePath);
        var runtimePending = (await runtime.Database.GetPendingMigrationsAsync()).ToList();
        var runtimeBackup = DatabaseInitializer.BackupRuntimeBeforeMigration(settings, runtimePath, runtimePending, null)!;
        var journal = new DatabaseUpgradeJournal
        {
            Id = "interrupted-upgrade", StartedAt = DateTimeOffset.UtcNow.AddMinutes(-2),
            Status = UpgradeStatuses.Migrating,
            Backups =
            [
                new DatabaseUpgradeBackupEntry
                {
                    Database = "runtime", SourcePath = runtimePath, BackupPath = runtimeBackup,
                    Bytes = new FileInfo(runtimeBackup).Length, Sha256 = DatabaseInitializer.Sha256File(runtimeBackup),
                    PendingCount = runtimePending.Count, Verified = true,
                    CreatedTs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                },
                new DatabaseUpgradeBackupEntry
                {
                    Database = "config", SourcePath = configPath, BackupPath = configBackup,
                    Bytes = new FileInfo(configBackup).Length, Sha256 = DatabaseInitializer.Sha256File(configBackup),
                    PendingCount = 0, Verified = true,
                    CreatedTs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                }
            ]
        };
        Directory.CreateDirectory(settings.BackupRoot);
        await File.WriteAllTextAsync(Path.Combine(settings.BackupRoot, "upgrade-journal.json"),
            JsonSerializer.Serialize(journal, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));
    }

    private static DatabaseUpgradeJournal ReadJournal(ScadaSettings settings) =>
        JsonSerializer.Deserialize<DatabaseUpgradeJournal>(
            File.ReadAllText(Path.Combine(settings.BackupRoot, "upgrade-journal.json")),
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

    private static async Task AssertMarkerAsync(string path, string table, string marker)
    {
        await using var connection = new SqliteConnection($"Data Source={path};Mode=ReadOnly;Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = table == "Area"
            ? "SELECT Name FROM \"Area\" WHERE Id = 10"
            : "SELECT UserName FROM \"LocalControlCommand\" WHERE Id = '33333333-3333-3333-3333-333333333333'";
        Assert.Equal(marker, Convert.ToString(await command.ExecuteScalarAsync()));
        DatabaseInitializer.VerifyBackupFile(path);
    }

    private static async Task<int> TableCountAsync(string path, string table)
    {
        await using var connection = new SqliteConnection($"Data Source={path};Mode=ReadOnly;Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name=$name";
        command.Parameters.AddWithValue("$name", table);
        return Convert.ToInt32(await command.ExecuteScalarAsync());
    }

    private static async Task ExecuteRawAsync(string path, string sql)
    {
        await using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static void CreateMarkerDb(string path, string marker)
    {
        using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "CREATE TABLE Marker(Value TEXT); INSERT INTO Marker VALUES ($value);";
        command.Parameters.AddWithValue("$value", marker);
        command.ExecuteNonQuery();
    }

    private static string? ReadMarker(string path)
    {
        using var connection = new SqliteConnection($"Data Source={path};Mode=ReadOnly;Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Value FROM Marker";
        return command.ExecuteScalar() as string;
    }

    private static ConfigDbContext OpenConfig(string path) =>
        new(new DbContextOptionsBuilder<ConfigDbContext>().UseSqlite($"Data Source={path};Pooling=False").Options);

    private static RuntimeDbContext OpenRuntime(string path) =>
        new(new DbContextOptionsBuilder<RuntimeDbContext>().UseSqlite($"Data Source={path};Pooling=False").Options);

    private sealed class ConfigFileFactory(string path) : IDbContextFactory<ConfigDbContext>
    {
        public ConfigDbContext CreateDbContext() => OpenConfig(path);
        public Task<ConfigDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
    }

    private sealed class RuntimeFileFactory(string path) : IDbContextFactory<RuntimeDbContext>
    {
        public RuntimeDbContext CreateDbContext() => OpenRuntime(path);
        public Task<RuntimeDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
    }

    private sealed class NoopSnapshot : IConfigSnapshot
    {
        public IReadOnlyList<Device> Devices => [];
        public IReadOnlyList<Tag> Tags => [];
        public IReadOnlyList<AlarmRule> AlarmRules => [];
        public int Version => 1;
        public long LoadedAt => 0;
        public Task ReloadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public bool TryGetTag(int id, out Tag tag) { tag = null!; return false; }
        public bool TryGetDevice(int id, out Device device) { device = null!; return false; }
    }
}
