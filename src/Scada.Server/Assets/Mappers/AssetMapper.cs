using Scada.Core.Entities;
using Scada.Server.Assets.Dtos;

namespace Scada.Server.Assets.Mappers;

public static class AssetMapper
{
    public static List<AssetPartUsage> ToPartUsages(
        IEnumerable<SparePartMovement> movements,
        IReadOnlyDictionary<int, SparePart> parts,
        IReadOnlyDictionary<int, MaintenanceWorkOrder> orders)
    {
        var result = new List<AssetPartUsage>();
        foreach (var movement in movements)
        {
            parts.TryGetValue(movement.PartId, out var part);
            var number = movement.WorkOrderId is int orderId && orders.TryGetValue(orderId, out var order) ? order.Number : null;
            result.Add(new AssetPartUsage(movement.Ts, movement.PartId, part?.Code ?? "", part?.Name ?? $"#{movement.PartId}",
                part?.Unit ?? "", movement.Quantity, number, movement.Operator, movement.Note, movement.RequestNo));
        }
        return result;
    }
}
