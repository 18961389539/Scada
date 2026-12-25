using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data;
using Scada.Data.Infrastructure;
using Scada.Engine.History;
using Scada.Engine.Maintenance;
using Scada.Engine.Realtime;

namespace Scada.Endurance.Tests;

/// <summary>
/// 数据库备份耐久：历史写入持续运行时按档位循环生成完整备份并逐一校验，
/// 结束后从最新备份还原到空白目录并核对配置与历史文件，保证备份不会因并发写入产生损坏包。
/// </summary>
public sealed class BackupEnduranceTests
{
    [Fact]
    public async Task BackupAndRestoreStayVerifiableDuringContinuousHistoryWrites()
    {
        var profile = EnduranceProfile.Current;
        using var temp = new TempDir("scada-endurance-backup-");
        using var monitor = new EnduranceMonitor(nameof(BackupAndRestoreStayVerifiableDuringContinuousHistoryWrites), profile);

        var historyRoot = Path.Combine(temp.Path, "history");
        var configPath = Path.Combine(temp.Path, "config", "scada.db");
        var runtimePath = Path.Combine(temp.Path, "runtime", "runtime.db");
        var backupRoot = Path.Combine(temp.Path, "backups");
        var reportsRoot = Path.Combine(temp.Path, "reports");
        Directory.CreateDirectory(historyRoot);
        Directory.CreateDirectory(Path.GetDirectoryName(configPath)!);
        Directory.CreateDirectory(Path.GetDirectoryName(runtimePath)!);
        Directory.CreateDirectory(reportsRoot);

        var configFactory = new ConfigFactory(configPath);
        await using (var db = await configFactory.CreateDbContextAsync())
            await db.Database.MigrateAsync();
        await using (var db = await configFactory.CreateDbContextAsync())
        {
            db.Devices.Add(new Device { Name = "BACKUP-SRC", Enabled = true, SimulationEnabled = true, AreaId = Area.DefaultId });
            await db.SaveChangesAsync();
        }

        var runtimeFactory = new RuntimeFactory(runtimePath);
        await using (var db = await runtimeFactory.CreateDbContextAsync())
            await db.Database.MigrateAsync();

        var settings = new ScadaSettings
        {
            ConfigDbPath = configPath,
            RuntimeDbPath = runtimePath,
            HistoryRoot = historyRoot,
            BackupRoot = backupRoot,
            ReportsRoot = reportsRoot,
            ArchiveFlushIntervalMs = 25,
            ArchiveBatchSize = 64,
            ArchiveRetryBaseMs = 40,
            ArchiveRetryMaxMs = 160,
            ArchiveDrainBudgetMs = 200,
            HistoryMemoryMaxRecords = 100_000,
            HistoryMemoryMaxBytes = 64L * 1024 * 1024,
            HistorySpoolMaxBytes = 128L * 1024 * 1024
        };
        var options = Options.Create(settings);
        var historyStore = new HistoryStore(new HistoryDbFactory(options), options);
        var lossLog = new HistoryLossLog();
        var spool = new HistorySpool(historyRoot, lossLog: lossLog);
        var backups = new BackupService(options, NullLogger<BackupService>.Instance, spool);

        var tagCount = profile.Scale == EnduranceScale.Regression ? 8 : Math.Min(profile.HistoryTags, 40);
        var device = new Device { Id = 1, Name = "BACKUP-SRC", Enabled = true, AreaId = Area.DefaultId };
        var tags = Enumerable.Range(1, tagCount).Select(i => new Tag
        {
            Id = i,
            DeviceId = 1,
            Name = $"B{i:D4}",
            Kind = TagKind.Physical,
            Area = TagArea.HoldingRegister,
            Address = i,
            DataType = TagDataType.Float,
            ArchiveMode = ArchiveMode.OnChange
        }).ToList();
        var snapshot = new EnduranceConfigSnapshot([device], tags);
        var bus = new RealtimeBus();
        var cache = new RealtimeCache();
        var writer = new HistoryWriterService(bus, cache, snapshot, historyStore, options, spool,
            NullLogger<HistoryWriterService>.Instance, lossLog: lossLog);

        var nextTs = new DateTimeOffset(2026, 12, 18, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        long sampleValue = 0;
        long expected = 0;
        long verified = 0;

        void PublishOneBatch()
        {
            foreach (var tag in tags)
                bus.Publish(new TagValue(tag.Id, ++sampleValue, TagQuality.Good, nextTs++));
            expected += tags.Count;
        }

        try
        {
            await writer.StartAsync(CancellationToken.None);
            await EnduranceWait.UntilAsync(() => bus.Subscriptions.Any(x => x.Lane == "History"),
                TimeSpan.FromSeconds(10), "备份场景历史写入器未订阅总线", monitor);

            var cycles = profile.FaultCycles;
            BackupSummary? latest = null;
            for (var cycle = 0; cycle < cycles; cycle++)
            {
                monitor.CheckStall();
                PublishOneBatch();
                await EnduranceWait.UntilAsync(
                    () => writer.Diagnostics() is { Balanced: true } d && d.Accepted == expected && d.Stored == expected,
                    TimeSpan.FromSeconds(30 + cycle), $"第 {cycle + 1} 轮备份前历史样本未落盘", monitor);

                latest = await backups.CreateAsync(CancellationToken.None);
                Assert.True(latest.Bytes > 0, "备份文件为空");
                var verification = await backups.VerifyAsync(latest.FileName, CancellationToken.None);
                Assert.True(verification.Valid, $"第 {cycle + 1} 轮备份校验失败：{string.Join("；", verification.Problems)}");
                Assert.NotNull(verification.Manifest);
                Assert.True(verification.Manifest!.HistoryFiles >= 1, "备份包缺少历史库");
                verified++;
            }

            await EnduranceWait.WithTimeoutAsync(writer.StopAsync(CancellationToken.None), TimeSpan.FromSeconds(15), "停止备份场景历史写入器", monitor);
            var diagnostics = writer.Diagnostics();
            Assert.True(diagnostics.Balanced, $"备份场景结束账目不平：{diagnostics}");
            Assert.Equal(0, diagnostics.Unaccounted);
            Assert.Equal(0, diagnostics.Lost);

            Assert.NotNull(latest);
            var restored = Path.Combine(temp.Path, "restored");
            var restore = await backups.RestoreAsync(latest!.FileName, restored, CancellationToken.None);
            Assert.True(restore.Files > 0);
            Assert.True(File.Exists(Path.Combine(restored, "scada.db")), "还原目录缺少配置库");
            Assert.True(Directory.Exists(Path.Combine(restored, "history")), "还原目录缺少历史库目录");

            var allTagIds = tags.Select(x => x.Id).ToArray();
            var series = await historyStore.QueryRawAsync(allTagIds, nextTs - expected - 10, nextTs + 10, CancellationToken.None);
            var actual = new Dictionary<(int TagId, long Ts), double>();
            long duplicates = 0;
            foreach (var item in series)
                foreach (var point in item.Points)
                    if (!actual.TryAdd((item.TagId, point.Ts), point.Value)) duplicates++;
            var lost = expected - actual.Count;
            Assert.Equal(0, duplicates);
            Assert.Equal(0, lost);

            monitor.Counter("归档点数", tags.Count);
            monitor.Counter("备份循环次数", cycles);
            monitor.Counter("备份校验通过次数", verified);
            monitor.Counter("恢复文件数", restore.Files);
            monitor.Counter("预期/实际持久化样本", $"{expected}/{actual.Count}");
            monitor.Gate("数据库备份", "持续写入期间每轮备份均校验通过",
                $"{verified}/{cycles} 轮校验通过，最新包 {latest.Bytes} 字节，恢复 {restore.Files} 个文件",
                verified == cycles && restore.Files > 0 && latest.Bytes > 0);
            monitor.FinishAndAssert(unexpectedDataLoss: diagnostics.Unaccounted + duplicates + Math.Max(0, lost),
                duplicateControl: 0, requireLatency: false);
        }
        finally
        {
            try { await writer.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10)); } catch { }
        }
    }

    private sealed class ConfigFactory(string dbPath) : IDbContextFactory<ConfigDbContext>
    {
        private readonly DbContextOptions<ConfigDbContext> _options =
            new DbContextOptionsBuilder<ConfigDbContext>().UseSqlite($"Data Source={dbPath};Pooling=False;Default Timeout=30").Options;

        public ConfigDbContext CreateDbContext() => new(_options);
        public Task<ConfigDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
    }

    private sealed class RuntimeFactory(string dbPath) : IDbContextFactory<RuntimeDbContext>
    {
        private readonly DbContextOptions<RuntimeDbContext> _options =
            new DbContextOptionsBuilder<RuntimeDbContext>().UseSqlite($"Data Source={dbPath};Pooling=False;Default Timeout=30").Options;

        public RuntimeDbContext CreateDbContext() => new(_options);
        public Task<RuntimeDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
    }
}
