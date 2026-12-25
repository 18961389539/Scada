using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Interfaces;
using Scada.Core.Observability;
using Scada.Core.Options;
using Scada.Data;
using Scada.Data.Infrastructure;

namespace Scada.Data.Tests;

/// <summary>
/// P1-17 完整迁移矩阵：空库、初始版本、上一版本、跨多个版本、中断续升、失败回滚、
/// 重复执行、多实例并发启动、大数据量迁移与逐条迁移耗时记录。
/// </summary>
public sealed class MigrationMatrixTests
{
    [Fact]
    public async Task FreshDatabasesApplyAllMigrationsAndRecordPerMigrationTiming()
    {
        using var root = new TempRoot();
        var settings = Settings(root);
        var telemetry = new MigrationTelemetry();
        using var services = BuildServices(settings, telemetry);

        await DatabaseInitializer.InitializeAsync(services);

        await using var config = OpenConfig(settings.ConfigDbPath);
        var configKnown = config.Database.GetMigrations().ToList();
        var configApplied = (await config.Database.GetAppliedMigrationsAsync()).ToList();
        Assert.NotEmpty(configKnown);
        Assert.Equal(configKnown.Order(), configApplied.Order());
        Assert.Empty(await config.Database.GetPendingMigrationsAsync());
        await AssertQuickCheckAsync(settings.ConfigDbPath);

        await using var runtime = OpenRuntime(settings.RuntimeDbPath!);
        var runtimeKnown = runtime.Database.GetMigrations().ToList();
        var runtimeApplied = (await runtime.Database.GetAppliedMigrationsAsync()).ToList();
        Assert.NotEmpty(runtimeKnown);
        Assert.Equal(runtimeKnown.Order(), runtimeApplied.Order());
        Assert.Empty(await runtime.Database.GetPendingMigrationsAsync());
        await AssertQuickCheckAsync(settings.RuntimeDbPath!);

        var historyFactory = new HistoryDbFactory(Options.Create(settings), telemetry);
        await using var history = await historyFactory.CreateRawAsync(2026, 12);
        var historyKnown = history.Database.GetMigrations().ToList();
        var historyApplied = (await history.Database.GetAppliedMigrationsAsync()).ToList();
        Assert.NotEmpty(historyKnown);
        Assert.Equal(historyKnown.Order(), historyApplied.Order());
        Assert.Empty(await history.Database.GetPendingMigrationsAsync());
        await AssertQuickCheckAsync(Path.Combine(settings.HistoryRoot, "raw_202612.db"));

        AssertRun(telemetry, "config", configKnown.Count);
        AssertRun(telemetry, "runtime", runtimeKnown.Count);
        AssertRun(telemetry, "history:raw_202612.db", historyKnown.Count);

        var journal = ReadJournal(settings);
        Assert.Equal(UpgradeStatuses.Completed, journal.Status);
        Assert.Equal(configKnown.Count + runtimeKnown.Count,
            journal.MigrationTimings.Count(x => x.Database is "config" or "runtime"));
        Assert.All(journal.MigrationTimings, x => Assert.True(x.DurationMs >= 0));
        Assert.Contains(journal.Events, x => x.Stage == "migration-applied" && x.Message.Contains("耗时"));

        var metrics = DatabaseMetrics.Snapshot().SingleOrDefault(x => x.Operation == DatabaseMetrics.MigrationApply);
        Assert.NotNull(metrics);
        Assert.True(metrics!.Successes >= configKnown.Count + runtimeKnown.Count + historyKnown.Count);
    }

