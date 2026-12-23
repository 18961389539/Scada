using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data;
using Scada.Data.Infrastructure;
using Scada.Engine.Aggregation;
using Scada.Engine.History;
using Scada.Engine.Reports;
using HistoryValue = Scada.Core.Models.HistoryValue;

namespace Scada.Engine.Tests;

public sealed class HistoryTrendReplayTests
{
    private static readonly long T0 = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
    private const long Min = 60_000;
    private const long Hour = 3_600_000;

    [Fact]
    public void ConstantSwitchUsesArchiveSemanticsWithDisconnectAndHoldEvidence()
    {
        var from = T0;
        var to = T0 + Hour;
        var series = new HistorySeries
        {
            TagId = 1,
            Points =
            [
                new HistoryPoint(T0, 1, TagQuality.Good),
                new HistoryPoint(T0 + 55 * Min, 1, TagQuality.Good)
            ]
        };
        var archive = new Dictionary<int, HistoryArchiveSemantics>
        {
            [1] = new(1, ArchiveMode.OnChange, TagDataType.Bool, 0, 7)
        };
        var offline = new[] { new HistoryOfflineWindow(7, T0 + 20 * Min, T0 + 35 * Min, "设备离线：D1：通信中断") };
        var loss = new[] { new HistoryGap(null, T0 + 40 * Min, T0 + 45 * Min, HistoryGapKind.Rejected, "历史队列拒收") };

        var result = HistoryGapFinder.Analyze([series], from, to, HistoryResolution.Raw, loss, archive, offline);

        var disconnected = Assert.Single(result.Gaps, x => x.Kind == HistoryGapKind.DeviceOffline);
        Assert.Equal((T0 + 20 * Min, T0 + 35 * Min), (disconnected.From, disconnected.To));
        Assert.DoesNotContain(result.Gaps, x => x.TagId == 1 && x.Kind == HistoryGapKind.Missing);
        Assert.Contains(result.Gaps, x => x.Kind == HistoryGapKind.Rejected);

        // 保持证据覆盖恒定期，但必须扣除失联区间与拒收窗口。
        Assert.Contains(result.Holds, h => h.TagId == 1 && h.From == T0 && h.To == T0 + 20 * Min && h.Value == 1 && h.SampleTs == T0);
        Assert.Contains(result.Holds, h => h.TagId == 1 && h.From == T0 + 35 * Min && h.To == T0 + 40 * Min);
        Assert.Contains(result.Holds, h => h.TagId == 1 && h.From == T0 + 45 * Min && h.To == T0 + 55 * Min);
        Assert.Contains(result.Holds, h => h.TagId == 1 && h.From == T0 + 55 * Min && h.To == to);
        Assert.DoesNotContain(result.Holds, h => h.TagId == 1 && h.From < T0 + 20 * Min && h.To > T0 + 20 * Min);
    }

    [Fact]
    public void ConstantSwitchWithoutNewSamplesUsesPriorSampleAsHoldEvidence()
    {
        var archive = new Dictionary<int, HistoryArchiveSemantics>
        {
            [1] = new(1, ArchiveMode.OnChange, TagDataType.Bool, 0, 7, null,
                new HistoryPoint(T0 - 2 * Hour, 1, TagQuality.Good))
        };
        var offline = new[] { new HistoryOfflineWindow(7, T0 + 20 * Min, T0 + 35 * Min) };
        var result = HistoryGapFinder.Analyze([new HistorySeries { TagId = 1 }], T0, T0 + Hour, HistoryResolution.Raw, null, archive, offline);

        Assert.DoesNotContain(result.Gaps, g => g.TagId == 1 && g.Kind == HistoryGapKind.Missing);
        Assert.Contains(result.Gaps, g => g.TagId == 1 && g.Kind == HistoryGapKind.DeviceOffline);
        Assert.Equal(2, result.Holds.Count(h => h.TagId == 1));
        Assert.Equal((T0, T0 + 20 * Min), (result.Holds[0].From, result.Holds[0].To));
        Assert.Equal((T0 + 35 * Min, T0 + Hour), (result.Holds[1].From, result.Holds[1].To));
        var analysis = Assert.Single(HistoryAnalysis.Analyze([new HistorySeries { TagId = 1 }], T0, T0 + Hour,
            gaps: result.Gaps, holds: result.Holds));
        Assert.Equal(75, analysis.Coverage);
        Assert.Equal(1, analysis.TimeWeightedAvg);
        Assert.Equal(0, analysis.Samples);
    }

