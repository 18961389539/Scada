namespace Scada.Engine.Oee;

// 设备损失分析的稳定损失类型：前端按枚举值本地化，不依赖后端中文名称。
public enum OeeLossKind { Fault, Starved, Blocked, Changeover, Waiting, MicroStop, SpeedLoss, Other }

public sealed record OeeLossDayWindow(long StartTs, long EndTs, string Label);
public sealed record OeeLossTimeWindow(long StartTs, long EndTs, string Label);

// 纯计算输入：一条产线（含其映射到的设备）的时间区间、产量切片、班次与默认理想节拍。
public sealed record OeeLossLineInput(
    int LineId, string LineName, int? AreaId, int? DeviceId, string? DeviceName,
    IReadOnlyList<OeeInterval> Intervals, IReadOnlyList<OeeCountSlice> Counts,
    IReadOnlyList<OeeShiftWindow> Shifts, double DefaultIdealCycleSec, int? ProductId = null);

// 单条产线的损失汇总（供损失金额分析按产线条目核算单位贡献利润与质量损失，不改变原有跨产线汇总口径）。
public sealed record OeeLossLineSummary(int LineId, string LineName, int? AreaId, int? DeviceId, string? DeviceName, int? ProductId,
    long PlannedMs, long RunMs, long DownMs, double Good, double Reject, double Scrap, double Total, double? Oee,
    double IdealCycleSec, long LossMs, double DownLostUnits, long SpeedLossMs, double SpeedLostUnits, double LostUnits);

// 原始停机事件追溯信息：由服务层从 DowntimeEvent 投影，回答「损失来自哪条原始事件」。
public sealed record OeeLossTraceEvent(long Id, int LineId, string? LineName, long StartTs, long? EndTs,
    string State, string Source, int? ReasonId, string? ReasonCode, string? ReasonName, bool IsPlanned,
    string? RawCode, string? Note, bool Confirmed, string? CreatedBy, long DurationMs);

// 合并/切分后的单条损失段：每个段只属于一个本地日、一个班次；SpeedLoss 为派生行，不出现在 Segments 中。
public sealed record OeeLossSegment(long From, long To, long DurationMs,
    OeeLossKind LossKind, OeeLossKind SourceKind,
    int LineId, string LineName, int? DeviceId, string? DeviceName, string Station, bool StationAttributed,
    int? ShiftId, string? ShiftName, string? Day,
    int? ReasonId, string? ReasonCode, string? ReasonName, string? State, bool IsPlanned, bool IsMicroStop,
    long? PrimaryEventId, IReadOnlyList<long> EventIds, string? Source, string? Note, string? RawCode,
    double EstimatedLostUnits, double IdealCycleSec);

public sealed record OeeLossBreakdownRow(int Rank, string Key, OeeLossKind LossKind, int? ReasonId, string? ReasonCode, string? ReasonName,
    long DurationMs, double Minutes, double EstimatedLostUnits, double Percent, double LostUnitsPercent, int Count,
    bool IsMicroStop, IReadOnlyList<string> Stations, IReadOnlyList<int> LineIds, IReadOnlyList<long> EventIds,
    OeeLossKind? SourceKind = null);

public sealed record OeeLossKindRow(OeeLossKind LossKind, long DurationMs, double Minutes, double EstimatedLostUnits,
    double Percent, double LostUnitsPercent, int Count, IReadOnlyList<OeeLossBreakdownRow> Reasons);

public sealed record OeeLossMicroStopSummary(int ThresholdMs, int Count, long TotalMs, double AvgMs, long MaxMs,
    double EstimatedLostUnits, double PercentOfLossTime, IReadOnlyList<OeeLossBreakdownRow> Reasons, IReadOnlyList<OeeLossSegment> Recent);

public sealed record OeeLossStationRow(int Rank, string Station, int? LineId, string? LineName, int? DeviceId, string? DeviceName,
    long DurationMs, double Minutes, double EstimatedLostUnits, double Percent, double LostUnitsPercent, int Count,
    int MicroStopCount, long MicroStopMs, bool StationAttributed, OeeLossKind? TopLossKind, string? TopReason, long TopReasonMs,
    double? Oee, bool IsBottleneck, string Basis);

public sealed record OeeLossDeviceRow(int Rank, int? DeviceId, string DeviceName, IReadOnlyList<int> LineIds, IReadOnlyList<string> LineNames,
    long DurationMs, double Minutes, double EstimatedLostUnits, double Percent, double LostUnitsPercent,
    int MicroStopCount, long MicroStopMs, OeeLossKind? TopLossKind, double? Oee, long PlannedMs, long RunMs, long DownMs, double Good, double Total);

