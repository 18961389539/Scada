using Scada.Core.Entities;
using Scada.Core.Security;
using Scada.Server.Auth;
using Scada.Server.Endpoints;

namespace Scada.Server.Ai;

/// <summary>
/// 现场诊断只读查询（本班最久停机 / 报警发生前后 N 分钟 / 这个 SN 为什么判 NG）。
/// 挂在 /api/ai 只读路由组下，继承区域过滤、限流、审计与只读守卫（本组只注册 GET）。
/// </summary>
public static class AiFieldDiagnosisEndpoints
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapGet("/field/shift-downtime", async (int? lineId, int? areaId, int? shiftId, string? at, int? top, HttpContext http, CancellationToken ct) =>
        {
            if (await AiScopeGuard.RequireAsync(http, ExternalApiScope.ReadHistory) is { } denied) return denied;
            var access = await http.GetAccessAsync();
            var result = await AiFieldDiagnosis.ShiftDowntimeAsync(lineId, areaId, shiftId, at, top, access, http.RequestServices, ct);
            return ToHttp(result);
        })
            .WithName("aiFieldShiftDowntime")
            .WithSummary("本班最久停机诊断")
            .WithDescription("Answers “本班最久停机” for the caller's visible production lines: finds the enabled shift window containing `at` (default now), ranks confirmed downtime events clipped to [shift start, at], and returns time range, devices, raw record links, quality/gaps, a verified event sequence and check candidates (never conclusions). Unconfirmed candidates and missing reasons are listed as gaps, not fabricated. Cross-area lineId/areaId/shiftId returns 403. Read-only.")
            .Produces<AiShiftDowntimeAnswer>();

        group.MapGet("/field/alarm-context", async (int? alarmId, int? windowMinutes, HttpContext http, CancellationToken ct) =>
        {
            if (await AiScopeGuard.RequireAsync(http, ExternalApiScope.ReadAlarms) is { } denied) return denied;
            var access = await http.GetAccessAsync();
            var result = await AiFieldDiagnosis.AlarmContextAsync(alarmId, windowMinutes, access, http.RequestServices, ct);
            return ToHttp(result);
        })
            .WithName("aiFieldAlarmContext")
            .WithSummary("报警发生前后 N 分钟现场上下文")
            .WithDescription("Explains what happened around one alarm. Window = [start − N min, max(end, start) + N min] (default N=5, 1..30), truncated to min(now, start + N min) while the alarm is still active. Returns lifecycle/related-alarm/quality-change events as a verified sequence, history signals with quality stats, missing/bad-quality intervals from the history gap finder, alarm monitoring gaps, raw record links, and rule Cause/Action text only as check candidates. Cross-area alarm returns 403. Read-only.")
            .Produces<AiAlarmContextAnswer>();

        group.MapGet("/field/sn-ng", async (string? sn, int? jobId, string? from, string? to, HttpContext http, CancellationToken ct) =>
        {
            if (await AiScopeGuard.RequireAsync(http, ExternalApiScope.ReadHistory) is { } denied) return denied;
            var access = await http.GetAccessAsync();
            var result = await AiFieldDiagnosis.SnNgAsync(sn, jobId, from, to, access, http.RequestServices, ct);
            return ToHttp(result);
        })
            .WithName("aiFieldSnNg")
            .WithSummary("这个 SN 为什么判 NG")
            .WithDescription("Explains why a serial number was judged NG. Looks back 30 days by default (bounded by the AI max range): returns the latest Failed capture (or manual record) with field-level outcomes (value vs PassValue/FailValue), nonconforming quality inspection items with measured value vs tolerances, failed attempts and scan events as a verified timeline, explicit data gaps (no record, outcome without failed field, bad quality, simulated, partial area visibility) and check candidates. Returns 403 when records exist only outside the caller's areas. Never fabricates a root cause. Read-only.")
            .Produces<AiSnNgAnswer>();
    }

    // 按具体类型写出：Results.Ok<IAiFieldDiagnosisAnswer> 只会序列化接口成员，会丢掉 answer / relatedAlarms / signals 等诊断载荷。
    private static IResult ToHttp(AiDiagnosisResult result) => result.Answer switch
    {
        AiShiftDowntimeAnswer answer => Results.Ok(answer),
        AiAlarmContextAnswer answer => Results.Ok(answer),
        AiSnNgAnswer answer => Results.Ok(answer),
        _ => ApiProblem.FromStatus(result.Status, result.Error ?? "诊断失败")
    };
}