    [Theory]
    [InlineData("initial")]
    [InlineData("previous")]
    [InlineData("multi")]
    public async Task CheckpointUpgradeToLatestPreservesKeyDataCounts(string checkpoint)
    {
        using var root = new TempRoot();
        var settings = Settings(root);
        var configMigrations = KnownMigrations<ConfigDbContext>(settings.ConfigDbPath);
        var runtimeMigrations = KnownMigrations<RuntimeDbContext>(settings.RuntimeDbPath!);
        var configIndex = CheckpointIndex(checkpoint, configMigrations.Count);
        var runtimeIndex = CheckpointIndex(checkpoint, runtimeMigrations.Count);

        await MigrateConfigToAsync(settings.ConfigDbPath, configMigrations[configIndex]);
        await MigrateRuntimeToAsync(settings.RuntimeDbPath!, runtimeMigrations[runtimeIndex]);
        await SeedOldConfigAsync(settings.ConfigDbPath);
        await SeedOldRuntimeAsync(settings.RuntimeDbPath!);
        var configBefore = await CountTablesAsync(settings.ConfigDbPath, "Area", "Device", "Tag", "AlarmRule");
        var runtimeBefore = await CountTablesAsync(settings.RuntimeDbPath!, "ControlRequests", "LocalControlCommand");

        // 历史库至少存在一个迁移：先按最早迁移建库并写入样本，之后通过工厂打开升级到最新。
        var historyPath = Path.Combine(settings.HistoryRoot, "raw_202612.db");
        Directory.CreateDirectory(settings.HistoryRoot);
        await using (var oldHistory = OpenHistory(historyPath))
        {
            var historyMigrations = oldHistory.Database.GetMigrations().ToList();
            await oldHistory.GetService<IMigrator>().MigrateAsync(historyMigrations[0]);
            oldHistory.HistoryValues.Add(new HistoryValue { TagId = 21, Ts = 1000, Value = 12.5, Quality = 0 });
            await oldHistory.SaveChangesAsync();
        }

        var telemetry = new MigrationTelemetry();
        using var services = BuildServices(settings, telemetry);
        await DatabaseInitializer.InitializeAsync(services);

        await using (var config = OpenConfig(settings.ConfigDbPath))
        {
            Assert.Empty(await config.Database.GetPendingMigrationsAsync());
            Assert.Equal(configMigrations.Count, (await config.Database.GetAppliedMigrationsAsync()).Count());
        }
        await using (var runtime = OpenRuntime(settings.RuntimeDbPath!))
        {
            Assert.Empty(await runtime.Database.GetPendingMigrationsAsync());
            Assert.Equal(runtimeMigrations.Count, (await runtime.Database.GetAppliedMigrationsAsync()).Count());
        }
        var historyFactory = new HistoryDbFactory(Options.Create(settings), telemetry);
        await using (var history = await historyFactory.CreateRawAsync(2026, 12))
        {
            Assert.Empty(await history.Database.GetPendingMigrationsAsync());
            Assert.Equal(history.Database.GetMigrations().Count(), (await history.Database.GetAppliedMigrationsAsync()).Count());
            Assert.Equal(1, await history.HistoryValues.CountAsync());
            Assert.Equal(12.5, (await history.HistoryValues.SingleAsync()).Value);
        }

        Assert.Equal(configBefore, await CountTablesAsync(settings.ConfigDbPath, "Area", "Device", "Tag", "AlarmRule"));
        Assert.Equal(runtimeBefore, await CountTablesAsync(settings.RuntimeDbPath!, "ControlRequests", "LocalControlCommand"));
        Assert.Equal("升级区", await ScalarTextAsync(settings.ConfigDbPath, "SELECT Name FROM \"Area\" WHERE Id = 10"));
        Assert.Equal("矩阵设备", await ScalarTextAsync(settings.ConfigDbPath, "SELECT Name FROM \"Device\" WHERE Id = 20"));
        Assert.Equal("矩阵报警", await ScalarTextAsync(settings.ConfigDbPath, "SELECT Message FROM \"AlarmRule\" WHERE Id = 30"));
        Assert.Equal("matrix-runtime", await ScalarTextAsync(settings.RuntimeDbPath!, "SELECT UserName FROM \"LocalControlCommand\" WHERE Id = '33333333-3333-3333-3333-333333333333'"));
        await AssertQuickCheckAsync(settings.ConfigDbPath);
        await AssertQuickCheckAsync(settings.RuntimeDbPath!);

        var configPending = configMigrations.Count - configIndex - 1;
        var runtimePending = runtimeMigrations.Count - runtimeIndex - 1;
        Assert.Contains(telemetry.Runs, x => x.Database == "config" && x.Pending == configPending
            && x.Applied == configPending && x.Steps.Count == configPending);
        Assert.Contains(telemetry.Runs, x => x.Database == "runtime" && x.Pending == runtimePending
            && x.Applied == runtimePending && x.Steps.Count == runtimePending);
        var journal = ReadJournal(settings);
        Assert.Equal(UpgradeStatuses.Completed, journal.Status);
        Assert.Equal(configPending + runtimePending,
            journal.MigrationTimings.Count(x => x.Database is "config" or "runtime"));
        Assert.All(journal.MigrationTimings, x => Assert.True(x.DurationMs >= 0));
    }

