using Scada.Core.Entities;
using Scada.Core.Enums;

namespace Scada.Core.Models;

/// <summary>
/// 测点全链路诊断的故障类别。采集侧负责通信/转换/质量三类，引擎与推送侧负责归档/推送两类；
/// 五类互斥地描述"链条断在哪一段"，便于现场一次定位而不是逐层猜测。
/// </summary>
public enum TagDiagnosticsFaultKind
{
    None = 0,
    CommunicationFailure = 1,
    ConversionFailure = 2,
    QualityAnomaly = 3,
    ArchiveFailure = 4,
    PushFailure = 5
}

/// <summary>全链路阶段键：从 PLC 原始数据到组态画面显示的固定顺序。</summary>
public static class TagDiagnosticsStageKeys
{
    public const string PlcRaw = "plcRaw";
    public const string ProtocolRead = "protocolRead";
    public const string DataTypeConversion = "dataTypeConversion";
    public const string ScaleOffset = "scaleOffset";
    public const string RealtimeCache = "realtimeCache";
    public const string AlarmEvaluation = "alarmEvaluation";
    public const string HistoryArchive = "historyArchive";
    public const string WebPush = "webPush";
    public const string ScreenDisplay = "screenDisplay";
}

public static class TagDiagnosticsStageStatus
{
    public const string Ok = "ok";
    public const string Warning = "warning";
    public const string Error = "error";
    public const string Skipped = "skipped";
    public const string Waiting = "waiting";
}

public static class TagDiagnosticsArchiveStatus
{
    public const string Pending = "pending";
    public const string Buffered = "buffered";
    public const string Stored = "stored";
    public const string Spooled = "spooled";
    public const string Skipped = "skipped";
    public const string Failed = "failed";
}

public static class TagDiagnosticsPushStatus
{
    public const string Pending = "pending";
    public const string Pushed = "pushed";
    public const string NoSubscriber = "noSubscriber";
    public const string Failed = "failed";
}

/// <summary>诊断录制的边界与临时跟踪时长约束，服务端校验与页面文案共用同一组常量。</summary>
public static class TagDiagnosticsLimits
{
    public const int SampleCapacity = 100;
    public const int WatchTtlSeconds = 15;
    public const int MinTrackSeconds = 5;
    public const int MaxTrackSeconds = 600;
    public const int DefaultTrackSeconds = 60;
}

/// <summary>采集线程提交给诊断服务的单次采样草稿：只承载采集结果，序号与归档/推送状态由服务补齐。</summary>
public sealed record TagDiagnosticsSampleDraft(
    int TagId,
    long Ts,
    double? ReadDurationMs,
    double? RawValue,
    string? RawText,
    double Value,
    string? Text,
    TagQuality Quality,
    string? Error,
    TagDiagnosticsFaultKind Fault = TagDiagnosticsFaultKind.None,
    string? FaultStage = null);

/// <summary>最近 100 次采集结果中的一条。归档/推送状态在该样本经过下游后回填，不改动采集字段。</summary>
public sealed record TagDiagnosticsSample(
    long Seq,
    long Ts,
    double? ReadDurationMs,
    double? RawValue,
    string? RawText,
    double Value,
    string? Text,
    TagQuality Quality,
    string? Error,
    TagDiagnosticsFaultKind Fault,
    string? FaultStage,
    string ArchiveStatus,
    long? ArchiveTs,
    string? ArchiveError,
    string? ArchiveDetail,
    string PushStatus,
    long? PushTs,
    int PushSubscribers,
    string? PushError);

/// <summary>全链路中的一个阶段结论。Key 取 <see cref="TagDiagnosticsStageKeys"/>。</summary>
public sealed record TagDiagnosticsStage(
    string Key,
    string Status,
    string Summary,
    string? Detail = null,
    long? Ts = null);

public sealed record TagDiagnosticsSession(
    bool Active,
    bool Recording,
    bool Watching,
    bool Tracking,
    string? WatchSessionId,
    int WatcherCount,
    int SampleCount,
    int SampleCapacity,
    long? OpenedAtTs,
    long? WatchUntilTs,
    long? TrackUntilTs,
    int? TrackDurationSec,
    long? LastSampleTs);

public sealed record TagDiagnosticsWebPush(
    int Subscribers,
    bool Subscribed,
    string? LastStatus,
    long? LastPushTs,
    long? LastAttemptTs,
    string? LastError);

public sealed record TagDiagnosticsArchiveState(
    string Mode,
    long? LastArchivedTs,
    bool WriterDegraded,
    long PendingRecords,
    long PendingSpoolSamples,
    long LostSamples,
    string? LastStatus,
    long? LastAttemptTs,
    string? LastError);

public sealed record TagDiagnosticsAlarmState(
    int EnabledRules,
    int ActiveAlarms,
    string? LatestMessage);

/// <summary>历史写入服务的只读上下文，由端点采集后交给诊断服务拼装快照（避免 DI 循环依赖）。</summary>
public sealed record TagDiagnosticsArchiveContext(
    long? LastArchivedTs,
    bool WriterDegraded,
    long PendingRecords,
    long PendingSpoolSamples,
    long LostSamples);

