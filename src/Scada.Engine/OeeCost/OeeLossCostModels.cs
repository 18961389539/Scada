using System.Text.Json.Serialization;
using Scada.Engine.Oee;

namespace Scada.Engine.OeeCost;

// 生产损失金额分析的稳定损失类别：在 OeeLossKind 的 8 类基础上增加 Quality（质量不良，只计产量不计时间）。
// 前端按枚举值本地化，不依赖后端中文名称。
public enum OeeLossCostCategory
{
    Fault = 0,
    Starved = 1,
    Blocked = 2,
    Changeover = 3,
    Waiting = 4,
    MicroStop = 5,
    SpeedLoss = 6,
    Quality = 7,
    Other = 8
}

// 单位经济参数：单位贡献利润（元/件）、报废成本（元/件）、不良损失（元/件，空则回退单位贡献利润）。
public sealed record OeeLossCostRateRule(
    int? LineId, int? ProductId,
    decimal? UnitContributionMargin, decimal? UnitScrapCost, decimal? UnitRejectCost,
    string? Note = null);

// 损失归属规则：按停机原因代码精确匹配或关键字包含匹配，把该原因归入指定损失类别；先匹配者生效。
public sealed record OeeLossAttributionRule(
    string? ReasonCode, string? ReasonKeyword, OeeLossCostCategory Category, string? Note = null);

// 生产损失成本配置：持久化于配置目录 oee-loss-cost.json（不新增 EF 实体/迁移），支持热加载。
public sealed record OeeLossCostConfig(
    string Currency = "CNY",
    decimal? DefaultUnitContributionMargin = null,
    decimal? DefaultUnitScrapCost = null,
    decimal? DefaultUnitRejectCost = null,
    IReadOnlyList<OeeLossCostRateRule>? Rates = null,
    IReadOnlyList<OeeLossAttributionRule>? AttributionRules = null,
    long Revision = 1,
    long UpdatedTs = 0,
    string? UpdatedBy = null)
{
    [JsonIgnore] public IReadOnlyList<OeeLossCostRateRule> RateRules => Rates ?? [];
    [JsonIgnore] public IReadOnlyList<OeeLossAttributionRule> Rules => AttributionRules ?? [];
    [JsonIgnore] public static OeeLossCostConfig Empty => new();
}

// 校验问题代码（由接口层翻译为中文提示，引擎不返回界面文案）。
public sealed record OeeLossCostConfigIssue(string Code, string Field, int? Index = null);

public sealed record OeeLossCostResolvedRates(
    decimal? UnitContributionMargin, decimal? UnitScrapCost, decimal? UnitRejectCost,
    bool ScrapCostFallbackToMargin, bool RejectCostFallbackToMargin, string Source);

// ---- 分析结果 ----

public sealed record OeeLossCostSummary(string Currency,
    long DurationMs, double Minutes, double EstimatedLostUnits, double? EstimatedLossAmount,
    double UncostedUnits, double QualityLostUnits, double? QualityLossAmount,
    double? DowntimeLossAmount, double? SpeedLossAmount,
    double LossTimePercentOfPlanned, long PlannedMs, double? Oee);

public sealed record OeeLossCostRow(int Rank, OeeLossCostCategory Category, long DurationMs, double Minutes,
    double EstimatedLostUnits, double? EstimatedLossAmount, double UncostedUnits,
    double PercentOfAmount, double PercentOfUnits, int Count, string Attribution, bool IsQuality,
    IReadOnlyList<string> Sources);

public sealed record OeeLossCostReasonRow(int Rank, OeeLossCostCategory Category, string Key, int? ReasonId,
    string? ReasonCode, string? ReasonName, long DurationMs, double Minutes, double EstimatedLostUnits,
    double? EstimatedLossAmount, double UncostedUnits, double PercentOfAmount, double PercentOfUnits,
    int Count, string Attribution);

public sealed record OeeLossCostDeviceRow(int Rank, int? DeviceId, string DeviceName, IReadOnlyList<int> LineIds,
    IReadOnlyList<string> LineNames, long DurationMs, double Minutes, double EstimatedLostUnits,
    double? EstimatedLossAmount, double UncostedUnits, OeeLossCostCategory? TopCategory, long TopCategoryMs,
    double PercentOfDuration, double PercentOfAmount);

public sealed record OeeLossCostLineRow(int LineId, string LineName, int? ProductId,
    decimal? UnitContributionMargin, decimal? UnitScrapCost, decimal? UnitRejectCost, bool ScrapCostFallbackToMargin,
    bool RejectCostFallbackToMargin, string RateBasis,
    long DurationMs, double EstimatedLostUnits, double RejectUnits, double ScrapUnits,
    double? EstimatedLossAmount, double UncostedUnits);

// 成本口径缺口：missing_contribution_margin / scrap_cost_fallback_to_margin / reject_cost_fallback_to_margin / missing_ideal_cycle
public sealed record OeeLossCostGap(string Code, int? LineId, string? LineName);

public sealed record OeeLossCostComparisonRow(OeeLossCostCategory Category, long BaselineMs, long CurrentMs,
    double BaselineUnits, double CurrentUnits, double? BaselineAmount, double? CurrentAmount, double? AmountDelta,
    double? AmountChangePercent, bool Improved);

public sealed record OeeLossCostComparison(OeeLossCostSummary Baseline, OeeLossCostSummary Current,
    double? LossAmountDelta, double? LossAmountChangePercent, double? LostUnitsDelta, double? LostUnitsChangePercent,
    double? OeeDelta, bool Improved, IReadOnlyList<OeeLossCostComparisonRow> Rows);