    [Fact]
    public async Task InterruptedPerMigrationUpgradeRecoversAndContinuesToLatest()
    {
        using var root = new TempRoot();
        var settings = Settings(root);
        var configMigrations = KnownMigrations<ConfigDbContext>(settings.ConfigDbPath);
        var runtimeMigrations = KnownMigrations<RuntimeDbContext>(settings.RuntimeDbPath!);
        await MigrateConfigToAsync(settings.ConfigDbPath, configMigrations[0]);
        await MigrateRuntimeToAsync(settings.RuntimeDbPath!, runtimeMigrations[0]);
        await SeedOldConfigAsync(settings.ConfigDbPath);
        await SeedOldRuntimeAsync(settings.RuntimeDbPath!);

        using (var firstServices = BuildServices(settings, new MigrationTelemetry()))
        {
            var configSteps = 0;
            DatabaseInitializer.AfterMigrationStepForTest = (database, _) =>
            {
                if (database == "config" && Interlocked.Increment(ref configSteps) == 3)
                    throw new DatabaseUpgradeProcessInterruptedException("模拟进程在第三条配置迁移后退出");
            };
            try
            {
                await Assert.ThrowsAsync<DatabaseUpgradeProcessInterruptedException>(
                    () => DatabaseInitializer.InitializeAsync(firstServices));
            }
            finally { DatabaseInitializer.AfterMigrationStepForTest = null; }
        }

        var interrupted = ReadJournal(settings);
        Assert.Equal(UpgradeStatuses.Migrating, interrupted.Status);
        Assert.Equal(2, interrupted.Backups.Count);
        Assert.NotEmpty(interrupted.MigrationTimings);
        Assert.Contains(interrupted.MigrationTimings, x => x.Database == "config");
        await using (var config = OpenConfig(settings.ConfigDbPath))
        {
            var partial = (await config.Database.GetAppliedMigrationsAsync()).ToList();
            Assert.True(partial.Count > 1);
            Assert.True(partial.Count < configMigrations.Count);
        }

        var resumedTelemetry = new MigrationTelemetry();
        using var resumedServices = BuildServices(settings, resumedTelemetry);
        await DatabaseInitializer.InitializeAsync(resumedServices);

        await using (var config = OpenConfig(settings.ConfigDbPath))
            Assert.Equal(configMigrations.Count, (await config.Database.GetAppliedMigrationsAsync()).Count());
        await using (var runtime = OpenRuntime(settings.RuntimeDbPath!))
            Assert.Equal(runtimeMigrations.Count, (await runtime.Database.GetAppliedMigrationsAsync()).Count());
        Assert.Equal("升级区", await ScalarTextAsync(settings.ConfigDbPath, "SELECT Name FROM \"Area\" WHERE Id = 10"));
        Assert.Equal("matrix-runtime", await ScalarTextAsync(settings.RuntimeDbPath!, "SELECT UserName FROM \"LocalControlCommand\" WHERE Id = '33333333-3333-3333-3333-333333333333'"));
        Assert.Equal(UpgradeStatuses.Completed, ReadJournal(settings).Status);
        var archived = ArchivedJournals(settings);
        Assert.Contains(archived, x => x.Events.Any(e => e.Stage == "recovered"));
        Assert.Contains(archived, x => x.Status == UpgradeStatuses.Completed);
    }

