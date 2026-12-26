using System.Diagnostics;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Options;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data.Infrastructure;
using Scada.Engine.History;
using Xunit.Abstractions;
using HistoryValue = Scada.Core.Models.HistoryValue;

namespace Scada.Engine.Tests;

[CollectionDefinition("history-streaming-serial", DisableParallelization = true)]
public sealed class HistoryStreamingSerialCollection;

/// <summary>
/// P1-6 查询接口流式优先验收：默认 IAsyncEnumerable 边读边按标签分组、像素宽度降采样、
/// 源点数上限/超时/取消/并发槽与显式聚合级别；不依赖数据库的确定性探针。
/// </summary>
[Collection("history-streaming-serial")]
public sealed class HistoryStreamingQueryTests(ITestOutputHelper output)
{
    [Fact]
    public async Task StreamSeriesAsyncYieldsPerTagBeforeReadingWholeRangeAndKeepsLiveMemoryBounded()
    {
        const int tags = 10;
        const int pointsPerTag = 100_000;
        var ids = Enumerable.Range(1, tags).ToArray();
        var store = new SyntheticStreamStore();
        // 无让出的同步产出（1,000,000 行）验证流式分组：每行都是真实对象分配，存活堆取决于当前测点而非全量。
        store.Raw = (ct) => Generate(ct);
        async IAsyncEnumerable<HistoryValue> Generate([EnumeratorCancellation] CancellationToken ct)
        {
            for (var tag = 1; tag <= tags; tag++)
                for (var i = 0; i < pointsPerTag; i++)
                {
                    if ((i & 1023) == 0) ct.ThrowIfCancellationRequested();
                    yield return new HistoryValue(tag, i, i % 101 + tag, TagQuality.Good);
                }
            await Task.CompletedTask;
        }

        var settings = Options.Create(new ScadaSettings { HistoryQueryMaxConcurrent = 2, HistoryQueryMaxReadPoints = 2_000_000 });
        using var query = new HistoryQueryService(store, settings);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        var liveBefore = GC.GetTotalMemory(true);
        await using var enumerator = query.StreamSeriesAsync(ids, 0, pointsPerTag - 1, maxPoints: 1000).GetAsyncEnumerator();
        Assert.True(await enumerator.MoveNextAsync());
        // 首条序列已产出，但底层只读到第二个测点的第一行（不是整段 1,000,000 行）：按标签边读边产出。
        Assert.Equal(1, enumerator.Current.TagId);
        Assert.True(enumerator.Current.Points.Count <= 100, $"像素/预算降采样后单曲线应 ≤100 点，实际 {enumerator.Current.Points.Count}");
        Assert.InRange(store.RowsPulled, pointsPerTag, pointsPerTag + 1);
        output.WriteLine($"first series after {store.RowsPulled}/{tags * pointsPerTag} rows, points={enumerator.Current.Points.Count}");
        Assert.True(query.ActiveQueries == 1);

        var yielded = new List<HistorySeries> { enumerator.Current };
        while (await enumerator.MoveNextAsync()) yielded.Add(enumerator.Current);
        Assert.Equal(tags, yielded.Count);
        Assert.Equal(ids, yielded.Select(x => x.TagId).ToArray());
        Assert.All(yielded, series => Assert.True(series.Points.Count <= 100));
        Assert.All(yielded, series =>
        {
            Assert.Equal(0, series.Points[0].Ts);
            Assert.Equal(pointsPerTag - 1, series.Points[^1].Ts);
        });
        Assert.Equal(tags * pointsPerTag, store.RowsPulled);
        Assert.Equal(0, query.ActiveQueries);
        var liveAfter = GC.GetTotalMemory(true);
        var liveDelta = Math.Max(0, liveAfter - liveBefore);
        output.WriteLine($"1,000,000 rows streamed: liveHeapDelta={liveDelta} bytes, yieldedPoints={yielded.Sum(x => x.Points.Count)}, rowsPulled={store.RowsPulled}");
        Assert.True(liveDelta < 32L * 1024 * 1024, $"流式处理 1,000,000 行后存活堆增量过大：{liveDelta} 字节");
    }