public sealed record OeeLossCostReport(long From, long To, long AsOf, string Currency, OeeLossCostSummary Summary,
    IReadOnlyList<OeeLossCostRow> Rows, IReadOnlyList<OeeLossCostReasonRow> Reasons,
    IReadOnlyList<OeeLossCostDeviceRow> Devices, IReadOnlyList<OeeLossCostLineRow> Lines,
    IReadOnlyList<OeeLossCostGap> Gaps, OeeLossCostComparison? Comparison = null,
    bool UsedRollups = false, long DetailFrom = 0);

// ---- 经营洞察 ----

public sealed record OeeLossCostTopCause(string Day, OeeLossCostCategory Category, int? ReasonId, string? ReasonCode,
    string? ReasonName, long DurationMs, double Minutes, double EstimatedLostUnits, double? EstimatedLossAmount,
    double PercentOfAmount, double UncostedUnits);

public sealed record OeeLossCostInsights(long AsOf, string Currency, OeeLossCostTopCause? TodayTopCause,
    IReadOnlyList<OeeLossCostDeviceRow> MonthTopDevices, OeeImprovementEvaluation? MostValuableProject,
    OeeLossCostSummary? TodaySummary, OeeLossCostSummary? MonthSummary);

// ---- 改善项目（改造前后收益对比） ----

public static class OeeImprovementProjectTypes
{
    public const string Retrofit = "retrofit";
    public const string Process = "process";
    public const string Maintenance = "maintenance";
    public const string Other = "other";
    public static readonly string[] All = [Retrofit, Process, Maintenance, Other];
}

public static class OeeImprovementProjectStatuses
{
    public const string Planned = "planned";
    public const string Running = "running";
    public const string Completed = "completed";
    public const string Closed = "closed";
    public static readonly string[] All = [Planned, Running, Completed, Closed];
}

public sealed record OeeImprovementProject(int Id, string Name, string Type, int LineId, string? LineName,
    int? DeviceId, string? DeviceName, string Description,
    long BaselineFrom, long BaselineTo, long AfterFrom, long AfterTo, decimal InvestmentAmount,
    string Status, long? CompletedTs, long CreatedTs, string CreatedBy, long UpdatedTs, string UpdatedBy);

// 项目收益评估：以“基准期 vs 改善后”实际损失金额的日均差值年化，属于损失成本口径的估算收益，不等同于财务审计利润。
public sealed record OeeImprovementEvaluation(int ProjectId, string Name, string Type, int LineId, string? LineName,
    int? DeviceId, string? DeviceName, string Description,
    long BaselineFrom, long BaselineTo, long AfterFrom, long AfterTo, decimal InvestmentAmount, string Status, long? CompletedTs,
    string Currency, OeeLossCostSummary Baseline, OeeLossCostSummary After,
    double? BaselinePerDay, double? AfterPerDay, double? DailySaving, double? AnnualizedSaving,
    double? NetAnnualBenefit, double? PaybackMonths, double? Roi,
    double? BaselineOee, double? AfterOee, double? OeeDelta,
    string Verdict, string Basis, bool Realized, IReadOnlyList<string> DataGaps);

// ---- 维修后产能恢复 ----

public sealed record OeeRepairRecoveryBucket(long BucketTs, long BucketEndTs, double GoodUnits, double RunMs,
    double? UnitsPerHour, double? RecoveryPercent);

public sealed record OeeRepairRecoveryRow(long EventId, int LineId, string LineName, int? DeviceId, string? DeviceName,
    string? ReasonName, long FaultStartTs, long RepairEndTs, double RepairMinutes,
    double? BaselineUnitsPerHour, double? FirstHourUnitsPerHour, double? PostAvgUnitsPerHour,
    double? FirstHourRecoveryPercent, double? AvgRecoveryPercent, long? TimeToRecoverMs,
    string Status, string Basis, bool Sustained, IReadOnlyList<OeeRepairRecoveryBucket> Buckets);

// 小时产能桶：由 OeeRollups（分钟/小时）与人工产量修正汇总而来，供恢复分析纯计算使用。
public sealed record OeeCapacityBucket(int LineId, long BucketTs, double GoodUnits, double RunMs, bool HasRunTime);

// ---- 月度设备改善报告 ----

public sealed record OeeImprovementRecommendation(string Code, string Severity, OeeLossCostCategory? Category,
    int? DeviceId, int? ReasonId, double? Amount, string Title, string Detail);

public sealed record OeeImprovementReportRecord(string Month, long From, long To, long GeneratedTs, string Currency,
    IReadOnlyList<int> LineIds, OeeLossCostSummary Summary, IReadOnlyList<OeeLossCostRow> Rows,
    IReadOnlyList<OeeLossCostReasonRow> TopReasons, IReadOnlyList<OeeLossCostDeviceRow> TopDevices,
    IReadOnlyList<OeeImprovementEvaluation> Projects, OeeImprovementEvaluation? MostValuableProject,
    IReadOnlyList<OeeRepairRecoveryRow> RepairRecoveries, IReadOnlyList<OeeImprovementRecommendation> Recommendations,
    IReadOnlyList<OeeLossCostGap> Gaps, string Markdown);

public sealed record OeeImprovementReportInfo(string Month, long From, long To, long GeneratedTs, string Currency,
    IReadOnlyList<int> LineIds, double? EstimatedLossAmount, double EstimatedLostUnits, long DurationMs);