    [Fact]
    public async Task FailedMigrationRollsBackAndRetryReachesLatest()
    {
        using var root = new TempRoot();
        var settings = Settings(root);
        var configMigrations = KnownMigrations<ConfigDbContext>(settings.ConfigDbPath);
        var runtimeMigrations = KnownMigrations<RuntimeDbContext>(settings.RuntimeDbPath!);
        await MigrateConfigToAsync(settings.ConfigDbPath, configMigrations[0]);
        await MigrateRuntimeToAsync(settings.RuntimeDbPath!, runtimeMigrations[0]);
        await SeedOldConfigAsync(settings.ConfigDbPath);
        await SeedOldRuntimeAsync(settings.RuntimeDbPath!);

        using (var services = BuildServices(settings, new MigrationTelemetry()))
        {
            DatabaseInitializer.BeforeMigrationForTest = stage =>
            {
                if (stage == "config") throw new InvalidOperationException("模拟配置迁移失败");
            };
            try
            {
                var error = await Assert.ThrowsAsync<InvalidOperationException>(
                    () => DatabaseInitializer.InitializeAsync(services));
                Assert.Contains("模拟配置迁移失败", error.Message);
            }
            finally { DatabaseInitializer.BeforeMigrationForTest = null; }
        }

        var failed = ReadJournal(settings);
        Assert.Equal(UpgradeStatuses.RolledBack, failed.Status);
        Assert.Equal(2, failed.Backups.Count);
        await using (var config = OpenConfig(settings.ConfigDbPath))
            Assert.Single(await config.Database.GetAppliedMigrationsAsync());
        await using (var runtime = OpenRuntime(settings.RuntimeDbPath!))
            Assert.Single(await runtime.Database.GetAppliedMigrationsAsync());
        Assert.Equal("升级区", await ScalarTextAsync(settings.ConfigDbPath, "SELECT Name FROM \"Area\" WHERE Id = 10"));
        Assert.Equal("matrix-runtime", await ScalarTextAsync(settings.RuntimeDbPath!, "SELECT UserName FROM \"LocalControlCommand\" WHERE Id = '33333333-3333-3333-3333-333333333333'"));

        var retryTelemetry = new MigrationTelemetry();
        using var retryServices = BuildServices(settings, retryTelemetry);
        await DatabaseInitializer.InitializeAsync(retryServices);
        await using (var config = OpenConfig(settings.ConfigDbPath))
            Assert.Equal(configMigrations.Count, (await config.Database.GetAppliedMigrationsAsync()).Count());
        await using (var runtime = OpenRuntime(settings.RuntimeDbPath!))
            Assert.Equal(runtimeMigrations.Count, (await runtime.Database.GetAppliedMigrationsAsync()).Count());
        Assert.Equal(UpgradeStatuses.Completed, ReadJournal(settings).Status);
        Assert.Equal("矩阵设备", await ScalarTextAsync(settings.ConfigDbPath, "SELECT Name FROM \"Device\" WHERE Id = 20"));
        Assert.Contains(retryTelemetry.Runs, x => x.Database == "config" && x.Applied > 0);
    }

    [Fact]
    public async Task RepeatedMigrationIsIdempotentAndRecordsZeroAppliedRun()
    {
        using var root = new TempRoot();
        var settings = Settings(root);
        var telemetry = new MigrationTelemetry();
        using var services = BuildServices(settings, telemetry);
        await DatabaseInitializer.InitializeAsync(services);
        await using (var history = await new HistoryDbFactory(Options.Create(settings), telemetry).CreateRawAsync(2026, 12))
        {
            history.HistoryValues.Add(new HistoryValue { TagId = 1, Ts = 1000, Value = 1.5, Quality = 0 });
            await history.SaveChangesAsync();
        }
        Assert.Contains(telemetry.Runs, x => x.Database == "history:raw_202612.db" && x.Applied == 1);

        await using (var firstConfig = OpenConfig(settings.ConfigDbPath))
        {
            Assert.Single(await firstConfig.Users.Where(x => x.UserName == "admin").ToListAsync());
            Assert.Equal(1, await firstConfig.SiteOperationsSettings.CountAsync());
        }
        var configApplied = await AppliedCountAsync<ConfigDbContext>(settings.ConfigDbPath);
        var runtimeApplied = await AppliedCountAsync<RuntimeDbContext>(settings.RuntimeDbPath!);
        var userCount = await RowCountAsync(settings.ConfigDbPath, "User");
        var deviceCount = await RowCountAsync(settings.ConfigDbPath, "Device");

        await DatabaseInitializer.InitializeAsync(services);
        await DatabaseInitializer.InitializeAsync(services);

        Assert.Equal(configApplied, await AppliedCountAsync<ConfigDbContext>(settings.ConfigDbPath));
        Assert.Equal(runtimeApplied, await AppliedCountAsync<RuntimeDbContext>(settings.RuntimeDbPath!));
        Assert.Equal(userCount, await RowCountAsync(settings.ConfigDbPath, "User"));
        Assert.Equal(deviceCount, await RowCountAsync(settings.ConfigDbPath, "Device"));
        Assert.Equal(1, await RowCountAsync(settings.ConfigDbPath, "SiteOperationsSettings"));
        Assert.Contains(telemetry.Runs, x => x.Database == "config"
            && x.Pending == 0 && x.Applied == 0 && x.Steps.Count == 0 && x.DurationSeconds >= 0);
        Assert.Contains(telemetry.Runs, x => x.Database == "runtime"
            && x.Pending == 0 && x.Applied == 0 && x.Steps.Count == 0 && x.DurationSeconds >= 0);
        await using (var reopenedHistory = await new HistoryDbFactory(Options.Create(settings), telemetry).CreateRawAsync(2026, 12))
            Assert.Equal(1, await reopenedHistory.HistoryValues.CountAsync());
        Assert.Contains(telemetry.Runs, x => x.Database == "history:raw_202612.db"
            && x.Pending == 0 && x.Applied == 0 && x.Steps.Count == 0 && x.DurationSeconds >= 0);
        Assert.True(telemetry.Recorded);
    }

