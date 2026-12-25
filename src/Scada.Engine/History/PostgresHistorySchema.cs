using System.Globalization;
using System.Text.RegularExpressions;
using Npgsql;

namespace Scada.Engine.History;

internal sealed record PostgresTableDef(
    string Name,
    bool Partitioned,
    string ColumnsCsv,
    string OrderBy,
    string QueueWindowMs);

internal sealed record PostgresPartitionInfo(
    string Table,
    string Name,
    long FromTs,
    long ToTs,
    long Rows,
    long Bytes)
{
    public (int Year, int Month) FromMonth => PostgresHistorySchema.MonthOf(FromTs);
    public (int Year, int Month) ToMonth => PostgresHistorySchema.MonthOf(ToTs - 1);
}

/// <summary>
/// PostgreSQL 历史库生产化结构：UTC 月分区父表（HistoryValue/Agg5Min/AggHour）、自动建分区、
/// 索引组合（PK(TagId,Ts)、IX(Ts,TagId)、覆盖 DESC 索引）与旧普通表自动升级。
/// 只由 PostgresHistoryBackend / 归档 / 备份恢复调用，不依赖 SQLite 文件布局。
/// </summary>
internal static class PostgresHistorySchema
{
    public const string HistoryValue = "HistoryValue";
    public const string Agg5Min = "Agg5Min";
    public const string AggHour = "AggHour";
    public const string HistoryAppliedBatch = "HistoryAppliedBatch";
    public const string PendingAggregation = "PendingAggregation";
    public const string AggregateState = "AggregateState";

    private static readonly Regex BoundPattern = new(@"FROM \('?(-?\d+)'?\) TO \('?(-?\d+)'?\)", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex MonthPartitionPattern = new(@"^(?<table>HistoryValue|Agg5Min|AggHour)_p(?<ym>\d{6})$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static readonly PostgresTableDef[] PartitionedTables =
    [
        new(HistoryValue, true, "\"TagId\",\"Ts\",\"Value\",\"Quality\",\"Text\",\"Simulated\"", "\"TagId\",\"Ts\"", "300000"),
        new(Agg5Min, true, "\"TagId\",\"Ts\",\"Avg\",\"Min\",\"Max\",\"Count\",\"BadCount\",\"SimulatedCount\"", "\"TagId\",\"Ts\"", "3600000"),
        new(AggHour, true, "\"TagId\",\"Ts\",\"Avg\",\"Min\",\"Max\",\"Count\",\"BadCount\",\"SimulatedCount\"", "\"TagId\",\"Ts\"", "")
    ];

    public static readonly PostgresTableDef[] AllTables =
    [
        .. PartitionedTables,
        new(HistoryAppliedBatch, false, "\"BatchId\",\"AppliedAt\"", "\"BatchId\"", ""),
        new(PendingAggregation, false, "\"WindowMs\",\"Ts\",\"Revision\"", "\"WindowMs\",\"Ts\"", ""),
        new(AggregateState, false, "\"Resolution\",\"UpdatedTs\"", "\"Resolution\"", "")
    ];

    public static PostgresTableDef? FindTable(string name) =>
        AllTables.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.Ordinal));

