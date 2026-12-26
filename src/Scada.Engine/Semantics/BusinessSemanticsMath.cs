using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Engine.Oee;
using Scada.Engine.Traceability;

namespace Scada.Engine.Semantics;

public sealed record OeeLineRuleSnapshot(
    int Id, string Name, int AreaId, string StateMapJson, bool StateMapStrict,
    int StateFreshnessSec, int CountFreshnessSec, long CounterModulus,
    double IdealCycleSec, double? RatedUnitsPerHour, double? TargetUnitsPerHour, int? ProductId, bool Enabled);

public sealed record OeeProductRuleSnapshot(int Id, string Name, double IdealCycleSec, double? RatedUnitsPerHour);

public sealed record OeeReasonRuleSnapshot(int Id, string Code, string Name, string Category, bool IsPlanned, bool Enabled);

public sealed record OeeShiftRuleSnapshot(
    int Id, string Name, int AreaId, int StartMinute, int EndMinute, int Days, bool Enabled);

/// <summary>OEE 可重算口径：固定时区/日历版本、阈值、微停、计划/故障分类、班次和线体/产品节拍。</summary>
public sealed record OeeRuleSnapshot(
    string TimeZoneId, long CalendarVersion, OeeThresholds Thresholds,
    IReadOnlyList<OeeLineRuleSnapshot> Lines,
    IReadOnlyList<OeeProductRuleSnapshot> Products,
    IReadOnlyList<OeeReasonRuleSnapshot> Reasons,
    IReadOnlyList<OeeShiftRuleSnapshot> Shifts);

public sealed record SpcRuleSnapshot(
    int ChartId, int ConfigVersion, int Revision, SpcChartType ChartType, int SubgroupSize,
    int BaselineSubgroups, bool AutoLimits, double? CenterLine, double? UpperControlLimit, double? LowerControlLimit,
    double? RangeCenter, double? RangeUpperControlLimit, double? RangeLowerControlLimit, long? LimitsEstablishedTs,
    double? SpecUpperLimit, double? SpecLowerLimit, bool RuleBeyond3Sigma, bool RuleTwoOfThreeBeyond2Sigma,
    bool RuleFourOfFiveBeyond1Sigma, bool RuleEightOnOneSide, bool RuleRangeBeyondLimit,
    bool AlarmDuringBaseline, AlarmLevel? FormalAlarmLevel)
{
    public static SpcRuleSnapshot From(SpcChart chart) => new(
        chart.Id, chart.ConfigVersion, chart.Revision, chart.ChartType, chart.SubgroupSize,
        chart.BaselineSubgroups, chart.AutoLimits, chart.CenterLine, chart.UpperControlLimit, chart.LowerControlLimit,
        chart.RangeCenter, chart.RangeUpperControlLimit, chart.RangeLowerControlLimit, chart.LimitsEstablishedTs,
        chart.SpecUpperLimit, chart.SpecLowerLimit, chart.RuleBeyond3Sigma, chart.RuleTwoOfThreeBeyond2Sigma,
        chart.RuleFourOfFiveBeyond1Sigma, chart.RuleEightOnOneSide, chart.RuleRangeBeyondLimit,
        chart.AlarmDuringBaseline, chart.FormalAlarmLevel);

    public SpcChart ToChart() => new()
    {
        Id = ChartId, ConfigVersion = ConfigVersion, Revision = Revision, ChartType = ChartType,
        SubgroupSize = SubgroupSize, BaselineSubgroups = BaselineSubgroups, AutoLimits = AutoLimits,
        CenterLine = CenterLine, UpperControlLimit = UpperControlLimit, LowerControlLimit = LowerControlLimit,
        RangeCenter = RangeCenter, RangeUpperControlLimit = RangeUpperControlLimit, RangeLowerControlLimit = RangeLowerControlLimit,
        LimitsEstablishedTs = LimitsEstablishedTs, SpecUpperLimit = SpecUpperLimit, SpecLowerLimit = SpecLowerLimit,
        RuleBeyond3Sigma = RuleBeyond3Sigma, RuleTwoOfThreeBeyond2Sigma = RuleTwoOfThreeBeyond2Sigma,
        RuleFourOfFiveBeyond1Sigma = RuleFourOfFiveBeyond1Sigma, RuleEightOnOneSide = RuleEightOnOneSide,
        RuleRangeBeyondLimit = RuleRangeBeyondLimit, AlarmDuringBaseline = AlarmDuringBaseline,
        FormalAlarmLevel = FormalAlarmLevel
    };
}

