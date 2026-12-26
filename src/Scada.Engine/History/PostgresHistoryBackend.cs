using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using HistoryRow = Scada.Core.Models.HistoryValue;

namespace Scada.Engine.History;

/// <summary>
/// PostgreSQL 历史后端（可选实验后端，默认仍为 SQLite）。
/// P1-5 生产化：UTC 月分区表（HistoryValue/Agg5Min/AggHour）自动建/清，索引组合
/// PK(TagId,Ts)/(Ts,TagId)/覆盖(TagId,Ts DESC)；压缩归档（创建/校验/状态/恢复/统一查询合并）；
/// 逻辑备份/校验/恢复演练/过期告警；保留策略只删除已归档且校验通过的数据。
/// 应用内不实现 PostgreSQL 主从复制（SupportsReplication=false），由数据库原生流复制承担。
/// </summary>
public sealed partial class PostgresHistoryBackend : IHistoryBackend, IHistoryAggregateStreamReader, IHistoryBatchWriter
{
    private readonly string _connectionString;
    private readonly ScadaSettings _settings;
    private readonly ConfigurableHistoryRetentionPolicy _policy;
    private readonly ILogger _logger;
    private readonly Func<DateTimeOffset> _clock;
    private readonly (int Major, string Version)? _serverInfo;
    private HistoryBackendCapabilities _capabilities;
    private long _skippedAppliedBatches;

    public PostgresHistoryArchive Archive { get; }
    public PostgresHistoryBackupService Backups { get; }

    /// <summary>
    /// 能力声明。Experimental 由生产可选准入门禁推导：证据目录 6 项证据全部通过且匹配当前服务器主版本时为 false
    /// （supportLevel=production-optional），否则保持 true（实验后端）。GetStatusAsync 会按最新证据刷新。
    /// </summary>
    public HistoryBackendCapabilities Capabilities => Volatile.Read(ref _capabilities);

    internal (int Major, string Version)? ServerInfo => _serverInfo;

    public int? ServerMajor => _serverInfo?.Major;

    public string? ServerVersion => _serverInfo?.Version;

    internal string ReadinessEvidenceRoot => PostgresProductionReadiness.ResolveEvidenceRoot(_settings);

    public long SkippedAppliedBatches => Interlocked.Read(ref _skippedAppliedBatches);

    public PostgresHistoryBackend(string connectionString, IOptions<ScadaSettings>? settings = null,
        ILogger<PostgresHistoryBackend>? logger = null, Func<DateTimeOffset>? clock = null)
    {
        if (string.IsNullOrWhiteSpace(connectionString)) throw new ArgumentException("PostgreSQL 连接字符串不能为空", nameof(connectionString));
        _connectionString = connectionString;
        _settings = settings?.Value ?? new ScadaSettings();
        _policy = new ConfigurableHistoryRetentionPolicy(_settings);
        _logger = logger ?? NullLogger<PostgresHistoryBackend>.Instance;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        PostgresHistorySchema.EnsureSchema(_connectionString, _clock());
        _serverInfo = TryDetectServerInfo(_connectionString);
        var initialReadiness = PostgresProductionReadiness.Evaluate(ReadinessEvidenceRoot, _serverInfo?.Major, _serverInfo?.Version, _clock());
        _capabilities = CreateCapabilities(experimental: !initialReadiness.ProductionOptional);
        Backups = new PostgresHistoryBackupService(_connectionString, _settings, _logger, _clock);
        Archive = new PostgresHistoryArchive(_connectionString, _settings, _logger, _clock, Backups);
    }

    private static HistoryBackendCapabilities CreateCapabilities(bool experimental) => new(
        ProviderId: "postgresql",
        SupportsRaw: true,
        SupportsFiveMinuteAggregates: true,
        SupportsHourAggregates: true,
        SupportsRetentionPreview: true,
        SupportsArchive: true,
        SupportsBackupPacking: true,
        SupportsReplication: false,
        SupportsIdempotentBatchWrite: true,
        SupportsCompression: true,
        SupportsPartitioning: true,
        SupportsConcurrentQueries: true,
        Experimental: experimental);

