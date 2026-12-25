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
/// PostgreSQL 历史后端（可选，非默认）。表名、质量码、时间范围、批量去重与聚合语义与 SQLite 契约一致；
/// 不依赖 SQLite 月库文件布局。归档、SQLite 文件复制和整库打包需外部运维方案，能力声明中明确为 false。
/// </summary>
public sealed class PostgresHistoryBackend : IHistoryBackend, IHistoryAggregateStreamReader, IHistoryBatchWriter
{
    private readonly string _connectionString;
    private readonly ScadaSettings _settings;
    private readonly ConfigurableHistoryRetentionPolicy _policy;
    private readonly ILogger _logger;
    private long _skippedAppliedBatches;

    public HistoryBackendCapabilities Capabilities { get; } = new(
        ProviderId: "postgresql",
        SupportsRaw: true,
        SupportsFiveMinuteAggregates: true,
        SupportsHourAggregates: true,
        SupportsRetentionPreview: true,
        SupportsArchive: false,
        SupportsBackupPacking: false,
        SupportsReplication: false,
        SupportsIdempotentBatchWrite: true,
        SupportsCompression: false,
        SupportsPartitioning: false,
        SupportsConcurrentQueries: true);

    public long SkippedAppliedBatches => Interlocked.Read(ref _skippedAppliedBatches);

    public PostgresHistoryBackend(string connectionString, IOptions<ScadaSettings>? settings = null,
        ILogger<PostgresHistoryBackend>? logger = null)
    {
        if (string.IsNullOrWhiteSpace(connectionString)) throw new ArgumentException("PostgreSQL 连接字符串不能为空", nameof(connectionString));
        _connectionString = connectionString;
        _settings = settings?.Value ?? new ScadaSettings();
        _policy = new ConfigurableHistoryRetentionPolicy(_settings);
        _logger = logger ?? NullLogger<PostgresHistoryBackend>.Instance;
        EnsureSchema();
    }

    private NpgsqlConnection Open()
    {
        var connection = new NpgsqlConnection(_connectionString);
        connection.Open();
        return connection;
    }

