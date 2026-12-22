using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Engine.Alarms;
using Xunit;

namespace Scada.Engine.Tests;

public sealed class AlarmFloodAnalysisTests
{
    private const long T0 = 1_800_000_000_000;

    [Fact]
    public void PresetCausalChain_LocatesFirstAlarmAndRootCause()
    {
        // 预设因果链：气源压力不足 → 气缸动作超时 → 夹具夹紧失败 → 工站运行中断 → 整线停止
        var devices = Devices((1, "气源"), (2, "气缸"), (3, "夹具"), (4, "工站"), (5, "整线"));
        var dependencies = Enumerable.Range(1, 4)
            .Select(i => new AlarmFloodDependency(i, i, i + 1, "工艺", "", true))
            .ToList();
        var events = new List<AlarmEvent>
        {
            Ev(1, 1, 0, "气源压力不足"),
            Ev(2, 2, 5_000, "气缸动作超时"),
            Ev(3, 3, 10_000, "夹具夹紧失败"),
            Ev(4, 4, 15_000, "工站运行中断"),
            Ev(5, 5, 20_000, "整线停止", AlarmLevel.Critical)
        };

        var result = Run(events, devices, dependencies, now: T0 + 60_000);

        var group = Assert.Single(result.Groups);
        Assert.Equal("g-1", group.GroupId);
        Assert.Equal(1, group.FirstEventId);
        Assert.Equal(1, group.PrimaryRootCauseEventId);
        Assert.Equal("气源压力不足", group.PrimaryRootCauseMessage);
        Assert.Equal(1, group.PrimaryRootCauseDeviceId);
        Assert.Equal("气源", group.PrimaryRootCauseDeviceName);
        Assert.Equal("upstream_earliest", group.RootCauseBasis);
        Assert.Equal(1, group.RootCauseCandidateCount);
        Assert.Equal(4, group.DerivedCount);
        Assert.Equal(5, group.EventCount);
        Assert.Equal(1, group.CriticalCount);
        Assert.Equal(new long[] { 1, 2, 3, 4, 5 }, group.ChainEventIds);

        Assert.Equal("rootCandidate", group.Events[0].Role);
        Assert.True(group.Events[0].PrimaryRootCause);
        Assert.Null(group.Events[0].DerivedFromEventId);
        Assert.All(group.Events.Skip(1), e =>
        {
            Assert.Equal("derived", e.Role);
            Assert.False(e.PrimaryRootCause);
            Assert.NotNull(e.DerivedFromEventId);
        });
        // 因果链按前后相邻报警串联：气源→气缸→夹具→工站→整线。
        Assert.Equal(new long?[] { 1, 2, 3, 4 }, group.Events.Skip(1).Select(e => e.DerivedFromEventId).ToArray());
        Assert.Equal(4, group.Links.Count);
        Assert.All(group.Links, link => Assert.Equal("工艺", link.Relation));
        Assert.Equal("single", Run([Ev(1, 1, 0, "单条报警")], devices, dependencies, now: T0 + 1_000).Groups[0].RootCauseBasis);
    }

    [Fact]
    public void CorrelationWindow_DependencyPathAndFilters_WorkAsExpected()
    {
        var devices = Devices((1, "设备1"), (2, "设备2"), (3, "设备3"));
        var dependencies = new List<AlarmFloodDependency> { new(1, 1, 2, "物料", "", true) };
        var events = new List<AlarmEvent>
        {
            Ev(1, 1, 0, "设备1故障"),
            Ev(2, 2, 300_000, "设备2故障"),          // 同窗口、有依赖 → 同组 g-1
            Ev(3, 1, 1_500_000, "设备1再次故障"),     // 距上一组 20 分钟 → 新组 g-3
            Ev(4, 3, 1_560_000, "设备3无关故障"),     // 同窗口但无依赖 → 独立组 g-4
            Ev(5, 2, 1_620_000, "设备2再次故障")      // 与设备1有依赖且同窗口 → 归入 g-3
        };

        var result = Run(events, devices, dependencies, now: T0 + 2_000_000, floodThreshold: 10);
        Assert.Equal(3, result.Groups.Count);
        Assert.Equal(new[] { "g-1", "g-3", "g-4" }, result.Groups.Select(g => g.GroupId).OrderBy(x => x).ToArray());
        var g1 = result.Groups.Single(g => g.GroupId == "g-1");
        Assert.Equal(new long[] { 1, 2 }, g1.Events.Select(e => e.Id).ToArray());
        var g3 = result.Groups.Single(g => g.GroupId == "g-3");
        Assert.Equal(new long[] { 3, 5 }, g3.Events.Select(e => e.Id).ToArray());
        Assert.Equal(3, g3.PrimaryRootCauseEventId); // 上游设备1的报警是根因，设备2的再次故障是衍生
        Assert.Equal("derived", g3.Events.Single(e => e.Id == 5).Role);
        Assert.Equal(3, g3.Events.Single(e => e.Id == 5).DerivedFromEventId);
        Assert.Equal(1, result.Groups.Single(g => g.GroupId == "g-4").EventCount);
        Assert.Equal(2, result.Summary.CorrelatedGroupCount);

        // 按设备查看：保留组内关联上下文，同时只返回包含该设备的组。
        var byDevice = Run(events, devices, dependencies, now: T0 + 2_000_000, deviceFilter: 2);
        Assert.Equal(2, byDevice.Groups.Count);
        Assert.All(byDevice.Groups, g => Assert.Contains(g.Events, e => e.DeviceId == 2));
        Assert.Contains(byDevice.Groups.Single(g => g.GroupId == "g-1").Events, e => e.DeviceId == 1);

        // 按关联组查看。
        var byGroup = Run(events, devices, dependencies, now: T0 + 2_000_000, groupFilter: "g-3");
        var only = Assert.Single(byGroup.Groups);
        Assert.Equal("g-3", only.GroupId);
        Assert.Equal(2, only.EventCount);
    }

