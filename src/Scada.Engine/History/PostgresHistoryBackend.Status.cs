using Microsoft.Extensions.Logging;
using Npgsql;
using Scada.Core.Interfaces;
using Scada.Core.Models;

namespace Scada.Engine.History;

public sealed partial class PostgresHistoryBackend
{
    internal const string ExperimentalNotice =
        "PostgreSQL 历史后端是显式启用的可选实验后端（默认仍为 SQLite）。分区、归档压缩、备份恢复、保留门禁已实现并通过实库测试；" +
        "应用内不实现主从复制（需 PostgreSQL 原生流复制与外部运维），大规模固定机长稳与现场切换演练尚未完成，交付前不得默认切到 PostgreSQL。";

    public async Task<PostgresReplicationStatusView> ProbeReplicationAsync(CancellationToken ct = default)
    {
        const string plan = "PostgreSQL 原生流复制（异步/同步备库）：主库配置 wal_level=replica、max_wal_senders、复制角色与 pg_hba 复制白名单；" +
                            "备库用 pg_basebackup -R 初始化并启动 hot_standby；主备切换由外部编排/pg_ctl promote 执行。本应用只读探测角色与复制状态，不参与复制协议。";
        var notes = new List<string>
        {
            "应用内不支持 SQLite 文件复制协议（Capabilities.SupportsReplication=false）。",
            "生产主从必须由 DBA 按 PostgreSQL 官方流复制方案部署，并纳入独立备份与切换演练。",
            "未连接备库时角色为 primary 且 ConnectedStandbys=0，仅表示只读探测结果，不代表复制已配置。"
        };
        try
        {
            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.OpenAsync(ct);
            bool inRecovery;
            await using (var command = new NpgsqlCommand("SELECT pg_is_in_recovery()", connection))
                inRecovery = (bool)(await command.ExecuteScalarAsync(ct))!;
            if (inRecovery)
            {
                long? lag = null;
                try
                {
                    await using var lagCmd = new NpgsqlCommand("""
                        SELECT CASE WHEN pg_last_wal_receive_lsn() IS NULL THEN NULL
                                    ELSE GREATEST(pg_wal_lsn_diff(pg_last_wal_receive_lsn(), pg_last_wal_replay_lsn()), 0)::bigint END
                        """, connection);
                    var value = await lagCmd.ExecuteScalarAsync(ct);
                    if (value is long l) lag = l;
                }
                catch (PostgresException) { }
                return new PostgresReplicationStatusView(true, "standby", 0, "recovering", lag, plan, notes);
            }
            var standbys = 0;
            string? syncState = null;
            long? replayLag = null;
            try
            {
                await using (var cmd = new NpgsqlCommand("SELECT count(*) FROM pg_stat_replication", connection))
                    standbys = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
                if (standbys > 0)
                {
                    await using var cmd = new NpgsqlCommand("""
                        SELECT string_agg(DISTINCT sync_state, ','),
                               GREATEST(COALESCE(max(pg_wal_lsn_diff(pg_current_wal_lsn(), replay_lsn)), 0), 0)::bigint
                        FROM pg_stat_replication
                        """, connection);
                    await using var reader = await cmd.ExecuteReaderAsync(ct);
                    if (await reader.ReadAsync(ct))
                    {
                        syncState = reader.IsDBNull(0) ? null : reader.GetString(0);
                        replayLag = reader.IsDBNull(1) ? null : reader.GetInt64(1);
                    }
                }
            }
            catch (PostgresException ex)
            {
                notes.Add("当前数据库账号无权读取 pg_stat_replication：" + ex.MessageText);
            }
            return new PostgresReplicationStatusView(false, "primary", standbys, syncState, replayLag, plan, notes);
        }
        catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException)
        {
            notes.Add("复制探测失败：" + ex.Message);
            return new PostgresReplicationStatusView(false, "unknown", 0, null, null, plan, notes);
        }
    }

    public async Task<HistoryBackendStatusView> GetStatusAsync(CancellationToken ct = default)
    {
        var generatedAt = _clock();
        var readiness = PostgresProductionReadiness.Evaluate(ReadinessEvidenceRoot, _serverInfo?.Major, _serverInfo?.Version, generatedAt);
        RefreshCapabilities(readiness);
        var capabilities = Capabilities;
        var experimental = !readiness.ProductionOptional;
        var capabilityItems = HistoryBackendCapabilityCatalog.ForPostgres(capabilities);
        List<PostgresPartitionInfo> partitions;
        try
        {
            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.OpenAsync(ct);
            partitions = await PostgresHistorySchema.ListAllPartitionsAsync(connection, null, exactRows: false, ct);
        }
        catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException)
        {
            _logger.LogWarning(ex, "读取 PostgreSQL 分区清单失败");
            partitions = [];
        }
        var archiveStatuses = await Archive.ListStatusesAsync(ct);
        var archiveCatalog = await Archive.ListAsync(ct);
        var archiveMeasure = Archive.MeasureArchive();
        var backup = await Backups.GetStatusAsync(generatedAt, ct);
        var replication = await ProbeReplicationAsync(ct);
        var warnings = new List<string>();
        foreach (var corrupt in archiveStatuses.Where(x => x.Status == PostgresHistoryArchive.StatusCorrupt))
            warnings.Add($"pg_history_archive_corrupt: 归档 {corrupt.ArchiveId} 校验异常：{corrupt.Error ?? "状态为 Corrupt"}");
        warnings.AddRange(backup.Warnings);
        if (experimental)
            warnings.Add($"pg_production_admission_pending: {readiness.Summary}；证据目录 {readiness.EvidenceRoot}，准入条件见 docs/postgresql-history-operations.md");
        return new HistoryBackendStatusView(
            generatedAt,
            "postgresql",
            experimental ? "PostgreSQL（可选实验后端）" : "PostgreSQL（生产可选后端）",
            Experimental: experimental,
            SupportLevel: readiness.SupportLevel,
            experimental
                ? ExperimentalNotice + " " + readiness.Summary + "。"
                : $"PostgreSQL 已满足生产可选准入（{readiness.ServerVersion ?? "unknown"}，{readiness.Summary}）；SQLite 仍为默认历史后端，本后端保持显式开启（History:Backend=postgresql）。",
            capabilities,
            capabilityItems,
            "PostgreSQL 分区表：HistoryValue / Agg5Min / AggHour 按 UTC 月 RANGE(Ts) 分区，附元数据表",
            "按 UTC 月分区（RANGE(Ts)），写入自动建当月分区，EnsureSchema 预建当月+下月；归档后离线压缩存储",
            partitions.Count,
            partitions.Select(p => p.Name).OrderBy(x => x, StringComparer.Ordinal).ToList(),
            Archive.ArchiveRoot,
            archiveCatalog.Count,
            archiveMeasure.Bytes,
            archiveCatalog.TotalOriginalBytes,
            archiveCatalog.CompressionRatio,
            archiveCatalog.Entries.Count > 0 ? archiveCatalog.Entries.Max(e => e.CreatedAt) : null,
            backup,
            replication,
            warnings);
    }
}

