using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data;
using Scada.Data.Infrastructure;
using Scada.Data.Maintenance;
using Scada.Engine.History;
using Scada.Engine.Maintenance;
using Scada.Engine.Realtime;
using HistoryValue = Scada.Core.Models.HistoryValue;

namespace Scada.Engine.Tests;

public sealed class CapacityForecastTests
{
    private const long DayMs = 86_400_000L;
    private const double GiB = 1024d * 1024 * 1024;

    [Fact]
    public void StableSevenDayLoadForecastErrorIsWithinTwentyPercent()
    {
        var now = new DateTimeOffset(2026, 12, 22, 0, 0, 0, TimeSpan.Zero);
        var end = now.ToUnixTimeMilliseconds();
        var start = end - 7 * DayMs;
        const double dailyGrowth = 2d * GiB;
        var samples = new List<CapacitySample>();
        for (var i = 0; i <= 84; i++)
        {
            var ts = start + i * 2 * 3_600_000L;
            var days = (ts - start) / (double)DayMs;
            // 稳定负载 + ±3% 的昼夜波动（相对单日增长），用来检验回归而不是两点差值。
            var noise = Math.Sin(i / 84d * Math.PI * 6) * 0.03 * dailyGrowth;
            var total = (long)Math.Round(100 * GiB + dailyGrowth * days + noise);
            samples.Add(Sample(ts, total, (long)(160 * GiB)));
        }

        var forecast = CapacityForecaster.Predict(samples, now, (long)(155 * GiB), (long)(500 * GiB),
            (long)(5 * GiB), 30, 7);

        Assert.Equal(CapacityForecaster.MethodSevenDayRegression, forecast.Method);
        Assert.True(forecast.Reliable);
        Assert.NotNull(forecast.DailyGrowthBytes);
        Assert.NotNull(forecast.WeeklyGrowthBytes);
        Assert.NotNull(forecast.DaysRemaining);
        var dailyError = Math.Abs(forecast.DailyGrowthBytes!.Value - dailyGrowth) / dailyGrowth;
        var weeklyError = Math.Abs(forecast.WeeklyGrowthBytes!.Value - dailyGrowth * 7) / (dailyGrowth * 7);
        var actualDays = (155 * GiB - 5 * GiB) / dailyGrowth;
        var daysError = Math.Abs(forecast.DaysRemaining!.Value - actualDays) / actualDays;
        Assert.True(dailyError < 0.05, $"daily growth error {dailyError:P1}");
        Assert.True(weeklyError < 0.05, $"weekly growth error {weeklyError:P1}");
        Assert.True(daysError < 0.20, $"remaining days error {daysError:P1} (predicted {forecast.DaysRemaining:F1}, actual {actualDays:F1})");
    }

    [Theory]
    [InlineData(55, CapacitySeverity.Warning)]
    [InlineData(17, CapacitySeverity.Critical)]
    [InlineData(155, CapacitySeverity.Ok)]
    public void ForecastSeverityWarnsAtThirtyDaysAndCriticallyAtSevenDays(long freeGiB, string expected)
    {
        var now = new DateTimeOffset(2026, 12, 22, 0, 0, 0, TimeSpan.Zero);
        var end = now.ToUnixTimeMilliseconds();
        var samples = new List<CapacitySample>
        {
            Sample(end - 7 * DayMs, (long)(100 * GiB), 0),
            Sample(end, (long)(114 * GiB), 0)
        };

        var forecast = CapacityForecaster.Predict(samples, now, (long)(freeGiB * GiB), (long)(500 * GiB),
            (long)(5 * GiB), 30, 7);

        Assert.Equal(expected, forecast.Severity);
        if (freeGiB == 55) Assert.InRange(forecast.DaysRemaining!.Value, 24.9, 25.1);
        if (freeGiB == 17) Assert.InRange(forecast.DaysRemaining!.Value, 5.9, 6.1);
        if (freeGiB == 155) Assert.InRange(forecast.DaysRemaining!.Value, 74.9, 75.1);
    }

