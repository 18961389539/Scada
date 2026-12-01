using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Engine.Alarms;

namespace Scada.Engine.Tests;

public class AlarmEvaluatorTests
{
    private static readonly Tag SampleTag = new() { Id = 1, DeviceId = 1, Name = "T1", DataType = TagDataType.Float };

    private static AlarmRule Rule(AlarmRuleType type, double threshold, int delaySec = 0, double deadband = 0,
        AlarmActiveWhen activeWhen = AlarmActiveWhen.On) => new()
    {
        Id = 10,
        TagId = 1,
        Type = type,
        ActiveWhen = activeWhen,
        Threshold = threshold,
        DelaySec = delaySec,
        RecoverDeadband = deadband,
        Level = AlarmLevel.Warning,
        Enabled = true,
        Message = "test"
    };

    private static TagValue Value(double value, long ts, TagQuality quality = TagQuality.Good) =>
        new(1, value, quality, ts);

    [Fact]
    public void HighAlarm_WaitsForDelay()
    {
        var evaluator = new AlarmEvaluator();
        var rule = Rule(AlarmRuleType.High, 100, delaySec: 3);

        Assert.Empty(evaluator.Evaluate(SampleTag, Value(105, 1_000), [rule], 1_000));
        Assert.Empty(evaluator.Evaluate(SampleTag, Value(106, 2_000), [rule], 2_000));
        Assert.Empty(evaluator.Evaluate(SampleTag, Value(107, 3_999), [rule], 3_999));

        var transitions = evaluator.Evaluate(SampleTag, Value(108, 4_000), [rule], 4_000);
        var raise = Assert.Single(transitions);
        Assert.Equal(AlarmTransitionKind.Raise, raise.Kind);
    }

    [Fact]
    public void HighAlarm_ConditionBreakResetsDelay()
    {
        var evaluator = new AlarmEvaluator();
        var rule = Rule(AlarmRuleType.High, 100, delaySec: 5);

        Assert.Empty(evaluator.Evaluate(SampleTag, Value(105, 1_000), [rule], 1_000));
        Assert.Empty(evaluator.Evaluate(SampleTag, Value(90, 4_000), [rule], 4_000));
        Assert.Empty(evaluator.Evaluate(SampleTag, Value(105, 6_000), [rule], 6_000));
        Assert.Empty(evaluator.Evaluate(SampleTag, Value(105, 10_999), [rule], 10_999));

        var transitions = evaluator.Evaluate(SampleTag, Value(105, 11_000), [rule], 11_000);
        Assert.Equal(AlarmTransitionKind.Raise, Assert.Single(transitions).Kind);
    }

    [Fact]
    public void HighAlarm_RecoversOnlyBelowDeadband()
    {
        var evaluator = new AlarmEvaluator();
        var rule = Rule(AlarmRuleType.High, 100, deadband: 5);
        Assert.Single(evaluator.Evaluate(SampleTag, Value(110, 1_000), [rule], 1_000));

        Assert.Empty(evaluator.Evaluate(SampleTag, Value(97, 2_000), [rule], 2_000));
        Assert.True(evaluator.IsActive(rule.Id));
        Assert.Empty(evaluator.Evaluate(SampleTag, Value(95.1, 3_000), [rule], 3_000));
        Assert.True(evaluator.IsActive(rule.Id));

        var transitions = evaluator.Evaluate(SampleTag, Value(95, 4_000), [rule], 4_000);
        Assert.Equal(AlarmTransitionKind.Recover, Assert.Single(transitions).Kind);
        Assert.False(evaluator.IsActive(rule.Id));
    }

    [Fact]
    public void LowLowAlarm_RaisesAndRecovers()
    {
        var evaluator = new AlarmEvaluator();
        var rule = Rule(AlarmRuleType.LowLow, -120, delaySec: 3, deadband: 5);

        Assert.Empty(evaluator.Evaluate(SampleTag, Value(-125, 1_000), [rule], 1_000));
        Assert.Equal(AlarmTransitionKind.Raise,
            Assert.Single(evaluator.Evaluate(SampleTag, Value(-126, 4_000), [rule], 4_000)).Kind);
        Assert.Empty(evaluator.Evaluate(SampleTag, Value(-118, 5_000), [rule], 5_000));
        Assert.Equal(AlarmTransitionKind.Recover,
            Assert.Single(evaluator.Evaluate(SampleTag, Value(-114, 6_000), [rule], 6_000)).Kind);
    }