public sealed record TagDiagnosticsScreenRef(int ScreenId, string Name, bool Published);

public sealed record TagDiagnosticsFaultItem(
    TagDiagnosticsFaultKind Kind,
    string Stage,
    string Message,
    long? Ts);

public sealed record TagDiagnosticsFaultSummary(
    int CommunicationFailures,
    int ConversionFailures,
    int QualityAnomalies,
    int ArchiveFailures,
    int PushFailures,
    IReadOnlyList<TagDiagnosticsFaultItem> Active);

public sealed record TagDiagnosticsSnapshot(
    int TagId,
    string TagName,
    string TagKind,
    string? Description,
    int? DeviceId,
    string? DeviceName,
    string? Protocol,
    string? Address,
    string DataType,
    double Scale,
    double Offset,
    string? Unit,
    int? ScanPeriodMs,
    string ArchiveMode,
    int ArchivePeriodSec,
    double Deadband,
    string? Expression,
    double? RawValue,
    string? RawText,
    double? Value,
    string? Text,
    string? Quality,
    string? Error,
    double? LastReadDurationMs,
    long? LastUpdateTs,
    long? LastArchiveTs,
    bool Stale,
    long? AgeMs,
    TagDiagnosticsSession Session,
    TagDiagnosticsWebPush WebPush,
    TagDiagnosticsArchiveState Archive,
    TagDiagnosticsAlarmState Alarm,
    IReadOnlyList<TagDiagnosticsStage> Stages,
    IReadOnlyList<TagDiagnosticsSample> Samples,
    TagDiagnosticsFaultSummary Faults,
    long GeneratedAtTs);

public sealed record TagDiagnosticsTrackRequest(int? DurationSec = null);

/// <summary>脱敏导出文件：Redacted 恒为 true，文本类原始值已替换为 ***，错误/描述已脱敏。</summary>
public sealed record TagDiagnosticsExport(
    int SchemaVersion,
    long ExportedTs,
    bool Redacted,
    TagDiagnosticsSnapshot Snapshot);

/// <summary>
/// 采集侧故障归类：把驱动返回的原始质量、文本与工程值拍成唯一故障类别与阶段。
/// 归类只用于诊断展示，不参与也不改变原有采集/控制判定。
/// </summary>
public static class TagDiagnosticsFaultClassifier
{
    public const string NonFiniteEngineeringError = "工程量换算结果不是有限数值";

    private static readonly string[] CommunicationKeywords =
        ["超时", "timeout", "timed out", "连接", "通信", "通讯", "断线", "离线", "未连接", "应答中缺少", "未返回", "读取失败", "connection", "disconnected", "offline"];

    private static readonly string[] ConversionKeywords =
        ["解码", "解析", "转换", "非有限", "数据类型", "类型不受支持", "不支持", "不能转换", "decode", "parse", "convert", "finite"];

    public static (TagDiagnosticsFaultKind Fault, string? Stage) Classify(Tag tag, RawTagValue? raw, TagValue value)
    {
        if (value.Quality == TagQuality.Good) return (TagDiagnosticsFaultKind.None, null);
        if (value.Quality == TagQuality.CommFailure) return (TagDiagnosticsFaultKind.CommunicationFailure, TagDiagnosticsStageKeys.ProtocolRead);
        if (raw is null) return (TagDiagnosticsFaultKind.CommunicationFailure, TagDiagnosticsStageKeys.ProtocolRead);
        if (raw.Quality == TagQuality.CommFailure) return (TagDiagnosticsFaultKind.CommunicationFailure, TagDiagnosticsStageKeys.ProtocolRead);
        if (tag.DataType == TagDataType.String && raw.Quality == TagQuality.Good && raw.Text is null)
            return (TagDiagnosticsFaultKind.ConversionFailure, TagDiagnosticsStageKeys.DataTypeConversion);
        if (string.Equals(value.Error, NonFiniteEngineeringError, StringComparison.Ordinal))
            return (TagDiagnosticsFaultKind.ConversionFailure, TagDiagnosticsStageKeys.ScaleOffset);
        if (raw.Quality == TagQuality.Bad && ContainsAny(raw.Error, CommunicationKeywords))
            return (TagDiagnosticsFaultKind.CommunicationFailure, TagDiagnosticsStageKeys.ProtocolRead);
        if (raw.Quality == TagQuality.Bad && ContainsAny(raw.Error, ConversionKeywords))
            return (TagDiagnosticsFaultKind.ConversionFailure, TagDiagnosticsStageKeys.DataTypeConversion);
        return (TagDiagnosticsFaultKind.QualityAnomaly, TagDiagnosticsStageKeys.ProtocolRead);
    }

    private static bool ContainsAny(string? text, string[] keywords)
    {
        if (string.IsNullOrEmpty(text)) return false;
        foreach (var keyword in keywords)
            if (text.Contains(keyword, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
}