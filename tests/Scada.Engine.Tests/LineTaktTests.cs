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
}
