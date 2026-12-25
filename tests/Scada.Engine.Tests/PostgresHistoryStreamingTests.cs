using System.Diagnostics;
using System.Runtime.CompilerServices;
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

/// <summary>
/// P1-6 PostgreSQL 实库探针：流式查询首条序列先于全量产出、QueryRawAsync 超点数上限明确报错、
/// 客户端取消立即取消数据库阻塞查询、并发查询按槽位限制且单查询只占一条数据库连接。
/// </summary>
public sealed class PostgresHistoryStreamingTests(ITestOutputHelper output)
{
    private static bool Skip => string.IsNullOrWhiteSpace(PostgresTestDatabase.BaseConnectionString);

    private static string AdminConnectionString => new NpgsqlConnectionStringBuilder(PostgresTestDatabase.BaseConnectionString!)
    { Database = "postgres", Pooling = false }.ConnectionString;

    private static long UtcMs(int year, int month, int day) =>
        new DateTimeOffset(year, month, day, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();

    [Fact]
    public async Task StreamSeriesReadsFirstTagBeforeWholeRangeAndQueryRawIsBounded()
    {
        if (Skip) return;
        using var dir = new TempDir();
        var settings = PostgresHistoryTestSupport.Settings(dir.Path, s =>
        {
            s.HistoryQueryMaxConcurrent = 2;
            s.HistoryQueryMaxReadPoints = 2_000_000;
        });
        await using var db = await PostgresTestDatabase.CreateAsync("scada_p16_stream");
        var backend = PostgresHistoryTestSupport.Backend(db.ConnectionString, settings);
        var baseTs = UtcMs(2026, 12, 1);
        await using (var connection = new NpgsqlConnection(db.ConnectionString))
        {
            await connection.OpenAsync();
            // 种子阶段移除聚合触发器；20,000 行 / 5 个测点（每测点 4,000 点，按 1 秒间隔）。
            await using var seed = new NpgsqlCommand($"""
                DROP TRIGGER IF EXISTS "HistoryValue_QueueAggregation" ON "HistoryValue";
                INSERT INTO "HistoryValue" ("TagId","Ts","Value","Quality","Text","Simulated")
                SELECT ((g % 5) + 1)::integer, {baseTs}::bigint + ((g / 5) * 1000)::bigint,
                       ((g % 89)::double precision), 0, NULL, false
                FROM generate_series(0, 19999) AS g;
                """, connection);
            await seed.ExecuteNonQueryAsync();
        }
        var ids = new[] { 1, 2, 3, 4, 5 };
        var counting = new CountingStreamStore(backend);
        using var query = new HistoryQueryService(counting, Options.Create(settings));
        await using (var enumerator = query.StreamSeriesAsync(ids, baseTs, baseTs + 3_999_000, maxPoints: 500).GetAsyncEnumerator())
        {
            Assert.True(await enumerator.MoveNextAsync());
            Assert.Equal(1, enumerator.Current.TagId);
            Assert.InRange(enumerator.Current.Points.Count, 2, 100); // 500 总预算 / 5 曲线
            // 只读到第二个测点的第一行就产出第一个测点序列，而不是把 20,000 行全部读入内存。
            Assert.InRange(counting.RowsPulled, 4_000, 4_001);
            output.WriteLine($"PG first series after {counting.RowsPulled}/20000 rows, points={enumerator.Current.Points.Count}");
            Assert.True(counting.RowsPulled < 10_000);
            Assert.Equal(1, query.ActiveQueries);
        }
        Assert.Equal(0, query.ActiveQueries);

        // 兼容物化接口 QueryRawAsync 受同一源点数上限保护：超过 100 点在读取第 101 行即抛出稳定错误码。
        var boundedSettings = PostgresHistoryTestSupport.Settings(Path.Combine(dir.Path, "bounded"), s =>
        {
            s.HistoryQueryMaxReadPoints = 100;
        });
        var boundedBackend = PostgresHistoryTestSupport.Backend(db.ConnectionString, boundedSettings);
        var limitError = await Assert.ThrowsAsync<HistoryQueryException>(() =>
            boundedBackend.QueryRawAsync(ids, baseTs, baseTs + 3_999_000, default));
        Assert.Equal("history_query_read_limit", limitError.Code);
    }

    [Fact]
    public async Task ClientCancellationCancelsBlockedPostgresQueryImmediately()
    {
        if (Skip) return;
        using var dir = new TempDir();
        var settings = PostgresHistoryTestSupport.Settings(dir.Path, s =>
        {
            s.HistoryQueryMaxConcurrent = 1;
            s.HistoryQueryTimeoutSeconds = 30; // 远大于断言等待，确保是调用方取消而不是超时
        });
        await using var db = await PostgresTestDatabase.CreateAsync("scada_p16_cancel");
        var backend = PostgresHistoryTestSupport.Backend(db.ConnectionString, settings);
        await using var blocker = new NpgsqlConnection(db.ConnectionString);
        await blocker.OpenAsync();
        await using var lockTx = await blocker.BeginTransactionAsync();
        await using (var lockCmd = new NpgsqlCommand("""LOCK TABLE "HistoryValue" IN ACCESS EXCLUSIVE MODE""", blocker, lockTx))
            await lockCmd.ExecuteNonQueryAsync();

        using var query = new HistoryQueryService(backend, Options.Create(settings));
        using var cancel = new CancellationTokenSource();
        await using var enumerator = query.StreamSeriesAsync([1], 0, 1000, timeoutSeconds: 30, cancellationToken: cancel.Token)
            .GetAsyncEnumerator(cancel.Token);
        var move = enumerator.MoveNextAsync().AsTask();
        await using var monitor = new NpgsqlConnection(AdminConnectionString);
        await monitor.OpenAsync();
        var waiting = await WaitForAsync(async () =>
        {
            await using var cmd = new NpgsqlCommand("""
                SELECT count(*) FROM pg_stat_activity
                WHERE datname = @db AND wait_event_type = 'Lock' AND query ILIKE '%HistoryValue%' AND pid <> pg_backend_pid()
                """, monitor);
            cmd.Parameters.AddWithValue("db", db.Name);
            return Convert.ToInt64(await cmd.ExecuteScalarAsync()) > 0;
        }, TimeSpan.FromSeconds(5));
        Assert.True(waiting, "历史查询未进入 PostgreSQL 锁等待，无法验证取消是否到达数据库");
        Assert.Equal(1, query.ActiveQueries);

        var sw = Stopwatch.StartNew();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await move.WaitAsync(TimeSpan.FromSeconds(3)));
        sw.Stop();
        output.WriteLine($"PG blocked query cancelled: {sw.ElapsedMilliseconds} ms");
        Assert.True(sw.ElapsedMilliseconds < 2_000, $"取消后数据库查询未立即结束：{sw.ElapsedMilliseconds} ms");
        await enumerator.DisposeAsync();
        var cleared = await WaitForAsync(async () =>
        {
            await using var cmd = new NpgsqlCommand("""
                SELECT count(*) FROM pg_stat_activity
                WHERE datname = @db AND wait_event_type = 'Lock' AND query ILIKE '%HistoryValue%' AND pid <> pg_backend_pid()
                """, monitor);
            cmd.Parameters.AddWithValue("db", db.Name);
            return Convert.ToInt64(await cmd.ExecuteScalarAsync()) == 0;
        }, TimeSpan.FromSeconds(2));
        Assert.True(cleared, "取消后 PostgreSQL 仍存在阻塞的历史查询会话");
        Assert.Equal(0, query.ActiveQueries);
        await lockTx.RollbackAsync();
    }