    [Fact]
    public void PeriodicArchiveUsesConfiguredPeriodForMissingHoles()
    {
        var series = new HistorySeries
        {
            TagId = 2,
            Points =
            [
                new HistoryPoint(T0, 1, TagQuality.Good),
                new HistoryPoint(T0 + Min, 2, TagQuality.Good),
                new HistoryPoint(T0 + 5 * Min, 3, TagQuality.Good)
            ]
        };
        var archive = new Dictionary<int, HistoryArchiveSemantics>
        {
            [2] = new(2, ArchiveMode.Periodic, TagDataType.Float, 60, null)
        };

        var result = HistoryGapFinder.Analyze([series], T0, T0 + 6 * Min, HistoryResolution.Raw, null, archive);

        Assert.Contains(result.Gaps, g => g.TagId == 2 && g.Kind == HistoryGapKind.Missing && g.From == T0 + Min && g.To == T0 + 5 * Min);
        Assert.Empty(result.Holds);
    }

    [Fact]
    public void AnalysisSubtractsDisconnectedTimeAndKeepsSpikeExtreme()
    {
        var constant = new HistorySeries { TagId = 1, Points = [new HistoryPoint(T0, 1, TagQuality.Good)] };
        var gaps = new[] { new HistoryGap(1, T0 + 20 * Min, T0 + 35 * Min, HistoryGapKind.Disconnected, "设备失联") };
        var constantResult = Assert.Single(HistoryAnalysis.Analyze([constant], T0, T0 + Hour, gaps: gaps));
        Assert.Equal(75, constantResult.Coverage);
        Assert.Equal(Hour - 15 * Min, constantResult.GoodMs);
        Assert.Equal(1, constantResult.TimeWeightedAvg);
        Assert.Equal(1, constantResult.Min);
        Assert.Equal(1, constantResult.Max);

        var points = new List<HistoryPoint>();
        for (var i = 0; i < 360; i++)
            points.Add(new HistoryPoint(T0 + i * 10_000L, i == 240 ? 999 : 20, TagQuality.Good));
        var analog = Assert.Single(HistoryAnalysis.Analyze([new HistorySeries { TagId = 2, Points = points }], T0, T0 + Hour));
        Assert.Equal(999, analog.Max);
        Assert.Equal(20, analog.Min);
        Assert.Equal(100, analog.Coverage);
    }

    [Fact]
    public async Task DownsamplerKeepsShortSpikeAndBadQualityPoints()
    {
        var points = new List<HistoryPoint>();
        for (var i = 0; i < 1000; i++)
            points.Add(new HistoryPoint(T0 + i * 1000L, 10, i == 700 ? TagQuality.Bad : TagQuality.Good));
        points[500] = new HistoryPoint(T0 + 500_000L, 999, TagQuality.Good);
        var (series, downsampled) = HistoryDownsampler.Apply([new HistorySeries { TagId = 3, Points = points }], maxPoints: 20);
        Assert.True(downsampled);
        var kept = series.Single().Points;
        Assert.Contains(kept, p => p.Ts == T0 + 500_000L && p.Value == 999);
        Assert.Contains(kept, p => p.Ts == T0 + 700_000L && p.Quality == TagQuality.Bad);

        var values = Enumerable.Range(0, 600)
            .Select(i => new HistoryValue(4, T0 + i * 1000L, i == 333 ? 500 : 1,
                i == 400 ? TagQuality.Bad : TagQuality.Good)).ToList();
        var (streamed, streamedDownsampled) = await HistoryDownsampler.ApplyStreamingAsync(Stream(values), [4], T0, T0 + 600_000L, maxPoints: 12);
        Assert.True(streamedDownsampled);
        var streamedKept = streamed.Single().Points;
        Assert.Contains(streamedKept, p => p.Value == 500);
        Assert.Contains(streamedKept, p => p.Quality == TagQuality.Bad);
    }

