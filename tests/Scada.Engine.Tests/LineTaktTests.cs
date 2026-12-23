using Scada.Engine.LineTakt;

namespace Scada.Engine.Tests;

/// <summary>生产节拍瓶颈分析验收：5 工站示例、七类自动分析、时间守恒、瓶颈漂移与仿真/实际收益边界。</summary>
public sealed class LineTaktTests
{
    private const long T0 = 1_700_000_000_000L;

    private static StationCycleSample S(string id, long ts, double cycle,
        double? machine = null, double? starved = null, double? blocked = null,
        double? manual = null, int? repeatCount = null, double? repeatMs = null,
        bool simulated = false, bool qualityInvalid = false) =>
        new(id, ts, cycle, machine, starved, blocked, manual, repeatCount, repeatMs,
            StationCycleSample.SourceObserved, simulated, qualityInvalid);

    [Fact]
    public void ExampleFiveStationLine_IdentifiesTightenAsConstraintAndUpstreamWaiting()
    {
        var defs = LineTaktConfigStore.Example();
        var samples = LineTaktConfigStore.ExampleSamples();
        var report = LineTaktService.AnalyzeOffline(defs, samples, T0, T0 + 1_000_000, T0 + 1_000_000);

        Assert.True(report.ReadOnly);
        Assert.Equal(5, report.Stations.Count);
        Assert.Equal(200, report.TotalSamples);
        Assert.Equal(0, report.RejectedSamples);

        // 约束工站 = 拧紧（剔除上游缺料后有效占用最高），且原始均值/P95 最大同样是拧紧。
        Assert.Equal("tighten", report.Bottleneck.ConstraintStationId);
        Assert.Equal("拧紧", report.Bottleneck.ConstraintStationName);
        Assert.Equal("tighten", report.Bottleneck.RawMaxCycleStationId);
        Assert.Equal("tighten", report.Bottleneck.P95MaxStationId);
        Assert.Equal("observed-full", report.Bottleneck.Confidence);
        Assert.Equal("effective-cycle-primary", report.Bottleneck.Basis);

        var tighten = report.Stats.Single(x => x.StationId == "tighten");
        Assert.Equal(1.0, tighten.RepeatActionRate!.Value, 3);
        Assert.Equal(1200, tighten.MeanRepeatActionMs!.Value, 1);
        Assert.True(tighten.P95CycleMs > 15_000 && tighten.P95CycleMs < 16_000);

        var vision = report.Stats.Single(x => x.StationId == "vision");
        var unload = report.Stats.Single(x => x.StationId == "unload");
        Assert.Equal(StationCycleStats.JudgementWaitingUpstream, vision.Judgement);
        Assert.Equal(StationCycleStats.JudgementWaitingUpstream, unload.Judgement);
        Assert.Equal(5_800, vision.MeanStarvedMs!.Value, 1);
        Assert.Equal(5_200, unload.MeanStarvedMs!.Value, 1);

        // 上游缺料归因指向拧紧，且给出 derived 依据而非凭空断言。
        Assert.Contains(report.Bottleneck.UpstreamStarvation, x =>
            x.StationId == "vision" && x.LikelyConstraintStationId == "tighten" && x.Basis == "derived");
        Assert.Contains(report.Bottleneck.UpstreamStarvation, x =>
            x.StationId == "unload" && x.LikelyConstraintStationId == "tighten");

        // 七类自动分析均有可追溯输出：瓶颈、上游缺料、设备自身动作、人工等待、异常重复动作、波动、产能空间。
        Assert.Contains(report.Stats, x => x.MeanMachineMs is > 0);
        Assert.Equal(2_100, report.Stats.Single(x => x.StationId == "load").MeanManualWaitMs!.Value, 1);
        Assert.Contains(report.Recommendations, x => x.Category == "bottleneck_cycle" && x.StationId == "tighten");
        Assert.Contains(report.Recommendations, x => x.Category == "repeat_action" && x.StationId == "tighten");
        Assert.Contains(report.Recommendations, x => x.Category == "upstream_starvation");
        Assert.Contains(report.Capacity.Scenarios, x => x.Id == "eliminate-repeat-action");
        Assert.True(report.Capacity.TheoreticalUpperBoundPercent > 0);
        Assert.NotEmpty(report.Capacity.ValidationPlan);
        Assert.NotEmpty(report.Capacity.RealizationRisks);
    }

