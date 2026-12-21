namespace Scada.Server.Ai;

// 现场诊断三类只读查询的统一信封：时间范围、设备、可验证的事件顺序、待检查的原因、质量与缺口、原始记录链接。
// 所有字段都来自数据库/历史库的原始记录或规则配置文本；"待检查的原因" 永远放在 CheckCandidates，不混入 VerifiedSequence。

public sealed record AiDiagnosisTimeRange(
    long From,
    long To,
    long? AnchorTs = null,
    long? ShiftEndTs = null,
    int? ShiftId = null,
    string? ShiftName = null,
    int? WindowMinutes = null,
    string? Basis = null);

public sealed record AiDiagnosisDevice(
    int? Id,
    string Name,
    int? AreaId,
    string? AreaName,
    string Role,
    bool? Online = null,
    long? LastPollTs = null,
    string? Error = null);

/// <summary>一条可验证的事件（来自原始记录，带记录类型与记录 ID，可按 Link 回查原始记录）。</summary>
public sealed record AiDiagnosisEvent(
    long Ts,
    string Kind,
    string Title,
    string? Detail = null,
    string? RecordType = null,
    string? RecordId = null,
    string? Link = null);

/// <summary>待检查的原因 / 核查方向：不是结论，Basis 说明它依据的事实或配置文本。</summary>
public sealed record AiDiagnosisCheckCandidate(
    string Topic,
    string Reason,
    string Basis,
    string? Link = null,
    string? RecordType = null,
    string? RecordId = null);

/// <summary>数据缺口：时间区间缺口（From/To）或非区间性的缺口（如无班次配置、未确认事件）。</summary>
public sealed record AiDiagnosisGap(
    string Kind,
    string Detail,
    long? From = null,
    long? To = null,
    int? TagId = null,
    int? LineId = null,
    long? EventId = null);

public sealed record AiDiagnosisTagQuality(
    int TagId,
    string? TagName,
    int Samples,
    int GoodSamples,
    int BadSamples,
    int SimulatedSamples,
    long? FirstTs,
    long? LastTs,
    double? Min,
    double? Max,
    double? Last);

public sealed record AiDiagnosisQuality(
    string Status,
    string Summary,
    int GapCount,
    IReadOnlyList<AiDiagnosisTagQuality>? Tags = null);

public sealed record AiDiagnosisRawLink(
    string Kind,
    string Id,
    string Label,
    string UiPath,
    string? ApiPath = null);

public sealed record AiDiagnosisReportLink(
    string Label,
    string UiPath,
    string? ApiPath = null);

/// <summary>一键生成交班草稿的调用方式（草稿需人工确认，不自动提交、不触发控制）。</summary>
public sealed record AiDiagnosisDraftLink(
    string Method,
    string Path,
    IReadOnlyDictionary<string, object?> Body);

public sealed record AiDiagnosisLinks(
    IReadOnlyList<AiDiagnosisRawLink> RawRecords,
    AiDiagnosisReportLink? Report,
    AiDiagnosisDraftLink HandoverDraft);

/// <summary>三类诊断答案的公共视图，供交班草稿生成复用。</summary>
public interface IAiFieldDiagnosisAnswer
{
    string Diagnosis { get; }
    string Question { get; }
    long DataAsOf { get; }
    AiDiagnosisTimeRange TimeRange { get; }
    bool HasAnswer { get; }
    string Summary { get; }
    IReadOnlyList<AiDiagnosisDevice> Devices { get; }
    IReadOnlyList<AiDiagnosisEvent> VerifiedSequence { get; }
    IReadOnlyList<AiDiagnosisCheckCandidate> CheckCandidates { get; }
    AiDiagnosisQuality Quality { get; }
    IReadOnlyList<AiDiagnosisGap> Gaps { get; }
    AiDiagnosisLinks Links { get; }
}

public sealed record AiDiagnosisResult(int Status, string? Error, IAiFieldDiagnosisAnswer? Answer)
{
    public static AiDiagnosisResult Ok(IAiFieldDiagnosisAnswer answer) => new(200, null, answer);
    public static AiDiagnosisResult Fail(int status, string error) => new(status, error, null);
}

// ── 本班最久停机 ────────────────────────────────────────────────────────────

public sealed record AiDowntimeItem(
    long EventId,
    int LineId,
    string LineName,
    int AreaId,
    int ShiftId,
    string ShiftName,
    long StartTs,
    long? EndTs,
    long ClippedStartTs,
    long ClippedEndTs,
    long DurationMs,
    double DurationMinutes,
    bool Ongoing,
    bool Clipped,
    string State,
    string Classification,
    string Source,
    bool Confirmed,
    int? ReasonId,
    string? ReasonCode,
    string? ReasonName,
    bool IsPlanned,
    string? LossCategory,
    int? AlarmEventId,
    string? Note,
    string UiPath,
    string ApiPath);

public sealed record AiShiftDowntimeConclusion(
    bool HasAnswer,
    string Summary,
    AiDowntimeItem? Longest,
    IReadOnlyList<AiDowntimeItem> Top,
    int ConfirmedEventCount,
    int UnconfirmedEventCount,
    int LineCount,
    int LineCountWithoutShift,
    long MeasuredTo);

