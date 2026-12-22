using System.Diagnostics;
using Microsoft.Extensions.Options;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data.Infrastructure;
using Scada.Engine.History;
using Xunit.Abstractions;

namespace Scada.Engine.Tests;

/// <summary>
/// 历史趋势多分辨率查询验收测试：
/// 点数预算按像素宽度/时间跨度决定、首末最值保留、数字量状态变化点、单点尖峰 100% 保留、
/// 单曲线默认 ≤5000 点，以及 10 曲线 1h/24h/30d 查询耗时目标。
/// </summary>
public sealed class HistoryMultiResolutionTests
{
    private readonly ITestOutputHelper _output;
    public HistoryMultiResolutionTests(ITestOutputHelper output) => _output = output;

    private const long Hour = 3_600_000L;
    private const long Day = 24 * Hour;

    private static async IAsyncEnumerable<HistoryValue> Stream(IEnumerable<HistoryValue> values)
    {
        foreach (var value in values) { await Task.Yield(); yield return value; }
    }

    [Fact]
    public void PointBudgetFollowsPixelWidthTimeSpanAndPerSeriesCap()
    {
        // 未给像素宽度：默认每曲线 5000 点，多曲线总预算封顶 50000。
        Assert.Equal(5_000, HistoryDownsampler.ResolvePointBudget(1));
        Assert.Equal(50_000, HistoryDownsampler.ResolvePointBudget(10));
        Assert.Equal(50_000, HistoryDownsampler.ResolvePointBudget(30));

        // 像素宽度：每像素 2 点（最小值 + 最大值），单曲线封顶 5000。
        Assert.Equal(2_000 * 10, HistoryDownsampler.ResolvePointBudget(10, pixelWidth: 1_000));
        Assert.Equal(160 * 10, HistoryDownsampler.ResolvePointBudget(10, pixelWidth: 80));
        Assert.Equal(64 * 10, HistoryDownsampler.ResolvePointBudget(10, pixelWidth: 10));
        Assert.Equal(5_000, HistoryDownsampler.ResolvePointBudget(1, pixelWidth: 10_000));
        // 像素宽度导致总预算超过 10 万时封顶（每条曲线仍 ≤ 上限）。
        Assert.Equal(100_000, HistoryDownsampler.ResolvePointBudget(40, pixelWidth: 5_000));

        // 显式 maxPoints 优先，并限制在 [测点数*2, 测点数*5000]。
        Assert.Equal(2_000, HistoryDownsampler.ResolvePointBudget(10, requestedMaxPoints: 2_000, pixelWidth: 1_000));
        Assert.Equal(20, HistoryDownsampler.ResolvePointBudget(10, requestedMaxPoints: 1));
        Assert.Equal(50_000, HistoryDownsampler.ResolvePointBudget(10, requestedMaxPoints: 999_999));
        Assert.Equal(0, HistoryDownsampler.ResolvePointBudget(0));
    }

    [Fact]
    public async Task StreamingKeepsFirstLastAndEverySinglePointSpikeUnderDefaultBudget()
    {
        const int tags = 10;
        const int perTag = 12_000;
        var spikes = new Dictionary<int, (int Index, double Value)>
        {
            [1] = (37, 1000), [2] = (3_333, -500), [3] = (6_000, 8888), [4] = (11_998, 400)
        };
        var values = new List<HistoryValue>(tags * perTag);
        for (var tag = 1; tag <= tags; tag++)
            for (var i = 0; i < perTag; i++)
            {
                var value = 50 + Math.Sin(i * 0.01) * 5;
                if (spikes.TryGetValue(tag, out var spike) && spike.Index == i) value = spike.Value;
                values.Add(new HistoryValue(tag, i, value, TagQuality.Good));
            }

        var budget = HistoryDownsampler.ResolvePointBudget(tags);
        var (series, downsampled) = await HistoryDownsampler.ApplyStreamingAsync(Stream(values), Enumerable.Range(1, tags).ToArray(), 0, perTag - 1, budget);

        Assert.True(downsampled);
        Assert.Equal(tags, series.Count);
        Assert.Equal(5_000, budget / tags);
        foreach (var item in series)
        {
            Assert.True(item.Points.Count <= 5_000, $"tag {item.TagId} 返回 {item.Points.Count} 点，超过默认单曲线 5000 点上限");
            Assert.Equal(0, item.Points[0].Ts);
            Assert.Equal(perTag - 1, item.Points[^1].Ts);
            if (spikes.TryGetValue(item.TagId, out var spike))
                Assert.Contains(item.Points, point => point.Ts == spike.Index && point.Value == spike.Value);
        }
    }

