using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Data;
using Scada.Server.Auth;
using Scada.Server.Endpoints;
using Scada.Server.Infrastructure.Paging;
using Scada.Server.Screens;
using Scada.Server.Screens.Mappers;
using Scada.Server.Screens.Validators;

namespace Scada.Server.Screens.Queries;

public static class ScreenDetailQueries
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static async Task<IResult> GetAsync(int id, bool? draft, long? asOf, int? revision, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        var access = await http.GetAccessAsync();
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var screen = await db.ProcessScreens.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (screen is null) return Results.NotFound();
        if (asOf is > 0 || revision is > 0)
        {
            var historical = await ScreenHistoricalLookup.FindAsync(db, id, asOf, revision, ct);
            if (historical is null) return Results.NotFound();
            var historicDocument = ScreenDocumentCodec.Parse(historical.DocumentJson);
            var historicRepublish = ScreenPublication.RequiresRepublish(historicDocument);
            return Results.Ok(new
            {
                screen.Id, screen.AreaId, screen.FolderId, Name = historical.Name,
                Revision = historical.Revision,
                screen.PublishedRevision, screen.UpdatedTs, screen.UpdatedBy,
                Historical = true, historical.PublishedTs, historical.PublishedBy,
                Document = historicDocument, RequiresRepublish = historicRepublish,
                Message = historicRepublish ? ScreenPublication.RepublishMessage : null
            });
        }
        if (draft != true && screen.PublishedJson is null) return Results.NotFound();
        if (draft == true && !ScreenAreaRules.CanEdit(access, screen.AreaId)) return ScreenMapper.Denied();
        var document = ScreenDocumentCodec.Parse(draft == true ? screen.DraftJson : screen.PublishedJson!);
        var requiresRepublish = draft != true && ScreenPublication.RequiresRepublish(document);
        return Results.Ok(new
        {
            screen.Id, screen.AreaId, screen.FolderId, Name = draft == true ? screen.Name : screen.PublishedName,
            Revision = draft == true ? screen.Revision : screen.PublishedRevision,
            screen.PublishedRevision, screen.UpdatedTs, screen.UpdatedBy,
            Document = document, RequiresRepublish = requiresRepublish,
            Message = requiresRepublish ? ScreenPublication.RepublishMessage : null
        });
    }

    public static async Task<IResult> ThumbnailAsync(int id, bool? draft, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        var access = await http.GetAccessAsync();
        await using var db = await factory.CreateDbContextAsync(ct);
        var screen = await db.ProcessScreens.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (screen is null || draft != true && screen.PublishedJson is null) return Results.NotFound();
        if (draft == true && !ScreenAreaRules.CanEdit(access, screen.AreaId)) return ScreenMapper.Denied();
        ScreenDocument? document;
        try { document = ScreenDocumentCodec.Parse(draft == true ? screen.DraftJson : screen.PublishedJson!); }
        catch (JsonException) { return EndpointHelpers.BadRequest("画面内容无法解析"); }
        if (document is null) return EndpointHelpers.BadRequest("画面内容不能为空");
        return Results.Ok(ScreenReferenceRules.BuildThumbnail(document));
    }

    public static async Task<IResult> ListVersionsAsync(int id, int? limit, int? beforeRevision, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        if (beforeRevision is <= 0) return EndpointHelpers.BadRequest("版本游标须为正整数");
        await using var db = await factory.CreateDbContextAsync(ct);
        if (await GuardAsync(http, db, id, ct) is { } denied) return denied;
        var query = db.ProcessScreenVersions.AsNoTracking().Where(x => x.ScreenId == id);
        if (beforeRevision is int before) query = query.Where(x => x.Revision < before);
        // 画面版本历史沿用该端点原有 200 上限，同时受角色分页上限约束。
        var size = Math.Min(PageLimits.Resolve(await http.GetAccessAsync(), limit), 200);
        var page = await PagedQuery.ExecuteAsync(http,
            query.OrderByDescending(x => x.Revision)
                .Select(x => new { x.Revision, x.Name, x.PublishedTs, x.PublishedBy, x.Note, x.Kind, x.RestoredFromRevision }),
            size, ct);
        return Results.Ok(page.Items);
    }

    public static async Task<IResult> GetVersionAsync(int id, int revision, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        if (await GuardAsync(http, db, id, ct) is { } denied) return denied;
        var version = await db.ProcessScreenVersions.AsNoTracking()
            .SingleOrDefaultAsync(x => x.ScreenId == id && x.Revision == revision, ct);
        if (version is null) return Results.NotFound();
        ScreenDocument? document;
        try { document = ScreenDocumentCodec.Parse(version.DocumentJson); }
        catch (JsonException) { return EndpointHelpers.BadRequest("历史画面内容无法解析"); }
        if (document is null) return EndpointHelpers.BadRequest("历史画面内容不能为空");
        return Results.Ok(new
        {
            version.Revision, version.Name, version.PublishedTs, version.PublishedBy, version.Note, version.Kind, version.RestoredFromRevision,
            Document = document, RequiresRepublish = ScreenPublication.RequiresRepublish(document)
        });
    }

    public static async Task<IResult> GetUsageAsync(int id, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        if (await GuardAsync(http, db, id, ct) is { } denied) return denied;
        var layouts = await db.HmiLayouts.AsNoTracking()
            .Select(x => new { x.Id, x.Name, x.PublishedName, x.DocumentJson, x.PublishedJson })
            .Take(5000).ToListAsync(ct);
        bool References(string? json) => json is not null && JsonSerializer.Deserialize<HmiLayoutDocument>(json, Json) is { } doc
            && doc.Monitors.Any(m => m.Regions.Any(r => r.Kind == "screen" && r.ScreenId == id));
        var affected = layouts.Select(row => new
        {
            row.Id, row.Name, row.PublishedName,
            InDraft = References(row.DocumentJson), InPublished = References(row.PublishedJson)
        }).Where(x => x.InDraft || x.InPublished).ToList();
        var layoutIds = affected.Select(x => x.Id).ToHashSet();
        var stations = await db.HmiWorkstations.AsNoTracking()
            .Where(x => x.LayoutId != null && layoutIds.Contains(x.LayoutId.Value))
            .Select(x => new { x.Id, x.Name, x.LayoutId }).ToListAsync(ct);
        var instances = await db.ObjectInstances.AsNoTracking()
            .Where(x => x.ScreenId == id).OrderBy(x => x.Id)
            .Select(x => new { x.Id, x.Name }).ToListAsync(ct);
        var published = await db.ProcessScreens.AsNoTracking()
            .Where(x => x.Id != id && x.PublishedJson != null)
            .Select(x => new { x.Id, x.Name, x.PublishedName, x.PublishedJson }).Take(5000).ToListAsync(ct);
        var referencedBy = new List<(int Id, string Name)>();
        var unreadable = false;
        foreach (var row in published)
        {
            if (ScreenReferenceRules.PublishedReferences(row.PublishedJson!, id, out var bad))
                referencedBy.Add((row.Id, string.IsNullOrWhiteSpace(row.PublishedName) ? row.Name : row.PublishedName));
            if (bad) unreadable = true;
        }
        return Results.Ok(new
        {
            ScreenId = id, Layouts = affected, Workstations = stations, ObjectInstances = instances,
            ReferencedBy = referencedBy.Select(x => new { x.Id, x.Name }).ToList(), Unreadable = unreadable
        });
    }

    private static async Task<IResult?> GuardAsync(HttpContext http, ConfigDbContext db, int id, CancellationToken ct)
    {
        var screen = await db.ProcessScreens.AsNoTracking().Where(x => x.Id == id)
            .Select(x => new { x.AreaId }).FirstOrDefaultAsync(ct);
        if (screen is null) return Results.NotFound();
        return ScreenAreaRules.CanEdit(await http.GetAccessAsync(), screen.AreaId) ? null : ScreenMapper.Denied();
    }
}
