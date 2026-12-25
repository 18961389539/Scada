using Scada.Core.Interfaces;

namespace Scada.Core.Models;

/// <summary>能力矩阵中的单行说明：Support 为 true 只代表已实现并通过对应测试。</summary>
public sealed record HistoryBackendCapabilityView(
    string Key,
    string Name,
    bool Supported,
    bool Experimental,
    string Detail);

/// <summary>PostgreSQL 月分区摘要（只读诊断用）。</summary>
public sealed record HistoryPartitionView(
    string Table,
    string Name,
    long FromTs,
    long ToTs,
    long Rows,
    long Bytes);

/// <summary>
/// PostgreSQL 主从状态探测：应用内只做只读观测，不承担数据库级复制。
/// 独立主从由 PostgreSQL 原生流复制/外部编排实现，不能把该探测当作复制能力已由应用实现。
/// </summary>
public sealed record PostgresReplicationStatusView(
    bool IsInRecovery,
    string Role,
    int ConnectedStandbys,
    string? SyncState,
    long? ReplicationLagBytes,
    string Plan,
    IReadOnlyList<string> Notes);

public sealed record PostgresBackupFileView(
    string FileName,
    long Bytes,
    string Sha256,
    DateTimeOffset CreatedAt,
    long TotalRows,
    bool Verified,
    string? Problem);

public sealed record PostgresBackupStatusView(
    DateTimeOffset? LastSuccessfulBackupAt,
    string? LastBackupFileName,
    string? LastBackupSha256,
    long? LastBackupBytes,
    long? LastBackupTotalRows,
    DateTimeOffset? LastBackupVerifiedAt,
    bool? LastBackupVerifyOk,
    DateTimeOffset? LastRestoreDrillAt,
    bool? LastRestoreDrillOk,
    string? LastRestoreDrillDatabase,
    long? LastRestoreDrillDurationMs,
    string? LastRestoreDrillError,
    double? LastBackupAgeHours,
    bool BackupOverdue,
    bool BackupExpired,
    int BackupFileCount,
    long TotalBackupBytes,
    IReadOnlyList<PostgresBackupFileView> Backups,
    IReadOnlyList<string> Warnings);

/// <summary>
/// 历史后端能力与运行状态总览：UI 与维护接口共用，明确展示默认/实验定位、能力矩阵、
/// 分区、归档、备份最近成功时间与过期告警。不在此处虚报未验证能力。
/// </summary>
public sealed record HistoryBackendStatusView(
    DateTimeOffset GeneratedAt,
    string ProviderId,
    string DisplayName,
    bool Experimental,
    string SupportLevel,
    string Notice,
    HistoryBackendCapabilities Capabilities,
    IReadOnlyList<HistoryBackendCapabilityView> CapabilityItems,
    string StorageLayout,
    string? PartitionStrategy,
    int PartitionCount,
    IReadOnlyList<string> Partitions,
    string ArchiveRoot,
    int ArchiveCount,
    long ArchiveBytes,
    long ArchiveOriginalBytes,
    double ArchiveCompressionRatio,
    DateTimeOffset? LastArchiveAt,
    PostgresBackupStatusView? Backup,
    PostgresReplicationStatusView Replication,
    IReadOnlyList<string> Warnings);