    [Fact]
    public async Task EverySingleSampleSpikeIsKeptEvenWithTinyPixelBudget()
    {
        // 24 小时 1 秒采样 + 分散在不同时间桶内的单点尖峰（含区间首桶与末桶），像素宽度 400 → 每曲线 ≤800 点。
        // 每个桶内的孤立尖峰是该桶的最大值，必须被保留。
        const int count = 86_400;
        const long spanMs = (count - 1) * 1000L;
        var spikeIndices = new[] { 97, 300, 7_000, 20_000, 43_211, 65_535, 86_398 };
        foreach (var index in spikeIndices)
        {
            var bucket = (int)Math.Clamp((index * 1000L - 0) / (double)spanMs * 319, 0, 318);
            Assert.Equal(1, spikeIndices.Count(other => (int)Math.Clamp((other * 1000L) / (double)spanMs * 319, 0, 318) == bucket));
        }
        var values = new List<HistoryValue>(count);
        for (var i = 0; i < count; i++)
        {
            var value = 20 + Math.Sin(i / 500.0);
            if (Array.IndexOf(spikeIndices, i) >= 0) value = 1000 + i;
            values.Add(new HistoryValue(1, i * 1000L, value, TagQuality.Good));
        }

        var budget = HistoryDownsampler.ResolvePointBudget(1, pixelWidth: 400);
        var (series, downsampled) = await HistoryDownsampler.ApplyStreamingAsync(Stream(values), [1], 0, spanMs, budget);

        Assert.True(downsampled);
        var kept = Assert.Single(series).Points;
        Assert.True(kept.Count <= 800, $"返回 {kept.Count} 点超过像素预算 800");
        Assert.Equal(0, kept[0].Ts);
        Assert.Equal((count - 1) * 1000L, kept[^1].Ts);
        foreach (var index in spikeIndices)
            Assert.Contains(kept, point => point.Ts == index * 1000L && point.Value == 1000 + index);
    }

    [Fact]
    public async Task DigitalTagsReturnStatusChangePointsInsteadOfSteadySamples()
    {
        const int count = 10_000;
        var values = new List<HistoryValue>(count);
        var transitions = new List<long>();
        var state = 0.0;
        for (var i = 0; i < count; i++)
        {
            // 每 500 个点翻转一次：共 20 次状态变化。
            if (i > 0 && i % 500 == 0) { state = state == 0 ? 1 : 0; transitions.Add(i); }
            values.Add(new HistoryValue(7, i, state, TagQuality.Good));
        }

        var (series, downsampled) = await HistoryDownsampler.ApplyStreamingAsync(Stream(values), [7], 0, count - 1, maxPoints: 100, digitalTagIds: new HashSet<int> { 7 });

        Assert.True(downsampled);
        var kept = Assert.Single(series).Points;
        Assert.True(kept.Count <= 100);
        // 稳定段不占点数：首点 + 20 个跳变点 + 未点，共 22 点。
        Assert.Equal(transitions.Count + 2, kept.Count);
        Assert.Equal(0, kept[0].Ts);
        Assert.Equal(count - 1, kept[^1].Ts);
        foreach (var ts in transitions) Assert.Contains(kept, point => point.Ts == ts);
        // 相邻保留点的值都不同（除末尾延续点外），即只显示状态变化点。
        for (var i = 1; i < kept.Count - 1; i++) Assert.NotEqual(kept[i - 1].Value, kept[i].Value);
    }

    [Fact]
    public async Task DigitalTagBudgetIsStrictWhenThereAreMoreTransitionsThanPoints()
    {
        var values = new List<HistoryValue>();
        for (var i = 0; i < 4_000; i++)
            values.Add(new HistoryValue(3, i, i % 2, TagQuality.Good));

        var (series, downsampled) = await HistoryDownsampler.ApplyStreamingAsync(Stream(values), [3], 0, 3_999, maxPoints: 50, digitalTagIds: new HashSet<int> { 3 });

        Assert.True(downsampled);
        var kept = Assert.Single(series).Points;
        Assert.True(kept.Count <= 50, $"数字量返回 {kept.Count} 点超过预算 50");
        Assert.Equal(0, kept[0].Ts);
        Assert.Equal(3_999, kept[^1].Ts);
    }

