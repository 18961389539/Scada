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

public static class RecipeCommands
{
    public static Task<IResult> CreateAsync(RecipeRequest request, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        SaveRecipeAsync(null, request, "manual", http, factory, runtimeFactory, ct);

    public static Task<IResult> UpdateAsync(int id, RecipeRequest request, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        SaveRecipeAsync(id, request, "manual", http, factory, runtimeFactory, ct);

    public static async Task<IResult> DeleteAsync(int id, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var (template, recipe) = await RecipeStore.FindAsync(db, id, ct, track: true);
        if (recipe is null) return Results.NotFound();
        if (!(await http.GetAccessAsync()).Has(Permission.Configure, template!.AreaId))
            return await Audit.ForbidAsync(http, $"删除配方 {recipe.Name}", "无该区域的配置权限", "Recipe", id);
        if (await runtime.RecipeDownloads.AnyAsync(x => x.RecipeId == id &&
                (x.Status == RecipeDownloadStatus.Running || x.Status == RecipeDownloadStatus.Pending), ct))
            return ApiProblem.Conflict("配方正在下发或待复核");
        db.Recipes.Remove(recipe);
        Audit.Enqueue(db, http, $"删除配方 {template.Name}/{recipe.Name}", "Recipe", id, new { recipe.Name, recipe.CurrentVersion }, null);
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    public static async Task<IResult> PublishAsync(int id, int version, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var (template, recipe) = await RecipeStore.FindAsync(db, id, ct, track: true);
        if (recipe is null) return Results.NotFound();
        var access = await http.GetAccessAsync();
        if (!access.Has(Permission.Configure, template!.AreaId))
            return await Audit.ForbidAsync(http, $"发布配方 {recipe.Name} v{version}", "无该区域的配置权限", "Recipe", id);
        var row = await db.RecipeVersions.SingleOrDefaultAsync(x => x.RecipeId == id && x.Version == version, ct);
        if (row is null) return Results.NotFound();
        if (row.Status != RecipeVersionStatus.Draft) return ApiProblem.Conflict("仅草稿版本可发布");
        var parameters = RecipeService.Parameters(row, template);
        var tags = await db.Tags.AsNoTracking().ToDictionaryAsync(x => x.Id, ct);
        if (RecipeRules.ValidateParameters(parameters, tags, row.StagingApplyTagId) is string parameterError)
            return EndpointHelpers.BadRequest("发布失败：" + parameterError);
        var errors = RecipeService.Validate(parameters, RecipeService.Values(row), tags);
        if (errors.Count > 0) return EndpointHelpers.BadRequest("发布失败：" + string.Join("；", errors.Take(10)));
        var now = ScadaTime.NowMs(); var user = http.User.GetUserName();
        if (recipe.PublishedVersion is int previous && previous != version)
        {
            var old = await db.RecipeVersions.SingleOrDefaultAsync(x => x.RecipeId == id && x.Version == previous, ct);
            if (old is not null) { old.Status = RecipeVersionStatus.Retired; old.RetiredTs = now; old.RetiredBy = user; }
        }
        row.Status = RecipeVersionStatus.Published; row.PublishedTs = now; row.PublishedBy = user;
        recipe.PublishedVersion = row.Version; recipe.UpdatedTs = now; recipe.UpdatedBy = user;
        Audit.Enqueue(db, http, $"发布配方 {template.Name}/{recipe.Name} v{version}", "Recipe", id, null,
            new { version, publishedVersion = recipe.PublishedVersion, parameters });
        await db.SaveChangesAsync(ct);
        return Results.Ok(RecipeMapper.RecipeView(recipe, template, row));
    }

    public static async Task<IResult> RetireAsync(int id, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var (template, recipe) = await RecipeStore.FindAsync(db, id, ct, track: true);
        if (recipe is null) return Results.NotFound();
        var access = await http.GetAccessAsync();
        if (!access.Has(Permission.Configure, template!.AreaId))
            return await Audit.ForbidAsync(http, $"停用配方 {recipe.Name}", "无该区域的配置权限", "Recipe", id);
        if (recipe.PublishedVersion is not int published) return ApiProblem.Conflict("配方没有已发布版本");
        if (await runtime.RecipeDownloads.AnyAsync(x => x.RecipeId == id &&
                (x.Status == RecipeDownloadStatus.Running || x.Status == RecipeDownloadStatus.Pending), ct))
            return ApiProblem.Conflict("配方正在下发或待复核，不能停用");
        if (await runtime.ProductionBatches.AnyAsync(x => x.RecipeId == id &&
                (x.Status == ProductionBatchStatus.Starting || x.Status == ProductionBatchStatus.Running), ct))
            return ApiProblem.Conflict("配方有进行中的批次，不能停用");
        var now = ScadaTime.NowMs(); var user = http.User.GetUserName();
        var row = await db.RecipeVersions.SingleOrDefaultAsync(x => x.RecipeId == id && x.Version == published, ct);
        if (row is not null) { row.Status = RecipeVersionStatus.Retired; row.RetiredTs = now; row.RetiredBy = user; }
        recipe.PublishedVersion = null; recipe.UpdatedTs = now; recipe.UpdatedBy = user;
        Audit.Enqueue(db, http, $"停用配方 {template.Name}/{recipe.Name} v{published}", "Recipe", id, null, new { retiredVersion = published });
        await db.SaveChangesAsync(ct);
        var current = await db.RecipeVersions.AsNoTracking().SingleOrDefaultAsync(x => x.RecipeId == id && x.Version == recipe.CurrentVersion, ct);
        return Results.Ok(RecipeMapper.RecipeView(recipe, template, current));
    }

    public static async Task<IResult> RestoreAsync(int id, int version, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var (template, recipe) = await RecipeStore.FindAsync(db, id, ct, track: true);
        if (recipe is null) return Results.NotFound();
        var access = await http.GetAccessAsync();
        if (!access.Has(Permission.Configure, template!.AreaId))
            return await Audit.ForbidAsync(http, $"恢复配方 {recipe.Name} v{version}", "无该区域的配置权限", "Recipe", id);
        var source = await db.RecipeVersions.AsNoTracking().SingleOrDefaultAsync(x => x.RecipeId == id && x.Version == version, ct);
        if (source is null) return Results.NotFound();
        var parameters = RecipeService.Parameters(source, template);
        var tags = await db.Tags.AsNoTracking().ToDictionaryAsync(x => x.Id, ct);
        if (RecipeRules.ValidateParameters(parameters, tags, source.StagingApplyTagId) is string parameterError)
            return EndpointHelpers.BadRequest("恢复失败：" + parameterError);
        var errors = RecipeService.Validate(parameters, RecipeService.Values(source), tags);
        if (errors.Count > 0) return EndpointHelpers.BadRequest("恢复失败：" + string.Join("；", errors.Take(10)));
        var now = ScadaTime.NowMs(); var user = http.User.GetUserName();
        recipe.CurrentVersion++; recipe.UpdatedTs = now; recipe.UpdatedBy = user;
        var draft = new RecipeVersion
        {
            RecipeId = id, Version = recipe.CurrentVersion, ValuesJson = source.ValuesJson,
            ParametersJson = JsonSerializer.Serialize(parameters, RecipeService.Json), StagingApplyTagId = source.StagingApplyTagId, TemplateRevision = source.TemplateRevision,
            Status = RecipeVersionStatus.Draft, Source = "restore", Note = $"恢复自 v{source.Version}",
            CreatedTs = now, CreatedBy = user
        };
        db.RecipeVersions.Add(draft);
        Audit.Enqueue(db, http, $"恢复配方 {template.Name}/{recipe.Name} v{source.Version} 为草稿 v{draft.Version}", "Recipe", id, null,
            new { sourceVersion = source.Version, draftVersion = draft.Version });
        await db.SaveChangesAsync(ct);
        return Results.Ok(RecipeMapper.RecipeView(recipe, template, draft));
    }

    public static async Task<IResult> UploadAsync(RecipeUploadRequest request, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        RecipeService recipes, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var template = await db.RecipeTemplates.AsNoTracking().SingleOrDefaultAsync(x => x.Id == request.TemplateId, ct);
        if (template is null) return Results.NotFound();
        var access = await http.GetAccessAsync();
        if (!access.Has(Permission.Configure, template.AreaId))
            return await Audit.ForbidAsync(http, $"上载配方：{template.Name}", "无该区域的配置权限", "RecipeTemplate", template.Id);
        var missingView = RecipeService.Parameters(template).FirstOrDefault(p => !access.CanTag(Permission.View, p.TagId));
        if (missingView is not null)
            return await Audit.ForbidAsync(http, $"上载配方：{template.Name}", $"无参数 {missingView.Name} 测点的查看权限", "RecipeTemplate", template.Id);
        var values = recipes.ReadLive(template, out var missing, out var simulated);
        if (missing.Count > 0)
            return EndpointHelpers.BadRequest($"以下参数没有有效的实时值，无法上载：{string.Join("、", missing)}");
        if (simulated.Count > 0 && !request.ConfirmSimulated)
        {
            var names = string.Join("、", simulated);
            return ApiProblem.BadRequest($"以下参数当前为仿真值，无法作为正式配方上载：{names}", code: "recipe.simulated", extra: [("parameters", simulated)]);
        }
        var note = request.Note ?? "从现场上载";
        if (simulated.Count > 0)
            note = $"{note}（已确认含仿真参数：{string.Join("、", simulated)}）";
        var name = request.Name;
        if (request.RecipeId is int rid)
        {
            var existing = await db.Recipes.AsNoTracking().SingleOrDefaultAsync(x => x.Id == rid && x.TemplateId == template.Id, ct);
            if (existing is null) return Results.NotFound();
            return await SaveRecipeAsync(rid, new RecipeRequest(template.Id, existing.Name, existing.Description, values, note, existing.CurrentVersion),
                "upload", http, factory, runtimeFactory, ct, skipRange: true);
        }
        return await SaveRecipeAsync(null, new RecipeRequest(template.Id, name ?? "", null, values, note),
            "upload", http, factory, runtimeFactory, ct, skipRange: true);
    }

    // 保存配方：新建为 v1；修改生成新版本（旧版本不可变），Version 须等于当前版本（乐观并发）。
    private static async Task<IResult> SaveRecipeAsync(int? id, RecipeRequest request, string source, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        CancellationToken ct, bool skipRange = false)
    {
        var access = await http.GetAccessAsync();
        var name = request.Name?.Trim() ?? "";
        if (name.Length is 0 or > 100) return EndpointHelpers.BadRequest("配方名称须为 1～100 个字符");
        if (request.Note?.Trim().Length > 200) return EndpointHelpers.BadRequest("版本说明最多 200 字");
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var template = await db.RecipeTemplates.AsNoTracking().SingleOrDefaultAsync(x => x.Id == request.TemplateId, ct);
        if (template is null) return EndpointHelpers.BadRequest("配方模板不存在");
        var existing = id is int rid ? await db.Recipes.SingleOrDefaultAsync(x => x.Id == rid, ct) : null;
        if (id is not null && (existing is null || existing.TemplateId != template.Id)) return Results.NotFound();
        var action = source == "upload" ? $"上载配方 {template.Name}/{name}"
            : existing is null ? $"新建配方 {template.Name}/{name}"
            : $"修改配方 {template.Name}/{existing.Name}";
        if (!access.Has(Permission.Configure, template.AreaId))
            return await Audit.ForbidAsync(http, action, "无该区域的配置权限", "Recipe", id);
        var parameters = RecipeService.Parameters(template);
        var tags = await db.Tags.AsNoTracking().ToDictionaryAsync(x => x.Id, ct);
        var values = request.Values ?? [];
        var errors = RecipeService.Validate(parameters, values, tags);
        // 上载如实记录现场值：超出模板上下限只提示（下发时仍会被拦截），不阻止保存。
        var warnings = skipRange ? errors.Where(x => x.Contains("超出范围")).ToList() : [];
        errors = errors.Except(warnings).ToList();
        if (errors.Count > 0) return EndpointHelpers.BadRequest(string.Join("；", errors.Take(10)));
        if (await db.Recipes.AnyAsync(x => x.TemplateId == template.Id && x.Name == name && x.Id != (id ?? 0), ct))
            return EndpointHelpers.BadRequest("该模板下已有同名配方");
        var ordered = parameters.Select(p => new RecipeValue { Key = p.Key, Value = values.First(v => v.Key == p.Key).Value }).ToList();
        object? before = null;
        if (existing is not null)
        {
            if (existing.CurrentVersion != request.Version) return ApiProblem.Conflict("配方已被他人修改，请刷新");
            var prev = await db.RecipeVersions.AsNoTracking()
                .SingleAsync(x => x.RecipeId == existing.Id && x.Version == existing.CurrentVersion, ct);
            before = new
            {
                existing.Name, existing.Description, version = prev.Version,
                values = RecipeService.Values(prev).ToDictionary(x => x.Key, x => x.Value)
            };
        }
        var recipe = existing ?? db.Recipes.Add(new Recipe { TemplateId = template.Id, CurrentVersion = 0 }).Entity;
        recipe.Name = name; recipe.Description = Blank(request.Description);
        recipe.CurrentVersion++; recipe.UpdatedTs = ScadaTime.NowMs(); recipe.UpdatedBy = http.User.GetUserName();
        await db.SaveChangesAsync(ct);
        var version = new RecipeVersion
        {
            RecipeId = recipe.Id, Version = recipe.CurrentVersion, ValuesJson = JsonSerializer.Serialize(ordered, RecipeService.Json),
            ParametersJson = JsonSerializer.Serialize(parameters, RecipeService.Json), StagingApplyTagId = template.StagingApplyTagId, TemplateRevision = template.Revision,
            Status = RecipeVersionStatus.Draft, Note = Blank(request.Note), Source = source,
            CreatedTs = ScadaTime.NowMs(), CreatedBy = http.User.GetUserName()
        };
        db.RecipeVersions.Add(version);
        Audit.Enqueue(db, http, action + $" → v{version.Version}", "Recipe", recipe.Id, before,
            new { recipe.Name, recipe.Description, version = version.Version, values = ordered.ToDictionary(x => x.Key, x => x.Value) });
        // 版本与审计同一次保存：审计进入配置库发件箱，运行库写失败不再影响配方保存。
        await db.SaveChangesAsync(ct);
        var view = new { recipe = RecipeMapper.RecipeView(recipe, template, version), warnings };
        return existing is null
            ? Results.Created($"/api/recipes/{recipe.Id}", view)
            : Results.Ok(view);
    }

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
