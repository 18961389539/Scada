using Microsoft.EntityFrameworkCore;
using Scada.Data;
using Scada.Server.Assets.Dtos;
using Scada.Server.Services;

namespace Scada.Server.Assets.Commands;

public static class MaintenancePlanCommands
{
    public static Task<IResult> CreateAsync(int assetId, MaintenancePlanRequest request, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        IdempotentWrite.ExecuteAsync(http, factory, "maintenance-plan-create",
            (db, token) => MaintenancePlanApplicationService.CreateAsync(http, db, assetId, request, token), ct);

    public static Task<IResult> UpdateAsync(int id, MaintenancePlanRequest request, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        IdempotentWrite.ExecuteAsync(http, factory, "maintenance-plan-update",
            (db, token) => MaintenancePlanApplicationService.UpdateAsync(http, db, id, request, token), ct);

    public static Task<IResult> DeleteAsync(int id, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        IdempotentWrite.ExecuteAsync(http, factory, "maintenance-plan-delete",
            (db, token) => MaintenancePlanApplicationService.DeleteAsync(http, db, id, token), ct);

    public static Task<IResult> DispatchAsync(int id, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        IdempotentWrite.ExecuteAsync(http, factory, "maintenance-plan-order",
            (db, token) => MaintenancePlanApplicationService.DispatchAsync(http, db, id, token), ct);
}
