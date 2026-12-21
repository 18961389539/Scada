using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scada.Core.Calculations;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data;
using Scada.Engine.Calculations;
using Scada.Engine.Realtime;
using HistoryValue = Scada.Core.Models.HistoryValue;

namespace Scada.Engine.Tests;

public sealed class CalculationInsightTests
{
    private static readonly long T0 = new DateTimeOffset(2026, 1, 1, 20, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
    private const long Minute = 60_000;
    private const long Hour = 3_600_000;

    // 验收：三级计算链插入过期输入后，最终值不能继续显示为正常，并能在解释里追溯到异常输入。
    [Fact]
    public async Task ThreeLevelChainWithExpiredInputNeverStaysGoodAndExplanationRetainsFormulaAndInputs()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
        var factory = new ConfigFactory(connection);
        await using (var db = factory.CreateDbContext())
        {
            await db.Database.MigrateAsync();
            db.Devices.Add(new Device { Id = 7, Name = "plc", Enabled = true });
            await db.SaveChangesAsync();
            db.Tags.Add(new Tag { Id = 1, DeviceId = 7, Name = "pressure", Unit = "kPa" });
            await db.SaveChangesAsync();
            db.Tags.AddRange(
                new Tag { Id = 2, Kind = TagKind.Calculated, Name = "p2", Expression = "#1+1", Unit = "kPa", DataType = TagDataType.Double, InputMaxAgeMs = 1000, CalculationIntervalMs = 1000 },
                new Tag { Id = 3, Kind = TagKind.Calculated, Name = "p3", Expression = "#2*2", Unit = "kPa", DataType = TagDataType.Double, InputMaxAgeMs = 1000, CalculationIntervalMs = 1000 },
                new Tag { Id = 4, Kind = TagKind.Calculated, Name = "p4", Expression = "#3+5", Unit = "kPa", DataType = TagDataType.Double, InputMaxAgeMs = 1000, CalculationIntervalMs = 1000 });
            await db.SaveChangesAsync();
        }
        var snapshot = new Snapshot
        {
            Tags =
            [
                new Tag { Id = 1, DeviceId = 7, Name = "pressure", Unit = "kPa" },
                new Tag { Id = 2, Kind = TagKind.Calculated, Name = "p2", Expression = "#1+1", Unit = "kPa", DataType = TagDataType.Double, InputMaxAgeMs = 1000, CalculationIntervalMs = 1000 },
                new Tag { Id = 3, Kind = TagKind.Calculated, Name = "p3", Expression = "#2*2", Unit = "kPa", DataType = TagDataType.Double, InputMaxAgeMs = 1000, CalculationIntervalMs = 1000 },
                new Tag { Id = 4, Kind = TagKind.Calculated, Name = "p4", Expression = "#3+5", Unit = "kPa", DataType = TagDataType.Double, InputMaxAgeMs = 1000, CalculationIntervalMs = 1000 }
            ],
            Devices = [new Device { Id = 7, Name = "plc", Enabled = true }],
            LoadedAt = 1000, Version = 1
        };
        var cache = new RealtimeCache(snapshot); using var bus = new RealtimeBus();
        var store = new CalculationExplanationStore();
        using var engine = new CalculatedTagEngine(snapshot, cache, bus, NullLogger<CalculatedTagEngine>.Instance, store);
        cache.Set(new TagValue(1, 10, TagQuality.Good, 1150, Simulated: true));
        await engine.TickAsync(1200);
        Assert.Equal(27, cache.Get(4)!.Value);
        Assert.Equal(TagQuality.Good, cache.Get(4)!.Quality);
        Assert.True(cache.Get(4)!.Simulated);

        var good = store.Latest(4)!;
        Assert.Equal(1, good.FormulaVersion);
        Assert.Equal("#3+5", good.Formula);
        Assert.Equal(TagQuality.Good, good.Quality);
        Assert.True(good.Simulated);
        var firstInput = Assert.Single(store.Latest(2)!.Inputs);
        Assert.Equal(1, firstInput.TagId);
        Assert.Equal(1150, firstInput.Ts);
        Assert.Equal("kPa", firstInput.Unit);
        Assert.Equal(TagQuality.Good, firstInput.Quality);
        Assert.True(firstInput.Simulated);
        Assert.True(firstInput.Fresh);
        Assert.False(firstInput.Abnormal);
        Assert.Equal("p2", store.Latest(2)!.Name);

        // 输入过期：三级链全部不能保持正常。
        await engine.TickAsync(2200);
        Assert.Equal(TagQuality.Uncertain, cache.Get(2)!.Quality);
        Assert.Equal(TagQuality.Uncertain, cache.Get(3)!.Quality);
        Assert.Equal(TagQuality.Uncertain, cache.Get(4)!.Quality);
        Assert.NotEqual(TagQuality.Good, cache.Get(4)!.Quality);
        Assert.NotNull(cache.Get(4)!.Error);
        var expiredInput = Assert.Single(store.Latest(2)!.Inputs);
        Assert.True(expiredInput.Abnormal);
        Assert.False(expiredInput.Fresh);
        Assert.Contains("已过期", expiredInput.Issue);
        Assert.Equal(1150, expiredInput.Ts);
        Assert.Equal("kPa", expiredInput.Unit);
        Assert.True(expiredInput.Simulated);

        var service = new CalculationExplanationService(store, snapshot, cache, factory);
        var detail = await service.GetAsync(4, default);
        Assert.NotNull(detail);
        Assert.Equal(TagQuality.Uncertain, detail!.Explanation.Quality);
        Assert.Equal(1, detail.CurrentFormulaVersion);
        var chain = detail.Explanation.Chain!;
        Assert.Equal([4, 3, 2], chain.Select(x => x.TagId).ToArray());
        var chainInput = chain.Single(x => x.TagId == 2).Inputs.Single(x => x.TagId == 1);
        Assert.True(chainInput.Abnormal);
        Assert.Contains("已过期", chainInput.Issue);
        Assert.True(chainInput.Simulated);
        Assert.Equal("kPa", chainInput.Unit);
        Assert.Single(detail.Versions);

        // 修改公式后，旧公式版本的解释仍保留，可对比差异来源。
        snapshot.Tags[3].Expression = "#3+6";
        snapshot.Tags[3].CalculationRevision = 2;
        snapshot.Version = 2; snapshot.LoadedAt = 2300;
        await using (var db = factory.CreateDbContext())
        {
            var tag = await db.Tags.SingleAsync(x => x.Id == 4);
            tag.Expression = "#3+6"; tag.CalculationRevision = 2;
            await db.SaveChangesAsync();
        }
        await engine.TickAsync(2400);
        var versions = store.Versions(4);
        Assert.Equal(2, versions.Count);
        Assert.Equal("#3+5", versions.Single(x => x.FormulaVersion == 1).Formula);
        Assert.Equal("#3+6", versions.Single(x => x.FormulaVersion == 2).Formula);
        Assert.NotEqual(TagQuality.Good, versions.Single(x => x.FormulaVersion == 2).Quality);
        var updated = await service.GetAsync(4, default);
        Assert.Equal(2, updated!.CurrentFormulaVersion);
    }