    public static string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"") + "\"";

    public static (long FromTs, long ToTs) MonthBounds(int year, int month)
    {
        if (month is < 1 or > 12) throw new ArgumentOutOfRangeException(nameof(month));
        var start = new DateTimeOffset(year, month, 1, 0, 0, 0, TimeSpan.Zero);
        var end = start.AddMonths(1);
        return (start.ToUnixTimeMilliseconds(), end.ToUnixTimeMilliseconds());
    }

    public static (int Year, int Month) MonthOf(long ts)
    {
        var dto = DateTimeOffset.FromUnixTimeMilliseconds(ts);
        return (dto.UtcDateTime.Year, dto.UtcDateTime.Month);
    }

    public static string PartitionName(string table, int year, int month) =>
        $"{table}_p{year:0000}{month:00}";

    public static bool TryParsePartitionName(string name, out string table, out int year, out int month)
    {
        table = "";
        year = 0;
        month = 0;
        var match = MonthPartitionPattern.Match(name);
        if (!match.Success) return false;
        table = match.Groups["table"].Value;
        var ym = match.Groups["ym"].Value;
        year = int.Parse(ym[..4], CultureInfo.InvariantCulture);
        month = int.Parse(ym[4..], CultureInfo.InvariantCulture);
        return month is >= 1 and <= 12;
    }

    public static IEnumerable<(int Year, int Month)> MonthsBetween(long fromTs, long toTs)
    {
        var start = DateTimeOffset.FromUnixTimeMilliseconds(fromTs).UtcDateTime;
        var end = DateTimeOffset.FromUnixTimeMilliseconds(Math.Max(fromTs, toTs)).UtcDateTime;
        var year = start.Year;
        var month = start.Month;
        while (year < end.Year || (year == end.Year && month <= end.Month))
        {
            yield return (year, month);
            month++;
            if (month > 12) { month = 1; year++; }
        }
    }

    public static IEnumerable<(int Year, int Month)> MonthsInclusive(int fromYear, int fromMonth, int toYear, int toMonth)
    {
        var year = fromYear;
        var month = fromMonth;
        while (year < toYear || (year == toYear && month <= toMonth))
        {
            yield return (year, month);
            if (++month > 12) { month = 1; year++; }
        }
    }

    private static string CreatePartitionedTableSql(PostgresTableDef def) => def.Name switch
    {
        HistoryValue => """
            CREATE TABLE IF NOT EXISTS "HistoryValue" (
                "TagId" integer NOT NULL, "Ts" bigint NOT NULL, "Value" double precision NOT NULL,
                "Quality" integer NOT NULL, "Text" text NULL, "Simulated" boolean NOT NULL DEFAULT false,
                CONSTRAINT "PK_HistoryValue" PRIMARY KEY ("TagId", "Ts")
            ) PARTITION BY RANGE ("Ts")
            """,
        Agg5Min => """
            CREATE TABLE IF NOT EXISTS "Agg5Min" (
                "TagId" integer NOT NULL, "Ts" bigint NOT NULL, "Avg" double precision NOT NULL,
                "Min" double precision NOT NULL, "Max" double precision NOT NULL, "Count" integer NOT NULL,
                "BadCount" integer NOT NULL DEFAULT 0, "SimulatedCount" integer NOT NULL DEFAULT 0,
                CONSTRAINT "PK_Agg5Min" PRIMARY KEY ("TagId", "Ts")
            ) PARTITION BY RANGE ("Ts")
            """,
        AggHour => """
            CREATE TABLE IF NOT EXISTS "AggHour" (
                "TagId" integer NOT NULL, "Ts" bigint NOT NULL, "Avg" double precision NOT NULL,
                "Min" double precision NOT NULL, "Max" double precision NOT NULL, "Count" integer NOT NULL,
                "BadCount" integer NOT NULL DEFAULT 0, "SimulatedCount" integer NOT NULL DEFAULT 0,
                CONSTRAINT "PK_AggHour" PRIMARY KEY ("TagId", "Ts")
            ) PARTITION BY RANGE ("Ts")
            """,
        _ => throw new ArgumentOutOfRangeException(nameof(def))
    };

    private static string[] CreateIndexSql(PostgresTableDef def) => def.Name switch
    {
        // 评估结论（见验收记录）：PK(TagId,Ts) 覆盖单点按测点升序范围；反向扫描等价 (TagId,Ts DESC)，
        // 但 LastBefore 还要取 Value/Quality/Text/Simulated，因此增加 INCLUDE 覆盖索引实现 Index Only Scan。
        // 跨测点时间窗扫描/保留清理/区间聚合使用 (Ts,TagId)。
        HistoryValue =>
        [
            """CREATE INDEX IF NOT EXISTS "IX_HistoryValue_Ts_TagId" ON "HistoryValue" ("Ts","TagId")""",
            """CREATE INDEX IF NOT EXISTS "IX_HistoryValue_TagId_TsDesc" ON "HistoryValue" ("TagId","Ts" DESC) INCLUDE ("Value","Quality","Text","Simulated")"""
        ],
        Agg5Min =>
        [
            """CREATE INDEX IF NOT EXISTS "IX_Agg5Min_Ts_TagId" ON "Agg5Min" ("Ts","TagId")"""
        ],
        AggHour =>
        [
            """CREATE INDEX IF NOT EXISTS "IX_AggHour_Ts_TagId" ON "AggHour" ("Ts","TagId")"""
        ],
        _ => []
    };

    public static void EnsureSchema(string connectionString, DateTimeOffset? now = null)
    {
        using var connection = new NpgsqlConnection(connectionString);
        connection.Open();
        using var transaction = connection.BeginTransaction();
        EnsureSchemaCore(connection, transaction, createTriggers: true, ensureCurrentPartitions: true, now ?? DateTimeOffset.UtcNow);
        transaction.Commit();
    }

    public static async Task EnsureSchemaAsync(NpgsqlConnection connection, CancellationToken ct,
        bool createTriggers = true, bool ensureCurrentPartitions = true, DateTimeOffset? now = null)
    {
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await EnsureSchemaCoreAsync(connection, transaction, createTriggers, ensureCurrentPartitions, now ?? DateTimeOffset.UtcNow, ct);
        await transaction.CommitAsync(ct);
    }

    public static Task EnsureSchemaInTransactionAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        bool createTriggers, bool ensureCurrentPartitions, CancellationToken ct, DateTimeOffset? now = null) =>
        EnsureSchemaCoreAsync(connection, transaction, createTriggers, ensureCurrentPartitions, now ?? DateTimeOffset.UtcNow, ct);

    private static void EnsureSchemaCore(NpgsqlConnection connection, NpgsqlTransaction transaction,
        bool createTriggers, bool ensureCurrentPartitions, DateTimeOffset now)
    {
        Exec(connection, transaction, "SELECT pg_advisory_xact_lock(hashtext('scada_history_schema_v2'))");
        foreach (var def in PartitionedTables)
        {
            var relkind = ScalarString(connection, transaction,
                "SELECT c.relkind::text FROM pg_class c WHERE c.relname = @name AND c.relnamespace = to_regnamespace('public')",
                ("name", def.Name));
            if (relkind is null)
            {
                Exec(connection, transaction, CreatePartitionedTableSql(def));
                foreach (var sql in CreateIndexSql(def)) Exec(connection, transaction, sql);
            }
            else if (relkind is "p")
            {
                foreach (var sql in CreateIndexSql(def)) Exec(connection, transaction, sql);
            }
            else
            {
                // 旧原型版本创建的是普通表：在同一事务内升级为月分区父表，保留既有数据与约束语义。
                var legacy = def.Name + "__legacy";
                Exec(connection, transaction, $"ALTER TABLE {Quote(def.Name)} RENAME TO {Quote(legacy)}");
                Exec(connection, transaction, CreatePartitionedTableSql(def));
                foreach (var sql in CreateIndexSql(def)) Exec(connection, transaction, sql);
                var bounds = ScalarBounds(connection, transaction, legacy);
                if (bounds.HasValue)
                {
                    var months = MonthsInclusive(bounds.Value.MinYear, bounds.Value.MinMonth, bounds.Value.MaxYear, bounds.Value.MaxMonth);
                    foreach (var (year, month) in months)
                        Exec(connection, transaction, CreatePartitionSql(def.Name, year, month));
                    Exec(connection, transaction,
                        $"INSERT INTO {Quote(def.Name)} ({def.ColumnsCsv}) SELECT {def.ColumnsCsv} FROM {Quote(legacy)}");
                }
                Exec(connection, transaction, $"DROP TABLE {Quote(legacy)}");
            }
        }
        Exec(connection, transaction, """
            CREATE TABLE IF NOT EXISTS "HistoryAppliedBatch" ("BatchId" text PRIMARY KEY, "AppliedAt" bigint NOT NULL);
            CREATE TABLE IF NOT EXISTS "PendingAggregation" ("WindowMs" integer NOT NULL, "Ts" bigint NOT NULL, "Revision" bigint NOT NULL, PRIMARY KEY ("WindowMs", "Ts"));
            CREATE TABLE IF NOT EXISTS "AggregateState" ("Resolution" integer PRIMARY KEY, "UpdatedTs" bigint NOT NULL);
            """);
        Exec(connection, transaction, """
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
            $$ LANGUAGE plpgsql
            """);
        if (ensureCurrentPartitions) EnsureCurrentAndNextPartitions(connection, transaction, now);
        if (createTriggers) EnsureTriggers(connection, transaction);
    }

    private static async Task EnsureSchemaCoreAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        bool createTriggers, bool ensureCurrentPartitions, DateTimeOffset now, CancellationToken ct)
    {
        await ExecAsync(connection, transaction, "SELECT pg_advisory_xact_lock(hashtext('scada_history_schema_v2'))", ct);
        foreach (var def in PartitionedTables)
        {
            var relkind = await ScalarStringAsync(connection, transaction,
                "SELECT c.relkind::text FROM pg_class c WHERE c.relname = @name AND c.relnamespace = to_regnamespace('public')",
                ("name", def.Name), ct);
            if (relkind is null)
            {
                await ExecAsync(connection, transaction, CreatePartitionedTableSql(def), ct);
                foreach (var sql in CreateIndexSql(def)) await ExecAsync(connection, transaction, sql, ct);
            }
            else if (relkind is "p")
            {
                foreach (var sql in CreateIndexSql(def)) await ExecAsync(connection, transaction, sql, ct);
            }
            else
            {
                var legacy = def.Name + "__legacy";
                await ExecAsync(connection, transaction, $"ALTER TABLE {Quote(def.Name)} RENAME TO {Quote(legacy)}", ct);
                await ExecAsync(connection, transaction, CreatePartitionedTableSql(def), ct);
                foreach (var sql in CreateIndexSql(def)) await ExecAsync(connection, transaction, sql, ct);
                var bounds = await ScalarBoundsAsync(connection, transaction, legacy, ct);
                if (bounds.HasValue)
                {
                    foreach (var (year, month) in MonthsInclusive(bounds.Value.MinYear, bounds.Value.MinMonth, bounds.Value.MaxYear, bounds.Value.MaxMonth))
                        await ExecAsync(connection, transaction, CreatePartitionSql(def.Name, year, month), ct);
                    await ExecAsync(connection, transaction,
                        $"INSERT INTO {Quote(def.Name)} ({def.ColumnsCsv}) SELECT {def.ColumnsCsv} FROM {Quote(legacy)}", ct);
                }
                await ExecAsync(connection, transaction, $"DROP TABLE {Quote(legacy)}", ct);
            }
        }
        await ExecAsync(connection, transaction, """
            CREATE TABLE IF NOT EXISTS "HistoryAppliedBatch" ("BatchId" text PRIMARY KEY, "AppliedAt" bigint NOT NULL);
            CREATE TABLE IF NOT EXISTS "PendingAggregation" ("WindowMs" integer NOT NULL, "Ts" bigint NOT NULL, "Revision" bigint NOT NULL, PRIMARY KEY ("WindowMs", "Ts"));
            CREATE TABLE IF NOT EXISTS "AggregateState" ("Resolution" integer PRIMARY KEY, "UpdatedTs" bigint NOT NULL);
            """, ct);
        await ExecAsync(connection, transaction, """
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
            $$ LANGUAGE plpgsql
            """, ct);
        if (ensureCurrentPartitions) await EnsureCurrentAndNextPartitionsAsync(connection, transaction, now, ct);
        if (createTriggers) await EnsureTriggersAsync(connection, transaction, ct);
    }

    public static async Task EnsureTriggersAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            DROP TRIGGER IF EXISTS "HistoryValue_QueueAggregation" ON "HistoryValue";
            CREATE TRIGGER "HistoryValue_QueueAggregation" AFTER INSERT ON "HistoryValue"
                FOR EACH ROW EXECUTE FUNCTION scada_history_queue('300000');
            DROP TRIGGER IF EXISTS "Agg5Min_QueueAggregation" ON "Agg5Min";
            CREATE TRIGGER "Agg5Min_QueueAggregation" AFTER INSERT ON "Agg5Min"
                FOR EACH ROW EXECUTE FUNCTION scada_history_queue('3600000');
            """, connection, transaction);
        await command.ExecuteNonQueryAsync(ct);
    }

    public static async Task DropDataTriggersAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            DROP TRIGGER IF EXISTS "HistoryValue_QueueAggregation" ON "HistoryValue";
            DROP TRIGGER IF EXISTS "Agg5Min_QueueAggregation" ON "Agg5Min";
            """, connection, transaction);
        await command.ExecuteNonQueryAsync(ct);
    }

    private static void EnsureTriggers(NpgsqlConnection connection, NpgsqlTransaction transaction) =>
        Exec(connection, transaction, """
            DROP TRIGGER IF EXISTS "HistoryValue_QueueAggregation" ON "HistoryValue";
            CREATE TRIGGER "HistoryValue_QueueAggregation" AFTER INSERT ON "HistoryValue"
                FOR EACH ROW EXECUTE FUNCTION scada_history_queue('300000');
            DROP TRIGGER IF EXISTS "Agg5Min_QueueAggregation" ON "Agg5Min";
            CREATE TRIGGER "Agg5Min_QueueAggregation" AFTER INSERT ON "Agg5Min"
                FOR EACH ROW EXECUTE FUNCTION scada_history_queue('3600000');
            """);

    public static void EnsureCurrentAndNextPartitions(NpgsqlConnection connection, NpgsqlTransaction? transaction, DateTimeOffset now)
    {
        var utc = now.UtcDateTime;
        var next = new DateTime(utc.Year, utc.Month, 1, 0, 0, 0, DateTimeKind.Utc).AddMonths(1);
        foreach (var def in PartitionedTables)
        {
            Exec(connection, transaction, CreatePartitionSql(def.Name, utc.Year, utc.Month));
            Exec(connection, transaction, CreatePartitionSql(def.Name, next.Year, next.Month));
        }
    }

    public static async Task EnsureCurrentAndNextPartitionsAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, DateTimeOffset now, CancellationToken ct)
    {
        var utc = now.UtcDateTime;
        var next = new DateTime(utc.Year, utc.Month, 1, 0, 0, 0, DateTimeKind.Utc).AddMonths(1);
        foreach (var def in PartitionedTables)
        {
            await ExecAsync(connection, transaction, CreatePartitionSql(def.Name, utc.Year, utc.Month), ct);
            await ExecAsync(connection, transaction, CreatePartitionSql(def.Name, next.Year, next.Month), ct);
        }
    }

    public static async Task EnsurePartitionsAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction,
        string table, IEnumerable<(int Year, int Month)> months, CancellationToken ct)
    {
        foreach (var (year, month) in months.Distinct())
            await ExecAsync(connection, transaction, CreatePartitionSql(table, year, month), ct);
    }

    public static Task EnsurePartitionsForTimestampsAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction,
        string table, IEnumerable<long> timestamps, CancellationToken ct) =>
        EnsurePartitionsAsync(connection, transaction, table, timestamps.Select(ts => MonthOf(ts)), ct);

    private static string CreatePartitionSql(string table, int year, int month)
    {
        var (from, to) = MonthBounds(year, month);
        var name = PartitionName(table, year, month);
        return $"CREATE TABLE IF NOT EXISTS {Quote(name)} PARTITION OF {Quote(table)} FOR VALUES FROM ({from}) TO ({to})";
    }

    public static async Task<List<PostgresPartitionInfo>> ListPartitionsAsync(NpgsqlConnection connection,
        NpgsqlTransaction? transaction, string table, bool exactRows, CancellationToken ct)
    {
        var raw = new List<(string Name, long From, long To, long Estimate, long Bytes)>();
        await using (var command = new NpgsqlCommand("""
            SELECT c.relname, pg_get_expr(c.relpartbound, c.oid), GREATEST(c.reltuples, 0)::bigint, pg_total_relation_size(c.oid)
            FROM pg_inherits i JOIN pg_class c ON c.oid = i.inhrelid
            WHERE i.inhparent = to_regclass(@parent)
            ORDER BY c.relname
            """, connection, transaction))
        {
            command.Parameters.AddWithValue("parent", Quote(table));
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var bound = reader.GetString(1);
                var match = BoundPattern.Match(bound);
                if (!match.Success) continue;
                raw.Add((reader.GetString(0), long.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture),
                    long.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture), reader.GetInt64(2), reader.GetInt64(3)));
            }
        }
        var result = new List<PostgresPartitionInfo>(raw.Count);
        foreach (var item in raw)
        {
            var rows = item.Estimate;
            if (exactRows)
            {
                await using var count = new NpgsqlCommand($"SELECT count(*) FROM {Quote(item.Name)}", connection, transaction);
                rows = Convert.ToInt64(await count.ExecuteScalarAsync(ct));
            }
            result.Add(new PostgresPartitionInfo(table, item.Name, item.From, item.To, rows, item.Bytes));
        }
        return result;
    }

    public static async Task<List<PostgresPartitionInfo>> ListAllPartitionsAsync(NpgsqlConnection connection,
        NpgsqlTransaction? transaction, bool exactRows, CancellationToken ct)
    {
        var result = new List<PostgresPartitionInfo>();
        foreach (var def in PartitionedTables)
            result.AddRange(await ListPartitionsAsync(connection, transaction, def.Name, exactRows, ct));
        return result;
    }

    public static async Task DropPartitionAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction,
        PostgresPartitionInfo partition, CancellationToken ct)
    {
        // 只允许删除符合命名与表归属校验的真实分区，避免拼接任意标识符。
        if (!TryParsePartitionName(partition.Name, out var table, out _, out _) || table != partition.Table)
            throw new InvalidOperationException($"拒绝删除非历史月分区对象：{partition.Name}");
        await ExecAsync(connection, transaction, $"DROP TABLE IF EXISTS {Quote(partition.Name)}", ct);
    }

    public static async Task<(long Bytes, long Rows, int Files)> MeasureTableAsync(NpgsqlConnection connection,
        NpgsqlTransaction? transaction, string table, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            SELECT COALESCE(sum(pg_total_relation_size(pt.relid)), 0),
                   COALESCE(sum(CASE WHEN pt.isleaf THEN GREATEST(c.reltuples, 0) ELSE 0 END), 0)::bigint,
                   count(*) FILTER (WHERE pt.isleaf)
            FROM pg_partition_tree(@parent) pt JOIN pg_class c ON c.oid = pt.relid
            """, connection, transaction);
        command.Parameters.AddWithValue("parent", Quote(table));
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return (0, 0, 0);
        return (reader.GetInt64(0), reader.GetInt64(1), (int)reader.GetInt64(2));
    }

    public static async Task<long> RelationBytesAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string table, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("SELECT COALESCE(pg_total_relation_size(to_regclass(@name)), 0)", connection, transaction);
        command.Parameters.AddWithValue("name", Quote(table));
        return Convert.ToInt64(await command.ExecuteScalarAsync(ct));
    }

    private static (int MinYear, int MinMonth, int MaxYear, int MaxMonth)? ScalarBounds(NpgsqlConnection connection, NpgsqlTransaction transaction, string legacy)
    {
        using var command = new NpgsqlCommand($"SELECT min(\"Ts\"), max(\"Ts\") FROM {Quote(legacy)}", connection, transaction);
        using var reader = command.ExecuteReader();
        if (!reader.Read() || reader.IsDBNull(0)) return null;
        var min = MonthOf(reader.GetInt64(0));
        var max = MonthOf(reader.GetInt64(1));
        return (min.Year, min.Month, max.Year, max.Month);
    }

    private static async Task<(int MinYear, int MinMonth, int MaxYear, int MaxMonth)?> ScalarBoundsAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string legacy, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand($"SELECT min(\"Ts\"), max(\"Ts\") FROM {Quote(legacy)}", connection, transaction);
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct) || reader.IsDBNull(0)) return null;
        var min = MonthOf(reader.GetInt64(0));
        var max = MonthOf(reader.GetInt64(1));
        return (min.Year, min.Month, max.Year, max.Month);
    }

    private static string? ScalarString(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql, (string Name, object Value) parameter)
    {
        using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue(parameter.Name, parameter.Value);
        return command.ExecuteScalar() as string;
    }

    private static async Task<string?> ScalarStringAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql,
        (string Name, object Value) parameter, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue(parameter.Name, parameter.Value);
        return await command.ExecuteScalarAsync(ct) as string;
    }

    private static void Exec(NpgsqlConnection connection, NpgsqlTransaction? transaction, string sql)
    {
        using var command = new NpgsqlCommand(sql, connection, transaction);
        command.ExecuteNonQuery();
    }

    private static async Task ExecAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string sql, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        await command.ExecuteNonQueryAsync(ct);
    }
}
