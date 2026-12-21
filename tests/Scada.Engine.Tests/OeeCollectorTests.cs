using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data;
using Scada.Engine.Oee;
using Scada.Engine.Realtime;

namespace Scada.Engine.Tests;

// 采集器在状态/计数测点质量无效时冻结上一拍，不把该段记入可用时间，恢复后按上次好值算增量。
public class OeeCollectorTests
{
    private const long Minute = 60_000;

    [Fact]
    public async Task BadStateQualityDoesNotAccrueRunTimeAndResumesCountsFromLastGood()
    {
        await using var fx = await Fixture.CreateAsync();
        var t0 = new DateTimeOffset(2026, 2, 1, 8, 0, 0, TimeSpan.FromHours(8)).ToUnixTimeMilliseconds();

        fx.Set(fx.StateTag, 1, TagQuality.Good, t0);
        fx.Set(fx.GoodTag, 100, TagQuality.Good, t0);
        await fx.Collector.SampleOnceAsync(t0, default);

        fx.Set(fx.StateTag, 1, TagQuality.Bad, t0 + Minute);
        fx.Set(fx.GoodTag, 999, TagQuality.Bad, t0 + Minute);
        await fx.Collector.SampleOnceAsync(t0 + Minute, default);

        fx.Set(fx.StateTag, 1, TagQuality.CommFailure, t0 + 2 * Minute);
        fx.Set(fx.GoodTag, 999, TagQuality.Uncertain, t0 + 2 * Minute);
        await fx.Collector.SampleOnceAsync(t0 + 2 * Minute, default);

        fx.Set(fx.StateTag, 1, TagQuality.Good, t0 + 3 * Minute);
        fx.Set(fx.GoodTag, 110, TagQuality.Good, t0 + 3 * Minute);
        await fx.Collector.SampleOnceAsync(t0 + 3 * Minute, default);

        await using (var runtime = fx.Runtime.CreateDbContext())
        {
            var sample = Assert.Single(runtime.OeeLineSamples);
            Assert.Equal(LineState.Running, sample.State);
            Assert.Equal(110, sample.GoodCount);
            Assert.Equal(t0 + 3 * Minute, sample.Ts);
            // 坏质量期间（及恢复当拍之前的间隔）不记入可用时间；恢复当拍把 100→110 记为增量。
            Assert.Equal(0, runtime.OeeRollups.Sum(x => x.RunMs));
            Assert.Equal(0, runtime.OeeRollups.Sum(x => x.DownMs));
            Assert.Equal(0, runtime.OeeRollups.Sum(x => x.PlannedMs));
            Assert.Equal(10, runtime.OeeRollups.Sum(x => x.GoodCount));
            Assert.Empty(runtime.DowntimeEvents);
        }

        // 恢复后再采一拍，时间才开始按运行累加。
        fx.Set(fx.StateTag, 1, TagQuality.Good, t0 + 4 * Minute);
        fx.Set(fx.GoodTag, 110, TagQuality.Good, t0 + 4 * Minute);
        await fx.Collector.SampleOnceAsync(t0 + 4 * Minute, default);

        await using (var runtime = fx.Runtime.CreateDbContext())
        {
            Assert.Equal(Minute, runtime.OeeRollups.Sum(x => x.RunMs));
            Assert.Equal(10, runtime.OeeRollups.Sum(x => x.GoodCount));
        }
    }

