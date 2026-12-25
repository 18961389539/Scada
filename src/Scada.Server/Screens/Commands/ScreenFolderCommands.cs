using Microsoft.EntityFrameworkCore;
using Scada.Core.Configuration;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Data;
using Scada.Server.Auth;
using Scada.Server.Endpoints;
using Scada.Server.Screens;
using Scada.Server.Screens.Dtos;
using Scada.Server.Screens.Mappers;

namespace Scada.Server.Screens.Commands;

public static class ScreenFolderCommands
{
    public static Task<IResult> CreateAsync(ScreenFolderRequest request, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        SaveAsync(null, request, http, factory, ct);

    public static Task<IResult> UpdateAsync(int id, ScreenFolderRequest request, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        SaveAsync(id, request, http, factory, ct);

    public static async Task<IResult> MoveScreenAsync(int id, ScreenFolderMoveRequest request, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var screen = await db.ProcessScreens.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (screen is null) return Results.NotFound();
        if (!ScreenAreaRules.CanEdit(await http.GetAccessAsync(), screen.AreaId)) return ScreenMapper.Denied();
        if (await ProcessScreenFolderRules.EnsureAssignableAsync(db, request.FolderId, screen.AreaId, ct) is string folderError)
            return EndpointHelpers.BadRequest(folderError);
        screen.FolderId = request.FolderId;
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { screen.Id, screen.AreaId, screen.FolderId });
    }

    public static async Task<IResult> DeleteFolderAsync(int id, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var row = await db.ProcessScreenFolders.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (row is null) return Results.NotFound();
        if (!ScreenAreaRules.CanEdit(await http.GetAccessAsync(), row.AreaId)) return ScreenMapper.Denied();
        var children = await db.ProcessScreenFolders.Where(x => x.ParentId == id).ToListAsync(ct);
        foreach (var child in children)
        {
            child.ParentId = row.ParentId;
            child.Revision = ConfigRevision.Next(child.Revision);
        }
        var screens = await db.ProcessScreens.Where(x => x.FolderId == id).ToListAsync(ct);
        foreach (var screen in screens) screen.FolderId = row.ParentId;
        db.ProcessScreenFolders.Remove(row);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return ScreenMapper.FolderConflict(null); }
        return Results.NoContent();
    }

    private static async Task<IResult> SaveAsync(int? id, ScreenFolderRequest request, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, CancellationToken ct)
    {
        if (ProcessScreenFolderRules.ValidateName(request.Name) is string nameError)
            return EndpointHelpers.BadRequest(nameError);
        var access = await http.GetAccessAsync();
        await using var db = await factory.CreateDbContextAsync(ct);
        var row = id is int fid ? await db.ProcessScreenFolders.SingleOrDefaultAsync(x => x.Id == fid, ct) : null;
        if (id is not null && row is null) return Results.NotFound();
        if (row is not null && !ConfigRevision.TryAccept(row.Revision, request.Revision, out var revisionIssue))
            return ScreenMapper.FolderConflict(revisionIssue);
        var areaId = row?.AreaId ?? request.AreaId;
        if (row is not null && request.AreaId is int requested && requested != row.AreaId)
            return EndpointHelpers.BadRequest("文件夹所属区域不能修改");
        if (!ScreenAreaRules.CanEdit(access, areaId)) return ScreenMapper.Denied();
        if (areaId is int area && !await db.Areas.AnyAsync(x => x.Id == area, ct))
            return EndpointHelpers.BadRequest("区域不存在");
        var name = request.Name.Trim();
        var parentId = request.ParentId;
        if (await ProcessScreenFolderRules.EnsureParentAsync(db, areaId, parentId, id, ct) is string parentError)
            return EndpointHelpers.BadRequest(parentError);
        if (await ProcessScreenFolderRules.EnsureUniqueNameAsync(db, areaId, parentId, name, id, ct) is string uniqueError)
            return EndpointHelpers.BadRequest(uniqueError);
        var creating = row is null;
        row ??= db.ProcessScreenFolders.Add(new ProcessScreenFolder { AreaId = areaId, Revision = ConfigRevision.Initial }).Entity;
        row.Name = name;
        row.ParentId = parentId;
        row.SortOrder = request.SortOrder;
        row.Revision = creating ? ConfigRevision.Initial : ConfigRevision.Next(row.Revision);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return ScreenMapper.FolderConflict(null); }
        return Results.Ok(ScreenMapper.FolderView(row));
    }
}