    [Fact]
    public void StateChange_IgnoresFirstSampleThenReportsEachToggle()
    {
        var evaluator = new AlarmEvaluator();
        var rule = Rule(AlarmRuleType.StateChange, 0.5);
        var boolTag = new Tag { Id = 1, DeviceId = 1, Name = "run", DataType = TagDataType.Bool };

        Assert.Empty(evaluator.Evaluate(boolTag, Value(1, 1_000), [rule], 1_000));
        Assert.Empty(evaluator.Evaluate(boolTag, Value(1, 2_000), [rule], 2_000));

        Assert.Equal(AlarmTransitionKind.StateChange,
            Assert.Single(evaluator.Evaluate(boolTag, Value(0, 3_000), [rule], 3_000)).Kind);
        Assert.Equal(AlarmTransitionKind.StateChange,
            Assert.Single(evaluator.Evaluate(boolTag, Value(1, 4_000), [rule], 4_000)).Kind);
    }

    [Fact]
    public void DiscreteOn_RaisesWhileBitIsOneAndRecoversAtZero()
    {
        var evaluator = new AlarmEvaluator();
        var rule = Rule(AlarmRuleType.Discrete, 0, activeWhen: AlarmActiveWhen.On);
        var boolTag = new Tag { Id = 1, DeviceId = 1, Name = "M10", DataType = TagDataType.Bool };

        Assert.Equal(AlarmTransitionKind.Raise,
            Assert.Single(evaluator.Evaluate(boolTag, Value(1, 1_000), [rule], 1_000)).Kind);
        Assert.Empty(evaluator.Evaluate(boolTag, Value(1, 2_000), [rule], 2_000));
        Assert.Equal(AlarmTransitionKind.Recover,
            Assert.Single(evaluator.Evaluate(boolTag, Value(0, 3_000), [rule], 3_000)).Kind);
        Assert.False(evaluator.IsActive(rule.Id));
    }

    [Fact]
    public void DiscreteOff_RaisesWhileBitIsZeroAndRecoversAtOne()
    {
        var evaluator = new AlarmEvaluator();
        var rule = Rule(AlarmRuleType.Discrete, 0, activeWhen: AlarmActiveWhen.Off);
        var boolTag = new Tag { Id = 1, DeviceId = 1, Name = "M10", DataType = TagDataType.Bool };

        Assert.Equal(AlarmTransitionKind.Raise,
            Assert.Single(evaluator.Evaluate(boolTag, Value(0, 1_000), [rule], 1_000)).Kind);
        Assert.Equal(AlarmTransitionKind.Recover,
            Assert.Single(evaluator.Evaluate(boolTag, Value(1, 2_000), [rule], 2_000)).Kind);
    }

    [Fact]
    public void DiscreteChange_ReportsEveryToggleLikeLegacyStateChange()
    {
        var evaluator = new AlarmEvaluator();
        var rule = Rule(AlarmRuleType.Discrete, 0, activeWhen: AlarmActiveWhen.Change);
        var boolTag = new Tag { Id = 1, DeviceId = 1, Name = "M10", DataType = TagDataType.Bool };

        Assert.Empty(evaluator.Evaluate(boolTag, Value(1, 1_000), [rule], 1_000));
        Assert.Equal(AlarmTransitionKind.StateChange,
            Assert.Single(evaluator.Evaluate(boolTag, Value(0, 2_000), [rule], 2_000)).Kind);
        Assert.Equal(AlarmTransitionKind.StateChange,
            Assert.Single(evaluator.Evaluate(boolTag, Value(1, 3_000), [rule], 3_000)).Kind);
    }

    [Fact]
    public void DiscreteOn_RespectsTriggerDelay()
    {
        var evaluator = new AlarmEvaluator();
        var rule = Rule(AlarmRuleType.Discrete, 0, delaySec: 2, activeWhen: AlarmActiveWhen.On);
        var boolTag = new Tag { Id = 1, DeviceId = 1, Name = "M10", DataType = TagDataType.Bool };

        Assert.Empty(evaluator.Evaluate(boolTag, Value(1, 1_000), [rule], 1_000));
        Assert.Empty(evaluator.Evaluate(boolTag, Value(1, 2_000), [rule], 2_000));
        Assert.Equal(AlarmTransitionKind.Raise,
            Assert.Single(evaluator.Evaluate(boolTag, Value(1, 3_000), [rule], 3_000)).Kind);
    }