    [Fact]
    public async Task ConcurrentStreamingQueriesUseOneConnectionEachAndExcessUsersGetBusy()
    {
        if (Skip) return;
        using var dir = new TempDir();
        var settings = PostgresHistoryTestSupport.Settings(dir.Path, s =>
        {
            s.HistoryQueryMaxConcurrent = 2;
            s.HistoryQueryTimeoutSeconds = 30;
        });
        await using var db = await PostgresTestDatabase.CreateAsync("scada_p16_conn");
        var backend = PostgresHistoryTestSupport.Backend(db.ConnectionString, settings);
        var start = UtcMs(2026, 12, 1);
        var rows = new List<HistoryValue>();
        for (var tag = 1; tag <= 5; tag++)
            for (var i = 0; i < 20; i++)
                rows.Add(new HistoryValue(tag, start + i * 1000L, tag + i, TagQuality.Good));
        await backend.WriteRawAsync(rows, default);

        using var query = new HistoryQueryService(backend, Options.Create(settings));
        await using var monitor = new NpgsqlConnection(AdminConnectionString);
        await monitor.OpenAsync();
        await using var blocker = new NpgsqlConnection(db.ConnectionString);
        await blocker.OpenAsync();
        long blockerPid;
        await using (var pidCmd = new NpgsqlCommand("SELECT pg_backend_pid()", blocker))
            blockerPid = Convert.ToInt64(await pidCmd.ExecuteScalarAsync());
        await using var lockTx = await blocker.BeginTransactionAsync();
        await using (var lockCmd = new NpgsqlCommand("""LOCK TABLE "HistoryValue" IN ACCESS EXCLUSIVE MODE""", blocker, lockTx))
            await lockCmd.ExecuteNonQueryAsync();
        long Sessions() => CountSessions(monitor, db.Name, blockerPid);
        async Task<long> WaitingQueries()
        {
            await using var cmd = new NpgsqlCommand("""
                SELECT count(*) FROM pg_stat_activity
                WHERE datname = @db AND pid <> @blocker AND wait_event_type = 'Lock' AND query ILIKE '%HistoryValue%'
                """, monitor);
            cmd.Parameters.AddWithValue("db", db.Name);
            cmd.Parameters.AddWithValue("blocker", blockerPid);
            return Convert.ToInt64(await cmd.ExecuteScalarAsync());
        }
        var e1 = query.StreamSeriesAsync([1, 2, 3, 4, 5], start, start + 19_000).GetAsyncEnumerator();
        var e2 = query.StreamSeriesAsync([1, 2, 3, 4, 5], start, start + 19_000).GetAsyncEnumerator();
        try
        {
            var t1 = e1.MoveNextAsync().AsTask();
            var t2 = e2.MoveNextAsync().AsTask();
            var twoActive = await WaitForAsync(async () => await WaitingQueries() == 2, TimeSpan.FromSeconds(5));
            Assert.True(twoActive, "两条流式查询未同时进入 PostgreSQL 等待状态");
            output.WriteLine($"PG active streams=2, sessions(excluding blocker)={Sessions()}");

            // 单查询只占 1 条连接：2 个活跃流式查询 = 2 条测试库会话（不含持锁阻塞会话）；第 3 个请求被槽位拒绝且不新建连接。
            Assert.Equal(2L, Sessions());
            var busy = await Assert.ThrowsAsync<HistoryQueryException>(async () =>
            {
                await using var third = query.StreamSeriesAsync([1, 2, 3, 4, 5], start, start + 19_000).GetAsyncEnumerator();
                await third.MoveNextAsync();
            });
            Assert.Equal("history_query_busy", busy.Code);
            Assert.Equal(2L, Sessions());
            output.WriteLine($"PG third user rejected busy, sessions still={Sessions()}");
            Assert.Equal(2, query.MaxConcurrent);
            Assert.Equal(1, query.RejectedQueries);

            await lockTx.RollbackAsync();
            Assert.True(await t1.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.True(await t2.WaitAsync(TimeSpan.FromSeconds(5)));
            // 流只产出了第一条序列，枚举器尚未结束/释放：仍占用并发槽。
            Assert.Equal(2, query.ActiveQueries);
        }
        finally
        {
            await e1.DisposeAsync();
            await e2.DisposeAsync();
        }
        Assert.Equal(0, query.ActiveQueries);
        var closed = await WaitForAsync(() => Task.FromResult(Sessions() == 0), TimeSpan.FromSeconds(2));
        Assert.True(closed, "流式查询结束后数据库连接未释放");
    }

    private static long CountSessions(NpgsqlConnection monitor, string database, long excludePid = -1)
    {
        using var cmd = new NpgsqlCommand("SELECT count(*) FROM pg_stat_activity WHERE datname = @db AND pid <> @exclude", monitor);
        cmd.Parameters.AddWithValue("db", database);
        cmd.Parameters.AddWithValue("exclude", excludePid);
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    private static async Task<bool> WaitForAsync(Func<Task<bool>> condition, TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            if (await condition()) return true;
            await Task.Delay(25);
        }
        return await condition();
    }

    private sealed class CountingStreamStore(PostgresHistoryBackend inner) : IHistoryStore, IHistoryStreamReader
    {
        public long RowsPulled;
        public async IAsyncEnumerable<HistoryValue> ReadAsync(IReadOnlyCollection<int> tagIds, long from, long to,
            HistoryResolution resolution, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await foreach (var row in inner.ReadAsync(tagIds, from, to, resolution, cancellationToken).WithCancellation(cancellationToken))
            {
                Interlocked.Increment(ref RowsPulled);
                yield return row;
            }
        }
        public Task WriteRawAsync(IReadOnlyCollection<HistoryValue> values, CancellationToken cancellationToken) => throw new NotSupportedException("Pausing.WriteRawAsync");
        public Task<IReadOnlyList<HistorySeries>> QueryRawAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) => throw new NotSupportedException("Pausing.QueryRawAsync");
        public Task WriteAggregate5MinAsync(IReadOnlyCollection<AggregateValue> values, CancellationToken cancellationToken) => throw new NotSupportedException("Pausing.WriteAggregate5MinAsync");
        public Task WriteAggregateHourAsync(IReadOnlyCollection<AggregateValue> values, CancellationToken cancellationToken) => throw new NotSupportedException("Pausing.WriteAggregateHourAsync");
        public Task<IReadOnlyList<HistorySeries>> QueryAggregate5MinAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) => throw new NotSupportedException("Pausing.QueryAggregate5MinAsync");
        public Task<IReadOnlyList<HistorySeries>> QueryAggregateHourAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) => throw new NotSupportedException("Pausing.QueryAggregateHourAsync");
        public Task<IReadOnlyList<AggregateValue>> QueryRawAggregatesAsync(long from, long to, CancellationToken cancellationToken) => throw new NotSupportedException("Pausing.QueryRawAggregatesAsync");
        public Task<IReadOnlyList<AggregateValue>> Query5MinAggregatesAsync(long from, long to, CancellationToken cancellationToken) => throw new NotSupportedException("Pausing.Query5MinAggregatesAsync");
        public Task<IReadOnlyList<AggregatePoint>> QueryHourAggregatePointsAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) => throw new NotSupportedException("Pausing.QueryHourAggregatePointsAsync");
        public Task<IReadOnlyList<AggregatePoint>> QueryAggregatePointsAsync(IReadOnlyCollection<int> tagIds, long from, long to, HistoryResolution resolution, CancellationToken cancellationToken) => throw new NotSupportedException("Pausing.QueryAggregatePointsAsync");
    }

}
