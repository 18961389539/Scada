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
    bool ScanComplete);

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
    bool ScanComplete)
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
    bool ScanComplete);