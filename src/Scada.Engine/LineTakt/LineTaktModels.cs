using System.Globalization;

namespace Scada.Engine.LineTakt;

/// <summary>节拍瓶颈分析运行参数。所有判定阈值集中配置，不硬编码在分析逻辑里。</summary>
public sealed record LineTaktOptions
{
    /// <summary>配置文件路径。为空时由 DI 按配置库目录解析。</summary>
    public string? ConfigPath { get; init; }
    /// <summary>每个工站最多保留的节拍样本数。</summary>
    public int MaxSamplesPerStation { get; init; } = 2000;
    /// <summary>趋势结论所需的最少样本数，不足时不出趋势判断。</summary>
    public int MinSamplesForTrend { get; init; } = 20;
    /// <summary>P95 相对标准节拍超差比例，达到后标记波动风险。</summary>
    public double P95WarningRatio { get; init; } = 0.10;
    /// <summary>有效节拍差距在此比例内视为并列瓶颈候选。</summary>
    public double BottleneckTieRatio { get; init; } = 0.05;
    /// <summary>单工站被动等待（缺料+堵塞）占节拍比例超过此值标记上游/下游等待。</summary>
    public double PassiveWaitRatio { get; init; } = 0.35;
    /// <summary>单工站人工等待占节拍比例超过此值标记人工等待偏高。</summary>
    public double ManualWaitRatio { get; init; } = 0.20;
    /// <summary>最多输出的改善建议条数。</summary>
    public int MaxRecommendations { get; init; } = 8;
}

/// <summary>产线工站定义（串行拓扑）。StandardCycleMs 为该工站设计/标准单件节拍，是理论产能的硬约束。</summary>
public sealed record StationDefinition(
    string Id,
    string Name,
    int Sequence,
    double StandardCycleMs,
    int? DeviceId = null,
    int? AreaId = null,
    double? TargetCycleMs = null,
    bool Enabled = true,
    long Revision = 1,
    long? UpdatedTs = null)
{
    public string Validate()
    {
        if (string.IsNullOrWhiteSpace(Id)) return "工站编号不能为空";
        if (string.IsNullOrWhiteSpace(Name)) return "工站名称不能为空";
        if (Sequence <= 0) return "工站顺序必须大于 0";
        if (!double.IsFinite(StandardCycleMs) || StandardCycleMs <= 0) return "标准节拍必须大于 0";
        if (TargetCycleMs is double t && (!double.IsFinite(t) || t <= 0)) return "目标节拍必须大于 0";
        return "";
    }
}

/// <summary>
/// 单件节拍样本及时间分解。所有耗时单位毫秒，时间守恒：
/// CycleMs = MachineMs + RepeatActionMs + ManualWaitMs + StarvedMs + BlockedMs + UnattributedMs。
/// 可为 null 的分量表示未采集/未分解，绝不按 0 猜测。
/// </summary>
public sealed record StationCycleSample(
    string StationId,
    long Ts,
    double CycleMs,
    double? MachineMs = null,
    double? StarvedMs = null,
    double? BlockedMs = null,
    double? ManualWaitMs = null,
    int? RepeatActionCount = null,
    double? RepeatActionMs = null,
    string? Source = null,
    bool Simulated = false,
    bool QualityInvalid = false)
{
    public const string SourceObserved = "observed";
    public const string SourceActionTiming = "action-timing";
    public const string SourceManual = "manual";

    /// <summary>样本是否可用于节拍判定：坏质量、仿真值、非正节拍一律剔除。</summary>
    public bool IsUsable => !Simulated && !QualityInvalid && double.IsFinite(CycleMs) && CycleMs > 0;

    /// <summary>被动等待（其他工站约束引起），不计入本工站有效占用。</summary>
    public double? PassiveWaitMs => Merge(StarvedMs, BlockedMs);

    /// <summary>本工站有效占用节拍 = 总节拍 - 上游缺料 - 下游堵塞。含设备动作、人工等待与异常重复动作。</summary>
    public double? OccupiedCycleMs => PassiveWaitMs is double p ? Math.Max(0, CycleMs - p) : null;

    /// <summary>未归类时间；仅当所有分量都已提供时才计算，避免把未分解误算成 0。</summary>
    public double? UnattributedMs
    {
        get
        {
            if (MachineMs is null || StarvedMs is null || BlockedMs is null ||
                ManualWaitMs is null || RepeatActionMs is null) return null;
            var known = MachineMs.Value + StarvedMs.Value + BlockedMs.Value +
                        ManualWaitMs.Value + RepeatActionMs.Value;
            return Math.Round(CycleMs - known, 3);
        }
    }

    public static double? Merge(params double?[] parts)
    {
        var sum = 0.0;
        foreach (var p in parts)
        {
            if (p is null) return null;
            if (!double.IsFinite(p.Value)) return null;
            sum += Math.Max(0, p.Value);
        }
        return sum;
    }
}

