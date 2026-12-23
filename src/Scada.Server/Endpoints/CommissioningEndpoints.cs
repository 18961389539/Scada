using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Core.Security;
using Scada.Data;
using Scada.Server.Auth;
using Scada.Server.Commissioning;

namespace Scada.Server.Endpoints;

/// <summary>
/// 设备自动调试助手 API：导入清单 → 生成检查任务 → 只读监测计数 → 八类自动分析 → 人工确认 → 问题整改复验 → 调试报告与 FAT/SAT 关联。
/// 全部写操作只修改调试会话自身的 JSON 状态与审计日志，绝不向 PLC/设备写入任何值。
/// </summary>
public static class CommissioningEndpoints
{
    public static void MapCommissioningEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/commissioning").AddEndpointFilter<AuditFailuresFilter>()
            .RequireAuthorization(AccessPolicies.View);

        group.MapGet("/catalog", () => Results.Ok(CommissioningCatalog.Templates()))
            .Produces<CommissioningTemplatesView>(StatusCodes.Status200OK)
            .WithSummary("Read commissioning import templates and field descriptions (read-only)");

        group.MapGet("/sessions", async (CommissioningService service, CancellationToken ct) =>
                Results.Ok(await service.ListSessionsAsync(ct)))
            .Produces<List<CommissioningSessionSummary>>(StatusCodes.Status200OK)
            .WithSummary("List commissioning sessions (read-only)");