    // 建议/验收：配置发布前用历史样本对比新旧输出，单独标出异常输入对下游的影响。
    [Fact]
    public async Task HistoricalCompareSeparatesOutputDiffFromAbnormalInputDownstreamImpact()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
        var factory = new ConfigFactory(connection);
        int tag2Id;
        await using (var db = factory.CreateDbContext())
        {
            await db.Database.MigrateAsync();
            db.Devices.Add(new Device { Id = 7, Name = "plc", Enabled = true });
            await db.SaveChangesAsync();
            db.Tags.AddRange(
                new Tag { Id = 1, DeviceId = 7, Name = "flow", Unit = "m3/h" },
                new Tag { Id = 4, DeviceId = 7, Name = "clock", Unit = "s" });
            await db.SaveChangesAsync();
            var tag2 = new Tag { Id = 2, Kind = TagKind.Calculated, Name = "doubled", Expression = "#1+1+#4*0", Unit = "m3/h", DataType = TagDataType.Double, InputMaxAgeMs = 1500, CalculationRevision = 1 };
            var tag3 = new Tag { Id = 3, Kind = TagKind.Calculated, Name = "total", Expression = "#2*2", Unit = "m3/h", DataType = TagDataType.Double, InputMaxAgeMs = 1500, CalculationRevision = 1 };
            db.Tags.AddRange(tag2, tag3);
            await db.SaveChangesAsync();
            tag2Id = tag2.Id;
            Assert.Equal(tag2Id + 1, tag3.Id);
        }
        var baseTs = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        var history = new FakeHistory(new Dictionary<int, IReadOnlyList<HistoryPoint>>
        {
            [1] =
            [
                new HistoryPoint(baseTs + 0, 10, TagQuality.Good),
                new HistoryPoint(baseTs + 1000, 20, TagQuality.Good),
                new HistoryPoint(baseTs + 2000, 30, TagQuality.Good),
                new HistoryPoint(baseTs + 3000, 40, TagQuality.Good),
                new HistoryPoint(baseTs + 6000, 0, TagQuality.Bad),
                new HistoryPoint(baseTs + 7000, 50, TagQuality.Good, Simulated: true),
                new HistoryPoint(baseTs + 8000, 60, TagQuality.Good),
                new HistoryPoint(baseTs + 9000, 70, TagQuality.Good)
            ],
            [4] =
            [
                new HistoryPoint(baseTs + 0, 1, TagQuality.Good),
                new HistoryPoint(baseTs + 1000, 2, TagQuality.Good),
                new HistoryPoint(baseTs + 4000, 3, TagQuality.Good),
                new HistoryPoint(baseTs + 5000, 4, TagQuality.Good),
                new HistoryPoint(baseTs + 6000, 5, TagQuality.Good),
                new HistoryPoint(baseTs + 7000, 6, TagQuality.Good),
                new HistoryPoint(baseTs + 8000, 7, TagQuality.Good),
                new HistoryPoint(baseTs + 9000, 8, TagQuality.Good)
            ]
        });
        var settings = Options.Create(new ScadaSettings { ShiftTimeZone = "UTC" });
        var replay = new CalculationReplayService(factory, history, null, settings);
        var rootId = tag2Id + 1;
        var result = await replay.CompareCalculatedAsync(rootId,
            new CalculatedTagRequest("total", "#2*2+10", Unit: "m3/h", IntervalMs: 1000, InputMaxAgeMs: 1500),
            baseTs, baseTs + 10_000, default);

