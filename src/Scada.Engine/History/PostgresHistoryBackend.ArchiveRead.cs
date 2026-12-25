using System.Runtime.CompilerServices;
using Npgsql;
using Scada.Core.Enums;
using Scada.Core.Models;
using HistoryRow = Scada.Core.Models.HistoryValue;

namespace Scada.Engine.History;

public sealed partial class PostgresHistoryBackend
{
    // ---------- 在线流式读取（Npgsql DataReader 逐行读取，不缓存整段结果） ----------

    private async IAsyncEnumerable<HistoryRow> ReadOnlineRawRowsAsync(IReadOnlyCollection<int>? tagIds, long from, long to,
        [EnumeratorCancellation] CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(ct);
        var filter = tagIds is { Count: > 0 } ? " AND \"TagId\" = ANY(@tags)" : "";
        var sql = $"""
            SELECT "TagId","Ts","Value","Quality","Text","Simulated" FROM "HistoryValue"
            WHERE "Ts" >= @from AND "Ts" <= @to{filter}
            ORDER BY "TagId","Ts"
            """;
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("from", from);
        command.Parameters.AddWithValue("to", to);
        if (filter.Length > 0) command.Parameters.AddWithValue("tags", tagIds!.Distinct().ToArray());
        // SequentialAccess：Npgsql 逐行按序读取字段，不把整段结果集缓存在客户端内存（P1-6 大范围流式读取）。
        await using var reader = await command.ExecuteReaderAsync(System.Data.CommandBehavior.SingleResult | System.Data.CommandBehavior.SequentialAccess, ct);
        while (await reader.ReadAsync(ct))
            yield return new HistoryRow(reader.GetInt32(0), reader.GetInt64(1), reader.GetDouble(2),
                (TagQuality)reader.GetInt32(3), reader.IsDBNull(4) ? null : reader.GetString(4), reader.GetBoolean(5));
    }

    private async IAsyncEnumerable<AggregatePoint> ReadOnlineAggregateRowsAsync(string table, IReadOnlyCollection<int>? tagIds,
        long from, long to, [EnumeratorCancellation] CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(ct);
        var filter = tagIds is { Count: > 0 } ? " AND \"TagId\" = ANY(@tags)" : "";
        var sql = $"""
            SELECT "TagId","Ts","Avg","Min","Max","Count","SimulatedCount","BadCount" FROM {PostgresHistorySchema.Quote(table)}
            WHERE "Ts" >= @from AND "Ts" <= @to{filter}
            ORDER BY "TagId","Ts"
            """;
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("from", from);
        command.Parameters.AddWithValue("to", to);
        if (filter.Length > 0) command.Parameters.AddWithValue("tags", tagIds!.Distinct().ToArray());
        await using var reader = await command.ExecuteReaderAsync(System.Data.CommandBehavior.SingleResult | System.Data.CommandBehavior.SequentialAccess, ct);
        while (await reader.ReadAsync(ct))
            yield return new AggregatePoint(reader.GetInt32(0), reader.GetInt64(1), reader.GetDouble(2), reader.GetDouble(3),
                reader.GetDouble(4), reader.GetInt32(5), reader.GetInt32(6), reader.GetInt32(7));
    }

    // ---------- 归档感知流式合并：在线上限优先，归档只读补全，内存只保留各源一行头 ----------

    private async IAsyncEnumerable<HistoryRow> ReadRawStreamAsync(IReadOnlyCollection<int>? tagIds, long from, long to,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var archiveIds = Archive.FindArchiveIdsCovering(from, to);
        if (archiveIds.Count == 0)
        {
            await foreach (var row in ReadOnlineRawRowsAsync(tagIds, from, to, ct).WithCancellation(ct))
                yield return row;
            yield break;
        }
        var sources = new List<IAsyncEnumerable<HistoryRow>>(archiveIds.Count + 1)
        {
            ReadOnlineRawRowsAsync(tagIds, from, to, ct)
        };
        foreach (var archiveId in archiveIds)
            sources.Add(Archive.ReadRawRowsAsync(archiveId, tagIds, from, to, ct));
        await foreach (var row in HistoryStreamMerger.MergeAsync(sources, x => (x.TagId, x.Ts), ct).WithCancellation(ct))
            yield return row;
    }