    [Fact]
    public async Task BadStateQualityDoesNotCloseOpenDowntime()
    {
        await using var fx = await Fixture.CreateAsync();
        var t0 = new DateTimeOffset(2026, 2, 1, 8, 0, 0, TimeSpan.FromHours(8)).ToUnixTimeMilliseconds();

        fx.Set(fx.StateTag, 0, TagQuality.Good, t0);
        fx.Set(fx.GoodTag, 50, TagQuality.Good, t0);
        await fx.Collector.SampleOnceAsync(t0, default);

        fx.Set(fx.StateTag, 1, TagQuality.Bad, t0 + Minute);
        fx.Set(fx.GoodTag, 50, TagQuality.Bad, t0 + Minute);
        await fx.Collector.SampleOnceAsync(t0 + Minute, default);

        await using var runtime = fx.Runtime.CreateDbContext();
        var ev = Assert.Single(runtime.DowntimeEvents);
        Assert.Equal(LineState.Stopped, ev.State);
        Assert.Null(ev.EndTs);
        Assert.Equal(LineState.Stopped, Assert.Single(runtime.OeeLineSamples).State);
        Assert.Equal(50, Assert.Single(runtime.OeeLineSamples).GoodCount);
        Assert.Equal(0, runtime.OeeRollups.Sum(x => x.RunMs));
        Assert.Equal(0, runtime.OeeRollups.Sum(x => x.DownMs));
    }

    [Fact]
    public async Task LineWithoutStateTagStillDefaultsToRunningWhenCountsAreBad()
    {
        await using var fx = await Fixture.CreateAsync(stateTag: false);
        var t0 = new DateTimeOffset(2026, 2, 1, 8, 0, 0, TimeSpan.FromHours(8)).ToUnixTimeMilliseconds();

        fx.Set(fx.GoodTag, 20, TagQuality.Good, t0);
        await fx.Collector.SampleOnceAsync(t0, default);

        fx.Set(fx.GoodTag, 99, TagQuality.Bad, t0 + Minute);
        await fx.Collector.SampleOnceAsync(t0 + Minute, default);

        fx.Set(fx.GoodTag, 35, TagQuality.Good, t0 + 2 * Minute);
        await fx.Collector.SampleOnceAsync(t0 + 2 * Minute, default);

        await using var runtime = fx.Runtime.CreateDbContext();
        var sample = Assert.Single(runtime.OeeLineSamples);
        Assert.Equal(LineState.Running, sample.State);
        Assert.Equal(35, sample.GoodCount);
        Assert.Equal(2 * Minute, runtime.OeeRollups.Sum(x => x.RunMs));
        Assert.Equal(15, runtime.OeeRollups.Sum(x => x.GoodCount));
    }

    [Fact]
    public async Task ImportAlarmCandidatesSkipsSimulatedAlarms()
    {
        await using var fx = await Fixture.CreateAsync();
        const long from = 3_000_000_000L;
        const long to = from + 60_000;
        await using (var runtime = fx.Runtime.CreateDbContext())
        {
            runtime.AlarmEvents.Add(new AlarmEvent { TagId = fx.StateTag, Level = AlarmLevel.Critical, Message = "现场故障", StartTs = from + 1, EndTs = from + 2 });
            runtime.AlarmEvents.Add(new AlarmEvent { TagId = fx.StateTag, Level = AlarmLevel.Critical, Message = "演练故障", StartTs = from + 3, EndTs = from + 4, Simulated = true });
            await runtime.SaveChangesAsync();
        }
        var imported = await fx.Collector.ImportAlarmCandidatesAsync(from, to, default);
        Assert.Equal(1, imported);
        await using (var runtime = fx.Runtime.CreateDbContext())
        {
            var ev = Assert.Single(runtime.DowntimeEvents);
            Assert.Equal("现场故障", ev.Note);
            Assert.Equal("alarm", ev.Source);
        }
    }

