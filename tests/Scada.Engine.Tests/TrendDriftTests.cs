using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data.Infrastructure;
using Scada.Engine.History;
using HistoryValue = Scada.Core.Models.HistoryValue;

namespace Scada.Engine.Tests;

public sealed class TrendDriftTests
{
    [Fact]
    public async Task SustainedThresholdRequiresTenMinutes()
    {
        var root = Path.Combine(Path.GetTempPath(), "scada-drift-boundary-" + Guid.NewGuid().ToString("N"));
        var settings = Options.Create(new ScadaSettings { HistoryRoot = root });
        var store = new HistoryStore(new HistoryDbFactory(settings));
        using var connection = TestRuntime.Open();
        var runtime = TestRuntime.Factory(connection);
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var from = now - 3_600_000L;
        var baselineFrom = from - 48 * 3_600_000L;
        var values = new List<HistoryValue>();
        var baselineIndex = 0;
        for (var ts = baselineFrom; ts < from; ts += 5 * 60_000L)
        {
            var baseline = 100 + (baselineIndex++ % 2 == 0 ? 0.1 : -0.1);
            values.Add(new HistoryValue(1, ts, baseline, TagQuality.Good));
            values.Add(new HistoryValue(2, ts, baseline, TagQuality.Good));
        }
        for (var index = 0; index < 60; index++)
        {
            var ts = from + index * 60_000L;
            values.Add(new HistoryValue(1, ts, index >= 51 ? 120 : 100, TagQuality.Good));
            values.Add(new HistoryValue(2, ts, index >= 50 ? 120 : 100, TagQuality.Good));
        }
        await store.WriteRawAsync(values, default);
        using var query = new HistoryQueryService(store);
        var service = new TrendDriftService(query, runtime);
        var report = await service.AnalyzeAsync([1, 2], from, now, 48, 1, 20, default);
        var advisory = Assert.Single(report.Advisories);
        Assert.Equal(2, advisory.TagId);
        Assert.Equal(10, advisory.Evidence["sustainedMinutes"], 3);
        try { Directory.Delete(root, true); } catch { /* temp cleanup */ }
    }

    [Fact]
    public async Task FindsSustainedDeviationAndReportsPotentialFalsePositiveProxy()
    {
        var root = Path.Combine(Path.GetTempPath(), "scada-drift-" + Guid.NewGuid().ToString("N"));
        var settings = Options.Create(new ScadaSettings { HistoryRoot = root });
        var store = new HistoryStore(new HistoryDbFactory(settings));
        using var connection = TestRuntime.Open();
        var runtime = TestRuntime.Factory(connection);
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var from = now - 24 * 3_600_000L;
        var baselineFrom = from - 48 * 3_600_000L;
        const long step = 5 * 60_000L;
        var values = new List<HistoryValue>();
        var baselineIndex = 0;
        for (var ts = baselineFrom; ts < from; ts += step)
        {
            values.Add(new HistoryValue(1, ts, 100 + (baselineIndex++ % 2 == 0 ? 0.1 : -0.1), TagQuality.Good));
            values.Add(new HistoryValue(2, ts, 50, TagQuality.Good));
        }
        var recentSteps = (now - from) / step;
        for (var index = 0; index < recentSteps; index++)
        {
            values.Add(new HistoryValue(1, from + index * step, 100 + 10 * index / (double)Math.Max(1, recentSteps - 1), TagQuality.Good));
            values.Add(new HistoryValue(2, from + index * step, 50, TagQuality.Good));
        }
        await store.WriteRawAsync(values, default);
        await using (var db = await runtime.CreateDbContextAsync())
        {
            db.AlarmEvents.Add(new AlarmEvent
            {
                TagId = 1, Level = AlarmLevel.Warning, Message = "漂移相关报警", StartTs = from + 3_600_000
            });
            await db.SaveChangesAsync();
        }

        using var query = new HistoryQueryService(store);
        var service = new TrendDriftService(query, runtime);
        var report = await service.AnalyzeAsync([1, 2], from, now, 48, 24, 20, default);
        var advisory = Assert.Single(report.Advisories);
        Assert.Equal(1, advisory.TagId);
        Assert.Equal("Observation", advisory.Level);
        Assert.True(advisory.Evidence["sustainedMinutes"] >= 10);
        var stable = report.Tags.Single(tag => tag.TagId == 2);
        Assert.Null(stable.ZScore);

        var validation = await service.ValidateAsync([1, 2], from, now, 48, 24, 20, default);
        Assert.Equal(1, validation.Advisories);
        Assert.Equal(1, validation.ConfirmedByAlarm);
        Assert.Equal(0, validation.Unconfirmed);
        Assert.Equal(0, validation.PotentialFalsePositiveRate);
        try { Directory.Delete(root, true); } catch { /* temp cleanup */ }
    }
}