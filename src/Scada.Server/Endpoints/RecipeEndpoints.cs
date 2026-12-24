using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Engine.Control;
using Scada.Server.Auth;
using Scada.Server.Services;

namespace Scada.Server.Endpoints;

public sealed record RecipeTemplateRequest(string Name, int AreaId, string? Description, bool DualApproval, List<RecipeParameter> Parameters, long Revision = 0, int? UnitId = null, int? StagingApplyTagId = null);
public sealed record RecipeRequest(int TemplateId, string Name, string? Description, List<RecipeValue> Values, string? Note, int Version = 0);
public sealed record RecipeUploadRequest(int TemplateId, int? RecipeId, string? Name, string? Note, bool ConfirmSimulated = false);
public sealed record RecipeDownloadRequest(int Version, bool Confirmed, string? Challenge = null);
public sealed record RecipeVerifyRequest(RecipeVerifyResult Result, string? Note);

// 配方管理：模板（参数绑定测点）、配方与不可变版本、比较、上载、经现场控制闭环下发。按模板所在区域授权，写差分审计。
public static class RecipeEndpoints
{
    public const int MaxParameters = 200;
    private static readonly Regex KeyPattern = new("^[A-Za-z][A-Za-z0-9_]{0,39}$", RegexOptions.Compiled);

    public static void MapRecipeEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/recipes").RequireAuthorization().AddEndpointFilter<AuditFailuresFilter>();

