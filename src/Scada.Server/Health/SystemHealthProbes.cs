using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data;
using Scada.Engine.History;
using Scada.Engine.Maintenance;
using Scada.Engine.Realtime;
using Scada.Server.Services;

namespace Scada.Server.Health;

public sealed record SystemHealthProbeContext(bool IncludeSensitive, long NowMs)
{
    public string DetailPath(string systemPath, string operatorPath) => IncludeSensitive ? systemPath : operatorPath;
}

public interface ISystemHealthProbe
{
    string Module { get; }
    Task<SystemHealthModule> CollectAsync(SystemHealthProbeContext context, CancellationToken cancellationToken);
}

internal static class HealthProbe
{
    public static SystemHealthMetric Metric(string key, string kind, double? value = null, double? secondary = null, string? text = null, string? level = null) =>
        new(key, kind, value, secondary, text, level);

    public static SystemHealthIssue Issue(string code, string module, string severity, string title, string cause, string impact,
        string suggestion, string detailPath, long detectedAt, string? diagnosticDetail = null) =>
        new(code, module, severity, title, cause, impact, suggestion, detailPath, detectedAt, diagnosticDetail);

    public static SystemHealthModule Result(string module, string detailPath, List<SystemHealthMetric> metrics, List<SystemHealthIssue> issues,
        string? fallbackStatus = null)
    {
        var status = fallbackStatus ?? SystemHealthStatuses.Ok;
        if (issues.Any(x => x.Severity == SystemHealthSeverities.Error)) status = SystemHealthStatuses.Error;
        else if (issues.Any(x => x.Severity == SystemHealthSeverities.Warning) && status == SystemHealthStatuses.Ok) status = SystemHealthStatuses.Warning;
        return new SystemHealthModule(module, status, 0, 0, false, detailPath, metrics, issues);
    }
}

// 服务运行：CPU、内存、线程数、运行时间。CPU 为两次采样之间的进程占用率（按逻辑核数归一化）。
public sealed class ServiceHealthProbe : ISystemHealthProbe
{
    private readonly object _gate = new();
    private readonly int _cpuCount = Math.Max(1, Environment.ProcessorCount);
    private long _lastCpuTs;
    private TimeSpan _lastCpuTime;

    public string Module => "service";

    public Task<SystemHealthModule> CollectAsync(SystemHealthProbeContext context, CancellationToken cancellationToken)
    {
        var detail = context.DetailPath("/system?tab=health", "/overview");
        try
        {
            using var process = Process.GetCurrentProcess();
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var cpuTime = process.TotalProcessorTime;
            double cpuPercent = 0;
            lock (_gate)
            {
                if (_lastCpuTs > 0 && now > _lastCpuTs)
                {
                    var elapsedMs = now - _lastCpuTs;
                    if (elapsedMs >= 100)
                    {
                        cpuPercent = Math.Clamp((cpuTime - _lastCpuTime).TotalMilliseconds / elapsedMs / _cpuCount * 100, 0, 100);
                        _lastCpuTs = now;
                        _lastCpuTime = cpuTime;
                    }
                }
                else
                {
                    _lastCpuTs = now;
                    _lastCpuTime = cpuTime;
                }
            }
            var uptime = Math.Max(0, (DateTimeOffset.UtcNow - process.StartTime.ToUniversalTime()).TotalSeconds);
            var metrics = new List<SystemHealthMetric>
            {
                HealthProbe.Metric("cpuPercent", SystemHealthMetricKinds.Percent, Math.Round(cpuPercent, 1)),
                HealthProbe.Metric("memoryBytes", SystemHealthMetricKinds.Bytes, process.WorkingSet64),
                HealthProbe.Metric("threadCount", SystemHealthMetricKinds.Number, process.Threads.Count),
                HealthProbe.Metric("uptimeSeconds", SystemHealthMetricKinds.Seconds, Math.Round(uptime, 1))
            };
            return Task.FromResult(HealthProbe.Result(Module, detail, metrics, []));
        }
        catch (Exception ex)
        {
            var issues = new List<SystemHealthIssue>
            {
                HealthProbe.Issue("service_probe_failed", Module, SystemHealthSeverities.Error,
                    SystemHealthIssueTexts.ServiceFailedTitle, SystemHealthIssueTexts.ServiceFailedCause,
                    SystemHealthIssueTexts.ServiceFailedImpact, SystemHealthIssueTexts.ServiceFailedSuggestion,
                    detail, context.NowMs, context.IncludeSensitive ? ex.Message : null)
            };
            return Task.FromResult(HealthProbe.Result(Module, detail, [], issues, SystemHealthStatuses.Error));
        }
    }
}