    [Fact]
    public void ForecastStaysUnknownUntilEnoughSamplesAndNeverReportsNegativeGrowth()
    {
        var now = new DateTimeOffset(2026, 12, 22, 0, 0, 0, TimeSpan.Zero);
        var end = now.ToUnixTimeMilliseconds();
        var empty = CapacityForecaster.Predict([], now, 100 * (long)GiB, 500 * (long)GiB, 5 * (long)GiB, 30, 7);
        Assert.Equal(CapacitySeverity.Unknown, empty.Severity);
        Assert.Null(empty.DaysRemaining);

        var shrinking = new List<CapacitySample>
        {
            Sample(end - 7 * DayMs, 200 * (long)GiB, 0),
            Sample(end, 150 * (long)GiB, 0)
        };
        var flat = CapacityForecaster.Predict(shrinking, now, 100 * (long)GiB, 500 * (long)GiB, 5 * (long)GiB, 30, 7);
        Assert.Equal(0, flat.DailyGrowthBytes);
        Assert.Null(flat.DaysRemaining);
        Assert.Equal(CapacitySeverity.Ok, flat.Severity);

        Assert.Equal(CapacitySeverity.Warning, CapacityForecaster.Classify(30, 30, 7));
        Assert.Equal(CapacitySeverity.Critical, CapacityForecaster.Classify(7, 30, 7));
        Assert.Equal(CapacitySeverity.Ok, CapacityForecaster.Classify(30.01, 30, 7));
    }

    private static CapacitySample Sample(long ts, long total, long free) =>
        new(ts, total, 0, 0, 0, 0, 0, total, free, 500 * (long)GiB, true);
}

public sealed class CapacityMonitorTests
{
    [Fact]
    public async Task MonitorMeasuresDatabaseWalSpoolReportAndPersistsSamples()
    {
        using var dir = new TempDir();
        var historyRoot = Path.Combine(dir.Path, "history");
        var reportsRoot = Path.Combine(dir.Path, "reports");
        Directory.CreateDirectory(Path.Combine(historyRoot, "_spool"));
        Directory.CreateDirectory(reportsRoot);
        File.WriteAllBytes(Path.Combine(historyRoot, "raw_202612.db"), new byte[100]);
        File.WriteAllBytes(Path.Combine(historyRoot, "raw_202612.db-wal"), new byte[20]);
        File.WriteAllBytes(Path.Combine(historyRoot, "agg_2026.db"), new byte[50]);
        File.WriteAllBytes(Path.Combine(historyRoot, "misc.dat"), new byte[7]);
        File.WriteAllBytes(Path.Combine(historyRoot, "_spool", "pending.ndjson"), new byte[30]);
        File.WriteAllBytes(Path.Combine(reportsRoot, "report.pdf"), new byte[40]);
        var settings = new ScadaSettings
        {
            ConfigDbPath = Path.Combine(dir.Path, "scada.db"),
            RuntimeDbPath = Path.Combine(dir.Path, "runtime.db"),
            HistoryRoot = historyRoot,
            ReportsRoot = reportsRoot,
            BackupRoot = Path.Combine(dir.Path, "backups")
        };
        File.WriteAllBytes(settings.ConfigDbPath, new byte[11]);
        File.WriteAllBytes(settings.ConfigDbPath + "-wal", new byte[3]);
        File.WriteAllBytes(settings.RuntimeDbPath!, new byte[13]);
        File.WriteAllBytes(settings.RuntimeDbPath! + "-wal", new byte[2]);

        var now = new DateTimeOffset(2026, 12, 22, 8, 0, 0, TimeSpan.Zero);
        var store = new CapacityHistoryStore(Path.Combine(dir.Path, CapacityHistoryStore.FileName));
        var monitor = new CapacityMonitorService(Options.Create(settings), NullLogger<CapacityMonitorService>.Instance,
            history: null, spool: null, store: store, clock: () => now,
            diskProbe: _ => new DiskCapacity("vol", 1000, 400));

        var sample = monitor.Measure(now);

        Assert.Equal(150, sample.HistoryDbBytes);
        Assert.Equal(24, sample.SystemDbBytes);
        Assert.Equal(25, sample.WalBytes);
        Assert.Equal(30, sample.SpoolBytes);
        Assert.Equal(40, sample.ReportBytes);
        Assert.Equal(7, sample.OtherBytes);
        Assert.Equal(276, sample.TotalBytes);
        Assert.Equal(400, sample.DiskFreeBytes);
        Assert.True(sample.ScanComplete);

        await monitor.RefreshAsync();
        Assert.Single(store.Load());
        Assert.Single(new CapacityHistoryStore(store.FilePath).Load());

        // 文件增长后再采样：样本累积并进入温启动预测（<7 天标记不可靠，但已有日增长）。
        now = now.AddHours(1);
        File.WriteAllBytes(Path.Combine(historyRoot, "raw_202612.db"), new byte[460]);
        await monitor.RefreshAsync();
        var samples = store.Load();
        Assert.Equal(2, samples.Count);
        Assert.Equal(276, samples[0].TotalBytes);
        Assert.Equal(636, samples[^1].TotalBytes);
        Assert.Equal(CapacityForecaster.MethodWarmup, monitor.CurrentForecast.Method);
        Assert.False(monitor.CurrentForecast.Reliable);
        Assert.NotNull(monitor.CurrentForecast.DailyGrowthBytes);
        Assert.True(monitor.CurrentForecast.DailyGrowthBytes > 0);
    }
}