    [Fact]
    public async Task StreamSeriesAsyncUsesPixelWidthBudgetAndExplicitResolution()
    {
        using var dir = new TempDir();
        var settings = Options.Create(new ScadaSettings { HistoryRoot = dir.Path, ShiftTimeZone = "UTC" });
        var store = new HistoryStore(new HistoryDbFactory(settings), settings);
        var start = new DateTimeOffset(2026, 10, 1, 10, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        var raw = Enumerable.Range(0, 600).Select(i => new HistoryValue(1, start + i * 1000L, i % 50, TagQuality.Good, Simulated: false)).ToList();
        await store.WriteRawAsync(raw, default);
        await store.WriteAggregate5MinAsync([new AggregateValue(1, start, 12.5, 10, 15, 5, 0, 0)], default);
        await store.WriteAggregateHourAsync([new AggregateValue(1, start, 20.5, 18, 22, 9, 1, 1)], default);
        using var query = new HistoryQueryService(store, settings);

        // 显式指定聚合级别：2 分钟跨度也严格读 FiveMinute / Hour，而不是按跨度自动落到 Raw。
        var auto = await query.QueryAsync([1], start, start + 599_000, default);
        Assert.Equal(HistoryResolution.Raw, auto.Resolution);
        var five = await query.QueryAsync([1], start, start + 599_000, default, resolution: HistoryResolution.FiveMinute);
        Assert.Equal(HistoryResolution.FiveMinute, five.Resolution);
        Assert.Equal(12.5, Assert.Single(Assert.Single(five.Series).Points).Value);
        var hour = await query.QueryAsync([1], start, start + 599_000, default, resolution: HistoryResolution.Hour);
        Assert.Equal(HistoryResolution.Hour, hour.Resolution);
        Assert.Equal(TagQuality.Uncertain, Assert.Single(Assert.Single(hour.Series).Points).Quality);

        var streamedFive = await CollectAsync(query.StreamSeriesAsync([1], start, start + 599_000, resolution: HistoryResolution.FiveMinute));
        Assert.Equal(12.5, Assert.Single(Assert.Single(streamedFive).Points).Value);
        var streamedHour = await CollectAsync(query.StreamSeriesAsync([1], start, start + 599_000, resolution: HistoryResolution.Hour));
        Assert.Equal(20.5, Assert.Single(Assert.Single(streamedHour).Points).Value);

        // 像素宽度驱动降采样：80 像素 → 单曲线预算 min(max(80*2,64),5000)=160 点；小预算时点数≤预算且保留首末。
        var chart = await CollectAsync(query.StreamSeriesAsync([1], start, start + 599_000, resolution: HistoryResolution.Raw, pixelWidth: 80));
        var chartSeries = Assert.Single(chart);
        Assert.InRange(chartSeries.Points.Count, 2, 160);
        Assert.Equal(start, chartSeries.Points[0].Ts);
        Assert.Equal(start + 599_000, chartSeries.Points[^1].Ts);

        var invalid = await Assert.ThrowsAsync<HistoryQueryException>(async () =>
            await CollectAsync(query.StreamSeriesAsync([1], start, start + 599_000, resolution: (HistoryResolution)99)));
        Assert.Equal("history_query_invalid_resolution", invalid.Code);
    }

    [Fact]
    public async Task StreamSeriesAsyncEnforcesReadLimitTimeoutCancellationAndReleasesSlot()
    {
        async IAsyncEnumerable<HistoryValue> Finite([EnumeratorCancellation] CancellationToken ct)
        {
            for (var i = 0; i < 100; i++)
            {
                ct.ThrowIfCancellationRequested();
                yield return new HistoryValue(1, i, i, TagQuality.Good);
            }
            await Task.CompletedTask;
        }
        async IAsyncEnumerable<HistoryValue> Blocking([EnumeratorCancellation] CancellationToken ct, TaskCompletionSource started)
        {
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            yield break;
        }
        async IAsyncEnumerable<HistoryValue> Forever([EnumeratorCancellation] CancellationToken ct)
        {
            await Task.Delay(Timeout.Infinite, ct);
            yield break;
        }
        var store = new SyntheticStreamStore();
        store.Raw = ct => Finite(ct);
        var limitedSettings = Options.Create(new ScadaSettings { HistoryQueryMaxConcurrent = 1, HistoryQueryMaxReadPoints = 50, HistoryQueryTimeoutSeconds = 5 });
        using var limited = new HistoryQueryService(store, limitedSettings);
        var limitError = await Assert.ThrowsAsync<HistoryQueryException>(async () => await CollectAsync(limited.StreamSeriesAsync([1], 0, 99)));
        Assert.Equal("history_query_read_limit", limitError.Code);
        Assert.Equal(1, limited.ReadLimitedQueries);
        Assert.Equal(0, limited.ActiveQueries);
        // 显式放宽读取上限后同一流式接口成功。
        Assert.Equal(100, (await CollectAsync(limited.StreamSeriesAsync([1], 0, 99, maxReadPoints: 200, maxPoints: 100))).Sum(x => x.Points.Count));

        // 阻塞源：并发槽被占满时第二个用户请求立即得到 history_query_busy；取消令牌取消后底层流收到取消并快速返回。
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var store2 = new SyntheticStreamStore();
        store2.Raw = ct => Blocking(ct, started);
        using var query = new HistoryQueryService(store2, Options.Create(new ScadaSettings
        {
            HistoryQueryMaxConcurrent = 1, HistoryQueryTimeoutSeconds = 30
        }));
        using var cancel = new CancellationTokenSource();
        await using var first = query.StreamSeriesAsync([1], 0, 10, cancellationToken: cancel.Token).GetAsyncEnumerator(cancel.Token);
        var firstMove = first.MoveNextAsync().AsTask();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, query.ActiveQueries);
        var busy = await Assert.ThrowsAsync<HistoryQueryException>(async () =>
            await CollectAsync(query.StreamSeriesAsync([1], 0, 10)));
        Assert.Equal("history_query_busy", busy.Code);
        Assert.Equal(1, query.RejectedQueries);
        var sw = Stopwatch.StartNew();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await firstMove.WaitAsync(TimeSpan.FromSeconds(3)));
        sw.Stop();
        Assert.True(sw.ElapsedMilliseconds < 2_000, $"取消后流未及时结束：{sw.ElapsedMilliseconds} ms");
        await first.DisposeAsync();
        Assert.Equal(0, query.ActiveQueries);