public sealed record TraceabilityFieldRule(string Name, int TagId, double? PassValue = null, double? FailValue = null);

public sealed record TraceabilityRuleSnapshot(int JobId, long Revision, IReadOnlyList<TraceabilityFieldRule> Fields)
{
    public static TraceabilityRuleSnapshot From(TraceabilityJob job) => new(
        job.Id, job.Revision,
        TraceabilityService.Fields(job).Select(field => new TraceabilityFieldRule(
            field.Name, field.TagId, field.OutcomeMapping?.PassValue, field.OutcomeMapping?.FailValue)).ToList());
}

public static class BusinessSemanticsHash
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
        DictionaryKeyPolicy = null,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Json);

    public static string Sha256(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    public static string HashObject<T>(T value) => Sha256(Serialize(value));

    public static string OeeRuleHash(OeeRuleSnapshot snapshot) => HashObject(snapshot);
    public static string SpcRuleHash(SpcChart chart) => HashObject(SpcRuleSnapshot.From(chart));
    public static string TraceabilityRuleHash(TraceabilityJob job) => HashObject(TraceabilityRuleSnapshot.From(job));
}

public sealed record OeeRecomputeSummary(
    long From, long To, double? Availability, double? Performance, double? Quality, double? Oee,
    long PlannedMs, long RunMs, long DownMs, long PlannedDownMs, long FaultMs, long SetupMs, long ExcludedMs,
    double Good, double Reject, double Scrap, double Total, int FaultCount,
    IReadOnlyList<OeeRecomputeLineSummary> Lines);

public sealed record OeeRecomputeLineSummary(
    int LineId, string LineName, double? Availability, double? Performance, double? Quality, double? Oee,
    long PlannedMs, long RunMs, long DownMs, long PlannedDownMs, long FaultMs, long SetupMs, long ExcludedMs,
    double Good, double Reject, double Scrap, double Total, int FaultCount);