    private static async IAsyncEnumerable<HistoryValue> Stream(IReadOnlyList<HistoryValue> values)
    {
        foreach (var value in values) { await Task.Yield(); yield return value; }
    }

    [Fact]
    public async Task ReplayOneHourOfConstantSwitchDisconnectAndSpikeThenReconcile()
    {
        using var dir = new TempDir();
        var settings = new ScadaSettings
        {
            HistoryRoot = dir.Path,
            AggregationEnabled = true,
            ShiftTimeZone = "Asia/Shanghai",
            ConfigDbPath = Path.Combine(dir.Path, "config.db"),
            RuntimeDbPath = Path.Combine(dir.Path, "runtime.db")
        };
        var options = Options.Create(settings);
        var store = new HistoryStore(new HistoryDbFactory(options), options);

        // 一小时恒定开关量（只存变化）：采样在 00:00 与 00:55，中间 00:20~00:35 设备失联。
        // 一小时模拟量：每 10 秒一个点，00:40 有单点短尖峰 999，00:50 有坏质量点。
        var raw = new List<HistoryValue>
        {
            new(1, T0, 1, TagQuality.Good),
            new(1, T0 + 55 * Min, 1, TagQuality.Good)
        };
        for (var i = 0; i < 360; i++)
        {
            var ts = T0 + i * 10_000L;
            var value = i == 240 ? 999 : 20;
            raw.Add(new HistoryValue(2, ts, value, i == 300 ? TagQuality.Bad : TagQuality.Good));
        }
        await store.WriteRawAsync(raw, default);
        // 下一个小时的边界样本：对账时不得被算进前一个小时。
        await store.WriteRawAsync([new HistoryValue(2, T0 + Hour, 5, TagQuality.Good)], default);

        using var configConnection = new SqliteConnection("Data Source=:memory:");
        await configConnection.OpenAsync();
        var configFactory = new ConfigFactory(configConnection);
        await using (var db = await configFactory.CreateDbContextAsync())
        {
            await db.Database.EnsureCreatedAsync();
            db.Devices.AddRange(new Device { Id = 1, Name = "D1" }, new Device { Id = 2, Name = "D2" });
            db.Tags.AddRange(
                new Tag { Id = 1, DeviceId = 1, Name = "运行", ArchiveMode = ArchiveMode.OnChange, DataType = TagDataType.Bool },
                new Tag { Id = 2, DeviceId = 2, Name = "压力", ArchiveMode = ArchiveMode.Periodic, DataType = TagDataType.Float, ArchivePeriodSec = 10 });
            await db.SaveChangesAsync();
        }
        await using var runtimeConnection = TestRuntime.Open();
        var runtimeFactory = RuntimeFactoryFor(runtimeConnection);
        await using (var db = await runtimeFactory.CreateDbContextAsync())
        {
            await db.Database.EnsureCreatedAsync();
            db.AlarmEvents.Add(new AlarmEvent
            {
                DeviceId = 1, TagId = null, Level = AlarmLevel.Warning, Category = AlarmCategory.Diagnostic,
                Message = "设备离线：D1：通信中断", StartTs = T0 + 20 * Min, EndTs = T0 + 35 * Min
            });
            await db.SaveChangesAsync();
        }

        using var query = new HistoryQueryService(store, options, null, configFactory, runtimeFactory);
        var rawResult = await query.QueryRawExactResultAsync([1, 2], T0, T0 + Hour);

        var switchSeries = Assert.Single(rawResult.Series, s => s.TagId == 1);
        Assert.Equal(2, switchSeries.Points.Count);
        var disconnected = Assert.Single(rawResult.Gaps!, g => g.TagId == 1 && g.Kind == HistoryGapKind.DeviceOffline);
        Assert.Equal((T0 + 20 * Min, T0 + 35 * Min), (disconnected.From, disconnected.To));
        Assert.DoesNotContain(rawResult.Gaps!, g => g.TagId == 1 && g.Kind == HistoryGapKind.Missing);
        Assert.Contains(rawResult.Holds!, h => h.TagId == 1 && h.From == T0 && h.To == T0 + 20 * Min);
        Assert.Contains(rawResult.Holds!, h => h.TagId == 1 && h.From == T0 + 35 * Min && h.To == T0 + 55 * Min);
        Assert.DoesNotContain(rawResult.Holds!, h => h.TagId == 1 && h.From < T0 + 20 * Min && h.To > T0 + 20 * Min);
        Assert.DoesNotContain(rawResult.Holds!, h => h.TagId == 1 && h.From < T0 + 35 * Min && h.To > T0 + 35 * Min);

        var analogSeries = Assert.Single(rawResult.Series, s => s.TagId == 2);
        Assert.Contains(analogSeries.Points, p => p.Ts == T0 + 40 * Min && p.Value == 999);

        var analysis = HistoryAnalysis.Analyze(rawResult.Series, T0, T0 + Hour, gaps: rawResult.Gaps)
            .ToDictionary(x => x.TagId);
        Assert.Equal(75, analysis[1].Coverage);
        Assert.Equal(Hour - 15 * Min, analysis[1].GoodMs);
        Assert.Equal(999, analysis[2].Max);
        Assert.Equal(20, analysis[2].Min);
        Assert.True(analysis[2].Coverage < 100 && analysis[2].Coverage > 99);

        using var aggregation = new AggregationService(store, options, NullLogger<AggregationService>.Instance, store);
        Assert.True(await aggregation.RunOnceAsync(DateTimeOffset.FromUnixTimeMilliseconds(T0 + 2 * Hour), default) > 0);

        var reconcile = await query.ReconcileHourlyAsync([1, 2], T0, T0 + Hour);
        Assert.Equal(2, reconcile.Checked);
        Assert.True(reconcile.Mismatches == 0, string.Join(" | ", reconcile.Buckets.Where(b => !b.Matched).Select(b => $"tag {b.TagId}@{b.From}: {b.Issue}")));
        Assert.All(reconcile.Buckets, b => Assert.True(b.Matched, b.Issue));
        var analogBucket = Assert.Single(reconcile.Buckets, b => b.TagId == 2 && b.From == T0);
        Assert.Equal(359, analogBucket.RawCount);
        Assert.Equal(1, analogBucket.RawBadCount);
        Assert.Equal(359, analogBucket.AggregateCount);

        // 趋势读取统一为闭区间 [from, to]：要只取 T0 这一个小时桶，右端点取 T0+Hour-1，不把下一个小时的桶算进本小时。
        var hourly = await store.QueryAggregatePointsAsync([2], T0, T0 + Hour - 1, HistoryResolution.Hour, default);
        Assert.Single(hourly);
        Assert.Equal(T0, hourly[0].Ts);

        // 聚合更新时间已随聚合写入记录。
        var updatedTs = await store.GetAggregateUpdatedTsAsync([1, 2], T0, T0 + Hour, HistoryResolution.Hour, default);
        Assert.NotNull(updatedTs);
        Assert.True(updatedTs > 0);
    }