    [Fact]
    public void BadQuality_DoesNotRaiseAlarm()
    {
        var evaluator = new AlarmEvaluator();
        var rule = Rule(AlarmRuleType.High, 100, delaySec: 0);

        Assert.Empty(evaluator.Evaluate(SampleTag, Value(150, 1_000, TagQuality.CommFailure), [rule], 1_000));
        Assert.Empty(evaluator.Evaluate(SampleTag, Value(150, 2_000, TagQuality.Bad), [rule], 2_000));
    }

    [Fact]
    public void BadQuality_Rule_RaisesOnBadQualityAndRecoversWhenGood()
    {
        var evaluator = new AlarmEvaluator();
        var rule = Rule(AlarmRuleType.BadQuality, 0);

        Assert.Equal(AlarmTransitionKind.Raise,
            Assert.Single(evaluator.Evaluate(SampleTag, Value(0, 1_000, TagQuality.CommFailure), [rule], 1_000)).Kind);
        Assert.Empty(evaluator.Evaluate(SampleTag, Value(0, 2_000, TagQuality.Bad), [rule], 2_000));
        Assert.Equal(AlarmTransitionKind.Recover,
            Assert.Single(evaluator.Evaluate(SampleTag, Value(0, 3_000, TagQuality.Good), [rule], 3_000)).Kind);
        Assert.False(evaluator.IsActive(rule.Id));
    }

    [Fact]
    public void Discrete_Rule_ReadsConfiguredBitFromNumericWord()
    {
        var evaluator = new AlarmEvaluator();
        var rule = Rule(AlarmRuleType.Discrete, 0);
        rule.BitIndex = 3;
        var wordTag = new Tag { Id = 1, DeviceId = 1, Name = "AlarmWord", DataType = TagDataType.UInt16 };

        Assert.Equal(AlarmTransitionKind.Raise,
            Assert.Single(evaluator.Evaluate(wordTag, Value(8, 1_000), [rule], 1_000)).Kind);
        Assert.Empty(evaluator.Evaluate(wordTag, Value(9, 2_000), [rule], 2_000));
        Assert.True(evaluator.IsActive(rule.Id));
        Assert.Equal(AlarmTransitionKind.Recover,
            Assert.Single(evaluator.Evaluate(wordTag, Value(7, 3_000), [rule], 3_000)).Kind);
        Assert.False(evaluator.IsActive(rule.Id));
    }

    [Fact]
    public void Expression_Rule_UsesReferencedValuesAndHoldsWhenInputQualityIsBad()
    {
        var evaluator = new AlarmEvaluator();
        var rule = new AlarmRule
        {
            Id = 20, TagId = 1, Type = AlarmRuleType.Expression, Expression = "#2 > 10 && #3 == 1",
            Level = AlarmLevel.Warning, Enabled = true, Message = "test"
        };
        var value2 = 20d; var quality2 = TagQuality.Good;
        TagValue? Lookup(int id) => id switch
        {
            2 => new TagValue(2, value2, quality2, 1_000),
            3 => new TagValue(3, 1, TagQuality.Good, 1_000),
            _ => null
        };

        Assert.Equal(AlarmTransitionKind.Raise,
            Assert.Single(evaluator.Evaluate(SampleTag, Value(0, 1_000), [rule], 1_000, Lookup)).Kind);
        Assert.True(evaluator.IsActive(rule.Id));

        value2 = 5; quality2 = TagQuality.Bad;
        Assert.Empty(evaluator.Evaluate(SampleTag, Value(0, 2_000), [rule], 2_000, Lookup));
        Assert.True(evaluator.IsActive(rule.Id));

        quality2 = TagQuality.Good;
        Assert.Equal(AlarmTransitionKind.Recover,
            Assert.Single(evaluator.Evaluate(SampleTag, Value(0, 3_000), [rule], 3_000, Lookup)).Kind);
        Assert.False(evaluator.IsActive(rule.Id));
    }

    [Fact]
    public void DisablingRule_RecoversActiveAlarm()
    {
        var evaluator = new AlarmEvaluator();
        var rule = Rule(AlarmRuleType.High, 100);
        Assert.Single(evaluator.Evaluate(SampleTag, Value(110, 1_000), [rule], 1_000));

        rule.Enabled = false;
        var transitions = evaluator.Evaluate(SampleTag, Value(110, 2_000), [rule], 2_000);
        Assert.Equal(AlarmTransitionKind.Recover, Assert.Single(transitions).Kind);
        Assert.False(evaluator.IsActive(rule.Id));
    }

