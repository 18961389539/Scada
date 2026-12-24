namespace Scada.Core.Models;

/// <summary>
/// 容量历史采样点：一次采样的完整空间拆分，用于按日/周增长统计与剩余天数预测。
/// 时间戳为 UTC 毫秒；磁盘容量未知时 DiskFreeBytes/DiskTotalBytes 为 0。
/// </summary>
public sealed record CapacitySample(
    long Ts,
    long HistoryDbBytes,
    long SystemDbBytes,
    long WalBytes,
    long SpoolBytes,
    long ReportBytes,
    long OtherBytes,
    long TotalBytes,
    long DiskFreeBytes,
    long DiskTotalBytes,
    bool ScanComplete,
    long ArchiveBytes = 0);

/// <summary>
/// 容量预测结果。Severity: ok / warning / critical / unknown。
/// </summary>
public sealed record CapacityForecast(
    DateTimeOffset CheckedAt,
    double? DailyGrowthBytes,
    double? WeeklyGrowthBytes,
    string Method,
    bool Reliable,
    int SampleCount,
    double SampleSpanDays,
    DateTimeOffset? FirstSampleAt,
    DateTimeOffset? LastSampleAt,
    long DiskFreeBytes,
    long DiskTotalBytes,
    long ReserveBytes,
    double? DaysRemaining,
    string Severity,
    double WarnDays,
    double CriticalDays,
    string? Reason = null);

public static class CapacitySeverity
{
    public const string Ok = "ok";
    public const string Warning = "warning";
    public const string Critical = "critical";
    public const string Unknown = "unknown";
}

/// <summary>一次保留策略预演的结果：与实际清理使用同一套截止规则和待聚合保护。</summary>
public sealed record HistoryRetentionPreview(
    DateTimeOffset CheckedAt,
    int RawRetentionMonths,
    int FiveMinuteRetentionDays,
    int HourRetentionDays,
    string RawCutoffMonth,
    IReadOnlyList<string> RawFiles,
    int RawFilesToDelete,
    long RawBytesToDelete,
    long RawSamplesToDelete,
    IReadOnlyList<string> RawDeferredFiles,
    int RawDeferredPendingWindows,
    long Agg5MinRowsToDelete,
    long AggHourRowsToDelete,
    int AggregateFilesScanned,
    bool ScanComplete,
    // 分层与容量治理追加字段：预演令牌（清理必须携带/匹配且未过期）、将先归档再删除的月库、
    // 将被清理前快照备份的库文件、归档后容量估算。
    string? PreviewId = null,
    DateTimeOffset? ExpiresAt = null,
    IReadOnlyList<string>? RawFilesToArchive = null,
    IReadOnlyList<string>? AggregateFilesToChange = null,
    int CleanupBackupFiles = 0,
    long EstimatedArchiveBytesAfter = 0)
{
    public long TotalRowsToDelete => RawSamplesToDelete + Agg5MinRowsToDelete + AggHourRowsToDelete;
    public int TotalFilesToDelete => RawFilesToDelete;
}

/// <summary>执行一次历史保留清理后的实际删除量，字段与预演口径一致。</summary>
public sealed record HistoryRetentionCleanupResult(
    DateTimeOffset StartedAt,
    DateTimeOffset FinishedAt,
    string RawCutoffMonth,
    int RawFilesDeleted,
    long RawBytesDeleted,
    long RawSamplesDeleted,
    long Agg5MinRowsDeleted,
    long AggHourRowsDeleted,
    IReadOnlyList<string> RawFilesDeferred,
    IReadOnlyList<string> FailedFiles,
    bool ScanComplete,
    // 分层与容量治理追加：清理前后容量报告、释放字节、清理前快照、本次生成的归档包。
    long FreedBytes = 0,
    HistoryCleanupCapacityReport? CapacityBefore = null,
    HistoryCleanupCapacityReport? CapacityAfter = null,
    HistoryCleanupBackupInfo? CleanupBackup = null,
    IReadOnlyList<HistoryArchiveResult>? Archived = null,
    string? BackupError = null);