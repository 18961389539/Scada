using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data.Infrastructure;
using Scada.Engine.History;

namespace Scada.Engine.Tests;

public sealed class HistoryAggregateStreamTests
{
    [Fact]
    public async Task AggregateTrendReadsOnceAndKeepsSimulatedSeriesAndGaps()
    {
        var rows = new[]
        {
            new AggregatePoint(1, 0, 10, 10, 10, 5, 0),
            new AggregatePoint(1, 300_000, 0, 0, 0, 0, 3),
            new AggregatePoint(2, 0, 0, 0, 0, 0, 1)
        };
        var store = new AggregateStore(rows);
        using var query = new HistoryQueryService(store);

        var result = await query.QueryAsync([1, 2], 0, 25_200_000, maxPoints: 0);

        Assert.Equal(1, store.AggregateReadCalls);
        Assert.Equal(0, store.LegacyAggregateCalls);
        var tag1 = Assert.Single(result.Series, series => series.TagId == 1);
        var point = Assert.Single(tag1.Points);
        Assert.Equal(10, point.Value);
        var tag2 = Assert.Single(result.Series, series => series.TagId == 2);
        Assert.Empty(tag2.Points);
        Assert.Contains(result.Gaps!, gap => gap.TagId == 1 && gap.Kind == HistoryGapKind.Simulated);
        Assert.Contains(result.Gaps!, gap => gap.TagId == 2 && gap.Kind == HistoryGapKind.Simulated);
    }

    [Fact]
    public async Task AggregateTrendBudgetCountsSimulatedOnlyRowsAndReleasesSlot()
    {
        var store = new AggregateStore(
        [
            new AggregatePoint(1, 0, 0, 0, 0, 0, 2),
            new AggregatePoint(1, 300_000, 0, 0, 0, 0, 2)
        ]);
        using var query = new HistoryQueryService(store, Options.Create(new ScadaSettings
        {
            HistoryQueryMaxConcurrent = 1,
            HistoryQueryMaxReadPoints = 1
        }));

        var error = await Assert.ThrowsAsync<HistoryQueryException>(
            () => query.QueryAsync([1], 0, 25_200_000, maxPoints: 10));

        Assert.Equal("history_query_read_limit", error.Code);
        Assert.Equal(1, query.ReadLimitedQueries);
        Assert.Equal(0, query.ActiveQueries);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(100)]
    public async Task AggregateStreamMatchesLegacyReadPath(int maxPoints)
    {
        var rows = new[]
        {
            new AggregatePoint(1, 0, 10, 10, 10, 5, 0, 1),
            new AggregatePoint(1, 300_000, 0, 0, 0, 0, 3),
            new AggregatePoint(2, 0, 0, 0, 0, 0, 1),
            new AggregatePoint(3, 300_000, 20, 20, 20, 2, 0, 2)
        };
        var streamed = new AggregateStore(rows);
        var legacy = new LegacyStore(rows);
        using var streamedQuery = new HistoryQueryService(streamed);
        using var legacyQuery = new HistoryQueryService(legacy);

        var expected = await legacyQuery.QueryAsync([1, 2, 3], 0, 25_200_000, maxPoints: maxPoints);
        var actual = await streamedQuery.QueryAsync([1, 2, 3], 0, 25_200_000, maxPoints: maxPoints);

        Assert.Equal(Canonical(expected), Canonical(actual));
        Assert.Equal(0, streamed.LegacyAggregateCalls);
    }

    [Fact]
    public async Task SqliteAggregateStreamKeepsSimulatedOnlyWindows()
    {
        using var dir = new TempDir();
        var settings = Options.Create(new ScadaSettings { HistoryRoot = dir.Path });
        var store = new HistoryStore(new HistoryDbFactory(settings), settings);
        var ts = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        await store.WriteAggregate5MinAsync([new AggregateValue(7, ts, 0, 0, 0, 0, 0, 3)], default);

        var rows = new List<AggregatePoint>();
        await foreach (var row in store.ReadAggregatePointsAsync([7], ts, ts + 300_000, HistoryResolution.FiveMinute, default))
            rows.Add(row);

        var single = Assert.Single(rows);
        Assert.Equal(0, single.Count);
        Assert.Equal(3, single.SimulatedCount);
    }

