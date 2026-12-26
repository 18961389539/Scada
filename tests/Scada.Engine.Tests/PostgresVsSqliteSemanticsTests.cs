using Microsoft.Extensions.Options;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Data.Infrastructure;
using Scada.Engine.History;
using HistoryValue = Scada.Core.Models.HistoryValue;

namespace Scada.Engine.Tests;

/// <summary>
/// PostgreSQL 与 SQLite 查询语义差分验证：同一批数据（含质量覆盖、仿真隔离、文本、占位聚合行）
/// 分别写入两个后端，逐方法比较原始/聚合/流式/最后值/聚合计算源窗口；归档关闭月后再次比较统一 API。
/// </summary>
public sealed class PostgresVsSqliteSemanticsTests
{
    private static bool Skip => string.IsNullOrWhiteSpace(PostgresTestDatabase.BaseConnectionString);

    [Fact]
    public async Task PostgresAndSqliteShareCommonCapabilityAndEmptyRangeSemantics()
    {
        if (Skip) return;
        using var dir = new TempDir();
        var settings = PostgresHistoryTestSupport.Settings(dir.Path);
        var options = Options.Create(settings);
        await using var db = await PostgresTestDatabase.CreateAsync();
        var pg = PostgresHistoryTestSupport.Backend(db.ConnectionString, settings);
        var sqlite = new HistoryStore(new HistoryDbFactory(options), options);

        foreach (var capabilities in new[] { pg.Capabilities, sqlite.Capabilities })
        {
            Assert.True(capabilities.SupportsRaw);
            Assert.True(capabilities.SupportsFiveMinuteAggregates);
            Assert.True(capabilities.SupportsHourAggregates);
            Assert.True(capabilities.SupportsRetentionPreview);
            Assert.True(capabilities.SupportsArchive);
            Assert.True(capabilities.SupportsBackupPacking);
            Assert.True(capabilities.SupportsIdempotentBatchWrite);
            Assert.True(capabilities.SupportsPartitioning);
        }
        Assert.Equal(pg.Capabilities.SupportsIdempotentBatchWrite, sqlite.Capabilities.SupportsIdempotentBatchWrite);
        Assert.Equal(pg.Capabilities.SupportsArchive, sqlite.Capabilities.SupportsArchive);

        var ts = new DateTimeOffset(2026, 10, 15, 10, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        foreach (var backend in new IHistoryBackend[] { pg, sqlite })
        {
            Assert.Empty(await backend.QueryRawAsync([], ts, ts, default));
            Assert.Empty(await backend.QueryRawAsync([1], ts + 1, ts - 1, default));
            Assert.Empty(await backend.QueryAggregate5MinAsync([1], ts + 1, ts - 1, default));
            Assert.Empty(await backend.QueryAggregatePointsAsync([1], ts + 1, ts - 1, HistoryResolution.FiveMinute, default));
            Assert.Empty(await backend.QueryRawAggregatesAsync(ts + 1, ts - 1, default));
            Assert.Empty(await backend.Query5MinAggregatesAsync(ts + 1, ts - 1, default));
            Assert.Empty(await backend.LastBeforeAsync([1], ts - 10_000, default));
            Assert.Empty(await CollectAsync(backend.ReadAsync([1], ts, ts, HistoryResolution.Raw, default)));
            Assert.Empty(await backend.ListPendingWindowsAsync(true, ts, 10, default));
        }
    }

    [Fact]
    public async Task PostgresAndSqliteReturnSameQuerySemanticsBeforeAndAfterArchive()
    {
        if (Skip) return;
        using var dir = new TempDir();
        var settings = PostgresHistoryTestSupport.Settings(dir.Path);
        var options = Options.Create(settings);
        await using var db = await PostgresTestDatabase.CreateAsync();
        var pg = PostgresHistoryTestSupport.Backend(db.ConnectionString, settings);
        var factory = new HistoryDbFactory(options);
        var policy = new ConfigurableHistoryRetentionPolicy(settings);
        var sqliteArchive = new SqliteHistoryArchive(factory, options, policy);
        var sqlite = new HistoryStore(factory, options, archive: sqliteArchive, policy: policy);

        static long UtcMs(int year, int month, int day, int hour = 0, int minute = 0) =>
            new DateTimeOffset(year, month, day, hour, minute, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        var oct = UtcMs(2026, 10, 15, 10, 0);
        var nov = UtcMs(2026, 11, 20, 10, 0);
        var hourOct = UtcMs(2026, 10, 15, 10, 0);
        var hourNov = UtcMs(2026, 11, 20, 10, 0);

        async Task WriteAll(IHistoryBackend target)
        {
            await target.WriteRawAsync([
                new HistoryValue(1, oct + 1000, 10.0, TagQuality.Good),
                new HistoryValue(1, oct + 1000, 10.5, TagQuality.Good),
                new HistoryValue(2, oct + 1000, 0, TagQuality.Good, "A"),
                new HistoryValue(3, oct + 1000, 5, TagQuality.Bad),
                new HistoryValue(1, oct + 2000, 11.0, TagQuality.Uncertain),
                new HistoryValue(1, nov + 1000, 20.0, TagQuality.Good),
                new HistoryValue(2, nov + 1000, 0, TagQuality.Good, "B"),
                new HistoryValue(1, nov + 3000, 21.0, TagQuality.Good, Simulated: true),
                new HistoryValue(3, nov + 1000, 7, TagQuality.Good, Simulated: true)
            ], default);
            await target.WriteRawAsync([
                new HistoryValue(3, oct + 1000, 6, TagQuality.CommFailure),
                new HistoryValue(1, oct + 2000, 12.0, TagQuality.Good),
                new HistoryValue(1, nov + 3000, 22.0, TagQuality.Good),
                new HistoryValue(1, nov + 5000, 23.0, TagQuality.Good, Simulated: true),
                new HistoryValue(2, nov + 1000, 0, TagQuality.Bad, "B2")
            ], default);
            if (target is IHistoryBatchWriter batches)
            {
                await batches.WriteRawBatchAsync("sem-batch-1", [new HistoryValue(1, nov + 6000, 24.0, TagQuality.Good)], default);
                await batches.WriteRawBatchAsync("sem-batch-1", [new HistoryValue(1, nov + 6000, 99.0, TagQuality.Bad)], default);
            }
            await target.WriteAggregate5MinAsync([
                new AggregateValue(1, oct, 10.5, 10, 11, 2, 0, 0),
                new AggregateValue(1, oct + 300_000, 20, 20, 20, 1, 1, 0),
                new AggregateValue(2, oct, 0, 0, 0, 0, 0, 3),
                new AggregateValue(1, nov, 15, 14, 16, 2, 0, 1),
                new AggregateValue(3, nov, 0, 0, 0, 0, 2, 2)
            ], default);
            await target.WriteAggregateHourAsync([
                new AggregateValue(1, hourOct, 12, 10, 14, 4, 1, 1),
                new AggregateValue(2, hourOct, 0, 0, 0, 0, 0, 5),
                new AggregateValue(1, hourNov, 30, 30, 30, 1, 0, 0)
            ], default);
        }

        await WriteAll(pg);
        await WriteAll(sqlite);

        await AssertSameAllAsync(pg, sqlite, oct, nov);

        // 两边各自归档 2026-10：SQLite 归档原始月库，PostgreSQL 归档并移出三张月分区；统一 API 结果仍须一致。
        var pgArchive = await pg.Archive.ArchiveMonthAsync(2026, 10, "semantics");
        Assert.True(pgArchive.Ok, string.Join("；", pgArchive.Problems));
        var sqliteArchiveResult = await sqliteArchive.ArchiveRawMonthAsync(2026, 10);
        Assert.True(sqliteArchiveResult.Ok, string.Join("；", sqliteArchiveResult.Problems));

        await AssertSameAllAsync(pg, sqlite, oct, nov);
        // 额外确认：PG 归档后原始/小时数据确实不再位于在线表，而是经归档流合并由统一 API 返回。
        Assert.Equal(0L, await PostgresHistoryTestSupport.ScalarLongAsync(db.ConnectionString,
            $"SELECT count(*) FROM \"HistoryValue\" WHERE \"Ts\" < {UtcMs(2026, 11, 1)}"));
        Assert.Equal(0L, await PostgresHistoryTestSupport.ScalarLongAsync(db.ConnectionString,
            $"SELECT count(*) FROM \"AggHour\" WHERE \"Ts\" < {UtcMs(2026, 11, 1)}"));
    }

    private static async Task AssertSameAllAsync(IHistoryBackend pg, IHistoryBackend sqlite, long oct, long nov)
    {
        var from = oct - 1000;
        var to = nov + 10_000;
        var tagIds = new[] { 1, 2, 3 };
        PostgresHistoryProductionTests.AssertSeriesEqual(await sqlite.QueryRawAsync(tagIds, from, to, default), await pg.QueryRawAsync(tagIds, from, to, default));
        foreach (var resolution in new[] { HistoryResolution.Raw, HistoryResolution.FiveMinute, HistoryResolution.Hour })
        {
            var expected = await CollectAsync(sqlite.ReadAsync(tagIds, from, to, resolution, default));
            var actual = await CollectAsync(pg.ReadAsync(tagIds, from, to, resolution, default));
            Assert.Equal(expected.Count, actual.Count);
            for (var i = 0; i < expected.Count; i++)
            {
                Assert.Equal(expected[i].TagId, actual[i].TagId);
                Assert.Equal(expected[i].Ts, actual[i].Ts);
                Assert.Equal(expected[i].Value, actual[i].Value, 10);
                Assert.Equal(expected[i].Quality, actual[i].Quality);
                Assert.Equal(expected[i].Text, actual[i].Text);
                Assert.Equal(expected[i].Simulated, actual[i].Simulated);
            }
        }
        PostgresHistoryProductionTests.AssertSeriesEqual(await sqlite.QueryAggregate5MinAsync(tagIds, oct - 1000, nov + 1_000_000, default),
            await pg.QueryAggregate5MinAsync(tagIds, oct - 1000, nov + 1_000_000, default));
        PostgresHistoryProductionTests.AssertSeriesEqual(await sqlite.QueryAggregateHourAsync(tagIds, oct - 1000, nov + 1_000_000, default),
            await pg.QueryAggregateHourAsync(tagIds, oct - 1000, nov + 1_000_000, default));
        foreach (var resolution in new[] { HistoryResolution.FiveMinute, HistoryResolution.Hour })
        {
            var expectedPoints = await sqlite.QueryAggregatePointsAsync(tagIds, oct - 1000, nov + 1_000_000, resolution, default);
            var actualPoints = await pg.QueryAggregatePointsAsync(tagIds, oct - 1000, nov + 1_000_000, resolution, default);
            Assert.Equal(expectedPoints.Count, actualPoints.Count);
            for (var i = 0; i < expectedPoints.Count; i++)
            {
                Assert.Equal(expectedPoints[i].TagId, actualPoints[i].TagId);
                Assert.Equal(expectedPoints[i].Ts, actualPoints[i].Ts);
                Assert.Equal(expectedPoints[i].Avg, actualPoints[i].Avg, 10);
                Assert.Equal(expectedPoints[i].Min, actualPoints[i].Min, 10);
                Assert.Equal(expectedPoints[i].Max, actualPoints[i].Max, 10);
                Assert.Equal(expectedPoints[i].Count, actualPoints[i].Count);
                Assert.Equal(expectedPoints[i].SimulatedCount, actualPoints[i].SimulatedCount);
                Assert.Equal(expectedPoints[i].BadCount, actualPoints[i].BadCount);
            }
            var streamedExpected = new List<AggregatePoint>();
            await foreach (var p in ((IHistoryAggregateStreamReader)sqlite).ReadAggregatePointsAsync(tagIds, oct - 1000, nov + 1_000_000, resolution, default))
                streamedExpected.Add(p);
            var streamedActual = new List<AggregatePoint>();
            await foreach (var p in ((IHistoryAggregateStreamReader)pg).ReadAggregatePointsAsync(tagIds, oct - 1000, nov + 1_000_000, resolution, default))
                streamedActual.Add(p);
            Assert.Equal(streamedExpected, streamedActual);
        }
        Assert.Equal(await sqlite.LastBeforeAsync(tagIds, nov + 4500, default), await pg.LastBeforeAsync(tagIds, nov + 4500, default));
        Assert.Equal(await sqlite.LastBeforeAsync(tagIds, nov + 1_000_000, default), await pg.LastBeforeAsync(tagIds, nov + 1_000_000, default));
        Assert.Equal(await sqlite.LastBeforeAsync([3], oct + 5000, default), await pg.LastBeforeAsync([3], oct + 5000, default));

        var expectedRawAgg = await sqlite.QueryRawAggregatesAsync(oct, nov + 3_600_000, default);
        var actualRawAgg = await pg.QueryRawAggregatesAsync(oct, nov + 3_600_000, default);
        AssertAggregateValuesEqual(expectedRawAgg, actualRawAgg);
        var expected5 = await sqlite.Query5MinAggregatesAsync(oct, nov + 3_600_000, default);
        var actual5 = await pg.Query5MinAggregatesAsync(oct, nov + 3_600_000, default);
        AssertAggregateValuesEqual(expected5, actual5);
        Assert.NotNull(await sqlite.GetAggregateUpdatedTsAsync(tagIds, oct, oct, HistoryResolution.FiveMinute, default));
        Assert.NotNull(await pg.GetAggregateUpdatedTsAsync(tagIds, oct, oct, HistoryResolution.FiveMinute, default));
    }

    private static void AssertAggregateValuesEqual(IReadOnlyList<AggregateValue> expected, IReadOnlyList<AggregateValue> actual)
    {
        Assert.Equal(expected.Select(x => x.TagId), actual.Select(x => x.TagId));
        for (var i = 0; i < expected.Count; i++)
        {
            Assert.Equal(expected[i].Ts, actual[i].Ts);
            Assert.True(Math.Abs(expected[i].Avg - actual[i].Avg) < 1e-9, $"tag {expected[i].TagId} avg exp={expected[i]} act={actual[i]}");
            Assert.True(Math.Abs(expected[i].Min - actual[i].Min) < 1e-9, $"tag {expected[i].TagId} min exp={expected[i]} act={actual[i]}");
            Assert.True(Math.Abs(expected[i].Max - actual[i].Max) < 1e-9, $"tag {expected[i].TagId} max exp={expected[i]} act={actual[i]}");
            Assert.Equal(expected[i].Count, actual[i].Count);
            Assert.True(expected[i].BadCount == actual[i].BadCount, $"tag {expected[i].TagId} bad {expected[i].BadCount}/{actual[i].BadCount} exp={expected[i]} act={actual[i]}");
            Assert.True(expected[i].SimulatedCount == actual[i].SimulatedCount, $"tag {expected[i].TagId} sim {expected[i].SimulatedCount}/{actual[i].SimulatedCount} exp={expected[i]} act={actual[i]}");
        }
    }

    private static async Task<List<HistoryValue>> CollectAsync(IAsyncEnumerable<HistoryValue> values)
    {
        var list = new List<HistoryValue>();
        await foreach (var value in values.WithCancellation(default)) list.Add(value);
        return list;
    }
}
