using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Scada.Core;
using Scada.Core.Acquisition;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data;
using Scada.Engine.History;

namespace Scada.Engine.Maintenance;

/// <summary>
/// 结构化健康告警：除 code/message/severity 外，携带处理手册（runbook）链接、处置建议、关联 TraceId
/// 与诊断包入口，现场工程师无需登录数据库即可按建议排查。旧调用方不传后四个字段时保持兼容。
/// </summary>
public sealed record SystemWarning(string Code, string Message, string Severity = "warning",
    string? RunbookId = null, string? RunbookUrl = null, string? SuggestedAction = null, string? TraceId = null,
    string? DiagnosticBundleUrl = null);
public sealed record DiskCapacity(string Root, long? TotalBytes, long? FreeBytes);
public sealed record HistoryCapacity(
    DateTimeOffset CheckedAt, long TotalBytes, long RawBytes, long AggregateBytes, long JournalBytes,
    long SpoolBytes, long OtherBytes, int RawFiles, int AggregateFiles, bool ScanComplete, DiskCapacity Disk,
    double? GrowthBytesPerDay, double? DaysUntilDiskWarn,
    int RawRetentionMonths, int FiveMinuteRetentionDays, int HourRetentionDays,
    // 追加在末尾并带默认值：备份暂存与恢复/演练的临时空间预留（按数据体积估算），以及其中落在历史盘上的部分。
    long DataFootprintBytes = 0, long BackupStagingBytes = 0, long RestoreTempBytes = 0,
    long TempSpaceBytes = 0, long TempSpaceOnHistoryDiskBytes = 0,
    // 归档库（压缩归档包 + 清理前快照）占用；已计入 TotalBytes。
    long ArchiveBytes = 0, int ArchiveFiles = 0, bool ArchiveScanComplete = true);
public sealed record SystemSnapshot(
    IReadOnlyList<SystemWarning> Warnings, double FreeGb, long HistorySpoolBytes, int BusBacklog, long BusDropped,
    HistoryCapacity? History = null);