    [Fact]
    public async Task StrictUnmappedStateCodeAcrossMidnightCountsUnknownAndListsRawCode()
    {
        await using var fx = await Fixture.CreateAsync(strict: true);
        var t0 = new DateTimeOffset(2026, 2, 1, 23, 57, 0, TimeSpan.FromHours(8)).ToUnixTimeMilliseconds();

        fx.Set(fx.StateTag, 1, TagQuality.Good, t0);
        fx.Set(fx.GoodTag, 10, TagQuality.Good, t0);
        await fx.Collector.SampleOnceAsync(t0, default);

        fx.Set(fx.StateTag, 1, TagQuality.Good, t0 + Minute);
        fx.Set(fx.GoodTag, 20, TagQuality.Good, t0 + Minute);
        await fx.Collector.SampleOnceAsync(t0 + Minute, default);

        // 未映射原始码 7：严格模式下判为 Unknown，不再按非 0 猜成运行。
        fx.Set(fx.StateTag, 7, TagQuality.Good, t0 + 2 * Minute);
        fx.Set(fx.GoodTag, 20, TagQuality.Good, t0 + 2 * Minute);
        await fx.Collector.SampleOnceAsync(t0 + 2 * Minute, default);

        fx.Set(fx.StateTag, 7, TagQuality.Good, t0 + 3 * Minute);
        fx.Set(fx.GoodTag, 20, TagQuality.Good, t0 + 3 * Minute);
        await fx.Collector.SampleOnceAsync(t0 + 3 * Minute, default);

        fx.Set(fx.StateTag, 1, TagQuality.Good, t0 + 4 * Minute);
        fx.Set(fx.GoodTag, 20, TagQuality.Good, t0 + 4 * Minute);
        await fx.Collector.SampleOnceAsync(t0 + 4 * Minute, default);

        fx.Set(fx.StateTag, 1, TagQuality.Good, t0 + 5 * Minute);
        fx.Set(fx.GoodTag, 30, TagQuality.Good, t0 + 5 * Minute);
        await fx.Collector.SampleOnceAsync(t0 + 5 * Minute, default);

        await using (var runtime = fx.Runtime.CreateDbContext())
        {
            Assert.Equal(3 * Minute, runtime.OeeRollups.Sum(x => x.RunMs));
            Assert.Equal(3 * Minute, runtime.OeeRollups.Sum(x => x.PlannedMs));
            Assert.Equal(2 * Minute, runtime.OeeRollups.Sum(x => x.UnknownMs));
            Assert.Equal(0, runtime.OeeRollups.Sum(x => x.DownMs));
            Assert.Equal(20, runtime.OeeRollups.Sum(x => x.GoodCount));
            Assert.Empty(runtime.DowntimeEvents);
            var anomaly = Assert.Single(runtime.OeeExcludedIntervals);
            Assert.Equal("unmapped_state", anomaly.Reason);
            Assert.Equal("7", anomaly.RawCode);
            Assert.Equal(t0 + 2 * Minute, anomaly.StartTs);
            Assert.Equal(t0 + 4 * Minute, anomaly.EndTs);
        }

        var report = await fx.Service.AnalyzeAsync(t0, t0 + 5 * Minute, [fx.LineId], null, null, t0 + 5 * Minute, fx.Service.Defaults(), default);
        Assert.Equal(2 * Minute, report.Kpi.ExcludedMs);
        Assert.Equal(3 * Minute, report.Kpi.PlannedMs);
        Assert.Equal(3 * Minute, report.Kpi.RunMs);
        Assert.Equal(1.0, report.Kpi.Availability!.Value, 6);
        Assert.Equal(2, report.Kpi.ByDay.Count); // 跨午夜拆成两个自然日
        var code = Assert.Single(report.UnmappedCodes!);
        Assert.Equal("7", code.RawCode);
        Assert.Equal(2 * Minute, code.Ms);
        Assert.True(code.StrictExcluded);
        Assert.NotNull(report.StrictComparison);
        Assert.Equal("strict", report.StrictComparison!.CurrentMode);
        Assert.Equal(2 * Minute, report.StrictComparison.Strict.ExcludedMs);
        Assert.Equal(0, report.StrictComparison.Loose.ExcludedMs);
    }