public sealed class SystemWatchCapacityAlertTests
{
    [Fact]
    public async Task SystemWatchEmitsCriticalAlertWhenForecastBelowSevenDays()
    {
        using var dir = new TempDir();
        var historyRoot = Path.Combine(dir.Path, "history");
        Directory.CreateDirectory(historyRoot);
        var shard = Path.Combine(historyRoot, "raw_202001.db");
        File.WriteAllBytes(shard, new byte[100]);
        var settings = new ScadaSettings
        {
            ConfigDbPath = Path.Combine(dir.Path, "scada.db"),
            RuntimeDbPath = Path.Combine(dir.Path, "runtime.db"),
            HistoryRoot = historyRoot,
            BackupRoot = Path.Combine(dir.Path, "backups"),
            ReportsRoot = Path.Combine(dir.Path, "reports"),
            DiskFreeWarnGb = 0,
            HistoryCapacityWarnDays = 30,
            HistoryCapacityCriticalDays = 7,
            HistorySpoolWarnBytes = 1024 * 1024,
            BusBacklogWarn = 1_000_000
        };
        var now = new DateTimeOffset(2026, 12, 22, 8, 0, 0, TimeSpan.Zero);
        long freeBytes = 1000;
        var store = new CapacityHistoryStore(Path.Combine(dir.Path, CapacityHistoryStore.FileName));
        var monitor = new CapacityMonitorService(Options.Create(settings), NullLogger<CapacityMonitorService>.Instance,
            history: null, spool: null, store: store, clock: () => now,
            diskProbe: _ => new DiskCapacity("vol", 1_000_000, freeBytes));
        await monitor.RefreshAsync();
        now = now.AddHours(1);
        File.WriteAllBytes(shard, new byte[200]);
        await monitor.RefreshAsync();

        // 1 小时增长 100 字节 → 24 小时 2400 字节；可用 1000 字节 ≈ 0.4 天，低于 7 天严重阈值。
        var forecast = monitor.CurrentForecast;
        Assert.NotNull(forecast.DaysRemaining);
        Assert.InRange(forecast.DaysRemaining!.Value, 0.3, 0.5);
        Assert.Equal(CapacitySeverity.Critical, forecast.Severity);

        var watch = new SystemWatch(Options.Create(settings), new RealtimeBus(), new HistorySpool(historyRoot),
            NullLogger<SystemWatch>.Instance,
            diskProbe: _ => new DiskCapacity("vol", 1_000_000, freeBytes), capacityMonitor: monitor);
        var snapshot = watch.Evaluate();
        var critical = snapshot.Warnings.Single(x => x.Code == "history_capacity_critical");
        Assert.Equal(CapacitySeverity.Critical, critical.Severity);
        Assert.Contains("严重告警", critical.Message);
        Assert.Contains(snapshot.Warnings, x => x.Code == "history_capacity_forecast");
    }
}

