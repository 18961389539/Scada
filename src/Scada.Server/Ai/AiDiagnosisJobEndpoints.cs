using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Server.Auth;
using Scada.Server.Endpoints;
using Scada.Server.External;

namespace Scada.Server.Ai;

/// <summary>
/// AI 故障诊断后台任务 HTTP 入口（/api/diagnosis/jobs）。
/// 提交只入队并快速返回 jobId，长耗时诊断在后台执行，避免超过读请求超时直接返回 504；
/// 原有同步接口 /api/ai/diagnose 与 /api/ai/diagnose/{kind} 保持不变，继续兼容旧调用方。
/// </summary>
public static class AiDiagnosisJobEndpoints
{
    public const string Policy = "DiagnosisJobs";
    private const string IdempotencyHeader = "Idempotency-Key";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static void MapDiagnosisJobEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/diagnosis/jobs")
            .RequireAuthorization(Policy)
            .AddEndpointFilter<AuditFailuresFilter>();

        group.MapPost("", SubmitAsync)
            .WithName("SubmitDiagnosisJob")
            .WithSummary("提交 AI 故障诊断后台任务（快速返回 jobId）")
            .Accepts<AiDiagnosisJobSubmitRequest>("application/json")
            .Produces<AiDiagnosisJobView>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .MarkReadOnlyQuery();

        group.MapGet("/{id}", GetAsync)
            .WithName("GetDiagnosisJob")
            .WithSummary("查询 AI 故障诊断任务状态（含失败原因与 traceId）")
            .Produces<AiDiagnosisJobView>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/{id}/cancel", CancelAsync)
            .WithName("CancelDiagnosisJob")
            .WithSummary("取消排队中或运行中的诊断任务（取消后不再保存结果）")
            .Produces<AiDiagnosisJobView>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .MarkReadOnlyQuery();

