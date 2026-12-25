using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Data;
using Scada.Server.Assets.Dtos;

namespace Scada.Server.Assets.Validators;

public static class AssetRules
{
    public static async Task<(int AreaId, string? Error)> ResolveWorkOrderAreaAsync(
        ConfigDbContext db, int? areaId, int? assetId, int? deviceId, CancellationToken ct)
    {
        if (deviceId is int id)
        {
            var device = await db.Devices.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (device is null) return (0, "关联采集设备不存在");
            return (areaId ?? device.AreaId, null);
        }
        if (assetId is int assetKey)
        {
            var asset = await db.Assets.AsNoTracking().FirstOrDefaultAsync(x => x.Id == assetKey, ct);
            if (asset is null) return (0, "关联设备资产不存在");
            return (areaId ?? asset.AreaId, null);
        }
        return (areaId ?? Area.DefaultId, null);
    }

    public static string? RequireRetirementReason(bool retiring, string? reason) =>
        retiring && string.IsNullOrWhiteSpace(reason?.Trim()) ? "资产报废必须填写原因" : null;

    public static (bool StockChanged, string? Error) ValidateSparePartAdjustment(
        double currentStock, double requestedStock, string? reason)
    {
        if (currentStock == requestedStock) return (false, null);
        var movementError = AssetValidation.Movement(SparePartMovementType.Adjust, requestedStock, reason?.Trim() ?? "");
        if (movementError is not null) return (true, movementError);
        if (string.IsNullOrWhiteSpace(reason)) return (true, "调整库存须填写原因");
        return (true, null);
    }
}