// 周期性评估磁盘、历史暂存与实时总线；阈值越界时 /health 转 degraded 并写一次日志。
// 总线丢弃按"本次检查新增"告警：累计值只做展示，否则一次抖动会让状态永远停在 degraded。
public sealed class SystemWatch(
    IOptions<ScadaSettings> settings,
    IRealtimeBus bus,
    HistorySpool spool,
    ILogger<SystemWatch> logger,
    TimeProvider? timeProvider = null,
    Func<string, DiskCapacity>? diskProbe = null,
    IHistoryBackend? history = null,
    IDbContextFactory<RuntimeDbContext>? runtime = null,
    IConfigSnapshot? config = null,
    IDeviceAcquisitionPaths? paths = null,
    HistoryWriterService? historyWriter = null,
    CapacityMonitorService? capacityMonitor = null) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);
    private const double BytesPerGb = 1024d * 1024 * 1024;
    // 预聚合正常滞后不超过一个周期（5 分钟）。超过该值说明 OEE/报警统计已经缺最近数据，
    // 但查询接口仍会返回"看起来合理"的数字——必须显式告警。
    private const long RollupLagWarnMs = 6 * 3_600_000L;
    private readonly TimeProvider _clock = timeProvider ?? TimeProvider.System;
    private readonly Queue<(DateTimeOffset At, long Bytes)> _sizes = new();
    private DateTimeOffset _lastSizeAt;
    // -1 表示未知（未启用或从未跑过），只在后台循环里更新；Evaluate 是同步的，不能查库。
    private long _rollupLagMs = -1;

    private volatile SystemSnapshot _current = new([], 0, 0, 0, 0);
    private readonly object _sync = new();
    private long _lastDropped, _lastHistoryRejected, _lastAlarmRejected, _lastSpoolRejected;
    private string _lastSignature = string.Empty;
    private bool _evaluated;

    // 首个周期之前也要有结果，否则启动后 30 秒内 /health 会声称一切正常。
    public SystemSnapshot Current
    {
        get
        {
            if (!_evaluated) return Evaluate();
            return _current;
        }
    }

    public SystemSnapshot Evaluate()
    {
        lock (_sync)
        {
            return EvaluateCore();
        }
    }

    private SystemSnapshot EvaluateCore()
    {
        var options = settings.Value;
        var warnings = new List<SystemWarning>();

        var configDisk = ProbeDisk(options.ConfigDbPath);
        var freeGb = Math.Round((configDisk.FreeBytes ?? 0) / BytesPerGb, 1);
        var history = MeasureHistory(options);
        if (config is not null)
            warnings.AddRange(HistorySizingPlan.Estimate(config.Devices, config.Tags, options).Warnings(options, history));
        if (!options.LocalCollectionEnabled)
        {
            warnings.Add(new(LocalCollection.DisabledHealthCode, LocalCollection.DisabledHealthMessage));
            if (config is not null)
            {
                var unassigned = config.Devices.Count(x => LocalCollection.IsActiveLocalEnabled(x, paths));
                if (unassigned > 0)
                    warnings.Add(new(LocalCollection.UnassignedHealthCode, LocalCollection.UnassignedHealthMessage(unassigned)));
            }
        }

        var spoolBytes = spool.PendingBytes;
        var backlog = bus.Backlog;
        var dropped = bus.DroppedTotal;
        var droppedDelta = dropped - _lastDropped;
        var historyRejected = bus.HistoryRejected;
        var historyDelta = historyRejected - _lastHistoryRejected;
        var alarmRejected = bus.LaneMetrics(RealtimeLane.Alarm).Rejected;
        var alarmDelta = alarmRejected - _lastAlarmRejected;
        var spoolRejected = spool.DroppedBatches;
        var spoolRejectedDelta = spoolRejected - _lastSpoolRejected;

        if (options.DiskFreeWarnGb > 0 && configDisk.FreeBytes is { } configFree && configFree / BytesPerGb < options.DiskFreeWarnGb)
        {
            warnings.Add(new("disk_low", $"可用磁盘 {freeGb:F1} GB，低于阈值 {options.DiskFreeWarnGb} GB"));
        }

        if (history.Disk.FreeBytes is null) warnings.Add(new("history_disk_unavailable", "无法读取历史目录所在磁盘的容量"));
        else if (options.DiskFreeWarnGb > 0 && history.Disk.FreeBytes.Value / BytesPerGb < options.DiskFreeWarnGb)
            warnings.Add(new("history_disk_low", $"历史磁盘可用 {history.Disk.FreeBytes.Value / BytesPerGb:F1} GB，低于阈值 {options.DiskFreeWarnGb} GB"));
        if (!history.ScanComplete) warnings.Add(new("history_capacity_unavailable", "历史目录容量扫描不完整，请检查目录权限和磁盘状态"));
        if (options.HistorySizeWarnGb > 0 && history.TotalBytes / BytesPerGb >= options.HistorySizeWarnGb)
            warnings.Add(new("history_size_high", $"历史目录占用 {history.TotalBytes / BytesPerGb:F2} GB，达到阈值 {options.HistorySizeWarnGb} GB"));
        // 归档库独立阈值：归档卷可能和在线库同盘也可能单独扩容，提前告警避免归档无限增长。
        if (options.HistoryArchiveSizeWarnGb > 0 && history.ArchiveBytes / BytesPerGb >= options.HistoryArchiveSizeWarnGb)
            warnings.Add(new("history_archive_size_high", $"归档库占用 {history.ArchiveBytes / BytesPerGb:F2} GB，达到阈值 {options.HistoryArchiveSizeWarnGb} GB"));
        // 优先使用容量监控基于近 7 天实测样本的预测；采样尚未就绪时退回进程内 24 小时净增长估算。
        var predicted = capacityMonitor?.CurrentForecast;
        var forecastDays = predicted?.DaysRemaining ?? history.DaysUntilDiskWarn;
        if (forecastDays is { } capacityDays)
        {
            var reserve = predicted is null ? history.TempSpaceOnHistoryDiskBytes / BytesPerGb : 0d;
            if (options.HistoryCapacityWarnDays > 0 && capacityDays <= options.HistoryCapacityWarnDays)
            {
                warnings.Add(new("history_capacity_forecast", reserve > 0
                    ? $"按近期历史净增长估算，约 {capacityDays:F1} 天后达到磁盘告警阈值（已为同盘备份暂存/恢复临时空间预留 {reserve:F1} GB）"
                    : $"按近期历史净增长估算，约 {capacityDays:F1} 天后达到磁盘告警阈值"));
            }
            if (options.HistoryCapacityCriticalDays > 0 && capacityDays <= options.HistoryCapacityCriticalDays)
            {
                var method = predicted?.Method == CapacityForecaster.MethodSevenDayRegression
                    ? "（按近 7 天实测增长预测）"
                    : predicted is not null ? "（按近期实测增长预测）" : "（按近期净增长估算）";
                warnings.Add(new("history_capacity_critical",
                    $"严重告警：预计剩余可用空间仅约 {capacityDays:F1} 天（阈值 {options.HistoryCapacityCriticalDays:F0} 天）{method}，请立即清理历史数据或扩容磁盘",
                    "critical"));
            }
        }
        if (history.TempSpaceOnHistoryDiskBytes > 0 && history.Disk.FreeBytes is { } historyFree && historyFree < history.TempSpaceOnHistoryDiskBytes)
            warnings.Add(new("history_temp_space_low", $"历史磁盘可用 {historyFree / BytesPerGb:F1} GB，不足同盘备份暂存/恢复临时空间预留 {history.TempSpaceOnHistoryDiskBytes / BytesPerGb:F1} GB"));

        if (spoolBytes > options.HistorySpoolWarnBytes)
        {
            warnings.Add(new("history_spool_backlog", $"历史暂存积压 {spoolBytes / 1024} KB，超过阈值 {options.HistorySpoolWarnBytes / 1024} KB，说明写库持续失败"));
        }
        var writer = historyWriter?.Diagnostics();
        if (writer is { Degraded: true })
        {
            warnings.Add(new("history_writer_degraded",
                $"历史写入降级：内存缓冲 {writer.PendingMemoryRecords}/{writer.MemoryMaxRecords} 条（{writer.PendingMemoryBytes} 字节，峰值 {writer.PeakMemoryRecords} 条），暂存待补 {writer.PendingSpoolRecords} 条，明确损失 {writer.Lost} 条，失败重试 {writer.RetryAttempts} 次（单分钟峰值 {writer.MaxRetryAttemptsPerMinute} 次）"));
        }
        // P1-7 故障注入可操作告警：磁盘写满、历史库文件损坏、机器时间回拨均明确分类，不只给出笼统“写入失败”。
        if (writer is { DiskFullFailures: > 0 })
        {
            warnings.Add(new("history_disk_full",
                $"历史库写入/暂存遇到磁盘空间不足（SQLITE_FULL、可用空间低于拒收门槛或暂存容量已达上限）{writer.DiskFullFailures} 次；请立即清理历史磁盘或扩容，期间内存淘汰/拒收会记录明确损失范围",
                "critical"));
        }
        if (writer is { CorruptDatabaseFailures: > 0 })
        {
            warnings.Add(new("history_db_corrupt",
                $"历史 SQLite 文件损坏/无法读取 {writer.CorruptDatabaseFailures} 次；写入已转入暂存保留，请检查完整性并移出损坏月库（保留原文件取证）后等待自动补传",
                "critical"));
        }
        if (writer is { ClockRollbacks: > 0 })
        {
            warnings.Add(new("history_clock_rollback",
                $"检测到机器时间回拨 {writer.ClockRollbacks} 次（最大 {writer.MaxClockRollbackMs / 1000d:0.#} 秒）；历史写入已启用单调时钟保护，退避/恢复不会被回拨卡死，请检查 NTP/系统时钟"));
        }

        if (backlog > options.BusBacklogWarn)
        {
            warnings.Add(new("bus_backlog", $"实时总线积压 {backlog} 条，超过阈值 {options.BusBacklogWarn} 条"));
        }

        if (droppedDelta > 0)
        {
            warnings.Add(new("bus_dropped", $"本次检查新增丢弃 {droppedDelta} 条采集值（累计 {dropped}），历史与报警可能缺数据"));
        }

        if (alarmDelta > 0)
        {
            warnings.Add(new("alarm_bus_rejected", $"报警订阅队列溢出，本次检查新增拒收 {alarmDelta} 条采样（累计 {alarmRejected}），可能漏掉报警边沿，请检查报警引擎积压"));
        }

        if (historyDelta > 0)
        {
            warnings.Add(new("history_bus_rejected", $"历史订阅在反压后仍拒收 {historyDelta} 条新采样（累计 {historyRejected}），趋势会留下缺口"));
        }

        if (spoolRejectedDelta > 0)
        {
            warnings.Add(new("history_spool_rejected", $"历史暂存拒收 {spoolRejectedDelta} 批（累计 {spoolRejected}），这些采样没有落盘，写库恢复后也无法补回"));
        }

        // 这两项是"需要人工处理"的持续状态而不是一次性事件，所以按累计值报而不是增量。
        if (spool.PruneFailures > 0)
        {
            warnings.Add(new("history_spool_prune_failed", $"淘汰旧分段失败 {spool.PruneFailures} 次（累计），文件可能被占用，暂存容量会一直偏高"));
        }

        if (spool.IsolateFailures > 0)
        {
            warnings.Add(new("history_spool_isolate_failed", $"损坏段隔离失败 {spool.IsolateFailures} 次（累计），该段会在每轮补传时重复报错"));
        }

        // 预聚合卡住时统计接口仍会返回数字，只是偷偷少了一段；这里让"少了"变成可见事件。
        var rollupLagMs = Interlocked.Read(ref _rollupLagMs);
        if (rollupLagMs > RollupLagWarnMs)
        {
            warnings.Add(new("rollup_lag", $"统计预聚合已滞后 {rollupLagMs / 3_600_000d:F1} 小时（阈值 {RollupLagWarnMs / 3_600_000d:F0} 小时），OEE 与报警统计可能缺少最近数据"));
        }

        _lastDropped = dropped;
        _lastHistoryRejected = historyRejected;
        _lastAlarmRejected = alarmRejected;
        _lastSpoolRejected = spoolRejected;
        var snapshot = new SystemSnapshot(warnings, freeGb, spoolBytes, backlog, dropped, history);
        _current = snapshot;
        _evaluated = true;
        return snapshot;
    }

    private DiskCapacity ProbeDisk(string path)
    {
        try
        {
            if (diskProbe is not null) return diskProbe(path);
            var fullPath = Path.GetFullPath(path);
            var root = DriveInfo.GetDrives().Where(drive => fullPath.StartsWith(drive.Name,
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                .OrderByDescending(drive => drive.Name.Length).FirstOrDefault()?.Name
                ?? Path.GetPathRoot(fullPath) ?? fullPath;
            var info = new DriveInfo(root);
            return new DiskCapacity(root, info.TotalSize, info.AvailableFreeSpace);
        }
        catch { return new DiskCapacity(string.Empty, null, null); }
    }

    private HistoryCapacity MeasureHistory(ScadaSettings options)
    {
        var usage = history?.MeasureUsage() ?? SqliteHistoryBackend.MeasureUsage(options.HistoryRoot);
        long spoolSize = 0;
        var spoolComplete = true;
        try
        {
            var spoolRoot = Path.Combine(options.HistoryRoot, "_spool");
            if (Directory.Exists(spoolRoot))
            {
                foreach (var path in Directory.EnumerateFiles(spoolRoot, "*", SearchOption.AllDirectories))
                {
                    try { spoolSize += new FileInfo(path).Length; }
                    catch (FileNotFoundException) { }
                    catch (DirectoryNotFoundException) { }
                    catch (IOException) { spoolComplete = false; }
                    catch (UnauthorizedAccessException) { spoolComplete = false; }
                }
            }
        }
        catch (IOException) { spoolComplete = false; }
        catch (UnauthorizedAccessException) { spoolComplete = false; }
        var raw = usage.RawBytes;
        var aggregate = usage.AggregateBytes;
        var journal = usage.JournalBytes;
        var other = usage.OtherBytes;
        var archive = usage.ArchiveBytes;
        var rawFiles = usage.RawFiles;
        var aggregateFiles = usage.AggregateFiles;
        var complete = usage.ScanComplete && usage.ArchiveScanComplete && spoolComplete;
        // 归档库与在线库一起计入历史总占用：压缩归档把在线冷数据换成更小的归档包，总量与增长预测都按真实磁盘足迹算。
        var total = raw + aggregate + journal + spoolSize + other + archive;
        var now = _clock.GetUtcNow();
        double? growth = null;
        if (complete)
        {
            while (_sizes.Count > 1 && now - _sizes.Peek().At > TimeSpan.FromHours(24)) _sizes.Dequeue();
            if (_sizes.Count == 0 || now - _lastSizeAt >= Interval)
            {
                _sizes.Enqueue((now, total));
                _lastSizeAt = now;
            }
            var first = _sizes.Peek();
            var elapsed = now - first.At;
            if (elapsed >= TimeSpan.FromMinutes(5)) growth = Math.Max(0, (total - first.Bytes) / elapsed.TotalDays);
        }
        var disk = ProbeDisk(options.HistoryRoot);
        // 暂存与恢复各约需一份数据体积的临时副本：备份暂存目录（整份副本）和恢复/演练解压目录（加密包另需解密后的临时 ZIP）。
        // 报表归档与密钥目录通常远小于历史，未计入；以 historyCapacity 字段给出明细。
        var dbBytes = FileBytes(options.ConfigDbPath) + FileBytes(DataServiceCollectionExtensions.ResolveRuntimePath(options));
        var footprint = total + dbBytes;
        var staging = footprint;
        var restore = footprint;
        var onHistoryDisk = (SameVolume(disk, ProbeDisk(options.BackupRoot)) ? staging : 0)
            + (SameVolume(disk, ProbeDisk(Path.GetTempPath())) ? restore : 0);
        double? days = complete && disk.FreeBytes is { } free && growth is > 0
            ? Math.Max(0, free - Math.Max(0, options.DiskFreeWarnGb) * BytesPerGb - onHistoryDisk) / growth.Value : null;
        return new HistoryCapacity(now, total, raw, aggregate, journal, spoolSize, other, rawFiles, aggregateFiles, complete,
            disk, growth, days, Math.Max(1, options.HistoryRetentionMonths), Math.Max(1, options.Agg5MinRetentionDays), Math.Max(0, options.AggHourRetentionDays),
            footprint, staging, restore, staging + restore, onHistoryDisk, archive, usage.ArchiveFiles, usage.ArchiveScanComplete);
    }

    // 只把与历史盘同卷（或卷信息未知）的临时空间计入历史盘余量；分盘部署时备份/临时盘各自核算。
    private static bool SameVolume(DiskCapacity history, DiskCapacity other)
    {
        if (string.IsNullOrEmpty(history.Root) || string.IsNullOrEmpty(other.Root)) return true;
        return string.Equals(history.Root, other.Root, StringComparison.OrdinalIgnoreCase);
    }

    private static long FileBytes(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return 0;
        long total = 0;
        foreach (var candidate in new[] { path, path + "-wal", path + "-shm" })
        {
            try
            {
                var info = new FileInfo(candidate);
                if (info.Exists) total += info.Length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return total;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        Report(Evaluate());
        using var timer = new PeriodicTimer(Interval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await RefreshRollupLagAsync(stoppingToken);
                    Report(Evaluate());
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "运维状态检查失败，下个周期重试");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // normal shutdown
        }
    }

    // 预聚合滞后只能在后台循环里查：Evaluate 是同步的，而 Current / /health 不能做同步 I/O。
    private async Task RefreshRollupLagAsync(CancellationToken ct)
    {
        if (runtime is null) return;
        try
        {
            await using var db = await runtime.CreateDbContextAsync(ct);
            var alarmTs = await db.AlarmRollups.MaxAsync(x => (long?)x.BucketTs, ct);
            var oeeTs = await db.OeeRollups.MaxAsync(x => (long?)x.BucketTs, ct);
            var latest = Math.Max(alarmTs ?? 0, oeeTs ?? 0);
            // 两张表都空说明从未跑过（新装或功能未启用），不算滞后。
            Interlocked.Exchange(ref _rollupLagMs, latest == 0 ? -1 : Math.Max(0, ScadaTime.NowMs() - latest));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogDebug(ex, "读取预聚合滞后失败，下个周期重试");
            Interlocked.Exchange(ref _rollupLagMs, -1);
        }
    }

    private void Report(SystemSnapshot snapshot)
    {
        var signature = string.Join("|", snapshot.Warnings.Select(x => x.Code).Order(StringComparer.Ordinal));
        if (signature == _lastSignature) return;

        foreach (var warning in snapshot.Warnings)
        {
            logger.LogWarning("运维告警[{Code}] {Message}", warning.Code, warning.Message);
        }

        if (snapshot.Warnings.Count == 0 && _lastSignature.Length > 0)
        {
            logger.LogInformation("运维告警已恢复：磁盘 {FreeGb} GB，历史暂存 {SpoolBytes} 字节，总线积压 {Backlog}", snapshot.FreeGb, snapshot.HistorySpoolBytes, snapshot.BusBacklog);
        }

        _lastSignature = signature;
    }
}