    private static (int Major, string Version)? TryDetectServerInfo(string connectionString)
    {
        try
        {
            using var connection = new NpgsqlConnection(connectionString);
            connection.Open();
            using var command = new NpgsqlCommand("SELECT current_setting('server_version_num')::int, current_setting('server_version')", connection);
            using var reader = command.ExecuteReader();
            return reader.Read() ? (reader.GetInt32(0) / 10000, reader.GetString(1)) : null;
        }
        catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException or TimeoutException)
        {
            return null;
        }
    }

    private void RefreshCapabilities(PostgresProductionReadinessView readiness)
    {
        var expectedExperimental = !readiness.ProductionOptional;
        if (Capabilities.Experimental != expectedExperimental)
            Volatile.Write(ref _capabilities, CreateCapabilities(experimental: !readiness.ProductionOptional));
    }

    private NpgsqlConnection Open()
    {
        var connection = new NpgsqlConnection(_connectionString);
        connection.Open();
        return connection;
    }

    public async Task WriteRawAsync(IReadOnlyCollection<HistoryRow> values, CancellationToken cancellationToken)
    {
        if (values.Count == 0) return;
        await WriteRawCoreAsync(KeepLastPerTimestamp(values), batchId: null, cancellationToken);
    }

    public async Task WriteRawBatchAsync(string batchId, IReadOnlyCollection<HistoryRow> values, CancellationToken cancellationToken)
    {
        if (values.Count == 0) return;
        if (string.IsNullOrWhiteSpace(batchId)) { await WriteRawAsync(values, cancellationToken); return; }
        await WriteRawCoreAsync(KeepLastPerTimestamp(values), batchId, cancellationToken);
    }

    public Task WriteGatewayHistoryAsync(IReadOnlyCollection<HistoryRow> values, CancellationToken cancellationToken) =>
        WriteRawCoreAsync(values, batchId: null, cancellationToken);

    private async Task WriteRawCoreAsync(IReadOnlyCollection<HistoryRow> values, string? batchId, CancellationToken ct)
    {
        if (values.Count == 0) return;
        var rows = values as IReadOnlyList<HistoryRow> ?? values.ToArray();
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        if (batchId is not null)
        {
            await using var exists = new NpgsqlCommand("""SELECT 1 FROM "HistoryAppliedBatch" WHERE "BatchId" = @batch""", connection, transaction);
            exists.Parameters.AddWithValue("batch", batchId);
            if (await exists.ExecuteScalarAsync(ct) is not null)
            {
                Interlocked.Increment(ref _skippedAppliedBatches);
                await transaction.CommitAsync(ct);
                return;
            }
        }
        await PostgresHistorySchema.EnsurePartitionsForTimestampsAsync(connection, transaction,
            PostgresHistorySchema.HistoryValue, rows.Select(x => x.Ts), ct);
        const int chunkSize = 1000;
        for (var offset = 0; offset < rows.Count; offset += chunkSize)
        {
            var chunk = rows.Skip(offset).Take(chunkSize).ToArray();
            await using var command = new NpgsqlCommand("""
                INSERT INTO "HistoryValue" ("TagId","Ts","Value","Quality","Text","Simulated")
                SELECT * FROM unnest(@tag::integer[], @ts::bigint[], @value::double precision[], @quality::integer[], @text::text[], @sim::boolean[])
                ON CONFLICT ("TagId", "Ts") DO UPDATE SET
                    "Value" = excluded."Value", "Quality" = excluded."Quality", "Text" = excluded."Text", "Simulated" = excluded."Simulated"
                WHERE (NOT excluded."Simulated" AND "HistoryValue"."Simulated")
                   OR (excluded."Simulated" = "HistoryValue"."Simulated" AND
                       CASE excluded."Quality" WHEN 2 THEN 3 WHEN 1 THEN 2 WHEN 3 THEN 1 ELSE 0 END >
                       CASE "HistoryValue"."Quality" WHEN 2 THEN 3 WHEN 1 THEN 2 WHEN 3 THEN 1 ELSE 0 END)
                """, connection, transaction);
            command.Parameters.AddWithValue("tag", chunk.Select(x => x.TagId).ToArray());
            command.Parameters.AddWithValue("ts", chunk.Select(x => x.Ts).ToArray());
            command.Parameters.AddWithValue("value", chunk.Select(x => x.Value).ToArray());
            command.Parameters.AddWithValue("quality", chunk.Select(x => (int)x.Quality).ToArray());
            command.Parameters.AddWithValue("text", chunk.Select(x => x.Text).ToArray());
            command.Parameters.AddWithValue("sim", chunk.Select(x => x.Simulated).ToArray());
            await command.ExecuteNonQueryAsync(ct);
        }
        if (batchId is not null)
        {
            await using var mark = new NpgsqlCommand("""
                INSERT INTO "HistoryAppliedBatch" ("BatchId","AppliedAt") VALUES (@batch, @at)
                """, connection, transaction);
            mark.Parameters.AddWithValue("batch", batchId);
            mark.Parameters.AddWithValue("at", _clock().ToUnixTimeMilliseconds());
            await mark.ExecuteNonQueryAsync(ct);
        }
        await transaction.CommitAsync(ct);
    }

    public async Task WriteAggregate5MinAsync(IReadOnlyCollection<AggregateValue> values, CancellationToken ct) =>
        await WriteAggregatesAsync(values, hour: false, ct);

    public async Task WriteAggregateHourAsync(IReadOnlyCollection<AggregateValue> values, CancellationToken ct) =>
        await WriteAggregatesAsync(values, hour: true, ct);

    private async Task WriteAggregatesAsync(IReadOnlyCollection<AggregateValue> values, bool hour, CancellationToken ct)
    {
        if (values.Count == 0) return;
        var rows = values.ToArray();
        var table = hour ? PostgresHistorySchema.AggHour : PostgresHistorySchema.Agg5Min;
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await PostgresHistorySchema.EnsurePartitionsForTimestampsAsync(connection, transaction, table, rows.Select(x => x.Ts), ct);
        for (var offset = 0; offset < rows.Length; offset += 1000)
        {
            var chunk = rows.Skip(offset).Take(1000).ToArray();
            await using var command = new NpgsqlCommand($"""
                INSERT INTO {PostgresHistorySchema.Quote(table)} ("TagId","Ts","Avg","Min","Max","Count","BadCount","SimulatedCount")
                SELECT * FROM unnest(@tag::integer[], @ts::bigint[], @avg::double precision[], @min::double precision[], @max::double precision[], @count::integer[], @bad::integer[], @sim::integer[])
                ON CONFLICT ("TagId","Ts") DO UPDATE SET "Avg"=excluded."Avg","Min"=excluded."Min","Max"=excluded."Max",
                    "Count"=excluded."Count","BadCount"=excluded."BadCount","SimulatedCount"=excluded."SimulatedCount"
                """, connection, transaction);
            command.Parameters.AddWithValue("tag", chunk.Select(x => x.TagId).ToArray());
            command.Parameters.AddWithValue("ts", chunk.Select(x => x.Ts).ToArray());
            command.Parameters.AddWithValue("avg", chunk.Select(x => x.Avg).ToArray());
            command.Parameters.AddWithValue("min", chunk.Select(x => x.Min).ToArray());
            command.Parameters.AddWithValue("max", chunk.Select(x => x.Max).ToArray());
            command.Parameters.AddWithValue("count", chunk.Select(x => x.Count).ToArray());
            command.Parameters.AddWithValue("bad", chunk.Select(x => x.BadCount).ToArray());
            command.Parameters.AddWithValue("sim", chunk.Select(x => x.SimulatedCount).ToArray());
            await command.ExecuteNonQueryAsync(ct);
        }
        await using var state = new NpgsqlCommand("""
            INSERT INTO "AggregateState" ("Resolution","UpdatedTs") VALUES (@resolution,@ts)
            ON CONFLICT ("Resolution") DO UPDATE SET "UpdatedTs"=excluded."UpdatedTs"
            """, connection, transaction);
        state.Parameters.AddWithValue("resolution", hour ? (int)HistoryResolution.Hour : (int)HistoryResolution.FiveMinute);
        state.Parameters.AddWithValue("ts", _clock().ToUnixTimeMilliseconds());
        await state.ExecuteNonQueryAsync(ct);
        await transaction.CommitAsync(ct);
    }

    public async IAsyncEnumerable<HistoryRow> ReadAsync(IReadOnlyCollection<int> tagIds, long from, long to,
        HistoryResolution resolution, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (tagIds.Count == 0 || to < from) yield break;
        if (resolution == HistoryResolution.Raw)
        {
            await foreach (var row in ReadRawStreamAsync(tagIds, from, to, cancellationToken).WithCancellation(cancellationToken))
                yield return row;
            yield break;
        }
        var table = resolution switch
        {
            HistoryResolution.FiveMinute => PostgresHistorySchema.Agg5Min,
            HistoryResolution.Hour => PostgresHistorySchema.AggHour,
            _ => throw new ArgumentOutOfRangeException(nameof(resolution))
        };
        await foreach (var point in ReadAggregateStreamAsync(table, tagIds, from, to, cancellationToken).WithCancellation(cancellationToken))
        {
            if (point.Count <= 0) continue;
            yield return new HistoryRow(point.TagId, point.Ts, point.Avg, point.BadCount > 0 ? TagQuality.Uncertain : TagQuality.Good);
        }
    }

    public async IAsyncEnumerable<AggregatePoint> ReadAggregatePointsAsync(IReadOnlyCollection<int> tagIds, long from, long to,
        HistoryResolution resolution, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (tagIds.Count == 0 || to < from) yield break;
        var table = resolution switch
        {
            HistoryResolution.FiveMinute => PostgresHistorySchema.Agg5Min,
            HistoryResolution.Hour => PostgresHistorySchema.AggHour,
            _ => throw new ArgumentOutOfRangeException(nameof(resolution))
        };
        await foreach (var point in ReadAggregateStreamAsync(table, tagIds, from, to, cancellationToken).WithCancellation(cancellationToken))
            yield return point;
    }

    public async Task<IReadOnlyList<HistorySeries>> QueryRawAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken ct)
    {
        if (tagIds.Count == 0 || to < from) return [];
        // P1-6：兼容物化接口仍走底层流式读取，但受源点数上限与请求超时保护；上层默认应使用 IAsyncEnumerable（ReadAsync/StreamSeriesAsync）。
        return await HistorySeriesCollector.CollectRawBoundedAsync(
            token => ReadRawStreamAsync(tagIds, from, to, token),
            Math.Max(1, _settings.HistoryQueryMaxReadPoints), _settings.HistoryQueryTimeoutSeconds, ct);
    }

    public async Task<IReadOnlyList<HistorySeries>> QueryAggregate5MinAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken ct) =>
        await ToAggregateSeriesAsync(tagIds, from, to, PostgresHistorySchema.Agg5Min, ct);

    public async Task<IReadOnlyList<HistorySeries>> QueryAggregateHourAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken ct) =>
        await ToAggregateSeriesAsync(tagIds, from, to, PostgresHistorySchema.AggHour, ct);

    private async Task<IReadOnlyList<HistorySeries>> ToAggregateSeriesAsync(IReadOnlyCollection<int> tagIds, long from, long to, string table, CancellationToken ct)
    {
        if (tagIds.Count == 0 || to < from) return [];
        var result = new Dictionary<int, HistorySeries>();
        await foreach (var p in ReadAggregateStreamAsync(table, tagIds, from, to, ct).WithCancellation(ct))
        {
            if (!result.TryGetValue(p.TagId, out var series)) result[p.TagId] = series = new HistorySeries { TagId = p.TagId };
            if (p.Count <= 0) continue; // 与 SQLite 一致：仅有占位行的测点仍返回空序列
            series.Points.Add(new HistoryPoint(p.Ts, p.Avg, p.BadCount > 0 ? TagQuality.Uncertain : TagQuality.Good));
        }
        return result.Values.OrderBy(x => x.TagId).ToList();
    }

    public Task<IReadOnlyList<AggregatePoint>> QueryHourAggregatePointsAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken ct) =>
        QueryAggregatePointsAsync(tagIds, from, to, HistoryResolution.Hour, ct);

    public async Task<IReadOnlyList<AggregatePoint>> QueryAggregatePointsAsync(IReadOnlyCollection<int> tagIds, long from, long to,
        HistoryResolution resolution, CancellationToken ct)
    {
        var rows = new List<AggregatePoint>();
        await foreach (var point in ReadAggregatePointsAsync(tagIds, from, to, resolution, ct)) rows.Add(point);
        return rows;
    }

    public async Task<long?> GetAggregateUpdatedTsAsync(IReadOnlyCollection<int> tagIds, long from, long to, HistoryResolution resolution, CancellationToken ct)
    {
        if (resolution is not (HistoryResolution.FiveMinute or HistoryResolution.Hour) || to < from) return null;
        try
        {
            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.OpenAsync(ct);
            await using var command = new NpgsqlCommand("""SELECT "UpdatedTs" FROM "AggregateState" WHERE "Resolution"=@r""", connection);
            command.Parameters.AddWithValue("r", (int)resolution);
            return await command.ExecuteScalarAsync(ct) is long ts ? ts : null;
        }
        catch (PostgresException ex) when (ex.SqlState == "42P01") { return null; }
    }

    private static IReadOnlyList<HistoryRow> KeepLastPerTimestamp(IReadOnlyCollection<HistoryRow> values)
    {
        if (values.Count <= 1) return values as IReadOnlyList<HistoryRow> ?? values.ToArray();
        var result = new List<HistoryRow>(values.Count);
        var index = new Dictionary<(int, long), int>();
        foreach (var value in values)
        {
            if (index.TryGetValue((value.TagId, value.Ts), out var at)) result[at] = value;
            else { index[(value.TagId, value.Ts)] = result.Count; result.Add(value); }
        }
        return result;
    }
}
