using Scada.Core.Models;

namespace Scada.Core.Interfaces;

public interface IGatewayHistoryWriter
{
    Task WriteGatewayHistoryAsync(IReadOnlyCollection<HistoryValue> values, CancellationToken cancellationToken);
}

/// <summary>
/// 历史暂存补传的幂等批次写入契约。BatchId 由暂存批次在首次落盘时生成并保持不变，
/// 数据库把“批次已应用”账本与样本写入放在同一事务里，覆盖“已提交但暂存进度未落盘”的崩溃重放。
/// 批次去重不能退化为按 (TagId, Ts) 判定，同一测点同一时间下合法的后续采样仍按历史库既有冲突规则处理。
/// </summary>
public interface IHistoryBatchWriter
{
    Task WriteRawBatchAsync(string batchId, IReadOnlyCollection<HistoryValue> values, CancellationToken cancellationToken);
}

/// <summary>
/// 历史后端能力声明。调用方按能力降级，不根据数据库产品或文件布局做类型判断。
/// 未声明的能力一律按不支持处理；默认实现仅承诺基础写入与查询契约。
/// </summary>
public sealed record HistoryBackendCapabilities(
    string ProviderId,
    bool SupportsRaw,
    bool SupportsFiveMinuteAggregates,
    bool SupportsHourAggregates,
    bool SupportsRetentionPreview,
    bool SupportsArchive,
    bool SupportsBackupPacking,
    bool SupportsReplication,
    bool SupportsIdempotentBatchWrite,
    bool SupportsCompression,
    bool SupportsPartitioning,
    bool SupportsConcurrentQueries,
    // P1-5：能力声明只代表“已实现并有自动化/实库验证”。Experimental 表示该后端仍是显式试验开关，
    // 默认运行路径不依赖它；UI 与文档必须展示该标记，避免交付人员误认为完整生产能力。
    bool Experimental = false)
{
    public static readonly HistoryBackendCapabilities Minimal = new(
        "unknown", true, true, true, false, false, false, false, false, false, false, false);
}

public interface IHistoryStreamReader
{
    /// <summary>按时间区间读取样本：闭区间 [from, to]，两个端点上的样本都返回（原始与聚合分辨率一致）。</summary>
    IAsyncEnumerable<HistoryValue> ReadAsync(IReadOnlyCollection<int> tagIds, long from, long to,
        HistoryResolution resolution, CancellationToken cancellationToken);

    // 历史复盘：取每个测点在指定时刻之前最后一条原始采样；默认实现保持旧存储兼容。
    Task<IReadOnlyList<HistoryValue>> LastBeforeAsync(IReadOnlyCollection<int> tagIds, long ts, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<HistoryValue>>([]);
}

/// <summary>
/// 聚合趋势的流式读取。趋势查询需要同时拿到 Avg/Count/BadCount 与 SimulatedCount，
/// 预算按数据库返回行计（含仅仿真窗口），避免为生成缺口再读一遍同一区间。
/// </summary>
public interface IHistoryAggregateStreamReader
{
    /// <summary>按时间区间读取聚合桶：闭区间 [from, to]，桶时间戳（桶起点）落在区间内的桶都返回。</summary>
    IAsyncEnumerable<AggregatePoint> ReadAggregatePointsAsync(
        IReadOnlyCollection<int> tagIds, long from, long to,
        HistoryResolution resolution, CancellationToken cancellationToken);
}

public interface IHistoryStore
{
    Task WriteRawAsync(IReadOnlyCollection<HistoryValue> values, CancellationToken cancellationToken);
    // 以下 Query* 系列是趋势/序列读取：时间区间统一为闭区间 [from, to]，端点样本或桶都返回。
    Task<IReadOnlyList<HistorySeries>> QueryRawAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken);
    Task WriteAggregate5MinAsync(IReadOnlyCollection<AggregateValue> values, CancellationToken cancellationToken);
    Task WriteAggregateHourAsync(IReadOnlyCollection<AggregateValue> values, CancellationToken cancellationToken);
    Task<IReadOnlyList<HistorySeries>> QueryAggregate5MinAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken);
    Task<IReadOnlyList<HistorySeries>> QueryAggregateHourAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken);
    // 聚合计算的源窗口：左闭右开 [from, to)，保证相邻窗口在边界样本上不重不漏（与趋势读取的闭区间约定区分）。
    Task<IReadOnlyList<AggregateValue>> QueryRawAggregatesAsync(long from, long to, CancellationToken cancellationToken);
    Task<IReadOnlyList<AggregateValue>> Query5MinAggregatesAsync(long from, long to, CancellationToken cancellationToken);
    Task<IReadOnlyList<AggregatePoint>> QueryHourAggregatePointsAsync(
        IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken);
    /// <summary>读取聚合桶序列：闭区间 [from, to]，与 <see cref="IHistoryAggregateStreamReader.ReadAggregatePointsAsync"/> 口径一致。</summary>
    Task<IReadOnlyList<AggregatePoint>> QueryAggregatePointsAsync(
        IReadOnlyCollection<int> tagIds, long from, long to, HistoryResolution resolution, CancellationToken cancellationToken);

    /// <summary>聚合分片最近一次写入时间（UTC 毫秒）；旧分片或未实现的后端返回 null。</summary>
    Task<long?> GetAggregateUpdatedTsAsync(
        IReadOnlyCollection<int> tagIds, long from, long to, HistoryResolution resolution, CancellationToken cancellationToken)
        => Task.FromResult<long?>(null);
}
/// <summary>
/// 历史库后端契约。查询、写入、保留清理、容量、备份打包和复制增量都走这里，
/// 上层不要依赖月库文件路径、rowid 或具体数据库产品。
/// 默认实现为 SQLite（SqliteHistoryBackend）；现有 IHistoryStore 查询/写入签名保持不变。
/// </summary>
public interface IHistoryBackend : IHistoryStore, IHistoryStreamReader, IGatewayHistoryWriter
{
    /// <summary>后端能力声明；旧实现不覆盖时按最小能力处理。</summary>
    HistoryBackendCapabilities Capabilities => HistoryBackendCapabilities.Minimal;

