using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Engine.ActionTiming;

namespace Scada.Engine.Tests;

/// <summary>设备动作时序分析验收：用户示例工站、五类异常、短周期高精度、精度声明与只读性。</summary>
public sealed class ActionTimingTests
{
    private const long T0 = 1_700_000_000_000L;

    private static TagValue V(int tag, double value, long ts, TagQuality quality = TagQuality.Good,
        long? sourceTs = null, bool simulated = false) =>
        new(tag, value, quality, ts, SourceTs: sourceTs, Simulated: simulated);

    private static ActionDefinition Def(string id, string name, int startTag, int endTag,
        double standard, double warning, double timeout, int sequence = 1,
        ActionTimingCategory category = ActionTimingCategory.Motion,
        ActionTimeSource timeSource = ActionTimeSource.SampleTs,
        int pollMs = 200, int idleGapMs = 1000, int window = 1000) =>
        new(id, name,
            new ActionCondition(startTag, ActionConditionOperator.Rising, 1),
            new ActionCondition(endTag, ActionConditionOperator.Rising, 1),
            standard, warning, timeout, window, sequence,
            Category: category, TimeSource: timeSource,
            NominalPollIntervalMs: pollMs, IdleGapThresholdMs: idleGapMs);

    /// <summary>按工序顺序喂一个完整循环：复位边沿 → 开始条件 → 结束条件。</summary>
    private static long FeedCycle(
        ActionTimingRecorder recorder, long t, IReadOnlyList<ActionDefinition> defs,
        Func<ActionDefinition, int, double> duration,
        Func<ActionDefinition, int, long> gap,
        int cycle,
        TagQuality quality = TagQuality.Good,
        bool simulated = false)
    {
        for (var i = 0; i < defs.Count; i++)
        {
            var def = defs[i];
            t += gap(def, cycle);
            var d = (long)duration(def, cycle);
            recorder.Observe(V(def.StartCondition.TagId, 0, t - 1));
            recorder.Observe(V(def.EndCondition.TagId, 0, t - 1));
            recorder.Observe(V(def.StartCondition.TagId, 1, t, quality, t, simulated));
            recorder.Observe(V(def.EndCondition.TagId, 1, t + d, quality, t + d, simulated));
            t += d;
        }
        return t;
    }

    [Fact]
    public void RobotStationExample_ComputesDeviationDistributionAndP95P99()
    {
        var defs = ActionTimingConfigStore.Example();
        var recorder = new ActionTimingRecorder();
        recorder.LoadDefinitions(defs);

        // 用户示例表：气缸伸出 0.5/0.8 (+60%)、机器人取料 3.2/3.3 (+3.1%)、
        // 机器人移动 2.5/2.5 (0%)、夹具夹紧 0.6/1.2 (+100%)、检测完成 1.5/1.6 (+6.7%)
        var expected = new Dictionary<string, double>
        {
            ["cylinder-extend"] = 800,
            ["robot-pick"] = 3300,
            ["robot-move"] = 2500,
            ["clamp"] = 1200,
            ["inspection"] = 1600
        };
        var t = T0;
        for (var cycle = 0; cycle < 30; cycle++)
            t = FeedCycle(recorder, t, defs, (d, _) => expected[d.Id], (_, _) => 100, cycle);

        var snapshot = recorder.Analyze(t);
        Assert.Equal(5, snapshot.Stats.Count);

        foreach (var stat in snapshot.Stats)
        {
            Assert.Equal(expected[stat.ActionId], stat.LatestMs, 3);
            Assert.Equal((expected[stat.ActionId] - stat.StandardMs) / stat.StandardMs, stat.LatestDeviationRatio, 3);
            Assert.Equal(expected[stat.ActionId], stat.P95Ms, 3);
            Assert.Equal(expected[stat.ActionId], stat.P99Ms, 3);
            Assert.Equal(stat.Count, stat.Histogram.Sum(x => x.Count));
            Assert.Equal(ActionTimingConfidence.BoundedByPolling, stat.Precision.Confidence);
            Assert.Equal(200, stat.Precision.MaxMeasurementErrorMs);
        }

        Assert.Equal(30, snapshot.Stats.Single(x => x.ActionId == "clamp").Count);
        Assert.Contains(snapshot.Anomalies, a => a.Kind == ActionAnomalyKinds.SpeedAnomaly && a.ActionId == "clamp");
        Assert.Contains(snapshot.Anomalies, a => a.Kind == ActionAnomalyKinds.SpeedAnomaly && a.ActionId == "cylinder-extend");
        Assert.DoesNotContain(snapshot.Anomalies, a => a.ActionId == "inspection"); // +6.7% 仍在预警内
        Assert.DoesNotContain(snapshot.Anomalies, a => a.ActionId == "robot-move");
    }