    private async IAsyncEnumerable<AggregatePoint> ReadAggregateStreamAsync(string table, IReadOnlyCollection<int>? tagIds,
        long from, long to, [EnumeratorCancellation] CancellationToken ct)
    {
        var archiveIds = Archive.FindArchiveIdsCovering(from, to);
        if (archiveIds.Count == 0)
        {
            await foreach (var point in ReadOnlineAggregateRowsAsync(table, tagIds, from, to, ct).WithCancellation(ct))
                yield return point;
            yield break;
        }
        var sources = new List<IAsyncEnumerable<AggregatePoint>>(archiveIds.Count + 1)
        {
            ReadOnlineAggregateRowsAsync(table, tagIds, from, to, ct)
        };
        foreach (var archiveId in archiveIds)
            sources.Add(Archive.ReadAggregateRowsAsync(archiveId, table, tagIds, from, to, ct));
        await foreach (var point in HistoryStreamMerger.MergeAsync(sources, x => (x.TagId, x.Ts), ct).WithCancellation(ct))
            yield return point;
    }

    public async Task<IReadOnlyList<HistoryRow>> LastBeforeAsync(IReadOnlyCollection<int> tagIds, long ts, CancellationToken ct)
    {
        if (tagIds.Count == 0) return [];
        var ids = tagIds.Distinct().ToArray();
        var best = new Dictionary<int, HistoryRow>();
        await using (var connection = new NpgsqlConnection(_connectionString))
        {
            await connection.OpenAsync(ct);
            // 每个测点各自按 (TagId,Ts DESC) 覆盖索引取 LIMIT 1（LATERAL），避免 DISTINCT ON 在全分区范围排序。
            await using var command = new NpgsqlCommand("""
                SELECT v."TagId", v."Ts", v."Value", v."Quality", v."Text", v."Simulated"
                FROM unnest(@tags::integer[]) AS t("TagId")
                CROSS JOIN LATERAL (
                    SELECT "TagId","Ts","Value","Quality","Text","Simulated" FROM "HistoryValue"
                    WHERE "TagId" = t."TagId" AND "Ts" <= @ts
                    ORDER BY "TagId","Ts" DESC
                    LIMIT 1
                ) v
                """, connection);
            command.Parameters.AddWithValue("tags", ids);
            command.Parameters.AddWithValue("ts", ts);
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var row = new HistoryRow(reader.GetInt32(0), reader.GetInt64(1), reader.GetDouble(2),
                    (TagQuality)reader.GetInt32(3), reader.IsDBNull(4) ? null : reader.GetString(4), reader.GetBoolean(5));
                best[row.TagId] = row;
            }
        }
        // 归档补全：按归档月份从新到旧扫描；一旦某测点在线/较新归档中的最后样本已不早于更旧归档上界即可停止。
        var catalog = await Archive.ListAsync(ct);
        var archives = catalog.Entries.Where(e => e.FromTs <= ts).OrderByDescending(e => e.FromTs).ToList();
        var remaining = ids.ToHashSet();
        foreach (var entry in archives)
        {
            ct.ThrowIfCancellationRequested();
            // 已找到的样本若 >= 该归档起始时间，更旧归档不可能给出更新样本。
            foreach (var tagId in remaining.ToArray())
                if (best.TryGetValue(tagId, out var found) && found.Ts >= entry.FromTs) remaining.Remove(tagId);
            if (remaining.Count == 0) break;
            var upper = Math.Min(ts, entry.ToTs - 1);
            if (upper < entry.FromTs) continue;
            await foreach (var row in Archive.ReadRawRowsAsync(entry.ArchiveId, remaining.ToArray(), entry.FromTs, upper, ct).WithCancellation(ct))
            {
                if (!remaining.Contains(row.TagId)) continue;
                if (!best.TryGetValue(row.TagId, out var existing) || row.Ts > existing.Ts) best[row.TagId] = row;
            }
        }
        return best.Values.OrderBy(x => x.TagId).ToArray();
    }

    // ---------- 聚合计算源窗口 [from, to)：与 SQLite 相同的 Combine 口径，并覆盖归档月份 ----------

    private sealed class RawAccumulator
    {
        public long Count, Bad, Simulated;
        public double Sum, Min = double.PositiveInfinity, Max = double.NegativeInfinity;
    }

    private sealed class AggAccumulator
    {
        public long Count, Bad, Simulated;
        public double WeightedSum, Min = double.PositiveInfinity, Max = double.NegativeInfinity;
    }

    public async Task<IReadOnlyList<AggregateValue>> QueryRawAggregatesAsync(long from, long to, CancellationToken ct)
    {
        if (to <= from) return [];
        var alignTs = AlignTo5Min(from);
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(ct);
        var totals = new Dictionary<int, RawAccumulator>();
        // 与 SQLite 一致：按自然月（对应月分区/月库分片）各自聚合出局部统计，丢弃 Count=0 且 SimulatedCount=0 的纯坏质量局部，
        // 再跨月加权合并。归档覆盖的月份从统一流（在线+归档）补全；未归档月份走数据库内聚合。
        foreach (var (year, month) in PostgresHistorySchema.MonthsBetween(from, to - 1))
        {
            var (monthFrom, monthTo) = PostgresHistorySchema.MonthBounds(year, month);
            var aFrom = Math.Max(from, monthFrom);
            var aTo = Math.Min(to, monthTo);
            if (aTo <= aFrom) continue;
            var partials = new Dictionary<int, RawAccumulator>();
            var archiveId = PostgresHistoryArchive.ArchiveIdFor(year, month);
            if (Archive.FindArchiveIdsCovering(aFrom, aTo - 1).Contains(archiveId))
            {
                await foreach (var row in ReadRawStreamAsync(null, aFrom, aTo - 1, ct).WithCancellation(ct))
                {
                    if (row.Text is not null) continue;
                    if (!partials.TryGetValue(row.TagId, out var acc)) partials[row.TagId] = acc = new RawAccumulator();
                    if (row.Quality == TagQuality.Good && !row.Simulated)
                    {
                        acc.Count++;
                        acc.Sum += row.Value;
                        if (row.Value < acc.Min) acc.Min = row.Value;
                        if (row.Value > acc.Max) acc.Max = row.Value;
                    }
                    else if (row.Quality != TagQuality.Good) acc.Bad++;
                    if (row.Simulated) acc.Simulated++;
                }
                foreach (var key in partials.Where(kv => kv.Value.Count == 0 && kv.Value.Simulated == 0).Select(kv => kv.Key).ToArray())
                    partials.Remove(key);
            }
            else
            {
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
                command.Parameters.AddWithValue("from", aFrom);
                command.Parameters.AddWithValue("to", aTo);
                await using var reader = await command.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                {
                    var count = reader.GetInt64(4);
                    var simulated = reader.GetInt64(6);
                    if (count == 0 && simulated == 0) continue;
                    var acc = new RawAccumulator
                    {
                        Count = count,
                        Bad = reader.GetInt64(5),
                        Simulated = simulated
                    };
                    if (count > 0)
                    {
                        var avg = reader.IsDBNull(1) ? 0 : reader.GetDouble(1);
                        acc.Sum = avg * count;
                        acc.Min = reader.IsDBNull(2) ? 0 : reader.GetDouble(2);
                        acc.Max = reader.IsDBNull(3) ? 0 : reader.GetDouble(3);
                    }
                    partials[reader.GetInt32(0)] = acc;
                }
            }
            foreach (var (tagId, partial) in partials)
            {
                if (!totals.TryGetValue(tagId, out var total)) totals[tagId] = total = new RawAccumulator();
                total.Count += partial.Count;
                total.Bad += partial.Bad;
                total.Simulated += partial.Simulated;
                if (partial.Count > 0)
                {
                    total.Sum += partial.Sum; // 两个分支的 Sum 都是有效样本值之和
                    if (partial.Min < total.Min) total.Min = partial.Min;
                    if (partial.Max > total.Max) total.Max = partial.Max;
                }
            }
        }
        return totals
            .Where(kv => kv.Value.Count > 0 || kv.Value.Simulated > 0)
            .OrderBy(kv => kv.Key)
            .Select(kv => new AggregateValue(kv.Key, alignTs,
                kv.Value.Count == 0 ? 0 : kv.Value.Sum / kv.Value.Count,
                kv.Value.Count == 0 ? 0 : kv.Value.Min,
                kv.Value.Count == 0 ? 0 : kv.Value.Max,
                (int)kv.Value.Count, (int)kv.Value.Bad, (int)kv.Value.Simulated))
            .ToList();
    }

    public async Task<IReadOnlyList<AggregateValue>> Query5MinAggregatesAsync(long from, long to, CancellationToken ct)
    {
        if (to <= from) return [];
        var alignTs = AlignToHour(from);
        var archiveIds = Archive.FindArchiveIdsCovering(from, to - 1);
        if (archiveIds.Count == 0)
        {
            var direct = new List<AggregateValue>();
            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.OpenAsync(ct);
            await using var command = new NpgsqlCommand("""
                SELECT "TagId",
                    CASE WHEN COALESCE(sum("Count"),0)=0 THEN 0
                         ELSE sum(CASE WHEN "Count">0 THEN "Avg"*"Count" ELSE 0 END)/sum("Count") END,
                    COALESCE(min("Min") FILTER (WHERE "Count">0), 0),
                    COALESCE(max("Max") FILTER (WHERE "Count">0), 0),
                    COALESCE(sum("Count"),0)::integer, COALESCE(sum("BadCount"),0)::integer, COALESCE(sum("SimulatedCount"),0)::integer
                FROM "Agg5Min" WHERE "Ts" >= @from AND "Ts" < @to GROUP BY "TagId" ORDER BY "TagId"
                """, connection);
            command.Parameters.AddWithValue("from", from);
            command.Parameters.AddWithValue("to", to);
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                direct.Add(new AggregateValue(reader.GetInt32(0), alignTs, reader.GetDouble(1), reader.GetDouble(2), reader.GetDouble(3),
                    reader.GetInt32(4), reader.GetInt32(5), reader.GetInt32(6)));
            return direct;
        }
        var accs = new Dictionary<int, AggAccumulator>();
        await using (var connection = new NpgsqlConnection(_connectionString))
        {
            await connection.OpenAsync(ct);
            await using var command = new NpgsqlCommand("""
                SELECT "TagId",
                    COALESCE(sum(CASE WHEN "Count">0 THEN "Avg"*"Count" ELSE 0 END), 0),
                    min("Min") FILTER (WHERE "Count">0), max("Max") FILTER (WHERE "Count">0),
                    COALESCE(sum("Count"),0)::bigint, COALESCE(sum("BadCount"),0)::bigint, COALESCE(sum("SimulatedCount"),0)::bigint
                FROM "Agg5Min" WHERE "Ts" >= @from AND "Ts" < @to GROUP BY "TagId" ORDER BY "TagId"
                """, connection);
            command.Parameters.AddWithValue("from", from);
            command.Parameters.AddWithValue("to", to);
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var acc = new AggAccumulator
                {
                    WeightedSum = reader.GetDouble(1), Count = reader.GetInt64(4), Bad = reader.GetInt64(5), Simulated = reader.GetInt64(6)
                };
                if (acc.Count > 0 && !reader.IsDBNull(2))
                {
                    acc.Min = reader.GetDouble(2);
                    acc.Max = reader.IsDBNull(3) ? acc.Min : reader.GetDouble(3);
                }
                accs[reader.GetInt32(0)] = acc;
            }
        }
        foreach (var archiveId in archiveIds)
        {
            var (year, month) = ParseArchiveMonth(archiveId);
            var (monthFrom, monthTo) = PostgresHistorySchema.MonthBounds(year, month);
            var aFrom = Math.Max(from, monthFrom);
            var aTo = Math.Min(to, monthTo);
            if (aTo <= aFrom) continue;
            await foreach (var row in Archive.ReadAggregateRowsAsync(archiveId, PostgresHistorySchema.Agg5Min, null, aFrom, aTo - 1, ct).WithCancellation(ct))
            {
                if (!accs.TryGetValue(row.TagId, out var acc)) accs[row.TagId] = acc = new AggAccumulator();
                acc.Bad += row.BadCount;
                acc.Simulated += row.SimulatedCount;
                acc.Count += row.Count;
                if (row.Count > 0)
                {
                    acc.WeightedSum += row.Avg * row.Count;
                    if (row.Min < acc.Min) acc.Min = row.Min;
                    if (row.Max > acc.Max) acc.Max = row.Max;
                }
            }
        }
        return accs.OrderBy(kv => kv.Key).Select(kv => new AggregateValue(kv.Key, alignTs,
            kv.Value.Count == 0 ? 0 : kv.Value.WeightedSum / kv.Value.Count,
            kv.Value.Count == 0 ? 0 : kv.Value.Min,
            kv.Value.Count == 0 ? 0 : kv.Value.Max,
            (int)kv.Value.Count, (int)kv.Value.Bad, (int)kv.Value.Simulated)).ToList();
    }

    private static (int Year, int Month) ParseArchiveMonth(string archiveId)
    {
        if (!PostgresHistoryArchive.TryParseArchiveId(archiveId, out var year, out var month))
            throw new FormatException("无法解析归档 ID 月份：" + archiveId);
        return (year, month);
    }

    private static long AlignTo5Min(long ts)
    {
        var dto = DateTimeOffset.FromUnixTimeMilliseconds(ts);
        var aligned = new DateTimeOffset(dto.Year, dto.Month, dto.Day, dto.Hour, dto.Minute / 5 * 5, 0, TimeSpan.Zero);
        return aligned.ToUnixTimeMilliseconds();
    }

    private static long AlignToHour(long ts)
    {
        var dto = DateTimeOffset.FromUnixTimeMilliseconds(ts);
        var aligned = new DateTimeOffset(dto.Year, dto.Month, dto.Day, dto.Hour, 0, 0, TimeSpan.Zero);
        return aligned.ToUnixTimeMilliseconds();
    }
}
