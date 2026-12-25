using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Security;
using Scada.Data;
using Scada.Server.Assets.Dtos;
using Scada.Server.Assets.Mappers;

namespace Scada.Server.Assets.Services;

public static class AssetMaintenanceService
{
    public static async Task<AssetMaintenanceView?> GetAsync(ConfigDbContext db, int assetId, AccessContext access, CancellationToken ct)
    {
        var asset = await db.Assets.AsNoTracking().FirstOrDefaultAsync(x => x.Id == assetId, ct);
        if (asset is null || !access.Has(Permission.View, asset.AreaId)) return null;
        var orders = await db.MaintenanceWorkOrders.AsNoTracking().Where(x => x.AssetId == assetId).ToListAsync(ct);
        var open = orders.Where(x => x.Status is WorkOrderStatus.Open or WorkOrderStatus.InProgress or WorkOrderStatus.OnHold)
            .OrderBy(x => x.PlannedEndTs ?? long.MaxValue).Take(20).ToList();
        var recent = orders.Where(x => x.Status is WorkOrderStatus.Completed or WorkOrderStatus.Cancelled)
            .OrderByDescending(x => x.CompletedTs ?? x.UpdatedTs).Take(20).ToList();
        var orderIds = orders.Select(x => x.Id).ToHashSet();
        var movements = await db.SparePartMovements.AsNoTracking()
            .Where(x => x.WorkOrderId != null && orderIds.Contains(x.WorkOrderId.Value))
            .OrderByDescending(x => x.Ts).Take(20).ToListAsync(ct);
        var partIds = movements.Select(x => x.PartId).ToHashSet();
        var partMap = await db.SpareParts.AsNoTracking().Where(x => partIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        var usages = AssetMapper.ToPartUsages(movements, partMap, orders.ToDictionary(x => x.Id));
        var plans = await db.MaintenancePlans.AsNoTracking()
            .Where(x => x.AssetId == assetId && x.Enabled)
            .OrderBy(x => x.NextDueTs ?? long.MaxValue).ToListAsync(ct);
        return new AssetMaintenanceView(open, recent, usages, plans);
    }
}