public static class OeeRecomputeCalculator
{
    public static OeeRecomputeSummary Compute(
        OeeRuleSnapshot rules, long from, long to, long now, IReadOnlyCollection<int>? lineIds,
        IReadOnlyList<DowntimeEvent> downtimeEvents, IReadOnlyList<OeeExcludedInterval> anomalies,
        IReadOnlyList<ProductionCountCorrection> corrections, IReadOnlyList<OeeRollup> rollups)
    {
        var zone = ResolveZone(rules.TimeZoneId);
        var reasons = rules.Reasons.ToDictionary(reason => reason.Id, reason => new DowntimeReason
        {
            Id = reason.Id, Code = reason.Code, Name = reason.Name,
            Category = Enum.TryParse<OeeLossCategory>(reason.Category, true, out var category) ? category : OeeLossCategory.Availability,
            IsPlanned = reason.IsPlanned, Enabled = reason.Enabled
        });
        var lines = rules.Lines.Where(line => lineIds is null || lineIds.Contains(line.Id)).OrderBy(line => line.Id).ToList();
        var products = rules.Products.ToDictionary(product => product.Id);
        var summaries = new List<OeeRecomputeLineSummary>();
        foreach (var line in lines)
        {
            var lineEvents = downtimeEvents.Where(row => row.LineId == line.Id && row.Confirmed).ToList();
            var lineAnomalies = anomalies.Where(row => row.LineId == line.Id).ToList();
            IEnumerable<ProductionCountCorrection> approvedCorrections = corrections.Where(row =>
                row.LineId == line.Id && string.Equals(string.IsNullOrWhiteSpace(row.Status) ? CorrectionApprovalStatuses.Approved : row.Status,
                    CorrectionApprovalStatuses.Approved, StringComparison.Ordinal));
            var slices = new List<OeeCountSlice>();
            var lineRollups = rollups.Where(row => row.LineId == line.Id && row.Granularity is OeeRollup.Minute or OeeRollup.Hour)
                .OrderBy(row => row.BucketTs).ToList();
            var minutes = lineRollups.Where(row => row.Granularity == OeeRollup.Minute).ToList();
            var hours = lineRollups.Where(row => row.Granularity == OeeRollup.Hour)
                .Where(hour => !minutes.Any(minute => minute.BucketTs >= hour.BucketTs && minute.BucketTs < hour.BucketTs + OeeMath.HourMs))
                .ToList();
            foreach (var rollup in minutes.Concat(hours))
            {
                var width = rollup.Granularity == OeeRollup.Minute ? OeeMath.MinuteMs : OeeMath.HourMs;
                var ideal = IdealCycle(line, rollup.ProductId, products);
                slices.Add(new OeeCountSlice(rollup.BucketTs, rollup.BucketTs + width, rollup.GoodCount, rollup.RejectCount,
                    rollup.ScrapCount, ideal, line.TargetUnitsPerHour ?? 0, rollup.ProductId));
            }
            foreach (var correction in approvedCorrections)
            {
                var ideal = IdealCycle(line, correction.ProductId, products);
                slices.Add(new OeeCountSlice(correction.PeriodFrom, correction.PeriodTo, correction.GoodDelta,
                    correction.RejectDelta, correction.ScrapDelta, ideal, line.TargetUnitsPerHour ?? 0, correction.ProductId));
            }
            var intervals = OeeService.BuildIntervals(from, to, lineEvents, reasons, lineAnomalies, line.StateMapStrict);
            var shifts = OeeService.ExpandShifts(rules.Shifts.Where(shift => shift.AreaId == line.AreaId)
                .Select(ToShift).ToList(), from, to, zone);
            var kpi = OeeMath.Analyze(from, to, now, intervals, slices, shifts, rules.Thresholds, line.Id, line.Name);
            summaries.Add(new OeeRecomputeLineSummary(line.Id, line.Name, kpi.Availability, kpi.Performance, kpi.Quality,
                kpi.Oee, kpi.PlannedMs, kpi.RunMs, kpi.DownMs, kpi.PlannedDownMs, kpi.FaultMs, kpi.SetupMs,
                kpi.ExcludedMs, kpi.Good, kpi.Reject, kpi.Scrap, kpi.Total, kpi.FaultCount));
        }
        long planned = summaries.Sum(x => x.PlannedMs), run = summaries.Sum(x => x.RunMs), down = summaries.Sum(x => x.DownMs);
        long plannedDown = summaries.Sum(x => x.PlannedDownMs), fault = summaries.Sum(x => x.FaultMs), setup = summaries.Sum(x => x.SetupMs);
        long excluded = summaries.Sum(x => x.ExcludedMs);
        double good = summaries.Sum(x => x.Good), reject = summaries.Sum(x => x.Reject), scrap = summaries.Sum(x => x.Scrap);
        var total = good + reject + scrap;
        var availability = planned > 0 ? run / (double)planned : (double?)null;
        // 多线性能率没有逐行 idealSeconds 加权时以行 OEE 口径汇总比值不可比，单线直接沿用，多线按有效行加权。
        var weighted = summaries.Where(row => row.Performance is not null && row.RunMs > 0).ToList();
        double? performance = weighted.Count == 0 ? null :
            weighted.Sum(row => row.Performance!.Value * row.RunMs) / weighted.Sum(row => row.RunMs);
        var quality = total > 0 ? good / total : (double?)null;
        var oee = availability is double a && performance is double p && quality is double q ? a * p * q : (double?)null;
        return new OeeRecomputeSummary(from, to, availability, performance, quality, oee, planned, run, down,
            plannedDown, fault, setup, excluded, good, reject, scrap, total, summaries.Sum(row => row.FaultCount), summaries);
    }