    [Fact]
    public async Task HourlyReportShowsEffectiveCoverageAndAggregateUpdatedTime()
    {
        var hourly = new List<AggregatePoint>
        {
            new(2, T0, 12, 10, 14, 9, SimulatedCount: 0, BadCount: 1),
            new(2, T0 + Hour, 0, 0, 0, 0, SimulatedCount: 5, BadCount: 5)
        };
        var store = new ReportStore(hourly, aggregateUpdatedTs: 1_770_000_000_000L);
        await using var configConnection = new SqliteConnection("Data Source=:memory:");
        await configConnection.OpenAsync();
        var factory = new ConfigFactory(configConnection);
        await using (var db = await factory.CreateDbContextAsync()) await db.Database.EnsureCreatedAsync();
        await using var runtimeConnection = TestRuntime.Open();
        var runtime = RuntimeFactoryFor(runtimeConnection);
        await using (var runtimeDb = await runtime.CreateDbContextAsync()) await runtimeDb.Database.EnsureCreatedAsync();
        var builder = new ReportBuilder(new ReportService(store), factory,
            new AccessModelProvider(_ => Task.FromResult(Scada.Core.Security.AccessModel.Build([], [], [], [], [], 0))), runtime);
        var columns = new ReportColumn[] { new() { Key = "avg", Title = "功率均值", Kind = ReportColumnKind.TagAvg, TagId = 2, Decimals = 2 } };
        var template = new ReportTemplate
        {
            Name = "跨班报表", Period = ReportPeriod.Day,
            ColumnsJson = JsonSerializer.Serialize(columns, ReportTemplates.Json)
        };

        var table = await builder.BuildAsync(template, "2026-01-01", T0, T0 + 24 * Hour, TimeZoneInfo.Utc, default);

        Assert.Equal(1_770_000_000_000L, table.AggregateUpdatedTs);
        Assert.NotNull(table.Coverage);
        Assert.Equal(1, table.Coverage!.CoveredHours);
        Assert.Equal(24, table.Coverage.ExpectedHours);
        // 第一小时 9 好 /(9+1 坏)=0.9 有效，其余小时无效 → 有效小时 0.9。
        Assert.Equal(0.9, table.Coverage.EffectiveHours!.Value, 3);
        Assert.Equal(0.9 / 24, table.Coverage.EffectiveRatio!.Value, 4);
        var column = Assert.Single(table.Coverage.Columns);
        Assert.Equal(0.9, column.EffectiveHours!.Value, 3);
        Assert.Equal(0.9 / 24, column.EffectiveRatio!.Value, 4);
    }

