using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Server.Auth;
using Scada.Server.Services;
using Scada.Data;

namespace Scada.Server.Endpoints;

/// <summary>
/// 工程业务场景回归接口：工程师维护"模拟输入 → 预期结果"场景并手动运行；
/// 场景定义走配置权限与配置审计，运行只进入隔离仿真，不读写现场设备。
/// </summary>
public static class BusinessScenarioEndpoints
{
    public static void MapBusinessScenarioEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/project-scenarios").AddEndpointFilter<AuditFailuresFilter>().RequireAuthorization(AccessPolicies.View);

        group.MapGet("", async (BusinessScenarioService scenarios, CancellationToken ct) =>
            Results.Ok(await scenarios.ListAsync(ct))).Produces<List<BusinessScenarioView>>();

        group.MapGet("/runs", (int? limit, int? scenarioId, BusinessScenarioService scenarios) =>
            Results.Ok(scenarios.ListRuns(limit ?? 30, scenarioId))).Produces<List<BusinessScenarioRun>>();

        group.MapGet("/{id:int}", async (int id, BusinessScenarioService scenarios, CancellationToken ct) =>
        {
            var view = await scenarios.GetAsync(id, ct);
            return view is null ? ApiProblem.NotFound("业务场景不存在") : Results.Ok(view);
        }).Produces<BusinessScenarioView>();

        group.MapPost("", async (BusinessScenarioRequest request, HttpContext http, BusinessScenarioService scenarios,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            try
            {
                var view = await scenarios.SaveAsync(null, request, http.User.GetUserName(), ct);
                await RecordAsync(runtimeFactory, http, "新增业务回归场景", new { view.Id, view.Name, view.Enabled, view.BlockPublish }, ct);
                return Results.Created($"/api/project-scenarios/{view.Id}", view);
            }
            catch (ArgumentException ex) { return EndpointHelpers.BadRequest(ex.Message); }
            catch (KeyNotFoundException ex) { return ApiProblem.NotFound(ex.Message); }
        }).Produces<BusinessScenarioView>(StatusCodes.Status201Created).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();

        group.MapPut("/{id:int}", async (int id, BusinessScenarioRequest request, HttpContext http, BusinessScenarioService scenarios,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            try
            {
                var view = await scenarios.SaveAsync(id, request, http.User.GetUserName(), ct);
                await RecordAsync(runtimeFactory, http, "修改业务回归场景", new { view.Id, view.Name, view.Enabled, view.BlockPublish }, ct);
                return Results.Ok(view);
            }
            catch (ArgumentException ex) { return EndpointHelpers.BadRequest(ex.Message); }
            catch (KeyNotFoundException ex) { return ApiProblem.NotFound(ex.Message); }
        }).Produces<BusinessScenarioView>().RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();

        group.MapDelete("/{id:int}", async (int id, HttpContext http, BusinessScenarioService scenarios,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            if (!await scenarios.DeleteAsync(id, ct)) return ApiProblem.NotFound("业务场景不存在");
            await RecordAsync(runtimeFactory, http, "删除业务回归场景", new { id }, ct);
            return Results.NoContent();
        }).Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status404NotFound).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();

        group.MapPost("/{id:int}/run", async (int id, HttpContext http, BusinessScenarioService scenarios,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            try
            {
                var run = await scenarios.RunAsync(id, http.User.GetUserName(), ct);
                await RecordAsync(runtimeFactory, http, "运行业务回归场景",
                    new { run.ScenarioId, run.ScenarioName, run.Passed, run.PassedAssertions, run.FailedAssertions }, ct);
                return Results.Ok(run);
            }
            catch (KeyNotFoundException ex) { return ApiProblem.NotFound(ex.Message); }
            catch (ArgumentException ex) { return EndpointHelpers.BadRequest(ex.Message); }
        }).Produces<BusinessScenarioRun>().MarkReadOnlyQuery();

        group.MapPost("/run", async (HttpContext http, BusinessScenarioService scenarios,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            var suite = await scenarios.RunEnabledAsync(http.User.GetUserName(), false, ct);
            await RecordAsync(runtimeFactory, http, "运行业务回归场景集",
                new { suite.TotalScenarios, suite.PassedScenarios, suite.FailedScenarios, suite.AllPassed }, ct);
            return Results.Ok(suite);
        }).Produces<BusinessScenarioSuiteResult>().MarkReadOnlyQuery();
    }

    private static async Task RecordAsync(IDbContextFactory<RuntimeDbContext> factory, HttpContext http,
        string action, object details, CancellationToken ct)
    {
        try
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var user = http.User.GetUserName();
            db.OperationLogs.Add(new OperationLog
            {
                UserId = http.User.GetUserId(), UserName = user, Ts = ScadaTime.NowMs(),
                Action = action, Result = "成功", TargetType = "ProjectBusinessScenario",
                Details = System.Text.Json.JsonSerializer.Serialize(details)
            });
            await db.SaveChangesAsync(ct);
        }
        catch (Exception)
        {
            // 审计失败不影响场景运行结果。
        }
    }
}