    [Fact]
    public void CapacityGain_IsSimulationEstimateNeverExceedsTheoreticalBoundAndClearlySeparatedFromActual()
    {
        var defs = LineTaktConfigStore.Example();
        var report = LineTaktService.AnalyzeOffline(defs, LineTaktConfigStore.ExampleSamples());

        Assert.Equal(LineTaktReport.EstimateIsSimulation, report.Capacity.EstimateKind);
        Assert.Contains("不是已实现的现场收益", report.Capacity.EstimateVsActualNote);
        Assert.Contains("仿真估算", report.PrecisionNote);
        Assert.NotEmpty(report.Capacity.Scenarios);
        foreach (var sc in report.Capacity.Scenarios)
        {
            Assert.Equal(LineTaktReport.EstimateIsSimulation, sc.EstimateKind);
            Assert.True(sc.SimulatedUnitsPerHour <= report.Capacity.TheoreticalMaxUnitsPerHour + 1e-6,
                $"{sc.Id} 超出理论上限");
            Assert.True(sc.GainPercent <= sc.TheoreticalUpperBoundPercent + 1e-6,
                $"{sc.Id} 收益超出理论空间");
            Assert.NotEmpty(sc.Assumptions);
            Assert.NotEmpty(sc.EvidenceStationIds);
        }
        Assert.DoesNotContain(report.Capacity.Scenarios,
            sc => sc.EstimateKind == LineTaktReport.EstimateIsActual);
        foreach (var rec in report.Recommendations)
        {
            Assert.Equal("observed", rec.FindingBasis);
            Assert.NotEmpty(rec.Evidences);
            Assert.NotEmpty(rec.ValidationMethod);
            if (rec.EstimatedGainPercent is not null)
                Assert.Equal("simulation-estimate", rec.EstimateKind);
        }
    }

    [Fact]
    public void TimeConservation_AndMissingDecomposition_AreExplicitNeverAssumedZero()
    {
        var defs = new[]
        {
            new StationDefinition("s1", "工位1", 1, 10_000),
            new StationDefinition("s2", "工位2", 2, 10_000)
        };
        var samples = new[]
        {
            S("s1", T0, 10_000, machine: 6_000, starved: 1_000, blocked: 0, manual: 3_000, repeatCount: 0, repeatMs: 0),
            S("s1", T0 + 100, 10_000, machine: 6_000, starved: 1_000, blocked: 0, manual: 2_000, repeatCount: 0, repeatMs: 0), // 残差 1000ms
            S("s2", T0, 10_000) // 未分解：所有分量 null
        };
        var report = LineTaktService.AnalyzeOffline(defs, samples);

        var s1 = report.Stats.Single(x => x.StationId == "s1");
        Assert.Equal(500, s1.MeanUnattributedMs!.Value, 1);
        Assert.Contains(s1.DataGaps, g => g.Contains("时间守恒残差"));
        Assert.Equal(9_000, s1.MeanOccupiedCycleMs, 1); // 10s - 1s 缺料

        var s2 = report.Stats.Single(x => x.StationId == "s2");
        Assert.Null(s2.MeanMachineMs);
        Assert.Null(s2.MeanStarvedMs);
        Assert.Null(s2.MeanBlockedMs);
        Assert.Null(s2.MeanManualWaitMs);
        Assert.Equal(StationCycleStats.BasisNoDecomposition, s2.Basis);
        Assert.Equal("no-decomposition", report.Bottleneck.Confidence);
        Assert.Equal("raw-cycle-fallback", report.Bottleneck.Basis);
        Assert.Contains("置信度低", report.Bottleneck.Explanation);
    }

    [Fact]
    public void DownstreamBlocking_AndManualWait_AreClassifiedWithAttribution()
    {
        var defs = new[]
        {
            new StationDefinition("s1", "上料", 1, 10_000),
            new StationDefinition("s2", "人工装配", 2, 10_000)
        };
        var samples = new List<StationCycleSample>();
        for (var i = 0; i < 10; i++)
        {
            var ts = T0 + i * 1000L;
            samples.Add(S("s1", ts, 10_000, machine: 4_000, starved: 0, blocked: 6_000, manual: 0, repeatCount: 0, repeatMs: 0));
            samples.Add(S("s2", ts, 10_000, machine: 5_000, starved: 0, blocked: 0, manual: 5_000, repeatCount: 0, repeatMs: 0));
        }
        var report = LineTaktService.AnalyzeOffline(defs, samples);

        Assert.Equal(StationCycleStats.JudgementWaitingDownstream, report.Stats[0].Judgement);
        Assert.Equal(StationCycleStats.JudgementManualWait, report.Stats[1].Judgement);
        Assert.Equal("s2", report.Bottleneck.ConstraintStationId);
        Assert.Contains(report.Bottleneck.DownstreamBlocking, x =>
            x.StationId == "s1" && x.LikelyConstraintStationId == "s2" && x.MeanWaitMs == 6_000);
        Assert.Contains(report.Recommendations, x => x.Category == "downstream_blocking" && x.StationId == "s1");
        Assert.Contains(report.Recommendations, x => x.Category == "manual_wait" && x.StationId == "s2");
    }