        group.MapGet("/{id}/result", GetResultAsync)
            .WithName("GetDiagnosisJobResult")
            .WithSummary("获取诊断任务结果（未完成返回 202，失败或取消返回 409）")
            .Produces<AiFaultDiagnosisReport>()
            .Produces<AiDiagnosisJobView>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
    }

    private static async Task<IResult> SubmitAsync(HttpContext http, AiDiagnosisJobService jobs, CancellationToken ct)
    {
        string? idempotencyKey = null;
        if (http.Request.Headers.TryGetValue(IdempotencyHeader, out var rawKey))
        {
            idempotencyKey = rawKey.ToString().Trim();
            if (idempotencyKey.Length == 0)
                return ApiProblem.BadRequest("Idempotency-Key 不能为空", code: "invalid_idempotency_key");
            if (idempotencyKey.Length > 200)
                return ApiProblem.BadRequest("Idempotency-Key 长度不能超过 200 个字符", code: "invalid_idempotency_key");
        }

        AiDiagnosisJobSubmitRequest? request;
        try
        {
            request = await ReadRequestAsync(http, ct).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            return ApiProblem.BadRequest("请求体不是有效的 JSON", code: "invalid_json");
        }
        if (request is null)
            return ApiProblem.BadRequest("请提供诊断请求体或查询参数", code: "invalid_diagnosis_request");

        if (!TryBuildSpec(request, out var spec, out var error))
            return ApiProblem.BadRequest(error ?? "诊断请求无效", code: "invalid_diagnosis_request");

        var access = await http.GetAccessAsync();
        if (await RequireViewAsync(http, RequiredScope(spec)) is { } denied) return denied;

        var (ownerKey, userId) = OwnerOf(http);
        var createdBy = http.User.GetUserName();
        var result = await jobs.EnqueueAsync(spec, idempotencyKey, ownerKey, userId, createdBy, access.Grants.ToArray(), ct)
            .ConfigureAwait(false);
        if (result.Denial is { } costDenial)
            return CostControlHttp.Problem(costDenial, http.Response);
        if (result.Conflict)
        {
            if (result.Job is not null)
                return JobProblem(StatusCodes.Status409Conflict, "idempotency_key_conflict",
                    result.Error ?? "诊断请求与已有任务冲突", result.Job.TraceId,
                    ("jobId", result.Job.JobId), ("status", result.Job.Status));
            return ApiProblem.Conflict(result.Error ?? "诊断任务冲突", code: "diagnosis_job_conflict");
        }
        if (result.Job is null)
            return ApiProblem.Conflict(result.Error ?? "诊断任务提交失败", code: "diagnosis_job_conflict");

        if (result.Replayed) http.Response.Headers["Idempotent-Replayed"] = "true";
        return Results.Accepted($"/api/diagnosis/jobs/{result.Job.JobId}", result.Job);
    }

    private static async Task<IResult> GetAsync(string id, HttpContext http, AiDiagnosisJobService jobs, CancellationToken ct)
    {
        if (await RequireViewAsync(http, ExternalApiScope.ReadHistory | ExternalApiScope.ReadAlarms | ExternalApiScope.ReadTags) is { } denied)
            return denied;
        var (ownerKey, _) = OwnerOf(http);
        var canManageAll = await CanManageAllAsync(http).ConfigureAwait(false);
        var snapshot = await jobs.GetAsync(id, ownerKey, canManageAll, ct).ConfigureAwait(false);
        if (snapshot is null) return ApiProblem.NotFound("诊断任务不存在", code: "diagnosis_job_not_found");
        return Results.Ok(snapshot.View);
    }

    private static async Task<IResult> CancelAsync(string id, HttpContext http, AiDiagnosisJobService jobs, CancellationToken ct)
    {
        if (await RequireViewAsync(http, ExternalApiScope.ReadHistory | ExternalApiScope.ReadAlarms | ExternalApiScope.ReadTags) is { } denied)
            return denied;
        var (ownerKey, _) = OwnerOf(http);
        var canManageAll = await CanManageAllAsync(http).ConfigureAwait(false);
        var result = await jobs.CancelAsync(id, ownerKey, canManageAll, ct).ConfigureAwait(false);
        if (result.Job is null) return ApiProblem.NotFound("诊断任务不存在", code: "diagnosis_job_not_found");
        if (result.Error is not null)
        {
            return JobProblem(StatusCodes.Status409Conflict, "diagnosis_job_not_cancellable", result.Error,
                result.Job.TraceId, ("jobId", result.Job.JobId), ("status", result.Job.Status));
        }
        return Results.Ok(result.Job);
    }

    private static async Task<IResult> GetResultAsync(string id, string? format, HttpContext http, AiDiagnosisJobService jobs, CancellationToken ct)
    {
        if (await RequireViewAsync(http, ExternalApiScope.ReadHistory | ExternalApiScope.ReadAlarms | ExternalApiScope.ReadTags) is { } denied)
            return denied;
        var (ownerKey, _) = OwnerOf(http);
        var canManageAll = await CanManageAllAsync(http).ConfigureAwait(false);
        var snapshot = await jobs.GetAsync(id, ownerKey, canManageAll, ct).ConfigureAwait(false);
        if (snapshot is null) return ApiProblem.NotFound("诊断任务不存在", code: "diagnosis_job_not_found");

        var job = snapshot.View;
        if (job.Status is AiDiagnosisJobStatuses.Queued or AiDiagnosisJobStatuses.Running)
        {
            http.Response.Headers.RetryAfter = "1";
            return Results.Json(job, statusCode: StatusCodes.Status202Accepted);
        }
        if (job.Status == AiDiagnosisJobStatuses.Failed)
        {
            return JobProblem(StatusCodes.Status409Conflict, "diagnosis_job_failed",
                job.FailureReason ?? "诊断任务失败", job.TraceId,
                ("jobId", job.JobId), ("status", job.Status), ("failureReason", job.FailureReason),
                ("error", job.FailureReason), ("failureStatus", job.FailureStatus));
        }
        if (job.Status == AiDiagnosisJobStatuses.Cancelled)
        {
            return JobProblem(StatusCodes.Status409Conflict, "diagnosis_job_cancelled",
                "诊断任务已取消，无结果", job.TraceId, ("jobId", job.JobId), ("status", job.Status));
        }

        var report = snapshot.Result;
        if (report is null)
        {
            return JobProblem(StatusCodes.Status409Conflict, "diagnosis_job_result_unavailable",
                "诊断任务结果不可用", job.TraceId, ("jobId", job.JobId), ("status", job.Status));
        }

        http.Response.Headers["X-Diagnosis-Job-Id"] = job.JobId;
        if (!string.IsNullOrWhiteSpace(job.TraceId)) http.Response.Headers["X-Diagnosis-Trace-Id"] = job.TraceId;
        var effectiveFormat = format ?? snapshot.Format;
        if (string.Equals(effectiveFormat, "text", StringComparison.OrdinalIgnoreCase)
            || string.Equals(effectiveFormat, "markdown", StringComparison.OrdinalIgnoreCase))
            return Results.Text(AiFaultDiagnosis.RenderMarkdown(report), "text/plain; charset=utf-8");
        return Results.Ok(report);
    }

    private static async Task<AiDiagnosisJobSubmitRequest?> ReadRequestAsync(HttpContext http, CancellationToken ct)
    {
        string raw;
        using (var reader = new StreamReader(http.Request.Body, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true))
            raw = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(raw))
        {
            var body = JsonSerializer.Deserialize<AiDiagnosisJobSubmitRequest>(raw, Json);
            if (body is not null) return body;
        }
        if (http.Request.Query.Count == 0) return null;
        return FromQuery(http.Request.Query);
    }

    private static AiDiagnosisJobSubmitRequest FromQuery(IQueryCollection query)
    {
        int? Int(string name) =>
            int.TryParse(query[name].FirstOrDefault(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;
        string? Text(string name)
        {
            var value = query[name].FirstOrDefault();
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }
        var tagIds = Text("tagIds");
        return new AiDiagnosisJobSubmitRequest
        {
            Kind = Text("kind"),
            Question = Text("question"),
            LineId = Int("lineId"),
            AreaId = Int("areaId"),
            Line = Text("line"),
            LineKeyword = Text("lineKeyword"),
            From = Text("from"),
            To = Text("to"),
            Date = Text("date"),
            Shift = Text("shift"),
            CompareShift = Text("compareShift"),
            ShiftId = Int("shiftId"),
            CompareShiftId = Int("compareShiftId"),
            CompareFrom = Text("compareFrom"),
            CompareTo = Text("compareTo"),
            DeviceId = Int("deviceId"),
            TagIds = tagIds is null ? null : JsonSerializer.SerializeToElement(tagIds),
            Top = Int("top"),
            BucketMinutes = Int("bucketMinutes"),
            Format = Text("format")
        };
    }

    private static bool TryBuildSpec(AiDiagnosisJobSubmitRequest request, out AiDiagnosisJobSpec spec, out string? error)
    {
        spec = new AiDiagnosisJobSpec();
        error = null;

        static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

        var kind = Clean(request.Kind);
        var question = Clean(request.Question);
        if (kind is null && question is null)
        {
            error = "请提供 kind 或 question";
            return false;
        }
        if (kind is not null)
        {
            if (kind.Length > 80) { error = "kind 长度不能超过 80 个字符"; return false; }
            kind = AiFaultDiagnosisKinds.Normalize(kind);
        }
        if (question is not null && question.Length > 300)
        {
            error = "question 长度不能超过 300 个字符";
            return false;
        }

        if (!TryParseTagIds(request.TagIds, out var tagIds, out error)) return false;

        static bool TooLong(string? value, int max, string name, out string? error)
        {
            error = value is not null && value.Length > max ? $"{name} 长度不能超过 {max} 个字符" : null;
            return error is not null;
        }

        var line = Clean(request.Line) ?? Clean(request.LineKeyword);
        var from = Clean(request.From);
        var to = Clean(request.To);
        var date = Clean(request.Date);
        var shift = Clean(request.Shift);
        var compareShift = Clean(request.CompareShift);
        var compareFrom = Clean(request.CompareFrom);
        var compareTo = Clean(request.CompareTo);
        if (TooLong(line, 200, "line", out error)
            || TooLong(from, 64, "from", out error)
            || TooLong(to, 64, "to", out error)
            || TooLong(date, 64, "date", out error)
            || TooLong(shift, 64, "shift", out error)
            || TooLong(compareShift, 64, "compareShift", out error)
            || TooLong(compareFrom, 64, "compareFrom", out error)
            || TooLong(compareTo, 64, "compareTo", out error))
            return false;

        var format = Clean(request.Format)?.ToLowerInvariant();
        if (format is not (null or "json" or "text" or "markdown"))
        {
            error = "format 只能是 json 或 text";
            return false;
        }
        if (format == "markdown") format = "text";
        if (format == "json") format = null;

        spec = new AiDiagnosisJobSpec
        {
            Kind = kind,
            Question = question,
            LineId = request.LineId,
            AreaId = request.AreaId,
            Line = line,
            From = from,
            To = to,
            Date = date,
            Shift = shift,
            CompareShift = compareShift,
            ShiftId = request.ShiftId,
            CompareShiftId = request.CompareShiftId,
            CompareFrom = compareFrom,
            CompareTo = compareTo,
            DeviceId = request.DeviceId,
            TagIds = tagIds,
            Top = request.Top,
            BucketMinutes = request.BucketMinutes,
            Format = format
        };
        return true;
    }

    private static bool TryParseTagIds(JsonElement? raw, out int[]? tagIds, out string? error)
    {
        tagIds = null;
        error = null;
        if (raw is null || raw.Value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) return true;
        if (raw.Value.ValueKind == JsonValueKind.Array)
        {
            if (raw.Value.GetArrayLength() > 10) { error = "tagIds 一次最多指定 10 个参数测点"; return false; }
            var ids = new List<int>();
            foreach (var element in raw.Value.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt32(out var id) || id <= 0)
                {
                    error = $"tagIds 含无效的测点 ID：{element}";
                    return false;
                }
                ids.Add(id);
            }
            tagIds = ids.Count == 0 ? null : ids.Distinct().ToArray();
            return true;
        }
        if (raw.Value.ValueKind == JsonValueKind.String)
        {
            var text = raw.Value.GetString();
            if (string.IsNullOrWhiteSpace(text)) return true;
            var parts = text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length == 0) return true;
            if (parts.Length > 10) { error = "tagIds 一次最多指定 10 个参数测点"; return false; }
            var ids = new List<int>();
            foreach (var part in parts)
            {
                if (!int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) || id <= 0)
                {
                    error = $"tagIds 含无效的测点 ID：{part}";
                    return false;
                }
                ids.Add(id);
            }
            tagIds = ids.Distinct().ToArray();
            return true;
        }
        error = "tagIds 须为测点 ID 数组或逗号分隔字符串";
        return false;
    }

    private static ExternalApiScope RequiredScope(AiDiagnosisJobSpec spec)
    {
        if (string.IsNullOrWhiteSpace(spec.Kind))
            return ExternalApiScope.ReadHistory | ExternalApiScope.ReadAlarms | ExternalApiScope.ReadTags;
        return spec.Kind switch
        {
            AiFaultDiagnosisKinds.Alarm => ExternalApiScope.ReadAlarms,
            AiFaultDiagnosisKinds.Device => ExternalApiScope.ReadTags,
            AiFaultDiagnosisKinds.DailyReport => ExternalApiScope.ReadHistory | ExternalApiScope.ReadAlarms,
            _ => ExternalApiScope.ReadHistory
        };
    }

    private static IResult JobProblem(int status, string code, string message, string traceId,
        params (string Key, object? Value)[] extra) =>
        ApiProblem.Create(status, code, message, ScadaErrorCategory.Business, null, traceId, extra: extra);

    private static async Task<IResult?> RequireViewAsync(HttpContext http, ExternalApiScope need)
    {
        var access = await http.GetAccessAsync().ConfigureAwait(false);
        if (!access.HasAny(Permission.View))
            return ApiProblem.Forbidden("当前账号缺少查看权限，无法使用故障诊断任务");
        var have = http.GetExternalScopes() ?? ExternalApiKeyService.ScopesFromUser(access);
        if (!ExternalApiKeyService.HasScope(have, need))
            return ApiProblem.Forbidden($"当前用户缺少权限：{need}");
        return null;
    }

    private static (string OwnerKey, int? UserId) OwnerOf(HttpContext http)
    {
        if (http.GetExternalKey() is { } key) return ($"k:{key.Id}", null);
        var userId = http.User.GetUserId();
        return ($"u:{userId}", userId);
    }

    private static async Task<bool> CanManageAllAsync(HttpContext http)
    {
        if (http.GetExternalKey() is not null) return false;
        var access = await http.GetAccessAsync().ConfigureAwait(false);
        return access.HasGlobal(Permission.System);
    }
}
