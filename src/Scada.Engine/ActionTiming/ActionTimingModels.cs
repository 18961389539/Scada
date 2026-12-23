using Scada.Core.Enums;
using Scada.Core.Models;

namespace Scada.Engine.ActionTiming;

/// <summary>条件比较运算符。Rising/Falling 为边沿条件，按同一测点相邻两次观测判定。</summary>
public enum ActionConditionOperator
{
    Eq = 0,
    Ne = 1,
    Gt = 2,
    Ge = 3,
    Lt = 4,
    Le = 5,
    Rising = 6,
    Falling = 7
}

/// <summary>动作类别：决定异常归因口径，不改变条件求值与耗时计算方式。</summary>
public enum ActionTimingCategory
{
    Motion = 0,
    Sensor = 1,
    Wait = 2
}

/// <summary>耗时时间戳来源。SourceTs 为 PLC/设备内部时间戳；SampleTs 为系统采集时间戳。</summary>
public enum ActionTimeSource
{
    SampleTs = 0,
    SourceTs = 1
}

/// <summary>单次动作结果的判定。</summary>
public enum ActionOutcome
{
    Normal = 0,
    Warning = 1,
    Timeout = 2,
    Aborted = 3
}

/// <summary>时间精度置信度：绝不把普通轮询结果伪装成精确测量。</summary>
public static class ActionTimingConfidence
{
    public const string Exact = "exact-device-timestamp";
    public const string BoundedByPolling = "bounded-by-polling";
    public const string Fallback = "device-timestamp-unavailable-fallback";
}

/// <summary>自动发现的异常类型。</summary>
public static class ActionAnomalyKinds
{
    public const string SpeedAnomaly = "speed_anomaly";
    public const string Degrading = "degrading";
    public const string WaitingIncrease = "waiting_increase";
    public const string SensorDelay = "sensor_delay";
    public const string IdleGap = "idle_gap";
}

/// <summary>动作时序分析运行参数。</summary>
public sealed record ActionTimingOptions
{
    /// <summary>配置文件路径。为空时由 DI 按配置库目录解析。</summary>
    public string? ConfigPath { get; init; }
    /// <summary>后台消费实时总线的节奏提示（毫秒）；实际为事件驱动，此值用于超时巡检周期。</summary>
    public int TimeoutScanMs { get; init; } = 50;
    /// <summary>丢包统计、处理延迟/分配速率汇总与运行快照的刷新周期（毫秒）；不在逐样本循环内做统计。</summary>
    public int DiagnosticsIntervalMs { get; init; } = 1000;
    /// <summary>全局默认统计窗口（最近 N 次动作）。</summary>
    public int DefaultWindowSize { get; init; } = 1000;
    /// <summary>内存最多保留的单动作记录数（每个动作独立上限）。</summary>
    public int MaxHistoryPerAction { get; init; } = 2000;
    /// <summary>趋势分析最少样本数，不足时不出趋势类结论。</summary>
    public int MinTrendSamples { get; init; } = 20;
    /// <summary>趋势分段数。</summary>
    public int TrendBuckets { get; init; } = 8;
    /// <summary>判定"逐渐变慢"的阈值：每 100 次动作相对标准时间增长的百分比。</summary>
    public double TrendSlopePctPer100 { get; init; } = 15;
    /// <summary>判定"等待时间增加"的相邻间隙增长阈值（每 100 次增长的毫秒数）。</summary>
    public double WaitingSlopeMsPer100 { get; init; } = 100;
    /// <summary>默认工序间异常空闲阈值（毫秒）。</summary>
    public int DefaultIdleGapMs { get; init; } = 1000;
    /// <summary>最多保留的异常条目数。</summary>
    public int MaxAnomalies { get; init; } = 200;
    /// <summary>分布直方图桶数。</summary>
    public int HistogramBuckets { get; init; } = 10;
}