    [Fact]
    public void ImprovementScenario_RevealsBottleneckShiftAndCappedByTheoreticalBound()
    {
        var defs = new[]
        {
            new StationDefinition("a", "工位A", 1, 10_000, TargetCycleMs: 10_500),
            new StationDefinition("b", "工位B", 2, 11_500)
        };
        var samples = new[]
        {
            S("a", T0, 12_000, machine: 12_000, starved: 0, blocked: 0, manual: 0, repeatCount: 0, repeatMs: 0),
            S("b", T0, 11_500, machine: 11_500, starved: 0, blocked: 0, manual: 0, repeatCount: 0, repeatMs: 0)
        };
        var report = LineTaktService.AnalyzeOffline(defs, samples);

        Assert.Equal("a", report.Bottleneck.ConstraintStationId);
        Assert.Equal(12_000, report.Bottleneck.ConstraintOccupiedMs);
        Assert.Equal(300, report.Capacity.BaselineUnitsPerHour!.Value, 3);
        Assert.Equal(3_600_000.0 / 11_500, report.Capacity.TheoreticalMaxUnitsPerHour!.Value, 3);

        var standard = report.Capacity.Scenarios.Single(x => x.Id == "constraint-to-standard");
        Assert.Equal("b", standard.NewBottleneckStationId);
        Assert.True(standard.BottleneckShifted);
        Assert.Equal(report.Capacity.TheoreticalMaxUnitsPerHour!.Value, standard.SimulatedUnitsPerHour, 3);
        Assert.Equal("capped-by-theoretical-bound", standard.Confidence);

        var target = report.Capacity.Scenarios.Single(x => x.Id == "constraint-to-target");
        Assert.Equal("b", target.NewBottleneckStationId);
        Assert.True(target.SimulatedUnitsPerHour <= report.Capacity.TheoreticalMaxUnitsPerHour + 1e-6);
        Assert.Equal("b", report.Bottleneck.NextBottleneckAfterImprovementId);
    }

    [Fact]
    public void InvalidSamples_AreRejectedAndCounted()
    {
        var defs = new[] { new StationDefinition("s1", "工位1", 1, 10_000) };
        var samples = new[]
        {
            S("s1", T0, 10_000, machine: 10_000, starved: 0, blocked: 0, manual: 0, repeatCount: 0, repeatMs: 0),
            S("s1", T0 + 1, 12_000, simulated: true),
            S("s1", T0 + 2, 12_000, qualityInvalid: true),
            S("s1", T0 + 3, -1),
            S("s1", T0 + 4, 11_000, machine: 11_000, starved: 0, blocked: 0, manual: 0, repeatCount: 0, repeatMs: 0)
        };
        var report = LineTaktService.AnalyzeOffline(defs, samples);
        Assert.Equal(2, report.TotalSamples);
        Assert.Equal(3, report.RejectedSamples);
        Assert.Equal(10_500, report.Stats[0].MeanCycleMs, 1);
        Assert.Contains(report.DataGaps, g => g.Contains("剔除无效样本 3 条"));
    }

