using Microsoft.Extensions.Options;
using Scada.Core.Enums;
using Scada.Core.Options;
using Scada.Data.Infrastructure;
using Scada.Engine.History;
// Scada.Data 与 Scada.Core.Models 都定义了同名的 HistoryValue，这里明确用领域模型那个。
using HistoryValue = Scada.Core.Models.HistoryValue;

namespace Scada.Engine.Tests;

// 历史写入从"每点一次 INSERT"改成分块多值 INSERT 后，落盘语义必须完全不变：
// 一个点都不能少，同一 (TagId, Ts) 仍然只保留最差质量，重放不能把坏点洗成好点。
public sealed class HistoryBatchWriteTests
{
    [Fact]
    public async Task BatchedInsertKeepsEveryPointAcrossChunkBoundary()
    {
        using var dir = new TempDir();
        var store = NewStore(dir);
        var start = new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        // 450 个点跨过 200 行的分块边界，最后一块不足 200。
        var values = Enumerable.Range(0, 450)
            .Select(index => new HistoryValue(7, start + index * 1000L, index, TagQuality.Good))
            .ToArray();

        await store.WriteRawAsync(values, default);

        var series = Assert.Single(await store.QueryRawAsync([7], start, start + 450_000, default));
        Assert.Equal(450, series.Points.Count);
        Assert.Equal(0d, series.Points[0].Value);
        Assert.Equal(449d, series.Points[^1].Value);
    }

    [Fact]
    public async Task WorseQualityOverwritesBetterButNotTheOtherWayAround()
    {
        using var dir = new TempDir();
        var store = NewStore(dir);
        var start = new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();

        // 先好后坏：坏质量覆盖。
        await store.WriteRawAsync([new HistoryValue(1, start, 10, TagQuality.Good)], default);
        await store.WriteRawAsync([new HistoryValue(1, start, 11, TagQuality.CommFailure)], default);
        // 先坏后好：好质量不能把坏点洗白。
        await store.WriteRawAsync([new HistoryValue(2, start, 20, TagQuality.CommFailure)], default);
        await store.WriteRawAsync([new HistoryValue(2, start, 21, TagQuality.Good)], default);

        var series = await store.QueryRawAsync([1, 2], start, start, default);
        var first = Assert.Single(series, x => x.TagId == 1).Points;
        var second = Assert.Single(series, x => x.TagId == 2).Points;
        Assert.Equal(TagQuality.CommFailure, Assert.Single(first).Quality);
        Assert.Equal(11d, first[0].Value);
        Assert.Equal(TagQuality.CommFailure, Assert.Single(second).Quality);
        Assert.Equal(20d, second[0].Value);
    }

    [Fact]
    public async Task SameBatchKeepsTheLastSampleForOneTimestamp()
    {
        using var dir = new TempDir();
        var store = NewStore(dir);
        var start = new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();

        // 批内后到的样本留下。更差质量覆盖先落盘的点，是下一次写入的 ON CONFLICT，不是这次去重。
        await store.WriteRawAsync([
            new HistoryValue(1, start, 11, TagQuality.Bad),
            new HistoryValue(1, start, 10, TagQuality.Good),
            new HistoryValue(1, start + 1000, 12, TagQuality.Good)
        ], default);

        var series = Assert.Single(await store.QueryRawAsync([1], start, start + 1000, default));
        Assert.Equal(2, series.Points.Count);
        Assert.Equal(10d, series.Points[0].Value);
        Assert.Equal(TagQuality.Good, series.Points[0].Quality);
        Assert.Equal(12d, series.Points[1].Value);
    }

    [Fact]
    public async Task OneBatchSpanningTwoMonthsWritesBoth()
    {
        using var dir = new TempDir();
        var store = NewStore(dir);
        var january = new DateTimeOffset(2026, 1, 31, 12, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        var february = new DateTimeOffset(2026, 2, 1, 12, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        await store.WriteRawAsync([
            new HistoryValue(3, january, 1, TagQuality.Good),
            new HistoryValue(3, february, 2, TagQuality.Good)
        ], default);

        var series = Assert.Single(await store.QueryRawAsync([3], january, february, default));
        Assert.Equal([1d, 2d], series.Points.Select(point => point.Value).ToArray());
    }

    private static HistoryStore NewStore(TempDir dir) =>
        new(new HistoryDbFactory(Options.Create(new ScadaSettings { HistoryRoot = dir.Path })));
}