public sealed record AiShiftDowntimeAnswer(
    string Diagnosis,
    string Question,
    long DataAsOf,
    AiDiagnosisTimeRange TimeRange,
    AiShiftDowntimeConclusion Answer,
    IReadOnlyList<AiDiagnosisDevice> Devices,
    IReadOnlyList<AiDiagnosisEvent> VerifiedSequence,
    IReadOnlyList<AiDiagnosisCheckCandidate> CheckCandidates,
    AiDiagnosisQuality Quality,
    IReadOnlyList<AiDiagnosisGap> Gaps,
    AiDiagnosisLinks Links) : IAiFieldDiagnosisAnswer
{
    public bool HasAnswer => Answer.HasAnswer;
    public string Summary => Answer.Summary;
}

// ── 报警发生前后 N 分钟 ──────────────────────────────────────────────────────

public sealed record AiAlarmContextItem(
    int Id,
    bool IsPrimary,
    int? TagId,
    string? TagName,
    int? DeviceId,
    string? DeviceName,
    string Message,
    string Level,
    string State,
    double Value,
    long StartTs,
    long? EndTs,
    long? AckTs,
    string? AckUser,
    string? EndReason,
    bool Shelved,
    bool Suppressed,
    bool Simulated,
    int? RuleId,
    string? Cause,
    string? Action,
    string UiPath,
    string ApiPath);

public sealed record AiAlarmContextSignal(
    int TagId,
    string Name,
    string? Unit,
    bool IsPrimary,
    int Samples,
    int GoodSamples,
    int BadSamples,
    int SimulatedSamples,
    long? FirstTs,
    long? LastTs,
    double? Min,
    double? Max,
    double? FirstValue,
    double? LastValue,
    bool HasData,
    IReadOnlyList<AiDiagnosisGap> QualityGaps,
    string UiPath,
    string ApiPath);

public sealed record AiAlarmContextConclusion(
    bool HasAnswer,
    string Summary,
    AiAlarmContextItem Alarm,
    long WindowMinutes);

public sealed record AiAlarmContextAnswer(
    string Diagnosis,
    string Question,
    long DataAsOf,
    AiDiagnosisTimeRange TimeRange,
    AiAlarmContextConclusion Answer,
    IReadOnlyList<AiDiagnosisDevice> Devices,
    IReadOnlyList<AiAlarmContextItem> RelatedAlarms,
    IReadOnlyList<AiAlarmContextSignal> Signals,
    IReadOnlyList<AiDiagnosisEvent> VerifiedSequence,
    IReadOnlyList<AiDiagnosisCheckCandidate> CheckCandidates,
    AiDiagnosisQuality Quality,
    IReadOnlyList<AiDiagnosisGap> Gaps,
    AiDiagnosisLinks Links) : IAiFieldDiagnosisAnswer
{
    public bool HasAnswer => Answer.HasAnswer;
    public string Summary => Answer.Summary;
}

// ── 这个 SN 为什么判 NG ──────────────────────────────────────────────────────

public sealed record AiSnNgField(
    string Name,
    int TagId,
    string? TagName,
    double Value,
    string? Unit,
    string? Outcome,
    double? PassValue,
    double? FailValue,
    long? Ts,
    string? Quality,
    bool? Simulated,
    string? Explanation);

public sealed record AiSnNgQualityItem(
    long ItemId,
    int Seq,
    string Name,
    string? Unit,
    double? Nominal,
    double? LowerTolerance,
    double? UpperTolerance,
    double? MeasuredValue,
    bool Passed,
    string? Note,
    string? Explanation);

public sealed record AiSnNgInspection(
    int Id,
    long Ts,
    string Inspector,
    string Result,
    string? DefectCode,
    string? DefectName,
    string Note,
    IReadOnlyList<AiSnNgQualityItem> FailedItems,
    string UiPath,
    string ApiPath);

public sealed record AiSnNgRecord(
    long Id,
    string Source,
    int JobId,
    string JobName,
    string Sn,
    long Ts,
    string Outcome,
    bool Acknowledged,
    bool Simulated,
    string RunKind,
    long? SampledTs,
    long? OriginalRecordId,
    IReadOnlyList<AiSnNgField> Fields,
    IReadOnlyList<AiSnNgField> FailedFields,
    string UiPath,
    string ApiPath);

public sealed record AiSnNgConclusion(
    bool HasAnswer,
    string Summary,
    string Verdict,
    AiSnNgRecord? TargetRecord,
    int RecordCount,
    int FailedFieldCount,
    AiSnNgInspection? FailedInspection,
    IReadOnlyList<AiSnNgInspection> Inspections);

public sealed record AiSnNgAnswer(
    string Diagnosis,
    string Question,
    long DataAsOf,
    AiDiagnosisTimeRange TimeRange,
    AiSnNgConclusion Answer,
    IReadOnlyList<AiDiagnosisDevice> Devices,
    IReadOnlyList<AiDiagnosisEvent> VerifiedSequence,
    IReadOnlyList<AiDiagnosisCheckCandidate> CheckCandidates,
    AiDiagnosisQuality Quality,
    IReadOnlyList<AiDiagnosisGap> Gaps,
    AiDiagnosisLinks Links) : IAiFieldDiagnosisAnswer
{
    public bool HasAnswer => Answer.HasAnswer;
    public string Summary => Answer.Summary;
}