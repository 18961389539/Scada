using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Engine.Oee;
using Scada.Engine.Semantics;

namespace Scada.Engine.Tests;

public sealed class BusinessSemanticsTests
{
    private const long Minute = 60_000, Hour = 3_600_000;

    private static OeeRuleSnapshot OeeRules(bool reasonPlanned)
    {
        var thresholds = new OeeThresholds { TargetOee = 0.85, MicroStopMaxSec = 120 };
        return new OeeRuleSnapshot("UTC", 1, thresholds,
            [new OeeLineRuleSnapshot(1, "Line A", 1, "{\"1\":\"Running\",\"2\":\"Fault\"}", true, 60, 120, 0, 60, null, 0, null, true)],
            [],
            [new OeeReasonRuleSnapshot(10, "FAULT", "故障", "Availability", reasonPlanned, true)],
            [new OeeShiftRuleSnapshot(100, "全天班", 1, 0, 0, 127, true)]);
    }

    [Fact]
    public void OeeRecomputeChangesPlannedAndFaultTimeWhenReasonVersionChanges()
    {
        var from = new DateTimeOffset(2026, 1, 5, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        var to = from + Hour;
        var events = new[]
        {
            new DowntimeEvent
            {
                Id = 1, LineId = 1, StartTs = from + 45 * Minute, EndTs = from + 55 * Minute,
                ReasonId = 10, State = LineState.Fault, Confirmed = true, Source = "manual"
            }
        };
        var corrections = new[]
        {
            new ProductionCountCorrection
            {
                Id = 1, LineId = 1, PeriodFrom = from, PeriodTo = to, GoodDelta = 50, RejectDelta = 0, ScrapDelta = 0,
                Reason = "manual count", ReasonCode = "ManualCount", Status = CorrectionApprovalStatuses.Approved
            }
        };

        var before = OeeRecomputeCalculator.Compute(OeeRules(false), from, to, to, [1], events, [], corrections, []);
        var after = OeeRecomputeCalculator.Compute(OeeRules(true), from, to, to, [1], events, [], corrections, []);

        Assert.Equal(0, before.PlannedDownMs);
        Assert.Equal(10 * Minute, before.FaultMs);
        Assert.Equal(Hour, before.PlannedMs);
        Assert.Equal(10 * Minute, after.PlannedDownMs);
        Assert.Equal(0, after.FaultMs);
        Assert.Equal(Hour - 10 * Minute, after.PlannedMs);
        Assert.True(after.Availability > before.Availability);
        Assert.Equal(50, after.Good);
    }

    [Fact]
    public void SpcRuleVersionDiffRecalculatesHistoricalRuleCodes()
    {
        var start = new DateTimeOffset(2026, 1, 5, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        var samples = Enumerable.Range(0, 8).Select(index => new SpcSample
        {
            Id = index + 1, ChartId = 1, Revision = 1, Ts = start + index * Minute, Mean = 12, Range = 1,
            SubgroupSize = 1, ValuesJson = "[12]", CenterLine = 10, UpperControlLimit = 20, LowerControlLimit = 0,
            RangeCenter = 1, RangeUpperControlLimit = 3.267, RangeLowerControlLimit = 0, RangeValid = true,
            RuleCodes = index == 7 ? "EightOnOneSide" : ""
        }).ToList();
        var before = new SpcRuleSnapshot(1, 1, 1, SpcChartType.Individuals, 1, 25, false,
            10, 20, 0, 1, 3.267, 0, start, null, null, true, true, true, true, true, false, null);
        var after = before with { ConfigVersion = 2, RuleEightOnOneSide = false, RuleBeyond3Sigma = false };

        var result = SpcRecomputeCalculator.Compare(before, after, samples, start, start + Hour);

        Assert.Equal(8, result.SamplesEvaluated);
        Assert.Equal(1, result.BeforeViolationSamples);
        Assert.Equal(0, result.AfterViolationSamples);
        var diff = Assert.Single(result.Differences);
        Assert.Equal("EightOnOneSide", diff.BeforeRules);
        Assert.Equal("", diff.AfterRules);
    }

    [Fact]
    public void TraceabilityMappingVersionChangesHistoricalOutcome()
    {
        var start = new DateTimeOffset(2026, 1, 5, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        var job = new TraceabilityJob
        {
            Id = 7, Revision = 2, TriggerTagId = 1,
            FieldsJson = """[{"name":"Inspection","tagId":5,"outcomeMapping":{"passValue":2,"failValue":1}}]"""
        };
        var baseline = new TraceabilityRuleSnapshot(7, 1, [new TraceabilityFieldRule("Inspection", 5, 1, 2)]);
        var candidate = TraceabilityRuleSnapshot.From(job);
        var records = new[]
        {
            new TraceabilityRecord
            {
                Id = 11, JobId = 7, Sn = "SN-1", Ts = start + 1000, Outcome = TraceabilityOutcome.Passed,
                ValuesJson = """[{"name":"Inspection","tagId":5,"value":2,"outcome":2}]"""
            }
        };

        var result = TraceabilityRecomputeCalculator.Compute(baseline, candidate, records, start, start + Hour);

        Assert.Equal(1, result.Summary.ChangedRecords);
        var diff = Assert.Single(result.Differences);
        Assert.Equal(TraceabilityOutcome.Failed, diff.Before);
        Assert.Equal(TraceabilityOutcome.Passed, diff.After);
    }

    [Fact]
    public void ShiftExpansionUsesLocalWallClockAcrossDstTransitions()
    {
        var spring = TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), 3, 2, DayOfWeek.Sunday);
        var fall = TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), 11, 1, DayOfWeek.Sunday);
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(new DateTime(2020, 1, 1), new DateTime(2030, 12, 31),
            TimeSpan.FromHours(1), spring, fall);
        var zone = TimeZoneInfo.CreateCustomTimeZone("Scada-Business-DST", TimeSpan.FromHours(-5), "Test DST",
            "Test Standard", "Test Daylight", [rule]);
        var shifts = new[] { new ProductionShift { Id = 1, Name = "全天班", AreaId = 1, StartMinute = 0, EndMinute = 0, Days = 127, Enabled = true } };
        var springStart = new DateTimeOffset(2026, 3, 8, 5, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        var fallStart = new DateTimeOffset(2026, 11, 1, 4, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();

        var springWindow = OeeService.ExpandShifts(shifts, springStart, springStart + 2 * OeeMath.DayMs, zone)
            .Single(window => window.StartTs == springStart);
        var fallWindow = OeeService.ExpandShifts(shifts, fallStart, fallStart + 2 * OeeMath.DayMs, zone)
            .Single(window => window.StartTs == fallStart);

        Assert.Equal(23 * Hour, springWindow.EndTs - springWindow.StartTs);
        Assert.Equal(25 * Hour, fallWindow.EndTs - fallWindow.StartTs);
        Assert.Equal(springStart, springWindow.StartTs);
        Assert.Equal(fallStart, fallWindow.StartTs);
    }

    [Fact]
    public void RuleHashesAreDeterministicAndChangeWithRules()
    {
        var first = BusinessSemanticsHash.OeeRuleHash(OeeRules(false));
        var same = BusinessSemanticsHash.OeeRuleHash(OeeRules(false));
        var changed = BusinessSemanticsHash.OeeRuleHash(OeeRules(true));
        Assert.Equal(first, same);
        Assert.NotEqual(first, changed);
    }
}