// 设备通信：在线率、超时次数、重连次数、通信失败次数。
public sealed class DeviceCommHealthProbe(
    ICollectorControl collector,
    ICollectorDiagnostics diagnostics,
    IDbContextFactory<ConfigDbContext> configFactory) : ISystemHealthProbe
{
    public string Module => "devices";

    public async Task<SystemHealthModule> CollectAsync(SystemHealthProbeContext context, CancellationToken cancellationToken)
    {
        var detail = context.DetailPath("/system?tab=health", "/realtime");
        var statuses = collector.GetStatuses();
        var total = statuses.Count;
        var online = statuses.Count(x => x.Online);
        var offline = statuses.Where(x => !x.Online).ToList();
        var reconnects = statuses.Sum(x => (long)x.ReconnectAttempts);
        var commFailures = statuses.Sum(x => x.CommFailures);
        long timeouts = 0;
        await using (var configDb = await configFactory.CreateDbContextAsync(cancellationToken))
        {
            var channelIds = await configDb.Channels.AsNoTracking().Select(x => x.Id).ToListAsync(cancellationToken);
            foreach (var channelId in channelIds)
            {
                var stats = diagnostics.GetChannelStatistics(channelId);
                timeouts += stats.Members.Sum(x => x.Timeouts);
            }
        }

        var metrics = new List<SystemHealthMetric>
        {
            HealthProbe.Metric("onlineRate", SystemHealthMetricKinds.Ratio, online, total),
            HealthProbe.Metric("timeouts", SystemHealthMetricKinds.Number, timeouts, level: timeouts > 0 ? SystemHealthSeverities.Warning : null),
            HealthProbe.Metric("reconnects", SystemHealthMetricKinds.Number, reconnects),
            HealthProbe.Metric("commFailures", SystemHealthMetricKinds.Number, commFailures)
        };
        var issues = new List<SystemHealthIssue>();
        if (total > 0 && offline.Count > 0)
        {
            var severity = online == 0 ? SystemHealthSeverities.Error : SystemHealthSeverities.Warning;
            var diagnostic = context.IncludeSensitive
                ? string.Join("; ", offline.Take(8).Select(x => string.IsNullOrWhiteSpace(x.Error) ? $"{x.Name} (offline)" : $"{x.Name}: {x.Error}"))
                : null;
            issues.Add(HealthProbe.Issue("devices_offline", Module, severity,
                SystemHealthIssueTexts.DevicesOfflineTitle, SystemHealthIssueTexts.DevicesOfflineCause,
                SystemHealthIssueTexts.DevicesOfflineImpact, SystemHealthIssueTexts.DevicesOfflineSuggestion,
                detail, context.NowMs, diagnostic));
        }
        return HealthProbe.Result(Module, detail, metrics, issues);
    }
}

// 测点采集：正常、异常、过期、模拟测点数量。normal + abnormal + stale = 全部测点；simulated 为其中模拟测点的子集。
public sealed class TagAcquisitionHealthProbe(IConfigSnapshot config, IRealtimeCache cache) : ISystemHealthProbe
{
    public string Module => "tags";

