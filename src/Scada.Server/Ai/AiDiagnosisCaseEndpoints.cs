using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Server.Auth;
using Scada.Server.Endpoints;

namespace Scada.Server.Ai;

/// <summary>
/// AI 故障诊断闭环接口（经验回流）。独立于只读的 /api/ai 组：诊断仍由只读引擎产出，
/// 这里只负责把预测快照落库、接收人工回填、计算命中率与引用合规指标、以及维修后自动效果验证。
/// 写入均为运维记录（OperationLog 审计），不修改任何设备、控制或配置数据。
/// </summary>
public static class AiDiagnosisCaseEndpoints
{
    public static void MapDiagnosisCaseEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/diagnosis-cases").RequireAuthorization(AccessPolicies.View);

        group.MapGet("", async (int? limit, string? kind, bool? hasOutcome, HttpContext http, AiDiagnosisCaseService cases, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            var list = cases.List(limit ?? 100, kind, hasOutcome)
                .Where(x => IsVisible(access, x.Case))
                .ToList();
            return Results.Ok(list);
        }).Produces<List<AiDiagnosisCaseView>>().WithSummary("诊断案例列表");

        group.MapGet("/search", async (string? q, int? limit, string? kind, HttpContext http, AiDiagnosisCaseService cases) =>
        {
            var access = await http.GetAccessAsync();
            if (string.IsNullOrWhiteSpace(q)) return EndpointHelpers.BadRequest("请提供全文检索关键词 q");
            var take = Math.Clamp(limit ?? 20, 1, 100);
            var list = cases.Search(q, take, kind)
                .Where(x => IsVisible(access, x.Case))
                .Take(take)
                .ToList();
            return Results.Ok(list);
        }).Produces<List<AiDiagnosisCaseView>>().WithSummary("诊断案例全文检索（FTS5）");

        group.MapGet("/evaluation", async (string? split, HttpContext http, AiDiagnosisCaseService cases) =>
        {
            await http.GetAccessAsync();
            try
            {
                // split 缺省为 evaluation（独立评测集）；all 才汇总全部回填结果。
                return Results.Ok(cases.Evaluate(split));
            }
            catch (ArgumentException ex) { return EndpointHelpers.BadRequest(ex.Message); }
        }).Produces<AiDiagnosisEvaluation>().WithSummary("诊断闭环评测指标（默认独立评测集）");

        group.MapGet("/{id}/verification", async (string id, HttpContext http, AiDiagnosisCaseService cases) =>
        {
            var access = await http.GetAccessAsync();
            var view = cases.Get(id);
            if (view is null || !IsVisible(access, view.Case)) return ApiProblem.NotFound("诊断案例不存在");
            if (view.Verification is null) return ApiProblem.NotFound("该诊断案例尚未回填维修结果，暂无维修效果验证");
            return Results.Ok(view.Verification);
        }).Produces<AiDiagnosisRepairVerification>().WithSummary("查询维修后自动效果验证状态");

        group.MapPost("/{id}/verification/run", async (string id, HttpContext http, AiDiagnosisCaseService cases,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            var view = cases.Get(id);
            if (view is null || !IsVisible(access, view.Case)) return ApiProblem.NotFound("诊断案例不存在");
            try
            {
                var verification = await cases.VerifyRepairAsync(id, ct);
                await RecordAsync(runtimeFactory, http, "运行AI诊断维修效果验证",
                    new { caseId = id, verification.Status, verification.Effective, verification.PostVerdict }, ct);
                return Results.Ok(verification);
            }
            catch (KeyNotFoundException ex) { return ApiProblem.NotFound(ex.Message); }
            catch (InvalidOperationException ex) { return ApiProblem.Conflict(ex.Message); }
        }).Produces<AiDiagnosisRepairVerification>().WithSummary("立即运行维修后效果验证（只读诊断，不触发控制）").MarkConfigurationWrite();

        group.MapGet("/{id}", async (string id, HttpContext http, AiDiagnosisCaseService cases) =>
        {
            var access = await http.GetAccessAsync();
            var view = cases.Get(id);
            if (view is null || !IsVisible(access, view.Case)) return ApiProblem.NotFound("诊断案例不存在");
            return Results.Ok(view);
        }).Produces<AiDiagnosisCaseView>();

