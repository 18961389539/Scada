using System.Globalization;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;

namespace Scada.Engine.Calculations;

/// <summary>计算任务/表达式解释快照的公共构造逻辑，保证输入时间、单位、质量与仿真状态口径一致。</summary>
public static class CalculationExplanationBuilder
{
    public static CalculationInputTrace Input(int tagId, Tag? tag, TagValue? value, long now, int maxAgeMs, string? treatment = null)
    {
        var age = value is null ? (long?)null : now - value.Ts;
        var finite = value is not null && double.IsFinite(value.Value);
        string? issue = null;
        if (value is null) issue = "缺失";
        else if (value.Quality != TagQuality.Good) issue = $"质量非正常（{value.Quality}）";
        else if (!finite) issue = "数值无效";
        else if (age > maxAgeMs) issue = $"已过期（{age}ms > {maxAgeMs}ms）";
        var fresh = value is not null && value.Quality == TagQuality.Good && finite && age <= maxAgeMs;
        return new CalculationInputTrace(
            tagId, tag?.Name ?? $"#{tagId}", finite ? value!.Value : null, value?.Ts, tag?.Unit ?? value?.Unit,
            value?.Quality, value?.Simulated ?? false, age, maxAgeMs, fresh, issue is not null, issue,
            treatment, value?.SourceTs);
    }

    public static string JobFormula(CalcJob job)
    {
        if (job.IsScript) return job.Script;
        static string D(double value) => value.ToString("G12", CultureInfo.InvariantCulture);
        return job.Kind switch
        {
            CalcJobKind.Accumulator => job.Mode == AccumulatorMode.Pulse
                ? $"Accumulator(Pulse, factor={D(job.Factor)}, counterMax={(job.CounterMax is double max ? D(max) : "null")}, maxDelta={(job.MaxDelta is double delta ? D(delta) : "null")}, maxGapSec={job.MaxGapSec})"
                : $"Accumulator(Flow, factor={D(job.Factor)}, badQuality={job.BadQuality}, maxGapSec={job.MaxGapSec})",
            CalcJobKind.RunHours => $"RunHours(threshold={D(job.RunThreshold)}, badQuality={job.BadQuality}, maxGapSec={job.MaxGapSec}, maintenanceHours={(job.MaintenanceHours is double hours ? D(hours) : "null")})",
            CalcJobKind.Energy => $"Energy(factor={D(job.Factor)}, badQuality={job.BadQuality}, maxGapSec={job.MaxGapSec}, tou={job.TouJson})",
            _ => job.Script
        };
    }

    public static long JobFormulaVersion(CalcJob job) => job.IsScript ? (job.PublishedRevision > 0 ? job.PublishedRevision : job.Revision) : job.Revision;

    public static string? JobTreatment(CalcJob job, IReadOnlyList<CalculationInputTrace> inputs)
    {
        if (job.IsScript) return null;
        var input = inputs.FirstOrDefault();
        if (input is null) return null;
        return input.Fresh && input.Quality == TagQuality.Good ? "Measured" : job.BadQuality switch
        {
            BadQualityPolicy.Hold => "Hold",
            BadQualityPolicy.Zero => "Zero",
            _ => "Skip"
        };
    }

    public static CalculationExplanation ForJob(
        CalcJob job, int outputTagId, Tag? outputTag, string outputName, IReadOnlyList<CalculationInputTrace> inputs,
        double? value, TagQuality quality, bool simulated, string? error, long now, string timeZoneId, long? calendarVersion,
        string? periodKey, long? configVersion = null)
    {
        return new CalculationExplanation(
            "calc-job", outputTagId, outputTag?.Name ?? $"{job.Name}.{outputName}", outputName, outputTag?.Unit,
            JobFormulaVersion(job), JobFormula(job), now, value, quality, simulated, error, inputs,
            JobId: job.Id, PeriodKey: periodKey, TimeZoneId: timeZoneId, CalendarVersion: calendarVersion,
            Treatment: JobTreatment(job, inputs), Source: TagValueFactory.CalcJobSource(job.Id),
            SourceTs: null, ConfigVersion: configVersion);
    }
}