internal static class HistoryBackendCapabilityCatalog
{
    private sealed record Definition(string Key, string Name, Func<HistoryBackendCapabilities, bool> Supported, string Detail);

    private static readonly Definition[] Definitions =
    [
        new("raw", "原始值写入/查询", c => c.SupportsRaw, "raw 采样读取走 COPY/查询流；PostgreSQL 用 Npgsql DataReader 逐行流式返回"),
        new("agg5", "5 分钟聚合", c => c.SupportsFiveMinuteAggregates, "Agg5Min 月分区表，闭区间趋势读取与半开 [from,to) 聚合计算"),
        new("agghour", "小时聚合", c => c.SupportsHourAggregates, "AggHour 月分区表，小时桶写入与读取"),
        new("retention_preview", "保留策略预演", c => c.SupportsRetentionPreview, "预演与清理使用同一截止规则；未归档数据进入 deferred 不删除"),
        new("archive", "历史归档/校验/恢复", c => c.SupportsArchive, "UTC 月压缩归档包（manifest+COPY BINARY，SHA-256/行数校验），状态登记、恢复、归档感知查询"),
        new("backup_packing", "备份打包", c => c.SupportsBackupPacking, "逻辑备份 .pgbak 纳入整库备份暂存目录，并带 .sha256 校验和"),
        new("replication", "历史复制（应用内协议）", c => c.SupportsReplication, "PostgreSQL 后端不实现应用内复制协议；主从由 PostgreSQL 原生流复制承担（外部运维）"),
        new("idempotent_batch", "幂等批次写入", c => c.SupportsIdempotentBatchWrite, "HistoryAppliedBatch 账本与样本同事务提交，重复 BatchId 跳过"),
        new("compression", "冷数据压缩", c => c.SupportsCompression, "归档/备份载荷在 ZIP 容器内压缩（COPY BINARY 字节流），记录压缩率"),
        new("partitioning", "表分区与自动维护", c => c.SupportsPartitioning, "HistoryValue/Agg5Min/AggHour 月分区自动创建；保留清理按分区 DROP"),
        new("concurrent_queries", "并发查询", c => c.SupportsConcurrentQueries, "每查询独立连接、只读流式游标，互不阻塞写入"),
        new("raw_stream", "原始历史流式读取", c => c.SupportsRaw, "IHistoryStreamReader.ReadAsync 与归档流归并按 (TagId,Ts) 输出，内存只保留各源一行头")
    ];

