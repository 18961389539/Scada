using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data;
using Scada.Data.Maintenance;
using Scada.Engine.History;

namespace Scada.Engine.Maintenance;

/// <summary>
/// 容量监控：周期采样数据库/WAL/暂存/报表空间与磁盘余量并持久化，结合最近 7 天实测数据计算日/周增长与剩余天数。
/// 历史不足 7 天时给出低置信度估计并明确标记不可靠；同时作为 SystemWatch 的预测来源。
/// </summary>
public sealed class CapacityMonitorService : BackgroundService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly ScadaSettings _settings;
    private readonly ILogger<CapacityMonitorService> _logger;
    private readonly IHistoryBackend? _history;
    private readonly HistorySpool? _spool;
    private readonly CapacityHistoryStore _store;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Func<string, DiskCapacity> _diskProbe;
    private volatile CapacityForecast _current;

    public CapacityMonitorService(
        IOptions<ScadaSettings> options,
        ILogger<CapacityMonitorService> logger,
        IHistoryBackend? history = null,
        HistorySpool? spool = null,
        CapacityHistoryStore? store = null,
        Func<DateTimeOffset>? clock = null,
        Func<string, DiskCapacity>? diskProbe = null)
    {
        _settings = options.Value;
        _logger = logger;
        _history = history;
        _spool = spool;
        _store = store ?? CapacityHistoryStore.ForSettings(_settings);
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _diskProbe = diskProbe ?? ProbeDisk;
        var now = _clock();
        _current = new CapacityForecast(now, null, null, CapacityForecaster.MethodInsufficient, false, 0, 0,
            null, null, 0, 0, (long)(Math.Max(0, _settings.DiskFreeWarnGb) * CapacityForecaster.BytesPerGb),
            null, CapacitySeverity.Unknown, _settings.HistoryCapacityWarnDays, _settings.HistoryCapacityCriticalDays, "等待首次容量采样");
    }

    /// <summary>最近一次已持久化的预测（SystemWatch 同步读取，不做 I/O）。</summary>
    public CapacityForecast CurrentForecast => _current;

    public CapacityHistoryStore Store => _store;

    public int SampleIntervalSeconds => Math.Clamp(_settings.CapacitySampleIntervalSeconds, 10, 86_400);

    public long ReserveBytes => (long)(Math.Max(0, _settings.DiskFreeWarnGb) * CapacityForecaster.BytesPerGb);

    /// <summary>只读测量当前占用，不写采样文件。</summary>
    public CapacitySample Measure(DateTimeOffset now)
    {
        var usage = _history?.MeasureUsage() ?? SqliteHistoryBackend.MeasureUsage(_settings.HistoryRoot);
        var spool = MeasureDirectory(Path.Combine(_settings.HistoryRoot, "_spool"));
        var reports = MeasureDirectory(_settings.ReportsRoot);
        var config = MeasureDbFiles(_settings.ConfigDbPath);
        var runtime = MeasureDbFiles(DataServiceCollectionExtensions.ResolveRuntimePath(_settings));
        var historyDb = usage.RawBytes + usage.AggregateBytes;
        var systemDb = config.DbBytes + runtime.DbBytes;
        var wal = usage.JournalBytes + config.WalBytes + runtime.WalBytes;
        // 归档库同样占盘：计入总量参与增长与剩余天数预测。
        var total = historyDb + systemDb + wal + spool.Bytes + reports.Bytes + usage.OtherBytes + usage.ArchiveBytes;
        var disk = _diskProbe(_settings.HistoryRoot);
        return new CapacitySample(
            now.ToUnixTimeMilliseconds(),
            historyDb,
            systemDb,
            wal,
            spool.Bytes,
            reports.Bytes,
            usage.OtherBytes,
            total,
            disk.FreeBytes ?? 0,
            disk.TotalBytes ?? 0,
            usage.ScanComplete && usage.ArchiveScanComplete && spool.Complete && reports.Complete,
            usage.ArchiveBytes);
    }

    /// <summary>把实时测量（不落盘）加入历史样本后计算预测，供只读接口使用。</summary>
    public CapacityForecast ForecastWith(CapacitySample live)
    {
        var samples = _store.Load().ToList();
        if (samples.Count == 0 || samples[^1].Ts != live.Ts) samples.Add(live);
        else samples[^1] = live;
        return CapacityForecaster.Predict(samples, _clock(), live.DiskFreeBytes, live.DiskTotalBytes, ReserveBytes,
            _settings.HistoryCapacityWarnDays, _settings.HistoryCapacityCriticalDays);
    }

    /// <summary>采样、持久化并更新预测。</summary>
    public Task<CapacityForecast> RefreshAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var now = _clock();
        var sample = Measure(now);
        _store.Append(sample);
        var forecast = CapacityForecaster.Predict(_store.Load(), now, sample.DiskFreeBytes, sample.DiskTotalBytes, ReserveBytes,
            _settings.HistoryCapacityWarnDays, _settings.HistoryCapacityCriticalDays);
        _current = forecast;
        return Task.FromResult(forecast);
    }

    public IReadOnlyList<CapacitySample> History(double days)
    {
        var cutoff = _clock().AddDays(-Math.Clamp(days, 1, 365)).ToUnixTimeMilliseconds();
        return _store.Load().Where(x => x.Ts >= cutoff).ToArray();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken); }
        catch (OperationCanceledException) { return; }
        await TryRefreshAsync(stoppingToken);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(SampleIntervalSeconds));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
                await TryRefreshAsync(stoppingToken);
        }
        catch (OperationCanceledException) { /* normal shutdown */ }
    }

    private async Task TryRefreshAsync(CancellationToken stoppingToken)
    {
        try
        {
            var forecast = await RefreshAsync(stoppingToken);
            _logger.LogDebug("容量采样完成：{Sample}", JsonSerializer.Serialize(forecast, Json));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "容量采样失败，下个周期重试");
        }
    }

    private static (long Bytes, bool Complete) MeasureDirectory(string? root)
    {
        if (string.IsNullOrWhiteSpace(root)) return (0, true);
        long bytes = 0;
        var complete = true;
        try
        {
            if (Directory.Exists(root))
            {
                foreach (var path in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                {
                    try { bytes += new FileInfo(path).Length; }
                    catch (FileNotFoundException) { }
                    catch (DirectoryNotFoundException) { }
                    catch (IOException) { complete = false; }
                    catch (UnauthorizedAccessException) { complete = false; }
                }
            }
        }
        catch (IOException) { complete = false; }
        catch (UnauthorizedAccessException) { complete = false; }
        return (bytes, complete);
    }

    private static (long DbBytes, long WalBytes) MeasureDbFiles(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path == ":memory:") return (0, 0);
        long db = Length(path);
        long wal = Length(path + "-wal") + Length(path + "-shm");
        return (db, wal);
    }

    private static long Length(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? info.Length : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
    }

    private static DiskCapacity ProbeDisk(string path)
    {
        try
        {
            var fullPath = System.IO.Path.GetFullPath(path);
            var root = DriveInfo.GetDrives().Where(drive => fullPath.StartsWith(drive.Name,
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                .OrderByDescending(drive => drive.Name.Length).FirstOrDefault()?.Name
                ?? System.IO.Path.GetPathRoot(fullPath) ?? fullPath;
            var info = new DriveInfo(root);
            return new DiskCapacity(root, info.TotalSize, info.AvailableFreeSpace);
        }
        catch { return new DiskCapacity(string.Empty, null, null); }
    }
}