    [Fact]
    public void SimulatedSample_DoesNotRecoverOfficialActiveAlarm_ButCanRaiseDrill()
    {
        var evaluator = new AlarmEvaluator();
        var rule = Rule(AlarmRuleType.High, 100);
        Assert.Single(evaluator.Evaluate(SampleTag, Value(110, 1_000), [rule], 1_000));
        Assert.True(evaluator.IsActive(rule.Id));

        var simulatedRecover = new TagValue(1, 50, TagQuality.Good, 2_000, Simulated: true);
        Assert.Empty(evaluator.Evaluate(SampleTag, simulatedRecover, [rule], 2_000, officialActive: _ => true));
        Assert.True(evaluator.IsActive(rule.Id));

        var officialRecover = evaluator.Evaluate(SampleTag, Value(50, 3_000), [rule], 3_000, officialActive: _ => true);
        Assert.Equal(AlarmTransitionKind.Recover, Assert.Single(officialRecover).Kind);

        var drill = evaluator.Evaluate(SampleTag, simulatedRecover with { Ts = 4_000, Value = 120 }, [rule], 4_000,
            officialActive: _ => false, targetDeviceSimulated: true);
        Assert.Equal(AlarmTransitionKind.Raise, Assert.Single(drill).Kind);
    }

    [Fact]
    public void Expression_HoldsWhenSimulatedInputUnlessTargetDeviceIsSimulated()
    {
        var evaluator = new AlarmEvaluator();
        var rule = new AlarmRule
        {
            Id = 20, TagId = 1, Type = AlarmRuleType.Expression, Expression = "#2 > 10",
            Level = AlarmLevel.Warning, Enabled = true, Message = "test"
        };
        TagValue? Lookup(int id) => id == 2 ? new TagValue(2, 20, TagQuality.Good, 1_000, Simulated: true) : null;

        Assert.Empty(evaluator.Evaluate(SampleTag, Value(0, 1_000), [rule], 1_000, Lookup));
        Assert.False(evaluator.IsActive(rule.Id));

        var raised = evaluator.Evaluate(SampleTag, Value(0, 2_000), [rule], 2_000, Lookup, targetDeviceSimulated: true);
        Assert.Equal(AlarmTransitionKind.Raise, Assert.Single(raised).Kind);

        TagValue? RecoverLookup(int id) => id == 2 ? new TagValue(2, 0, TagQuality.Good, 3_000, Simulated: true) : null;
        Assert.Empty(evaluator.Evaluate(SampleTag, Value(0, 3_000), [rule], 3_000, RecoverLookup, officialActive: _ => true, targetDeviceSimulated: true));
        Assert.True(evaluator.IsActive(rule.Id));
    }

    [Fact]
    public void NextTimerDue_FollowsRaiseAndRecoverDelays()
    {
        var evaluator = new AlarmEvaluator();
        var rule = Rule(AlarmRuleType.High, 100, delaySec: 3);
        rule.OffDelaySec = 4;

        Assert.Null(evaluator.NextTimerDue(rule));
        Assert.Empty(evaluator.Evaluate(SampleTag, Value(105, 1_000), [rule], 1_000));
        Assert.Equal(4_000, evaluator.NextTimerDue(rule));

        Assert.Equal(AlarmTransitionKind.Raise, Assert.Single(evaluator.Evaluate(SampleTag, Value(105, 4_000), [rule], 4_000)).Kind);
        Assert.Null(evaluator.NextTimerDue(rule));

        Assert.Empty(evaluator.Evaluate(SampleTag, Value(90, 5_000), [rule], 5_000));
        Assert.Equal(9_000, evaluator.NextTimerDue(rule));
        Assert.True(evaluator.IsActive(rule.Id));

        Assert.Equal(AlarmTransitionKind.Recover, Assert.Single(evaluator.Evaluate(SampleTag, Value(90, 9_000), [rule], 9_000)).Kind);
        Assert.Null(evaluator.NextTimerDue(rule));
    }

    [Fact]
    public void NextTimerDue_ClearsWhenConditionBreaksBeforeDelay()
    {
        var evaluator = new AlarmEvaluator();
        var rule = Rule(AlarmRuleType.High, 100, delaySec: 5);

        Assert.Empty(evaluator.Evaluate(SampleTag, Value(105, 1_000), [rule], 1_000));
        Assert.Equal(6_000, evaluator.NextTimerDue(rule));
        Assert.Empty(evaluator.Evaluate(SampleTag, Value(90, 4_000), [rule], 4_000));
        Assert.Null(evaluator.NextTimerDue(rule));
    }
}