public sealed class HistoryRetentionPreviewTests
{
    [Fact]
    public async Task PreviewMatchesCleanupAndCleanupKeepsRetentionPeriodRows()
    {
        using var dir = new TempDir();
        var settings = Settings(dir.Path, aggregationEnabled: false);
        var factory = new HistoryDbFactory(Options.Create(settings));
        var store = new HistoryStore(factory);
        var now = DateTimeOffset.UtcNow;
        var oldMonth = now.AddMonths(-3);
        var oldTs = oldMonth.ToUnixTimeMilliseconds();
        await store.WriteRawAsync([
            new HistoryValue(1, oldTs, 1, TagQuality.Good),
            new HistoryValue(1, oldTs + 1000, 2, TagQuality.Good)
        ], default);
        await store.WriteRawAsync([new HistoryValue(1, now.ToUnixTimeMilliseconds(), 3, TagQuality.Good)], default);

        var agg5Cutoff = now.AddDays(-7).ToUnixTimeMilliseconds();
        agg5Cutoff -= agg5Cutoff % PendingAggregation.HourMs;
        var expired5 = agg5Cutoff - PendingAggregation.HourMs;       // 截止前 1 小时
        var boundary5 = agg5Cutoff;                                   // 恰在截止点：必须保留
        var recent5 = now.AddHours(-1).ToUnixTimeMilliseconds();
        var oldHour = now.AddDays(-40).ToUnixTimeMilliseconds();
        var recentHour = now.AddDays(-10).ToUnixTimeMilliseconds();
        await store.WriteAggregate5MinAsync([
            new AggregateValue(1, expired5, 1, 1, 1, 1),
            new AggregateValue(1, boundary5, 2, 2, 2, 1),
            new AggregateValue(1, recent5, 3, 3, 3, 1)
        ], default);
        await store.WriteAggregateHourAsync([
            new AggregateValue(1, oldHour, 1, 1, 1, 1),
            new AggregateValue(1, recentHour, 2, 2, 2, 1)
        ], default);

        var preview = await store.PreviewRetentionAsync(default);
        Assert.NotNull(preview);
        Assert.Equal(1, preview!.RawFilesToDelete);
        Assert.Equal(2, preview.RawSamplesToDelete);
        Assert.True(preview.RawBytesToDelete > 0);
        Assert.Equal(1, preview.Agg5MinRowsToDelete);
        Assert.Equal(1, preview.AggHourRowsToDelete);
        Assert.Equal(4, preview.TotalRowsToDelete);
        Assert.True(preview.ScanComplete);

        var cleanup = await store.CleanupRetentionWithReportAsync(default);
        Assert.NotNull(cleanup);
        Assert.Equal(preview.RawFilesToDelete, cleanup!.RawFilesDeleted);
        Assert.Equal(preview.RawSamplesToDelete, cleanup.RawSamplesDeleted);
        Assert.Equal(preview.Agg5MinRowsToDelete, cleanup.Agg5MinRowsDeleted);
        Assert.Equal(preview.AggHourRowsToDelete, cleanup.AggHourRowsDeleted);
        Assert.Empty(cleanup.FailedFiles);
        Assert.False(File.Exists(factory.GetRawPath(oldMonth.Year, oldMonth.Month)));
        Assert.True(File.Exists(factory.GetRawPath(now.Year, now.Month)));

        // 保留期内（含截止点整点）的数据不会被删除。
        var recentRaw = await store.QueryRawAsync([1], now.AddHours(-1).ToUnixTimeMilliseconds(), now.AddHours(1).ToUnixTimeMilliseconds(), default);
        Assert.Equal(3, recentRaw.Single().Points.Single().Value);
        await using (var agg = factory.CreateAggregate(now.Year))
        {
            var rows = await agg.Agg5Min.AsNoTracking().OrderBy(x => x.Ts).Select(x => x.Ts).ToListAsync();
            Assert.Equal(new long[] { boundary5, recent5 }, rows.ToArray());
            var hours = await agg.AggHour.AsNoTracking().Select(x => x.Ts).ToListAsync();
            Assert.Equal(new[] { recentHour }, hours.ToArray());
        }

        // 预演不删除任何数据：删除后再次预演应为 0。
        var after = await store.PreviewRetentionAsync(default);
        Assert.Equal(0, after!.RawFilesToDelete);
        Assert.Equal(0, after.Agg5MinRowsToDelete);
        Assert.Equal(0, after.AggHourRowsToDelete);
    }