    [Fact]
    public void ChatterStatistics_DowntimeAndOeeLink_AreComputedPerAlarmAndGroup()
    {
        var devices = Devices((1, "设备1"));
        var events = new List<AlarmEvent>
        {
            Ev(1, 1, 0, "压力抖动", endOffset: 5_000, ruleId: 7, tagId: 11),
            Ev(2, 1, 10_000, "压力抖动", ruleId: 7, tagId: 11),
            Ev(3, 1, 20_000, "压力抖动", ruleId: 7, tagId: 11),
            Ev(4, 1, 40_000, "压力抖动", ruleId: 7, tagId: 11, chattering: true),
            Ev(5, 1, 3_600_000, "压力抖动", ruleId: 7, tagId: 11),
            Ev(6, 1, 3_605_000, "压力抖动", ruleId: 7, tagId: 11)
        };
        var now = T0 + 7_200_000;
        var oee = new Dictionary<long, long> { [1] = 12_345 };
        var result = Run(events, devices, [], now: now, oee: oee, chatterCount: 3, chatterWindowSec: 60);

        Assert.Equal(2, result.Groups.Count); // 前四条为一阵，1 小时后两条为另一阵
        var chatter = Assert.Single(result.Chatter);
        Assert.Equal("r7", chatter.Source);
        Assert.Equal("设备1", chatter.DeviceName);
        Assert.Equal(6, chatter.Activations);
        Assert.True(chatter.Episodes >= 1);
        Assert.True(chatter.MaxInWindow >= 4);
        Assert.Equal(1, chatter.ChatteringEvents);
        Assert.True(chatter.Frequent);
        Assert.Equal(1, result.Summary.ChatteringSources);

        var first = result.Groups.Single(g => g.GroupId == "g-1").Events.Single(e => e.Id == 1);
        Assert.Equal(5_000, first.DurationMs);
        Assert.Equal(12_345, first.OeeDowntimeMs);
        Assert.Equal(12_345, first.DowntimeMs);
        var second = result.Groups.Single(g => g.GroupId == "g-1").Events.Single(e => e.Id == 2);
        Assert.Null(second.OeeDowntimeMs);
        Assert.Equal(now - (T0 + 10_000), second.DurationMs);
        Assert.Equal(second.DurationMs, second.DowntimeMs);
        var firstGroup = result.Groups.Single(g => g.GroupId == "g-1");
        Assert.Equal(now - T0, firstGroup.DowntimeMs); // 关联组从首发到全部恢复（或当前时刻）的停机影响
        Assert.Equal(firstGroup.DowntimeMs, result.Summary.GroupDowntimeMs - result.Groups.Single(g => g.GroupId == "g-5").DowntimeMs);
    }