        // 请求超时：1 秒超时返回 history_query_timeout，并释放并发槽与底层迭代器。
        var store3 = new SyntheticStreamStore();
        store3.Raw = ct => Forever(ct);
        using var timeoutQuery = new HistoryQueryService(store3, Options.Create(new ScadaSettings
        {
            HistoryQueryMaxConcurrent = 1, HistoryQueryTimeoutSeconds = 1
        }));
        var timeout = await Assert.ThrowsAsync<HistoryQueryException>(async () =>
            await CollectAsync(timeoutQuery.StreamSeriesAsync([1], 0, 10)));
        Assert.Equal("history_query_timeout", timeout.Code);
        Assert.Equal(1, timeoutQuery.TimedOutQueries);
        Assert.Equal(0, timeoutQuery.ActiveQueries);
    }

    [Fact]
    public async Task CompatibleQueryRawAsyncIsBoundedAndEarlyStreamDisposeReleasesReader()
    {
        async IAsyncEnumerable<HistoryValue> ThreeTags([EnumeratorCancellation] CancellationToken ct)
        {
            for (var tag = 1; tag <= 3; tag++)
                for (var i = 0; i < 1000; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    yield return new HistoryValue(tag, i, i, TagQuality.Good);
                }
            await Task.CompletedTask;
        }
        using var dir = new TempDir();
        var tight = Options.Create(new ScadaSettings { HistoryRoot = dir.Path, HistoryQueryMaxReadPoints = 20, HistoryQueryTimeoutSeconds = 5 });
        var factory = new HistoryDbFactory(tight);
        var store = new HistoryStore(factory, tight);
        var start = new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        await store.WriteRawAsync(Enumerable.Range(0, 30).Select(i => new HistoryValue(1, start + i * 1000L, i, TagQuality.Good)).ToList(), default);
        var error = await Assert.ThrowsAsync<HistoryQueryException>(() => store.QueryRawAsync([1], start, start + 30_000, default));
        Assert.Equal("history_query_read_limit", error.Code);
        var ok = await store.QueryRawAsync([1], start, start + 10_000, default);
        Assert.Equal(11, Assert.Single(ok).Points.Count);

        // 提前 Dispose 流式枚举器：底层源迭代器 finally 执行、并发槽释放。
        var synthetic = new SyntheticStreamStore();
        synthetic.Raw = ct => ThreeTags(ct);
        using var query = new HistoryQueryService(synthetic, Options.Create(new ScadaSettings { HistoryQueryMaxConcurrent = 1 }));
        await using (var enumerator = query.StreamSeriesAsync([1, 2, 3], 0, 999, maxPoints: 30).GetAsyncEnumerator())
        {
            Assert.True(await enumerator.MoveNextAsync());
            Assert.Equal(1, synthetic.ActiveEnumerators);
            Assert.Equal(1, query.ActiveQueries);
        }
        Assert.Equal(0, synthetic.ActiveEnumerators);
        Assert.Equal(0, query.ActiveQueries);
    }

    private static async Task<List<HistorySeries>> CollectAsync(IAsyncEnumerable<HistorySeries> series)
    {
        var list = new List<HistorySeries>();
        await foreach (var item in series.WithCancellation(default)) list.Add(item);
        return list;
    }

    [Fact]
    public async Task RawRowsCursorPagesCoverEveryRowOnceInStableOrderAndStopAtPageBoundary()
    {
        const int pointsPerTag = 2500;
        var ids = new[] { 2, 5, 9 };
        var store = new SyntheticStreamStore();
        store.Raw = (ct) => Generate(ct);
        async IAsyncEnumerable<HistoryValue> Generate([EnumeratorCancellation] CancellationToken ct)
        {
            foreach (var tag in ids)
                for (var i = 0; i < pointsPerTag; i++)
                {
                    if ((i & 255) == 0) ct.ThrowIfCancellationRequested();
                    yield return new HistoryValue(tag, i, tag * 1000 + i, i % 97 == 0 ? TagQuality.Uncertain : TagQuality.Good, Simulated: i % 499 == 0);
                }
            await Task.CompletedTask;
        }

        using var query = new HistoryQueryService(store, Options.Create(new ScadaSettings { HistoryQueryMaxConcurrent = 1, HistoryQueryMaxReadPoints = 1_000_000 }));
        var first = await query.QueryRawRowsPageAsync(ids, 0, pointsPerTag - 1, null, 0, 1000);
        Assert.Equal(1000, first.Items.Count);
        Assert.True(first.HasMore);
        // 流式分页只装配到 limit+1 行即停，不读取整段 7,500 行。
        Assert.InRange(store.RowsPulled, 1001, 1100);
        Assert.Equal(new HistoryRawRow(2, 0, 2000, TagQuality.Uncertain, null, true), first.Items[0]);

        var all = new List<HistoryRawRow>(first.Items);
        int? afterTag = null; long afterTs = 0;
        var pages = 1;
        var page = first;
        while (page.HasMore)
        {
            var last = page.Items[^1];
            afterTag = last.TagId; afterTs = last.Ts;
            page = await query.QueryRawRowsPageAsync(ids, 0, pointsPerTag - 1, afterTag, afterTs, 1000);
            pages++;
            all.AddRange(page.Items);
            Assert.True(pages < 12, "游标分页未在预期页数内结束");
        }
        Assert.Equal(ids.Length * pointsPerTag, all.Count);
        Assert.Equal(all.Count, all.Select(x => (x.TagId, x.Ts)).Distinct().Count());
        Assert.Equal(ids.Length * pointsPerTag / 1000 + 1, pages);
        for (var i = 1; i < all.Count; i++)
            Assert.True(all[i].TagId > all[i - 1].TagId || (all[i].TagId == all[i - 1].TagId && all[i].Ts > all[i - 1].Ts),
                $"第 {i} 行顺序漂移：{all[i - 1]} -> {all[i]}");
        Assert.Equal(0, query.ActiveQueries);

        // 游标测点不在 ids 中时从下一个更大测点开始；非法页大小与取消令牌明确拒绝。
        var skipped = await query.QueryRawRowsPageAsync(ids, 0, pointsPerTag - 1, 6, 0, 10);
        Assert.Equal(9, skipped.Items[0].TagId);
        Assert.Equal(0, skipped.Items[0].Ts);
        var badLimit = await Assert.ThrowsAsync<HistoryQueryException>(() => query.QueryRawRowsPageAsync(ids, 0, 10, null, 0, 5001));
        Assert.Equal("history_query_invalid_limit", badLimit.Code);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => query.QueryRawRowsPageAsync(ids, 0, 10, null, 0, 10, cancelled.Token));
        Assert.Equal(0, query.ActiveQueries);
    }

    private sealed class SyntheticStreamStore : IHistoryStore, IHistoryStreamReader, IHistoryAggregateStreamReader
    {
        public Func<CancellationToken, IAsyncEnumerable<HistoryValue>>? Raw;
        public Func<HistoryResolution, CancellationToken, IAsyncEnumerable<AggregatePoint>>? Aggregates;
        public long RowsPulled;
        public int ActiveEnumerators;

        public async IAsyncEnumerable<HistoryValue> ReadAsync(IReadOnlyCollection<int> tagIds, long from, long to,
            HistoryResolution resolution, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref ActiveEnumerators);
            try
            {
                await foreach (var row in (Raw ?? throw new NotSupportedException())(cancellationToken).WithCancellation(cancellationToken))
                {
                    Interlocked.Increment(ref RowsPulled);
                    if (tagIds.Count == 0 || tagIds.Contains(row.TagId) && row.Ts >= from && row.Ts <= to) yield return row;
                }
            }
            finally { Interlocked.Decrement(ref ActiveEnumerators); }
        }

        public async IAsyncEnumerable<AggregatePoint> ReadAggregatePointsAsync(IReadOnlyCollection<int> tagIds, long from, long to,
            HistoryResolution resolution, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await foreach (var point in (Aggregates ?? throw new NotSupportedException())(resolution, cancellationToken).WithCancellation(cancellationToken))
                yield return point;
        }

        public Task WriteRawAsync(IReadOnlyCollection<HistoryValue> values, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<HistorySeries>> QueryRawAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task WriteAggregate5MinAsync(IReadOnlyCollection<AggregateValue> values, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task WriteAggregateHourAsync(IReadOnlyCollection<AggregateValue> values, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<HistorySeries>> QueryAggregate5MinAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<HistorySeries>> QueryAggregateHourAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<AggregateValue>> QueryRawAggregatesAsync(long from, long to, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<AggregateValue>> Query5MinAggregatesAsync(long from, long to, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<AggregatePoint>> QueryHourAggregatePointsAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<AggregatePoint>> QueryAggregatePointsAsync(IReadOnlyCollection<int> tagIds, long from, long to, HistoryResolution resolution, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