    [Fact]
    public async Task LooseSiteComparesStrictAndLooseCalibersSideBySide()
    {
        await using var fx = await Fixture.CreateAsync(strict: false, stateMapJson: """{"1":"Running"}""");
        var t0 = new DateTimeOffset(2026, 2, 1, 10, 0, 0, TimeSpan.FromHours(8)).ToUnixTimeMilliseconds();

        fx.Set(fx.StateTag, 1, TagQuality.Good, t0);
        fx.Set(fx.GoodTag, 0, TagQuality.Good, t0);
        await fx.Collector.SampleOnceAsync(t0, default);

        fx.Set(fx.StateTag, 0, TagQuality.Good, t0 + Minute);
        fx.Set(fx.GoodTag, 0, TagQuality.Good, t0 + Minute);
        await fx.Collector.SampleOnceAsync(t0 + Minute, default);

        fx.Set(fx.StateTag, 0, TagQuality.Good, t0 + 2 * Minute);
        fx.Set(fx.GoodTag, 0, TagQuality.Good, t0 + 2 * Minute);
        await fx.Collector.SampleOnceAsync(t0 + 2 * Minute, default);

        fx.Set(fx.StateTag, 1, TagQuality.Good, t0 + 3 * Minute);
        fx.Set(fx.GoodTag, 0, TagQuality.Good, t0 + 3 * Minute);
        await fx.Collector.SampleOnceAsync(t0 + 3 * Minute, default);

        await using (var runtime = fx.Runtime.CreateDbContext())
        {
            var ev = Assert.Single(runtime.DowntimeEvents);
            Assert.Equal(LineState.Stopped, ev.State);
            Assert.Equal("0", ev.RawCode);
            Assert.Equal(t0 + Minute, ev.StartTs);
            Assert.Equal(t0 + 3 * Minute, ev.EndTs);
        }

        var report = await fx.Service.AnalyzeAsync(t0, t0 + 3 * Minute, [fx.LineId], null, null, t0 + 3 * Minute, fx.Service.Defaults(), default);
        Assert.Equal("loose", report.StrictComparison!.CurrentMode);
        Assert.Equal(0, report.Kpi.ExcludedMs);
        Assert.Equal(Minute, report.Kpi.RunMs);
        Assert.Equal(2 * Minute, report.Kpi.DownMs);
        Assert.Equal(3 * Minute, report.Kpi.PlannedMs);
        Assert.Equal(1.0 / 3.0, report.Kpi.Availability!.Value, 6);
        var code = Assert.Single(report.UnmappedCodes!);
        Assert.Equal("0", code.RawCode);
        Assert.Equal(2 * Minute, code.Ms);
        Assert.False(code.StrictExcluded);
        // 严格口径把未映射的 0 视为未知排除，而不是停机。
        Assert.Equal(2 * Minute, report.StrictComparison.Strict.ExcludedMs);
        Assert.Equal(0, report.StrictComparison.Strict.DownMs);
        Assert.Equal(1.0, report.StrictComparison.Strict.Availability!.Value, 6);
    }

    [Fact]
    public async Task SixteenBitCounterWrapAddsFourInsteadOfTreatingAsReset()
    {
        await using var fx = await Fixture.CreateAsync(stateTag: false, counterModulus: 65536);
        var t0 = new DateTimeOffset(2026, 2, 1, 8, 0, 0, TimeSpan.FromHours(8)).ToUnixTimeMilliseconds();

        fx.Set(fx.GoodTag, 65534, TagQuality.Good, t0);
        await fx.Collector.SampleOnceAsync(t0, default);
        fx.Set(fx.GoodTag, 2, TagQuality.Good, t0 + Minute);
        await fx.Collector.SampleOnceAsync(t0 + Minute, default);

        await using var runtime = fx.Runtime.CreateDbContext();
        Assert.Equal(4, runtime.OeeRollups.Sum(x => x.GoodCount));
        var ev = Assert.Single(runtime.OeeCounterEvents);
        Assert.Equal("Good", ev.Counter);
        Assert.Equal("wrap", ev.Kind);
        Assert.Equal(65534, ev.PrevValue);
        Assert.Equal(2, ev.CurValue);
        Assert.Equal(4, ev.Delta);
    }