    public Task<SystemHealthModule> CollectAsync(SystemHealthProbeContext context, CancellationToken cancellationToken)
    {
        const string detail = "/realtime";
        var snapshot = cache.Snapshot();
        var devices = config.Devices.ToDictionary(x => x.Id);
        var tags = config.Tags;
        int normal = 0, abnormal = 0, stale = 0, simulated = 0;
        foreach (var tag in tags)
        {
            var device = tag.DeviceId is int deviceId && devices.TryGetValue(deviceId, out var d) ? d : null;
            snapshot.TryGetValue(tag.Id, out var value);
            if (value is not null)
            {
                if (value.Simulated || device?.SimulationEnabled == true) simulated++;
                if (TagFreshness.IsStale(value, context.NowMs, tag, device)) { stale++; continue; }
                if (value.Quality == TagQuality.Good) normal++;
                else abnormal++;
            }
            else
            {
                if (device?.SimulationEnabled == true) simulated++;
                abnormal++;
            }
        }

        var metrics = new List<SystemHealthMetric>
        {
            HealthProbe.Metric("normal", SystemHealthMetricKinds.Number, normal),
            HealthProbe.Metric("abnormal", SystemHealthMetricKinds.Number, abnormal, level: abnormal > 0 ? SystemHealthSeverities.Warning : null),
            HealthProbe.Metric("stale", SystemHealthMetricKinds.Number, stale, level: stale > 0 ? SystemHealthSeverities.Warning : null),
            HealthProbe.Metric("simulated", SystemHealthMetricKinds.Number, simulated),
            HealthProbe.Metric("total", SystemHealthMetricKinds.Number, tags.Count)
        };
        var issues = new List<SystemHealthIssue>();
        if (tags.Count > 0 && normal == 0)
        {
            issues.Add(HealthProbe.Issue("tags_no_data", Module, SystemHealthSeverities.Error,
                SystemHealthIssueTexts.TagsNoDataTitle, SystemHealthIssueTexts.TagsNoDataCause,
                SystemHealthIssueTexts.TagsNoDataImpact, SystemHealthIssueTexts.TagsNoDataSuggestion,
                detail, context.NowMs));
        }
        else
        {
            if (abnormal > 0)
                issues.Add(HealthProbe.Issue("tags_abnormal", Module, SystemHealthSeverities.Warning,
                    SystemHealthIssueTexts.TagsAbnormalTitle, SystemHealthIssueTexts.TagsAbnormalCause,
                    SystemHealthIssueTexts.TagsAbnormalImpact, SystemHealthIssueTexts.TagsAbnormalSuggestion,
                    detail, context.NowMs));
            if (stale > 0)
                issues.Add(HealthProbe.Issue("tags_stale", Module, SystemHealthSeverities.Warning,
                    SystemHealthIssueTexts.TagsStaleTitle, SystemHealthIssueTexts.TagsStaleCause,
                    SystemHealthIssueTexts.TagsStaleImpact, SystemHealthIssueTexts.TagsStaleSuggestion,
                    detail, context.NowMs));
        }
        return Task.FromResult(HealthProbe.Result(Module, detail, metrics, issues));
    }
}