    [Fact]
    public void DetectsGradualSlowdownWaitingIncreaseSensorDelayAndIdleGap()
    {
        var cylinder = Def("cylinder", "气缸伸出", 1, 2, 500, 700, 1000, sequence: 1, idleGapMs: 400);
        var clamp = Def("clamp", "夹具夹紧", 3, 4, 600, 900, 1500, sequence: 2, idleGapMs: 400);
        var sensor = Def("sensor", "夹紧反馈", 5, 6, 100, 200, 400, sequence: 3,
            category: ActionTimingCategory.Sensor, idleGapMs: 400);
        var defs = new[] { cylinder, clamp, sensor };
        var recorder = new ActionTimingRecorder(new ActionTimingOptions { MinTrendSamples = 20 });
        recorder.LoadDefinitions(defs);

        var t = T0;
        for (var cycle = 0; cycle < 60; cycle++)
        {
            // 气缸逐渐变慢：500ms → 860ms；间隙 100ms → 1000ms（等待增加 + 异常空闲）
            var slow = 500 + 6.0 * cycle;
            var gap = 100 + 15.0 * cycle;
            t = FeedCycle(recorder, t, defs,
                (d, c) => d.Id switch
                {
                    "cylinder" => slow,
                    "clamp" => 1200,          // 夹具夹紧速度异常
                    _ => 320                  // 传感器响应延迟
                },
                (_, c) => (long)gap,
                cycle);
        }

        var snapshot = recorder.Analyze(t);
        Assert.Contains(snapshot.Anomalies, a => a.Kind == ActionAnomalyKinds.SpeedAnomaly && a.ActionId == "clamp");
        Assert.Contains(snapshot.Anomalies, a => a.Kind == ActionAnomalyKinds.Degrading && a.ActionId == "cylinder");
        Assert.Contains(snapshot.Anomalies, a => a.Kind == ActionAnomalyKinds.WaitingIncrease && a.ActionId == "clamp");
        Assert.Contains(snapshot.Anomalies, a => a.Kind == ActionAnomalyKinds.IdleGap && a.ActionId == "sensor");
        Assert.Contains(snapshot.Anomalies, a => a.Kind == ActionAnomalyKinds.SensorDelay && a.ActionId == "sensor");
        Assert.Contains(snapshot.Anomalies, a => a.Basis == ActionAnomaly.BasisTrend);
        Assert.Contains(snapshot.Anomalies, a => a.Basis == ActionAnomaly.BasisObserved);

        var cylinderStat = snapshot.Stats.Single(x => x.ActionId == "cylinder");
        Assert.True(cylinderStat.Trend.Degrading);
        Assert.True(cylinderStat.Trend.SlopePctPer100OfStandard > 15);
        var clampStat = snapshot.Stats.Single(x => x.ActionId == "clamp");
        Assert.True(clampStat.GapTrendMsPer100 > 100);
    }

    [Fact]
    public void DeviceSourceTimestamp_AvoidsPollingErrorAndDeclaresFallback()
    {
        var precise = Def("short", "高速夹紧", 1, 2, 120, 180, 300,
            timeSource: ActionTimeSource.SourceTs, pollMs: 200);
        var recorder = new ActionTimingRecorder();
        recorder.LoadDefinitions([precise]);

        // 两个采样时刻仅相隔 200ms（轮询粒度），但 PLC 内部时间戳显示真实动作仅 120ms。
        recorder.Observe(V(1, 0, T0 - 1, sourceTs: T0 - 1));
        recorder.Observe(V(2, 0, T0 - 1, sourceTs: T0 - 1));
        recorder.Observe(V(1, 1, T0, sourceTs: 50_000));
        var emitted = recorder.Observe(V(2, 1, T0 + 200, sourceTs: 50_120));
        var record = Assert.Single(emitted);
        Assert.Equal(120, record.DurationMs, 3);
        Assert.Equal(ActionTimingConfidence.Exact, record.TimingConfidence);
        Assert.Equal(ActionTimingRecord.SourceDeviceTs, record.TimeSource);
        Assert.Equal(0, record.MaxMeasurementErrorMs);
        Assert.False(record.TimestampFallback);

        // 下一次动作缺少 PLC 时间戳：必须显式降级并声明轮询误差上界，不能假装精确。
        recorder.Observe(V(1, 0, T0 + 1_000));
        recorder.Observe(V(2, 0, T0 + 1_000));
        recorder.Observe(V(1, 1, T0 + 2_000));
        var fallback = Assert.Single(recorder.Observe(V(2, 1, T0 + 2_120)));
        Assert.Equal(120, fallback.DurationMs, 3);
        Assert.Equal(ActionTimingConfidence.Fallback, fallback.TimingConfidence);
        Assert.Equal(ActionTimingRecord.SourceSampleTs, fallback.TimeSource);
        Assert.Equal(200, fallback.MaxMeasurementErrorMs);
        Assert.True(fallback.TimestampFallback);
    }

