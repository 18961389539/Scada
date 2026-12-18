using Microsoft.EntityFrameworkCore;
using Scada.Core.Acquisition;
using Scada.Data;

namespace Scada.Server.Services;

// 停用/轮换前的只读影响范围：把主路径、备用路径与已接管分开，
// 让操作者看到哪些设备真正依赖这台网关，而不是只看一个笼统的设备数。
public sealed record GatewayImpactDevice(
    int Id, string Name, bool Critical, bool Primary, bool StandbyConfigured, bool TakenOver);

public sealed record GatewayImpactInfo(
    int GatewayId, string Name, bool Enabled, bool Connected, bool Reported,
    long LastSeenTs, long PendingBatches, long PendingBytes, long? OldestPendingTs,
    IReadOnlyList<GatewayImpactDevice> Devices);

public sealed partial class GatewayCenterService
{
    public async Task<GatewayImpactInfo> ImpactAsync(int gatewayId, CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var gateway = await db.Gateways.AsNoTracking().SingleOrDefaultAsync(x => x.Id == gatewayId, ct)
            ?? throw new GatewayRequestException(404, "网关不存在");
        var devices = await db.Devices.AsNoTracking().IncludeAcquisitionPaths().OrderBy(x => x.Id).ToListAsync(ct);
        var impact = devices.Select(device =>
        {
            var primary = device.GatewayId == gatewayId;
            var standby = DeviceAcquisitionRules.ExtraPaths(device).Any(path => path.GatewayId == gatewayId);
            if (!primary && !standby) return null;
            var active = _paths.Resolve(device).GatewayId == gatewayId;
            return new GatewayImpactDevice(device.Id, device.Name, device.Critical, primary, standby, standby && !primary && active);
        }).OfType<GatewayImpactDevice>().ToArray();
        var connected = gateway.Enabled && gateway.SessionId != null && gateway.LeaseUntilTs > Now;
        // PendingBatches = -1 表示该网关从未上报过；绝不能按 0 批展示成“当前没有积压”。
        return new(gateway.Id, gateway.Name, gateway.Enabled, connected, gateway.PendingBatches >= 0,
            gateway.LastSeenTs, gateway.PendingBatches, gateway.PendingBytes, gateway.OldestPendingTs, impact);
    }
}