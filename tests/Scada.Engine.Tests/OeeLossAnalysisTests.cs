using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Options;
using Scada.Data;
using Scada.Engine.Oee;

namespace Scada.Engine.Tests;

// OEE 设备损失分析：已知数据 OEE/损失产量、重叠归一化、跨天跨班、微停/分类、工站瓶颈、每日排名与前后对比。
public class OeeLossAnalysisTests
{
    // 2026-02-01 00:00 北京时间
    private static readonly long T0 = new DateTimeOffset(2026, 2, 1, 0, 0, 0, TimeSpan.FromHours(8)).ToUnixTimeMilliseconds();
    private const long M = 60_000, H = 3_600_000, D = 86_400_000;

    private static OeeInterval Down(long start, long end, OeeStateKind kind, string? name = null, long? eventId = null,
        bool planned = false, string? note = null, int? reasonId = null) =>
        new(start, end, kind, reasonId, null, name ?? kind.ToString(), planned,
            RawCode: null, EventId: eventId, Source: eventId is null ? null : "manual", Note: note,
            EventIds: eventId is long id ? [id] : null);

    private static OeeInterval Run(long start, long end) => new(start, end, OeeStateKind.Running);

    private static OeeCountSlice Ct(long start, long end, double good, double reject = 0, double scrap = 0, double ideal = 10) =>
        new(start, end, good, reject, scrap, ideal, 0);

    private static OeeShiftWindow Sh(long start, long end, int id = 1, string name = "白班") => new(start, end, id, name);

