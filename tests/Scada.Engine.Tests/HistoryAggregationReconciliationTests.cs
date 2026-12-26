using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data.Infrastructure;
using Scada.Engine.Aggregation;
using Scada.Engine.History;
using HistoryValue = Scada.Core.Models.HistoryValue;

namespace Scada.Engine.Tests;

/// <summary>
/// P1-23 历史聚合对账：从同一批原始点独立计算 5 分钟/小时窗口期望值，
/// 校验后台增量聚合与显式重建两条路径的非重复计数、坏质量、仿真与文本排除语义。
/// </summary>
public sealed class HistoryAggregationReconciliationTests
{
    private const int FiveMinutes = 300_000;
    private const int Hour = 3_600_000;
    private static readonly DateTimeOffset Start = new(2026, 11, 15, 8, 0, 0, TimeSpan.Zero);
    private static long Ts(DateTimeOffset value) => value.ToUnixTimeMilliseconds();

    [Fact]
    public async Task RawSamplesReconcileToFiveMinuteAndHourSummariesAndRebuildProducesSameResult()
    {
        using var dir = new TempDir();
        var settings = new ScadaSettings
        {
            HistoryRoot = dir.Path,
            ShiftTimeZone = "UTC",
            AggregationEnabled = true
        };
        var options = Options.Create(settings);
        var factory = new HistoryDbFactory(options);
        var store = new HistoryStore(factory);

        var raw = new HistoryValue[]
        {
            // tag 1 / 08:00 窗口：2 个 Good、1 个 Bad、1 个 Uncertain、1 个仿真 Good、1 个文本点。
            new(1, Ts(Start.AddSeconds(1)), 10, TagQuality.Good),
            new(1, Ts(Start.AddSeconds(2)), 20, TagQuality.Good),
            new(1, Ts(Start.AddSeconds(3)), 30, TagQuality.Uncertain),
            new(1, Ts(Start.AddSeconds(4)), 100, TagQuality.Good, Simulated: true),
            new(1, Ts(Start.AddSeconds(5)), 999, TagQuality.Bad),
            new(1, Ts(Start.AddSeconds(6)), 0, TagQuality.Good, Text: "LOT-A"),
            // [08:00,08:05) 右开：边界上的 40 归入下一个窗口。
            new(1, Ts(Start.AddMinutes(5)), 40, TagQuality.Good),
            new(1, Ts(Start.AddMinutes(5).AddSeconds(1)), 50, TagQuality.Good),
            // 仅仿真窗口必须保留 SimulatedCount，但 Count=0 且不产生数值趋势点。
            new(1, Ts(Start.AddMinutes(10).AddSeconds(1)), 77, TagQuality.Good, Simulated: true),
            // 纯坏质量窗口不产生聚合行；坏质量不能把窗口“洗成”有效值。
            new(1, Ts(Start.AddMinutes(15).AddSeconds(1)), 80, TagQuality.Bad),
            // tag 2 独立对账，避免跨测点相加掩盖错误。
            new(2, Ts(Start.AddSeconds(1)), 5, TagQuality.Good),
            new(2, Ts(Start.AddSeconds(2)), 15, TagQuality.Good),
            new(2, Ts(Start.AddMinutes(5).AddSeconds(1)), 25, TagQuality.Good)
        };
        await store.WriteRawAsync(raw, default);

        using var service = new AggregationService(store, options, NullLogger<AggregationService>.Instance, store);
        var processed = await service.RunOnceAsync(Start.AddHours(2), default);
        Assert.True(processed > 0);

        var expectedFive = new[]
        {
            new AggregatePoint(1, Ts(Start), 15, 10, 20, 2, SimulatedCount: 1, BadCount: 2),
            new AggregatePoint(1, Ts(Start.AddMinutes(5)), 45, 40, 50, 2),
            new AggregatePoint(1, Ts(Start.AddMinutes(10)), 0, 0, 0, 0, SimulatedCount: 1),
            new AggregatePoint(2, Ts(Start), 10, 5, 15, 2),
            new AggregatePoint(2, Ts(Start.AddMinutes(5)), 25, 25, 25, 1)
        };
        var expectedHours = new[]
        {
            new AggregatePoint(1, Ts(Start), 30, 10, 50, 4, SimulatedCount: 2, BadCount: 2),
            new AggregatePoint(2, Ts(Start), 15, 5, 25, 3)
        };

        await AssertReconciledAsync(factory, store, expectedFive, expectedHours);
        Assert.Equal(0, await service.RunOnceAsync(Start.AddHours(2), default));
        await AssertReconciledAsync(factory, store, expectedFive, expectedHours);

        // 显式重建走另一条聚合路径，结果必须与后台待办聚合完全相同，重复运行也不能增加计数。
        var rebuilt = await service.RebuildAsync(Ts(Start), Ts(Start.AddMinutes(10)), default);
        Assert.Equal((2, 1), rebuilt);
        await AssertReconciledAsync(factory, store, expectedFive, expectedHours);

        // 只有 Count>0 的窗口进入趋势流；仅仿真占位窗口仍是 Simulated gap 的输入。
        var trendFive = await CollectAsync(store.ReadAsync([1, 2], Ts(Start), Ts(Start.AddMinutes(20)), HistoryResolution.FiveMinute, default));
        Assert.Equal(4, trendFive.Count);
        Assert.DoesNotContain(trendFive, point => point.TagId == 1 && point.Ts == Ts(Start.AddMinutes(10)));
        var onlySimulated = await store.QueryAggregatePointsAsync(
            [1], Ts(Start.AddMinutes(10)), Ts(Start.AddMinutes(10)), HistoryResolution.FiveMinute, default);
        Assert.Equal(1, Assert.Single(onlySimulated).SimulatedCount);
        Assert.Equal(0, Assert.Single(onlySimulated).Count);
    }

