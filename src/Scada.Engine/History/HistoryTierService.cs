using Microsoft.Extensions.Options;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;

namespace Scada.Engine.History;

/// <summary>
/// 历史数据分层视图：实时缓存 / 在线历史库（原始月库 + 聚合年库）/ 压缩归档库的占用、保留策略与阈值告警。
/// 供运维接口与容量告警共用，避免各处各算一套。
/// </summary>
public sealed class HistoryTierService
{
    private const double BytesPerGb = 1024d * 1024d * 1024d;
    private readonly ScadaSettings _settings;
    private readonly IHistoryBackend _history;
    private readonly IHistoryArchive _archive;
    private readonly IHistoryRetentionPolicy _policy;
    private readonly IRealtimeCache? _realtime;
    private readonly Func<DateTimeOffset> _clock;

    public HistoryTierService(
        IOptions<ScadaSettings> settings,
        IHistoryBackend history,
        IHistoryArchive archive,
        IHistoryRetentionPolicy policy,
        IRealtimeCache? realtime = null,
        Func<DateTimeOffset>? clock = null)
    {
        _settings = settings.Value;
        _history = history;
        _archive = archive;
        _policy = policy;
        _realtime = realtime;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public async Task<HistoryTierReport> GetReportAsync(DateTimeOffset? now = null, CancellationToken cancellationToken = default)
    {
        var at = now ?? _clock();
        var usage = _history.MeasureUsage();
        var archiveMeasure = _archive.MeasureArchive();
        var catalog = await _archive.ListAsync(cancellationToken);
        var policy = _policy.Describe(at);

        var realtimePoints = _realtime?.Snapshot().Count ?? 0;
        var historyBytes = usage.RawBytes + usage.AggregateBytes + usage.JournalBytes + usage.OtherBytes;
        var archiveBytes = archiveMeasure.Bytes;
        var isPostgres = _history.Capabilities.ProviderId == "postgresql";
        var tiers = new List<HistoryTierUsage>
        {
            new(
                HistoryTier.Realtime.ToString(),
                "实时库（内存实时缓存）",
                0,
                0,
                "memory",
                "仅保留每个测点最新值；持久化由历史写入服务异步落盘",
                $"内存中 {realtimePoints} 个测点当前值，不占磁盘；采集线程只写内存缓存，不被历史查询阻塞"),
            new(
                HistoryTier.History.ToString(),
                isPostgres ? "在线历史库（PostgreSQL 月分区表）" : "在线历史库（SQLite 分片）",
                historyBytes,
                usage.RawFiles + usage.AggregateFiles,
                isPostgres ? "PostgreSQL:HistoryValue/Agg5Min/AggHour" : _settings.HistoryRoot,
                $"原始月库保留 {_policy.RawRetentionMonths} 个月；5 分钟聚合 {_policy.FiveMinuteRetentionDays} 天；小时聚合 {(_policy.HourRetentionDays > 0 ? _policy.HourRetentionDays + " 天" : "永久")}",
                isPostgres
                    ? $"月分区：原始表 {usage.RawFiles} 个 / 聚合表 {usage.AggregateFiles} 个；保留清理只删除已归档并校验通过的月分区"
                    : $"原始月库 {usage.RawFiles} 个 / 聚合年库 {usage.AggregateFiles} 个；原始与聚合物理分离，聚合年库按年合并"),
            new(
                HistoryTier.Archive.ToString(),
                "归档库（压缩校验包）",
                archiveBytes,
                archiveMeasure.Files,
                _archive.ArchiveRoot,
                _policy.ArchiveRetentionMonths > 0 ? $"归档包保留 {_policy.ArchiveRetentionMonths} 个月" : "归档包永久保留",
                $"归档包 {catalog.Count} 个（压缩前 {catalog.TotalOriginalBytes} 字节，压缩率 {catalog.CompressionRatio:0.###}），另含清理前快照")
        };

        var thresholds = new List<HistoryCapacityThreshold>();
        var warnings = new List<string>();
        if (_settings.HistorySizeWarnGb > 0)
        {
            var limit = (long)(_settings.HistorySizeWarnGb * BytesPerGb);
            var exceeded = historyBytes >= limit;
            thresholds.Add(new HistoryCapacityThreshold("history_size_high", "在线历史库容量阈值", nameof(ScadaSettings.HistorySizeWarnGb),
                _settings.HistorySizeWarnGb, historyBytes, exceeded,
                exceeded ? $"在线历史库占用 {historyBytes / BytesPerGb:0.##} GB，已达到阈值 {_settings.HistorySizeWarnGb:0.##} GB" : "在线历史库容量未超阈值"));
            if (exceeded) warnings.Add($"在线历史库占用已达容量阈值（{historyBytes / BytesPerGb:0.##} GB / {_settings.HistorySizeWarnGb:0.##} GB）");
        }
        if (_settings.HistoryArchiveSizeWarnGb > 0)
        {
            var limit = (long)(_settings.HistoryArchiveSizeWarnGb * BytesPerGb);
            var exceeded = archiveBytes >= limit;
            thresholds.Add(new HistoryCapacityThreshold("history_archive_size_high", "归档库容量阈值", nameof(ScadaSettings.HistoryArchiveSizeWarnGb),
                _settings.HistoryArchiveSizeWarnGb, archiveBytes, exceeded,
                exceeded ? $"归档库占用 {archiveBytes / BytesPerGb:0.##} GB，已达到阈值 {_settings.HistoryArchiveSizeWarnGb:0.##} GB" : "归档库容量未超阈值"));
            if (exceeded) warnings.Add($"归档库占用已达容量阈值（{archiveBytes / BytesPerGb:0.##} GB / {_settings.HistoryArchiveSizeWarnGb:0.##} GB）");
        }
        if (!archiveMeasure.ScanComplete || !usage.ScanComplete || !catalog.ScanComplete)
            warnings.Add("部分目录扫描未完成，容量数据可能偏小");

        return new HistoryTierReport(at, tiers, historyBytes + archiveBytes, archiveBytes, catalog.TotalOriginalBytes,
            catalog.CompressionRatio, policy, thresholds, warnings);
    }
}
