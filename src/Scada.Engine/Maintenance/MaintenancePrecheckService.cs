using System.Diagnostics;
using Microsoft.Extensions.Options;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Engine.History;

namespace Scada.Engine.Maintenance;

/// <summary>
/// 维护操作前置检查：磁盘空间（当前余量、容量预测）与运行负载（历史查询并发、总线积压、暂存积压、写入降级）。
/// 只读检查不阻断采集；Blocking 项用于阻止"立即维护"这类会额外占用磁盘/IO 的重操作。
/// </summary>
public sealed class MaintenancePrecheckService(
    IOptions<ScadaSettings> options,
    CapacityMonitorService? capacityMonitor = null,
    HistoryQueryService? historyQuery = null,
    IRealtimeBus? bus = null,
    HistorySpool? spool = null,
    HistoryWriterService? historyWriter = null,
    Func<string, DiskCapacity>? diskProbe = null,
    Func<long>? processMemory = null,
    Func<int>? processorCount = null,
    Func<DateTimeOffset>? clock = null)
{
    private const double BytesPerGb = 1024d * 1024 * 1024;
    private readonly ScadaSettings _settings = options.Value;
    private readonly Func<DateTimeOffset> _clock = clock ?? (() => DateTimeOffset.UtcNow);
    private readonly Func<string, DiskCapacity> _diskProbe = diskProbe ?? DefaultProbe;
    private readonly Func<long> _processMemory = processMemory ?? (() => Process.GetCurrentProcess().WorkingSet64);
    private readonly Func<int> _processorCount = processorCount ?? (() => Environment.ProcessorCount);

    public MaintenancePrecheckReport Check(bool maintenanceBusy = false, CapacitySample? measured = null, CapacityForecast? forecast = null)
    {
        var now = _clock();
        var sample = measured ?? MeasureFallback(now);
        var prediction = forecast ?? capacityMonitor?.ForecastWith(sample)
            ?? CapacityForecaster.Predict([sample], now, sample.DiskFreeBytes, sample.DiskTotalBytes,
                (long)(Math.Max(0, _settings.DiskFreeWarnGb) * BytesPerGb),
                _settings.HistoryCapacityWarnDays, _settings.HistoryCapacityCriticalDays);
        var load = GetLoad(maintenanceBusy);
        var items = new List<MaintenancePrecheckItem>();

        var warnBytes = (long)(Math.Max(0, _settings.DiskFreeWarnGb) * BytesPerGb);
        if (sample.DiskTotalBytes <= 0 && sample.DiskFreeBytes <= 0)
        {
            items.Add(new("disk_space", "disk", false, true, CapacitySeverity.Warning, "无法读取历史盘容量，维护前请确认磁盘状态"));
        }
        else
        {
            var freeGb = sample.DiskFreeBytes / BytesPerGb;
            var diskOk = sample.DiskFreeBytes >= warnBytes;
            items.Add(new("disk_space", "disk", diskOk, !diskOk,
                diskOk ? CapacitySeverity.Ok : CapacitySeverity.Critical,
                diskOk
                    ? $"历史盘剩余 {freeGb:F1} GB，满足维护要求（阈值 {_settings.DiskFreeWarnGb:F0} GB）"
                    : $"历史盘仅剩 {freeGb:F1} GB，低于阈值 {_settings.DiskFreeWarnGb:F0} GB，已阻止会额外占用磁盘的重维护"));
        }

        if (prediction.Severity is CapacitySeverity.Warning or CapacitySeverity.Critical && prediction.DaysRemaining is { } days)
        {
            items.Add(new("disk_forecast", "disk", false, false, prediction.Severity,
                prediction.Severity == CapacitySeverity.Critical
                    ? $"严重告警：预计仅剩约 {days:F1} 天可用（阈值 {_settings.HistoryCapacityCriticalDays:F0} 天）"
                    : $"预警：预计剩余约 {days:F1} 天可用（阈值 {_settings.HistoryCapacityWarnDays:F0} 天）"));
        }
        else
        {
            items.Add(new("disk_forecast", "disk", true, false, CapacitySeverity.Ok,
                prediction.DaysRemaining is { } remaining ? $"预计剩余约 {remaining:F1} 天可用" : "容量预测数据积累中或无正增长"));
        }

        var maxQueries = Math.Max(1, _settings.HistoryQueryMaxConcurrent);
        var queriesOk = load.ActiveHistoryQueries < maxQueries;
        items.Add(new("history_queries", "load", queriesOk, !queriesOk,
            queriesOk ? CapacitySeverity.Ok : CapacitySeverity.Critical,
            $"历史查询并发 {load.ActiveHistoryQueries}/{maxQueries}"));

        var busOk = load.BusBacklog <= _settings.BusBacklogWarn;
        items.Add(new("bus_backlog", "load", busOk, false, busOk ? CapacitySeverity.Ok : CapacitySeverity.Warning,
            busOk ? $"实时总线积压 {load.BusBacklog} 条" : $"实时总线积压 {load.BusBacklog} 条，超过阈值 {_settings.BusBacklogWarn} 条"));

        var spoolOk = load.SpoolBytes <= _settings.HistorySpoolWarnBytes;
        items.Add(new("spool_backlog", "load", spoolOk, false, spoolOk ? CapacitySeverity.Ok : CapacitySeverity.Warning,
            spoolOk ? $"历史暂存 {load.SpoolBytes / 1024} KB" : $"历史暂存积压 {load.SpoolBytes / 1024} KB，超过阈值 {_settings.HistorySpoolWarnBytes / 1024} KB"));

        items.Add(new("history_writer", "load", !load.WriterDegraded, load.WriterDegraded,
            load.WriterDegraded ? CapacitySeverity.Critical : CapacitySeverity.Ok,
            load.WriterDegraded
                ? "历史写入处于降级状态，暂不执行重维护操作"
                : "历史写入正常"));

        if (maintenanceBusy)
            items.Add(new("maintenance_busy", "load", false, true, CapacitySeverity.Warning, "已有维护操作正在执行，请稍后重试"));

        items.Add(new("process_load", "load", true, false, CapacitySeverity.Ok,
            $"服务进程内存 {load.ProcessMemoryBytes / (1024d * 1024):F0} MB，逻辑处理器 {load.ProcessorCount} 个"));

        var ok = items.All(x => x.Ok);
        var canRunHeavy = !items.Any(x => x.Blocking);
        return new MaintenancePrecheckReport(now, ok, canRunHeavy, items);
    }

    public MaintenanceLoadInfo GetLoad(bool maintenanceBusy)
    {
        HistoryWriterDiagnostics? diagnostics = null;
        try { diagnostics = historyWriter?.Diagnostics(); }
        catch (Exception) { /* 诊断读取失败不影响维护检查 */ }
        long memory = 0;
        int cpus = 0;
        try { memory = _processMemory(); cpus = _processorCount(); }
        catch (Exception) { }
        var spoolBytes = 0L;
        try { spoolBytes = spool?.PendingBytes ?? 0; } catch (Exception) { }
        return new MaintenanceLoadInfo(
            ActiveHistoryQueries: historyQuery?.ActiveQueries ?? 0,
            MaxConcurrentQueries: Math.Max(1, _settings.HistoryQueryMaxConcurrent),
            BusBacklog: bus?.Backlog ?? 0,
            SpoolBytes: spoolBytes,
            SpoolWarnBytes: _settings.HistorySpoolWarnBytes,
            WriterDegraded: diagnostics?.Degraded ?? false,
            WriterSummary: diagnostics is null ? null
                : $"内存缓冲 {diagnostics.PendingMemoryRecords}/{diagnostics.MemoryMaxRecords} 条，暂存待补 {diagnostics.PendingSpoolRecords} 条，明确损失 {diagnostics.Lost} 条，失败重试 {diagnostics.RetryAttempts} 次",
            MaintenanceBusy: maintenanceBusy,
            ProcessMemoryBytes: memory,
            ProcessorCount: cpus);
    }

    private CapacitySample MeasureFallback(DateTimeOffset now)
    {
        try
        {
            var usage = SqliteHistoryBackend.MeasureUsage(_settings.HistoryRoot);
            var db = usage.RawBytes + usage.AggregateBytes + usage.JournalBytes + usage.OtherBytes + usage.ArchiveBytes;
            var disk = _diskProbe(_settings.HistoryRoot);
            return new CapacitySample(now.ToUnixTimeMilliseconds(), usage.RawBytes + usage.AggregateBytes, 0,
                usage.JournalBytes, 0, 0, usage.OtherBytes, db, disk.FreeBytes ?? 0, disk.TotalBytes ?? 0,
                usage.ScanComplete && usage.ArchiveScanComplete, usage.ArchiveBytes);
        }
        catch (Exception)
        {
            return new CapacitySample(now.ToUnixTimeMilliseconds(), 0, 0, 0, 0, 0, 0, 0, 0, 0, false);
        }
    }

    private static DiskCapacity DefaultProbe(string path)
    {
        try
        {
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
}