using Microsoft.EntityFrameworkCore;
using Scada.Core.Calculations;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Engine.Calculations;
using Scada.Server.Auth;
using Scada.Server.Services;

namespace Scada.Server.Endpoints;

/// <summary>
/// 计算结果解释页与跨午夜班次结算接口：
/// - 解释页：返回引擎保留的公式版本、每个输入的当时时间/单位/质量/仿真状态与上游链；
/// - 班次结算：冻结时区、工厂日历版本、公式版本与输入窗口，支持固定版本重算与改公式后的差异解释。
/// </summary>
public static class CalculationInsightEndpoints
{
    public static void MapCalculationInsightEndpoints(this IEndpointRouteBuilder app)
    {
        var explain = app.MapGroup("/api/calculations").RequireAuthorization(AccessPolicies.View);
        explain.MapGet("/explanations", (CalculationExplanationService service, HttpContext http, CancellationToken ct) => Run(http, async () =>
        {
            var access = await http.GetAccessAsync();
            var items = (await service.ListAsync(ct)).Where(x => access.CanTag(Permission.View, x.TagId)).ToList();
            return Results.Ok(items);
        })).WithName("ListCalculationExplanations").WithSummary("List latest calculation result explanations with formula version and input details")
            .Produces<IReadOnlyList<CalculationExplanation>>().Produces(403);
        explain.MapGet("/explanations/{tagId:int}", (int tagId, CalculationExplanationService service, HttpContext http, CancellationToken ct) => Run(http, async () =>
        {
            var access = await http.GetAccessAsync();
            if (!access.CanTag(Permission.View, tagId)) return Results.Forbid();
            var detail = await service.GetAsync(tagId, ct);
            return detail is null ? Results.NotFound() : Results.Ok(detail);
        })).WithName("GetCalculationExplanation").WithSummary("Get calculation explanation including formula version, input timestamps/units/qualities/simulation and dependency chain")
            .Produces<CalculationExplanationDetail>().Produces(403).Produces(404);
        explain.MapGet("/explanations/{tagId:int}/versions", (int tagId, CalculationExplanationService service, HttpContext http, CancellationToken ct) => Run(http, async () =>
        {
            var access = await http.GetAccessAsync();
            if (!access.CanTag(Permission.View, tagId)) return Results.Forbid();
            return Results.Ok(await service.VersionsAsync(tagId, ct));
        })).WithName("GetCalculationExplanationVersions").WithSummary("Get retained explanation snapshots per formula version for a calculated output")
            .Produces<IReadOnlyList<CalculationExplanation>>().Produces(403);

        var settlements = app.MapGroup("/api/calc-jobs").RequireAuthorization();
        settlements.MapGet("/{id:int}/settlements", async (int id, CalcJobConfiguration jobs, ShiftSettlementService service, HttpContext http, CancellationToken ct) =>
        {
            var job = await jobs.GetAsync(id, ct);
            if (job is null) return Results.NotFound();
            if (!(await http.GetAccessAsync()).Has(Permission.View, job.AreaId)) return Results.Forbid();
            return Results.Ok(await service.ListAsync(id, ct));
        }).WithName("ListShiftSettlements").WithSummary("List cross-midnight shift settlements with pinned timezone/calendar/formula versions")
            .Produces<IReadOnlyList<ShiftSettlement>>().Produces(403).Produces(404);
        settlements.MapPost("/{id:int}/settlements", (int id, long? atTs, string? note, CalcJobConfiguration jobs, ShiftSettlementService service, HttpContext http, CancellationToken ct) => Run(http, async () =>
        {
            var job = await jobs.GetAsync(id, ct);
            if (job is null) return Results.NotFound();
            if (!(await http.GetAccessAsync()).Has(Permission.Control, job.AreaId))
                return await Audit.ForbidAsync(http, $"班次结算 #{id}", "无权操作该区域的计算任务", "CalcJob", id);
            var settlement = await service.SettleAsync(id, atTs ?? 0, http.User.GetUserName(), note, ct);
            return Results.Ok(settlement);
        })).RequireAuthorization(AccessPolicies.Control).MarkConfigurationWrite()
            .WithName("SettleShift").WithSummary("Settle a shift with pinned timezone, factory calendar version, formula version and input window")
            .Produces<ShiftSettlement>().Produces(400).Produces(403).Produces(404);
        settlements.MapGet("/settlements/{settlementId:long}", async (long settlementId, ShiftSettlementService service, CalcJobConfiguration jobs, HttpContext http, CancellationToken ct) =>
        {
            var settlement = await service.GetAsync(settlementId, ct);
            if (settlement is null) return Results.NotFound();
            var job = await jobs.GetAsync(settlement.JobId, ct);
            if (job is null) return Results.NotFound();
            if (!(await http.GetAccessAsync()).Has(Permission.View, job.AreaId)) return Results.Forbid();
            return Results.Ok(settlement);
        }).WithName("GetShiftSettlement").WithSummary("Get one shift settlement record")
            .Produces<ShiftSettlement>().Produces(403).Produces(404);
        settlements.MapPost("/settlements/{settlementId:long}/recompute", (long settlementId, ShiftSettlementService service, CalcJobConfiguration jobs, HttpContext http, CancellationToken ct) => Run(http, async () =>
        {
            var settlement = await service.GetAsync(settlementId, ct);
            if (settlement is null) return Results.NotFound();
            var job = await jobs.GetAsync(settlement.JobId, ct);
            if (job is null) return Results.NotFound();
            if (!(await http.GetAccessAsync()).Has(Permission.View, job.AreaId)) return Results.Forbid();
            return Results.Ok(await service.RecomputeAsync(settlementId, ct));
        })).RequireAuthorization(AccessPolicies.View).MarkReadOnlyQuery()
            .WithName("RecomputeShiftSettlement").WithSummary("Recompute a shift settlement with its pinned timezone/calendar/formula version and verify consistency")
            .Produces<ShiftSettlementRecomputeResult>().Produces(400).Produces(403).Produces(404);
        settlements.MapPost("/settlements/{settlementId:long}/compare", (long settlementId, ShiftSettlementService service, CalcJobConfiguration jobs, HttpContext http, CancellationToken ct) => Run(http, async () =>
        {
            var settlement = await service.GetAsync(settlementId, ct);
            if (settlement is null) return Results.NotFound();
            var job = await jobs.GetAsync(settlement.JobId, ct);
            if (job is null) return Results.NotFound();
            if (!(await http.GetAccessAsync()).Has(Permission.View, job.AreaId)) return Results.Forbid();
            return Results.Ok(await service.CompareAsync(settlementId, ct));
        })).RequireAuthorization(AccessPolicies.View).MarkReadOnlyQuery()
            .WithName("CompareShiftSettlementFormula").WithSummary("Replay the pinned shift window with old vs current formula on the pinned timezone/calendar and explain difference sources")
            .Produces<ShiftSettlementCompareResult>().Produces(400).Produces(403).Produces(404);
    }

    private static async Task<IResult> Run(HttpContext http, Func<Task<IResult>> action)
    {
        http.Response.Headers.CacheControl = "no-store";
        try { return await action(); }
        catch (CalculationRequestException ex) { return ApiProblem.FromStatus(ex.Status, ex.Message); }
        catch (TagExpressionException ex) { return EndpointHelpers.BadRequest(ex.Message); }
        catch (DbUpdateException) { return ApiProblem.FromStatus(409, "计算名称、引用或版本已变化，请重新读取后核对"); }
        catch (Microsoft.Data.Sqlite.SqliteException ex)
        {
            EndpointHelpers.LogFailure(http, "Scada.Server.Endpoints.CalculationInsightEndpoints", ex);
            return ApiProblem.FromStatus(503, "配置数据库暂不可用，请核对实际状态后重试");
        }
    }
}
