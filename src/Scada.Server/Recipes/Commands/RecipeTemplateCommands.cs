using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Engine.Control;
using Scada.Server.Auth;
using Scada.Server.Endpoints;
using Scada.Server.Recipes.Dtos;
using Scada.Server.Recipes.Mappers;
using Scada.Server.Recipes.Services;
using Scada.Server.Recipes.Validators;

namespace Scada.Server.Recipes.Commands;

public static class RecipeTemplateCommands
{
    public static Task<IResult> CreateAsync(RecipeTemplateRequest request, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        SaveAsync(null, request, http, factory, runtimeFactory, ct);

    public static Task<IResult> UpdateAsync(int id, RecipeTemplateRequest request, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        SaveAsync(id, request, http, factory, runtimeFactory, ct);

    public static async Task<IResult> DeleteAsync(int id, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var template = await db.RecipeTemplates.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (template is null) return Results.NotFound();
        if (!(await http.GetAccessAsync()).Has(Permission.Configure, template.AreaId))
            return await Audit.ForbidAsync(http, $"删除配方模板 {template.Name}", "无该区域的配置权限", "RecipeTemplate", id);
        if (await RecipeStore.BusyAsync(runtime, id, ct)) return ApiProblem.Conflict("该模板的配方正在下发或待复核");
        var count = await db.Recipes.CountAsync(x => x.TemplateId == id, ct);
        db.RecipeTemplates.Remove(template); // 配方与版本级联删除；下发记录保留
        Audit.Enqueue(db, http, $"删除配方模板 {template.Name}（含 {count} 个配方）", "RecipeTemplate", id, RecipeMapper.TemplateView(template), null);
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> SaveAsync(int? id, RecipeTemplateRequest request, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        var access = await http.GetAccessAsync();
        var name = request.Name?.Trim() ?? "";
        if (name.Length is 0 or > 100) return EndpointHelpers.BadRequest("名称须为 1～100 个字符");
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        if (!await db.Areas.AnyAsync(x => x.Id == request.AreaId, ct)) return EndpointHelpers.BadRequest("区域不存在");
        var existing = id is int tid ? await db.RecipeTemplates.SingleOrDefaultAsync(x => x.Id == tid, ct) : null;
        if (id is not null && existing is null) return Results.NotFound();
        var action = existing is null ? $"新建配方模板 {name}" : $"修改配方模板 {existing.Name}";
        if (!access.Has(Permission.Configure, request.AreaId) || existing is not null && !access.Has(Permission.Configure, existing.AreaId))
            return await Audit.ForbidAsync(http, action, "无该区域的配置权限", "RecipeTemplate", id);
        var tags = await db.Tags.AsNoTracking().ToDictionaryAsync(x => x.Id, ct);
        var stagingApplyTagId = request.StagingApplyTagId is > 0 ? request.StagingApplyTagId : null;
        if (RecipeRules.ValidateParameters(request.Parameters, tags, stagingApplyTagId) is string error)
            return EndpointHelpers.BadRequest(error);
        var denied = request.Parameters.FirstOrDefault(p => !access.CanTag(Permission.Configure, p.TagId));
        if (denied is not null)
            return await Audit.ForbidAsync(http, action, $"参数 {denied.Name} 的测点 #{denied.TagId} 不在可配置区域", "RecipeTemplate", id);
        var deniedStaging = request.Parameters.FirstOrDefault(p => p.StagingTagId is int stagingTagId && !access.CanTag(Permission.Configure, stagingTagId));
        if (deniedStaging is not null)
            return await Audit.ForbidAsync(http, action, $"参数 {deniedStaging.Name} 的暂存区测点 #{deniedStaging.StagingTagId} 不在可配置区域", "RecipeTemplate", id);
        if (stagingApplyTagId is int applyTagId && !access.CanTag(Permission.Configure, applyTagId))
            return await Audit.ForbidAsync(http, action, $"整组生效信号测点 #{applyTagId} 不在可配置区域", "RecipeTemplate", id);
        if (await db.RecipeTemplates.AnyAsync(x => x.Name == name && x.Id != (id ?? 0), ct)) return EndpointHelpers.BadRequest("名称已存在");
        var (_, unitError) = await ProcessUnitRules.LoadBoundAsync(db, request.UnitId, request.AreaId, ct);
        if (unitError is not null) return EndpointHelpers.BadRequest(unitError);
        var before = existing is null ? null : RecipeMapper.TemplateView(existing);
        if (existing is not null)
        {
            if (existing.Revision != request.Revision) return ApiProblem.Conflict("模板已被他人修改，请刷新");
            if (await RecipeStore.BusyAsync(runtime, existing.Id, ct))
                return ApiProblem.Conflict("该模板的配方正在下发或待复核，不能修改");
            existing.Revision++;
        }
        var template = existing ?? db.RecipeTemplates.Add(new RecipeTemplate()).Entity;
        template.Name = name; template.AreaId = request.AreaId;
        template.UnitId = request.UnitId is > 0 ? request.UnitId : null;
        template.Description = Blank(request.Description); template.DualApproval = request.DualApproval;
        template.StagingApplyTagId = stagingApplyTagId;
        template.ParametersJson = JsonSerializer.Serialize(request.Parameters, RecipeService.Json);
        template.UpdatedTs = ScadaTime.NowMs(); template.UpdatedBy = http.User.GetUserName();
        var auditAfter = RecipeMapper.TemplateView(template);
        Audit.Enqueue(db, http, action, "RecipeTemplate", existing is null ? null : template.Id, before, auditAfter,
            lateTargetId: existing is null ? () => template.Id : null);
        await db.SaveChangesAsync(ct);
        var after = RecipeMapper.TemplateView(template);
        return existing is null
            ? Results.Created($"/api/recipes/templates/{template.Id}", after)
            : Results.Ok(after);
    }

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