    private void EnsureSchema()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS "HistoryValue" (
                "TagId" integer NOT NULL, "Ts" bigint NOT NULL, "Value" double precision NOT NULL,
                "Quality" integer NOT NULL, "Text" text NULL, "Simulated" boolean NOT NULL DEFAULT false,
                PRIMARY KEY ("TagId", "Ts"));
            CREATE INDEX IF NOT EXISTS "IX_HistoryValue_Ts" ON "HistoryValue" ("Ts");
            CREATE TABLE IF NOT EXISTS "Agg5Min" (
                "TagId" integer NOT NULL, "Ts" bigint NOT NULL, "Avg" double precision NOT NULL,
                "Min" double precision NOT NULL, "Max" double precision NOT NULL, "Count" integer NOT NULL,
                "BadCount" integer NOT NULL DEFAULT 0, "SimulatedCount" integer NOT NULL DEFAULT 0,
                PRIMARY KEY ("TagId", "Ts"));
            CREATE INDEX IF NOT EXISTS "IX_Agg5Min_Ts" ON "Agg5Min" ("Ts");
            CREATE TABLE IF NOT EXISTS "AggHour" (
                "TagId" integer NOT NULL, "Ts" bigint NOT NULL, "Avg" double precision NOT NULL,
                "Min" double precision NOT NULL, "Max" double precision NOT NULL, "Count" integer NOT NULL,
                "BadCount" integer NOT NULL DEFAULT 0, "SimulatedCount" integer NOT NULL DEFAULT 0,
                PRIMARY KEY ("TagId", "Ts"));
            CREATE INDEX IF NOT EXISTS "IX_AggHour_Ts" ON "AggHour" ("Ts");
            CREATE TABLE IF NOT EXISTS "HistoryAppliedBatch" (
                "BatchId" text PRIMARY KEY, "AppliedAt" bigint NOT NULL);
            CREATE TABLE IF NOT EXISTS "PendingAggregation" (
                "WindowMs" integer NOT NULL, "Ts" bigint NOT NULL, "Revision" bigint NOT NULL,
                PRIMARY KEY ("WindowMs", "Ts"));
            CREATE TABLE IF NOT EXISTS "AggregateState" (
                "Resolution" integer PRIMARY KEY, "UpdatedTs" bigint NOT NULL);
            CREATE OR REPLACE FUNCTION scada_history_queue() RETURNS trigger AS $$
            DECLARE
                win bigint := TG_ARGV[0]::bigint;
                bucket bigint;
            BEGIN
                bucket := NEW."Ts" - (NEW."Ts" % win);
                INSERT INTO "PendingAggregation" ("WindowMs", "Ts", "Revision")
                VALUES (win, bucket, 1)
                ON CONFLICT ("WindowMs", "Ts") DO UPDATE SET "Revision" = "PendingAggregation"."Revision" + 1;
                RETURN NEW;
            END;
            $$ LANGUAGE plpgsql;
            DROP TRIGGER IF EXISTS "HistoryValue_QueueAggregation" ON "HistoryValue";
            CREATE TRIGGER "HistoryValue_QueueAggregation" AFTER INSERT ON "HistoryValue"
                FOR EACH ROW EXECUTE FUNCTION scada_history_queue('300000');
            DROP TRIGGER IF EXISTS "Agg5Min_QueueAggregation" ON "Agg5Min";
            CREATE TRIGGER "Agg5Min_QueueAggregation" AFTER INSERT ON "Agg5Min"
                FOR EACH ROW EXECUTE FUNCTION scada_history_queue('3600000');
            """;
        command.ExecuteNonQuery();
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
            mark.Parameters.AddWithValue("at", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            await mark.ExecuteNonQueryAsync(ct);
        }
        await transaction.CommitAsync(ct);
    }

    public async Task<IReadOnlyList<HistorySeries>> QueryRawAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken ct)
    {
        var result = new Dictionary<int, HistorySeries>();
        if (tagIds.Count == 0 || to < from) return [];
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand("""
            SELECT "TagId","Ts","Value","Quality","Text","Simulated" FROM "HistoryValue"
            WHERE "TagId" = ANY(@tags) AND "Ts" >= @from AND "Ts" <= @to
            ORDER BY "TagId","Ts"
            """, connection);
        command.Parameters.AddWithValue("tags", tagIds.Distinct().ToArray());
        command.Parameters.AddWithValue("from", from);
        command.Parameters.AddWithValue("to", to);
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            AddPoint(result, reader.GetInt32(0), new HistoryPoint(reader.GetInt64(1), reader.GetDouble(2), (TagQuality)reader.GetInt32(3), reader.IsDBNull(4) ? null : reader.GetString(4), reader.GetBoolean(5)));
        return result.Values.OrderBy(x => x.TagId).ToList();
    }

    public async IAsyncEnumerable<HistoryRow> ReadAsync(IReadOnlyCollection<int> tagIds, long from, long to,
        HistoryResolution resolution, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (tagIds.Count == 0 || to < from) yield break;
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        var table = resolution switch
        {
            HistoryResolution.Raw => "\"HistoryValue\"",
            HistoryResolution.FiveMinute => "\"Agg5Min\"",
            HistoryResolution.Hour => "\"AggHour\"",
            _ => throw new ArgumentOutOfRangeException(nameof(resolution))
        };
        var sql = resolution == HistoryResolution.Raw
            ? """SELECT "TagId","Ts","Value","Quality","Text","Simulated" FROM "HistoryValue" WHERE "TagId" = ANY(@tags) AND "Ts" >= @from AND "Ts" <= @to ORDER BY "TagId","Ts" """
            : $"""SELECT "TagId","Ts","Avg","Count","BadCount","SimulatedCount" FROM {table} WHERE "TagId" = ANY(@tags) AND "Ts" >= @from AND "Ts" <= @to ORDER BY "TagId","Ts" """;
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("tags", tagIds.Distinct().ToArray());
        command.Parameters.AddWithValue("from", from);
        command.Parameters.AddWithValue("to", to);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            if (resolution == HistoryResolution.Raw)
                yield return new HistoryRow(reader.GetInt32(0), reader.GetInt64(1), reader.GetDouble(2), (TagQuality)reader.GetInt32(3), reader.IsDBNull(4) ? null : reader.GetString(4), reader.GetBoolean(5));
            else
            {
                var count = reader.GetInt32(3);
                if (count <= 0) continue;
                yield return new HistoryRow(reader.GetInt32(0), reader.GetInt64(1), reader.GetDouble(2), reader.GetInt32(4) > 0 ? TagQuality.Uncertain : TagQuality.Good);
            }
        }
    }

    public async IAsyncEnumerable<AggregatePoint> ReadAggregatePointsAsync(IReadOnlyCollection<int> tagIds, long from, long to,
        HistoryResolution resolution, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (tagIds.Count == 0 || to < from) yield break;
        var table = resolution switch { HistoryResolution.FiveMinute => "\"Agg5Min\"", HistoryResolution.Hour => "\"AggHour\"", _ => throw new ArgumentOutOfRangeException(nameof(resolution)) };
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand($"""
            SELECT "TagId","Ts","Avg","Min","Max","Count","SimulatedCount","BadCount" FROM {table}
            WHERE "TagId" = ANY(@tags) AND "Ts" >= @from AND "Ts" <= @to ORDER BY "TagId","Ts"
            """, connection);
        command.Parameters.AddWithValue("tags", tagIds.Distinct().ToArray());
        command.Parameters.AddWithValue("from", from);
        command.Parameters.AddWithValue("to", to);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            yield return new AggregatePoint(reader.GetInt32(0), reader.GetInt64(1), reader.GetDouble(2), reader.GetDouble(3), reader.GetDouble(4),
                reader.GetInt32(5), reader.GetInt32(6), reader.GetInt32(7));
    }

    public async Task<IReadOnlyList<HistoryRow>> LastBeforeAsync(IReadOnlyCollection<int> tagIds, long ts, CancellationToken ct)
    {
        if (tagIds.Count == 0) return [];
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand("""
            SELECT DISTINCT ON ("TagId") "TagId","Ts","Value","Quality","Text","Simulated" FROM "HistoryValue"
            WHERE "TagId" = ANY(@tags) AND "Ts" <= @ts ORDER BY "TagId","Ts" DESC
            """, connection);
        command.Parameters.AddWithValue("tags", tagIds.Distinct().ToArray());
        command.Parameters.AddWithValue("ts", ts);
        var rows = new List<HistoryRow>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            rows.Add(new HistoryRow(reader.GetInt32(0), reader.GetInt64(1), reader.GetDouble(2), (TagQuality)reader.GetInt32(3), reader.IsDBNull(4) ? null : reader.GetString(4), reader.GetBoolean(5)));
        return rows.OrderBy(x => x.TagId).ToArray();
    }

    public Task WriteAggregate5MinAsync(IReadOnlyCollection<AggregateValue> values, CancellationToken ct) => WriteAggregatesAsync(values, false, ct);
    public Task WriteAggregateHourAsync(IReadOnlyCollection<AggregateValue> values, CancellationToken ct) => WriteAggregatesAsync(values, true, ct);

    private async Task WriteAggregatesAsync(IReadOnlyCollection<AggregateValue> values, bool hour, CancellationToken ct)
    {
        if (values.Count == 0) return;
        var rows = values.ToArray();
        var table = hour ? "\"AggHour\"" : "\"Agg5Min\"";
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        for (var offset = 0; offset < rows.Length; offset += 1000)
        {
            var chunk = rows.Skip(offset).Take(1000).ToArray();
            await using var command = new NpgsqlCommand($"""
                INSERT INTO {table} ("TagId","Ts","Avg","Min","Max","Count","BadCount","SimulatedCount")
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
        state.Parameters.AddWithValue("ts", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        await state.ExecuteNonQueryAsync(ct);
        await transaction.CommitAsync(ct);
    }

