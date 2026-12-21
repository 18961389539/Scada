using Scada.Core.Enums;

namespace Scada.Core.Models;

/// <summary>
/// 计算解释中的单个输入快照：保留该次求值实际使用的时间、单位、质量与仿真状态。
/// Abnormal 标出会阻断正常求值的输入（缺失、质量非正常、过期、时间异常、配置未确认等）。
/// </summary>
public sealed record CalculationInputTrace(
    int TagId,
    string Name,
    double? Value,
    long? Ts,
    string? Unit,
    TagQuality? Quality,
    bool Simulated,
    long? AgeMs,
    int? MaxAgeMs,
    bool Fresh,
    bool Abnormal,
    string? Issue,
    string? Treatment = null,
    long? SourceTs = null);

/// <summary>
/// 计算链上单个节点的解释：公式版本、该节点的输入与输出状态。
/// </summary>
public sealed record CalculationNodeTrace(
    int TagId,
    string Name,
    string Formula,
    long FormulaVersion,
    long EvaluatedAtTs,
    double? Value,
    TagQuality Quality,
    bool Simulated,
    string? Error,
    IReadOnlyList<CalculationInputTrace> Inputs);

/// <summary>
/// 计算结果解释快照。Expression 测点保留 CalculationRevision，计算任务保留发布/配置版本；
/// 每次求值都会记录输入的时间、单位、质量与仿真状态，供解释页与差异溯源使用。
/// </summary>
public sealed record CalculationExplanation(
    string Kind,
    int TagId,
    string Name,
    string Output,
    string? Unit,
    long FormulaVersion,
    string Formula,
    long EvaluatedAtTs,
    double? Value,
    TagQuality Quality,
    bool Simulated,
    string? Error,
    IReadOnlyList<CalculationInputTrace> Inputs,
    int? JobId = null,
    string? PeriodKey = null,
    string? TimeZoneId = null,
    long? CalendarVersion = null,
    string? Treatment = null,
    string? Source = null,
    long? SourceTs = null,
    long? ConfigVersion = null,
    IReadOnlyList<CalculationNodeTrace>? Chain = null);

/// <summary>解释页列表项：在解释快照之外附带当前配置中的公式版本是否已变化。</summary>
public sealed record CalculationExplanationSummary(
    int TagId,
    string Name,
    string Kind,
    string? Unit,
    long FormulaVersion,
    long? CurrentFormulaVersion,
    bool FormulaVersionChanged,
    double? Value,
    TagQuality Quality,
    bool Simulated,
    string? Error,
    long EvaluatedAtTs,
    int InputCount,
    int AbnormalInputCount,
    bool? Fresh);

/// <summary>解释页详情：最新解释、同一测点保留的历史公式版本解释与当前配置版本。</summary>
public sealed record CalculationExplanationDetail(
    CalculationExplanation Explanation,
    IReadOnlyList<CalculationExplanation> Versions,
    long? CurrentFormulaVersion);

/// <summary>结果解释测试/调用使用的快速构造入口（仅组合常用字段）。</summary>
public static class CalculationExplanationFactory
{
    public static CalculationExplanation ForCalculated(
        Entities.Tag tag, long evaluatedAtTs, double? value, TagQuality quality, bool simulated, string? error,
        IReadOnlyList<CalculationInputTrace> inputs, string? source = null, long? sourceTs = null,
        long? configVersion = null)
        => new("calculated", tag.Id, tag.Name, tag.Name, tag.Unit, tag.CalculationRevision, tag.Expression,
            evaluatedAtTs, value, quality, simulated, error, inputs, ConfigVersion: configVersion,
            Source: source, SourceTs: sourceTs);
}
