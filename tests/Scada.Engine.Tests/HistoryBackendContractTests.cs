using Microsoft.Extensions.Options;
using Npgsql;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data.Infrastructure;
using Scada.Engine.History;
using HistoryValue = Scada.Core.Models.HistoryValue;

namespace Scada.Engine.Tests;

/// <summary>
/// 所有历史后端共用的领域契约：闭区间查询、质量优先级、仿真隔离、文本值、聚合口径和批次幂等。
/// SQLite 每次运行；PostgreSQL 在设置 SCADA_TEST_POSTGRES 时运行同一套断言。
/// </summary>
[Collection("postgres-shared")]
public sealed class HistoryBackendContractTests
{
    [Fact]
    public async Task SqliteSatisfiesHistoryBackendContractAndDeclaresCapabilities()
    {
        using var dir = new TempDir();
        var settings = Options.Create(new ScadaSettings { HistoryRoot = dir.Path });
        var backend = new HistoryStore(new HistoryDbFactory(settings), settings);
        Assert.Equal("sqlite", backend.Capabilities.ProviderId);
        Assert.True(backend.Capabilities.SupportsRaw);
        Assert.True(backend.Capabilities.SupportsFiveMinuteAggregates);
        Assert.True(backend.Capabilities.SupportsHourAggregates);
        Assert.True(backend.Capabilities.SupportsIdempotentBatchWrite);
        await RunContractAsync(() => Task.FromResult<IHistoryBackend>(backend));
    }