    private static OeeLossReport Analyze(long from, long to, OeeLossLineInput[] lines, OeeShiftWindow[]? shifts = null,
        OeeThresholds? th = null, IReadOnlyDictionary<long, OeeLossTraceEvent>? trace = null, OeeCountSlice[]? counts = null)
    {
        var days = new List<OeeLossDayWindow>();
        for (var d = from; d < to; d += D)
            days.Add(new OeeLossDayWindow(Math.Max(d, from), Math.Min(d + D, to),
                DateTimeOffset.FromUnixTimeMilliseconds(d).ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd")));
        var windows = days.Select(x => new OeeLossTimeWindow(x.StartTs, x.EndTs, x.Label)).ToList();
        var inputs = lines.Select(l => l with
        {
            Shifts = l.Shifts.Count > 0 ? l.Shifts : (shifts ?? [Sh(from, to)]),
            Counts = counts ?? l.Counts
        }).ToList();
        return OeeLossMath.Analyze(from, to, to, inputs, days, windows, "day", th ?? new OeeThresholds(), trace);
    }

    private static OeeLossLineInput Line(int id, string name, OeeInterval[] intervals, double ideal = 10,
        int? deviceId = null, string? deviceName = null, OeeCountSlice[]? counts = null, OeeShiftWindow[]? shifts = null) =>
        new(id, name, 1, deviceId, deviceName, intervals, counts ?? [], shifts ?? [], ideal);

    [Fact]
    public void KnownProductionMatchesManualOeeWithinPointOnePercentagePoint()
    {
        var from = T0; var to = T0 + 8 * H;
        var intervals = new[]
        {
            Run(from, from + 6 * H),
            Down(from + 6 * H, from + 6 * H + 70 * M, OeeStateKind.Fault, "工站故障", 1),
            Down(from + 6 * H + 70 * M, to, OeeStateKind.Stopped, "上游缺料", 2)
        };
        var counts = new[] { Ct(from, to, good: 1620, reject: 180, ideal: 10) };
        var shifts = new[] { Sh(from, to) };
        var line = Line(1, "L1", intervals, counts: counts, shifts: shifts);
        var report = Analyze(from, to, [line]);
        var m = report.Metrics;

        // 人工计算：A = 360/480 = 0.75；P = (1800×10)/(360×60) = 0.83333；Q = 1620/1800 = 0.9 → OEE = 0.5625。
        var manual = (360.0 / 480.0) * (1800.0 * 10.0 / (360.0 * 60.0)) * (1620.0 / 1800.0);
        Assert.NotNull(m.Oee);
        Assert.True(Math.Abs(m.Oee!.Value * 100 - manual * 100) <= 0.1, $"OEE {m.Oee:P3} vs manual {manual:P3}");
        Assert.Equal(480 * M, m.PlannedMs);
        Assert.Equal(360 * M, m.RunMs);
        Assert.Equal(120 * M, m.DownMs);
        Assert.Equal(0.75, m.Availability!.Value, 6);
        Assert.Equal(0.9, m.Quality!.Value, 6);
        Assert.Equal(1620, m.Good);
        Assert.Equal(1800, m.Total);

        var kpi = OeeMath.Analyze(from, to, to, intervals, counts, shifts, new OeeThresholds());
        Assert.True(Math.Abs(kpi.Oee!.Value - m.Oee.Value) < 1e-9);
        // 停机 120min/10s = 720 件；速度损失 = 1800×(21600/18000−1) = 360 件。
        Assert.Equal(720, m.DownLossMs / 1000.0 / 10, 3); // 停机 120min / 10s = 720 件
        Assert.Equal(360, m.SpeedLostUnits, 3);
        Assert.Equal(1080, m.EstimatedLostUnits, 3); // 总损失产量 = 停机 720 + 速度 360
        Assert.Equal(60 * M, m.SpeedLossMs);
        Assert.Equal(3, report.Top3.Count);
        Assert.Equal(OeeLossKind.Fault, report.Top3[0].LossKind);
        Assert.Equal(OeeLossKind.SpeedLoss, report.Top3[1].LossKind);
        Assert.Equal(OeeLossKind.Starved, report.Top3[2].LossKind);
        Assert.Equal(420, report.Top3[0].EstimatedLostUnits, 3);
        Assert.Equal(360, report.Top3[1].EstimatedLostUnits, 3);
        Assert.Equal(300, report.Top3[2].EstimatedLostUnits, 3);
        Assert.InRange(report.Breakdown.Sum(x => x.Percent), 99.9, 100.1);
    }

    [Fact]
    public void OverlappingDowntimeIsNotDoubleCountedAndBothEventsRemainTraceable()
    {
        var from = T0; var to = T0 + H;
        var intervals = new[]
        {
            Down(from, from + 40 * M, OeeStateKind.Fault, "压装工位故障", 1),
            Down(from + 20 * M, from + 60 * M, OeeStateKind.Stopped, "上料工位缺料", 2)
        };
        var trace = new Dictionary<long, OeeLossTraceEvent>
        {
            [1] = new(1, 1, "L1", from, from + 40 * M, "Fault", "manual", null, null, "压装工位故障", false, null, null, true, "op", 40 * M),
            [2] = new(2, 1, "L1", from + 20 * M, from + 60 * M, "Stopped", "manual", null, null, "上料工位缺料", false, null, null, true, "op", 40 * M)
        };
        var report = Analyze(from, to, [Line(1, "L1", intervals)], trace: trace);

        Assert.Equal(60 * M, report.Metrics.DownLossMs);
        Assert.Equal(60 * M, report.Segments.Sum(s => s.DurationMs));
        Assert.Equal(360, report.Metrics.EstimatedLostUnits, 3); // 60min / 10s = 360 件，而不是 80min 的 480 件
        var ids = report.Segments.SelectMany(s => s.EventIds).Distinct().OrderBy(x => x).ToList();
        Assert.Equal([1L, 2L], ids);
        Assert.Equal(2, report.SourceEvents.Count);
        Assert.Contains(report.Breakdown, r => r.EventIds.Contains(1) && r.EventIds.Contains(2));
    }

    [Fact]
    public void UnknownAndPlannedDowntimeTakePriorityAndNeverBecomeLoss()
    {
        var from = T0; var to = T0 + H;
        var intervals = new[]
        {
            Down(from, from + 40 * M, OeeStateKind.Stopped, "设备故障", 1),
            Down(from + 10 * M, from + 30 * M, OeeStateKind.Unknown),
            Down(from + 20 * M, from + 60 * M, OeeStateKind.PlannedDown, "计划点检", 2, planned: true)
        };
        var report = Analyze(from, to, [Line(1, "L1", intervals)]);

        // 0–10 停机(10m) → 10–30 未知排除(20m) → 30–60 计划停机(30m)；损失只计 10 分钟。
        Assert.Equal(10 * M, report.Segments.Sum(s => s.DurationMs));
        Assert.Equal(10 * M, report.Metrics.DownLossMs);
        Assert.Equal(30 * M, report.Metrics.PlannedDownMs);
        var fault = Assert.Single(report.ByKind);
        Assert.Equal(OeeLossKind.Fault, fault.LossKind);
        Assert.Equal(10 * M, fault.DurationMs);
    }

    [Fact]
    public void CrossDayAndCrossShiftDowntimeIsSplitConsistently()
    {
        var from = T0; var to = T0 + 2 * D;
        var shifts = new[]
        {
            Sh(T0 + 8 * H, T0 + 20 * H, 1, "白班"),
            Sh(T0 + 20 * H, T0 + 32 * H, 2, "夜班"),
            Sh(T0 + 32 * H, T0 + 44 * H, 1, "白班"),
            Sh(T0 + 44 * H, T0 + 56 * H, 2, "夜班")
        };
        var intervals = new[]
        {
            Down(T0 + 23 * H + 30 * M, T0 + 24 * H + 30 * M, OeeStateKind.Fault, "压装工位故障", 1), // 23:30–00:30 跨天
            Down(T0 + 31 * H + 30 * M, T0 + 32 * H + 30 * M, OeeStateKind.Stopped, "上料工位缺料", 2) // 07:30–08:30 跨班
        };
        var report = Analyze(from, to, [Line(1, "L1", intervals, shifts: shifts)], shifts: shifts);

        Assert.Equal(120 * M, report.Segments.Sum(s => s.DurationMs));
        Assert.All(report.Segments, s => { Assert.NotNull(s.Day); Assert.NotNull(s.ShiftName); });
        Assert.Equal(2, report.DailyRankings.Count);
        var day1 = report.DailyRankings.Single(d => d.Day == "2026-02-01");
        var day2 = report.DailyRankings.Single(d => d.Day == "2026-02-02");
        Assert.Equal(30 * M, day1.DurationMs);
        Assert.Equal(90 * M, day2.DurationMs);
        Assert.Equal(30 * M, day1.Ranking.Sum(r => r.DurationMs));
        Assert.Equal(90 * M, day2.Ranking.Sum(r => r.DurationMs));
        Assert.Equal(OeeLossKind.Starved, day2.Ranking[0].LossKind);
        Assert.Equal(1, day2.Ranking[0].Rank);
        Assert.Equal(60 * M, day2.Ranking[0].DurationMs);
        var night = report.ByShift.Single(s => s.ShiftId == 2);
        var dayShift = report.ByShift.Single(s => s.ShiftId == 1);
        Assert.Equal(90 * M, night.DurationMs);
        Assert.Equal(30 * M, dayShift.DurationMs);
        Assert.Equal(120 * M, report.ByShift.Sum(s => s.DurationMs));
        Assert.Equal(120 * M, report.TimeBuckets.Sum(t => t.DurationMs));
        Assert.Equal(720, report.Metrics.EstimatedLostUnits, 3);
    }

    [Fact]
    public void LossKindsAreClassifiedFromStateAndReasonKeywords()
    {
        OeeInterval Iv(OeeStateKind kind, string name) => Down(T0, T0 + 10 * M, kind, name);

        Assert.Equal(OeeLossKind.Fault, OeeLossMath.ClassifyBase(Iv(OeeStateKind.Stopped, "设备故障")));
        Assert.Equal(OeeLossKind.Fault, OeeLossMath.ClassifyBase(Iv(OeeStateKind.Fault, "上料工位故障")));
        Assert.Equal(OeeLossKind.Starved, OeeLossMath.ClassifyBase(Iv(OeeStateKind.Stopped, "上游缺料")));
        Assert.Equal(OeeLossKind.Blocked, OeeLossMath.ClassifyBase(Iv(OeeStateKind.Stopped, "料道堵料")));
        Assert.Equal(OeeLossKind.Changeover, OeeLossMath.ClassifyBase(Iv(OeeStateKind.Stopped, "产品换型")));
        Assert.Equal(OeeLossKind.Waiting, OeeLossMath.ClassifyBase(Iv(OeeStateKind.Stopped, "等待就绪")));
        Assert.Equal(OeeLossKind.SpeedLoss, OeeLossMath.ClassifyBase(Iv(OeeStateKind.Stopped, "降速运行")));
        Assert.Equal(OeeLossKind.MicroStop, OeeLossMath.ClassifyBase(Iv(OeeStateKind.Stopped, "微停")));
        Assert.Equal(OeeLossKind.Other, OeeLossMath.ClassifyBase(Iv(OeeStateKind.Stopped, "未分类")));
        Assert.Equal(OeeLossKind.Changeover, OeeLossMath.ClassifyBase(Iv(OeeStateKind.Setup, "换线")));
    }

    [Fact]
    public void MicroStopsUseDurationThresholdButExcludeChangeoverAndSpeedLoss()
    {
        var shortWait = Down(T0, T0 + 30_000, OeeStateKind.Stopped, "等待就绪");
        var kind = OeeLossMath.ClassifyLoss(shortWait, 30_000, 120, out var source, out var micro);
        Assert.Equal(OeeLossKind.MicroStop, kind);
        Assert.Equal(OeeLossKind.Waiting, source);
        Assert.True(micro);

        var longWait = Down(T0, T0 + 5 * M, OeeStateKind.Stopped, "等待就绪");
        Assert.Equal(OeeLossKind.Waiting, OeeLossMath.ClassifyLoss(longWait, 5 * M, 120, out _, out var m2));
        Assert.False(m2);

        var shortSetup = Down(T0, T0 + 30_000, OeeStateKind.Stopped, "产品换型");
        Assert.Equal(OeeLossKind.Changeover, OeeLossMath.ClassifyLoss(shortSetup, 30_000, 120, out _, out var m3));
        Assert.False(m3);

        var explicitMicro = Down(T0, T0 + 5 * M, OeeStateKind.Stopped, "微停");
        Assert.Equal(OeeLossKind.MicroStop, OeeLossMath.ClassifyLoss(explicitMicro, 5 * M, 120, out _, out var m4));
        Assert.True(m4);

        var from = T0; var to = T0 + H;
        var intervals = new[]
        {
            Down(from + 10 * M, from + 10 * M + 30_000, OeeStateKind.Stopped, "等待就绪", 1),
            Down(from + 20 * M, from + 22 * M, OeeStateKind.Stopped, "上游缺料", 2), // 120s 恰好达到阈值
            Down(from + 30 * M, from + 35 * M, OeeStateKind.Fault, "设备故障", 3),
            Down(from + 40 * M, from + 43 * M, OeeStateKind.Stopped, "产品换型", 4),
            Down(from + 50 * M, from + 50 * M + 30_000, OeeStateKind.Fault, "设备故障", 5)
        };
        var report = Analyze(from, to, [Line(1, "L1", intervals)]);
        Assert.Equal(3, report.MicroStops.Count); // 30s 等待、120s 缺料、30s 故障
        Assert.Equal(30_000 + 120_000 + 30_000, report.MicroStops.TotalMs);
        Assert.Equal(120_000, report.MicroStops.MaxMs);
        Assert.Contains(report.Breakdown, r => r.LossKind == OeeLossKind.Changeover && !r.IsMicroStop && r.DurationMs == 3 * M);
        Assert.Contains(report.Breakdown, r => r.LossKind == OeeLossKind.MicroStop && r.SourceKind == OeeLossKind.Waiting);
        Assert.Contains(report.Breakdown, r => r.LossKind == OeeLossKind.MicroStop && r.SourceKind == OeeLossKind.Starved);
        Assert.Equal(report.MicroStops.TotalMs, report.Segments.Where(s => s.IsMicroStop).Sum(s => s.DurationMs));
    }

    [Fact]
    public void StationsDevicesBottlenecksAndTop3AreRankedByLostUnits()
    {
        var from = T0; var to = T0 + 2 * H;
        var intervals = new[]
        {
            Down(from, from + 30 * M, OeeStateKind.Fault, "压装工位故障", 1),
            Down(from + 30 * M, from + 50 * M, OeeStateKind.Stopped, "上料工位缺料", 2),
            Down(from + 50 * M, from + 60 * M, OeeStateKind.Stopped, "设备故障", 3, note: "工站=包装"),
            Down(from + 60 * M, from + 65 * M, OeeStateKind.Fault, "传感器故障", 4)
        };
        var report = Analyze(from, to, [Line(1, "L1", intervals, deviceId: 5, deviceName: "压装设备")]);

        Assert.Equal(4, report.Stations.Count);
        Assert.Equal("压装工位", report.Stations[0].Station);
        Assert.True(report.Stations[0].IsBottleneck);
        Assert.Equal(1, report.Stations[0].Rank);
        Assert.Equal(180, report.Stations[0].EstimatedLostUnits, 3);
        Assert.Equal(OeeLossKind.Fault, report.Stations[0].TopLossKind);
        var wholeLine = report.Stations.Single(s => s.Station == "L1");
        Assert.False(wholeLine.StationAttributed);
        Assert.Contains(report.DataGaps, g => g.Reason == "station_unattributed");
        Assert.Contains("包装", report.Stations.Select(s => s.Station));
        Assert.Equal("压装工位", report.Bottlenecks[0].Station);
        Assert.Equal(report.Bottlenecks.Count, Math.Min(5, report.Stations.Count));

        var device = Assert.Single(report.ByDevice);
        Assert.Equal("压装设备", device.DeviceName);
        Assert.Equal(65 * M, device.DurationMs);
        Assert.Equal(390, device.EstimatedLostUnits, 3);

        Assert.Equal(3, report.Top3.Count);
        Assert.Equal("压装工位故障", report.Top3[0].ReasonName);
        Assert.Equal("上料工位缺料", report.Top3[1].ReasonName);
        Assert.Equal("设备故障", report.Top3[2].ReasonName);
        Assert.Equal(180, report.Top3[0].EstimatedLostUnits, 3);
        Assert.Equal(120, report.Top3[1].EstimatedLostUnits, 3);
        Assert.Equal(60, report.Top3[2].EstimatedLostUnits, 3);
        Assert.True(report.Top3[0].EstimatedLostUnits >= report.Top3[1].EstimatedLostUnits);
        Assert.True(report.Top3[1].EstimatedLostUnits >= report.Top3[2].EstimatedLostUnits);
        Assert.InRange(report.Breakdown.Sum(x => x.Percent), 99.9, 100.1);
    }

    [Fact]
    public void ComparisonShowsImprovementWhenLostUnitsDrop()
    {
        var from = T0; var to = T0 + H;
        var baseline = Analyze(from, to, [Line(1, "L1",
            [Down(from, from + 60 * M, OeeStateKind.Fault, "压装工位故障", 1)])]);
        var current = Analyze(from, to, [Line(1, "L1",
        [
            Down(from, from + 30 * M, OeeStateKind.Fault, "压装工位故障", 2),
            Down(from + 30 * M, from + 35 * M, OeeStateKind.Stopped, "料道堵料", 3)
        ])]);
        var cmp = OeeLossMath.Compare(baseline, current);

        Assert.True(cmp.Improved);
        Assert.Equal(-150, cmp.LostUnitsDelta, 3);
        Assert.Equal(360, cmp.Baseline.LostUnits, 3);
        Assert.Equal(210, cmp.Current.LostUnits, 3);
        var improved = cmp.Rows.Single(r => r.ReasonName == "压装工位故障");
        Assert.Equal("improved", improved.Status);
        Assert.True(improved.Improved);
        Assert.Equal(-50, improved.ChangePercent!.Value, 3);
        var added = cmp.Rows.Single(r => r.ReasonName == "料道堵料");
        Assert.Equal("new", added.Status);
        Assert.False(added.Improved);
        Assert.Contains(cmp.ByKind, r => r.LossKind == OeeLossKind.Fault && r.Status == "improved");
        Assert.Contains(cmp.ByKind, r => r.LossKind == OeeLossKind.Blocked && r.Status == "new");
    }

    [Fact]
    public async Task ServiceLoadsTraceableEventsAndMatchesOeeAnalytics()
    {
        var t0 = new DateTimeOffset(2026, 2, 1, 10, 0, 0, TimeSpan.FromHours(8)).ToUnixTimeMilliseconds();
        await using var configConn = new SqliteConnection("Data Source=:memory:");
        await configConn.OpenAsync();
        var runtimeConn = TestRuntime.Open();
        var runtimeFactory = TestRuntime.Factory(runtimeConn);
        var configOptions = new DbContextOptionsBuilder<ConfigDbContext>().UseSqlite(configConn).Options;
        int lineId;
        await using (var db = new ConfigDbContext(configOptions))
        {
            await db.Database.MigrateAsync();
            db.Devices.Add(new Device { Id = 7, Name = "压装设备", AreaId = 1 });
            db.Tags.Add(new Tag { Id = 11, DeviceId = 7, Name = "state", AreaId = 1 });
            await db.SaveChangesAsync();
            var line = new ProductionLine
            {
                Name = "L1", AreaId = 1, Enabled = true, StateTagId = 11, StateMapJson = "{}",
                IdealCycleSec = 10, StateFreshnessSec = 60, CountFreshnessSec = 120
            };
            db.ProductionLines.Add(line);
            db.ProductionShifts.Add(new ProductionShift { Name = "全天班", AreaId = 1, StartMinute = 0, EndMinute = 0, Days = 127, Enabled = true });
            db.DowntimeReasons.AddRange(
                new DowntimeReason { Id = 1, Code = "FAULT", Name = "压装工位故障", IsPlanned = false, Enabled = true },
                new DowntimeReason { Id = 2, Code = "STARVE", Name = "上料工位缺料", IsPlanned = false, Enabled = true });
            await db.SaveChangesAsync();
            lineId = line.Id;
        }
        long ev1, ev2;
        await using (var runtime = runtimeFactory.CreateDbContext())
        {
            var e1 = new DowntimeEvent { LineId = lineId, StartTs = t0, EndTs = t0 + 40 * M, ReasonId = 1, State = LineState.Fault, Source = "manual", Note = "压力异常", Confirmed = true, CreatedBy = "op1" };
            var e2 = new DowntimeEvent { LineId = lineId, StartTs = t0 + 20 * M, EndTs = t0 + 60 * M, ReasonId = 2, State = LineState.Stopped, Source = "manual", Note = "上料报警", Confirmed = true, CreatedBy = "op2" };
            var e3 = new DowntimeEvent { LineId = lineId, StartTs = t0 - 2 * H, EndTs = t0 - 30 * M, ReasonId = 1, State = LineState.Fault, Source = "manual", Note = "基线故障", Confirmed = true, CreatedBy = "op1" };
            runtime.DowntimeEvents.AddRange(e1, e2, e3);
            runtime.ProductionCountCorrections.AddRange(
                new ProductionCountCorrection { LineId = lineId, PeriodFrom = t0, PeriodTo = t0 + 2 * H, GoodDelta = 600, Reason = "测试", CreatedBy = "test", CreatedTs = t0 },
                new ProductionCountCorrection { LineId = lineId, PeriodFrom = t0 - 2 * H, PeriodTo = t0, GoodDelta = 300, Reason = "基线", CreatedBy = "test", CreatedTs = t0 });
            await runtime.SaveChangesAsync();
            ev1 = e1.Id; ev2 = e2.Id;
        }

        var settings = new ScadaSettings { ShiftTimeZone = "Asia/Shanghai" };
        var configFactory = new MemoryConfigFactory(configConn);
        var oee = new OeeService(configFactory, runtimeFactory, Options.Create(settings));
        var loss = new OeeLossService(configFactory, runtimeFactory, Options.Create(settings), oee);
        var th = oee.Defaults();
        var report = await loss.AnalyzeAsync(t0, t0 + 2 * H, [lineId], null, null, t0 + 2 * H, th, default, t0 - 2 * H, t0);
        var analytics = await oee.AnalyzeAsync(t0, t0 + 2 * H, [lineId], null, null, t0 + 2 * H, th, default);

        Assert.NotNull(report.Metrics.Oee);
        Assert.NotNull(analytics.Kpi.Oee);
        Assert.True(Math.Abs(report.Metrics.Oee!.Value - analytics.Kpi.Oee!.Value) <= 0.001,
            $"loss OEE {report.Metrics.Oee} vs analytics {analytics.Kpi.Oee}");
        Assert.Equal(60 * M, report.Metrics.DownLossMs); // 重叠 40+40 分钟归一化为 60 分钟
        Assert.Equal(360, report.Metrics.EstimatedLostUnits, 3);
        Assert.Equal(2, report.SourceEvents.Count);
        Assert.Contains(report.SourceEvents, e => e.Id == ev1 && e.Note == "压力异常" && e.CreatedBy == "op1" && e.ReasonName == "压装工位故障");
        Assert.Contains(report.SourceEvents, e => e.Id == ev2 && e.Note == "上料报警" && e.CreatedBy == "op2" && e.Confirmed);
        var device = Assert.Single(report.ByDevice);
        Assert.Equal(7, device.DeviceId);
        Assert.Equal("压装设备", device.DeviceName);
        Assert.Equal(2, report.Stations.Count);
        Assert.Equal("压装工位", report.Bottlenecks[0].Station);
        Assert.NotEmpty(report.DailyRankings);
        Assert.NotNull(report.Comparison);
        Assert.True(report.Comparison!.Improved);
        Assert.Equal(540, report.Comparison.Baseline.LostUnits, 3);
        Assert.Equal(360, report.Comparison.Current.LostUnits, 3);
        Assert.Contains(report.Comparison.Rows, r => r.LossKind == OeeLossKind.Fault && r.Status == "improved");
        Assert.Contains(report.Comparison.Rows, r => r.LossKind == OeeLossKind.Starved && r.Status == "new");
        Assert.Equal(new[] { ev1, ev2 }.OrderBy(x => x).ToArray(), report.SourceEvents.Select(e => e.Id).OrderBy(x => x).ToArray());
    }

    private sealed class MemoryConfigFactory(SqliteConnection connection) : IDbContextFactory<ConfigDbContext>
    {
        public ConfigDbContext CreateDbContext() => new(new DbContextOptionsBuilder<ConfigDbContext>().UseSqlite(connection).Options);
    }
}