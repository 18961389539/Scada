using System.Diagnostics;
using Microsoft.Extensions.Options;
using Npgsql;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Engine.History;
using Xunit.Abstractions;
using HistoryValue = Scada.Core.Models.HistoryValue;

namespace Scada.Engine.Tests;

[CollectionDefinition("postgres-heavy", DisableParallelization = true)]
public sealed class PostgresHeavyCollection;

/// <summary>
/// 验收门槛：1000 万条历史数据下查询不把全部数据装入内存；原始历史支持流式读取；
/// 并输出 EXPLAIN(ANALYZE,BUFFERS) 计划用于索引与分区裁剪评估。
/// 仅 SCADA_TEST_POSTGRES 可用时执行；该用例独占执行并会在结束后删除 10M 行临时库。
/// </summary>
[Collection("postgres-heavy")]
public sealed class PostgresHistoryTenMillionTests(ITestOutputHelper output)
{
    private const int TagCount = 1000;
    private const int RowsPerMonth = 5_000_000;
    private const int TotalRows = RowsPerMonth * 2;

    private static bool Skip => string.IsNullOrWhiteSpace(PostgresTestDatabase.BaseConnectionString);

    private static long UtcMs(int year, int month, int day) =>
        new DateTimeOffset(year, month, day, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();

    [Fact]
    public async Task TenMillionRowsQueriesStayMemoryBoundedAndUseIndexesWithPartitionPruning()
    {
        if (Skip) return;
        using var dir = new TempDir();
        var settings = HistorySettings(dir.Path);
        await using var db = await PostgresTestDatabase.CreateAsync("scada_p15_heavy");
        var backend = PostgresHistoryTestSupport.Backend(db.ConnectionString, settings, new DateTimeOffset(2026, 11, 15, 0, 0, 0, TimeSpan.Zero));

        var sw = Stopwatch.StartNew();
        await SeedTenMillionRowsAsync(db.ConnectionString, output);
        output.WriteLine($"seed: {sw.ElapsedMilliseconds} ms, rows={TotalRows}");
        // 重新构造后端以恢复触发器（播种时临时移除，避免 1,000 万次逐行触发写入聚合待办）。
        backend = PostgresHistoryTestSupport.Backend(db.ConnectionString, settings, new DateTimeOffset(2026, 11, 15, 0, 0, 0, TimeSpan.Zero));
        Assert.Equal((long)TotalRows, await PostgresHistoryTestSupport.ScalarLongAsync(db.ConnectionString, "SELECT count(*) FROM \"HistoryValue\""));
        await ExecuteAsync(db.ConnectionString, "ANALYZE \"HistoryValue\"; ANALYZE \"Agg5Min\"; ANALYZE \"AggHour\";");

        var novFrom = UtcMs(2026, 11, 1);
        var decFrom = UtcMs(2026, 12, 1);
        var decTo = decFrom + 2_500_000; // 数据只覆盖到约 41.7 分钟
        var allTags = Enumerable.Range(1, TagCount).ToArray();

        // 1) 单测点窄窗口精确查询：不加载全量，走分区裁剪与主键索引。
        var narrowFrom = decFrom + 100_000;
        var narrowTo = decFrom + 100_000 + 59_000;
        var narrowMemory = await MeasureAsync(async () =>
        {
            var series = await backend.QueryRawAsync([1], narrowFrom, narrowTo, default);
            Assert.Single(series);
            Assert.InRange(series[0].Points.Count, 100, 130);
        });
        output.WriteLine($"narrow QueryRawAsync: {narrowMemory.ElapsedMs} ms, liveDelta={narrowMemory.LiveDeltaBytes / 1024} KB, allocated={narrowMemory.AllocatedBytes / 1024} KB");
        Assert.True(narrowMemory.LiveDeltaBytes < 128L * 1024 * 1024, $"窄查询存活内存增量过大：{narrowMemory.LiveDeltaBytes}");
        Assert.True(narrowMemory.ElapsedMs < 15_000, $"窄查询耗时异常：{narrowMemory.ElapsedMs} ms");

        // 2) 50 测点/1 分钟窗口的精确查询也只返回约 6000 点（每 500ms 一点 × 50 测点）。
        var multiMemory = await MeasureAsync(async () =>
        {
            var series = await backend.QueryRawAsync(allTags.Take(50).ToArray(), narrowFrom, narrowFrom + 59_000, default);
            Assert.Equal(50, series.Count);
            Assert.InRange(series.Sum(x => x.Points.Count), 5_000, 6_500);
        });
        output.WriteLine($"50-tag QueryRawAsync: {multiMemory.ElapsedMs} ms, liveDelta={multiMemory.LiveDeltaBytes / 1024} KB");
        Assert.True(multiMemory.LiveDeltaBytes < 128L * 1024 * 1024);

        // 3) 原始历史流式读取：跨 500 万行分区只取前 2000 行即停，底层读取器必须随枚举器释放，不物化全段。
        var streamMemory = await MeasureAsync(async () =>
        {
            var seen = 0;
            await foreach (var row in backend.ReadAsync(allTags, decFrom, decTo, HistoryResolution.Raw, default))
            {
                if (seen == 0) Assert.Equal(1, row.TagId);
                if (++seen >= 2000) break;
            }
            Assert.Equal(2000, seen);
        });
        output.WriteLine($"streaming ReadAsync first 2000 rows: {streamMemory.ElapsedMs} ms, liveDelta={streamMemory.LiveDeltaBytes / 1024} KB");
        Assert.True(streamMemory.LiveDeltaBytes < 128L * 1024 * 1024);
        Assert.True(streamMemory.ElapsedMs < 10_000);

        // 4) 统一查询路径（HistoryQueryService）：1000 测点 × 15 分钟 = 180 万源行，流式抽稀到预算内且不把 180 万行装入内存。
        var service = new HistoryQueryService(backend, Options.Create(settings));
        var windowFrom = decFrom;
        var windowTo = decFrom + 15 * 60_000 - 1;
        HistoryQueryResult? trend = null;
        var trendMemory = await MeasureAsync(async () =>
        {
            trend = await service.QueryAsync(allTags, windowFrom, windowTo, default, maxPoints: 5000);
        });
        Assert.NotNull(trend);
        var returnedPoints = trend!.Series.Sum(x => x.Points.Count);
        output.WriteLine($"HistoryQueryService.QueryAsync 1.8M source rows -> {returnedPoints} points, downsampled={trend.Downsampled}, {trendMemory.ElapsedMs} ms, liveDelta={trendMemory.LiveDeltaBytes / 1024} KB, allocated={trendMemory.AllocatedBytes / (1024 * 1024)} MB");
        Assert.True(trend.Downsampled);
        Assert.InRange(returnedPoints, 1, 5000);
        Assert.Equal(TagCount, trend.Series.Count);
        Assert.True(trendMemory.LiveDeltaBytes < 128L * 1024 * 1024, $"趋势查询存活内存增量过大：{trendMemory.LiveDeltaBytes}");
        Assert.InRange(trendMemory.AllocatedBytes, 0, 2_000L * 1024 * 1024); // 仅提示分配量级，不等于常驻内存

        // 5) 精确分析上限：超过 HistoryAnalysisMaxPoints 时在读取第 100001 行即拒绝，不把剩余 170 万行装入内存。
        HistoryQueryException? limitError = null;
        var exactMemory = await MeasureAsync(async () =>
        {
            try { await service.QueryRawExactResultAsync(allTags, windowFrom, windowTo, default); }
            catch (HistoryQueryException ex) { limitError = ex; }
        });
        Assert.NotNull(limitError);
        Assert.Equal("history_query_read_limit", limitError!.Code);
        output.WriteLine($"exact raw read-limit: {exactMemory.ElapsedMs} ms, liveDelta={exactMemory.LiveDeltaBytes / 1024} KB");
        Assert.True(exactMemory.LiveDeltaBytes < 128L * 1024 * 1024);
        Assert.True(exactMemory.ElapsedMs < 15_000);

        // 6) EXPLAIN(ANALYZE,BUFFERS) 证据：分区裁剪 + (TagId,Ts) 主键、(Ts,TagId)、覆盖 DESC 索引。
        var planTag = await ExplainAsync(db.ConnectionString, $"""
            SELECT "TagId","Ts","Value","Quality","Text","Simulated" FROM "HistoryValue"
            WHERE "TagId" = 1 AND "Ts" >= {narrowFrom} AND "Ts" <= {narrowTo} ORDER BY "TagId","Ts"
            """);
        output.WriteLine("--- EXPLAIN single tag/time range ---\n" + planTag);
        Assert.Contains("HistoryValue_p202612", planTag);
        Assert.DoesNotContain("HistoryValue_p202611", planTag);
        // 单测点时间窗：分区裁剪到 2026-12；规划器可用主键或覆盖 DESC 索引做位图/索引扫描。
        Assert.True(planTag.Contains("Index Scan", StringComparison.Ordinal), planTag);
        Assert.True(planTag.Contains("_pkey", StringComparison.Ordinal)
            || planTag.Contains("TagId_Ts_Value_Quality_Text_Simulated_idx", StringComparison.Ordinal), planTag);

        var planTime = await ExplainAsync(db.ConnectionString, $"""
            SELECT "TagId","Ts","Value","Quality","Text","Simulated" FROM "HistoryValue"
            WHERE "TagId" = ANY(ARRAY[{string.Join(",", allTags.Take(50))}]) AND "Ts" >= {narrowFrom} AND "Ts" <= {narrowFrom + 5_000}
            ORDER BY "TagId","Ts"
            """);
        output.WriteLine("--- EXPLAIN 50 tags / 5s window ---\n" + planTime);
        Assert.Contains("HistoryValue_p202612", planTime);
        Assert.DoesNotContain("HistoryValue_p202611", planTime);
        Assert.Contains("Index Scan", planTime);

        var planLast = await ExplainAsync(db.ConnectionString, $"""
            SELECT v."TagId", v."Ts", v."Value", v."Quality", v."Text", v."Simulated"
            FROM unnest(ARRAY[1,2,3,1000]::integer[]) AS t("TagId")
            CROSS JOIN LATERAL (
                SELECT "TagId","Ts","Value","Quality","Text","Simulated" FROM "HistoryValue"
                WHERE "TagId" = t."TagId" AND "Ts" <= {decTo}
                ORDER BY "TagId","Ts" DESC LIMIT 1
            ) v
            """);
        output.WriteLine("--- EXPLAIN LastBefore (LATERAL per-tag LIMIT 1) ---\n" + planLast);
        Assert.Contains("Index", planLast);
        Assert.DoesNotContain("Sort Key", planLast);

        var planAgg = await ExplainAsync(db.ConnectionString, $"""
            SELECT "TagId", avg("Value") FILTER (WHERE "Quality"=0 AND NOT "Simulated")
            FROM "HistoryValue" WHERE "Ts" >= {decFrom} AND "Ts" < {decFrom + 60_000} GROUP BY "TagId"
            """);
        output.WriteLine("--- EXPLAIN aggregate window (Ts range scan) ---\n" + planAgg);
        Assert.DoesNotContain("HistoryValue_p202611", planAgg);
    }

    private static ScadaSettings HistorySettings(string root) => PostgresHistoryTestSupport.Settings(root, s =>
    {
        s.HistoryQueryTimeoutSeconds = 120;
        s.HistoryQueryMaxReadPoints = 20_000_000;
        s.HistoryAnalysisMaxPoints = 100_000;
    });

    private static async Task SeedTenMillionRowsAsync(string connectionString, ITestOutputHelper output)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        // 播种阶段临时移除聚合触发器（仅测试造数），否则 1000 万行会逐行 upsert PendingAggregation。
        await using (var dropTriggers = new NpgsqlCommand("""
            DROP TRIGGER IF EXISTS "HistoryValue_QueueAggregation" ON "HistoryValue";
            DROP TRIGGER IF EXISTS "Agg5Min_QueueAggregation" ON "Agg5Min";
            DROP INDEX IF EXISTS "IX_HistoryValue_Ts_TagId";
            DROP INDEX IF EXISTS "IX_HistoryValue_TagId_TsDesc";
            """, connection))
            await dropTriggers.ExecuteNonQueryAsync();
        foreach (var (baseTs, label) in new[] { (UtcMs(2026, 11, 1), "2026-11"), (UtcMs(2026, 12, 1), "2026-12") })
        {
            var sw = Stopwatch.StartNew();
            await using var insert = new NpgsqlCommand($"""
                INSERT INTO "HistoryValue" ("TagId","Ts","Value","Quality","Text","Simulated")
                SELECT ((g % {TagCount}) + 1)::integer,
                       {baseTs}::bigint + ((g / {TagCount}) * 500)::bigint,
                       ((g % 97)::double precision / 10.0),
                       0, NULL, false
                FROM generate_series(0, {RowsPerMonth - 1}) AS g
                """, connection);
            insert.CommandTimeout = 300;
            var affected = await insert.ExecuteNonQueryAsync();
            output.WriteLine($"seed {label}: {affected} rows in {sw.ElapsedMilliseconds} ms");
        }
    }

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<string> ExplainAsync(string connectionString, string query)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("EXPLAIN (ANALYZE, BUFFERS, FORMAT TEXT) " + query, connection);
        var lines = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync()) lines.Add(reader.GetString(0));
        return string.Join("\n", lines);
    }

    private sealed record MemoryObservation(long ElapsedMs, long LiveDeltaBytes, long AllocatedBytes);

    private static async Task<MemoryObservation> MeasureAsync(Func<Task> action)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        var liveBefore = GC.GetTotalMemory(true);
        var allocatedBefore = GC.GetTotalAllocatedBytes(true);
        var sw = Stopwatch.StartNew();
        await action();
        sw.Stop();
        var allocated = GC.GetTotalAllocatedBytes(true) - allocatedBefore;
        var liveAfter = GC.GetTotalMemory(true);
        return new MemoryObservation(sw.ElapsedMilliseconds, Math.Max(0, liveAfter - liveBefore), allocated);
    }
}
