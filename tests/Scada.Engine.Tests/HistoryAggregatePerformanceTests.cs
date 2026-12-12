using System.Diagnostics;
using Microsoft.Extensions.Options;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data.Infrastructure;
using Scada.Engine.History;
using Xunit.Abstractions;

namespace Scada.Engine.Tests;

public sealed class HistoryAggregatePerformanceTests(ITestOutputHelper output)
{
    [Fact]
    [Trait("Category", "Performance")]
    public async Task AggregateStreamReadsOnceComparedWithLegacyDoubleRead()
    {
        using var dir = new TempDir();
        var settings = Options.Create(new ScadaSettings { HistoryRoot = dir.Path });
        var store = new HistoryStore(new HistoryDbFactory(settings), settings);
        const int tagCount = 20;
        const int days = 31;
        var start = new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        var to = start + days * 24L * 3_600_000L;
        var values = new List<AggregateValue>();
        for (var tagId = 1; tagId <= tagCount; tagId++)
            for (var hour = 0; hour < days * 24; hour++)
                values.Add(new AggregateValue(tagId, start + hour * 3_600_000L, tagId + hour % 7, 0, 100, 1));
        await store.WriteAggregateHourAsync(values, default);
        var ids = Enumerable.Range(1, tagCount).ToArray();

        var legacyMs = new List<double>();
        var streamedMs = new List<double>();
        var legacyBytes = new List<long>();
        var streamedBytes = new List<long>();
        for (var run = 0; run < 3; run++)
        {
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            var watch = Stopwatch.StartNew();
            var legacySeries = await store.QueryAggregateHourAsync(ids, start, to, default);
            var legacyPoints = await store.QueryAggregatePointsAsync(ids, start, to, HistoryResolution.Hour, default);
            watch.Stop();
            legacyMs.Add(watch.Elapsed.TotalMilliseconds);
            legacyBytes.Add(GC.GetAllocatedBytesForCurrentThread() - allocated);
            Assert.Equal(tagCount * days * 24, legacyPoints.Count);

            allocated = GC.GetAllocatedBytesForCurrentThread();
            watch.Restart();
            using var query = new HistoryQueryService(store, settings);
            var streamed = await query.QueryAsync(ids, start, to, maxPoints: 0);
            watch.Stop();
            streamedMs.Add(watch.Elapsed.TotalMilliseconds);
            streamedBytes.Add(GC.GetAllocatedBytesForCurrentThread() - allocated);
            Assert.Equal(legacySeries.Sum(series => series.Points.Count), streamed.Series.Sum(series => series.Points.Count));
        }

        output.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
        {
            tags = tagCount,
            points = tagCount * days * 24,
            legacyMs = legacyMs.Select(value => Math.Round(value)).ToArray(),
            streamedMs = streamedMs.Select(value => Math.Round(value)).ToArray(),
            legacyBytes = legacyBytes.ToArray(),
            streamedBytes = streamedBytes.ToArray(),
            legacyReads = 2,
            streamedReads = 1
        }));
    }
}