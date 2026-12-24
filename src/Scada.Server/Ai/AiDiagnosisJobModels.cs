using System.Text.Json;
using Scada.Core.Security;

namespace Scada.Server.Ai;

/// <summary>诊断后台任务状态（对外一律小写）。</summary>
public static class AiDiagnosisJobStatuses
{
    public const string Queued = "queued";
    public const string Running = "running";
    public const string Completed = "completed";
    public const string Failed = "failed";
    public const string Cancelled = "cancelled";

    public static bool IsTerminal(string status) => status is Completed or Failed or Cancelled;
}

/// <summary>
/// POST /api/diagnosis/jobs 的请求体。字段与 GET /api/ai/diagnose 的查询参数一一对应，
/// 既支持 kind（七类固定诊断），也支持 question（自然语言问法）；不带请求体时也可从查询参数读取。
/// </summary>
public sealed class AiDiagnosisJobSubmitRequest
{
    public string? Kind { get; set; }
    public string? Question { get; set; }
    public int? LineId { get; set; }
    public int? AreaId { get; set; }
    public string? Line { get; set; }
    public string? LineKeyword { get; set; }
    public string? From { get; set; }
    public string? To { get; set; }
    public string? Date { get; set; }
    public string? Shift { get; set; }
    public string? CompareShift { get; set; }
    public int? ShiftId { get; set; }
    public int? CompareShiftId { get; set; }
    public string? CompareFrom { get; set; }
    public string? CompareTo { get; set; }
    public int? DeviceId { get; set; }
    /// <summary>支持 JSON 数组（[1,2]）或逗号分隔字符串（"1,2"）。</summary>
    public JsonElement? TagIds { get; set; }
    public int? Top { get; set; }
    public int? BucketMinutes { get; set; }
    public string? Format { get; set; }
}

/// <summary>规范化后的诊断任务入参（持久化到任务文件；不包含 ID 与调用者信息）。</summary>
public sealed record AiDiagnosisJobSpec
{
    public string? Kind { get; init; }
    public string? Question { get; init; }
    public int? LineId { get; init; }
    public int? AreaId { get; init; }
    public string? Line { get; init; }
    public string? From { get; init; }
    public string? To { get; init; }
    public string? Date { get; init; }
    public string? Shift { get; init; }
    public string? CompareShift { get; init; }
    public int? ShiftId { get; init; }
    public int? CompareShiftId { get; init; }
    public string? CompareFrom { get; init; }
    public string? CompareTo { get; init; }
    public int? DeviceId { get; init; }
    public int[]? TagIds { get; init; }
    public int? Top { get; init; }
    public int? BucketMinutes { get; init; }
    public string? Format { get; init; }

    public AiFaultDiagnosisRequest ToDiagnosisRequest() => new(
        Kind ?? string.Empty, Question, LineId, AreaId, Line, From, To, Date, Shift, CompareShift,
        ShiftId, CompareShiftId, CompareFrom, CompareTo, DeviceId, TagIds, Top, BucketMinutes);
}

/// <summary>持久化到 {configDir}/ai-diagnosis/jobs/{id}.json 的任务记录。</summary>
public sealed class AiDiagnosisJobRecord
{
    public string Id { get; set; } = string.Empty;
    public string Status { get; set; } = AiDiagnosisJobStatuses.Queued;
    public AiDiagnosisJobSpec Spec { get; set; } = new();
    public string? IdempotencyKey { get; set; }
    public string? RequestFingerprint { get; set; }
    public string OwnerKey { get; set; } = string.Empty;
    public int? OwnerUserId { get; set; }
    public string CreatedBy { get; set; } = string.Empty;
    public AccessGrant[] AccessGrants { get; set; } = [];
    public long CreatedAt { get; set; }
    public long? StartedAt { get; set; }
    public long? CompletedAt { get; set; }
    public long? CancelledAt { get; set; }
    public int Attempts { get; set; }
    public string? FailureReason { get; set; }
    public string? Error { get; set; }
    public int? FailureStatus { get; set; }
    public string TraceId { get; set; } = string.Empty;
    public AiFaultDiagnosisReport? Result { get; set; }
}

/// <summary>诊断任务状态视图（不含大结果；结果走 /result）。</summary>
public sealed record AiDiagnosisJobView(
    string JobId,
    string Id,
    string Status,
    string State,
    string? Kind,
    string? Question,
    string? IdempotencyKey,
    long CreatedAt,
    long? StartedAt,
    long? CompletedAt,
    long? CancelledAt,
    int Attempts,
    string? FailureReason,
    string? Error,
    int? FailureStatus,
    string TraceId,
    bool ResultAvailable,
    string ResultUrl);

public sealed record AiDiagnosisJobSnapshot(AiDiagnosisJobView View, AiFaultDiagnosisReport? Result, string? Format);

public sealed record AiDiagnosisJobEnqueueResult(
    AiDiagnosisJobView? Job, bool Replayed, bool Conflict, string? Error, Scada.Server.Services.CostDenial? Denial = null);

public sealed record AiDiagnosisJobCancelResult(AiDiagnosisJobView? Job, string? Error);