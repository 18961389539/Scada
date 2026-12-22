namespace Scada.Core.Models;

public sealed record IntegrityDatabaseResult(
    string Name,
    string Path,
    bool Ok,
    long Bytes,
    long DurationMs,
    IReadOnlyList<string> Problems);

public sealed record DatabaseIntegrityReport(
    DateTimeOffset CheckedAt,
    bool Ok,
    long DurationMs,
    IReadOnlyList<IntegrityDatabaseResult> Databases);

/// <summary>数据库异常处理报告：记录失败操作、阶段、上下文与可执行的恢复路径。</summary>
public sealed record MaintenanceExceptionRecord(
    string Id,
    DateTimeOffset Ts,
    string Operation,
    string Stage,
    string ErrorType,
    string Message,
    string? Context,
    IReadOnlyList<string> RecoveryPath,
    bool Acknowledged = false,
    DateTimeOffset? AcknowledgedAt = null,
    string? AcknowledgedBy = null);

/// <summary>维护中心操作记录（最近若干次，失败时带恢复路径）。</summary>
public sealed record MaintenanceOperationRecord(
    string Id,
    string Kind,
    DateTimeOffset StartedAt,
    DateTimeOffset FinishedAt,
    bool Ok,
    string Summary,
    string? Error,
    string? ExceptionId,
    IReadOnlyList<string> RecoveryPath,
    IReadOnlyList<string> PrecheckIssues,
    string? Details = null);

/// <summary>维护中心持久化状态：最近完整性检查、最近保留清理与最近一次全量维护。</summary>
public sealed record MaintenancePersistedState(
    DatabaseIntegrityReport? LastIntegrityCheck = null,
    HistoryRetentionCleanupResult? LastRetentionCleanup = null,
    MaintenanceOperationRecord? LastFullMaintenance = null,
    IReadOnlyList<MaintenanceOperationRecord>? RecentOperations = null);