// 历史数据：当前写入速度（两次采样间已入库样本的增量/秒）、积压量、最老积压时间、丢失量。
public sealed class HistoryHealthProbe(
    HistoryWriterService writer,
    HistorySpool spool,
    IOptions<ScadaSettings> options) : ISystemHealthProbe
{
    private readonly object _rateGate = new();
    private long _lastStored;
    private long _lastTs;

    public string Module => "history";

    public Task<SystemHealthModule> CollectAsync(SystemHealthProbeContext context, CancellationToken cancellationToken)
    {
        const string detail = "/trends";
        var d = writer.Diagnostics();
        var now = context.NowMs;
        double? rate = null;
        lock (_rateGate)
        {
            if (_lastTs > 0 && now > _lastTs)
            {
                var elapsedSec = (now - _lastTs) / 1000d;
                if (elapsedSec >= 0.2)
                {
                    rate = Math.Max(0, d.Stored - _lastStored) / elapsedSec;
                    _lastStored = d.Stored;
                    _lastTs = now;
                }
            }
            else
            {
                _lastStored = d.Stored;
                _lastTs = now;
            }
        }

        long? oldestBacklogAt = null;
        if (d.PendingSpoolRecords > 0)
        {
            try { oldestBacklogAt = spool.DescribePending().From; }
            catch { /* 暂存目录暂不可读时保留 null，由后续指标与异常提示 */ }
        }
        var pending = d.PendingMemoryRecords + d.PendingSpoolRecords;
        var metrics = new List<SystemHealthMetric>
        {
            HealthProbe.Metric("writeRatePerSec", SystemHealthMetricKinds.Number, rate is null ? null : Math.Round(rate.Value, 1)),
            HealthProbe.Metric("backlogRecords", SystemHealthMetricKinds.Number, pending, level: pending > 0 ? SystemHealthSeverities.Warning : null),
            HealthProbe.Metric("memoryBacklogRecords", SystemHealthMetricKinds.Number, d.PendingMemoryRecords),
            HealthProbe.Metric("spoolBacklogRecords", SystemHealthMetricKinds.Number, d.PendingSpoolRecords),
            HealthProbe.Metric("oldestBacklogAt", SystemHealthMetricKinds.Timestamp, oldestBacklogAt),
            HealthProbe.Metric("lostRecords", SystemHealthMetricKinds.Number, d.Lost, level: d.Lost > 0 ? SystemHealthSeverities.Warning : null)
        };

        var settings = options.Value;
        var issues = new List<SystemHealthIssue>();
        if (d.Degraded)
        {
            var diagnostic = context.IncludeSensitive
                ? $"DegradedSinceTs={d.DegradedSinceTs}; DbWriteFailures={d.DbWriteFailures}; SpoolWriteFailures={d.SpoolWriteFailures}"
                : null;
            issues.Add(HealthProbe.Issue("history_degraded", Module, SystemHealthSeverities.Error,
                SystemHealthIssueTexts.HistoryDegradedTitle, SystemHealthIssueTexts.HistoryDegradedCause,
                SystemHealthIssueTexts.HistoryDegradedImpact, SystemHealthIssueTexts.HistoryDegradedSuggestion,
                detail, now, diagnostic));
        }
        if (d.Lost > 0)
        {
            issues.Add(HealthProbe.Issue("history_lost", Module, SystemHealthSeverities.Warning,
                SystemHealthIssueTexts.HistoryLostTitle, SystemHealthIssueTexts.HistoryLostCause,
                SystemHealthIssueTexts.HistoryLostImpact, SystemHealthIssueTexts.HistoryLostSuggestion,
                detail, now));
        }
        var oldestAgeMs = oldestBacklogAt is long ts ? Math.Max(0, now - ts) : 0;
        var memoryHigh = settings.HistoryMemoryMaxRecords > 0 && d.PendingMemoryRecords >= settings.HistoryMemoryMaxRecords * 0.8;
        if (pending > 0 && (oldestAgeMs > 30_000 || memoryHigh))
        {
            issues.Add(HealthProbe.Issue("history_backlog", Module, SystemHealthSeverities.Warning,
                SystemHealthIssueTexts.HistoryBacklogTitle, SystemHealthIssueTexts.HistoryBacklogCause,
                SystemHealthIssueTexts.HistoryBacklogImpact, SystemHealthIssueTexts.HistoryBacklogSuggestion,
                detail, now));
        }
        return Task.FromResult(HealthProbe.Result(Module, detail, metrics, issues));
    }
}