        group.MapPost("", async (AiDiagnosisCaseCreateRequest request, HttpContext http, AiDiagnosisCaseService cases,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            if (!AiFaultDiagnosisKinds.IsKnown(AiFaultDiagnosisKinds.Normalize(request.Kind)))
                return EndpointHelpers.BadRequest($"未知的诊断类型：{request.Kind}（可选：{string.Join(" / ", AiFaultDiagnosisKinds.All)}）");
            var access = await http.GetAccessAsync();
            var diagnosis = new AiFaultDiagnosisRequest(
                request.Kind, request.Question, request.LineId, request.AreaId, request.LineKeyword, request.From, request.To,
                request.Date, request.Shift, request.CompareShift, request.ShiftId, request.CompareShiftId, request.CompareFrom,
                request.CompareTo, request.DeviceId, request.TagIds, request.Top, request.BucketMinutes);
            var result = await AiFaultDiagnosis.RunAsync(diagnosis, access, http.RequestServices, ct);
            if (result.Report is not { } report)
                return ApiProblem.FromStatus(result.Status, result.Error ?? "诊断失败");
            if (!IsVisible(access, report)) return ApiProblem.FromStatus(403, "当前账号无权访问该诊断涉及的设备或区域");
            var stored = await cases.RecordAsync(report, diagnosis, http.User.GetUserName(), ct, request.DeviceModel);
            await RecordAsync(runtimeFactory, http, "记录AI诊断案例",
                new { stored.Id, stored.Kind, citationPassed = stored.CitationCheck.Passed, violations = stored.CitationCheck.ViolationCount }, ct);
            return Results.Created($"/api/diagnosis-cases/{stored.Id}", stored);
        }).Produces<AiDiagnosisCase>(StatusCodes.Status201Created).WithSummary("执行诊断并保存预测快照").MarkConfigurationWrite();

        group.MapPost("/{id}/outcome", async (string id, AiDiagnosisOutcomeRequest request, HttpContext http,
            AiDiagnosisCaseService cases, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            try
            {
                var outcome = await cases.RecordOutcomeAsync(id, request, http.User.GetUserName(), ct);
                await RecordAsync(runtimeFactory, http, "回填AI诊断维修结果",
                    new { caseId = id, outcome.ActualRootCauseCode, outcome.MatchedRank, outcome.Top1Hit, outcome.Resolved, outcome.RecurrenceCount }, ct);
                return Results.Ok(outcome);
            }
            catch (KeyNotFoundException ex) { return ApiProblem.NotFound(ex.Message); }
            catch (ArgumentException ex) { return EndpointHelpers.BadRequest(ex.Message); }
            catch (InvalidOperationException ex) { return ApiProblem.Conflict(ex.Message); }
        }).Produces<AiDiagnosisOutcome>().WithSummary("回填实际维修原因与方案（并登记维修后效果验证）").MarkConfigurationWrite();
    }

    private static bool IsVisible(AccessContext access, AiDiagnosisCase stored) => IsVisible(access, stored.Report, stored.Request.AreaId);

    private static bool IsVisible(AccessContext access, AiFaultDiagnosisReport report, int? areaId = null)
    {
        if (!access.HasAny(Permission.View)) return false;
        if (areaId is int area && !access.Has(Permission.View, area)) return false;
        return report.Devices.All(device => device.Id is not int deviceId || access.CanDevice(Permission.View, deviceId));
    }

    private static async Task RecordAsync(IDbContextFactory<RuntimeDbContext> factory, HttpContext http,
        string action, object details, CancellationToken ct)
    {
        try
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            db.OperationLogs.Add(new OperationLog
            {
                UserId = http.User.GetUserId(), UserName = http.User.GetUserName(), Ts = ScadaTime.NowMs(),
                Action = action, Result = "成功", TargetType = "AiDiagnosisCase",
                Details = System.Text.Json.JsonSerializer.Serialize(details)
            });
            await db.SaveChangesAsync(ct);
        }
        catch (Exception)
        {
            // 审计日志写入失败不影响诊断记录主流程。
        }
    }
}