    Task CleanupRetentionAsync(CancellationToken cancellationToken);

    /// <summary>
    /// 保留策略预演：不删除任何数据，按与实际清理相同的截止规则统计预计删除文件/字节/行数，
    /// 并列出因待聚合窗口被保留的文件。未实现的后端返回 null。
    /// </summary>
    Task<HistoryRetentionPreview?> PreviewRetentionAsync(CancellationToken cancellationToken)
        => Task.FromResult<HistoryRetentionPreview?>(null);

    /// <summary>执行保留清理并返回实际删除量；未实现的后端退回 CleanupRetentionAsync 并返回 null。</summary>
    async Task<HistoryRetentionCleanupResult?> CleanupRetentionWithReportAsync(CancellationToken cancellationToken)
    {
        await CleanupRetentionAsync(cancellationToken);
        return null;
    }

    HistoryStoreUsage MeasureUsage();

    /// <summary>
    /// 把后端自己的历史库文件打包到暂存目录（不含写入暂存 spool）。
    /// 返回写入的库文件完整路径，调用方负责计算清单哈希。
    /// </summary>
    Task<IReadOnlyList<string>> PackBackupAsync(string stagingHistoryDirectory, CancellationToken cancellationToken);

    IReadOnlyList<HistoryReplicaCursor> GetReplicaCursors();
    HistoryReplicaRows ReadReplica(string file, string table, long after, int limit);
    void ApplyReplica(HistoryReplicaRows batch);

    Task<IReadOnlyList<HistoryPendingWindow>> ListPendingWindowsAsync(
        bool raw, long latestStartInclusive, int batchSize, CancellationToken cancellationToken);

    Task AcknowledgePendingWindowAsync(HistoryPendingWindow window, CancellationToken cancellationToken);

    Task<bool> HasPendingRawWindowsAsync(long fromInclusive, long toExclusive, CancellationToken cancellationToken);

    /// <summary>按分辨率查询序列。默认转发到现有 IHistoryStore 方法，行为不变。</summary>
    Task<IReadOnlyList<HistorySeries>> QueryAsync(
        IReadOnlyCollection<int> tagIds, long from, long to, HistoryResolution resolution, CancellationToken cancellationToken)
        => resolution switch
        {
            HistoryResolution.Raw => QueryRawAsync(tagIds, from, to, cancellationToken),
            HistoryResolution.FiveMinute => QueryAggregate5MinAsync(tagIds, from, to, cancellationToken),
            HistoryResolution.Hour => QueryAggregateHourAsync(tagIds, from, to, cancellationToken),
            _ => throw new ArgumentOutOfRangeException(nameof(resolution))
        };
}