    [Fact]
    public async Task EverySeriesStaysWithinSharedBudgetForMixedCurves()
    {
        const int tags = 10;
        const int perTag = 8_000;
        var values = new List<HistoryValue>();
        for (var tag = 1; tag <= tags; tag++)
            for (var i = 0; i < perTag; i++)
                values.Add(new HistoryValue(tag, i, tag * 10 + i % 13, TagQuality.Good));

        var budget = HistoryDownsampler.ResolvePointBudget(tags, pixelWidth: 500);
        var (series, downsampled) = await HistoryDownsampler.ApplyStreamingAsync(Stream(values), Enumerable.Range(1, tags).ToArray(), 0, perTag - 1, budget);

        Assert.True(downsampled);
        Assert.Equal(tags, series.Count);
        Assert.All(series, item => Assert.True(item.Points.Count <= budget / tags, $"tag {item.TagId} 返回 {item.Points.Count} 点，超过分配预算 {budget / tags}"));
        Assert.True(series.Sum(item => item.Points.Count) <= budget);
    }

    [Fact]
    public async Task DownsampleApplyKeepsSinglePointPeaksAtOddTimestamps()
    {
        var points = new List<HistoryPoint>();
        for (var i = 0; i < 1_000; i++)
            points.Add(new HistoryPoint(i, Math.Sin(i * 0.1), TagQuality.Good));
        points[333] = new HistoryPoint(333, 999.0, TagQuality.Good);
        points[667] = new HistoryPoint(667, -999.0, TagQuality.Good);
        var series = new[] { new HistorySeries { TagId = 1, Points = points } };

        var (result, downsampled) = HistoryDownsampler.Apply(series, maxPoints: 21);

        Assert.True(downsampled);
        var kept = Assert.Single(result).Points;
        Assert.True(kept.Count <= 21);
        Assert.Contains(kept, point => point.Ts == 333 && point.Value == 999.0);
        Assert.Contains(kept, point => point.Ts == 667 && point.Value == -999.0);
        Assert.Equal(0, kept[0].Ts);
        Assert.Equal(999, kept[^1].Ts);
    }

    [Fact]
    [Trait("Category", "Performance")]
    public async Task TenCurvesQueriesMeetLatencyTargetsForOneHourOneDayAndThirtyDays()
    {
        using var dir = new TempDir();
        var settings = Options.Create(new ScadaSettings { HistoryRoot = dir.Path });
        var store = new HistoryStore(new HistoryDbFactory(settings), settings);
        var ids = Enumerable.Range(1, 10).ToArray();
        var start = new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();

        // 1 小时原始数据：10 曲线 × 3600 点（1s 采样）。
        var raw = new List<HistoryValue>(36_000);
        for (var tag = 1; tag <= 10; tag++)
            for (var second = 0; second < 3_600; second++)
                raw.Add(new HistoryValue(tag, start + second * 1000L, tag * 10 + Math.Sin(second / 30.0), TagQuality.Good));
        await store.WriteRawAsync(raw, default);

        // 24 小时：5 分钟聚合（10 × 288）。
        var five = new List<AggregateValue>();
        for (var tag = 1; tag <= 10; tag++)
            for (var slot = 0; slot < 288; slot++)
                five.Add(new AggregateValue(tag, start + slot * 300_000L, tag * 10 + slot % 9, 0, 100, 1));
        await store.WriteAggregate5MinAsync(five, default);

        // 30 天：小时聚合（10 × 720）。
        var hour = new List<AggregateValue>();
        for (var tag = 1; tag <= 10; tag++)
            for (var h = 0; h < 720; h++)
                hour.Add(new AggregateValue(tag, start + h * Hour, tag * 10 + h % 11, 0, 100, 1));
        await store.WriteAggregateHourAsync(hour, default);

        using var query = new HistoryQueryService(store, settings);
        // 预热（JIT/SQLite 连接），避免一次性启动成本算入首个目标。
        _ = await query.QueryAsync(ids, start, start + 3_599_000, pixelWidth: 800);

        async Task<(double Ms, HistoryQueryResult Result)> Measure(long span)
        {
            var watch = Stopwatch.StartNew();
            var result = await query.QueryAsync(ids, start, start + span, pixelWidth: 800);
            watch.Stop();
            return (watch.Elapsed.TotalMilliseconds, result);
        }

        var oneHour = await Measure(3_599_000);
        var oneDay = await Measure(Day);
        var thirtyDays = await Measure(30 * Day);
        _output.WriteLine($"10 curves 1h={oneHour.Ms:0.0}ms 24h={oneDay.Ms:0.0}ms 30d={thirtyDays.Ms:0.0}ms");

        Assert.Equal(HistoryResolution.Raw, oneHour.Result.Resolution);
        Assert.Equal(HistoryResolution.FiveMinute, oneDay.Result.Resolution);
        Assert.Equal(HistoryResolution.Hour, thirtyDays.Result.Resolution);
        Assert.True(oneHour.Ms <= 1_000, $"10 曲线 1 小时查询耗时 {oneHour.Ms:0.0}ms，超过 1000ms 目标");
        Assert.True(oneDay.Ms <= 2_000, $"10 曲线 24 小时查询耗时 {oneDay.Ms:0.0}ms，超过 2000ms 目标");
        Assert.True(thirtyDays.Ms <= 5_000, $"10 曲线 30 天查询耗时 {thirtyDays.Ms:0.0}ms，超过 5000ms 目标");
        foreach (var result in new[] { oneHour.Result, oneDay.Result, thirtyDays.Result })
        {
            Assert.Equal(10, result.Series.Count);
            Assert.All(result.Series, series => Assert.True(series.Points.Count <= 1_600, $"像素宽度 800 时单曲线应 ≤1600 点，实际 {series.Points.Count}"));
        }
    }

