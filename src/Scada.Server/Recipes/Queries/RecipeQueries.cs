using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Security;
using Scada.Data;
using Scada.Engine.Control;
using Scada.Server.Auth;
using Scada.Server.Endpoints;
using Scada.Server.Infrastructure.Authorization;
using Scada.Server.Infrastructure.Paging;
using Scada.Server.Recipes.Mappers;
using Scada.Server.Recipes.Services;

namespace Scada.Server.Recipes.Queries;

public static class RecipeQueries
{
    public static async Task<IResult> ListTemplatesAsync(int? take, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        var access = await http.GetAccessAsync();
        var size = PageLimits.Resolve(access, take);
        await using var db = await factory.CreateDbContextAsync(ct);
        var page = await PagedQuery.ExecuteAsync(http,
            AreaVisibility.WhereAreaVisible(db.RecipeTemplates.AsNoTracking(), access, x => x.AreaId, Permission.View)
                .OrderBy(x => x.Name).ThenBy(x => x.Id),
            size, ct);
        return Results.Ok(page.Items.Select(RecipeMapper.TemplateView));
    }

    public static async Task<IResult> ListRecipesAsync(int? templateId, int? take, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        var access = await http.GetAccessAsync();
        var size = PageLimits.Resolve(access, take);
        await using var db = await factory.CreateDbContextAsync(ct);
        var visibleTemplates = AreaVisibility.VisibleIds(db.RecipeTemplates.AsNoTracking(), access,
            x => x.AreaId, x => x.Id, Permission.View);
        var query = from recipe in db.Recipes.AsNoTracking()
                    join template in db.RecipeTemplates.AsNoTracking() on recipe.TemplateId equals template.Id
                    where visibleTemplates.Contains(template.Id)
                    select new { recipe, template };
        if (templateId is int t) query = query.Where(x => x.recipe.TemplateId == t);
        var page = await PagedQuery.ExecuteAsync(http, size,
            token => PagedQuery.ReadAsync(query.OrderBy(x => x.recipe.Name).ThenBy(x => x.recipe.Id), size, token), ct);
        var ids = page.Items.Select(x => x.recipe.Id).ToArray();
        var versions = ids.Length == 0
            ? []
            : await db.RecipeVersions.AsNoTracking().Where(x => ids.Contains(x.RecipeId)).ToListAsync(ct);
        return Results.Ok(page.Items.Select(x => RecipeMapper.RecipeView(x.recipe, x.template,
            versions.SingleOrDefault(v => v.RecipeId == x.recipe.Id && v.Version == x.recipe.CurrentVersion))));
    }

    public static async Task<IResult> GetRecipeAsync(int id, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var (template, recipe) = await RecipeStore.FindAsync(db, id, ct);
        if (recipe is null || !(await http.GetAccessAsync()).Has(Permission.View, template!.AreaId)) return Results.NotFound();
        var version = await db.RecipeVersions.AsNoTracking()
            .SingleOrDefaultAsync(x => x.RecipeId == id && x.Version == recipe.CurrentVersion, ct);
        return Results.Ok(RecipeMapper.RecipeView(recipe, template, version));
    }

    public static async Task<IResult> ListVersionsAsync(int id, int? take, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var (template, recipe) = await RecipeStore.FindAsync(db, id, ct);
        if (recipe is null || !(await http.GetAccessAsync()).Has(Permission.View, template!.AreaId)) return Results.NotFound();
        var size = PageLimits.Resolve(await http.GetAccessAsync(), take);
        var versions = await PagedQuery.ExecuteAsync(http,
            db.RecipeVersions.AsNoTracking().Where(x => x.RecipeId == id).OrderByDescending(x => x.Version), size, ct);
        var batchCounts = await runtime.ProductionBatches.AsNoTracking().Where(x => x.RecipeId == id)
            .GroupBy(x => x.RecipeVersion).ToDictionaryAsync(group => group.Key, group => group.Count(), ct);
        return Results.Ok(versions.Items.Select(x => RecipeMapper.VersionView(x, template!, batchCounts.GetValueOrDefault(x.Version))));
    }

    public static async Task<IResult> CompareAsync(int left, int? leftVersion, string right, int? rightVersion,
        HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        IRealtimeCache cache, CancellationToken ct)
    {
        var access = await http.GetAccessAsync();
        await using var db = await factory.CreateDbContextAsync(ct);
        async Task<(RecipeTemplate T, Recipe R, RecipeVersion V)?> Side(int id, int? version)
        {
            try
            {
                var (t, r, v) = await RecipeService.LoadAsync(db, id, version ?? 0, ct);
                return access.Has(Permission.View, t.AreaId) ? (t, r, v) : null;
            }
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
            double? l = aValues.TryGetValue(k, out var lv) ? lv : null;
            var r = bValues.GetValueOrDefault(k);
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
    }
}