    [Fact]
    public async Task DeclaredResetAccountsNewValueAndConsumesResetEvent()
    {
        // 即使配置了 16 位模，人工声明的复位也应优先于自动回绕推断。
        await using var fx = await Fixture.CreateAsync(stateTag: false, counterModulus: 65536);
        var t0 = new DateTimeOffset(2026, 2, 1, 8, 0, 0, TimeSpan.FromHours(8)).ToUnixTimeMilliseconds();

        fx.Set(fx.GoodTag, 65534, TagQuality.Good, t0);
        await fx.Collector.SampleOnceAsync(t0, default);
        await using (var runtime = await fx.Runtime.CreateDbContextAsync())
        {
            runtime.OeeCounterResets.Add(new OeeCounterReset { LineId = fx.LineId, DeclaredTs = t0 + Minute, DeclaredBy = "op" });
            await runtime.SaveChangesAsync();
        }
        fx.Set(fx.GoodTag, 2, TagQuality.Good, t0 + Minute);
        await fx.Collector.SampleOnceAsync(t0 + Minute, default);

        await using (var runtime = await fx.Runtime.CreateDbContextAsync())
        {
            Assert.Equal(2, runtime.OeeRollups.Sum(x => x.GoodCount));
            var ev = Assert.Single(runtime.OeeCounterEvents);
            Assert.Equal("reset_declared", ev.Kind);
            Assert.Equal(2, ev.Delta);
            var reset = Assert.Single(runtime.OeeCounterResets);
            Assert.Equal(t0 + Minute, reset.ConsumedTs);
            Assert.Equal(65534, reset.PrevValue);
            Assert.Equal(2, reset.NewValue);
        }
    }

    [Fact]
    public async Task AbnormalDecreaseAndChangeoverResetAreDistinguished()
    {
        await using (var fx = await Fixture.CreateAsync(stateTag: false, counterModulus: 0))
        {
            var t0 = new DateTimeOffset(2026, 2, 1, 8, 0, 0, TimeSpan.FromHours(8)).ToUnixTimeMilliseconds();
            fx.Set(fx.GoodTag, 100, TagQuality.Good, t0);
            await fx.Collector.SampleOnceAsync(t0, default);
            fx.Set(fx.GoodTag, 2, TagQuality.Good, t0 + Minute);
            await fx.Collector.SampleOnceAsync(t0 + Minute, default);

            await using (var runtime = await fx.Runtime.CreateDbContextAsync())
            {
                Assert.Equal(0, runtime.OeeRollups.Sum(x => x.GoodCount));
                var ev = Assert.Single(runtime.OeeCounterEvents);
                Assert.Equal("abnormal_decrease", ev.Kind);
                Assert.Equal(0, ev.Delta);
            }
            var report = await fx.Service.AnalyzeAsync(t0, t0 + 2 * Minute, [fx.LineId], null, null, t0 + 2 * Minute, fx.Service.Defaults(), default);
            Assert.Contains(report.CounterEvents!, x => x.Kind == "abnormal_decrease" && x.Delta == 0);
            Assert.Contains(report.Kpi.DataGaps!, g => g.Reason == "counter_abnormal_decrease");
        }

        await using (var fx = await Fixture.CreateAsync(stateTag: false, counterModulus: 0, productId: 1))
        {
            var t0 = new DateTimeOffset(2026, 2, 1, 8, 0, 0, TimeSpan.FromHours(8)).ToUnixTimeMilliseconds();
            fx.Set(fx.GoodTag, 100, TagQuality.Good, t0);
            await fx.Collector.SampleOnceAsync(t0, default);
            await fx.UpdateLineAsync(l => l.ProductId = 2);
            fx.Set(fx.GoodTag, 3, TagQuality.Good, t0 + Minute);
            await fx.Collector.SampleOnceAsync(t0 + Minute, default);

            await using var runtime = await fx.Runtime.CreateDbContextAsync();
            Assert.Equal(3, runtime.OeeRollups.Sum(x => x.GoodCount));
            var ev = Assert.Single(runtime.OeeCounterEvents);
            Assert.Equal("reset_changeover", ev.Kind);
            Assert.Equal(3, ev.Delta);
        }
    }