        Assert.Equal("calculated", result.Kind);
        Assert.Equal(1, result.OldFormulaVersion);
        Assert.Equal(2, result.NewFormulaVersion);
        Assert.Equal("#2*2", result.OldFormula);
        Assert.Equal("#2*2+10", result.NewFormula);
        var diff = Assert.Single(result.Outputs);
        Assert.True(diff.ChangedSamples > 0);
        Assert.Equal(10, diff.MaxAbsDelta);
        Assert.True(diff.AbnormalInputSamples > 0);
        Assert.True(diff.ChangedDuringAbnormal > 0);
        Assert.Equal(10, diff.SampleCount);

        var impact = Assert.Single(result.AbnormalImpacts, x => x.TagId == 1);
        Assert.Contains(impact.Windows, x => x.Kind == "BadQuality");
        Assert.Contains(impact.Windows, x => x.Kind == "Simulated");
        Assert.Contains(impact.Windows, x => x.Kind == "Stale");
        Assert.Contains(impact.Downstream, x => x.TagId == rootId && x.ChangedSamples > 0);
        Assert.Contains(impact.Downstream, x => x.TagId == tag2Id);
        Assert.Contains("异常输入", result.Summary);

        // 新公式与原公式输出相同的历史窗口：异常输入影响仍单独列出，但输出变化为 0。
        var same = await replay.CompareCalculatedAsync(rootId,
            new CalculatedTagRequest("total", "#2*2", Unit: "m3/h", IntervalMs: 1000, InputMaxAgeMs: 1500),
            baseTs, baseTs + 10_000, default);
        Assert.Equal(0, same.Outputs[0].ChangedSamples);
        Assert.NotEmpty(same.AbnormalImpacts);