        // ---- 模板 ----
        group.MapGet("/templates", async (HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            await using var db = await factory.CreateDbContextAsync(ct);
            return Results.Ok((await db.RecipeTemplates.AsNoTracking().OrderBy(x => x.Name).ToListAsync(ct)).Where(x => access.Has(Permission.View, x.AreaId)).Select(View));
        });
        group.MapPost("/templates", (RecipeTemplateRequest r, HttpContext http, IDbContextFactory<ConfigDbContext> f, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) => SaveTemplateAsync(null, r, http, f, runtimeFactory, ct)).MarkConfigurationWrite();
        group.MapPut("/templates/{id:int}", (int id, RecipeTemplateRequest r, HttpContext http, IDbContextFactory<ConfigDbContext> f, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) => SaveTemplateAsync(id, r, http, f, runtimeFactory, ct)).MarkConfigurationWrite();
        group.MapDelete("/templates/{id:int}", async (int id, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var template = await db.RecipeTemplates.SingleOrDefaultAsync(x => x.Id == id, ct);
            if (template is null) return Results.NotFound();
            if (!(await http.GetAccessAsync()).Has(Permission.Configure, template.AreaId)) return await Audit.ForbidAsync(http, $"删除配方模板 {template.Name}", "无该区域的配置权限", "RecipeTemplate", id);
            if (await Busy(runtime, id, ct)) return ApiProblem.Conflict("该模板的配方正在下发或待复核");
            var count = await db.Recipes.CountAsync(x => x.TemplateId == id, ct);
            db.RecipeTemplates.Remove(template); // 配方与版本级联删除；下发记录保留
            Audit.Enqueue(db, http, $"删除配方模板 {template.Name}（含 {count} 个配方）", "RecipeTemplate", id, View(template), null);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).MarkConfigurationWrite().Produces(StatusCodes.Status200OK, contentType: "application/json");

        // ---- 配方 ----
        group.MapGet("/", async (int? templateId, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            await using var db = await factory.CreateDbContextAsync(ct);
            var templates = (await db.RecipeTemplates.AsNoTracking().ToListAsync(ct)).Where(x => access.Has(Permission.View, x.AreaId)).ToDictionary(x => x.Id);
            var query = db.Recipes.AsNoTracking();
            if (templateId is int t) query = query.Where(x => x.TemplateId == t);
            var recipes = (await query.OrderBy(x => x.Name).ToListAsync(ct)).Where(x => templates.ContainsKey(x.TemplateId)).ToList();
            var ids = recipes.Select(x => x.Id).ToList();
            var versions = await db.RecipeVersions.AsNoTracking().Where(x => ids.Contains(x.RecipeId)).ToListAsync(ct);
            return Results.Ok(recipes.Select(x => RecipeView(x, templates[x.TemplateId], versions.SingleOrDefault(v => v.RecipeId == x.Id && v.Version == x.CurrentVersion))));
        });
        group.MapGet("/{id:int}", async (int id, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var (template, recipe) = await FindAsync(db, id, ct);
            if (recipe is null || !(await http.GetAccessAsync()).Has(Permission.View, template!.AreaId)) return Results.NotFound();
            var version = await db.RecipeVersions.AsNoTracking().SingleOrDefaultAsync(x => x.RecipeId == id && x.Version == recipe.CurrentVersion, ct);
            return Results.Ok(RecipeView(recipe, template, version));
        });
        group.MapPost("/", (RecipeRequest r, HttpContext http, IDbContextFactory<ConfigDbContext> f, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) => SaveRecipeAsync(null, r, "manual", http, f, runtimeFactory, ct)).MarkConfigurationWrite();
        group.MapPut("/{id:int}", (int id, RecipeRequest r, HttpContext http, IDbContextFactory<ConfigDbContext> f, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) => SaveRecipeAsync(id, r, "manual", http, f, runtimeFactory, ct)).MarkConfigurationWrite();
        group.MapDelete("/{id:int}", async (int id, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var (template, recipe) = await FindAsync(db, id, ct, track: true);
            if (recipe is null) return Results.NotFound();
            if (!(await http.GetAccessAsync()).Has(Permission.Configure, template!.AreaId)) return await Audit.ForbidAsync(http, $"删除配方 {recipe.Name}", "无该区域的配置权限", "Recipe", id);
            if (await runtime.RecipeDownloads.AnyAsync(x => x.RecipeId == id && (x.Status == RecipeDownloadStatus.Running || x.Status == RecipeDownloadStatus.Pending), ct))
                return ApiProblem.Conflict("配方正在下发或待复核");
            db.Recipes.Remove(recipe);
            Audit.Enqueue(db, http, $"删除配方 {template.Name}/{recipe.Name}", "Recipe", id, new { recipe.Name, recipe.CurrentVersion }, null);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).MarkConfigurationWrite().Produces(StatusCodes.Status200OK, contentType: "application/json");
        group.MapGet("/{id:int}/versions", async (int id, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var (template, recipe) = await FindAsync(db, id, ct);
            if (recipe is null || !(await http.GetAccessAsync()).Has(Permission.View, template!.AreaId)) return Results.NotFound();
            var versions = await db.RecipeVersions.AsNoTracking().Where(x => x.RecipeId == id).OrderByDescending(x => x.Version).ToListAsync(ct);
            var batchCounts = await runtime.ProductionBatches.AsNoTracking().Where(x => x.RecipeId == id)
                .GroupBy(x => x.RecipeVersion).ToDictionaryAsync(group => group.Key, group => group.Count(), ct);
            return Results.Ok(versions.Select(x => VersionView(x, template!, batchCounts.GetValueOrDefault(x.Version))));
        });

        // 发布：冻结当前草稿的模板参数快照，旧发布版本自动停用。
        group.MapPost("/{id:int}/versions/{version:int}/publish", async (int id, int version, HttpContext http, IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var (template, recipe) = await FindAsync(db, id, ct, track: true);
            if (recipe is null) return Results.NotFound();
            var access = await http.GetAccessAsync();
            if (!access.Has(Permission.Configure, template!.AreaId))
                return await Audit.ForbidAsync(http, $"发布配方 {recipe.Name} v{version}", "无该区域的配置权限", "Recipe", id);
            var row = await db.RecipeVersions.SingleOrDefaultAsync(x => x.RecipeId == id && x.Version == version, ct);
            if (row is null) return Results.NotFound();
            if (row.Status != RecipeVersionStatus.Draft) return ApiProblem.Conflict("仅草稿版本可发布");
            var parameters = RecipeService.Parameters(row, template);
            var tags = await db.Tags.AsNoTracking().ToDictionaryAsync(x => x.Id, ct);
            if (ValidateParameters(parameters, tags, row.StagingApplyTagId) is string parameterError) return EndpointHelpers.BadRequest("发布失败：" + parameterError);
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
            return Results.Ok(RecipeView(recipe, template, row));
        }).MarkConfigurationWrite().Produces<Dictionary<string, object?>>();

        // 停用：有在途下发或批次时拒绝，避免把正在投产的版本抽走。
        group.MapPost("/{id:int}/retire", async (int id, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var (template, recipe) = await FindAsync(db, id, ct, track: true);
            if (recipe is null) return Results.NotFound();
            var access = await http.GetAccessAsync();
            if (!access.Has(Permission.Configure, template!.AreaId))
                return await Audit.ForbidAsync(http, $"停用配方 {recipe.Name}", "无该区域的配置权限", "Recipe", id);
            if (recipe.PublishedVersion is not int published) return ApiProblem.Conflict("配方没有已发布版本");
            if (await runtime.RecipeDownloads.AnyAsync(x => x.RecipeId == id && (x.Status == RecipeDownloadStatus.Running || x.Status == RecipeDownloadStatus.Pending), ct))
                return ApiProblem.Conflict("配方正在下发或待复核，不能停用");
            if (await runtime.ProductionBatches.AnyAsync(x => x.RecipeId == id && (x.Status == ProductionBatchStatus.Starting || x.Status == ProductionBatchStatus.Running), ct))
                return ApiProblem.Conflict("配方有进行中的批次，不能停用");
            var now = ScadaTime.NowMs(); var user = http.User.GetUserName();
            var row = await db.RecipeVersions.SingleOrDefaultAsync(x => x.RecipeId == id && x.Version == published, ct);
            if (row is not null) { row.Status = RecipeVersionStatus.Retired; row.RetiredTs = now; row.RetiredBy = user; }
            recipe.PublishedVersion = null; recipe.UpdatedTs = now; recipe.UpdatedBy = user;
            Audit.Enqueue(db, http, $"停用配方 {template.Name}/{recipe.Name} v{published}", "Recipe", id, null, new { retiredVersion = published });
            await db.SaveChangesAsync(ct);
            var current = await db.RecipeVersions.AsNoTracking().SingleOrDefaultAsync(x => x.RecipeId == id && x.Version == recipe.CurrentVersion, ct);
            return Results.Ok(RecipeView(recipe, template, current));
        }).MarkConfigurationWrite().Produces<Dictionary<string, object?>>();

        // 恢复：复制旧版本（含当时的参数快照）为草稿，必须重新发布后才可投产。
        group.MapPost("/{id:int}/versions/{version:int}/restore", async (int id, int version, HttpContext http, IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var (template, recipe) = await FindAsync(db, id, ct, track: true);
            if (recipe is null) return Results.NotFound();
            var access = await http.GetAccessAsync();
            if (!access.Has(Permission.Configure, template!.AreaId))
                return await Audit.ForbidAsync(http, $"恢复配方 {recipe.Name} v{version}", "无该区域的配置权限", "Recipe", id);
            var source = await db.RecipeVersions.AsNoTracking().SingleOrDefaultAsync(x => x.RecipeId == id && x.Version == version, ct);
            if (source is null) return Results.NotFound();
            var parameters = RecipeService.Parameters(source, template);
            var tags = await db.Tags.AsNoTracking().ToDictionaryAsync(x => x.Id, ct);
            if (ValidateParameters(parameters, tags, source.StagingApplyTagId) is string parameterError) return EndpointHelpers.BadRequest("恢复失败：" + parameterError);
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
            return Results.Ok(RecipeView(recipe, template, draft));
        }).MarkConfigurationWrite().Produces<Dictionary<string, object?>>();

        // 比较：两个配方（或同一配方的两个版本），右侧可以是现场实时值（right=live）。
        group.MapGet("/compare", async (int left, int? leftVersion, string right, int? rightVersion, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, IRealtimeCache cache, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            await using var db = await factory.CreateDbContextAsync(ct);
            async Task<(RecipeTemplate T, Recipe R, RecipeVersion V)?> Side(int id, int? version)
            {
                try { var (t, r, v) = await RecipeService.LoadAsync(db, id, version ?? 0, ct); return access.Has(Permission.View, t.AreaId) ? (t, r, v) : null; }
                catch (ControlWorkflowException) { return null; }
            }
            var a = await Side(left, leftVersion);
            if (a is null) return Results.NotFound();
            var aValues = RecipeService.Values(a.Value.V).ToDictionary(x => x.Key, x => x.Value);
            Dictionary<string, double?> bValues; string bLabel; List<RecipeParameter> bParams;
            if (right == "live")
            {
                bParams = RecipeService.Parameters(a.Value.V, a.Value.T); bLabel = "现场实时值";
                bValues = bParams.ToDictionary(p => p.Key, p => cache.Get(p.TagId) is { Quality: TagQuality.Good } v ? v.Value : (double?)null);
            }
            else
            {
                if (!int.TryParse(right, out var rid) || await Side(rid, rightVersion) is not { } b) return Results.NotFound();
                bParams = RecipeService.Parameters(b.V, b.T); bLabel = $"{b.R.Name} v{b.V.Version}";
                bValues = RecipeService.Values(b.V).ToDictionary(x => x.Key, x => (double?)x.Value);
            }
            var aParams = RecipeService.Parameters(a.Value.V, a.Value.T);
            var keys = aParams.Select(x => x.Key).Concat(bParams.Select(x => x.Key)).Distinct().ToList();
            var rows = keys.Select(k =>
            {
                var leftParam = aParams.FirstOrDefault(x => x.Key == k);
                var rightParam = bParams.FirstOrDefault(x => x.Key == k);
                var p = leftParam ?? rightParam!;
                double? l = aValues.TryGetValue(k, out var lv) ? lv : null; var r = bValues.GetValueOrDefault(k);
                var different = l is null || r is null || Math.Abs(l.Value - r.Value) > 1e-9
                    || leftParam?.Unit != rightParam?.Unit || leftParam?.TagId != rightParam?.TagId;
                return new
                {
                    key = k, name = p.Name, unit = p.Unit, tagId = p.TagId,
                    leftUnit = leftParam?.Unit, rightUnit = rightParam?.Unit,
                    leftTagId = leftParam?.TagId, rightTagId = rightParam?.TagId,
                    left = l, right = r, different
                };
            }).ToList();
            return Results.Ok(new { leftLabel = $"{a.Value.R.Name} v{a.Value.V.Version}", rightLabel = bLabel, rows, differences = rows.Count(x => x.different) });
        });

        // 上载：参数测点的当前值保存为新配方或已有配方的新版本。
        group.MapPost("/upload", async (RecipeUploadRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, RecipeService recipes, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var template = await db.RecipeTemplates.AsNoTracking().SingleOrDefaultAsync(x => x.Id == request.TemplateId, ct);
            if (template is null) return Results.NotFound();
            var access = await http.GetAccessAsync();
            if (!access.Has(Permission.Configure, template.AreaId)) return await Audit.ForbidAsync(http, $"上载配方：{template.Name}", "无该区域的配置权限", "RecipeTemplate", template.Id);
            var missingView = RecipeService.Parameters(template).FirstOrDefault(p => !access.CanTag(Permission.View, p.TagId));
            if (missingView is not null) return await Audit.ForbidAsync(http, $"上载配方：{template.Name}", $"无参数 {missingView.Name} 测点的查看权限", "RecipeTemplate", template.Id);
            var values = recipes.ReadLive(template, out var missing, out var simulated);
            if (missing.Count > 0) return EndpointHelpers.BadRequest($"以下参数没有有效的实时值，无法上载：{string.Join("、", missing)}");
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
                return await SaveRecipeAsync(rid, new RecipeRequest(template.Id, existing.Name, existing.Description, values, note, existing.CurrentVersion), "upload", http, factory, runtimeFactory, ct, skipRange: true);
            }
            return await SaveRecipeAsync(null, new RecipeRequest(template.Id, name ?? "", null, values, note), "upload", http, factory, runtimeFactory, ct, skipRange: true);
        }).RequireControlSession();

        // ---- 下发 ----
        group.MapPost("/{id:int}/check", async (int id, RecipeDownloadRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, RecipeService recipes, BatchConfirmationStore confirmations, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            try
            {
                var (template, recipe, version) = await RecipeService.LoadAsync(db, id, request.Version, ct, requirePublished: true);
                if (await CanDownloadAsync(http, template, version) is string denied) return await Audit.ForbidAsync(http, $"预检查配方 {recipe.Name}", denied, "Recipe", id);
                var check = await recipes.CheckAsync(template, recipe, version, ControlEndpoints.Actor(http), ct);
                var grant = confirmations.Grant(ControlEndpoints.Actor(http).UserId, "recipe", id, RecipeFingerprint(template, recipe, version), RecipeService.Observation(check));
                return Results.Ok(new { check.RecipeId, check.Version, check.DualApproval, ok = check.Ok, refusals = check.Refusals.ToList(), check.Parameters, check.LastDownload, staging = check.Staging, stagingApplyTagId = check.StagingApplyTagId, stagingApplyTagName = check.StagingApplyTagName, stagingApplyRefusals = check.StagingApplyRefusals ?? [], confirmationChallenge = grant.Challenge, confirmationExpiresTs = grant.ExpiresTs });
            }
            catch (ControlWorkflowException ex) { return ApiProblem.FromStatus(ex.Status, ex.Message, code: ex.Code); }
        }).RequireAuthorization(AccessPolicies.Control).MarkReadOnlyQuery();
        group.MapPost("/{id:int}/download", async (int id, RecipeDownloadRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, RecipeService recipes, BatchConfirmationStore confirmations, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            try
            {
                var (template, recipe, version) = await RecipeService.LoadAsync(db, id, request.Version, ct, requirePublished: true);
                if (await CanDownloadAsync(http, template, version) is string denied) return await Audit.ForbidAsync(http, $"下发配方 {recipe.Name}", denied, "Recipe", id);
                if (!request.Confirmed) return EndpointHelpers.BadRequest("下发配方前须确认");
                var consumed = confirmations.Consume(ControlEndpoints.Actor(http).UserId, "recipe", id, RecipeFingerprint(template, recipe, version), request.Challenge);
                if (!consumed.Ok)
                    return EndpointHelpers.BadRequest("下发配方前须先调用检查接口并在确认框中确认");
                var download = await recipes.RequestAsync(id, version.Version, ControlEndpoints.Actor(http), ct, consumed.Observation);
                return Results.Ok(DownloadView(download));
            }
            catch (ControlWorkflowException ex) { return ApiProblem.FromStatus(ex.Status, ex.Message, code: ex.Code); }
        }).RequireAuthorization(AccessPolicies.Control).RequireControlSession();
        group.MapGet("/downloads", async (int? recipeId, int? before, bool? attentionOnly, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var query = runtime.RecipeDownloads.AsNoTracking();
            if (recipeId is int r) query = query.Where(x => x.RecipeId == r);
            if (access.AreasWith(Permission.View) is { } areas) { var allowed = areas.ToArray(); query = query.Where(x => allowed.Contains(x.AreaId)); }
            if (attentionOnly == true)
                query = query.Where(x => x.VerifyResolvedTs == null && (x.Status == RecipeDownloadStatus.PartiallyApplied
                    || (x.Status == RecipeDownloadStatus.Failed || x.Status == RecipeDownloadStatus.Aborted) && x.Written > 0));
            if (before is int cursor) query = query.Where(x => x.Id < cursor);
            var rows = await query.OrderByDescending(x => x.Id).Take(201).ToListAsync(ct);
            var more = rows.Count > 200;
            if (more) rows.RemoveAt(rows.Count - 1);
            EndpointHelpers.MarkPage(http, more, rows.Count > 0 ? rows[^1].Id : null);
            return Results.Ok(rows.Select(x => DownloadView(x)));
        });
        group.MapGet("/downloads/{id:int}", async (int id, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var d = await runtime.RecipeDownloads.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
            if (d is null || !(await http.GetAccessAsync()).Has(Permission.View, d.AreaId)) return Results.NotFound();
            var history = await runtime.RecipeDownloadVerifications.AsNoTracking()
                .Where(x => x.RecipeDownloadId == id).OrderByDescending(x => x.Id).Take(50).ToListAsync(ct);
            return Results.Ok(DownloadView(d, history));
        }).Produces<Dictionary<string, object?>>();
        // 核对只追加记录，不覆盖历史；未解决/待核实保持问题开启，下一班可继续追加。只有“现场一致/已按现场处理”才关闭问题。
        group.MapPost("/downloads/{id:int}/verify", async (int id, RecipeVerifyRequest request, HttpContext http, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var d = await runtime.RecipeDownloads.SingleOrDefaultAsync(x => x.Id == id, ct);
            if (d is null) return Results.NotFound();
            var access = await http.GetAccessAsync();
            if (!access.Has(Permission.Control, d.AreaId))
                return await Audit.ForbidAsync(http, $"核对配方下发 #{id}", "无该区域的控制权限", "RecipeDownload", id);
            if (d.VerifyResolvedTs is not null) return ApiProblem.Conflict("该下发记录的问题已关闭");
            var results = RecipeService.Results(d);
            var partiallyWritten = d.Status is RecipeDownloadStatus.Failed or RecipeDownloadStatus.Aborted && d.Written > 0;
            if (d.Status != RecipeDownloadStatus.PartiallyApplied && !partiallyWritten && !results.Any(x => x.Status is "unknown" or "staged"))
                return ApiProblem.Conflict("仅部分下发或结果未知的记录需要人工核对");
            if (request.Result is not (RecipeVerifyResult.Matched or RecipeVerifyResult.Adjusted or RecipeVerifyResult.Unresolved or RecipeVerifyResult.Pending))
                return EndpointHelpers.BadRequest("请选择核对结果");
            var note = request.Note?.Trim();
            if (note?.Length > 500) return EndpointHelpers.BadRequest("核对说明最多 500 字");
            // 没有可靠回读（unknown/failed 或 done 但缺回读）时，不允许不写依据就默认“现场一致”。
            var hasUnreliableReadBack = (d.StagingApplyTagId is not null && d.StagingApplyStatus is "failed" or "unknown")
                || results.Any(x => x.ReadBack is null && x.Status is "unknown" or "failed" or "done" or "staged");
            if (request.Result is not RecipeVerifyResult.Matched && string.IsNullOrEmpty(note))
                return EndpointHelpers.BadRequest("请填写现场处理说明或核对依据");
            if (request.Result is RecipeVerifyResult.Matched && hasUnreliableReadBack && string.IsNullOrEmpty(note))
                return EndpointHelpers.BadRequest("存在没有可靠回读的参数，记录“现场一致”时必须填写核对依据");
            var now = ScadaTime.NowMs();
            var user = http.User.GetUserName();
            var userId = ControlEndpoints.Actor(http).UserId;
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
                Result = $"{VerifyLabel(request.Result)}：{(string.IsNullOrEmpty(note) ? "现场与目标一致" : note)}",
                TargetType = "RecipeDownload", TargetId = id.ToString(CultureInfo.InvariantCulture)
            });
            await runtime.SaveChangesAsync(ct);
            var history = await runtime.RecipeDownloadVerifications.AsNoTracking()
                .Where(x => x.RecipeDownloadId == id).OrderByDescending(x => x.Id).Take(50).ToListAsync(ct);
            return Results.Ok(DownloadView(d, history));
        }).RequireAuthorization(AccessPolicies.Control).MarkConfigurationWrite().Produces<Dictionary<string, object?>>();
        // 只读重新核对：读取当前实读值并记录核对人/时间，不改变原下发状态，也不会重复发送已成功的参数。
        group.MapPost("/downloads/{id:int}/recheck", async (int id, HttpContext http, IDbContextFactory<RuntimeDbContext> runtimeFactory, RecipeService recipes, CancellationToken ct) =>
        {
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var d = await runtime.RecipeDownloads.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
            if (d is null) return Results.NotFound();
            if (!(await http.GetAccessAsync()).Has(Permission.Control, d.AreaId))
                return await Audit.ForbidAsync(http, $"重新核对配方下发 #{id}", "无该区域的控制权限", "RecipeDownload", id);
            var updated = await recipes.RecheckAsync(id, ControlEndpoints.Actor(http), ct);
            if (updated is null) return Results.NotFound();
            var history = await runtime.RecipeDownloadVerifications.AsNoTracking()
                .Where(x => x.RecipeDownloadId == id).OrderByDescending(x => x.Id).Take(50).ToListAsync(ct);
            return Results.Ok(DownloadView(updated, history));
        }).RequireAuthorization(AccessPolicies.Control).MarkConfigurationWrite().Produces<Dictionary<string, object?>>();
        group.MapPost("/downloads/{id:int}/abort", async (int id, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, RecipeService recipes, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var d = await runtime.RecipeDownloads.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
            if (d is null) return Results.NotFound();
            if (!(await http.GetAccessAsync()).Has(Permission.Control, d.AreaId)) return await Audit.ForbidAsync(http, $"中止配方下发 #{id}", "无该区域的控制权限", "RecipeDownload", id);
            return await recipes.AbortAsync(id, ControlEndpoints.Actor(http), ct) ? Results.Accepted() : ApiProblem.Conflict("下发已结束");
        }).RequireAuthorization(AccessPolicies.Control).RequireControlSession().Produces<Dictionary<string, object?>>();
    }

    public static async Task<string?> CanDownloadAsync(HttpContext http, RecipeTemplate template, RecipeVersion? version = null)
    {
        var access = await http.GetAccessAsync();
        if (!access.Has(Permission.Control, template.AreaId)) return "无该配方所在区域的控制权限";
        var parameters = version is null ? RecipeService.Parameters(template) : RecipeService.Parameters(version, template);
        var missing = parameters.FirstOrDefault(p => !access.CanTag(Permission.Control, p.TagId));
        if (missing is not null) return $"无参数 {missing.Name}（测点 #{missing.TagId}）所在区域的控制权限";
        var missingStaging = parameters.FirstOrDefault(p => p.StagingTagId is int id && !access.CanTag(Permission.Control, id));
        if (missingStaging is not null) return $"无参数 {missingStaging.Name} 暂存区测点 #{missingStaging.StagingTagId} 所在区域的控制权限";
        if (version?.StagingApplyTagId is int applyTagId && !access.CanTag(Permission.Control, applyTagId))
            return $"无整组生效信号测点 #{applyTagId} 所在区域的控制权限";
        return null;
    }

    private static string RecipeFingerprint(RecipeTemplate template, Recipe recipe, RecipeVersion version) => BatchConfirmationStore.Fingerprint(
        template.Id.ToString(CultureInfo.InvariantCulture), version.TemplateRevision.ToString(CultureInfo.InvariantCulture),
        template.AreaId.ToString(CultureInfo.InvariantCulture), template.DualApproval ? "1" : "0", version.ParametersJson,
        recipe.Id.ToString(CultureInfo.InvariantCulture), recipe.Name, version.Version.ToString(CultureInfo.InvariantCulture),
        version.ValuesJson, version.Note, version.StagingApplyTagId?.ToString(CultureInfo.InvariantCulture) ?? "");

    private static Task<bool> Busy(RuntimeDbContext runtime, int templateId, CancellationToken ct) =>
        runtime.RecipeDownloads.AnyAsync(x => x.TemplateId == templateId && (x.Status == RecipeDownloadStatus.Running || x.Status == RecipeDownloadStatus.Pending), ct);

    private static async Task<(RecipeTemplate?, Recipe?)> FindAsync(ConfigDbContext db, int id, CancellationToken ct, bool track = false)
    {
        var recipe = track ? await db.Recipes.SingleOrDefaultAsync(x => x.Id == id, ct) : await db.Recipes.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (recipe is null) return (null, null);
        return (await db.RecipeTemplates.AsNoTracking().SingleAsync(x => x.Id == recipe.TemplateId, ct), recipe);
    }

    // 模板参数校验（工程包导入共用）。
    public static string? ValidateParameters(List<RecipeParameter> parameters, IReadOnlyDictionary<int, Tag> tags, int? stagingApplyTagId = null)
    {
        if (parameters is null || parameters.Count is 0 or > MaxParameters) return $"参数须为 1～{MaxParameters} 个";
        var keys = new HashSet<string>(); var tagIds = new HashSet<int>();
        for (var i = 0; i < parameters.Count; i++)
        {
            var p = parameters[i]; var label = $"第 {i + 1} 个参数";
            p.Key = p.Key?.Trim() ?? ""; p.Name = p.Name?.Trim() ?? ""; p.Unit = string.IsNullOrWhiteSpace(p.Unit) ? null : p.Unit.Trim();
            if (!KeyPattern.IsMatch(p.Key)) return $"{label}的键须以字母开头，由字母、数字、下划线组成（最多 40 个字符）";
            if (!keys.Add(p.Key)) return $"参数键 {p.Key} 重复";
            if (p.Name.Length is 0 or > 100) return $"{label}名称须为 1～100 个字符";
            if (p.Unit?.Length > 20) return $"{label}单位最多 20 个字符";
            if (!tags.TryGetValue(p.TagId, out var tag) || tag.Kind != TagKind.Physical || !tag.Writable) return $"参数 {p.Name} 的测点不存在或不可写";
            if (!tagIds.Add(p.TagId)) return $"参数 {p.Name} 的测点与其他参数重复";
            if (p.Min is double a && p.Max is double b && a > b) return $"参数 {p.Name} 的下限不能大于上限";
            if (p.Min is double mn && !double.IsFinite(mn) || p.Max is double mx && !double.IsFinite(mx)) return $"参数 {p.Name} 的上下限无效";
            if (p.DefaultValue is double d && (p.Min is double lo && d < lo || p.Max is double hi && d > hi)) return $"参数 {p.Name} 的默认值超出上下限";
        }
        var stagingCount = parameters.Count(p => p.StagingTagId is not null);
        if (stagingApplyTagId is int applyTagId)
        {
            if (stagingCount != parameters.Count) return "配置了整组生效信号时，每个参数都必须绑定暂存区测点";
            if (!tags.TryGetValue(applyTagId, out var applyTag) || applyTag.Kind != TagKind.Physical || !applyTag.Writable) return "整组生效信号测点不存在或不可写";
            if (tagIds.Contains(applyTagId)) return "整组生效信号测点不能与参数测点相同";
            var stagingTagIds = new HashSet<int>();
            foreach (var p in parameters)
            {
                if (p.StagingTagId is not int stagingTagId) continue;
                if (stagingTagId == p.TagId) return $"参数 {p.Name} 的暂存区测点不能与参数测点相同";
                if (!tags.TryGetValue(stagingTagId, out var stagingTag) || stagingTag.Kind != TagKind.Physical || !stagingTag.Writable) return $"参数 {p.Name} 的暂存区测点不存在或不可写";
                if (stagingTagId == applyTagId) return $"参数 {p.Name} 的暂存区测点不能与整组生效信号相同";
                if (!stagingTagIds.Add(stagingTagId)) return $"参数 {p.Name} 的暂存区测点与其他参数重复";
            }
        }
        else if (stagingCount > 0) return "配置了暂存区测点时必须指定整组生效信号测点";
        return null;
    }

    private static async Task<IResult> SaveTemplateAsync(int? id, RecipeTemplateRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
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
        if (ValidateParameters(request.Parameters, tags, stagingApplyTagId) is string error) return EndpointHelpers.BadRequest(error);
        var denied = request.Parameters.FirstOrDefault(p => !access.CanTag(Permission.Configure, p.TagId));
        if (denied is not null) return await Audit.ForbidAsync(http, action, $"参数 {denied.Name} 的测点 #{denied.TagId} 不在可配置区域", "RecipeTemplate", id);
        var deniedStaging = request.Parameters.FirstOrDefault(p => p.StagingTagId is int stagingTagId && !access.CanTag(Permission.Configure, stagingTagId));
        if (deniedStaging is not null) return await Audit.ForbidAsync(http, action, $"参数 {deniedStaging.Name} 的暂存区测点 #{deniedStaging.StagingTagId} 不在可配置区域", "RecipeTemplate", id);
        if (stagingApplyTagId is int applyTagId && !access.CanTag(Permission.Configure, applyTagId))
            return await Audit.ForbidAsync(http, action, $"整组生效信号测点 #{applyTagId} 不在可配置区域", "RecipeTemplate", id);
        if (await db.RecipeTemplates.AnyAsync(x => x.Name == name && x.Id != (id ?? 0), ct)) return EndpointHelpers.BadRequest("名称已存在");
        var (_, unitError) = await ProcessUnitRules.LoadBoundAsync(db, request.UnitId, request.AreaId, ct);
        if (unitError is not null) return EndpointHelpers.BadRequest(unitError);
        var before = existing is null ? null : View(existing);
        if (existing is not null)
        {
            if (existing.Revision != request.Revision) return ApiProblem.Conflict("模板已被他人修改，请刷新");
            if (await Busy(runtime, existing.Id, ct)) return ApiProblem.Conflict("该模板的配方正在下发或待复核，不能修改");
            existing.Revision++;
        }
        var template = existing ?? db.RecipeTemplates.Add(new RecipeTemplate()).Entity;
        template.Name = name; template.AreaId = request.AreaId; template.UnitId = request.UnitId is > 0 ? request.UnitId : null; template.Description = Blank(request.Description); template.DualApproval = request.DualApproval;
        template.StagingApplyTagId = stagingApplyTagId;
        template.ParametersJson = JsonSerializer.Serialize(request.Parameters, RecipeService.Json); template.UpdatedTs = ScadaTime.NowMs(); template.UpdatedBy = http.User.GetUserName();
        var auditAfter = View(template);
        Audit.Enqueue(db, http, action, "RecipeTemplate", existing is null ? null : template.Id, before, auditAfter,
            lateTargetId: existing is null ? () => template.Id : null);
        await db.SaveChangesAsync(ct);
        var after = View(template);
        return existing is null ? Results.Created($"/api/recipes/templates/{template.Id}", after) : Results.Ok(after);
    }

    // 保存配方：新建为 v1；修改生成新版本（旧版本不可变），Version 须等于当前版本（乐观并发）。
    private static async Task<IResult> SaveRecipeAsync(int? id, RecipeRequest request, string source, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct, bool skipRange = false)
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
        var action = source == "upload" ? $"上载配方 {template.Name}/{name}" : existing is null ? $"新建配方 {template.Name}/{name}" : $"修改配方 {template.Name}/{existing.Name}";
        if (!access.Has(Permission.Configure, template.AreaId)) return await Audit.ForbidAsync(http, action, "无该区域的配置权限", "Recipe", id);
        var parameters = RecipeService.Parameters(template);
        var tags = await db.Tags.AsNoTracking().ToDictionaryAsync(x => x.Id, ct);
        var values = request.Values ?? [];
        var errors = RecipeService.Validate(parameters, values, tags);
        // 上载如实记录现场值：超出模板上下限只提示（下发时仍会被拦截），不阻止保存。
        var warnings = skipRange ? errors.Where(x => x.Contains("超出范围")).ToList() : [];
        errors = errors.Except(warnings).ToList();
        if (errors.Count > 0) return EndpointHelpers.BadRequest(string.Join("；", errors.Take(10)));
        if (await db.Recipes.AnyAsync(x => x.TemplateId == template.Id && x.Name == name && x.Id != (id ?? 0), ct)) return EndpointHelpers.BadRequest("该模板下已有同名配方");
        var ordered = parameters.Select(p => new RecipeValue { Key = p.Key, Value = values.First(v => v.Key == p.Key).Value }).ToList();
        object? before = null;
        if (existing is not null)
        {
            if (existing.CurrentVersion != request.Version) return ApiProblem.Conflict("配方已被他人修改，请刷新");
            var prev = await db.RecipeVersions.AsNoTracking().SingleAsync(x => x.RecipeId == existing.Id && x.Version == existing.CurrentVersion, ct);
            before = new { existing.Name, existing.Description, version = prev.Version, values = RecipeService.Values(prev).ToDictionary(x => x.Key, x => x.Value) };
        }
        var recipe = existing ?? db.Recipes.Add(new Recipe { TemplateId = template.Id, CurrentVersion = 0 }).Entity;
        recipe.Name = name; recipe.Description = Blank(request.Description); recipe.CurrentVersion++; recipe.UpdatedTs = ScadaTime.NowMs(); recipe.UpdatedBy = http.User.GetUserName();
        await db.SaveChangesAsync(ct);
        var version = new RecipeVersion
        {
            RecipeId = recipe.Id, Version = recipe.CurrentVersion, ValuesJson = JsonSerializer.Serialize(ordered, RecipeService.Json),
            ParametersJson = JsonSerializer.Serialize(parameters, RecipeService.Json), StagingApplyTagId = template.StagingApplyTagId, TemplateRevision = template.Revision, Status = RecipeVersionStatus.Draft,
            Note = Blank(request.Note), Source = source, CreatedTs = ScadaTime.NowMs(), CreatedBy = http.User.GetUserName()
        };
        db.RecipeVersions.Add(version);
        Audit.Enqueue(db, http, action + $" → v{version.Version}", "Recipe", recipe.Id, before,
            new { recipe.Name, recipe.Description, version = version.Version, values = ordered.ToDictionary(x => x.Key, x => x.Value) });
        // 版本与审计同一次保存：审计进入配置库发件箱，运行库写失败不再影响配方保存。
        await db.SaveChangesAsync(ct);
        var view = new { recipe = RecipeView(recipe, template, version), warnings };
        return existing is null ? Results.Created($"/api/recipes/{recipe.Id}", view) : Results.Ok(view);
    }

    private static object View(RecipeTemplate x) => new
    {
        x.Id, x.Name, x.AreaId, x.UnitId, x.Description, x.DualApproval, x.Revision, x.UpdatedTs, x.UpdatedBy,
        stagingApplyTagId = x.StagingApplyTagId, staging = x.StagingApplyTagId is int && RecipeService.Parameters(x).All(p => p.StagingTagId is int),
        parameters = RecipeService.Parameters(x)
    };
    private static object RecipeView(Recipe x, RecipeTemplate t, RecipeVersion? v) => new
    {
        x.Id, x.TemplateId, templateName = t.Name, t.AreaId, x.Name, x.Description, version = x.CurrentVersion,
        publishedVersion = x.PublishedVersion, versionStatus = v?.Status.ToString(), hasDraft = v?.Status == RecipeVersionStatus.Draft,
        stagingApplyTagId = v?.StagingApplyTagId,
        parameters = v is null ? [] : RecipeService.Parameters(v, t),
        x.UpdatedTs, x.UpdatedBy, values = v is null ? [] : RecipeService.Values(v), note = v?.Note, source = v?.Source
    };
    private static object VersionView(RecipeVersion v, RecipeTemplate template, int batchCount) => new
    {
        v.Version, v.Note, v.Source, status = v.Status.ToString(), v.CreatedTs, v.CreatedBy,
        v.StagingApplyTagId,
        parameters = RecipeService.Parameters(v, template), v.PublishedTs, v.PublishedBy, v.RetiredTs, v.RetiredBy,
        values = RecipeService.Values(v), batchCount
    };
    public static object DownloadView(RecipeDownload d, IReadOnlyList<RecipeDownloadVerification>? verifications = null)
    {
        var results = RecipeService.Results(d);
        var needsFieldCheck = d.Status == RecipeDownloadStatus.PartiallyApplied
            || d.Status is RecipeDownloadStatus.Failed or RecipeDownloadStatus.Aborted && d.Written > 0
            || results.Any(x => x.Status is "unknown" or "staged");
        var effective = RecipeService.IsEffective(d);
        return new
        {
            d.Id, d.RecipeId, d.RecipeName, d.Version, d.TemplateId, d.AreaId, status = d.Status.ToString(), statusLabel = RecipeService.Label(d.Status), d.RequestedBy, d.ApprovedBy, d.ApprovalId,
            d.CreatedTs, d.StartedTs, d.EndedTs, d.Written, d.Message, results,
            doneCount = results.Count(x => x.Status == "done"),
            stagedCount = results.Count(x => x.Status == "staged"),
            unknownCount = results.Count(x => x.Status == "unknown"),
            failedCount = results.Count(x => x.Status == "failed"),
            skippedCount = results.Count(x => x.Status is "skipped" or "pending"),
            groups = new
            {
                succeeded = results.Where(x => x.Status == "done"),
                staged = results.Where(x => x.Status == "staged"),
                unknown = results.Where(x => x.Status == "unknown"),
                failed = results.Where(x => x.Status == "failed"),
                notExecuted = results.Where(x => x.Status is "skipped" or "pending")
            },
            effective, effectiveTs = d.Status == RecipeDownloadStatus.Completed ? d.EndedTs : d.VerifyResolvedTs,
            staging = d.StagingApplyTagId is int applyTagId ? new
            {
                applyTagId,
                commandId = d.StagingApplyCommandId,
                readBack = d.StagingApplyReadBack,
                status = d.StagingApplyStatus,
                message = d.StagingApplyMessage
            } : null,
            needsFieldCheck,
            needsVerification = needsFieldCheck && d.VerifyResolvedTs == null,
            d.VerifyResolvedTs,
            d.VerifiedBy, d.VerifiedTs, verifyResult = d.VerifyResult.ToString(), d.VerifyNote,
            verifications = (verifications ?? []).Select(x => new { x.Id, x.Ts, x.UserName, result = x.Result.ToString(), x.Note })
        };
    }
    private static string VerifyLabel(RecipeVerifyResult result) => result switch
    {
        RecipeVerifyResult.Matched => "现场一致",
        RecipeVerifyResult.Adjusted => "已按现场处理",
        RecipeVerifyResult.Unresolved => "仍未解决",
        RecipeVerifyResult.Pending => "待核实",
        _ => "未核对"
    };
    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
