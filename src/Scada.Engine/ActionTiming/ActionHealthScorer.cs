namespace Scada.Engine.ActionTiming;

/// <summary>健康评分输入。由 <see cref="ActionDegradationService"/> 汇总各算法信号后传入。</summary>
public sealed record ActionHealthInput(
    double BaselineMs,
    double CurrentMs,
    double WarningMs,
    double TimeoutMs,
    double CurrentP95Ms,
    double CurrentP99Ms,
    double BaselineP95Ms,
    double BaselineP99Ms,
    double TrendSlopePctPer100,
    double TrendRSquared,
    bool EwmaDrift,
    bool CusumAlarm,
    int ChangePointCount,
    double MadCv,
    int TimeoutCount,
    int CompletedCount,
    int TotalCount);

/// <summary>
/// 动作健康评分（0~100，分数越高越健康）。
/// 评分可解释、可复核：水平劣化是主项（每 1% 扣 0.9 分），趋势、尾部卡顿、持续偏移与离散度作为修正项，
/// 且修正项只在劣化超过 2% 后逐步生效，避免把正常波动或微小工艺差异误判为不健康。
/// 状态分档：正常 ≥85、关注 75~84、预警 50~74、严重 &lt;50。
/// </summary>
public static class ActionHealthScorer
{
    public const int NormalMinScore = 85;
    public const int WatchMinScore = 75;
    public const int WarningMinScore = 50;
    public const double DegradationPointsPerPercent = 0.9;
    public const double MaxLevelPenalty = 54;
    public const double MaxTrendPenalty = 6;
    public const double MaxTailPenalty = 8;
    public const double MaxShiftPenalty = 6;
    public const double MaxVariabilityPenalty = 4;
    public const double MaxTimeoutPenalty = 8;

    public static ActionHealthResult Score(ActionHealthInput input)
    {
        if (input.CompletedCount <= 0)
            return new ActionHealthResult(0, ActionHealthStatus.NoData, []);

        var degradationPct = input.BaselineMs > 0
            ? (input.CurrentMs - input.BaselineMs) / input.BaselineMs * 100
            : 0;
        var penalties = new List<ActionHealthPenalty>();

        // 1) 水平劣化：主项。劣化 60% 以上封顶，避免分数直接归零而失去区分度。
        var level = Math.Min(MaxLevelPenalty, Math.Clamp(degradationPct, 0, 60) * DegradationPointsPerPercent);
        AddIfPositive(penalties, "degradation", level, degradationPct);

        // 修正项只在劣化超过 2% 后按 (deg-2)/8 逐步放大，微小劣化不叠加统计显著但无工程意义的扣分。
        var correctionScale = Math.Clamp((Math.Max(0, degradationPct) - 2.0) / 8.0, 0, 1);

        // 2) 趋势：回归斜率持续上升且拟合度可接受时扣分。
        double trend = 0;
        if (input.CompletedCount >= 8 && input.TrendSlopePctPer100 > 0 && input.TrendRSquared >= 0.2)
        {
            trend = Math.Min(MaxTrendPenalty,
                (0.8 + input.TrendSlopePctPer100 * 0.015) * Math.Min(1.0, input.TrendRSquared)) * correctionScale;
        }
        AddIfPositive(penalties, "trend", trend, input.TrendSlopePctPer100);

        // 3) 尾部卡顿：P95 相对水平劣化的额外增长 + P99 越过预警/超时阈值。
        double tail = 0;
        if (input.BaselineP95Ms > 0)
        {
            var p95Deg = (input.CurrentP95Ms - input.BaselineP95Ms) / input.BaselineP95Ms * 100;
            var excess = Math.Max(0, p95Deg - Math.Max(0, degradationPct));
            tail += Math.Min(4, excess * 0.3);
        }
        if (input.TimeoutMs > 0 && input.CurrentP99Ms > input.TimeoutMs) tail += 4;
        else if (input.WarningMs > 0 && input.CurrentP99Ms > input.WarningMs) tail += 2;
        tail = Math.Min(MaxTailPenalty, tail);
        AddIfPositive(penalties, "tail", tail, input.CurrentP99Ms);

        // 4) 持续偏移：EWMA 缓变 2 分、CUSUM 持续偏移 2 分、变化点每个 2 分（最多 2 个）。
        double shift = 0;
        if (input.EwmaDrift) shift += 2;
        if (input.CusumAlarm) shift += 2;
        shift += Math.Min(2, input.ChangePointCount * 2);
        shift = Math.Min(MaxShiftPenalty, shift) * correctionScale;
        AddIfPositive(penalties, "shift", shift,
            (input.EwmaDrift ? 1 : 0) + (input.CusumAlarm ? 1 : 0) + input.ChangePointCount);

        // 5) 离散度：MAD 变异系数超过 3% 才扣分，反映动作稳定性变差。
        var variability = Math.Min(MaxVariabilityPenalty, Math.Max(0, (input.MadCv * 100 - 3.0) * 0.5)) * correctionScale;
        AddIfPositive(penalties, "variability", variability, input.MadCv * 100);

        // 6) 超时占比：超时属于已发生事实，不随平均劣化缩放。
        var timeoutRatio = input.TotalCount > 0 ? (double)input.TimeoutCount / input.TotalCount : 0;
        var timeoutPenalty = Math.Min(MaxTimeoutPenalty, timeoutRatio * 40);
        AddIfPositive(penalties, "timeout", timeoutPenalty, timeoutRatio * 100);

        var totalPenalty = penalties.Sum(p => p.Points);
        var score = (int)Math.Round(Math.Clamp(100 - totalPenalty, 0, 100), MidpointRounding.AwayFromZero);
        return new ActionHealthResult(score, Classify(score), penalties);
    }

    public static ActionHealthStatus Classify(int score) =>
        score >= NormalMinScore ? ActionHealthStatus.Normal :
        score >= WatchMinScore ? ActionHealthStatus.Watch :
        score >= WarningMinScore ? ActionHealthStatus.Warning :
        ActionHealthStatus.Critical;

    private static void AddIfPositive(List<ActionHealthPenalty> penalties, string code, double points, double observed)
    {
        if (points <= 0.05) return;
        penalties.Add(new ActionHealthPenalty(code, Math.Round(points, 1), Math.Round(observed, 2)));
    }
}