    [Fact]
    public async Task PostgresSatisfiesSameHistoryBackendContractWhenConfigured()
    {
        var connectionString = Environment.GetEnvironmentVariable("SCADA_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString)) return;
        var backend = new PostgresHistoryBackend(connectionString, Options.Create(new ScadaSettings()));
        await using (var connection = new NpgsqlConnection(connectionString))
        {
            await connection.OpenAsync();
            await using var truncate = new NpgsqlCommand("""
                TRUNCATE TABLE "HistoryValue", "Agg5Min", "AggHour", "HistoryAppliedBatch", "PendingAggregation", "AggregateState"
                """, connection);
            await truncate.ExecuteNonQueryAsync();
        }
        Assert.Equal("postgresql", backend.Capabilities.ProviderId);
        Assert.True(backend.Capabilities.SupportsRaw);
        Assert.True(backend.Capabilities.SupportsFiveMinuteAggregates);
        Assert.True(backend.Capabilities.SupportsHourAggregates);
        Assert.True(backend.Capabilities.SupportsIdempotentBatchWrite);
        Assert.True(backend.Capabilities.SupportsConcurrentQueries);
        await RunContractAsync(() => Task.FromResult<IHistoryBackend>(backend));
    }

    private static async Task RunContractAsync(Func<Task<IHistoryBackend>> create)
    {
        var history = await create();
        const long baseTs = 1_800_000_000_000L;

        // 同批同一时间戳保留后到值；跨批更差质量覆盖，更好质量不能洗白。
        await history.WriteRawAsync([
            new HistoryValue(1, baseTs, 99, TagQuality.Bad),
            new HistoryValue(1, baseTs, 10, TagQuality.Good),
            new HistoryValue(1, baseTs + 1000, 11, TagQuality.Good),
            new HistoryValue(2, baseTs, 0, TagQuality.Good, "LOT-A")
        ], default);
        await history.WriteRawAsync([
            new HistoryValue(1, baseTs, 12, TagQuality.CommFailure),
            new HistoryValue(1, baseTs + 2000, 13, TagQuality.Good)
        ], default);

        var raw = await history.QueryRawAsync([1, 2], baseTs, baseTs + 1000, default);
        var tag1 = Assert.Single(raw, x => x.TagId == 1).Points;
        Assert.Equal([baseTs, baseTs + 1000L], tag1.Select(x => x.Ts).ToArray());
        Assert.Equal(TagQuality.CommFailure, tag1[0].Quality);
        Assert.Equal(12d, tag1[0].Value);
        var tag2 = Assert.Single(raw, x => x.TagId == 2).Points;
        Assert.Equal("LOT-A", Assert.Single(tag2).Text);
        var streamed = 0;
        await foreach (var _ in history.ReadAsync([1], baseTs, baseTs + 2000, HistoryResolution.Raw, default)) streamed++;
        Assert.Equal(3, streamed);

        var last = await history.LastBeforeAsync([1], baseTs + 1500, default);
        Assert.Equal(baseTs + 1000, Assert.Single(last).Ts);

        await history.WriteRawAsync([
            new HistoryValue(3, baseTs, 100, TagQuality.Good, Simulated: true),
            new HistoryValue(3, baseTs + 1000, 5, TagQuality.CommFailure)
        ], default);
        await history.WriteRawAsync([new HistoryValue(3, baseTs, 7, TagQuality.Good)], default);
        var official = Assert.Single(Assert.Single(await history.QueryRawAsync([3], baseTs, baseTs, default)).Points);
        Assert.Equal(7d, official.Value);
        Assert.False(official.Simulated);
        var simulatedOnly = Assert.Single(Assert.Single(await history.QueryRawAsync([3], baseTs + 1000, baseTs + 1000, default)).Points);
        Assert.Equal(TagQuality.CommFailure, simulatedOnly.Quality);

        // 幂等批次：同 BatchId 重放不得再次改写数据。
        if (history is IHistoryBatchWriter batches)
        {
            var batchTs = baseTs + 5000;
            await batches.WriteRawBatchAsync("contract-batch-1", [new HistoryValue(1, batchTs, 20, TagQuality.Good)], default);
            await batches.WriteRawBatchAsync("contract-batch-1", [new HistoryValue(1, batchTs, 99, TagQuality.Bad)], default);
            var replayed = Assert.Single(Assert.Single(await history.QueryRawAsync([1], batchTs, batchTs, default)).Points);
            Assert.Equal(20d, replayed.Value);
            Assert.Equal(TagQuality.Good, replayed.Quality);
        }

        // 聚合写入、闭区间读取、质量与仿真计数。
        await history.WriteAggregate5MinAsync([
            new AggregateValue(1, baseTs, 10.5, 10, 11, 2, 0, 0),
            new AggregateValue(1, baseTs + 300_000, 20, 20, 20, 1, 1, 0)
        ], default);
        await history.WriteAggregateHourAsync([new AggregateValue(1, baseTs, 15, 10, 20, 3, 1, 0)], default);
        var agg5 = await history.QueryAggregate5MinAsync([1], baseTs, baseTs + 300_000, default);
        Assert.Equal(2, Assert.Single(agg5).Points.Count);
        Assert.Equal(TagQuality.Uncertain, Assert.Single(agg5).Points[1].Quality);
        var points = await history.QueryAggregatePointsAsync([1], baseTs, baseTs, HistoryResolution.Hour, default);
        var hourPoint = Assert.Single(points);
        Assert.Equal(1, hourPoint.BadCount);
        Assert.Equal(3, hourPoint.Count);
        Assert.NotNull(await history.GetAggregateUpdatedTsAsync([1], baseTs, baseTs, HistoryResolution.Hour, default));

        var rawAggregates = await history.QueryRawAggregatesAsync(baseTs, baseTs + 3000, default);
        var tag1Aggregate = Assert.Single(rawAggregates, x => x.TagId == 1);
        Assert.Equal(2, tag1Aggregate.Count); // 11 与 13 两个 Good；baseTs 被 CommFailure 覆盖，不计入 Good
        Assert.Equal(1, tag1Aggregate.BadCount);

        var pending = await history.ListPendingWindowsAsync(raw: true, latestStartInclusive: baseTs + 6000, batchSize: 10, default);
        Assert.NotEmpty(pending); // 触发器或后端等价实现必须把原始窗口排入聚合待办
        await history.AcknowledgePendingWindowAsync(pending[0], default);
        Assert.DoesNotContain(await history.ListPendingWindowsAsync(true, baseTs + 6000, 100, default),
            x => x.Ts == pending[0].Ts && x.Revision == pending[0].Revision);
    }
}