/// <summary>开始/结束条件：单个测点上的比较或边沿判定。</summary>
public sealed record ActionCondition(
    int TagId,
    ActionConditionOperator Operator = ActionConditionOperator.Rising,
    double Value = 1,
    string? Text = null)
{
    public bool IsEdge => Operator is ActionConditionOperator.Rising or ActionConditionOperator.Falling;

    /// <summary>求值时先校验质量与仿真标记，坏值不参与动作判定。</summary>
    public bool Matches(TagValue? current, TagValue? previous)
    {
        if (current is null || current.TagId != TagId) return false;
        if (current.Quality != TagQuality.Good || current.Simulated) return false;
        var hit = Compare(current);
        if (!IsEdge) return hit;
        var before = previous is not null && previous.TagId == TagId &&
                     previous.Quality == TagQuality.Good && !previous.Simulated && Compare(previous);
        return Operator == ActionConditionOperator.Rising ? hit && !before : hit && before;
    }

    private bool Compare(TagValue value)
    {
        if (Text is not null)
        {
            var actual = value.Text ?? (value.Value != 0 ? "True" : "False");
            var equal = string.Equals(actual, Text, StringComparison.OrdinalIgnoreCase);
            return Operator switch
            {
                ActionConditionOperator.Eq or ActionConditionOperator.Rising => equal,
                ActionConditionOperator.Ne or ActionConditionOperator.Falling => !equal,
                _ => false
            };
        }
        if (!double.IsFinite(value.Value)) return false;
        return Operator switch
        {
            ActionConditionOperator.Eq or ActionConditionOperator.Rising => Math.Abs(value.Value - Value) < 1e-9,
            ActionConditionOperator.Ne or ActionConditionOperator.Falling => Math.Abs(value.Value - Value) >= 1e-9,
            ActionConditionOperator.Gt => value.Value > Value,
            ActionConditionOperator.Ge => value.Value >= Value,
            ActionConditionOperator.Lt => value.Value < Value,
            ActionConditionOperator.Le => value.Value <= Value,
            _ => false
        };
    }
}

/// <summary>
/// 用户可配置的动作定义。开始/结束条件分离，标准/预警/超时三级阈值与统计窗口逐动作配置。
/// </summary>
public sealed record ActionDefinition(
    string Id,
    string Name,
    ActionCondition StartCondition,
    ActionCondition EndCondition,
    double StandardMs,
    double WarningMs,
    double TimeoutMs,
    int WindowSize = 1000,
    int Sequence = 0,
    int? DeviceId = null,
    int? AreaId = null,
    ActionTimingCategory Category = ActionTimingCategory.Motion,
    ActionTimeSource TimeSource = ActionTimeSource.SampleTs,
    int NominalPollIntervalMs = 200,
    int IdleGapThresholdMs = 1000,
    bool Enabled = true,
    long Revision = 1,
    long? UpdatedTs = null,
    string? DeviceModel = null)
{
    public string Validate()
    {
        if (string.IsNullOrWhiteSpace(Id)) return "动作编号不能为空";
        if (string.IsNullOrWhiteSpace(Name)) return "动作名称不能为空";
        if (!double.IsFinite(StandardMs) || StandardMs <= 0) return "标准时间必须为正数";
        if (!double.IsFinite(WarningMs) || WarningMs < StandardMs) return "预警时间不得小于标准时间";
        if (!double.IsFinite(TimeoutMs) || TimeoutMs < WarningMs) return "超时时间不得小于预警时间";
        if (WindowSize < 10 || WindowSize > 10_000) return "统计窗口必须在 10～10000 次之间";
        if (NominalPollIntervalMs < 0 || NominalPollIntervalMs > 60_000) return "标称轮询间隔非法";
        if (IdleGapThresholdMs < 0) return "空闲阈值不得为负数";
        if (StartCondition.TagId <= 0 || EndCondition.TagId <= 0) return "开始/结束条件必须指定测点";
        if (DeviceModel is { Length: > 64 }) return "设备型号不能超过 64 个字符";
        if (DeviceModel is not null && DeviceModel.Any(char.IsControl)) return "设备型号不能包含控制字符";
        return "";
    }
}

