using Microsoft.Extensions.Options;
using Scada.Core.Options;
using Scada.Data.Infrastructure;
using Scada.Engine.History;
using HistoryValue = Scada.Core.Models.HistoryValue;

namespace Scada.Engine.Tests;

public sealed class HistoryDualWriteComparerTests
{
    private static HistoryStore CreateStore(TempDir dir)
    {
        var settings = Options.Create(new ScadaSettings { HistoryRoot = dir.Path, ShiftTimeZone = "UTC", AggregationEnabled = false });
        return new HistoryStore(new HistoryDbFactory(settings), settings);
    }

    [Fact]
    public async Task SameDatasetWrittenToTwoBackendsComparesEqualAcrossAllApis()
    {
        using var dirA = new TempDir();
        using var dirB = new TempDir();
        var expected = CreateStore(dirA);
        var actual = CreateStore(dirB);
        var data = HistoryDualWriteComparer.CreateDataset(tags: 3, samplesPerTag: 12);
        // 默认起点在月末 23:50，12 个 60s 采样应跨入次月，覆盖月分区/月库边界。
        var novFirst = new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        Assert.True(data.BaseTs < novFirst && data.ToTs > novFirst);

        await HistoryDualWriteComparer.SeedAsync(expected, data, batchSize: 10);
        await HistoryDualWriteComparer.SeedAsync(actual, data, batchSize: 10);
        var report = await HistoryDualWriteComparer.CompareAsync(expected, actual, data, default);

        Assert.True(report.Ok, string.Join("；", report.Checks.Where(c => !c.Ok).Select(c => $"{c.Name}: {c.Detail}")));
        Assert.Equal(0, report.MismatchCount);
        Assert.Equal(16, report.Checks.Count);
        Assert.True(report.RowsCompared > 0);
        var raw = report.Checks.Single(c => c.Name == "raw.query");
        Assert.True(raw.Ok && raw.ExpectedCount > 0);
        Assert.Equal(raw.ExpectedDigest, raw.ActualDigest);
        Assert.Contains(report.Checks, c => c.Name == "lastBefore.end" && c.Ok && c.ExpectedCount == 3);
        Assert.Contains(report.Checks, c => c.Name == "aggregateSource.raw" && c.Ok && c.ExpectedCount > 0);
        Assert.Contains(report.Checks, c => c.Name == "agg5.stream" && c.Ok);
    }

    [Fact]
    public async Task DivergentRowIsDetectedWithCheckNameAndDetail()
    {
        using var dirA = new TempDir();
        using var dirB = new TempDir();
        var expected = CreateStore(dirA);
        var actual = CreateStore(dirB);
        var data = HistoryDualWriteComparer.CreateDataset(tags: 3, samplesPerTag: 8);
        await HistoryDualWriteComparer.SeedAsync(expected, data, batchSize: 100);
        await HistoryDualWriteComparer.SeedAsync(actual, data, batchSize: 100);
        // 在比较窗口内给 actual 额外写一条数据，模拟 PostgreSQL 多写/重复。
        await actual.WriteRawAsync([new HistoryValue(1, data.BaseTs + 5_000L, 123.456, Scada.Core.Enums.TagQuality.Good)], default);

        var report = await HistoryDualWriteComparer.CompareAsync(expected, actual, data, default);
        Assert.False(report.Ok);
        Assert.True(report.MismatchCount >= 1);
        var raw = report.Checks.Single(c => c.Name == "raw.query");
        Assert.False(raw.Ok);
        Assert.Contains("不一致", raw.Detail);
        Assert.NotEqual(raw.ExpectedDigest, raw.ActualDigest);
    }

    [Fact]
    public void DatasetGenerationIsDeterministicAndCoversQualityTextSimulatedAndDuplicates()
    {
        var a = HistoryDualWriteComparer.CreateDataset(tags: 4, samplesPerTag: 20);
        var b = HistoryDualWriteComparer.CreateDataset(tags: 4, samplesPerTag: 20);
        Assert.Equal(a.RawRows, b.RawRows);
        Assert.Equal(a.AggregateRows, b.AggregateRows);
        Assert.Equal(a.FromTs, b.FromTs);
        Assert.Equal(a.ToTs, b.ToTs);
        var all = a.RawBatches.SelectMany(x => x).ToList();
        Assert.Contains(all, v => v.Simulated);
        Assert.Contains(all, v => v.Text is not null);
        Assert.Contains(all, v => v.Quality == Scada.Core.Enums.TagQuality.Uncertain);
        Assert.Contains(all, v => v.Quality == Scada.Core.Enums.TagQuality.Bad);
        Assert.Contains(all, v => v.Quality == Scada.Core.Enums.TagQuality.CommFailure);
        Assert.True(a.IdempotentRows.Count > 0);
        Assert.Contains(a.Agg5MinBatches.SelectMany(x => x), v => v.Count == 0 && v.SimulatedCount > 0);
        Assert.Contains(a.AggHourBatches.SelectMany(x => x), v => v.Count == 0 && v.BadCount > 0);
    }
}
