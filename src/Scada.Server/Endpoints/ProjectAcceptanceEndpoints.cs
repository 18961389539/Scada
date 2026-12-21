using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Core.Security;
using Scada.Data;
using Scada.Engine.Control;
using Scada.Server.Auth;
using Scada.Server.Services;

namespace Scada.Server.Endpoints;

public sealed record ProjectAcceptanceRecheckRequest(IReadOnlyList<string>? RuleKeys);

public sealed record ProjectAcceptanceWriteTestRequest(int TagId, double Value, bool Confirm);

/// <summary>项目交付前自动验收：全部只读检查，写入测试独立入口。</summary>
public static class ProjectAcceptanceEndpoints
{
    public static void MapProjectAcceptanceEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/project-acceptance").AddEndpointFilter<AuditFailuresFilter>()
            .RequireAuthorization(AccessPolicies.View);

        group.MapPost("/runs", async (HttpContext http, ProjectAcceptanceService service,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            var user = http.User.GetUserName();
            var report = await service.RunAsync(user, ct);
            await RecordAsync(runtimeFactory, http, "执行项目验收", new { report.Id, report.Summary.Status, report.Summary.Failed, report.SnapshotHash }, ct);
            return Results.Ok(report);
        }).MarkConfigurationWrite().Produces<ProjectAcceptanceReport>();

        group.MapPost("/reports/{id}/recheck", async (string id, ProjectAcceptanceRecheckRequest? request, HttpContext http,
            ProjectAcceptanceService service, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            try
            {
                var report = await service.RecheckAsync(id, request?.RuleKeys, http.User.GetUserName(), ct);
                await RecordAsync(runtimeFactory, http, "重新检查验收失败项", new { report.Id, report.PreviousReportId, report.RecheckedRuleKeys, report.Summary.Status }, ct);
                return Results.Ok(report);
            }
            catch (KeyNotFoundException ex) { return Results.NotFound(new { error = ex.Message }); }
            catch (ArgumentException ex) { return EndpointHelpers.BadRequest(ex.Message); }
            catch (InvalidOperationException ex) { return ApiProblem.Conflict(ex.Message); }
        }).MarkConfigurationWrite().Produces<ProjectAcceptanceReport>();

        group.MapGet("/reports", async (int? limit, ProjectAcceptanceService service) =>
            Results.Ok(await service.ListAsync(limit ?? 30)))
            .Produces<List<ProjectAcceptanceReportSummary>>();

        group.MapGet("/reports/{id}", async (string id, ProjectAcceptanceService service) =>
        {
            var report = await service.GetAsync(id);
            return report is null ? Results.NotFound() : Results.Ok(report);
        }).Produces<ProjectAcceptanceReport>();

        group.MapGet("/compare", async (string? from, string? to, ProjectAcceptanceService service) =>
        {
            try { return Results.Ok(await service.CompareAsync(from, to)); }
            catch (KeyNotFoundException ex) { return Results.NotFound(new { error = ex.Message }); }
            catch (ArgumentException ex) { return EndpointHelpers.BadRequest(ex.Message); }
        }).Produces<ProjectAcceptanceComparison>();

        group.MapGet("/reports/{id}/export", async (string id, string? format, HttpContext http,
            ProjectAcceptanceService service, IOptions<ScadaSettings> options,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            var pdf = string.Equals(format, "pdf", StringComparison.OrdinalIgnoreCase);
            if (!pdf && !string.Equals(format ?? "xlsx", "xlsx", StringComparison.OrdinalIgnoreCase))
                return EndpointHelpers.BadRequest("导出格式须为 xlsx 或 pdf");
            var report = await service.GetAsync(id);
            if (report is null) return Results.NotFound();
            var bytes = pdf ? ProjectAcceptanceExport.Pdf(report, options.Value.ReportFontPath) : ProjectAcceptanceExport.Xlsx(report);
            await RecordAsync(runtimeFactory, http, "导出项目验收报告", new { report.Id, format = pdf ? "pdf" : "xlsx" }, ct);
            var name = $"project-acceptance-{report.Id}";
            return pdf
                ? Results.File(bytes, "application/pdf", name + ".pdf")
                : Results.File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", name + ".xlsx");
        }).Produces<byte[]>(StatusCodes.Status200OK, "application/pdf",
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");

        group.MapGet("/write-tests", async (int? limit, ProjectAcceptanceService service) =>
            Results.Ok(await service.ListWriteTestsAsync(limit ?? 20)))
            .Produces<List<ProjectAcceptanceWriteTestReport>>();

        // 独立设备写入测试：需要控制权限 + 控制会话；默认只读验收不会调用这里。
        var controlGroup = app.MapGroup("/api/project-acceptance").AddEndpointFilter<AuditFailuresFilter>()
            .RequireAuthorization(AccessPolicies.Control);
        controlGroup.MapPost("/write-tests", async (ProjectAcceptanceWriteTestRequest request, HttpContext http,
            ProjectAcceptanceService service, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            if (!(await http.GetAccessAsync()).CanTag(Permission.Control, request.TagId))
            {
                var action = $"项目验收写入测试：测点 #{request.TagId}";
                var reason = "无该测点区域的控制权限";
                return await Audit.ForbidAsync(http, action, reason, "Tag", request.TagId);
            }
            try
            {
                var actor = new ControlActor(http.User.GetUserId(), http.User.GetUserName());
                var report = await service.RunWriteTestAsync(request.TagId, request.Value, request.Confirm, actor, ct);
                await RecordAsync(runtimeFactory, http, "执行验收写入测试", new { report.Id, report.TagId, report.Success, report.Message }, ct);
                return Results.Ok(report);
            }
            catch (KeyNotFoundException ex) { return Results.NotFound(new { error = ex.Message }); }
            catch (ArgumentException ex) { return EndpointHelpers.BadRequest(ex.Message); }
        }).RequireControlSession().Produces<ProjectAcceptanceWriteTestReport>();
    }

    private static async Task RecordAsync(IDbContextFactory<RuntimeDbContext> factory, HttpContext http,
        string action, object details, CancellationToken ct)
    {
        try
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var result = "成功";
            db.OperationLogs.Add(new OperationLog
            {
                UserId = http.User.GetUserId(), UserName = http.User.GetUserName(), Ts = ScadaTime.NowMs(),
                Action = action, Result = result, TargetType = "ProjectAcceptance",
                Details = JsonSerializer.Serialize(details)
            });
            await db.SaveChangesAsync(ct);
        }
        catch (Exception)
        {
            // 审计操作日志失败不影响验收主流程。
        }
    }
}