    private static double IdealCycle(OeeLineRuleSnapshot line, int? productId, IReadOnlyDictionary<int, OeeProductRuleSnapshot> products)
    {
        var id = productId ?? line.ProductId;
        if (id is int productKey && products.TryGetValue(productKey, out var product))
            return OeeMath.EffectiveIdealCycleSec(product.RatedUnitsPerHour, product.IdealCycleSec);
        return OeeMath.EffectiveIdealCycleSec(line.RatedUnitsPerHour, line.IdealCycleSec);
    }

    private static ProductionShift ToShift(OeeShiftRuleSnapshot shift) => new()
    {
        Id = shift.Id, Name = shift.Name, AreaId = shift.AreaId, StartMinute = shift.StartMinute,
        EndMinute = shift.EndMinute, Days = shift.Days, Enabled = shift.Enabled
    };

    private static TimeZoneInfo ResolveZone(string id)
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
        catch (Exception) { return TimeZoneInfo.Local; }
    }
}

public sealed record SpcRecomputeDifference(
    long SampleId, long Ts, string BeforeRules, string AfterRules,
    double? BeforeCp, double? AfterCp, double? BeforeCpk, double? AfterCpk);

public sealed record SpcRecomputeResult(
    int ChartId, int SamplesEvaluated, int ChangedSamples, int BeforeViolationSamples, int AfterViolationSamples,
    IReadOnlyList<SpcRecomputeDifference> Differences);

public static class SpcRecomputeCalculator
{
    public static SpcRecomputeResult Compute(SpcRuleSnapshot snapshot, IReadOnlyList<SpcSample> samples, long from, long to)
    {
        var chart = snapshot.ToChart();
        var ordered = samples.Where(row => row.ChartId == snapshot.ChartId && row.Revision == snapshot.Revision && row.Ts <= to)
            .OrderBy(row => row.Ts).ThenBy(row => row.Id).ToList();
        var differences = new List<SpcRecomputeDifference>();
        var evaluated = 0;
        var beforeViolation = 0;
        var afterViolation = 0;
        for (var index = 0; index < ordered.Count; index++)
        {
            var sample = ordered[index];
            if (sample.Ts < from) continue;
            evaluated++;
            var beforeRules = NormalizeRules(sample.RuleCodes);
            if (beforeRules.Length > 0) beforeViolation++;
            var limits = Limits(snapshot, sample);
            var afterRules = limits is null ? "" : NormalizeRules(string.Join(",",
                SpcMath.Evaluate(ordered.Take(index + 1).Select(row => row.Mean).ToArray(),
                    ordered.Take(index + 1).Select(row => row.Range).ToArray(), limits, chart,
                    ordered.Take(index + 1).Select(row => row.GapBefore).ToArray(),
                    ordered.Take(index + 1).Select(row => row.RangeValid).ToArray()).Select(rule => rule.ToString())));
            if (afterRules.Length > 0) afterViolation++;
            var (cp, cpk) = limits is null
                ? (null, null)
                : SpcMath.Capability(limits.CenterLine, limits.SigmaWithin, snapshot.SpecUpperLimit, snapshot.SpecLowerLimit);
            if (!string.Equals(beforeRules, afterRules, StringComparison.Ordinal)
                || !Same(sample.Cp, cp) || !Same(sample.Cpk, cpk))
                differences.Add(new SpcRecomputeDifference(sample.Id, sample.Ts, beforeRules, afterRules,
                    sample.Cp, cp, sample.Cpk, cpk));
        }
        return new SpcRecomputeResult(snapshot.ChartId, evaluated, differences.Count, beforeViolation, afterViolation, differences);
    }