        group.MapPost("/sessions", async (CommissioningSessionCreateRequest request, HttpContext http, CommissioningService service,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            try
            {
                var summary = await service.CreateSessionAsync(request, http.User.GetUserName(), ct);
                await RecordAsync(runtimeFactory, http, "创建设备调试会话", new { summary.Id, summary.Name }, ct);
                return Results.Ok(summary);
            }
            catch (ArgumentException ex) { return EndpointHelpers.BadRequest(ex.Message); }
        }).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite()
            .Produces<CommissioningSessionSummary>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status403Forbidden)
            .WithSummary("Create a commissioning session (draft; no device access)");

        group.MapGet("/sessions/{id}", async (string id, CommissioningService service, CancellationToken ct) =>
        {
            try { return Results.Ok(await service.GetDetailAsync(id, ct)); }
            catch (KeyNotFoundException ex) { return ApiProblem.NotFound(ex.Message); }
        }).Produces<CommissioningSessionDetail>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status404NotFound)
            .WithSummary("Read commissioning session detail: checklist, points, issues, bottleneck and acceptance link");

        group.MapGet("/sessions/{id}/summary", async (string id, CommissioningService service, CancellationToken ct) =>
        {
            try { return Results.Ok(await service.GetSummaryAsync(id, ct)); }
            catch (KeyNotFoundException ex) { return ApiProblem.NotFound(ex.Message); }
        }).Produces<CommissioningSessionSummary>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status404NotFound);

        group.MapPost("/sessions/{id}/imports/preview", async (string id, CommissioningImportRequest request, CommissioningService service, CancellationToken ct) =>
        {
            try { return Results.Ok(await service.PreviewImportAsync(id, request, ct)); }
            catch (KeyNotFoundException ex) { return ApiProblem.NotFound(ex.Message); }
            catch (ArgumentException ex) { return EndpointHelpers.BadRequest(ex.Message); }
        }).MarkReadOnlyQuery()
            .Produces<CommissioningParsedImport>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status404NotFound)
            .WithSummary("Validate an import file and preview parsed rows without saving (read-only)");

        group.MapPost("/sessions/{id}/imports", async (string id, CommissioningImportRequest request, HttpContext http, CommissioningService service,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            try
            {
                var result = await service.ImportAsync(id, request, http.User.GetUserName(), ct);
                await RecordAsync(runtimeFactory, http, "导入设备调试清单",
                    new { sessionId = id, batchId = result.Batch.Id, batchKind = result.Batch.Kind, batchFileName = result.Batch.FileName,
                        result.Batch.AcceptedCount, result.Batch.RejectedCount, result.TasksGenerated, result.PointsTotal, result.ActionsTotal }, ct);
                return Results.Ok(result);
            }
            catch (KeyNotFoundException ex) { return ApiProblem.NotFound(ex.Message); }
            catch (ArgumentException ex) { return EndpointHelpers.BadRequest(ex.Message); }
        }).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite()
            .Produces<CommissioningImportResult>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound)
            .WithSummary("Import PLC variable table / IO list / action list / takt requirement and generate check tasks");

        group.MapPost("/sessions/{id}/monitor/start", async (string id, HttpContext http, CommissioningService service,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            try
            {
                var summary = await service.StartMonitoringAsync(id, http.User.GetUserName(), ct);
                await RecordAsync(runtimeFactory, http, "开始设备调试只读监测", new { id, summary.MonitoringStartedTs, ReadOnly = true }, ct);
                return Results.Ok(summary);
            }
            catch (KeyNotFoundException ex) { return ApiProblem.NotFound(ex.Message); }
            catch (ArgumentException ex) { return EndpointHelpers.BadRequest(ex.Message); }
        }).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite()
            .Produces<CommissioningSessionSummary>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound)
            .WithSummary("Start read-only observation: subscribe realtime bus, seed baselines, evaluate tasks");

        group.MapPost("/sessions/{id}/monitor/stop", async (string id, HttpContext http, CommissioningService service,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            try
            {
                var summary = await service.StopMonitoringAsync(id, http.User.GetUserName(), ct);
                await RecordAsync(runtimeFactory, http, "停止设备调试只读监测", new { id, summary.MonitoringStoppedTs }, ct);
                return Results.Ok(summary);
            }
            catch (KeyNotFoundException ex) { return ApiProblem.NotFound(ex.Message); }
        }).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite()
            .Produces<CommissioningSessionSummary>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound)
            .WithSummary("Stop read-only observation and persist current evaluation");

        group.MapPost("/sessions/{id}/evaluate", async (string id, CommissioningService service, CancellationToken ct) =>
        {
            try { return Results.Ok(await service.EvaluateNowAsync(id, ct)); }
            catch (KeyNotFoundException ex) { return ApiProblem.NotFound(ex.Message); }
        }).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite()
            .Produces<CommissioningSessionSummary>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound)
            .WithSummary("Re-evaluate all check tasks now (read-only against devices; updates derived state)");

        group.MapPost("/sessions/{id}/tasks/confirm", async (string id, CommissioningTaskConfirmRequest request, HttpContext http, CommissioningService service,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.TaskKey)) return EndpointHelpers.BadRequest("缺少任务编号");
            try
            {
                var summary = await service.ConfirmTaskAsync(id, request.TaskKey, request, http.User.GetUserName(), ct);
                await RecordAsync(runtimeFactory, http, "人工确认调试任务", new { id, request.TaskKey, request.Result }, ct);
                return Results.Ok(summary);
            }
            catch (KeyNotFoundException ex) { return ApiProblem.NotFound(ex.Message); }
            catch (ArgumentException ex) { return EndpointHelpers.BadRequest(ex.Message); }
        }).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite()
            .Produces<CommissioningSessionSummary>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound)
            .WithSummary("Record manual confirmation (pass / fail / waive / clear) for one check task");

        group.MapPut("/sessions/{id}/points/mapping", async (string id, CommissioningPointMappingRequest request, HttpContext http, CommissioningService service,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.PointKey)) return EndpointHelpers.BadRequest("缺少点位编号");
            try
            {
                var summary = await service.RemapPointAsync(id, request.PointKey, request.TagId, http.User.GetUserName(), ct);
                await RecordAsync(runtimeFactory, http, "修复调试点位测点绑定", new { id, request.PointKey, request.TagId }, ct);
                return Results.Ok(summary);
            }
            catch (KeyNotFoundException ex) { return ApiProblem.NotFound(ex.Message); }
            catch (ArgumentException ex) { return EndpointHelpers.BadRequest(ex.Message); }
        }).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite()
            .Produces<CommissioningSessionSummary>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound)
            .WithSummary("Fix a point mapping (tagId) and reset its observation window");

        group.MapPost("/sessions/{id}/issues/{issueId}/rectify", async (string id, string issueId, CommissioningIssueNoteRequest request, HttpContext http,
            CommissioningService service, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            try
            {
                var issue = await service.RectifyIssueAsync(id, issueId, request.Note ?? "", http.User.GetUserName(), ct);
                await RecordAsync(runtimeFactory, http, "标记调试问题已整改", new { id, issueId, issue.Status }, ct);
                return Results.Ok(issue);
            }
            catch (KeyNotFoundException ex) { return ApiProblem.NotFound(ex.Message); }
            catch (ArgumentException ex) { return EndpointHelpers.BadRequest(ex.Message); }
        }).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite()
            .Produces<CommissioningIssueRecord>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound)
            .WithSummary("Mark an open commissioning issue as rectified and awaiting re-verification");

        group.MapPost("/sessions/{id}/issues/{issueId}/verify", async (string id, string issueId, CommissioningIssueVerifyRequest? request, HttpContext http,
            CommissioningService service, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            try
            {
                var issue = await service.VerifyIssueAsync(id, issueId, request ?? new CommissioningIssueVerifyRequest(), http.User.GetUserName(), ct);
                await RecordAsync(runtimeFactory, http, "复验调试问题", new { id, issueId, issue.Status, issue.RecheckAttempts }, ct);
                return Results.Ok(issue);
            }
            catch (KeyNotFoundException ex) { return ApiProblem.NotFound(ex.Message); }
            catch (ArgumentException ex) { return EndpointHelpers.BadRequest(ex.Message); }
        }).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite()
            .Produces<CommissioningIssueRecord>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound)
            .WithSummary("Re-verify a rectified issue: reset observation window, re-evaluate and mark verified/reopened/pending");

        group.MapPost("/sessions/{id}/issues/{issueId}/close", async (string id, string issueId, CommissioningIssueNoteRequest request, HttpContext http,
            CommissioningService service, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            try
            {
                var issue = await service.CloseIssueAsync(id, issueId, request.Note ?? "", http.User.GetUserName(), ct);
                await RecordAsync(runtimeFactory, http, "关闭调试问题", new { id, issueId, issue.Status }, ct);
                return Results.Ok(issue);
            }
            catch (KeyNotFoundException ex) { return ApiProblem.NotFound(ex.Message); }
            catch (ArgumentException ex) { return EndpointHelpers.BadRequest(ex.Message); }
        }).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite()
            .Produces<CommissioningIssueRecord>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound)
            .WithSummary("Close a verified commissioning issue with a note");

        group.MapPost("/sessions/{id}/reports", async (string id, HttpContext http, CommissioningService service,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            try
            {
                var report = await service.GenerateReportAsync(id, http.User.GetUserName(), ct);
                await RecordAsync(runtimeFactory, http, "生成设备调试报告", new { sessionId = id, reportId = report.Id, report.Result, report.TaskCounts.Failed, report.Points.Verified, report.Points.Unverified }, ct);
                return Results.Ok(report);
            }
            catch (KeyNotFoundException ex) { return ApiProblem.NotFound(ex.Message); }
        }).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite()
            .Produces<CommissioningReport>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound)
            .WithSummary("Evaluate and generate an auto commissioning report linked to the session");

        group.MapGet("/sessions/{id}/reports", async (string id, CommissioningService service, CancellationToken ct) =>
        {
            try
            {
                await service.GetSummaryAsync(id, ct);
                return Results.Ok(await service.ListReportsAsync(id, ct));
            }
            catch (KeyNotFoundException ex) { return ApiProblem.NotFound(ex.Message); }
        }).Produces<List<CommissioningReportSummary>>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status404NotFound);

        group.MapGet("/reports", async (string? sessionId, CommissioningService service, CancellationToken ct) =>
                Results.Ok(await service.ListReportsAsync(sessionId, ct)))
            .Produces<List<CommissioningReportSummary>>(StatusCodes.Status200OK)
            .WithSummary("List generated commissioning reports (read-only)");

        group.MapGet("/reports/{reportId}", async (string reportId, CommissioningService service, CancellationToken ct) =>
        {
            var report = await service.GetReportAsync(reportId, ct);
            return report is null ? ApiProblem.NotFound("调试报告不存在") : Results.Ok(report);
        }).Produces<CommissioningReport>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status404NotFound);

        group.MapGet("/reports/{reportId}/export", async (string reportId, string? format, HttpContext http, CommissioningService service,
            IOptions<ScadaSettings> options, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            var pdf = string.Equals(format, "pdf", StringComparison.OrdinalIgnoreCase);
            if (!pdf && !string.Equals(format ?? "xlsx", "xlsx", StringComparison.OrdinalIgnoreCase))
                return EndpointHelpers.BadRequest("导出格式须为 xlsx 或 pdf");
            var report = await service.GetReportAsync(reportId, ct);
            if (report is null) return ApiProblem.NotFound("调试报告不存在");
            var bytes = pdf ? CommissioningExport.Pdf(report, options.Value.ReportFontPath) : CommissioningExport.Xlsx(report);
            await RecordAsync(runtimeFactory, http, "导出设备调试报告", new { reportId, format = pdf ? "pdf" : "xlsx" }, ct);
            var name = $"commissioning-report-{report.Id}";
            return pdf
                ? Results.File(bytes, "application/pdf", name + ".pdf")
                : Results.File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", name + ".xlsx");
        }).MarkReadOnlyQuery()
            .Produces<byte[]>(StatusCodes.Status200OK, "application/pdf",
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet")
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status404NotFound)
            .WithSummary("Export commissioning report as xlsx or pdf");

        group.MapGet("/sessions/{id}/acceptance", async (string id, CommissioningService service, CancellationToken ct) =>
        {
            try { return Results.Ok(await service.GetAcceptanceAsync(id, ct)); }
            catch (KeyNotFoundException ex) { return ApiProblem.NotFound(ex.Message); }
        }).Produces<CommissioningAcceptanceView>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status404NotFound)
            .WithSummary("Read the FAT/SAT acceptance link and readiness of a commissioning session");

        group.MapPost("/sessions/{id}/acceptance", async (string id, CommissioningAcceptanceLinkRequest request, HttpContext http,
            CommissioningService service, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            try
            {
                var link = await service.LinkAcceptanceAsync(id, request, http.User.GetUserName(), ct);
                await RecordAsync(runtimeFactory, http, "关联设备调试与 FAT/SAT 验收",
                    new { id, link.Phase, link.AcceptanceReportId, link.AcceptanceStatus, link.OpenIssuesAtLink }, ct);
                return Results.Ok(link);
            }
            catch (KeyNotFoundException ex) { return ApiProblem.NotFound(ex.Message); }
            catch (ArgumentException ex) { return EndpointHelpers.BadRequest(ex.Message); }
        }).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite()
            .Produces<CommissioningAcceptanceLink>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound)
            .WithSummary("Link to an existing FAT/SAT acceptance report, or run one now, and record the link on the session");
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
                Action = action, Result = "成功", TargetType = "Commissioning",
                Details = JsonSerializer.Serialize(details)
            });
            await db.SaveChangesAsync(ct);
        }
        catch (Exception)
        {
            // 审计操作日志失败不影响调试助手主流程。
        }
    }
}