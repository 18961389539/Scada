using Scada.Core.Enums;

namespace Scada.Engine.IncidentReplay;

/// <summary>故障回放的录制参数。所有时间均为 UTC Unix 毫秒，窗口以原始采样时间界定。</summary>
public sealed record IncidentOptions
{
    /// <summary>故障触发前保留的采样时长（秒），默认 60 秒。</summary>
    public int PreRollSeconds { get; init; } = 60;
    /// <summary>故障触发后继续录制的时长（秒），默认 120 秒。</summary>
    public int PostRollSeconds { get; init; } = 120;
    /// <summary>环形缓冲最多保留的样本条数，防止测点数×频率失控时内存膨胀。</summary>
    public int MaxSamples { get; init; } = 200_000;
    /// <summary>同类触发之间的冷却窗口（秒），避免一次停机 floods 出大量重复故障包。</summary>
    public int TriggerCooldownSeconds { get; init; } = 30;
    /// <summary>自动触发的最低报警等级。</summary>
    public AlarmLevel MinimumAlarmLevel { get; init; } = AlarmLevel.Critical;
    /// <summary>相邻样本间隔超过标称采样间隔的该倍数时，登记为显式缺口（不插值补齐）。</summary>
    public int GapIntervalFactor { get; init; } = 3;
    /// <summary>自动触发的事件轮询周期（毫秒）。</summary>
    public int TriggerPollMs { get; init; } = 1000;
    /// <summary>回放允许的倍速档位。排序稳定，前端直接按此渲染。</summary>
    public IReadOnlyList<double> PlaybackSpeeds { get; init; } = [0.1, 0.5, 1, 5];
}

/// <summary>触发来源。manual 由操作员显式创建；alarm/downtime 由事件轮询自动触发。</summary>
public static class IncidentTriggerKinds
{
    public const string Manual = "manual";
    public const string Alarm = "alarm";
    public const string Downtime = "downtime";
}

public sealed record IncidentTrigger(
    string Kind,
    long TriggerTs,
    string Reason,
    string? Operator = null,
    long? AlarmEventId = null,
    long? DowntimeEventId = null,
    int? DeviceId = null,
    int? TagId = null);

/// <summary>一条原始采样。保留质量码、文本、仿真标记与来源，不做插值或重采样。</summary>
public sealed record IncidentSample(
    long Ts,
    int TagId,
    double Value,
    TagQuality Quality,
    string? Text = null,
    bool Simulated = false,
    string? Source = null,
    long? SourceTs = null);

/// <summary>显式数据缺口。缺失区间永不填补、永不插值，回放时按此标记。</summary>
public sealed record IncidentGap(
    long FromTs,
    long ToTs,
    string Reason,
    string? Detail = null);

/// <summary>时间线事件：报警发生顺序、操作员操作、通信质量、配方与设备运行状态合并后的统一条目。</summary>
public sealed record IncidentTimelineEvent(
    long Ts,
    string Kind,
    string Source,
    string Title,
    string Detail,
    int? TagId = null,
    int? DeviceId = null,
    string? RefId = null,
    bool MissingEvidence = false);

/// <summary>数据源健康状态：来源不可用时显式记录，而不是用空列表冒充"没有发生"。</summary>
public sealed record IncidentSourceStatus(string Source, bool Available, string? Error = null);

/// <summary>工程版本与运行上下文快照（只读引用，回放时按此还原，不修改现场工程）。</summary>
public sealed record IncidentEngineeringSnapshot(
    string ProductVersion,
    string SiteName,
    int? ConfigVersionId,
    string? ConfigContentSha256,
    string? ConfigVersionNote,
    long? ConfigVersionTs,
    IReadOnlyList<IncidentRecipeSnapshot> Recipes,
    IReadOnlyList<IncidentScreenSnapshot> Screens,
    IReadOnlyList<IncidentDeviceSnapshot> Devices);

public sealed record IncidentRecipeSnapshot(
    int RecipeId,
    string Name,
    int? VersionId,
    string? Version,
    IReadOnlyDictionary<string, string> Parameters);

public sealed record IncidentScreenSnapshot(int ScreenId, string Name, int? PublishedVersionId, string? Revision);

public sealed record IncidentDeviceSnapshot(int DeviceId, string Name, string Protocol, string? Address, bool? Online, string? LastError);

/// <summary>时间精度声明：回放.timestamp 绝不高于原始采集精度。</summary>
public sealed record IncidentPrecision(
    long? NominalSampleIntervalMs = null,
    long? ActualMinIntervalMs = null,
    long? ActualMaxIntervalMs = null,
    long? ActualMedianIntervalMs = null,
    string TimestampSource = "original-sample-timestamp",
    bool Interpolated = false,
    string Note = "时间戳全部来自原始采样；缺失区间明确标记，不插值、不重采样、不补齐。")
{
    public const string FormatVersion = "1.0";
}

/// <summary>故障包清单。含内容校验和，用于离线查看时验证完整性。</summary>
public sealed record IncidentManifest(
    string Id,
    string FormatVersion,
    bool ReadOnly,
    long CreatedTs,
    long WindowFromTs,
    long WindowToTs,
    IncidentTrigger Trigger,
    IncidentPrecision Precision,
    int SampleCount,
    int TagCount,
    int TimelineEventCount,
    IReadOnlyList<IncidentGap> Gaps,
    IReadOnlyList<IncidentSourceStatus> SourceStatus,
    IncidentEngineeringSnapshot Engineering,
    string SamplesSha256,
    string ManifestSha256 = "")
{
    public string ReportPath => "report.md";
    public string SamplesPath => "samples.json";
    public string TimelinePath => "timeline.json";
    public string ContextPath => "context.json";
}

/// <summary>完整的不可变故障包数据（落盘与在线回放共用）。</summary>
public sealed record IncidentPackageData(
    IncidentManifest Manifest,
    IReadOnlyList<IncidentSample> Samples,
    IReadOnlyList<IncidentTimelineEvent> Timeline,
    IncidentEngineeringSnapshot Engineering);

/// <summary>回放帧：某一时刻按原始采样还原的测点状态，不含任何插值值。</summary>
public sealed record IncidentReplayFrame(
    long Ts,
    bool ReadOnly,
    IReadOnlyList<IncidentFrameItem> Items,
    IReadOnlyList<IncidentGap> ActiveGaps,
    IReadOnlyList<IncidentTimelineEvent> AlarmsSoFar,
    IncidentPrecision Precision);

public sealed record IncidentFrameItem(
    int TagId,
    double? Value,
    string? Text,
    TagQuality? Quality,
    long? SampleTs,
    bool Simulated,
    string State,
    string? Source = null)
{
    public const string Observed = "observed";
    public const string Missing = "missing";
    public const string Stale = "stale";
}

/// <summary>多测点同步趋势数据（原始采样 + 缺口）。</summary>
public sealed record IncidentTrendResult(
    long FromTs,
    long ToTs,
    bool ReadOnly,
    IReadOnlyList<IncidentTrendSeries> Series,
    IReadOnlyList<IncidentGap> Gaps,
    IncidentPrecision Precision);

public sealed record IncidentTrendSeries(int TagId, IReadOnlyList<IncidentSample> Samples);
