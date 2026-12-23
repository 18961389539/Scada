namespace Scada.Server.Ai;

// 评审项 23：AI 助手升级为设备故障诊断助手。
// 所有诊断（停机 / 产量 / 报警 / 设备通信 / 参数 / 维护建议 / 自动日报）统一使用同一套固定结构：
// 发现的问题 → 相关数据证据 → 可能原因及排序 → 需要进一步确认的事项 → 建议检查步骤 → 数据来源与查询时间范围。
// 结构由 AiFaultDiagnosisReport.SectionOrder 显式声明，调用方（模型/前端）按该顺序渲染即可。

public static class AiFaultDiagnosisKinds
{
    public const string Downtime = "downtime";
    public const string Output = "output";
    public const string Alarm = "alarm";
    public const string Device = "device";
    public const string Parameter = "parameter";
    public const string Maintenance = "maintenance";
    public const string DailyReport = "daily-report";

    public static readonly string[] All = [Downtime, Output, Alarm, Device, Parameter, Maintenance, DailyReport];

    // 固定输出结构的六个章节（数据来源与查询时间范围合并为最后一节）。
    public static readonly string[] SectionOrder =
        ["findings", "evidence", "possibleCauses", "confirmations", "checkSteps", "dataSourcesAndTimeRange"];

    public static bool IsKnown(string? kind) => kind is not null && All.Contains(kind, StringComparer.OrdinalIgnoreCase);

    public static string Normalize(string kind) => kind.Trim().ToLowerInvariant() switch
    {
        "alarm-analysis" or "alarms" => Alarm,
        "device-analysis" or "communication" => Device,
        "parameter-analysis" => Parameter,
        "maintenance-advice" or "maintenance-suggestion" => Maintenance,
        "daily" or "report" or "daily_report" => DailyReport,
        _ => kind.Trim().ToLowerInvariant()
    };

    public static string Title(string kind) => kind switch
    {
        Downtime => "停机分析",
        Output => "产量分析",
        Alarm => "报警分析",
        Device => "设备通信质量分析",
        Parameter => "参数相关性分析",
        Maintenance => "维护建议",
        DailyReport => "生产与异常日报",
        _ => "故障诊断"
    };
}

/// <summary>七类诊断的统一请求。时间参数接受 Unix 毫秒或 ISO-8601 字符串，date 接受 yyyy-MM-dd（本地时区）。</summary>
public sealed record AiFaultDiagnosisRequest(
    string Kind,
    string? Question = null,
    int? LineId = null,
    int? AreaId = null,
    string? LineKeyword = null,
    string? From = null,
    string? To = null,
    string? Date = null,
    string? Shift = null,
    string? CompareShift = null,
    int? ShiftId = null,
    int? CompareShiftId = null,
    string? CompareFrom = null,
    string? CompareTo = null,
    int? DeviceId = null,
    int[]? TagIds = null,
    int? Top = null,
    int? BucketMinutes = null);

/// <summary>证据可追溯到的一条原始记录（记录类型 + 记录 ID + 时间 + 回查入口）。</summary>
public sealed record AiFaultDiagnosisRecordRef(
    string RecordType,
    string RecordId,
    long? Ts,
    string? Label = null,
    string? UiPath = null,
    string? ApiPath = null);

/// <summary>
/// 一条数据证据：Statement 是人话结论，Value/Metric/Unit/Metrics 是可核对的数字，
/// RecordType/RecordId 与 Records 指向原始记录，ApiPath 给出可复算的只读接口。
/// </summary>
public sealed record AiFaultDiagnosisEvidence(
    string Id,
    string Statement,
    string? Metric,
    double? Value,
    string? Unit,
    string? RecordType,
    string? RecordId,
    long? Ts,
    string? UiPath = null,
    string? ApiPath = null,
    IReadOnlyDictionary<string, double>? Metrics = null,
    IReadOnlyList<AiFaultDiagnosisRecordRef>? Records = null,
    string? Note = null);

/// <summary>发现的问题。Severity: critical / warning / info / insufficient。</summary>
public sealed record AiFaultDiagnosisFinding(
    string Code,
    string Severity,
    string Title,
    string Detail,
    IReadOnlyList<string> EvidenceIds);

/// <summary>可能原因及排序。Confidence 是证据强度（high/medium/low），不是概率；Basis 必须写明排序依据。</summary>
public sealed record AiFaultDiagnosisCause(
    int Rank,
    string Cause,
    string Basis,
    string Confidence,
    IReadOnlyList<string> EvidenceIds,
    string? Caveat = null,
    string? Code = null);

/// <summary>需要进一步确认的事项（数据缺口、未确认记录、需现场核实的事实）。</summary>
public sealed record AiFaultDiagnosisConfirmation(
    string Item,
    string Reason,
    IReadOnlyList<string> EvidenceIds,
    string? UiPath = null);

/// <summary>建议检查步骤（按顺序执行）。</summary>
public sealed record AiFaultDiagnosisCheckStep(
    int Order,
    string Action,
    string Purpose,
    IReadOnlyList<string> EvidenceIds,
    string? Target = null);

/// <summary>数据来源与查询时间范围：每个来源单独给出区间与记录数。</summary>
public sealed record AiFaultDiagnosisSource(
    string Name,
    string Kind,
    long From,
    long To,
    int RecordCount,
    string? Table = null,
    string? ApiPath = null,
    string? Note = null);

public sealed record AiFaultDiagnosisReport(
    string Diagnosis,
    string Title,
    string Question,
    string Verdict,          // answered / partial / insufficient_data
    bool CanDetermine,
    string Summary,
    long DataAsOf,
    AiDiagnosisTimeRange TimeRange,
    IReadOnlyList<string> SectionOrder,
    IReadOnlyList<AiFaultDiagnosisFinding> Findings,
    IReadOnlyList<AiFaultDiagnosisEvidence> Evidence,
    IReadOnlyList<AiFaultDiagnosisCause> PossibleCauses,
    IReadOnlyList<AiFaultDiagnosisConfirmation> Confirmations,
    IReadOnlyList<AiFaultDiagnosisCheckStep> CheckSteps,
    IReadOnlyList<AiFaultDiagnosisSource> DataSources,
    IReadOnlyList<AiDiagnosisGap> Gaps,
    IReadOnlyList<AiDiagnosisDevice> Devices,
    IReadOnlyList<AiDiagnosisEvent> VerifiedSequence,
    IReadOnlyList<AiDiagnosisRawLink> RawRecords,
    IReadOnlyList<AiDiagnosisReportLink> Links,
    IReadOnlyList<AiDiagnosisHistoricalCase>? HistoricalCases = null);

public sealed record AiFaultDiagnosisResult(int Status, string? Error, AiFaultDiagnosisReport? Report)
{
    public static AiFaultDiagnosisResult Ok(AiFaultDiagnosisReport report) => new(200, null, report);
    public static AiFaultDiagnosisResult Fail(int status, string error) => new(status, error, null);
}