    [Fact]
    public async Task PreviewDefersOldRawShardWithPendingAggregationWindow()
    {
        using var dir = new TempDir();
        var settings = Settings(dir.Path, aggregationEnabled: true);
        var factory = new HistoryDbFactory(Options.Create(settings));
        var store = new HistoryStore(factory);
        var oldMonth = DateTimeOffset.UtcNow.AddMonths(-3);
        await store.WriteRawAsync([new HistoryValue(1, oldMonth.ToUnixTimeMilliseconds(), 1, TagQuality.Good)], default);
        await using (var raw = factory.CreateRaw(oldMonth.Year, oldMonth.Month))
        {
            raw.PendingAggregations.Add(new PendingAggregation
            {
                WindowMs = PendingAggregation.FiveMinuteMs,
                Ts = oldMonth.ToUnixTimeMilliseconds(),
                Revision = 1
            });
            await raw.SaveChangesAsync();
        }

        var preview = await store.PreviewRetentionAsync(default);
        Assert.Empty(preview!.RawFiles);
        Assert.Single(preview.RawDeferredFiles);
        Assert.True(preview.RawDeferredPendingWindows > 0);
        var cleanup = await store.CleanupRetentionWithReportAsync(default);
        Assert.Single(cleanup!.RawFilesDeferred);
        Assert.Equal(0, cleanup.RawFilesDeleted);
        Assert.True(File.Exists(factory.GetRawPath(oldMonth.Year, oldMonth.Month)));
    }

    private static ScadaSettings Settings(string root, bool aggregationEnabled) => new()
    {
        ConfigDbPath = Path.Combine(root, "missing-config.db"),
        HistoryRoot = Path.Combine(root, "history"),
        BackupRoot = Path.Combine(root, "backups"),
        HistoryRetentionMonths = 1,
        Agg5MinRetentionDays = 7,
        AggHourRetentionDays = 30,
        AggregationEnabled = aggregationEnabled
    };
}

public sealed class MaintenanceCenterTests
{
    private const double GiB = 1024d * 1024 * 1024;