public sealed record OeeLossDailyRankRow(int Rank, OeeLossKind LossKind, int? ReasonId, string? ReasonCode, string? ReasonName,
    long DurationMs, double Minutes, double EstimatedLostUnits, double Percent, double LostUnitsPercent);

public sealed record OeeLossDailyBucket(string Day, long From, long To, long DurationMs, double EstimatedLostUnits,
    double? Oee, OeeLossKind? TopLossKind, IReadOnlyList<OeeLossDailyRankRow> Ranking);

public sealed record OeeLossKindSlice(OeeLossKind LossKind, long DurationMs, double EstimatedLostUnits, double Percent, int Count);

public sealed record OeeLossShiftRow(int? ShiftId, string ShiftName, long DurationMs, double EstimatedLostUnits,
    double Percent, double LostUnitsPercent, int MicroStopCount, long MicroStopMs, IReadOnlyList<OeeLossKindSlice> ByKind);

public sealed record OeeLossTimeBucketRow(long From, long To, string Label, long DurationMs, double EstimatedLostUnits,
    double Percent, int MicroStopCount, OeeLossKind? TopLossKind, IReadOnlyList<OeeLossKindSlice> ByKind);

public sealed record OeeLossComparisonRow(string Key, OeeLossKind LossKind, int? ReasonId, string? ReasonCode, string? ReasonName,
    long BaselineMs, long CurrentMs, long DeltaMs, double BaselineLostUnits, double CurrentLostUnits, double DeltaLostUnits,
    double? ChangePercent, string Status, bool Improved);

public sealed record OeeLossPeriodSummary(long From, long To, double Hours, long LossMs, double LostUnits,
    double LostUnitsPerDay, double? Oee, int MicroStopCount, long MicroStopMs, long SpeedLossMs, double SpeedLostUnits,
    long PlannedMs, long RunMs, double Total);

public sealed record OeeLossComparison(OeeLossPeriodSummary Baseline, OeeLossPeriodSummary Current,
    long LossMsDelta, double LostUnitsDelta, double? LostUnitsChangePercent, double? LostUnitsPerDayChangePercent,
    int MicroStopCountDelta, long MicroStopMsDelta, double? OeeDelta, bool Improved,
    IReadOnlyList<OeeLossComparisonRow> Rows, IReadOnlyList<OeeLossComparisonRow> ByKind);

public sealed record OeeLossMetrics(long From, long To,
    long PlannedMs, long RunMs, long DownMs, long PlannedDownMs, long FaultMs, long SetupMs, long ExcludedMs, long OutsideMs,
    double Good, double Reject, double Scrap, double Total,
    double? Availability, double? Performance, double? PerformanceRaw, double? Quality, double? Oee,
    double? IdealCycleSec, double IdealSeconds, double Target, bool PerformanceOver100, bool PerformanceClamped,
    long LossMs, long DownLossMs, double EstimatedLostUnits, long SpeedLossMs, double SpeedLostUnits,
    int MicroStopCount, long MicroStopMs, double LossTimePercentOfPlanned);

public sealed record OeeLossReport(long From, long To, long AsOf,
    OeeLossMetrics Metrics, OeeThresholds Thresholds,
    IReadOnlyList<OeeLossKindRow> ByKind,
    IReadOnlyList<OeeLossBreakdownRow> Breakdown,
    IReadOnlyList<OeeLossBreakdownRow> Top3,
    OeeLossMicroStopSummary MicroStops,
    IReadOnlyList<OeeLossStationRow> Stations,
    IReadOnlyList<OeeLossStationRow> Bottlenecks,
    IReadOnlyList<OeeLossDeviceRow> ByDevice,
    IReadOnlyList<OeeLossShiftRow> ByShift,
    IReadOnlyList<OeeLossDailyBucket> DailyRankings,
    IReadOnlyList<OeeLossTimeBucketRow> TimeBuckets,
    string TimeBucketGranularity,
    IReadOnlyList<OeeLossSegment> Segments,
    IReadOnlyList<OeeLossTraceEvent> SourceEvents,
    IReadOnlyList<OeeDataGap> DataGaps,
    OeeLossComparison? Comparison = null,
    long DetailFrom = 0,
    bool UsedRollups = false)
{
    // 速度损失段（每条产线一段，LineId/DeviceId 可追溯）与逐产线汇总；用于损失金额与恢复分析，不参与原有 JSON 字段顺序。
    public IReadOnlyList<OeeLossSegment> SpeedSegments { get; init; } = [];
    public IReadOnlyList<OeeLossLineSummary> Lines { get; init; } = [];
}