    [Fact]
    public void MaintenanceAdvice_MatchesRuleKnowledgeAndCompletedWorkOrders()
    {
        var devices = Devices((1, "气源设备"), (2, "气缸设备"));
        var dependencies = new List<AlarmFloodDependency> { new(1, 1, 2, "供气", "", true) };
        var rules = new Dictionary<int, AlarmFloodRuleInfo>
        {
            [10] = new(10, "气源压力低", "气源压力低", null, AlarmLevel.Critical, AlarmCategory.Equipment, "气源压力低于阈值", "检查气源并恢复压力")
        };
        var knowledge = new List<AlarmFloodKnowledge>
        {
            new(1, null, 10, "", "气源规则知识", "气源压力不足", "先检查气源阀门", "手册 A-1"),
            new(2, 1, null, "压力，气压", "压力知识", "管路或气源压力异常", "排查气管泄漏", "手册 B-2"),
            new(3, 1, null, "不存在的关键词", "不应命中", "x", "y", "z"),
            new(4, 2, null, "压力", "设备不匹配", "x", "y", "z")
        };
        var workOrders = new List<AlarmFloodWorkOrder>
        {
            new(1, "WO-001", 1, "E01", "气源维修", "更换气管接头", T0 + 1_000),
            new(2, "WO-002", 2, "E02", "气缸维修", "更换气缸", T0 + 2_000)
        };
        var events = new List<AlarmEvent>
        {
            Ev(1, 1, 0, "气源压力不足", AlarmLevel.Critical, ruleId: 10),
            Ev(2, 2, 5_000, "气缸动作超时", ruleId: 11)
        };
        var result = Run(events, devices, dependencies, now: T0 + 60_000, rules: rules, knowledge: knowledge, workOrders: workOrders);
        var group = Assert.Single(result.Groups);
        var root = group.Events.Single(e => e.Id == 1);
        Assert.True(root.PrimaryRootCause);
        var rootSources = root.Advice.Select(a => a.Source).ToList();
        Assert.Contains("rule", rootSources);
        Assert.Contains("knowledge", rootSources);
        Assert.Contains("workOrder", rootSources);
        var titles = root.Advice.Select(a => a.Title).ToList();
        Assert.Contains("气源压力低", titles);
        Assert.Contains("气源规则知识", titles);
        Assert.Contains("压力知识", titles);
        Assert.DoesNotContain("不应命中", titles);
        Assert.DoesNotContain("设备不匹配", titles);
        Assert.Contains(root.Advice, a => a.Source == "rule" && a.Cause.Contains("气源压力低于阈值") && a.Action.Contains("检查气源"));
        Assert.Contains(root.Advice, a => a.Source == "knowledge" && a.Reference == "手册 B-2" && a.KnowledgeId == 2);
        Assert.Contains(root.Advice, a => a.Source == "workOrder" && a.WorkOrderNumber == "WO-001" && a.Action == "更换气管接头");

        var derived = group.Events.Single(e => e.Id == 2);
        Assert.Equal("derived", derived.Role);
        // 衍生报警不带同设备历史工单建议（只有根因候选需要维修历史推荐）。
        Assert.DoesNotContain(derived.Advice, a => a.Source == "workOrder");
        Assert.Equal("气缸动作超时", derived.Message);
    }

    [Fact]
    public void SuppressedCriticalAlarmsStayVisible_AndAggregationNeverAcknowledgesOrMutatesRawEvents()
    {
        var devices = Devices((1, "设备1"));
        var events = new List<AlarmEvent>();
        for (var i = 1; i <= 12; i++)
        {
            events.Add(Ev(i, 1, (i - 1) * 1_000, $"洪水报警{i}",
                level: i % 4 == 0 ? AlarmLevel.Critical : AlarmLevel.Warning,
                suppressed: i % 3 == 0,
                firstOut: i == 1,
                firstUp: i == 1));
        }
        var snapshotBefore = events.Select(e => (e.AckTs, e.Suppressed, e.Level)).ToList();

        var result = Run(events, devices, [], now: T0 + 60_000, floodThreshold: 10);

        var group = Assert.Single(result.Groups);
        Assert.True(group.IsFlood);
        Assert.Equal(12, group.EventCount);
        Assert.Equal(12, group.Events.Count);
        Assert.Equal(3, group.CriticalCount);
        Assert.Equal(4, group.SuppressedCount);
        Assert.Equal(12, result.Summary.TotalEvents);
        Assert.Equal(3, result.Summary.CriticalEvents);
        Assert.Equal(4, result.Summary.SuppressedEvents);
        Assert.Equal(1, result.Summary.FirstOutMarked);
        // 被洪水抑制的关键报警仍完整保留在原始记录里，不会被聚合隐藏（i=12 同时为 Critical 与被抑制）。
        Assert.Equal(1, group.Events.Count(e => e.Level == AlarmLevel.Critical && e.Suppressed));
        Assert.Equal(3, group.Events.Count(e => e.Level == AlarmLevel.Critical));
        Assert.Equal(events.Select(e => (long)e.Id).ToList(), group.Events.Select(e => e.Id).ToList());
        // 聚合分析不会自动确认原始报警，也不会改写原始报警记录。
        Assert.All(group.Events, e => Assert.False(e.Acknowledged));
        Assert.Equal(snapshotBefore, events.Select(e => (e.AckTs, e.Suppressed, e.Level)).ToList());
    }