    private static IDbContextFactory<RuntimeDbContext> RuntimeFactoryFor(SqliteConnection connection) =>
        new SimpleRuntimeFactory(new DbContextOptionsBuilder<RuntimeDbContext>().UseSqlite(connection).Options);

    private sealed class SimpleRuntimeFactory(DbContextOptions<RuntimeDbContext> options) : IDbContextFactory<RuntimeDbContext>
    {
        public RuntimeDbContext CreateDbContext() => new(options);
        public Task<RuntimeDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
    }

    private sealed class ConfigFactory(SqliteConnection connection) : IDbContextFactory<ConfigDbContext>
    {
        public ConfigDbContext CreateDbContext() => new(new DbContextOptionsBuilder<ConfigDbContext>().UseSqlite(connection).Options);
        public Task<ConfigDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
    }

    private sealed class ReportStore(IReadOnlyList<AggregatePoint> hourly, long? aggregateUpdatedTs) : IHistoryStore
    {
        public Task<IReadOnlyList<AggregatePoint>> QueryHourAggregatePointsAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<AggregatePoint>>(hourly.Where(p => tagIds.Contains(p.TagId) && p.Ts >= from && p.Ts < to).ToList());
        public Task<long?> GetAggregateUpdatedTsAsync(IReadOnlyCollection<int> tagIds, long from, long to, HistoryResolution resolution, CancellationToken ct) =>
            Task.FromResult(aggregateUpdatedTs);
        public Task<IReadOnlyList<AggregatePoint>> QueryAggregatePointsAsync(IReadOnlyCollection<int> tagIds, long from, long to, HistoryResolution resolution, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<AggregatePoint>>([]);
        public Task WriteRawAsync(IReadOnlyCollection<HistoryValue> values, CancellationToken ct) => Task.CompletedTask;
        public Task<IReadOnlyList<HistorySeries>> QueryRawAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<HistorySeries>>([]);
        public Task WriteAggregate5MinAsync(IReadOnlyCollection<AggregateValue> values, CancellationToken ct) => Task.CompletedTask;
        public Task WriteAggregateHourAsync(IReadOnlyCollection<AggregateValue> values, CancellationToken ct) => Task.CompletedTask;
        public Task<IReadOnlyList<HistorySeries>> QueryAggregate5MinAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<HistorySeries>>([]);
        public Task<IReadOnlyList<HistorySeries>> QueryAggregateHourAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<HistorySeries>>([]);
        public Task<IReadOnlyList<AggregateValue>> QueryRawAggregatesAsync(long from, long to, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<AggregateValue>>([]);
        public Task<IReadOnlyList<AggregateValue>> Query5MinAggregatesAsync(long from, long to, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<AggregateValue>>([]);
    }
}