    [Fact]
    [Trait("Category", "Performance")]
    public async Task DefaultQueryWithoutPixelWidthKeepsEachSeriesUnderFiveThousandPointsInOneHour()
    {
        using var dir = new TempDir();
        var settings = Options.Create(new ScadaSettings { HistoryRoot = dir.Path });
        var store = new HistoryStore(new HistoryDbFactory(settings), settings);
        var ids = Enumerable.Range(1, 10).ToArray();
        var start = new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        var raw = new List<HistoryValue>(60_000);
        // 10 曲线 × 6000 点（0.6s 间隔的密集原始流），默认预算 50000 → 单曲线 5000。
        for (var tag = 1; tag <= 10; tag++)
            for (var i = 0; i < 6_000; i++)
                raw.Add(new HistoryValue(tag, start + i * 600L, tag + Math.Sin(i * 0.02), TagQuality.Good));
        await store.WriteRawAsync(raw, default);

        using var query = new HistoryQueryService(store, settings);
        var result = await query.QueryAsync(ids, start, start + 3_599_400);

        Assert.True(result.Downsampled);
        Assert.Equal(10, result.Series.Count);
        Assert.Equal(50_000, result.PointLimit);
        Assert.All(result.Series, series =>
        {
            Assert.True(series.Points.Count <= 5_000, $"单曲线返回 {series.Points.Count} 点，超过 5000 点默认上限");
            Assert.Equal(start, series.Points[0].Ts);
            Assert.Equal(start + 3_599_400, series.Points[^1].Ts);
        });
    }

    [Fact]
    public async Task RawExactExportIsNotLimitedByPageDownsamplingBudget()
    {
        using var dir = new TempDir();
        var settings = Options.Create(new ScadaSettings { HistoryRoot = dir.Path });
        var store = new HistoryStore(new HistoryDbFactory(settings), settings);
        var start = new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        var raw = Enumerable.Range(0, 2_000).Select(i => new HistoryValue(1, start + i * 1000L, i, TagQuality.Good)).ToList();
        await store.WriteRawAsync(raw, default);

        using var query = new HistoryQueryService(store, settings);
        var page = await query.QueryAsync([1], start, start + 1_999_000, maxPoints: 50);
        var exported = await query.QueryRawExactResultAsync([1], start, start + 1_999_000, maxReadPoints: query.QueryMaxReadPoints);

        Assert.True(page.Downsampled);
        Assert.True(Assert.Single(page.Series).Points.Count <= 50);
        Assert.Equal(HistoryResolution.Raw, exported.Resolution);
        Assert.False(exported.Downsampled);
        Assert.Equal(2_000, Assert.Single(exported.Series).Points.Count);
        Assert.Equal(1_999, Assert.Single(exported.Series).Points[^1].Value);
        // 默认精确查询上限过小时仍受保护，避免导出无限扩张。
        using var small = new HistoryQueryService(store, Options.Create(new ScadaSettings { HistoryRoot = dir.Path, HistoryAnalysisMaxPoints = 100 }));
        await Assert.ThrowsAsync<HistoryQueryException>(() => small.QueryRawExactResultAsync([1], start, start + 1_999_000));
        var chunked = await small.QueryRawExactResultAsync([1], start, start + 1_999_000, maxReadPoints: small.QueryMaxReadPoints);
        Assert.Equal(2_000, Assert.Single(chunked.Series).Points.Count);
    }
}