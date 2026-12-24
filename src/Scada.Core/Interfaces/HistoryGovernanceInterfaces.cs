using Scada.Core.Models;

namespace Scada.Core.Interfaces;

/// <summary>
/// 历史数据保留策略抽象：原始月库、5 分钟聚合、小时聚合与归档库各有一条可配置的保留周期，
/// 预演、清理、自动归档与容量报告统一向这里取截止规则，避免多处各算一套。
/// </summary>
public interface IHistoryRetentionPolicy
{
    int RawRetentionMonths { get; }
    int FiveMinuteRetentionDays { get; }
    int HourRetentionDays { get; }
    int ArchiveRetentionMonths { get; }

    (int Year, int Month) RawCutoff(DateTimeOffset now);
    string RawCutoffMonth(DateTimeOffset now);
    bool IsRawExpired(int year, int month, DateTimeOffset now);
    (long FiveMinuteCutoff, long? HourCutoff) AggregateCutoffs(DateTimeOffset now);
    DateTimeOffset? ArchiveCutoff(DateTimeOffset now);
    bool IsArchiveExpired(DateTimeOffset archivedAt, DateTimeOffset now);
    HistoryRetentionPolicySnapshot Describe(DateTimeOffset now);
}

/// <summary>
/// 归档库契约：把已结束的原始月库打成自描述压缩包（manifest + payload，SHA-256 校验），
/// 支持校验、独立恢复、过期清理、按需解压只读缓存以及清理前快照备份。
/// </summary>
public interface IHistoryArchive
{
    string ArchiveRoot { get; }

    Task<HistoryArchiveCatalog> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>返回时间范围 [from, to] 内可用的归档包 ID（月包或日包，按文件名定位，不读包内容）。</summary>
    IReadOnlyList<string> FindArchiveIdsCovering(long from, long to);

    /// <summary>
    /// 把一个已结束的原始月库打包进归档库并校验通过后移出在线库；归档已存在且样本数一致时幂等返回。
    /// </summary>
    Task<HistoryArchiveResult> ArchiveRawMonthAsync(int year, int month, CancellationToken cancellationToken = default);

    /// <summary>按策略把已到期（超过 HistoryArchiveAfterDays）的已结束原始月库归档并移出在线库。</summary>
    Task<IReadOnlyList<HistoryArchiveResult>> ArchiveEligibleAsync(DateTimeOffset now, CancellationToken cancellationToken = default);

    Task<HistoryArchiveVerification> VerifyAsync(string archiveId, CancellationToken cancellationToken = default);

    /// <summary>
    /// 独立恢复归档包。targetDirectory 为空时恢复到在线历史库（月包还原为 raw_YYYYMM.db，日包合并进所属月库）；
    /// 指定其他目录时解出独立 SQLite 文件。只需归档文件本身，不依赖目录或原在线库。
    /// </summary>
    Task<HistoryArchiveRestoreResult> RestoreAsync(string archiveId, string? targetDirectory = null, bool overwrite = false,
        CancellationToken cancellationToken = default);

    /// <summary>从任意归档/清理前备份文件独立恢复（不查目录、不依赖归档根目录）。</summary>
    HistoryArchiveRestoreResult RestoreFile(string archiveFilePath, string targetDirectory, bool overwrite = false);

    Task<HistoryArchivePruneResult> PruneAsync(DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>返回归档包解压后的只读 SQLite 缓存文件路径；解压时校验归档与载荷哈希。</summary>
    Task<string?> ResolveReadablePathAsync(string archiveId, CancellationToken cancellationToken = default);

    HistoryArchiveMeasure MeasureArchive();

    /// <summary>清理前快照：把预演中将被删除/改动的库文件打包到归档根目录的 cleanup-backups 下。</summary>
    Task<HistoryCleanupBackupInfo?> CreateCleanupBackupAsync(HistoryRetentionPreview preview, CancellationToken cancellationToken = default);

    Task<int> PruneCleanupBackupsAsync(CancellationToken cancellationToken = default);

    IReadOnlyList<HistoryCleanupBackupInfo> ListCleanupBackups();
}

/// <summary>
/// 历史查询计划器：根据时间范围与分辨率给出读取源（在线月库/年库或归档包），
/// 所有源都是只读的，查询不进入实时采集/控制路径，也不持有任何写锁。
/// </summary>
public interface IHistoryQueryPlanner
{
    HistoryQueryPlan Plan(IReadOnlyCollection<int> tagIds, long from, long to, HistoryResolution resolution, DateTimeOffset now);
}