using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Engine.Control;
using Scada.Server.Auth;
using Scada.Server.Control;
using Scada.Server.Endpoints;
using Scada.Server.Recipes.Dtos;
using Scada.Server.Recipes.Mappers;
using Scada.Server.Recipes.Policies;
using Scada.Server.Recipes.Validators;

namespace Scada.Server.Recipes.Commands;

public static class RecipeDownloadCommands
{
    public static async Task<IResult> CheckAsync(int id, RecipeDownloadRequest request, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        RecipeService recipes, BatchConfirmationStore confirmations, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        try
        {
            var (template, recipe, version) = await RecipeService.LoadAsync(db, id, request.Version, ct, requirePublished: true);
            var access = await http.GetAccessAsync();
            if (RecipeAccessPolicy.DownloadDenial(access, template, version) is string denied)
                return await Audit.ForbidAsync(http, $"预检查配方 {recipe.Name}", denied, "Recipe", id);
            var actor = ControlHttp.Actor(http);
            var check = await recipes.CheckAsync(template, recipe, version, actor, ct);
            var grant = confirmations.Grant(actor.UserId, "recipe", id, RecipeMapper.Fingerprint(template, recipe, version), RecipeService.Observation(check));
            return Results.Ok(new
            {
                check.RecipeId, check.Version, check.DualApproval, ok = check.Ok, refusals = check.Refusals.ToList(),
                check.Parameters, check.LastDownload, staging = check.Staging, stagingApplyTagId = check.StagingApplyTagId,
                stagingApplyTagName = check.StagingApplyTagName, stagingApplyRefusals = check.StagingApplyRefusals ?? [],
                confirmationChallenge = grant.Challenge, confirmationExpiresTs = grant.ExpiresTs
            });
        }
        catch (ControlWorkflowException ex) { return ApiProblem.FromStatus(ex.Status, ex.Message, code: ex.Code); }
    }

    public static async Task<IResult> DownloadAsync(int id, RecipeDownloadRequest request, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        RecipeService recipes, BatchConfirmationStore confirmations, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        try
        {
            var (template, recipe, version) = await RecipeService.LoadAsync(db, id, request.Version, ct, requirePublished: true);
            var access = await http.GetAccessAsync();
            if (RecipeAccessPolicy.DownloadDenial(access, template, version) is string denied)
                return await Audit.ForbidAsync(http, $"下发配方 {recipe.Name}", denied, "Recipe", id);
            if (!request.Confirmed) return EndpointHelpers.BadRequest("下发配方前须确认");
            var actor = ControlHttp.Actor(http);
            var consumed = confirmations.Consume(actor.UserId, "recipe", id, RecipeMapper.Fingerprint(template, recipe, version), request.Challenge);
            if (!consumed.Ok)
                return EndpointHelpers.BadRequest("下发配方前须先调用检查接口并在确认框中确认");
            var download = await recipes.RequestAsync(id, version.Version, actor, ct, consumed.Observation);
            return Results.Ok(RecipeMapper.DownloadView(download));
        }
        catch (ControlWorkflowException ex) { return ApiProblem.FromStatus(ex.Status, ex.Message, code: ex.Code); }
    }

    // 核对只追加记录，不覆盖历史；未解决/待核实保持问题开启，下一班可继续追加。只有“现场一致/已按现场处理”才关闭问题。
    public static async Task<IResult> VerifyAsync(int id, RecipeVerifyRequest request, HttpContext http,
        IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var d = await runtime.RecipeDownloads.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (d is null) return Results.NotFound();
        var access = await http.GetAccessAsync();
        if (!access.Has(Permission.Control, d.AreaId))
            return await Audit.ForbidAsync(http, $"核对配方下发 #{id}", "无该区域的控制权限", "RecipeDownload", id);
        if (d.VerifyResolvedTs is not null) return ApiProblem.Conflict("该下发记录的问题已关闭");
        var results = RecipeService.Results(d);
        if (!RecipeRules.RequiresManualVerification(d, results))
            return ApiProblem.Conflict("仅部分下发或结果未知的记录需要人工核对");
        if (RecipeRules.ValidateVerifyRequest(request, d, results) is { } validation)
            return EndpointHelpers.BadRequest(validation);
        var note = request.Note?.Trim();
        var now = ScadaTime.NowMs();
        var user = http.User.GetUserName();
        var userId = ControlHttp.Actor(http).UserId;
        runtime.RecipeDownloadVerifications.Add(new RecipeDownloadVerification
        {
            RecipeDownloadId = id, Ts = now, UserId = userId, UserName = user, Result = request.Result, Note = note
        });
        d.VerifiedByUserId = userId;
        d.VerifiedBy = user;
        d.VerifiedTs = now;
        d.VerifyResult = request.Result;
        d.VerifyNote = note;
        if (request.Result is RecipeVerifyResult.Matched or RecipeVerifyResult.Adjusted) d.VerifyResolvedTs = now;
        runtime.OperationLogs.Add(new OperationLog
        {
            UserId = userId, UserName = user, Ts = now,
            Action = $"核对配方下发 #{id}（{RecipeService.Label(d.Status)}）",
            Result = $"{RecipeMapper.VerifyLabel(request.Result)}：{(string.IsNullOrEmpty(note) ? "现场与目标一致" : note)}",
            TargetType = "RecipeDownload", TargetId = id.ToString(CultureInfo.InvariantCulture)
        });
        await runtime.SaveChangesAsync(ct);
        var history = await runtime.RecipeDownloadVerifications.AsNoTracking()
            .Where(x => x.RecipeDownloadId == id).OrderByDescending(x => x.Id).Take(50).ToListAsync(ct);
        return Results.Ok(RecipeMapper.DownloadView(d, history));
    }

    // 只读重新核对：读取当前实读值并记录核对人/时间，不改变原下发状态，也不会重复发送已成功的参数。
    public static async Task<IResult> RecheckAsync(int id, HttpContext http,
        IDbContextFactory<RuntimeDbContext> runtimeFactory, RecipeService recipes, CancellationToken ct)
    {
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var d = await runtime.RecipeDownloads.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (d is null) return Results.NotFound();
        if (!(await http.GetAccessAsync()).Has(Permission.Control, d.AreaId))
            return await Audit.ForbidAsync(http, $"重新核对配方下发 #{id}", "无该区域的控制权限", "RecipeDownload", id);
        var updated = await recipes.RecheckAsync(id, ControlHttp.Actor(http), ct);
        if (updated is null) return Results.NotFound();
        var history = await runtime.RecipeDownloadVerifications.AsNoTracking()
            .Where(x => x.RecipeDownloadId == id).OrderByDescending(x => x.Id).Take(50).ToListAsync(ct);
        return Results.Ok(RecipeMapper.DownloadView(updated, history));
    }

    public static async Task<IResult> AbortAsync(int id, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        RecipeService recipes, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var d = await runtime.RecipeDownloads.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (d is null) return Results.NotFound();
        if (!(await http.GetAccessAsync()).Has(Permission.Control, d.AreaId))
            return await Audit.ForbidAsync(http, $"中止配方下发 #{id}", "无该区域的控制权限", "RecipeDownload", id);
        return await recipes.AbortAsync(id, ControlHttp.Actor(http), ct)
            ? Results.Accepted()
            : ApiProblem.Conflict("下发已结束");
    }
}
