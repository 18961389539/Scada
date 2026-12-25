using Scada.Core.Models;

namespace Scada.Engine.History;

/// <summary>PostgreSQL 归档包内每张表的载荷清单。</summary>
public sealed record PostgresArchiveTableManifest(
    string Table,
    string Entry,
    long RowCount,
    long PayloadBytes,
    string Sha256);

/// <summary>PostgreSQL 历史月归档包清单（manifest.json），包内同时包含原始、5 分钟与小时三张表。</summary>
public sealed record PostgresHistoryArchiveManifest(
    int FormatVersion,
    string ArchiveId,
    string Kind,
    string Granularity,
    string Provider,
    int Year,
    int Month,
    long FromTs,
    long ToTs,
    long TotalRows,
    long DistinctTags,
    IReadOnlyList<PostgresArchiveTableManifest> Tables,
    DateTimeOffset CreatedAt,
    string? CreatedBy = null);

public sealed record PostgresArchiveStatusInfo(
    string ArchiveId,
    string FileName,
    string Status,
    string FilePath,
    string Sha256,
    long ArchiveBytes,
    long OriginalBytes,
    long RowCount,
    DateTimeOffset CreatedAt,
    DateTimeOffset? VerifiedAt,
    DateTimeOffset? RestoredAt,
    string? Error);

public sealed record PostgresArchiveRestoreReport(
    string ArchiveId,
    bool Ok,
    string TargetDatabase,
    IReadOnlyList<PostgresRestoreTableVerification> Tables,
    long RestoredRows,
    string FileSha256,
    IReadOnlyList<string> Problems,
    DateTimeOffset RestoredAt);

public sealed record PostgresBackupTableResult(
    string Table,
    long RowCount,
    long PayloadBytes,
    string PayloadSha256,
    IReadOnlyList<string> Months);

/// <summary>PostgreSQL 历史库逻辑备份清单（manifest.json）。</summary>
public sealed record PostgresHistoryBackupManifest(
    int FormatVersion,
    string BackupId,
    string Kind,
    string Provider,
    DateTimeOffset CreatedAt,
    string? SourceDatabase,
    string ServerVersion,
    long TotalRows,
    IReadOnlyList<PostgresBackupTableResult> Tables);

public sealed record PostgresBackupResult(
    string BackupId,
    string FileName,
    string FilePath,
    string Sha256,
    long Bytes,
    DateTimeOffset CreatedAt,
    long TotalRows,
    IReadOnlyList<PostgresBackupTableResult> Tables);

public sealed record PostgresBackupTableVerification(
    string Table,
    bool HashOk,
    bool CountOk,
    long ExpectedRows,
    long ActualRows,
    long PayloadBytes,
    string ExpectedSha256,
    string ActualSha256,
    IReadOnlyList<string> Problems);

public sealed record PostgresBackupVerification(
    string FileName,
    string FilePath,
    bool Ok,
    bool FileHashOk,
    bool ManifestOk,
    IReadOnlyList<PostgresBackupTableVerification> Tables,
    IReadOnlyList<string> Problems,
    string ActualSha256,
    string? ExpectedSha256,
    DateTimeOffset CheckedAt);

public sealed record PostgresRestoreTableVerification(
    string Table,
    long ExpectedRows,
    long ActualRows,
    bool RowCountOk,
    string ExpectedSha256,
    string ActualSha256,
    bool ChecksumOk);

public sealed record PostgresRestoreResult(
    string FileName,
    bool Ok,
    string TargetDatabase,
    DateTimeOffset StartedAt,
    DateTimeOffset FinishedAt,
    long DurationMs,
    IReadOnlyList<PostgresRestoreTableVerification> Tables,
    IReadOnlyList<string> Problems);

public sealed record PostgresRestoreDrillResult(
    string BackupFileName,
    bool Ok,
    string TemporaryDatabase,
    long DurationMs,
    PostgresRestoreResult? Restore,
    IReadOnlyList<string> Problems,
    DateTimeOffset FinishedAt);

/// <summary>最近一次成功备份、校验、恢复演练与归档状态；落盘于备份目录 state.json。</summary>
public sealed record PostgresHistoryMaintenanceState(
    DateTimeOffset? LastSuccessfulBackupAt = null,
    string? LastBackupFileName = null,
    string? LastBackupSha256 = null,
    long? LastBackupBytes = null,
    long? LastBackupTotalRows = null,
    DateTimeOffset? LastBackupVerifiedAt = null,
    bool? LastBackupVerifyOk = null,
    string? LastBackupVerifyError = null,
    DateTimeOffset? LastRestoreDrillAt = null,
    bool? LastRestoreDrillOk = null,
    string? LastRestoreDrillDatabase = null,
    long? LastRestoreDrillDurationMs = null,
    string? LastRestoreDrillError = null);