    public async Task<IReadOnlyList<HistorySeries>> QueryAggregate5MinAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken ct)
    {
        var points = await QueryAggregatePointsAsync(tagIds, from, to, HistoryResolution.FiveMinute, ct);
        return ToSeries(points);
    }

    public async Task<IReadOnlyList<HistorySeries>> QueryAggregateHourAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken ct)
    {
        var points = await QueryAggregatePointsAsync(tagIds, from, to, HistoryResolution.Hour, ct);
        return ToSeries(points);
    }

    private static IReadOnlyList<HistorySeries> ToSeries(IReadOnlyList<AggregatePoint> points)
    {
        var result = new Dictionary<int, HistorySeries>();
        foreach (var p in points)
        {
            if (p.Count <= 0) continue;
            AddPoint(result, p.TagId, new HistoryPoint(p.Ts, p.Avg, p.BadCount > 0 ? TagQuality.Uncertain : TagQuality.Good));
        }
        return result.Values.OrderBy(x => x.TagId).ToList();
    }

    public async Task<IReadOnlyList<AggregateValue>> QueryRawAggregatesAsync(long from, long to, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand("""
            SELECT "TagId",
                avg("Value") FILTER (WHERE "Quality"=0 AND NOT "Simulated"),
                min("Value") FILTER (WHERE "Quality"=0 AND NOT "Simulated"),
                max("Value") FILTER (WHERE "Quality"=0 AND NOT "Simulated"),
                count(*) FILTER (WHERE "Quality"=0 AND NOT "Simulated"),
                count(*) FILTER (WHERE "Quality"<>0),
                count(*) FILTER (WHERE "Simulated")
            FROM "HistoryValue" WHERE "Ts" >= @from AND "Ts" < @to AND "Text" IS NULL GROUP BY "TagId" ORDER BY "TagId"
            """, connection);
        command.Parameters.AddWithValue("from", from);
        command.Parameters.AddWithValue("to", to);
        var rows = new List<AggregateValue>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var count = (int)reader.GetInt64(4);
            var simulated = (int)reader.GetInt64(6);
            if (count == 0 && simulated == 0) continue;
            rows.Add(new AggregateValue(reader.GetInt32(0), to,
                count == 0 ? 0 : reader.IsDBNull(1) ? 0 : reader.GetDouble(1),
                count == 0 ? 0 : reader.IsDBNull(2) ? 0 : reader.GetDouble(2),
                count == 0 ? 0 : reader.IsDBNull(3) ? 0 : reader.GetDouble(3),
                count, (int)reader.GetInt64(5), simulated));
        }
        return rows;
    }

    public async Task<IReadOnlyList<AggregateValue>> Query5MinAggregatesAsync(long from, long to, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand("""
            SELECT "TagId",
                CASE WHEN sum("Count")=0 THEN 0 ELSE sum("Avg"*"Count")/sum("Count") END,
                min("Min"), max("Max"), sum("Count")::integer, sum("BadCount")::integer, sum("SimulatedCount")::integer
            FROM "Agg5Min" WHERE "Ts" >= @from AND "Ts" < @to GROUP BY "TagId" ORDER BY "TagId"
            """, connection);
        command.Parameters.AddWithValue("from", from);
        command.Parameters.AddWithValue("to", to);
        var rows = new List<AggregateValue>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            rows.Add(new AggregateValue(reader.GetInt32(0), from, reader.GetDouble(1), reader.GetDouble(2), reader.GetDouble(3),
                reader.GetInt32(4), reader.GetInt32(5), reader.GetInt32(6)));
        return rows;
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

    public async Task CleanupRetentionAsync(CancellationToken ct) => await CleanupRetentionWithReportAsync(ct);

    public async Task<HistoryRetentionCleanupResult?> CleanupRetentionWithReportAsync(CancellationToken ct)
    {
        var started = DateTimeOffset.UtcNow;
        var (year, month) = _policy.RawCutoff(started);
        var rawCutoff = new DateTimeOffset(year, month, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        var (agg5, hour) = _policy.AggregateCutoffs(started);
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(ct);
        var rawDeleted = await DeleteAsync(connection, "\"HistoryValue\"", "\"Ts\" < @cutoff", rawCutoff, ct);
        var agg5Deleted = await DeleteAsync(connection, "\"Agg5Min\"", "\"Ts\" < @cutoff", agg5, ct);
        var hourDeleted = hour is long hc ? await DeleteAsync(connection, "\"AggHour\"", "\"Ts\" < @cutoff", hc, ct) : 0;
        await using var pending = new NpgsqlCommand("""DELETE FROM "PendingAggregation" WHERE "Ts" < @cutoff""", connection);
        pending.Parameters.AddWithValue("cutoff", agg5);
        await pending.ExecuteNonQueryAsync(ct);
        return new HistoryRetentionCleanupResult(started, DateTimeOffset.UtcNow, $"{year:0000}-{month:00}", 0, 0, rawDeleted,
            agg5Deleted, hourDeleted, [], [], true, FreedBytes: 0);
    }

    private static async Task<long> DeleteAsync(NpgsqlConnection connection, string table, string predicate, long cutoff, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand($"DELETE FROM {table} WHERE {predicate}", connection);
        command.Parameters.AddWithValue("cutoff", cutoff);
        return await command.ExecuteNonQueryAsync(ct);
    }

    public async Task<HistoryRetentionPreview?> PreviewRetentionAsync(CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var (year, month) = _policy.RawCutoff(now);
        var rawCutoff = new DateTimeOffset(year, month, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        var (agg5, hour) = _policy.AggregateCutoffs(now);
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(ct);
        var rawRows = await CountAsync(connection, "\"HistoryValue\"", rawCutoff, ct);
        var agg5Rows = await CountAsync(connection, "\"Agg5Min\"", agg5, ct);
        var hourRows = hour is long hc ? await CountAsync(connection, "\"AggHour\"", hc, ct) : 0;
        return new HistoryRetentionPreview(now, _policy.RawRetentionMonths, _policy.FiveMinuteRetentionDays, _policy.HourRetentionDays,
            $"{year:0000}-{month:00}", rawRows > 0 ? ["postgresql:HistoryValue"] : [], rawRows > 0 ? 1 : 0, 0, rawRows, [], 0,
            agg5Rows, hourRows, rawRows + agg5Rows + hourRows > 0 ? 3 : 0, true);
    }

    private static async Task<long> CountAsync(NpgsqlConnection connection, string table, long cutoff, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand($"SELECT count(*) FROM {table} WHERE \"Ts\" < @cutoff", connection);
        command.Parameters.AddWithValue("cutoff", cutoff);
        return Convert.ToInt64(await command.ExecuteScalarAsync(ct));
    }

    public HistoryStoreUsage MeasureUsage()
    {
        try
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT COALESCE(pg_total_relation_size('"HistoryValue"'),0),
                       COALESCE(pg_total_relation_size('"Agg5Min"'),0) + COALESCE(pg_total_relation_size('"AggHour"'),0),
                       COALESCE(pg_total_relation_size('"HistoryAppliedBatch"'),0)
                """;
            using var reader = command.ExecuteReader();
            return reader.Read()
                ? new HistoryStoreUsage(reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2), 0, 1, 2, true)
                : new HistoryStoreUsage(0, 0, 0, 0, 0, 0, false);
        }
        catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException)
        {
            _logger.LogWarning(ex, "读取 PostgreSQL 历史库容量失败");
            return new HistoryStoreUsage(0, 0, 0, 0, 0, 0, false);
        }
    }

    public Task<IReadOnlyList<string>> PackBackupAsync(string stagingHistoryDirectory, CancellationToken ct) =>
        throw new NotSupportedException("PostgreSQL 历史后端不支持 SQLite 文件打包；请使用 pg_dump/物理备份，并在上线前配置独立备份演练。");

    public IReadOnlyList<HistoryReplicaCursor> GetReplicaCursors() => [];
    public HistoryReplicaRows ReadReplica(string file, string table, long after, int limit) =>
        throw new HistoryReplicaException("PostgreSQL 后端不支持 SQLite 文件复制协议；主备历史复制需使用数据库级复制", 409);
    public void ApplyReplica(HistoryReplicaRows batch) =>
        throw new HistoryReplicaException("PostgreSQL 后端不支持 SQLite 文件复制协议；主备历史复制需使用数据库级复制", 409);

    public async Task<IReadOnlyList<HistoryPendingWindow>> ListPendingWindowsAsync(bool raw, long latestStartInclusive, int batchSize, CancellationToken ct)
    {
        var window = raw ? 300_000 : 3_600_000;
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand("""
            SELECT "Ts","Revision" FROM "PendingAggregation" WHERE "WindowMs"=@w AND "Ts"<=@latest ORDER BY "Ts" LIMIT @limit
            """, connection);
        command.Parameters.AddWithValue("w", window);
        command.Parameters.AddWithValue("latest", latestStartInclusive);
        command.Parameters.AddWithValue("limit", Math.Clamp(batchSize, 1, 10000));
        var result = new List<HistoryPendingWindow>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            result.Add(new HistoryPendingWindow(raw ? "postgres:raw" : "postgres:agg", raw, reader.GetInt64(0), window, reader.GetInt64(1)));
        return result;
    }

    public async Task AcknowledgePendingWindowAsync(HistoryPendingWindow window, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand("""
            DELETE FROM "PendingAggregation" WHERE "WindowMs"=@w AND "Ts"=@ts AND "Revision"=@rev
            """, connection);
        command.Parameters.AddWithValue("w", window.WindowMs);
        command.Parameters.AddWithValue("ts", window.Ts);
        command.Parameters.AddWithValue("rev", window.Revision);
        await command.ExecuteNonQueryAsync(ct);
    }

    public async Task<bool> HasPendingRawWindowsAsync(long fromInclusive, long toExclusive, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand("""
            SELECT EXISTS (SELECT 1 FROM "PendingAggregation" WHERE "WindowMs"=300000 AND "Ts">=@from AND "Ts"<@to)
            """, connection);
        command.Parameters.AddWithValue("from", fromInclusive);
        command.Parameters.AddWithValue("to", toExclusive);
        return (bool)(await command.ExecuteScalarAsync(ct))!;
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

    private static void AddPoint(Dictionary<int, HistorySeries> result, int tagId, HistoryPoint point)
    {
        if (!result.TryGetValue(tagId, out var series)) result[tagId] = series = new HistorySeries { TagId = tagId };
        series.Points.Add(point);
    }
}
