namespace Scada.Engine.ActionTiming;

/// <summary>动作健康状态。阈值由 <see cref="ActionHealthScorer"/> 统一判定：正常 ≥85、关注 75~84、预警 50~74、严重 &lt;50。</summary>
public enum ActionHealthStatus
{
    Normal = 0,
    Watch = 1,
    Warning = 2,
    Critical = 3,
    NoData = 4
}

/// <summary>基准匹配级别：优先同工况精确基准，其次按设备型号逐级放宽，最后退回配置标准时间。</summary>
public enum ActionBaselineMatchLevel
{
    Exact = 0,
    DeviceModelLoadCondition = 1,
    DeviceModelCondition = 2,
    DeviceModel = 3,
    AnyForAction = 4,
    Standard = 5
}

/// <summary>
/// 动作运行工况。健康基准按“设备型号 / 配方 / 负载 / 运行工况”分别建立，避免把不同工况的正常耗时混在一起。
/// 所有字段可选；未提供的维度不参与区分。
/// </summary>
public sealed record ActionOperatingContext(
    string? DeviceModel = null,
    string? RecipeId = null,
    string? LoadLevel = null,
    string? Condition = null)
{
    public static ActionOperatingContext Empty { get; } = new();

    public bool IsEmpty =>
        string.IsNullOrWhiteSpace(DeviceModel) && string.IsNullOrWhiteSpace(RecipeId) &&
        string.IsNullOrWhiteSpace(LoadLevel) && string.IsNullOrWhiteSpace(Condition);

    /// <summary>规范化键：空维度用 * 占位，用于字典索引与持久化去重。</summary>
    public string Key => string.Join('|', new[]
    {
        Normalize(DeviceModel) ?? "*",
        Normalize(RecipeId) ?? "*",
        Normalize(LoadLevel) ?? "*",
        Normalize(Condition) ?? "*"
    });

    public ActionOperatingContext Normalized() =>
        new(Normalize(DeviceModel), Normalize(RecipeId), Normalize(LoadLevel), Normalize(Condition));

    public string Validate()
    {
        foreach (var (label, value) in new[]
                 {
                     ("deviceModel", DeviceModel), ("recipeId", RecipeId),
                     ("loadLevel", LoadLevel), ("condition", Condition)
                 })
        {
            if (value is null) continue;
            if (value.Trim().Length > 64) return $"工况字段 {label} 不能超过 64 个字符";
            if (value.Contains('|') || value.Any(char.IsControl)) return $"工况字段 {label} 不能包含竖线或控制字符";
        }
        return "";
    }

    private static string? Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToLowerInvariant();
}

/// <summary>单个动作在特定工况下的健康基准。基准值取 MAD 去异常后的中位数，保留 P95/P99 作为尾部参照。</summary>
public sealed record ActionBaselineProfile(
    string ActionId,
    string ActionName,
    ActionOperatingContext Context,
    double BaselineMs,
    double MeanMs,
    double StdDevMs,
    double MadMs,
    double P95Ms,
    double P99Ms,
    int SampleCount,
    int OutlierCount,
    string Source,
    long EstablishedTs,
    long UpdatedTs,
    double? StandardMs = null)
{
    public const string SourceMeasured = "measured";
    public const string SourceConfiguredStandard = "configured-standard";
    public const string SourceDemo = "demo-synthetic";
}

/// <summary>基准解析结果，带匹配级别，调用方不得把配置标准时间伪装成实测基准。</summary>
public sealed record ActionBaselineResolution(
    ActionBaselineProfile Profile,
    ActionBaselineMatchLevel MatchLevel);

/// <summary>外部因素（气压 / 温度 / 电流等）的一次采样。</summary>
public sealed record ActionFactorSample(long Ts, double Value);

/// <summary>外部因素时间序列。ActionId 为空时适用于所有动作；指定时只关联该动作。</summary>
public sealed record ActionFactorSeries(
    string Name,
    string? Unit,
    IReadOnlyList<ActionFactorSample> Samples,
    string? ActionId = null);

/// <summary>变化点检测结果：局部均值突变的位置与幅度。</summary>
public sealed record ActionChangePoint(
    int Index,
    long Ts,
    double BeforeMs,
    double AfterMs,
    double DeltaMs,
    double DeltaPct,
    double TStatistic);

/// <summary>耗时与某个外部因素的关联分析结果。</summary>
public sealed record ActionFactorCorrelation(
    string FactorName,
    string? Unit,
    int SampleCount,
    double PearsonR,
    double SpearmanRho,
    double RSquared,
    double TStatistic,
    bool Significant,
    string Direction,
    string Strength);

/// <summary>劣化信号汇总：EWMA 缓变、CUSUM 持续偏移、MAD 稳健统计。</summary>
public sealed record ActionDegradationSignals(
    double EwmaLatestMs,
    double EwmaShiftPct,
    double EwmaZScore,
    double EwmaLimitMs,
    bool EwmaDrift,
    double CusumUpper,
    double CusumLower,
    double CusumAllowanceMs,
    double CusumDecisionMs,
    bool CusumAlarm,
    int? CusumAlarmIndex,
    double RobustZScore,
    double MadMs,
    double OutlierRatio);

/// <summary>健康评分中的一项扣分，Code 供前端本地化展示。</summary>
public sealed record ActionHealthPenalty(string Code, double Points, double Observed);

/// <summary>健康评分结果。</summary>
public sealed record ActionHealthResult(
    int Score,
    ActionHealthStatus Status,
    IReadOnlyList<ActionHealthPenalty> Penalties);

