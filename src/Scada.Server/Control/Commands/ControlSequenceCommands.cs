using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Engine.Control;
using Scada.Server.Auth;
using Scada.Server.Control.Dtos;
using Scada.Server.Control.Mappers;
using Scada.Server.Control.Policies;
using Scada.Server.Control.Validators;
using Scada.Server.Endpoints;
using Scada.Server.Services;

namespace Scada.Server.Control.Commands;

public static class ControlSequenceCommands
{
    public static async Task<IResult> ValidateAsync(SequenceRequest request,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        if (request.Steps is null || request.Steps.Count is 0 or > SequenceGraph.MaxSteps)
            return Results.Ok(new { ok = false, message = $"步骤须为 1～{SequenceGraph.MaxSteps} 个", stepIds = Array.Empty<string>() });
        await using var db = await factory.CreateDbContextAsync(ct);
        var tags = await db.Tags.AsNoTracking().ToDictionaryAsync(x => x.Id, ct);
        var steps = SequenceGraph.Normalize(request.Steps);
        var error = ControlRules.ValidateSteps(steps, tags);
        return Results.Ok(new { ok = error is null, message = error, stepIds = error is null ? [] : SequenceGraph.StepsInMessage(steps, error) });
    }

    public static Task<IResult> CreateAsync(SequenceRequest request, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        SaveAsync(null, request, http, factory, runtimeFactory, ct);

    public static Task<IResult> UpdateAsync(int id, SequenceRequest request, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        SaveAsync(id, request, http, factory, runtimeFactory, ct);

    public static async Task<IResult> DeleteAsync(int id, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var sequence = await db.ControlSequences.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (sequence is null) return Results.NotFound();
        if (!(await http.GetAccessAsync()).Has(Permission.Configure, sequence.AreaId))
            return await Audit.ForbidAsync(http, $"删除顺控 {sequence.Name}", "无该区域的配置权限", "ControlSequence", id);
        if (await runtime.ControlSequenceRuns.AnyAsync(x => x.SequenceId == id && x.Status == ControlRunStatus.Running, ct))
            return ApiProblem.Conflict("顺控正在运行");
        db.ControlSequences.Remove(sequence);
        Audit.Enqueue(db, http, $"删除顺控 {sequence.Name}", "ControlSequence", id, ControlMapper.SequenceView(sequence), null);
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    public static async Task<IResult> CheckStartAsync(int id, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, BatchConfirmationStore confirmations,
        ControlWorkflowService workflow, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var sequence = await db.ControlSequences.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (sequence is null) return Results.NotFound();
        var access = await http.GetAccessAsync();
        if (ControlAccessPolicy.CanRun(access, sequence) is string denied)
            return await Audit.ForbidAsync(http, $"检查顺控 {sequence.Name}", denied, "ControlSequence", id);
        var preflight = await workflow.CheckStartAsync(sequence, ControlHttp.Actor(http), ct);
        if (!preflight.Ok)
            return Results.Ok(new { ok = false, refusals = preflight.Refusals, revision = sequence.Revision, challenge = (string?)null, expiresTs = (long?)null });
        var grant = confirmations.Grant(ControlHttp.Actor(http).UserId, "sequence", id, ControlMapper.SequenceFingerprint(sequence));
        var runningInArea = await workflow.RunningInAreaAsync(sequence.AreaId, sequence.Id, ct);
        return Results.Ok(new
        {
            ok = true, refusals = Array.Empty<string>(), challenge = grant.Challenge, expiresTs = grant.ExpiresTs, revision = sequence.Revision,
            runningInArea = runningInArea.Select(x => new { x.Id, x.SequenceId, x.SequenceName, x.StartedBy, x.StartedTs })
        });
    }

    public static async Task<IResult> StartAsync(int id, SequenceStartRequest request, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        ControlWorkflowService workflow, BatchConfirmationStore confirmations, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var sequence = await db.ControlSequences.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (sequence is null) return Results.NotFound();
        var access = await http.GetAccessAsync();
        if (ControlAccessPolicy.CanRun(access, sequence) is string denied)
            return await Audit.ForbidAsync(http, $"执行顺控 {sequence.Name}", denied, "ControlSequence", id);
        if (!request.Confirmed) return EndpointHelpers.BadRequest("执行顺控前须确认");
        if (!confirmations.TryConsume(ControlHttp.Actor(http).UserId, "sequence", id, ControlMapper.SequenceFingerprint(sequence), request.Challenge))
            return EndpointHelpers.BadRequest("执行顺控前须先调用检查接口并在确认框中确认");
        try
        {
            if (sequence.DualApproval)
            {
                var pending = await workflow.RequestSequenceAsync(sequence, ControlHttp.Actor(http), ct);
                return Results.Ok(new { pending = true, approvalId = pending.Id, runId = (int?)null });
            }
            var run = await workflow.StartAsync(sequence, ControlHttp.Actor(http), null, ct);
            return Results.Ok(new { pending = false, approvalId = (Guid?)null, runId = (int?)run.Id });
        }
        catch (ControlWorkflowException ex) { return ApiProblem.FromStatus(ex.Status, ex.Message, code: ex.Code); }
    }

    public static async Task<IResult> AbortAsync(int id, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        ControlWorkflowService workflow, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var run = await runtime.ControlSequenceRuns.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (run is null) return Results.NotFound();
        if (!(await http.GetAccessAsync()).Has(Permission.Control, run.AreaId))
            return await Audit.ForbidAsync(http, $"中止顺控运行 #{id}", "无该区域的控制权限", "ControlSequenceRun", id);
        return await workflow.AbortAsync(id, ControlHttp.Actor(http), ct)
            ? Results.Accepted()
            : ApiProblem.Conflict("运行已结束");
    }

    public static async Task<IResult> FieldCheckAsync(int id, FieldCheckRequest request, HttpContext http,
        IDbContextFactory<RuntimeDbContext> runtimeFactory, ControlFieldCheckService fieldChecks, CancellationToken ct)
    {
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var run = await runtime.ControlSequenceRuns.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (run is null) return Results.NotFound();
        if (!(await http.GetAccessAsync()).Has(Permission.Control, run.AreaId))
            return await Audit.ForbidAsync(http, $"顺控现场核对 #{id}", "无该区域的控制权限", "ControlSequenceRun", id);
        var result = await fieldChecks.RecordAsync(id, request.StepIndex, request.Resolution, request.Note,
            http.User.GetUserId(), http.User.GetUserName(), ct);
        return result.Error switch
        {
            ControlFieldCheckError.None => Results.Ok(new { ok = true, recorded = true }),
            ControlFieldCheckError.InvalidRequest => EndpointHelpers.BadRequest(result.Message ?? "核对请求无效"),
            ControlFieldCheckError.RunNotFound or ControlFieldCheckError.StepNotFound => Results.NotFound(),
            ControlFieldCheckError.NotUncertain => ApiProblem.Conflict(result.Message ?? "该步骤不需要现场核对"),
            ControlFieldCheckError.AlreadyChecked => Results.Ok(new { ok = true, recorded = false, message = result.Message }),
            _ => throw new InvalidOperationException(result.Message ?? result.Error.ToString())
        };
    }

    private static async Task<IResult> SaveAsync(int? id, SequenceRequest request, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        var access = await http.GetAccessAsync();
        var name = request.Name?.Trim() ?? "";
        if (name.Length is 0 or > 100) return EndpointHelpers.BadRequest("名称须为 1～100 个字符");
        if (request.Steps is null || request.Steps.Count is 0 or > SequenceGraph.MaxSteps)
            return EndpointHelpers.BadRequest($"步骤须为 1～{SequenceGraph.MaxSteps} 个");
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        if (!await db.Areas.AnyAsync(x => x.Id == request.AreaId, ct)) return EndpointHelpers.BadRequest("区域不存在");
        var existing = id is int sid ? await db.ControlSequences.SingleOrDefaultAsync(x => x.Id == sid, ct) : null;
        if (id is not null && existing is null) return Results.NotFound();
        var action = existing is null ? $"新建顺控 {name}" : $"修改顺控 {existing.Name}";
        if (!access.Has(Permission.Configure, request.AreaId) || existing is not null && !access.Has(Permission.Configure, existing.AreaId))
            return await Audit.ForbidAsync(http, action, "无该区域的配置权限", "ControlSequence", id);
        var tags = await db.Tags.AsNoTracking().ToDictionaryAsync(x => x.Id, ct);
        var steps = SequenceGraph.Normalize(request.Steps);
        var deniedTag = steps.Where(x => x.TagId is not null).Select(x => x.TagId!.Value)
            .FirstOrDefault(t => tags.ContainsKey(t) && !access.CanTag(Permission.Configure, t));
        if (deniedTag != 0)
            return await Audit.ForbidAsync(http, action, $"步骤测点 #{deniedTag} 不在可配置区域", "ControlSequence", id);
        if (ControlRules.ValidateSteps(steps, tags) is string stepError) return EndpointHelpers.BadRequest(stepError);
        if (await db.ControlSequences.AnyAsync(x => x.Name == name && x.Id != (id ?? 0), ct)) return EndpointHelpers.BadRequest("名称已存在");
        var before = existing is null ? null : ControlMapper.SequenceView(existing);
        var sequence = existing ?? db.ControlSequences.Add(new ControlSequence()).Entity;
        if (existing is not null)
        {
            if (existing.Revision != request.Revision) return ApiProblem.Conflict("顺控已被他人修改，请刷新");
            if (await runtime.ControlSequenceRuns.AnyAsync(x => x.SequenceId == existing.Id && x.Status == ControlRunStatus.Running, ct))
                return ApiProblem.Conflict("顺控正在运行，不能修改");
            sequence.Revision++;
        }
        var (_, unitError) = await ProcessUnitRules.LoadBoundAsync(db, request.UnitId, request.AreaId, ct);
        if (unitError is not null) return EndpointHelpers.BadRequest(unitError);
        sequence.Name = name; sequence.AreaId = request.AreaId; sequence.UnitId = request.UnitId is > 0 ? request.UnitId : null;
        sequence.Description = Blank(request.Description); sequence.DualApproval = request.DualApproval;
        sequence.StepsJson = JsonSerializer.Serialize(steps, ControlWorkflowService.Json);
        sequence.UpdatedTs = ScadaTime.NowMs(); sequence.UpdatedBy = http.User.GetUserName();
        var auditAfter = ControlMapper.SequenceView(sequence);
        Audit.Enqueue(db, http, action, "ControlSequence", existing is null ? null : sequence.Id, before, auditAfter,
            lateTargetId: existing is null ? () => sequence.Id : null);
        await db.SaveChangesAsync(ct);
        var after = ControlMapper.SequenceView(sequence);
        return existing is null
            ? Results.Created($"/api/control/sequences/{sequence.Id}", after)
            : Results.Ok(after);
    }

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