    private static string Canonical(HistoryQueryResult result) => JsonSerializer.Serialize(new
    {
        result.Resolution,
        result.Downsampled,
        result.PointLimit,
        Series = result.Series.Select(series => new
        {
            series.TagId,
            Points = series.Points.Select(point => new { point.Ts, point.Value, point.Quality, point.Simulated })
        }),
        Gaps = result.Gaps?.Select(gap => new { gap.TagId, gap.From, gap.To, gap.Kind, gap.Detail })
    });

    private abstract class StoreBase : IHistoryStore
    {
        public virtual Task WriteRawAsync(IReadOnlyCollection<HistoryValue> values, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public virtual Task<IReadOnlyList<HistorySeries>> QueryRawAsync(
            IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<HistorySeries>>([]);

        public virtual Task WriteAggregate5MinAsync(IReadOnlyCollection<AggregateValue> values, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public virtual Task WriteAggregateHourAsync(IReadOnlyCollection<AggregateValue> values, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public virtual Task<IReadOnlyList<HistorySeries>> QueryAggregate5MinAsync(
            IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<HistorySeries>>([]);

        public virtual Task<IReadOnlyList<HistorySeries>> QueryAggregateHourAsync(
            IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<HistorySeries>>([]);

        public virtual Task<IReadOnlyList<AggregateValue>> QueryRawAggregatesAsync(
            long from, long to, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<AggregateValue>>([]);

        public virtual Task<IReadOnlyList<AggregateValue>> Query5MinAggregatesAsync(
            long from, long to, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<AggregateValue>>([]);

        public virtual Task<IReadOnlyList<AggregatePoint>> QueryHourAggregatePointsAsync(
            IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<AggregatePoint>>([]);

        public virtual Task<IReadOnlyList<AggregatePoint>> QueryAggregatePointsAsync(
            IReadOnlyCollection<int> tagIds, long from, long to, HistoryResolution resolution,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<AggregatePoint>>([]);
    }

    private sealed class AggregateStore(IReadOnlyList<AggregatePoint> rows) : StoreBase, IHistoryAggregateStreamReader
    {
        public int AggregateReadCalls { get; private set; }
        public int LegacyAggregateCalls { get; private set; }

        public IAsyncEnumerable<AggregatePoint> ReadAggregatePointsAsync(
            IReadOnlyCollection<int> tagIds, long from, long to, HistoryResolution resolution,
            CancellationToken cancellationToken)
        {
            AggregateReadCalls++;
            return Stream(rows.Where(row => tagIds.Contains(row.TagId) && row.Ts >= from && row.Ts <= to), cancellationToken);
        }

        public override Task<IReadOnlyList<AggregatePoint>> QueryAggregatePointsAsync(
            IReadOnlyCollection<int> tagIds, long from, long to, HistoryResolution resolution,
            CancellationToken cancellationToken)
        {
            LegacyAggregateCalls++;
            return Task.FromResult<IReadOnlyList<AggregatePoint>>(rows);
        }

        private static async IAsyncEnumerable<AggregatePoint> Stream(
            IEnumerable<AggregatePoint> values,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            foreach (var value in values)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await Task.Yield();
                yield return value;
            }
        }
    }

    private sealed class LegacyStore(IReadOnlyList<AggregatePoint> rows) : StoreBase, IHistoryStreamReader
    {
        public async IAsyncEnumerable<HistoryValue> ReadAsync(
            IReadOnlyCollection<int> tagIds, long from, long to, HistoryResolution resolution,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            foreach (var row in rows.Where(row => tagIds.Contains(row.TagId) && row.Ts >= from && row.Ts <= to))
            {
                cancellationToken.ThrowIfCancellationRequested();
                await Task.Yield();
                if (row.Count <= 0) continue;
                yield return new HistoryValue(row.TagId, row.Ts, row.Avg,
                    row.BadCount > 0 ? TagQuality.Uncertain : TagQuality.Good);
            }
        }

        public override Task<IReadOnlyList<AggregatePoint>> QueryAggregatePointsAsync(
            IReadOnlyCollection<int> tagIds, long from, long to, HistoryResolution resolution,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<AggregatePoint>>(rows);
    }
}