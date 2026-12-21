namespace Scada.Core.Models;

/// <summary>异常输入在重放时间窗内的连续区间（原因：Missing/BadQuality/Stale/Simulated 等）。</summary>
public sealed record CalculationAbnormalWindow(
    int TagId,
    string Name,
    long From,
    long To,
    string Kind,
    string Reason,
    int Samples);

/// <summary>某个异常输入对下游节点/输出的影响统计（单独于正常新旧差异列出）。</summary>
public sealed record CalculationDownstreamEffect(
    int TagId,
    string Name,
    string Output,
    int AbnormalSamples,
    int ChangedSamples,
    double? MaxDelta,
    string? Example);

public sealed record CalculationAbnormalImpact(
    int TagId,
    string Name,
    IReadOnlyList<CalculationAbnormalWindow> Windows,
    IReadOnlyList<CalculationDownstreamEffect> Downstream);

/// <summary>单个输出的新旧对比汇总。</summary>
public sealed record CalculationOutputDiff(
    string Output,
    int TagId,
    double? OldValue,
    double? NewValue,
    double? Delta,
    double? MaxAbsDelta,
    double? MeanAbsDelta,
    int SampleCount,
    int ChangedSamples,
    int OldGoodSamples,
    int NewGoodSamples,
    int AbnormalInputSamples,
    int ChangedDuringAbnormal,
    double? MaxDeltaDuringAbnormal);

/// <summary>表达式测点重放的逐样本对比点（最多保留前 500 个）。</summary>
public sealed record CalculationReplaySample(
    long Ts,
    double? OldValue,
    string? OldQuality,
    double? NewValue,
    string? NewQuality,
    bool Simulated,
    bool AbnormalInput);

/// <summary>计算任务重放的逐样本输出点（最多保留前 200 个）。</summary>
public sealed record CalculationJobReplaySample(
    long Ts,
    IReadOnlyDictionary<string, double?> OldOutputs,
    IReadOnlyDictionary<string, double?> NewOutputs,
    string OldQuality,
    string NewQuality,
    bool Simulated,
    bool AbnormalInput);

/// <summary>发布/修改前的历史样本对比结果：新旧输出差异与异常输入下游影响分开给出。</summary>
public sealed record CalculationCompareResult(
    string Kind,
    int? TargetId,
    string Name,
    string OldFormula,
    long? OldFormulaVersion,
    string NewFormula,
    long NewFormulaVersion,
    long From,
    long To,
    string TimeZoneId,
    long CalendarVersion,
    IReadOnlyList<CalculationOutputDiff> Outputs,
    IReadOnlyList<CalculationAbnormalImpact> AbnormalImpacts,
    IReadOnlyList<CalculationReplaySample> Samples,
    bool Truncated,
    string Summary,
    IReadOnlyList<CalculationJobReplaySample>? JobSamples = null);

public sealed record ShiftOutputDifference(
    string Output,
    double? OldValue,
    double? NewValue,
    double? Delta,
    double? RelativePercent);

/// <summary>班次结算重算结果：校验冻结的时区、日历版本、公式版本与时间窗是否仍一致。</summary>
public sealed record ShiftSettlementRecomputeResult(
    long SettlementId,
    int JobId,
    string ShiftKey,
    long FromTs,
    long ToTs,
    string TimeZoneId,
    long CalendarVersion,
    long FormulaVersion,
    IReadOnlyDictionary<string, double> Values,
    bool TimeZoneMatches,
    bool CalendarVersionMatches,
    bool WindowMatches,
    bool ValuesMatch,
    bool InputDigestMatches,
    bool Consistent,
    IReadOnlyList<ShiftOutputDifference> Differences,
    int SampleCount,
    int AbnormalSamples,
    string Summary);

/// <summary>修改公式后在同一跨夜班时间窗上重放并解释差异来源。</summary>
public sealed record ShiftSettlementCompareResult(
    long SettlementId,
    int JobId,
    string ShiftKey,
    long FromTs,
    long ToTs,
    string TimeZoneId,
    long CalendarVersion,
    string OldFormula,
    long OldFormulaVersion,
    string NewFormula,
    long NewFormulaVersion,
    IReadOnlyDictionary<string, double> OldValues,
    IReadOnlyDictionary<string, double> NewValues,
    IReadOnlyList<ShiftOutputDifference> Differences,
    IReadOnlyList<CalculationAbnormalImpact> AbnormalImpacts,
    IReadOnlyList<string> DifferenceSources,
    string Summary);
