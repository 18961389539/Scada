using Scada.Core.Models;

namespace Scada.Engine.Maintenance;

public sealed record MaintenanceDiskInfo(string Root, long TotalBytes, long FreeBytes);

public sealed record MaintenanceCapacityBreakdown(
    long HistoryDbBytes,
    long SystemDbBytes,
    long WalBytes,
    long SpoolBytes,
    long ReportBytes,
    long OtherBytes,
    long TotalBytes,
    MaintenanceDiskInfo Disk,
    bool ScanComplete);

public sealed record MaintenanceLoadInfo(
    int ActiveHistoryQueries,
    int MaxConcurrentQueries,
    int BusBacklog,
    long SpoolBytes,
    long SpoolWarnBytes,
    bool WriterDegraded,
    string? WriterSummary,
    bool MaintenanceBusy,
    long ProcessMemoryBytes,
    int ProcessorCount);

public sealed record MaintenancePrecheckItem(
    string Code,
    string Category,
    bool Ok,
    bool Blocking,
    string Severity,
    string Message);

public sealed record MaintenancePrecheckReport(
    DateTimeOffset CheckedAt,
    bool Ok,
    bool CanRunHeavy,
    IReadOnlyList<MaintenancePrecheckItem> Items);

public sealed record MaintenanceBackupInfo(
    DateTimeOffset? At,
    string? FileName,
    bool? Ok,
    double? AgeSeconds,
    string? Source,
    bool? RestoreDrillOk);

public sealed record MaintenanceRetentionInfo(
    int RawRetentionMonths,
    int FiveMinuteRetentionDays,
    int HourRetentionDays,
    HistoryRetentionCleanupResult? LastCleanup,
    DateTimeOffset? LastCleanupAt);

public sealed record MaintenanceCapacityAlert(
    string Code,
    string Severity,
    string Message,
    double? DaysRemaining);

public sealed record MaintenanceCenterOverview(
    DateTimeOffset GeneratedAt,
    CapacitySample Capacity,
    CapacityForecast Forecast,
    MaintenanceLoadInfo Load,
    MaintenancePrecheckReport Precheck,
    MaintenanceBackupInfo LastBackup,
    DatabaseIntegrityReport? LastIntegrityCheck,
    MaintenanceRetentionInfo Retention,
    IReadOnlyList<MaintenanceOperationRecord> RecentOperations,
    IReadOnlyList<MaintenanceExceptionRecord> OpenExceptions,
    IReadOnlyList<MaintenanceCapacityAlert> Alerts);

public sealed record MaintenanceOperationOutcome(
    string OperationId,
    string Kind,
    bool Ok,
    bool Blocked,
    string Summary,
    string? Error,
    string? ExceptionId,
    IReadOnlyList<string> RecoveryPath,
    MaintenancePrecheckReport Precheck,
    IReadOnlyList<string> PrecheckIssues,
    object? Result,
    DateTimeOffset StartedAt,
    DateTimeOffset FinishedAt);

public sealed class MaintenanceBusyException(string message) : Exception(message);