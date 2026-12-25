using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Security;
using Scada.Data;
using Scada.Engine.Control;
using Scada.Server.Auth;
using Scada.Server.Control.Dtos;
using Scada.Server.Control.Policies;
using Scada.Server.Endpoints;
using Scada.Server.Recipes.Policies;

namespace Scada.Server.Control.Commands;

public static class ControlRequestCommands
{
    public static Task<IResult> ApproveAsync(Guid id, DecisionRequest request, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        ControlWorkflowService workflow, CancellationToken ct) =>
        DecideAsync(id, true, request, http, factory, runtimeFactory, workflow, ct);

    public static Task<IResult> RejectAsync(Guid id, DecisionRequest request, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        ControlWorkflowService workflow, CancellationToken ct) =>
        DecideAsync(id, false, request, http, factory, runtimeFactory, workflow, ct);

    private static async Task<IResult> DecideAsync(Guid id, bool approve, DecisionRequest body, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        ControlWorkflowService workflow, CancellationToken ct)
    {
        await using (var db = await factory.CreateDbContextAsync(ct))
        {
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var request = await runtime.ControlRequests.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
            if (request is null) return Results.NotFound();
            var access = await http.GetAccessAsync();
            string? denied = null;
            if (request.TagId is int tag && !access.CanTag(Permission.Control, tag)) denied = "无该测点区域的控制权限";
            if (request.RecipeDownloadId is int did && await runtime.RecipeDownloads.AsNoTracking().SingleOrDefaultAsync(x => x.Id == did, ct) is { } download
                && await db.RecipeTemplates.AsNoTracking().SingleOrDefaultAsync(x => x.Id == download.TemplateId, ct) is { } template
                && RecipeAccessPolicy.DownloadDenial(access, template) is string recipeDenied) denied = recipeDenied;
            if (request.SequenceId is int sid && await db.ControlSequences.AsNoTracking().SingleOrDefaultAsync(x => x.Id == sid, ct) is { } sequence
                && ControlAccessPolicy.CanRun(access, sequence) is string why) denied = why;
            if (denied is not null) return await Audit.ForbidAsync(http, $"{(approve ? "批准" : "驳回")}控制申请 {id}", denied, "ControlRequest", id);
        }
        try
        {
            var (request, result, run) = await workflow.DecideAsync(id, approve, ControlHttp.Actor(http), body.Comment, ct);
            return Results.Ok(new { request, result, runId = run?.Id });
        }
        catch (ControlWorkflowException ex)
        {
            if (ex.Status == 403) return await Audit.ForbidAsync(http, $"批准控制申请 {id}", ex.Message, "ControlRequest", id);
            return ApiProblem.FromStatus(ex.Status, ex.Message, code: ex.Code);
        }
    }
}