    [Fact]
    public async Task StaleStateAndCountFreezeAndRecordExcludedInterval()
    {
        await using var fx = await Fixture.CreateAsync(stateFreshnessSec: 30, countFreshnessSec: 60);
        var t0 = new DateTimeOffset(2026, 2, 1, 8, 0, 0, TimeSpan.FromHours(8)).ToUnixTimeMilliseconds();

        fx.Set(fx.StateTag, 1, TagQuality.Good, t0);
        fx.Set(fx.GoodTag, 10, TagQuality.Good, t0);
        await fx.Collector.SampleOnceAsync(t0, default);

        // 两分钟没有新值：状态和计数都超过新鲜度上限，视为断线冻结。
        await fx.Collector.SampleOnceAsync(t0 + 2 * Minute, default);
        Assert.Contains("超时未更新", fx.Collector.GetFreezeReason(fx.LineId));
        await using (var runtime = await fx.Runtime.CreateDbContextAsync())
        {
            var sample = Assert.Single(runtime.OeeLineSamples);
            Assert.Equal(LineState.Running, sample.State);
            Assert.Equal(10, sample.GoodCount);
            Assert.Equal(0, runtime.OeeRollups.Sum(x => x.RunMs));
            Assert.Equal(0, runtime.OeeRollups.Sum(x => x.DownMs));
            Assert.Equal(0, runtime.OeeRollups.Sum(x => x.PlannedMs));
            Assert.Equal(2 * Minute, runtime.OeeRollups.Sum(x => x.UnknownMs));
            Assert.Empty(runtime.DowntimeEvents);
            Assert.Contains(runtime.OeeExcludedIntervals, x => x.Reason == "state_stale" && x.EndTs == null);
            Assert.Contains(runtime.OeeExcludedIntervals, x => x.Reason == "count_stale" && x.EndTs == null);
        }

        // 恢复：恢复当拍仍排除 [prevTs, now)，但把断线期间 10→25 的增量计入。
        fx.Set(fx.StateTag, 1, TagQuality.Good, t0 + 3 * Minute);
        fx.Set(fx.GoodTag, 25, TagQuality.Good, t0 + 3 * Minute);
        await fx.Collector.SampleOnceAsync(t0 + 3 * Minute, default);
        fx.Set(fx.StateTag, 1, TagQuality.Good, t0 + 4 * Minute);
        fx.Set(fx.GoodTag, 25, TagQuality.Good, t0 + 4 * Minute);
        await fx.Collector.SampleOnceAsync(t0 + 4 * Minute, default);

        await using (var runtime = await fx.Runtime.CreateDbContextAsync())
        {
            Assert.Equal(Minute, runtime.OeeRollups.Sum(x => x.RunMs));
            Assert.Equal(3 * Minute, runtime.OeeRollups.Sum(x => x.UnknownMs));
            Assert.Equal(15, runtime.OeeRollups.Sum(x => x.GoodCount));
            Assert.All(runtime.OeeExcludedIntervals, x => Assert.NotNull(x.EndTs));
        }

        var report = await fx.Service.AnalyzeAsync(t0, t0 + 4 * Minute, [fx.LineId], null, null, t0 + 4 * Minute, fx.Service.Defaults(), default);
        Assert.Equal(3 * Minute, report.Kpi.ExcludedMs);
        Assert.Equal(Minute, report.Kpi.PlannedMs);
        Assert.Equal(Minute, report.Kpi.RunMs);
        Assert.Equal(1.0, report.Kpi.Availability!.Value, 6);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly SqliteConnection _configConnection;
        private readonly SqliteConnection _runtimeConnection;

        public int StateTag { get; } = 11;
        public int GoodTag { get; } = 12;
        public int RejectTag { get; } = 13;
        public int TotalTag { get; } = 14;
        public int LineId { get; private set; }
        public RealtimeCache Cache { get; }
        public IDbContextFactory<RuntimeDbContext> Runtime { get; }
        public OeeCollectorService Collector { get; }
        public OeeService Service { get; }

        private Fixture(SqliteConnection configConnection, SqliteConnection runtimeConnection,
            RealtimeCache cache, IDbContextFactory<RuntimeDbContext> runtime, OeeCollectorService collector, OeeService service)
        {
            _configConnection = configConnection;
            _runtimeConnection = runtimeConnection;
            Cache = cache;
            Runtime = runtime;
            Collector = collector;
            Service = service;
        }

        public static async Task<Fixture> CreateAsync(bool stateTag = true, string? stateMapJson = null, bool strict = false,
            long counterModulus = 0, int stateFreshnessSec = 60, int countFreshnessSec = 120,
            bool rejectTag = false, bool totalTag = false, int? productId = null)
        {
            var configConnection = new SqliteConnection("Data Source=:memory:");
            await configConnection.OpenAsync();
            var runtimeConnection = TestRuntime.Open();
            var runtime = TestRuntime.Factory(runtimeConnection);
            var configOptions = new DbContextOptionsBuilder<ConfigDbContext>().UseSqlite(configConnection).Options;
            int lineId;
            await using (var db = new ConfigDbContext(configOptions))
            {
                await db.Database.MigrateAsync();
                db.Devices.Add(new Device { Id = 7, Name = "plc", AreaId = Area.DefaultId });
                db.Tags.AddRange(
                    new Tag { Id = 11, DeviceId = 7, Name = "state" },
                    new Tag { Id = 12, DeviceId = 7, Name = "good" },
                    new Tag { Id = 13, DeviceId = 7, Name = "reject" },
                    new Tag { Id = 14, DeviceId = 7, Name = "total" });
                await db.SaveChangesAsync();
                var line = new ProductionLine
                {
                    Name = "L1",
                    AreaId = Area.DefaultId,
                    Enabled = true,
                    StateTagId = stateTag ? 11 : null,
                    StateMapJson = stateMapJson ?? """{"0":"Stopped","1":"Running"}""",
                    StateMapStrict = strict,
                    StateFreshnessSec = stateFreshnessSec,
                    CountFreshnessSec = countFreshnessSec,
                    CounterModulus = counterModulus,
                    GoodCountTagId = 12,
                    RejectCountTagId = rejectTag ? 13 : null,
                    TotalCountTagId = totalTag ? 14 : null,
                    ProductId = productId
                };
                db.ProductionProducts.AddRange(
                    new ProductionProduct { Id = 1, Name = "P1", AreaId = Area.DefaultId },
                    new ProductionProduct { Id = 2, Name = "P2", AreaId = Area.DefaultId });
                db.ProductionLines.Add(line);
                // 0→0 表示 24 小时连续班次，覆盖所有测试时刻；跨午夜日切由本地时区自然产生。
                db.ProductionShifts.Add(new ProductionShift { Name = "全天班", AreaId = Area.DefaultId, StartMinute = 0, EndMinute = 0, Days = 127, Enabled = true });
                await db.SaveChangesAsync();
                lineId = line.Id;
            }

            var cache = new RealtimeCache();
            var settings = new ScadaSettings { ShiftTimeZone = "Asia/Shanghai" };
            var collector = new OeeCollectorService(
                new ServiceCollection().BuildServiceProvider(),
                new MemoryConfigFactory(configConnection),
                runtime,
                cache,
                Options.Create(settings),
                NullLogger<OeeCollectorService>.Instance);
            var service = new OeeService(new MemoryConfigFactory(configConnection), runtime, Options.Create(settings));
            return new Fixture(configConnection, runtimeConnection, cache, runtime, collector, service) { LineId = lineId };
        }

        public void Set(int tagId, double value, TagQuality quality, long ts) =>
            Cache.Set(new TagValue(tagId, value, quality, ts));

        public async Task UpdateLineAsync(Action<ProductionLine> edit)
        {
            var options = new DbContextOptionsBuilder<ConfigDbContext>().UseSqlite(_configConnection).Options;
            await using var db = new ConfigDbContext(options);
            var line = await db.ProductionLines.SingleAsync(x => x.Id == LineId);
            edit(line);
            await db.SaveChangesAsync();
        }

        public async ValueTask DisposeAsync()
        {
            await _configConnection.DisposeAsync();
            await _runtimeConnection.DisposeAsync();
        }
    }

    private sealed class MemoryConfigFactory(SqliteConnection connection) : IDbContextFactory<ConfigDbContext>
    {
        public ConfigDbContext CreateDbContext() =>
            new(new DbContextOptionsBuilder<ConfigDbContext>().UseSqlite(connection).Options);
    }
}
