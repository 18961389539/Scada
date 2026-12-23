using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data;
using Scada.Server.Auth;
using Scada.Server.Manual;

namespace Scada.Server.Endpoints;

/// <summary>操作手册（B4-09）：按岗位角色生成、人工补充、冲突确认、发布与离线 HTML/PDF 渲染。</summary>
public static class ManualEndpoints
{
    public static void MapDeliveryManualEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/delivery-manual")
            .RequireAuthorization(AccessPolicies.GlobalConfigure)
            .AddEndpointFilter<AuditFailuresFilter>();

        group.MapGet("/", async (ManualService service, CancellationToken ct) =>
            Results.Ok(await service.ListAsync(ct)))
            .Produces<IReadOnlyList<ManualDocumentSummary>>(200).MarkReadOnlyQuery();

        group.MapPost("/generate", async (ManualGenerateRequest request, HttpContext http, ManualService service,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            try
            {
                var result = await service.GenerateAsync(request, http.User.GetUserName(), ct);
                await RecordAsync(runtimeFactory, http, "生成操作手册",
                    new { result.Id, result.Role, result.ConfigVersion, result.SourceHash, conflicts = result.Conflicts.Count }, ct);
                return Results.Ok(result);
            }
            catch (ArgumentException ex) { return EndpointHelpers.BadRequest(ex.Message); }
        }).Produces<ManualDocumentView>(200).MarkConfigurationWrite();

        group.MapGet("/{id:int}", async (int id, ManualService service, CancellationToken ct) =>
        {
            var result = await service.GetAsync(id, ct);
            return result is null ? Results.NotFound() : Results.Ok(result);
        }).Produces<ManualDocumentView>(200).MarkReadOnlyQuery();

        group.MapPut("/{id:int}/sections/{sectionKey}", async (int id, string sectionKey, ManualSectionUpdateRequest request,
            HttpContext http, ManualService service, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            try
            {
                var result = await service.SaveSectionAsync(id, sectionKey, request, http.User.GetUserName(), ct);
                await RecordAsync(runtimeFactory, http, "保存操作手册人工补充",
                    new { result.Id, sectionKey }, ct);
                return Results.Ok(result);
            }
            catch (KeyNotFoundException ex) { return Results.NotFound(new { error = ex.Message }); }
            catch (ArgumentException ex) { return EndpointHelpers.BadRequest(ex.Message); }
        }).Produces<ManualDocumentView>(200).MarkConfigurationWrite();

        group.MapPost("/{id:int}/conflicts/{sectionKey}/resolve", async (int id, string sectionKey,
            ManualConflictResolveRequest request, HttpContext http, ManualService service,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            try
            {
                var result = await service.ResolveConflictAsync(id, sectionKey, request.AcceptAuto, http.User.GetUserName(), ct);
                await RecordAsync(runtimeFactory, http, "处理操作手册冲突",
                    new { result.Id, sectionKey, request.AcceptAuto }, ct);
                return Results.Ok(result);
            }
            catch (KeyNotFoundException ex) { return Results.NotFound(new { error = ex.Message }); }
            catch (ArgumentException ex) { return EndpointHelpers.BadRequest(ex.Message); }
        }).Produces<ManualDocumentView>(200).MarkConfigurationWrite();

        group.MapPost("/{id:int}/publish", async (int id, HttpContext http, ManualService service,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            try
            {
                var result = await service.PublishAsync(id, http.User.GetUserName(), ct);
                await RecordAsync(runtimeFactory, http, "发布操作手册",
                    new { result.Id, result.Role, result.Version }, ct);
                return Results.Ok(result);
            }
            catch (KeyNotFoundException ex) { return Results.NotFound(new { error = ex.Message }); }
            catch (InvalidOperationException ex) { return ApiProblem.Conflict(ex.Message); }
        }).Produces<ManualDocumentView>(200).MarkConfigurationWrite();

        group.MapGet("/{id:int}/render", async (int id, string? format, ManualService service,
            IOptions<ScadaSettings> options, CancellationToken ct) =>
        {
            var normalized = string.IsNullOrWhiteSpace(format) ? "html" : format.Trim().ToLowerInvariant();
            if (normalized is not ("html" or "pdf"))
                return EndpointHelpers.BadRequest("手册导出格式须为 html 或 pdf");
            ManualDocumentView view;
            try { view = await service.RequireAsync(id, ct); }
            catch (KeyNotFoundException ex) { return Results.NotFound(new { error = ex.Message }); }
            var name = $"manual-{view.Role}-v{view.Version}";
            if (normalized == "html")
                return Results.File(ManualService.RenderHtml(view), "text/html; charset=utf-8", name + ".html");
            return Results.File(ManualService.RenderPdf(view, options.Value.ReportFontPath), "application/pdf", name + ".pdf");
        }).Produces<byte[]>(StatusCodes.Status200OK, "text/html", "application/pdf").MarkReadOnlyQuery();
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
                Action = action, Result = "成功", TargetType = "ProjectManual",
                Details = System.Text.Json.JsonSerializer.Serialize(details)
            });
            await db.SaveChangesAsync(ct);
        }
        catch (Exception)
        {
            // 审计失败不阻断手册主流程。
        }
    }
}
