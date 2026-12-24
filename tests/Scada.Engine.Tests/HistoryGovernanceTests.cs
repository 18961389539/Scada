using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data.Infrastructure;
using Scada.Data.Maintenance;
using Scada.Engine.History;
using Scada.Engine.Maintenance;
using Scada.Engine.Realtime;
using HistoryValue = Scada.Core.Models.HistoryValue;

namespace Scada.Engine.Tests;

public sealed class HistoryGovernanceTests
{
    private const double GiB = 1024d * 1024 * 1024;

    [Fact]
    public void RetentionPolicyIsConfigurableAndDescribesAllTiers()
    {
        var settings = BaseSettings(Path.Combine(Path.GetTempPath(), "scada-policy-" + Guid.NewGuid().ToString("N")));
        settings.HistoryRetentionMonths = 3;
        settings.Agg5MinRetentionDays = 10;
        settings.AggHourRetentionDays = 0;
        settings.HistoryArchiveRetentionMonths = 12;
        settings.HistoryArchiveSizeWarnGb = 2;
        var policy = new ConfigurableHistoryRetentionPolicy(settings);
        var now = new DateTimeOffset(2026, 12, 24, 8, 0, 0, TimeSpan.Zero);

        Assert.Equal("2026-09", policy.RawCutoffMonth(now));
        Assert.True(policy.IsRawExpired(2026, 8, now));
        Assert.False(policy.IsRawExpired(2026, 9, now));
        Assert.Equal(new DateTimeOffset(2025, 12, 24, 8, 0, 0, TimeSpan.Zero), policy.ArchiveCutoff(now));
        Assert.True(policy.IsArchiveExpired(new DateTimeOffset(2025, 12, 1, 0, 0, 0, TimeSpan.Zero), now));
        Assert.False(policy.IsArchiveExpired(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), now));