    public static IReadOnlyList<HistoryBackendCapabilityView> ForPostgres(HistoryBackendCapabilities capabilities) =>
        Definitions.Select(d => new HistoryBackendCapabilityView(d.Key, d.Name, d.Supported(capabilities),
            d.Supported(capabilities) && capabilities.Experimental, d.Detail)).ToList();

    public static IReadOnlyList<HistoryBackendCapabilityView> ForSqlite(HistoryBackendCapabilities capabilities)
    {
        var items = Definitions.Select(d =>
        {
            var supported = d.Supported(capabilities);
            var detail = d.Key == "compression"
                ? "SQLite 默认后端不做在线冷压缩（归档包自身为 ZIP 压缩）"
                : d.Key == "partitioning"
                    ? "SQLite 以 raw_YYYYMM.db 月分片 / agg_YYYY.db 年分片实现文件级分区"
                    : d.Key == "replication"
                        ? "SQLite 主备通过应用内文件增量复制协议（IHistoryBackend 复制接口）"
                        : d.Detail;
            return new HistoryBackendCapabilityView(d.Key, d.Name, supported, false, detail);
        }).ToList();
        return items;
    }
}

/// <summary>维护接口与 UI 共用的后端状态装配：SQLite 保持默认稳定标记，PostgreSQL 标明实验能力。</summary>
public static class HistoryBackendStatusFactory
{
    public static async Task<HistoryBackendStatusView> DescribeAsync(IHistoryBackend backend, IHistoryArchive archive,
        CancellationToken ct = default, Func<DateTimeOffset>? clock = null)
    {
        if (backend is PostgresHistoryBackend postgres) return await postgres.GetStatusAsync(ct);
        var now = clock?.Invoke() ?? DateTimeOffset.UtcNow;
        var capabilities = backend.Capabilities;
        var usage = backend.MeasureUsage();
        var catalog = await archive.ListAsync(ct);
        var measure = archive.MeasureArchive();
        var warnings = new List<string>();
        if (!usage.ScanComplete || !measure.ScanComplete || !catalog.ScanComplete) warnings.Add("history_scan_incomplete: 部分目录扫描未完成，容量数据可能偏小");
        return new HistoryBackendStatusView(
            now,
            capabilities.ProviderId,
            "SQLite（默认历史后端）",
            Experimental: false,
            SupportLevel: "default",
            "SQLite 是默认历史后端：月库/年库分片、归档包、整库备份与文件级主备复制为正式路径。",
            capabilities,
            HistoryBackendCapabilityCatalog.ForSqlite(capabilities),
            "SQLite 分片文件：raw_YYYYMM.db 原始月库、agg_YYYY.db 聚合年库（位于 HistoryRoot）",
            "文件级分区：原始按月、聚合按年；归档为 ZIP 自描述包",
            usage.RawFiles + usage.AggregateFiles,
            [],
            archive.ArchiveRoot,
            catalog.Count,
            measure.Bytes,
            catalog.TotalOriginalBytes,
            catalog.CompressionRatio,
            catalog.Entries.Count > 0 ? catalog.Entries.Max(e => e.CreatedAt) : null,
            Backup: null,
            new PostgresReplicationStatusView(false, "sqlite-file-replica", 0, null, null,
                "SQLite 应用内主备增量复制（文件 + rowid 游标）；与 PostgreSQL 数据库级流复制是两套方案",
                ["PostgreSQL 后端不支持该文件复制协议，应用内复制能力声明为 false。"]),
            warnings);
    }
}