    public static SpcRecomputeResult Compare(SpcRuleSnapshot baseline, SpcRuleSnapshot candidate,
        IReadOnlyList<SpcSample> samples, long from, long to)
    {
        var beforeChart = baseline.ToChart();
        var afterChart = candidate.ToChart();
        var ordered = samples.Where(row => row.ChartId == candidate.ChartId && row.Revision == candidate.Revision && row.Ts <= to)
            .OrderBy(row => row.Ts).ThenBy(row => row.Id).ToList();
        var differences = new List<SpcRecomputeDifference>();
        var evaluated = 0;
        var beforeViolation = 0;
        var afterViolation = 0;
        for (var index = 0; index < ordered.Count; index++)
        {
            var sample = ordered[index];
            if (sample.Ts < from) continue;
            evaluated++;
            var prefix = ordered.Take(index + 1).ToList();
            var means = prefix.Select(row => row.Mean).ToArray();
            var ranges = prefix.Select(row => row.Range).ToArray();
            var gaps = prefix.Select(row => row.GapBefore).ToArray();
            var validRanges = prefix.Select(row => row.RangeValid).ToArray();
            var beforeLimits = Limits(baseline, sample);
            var afterLimits = Limits(candidate, sample);
            var beforeRules = beforeLimits is null ? "" : NormalizeRules(string.Join(",",
                SpcMath.Evaluate(means, ranges, beforeLimits, beforeChart, gaps, validRanges).Select(rule => rule.ToString())));
            var afterRules = afterLimits is null ? "" : NormalizeRules(string.Join(",",
                SpcMath.Evaluate(means, ranges, afterLimits, afterChart, gaps, validRanges).Select(rule => rule.ToString())));
            if (beforeRules.Length > 0) beforeViolation++;
            if (afterRules.Length > 0) afterViolation++;
            var beforeCapability = beforeLimits is null ? (null, null) : SpcMath.Capability(beforeLimits.CenterLine, beforeLimits.SigmaWithin,
                baseline.SpecUpperLimit, baseline.SpecLowerLimit);
            var afterCapability = afterLimits is null ? (null, null) : SpcMath.Capability(afterLimits.CenterLine, afterLimits.SigmaWithin,
                candidate.SpecUpperLimit, candidate.SpecLowerLimit);
            if (!string.Equals(beforeRules, afterRules, StringComparison.Ordinal)
                || !Same(beforeCapability.Item1, afterCapability.Item1) || !Same(beforeCapability.Item2, afterCapability.Item2))
                differences.Add(new SpcRecomputeDifference(sample.Id, sample.Ts, beforeRules, afterRules,
                    beforeCapability.Item1, afterCapability.Item1, beforeCapability.Item2, afterCapability.Item2));
        }
        return new SpcRecomputeResult(candidate.ChartId, evaluated, differences.Count, beforeViolation, afterViolation, differences);
    }

    private static bool Same(double? left, double? right) =>
        left.HasValue == right.HasValue && (!left.HasValue || Math.Abs(left.Value - right!.Value) < 1e-9);

    private static string NormalizeRules(string? codes) =>
        string.Join(",", (codes ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal).OrderBy(code => code, StringComparer.Ordinal));

