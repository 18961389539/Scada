using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;

namespace Scada.Data;

public static class DeviceGatewayQuery
{
    public static IQueryable<Device> UsingGateway(this IQueryable<Device> devices, int gatewayId) =>
        devices.Where(x => x.GatewayId == gatewayId
            || x.StandbyGatewayId == gatewayId
            || x.AcquisitionPaths.Any(path => path.GatewayId == gatewayId));

    public static IQueryable<Device> IncludeAcquisitionPaths(this IQueryable<Device> devices) =>
        devices.Include(x => x.AcquisitionPaths);
}