    private static async Task AssertReconciledAsync(
        HistoryDbFactory factory, HistoryStore store, IReadOnlyList<AggregatePoint> expectedFive, IReadOnlyList<AggregatePoint> expectedHours)
    {
        var five = await store.QueryAggregatePointsAsync(
            [1, 2], Ts(Start), Ts(Start.AddMinutes(20)), HistoryResolution.FiveMinute, default);
        AssertPoints(expectedFive, five);

        var hours = await store.QueryAggregatePointsAsync(
            [1, 2], Ts(Start), Ts(Start), HistoryResolution.Hour, default);
        AssertPoints(expectedHours, hours);

        // 通过聚合表直接核对，防止查询层做二次补偿掩盖写入错误。
        await using var aggregate = await factory.CreateAggregateAsync(Start.Year, default);
        Assert.Equal(expectedFive.Count, await aggregate.Agg5Min.CountAsync());
        Assert.Equal(expectedHours.Count, await aggregate.AggHour.CountAsync());
        Assert.Equal(expectedFive.Sum(x => x.Count), await aggregate.Agg5Min.SumAsync(x => x.Count));
        Assert.Equal(expectedHours.Sum(x => x.Count), await aggregate.AggHour.SumAsync(x => x.Count));
        Assert.Equal(expectedFive.Sum(x => x.SimulatedCount), await aggregate.Agg5Min.SumAsync(x => x.SimulatedCount));
        Assert.Equal(expectedHours.Sum(x => x.SimulatedCount), await aggregate.AggHour.SumAsync(x => x.SimulatedCount));
        Assert.Equal(expectedFive.Sum(x => x.BadCount), await aggregate.Agg5Min.SumAsync(x => x.BadCount));
        Assert.Equal(expectedHours.Sum(x => x.BadCount), await aggregate.AggHour.SumAsync(x => x.BadCount));
    }

    private static void AssertPoints(IReadOnlyList<AggregatePoint> expected, IReadOnlyList<AggregatePoint> actual)
    {
        Assert.Equal(expected.Count, actual.Count);
        for (var i = 0; i < expected.Count; i++)
        {
            var e = expected[i];
            var a = actual[i];
            Assert.Equal(e.TagId, a.TagId);
            Assert.Equal(e.Ts, a.Ts);
            Assert.Equal(e.Avg, a.Avg, 10);
            Assert.Equal(e.Min, a.Min, 10);
            Assert.Equal(e.Max, a.Max, 10);
            Assert.Equal(e.Count, a.Count);
            Assert.Equal(e.SimulatedCount, a.SimulatedCount);
            Assert.Equal(e.BadCount, a.BadCount);
        }
    }

    private static async Task<List<HistoryValue>> CollectAsync(IAsyncEnumerable<HistoryValue> values)
    {
        var result = new List<HistoryValue>();
        await foreach (var value in values) result.Add(value);
        return result;
    }
}