    private static SpcLimits? Limits(SpcRuleSnapshot snapshot, SpcSample sample)
    {
        double? center = snapshot.CenterLine, ucl = snapshot.UpperControlLimit, lcl = snapshot.LowerControlLimit;
        double? rangeCenter = snapshot.RangeCenter, rangeUcl = snapshot.RangeUpperControlLimit, rangeLcl = snapshot.RangeLowerControlLimit;
        bool provisional = snapshot.LimitsEstablishedTs is null;
        if (center is null || ucl is null || lcl is null)
        {
            center = sample.CenterLine; ucl = sample.UpperControlLimit; lcl = sample.LowerControlLimit;
            rangeCenter = sample.RangeCenter; rangeUcl = sample.RangeUpperControlLimit; rangeLcl = sample.RangeLowerControlLimit;
            provisional = sample.LimitsProvisional;
        }
        if (center is not double c || ucl is not double u || lcl is not double l || u <= l) return null;
        var size = snapshot.ChartType == SpcChartType.Individuals ? 1 : Math.Clamp(snapshot.SubgroupSize, 2, 10);
        var sigma = rangeCenter is > 0 ? rangeCenter.Value / SpcMath.D2(size) : (u - l) / 6;
        return sigma > 0 && double.IsFinite(sigma)
            ? new SpcLimits(c, u, l, rangeCenter, rangeUcl, rangeLcl, sigma, provisional)
            : null;
    }
}

public sealed record TraceabilityRecomputeDifference(
    long RecordId, string Sn, long Ts, TraceabilityOutcome Before, TraceabilityOutcome After);

public sealed record TraceabilityRecomputeSummary(
    int JobId, int RecordsEvaluated, int ChangedRecords, int BeforePassed, int BeforeFailed,
    int AfterPassed, int AfterFailed);

public sealed record TraceabilityRecomputeResult(
    TraceabilityRecomputeSummary Summary, IReadOnlyList<TraceabilityRecomputeDifference> Differences);

public static class TraceabilityRecomputeCalculator
{
    public static TraceabilityRecomputeResult Compute(
        TraceabilityRuleSnapshot baseline, TraceabilityRuleSnapshot candidate,
        IReadOnlyList<TraceabilityRecord> records, long from, long to)
    {
        var selected = records.Where(row => row.JobId == candidate.JobId && row.Ts >= from && row.Ts <= to)
            .OrderBy(row => row.Ts).ThenBy(row => row.Id).ToList();
        var differences = new List<TraceabilityRecomputeDifference>();
        int beforePassed = 0, beforeFailed = 0, afterPassed = 0, afterFailed = 0;
        foreach (var record in selected)
        {
            var values = TraceabilityService.Values(record);
            var before = Evaluate(baseline, values, record.Outcome);
            var after = Evaluate(candidate, values, record.Outcome);
            if (before == TraceabilityOutcome.Passed) beforePassed++;
            else if (before == TraceabilityOutcome.Failed) beforeFailed++;
            if (after == TraceabilityOutcome.Passed) afterPassed++;
            else if (after == TraceabilityOutcome.Failed) afterFailed++;
            if (before != after) differences.Add(new TraceabilityRecomputeDifference(record.Id, record.Sn, record.Ts, before, after));
        }
        return new TraceabilityRecomputeResult(
            new TraceabilityRecomputeSummary(candidate.JobId, selected.Count, differences.Count,
                beforePassed, beforeFailed, afterPassed, afterFailed), differences);
    }

    private static TraceabilityOutcome Evaluate(
        TraceabilityRuleSnapshot snapshot, IReadOnlyList<TraceabilityValue> values, TraceabilityOutcome fallback)
    {
        if (snapshot.Fields.Count == 0) return fallback;
        foreach (var field in snapshot.Fields)
        {
            if (field.PassValue is not double pass || field.FailValue is not double fail) continue;
            var value = values.FirstOrDefault(row => row.TagId == field.TagId)
                ?? values.FirstOrDefault(row => string.Equals(row.Name, field.Name, StringComparison.OrdinalIgnoreCase));
            if (value is null || !double.IsFinite(value.Value)) continue;
            if (Math.Abs(value.Value - pass) < 1e-9) return TraceabilityOutcome.Passed;
            if (Math.Abs(value.Value - fail) < 1e-9) return TraceabilityOutcome.Failed;
            return TraceabilityOutcome.Unknown;
        }
        return TraceabilityOutcome.NotEvaluated;
    }
}
