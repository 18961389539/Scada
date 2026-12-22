using System.Globalization;
using Scada.Core.Entities;
using Scada.Server.Auth;
using Scada.Server.Endpoints;

namespace Scada.Server.Ai;

/// <summary>
/// 设备故障诊断助手 HTTP 入口（只读 GET，挂在 /api/ai 分组下，继承 API 密钥/JWT 访问范围、限流、审计与只读守卫）。
/// 固定输出结构见 AiFaultDiagnosisReport.SectionOrder；format=text 时按同样顺序输出六段文本。
/// </summary>
public static class AiFaultDiagnosisEndpoints
{
    public static void Map(RouteGroupBuilder group)
    {
        // 自然语言问法（确定性路由，不调用外部模型）：/api/ai/diagnose?question=为什么今天3号工站频繁停机？
        group.MapGet("/diagnose", AskAsync)
            .WithName("aiFaultDiagnoseAsk")
            .WithSummary("设备故障诊断助手（自然语言问法）")
            .WithDescription("Routes a diagnosis question (停机/产量/报警/设备通信/参数/维护建议/自动日报) to the deterministic read-only diagnosis engine. " +
                             "Returns the fixed six-section structure: findings, evidence, possibleCauses (ranked), confirmations, checkSteps, dataSourcesAndTimeRange. " +
                             "Every cited number is backed by evidence with raw record references; insufficient data yields an explicit cannot-determine verdict. " +
                             "Requires read scopes (history, alarms, tags); respects caller area permissions; never writes to PLC.")
            .Produces<AiFaultDiagnosisReport>();

        // 显式场景：/api/ai/diagnose/{downtime|output|alarm|device|parameter|maintenance|daily-report}
        group.MapGet("/diagnose/{kind}", DiagnoseAsync)
            .WithName("aiFaultDiagnose")
            .WithSummary("设备故障诊断（按场景）")
            .WithDescription("Deterministic, read-only equipment fault diagnosis. kind = downtime | output | alarm | device | parameter | maintenance | daily-report. " +
                             "Common params: lineId, areaId, line (keyword), from, to, date(yyyy-MM-dd), top, format(json|text). " +
                             "output: shift/compareShift or shiftId/compareShiftId with date, or from/to + compareFrom/compareTo. " +
                             "alarm: deviceId. device: deviceId. parameter: tagIds (comma separated, max 10), deviceId, bucketMinutes(5..1440). " +
                             "maintenance: from/to + compareFrom/compareTo. daily-report: date or from/to. " +
                             "Fixed output structure: findings, evidence, possibleCauses, confirmations, checkSteps, dataSourcesAndTimeRange.")
            .Produces<AiFaultDiagnosisReport>();
    }

    private static async Task<IResult> AskAsync(HttpContext http, string? question, string? format, CancellationToken ct)
    {
        if (await AiScopeGuard.RequireAsync(http, ExternalApiScope.ReadHistory | ExternalApiScope.ReadAlarms | ExternalApiScope.ReadTags) is { } denied)
            return denied;
        var access = await http.GetAccessAsync();
        var result = await AiFaultDiagnosis.AskAsync(question, access, http.RequestServices, ct);
        return ToHttp(result, format);
    }

    private static async Task<IResult> DiagnoseAsync(string kind, HttpContext http,
        string? question, int? lineId, int? areaId, string? line, string? from, string? to, string? date,
        string? shift, string? compareShift, int? shiftId, int? compareShiftId, string? compareFrom, string? compareTo,
        int? deviceId, string? tagIds, int? top, int? bucketMinutes, string? format, CancellationToken ct)
    {
        var normalized = AiFaultDiagnosisKinds.Normalize(kind);
        if (!AiFaultDiagnosisKinds.IsKnown(normalized))
            return ApiProblem.FromStatus(400, $"未知的诊断类型：{kind}（可选：{string.Join(" / ", AiFaultDiagnosisKinds.All)}）");

        var need = normalized switch
        {
            AiFaultDiagnosisKinds.Alarm => ExternalApiScope.ReadAlarms,
            AiFaultDiagnosisKinds.Device => ExternalApiScope.ReadTags,
            AiFaultDiagnosisKinds.DailyReport => ExternalApiScope.ReadHistory | ExternalApiScope.ReadAlarms,
            _ => ExternalApiScope.ReadHistory
        };
        if (await AiScopeGuard.RequireAsync(http, need) is { } denied) return denied;

        if (!TryParseTagIds(tagIds, out var parsedTagIds, out var tagErr))
            return ApiProblem.FromStatus(400, tagErr!);

        var access = await http.GetAccessAsync();
        var request = new AiFaultDiagnosisRequest(normalized, question, lineId, areaId, line, from, to, date, shift, compareShift,
            shiftId, compareShiftId, compareFrom, compareTo, deviceId, parsedTagIds, top, bucketMinutes);
        var result = await AiFaultDiagnosis.RunAsync(request, access, http.RequestServices, ct);
        return ToHttp(result, format);
    }

    private static bool TryParseTagIds(string? raw, out int[]? tagIds, out string? error)
    {
        tagIds = null;
        error = null;
        if (string.IsNullOrWhiteSpace(raw)) return true;
        var parts = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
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

    private static IResult ToHttp(AiFaultDiagnosisResult result, string? format)
    {
        if (result.Report is null)
            return ApiProblem.FromStatus(result.Status, result.Error ?? "诊断失败");
        if (string.Equals(format, "text", StringComparison.OrdinalIgnoreCase) || string.Equals(format, "markdown", StringComparison.OrdinalIgnoreCase))
            return Results.Text(AiFaultDiagnosis.RenderMarkdown(result.Report), "text/plain; charset=utf-8");
        return Results.Ok(result.Report);
    }
}