    [Fact]
    public async Task ConcurrentInstanceStartupSerializesMigrationAndLeavesOneConsistentState()
    {
        using var root = new TempRoot();
        var settings = Settings(root);
        var configMigrations = KnownMigrations<ConfigDbContext>(settings.ConfigDbPath);
        var runtimeMigrations = KnownMigrations<RuntimeDbContext>(settings.RuntimeDbPath!);
        await MigrateConfigToAsync(settings.ConfigDbPath, configMigrations[0]);
        await MigrateRuntimeToAsync(settings.RuntimeDbPath!, runtimeMigrations[0]);
        await SeedOldConfigAsync(settings.ConfigDbPath);
        await SeedOldRuntimeAsync(settings.RuntimeDbPath!);
        var configBefore = await CountTablesAsync(settings.ConfigDbPath, "Area", "Device", "Tag", "AlarmRule");
        var runtimeBefore = await CountTablesAsync(settings.RuntimeDbPath!, "ControlRequests", "LocalControlCommand");

        var telemetry = new MigrationTelemetry();
        var providers = Enumerable.Range(0, 4).Select(_ => BuildServices(settings, telemetry)).ToArray();
        try
        {
            var startup = providers.Select(provider => Task.Run(() => DatabaseInitializer.InitializeAsync(provider)));
            await Task.WhenAll(startup).WaitAsync(TimeSpan.FromSeconds(90));
        }
        finally
        {
            foreach (var provider in providers) provider.Dispose();
        }

        Assert.Equal(configMigrations.Count, await AppliedCountAsync<ConfigDbContext>(settings.ConfigDbPath));
        Assert.Equal(runtimeMigrations.Count, await AppliedCountAsync<RuntimeDbContext>(settings.RuntimeDbPath!));
        Assert.Equal(configBefore, await CountTablesAsync(settings.ConfigDbPath, "Area", "Device", "Tag", "AlarmRule"));
        Assert.Equal(runtimeBefore, await CountTablesAsync(settings.RuntimeDbPath!, "ControlRequests", "LocalControlCommand"));
        Assert.Equal(1, await RowCountAsync(settings.ConfigDbPath, "User"));
        Assert.Equal(1, await RowCountAsync(settings.ConfigDbPath, "SiteOperationsSettings"));
        await AssertQuickCheckAsync(settings.ConfigDbPath);
        await AssertQuickCheckAsync(settings.RuntimeDbPath!);
        Assert.Equal(UpgradeStatuses.Completed, ReadJournal(settings).Status);
        Assert.Single(Directory.GetFiles(settings.BackupRoot, "pre-migrate-config-*.db"));
        Assert.Single(Directory.GetFiles(settings.BackupRoot, "pre-migrate-runtime-*.db"));
    }