    [Fact]
    public async Task PrecheckReportsDiskSpaceAndRuntimeLoad()
    {
        using var dir = new TempDir();
        long freeBytes = (long)(4 * GiB);
        var settings = new ScadaSettings
        {
            ConfigDbPath = Path.Combine(dir.Path, "scada.db"),
            HistoryRoot = Path.Combine(dir.Path, "history"),
            BackupRoot = Path.Combine(dir.Path, "backups"),
            DiskFreeWarnGb = 5,
            HistoryCapacityWarnDays = 30,
            HistoryCapacityCriticalDays = 7
        };
        var probe = new MaintenancePrecheckService(Options.Create(settings), diskProbe: _ => new DiskCapacity("vol", 1000L * (long)GiB, freeBytes),
            processMemory: () => 64L * 1024 * 1024, processorCount: () => 4);

        var low = probe.Check();
        Assert.False(low.CanRunHeavy);
        var disk = low.Items.Single(x => x.Code == "disk_space");
        Assert.True(disk.Blocking);
        Assert.False(disk.Ok);
        Assert.Equal(CapacitySeverity.Critical, disk.Severity);
        Assert.Contains(low.Items, x => x.Code == "process_load" && x.Ok);

        freeBytes = (long)(100 * GiB);
        var healthy = probe.Check();
        Assert.True(healthy.CanRunHeavy);
        Assert.True(healthy.Items.Single(x => x.Code == "disk_space").Ok);

        var busy = probe.Check(maintenanceBusy: true);
        Assert.False(busy.CanRunHeavy);
        Assert.Contains(busy.Items, x => x.Code == "maintenance_busy" && x.Blocking);

        var warningForecast = new CapacityForecast(DateTimeOffset.UtcNow, 2 * GiB, 14 * GiB, CapacityForecaster.MethodSevenDayRegression,
            true, 84, 7, null, null, (long)(60 * GiB), (long)(500 * GiB), (long)(5 * GiB), 20, CapacitySeverity.Warning, 30, 7);
        var warned = probe.Check(measured: new CapacitySample(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), 0, 0, 0, 0, 0, 0, 0,
            (long)(100 * GiB), (long)(500 * GiB), true), forecast: warningForecast);
        Assert.True(warned.CanRunHeavy);
        Assert.Contains(warned.Items, x => x.Code == "disk_forecast" && x.Severity == CapacitySeverity.Warning && !x.Blocking);
    }

    [Fact]
    public async Task MaintenanceFailureRecordsExceptionAndRecoveryPath()
    {
        using var dir = new TempDir();
        var settings = new ScadaSettings
        {
            ConfigDbPath = Path.Combine(dir.Path, "missing-config.db"),
            HistoryRoot = Path.Combine(dir.Path, "history"),
            BackupRoot = Path.Combine(dir.Path, "backups"),
            FullBackupIntervalHours = 0
        };
        var exceptionLog = new DatabaseExceptionLog(Path.Combine(dir.Path, DatabaseExceptionLog.FileName));
        var state = new MaintenanceStateStore(Path.Combine(dir.Path, MaintenanceStateStore.FileName));
        await using var runtimeConnection = TestRuntime.Open();
        var runtime = TestRuntime.Factory(runtimeConnection);
        var service = new MaintenanceService(Options.Create(settings), new FailingHistoryBackend(), NullLogger<MaintenanceService>.Instance,
            runtime, exceptionLog: exceptionLog, stateStore: state);

        var report = await service.RunOnceAsync(default);

        Assert.False(report.Ok);
        var failed = report.Steps.Single(x => !x.Ok);
        Assert.Equal("history-retention", failed.Step);
        var exception = Assert.Single(report.Exceptions);
        Assert.Equal("history-retention", exception.Stage);
        Assert.NotEmpty(exception.RecoveryPath);
        Assert.Contains(exception.RecoveryPath, step => step.Contains("BackupTool", StringComparison.Ordinal));
        Assert.Contains(exceptionLog.List(), item => item.Id == exception.Id && item.Operation == "数据库维护");
        // 失败不阻断后续步骤（清理审计日志仍照常执行）。
        Assert.Contains(report.Steps, step => step.Step == "cleanup-operation-logs" && step.Ok);
    }

    [Fact]
    public async Task CenterOverviewIntegrityCheckRetentionAndPrecheckBlocking()
    {
        using var dir = new TempDir();
        var historyRoot = Path.Combine(dir.Path, "history");
        var settings = new ScadaSettings
        {
            ConfigDbPath = Path.Combine(dir.Path, "scada.db"),
            RuntimeDbPath = Path.Combine(dir.Path, "runtime.db"),
            HistoryRoot = historyRoot,
            BackupRoot = Path.Combine(dir.Path, "backups"),
            ReportsRoot = Path.Combine(dir.Path, "reports"),
            HistoryRetentionMonths = 1,
            Agg5MinRetentionDays = 7,
            AggHourRetentionDays = 30,
            AggregationEnabled = false,
            CapacitySampleIntervalSeconds = 300,
            DiskFreeWarnGb = 5,
            HistoryCapacityWarnDays = 30,
            HistoryCapacityCriticalDays = 7
        };
        var runtime = TestRuntime.Factory(settings.RuntimeDbPath!);
        var factory = new HistoryDbFactory(Options.Create(settings));
        var history = new HistoryStore(factory);
        var oldMonth = DateTimeOffset.UtcNow.AddMonths(-3);
        await history.WriteRawAsync([new HistoryValue(1, oldMonth.ToUnixTimeMilliseconds(), 1, TagQuality.Good)], default);

        var now = new DateTimeOffset(2026, 12, 22, 8, 0, 0, TimeSpan.Zero);
        var freeBytes = (long)(100 * GiB);
        var monitor = new CapacityMonitorService(Options.Create(settings), NullLogger<CapacityMonitorService>.Instance,
            history: history, store: new CapacityHistoryStore(Path.Combine(dir.Path, CapacityHistoryStore.FileName)),
            clock: () => now, diskProbe: _ => new DiskCapacity("vol", (long)(500 * GiB), freeBytes));
        var precheck = new MaintenancePrecheckService(Options.Create(settings), monitor, clock: () => now,
            diskProbe: _ => new DiskCapacity("vol", (long)(500 * GiB), freeBytes),
            processMemory: () => 32L * 1024 * 1024, processorCount: () => 2);
        var exceptionLog = new DatabaseExceptionLog(Path.Combine(dir.Path, DatabaseExceptionLog.FileName));
        var state = new MaintenanceStateStore(Path.Combine(dir.Path, MaintenanceStateStore.FileName));
        var maintenance = new MaintenanceService(Options.Create(settings), history, NullLogger<MaintenanceService>.Instance,
            runtime, exceptionLog: exceptionLog, stateStore: state);
        var backupService = new BackupService(Options.Create(settings), NullLogger<BackupService>.Instance, history: history);
        var scheduler = new BackupScheduler(backupService, Options.Create(settings), NullLogger<BackupScheduler>.Instance);
        var center = new MaintenanceCenterService(Options.Create(settings), NullLogger<MaintenanceCenterService>.Instance,
            monitor, history, precheck, new DatabaseIntegrityChecker(Options.Create(settings)), maintenance, scheduler,
            backupService, state, exceptionLog, () => now);

        var overview = center.GetOverview();
        Assert.True(overview.Capacity.HistoryDbBytes > 0);
        Assert.True(overview.Capacity.SystemDbBytes > 0);
        Assert.Equal((long)(100 * GiB), overview.Capacity.DiskFreeBytes);
        Assert.NotNull(overview.Precheck);
        Assert.Equal(30, overview.Forecast.WarnDays);
        Assert.Equal(7, overview.Forecast.CriticalDays);

        var preview = await center.PreviewRetentionAsync();
        Assert.NotNull(preview);
        Assert.Equal(1, preview!.RawFilesToDelete);

        var cleanup = await center.RunRetentionCleanupAsync();
        Assert.True(cleanup.Ok);
        Assert.False(cleanup.Blocked);
        var cleanupResult = Assert.IsType<HistoryRetentionCleanupResult>(cleanup.Result);
        Assert.Equal(1, cleanupResult.RawFilesDeleted);
        Assert.NotNull(center.GetOverview().Retention.LastCleanup);
        var lastOp = center.GetOverview().RecentOperations.First();
        Assert.Equal("retention-cleanup", lastOp.Kind);
        Assert.True(lastOp.Ok);

        var integrity = await center.CheckIntegrityAsync();
        Assert.True(integrity.Ok);
        Assert.NotNull(center.GetOverview().LastIntegrityCheck);

        // 写入一个损坏的历史库：完整性检查失败应生成异常处理报告与恢复路径。
        Directory.CreateDirectory(historyRoot);
        File.WriteAllText(Path.Combine(historyRoot, "raw_202001.db"), "this is not a sqlite database");
        var corrupted = await center.CheckIntegrityAsync();
        Assert.False(corrupted.Ok);
        Assert.NotNull(corrupted.ExceptionId);
        Assert.NotEmpty(corrupted.RecoveryPath);
        Assert.Contains(center.GetOverview().OpenExceptions, x => x.Id == corrupted.ExceptionId && x.Stage == "history:raw_202001.db");
        File.Delete(Path.Combine(historyRoot, "raw_202001.db"));

        // 低磁盘时“立即维护”被前置检查阻塞并留下恢复路径。
        freeBytes = (long)GiB;
        var blocked = await center.RunFullMaintenanceAsync();
        Assert.False(blocked.Ok);
        Assert.True(blocked.Blocked);
        Assert.NotNull(blocked.ExceptionId);
        Assert.Contains(blocked.Precheck.Items, x => x.Code == "disk_space" && x.Blocking);
        Assert.NotEmpty(blocked.RecoveryPath);
        Assert.Contains(center.GetOverview().OpenExceptions, x => x.Id == blocked.ExceptionId);

        // 磁盘恢复后全量维护成功执行。
        freeBytes = (long)(100 * GiB);
        var run = await center.RunFullMaintenanceAsync();
        Assert.True(run.Ok, run.Error);
        Assert.False(run.Blocked);
        Assert.Contains(center.GetOverview().RecentOperations, x => x.Kind == "full-maintenance" && x.Ok);
    }

    [Fact]
    public async Task IntegrityCheckAndRetentionCleanupRunWhileHistoryWritesContinue()
    {
        using var dir = new TempDir();
        var settings = new ScadaSettings
        {
            ConfigDbPath = Path.Combine(dir.Path, "scada.db"),
            HistoryRoot = Path.Combine(dir.Path, "history"),
            BackupRoot = Path.Combine(dir.Path, "backups"),
            AggregationEnabled = false,
            HistoryRetentionMonths = 1,
            Agg5MinRetentionDays = 7
        };
        var factory = new HistoryDbFactory(Options.Create(settings));
        var history = new HistoryStore(factory);
        var checker = new DatabaseIntegrityChecker(Options.Create(settings));
        var now = DateTimeOffset.UtcNow;
        var baseTs = now.AddMinutes(-1).ToUnixTimeMilliseconds();
        var written = 0;
        var writerError = (Exception?)null;
        using var cts = new CancellationTokenSource();
        var writer = Task.Run(async () =>
        {
            try
            {
                for (var i = 0; i < 120; i++)
                {
                    await history.WriteRawAsync([new HistoryValue(1, baseTs + i, i, TagQuality.Good)], cts.Token);
                    Interlocked.Increment(ref written);
                    await Task.Delay(2, cts.Token);
                }
            }
            catch (Exception ex) { writerError = ex; }
        });

        while (Volatile.Read(ref written) < 5) await Task.Delay(5);
        var integrity = await checker.CheckAsync(default);
        var preview = await history.PreviewRetentionAsync(default);
        var cleaned = await history.CleanupRetentionWithReportAsync(default);
        var countDuring = Volatile.Read(ref written);
        await writer.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Null(writerError);
        Assert.True(integrity.Databases.All(x => x.Ok), string.Join(";", integrity.Databases.SelectMany(x => x.Problems)));
        Assert.NotNull(preview);
        Assert.NotNull(cleaned);
        Assert.Equal(120, written);
        Assert.True(countDuring >= 5);
        var series = await history.QueryRawAsync([1], baseTs, baseTs + 200, default);
        Assert.Equal(120, series.Single().Points.Count);
    }

    private sealed class FailingHistoryBackend : IHistoryBackend
    {
        public Task CleanupRetentionAsync(CancellationToken cancellationToken) => throw new IOException("simulated retention failure");
        public Task<HistoryRetentionCleanupResult?> CleanupRetentionWithReportAsync(CancellationToken cancellationToken) => throw new IOException("simulated retention failure");
        public HistoryStoreUsage MeasureUsage() => new(0, 0, 0, 0, 0, 0, true);
        public Task<IReadOnlyList<string>> PackBackupAsync(string stagingHistoryDirectory, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<string>>([]);
        public IReadOnlyList<HistoryReplicaCursor> GetReplicaCursors() => [];
        public HistoryReplicaRows ReadReplica(string file, string table, long after, int limit) => new(file, table, []);
        public void ApplyReplica(HistoryReplicaRows batch) { }
        public Task<IReadOnlyList<HistoryPendingWindow>> ListPendingWindowsAsync(bool raw, long latestStartInclusive, int batchSize, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<HistoryPendingWindow>>([]);
        public Task AcknowledgePendingWindowAsync(HistoryPendingWindow window, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<bool> HasPendingRawWindowsAsync(long fromInclusive, long toExclusive, CancellationToken cancellationToken) => Task.FromResult(false);
        public Task WriteRawAsync(IReadOnlyCollection<HistoryValue> values, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<IReadOnlyList<HistorySeries>> QueryRawAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<HistorySeries>>([]);
        public Task WriteAggregate5MinAsync(IReadOnlyCollection<AggregateValue> values, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task WriteAggregateHourAsync(IReadOnlyCollection<AggregateValue> values, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<IReadOnlyList<HistorySeries>> QueryAggregate5MinAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<HistorySeries>>([]);
        public Task<IReadOnlyList<HistorySeries>> QueryAggregateHourAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<HistorySeries>>([]);
        public Task<IReadOnlyList<AggregateValue>> QueryRawAggregatesAsync(long from, long to, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<AggregateValue>>([]);
        public Task<IReadOnlyList<AggregateValue>> Query5MinAggregatesAsync(long from, long to, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<AggregateValue>>([]);
        public Task<IReadOnlyList<AggregatePoint>> QueryHourAggregatePointsAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<AggregatePoint>>([]);
        public Task<IReadOnlyList<AggregatePoint>> QueryAggregatePointsAsync(IReadOnlyCollection<int> tagIds, long from, long to, HistoryResolution resolution, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<AggregatePoint>>([]);
        public Task WriteGatewayHistoryAsync(IReadOnlyCollection<HistoryValue> values, CancellationToken cancellationToken) => Task.CompletedTask;
        public async IAsyncEnumerable<HistoryValue> ReadAsync(IReadOnlyCollection<int> tagIds, long from, long to, HistoryResolution resolution,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.CompletedTask;
            yield break;
        }
    }
}