// 数据库：容量、真实小事务写入耗时与锁等待，以及磁盘可用空间。
public sealed class DatabaseHealthProbe(
    IOptions<ScadaSettings> options,
    IDbContextFactory<RuntimeDbContext> runtimeFactory,
    SystemWatch systemWatch) : ISystemHealthProbe
{
    private const int ProbeBusyTimeoutMs = 250;
    private static readonly SemaphoreSlim ProbeGate = new(1, 1);

    public string Module => "database";

    public async Task<SystemHealthModule> CollectAsync(SystemHealthProbeContext context, CancellationToken cancellationToken)
    {
        var detail = context.DetailPath("/ops", "/trends");
        var settings = options.Value;
        var configDbPath = Path.GetFullPath(settings.ConfigDbPath);
        var runtimeDbPath = DataServiceCollectionExtensions.ResolveRuntimePath(settings);
        var historyRoot = Path.GetFullPath(settings.HistoryRoot);
        var now = context.NowMs;

        var configBytes = FileLength(configDbPath);
        var runtimeBytes = FileLength(runtimeDbPath) + FileLength(runtimeDbPath + "-wal") + FileLength(runtimeDbPath + "-shm");
        var historyBytes = systemWatch.Current.History?.TotalBytes ?? 0;

        var metrics = new List<SystemHealthMetric>
        {
            HealthProbe.Metric("configDbBytes", SystemHealthMetricKinds.Bytes, configBytes),
            HealthProbe.Metric("runtimeDbBytes", SystemHealthMetricKinds.Bytes, runtimeBytes),
            HealthProbe.Metric("historyBytes", SystemHealthMetricKinds.Bytes, historyBytes)
        };
        var issues = new List<SystemHealthIssue>();

        void AddDiskMetrics(string root, string prefix)
        {
            try
            {
                var drive = new DriveInfo(Path.GetPathRoot(root) ?? root);
                if (!drive.IsReady) return;
                var free = drive.AvailableFreeSpace;
                var total = drive.TotalSize;
                metrics.Add(HealthProbe.Metric(prefix + "FreeBytes", SystemHealthMetricKinds.Bytes, free));
                metrics.Add(HealthProbe.Metric(prefix + "TotalBytes", SystemHealthMetricKinds.Bytes, total));
                metrics.Add(HealthProbe.Metric(prefix + "FreePercent", SystemHealthMetricKinds.Percent, total > 0 ? Math.Round(free * 100d / total, 1) : null));
            }
            catch
            {
                // 磁盘信息不可读时保留其他数据库指标，不阻断整个模块。
            }
        }
        AddDiskMetrics(configDbPath, "disk");
        var configRoot = Path.GetPathRoot(configDbPath) ?? "";
        var historyRootPath = Path.GetPathRoot(historyRoot) ?? "";
        if (!string.IsNullOrEmpty(historyRootPath) && !string.Equals(historyRootPath, configRoot, StringComparison.OrdinalIgnoreCase))
            AddDiskMetrics(historyRoot, "historyDisk");

        // 磁盘阈值判断：沿用 SystemWatch 的 DiskFreeWarnGb 与历史暂存最小可用空间。
        try
        {
            var drive = new DriveInfo(configRoot);
            if (drive.IsReady)
            {
                var freeGb = drive.AvailableFreeSpace / 1024d / 1024d / 1024d;
                if (freeGb < settings.DiskFreeWarnGb)
                {
                    var severity = freeGb < settings.DiskFreeWarnGb / 2 ? SystemHealthSeverities.Error : SystemHealthSeverities.Warning;
                    issues.Add(HealthProbe.Issue("database_disk_low", Module, severity,
                        SystemHealthIssueTexts.DatabaseDiskLowTitle, SystemHealthIssueTexts.DatabaseDiskLowCause,
                        SystemHealthIssueTexts.DatabaseDiskLowImpact, SystemHealthIssueTexts.DatabaseDiskLowSuggestion,
                        detail, now, context.IncludeSensitive ? $"root={configRoot}; freeGb={freeGb:F2}; warnGb={settings.DiskFreeWarnGb}" : null));
                }
            }
            if (!string.Equals(historyRootPath, configRoot, StringComparison.OrdinalIgnoreCase))
            {
                var historyDrive = new DriveInfo(historyRootPath);
                if (historyDrive.IsReady)
                {
                    var freeMb = historyDrive.AvailableFreeSpace / 1024d / 1024d;
                    var minFreeMb = Math.Max(settings.DiskFreeWarnGb * 1024, settings.HistorySpoolMinFreeMb);
                    if (freeMb < minFreeMb)
                    {
                        var severity = freeMb < settings.HistorySpoolMinFreeMb / 2 ? SystemHealthSeverities.Error : SystemHealthSeverities.Warning;
                        issues.Add(HealthProbe.Issue("history_disk_low", Module, severity,
                            SystemHealthIssueTexts.HistoryDiskLowTitle, SystemHealthIssueTexts.HistoryDiskLowCause,
                            SystemHealthIssueTexts.HistoryDiskLowImpact, SystemHealthIssueTexts.HistoryDiskLowSuggestion,
                            context.DetailPath("/trends", "/trends"), now,
                            context.IncludeSensitive ? $"root={historyRootPath}; freeMb={freeMb:F0}; minFreeMb={minFreeMb:F0}" : null));
                    }
                }
            }
        }
        catch
        {
            // 磁盘判定失败不影响探针结果。
        }

        if (context.IncludeSensitive)
        {
            metrics.Add(HealthProbe.Metric("configDbPath", SystemHealthMetricKinds.Text, text: configDbPath));
            metrics.Add(HealthProbe.Metric("runtimeDbPath", SystemHealthMetricKinds.Text, text: runtimeDbPath));
            metrics.Add(HealthProbe.Metric("historyRoot", SystemHealthMetricKinds.Text, text: historyRoot));
        }

        var probe = await TryProbeWriteAsync(runtimeFactory, cancellationToken);
        if (probe is not null)
        {
            metrics.Add(HealthProbe.Metric("writeLatencyMs", SystemHealthMetricKinds.Milliseconds, probe.WriteLatencyMs,
                level: probe.WriteLatencyMs > 500 ? SystemHealthSeverities.Warning : null));
            metrics.Add(HealthProbe.Metric("lockWaitMs", SystemHealthMetricKinds.Milliseconds, probe.LockWaitMs,
                level: probe.LockBusy || probe.LockWaitMs > 1000 ? SystemHealthSeverities.Warning : null));
            if (probe.LockBusy || probe.LockWaitMs > 1000)
            {
                issues.Add(HealthProbe.Issue("database_lock_wait", Module, SystemHealthSeverities.Warning,
                    SystemHealthIssueTexts.DatabaseLockWaitTitle, SystemHealthIssueTexts.DatabaseLockWaitCause,
                    SystemHealthIssueTexts.DatabaseLockWaitImpact, SystemHealthIssueTexts.DatabaseLockWaitSuggestion,
                    detail, now, context.IncludeSensitive ? probe.Error : null));
            }
            if (probe.WriteLatencyMs > 500)
            {
                issues.Add(HealthProbe.Issue("database_write_slow", Module, SystemHealthSeverities.Warning,
                    SystemHealthIssueTexts.DatabaseWriteSlowTitle, SystemHealthIssueTexts.DatabaseWriteSlowCause,
                    SystemHealthIssueTexts.DatabaseWriteSlowImpact, SystemHealthIssueTexts.DatabaseWriteSlowSuggestion,
                    detail, now));
            }
        }

        return HealthProbe.Result(Module, detail, metrics, issues);
    }

    private sealed record WriteProbeResult(double LockWaitMs, double? WriteLatencyMs, bool LockBusy, string? Error);

    private static async Task<WriteProbeResult?> TryProbeWriteAsync(IDbContextFactory<RuntimeDbContext> factory, CancellationToken cancellationToken)
    {
        await ProbeGate.WaitAsync(cancellationToken);
        try
        {
            await using var db = await factory.CreateDbContextAsync(cancellationToken);
            if (!string.Equals(db.Database.ProviderName, "Microsoft.EntityFrameworkCore.Sqlite", StringComparison.Ordinal)) return null;
            await db.Database.OpenConnectionAsync(cancellationToken);
            try
            {
                var connection = db.Database.GetDbConnection();
                long originalBusyTimeout = 5000;
                using (var readBusy = connection.CreateCommand())
                {
                    readBusy.CommandText = "PRAGMA busy_timeout";
                    var raw = await readBusy.ExecuteScalarAsync(cancellationToken);
                    if (raw is long l) originalBusyTimeout = l;
                    else if (raw is int i) originalBusyTimeout = i;
                }
                try
                {
                    using (var setBusy = connection.CreateCommand())
                    {
                        setBusy.CommandText = $"PRAGMA busy_timeout={ProbeBusyTimeoutMs}";
                        await setBusy.ExecuteNonQueryAsync(cancellationToken);
                    }
                    using (var create = connection.CreateCommand())
                    {
                        create.CommandText = "CREATE TABLE IF NOT EXISTS __health_probe (id INTEGER PRIMARY KEY, ts INTEGER NOT NULL)";
                        await create.ExecuteNonQueryAsync(cancellationToken);
                    }

                    await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
                    var lockWatch = Stopwatch.StartNew();
                    try
                    {
                        using var insert = connection.CreateCommand();
                        insert.Transaction = transaction;
                        insert.CommandText = "INSERT INTO __health_probe (id, ts) VALUES (1, $ts) ON CONFLICT(id) DO UPDATE SET ts = excluded.ts";
                        var p = insert.CreateParameter();
                        p.ParameterName = "$ts";
                        p.Value = ScadaTime.NowMs();
                        insert.Parameters.Add(p);
                        await insert.ExecuteNonQueryAsync(cancellationToken);
                        var lockWaitMs = lockWatch.Elapsed.TotalMilliseconds;

                        var writeWatch = Stopwatch.StartNew();
                        await transaction.CommitAsync(cancellationToken);
                        var writeMs = lockWaitMs + writeWatch.Elapsed.TotalMilliseconds;
                        return new WriteProbeResult(lockWaitMs, writeMs, false, null);
                    }
                    catch (Exception ex) when (IsBusy(ex))
                    {
                        try { await transaction.RollbackAsync(CancellationToken.None); } catch { /* 回滚失败不覆盖锁等待结论 */ }
                        return new WriteProbeResult(lockWatch.Elapsed.TotalMilliseconds, null, true, ex.Message);
                    }
                }
                finally
                {
                    try
                    {
                        using var restore = connection.CreateCommand();
                        restore.CommandText = $"PRAGMA busy_timeout={originalBusyTimeout}";
                        await restore.ExecuteNonQueryAsync(CancellationToken.None);
                    }
                    catch { /* 连接即将归还池，恢复失败不阻断健康结果 */ }
                }
            }
            finally
            {
                await db.Database.CloseConnectionAsync();
            }
        }
        finally
        {
            ProbeGate.Release();
        }
    }

    private static bool IsBusy(Exception ex)
    {
        for (var current = ex; current is not null; current = current.InnerException)
        {
            if (current.Message.Contains("database is locked", StringComparison.OrdinalIgnoreCase)
                || current.Message.Contains("SQLITE_BUSY", StringComparison.OrdinalIgnoreCase)
                || current.GetType().Name == "SqliteException" && current.Message.Contains("busy", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static long FileLength(string path)
    {
        try { return File.Exists(path) ? new FileInfo(path).Length : 0; }
        catch { return 0; }
    }
}