    [Fact]
    public async Task LargeDataMigrationPreservesRowsAndDoesNotBlockReadersForLong()
    {
        using var root = new TempRoot();
        var settings = Settings(root);
        var configMigrations = KnownMigrations<ConfigDbContext>(settings.ConfigDbPath);
        var runtimeMigrations = KnownMigrations<RuntimeDbContext>(settings.RuntimeDbPath!);
        await MigrateConfigToAsync(settings.ConfigDbPath, configMigrations[0]);
        await SeedOldConfigAsync(settings.ConfigDbPath);
        const int extraRows = 20_000;
        await SeedManyAreasAsync(settings.ConfigDbPath, extraRows);
        // 运行库提前到最新，专注测大数据量配置库迁移期间的读可用性。
        await MigrateRuntimeToAsync(settings.RuntimeDbPath!, runtimeMigrations[^1]);
        var areaCountBefore = await RowCountAsync(settings.ConfigDbPath, "Area");

        var telemetry = new MigrationTelemetry();
        using var services = BuildServices(settings, telemetry);
        var errors = new ConcurrentBag<string>();
        var reads = 0;
        double maxReadMs = 0;
        var stop = 0;
        var firstRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = Task.Run(async () =>
        {
            while (Volatile.Read(ref stop) == 0)
            {
                var readStarted = Stopwatch.GetTimestamp();
                try
                {
                    await using var connection = new SqliteConnection(
                        $"Data Source={settings.ConfigDbPath};Mode=ReadOnly;Pooling=False");
                    await connection.OpenAsync();
                    await using (var busy = connection.CreateCommand())
                    {
                        busy.CommandText = "PRAGMA busy_timeout=3000";
                        await busy.ExecuteNonQueryAsync();
                    }
                    await using var command = connection.CreateCommand();
                    command.CommandText = "SELECT COUNT(*) FROM \"Area\"";
                    _ = await command.ExecuteScalarAsync();
                    Interlocked.Increment(ref reads);
                    firstRead.TrySetResult();
                }
                catch (Exception ex)
                {
                    errors.Add(ex.GetType().Name + ": " + ex.Message);
                }
                var elapsed = Stopwatch.GetElapsedTime(readStarted).TotalMilliseconds;
                double previous;
                while (elapsed > (previous = Volatile.Read(ref maxReadMs))
                       && Interlocked.CompareExchange(ref maxReadMs, elapsed, previous) != previous) { }
                await Task.Delay(5);
            }
        });

        await firstRead.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var migrationStarted = Stopwatch.GetTimestamp();
        await DatabaseInitializer.InitializeAsync(services);
        var migrationMs = Stopwatch.GetElapsedTime(migrationStarted).TotalMilliseconds;
        Volatile.Write(ref stop, 1);
        await reader;

        Assert.Empty(errors);
        Assert.True(reads > 0);
        Assert.True(maxReadMs < 5000, $"迁移期间单次读取最长 {maxReadMs:0} ms，超过 5 秒");
        Assert.True(migrationMs < 30_000, $"大数据量迁移耗时 {migrationMs:0} ms，超过 30 秒");
        Assert.Equal(areaCountBefore, await RowCountAsync(settings.ConfigDbPath, "Area"));
        Assert.Equal(configMigrations.Count, await AppliedCountAsync<ConfigDbContext>(settings.ConfigDbPath));
        await AssertQuickCheckAsync(settings.ConfigDbPath);
        var configRun = Assert.Single(telemetry.Runs, x => x.Database == "config");
        Assert.Equal(configMigrations.Count, configRun.Steps.Count + 1);
        Assert.All(configRun.Steps, x => Assert.True(x.DurationMs >= 0));
        Assert.True(configRun.Steps.Sum(x => x.DurationMs) > 0);
        Assert.All(ReadJournal(settings).MigrationTimings.Where(x => x.Database == "config"),
            x => Assert.True(x.DurationMs >= 0));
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

    private static ServiceProvider BuildServices(ScadaSettings settings, MigrationTelemetry telemetry) =>
        new ServiceCollection()
            .AddSingleton<IDbContextFactory<ConfigDbContext>>(new ConfigFactory(settings.ConfigDbPath))
            .AddSingleton<IDbContextFactory<RuntimeDbContext>>(new RuntimeFactory(settings.RuntimeDbPath!))
            .AddSingleton<IConfigSnapshot, NoopSnapshot>()
            .AddSingleton<IOptions<ScadaSettings>>(Options.Create(settings))
            .AddSingleton(telemetry)
            .BuildServiceProvider();

    private static int CheckpointIndex(string checkpoint, int count)
    {
        Assert.True(count >= 2);
        return checkpoint switch
        {
            "initial" => 0,
            "previous" => count - 2,
            "multi" => Math.Min(5, count - 2),
            _ => throw new ArgumentOutOfRangeException(nameof(checkpoint))
        };
    }

    private static List<string> KnownMigrations<TContext>(string path) where TContext : DbContext
    {
        using var db = typeof(TContext) == typeof(ConfigDbContext)
            ? (DbContext)OpenConfig(path)
            : OpenRuntime(path);
        return db.Database.GetMigrations().ToList();
    }

    private static async Task MigrateConfigToAsync(string path, string target)
    {
        await using var db = OpenConfig(path);
        await db.GetService<IMigrator>().MigrateAsync(target);
    }

    private static async Task MigrateRuntimeToAsync(string path, string target)
    {
        await using var db = OpenRuntime(path);
        await db.GetService<IMigrator>().MigrateAsync(target);
    }

    private static async Task SeedOldConfigAsync(string path)
    {
        await using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO "Area" (Id, Name, Description, Revision) VALUES (10, '升级区', '迁移矩阵', 1);
            INSERT INTO "Device" (Id, Name, Protocol, Host, Port, StationNumber, ByteOrder, PollIntervalMs, TimeoutMs, Enabled, AreaId)
                VALUES (20, '矩阵设备', 0, '127.0.0.1', 502, 1, 0, 1000, 3000, 1, 10);
            INSERT INTO "Tag" (Id, DeviceId, AreaId, Kind, Name, Description, Area, Address, DbNumber, BitOffset, NodeId,
                DataType, TextLength, Scale, Offset, Unit, Writable, ArchiveMode, Deadband, ArchivePeriodSec)
                VALUES (21, 20, 10, 0, '矩阵温度', '迁移矩阵测点', 3, 100, 1, 0, '', 5, 0, 1.0, 0.0, '℃', 0, 1, 0.5, 600);
            INSERT INTO "AlarmRule" (Id, Key, TagId, Type, Threshold, Level, DelaySec, RecoverDeadband, Enabled, Message, Revision)
                VALUES (30, 'matrix-high', 21, 0, 50.0, 2, 0, 1.0, 1, '矩阵报警', 1);
            """;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task SeedOldRuntimeAsync(string path)
    {
        await using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO "ControlRequests" (Id, Kind, TagId, Value, Source, RequestedByUserId, RequestedBy, RequestedTs, ExpiresTs, Status)
                VALUES ('11111111-1111-1111-1111-111111111111', 'command', 21, 42.5, 'desktop', 12, 'matrix', 1000, 2000, 0);
            INSERT INTO "ControlRequests" (Id, Kind, TagId, Value, Source, RequestedByUserId, RequestedBy, RequestedTs, ExpiresTs, Status)
                VALUES ('22222222-2222-2222-2222-222222222222', 'command', 21, 7.5, 'desktop', 12, 'matrix', 1001, 2001, 6);
            INSERT INTO "LocalControlCommand" (Id, DeviceId, TagId, Value, UserId, UserName, State, Attempt, CreatedTs)
                VALUES ('33333333-3333-3333-3333-333333333333', 20, 21, 3.5, 12, 'matrix-runtime', 'Pending', 1, 1000);
            """;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task SeedManyAreasAsync(string path, int count)
    {
        await using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        await connection.OpenAsync();
        await using (var wal = connection.CreateCommand())
        {
            wal.CommandText = "PRAGMA journal_mode=WAL";
            await wal.ExecuteScalarAsync();
        }
        await using var transaction = connection.BeginTransaction();
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO "Area" (Id, Name, Description, Revision)
            VALUES ($id, $name, 'large-data-migration', 1)
            """;
        var id = command.Parameters.Add("$id", SqliteType.Integer);
        var name = command.Parameters.Add("$name", SqliteType.Text);
        for (var i = 0; i < count; i++)
        {
            id.Value = 10_000 + i;
            name.Value = "区域-" + i;
            await command.ExecuteNonQueryAsync();
        }
        await transaction.CommitAsync();
    }

    private static async Task<Dictionary<string, long>> CountTablesAsync(string path, params string[] tables)
    {
        var result = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var table in tables) result[table] = await RowCountAsync(path, table);
        return result;
    }

    private static async Task<long> RowCountAsync(string path, string table)
    {
        await using var connection = new SqliteConnection($"Data Source={path};Mode=ReadOnly;Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM \"{table}\"";
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    private static async Task<string?> ScalarTextAsync(string path, string sql)
    {
        await using var connection = new SqliteConnection($"Data Source={path};Mode=ReadOnly;Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToString(await command.ExecuteScalarAsync());
    }

    private static async Task<int> AppliedCountAsync<TContext>(string path) where TContext : DbContext
    {
        await using var db = typeof(TContext) == typeof(ConfigDbContext)
            ? (DbContext)OpenConfig(path)
            : OpenRuntime(path);
        return (await db.Database.GetAppliedMigrationsAsync()).Count();
    }

    private static async Task AssertQuickCheckAsync(string path)
    {
        await using var connection = new SqliteConnection($"Data Source={path};Mode=ReadOnly;Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA quick_check";
        Assert.Equal("ok", Convert.ToString(await command.ExecuteScalarAsync()));
    }

    private static void AssertRun(MigrationTelemetry telemetry, string database, int expectedApplied)
    {
        var run = Assert.Single(telemetry.Runs, x => x.Database == database);
        Assert.Equal(expectedApplied, run.Pending);
        Assert.Equal(expectedApplied, run.Applied);
        Assert.Equal(expectedApplied, run.Total);
        Assert.Equal(expectedApplied, run.Steps.Count);
        Assert.All(run.Steps, step => Assert.True(step.DurationMs >= 0));
        Assert.True(run.DurationSeconds >= 0);
    }

    private static DatabaseUpgradeJournal ReadJournal(ScadaSettings settings) =>
        System.Text.Json.JsonSerializer.Deserialize<DatabaseUpgradeJournal>(
            File.ReadAllText(Path.Combine(settings.BackupRoot, "upgrade-journal.json")),
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;

    private static List<DatabaseUpgradeJournal> ArchivedJournals(ScadaSettings settings)
    {
        var directory = Path.Combine(settings.BackupRoot, "upgrade-logs");
        if (!Directory.Exists(directory)) return [];
        return Directory.GetFiles(directory, "upgrade-*.json")
            .Select(path => System.Text.Json.JsonSerializer.Deserialize<DatabaseUpgradeJournal>(
                File.ReadAllText(path),
                new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)))
            .Where(x => x is not null)
            .Cast<DatabaseUpgradeJournal>()
            .ToList();
    }

    private static ConfigDbContext OpenConfig(string path) =>
        new(new DbContextOptionsBuilder<ConfigDbContext>().UseSqlite($"Data Source={path};Pooling=False").Options);

    private static RuntimeDbContext OpenRuntime(string path) =>
        new(new DbContextOptionsBuilder<RuntimeDbContext>().UseSqlite($"Data Source={path};Pooling=False").Options);

    private static HistoryDbContext OpenHistory(string path) =>
        new(new DbContextOptionsBuilder<HistoryDbContext>().UseSqlite($"Data Source={path};Pooling=False").Options);

    private sealed class ConfigFactory(string path) : IDbContextFactory<ConfigDbContext>
    {
        private readonly DbContextOptions<ConfigDbContext> _options =
            new DbContextOptionsBuilder<ConfigDbContext>().UseSqlite($"Data Source={path};Pooling=False").Options;
        public ConfigDbContext CreateDbContext() => new(_options);
        public Task<ConfigDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }

    private sealed class RuntimeFactory(string path) : IDbContextFactory<RuntimeDbContext>
    {
        private readonly DbContextOptions<RuntimeDbContext> _options =
            new DbContextOptionsBuilder<RuntimeDbContext>().UseSqlite($"Data Source={path};Pooling=False").Options;
        public RuntimeDbContext CreateDbContext() => new(_options);
        public Task<RuntimeDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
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