    [Fact]
    public void MultipleUpstreamRoots_AreListedAsCandidates_WithEarliestAsPrimary()
    {
        var devices = Devices((1, "气源"), (2, "电源"), (3, "工站"));
        var dependencies = new List<AlarmFloodDependency>
        {
            new(1, 1, 3, "供气", "", true),
            new(2, 2, 3, "供电", "", true)
        };
        var events = new List<AlarmEvent>
        {
            Ev(1, 1, 0, "气源压力不足"),
            Ev(2, 2, 10_000, "电源欠压"),
            Ev(3, 3, 20_000, "工站运行中断", AlarmLevel.Critical),
            Ev(4, 3, 25_000, "整线停止", AlarmLevel.Critical)
        };
        var result = Run(events, devices, dependencies, now: T0 + 60_000);
        var group = Assert.Single(result.Groups);
        Assert.Equal(2, group.RootCauseCandidateCount);
        Assert.Equal(2, group.DerivedCount);
        Assert.Equal(1, group.PrimaryRootCauseEventId);
        Assert.Equal("rootCandidate", group.Events.Single(e => e.Id == 1).Role);
        Assert.True(group.Events.Single(e => e.Id == 1).PrimaryRootCause);
        Assert.Equal("rootCandidate", group.Events.Single(e => e.Id == 2).Role);
        Assert.False(group.Events.Single(e => e.Id == 2).PrimaryRootCause);
        Assert.Equal("derived", group.Events.Single(e => e.Id == 3).Role);
        Assert.Equal("derived", group.Events.Single(e => e.Id == 4).Role);
        // 同一设备上的后续报警归到该设备前一条报警，而不是重复挂到上游。
        Assert.Equal(1, group.Events.Single(e => e.Id == 3).DerivedFromEventId);
        Assert.Equal(3, group.Events.Single(e => e.Id == 4).DerivedFromEventId);
    }

    private static AlarmFloodAnalysisResult Run(
        IReadOnlyList<AlarmEvent> events,
        IReadOnlyDictionary<int, AlarmFloodDevice> devices,
        IReadOnlyList<AlarmFloodDependency> dependencies,
        long now,
        IReadOnlyDictionary<int, AlarmFloodRuleInfo>? rules = null,
        IReadOnlyList<AlarmFloodKnowledge>? knowledge = null,
        IReadOnlyList<AlarmFloodWorkOrder>? workOrders = null,
        IReadOnlyDictionary<long, long>? oee = null,
        int? deviceFilter = null,
        string? groupFilter = null,
        int windowMinutes = 10,
        int floodThreshold = 10,
        int chatterCount = 3,
        int chatterWindowSec = 60)
    {
        var minStart = events.Count == 0 ? T0 : events.Min(e => e.StartTs);
        var maxStart = events.Count == 0 ? T0 : events.Max(e => e.StartTs);
        return AlarmFloodAnalyzer.Analyze(new AlarmFloodAnalyzerInput(
            events, dependencies, devices,
            rules ?? new Dictionary<int, AlarmFloodRuleInfo>(),
            knowledge ?? [], workOrders ?? [],
            new Dictionary<int, int>(), oee ?? new Dictionary<long, long>(),
            minStart - 1, maxStart + 10_000, now,
            windowMinutes, floodThreshold, chatterCount, chatterWindowSec,
            deviceFilter, groupFilter));
    }

    private static Dictionary<int, AlarmFloodDevice> Devices(params (int Id, string Name)[] items) =>
        items.ToDictionary(x => x.Id, x => new AlarmFloodDevice(x.Id, x.Name, 1));

    private static AlarmEvent Ev(
        int id, int deviceId, long startOffset, string message,
        AlarmLevel level = AlarmLevel.Warning, long? endOffset = null, int? ruleId = null, int? tagId = null,
        bool suppressed = false, bool firstOut = false, bool firstUp = false, bool chattering = false) => new()
    {
        Id = id,
        DeviceId = deviceId,
        RuleId = ruleId ?? id,
        TagId = tagId,
        Message = message,
        Level = level,
        Category = AlarmCategory.Equipment,
        StartTs = T0 + startOffset,
        EndTs = endOffset is long end ? T0 + end : null,
        Suppressed = suppressed,
        FirstOut = firstOut,
        FirstUp = firstUp,
        Chattering = chattering
    };
}