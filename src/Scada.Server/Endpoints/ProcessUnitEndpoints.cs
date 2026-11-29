using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Engine.Control;
using Scada.Server.Auth;
using Scada.Server.Services;

namespace Scada.Server.Endpoints;

public sealed record ProcessUnitRequest(string Name, int AreaId, string? Description, IReadOnlyList<string>? EquipmentModules);

public static class ProcessUnitEndpoints
{
    public static void MapProcessUnitEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/process-units").RequireAuthorization();
        group.MapGet("", async (int? areaId, HttpContext http, IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            await using var db = await factory.CreateDbContextAsync(ct);
            var query = db.ProcessUnits.AsNoTracking().AsQueryable();
            if (areaId is int area) query = query.Where(x => x.AreaId == area);
            var rows = await query.OrderBy(x => x.Name).ToListAsync(ct);
            return Results.Ok(rows.Where(x => access.Has(Permission.View, x.AreaId)).Select(View));
        });
        group.MapPost("", (ProcessUnitRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
            SaveAsync(null, request, http, factory, ct)).RequireAuthorization(AccessPolicies.Configure);
        group.MapPut("/{id:int}", (int id, ProcessUnitRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
            SaveAsync(id, request, http, factory, ct)).RequireAuthorization(AccessPolicies.Configure);
        group.MapDelete("/{id:int}", async (int id, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var row = await db.ProcessUnits.SingleOrDefaultAsync(x => x.Id == id, ct);
            if (row is null) return Results.NotFound();
            if (!(await http.GetAccessAsync()).Has(Permission.Configure, row.AreaId))
                return Results.Json(new { message = "需要该过程单元所属区域的配置权限" }, statusCode: StatusCodes.Status403Forbidden);
            if (await db.RecipeTemplates.AnyAsync(x => x.UnitId == id, ct) || await db.ControlSequences.AnyAsync(x => x.UnitId == id, ct))
                return EndpointHelpers.BadRequest("过程单元仍被配方模板或顺控绑定，不能删除");
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            if (await runtime.ProductionBatches.AnyAsync(x => x.UnitId == id && (x.Status == ProductionBatchStatus.Starting || x.Status == ProductionBatchStatus.Running || x.Status == ProductionBatchStatus.NeedsConfirmation), ct))
                return EndpointHelpers.BadRequest("过程单元仍有在途或待确认批次，不能删除");
            db.ProcessUnits.Remove(row);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequireAuthorization(AccessPolicies.Configure);
    }

    private static async Task<IResult> SaveAsync(int? id, ProcessUnitRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, CancellationToken ct)
    {
        if (ProcessUnitRules.ValidateName(request.Name) is string nameError) return EndpointHelpers.BadRequest(nameError);
        if ((request.Description ?? "").Length > 200) return EndpointHelpers.BadRequest("说明最多 200 个字符");
        var (modulesJson, moduleError) = ProcessUnitRules.SerializeModules(request.EquipmentModules);
        if (moduleError is not null) return EndpointHelpers.BadRequest(moduleError);
        var access = await http.GetAccessAsync();
        await using var db = await factory.CreateDbContextAsync(ct);
        var row = id is int uid ? await db.ProcessUnits.SingleOrDefaultAsync(x => x.Id == uid, ct) : null;
        if (id is not null && row is null) return Results.NotFound();
        var areaId = request.AreaId;
        if (row is not null && row.AreaId != areaId) return EndpointHelpers.BadRequest("过程单元所属区域不能修改");
        if (!access.Has(Permission.Configure, areaId))
            return Results.Json(new { message = "需要该过程单元所属区域的配置权限" }, statusCode: StatusCodes.Status403Forbidden);
        if (!await db.Areas.AnyAsync(x => x.Id == areaId, ct)) return EndpointHelpers.BadRequest("区域不存在");
        var name = request.Name.Trim();
        if (await db.ProcessUnits.AnyAsync(x => x.AreaId == areaId && x.Name == name && x.Id != (id ?? 0), ct))
            return EndpointHelpers.BadRequest("同一区域已有同名过程单元");
        row ??= db.ProcessUnits.Add(new ProcessUnit { AreaId = areaId }).Entity;
        row.Name = name;
        row.Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
        row.EquipmentModulesJson = modulesJson;
        row.UpdatedTs = ScadaTime.NowMs();
        row.UpdatedBy = http.User.GetUserName();
        await db.SaveChangesAsync(ct);
        return Results.Ok(View(row));
    }

    public static object View(ProcessUnit x) => new
    {
        x.Id, x.AreaId, x.Name, x.Description, x.UpdatedTs, x.UpdatedBy,
        equipmentModules = ProcessUnitRules.ParseModules(x.EquipmentModulesJson)
    };
}
