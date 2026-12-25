using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Data;

namespace Scada.Server.Recipes.Services;

public static class RecipeStore
{
    public static async Task<(RecipeTemplate?, Recipe?)> FindAsync(ConfigDbContext db, int id, CancellationToken ct, bool track = false)
    {
        var recipe = track
            ? await db.Recipes.SingleOrDefaultAsync(x => x.Id == id, ct)
            : await db.Recipes.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (recipe is null) return (null, null);
        return (await db.RecipeTemplates.AsNoTracking().SingleAsync(x => x.Id == recipe.TemplateId, ct), recipe);
    }

    public static Task<bool> BusyAsync(RuntimeDbContext runtime, int templateId, CancellationToken ct) =>
        runtime.RecipeDownloads.AnyAsync(x => x.TemplateId == templateId &&
            (x.Status == RecipeDownloadStatus.Running || x.Status == RecipeDownloadStatus.Pending), ct);
}
