using System.Globalization;

namespace Scada.Engine.LineTakt;

/// <summary>节拍瓶颈分析运行参数。所有判定阈值集中配置，不硬编码在分析逻辑里。</summary>
public sealed record LineTaktOptions
{
    /// <summary>配置文件路径。为空时由 DI 按配置库目录解析。</summary>
    public string? ConfigPath { get; init; }
    /// <summary>历史节拍样本 JSONL 文件路径。为空时保存在工站配置文件同目录的 line-takt-samples.jsonl。</summary>
    public string? HistoryPath { get; init; }
    /// <summary>是否把节拍样本持久化到历史文件；开启后服务重启会加载历史样本继续分析。</summary>
    public bool PersistSamples { get; init; } = true;
    /// <summary>
    /// 每个工站最多保留的节拍样本数（内存与历史一致，超出按时间戳淘汰最旧样本）。
    /// 10 秒节拍 24 小时约 8640 件/工站，默认 300000 约覆盖 34 天，可跨整月分析；现场可按时长与内存调整。
    /// </summary>
    public int MaxSamplesPerStation { get; init; } = 300_000;
    /// <summary>周期分析使用的默认时区（IANA 或 Windows 时区名）；为空回退系统本地时区，DI 环境使用 ShiftTimeZone。</summary>
    public string? TimeZoneId { get; init; }
    /// <summary>分析报告中最多返回的重复样本明细组数（总条数与冲突组数不受此限制）。</summary>
    public int MaxDuplicateGroups { get; init; } = 200;
    /// <summary>单次周期分析最多生成的时间桶数量，防止超大时间范围耗尽内存。</summary>
    public int MaxPeriodBuckets { get; init; } = 1_000;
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
    IReadOnlyList<string> Evidences,
    int DuplicateSamples = 0)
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

/// <summary>
/// 同一 (StationId, Ts) 的重复样本组。分析口径：同一工站同一时间戳只保留最后出现的一条，
/// 其余条目计入 DuplicateSamples；内容不完全一致时 Conflicting=true 并列出出现过的不同 CycleMs。
/// </summary>
public sealed record LineTaktDuplicateGroup(
    string StationId,
    long Ts,
    int Count,
    double KeptCycleMs,
    bool Conflicting,
    IReadOnlyList<double> ConflictingCycleMs);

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
    int RejectedSamples,
    int DuplicateSamples,
    int ConflictingDuplicateGroups,
    IReadOnlyList<LineTaktDuplicateGroup> DuplicateGroups)
{
    public const string EstimateIsSimulation = "simulation-estimate";
    public const string EstimateIsTheoreticalBound = "theoretical-upper-bound";
    public const string EstimateIsActual = "actual-realized";
}

/// <summary>
/// 一次样本导入/写入的结果统计。Received = Imported + Replaced + Duplicates + Ignored：
/// Imported 为新增 (工站, 时间戳) 键；Replaced 为同键最终值与现有存储不同并净覆盖；Duplicates 为无净变化的多余行（含同键冲突行）；
/// Ignored 为空工站编号；Persisted 为写入历史文件条数；Evicted 为因容量上限淘汰的最旧样本数。
/// </summary>
public sealed record LineTaktObserveResult(
    int Received,
    int Imported,
    int Replaced,
    int Duplicates,
    int Ignored,
    int Persisted,
    int Evicted,
    int TotalSampleCount);

/// <summary>周期分析粒度。</summary>
public static class LineTaktGranularity
{
    public const string Shift = "shift";
    public const string Day = "day";
    public const string Month = "month";

    public static bool IsValid(string? value) => value is Shift or Day or Month;

    public static string Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? Day : value.Trim().ToLowerInvariant();
}

/// <summary>
/// 班次定义：本地时间分钟数 0..1439；EndMinute &lt;= StartMinute 表示跨零点；Days 位掩码 bit0=周日..bit6=周六（按班次开始日判断）。
/// 与 OEE 的 ProductionShift 口径保持一致，便于跨模块核对。
/// </summary>
public sealed record LineTaktShiftDefinition(
    string Id,
    string Name,
    int StartMinute,
    int EndMinute,
    int Days = 127,
    bool Enabled = true)
{
    public string Validate()
    {
        if (string.IsNullOrWhiteSpace(Id)) return "班次编号不能为空";
        if (string.IsNullOrWhiteSpace(Name)) return "班次名称不能为空";
        if (StartMinute is < 0 or > 1439) return "班次开始分钟必须在 0 到 1439 之间";
        if (EndMinute is < 0 or > 1439) return "班次结束分钟必须在 0 到 1439 之间";
        if (Days is < 1 or > 127) return "班次星期掩码必须在 1 到 127 之间";
        return "";
    }

    /// <summary>默认三班倒（按开始时间：夜班 00:00-08:00、早班 08:00-16:00、中班 16:00-24:00），每天生效。</summary>
    public static IReadOnlyList<LineTaktShiftDefinition> Defaults() =>
    [
        new("night", "夜班", 0, 8 * 60),
        new("morning", "早班", 8 * 60, 16 * 60),
        new("middle", "中班", 16 * 60, 0)
    ];
}

/// <summary>周期内单个工站的汇总指标。</summary>
public sealed record LineTaktPeriodStation(
    string StationId,
    string Name,
    int SampleCount,
    double MeanCycleMs,
    double P95CycleMs,
    double MeanOccupiedCycleMs,
    string Judgement);

/// <summary>周期分析的一个时间桶（班次/日/月）结果。</summary>
public sealed record LineTaktPeriodSlice(
    string Key,
    string Label,
    long From,
    long To,
    int SampleCount,
    int RejectedSamples,
    int DuplicateSamples,
    int ConflictingDuplicateGroups,
    double? LineCycleMs,
    double? LineP95CycleMs,
    double? LineOccupiedCycleMs,
    string? BottleneckStationId,
    string? BottleneckStationName,
    IReadOnlyList<LineTaktPeriodStation> Stations);

/// <summary>跨班次/跨日/跨月周期分析报告：Overall 为整个时间范围的总体结论，Periods 为按工厂时区切分的时间桶。</summary>
public sealed record LineTaktPeriodReport(
    long From,
    long To,
    long GeneratedTs,
    string Granularity,
    string TimeZoneId,
    IReadOnlyList<LineTaktShiftDefinition> Shifts,
    LineTaktReport Overall,
    IReadOnlyList<LineTaktPeriodSlice> Periods,
    int UnassignedSamples,
    string Note);

/// <summary>演示拓扑与合成节拍样本的响应：只读、非现场实测，供界面与算法演示。</summary>
public sealed record LineTaktExampleResponse(
    IReadOnlyList<StationDefinition> Definitions,
    IReadOnlyList<StationCycleSample> Samples,
    string Source,
    string Note,
    bool ReadOnly);
