using Scada.Core.Enums;

namespace Scada.Core.Models;

/// <summary>
/// 归档包内的清单（manifest.json）。归档包是自描述 ZIP：manifest.json + payload.db，
/// 只凭归档文件本身即可校验并独立恢复，不依赖在线历史库或目录文件。
/// </summary>
public sealed record HistoryArchiveManifest(
    int FormatVersion,
    string ArchiveId,
    string Kind,
    string Granularity,
    string SourceShard,
    long FromTs,
    long ToTs,
    long SampleCount,
    int DistinctTags,
    long PayloadBytes,
    string PayloadSha256,
    DateTimeOffset CreatedAt,
    string? CreatedBy = null);

/// <summary>归档目录条目（由归档包自身 manifest + 文件统计推导，目录文件仅作缓存）。</summary>
public sealed record HistoryArchiveEntry(
    string ArchiveId,
    string Kind,
    string Granularity,
    string FileName,
    string Sha256,
    long OriginalBytes,
    long ArchiveBytes,
    long SampleCount,
    long FromTs,
    long ToTs,
    int DistinctTags,
    DateTimeOffset CreatedAt,
    string SourceShard,
    int FormatVersion = 1,
    string? VerifiedAt = null,
    string? RestoredAt = null)
{
    public double CompressionRatio => OriginalBytes > 0 ? (double)ArchiveBytes / OriginalBytes : 1d;
    public long SavedBytes => Math.Max(0, OriginalBytes - ArchiveBytes);
}

public sealed record HistoryArchiveCatalog(
    DateTimeOffset ScannedAt,
    string ArchiveRoot,
    IReadOnlyList<HistoryArchiveEntry> Entries,
    long TotalArchiveBytes,
    long TotalOriginalBytes,
    long TotalSamples,
    bool ScanComplete)
{
    public int Count => Entries.Count;
    public double CompressionRatio => TotalOriginalBytes > 0 ? (double)TotalArchiveBytes / TotalOriginalBytes : 1d;
}

public sealed record HistoryArchiveResult(
    string ArchiveId,
    string FileName,
    bool Ok,
    bool Created,
    long OriginalBytes,
    long ArchiveBytes,
    double CompressionRatio,
    string Sha256,
    long SampleCount,
    int PackageCount,
    IReadOnlyList<string> Problems);

public sealed record HistoryArchiveVerification(
    string ArchiveId,
    string FileName,
    bool Ok,
    bool ArchiveHashOk,
    bool PayloadHashOk,
    bool IntegrityOk,
    bool CountOk,
    string ExpectedSha256,
    string ActualSha256,
    long SampleCount,
    IReadOnlyList<string> Problems,
    DateTimeOffset CheckedAt);

public sealed record HistoryArchiveRestoreResult(
    string ArchiveId,
    bool Ok,
    string TargetDirectory,
    string RestoredFile,
    IReadOnlyList<string> RestoredFiles,
    long RestoredSamples,
    long RestoredBytes,
    string Sha256,
    IReadOnlyList<string> Problems);

public sealed record HistoryArchivePruneResult(int Removed, long FreedBytes, IReadOnlyList<string> RemovedArchives);

public sealed record HistoryCleanupBackupInfo(
    string FileName,
    string FullPath,
    long Bytes,
    string Sha256,
    int Files,
    long Rows,
    DateTimeOffset CreatedAt);

/// <summary>归档库占用，供容量统计与阈值告警使用。</summary>
public sealed record HistoryArchiveMeasure(long Bytes, int Files, bool ScanComplete);

public sealed record HistoryRetentionRule(
    string Id,
    string Tier,
    string Name,
    string SettingName,
    int ConfiguredValue,
    string Unit,
    bool Enabled,
    DateTimeOffset? Cutoff,
    string Description);

/// <summary>生效中的保留策略快照：保留周期全部来自 ScadaSettings，可经接口查询。</summary>
public sealed record HistoryRetentionPolicySnapshot(
    DateTimeOffset EvaluatedAt,
    int RawRetentionMonths,
    int FiveMinuteRetentionDays,
    int HourRetentionDays,
    int ArchiveRetentionMonths,
    string RawCutoffMonth,
    IReadOnlyList<HistoryRetentionRule> Rules);

/// <summary>清理前后各测一次的分层容量，用于“清理后容量报告”。</summary>
public sealed record HistoryCleanupCapacityReport(
    DateTimeOffset MeasuredAt,
    long TotalBytes,
    long RawBytes,
    long AggregateBytes,
    long ArchiveBytes,
    long JournalBytes,
    long SpoolBytes,
    long DiskFreeBytes,
    int RawFiles,
    int AggregateFiles,
    int ArchiveFiles,
    bool ScanComplete);

public sealed record HistoryTierUsage(
    string Tier,
    string Name,
    long Bytes,
    int Files,
    string Location,
    string Retention,
    string Description);

public sealed record HistoryCapacityThreshold(
    string Code,
    string Name,
    string SettingName,
    double SettingValueGb,
    long ObservedBytes,
    bool Exceeded,
    string Message);

public sealed record HistoryTierReport(
    DateTimeOffset GeneratedAt,
    IReadOnlyList<HistoryTierUsage> Tiers,
    long TotalBytes,
    long ArchiveBytes,
    long ArchiveOriginalBytes,
    double ArchiveCompressionRatio,
    HistoryRetentionPolicySnapshot Policy,
    IReadOnlyList<HistoryCapacityThreshold> Thresholds,
    IReadOnlyList<string> Warnings);

public enum HistoryQuerySourceKind
{
    ActiveShard,
    ArchivePackage,
    Unavailable
}

/// <summary>
/// 一次历史查询的执行源。只读连接 + 私有缓存 + 独立并发槽：查询计划不包含任何写操作，
/// 也不会打开实时总线/采集线程持有的写连接。
/// </summary>
public sealed record HistoryQuerySource(
    HistoryQuerySourceKind Kind,
    HistoryTier Tier,
    HistoryResolution Resolution,
    string Name,
    string Location,
    long From,
    long To,
    bool RequiresMaterialization,
    bool ReadOnly);

public sealed record HistoryQueryPlan(
    DateTimeOffset GeneratedAt,
    IReadOnlyList<int> TagIds,
    long From,
    long To,
    HistoryResolution Resolution,
    IReadOnlyList<HistoryQuerySource> Sources,
    int ActiveShardCount,
    int ArchivePackageCount,
    int UnavailableCount,
    bool UsesArchive,
    bool BlocksRealtimeAcquisition,
    int MaxConcurrentQueries,
    int TimeoutSeconds,
    string Isolation);