/// <summary>一次动作执行结果。所有时间戳来自原始样本，未插值、未重采样。</summary>
public sealed record ActionTimingRecord(
    string ActionId,
    string ActionName,
    int Sequence,
    long StartTs,
    long EndTs,
    double DurationMs,
    double DeviationRatio,
    ActionOutcome Outcome,
    string TimeSource,
    string TimingConfidence,
    double MaxMeasurementErrorMs,
    bool TimestampFallback,
    int StartTagId,
    int EndTagId,
    double? StartValue,
    double? EndValue,
    long? GapBeforeMs = null,
    string? Detail = null,
    string? PreviousActionId = null)
{
    public const string SourceSampleTs = "sample-ts";
    public const string SourceDeviceTs = "device-source-ts";
}

/// <summary>分布直方图中的一桶。</summary>
public sealed record ActionHistogramBucket(double FromMs, double ToMs, int Count);

/// <summary>趋势段与线性回归结论。</summary>
public sealed record ActionTrend(
    IReadOnlyList<double> SegmentMeansMs,
    double SlopeMsPer100,
    double SlopePctPer100OfStandard,
    bool Degrading,
    string Note);

/// <summary>时间精度声明：允许误差上界由采集周期或设备时间戳决定。</summary>
public sealed record ActionTimingPrecision(
    string TimestampSource,
    double MaxMeasurementErrorMs,
    string Confidence,
    bool Interpolated = false,
    string Note = "耗时由原始样本时间戳差值计算；不插值、不补齐、不重采样。普通轮询的误差上界为标称轮询间隔，PLC 内部时间戳差值不受轮询周期影响。");

/// <summary>按统计窗口生成的动作耗时画像。</summary>
public sealed record ActionTimingStats(
    string ActionId,
    string ActionName,
    ActionTimingCategory Category,
    int Sequence,
    double StandardMs,
    double WarningMs,
    double TimeoutMs,
    int WindowSize,
    int Count,
    double MeanMs,
    double MinMs,
    double MaxMs,
    double StdDevMs,
    double P50Ms,
    double P95Ms,
    double P99Ms,
    double MeanDeviationRatio,
    double LatestMs,
    double LatestDeviationRatio,
    int WarningCount,
    int TimeoutCount,
    int AbortedCount,
    IReadOnlyList<ActionHistogramBucket> Histogram,
    ActionTrend Trend,
    ActionTimingPrecision Precision,
    double? MeanGapBeforeMs = null,
    double? GapTrendMsPer100 = null);

/// <summary>自动发现的异常事实或趋势推断。</summary>
public sealed record ActionAnomaly(
    string Kind,
    string Severity,
    string ActionId,
    string ActionName,
    long DetectedTs,
    string Title,
    string Detail,
    string Basis,
    double? ObservedMs,
    double? ExpectedMs,
    double? DeviationPct,
    int? TagId = null,
    string? RelatedActionId = null)
{
    public const string BasisObserved = "observed";
    public const string BasisTrend = "trend-inference";
    public const string SeverityWarning = "warning";
    public const string SeverityCritical = "critical";
}

/// <summary>一次分析结果快照。</summary>
public sealed record ActionTimingSnapshot(
    long GeneratedTs,
    bool ReadOnly,
    IReadOnlyList<ActionDefinition> Definitions,
    IReadOnlyList<ActionTimingStats> Stats,
    IReadOnlyList<ActionAnomaly> Anomalies,
    IReadOnlyList<ActionTimingRecord> RecentRecords,
    long DroppedBusSamples);

/// <summary>
/// 动作时序服务运行诊断：订阅计数直接读租约自身，处理延迟与分配速率按诊断周期汇总。
/// 读循环内不为统计创建订阅列表或快照对象。
/// </summary>
public sealed record ActionTimingDiagnostics(
    bool Running,
    string SubscriptionName,
    int SubscriptionBacklog,
    int SubscriptionCapacity,
    long SubscriptionDropped,
    long ReportedBusDrops,
    long SamplesProcessed,
    long SamplesFiltered,
    double AverageObserveMs,
    double MaxObserveMs,
    long AllocationBytesPerSecond,
    long PeakAllocationBytesPerSecond,
    double LastAnalyzeMs,
    double MaxAnalyzeMs,
    int DefinitionCount,
    int TrackedTagCount);