    [Fact]
    public void ConfigStore_RoundTripHotReloadAndValidation()
    {
        var dir = Path.Combine(Path.GetTempPath(), "scada-line-takt-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "line-takt.json");
            var store = new LineTaktConfigStore(path);
            Assert.Empty(store.Load());
            Assert.False(store.HasChanged());

            var defs = LineTaktConfigStore.Example();
            store.Save(defs);
            Assert.False(store.HasChanged());
            var loaded = store.Load();
            Assert.Equal(defs.Count, loaded.Count);
            Assert.Equal(12_000, loaded.Single(x => x.Id == "tighten").StandardCycleMs);
            Assert.False(store.HasChanged());

            File.AppendAllText(path, " ");
            Assert.True(store.HasChanged());
            store.Load();

            Assert.Throws<ArgumentException>(() => store.Save([defs[0] with { StandardCycleMs = 0 }]));
            Assert.Throws<ArgumentException>(() => store.Save([defs[0], defs[0]]));
            Assert.Throws<ArgumentException>(() => store.Save([defs[0] with { Sequence = 2 }, defs[1]]));
            Assert.All(defs, d => Assert.Equal("", d.Validate()));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Service_ObserveAnalyzeWindowAndOfflinePurity()
    {
        var dir = Path.Combine(Path.GetTempPath(), "scada-line-takt-svc-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "line-takt.json");
            new LineTaktConfigStore(path).Save(LineTaktConfigStore.Example());
            var service = new LineTaktService(new LineTaktOptions { ConfigPath = path }, new LineTaktConfigStore(path));
            Assert.Equal(5, service.Definitions.Count);
            service.ObserveRange(LineTaktConfigStore.ExampleSamples());
            Assert.Equal(200, service.SampleCount);

            var first = service.Analyze(T0, T0 + 10_000);
            var all = service.Analyze();
            Assert.True(first.TotalSamples < all.TotalSamples);
            Assert.Equal("tighten", all.Bottleneck.ConstraintStationId);

            var offline = LineTaktService.AnalyzeOffline(LineTaktConfigStore.Example(), LineTaktConfigStore.ExampleSamples());
            Assert.Equal(offline.TotalSamples, service.SampleCount); // 试算未改变服务缓冲
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    // ---------- 评审问题 3：时间范围一致性、跨班次/跨日/跨月、重复样本、历史持久化 ----------

    private static long Local(int year, int month, int day, int hour, int minute, int second = 0) =>
        new DateTimeOffset(year, month, day, hour, minute, second, TimeSpan.FromHours(8)).ToUnixTimeMilliseconds();

    private static void AssertSameReport(LineTaktReport a, LineTaktReport b)
    {
        Assert.Equal(a.From, b.From);
        Assert.Equal(a.To, b.To);
        Assert.Equal(a.TotalSamples, b.TotalSamples);
        Assert.Equal(a.RejectedSamples, b.RejectedSamples);
        Assert.Equal(a.Bottleneck.ConstraintStationId, b.Bottleneck.ConstraintStationId);
        Assert.Equal(a.Bottleneck.ConstraintStationName, b.Bottleneck.ConstraintStationName);
        Assert.Equal(a.Bottleneck.ConstraintOccupiedMs, b.Bottleneck.ConstraintOccupiedMs);
        Assert.Equal(a.Bottleneck.Basis, b.Bottleneck.Basis);
        Assert.Equal(a.Stats.Count, b.Stats.Count);
        for (var i = 0; i < a.Stats.Count; i++)
        {
            Assert.Equal(a.Stats[i].StationId, b.Stats[i].StationId);
            Assert.Equal(a.Stats[i].SampleCount, b.Stats[i].SampleCount);
            Assert.Equal(a.Stats[i].MeanCycleMs, b.Stats[i].MeanCycleMs);
            Assert.Equal(a.Stats[i].P95CycleMs, b.Stats[i].P95CycleMs);
            Assert.Equal(a.Stats[i].P99CycleMs, b.Stats[i].P99CycleMs);
            Assert.Equal(a.Stats[i].MeanOccupiedCycleMs, b.Stats[i].MeanOccupiedCycleMs);
            Assert.Equal(a.Stats[i].Judgement, b.Stats[i].Judgement);
        }
    }

    [Fact]
    public void OnlineAndOffline_WithSameSamplesAndRange_AreIdentical_AndMorningIsNotMixedWithAfternoon()
    {
        // 用户给出的例子：上午 10s、下午 15s；只分析上午时得到的结果必须是 10s，而不是全天混合后的 12.5s。
        var defs = new[]
        {
            new StationDefinition("s1", "工站1", 1, 10_000),
            new StationDefinition("s2", "工站2", 2, 10_000)
        };
        var samples = new List<StationCycleSample>();
        for (var i = 0; i < 10; i++)
        {
            var jitter = ((i % 5) - 2) * 100.0;
            var morning = Local(2026, 12, 23, 8, 0) + i * 10 * 60_000L;   // 08:00 ~ 09:30
            samples.Add(S("s1", morning, 10_000 + jitter));                 // 上午瓶颈 s1
            samples.Add(S("s2", morning, 9_000 + jitter));
            var afternoon = Local(2026, 12, 23, 13, 0) + i * 10 * 60_000L; // 13:00 ~ 14:30
            samples.Add(S("s1", afternoon, 15_000 + jitter));
            samples.Add(S("s2", afternoon, 16_000 + jitter));               // 下午瓶颈 s2
        }
        var morningFrom = Local(2026, 12, 23, 8, 0);
        var morningTo = Local(2026, 12, 23, 12, 0);
        var afternoonFrom = Local(2026, 12, 23, 13, 0);
        var afternoonTo = Local(2026, 12, 23, 17, 0);

        using var dir = new TempDir("scada-line-takt-range-");
        var path = Path.Combine(dir.Path, "line-takt.json");
        new LineTaktConfigStore(path).Save(defs);
        var service = new LineTaktService(
            new LineTaktOptions { ConfigPath = path, PersistSamples = false }, new LineTaktConfigStore(path));
        service.ObserveRange(samples);

        // 在线（全天缓冲 + 时间范围过滤）与离线（原始样本 + 相同时间范围）必须完全一致。
        var onlineMorning = service.Analyze(morningFrom, morningTo, T0);
        var offlineMorning = LineTaktService.AnalyzeOffline(defs, samples, morningFrom, morningTo, T0);
        AssertSameReport(onlineMorning, offlineMorning);
        Assert.Equal(20, onlineMorning.TotalSamples);
        Assert.Equal(10_000, onlineMorning.Stats.Single(x => x.StationId == "s1").MeanCycleMs, 3);
        Assert.Equal(9_000, onlineMorning.Stats.Single(x => x.StationId == "s2").MeanCycleMs, 3);
        Assert.True(onlineMorning.Stats.Single(x => x.StationId == "s1").P95CycleMs < 12_000);
        Assert.Equal("s1", onlineMorning.Bottleneck.ConstraintStationId);
        Assert.Equal(morningFrom, onlineMorning.From);
        Assert.Equal(morningTo, onlineMorning.To);

        var onlineAfternoon = service.Analyze(afternoonFrom, afternoonTo, T0);
        var offlineAfternoon = LineTaktService.AnalyzeOffline(defs, samples, afternoonFrom, afternoonTo, T0);
        AssertSameReport(onlineAfternoon, offlineAfternoon);
        Assert.Equal(20, onlineAfternoon.TotalSamples);
        Assert.Equal(15_000, onlineAfternoon.Stats.Single(x => x.StationId == "s1").MeanCycleMs, 3);
        Assert.Equal(16_000, onlineAfternoon.Stats.Single(x => x.StationId == "s2").MeanCycleMs, 3);
        Assert.Equal("s2", onlineAfternoon.Bottleneck.ConstraintStationId);

        // 无时间范围时两者同样一致，且全天缺失过滤的旧问题不再出现（全天均值 12.5s 仅在全天范围出现）。
        var onlineAll = service.Analyze(null, null, T0);
        var offlineAll = LineTaktService.AnalyzeOffline(defs, samples, null, null, T0);
        AssertSameReport(onlineAll, offlineAll);
        Assert.Equal(40, onlineAll.TotalSamples);
        Assert.Equal(12_500, onlineAll.Stats.Single(x => x.StationId == "s1").MeanCycleMs, 3);

        // from 晚于 to 在线、离线一致拒绝，不静默返回空报告。
        Assert.Throws<ArgumentException>(() => service.Analyze(morningTo, morningFrom));
        Assert.Throws<ArgumentException>(() => LineTaktService.AnalyzeOffline(defs, samples, morningTo, morningFrom));
    }

    [Fact]
    public void TimeRangeBoundaries_AreInclusive_AndSingleSidedBoundsUseSampleExtremes()
    {
        var defs = new[] { new StationDefinition("s1", "工位1", 1, 10_000) };
        var samples = new[]
        {
            S("s1", 1_000, 10_000),
            S("s1", 2_000, 20_000),
            S("s1", 3_000, 30_000)
        };

        var mid = LineTaktService.AnalyzeOffline(defs, samples, 2_000, 3_000, T0);
        var online = LineTaktService.AnalyzeOffline(defs, samples, 2_000, 3_000, T0);
        Assert.Equal(2, mid.TotalSamples);
        Assert.Equal(25_000, mid.Stats[0].MeanCycleMs, 3);
        Assert.Equal(20_000, mid.Stats[0].MinCycleMs, 3);
        Assert.Equal(30_000, mid.Stats[0].MaxCycleMs, 3);
        Assert.Equal(29_500, mid.Stats[0].P95CycleMs, 3);
        AssertSameReport(mid, online);

        var fromOnly = LineTaktService.AnalyzeOffline(defs, samples, 2_000, null, T0);
        Assert.Equal(2_000, fromOnly.From);
        Assert.Equal(3_000, fromOnly.To);
        Assert.Equal(2, fromOnly.TotalSamples);

        var toOnly = LineTaktService.AnalyzeOffline(defs, samples, null, 2_000, T0);
        Assert.Equal(1_000, toOnly.From);
        Assert.Equal(2_000, toOnly.To);
        Assert.Equal(2, toOnly.TotalSamples);
    }

    [Fact]
    public void DuplicateSamples_AreIdentifiedDeduplicated_AndOnlineImportIsIdempotent()
    {
        var defs = new[] { new StationDefinition("s1", "工位1", 1, 10_000) };
        var baseSamples = Enumerable.Range(0, 10)
            .Select(i => S("s1", T0 + i * 1000, 10_000 + i * 100)).ToArray();
        var raw = new List<StationCycleSample>(baseSamples)
        {
            baseSamples[3],                                  // 完全重复
            baseSamples[5],                                  // 完全重复
            baseSamples[7] with { CycleMs = 9_000 }          // 同工站同时间戳但内容不一致，后出现者覆盖
        };

        var offline = LineTaktService.AnalyzeOffline(defs, raw, T0, T0 + 9_000, T0 + 9_000);
        Assert.Equal(10, offline.TotalSamples);
        Assert.Equal(3, offline.DuplicateSamples);
        Assert.Equal(1, offline.ConflictingDuplicateGroups);
        Assert.Equal(3, offline.DuplicateGroups.Count);
        Assert.Equal(3, offline.Stats[0].DuplicateSamples);
        Assert.Contains(offline.DuplicateGroups, g => g.Ts == baseSamples[7].Ts && g.Conflicting &&
            g.KeptCycleMs == 9_000 && g.Count == 2 && g.ConflictingCycleMs.Contains(10_700));
        Assert.Contains(offline.DataGaps, g => g.Contains("识别并去重重复节拍样本 3 条"));
        Assert.Contains(offline.DataGaps, g => g.Contains("1 组重复样本内容不一致"));

        var expectedCycles = baseSamples.Select((s, i) => i == 7 ? 9_000 : s.CycleMs).ToArray();
        Assert.Equal(expectedCycles.Average(), offline.Stats[0].MeanCycleMs, 3);
        Assert.Equal(LineTaktMath.Percentile(expectedCycles, 0.95), offline.Stats[0].P95CycleMs, 3);

        using var dir = new TempDir("scada-line-takt-dup-");
        var path = Path.Combine(dir.Path, "line-takt.json");
        new LineTaktConfigStore(path).Save(defs);
        var service = new LineTaktService(
            new LineTaktOptions { ConfigPath = path, PersistSamples = false }, new LineTaktConfigStore(path));
        var first = service.ObserveRange(raw);
        Assert.Equal(13, first.Received);
        Assert.Equal(10, first.Imported);
        Assert.Equal(0, first.Replaced);
        Assert.Equal(3, first.Duplicates); // 2 条完全重复 + 1 条同键冲突的多余行
        Assert.Equal(10, first.TotalSampleCount);
        Assert.Equal(10, service.SampleCount);

        // 在线分析已清洗为每工站每时间戳一条，与离线对原始样本去重后的核心统计结果一致。
        var online = service.Analyze(T0, T0 + 9_000, T0 + 9_000);
        Assert.Equal(offline.TotalSamples, online.TotalSamples);
        Assert.Equal(offline.Stats[0].MeanCycleMs, online.Stats[0].MeanCycleMs, 3);
        Assert.Equal(offline.Stats[0].P95CycleMs, online.Stats[0].P95CycleMs, 3);
        Assert.Equal(offline.Bottleneck.ConstraintStationId, online.Bottleneck.ConstraintStationId);

        // 重复导入同一批数据：幂等，不产生重复样本，也不重复占用历史容量。
        var second = service.ObserveRange(raw);
        Assert.Equal(13, second.Received);
        Assert.Equal(0, second.Imported);
        Assert.Equal(0, second.Replaced);
        Assert.Equal(13, second.Duplicates);
        Assert.Equal(10, service.SampleCount);
    }

    [Fact]
    public void PeriodAnalysis_SplitsAcrossShiftDayAndMonthBoundaries()
    {
        var defs = new[]
        {
            new StationDefinition("s1", "工站1", 1, 10_000),
            new StationDefinition("s2", "工站2", 2, 10_000)
        };
        var shifts = new[]
        {
            new LineTaktShiftDefinition("day", "白班", 8 * 60, 20 * 60),
            new LineTaktShiftDefinition("night", "夜班", 20 * 60, 8 * 60) // 跨零点
        };
        var samples = new List<StationCycleSample>();
        void AddAt(long ts, double s1, double s2)
        {
            samples.Add(S("s1", ts, s1));
            samples.Add(S("s2", ts, s2));
        }
        AddAt(Local(2026, 12, 31, 9, 0), 10_000, 9_000);   // 12-31 白班
        AddAt(Local(2026, 12, 31, 21, 0), 11_000, 12_000); // 12-31 夜班
        AddAt(Local(2026, 12, 31, 23, 50), 11_000, 12_000);
        AddAt(Local(2027, 1, 1, 0, 30), 12_000, 11_000);   // 跨日且仍属 12-31 夜班
        AddAt(Local(2027, 1, 1, 7, 30), 12_000, 10_000);
        AddAt(Local(2027, 1, 1, 8, 30), 9_000, 8_000);     // 1-1 白班
        var from = Local(2026, 12, 31, 0, 0);
        var to = Local(2027, 1, 1, 23, 59, 59);

        var shiftReport = LineTaktService.AnalyzeOfflineByPeriod(defs, samples, from, to,
            LineTaktGranularity.Shift, shifts, "Asia/Shanghai", T0);
        Assert.Equal("Asia/Shanghai", shiftReport.TimeZoneId);
        Assert.Equal(12, shiftReport.Overall.TotalSamples);
        var night = shiftReport.Periods.Single(p => p.Key == "shift:2026-12-31:night");
        Assert.Equal("2026-12-31 夜班", night.Label);
        Assert.Equal(8, night.SampleCount); // 21:00、23:50、次日 00:30、07:30 各 2 工站
        Assert.Equal("s1", night.BottleneckStationId);
        Assert.Equal(11_500, night.LineCycleMs!.Value, 3); // s1 夜班均值 11.5s > s2 11.25s
        Assert.Equal(2, shiftReport.Periods.Single(p => p.Key == "shift:2026-12-31:day").SampleCount);
        Assert.Equal("2026-12-31 白班", shiftReport.Periods.Single(p => p.Key == "shift:2026-12-31:day").Label);
        Assert.Equal(2, shiftReport.Periods.Single(p => p.Key == "shift:2027-01-01:day").SampleCount);
        Assert.Equal(12, shiftReport.Periods.Sum(p => p.SampleCount));
        Assert.Equal(0, shiftReport.UnassignedSamples);

        var dayReport = LineTaktService.AnalyzeOfflineByPeriod(defs, samples, from, to,
            LineTaktGranularity.Day, null, "Asia/Shanghai", T0);
        Assert.Equal(2, dayReport.Periods.Count);
        Assert.Equal("2026-12-31", dayReport.Periods[0].Label);
        Assert.Equal(6, dayReport.Periods[0].SampleCount);
        Assert.Equal("2027-01-01", dayReport.Periods[1].Label);
        Assert.Equal(6, dayReport.Periods[1].SampleCount);
        Assert.Equal(12, dayReport.Periods.Sum(p => p.SampleCount));

        var monthReport = LineTaktService.AnalyzeOfflineByPeriod(defs, samples, from, to,
            LineTaktGranularity.Month, null, "Asia/Shanghai", T0);
        Assert.Equal(2, monthReport.Periods.Count);
        Assert.Equal("month:2026-12", monthReport.Periods[0].Key);
        Assert.Equal(6, monthReport.Periods[0].SampleCount);
        Assert.Equal("month:2027-01", monthReport.Periods[1].Key);
        Assert.Equal(6, monthReport.Periods[1].SampleCount);

        // 在线周期分析与离线结果一致。
        using var dir = new TempDir("scada-line-takt-period-");
        var path = Path.Combine(dir.Path, "line-takt.json");
        new LineTaktConfigStore(path).Save(defs);
        var service = new LineTaktService(
            new LineTaktOptions { ConfigPath = path, PersistSamples = false }, new LineTaktConfigStore(path));
        service.ObserveRange(samples);
        var onlineMonth = service.AnalyzeByPeriod(from, to, LineTaktGranularity.Month, null, "Asia/Shanghai", T0);
        Assert.Equal(monthReport.Periods.Select(p => (p.Key, p.SampleCount, p.BottleneckStationId)),
            onlineMonth.Periods.Select(p => (p.Key, p.SampleCount, p.BottleneckStationId)));
        AssertSameReport(monthReport.Overall, onlineMonth.Overall);

        Assert.Throws<ArgumentException>(() => LineTaktService.AnalyzeOfflineByPeriod(defs, samples, from, to,
            "week", null, "Asia/Shanghai", T0));
        Assert.Throws<ArgumentException>(() => LineTaktService.AnalyzeOfflineByPeriod(defs, samples, from, to,
            LineTaktGranularity.Day, null, "Mars/Phobos", T0));
        Assert.Throws<ArgumentException>(() => LineTaktService.AnalyzeOfflineByPeriod(defs, samples, from, to,
            LineTaktGranularity.Shift, [new LineTaktShiftDefinition("", "", -1, 2000)], "Asia/Shanghai", T0));
        Assert.Throws<ArgumentException>(() => LineTaktService.AnalyzeOfflineByPeriod(defs, samples, from, to,
            LineTaktGranularity.Day, null, "Asia/Shanghai", T0, new LineTaktOptions { MaxPeriodBuckets = 1 }));
    }

    [Fact]
    public void HistoryPersistence_RestoresAcrossRestart_ReimportsIdempotently_AndRepairsCorruptedTail()
    {
        var defs = LineTaktConfigStore.Example();
        var samples = LineTaktConfigStore.ExampleSamples();
        using var dir = new TempDir("scada-line-takt-history-");
        var path = Path.Combine(dir.Path, "line-takt.json");
        new LineTaktConfigStore(path).Save(defs);
        var options = new LineTaktOptions { ConfigPath = path }; // 默认开启历史持久化

        var first = new LineTaktService(options, new LineTaktConfigStore(path));
        Assert.Equal(Path.Combine(dir.Path, "line-takt-samples.jsonl"), first.HistoryPath);
        var imported = first.ObserveRange(samples);
        Assert.Equal(200, imported.Imported);
        Assert.Equal(200, imported.Persisted);
        Assert.Equal(200, first.SampleCount);
        Assert.True(File.Exists(first.HistoryPath!));
        var before = first.Analyze(T0, T0 + 1_000_000, T0 + 1_000_000);

        // 重启：加载历史文件后继续分析，结果与重启前完全一致。
        var restarted = new LineTaktService(options, new LineTaktConfigStore(path));
        Assert.Equal(200, restarted.SampleCount);
        var after = restarted.Analyze(T0, T0 + 1_000_000, T0 + 1_000_000);
        AssertSameReport(before, after);

        // 重启后重复导入同一批样本：全部识别为重复，不重复计数。
        var reimport = restarted.ObserveRange(samples);
        Assert.Equal(0, reimport.Imported);
        Assert.Equal(0, reimport.Replaced);
        Assert.Equal(200, reimport.Duplicates);
        Assert.Equal(200, restarted.SampleCount);

        // 重启后继续写入新样本，再次重启仍然保留。
        var extra = new StationCycleSample("load", T0 + 1_000_000, 8_500,
            MachineMs: 6_400, StarvedMs: 0, BlockedMs: 0, ManualWaitMs: 2_100,
            RepeatActionCount: 0, RepeatActionMs: 0, Source: StationCycleSample.SourceObserved);
        restarted.Observe(extra);
        var third = new LineTaktService(options, new LineTaktConfigStore(path));
        Assert.Equal(201, third.SampleCount);
        var loadStats = third.Analyze(T0, T0 + 1_000_000, T0 + 1_000_000).Stats.Single(x => x.StationId == "load");
        Assert.Equal(41, loadStats.SampleCount);

        // 模拟进程崩溃留下半行 JSON：加载跳过损坏行，并原子重写修复历史文件。
        File.AppendAllText(third.HistoryPath!, "{\"stationId\":\"load\",\"ts\":");
        var repaired = new LineTaktService(options, new LineTaktConfigStore(path));
        Assert.Equal(201, repaired.SampleCount);
        Assert.Equal(1, repaired.HistoryDiagnostics.CorruptedLines);
        var clean = new LineTaktService(options, new LineTaktConfigStore(path));
        Assert.Equal(0, clean.HistoryDiagnostics.CorruptedLines);
        Assert.Equal(201, clean.SampleCount);
        // 修复后的文件可继续追加并被下次启动读取。
        clean.Observe(new StationCycleSample("load", T0 + 1_001_000, 8_600,
            MachineMs: 6_500, StarvedMs: 0, BlockedMs: 0, ManualWaitMs: 2_100,
            RepeatActionCount: 0, RepeatActionMs: 0, Source: StationCycleSample.SourceObserved));
        var final = new LineTaktService(options, new LineTaktConfigStore(path));
        Assert.Equal(202, final.SampleCount);
        Assert.Equal(0, final.HistoryDiagnostics.CorruptedLines);
    }

    [Fact]
    public void HistoryRetention_KeepsLatestPerStationAcrossRestart_AndCanBeDisabled()
    {
        var defs = new[] { new StationDefinition("s1", "工位1", 1, 10_000) };
        using var dir = new TempDir("scada-line-takt-retention-");
        var path = Path.Combine(dir.Path, "line-takt.json");
        new LineTaktConfigStore(path).Save(defs);
        var options = new LineTaktOptions { ConfigPath = path, MaxSamplesPerStation = 5 };
        var service = new LineTaktService(options, new LineTaktConfigStore(path));
        var input = Enumerable.Range(0, 12).Select(i => S("s1", T0 + i * 1000, 10_000 + i * 100)).ToArray();
        var result = service.ObserveRange(input);
        Assert.Equal(12, result.Imported);
        Assert.Equal(7, result.Evicted);
        Assert.Equal(5, service.SampleCount);
        var report = service.Analyze(T0, T0 + 11_000, T0 + 12_000);
        Assert.Equal(5, report.TotalSamples);
        Assert.Equal(10_900, report.Stats[0].MeanCycleMs, 3); // 保留最新的 10700..11100

        var restarted = new LineTaktService(options, new LineTaktConfigStore(path));
        Assert.Equal(5, restarted.SampleCount);
        Assert.Equal(5, restarted.Analyze(T0, T0 + 11_000, T0 + 12_000).TotalSamples);
        Assert.Equal(10_900, restarted.Analyze(T0, T0 + 11_000, T0 + 12_000).Stats[0].MeanCycleMs, 3);

        using var dirNo = new TempDir("scada-line-takt-nopersist-");
        var pathNo = Path.Combine(dirNo.Path, "line-takt.json");
        new LineTaktConfigStore(pathNo).Save(defs);
        var noPersist = new LineTaktService(
            new LineTaktOptions { ConfigPath = pathNo, PersistSamples = false }, new LineTaktConfigStore(pathNo));
        Assert.Null(noPersist.HistoryPath);
        noPersist.Observe(input[0]);
        Assert.Equal(1, noPersist.SampleCount);
        Assert.False(File.Exists(Path.Combine(dirNo.Path, "line-takt-samples.jsonl")));
        var fresh = new LineTaktService(new LineTaktOptions { ConfigPath = pathNo }, new LineTaktConfigStore(pathNo));
        Assert.Equal(0, fresh.SampleCount); // 禁用持久化时不落盘，重启不恢复
    }
}