        // 计算任务：新系数 2 倍，历史坏质量样本单独标记对下游 total/period 的影响。
        await using (var db = factory.CreateDbContext())
        {
            db.CalcJobs.Add(new CalcJob { Id = 1, Name = "产量", Kind = CalcJobKind.Accumulator, Mode = AccumulatorMode.Flow, Factor = 1, BadQuality = BadQualityPolicy.Skip, MaxGapSec = 120, ResetPeriod = CalcResetPeriod.None, InputTagId = 1, Enabled = true, Revision = 1 });
            await db.SaveChangesAsync();
        }
        var jobHistory = new FakeHistory(new Dictionary<int, IReadOnlyList<HistoryPoint>>
        {
            [1] =
            [
                new HistoryPoint(baseTs + 0, 60, TagQuality.Good),
                new HistoryPoint(baseTs + 60_000, 60, TagQuality.Good),
                new HistoryPoint(baseTs + 120_000, 0, TagQuality.Bad),
                new HistoryPoint(baseTs + 180_000, 60, TagQuality.Good),
                new HistoryPoint(baseTs + 240_000, 60, TagQuality.Good)
            ]
        });
        var jobReplay = new CalculationReplayService(factory, jobHistory, null, settings);
        CalcJob existing;
        await using (var db = factory.CreateDbContext()) existing = await db.CalcJobs.AsNoTracking().SingleAsync(x => x.Id == 1);
        var candidate = CalcJobConfiguration.Map(new CalcJobRequest("产量", CalcJobKind.Accumulator, InputTagId: 1, Mode: AccumulatorMode.Flow, Factor: 2, BadQuality: BadQualityPolicy.Skip, MaxGapSec: 120, ResetPeriod: CalcResetPeriod.None, Revision: 1), 1);
        var jobResult = await jobReplay.CompareJobAsync(existing, candidate, baseTs, baseTs + 300_000, default);
        var total = jobResult.Outputs.Single(x => x.Output == "total");
        Assert.True(total.ChangedSamples > 0);
        Assert.Contains("calc-job", jobResult.Kind);
        var jobImpact = Assert.Single(jobResult.AbnormalImpacts, x => x.TagId == 1);
        Assert.Contains(jobImpact.Windows, x => x.Kind == "BadQuality");
        Assert.Contains(jobImpact.Downstream, x => x.Output == "total" && x.AbnormalSamples > 0);
        Assert.NotNull(jobResult.JobSamples);
        Assert.NotEmpty(jobResult.JobSamples!);
    }

    // 验收：同一跨夜班用固定版本重算两次，产量与时间窗一致；修改公式后可以解释差异来源。
    [Fact]
    public async Task CrossMidnightShiftSettlementRecomputesDeterministicallyAndExplainsFormulaChanges()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
        var factory = new ConfigFactory(connection);
        await using var runtimeConnection = TestRuntime.Open();
        var runtime = TestRuntime.Factory(runtimeConnection);
        await using (var db = factory.CreateDbContext())
        {
            await db.Database.MigrateAsync();
            db.Devices.Add(new Device { Id = 7, Name = "plc", Enabled = true });
            await db.SaveChangesAsync();
            db.Tags.Add(new Tag { Id = 1, DeviceId = 7, Name = "flow" });
            db.CalcJobs.Add(new CalcJob
            {
                Id = 1, Name = "班产", Kind = CalcJobKind.Accumulator, Mode = AccumulatorMode.Flow, Factor = 1.0 / 3600,
                BadQuality = BadQualityPolicy.Skip, MaxGapSec = 600, ResetPeriod = CalcResetPeriod.Shift,
                ShiftStarts = "20:00,08:00", InputTagId = 1, Enabled = true, Revision = 1, IntervalMs = 60_000
            });
            await db.SaveChangesAsync();
            db.CalcJobs.Add(new CalcJob
            {
                Id = 2, Name = "脚本产量", Kind = CalcJobKind.Script, Script = "@out = #1 * 2", PublishedScript = "@out = #1 * 2",
                PublishedRevision = 1, PublishedReadTags = "1", ReadTags = "1", WriteTags = "", MaxGapSec = 600,
                ResetPeriod = CalcResetPeriod.None, Enabled = true, Revision = 1, IntervalMs = 60_000
            });
            await db.SaveChangesAsync();
        }
        var samples = Enumerable.Range(0, 144)
            .Select(i => new HistoryPoint(T0 + i * 300_000L, 3600, TagQuality.Good)).ToList();
        var history = new FakeHistory(new Dictionary<int, IReadOnlyList<HistoryPoint>> { [1] = samples });
        var calendar = new FakeCalendar { Zone = TimeZoneInfo.Utc, CalendarVersion = 7 };
        var settings = Options.Create(new ScadaSettings { ShiftTimeZone = "UTC" });
        var replay = new CalculationReplayService(factory, history, calendar, settings);
        var settlements = new ShiftSettlementService(factory, runtime, replay, calendar, settings);
        var atTs = T0 + 6 * Hour; // 次日 02:00（本地 UTC），属于前一日 20:00 的跨夜班

        var settlement = await settlements.SettleAsync(1, atTs, "operator", "跨夜班", default);
        Assert.Equal("2026-01-01 20:00", settlement.ShiftKey);
        Assert.Equal(T0, settlement.FromTs);
        Assert.Equal(T0 + 12 * Hour, settlement.ToTs);
        Assert.Equal("UTC", settlement.TimeZoneId);
        Assert.Equal(7, settlement.CalendarVersion);
        Assert.Equal(1, settlement.FormulaVersion);
        Assert.Equal(144, settlement.SampleCount);
        var values = JsonSerializer.Deserialize<Dictionary<string, double>>(settlement.ValuesJson)!;
        Assert.Equal(42_900, values["period"], 6);
        Assert.Equal(T0, settlement.FromTs);

        var first = await settlements.RecomputeAsync(settlement.Id, default);
        var second = await settlements.RecomputeAsync(settlement.Id, default);
        Assert.True(first.Consistent); Assert.True(second.Consistent);
        Assert.True(first.WindowMatches && second.WindowMatches);
        Assert.True(first.ValuesMatch && second.ValuesMatch);
        Assert.True(first.InputDigestMatches && second.InputDigestMatches);
        Assert.Equal(42_900, first.Values["period"], 6);
        Assert.Equal(first.Values["period"], second.Values["period"], 9);
        Assert.Equal((T0, T0 + 12 * Hour), (first.FromTs, first.ToTs));
        Assert.Equal((T0, T0 + 12 * Hour), (second.FromTs, second.ToTs));
        Assert.Equal("UTC", first.TimeZoneId);
        Assert.Equal(7, first.CalendarVersion);

        // 之后修改工厂时区/日历版本，仍按结算时冻结的时区与日历版本重算，结果不变。
        calendar.Zone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Shanghai");
        calendar.CalendarVersion = 8;
        var pinned = await settlements.RecomputeAsync(settlement.Id, default);
        Assert.True(pinned.Consistent);
        Assert.Equal(42_900, pinned.Values["period"], 6);
        Assert.Equal("UTC", pinned.TimeZoneId);
        Assert.Equal(7, pinned.CalendarVersion);

        // 修改公式（系数）后，在同一跨夜时间窗用固定时区/日历重放并解释差异来源。
        await using (var db = factory.CreateDbContext())
        {
            var job = await db.CalcJobs.SingleAsync(x => x.Id == 1);
            job.Factor = 2.0 / 3600; job.Revision = 2;
            await db.SaveChangesAsync();
        }
        var compared = await settlements.CompareAsync(settlement.Id, default);
        Assert.Equal("2026-01-01 20:00", compared.ShiftKey);
        Assert.Equal((T0, T0 + 12 * Hour), (compared.FromTs, compared.ToTs));
        Assert.Equal("UTC", compared.TimeZoneId);
        Assert.Equal(7, compared.CalendarVersion);
        Assert.Equal(1, compared.OldFormulaVersion);
        Assert.Equal(2, compared.NewFormulaVersion);
        Assert.Equal(42_900, compared.OldValues["period"], 6);
        Assert.Equal(85_800, compared.NewValues["period"], 6);
        var periodDiff = compared.Differences.Single(x => x.Output == "period");
        Assert.Equal(42_900, periodDiff.Delta);
        Assert.Contains(compared.DifferenceSources, x => x.Contains("公式已修改"));
        Assert.Contains(compared.DifferenceSources, x => x.Contains("Factor"));
        Assert.Contains(compared.DifferenceSources, x => x.Contains("UTC") && x.Contains("7"));
        Assert.Contains("UTC", compared.Summary);
        Assert.Contains("日历 v7", compared.Summary);

        // 脚本任务：修改脚本公式后同样能解释差异来源。
        var scriptSettlement = await settlements.SettleAsync(2, atTs, "operator", null, default);
        Assert.Equal(1, scriptSettlement.FormulaVersion);
        var scriptValues = JsonSerializer.Deserialize<Dictionary<string, double>>(scriptSettlement.ValuesJson)!;
        Assert.Equal(7200, scriptValues["out"], 6);
        await using (var db = factory.CreateDbContext())
        {
            var job = await db.CalcJobs.SingleAsync(x => x.Id == 2);
            job.Script = "@out = #1 * 3"; job.Revision = 2;
            await db.SaveChangesAsync();
        }
        var scriptCompare = await settlements.CompareAsync(scriptSettlement.Id, default);
        Assert.Equal(7200, scriptCompare.OldValues["out"], 6);
        Assert.Equal(10_800, scriptCompare.NewValues["out"], 6);
        Assert.Contains(scriptCompare.DifferenceSources, x => x.Contains("公式已修改"));
        Assert.Contains(scriptCompare.DifferenceSources, x => x.Contains("Script"));
    }

    [Fact]
    public void ShiftWindowHandlesCrossMidnightAndBoundaryOwnership()
    {
        var zone = TimeZoneInfo.Utc;
        var t0 = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        var night = CalcJobMath.ShiftWindow("20:00,08:00", t0 + 2 * Hour, zone);
        Assert.Equal("2025-12-31 20:00", night.Key);
        Assert.Equal(t0 - 4 * Hour, night.FromTs);
        Assert.Equal(t0 + 8 * Hour, night.ToTs);
        var morning = CalcJobMath.ShiftWindow("20:00,08:00", t0 + 9 * Hour, zone);
        Assert.Equal("2026-01-01 08:00", morning.Key);
        Assert.Equal(t0 + 8 * Hour, morning.FromTs);
        Assert.Equal(t0 + 20 * Hour, morning.ToTs);
        var boundary = CalcJobMath.ShiftWindow("20:00,08:00", t0 + 8 * Hour, zone);
        Assert.Equal("2026-01-01 08:00", boundary.Key);
        Assert.Equal(morning.FromTs, boundary.FromTs);
    }


    // 建议：计算任务派生点同样保留公式版本、输入时间/单位/质量/仿真与固定日历版本。
    [Fact]
    public async Task CalcJobExplanationRetainsInputDetailsAndPinnedCalendarVersion()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
        var factory = new ConfigFactory(connection);
        await using var runtimeConnection = TestRuntime.Open();
        var runtime = TestRuntime.Factory(runtimeConnection);
        await using (var db = factory.CreateDbContext())
        {
            await db.Database.MigrateAsync();
            db.Devices.Add(new Device { Id = 7, Name = "plc", Enabled = true });
            await db.SaveChangesAsync();
            db.Tags.Add(new Tag { Id = 1, DeviceId = 7, Name = "flow", Unit = "m3/h" });
            await db.SaveChangesAsync();
            db.CalcJobs.Add(new CalcJob
            {
                Id = 1, Name = "流量累计", Kind = CalcJobKind.Accumulator, Mode = AccumulatorMode.Flow, Factor = 1,
                BadQuality = BadQualityPolicy.Skip, MaxGapSec = 60, ResetPeriod = CalcResetPeriod.None,
                InputTagId = 1, Enabled = true, Revision = 3, IntervalMs = 1000
            });
            db.Tags.AddRange(
                new Tag { Id = 2, Kind = TagKind.Derived, JobId = 1, JobOutput = "total", Name = "流量累计.total", Unit = "m3" },
                new Tag { Id = 3, Kind = TagKind.Derived, JobId = 1, JobOutput = "period", Name = "流量累计.period", Unit = "m3" });
            await db.SaveChangesAsync();
        }
        var snapshot = new Snapshot
        {
            Tags =
            [
                new Tag { Id = 1, DeviceId = 7, Name = "flow", Unit = "m3/h" },
                new Tag { Id = 2, Kind = TagKind.Derived, JobId = 1, JobOutput = "total", Name = "流量累计.total", Unit = "m3" },
                new Tag { Id = 3, Kind = TagKind.Derived, JobId = 1, JobOutput = "period", Name = "流量累计.period", Unit = "m3" }
            ],
            Devices = [new Device { Id = 7, Name = "plc", Enabled = true }],
            LoadedAt = 0, Version = 1
        };
        var cache = new RealtimeCache(snapshot); using var bus = new RealtimeBus();
        var store = new CalculationExplanationStore();
        var calendar = new FakeCalendar { Zone = TimeZoneInfo.Utc, CalendarVersion = 3 };
        var engine = new CalcJobEngine(factory, snapshot, cache, bus, new FakeWriter(),
            Options.Create(new ScadaSettings { ShiftTimeZone = "UTC", CalcStatePersistSec = 3600 }),
            NullLogger<CalcJobEngine>.Instance, runtime, explanations: store, calendar: calendar);
        cache.Set(new TagValue(1, 60, TagQuality.Good, T0, Simulated: true));
        await engine.TickAsync(T0); await engine.WaitForScriptsAsync();
        cache.Set(new TagValue(1, 60, TagQuality.Good, T0 + 1000, Simulated: true));
        await engine.TickAsync(T0 + 1000); await engine.WaitForScriptsAsync();
        // 仿真输入只计入周期量（period），终身累计 total 不记入；解释页对 period 输出保留仿真状态且质量正常。
        var explanation = store.Latest(3);
        Assert.NotNull(explanation);
        Assert.Equal("calc-job", explanation!.Kind);
        Assert.Equal(3, explanation.FormulaVersion);
        Assert.Contains("Accumulator", explanation.Formula);
        Assert.Equal(TagQuality.Good, explanation.Quality);
        Assert.True(explanation.Simulated);
        Assert.Equal("UTC", explanation.TimeZoneId);
        Assert.Equal(3, explanation.CalendarVersion);
        Assert.Equal("period", explanation.Output);
        Assert.Equal("m3", explanation.Unit);
        var input = Assert.Single(explanation.Inputs);
        Assert.Equal(1, input.TagId);
        Assert.Equal("flow", input.Name);
        Assert.Equal(T0 + 1000, input.Ts);
        Assert.Equal("m3/h", input.Unit);
        Assert.Equal(TagQuality.Good, input.Quality);
        Assert.True(input.Simulated);
        Assert.Equal("Measured", input.Treatment);
        Assert.True(input.Fresh);
        Assert.False(input.Abnormal);
        Assert.Equal(60, cache.Get(3)!.Value, 6);
        Assert.Equal(TagQuality.Uncertain, store.Latest(2)!.Quality);
    }

    private sealed class FakeWriter : ICalcTagWriter
    {
        public Task<string?> CheckIdentityAsync(CalcJob job, IReadOnlyCollection<int> writeTags, CancellationToken ct) => Task.FromResult<string?>(null);
        public Task<CalcWriteResult> WriteAsync(CalcJob job, int tagId, double value, Guid commandId, CancellationToken ct) =>
            Task.FromResult(new CalcWriteResult(true));
    }

    private sealed class ConfigFactory(SqliteConnection connection) : IDbContextFactory<ConfigDbContext>
    {
        public ConfigDbContext CreateDbContext() => new(new DbContextOptionsBuilder<ConfigDbContext>().UseSqlite(connection).Options);
        public Task<ConfigDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
    }

    private sealed class Snapshot : IConfigSnapshot
    {
        public IReadOnlyList<Device> Devices { get; set; } = [];
        public IReadOnlyList<Tag> Tags { get; set; } = [];
        public IReadOnlyList<AlarmRule> AlarmRules => [];
        public int Version { get; set; } = 1;
        public long LoadedAt { get; set; } = 1000;
        public Task ReloadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public bool TryGetTag(int id, out Tag tag) { tag = Tags.FirstOrDefault(x => x.Id == id)!; return tag is not null; }
        public bool TryGetDevice(int id, out Device device) { device = Devices.FirstOrDefault(x => x.Id == id)!; return device is not null; }
    }

    private sealed class FakeCalendar : IFactoryCalendar
    {
        public string? ConfiguredId => Zone.Id;
        public TimeZoneInfo Zone { get; set; } = TimeZoneInfo.Utc;
        public int Version => 1;
        public long CalendarVersion { get; set; } = 1;
        public event Action? Changed { add { } remove { } }
        public void Refresh() { }
    }

    private sealed class FakeHistory(IReadOnlyDictionary<int, IReadOnlyList<HistoryPoint>> points) : IHistoryStore
    {
        public Task<IReadOnlyList<HistorySeries>> QueryRawAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<HistorySeries>>(points.Where(p => tagIds.Contains(p.Key))
                .Select(p => new HistorySeries { TagId = p.Key, Points = p.Value.Where(x => x.Ts >= from && x.Ts <= to).ToList() }).ToList());
        public Task WriteRawAsync(IReadOnlyCollection<HistoryValue> values, CancellationToken ct) => Task.CompletedTask;
        public Task WriteAggregate5MinAsync(IReadOnlyCollection<AggregateValue> values, CancellationToken ct) => Task.CompletedTask;
        public Task WriteAggregateHourAsync(IReadOnlyCollection<AggregateValue> values, CancellationToken ct) => Task.CompletedTask;
        public Task<IReadOnlyList<HistorySeries>> QueryAggregate5MinAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken ct) => Task.FromResult<IReadOnlyList<HistorySeries>>([]);
        public Task<IReadOnlyList<HistorySeries>> QueryAggregateHourAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken ct) => Task.FromResult<IReadOnlyList<HistorySeries>>([]);
        public Task<IReadOnlyList<AggregateValue>> QueryRawAggregatesAsync(long from, long to, CancellationToken ct) => Task.FromResult<IReadOnlyList<AggregateValue>>([]);
        public Task<IReadOnlyList<AggregateValue>> Query5MinAggregatesAsync(long from, long to, CancellationToken ct) => Task.FromResult<IReadOnlyList<AggregateValue>>([]);
        public Task<IReadOnlyList<AggregatePoint>> QueryHourAggregatePointsAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken ct) => Task.FromResult<IReadOnlyList<AggregatePoint>>([]);
        public Task<IReadOnlyList<AggregatePoint>> QueryAggregatePointsAsync(IReadOnlyCollection<int> tagIds, long from, long to, HistoryResolution resolution, CancellationToken ct) => Task.FromResult<IReadOnlyList<AggregatePoint>>([]);
    }
}