    [Fact]
    public void TimeoutAndBadQuality_AreExcludedFromCompletedDistribution()
    {
        var def = Def("clamp", "夹具夹紧", 1, 2, 600, 900, 1500);
        var recorder = new ActionTimingRecorder();
        recorder.LoadDefinitions([def]);

        var t = T0;
        for (var i = 0; i < 5; i++)
        {
            recorder.Observe(V(1, 0, t - 1));
            recorder.Observe(V(2, 0, t - 1));
            recorder.Observe(V(1, 1, t));
            recorder.Observe(V(2, 1, t + 600));
            t += 2000;
        }

        // 超时：没有结束条件，巡检推进到超时阈值。
        recorder.Observe(V(1, 0, t - 1));
        recorder.Observe(V(1, 1, t));
        var timeout = recorder.ScanTimeouts(t + 1600);
        Assert.Single(timeout);
        Assert.Equal(ActionOutcome.Timeout, timeout[0].Outcome);
        Assert.Equal(1500, timeout[0].DurationMs);

        // 坏质量：动作期间通信中断，显式废弃。
        t += 3000;
        recorder.Observe(V(1, 0, t - 1));
        recorder.Observe(V(1, 1, t));
        var aborted = recorder.Observe(V(2, 1, t + 400, TagQuality.Bad));
        Assert.Single(aborted);
        Assert.Equal(ActionOutcome.Aborted, aborted[0].Outcome);

        var stat = recorder.Analyze(t + 5000).Stats.Single();
        Assert.Equal(7, stat.Count);
        Assert.Equal(5, stat.Histogram.Sum(x => x.Count));
        Assert.Equal(1, stat.TimeoutCount);
        Assert.Equal(1, stat.AbortedCount);
        Assert.Equal(600, stat.P95Ms, 3);
        Assert.Equal(600, stat.P99Ms, 3);
        Assert.Contains(recorder.Analyze(t + 5000).Anomalies, a => a.Kind == ActionAnomalyKinds.SpeedAnomaly && a.Severity == ActionAnomaly.SeverityCritical);
    }

    [Fact]
    public void ConfigStore_RoundTripsAndRejectsInvalidDefinitions()
    {
        var dir = Path.Combine(Path.GetTempPath(), "scada-action-timing-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "action-timing.json");
            var store = new ActionTimingConfigStore(path);

            Assert.Empty(store.Load());
            Assert.False(store.HasChanged());

            var defs = ActionTimingConfigStore.Example();
            store.Save(defs);
            Assert.False(store.HasChanged()); // 自己写入后元数据已同步，不应反复热加载
            var loaded = store.Load();
            Assert.Equal(defs.Count, loaded.Count);
            Assert.Equal("夹具夹紧", loaded.Single(x => x.Id == "clamp").Name);
            Assert.Equal(600, loaded.Single(x => x.Id == "clamp").StandardMs);
            Assert.False(store.HasChanged());
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(5));
            Assert.True(store.HasChanged());
            Assert.Equal(defs.Count, store.Load().Count);
            Assert.False(store.HasChanged());

            Assert.Throws<ArgumentException>(() => store.Save([defs[0] with { WarningMs = 100 }]));
            Assert.Throws<ArgumentException>(() => store.Save([defs[0], defs[0]]));
            Assert.All(defs, d => Assert.Equal("", d.Validate()));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void RecorderAndAnalytics_HaveNoFieldOrControlDependencies()
    {
        var types = new[] { typeof(ActionTimingRecorder), typeof(ActionTimingAnalytics), typeof(ActionTimingConfigStore) };
        foreach (var type in types)
        {
            var fields = type.GetFields(System.Reflection.BindingFlags.Instance |
                                        System.Reflection.BindingFlags.Static |
                                        System.Reflection.BindingFlags.NonPublic |
                                        System.Reflection.BindingFlags.Public);
            foreach (var field in fields)
            {
                var name = field.FieldType.FullName ?? "";
                Assert.DoesNotContain("IRealtimeBus", name);
                Assert.DoesNotContain("IRealtimeCache", name);
                Assert.DoesNotContain("DbContext", name);
                Assert.DoesNotContain("Command", name);
                Assert.DoesNotContain("Plc", name);
            }
        }
    }
}
