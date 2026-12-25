using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Server.Assets.Dtos;
using Scada.Server.Assets.Validators;
using Scada.Server.Auth;
using Scada.Server.Endpoints;
using Scada.Server.Services;

namespace Scada.Server.Assets.Commands;

public static class SparePartCommands
{
    public static Task<IResult> CreateAsync(SparePartRequest request, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        IdempotentWrite.ExecuteAsync(http, factory, "spare-part-create", async (db, token) =>
        {
            var now = ScadaTime.NowMs();
            var part = new SparePart
            {
                Code = request.Code?.Trim() ?? "", Name = request.Name?.Trim() ?? "", Specification = request.Specification?.Trim() ?? "",
                Unit = request.Unit?.Trim() ?? "", Stock = request.Stock, MinStock = request.MinStock, Location = request.Location?.Trim() ?? "",
                Supplier = request.Supplier?.Trim() ?? "", UnitPrice = request.UnitPrice, Description = request.Description?.Trim() ?? "",
                Enabled = request.Enabled, CreatedTs = now, UpdatedTs = now
            };
            var error = AssetValidation.SparePart(part);
            if (error is not null) return EndpointHelpers.BadRequest(error);
            if (await db.SpareParts.AnyAsync(x => x.Code == part.Code, token)) return EndpointHelpers.BadRequest("备件编号已存在");
            db.SpareParts.Add(part);
            try { await db.SaveChangesAsync(token); }
            catch (DbUpdateException) { return EndpointHelpers.BadRequest("备件编号已存在"); }
            return Results.Created($"/api/spare-parts/{part.Id}", part);
        }, ct);

    public static Task<IResult> UpdateAsync(int id, SparePartRequest request, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        IdempotentWrite.ExecuteAsync(http, factory, "spare-part-update", async (db, token) =>
        {
            var part = await db.SpareParts.FirstOrDefaultAsync(x => x.Id == id, token);
            if (part is null) return Results.NotFound();
            if (AssetWriteGuards.IsStale(part.Revision, part.UpdatedTs,
                    request.Revision, request.ExpectedRevision, request.Version, request.ExpectedVersion, request.ExpectedUpdatedTs))
                return AssetWriteGuards.Conflict();
            var reason = request.StockReason?.Trim() ?? "";
            var code = request.Code?.Trim() ?? ""; var name = request.Name?.Trim() ?? "";
            var specification = request.Specification?.Trim() ?? ""; var unit = request.Unit?.Trim() ?? "";
            var location = request.Location?.Trim() ?? ""; var supplier = request.Supplier?.Trim() ?? "";
            var description = request.Description?.Trim() ?? "";
            var adjustment = AssetRules.ValidateSparePartAdjustment(part.Stock, request.Stock, reason);
            if (adjustment.Error is not null) return EndpointHelpers.BadRequest(adjustment.Error);
            var candidate = new SparePart
            {
                Code = code, Name = name, Specification = specification, Unit = unit, Stock = request.Stock,
                MinStock = request.MinStock, Location = location, Supplier = supplier, UnitPrice = request.UnitPrice,
                Description = description, Enabled = request.Enabled
            };
            var error = AssetValidation.SparePart(candidate);
            if (error is not null) return EndpointHelpers.BadRequest(error);
            if (await db.SpareParts.AnyAsync(x => x.Id != id && x.Code == code, token)) return EndpointHelpers.BadRequest("备件编号已存在");

            if (adjustment.StockChanged || request.Stock != part.Stock)
            {
                await using var write = await InventoryApplicationService.BeginWriteScopeAsync(db, token);
                db.ChangeTracker.Clear();
                var fresh = await db.SpareParts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, token);
                if (fresh is null) return Results.NotFound();
                if (AssetWriteGuards.IsStale(fresh.Revision, fresh.UpdatedTs,
                        request.Revision, request.ExpectedRevision, request.Version, request.ExpectedVersion, request.ExpectedUpdatedTs))
                    return AssetWriteGuards.Conflict();
                if (fresh.Stock != request.Stock && reason.Length == 0) return EndpointHelpers.BadRequest("调整库存须填写原因");
                var now = ScadaTime.NowMs();
                var beforeStock = fresh.Stock;
                // 带条件的数据库更新：以读取时的 Revision 作为条件，避免并发调整覆盖别人的库存变化。
                int affected;
                try
                {
                    affected = await db.SpareParts
                        .Where(x => x.Id == id && x.Revision == fresh.Revision)
                        .ExecuteUpdateAsync(setters => setters
                            .SetProperty(x => x.Code, code)
                            .SetProperty(x => x.Name, name)
                            .SetProperty(x => x.Specification, specification)
                            .SetProperty(x => x.Unit, unit)
                            .SetProperty(x => x.Stock, request.Stock)
                            .SetProperty(x => x.MinStock, request.MinStock)
                            .SetProperty(x => x.Location, location)
                            .SetProperty(x => x.Supplier, supplier)
                            .SetProperty(x => x.UnitPrice, request.UnitPrice)
                            .SetProperty(x => x.Description, description)
                            .SetProperty(x => x.Enabled, request.Enabled)
                            .SetProperty(x => x.Revision, x => x.Revision + 1)
                            .SetProperty(x => x.UpdatedTs, now), token);
                }
                catch (Microsoft.Data.Sqlite.SqliteException ex) when (ex.SqliteErrorCode == 19)
                {
                    return EndpointHelpers.BadRequest("备件编号已存在");
                }
                if (affected == 0) return AssetWriteGuards.Conflict();
                var stockChangedNow = beforeStock != request.Stock;
                if (stockChangedNow)
                {
                    db.SparePartMovements.Add(new SparePartMovement
                    {
                        PartId = id, Type = SparePartMovementType.Adjust, Quantity = request.Stock, BalanceAfter = request.Stock,
                        Operator = http.User.GetUserName(), Note = reason, Ts = now
                    });
                }
                var updated = await db.SpareParts.AsNoTracking().SingleAsync(x => x.Id == id, token);
                try
                {
                    if (stockChangedNow)
                    {
                        using (AuditContext.Suppress())
                        {
                            Audit.Enqueue(db, http, $"备件库存调整：{name}", "SparePart", id,
                                new { stock = beforeStock }, new { stock = request.Stock, reason });
                            await db.SaveChangesAsync(token);
                        }
                    }
                    await write.CommitAsync(token);
                }
                catch (DbUpdateException) { return EndpointHelpers.BadRequest("备件编号已存在"); }
                catch (Microsoft.Data.Sqlite.SqliteException ex) when (ex.SqliteErrorCode == 19) { return EndpointHelpers.BadRequest("备件编号已存在"); }
                return Results.Ok(updated);
            }

            part.Code = code; part.Name = name; part.Specification = specification; part.Unit = unit;
            part.Stock = request.Stock; part.MinStock = request.MinStock; part.Location = location;
            part.Supplier = supplier; part.UnitPrice = request.UnitPrice; part.Description = description;
            part.Enabled = request.Enabled; part.UpdatedTs = ScadaTime.NowMs();
            try { await db.SaveChangesAsync(token); }
            catch (DbUpdateConcurrencyException) { return AssetWriteGuards.Conflict(); }
            catch (DbUpdateException) { return EndpointHelpers.BadRequest("备件编号已存在"); }
            return Results.Ok(part);
        }, ct);

    public static Task<IResult> DeleteAsync(int id, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        IdempotentWrite.ExecuteAsync(http, factory, "spare-part-delete", async (db, token) =>
        {
            var part = await db.SpareParts.FirstOrDefaultAsync(x => x.Id == id, token);
            if (part is null) return Results.NotFound();
            if (await db.SparePartMovements.AnyAsync(x => x.PartId == id, token))
                return EndpointHelpers.BadRequest("备件已有出入库流水，请停用而不是删除");
            db.SpareParts.Remove(part);
            try { await db.SaveChangesAsync(token); }
            catch (DbUpdateConcurrencyException) { return AssetWriteGuards.Conflict(); }
            return Results.NoContent();
        }, ct);

    public static Task<IResult> CreateMovementAsync(int id, SparePartMovementRequest request, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        IdempotentWrite.ExecuteAsync(http, factory, "spare-part-movement",
            (db, token) => InventoryApplicationService.MoveAsync(http, db, id, request, token), ct);
}