/// <summary>基于线性趋势的劣化预测（到达预警 / 超时的剩余动作次数与天数）。</summary>
public sealed record ActionDegradationForecast(
    double SlopeMsPerSample,
    double SlopeMsPerDay,
    double RSquared,
    int? CyclesToWarning,
    double? DaysToWarning,
    int? CyclesToTimeout,
    double? DaysToTimeout,
    string Note)
{
    public const string NoteInsufficient = "insufficient-trend";
    public const string NoteNotDegrading = "not-degrading";
    public const string NoteAlreadyWarning = "already-above-warning";
    public const string NoteAlreadyTimeout = "already-above-timeout";
    public const string NoteProjected = "projected";
}

/// <summary>单个动作的劣化评估条目，也是预期界面表格的一行。</summary>
public sealed record ActionDegradationItem(
    string ActionId,
    string ActionName,
    int? DeviceId,
    int Sequence,
    ActionOperatingContext Context,
    ActionBaselineProfile Baseline,
    ActionBaselineMatchLevel BaselineMatch,
    int CompletedSampleCount,
    int RecentSampleCount,
    int TimeoutCount,
    int AbortedCount,
    double CurrentMs,
    double CurrentEwmaMs,
    double DegradationPct,
    double CurrentP95Ms,
    double CurrentP99Ms,
    double BaselineP95Ms,
    double BaselineP99Ms,
    double TrendSlopeMsPer100,
    double TrendSlopePctPer100,
    double TrendRSquared,
    double MadOutlierRatio,
    ActionDegradationSignals Signals,
    IReadOnlyList<ActionChangePoint> ChangePoints,
    IReadOnlyList<ActionFactorCorrelation> FactorCorrelations,
    ActionDegradationForecast Forecast,
    int HealthScore,
    ActionHealthStatus Status,
    IReadOnlyList<ActionHealthPenalty> ScorePenalties,
    IReadOnlyList<double> RecentDurationsMs,
    IReadOnlyList<double> EwmaSeriesMs);

/// <summary>一次劣化预测的聚合摘要。</summary>
public sealed record ActionPredictionSummary(
    int Total,
    int Normal,
    int Watch,
    int Warning,
    int Critical,
    int NoData,
    double AverageHealthScore,
    string? WorstActionId,
    string? WorstActionName);

/// <summary>一次劣化预测报告。</summary>
public sealed record ActionDegradationReport(
    long GeneratedTs,
    bool ReadOnly,
    string Basis,
    IReadOnlyList<ActionDegradationItem> Items,
    ActionPredictionSummary Summary);

/// <summary>单动作明细：在条目基础上附带最近原始记录。</summary>
public sealed record ActionDegradationDetail(
    ActionDegradationItem Item,
    IReadOnlyList<ActionTimingRecord> RecentRecords,
    IReadOnlyList<ActionFactorSeries> Factors,
    bool ReadOnly);

/// <summary>劣化预测算法参数。</summary>
public sealed record ActionPredictionOptions
{
    /// <summary>参与趋势 / EWMA / CUSUM / 变化点分析的最大最近完成样本数。</summary>
    public int RecentWindowSize { get; init; } = 60;
    /// <summary>“当前耗时”取最近多少个完成样本的 MAD 过滤均值，避免把历史爬坡均值当成当前值。</summary>
    public int CurrentWindowSize { get; init; } = 10;
    /// <summary>建立实测基准的最少有效样本数。</summary>
    public int MinBaselineSamples { get; init; } = 10;
    /// <summary>出趋势 / 变化点结论的最少样本数。</summary>
    public int MinTrendSamples { get; init; } = 8;
    /// <summary>多变量相关分析的最少对齐样本数。</summary>
    public int MinFactorSamples { get; init; } = 10;
    /// <summary>EWMA 平滑系数。</summary>
    public double EwmaLambda { get; init; } = 0.2;
    /// <summary>EWMA 控制限倍数（相对稳态标准差）。</summary>
    public double EwmaControlSigmas { get; init; } = 3.0;
    /// <summary>CUSUM 允许松弛（以基准稳健标准差为单位）。</summary>
    public double CusumSlackSigmas { get; init; } = 0.5;
    /// <summary>CUSUM 决策阈值（以基准稳健标准差为单位）。</summary>
    public double CusumDecisionSigmas { get; init; } = 4.0;
    /// <summary>MAD 稳健 Z 分数离群阈值。</summary>
    public double MadOutlierZ { get; init; } = 3.5;
    /// <summary>变化点 t 统计量阈值。</summary>
    public double ChangePointThreshold { get; init; } = 4.0;
    /// <summary>变化点局部窗口均值相对变化下限（百分比），用于区分缓变与状态突变。</summary>
    public double ChangePointMinDeltaPct { get; init; } = 10.0;
    /// <summary>变化点两侧局部窗口的最小样本数。</summary>
    public int ChangePointMinSegment { get; init; } = 5;
    /// <summary>单个动作最多报告的变化点数量。</summary>
    public int MaxChangePoints { get; init; } = 3;
    /// <summary>动作时间戳与外部因素采样的最大对齐距离（毫秒）。</summary>
    public long FactorMatchWindowMs { get; init; } = 60_000;
    /// <summary>相关显著性的最小 |r|。</summary>
    public double FactorSignificantAbsR { get; init; } = 0.5;
    /// <summary>相关显著性的最小 |t|。</summary>
    public double FactorMinTStatistic { get; init; } = 2.0;
    /// <summary>基准无离散度时用于 EWMA/CUSUM 的兜底标准差（占基准比例）。</summary>
    public double FallbackSigmaRatio { get; init; } = 0.02;
    public double FallbackSigmaMinMs { get; init; } = 1.0;
}