/// <summary>工站节拍统计与自动判断。</summary>
public sealed record StationCycleStats(
    string StationId,
    string Name,
    int Sequence,
    int SampleCount,
    double StandardCycleMs,
    double? TargetCycleMs,
    double MeanCycleMs,
    double P50CycleMs,
    double P95CycleMs,
    double P99CycleMs,
    double MinCycleMs,
    double MaxCycleMs,
    double StdDevMs,
    double MeanOccupiedCycleMs,
    double? MeanMachineMs,
    double? MeanStarvedMs,
    double? MeanBlockedMs,
    double? MeanManualWaitMs,
    double? MeanRepeatActionMs,
    double? MeanUnattributedMs,
    double? RepeatActionRate,
    double? PassiveWaitRatio,
    double? ManualWaitRatio,
    double Utilization,
    double P95ExcessRatio,
    double? OccupiedTrendMsPer100,
    string Judgement,
    string Basis,
    IReadOnlyList<string> DataGaps,
    IReadOnlyList<string> Evidences)
{
    public const string JudgementNormal = "normal";
    public const string JudgementBottleneck = "bottleneck";
    public const string JudgementBottleneckCandidate = "bottleneck_candidate";
    public const string JudgementWaitingUpstream = "waiting_upstream";
    public const string JudgementWaitingDownstream = "waiting_downstream";
    public const string JudgementManualWait = "manual_wait";
    public const string JudgementVariance = "p95_variance";
    public const string JudgementRepeatAction = "repeat_action";
    public const string JudgementInsufficientData = "insufficient_data";

    public const string BasisObserved = "observed";
    public const string BasisPartial = "partial-decomposition";
    public const string BasisNoDecomposition = "no-decomposition";
    public const string BasisDerived = "derived";
}

/// <summary>上游缺料或下游堵塞的归因记录。</summary>
public sealed record WaitAttribution(
    string StationId,
    string StationName,
    int Sequence,
    double MeanWaitMs,
    double ShareOfTotalWait,
    double ShareOfStationCycle,
    string LikelyConstraintStationId,
    string LikelyConstraintStationName,
    string Basis,
    string Evidence);

/// <summary>瓶颈判定结论，区分约束工站、原始节拍最大与 P95 最大。</summary>
public sealed record BottleneckAssessment(
    string? ConstraintStationId,
    string? ConstraintStationName,
    double? ConstraintOccupiedMs,
    string? RawMaxCycleStationId,
    string? P95MaxStationId,
    IReadOnlyList<string> CandidateStationIds,
    string Basis,
    string Confidence,
    string Explanation,
    string? NextBottleneckAfterImprovementId,
    string? NextBottleneckAfterImprovementName,
    IReadOnlyList<WaitAttribution> UpstreamStarvation,
    IReadOnlyList<WaitAttribution> DownstreamBlocking);

/// <summary>单个产能改善仿真情景。所有产能数字均为仿真估算，不等于现场实际收益。</summary>
public sealed record CapacityScenario(
    string Id,
    string Name,
    string Description,
    IReadOnlyList<string> Assumptions,
    IReadOnlyList<string> EvidenceStationIds,
    double BaselineUnitsPerHour,
    double SimulatedUnitsPerHour,
    double GainUnitsPerHour,
    double GainPercent,
    double TheoreticalUpperBoundPercent,
    string? NewBottleneckStationId,
    string? NewBottleneckStationName,
    bool BottleneckShifted,
    string EstimateKind,
    string Confidence);

/// <summary>产能与仿真估算汇总。明确区分仿真估算、理论上限和实际收益。</summary>
public sealed record CapacitySimulation(
    double? ObservedLineCycleMs,
    double? EffectiveLineCycleMs,
    double? BaselineUnitsPerHour,
    double? TheoreticalMaxUnitsPerHour,
    double? TheoreticalUpperBoundPercent,
    IReadOnlyList<CapacityScenario> Scenarios,
    string EstimateKind,
    string EstimateVsActualNote,
    IReadOnlyList<string> RealizationRisks,
    IReadOnlyList<string> ValidationPlan);

/// <summary>有依据的改善建议。Finding 基于观测，EstimatedGainPercent 基于仿真估算。</summary>
public sealed record ImprovementRecommendation(
    int Rank,
    string Priority,
    string Category,
    string StationId,
    string StationName,
    string Finding,
    IReadOnlyList<string> Evidences,
    string Action,
    double? EstimatedGainPercent,
    string EstimateKind,
    string ValidationMethod,
    string FindingBasis);

/// <summary>只读节拍瓶颈分析报告。</summary>
public sealed record LineTaktReport(
    long From,
    long To,
    long GeneratedTs,
    bool ReadOnly,
    IReadOnlyList<StationDefinition> Stations,
    IReadOnlyList<StationCycleStats> Stats,
    BottleneckAssessment Bottleneck,
    CapacitySimulation Capacity,
    IReadOnlyList<ImprovementRecommendation> Recommendations,
    IReadOnlyList<string> DataGaps,
    string PrecisionNote,
    int TotalSamples,
    int RejectedSamples)
{
    public const string EstimateIsSimulation = "simulation-estimate";
    public const string EstimateIsTheoreticalBound = "theoretical-upper-bound";
    public const string EstimateIsActual = "actual-realized";
}