        var snapshot = policy.Describe(now);
        Assert.Equal(3, snapshot.RawRetentionMonths);
        Assert.Equal(10, snapshot.FiveMinuteRetentionDays);
        Assert.Equal(0, snapshot.HourRetentionDays);
        Assert.Equal(12, snapshot.ArchiveRetentionMonths);
        Assert.Equal("2026-09", snapshot.RawCutoffMonth);
        Assert.Equal(3, snapshot.Rules.Count(x => x.Tier == "History"));
        var hourRule = snapshot.Rules.Single(x => x.Id == "agghour");
        Assert.False(hourRule.Enabled);
        Assert.Null(hourRule.Cutoff);
        var archiveRule = snapshot.Rules.Single(x => x.Id == "archive");
        Assert.True(archiveRule.Enabled);
        Assert.Equal(12, archiveRule.ConfiguredValue);
    }

    [Fact]
    public async Task ArchiveMonthProducesCompressedChecksummedPackageVerifiesTamperAndRestoresIndependently()
    {
        using var dir = new TempDir();
        var settings = BaseSettings(dir.Path);
        var factory = new HistoryDbFactory(Options.Create(settings));
        var store = new HistoryStore(factory, Options.Create(settings));
        var policy = new ConfigurableHistoryRetentionPolicy(settings);
        var archive = new SqliteHistoryArchive(factory, Options.Create(settings), policy);
        var month = new DateTimeOffset(DateTimeOffset.UtcNow.AddMonths(-8).Year, DateTimeOffset.UtcNow.AddMonths(-8).Month, 15, 12, 0, 0, TimeSpan.Zero);
        const int samples = 120; // 每个测点样本数，总行数为 samples * 2
        await WriteMonthAsync(store, month, samples);
        var archiveId = $"raw_{month:yyyyMM}";
        var rawPath = factory.GetRawPath(month.Year, month.Month);
        Assert.True(File.Exists(rawPath));

        var result = await archive.ArchiveRawMonthAsync(month.Year, month.Month);

        Assert.True(result.Ok, string.Join("; ", result.Problems));
        Assert.True(result.Created);
        Assert.Equal(samples * 2, result.SampleCount);
        Assert.Equal(1, result.PackageCount);
        Assert.True(result.ArchiveBytes < result.OriginalBytes, $"压缩后 {result.ArchiveBytes} 应小于原始 {result.OriginalBytes}");
        Assert.InRange(result.CompressionRatio, 0.01, 0.999);
        Assert.False(string.IsNullOrWhiteSpace(result.Sha256));
        var package = Path.Combine(archive.ArchiveRoot, "packages", archiveId + ".archive.zip");
        Assert.True(File.Exists(package));
        Assert.True(File.Exists(package + ".sha256"));
        // 归档后在线月库移出（分层：数据从在线历史库转存到归档库）。
        Assert.False(File.Exists(rawPath));
        // 幂等：在线月库已不存在，再次归档返回已有且校验通过的归档包。
        var again = await archive.ArchiveRawMonthAsync(month.Year, month.Month);
        Assert.True(again.Ok);
        Assert.False(again.Created);
        Assert.Equal(samples * 2, again.SampleCount);

        var verify = await archive.VerifyAsync(archiveId);
        Assert.True(verify.Ok, string.Join("; ", verify.Problems));
        Assert.True(verify.ArchiveHashOk);
        Assert.True(verify.PayloadHashOk);
        Assert.True(verify.IntegrityOk);
        Assert.True(verify.CountOk);
        Assert.Equal(samples * 2, verify.SampleCount);

        // 篡改任一字节：校验必须失败（归档文件哈希 + 载荷哈希双重校验）。
        var originalBytes = await File.ReadAllBytesAsync(package);
        await File.AppendAllTextAsync(package, "tampered");
        var tampered = await archive.VerifyAsync(archiveId);
        Assert.False(tampered.Ok);
        Assert.False(tampered.ArchiveHashOk);
        await File.WriteAllBytesAsync(package, originalBytes);
        Assert.True((await archive.VerifyAsync(archiveId)).Ok);

        // 独立恢复：只带归档文件本身、换一个完全独立的归档实例/目录，不依赖目录文件或原在线库。
        var standaloneDir = Path.Combine(dir.Path, "standalone");
        Directory.CreateDirectory(standaloneDir);
        var copiedPackage = Path.Combine(standaloneDir, archiveId + ".archive.zip");
        File.Copy(package, copiedPackage);
        var otherRoot = Path.Combine(dir.Path, "other-node");
        var otherSettings = BaseSettings(otherRoot);
        var otherArchive = new SqliteHistoryArchive(new HistoryDbFactory(Options.Create(otherSettings)), Options.Create(otherSettings),
            new ConfigurableHistoryRetentionPolicy(otherSettings));
        var restoredDir = Path.Combine(dir.Path, "restored");
        var restored = otherArchive.RestoreFile(copiedPackage, restoredDir);
        Assert.True(restored.Ok, string.Join("; ", restored.Problems));
        Assert.Equal(samples * 2, restored.RestoredSamples);
        var restoredDb = Path.Combine(restoredDir, $"raw_{month:yyyyMM}.db");
        Assert.True(File.Exists(restoredDb));
        Assert.Equal(samples * 2, CountRows(restoredDb, "HistoryValue"));
        Assert.Equal(100d + (samples - 1) % 7, ScalarDouble(restoredDb, "SELECT Value FROM HistoryValue WHERE TagId = 1 ORDER BY Ts DESC LIMIT 1"));

        // 恢复回在线历史库：恢复后查询重新命中在线月库。
        var intoHistory = await archive.RestoreAsync(archiveId);
        Assert.True(intoHistory.Ok, string.Join("; ", intoHistory.Problems));
        Assert.Equal(samples * 2, intoHistory.RestoredSamples);
        Assert.True(File.Exists(rawPath));
        var series = await store.QueryRawAsync([1], month.ToUnixTimeMilliseconds(), month.AddMinutes(10).ToUnixTimeMilliseconds(), default);
        Assert.Equal(samples, series.Single().Points.Count);
    }

    [Fact]
    public async Task ArchivedMonthRemainsQueryableThroughReadThroughCacheAndDoesNotBlockWrites()
    {
        using var dir = new TempDir();
        var settings = BaseSettings(dir.Path);
        var factory = new HistoryDbFactory(Options.Create(settings));
        var store = new HistoryStore(factory, Options.Create(settings));
        var policy = new ConfigurableHistoryRetentionPolicy(settings);
        var archive = new SqliteHistoryArchive(factory, Options.Create(settings), policy);
        var month = new DateTimeOffset(DateTimeOffset.UtcNow.AddMonths(-8).Year, DateTimeOffset.UtcNow.AddMonths(-8).Month, 15, 12, 0, 0, TimeSpan.Zero);
        const int samples = 60; // 每个测点样本数，总行数为 samples * 2
        await WriteMonthAsync(store, month, samples);
        var from = month.ToUnixTimeMilliseconds();
        var to = month.AddMinutes(10).ToUnixTimeMilliseconds();
        var archived = await archive.ArchiveRawMonthAsync(month.Year, month.Month);
        Assert.True(archived.Ok);
        Assert.False(File.Exists(factory.GetRawPath(month.Year, month.Month)));

        // 原始读取：在线月库缺失时自动从归档包只读解压缓存补全。
        var streamed = new List<HistoryValue>();
        await foreach (var row in store.ReadAsync([1, 2], from, to, HistoryResolution.Raw, default)) streamed.Add(row);
        Assert.Equal(samples * 2, streamed.Count);
        Assert.True(streamed.SequenceEqual(streamed.OrderBy(x => x.TagId).ThenBy(x => x.Ts)));
        var series = await store.QueryRawAsync([2], from, to, default);
        Assert.Equal(samples, series.Single().Points.Count);
        var lastBefore = await store.LastBeforeAsync([1, 2], to, default);
        Assert.Equal(2, lastBefore.Count);
        Assert.Equal(month.AddSeconds(samples - 1).ToUnixTimeMilliseconds(), lastBefore.Single(x => x.TagId == 1).Ts);
        var cachePath = Path.Combine(archive.ArchiveRoot, "cache", $"raw_{month:yyyyMM}.db");
        Assert.True(File.Exists(cachePath));

        // 查询计划：源全部只读，归档源需要只读解压，声明不阻塞实时采集。
        var planner = new SqliteHistoryQueryPlanner(factory, Options.Create(settings), archive);
        var plan = planner.Plan([1, 2], from, to, HistoryResolution.Raw, DateTimeOffset.UtcNow);
        Assert.True(plan.UsesArchive);
        Assert.Equal(1, plan.ArchivePackageCount);
        Assert.Equal(0, plan.ActiveShardCount);
        Assert.False(plan.BlocksRealtimeAcquisition);
        Assert.All(plan.Sources, source => Assert.True(source.ReadOnly));
        var archiveSource = plan.Sources.Single(x => x.Kind == HistoryQuerySourceKind.ArchivePackage);
        Assert.True(archiveSource.RequiresMaterialization);
        Assert.Equal(HistoryTier.Archive, archiveSource.Tier);
        Assert.Equal(settings.HistoryQueryMaxConcurrent, plan.MaxConcurrentQueries);

        // 历史查询与实时采集写入并行：写当前月样本不被归档查询阻塞，两边都成功。
        var writeTask = Task.Run(async () =>
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            for (var i = 0; i < 60; i++)
                await store.WriteRawAsync([new HistoryValue(3, now + i, i, TagQuality.Good)], default);
        });
        var readTask = Task.Run(async () =>
        {
            var total = 0;
            for (var i = 0; i < 3; i++)
            {
                await foreach (var _ in store.ReadAsync([1, 2], from, to, HistoryResolution.Raw, default)) total++;
            }
            return total;
        });
        var all = Task.WhenAll(writeTask, readTask);
        Assert.Same(all, await Task.WhenAny(all, Task.Delay(TimeSpan.FromSeconds(20))));
        await all;
        Assert.Equal(samples * 2 * 3, await readTask);
        Assert.True(File.Exists(factory.GetRawPath(DateTimeOffset.UtcNow.Year, DateTimeOffset.UtcNow.Month)));
    }

    [Fact]
    public async Task DayGranularityArchiveSplitsIndependentDayPackagesAndRestoresByMerge()
    {
        using var dir = new TempDir();
        var settings = BaseSettings(dir.Path);
        settings.HistoryArchiveGranularity = HistoryArchiveGranularity.Day;
        var factory = new HistoryDbFactory(Options.Create(settings));
        var store = new HistoryStore(factory, Options.Create(settings));
        var policy = new ConfigurableHistoryRetentionPolicy(settings);
        var archive = new SqliteHistoryArchive(factory, Options.Create(settings), policy);
        var monthStart = DateTimeOffset.UtcNow.AddMonths(-8);
        var year = monthStart.Year;
        var month = monthStart.Month;
        var days = new[] { 5, 12, 20 };
        var rows = new List<HistoryValue>();
        foreach (var day in days)
        {
            var start = new DateTimeOffset(year, month, day, 12, 0, 0, TimeSpan.Zero);
            for (var i = 0; i < 10; i++) rows.Add(new HistoryValue(1, start.ToUnixTimeMilliseconds() + i * 1000, i, TagQuality.Good));
        }
        await store.WriteRawAsync(rows, default);

        var result = await archive.ArchiveRawMonthAsync(year, month);

        Assert.True(result.Ok, string.Join("; ", result.Problems));
        Assert.Equal(3, result.PackageCount);
        Assert.Equal(30, result.SampleCount);
        Assert.False(File.Exists(factory.GetRawPath(year, month)));
        var catalog = await archive.ListAsync();
        Assert.Equal(3, catalog.Count);
        Assert.All(catalog.Entries, entry => Assert.Equal("day", entry.Granularity));
        Assert.All(days, day => Assert.True(File.Exists(Path.Combine(archive.ArchiveRoot, "packages", $"raw_{year:0000}{month:00}{day:00}.archive.zip"))));

        // 跨日读取自动合并 3 个日包。
        var from = new DateTimeOffset(year, month, days[0], 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        var to = new DateTimeOffset(year, month, days[^1], 23, 59, 59, TimeSpan.Zero).ToUnixTimeMilliseconds();
        var streamed = new List<HistoryValue>();
        await foreach (var row in store.ReadAsync([1], from, to, HistoryResolution.Raw, default)) streamed.Add(row);
        Assert.Equal(30, streamed.Count);
        var planner = new SqliteHistoryQueryPlanner(factory, Options.Create(settings), archive);
        var plan = planner.Plan([1], from, to, HistoryResolution.Raw, DateTimeOffset.UtcNow);
        Assert.Equal(3, plan.ArchivePackageCount);

        // 单个日包即可独立恢复为独立 SQLite 文件。
        var dayId = $"raw_{year:0000}{month:00}{days[1]:00}";
        var standaloneDir = Path.Combine(dir.Path, "day-standalone");
        var standalone = await archive.RestoreAsync(dayId, standaloneDir, overwrite: false);
        Assert.True(standalone.Ok, string.Join("; ", standalone.Problems));
        Assert.Equal(10, standalone.RestoredSamples);
        var dayDb = Path.Combine(standaloneDir, dayId + ".db");
        Assert.Equal(10, CountRows(dayDb, "HistoryValue"));

        // 恢复进在线历史库：日包合并回所属月库，只包含该日样本。
        var merged = await archive.RestoreAsync(dayId);
        Assert.True(merged.Ok, string.Join("; ", merged.Problems));
        var monthDb = factory.GetRawPath(year, month);
        Assert.True(File.Exists(monthDb));
        Assert.Equal(10, CountRows(monthDb, "HistoryValue"));
        var single = await store.QueryRawAsync([1],
            new DateTimeOffset(year, month, days[1], 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds(),
            new DateTimeOffset(year, month, days[1], 23, 59, 59, TimeSpan.Zero).ToUnixTimeMilliseconds(), default);
        Assert.Equal(10, single.Single().Points.Count);
    }

    [Fact]
    public async Task CleanupPreviewEnablesBackupBeforeDeleteAndProducesBeforeAfterCapacityReport()
    {
        using var dir = new TempDir();
        var settings = BaseSettings(dir.Path);
        settings.HistoryRetentionMonths = 3;
        settings.Agg5MinRetentionDays = 30;
        settings.AggHourRetentionDays = 30;
        settings.HistoryCleanupBackupKeep = 2;
        var factory = new HistoryDbFactory(Options.Create(settings));
        var policy = new ConfigurableHistoryRetentionPolicy(settings);
        var archive = new SqliteHistoryArchive(factory, Options.Create(settings), policy);
        var store = new HistoryStore(factory, Options.Create(settings), archive: archive, policy: policy);
        var now = DateTimeOffset.UtcNow;
        var old1 = new DateTimeOffset(now.AddMonths(-6).Year, now.AddMonths(-6).Month, 10, 12, 0, 0, TimeSpan.Zero);
        var old2 = new DateTimeOffset(now.AddMonths(-4).Year, now.AddMonths(-4).Month, 10, 12, 0, 0, TimeSpan.Zero);
        await WriteMonthAsync(store, old1, 40);
        await WriteMonthAsync(store, old2, 30);
        var aggTs = now.AddDays(-60).ToUnixTimeMilliseconds();
        await store.WriteAggregate5MinAsync([new AggregateValue(1, aggTs, 1, 1, 1, 1)], default);
        await store.WriteAggregateHourAsync([new AggregateValue(1, aggTs, 1, 1, 1, 1)], default);
        await store.WriteRawAsync([new HistoryValue(1, now.ToUnixTimeMilliseconds(), 1, TagQuality.Good)], default);

        var preview = await store.PreviewRetentionAsync(default);
        Assert.NotNull(preview);
        Assert.False(string.IsNullOrWhiteSpace(preview!.PreviewId));
        Assert.True(preview.ExpiresAt > now);
        Assert.Equal(2, preview.RawFilesToDelete);
        Assert.Equal(2, preview.RawFilesToArchive!.Count);
        Assert.Single(preview.AggregateFilesToChange!);
        Assert.StartsWith("agg_", preview.AggregateFilesToChange![0]);
        Assert.Equal(3, preview.CleanupBackupFiles);
        Assert.True(preview.EstimatedArchiveBytesAfter > 0);
        // 预览不产生任何副作用。
        Assert.True(File.Exists(factory.GetRawPath(old1.Year, old1.Month)));
        Assert.False(Directory.Exists(Path.Combine(archive.ArchiveRoot, "cleanup-backups")));

        var cleanup = await store.CleanupRetentionWithReportAsync(default);

        Assert.NotNull(cleanup);
        Assert.Empty(cleanup!.FailedFiles);
        Assert.True(cleanup.ScanComplete);
        Assert.Equal(2, cleanup.RawFilesDeleted);
        Assert.Equal(140, cleanup.RawSamplesDeleted);
        Assert.Equal(1, cleanup.Agg5MinRowsDeleted);
        Assert.Equal(1, cleanup.AggHourRowsDeleted);
        Assert.False(File.Exists(factory.GetRawPath(old1.Year, old1.Month)));
        Assert.False(File.Exists(factory.GetRawPath(old2.Year, old2.Month)));
        Assert.NotNull(cleanup.CleanupBackup);
        Assert.True(File.Exists(cleanup.CleanupBackup!.FullPath));
        Assert.Equal(3, cleanup.CleanupBackup.Files);
        Assert.Equal(142, cleanup.CleanupBackup.Rows); // 140 条原始样本 + 2 条已到期聚合行
        Assert.NotNull(cleanup.CapacityBefore);
        Assert.NotNull(cleanup.CapacityAfter);
        Assert.True(cleanup.CapacityBefore!.RawBytes > 0);
        // 两个到期月库被归档移出；仅保留当月原始库。
        Assert.True(cleanup.CapacityAfter!.RawBytes > 0 && cleanup.CapacityAfter.RawBytes < cleanup.CapacityBefore.RawBytes);
        Assert.True(File.Exists(factory.GetRawPath(now.Year, now.Month)));
        Assert.True(cleanup.CapacityAfter.ArchiveBytes > cleanup.CapacityBefore.ArchiveBytes);
        Assert.True(cleanup.CapacityAfter.TotalBytes >= 0);
        Assert.True(cleanup.FreedBytes >= 0);
        Assert.NotNull(cleanup.Archived);
        Assert.Equal(2, cleanup.Archived!.Count);
        Assert.All(cleanup.Archived, item => Assert.True(item.Ok, string.Join("; ", item.Problems)));
        Assert.Equal(2, (await archive.ListAsync()).Count);

        // 清理前快照可以独立恢复（仅凭备份 ZIP 本身）。
        var restoreDir = Path.Combine(dir.Path, "restore-precleanup");
        var restored = archive.RestoreFile(cleanup.CleanupBackup.FullPath, restoreDir);
        Assert.True(restored.Ok, string.Join("; ", restored.Problems));
        Assert.Equal(3, restored.RestoredFiles.Count);
        Assert.Equal(142, restored.RestoredSamples);
        var restoredRaw = restored.RestoredFiles.Single(x => x.StartsWith($"raw_{old1:yyyyMM}.db", StringComparison.Ordinal));
        Assert.Equal(80, CountRows(Path.Combine(restoreDir, restoredRaw), "HistoryValue"));
        Assert.True(File.Exists(Path.Combine(restoreDir, restored.RestoredFiles.Single(x => x.StartsWith("agg_", StringComparison.Ordinal)))));
        Assert.Single(archive.ListCleanupBackups());

        // 分层与容量视图：三层都出现，归档占用/压缩率/策略可查询。
        var tiers = new HistoryTierService(Options.Create(settings), store, archive, policy);
        var report = await tiers.GetReportAsync(now);
        Assert.Equal(3, report.Tiers.Count);
        Assert.Contains(report.Tiers, x => x.Tier == "Realtime");
        Assert.Contains(report.Tiers, x => x.Tier == "History");
        var archiveTier = report.Tiers.Single(x => x.Tier == "Archive");
        Assert.True(archiveTier.Bytes > 0);
        Assert.Equal(report.ArchiveBytes, archiveTier.Bytes);
        Assert.True(report.ArchiveOriginalBytes >= 140);
        Assert.InRange(report.ArchiveCompressionRatio, 0.001, 1.0);
        Assert.Equal(3, report.Policy.RawRetentionMonths);
        Assert.Empty(report.Warnings);
    }

    [Fact]
    public async Task MaintenanceCenterRequiresValidPreviewBeforeCleanupAndRejectsStalePlan()
    {
        using var dir = new TempDir();
        var settings = BaseSettings(dir.Path);
        settings.HistoryRetentionMonths = 1;
        settings.AggregationEnabled = false;
        var historyRoot = settings.HistoryRoot;
        var runtime = TestRuntime.Factory(settings.RuntimeDbPath!);
        var factory = new HistoryDbFactory(Options.Create(settings));
        var policy = new ConfigurableHistoryRetentionPolicy(settings);
        var archive = new SqliteHistoryArchive(factory, Options.Create(settings), policy);
        var history = new HistoryStore(factory, Options.Create(settings), archive: archive, policy: policy);
        var oldMonth = new DateTimeOffset(DateTimeOffset.UtcNow.AddMonths(-3).Year, DateTimeOffset.UtcNow.AddMonths(-3).Month, 10, 12, 0, 0, TimeSpan.Zero);
        await WriteMonthAsync(history, oldMonth, 20);
        var clockNow = DateTimeOffset.UtcNow;
        var freeBytes = (long)(100 * GiB);
        var monitor = new CapacityMonitorService(Options.Create(settings), NullLogger<CapacityMonitorService>.Instance,
            history: history, store: new CapacityHistoryStore(Path.Combine(dir.Path, CapacityHistoryStore.FileName)),
            clock: () => clockNow, diskProbe: _ => new DiskCapacity("vol", (long)(500 * GiB), freeBytes));
        var precheck = new MaintenancePrecheckService(Options.Create(settings), monitor, clock: () => clockNow,
            diskProbe: _ => new DiskCapacity("vol", (long)(500 * GiB), freeBytes),
            processMemory: () => 32L * 1024 * 1024, processorCount: () => 2);
        var exceptionLog = new DatabaseExceptionLog(Path.Combine(dir.Path, DatabaseExceptionLog.FileName));
        var state = new MaintenanceStateStore(Path.Combine(dir.Path, MaintenanceStateStore.FileName));
        var maintenance = new MaintenanceService(Options.Create(settings), history, NullLogger<MaintenanceService>.Instance,
            runtime, exceptionLog: exceptionLog, stateStore: state, archive: archive);
        var backupService = new BackupService(Options.Create(settings), NullLogger<BackupService>.Instance, history: history);
        var scheduler = new BackupScheduler(backupService, Options.Create(settings), NullLogger<BackupScheduler>.Instance);
        var tiers = new HistoryTierService(Options.Create(settings), history, archive, policy);
        var center = new MaintenanceCenterService(Options.Create(settings), NullLogger<MaintenanceCenterService>.Instance,
            monitor, history, precheck, new DatabaseIntegrityChecker(Options.Create(settings)), maintenance, scheduler,
            backupService, state, exceptionLog, () => clockNow, archive, policy, tiers);

        // 未预览直接清理：拒绝，且不删任何数据。
        await Assert.ThrowsAsync<MaintenancePreviewRequiredException>(() => center.RunRetentionCleanupAsync());
        Assert.True(File.Exists(factory.GetRawPath(oldMonth.Year, oldMonth.Month)));

        // 预演令牌错误：拒绝。
        var preview = await center.PreviewRetentionAsync();
        Assert.NotNull(preview);
        Assert.False(string.IsNullOrWhiteSpace(preview!.PreviewId));
        await Assert.ThrowsAsync<MaintenancePreviewStaleException>(() => center.RunRetentionCleanupAsync(default, "not-the-token"));

        // 预演后数据发生变化（多了一个到期月库）：旧预演失效，必须重新预演。
        var lateMonth = new DateTimeOffset(DateTimeOffset.UtcNow.AddMonths(-2).Year, DateTimeOffset.UtcNow.AddMonths(-2).Month, 10, 12, 0, 0, TimeSpan.Zero);
        await WriteMonthAsync(history, lateMonth, 5);
        await Assert.ThrowsAsync<MaintenancePreviewStaleException>(() => center.RunRetentionCleanupAsync(default, preview.PreviewId));

        var freshPreview = await center.PreviewRetentionAsync();
        var outcome = await center.RunRetentionCleanupAsync(default, freshPreview!.PreviewId);
        Assert.True(outcome.Ok, outcome.Error);
        var result = Assert.IsType<HistoryRetentionCleanupResult>(outcome.Result);
        Assert.Equal(2, result.RawFilesDeleted);
        Assert.NotNull(result.CleanupBackup);
        Assert.NotNull(result.CapacityAfter);
        Assert.False(File.Exists(factory.GetRawPath(oldMonth.Year, oldMonth.Month)));

        // 一次预演只对应一次清理：令牌已消费，再次清理必须重新预演。
        await Assert.ThrowsAsync<MaintenancePreviewRequiredException>(() => center.RunRetentionCleanupAsync());

        // 过期预演不可用：有效期过后必须重新预演。
        var preview2 = await center.PreviewRetentionAsync();
        Assert.NotNull(preview2);
        clockNow = clockNow.AddMinutes(settings.HistoryCleanupPreviewValidMinutes + 1);
        await Assert.ThrowsAsync<MaintenancePreviewRequiredException>(() => center.RunRetentionCleanupAsync(default, preview2!.PreviewId));

        var report = await center.GetHistoryTierReportAsync();
        Assert.Equal(3, report.Tiers.Count);
        Assert.NotNull(center.GetRetentionPolicy());
    }

    [Fact]
    public async Task ArchiveSizeThresholdTriggersProactiveSystemWatchWarning()
    {
        using var dir = new TempDir();
        var settings = BaseSettings(dir.Path);
        settings.HistoryArchiveSizeWarnGb = 0.000000001; // ≈1 字节，任何归档包都会越线
        settings.HistorySpoolWarnBytes = long.MaxValue;
        settings.BusBacklogWarn = int.MaxValue;
        settings.DiskFreeWarnGb = 0;
        var factory = new HistoryDbFactory(Options.Create(settings));
        var policy = new ConfigurableHistoryRetentionPolicy(settings);
        var archive = new SqliteHistoryArchive(factory, Options.Create(settings), policy);
        var store = new HistoryStore(factory, Options.Create(settings), archive: archive, policy: policy);
        var month = new DateTimeOffset(DateTimeOffset.UtcNow.AddMonths(-8).Year, DateTimeOffset.UtcNow.AddMonths(-8).Month, 15, 12, 0, 0, TimeSpan.Zero);
        await WriteMonthAsync(store, month, 30);
        Assert.True((await archive.ArchiveRawMonthAsync(month.Year, month.Month)).Ok);

        var watch = new SystemWatch(Options.Create(settings), new RealtimeBus(), new HistorySpool(settings.HistoryRoot),
            NullLogger<SystemWatch>.Instance,
            diskProbe: _ => new DiskCapacity("vol", 10L * 1024 * 1024 * 1024, 9L * 1024 * 1024 * 1024),
            history: store);
        var snapshot = watch.Evaluate();

        var warning = snapshot.Warnings.Single(x => x.Code == "history_archive_size_high");
        Assert.Contains("归档库占用", warning.Message);
        Assert.NotNull(snapshot.History);
        Assert.True(snapshot.History!.ArchiveBytes > 0);
        Assert.True(snapshot.History.ArchiveFiles >= 1);
        Assert.True(snapshot.History.TotalBytes >= snapshot.History.ArchiveBytes);
    }

    private static ScadaSettings BaseSettings(string root) => new()
    {
        ConfigDbPath = Path.Combine(root, "missing-config.db"),
        RuntimeDbPath = Path.Combine(root, "missing-runtime.db"),
        HistoryRoot = Path.Combine(root, "history"),
        BackupRoot = Path.Combine(root, "backups"),
        ReportsRoot = Path.Combine(root, "reports"),
        HistoryRetentionMonths = 6,
        Agg5MinRetentionDays = 365,
        AggHourRetentionDays = 0,
        AggregationEnabled = false,
        HistoryArchiveEnabled = true,
        HistoryArchiveAfterDays = 30,
        HistoryArchiveGranularity = HistoryArchiveGranularity.Month,
        HistoryCleanupBackupEnabled = true,
        HistoryCleanupBackupKeep = 2,
        HistoryCleanupPreviewValidMinutes = 15,
        HistorySpoolWarnBytes = long.MaxValue,
        BusBacklogWarn = int.MaxValue,
        DiskFreeWarnGb = 0
    };

    private static async Task WriteMonthAsync(HistoryStore store, DateTimeOffset month, int samplesPerTag)
    {
        var rows = new List<HistoryValue>();
        var start = month.ToUnixTimeMilliseconds();
        for (var i = 0; i < samplesPerTag; i++)
        {
            rows.Add(new HistoryValue(1, start + i * 1000L, 100d + i % 7, TagQuality.Good));
            rows.Add(new HistoryValue(2, start + i * 1000L, 200d + i % 5, TagQuality.Good));
        }
        await store.WriteRawAsync(rows, default);
    }

    private static long CountRows(string dbPath, string table)
    {
        using var connection = new SqliteConnection($"Data Source={dbPath};Mode=ReadOnly;Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM {table}";
        return Convert.ToInt64(command.ExecuteScalar());
    }

    private static double ScalarDouble(string dbPath, string sql)
    {
        using var connection = new SqliteConnection($"Data Source={dbPath};Mode=ReadOnly;Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToDouble(command.ExecuteScalar());
    }
}