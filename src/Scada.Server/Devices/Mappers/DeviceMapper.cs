using Scada.Core.Acquisition;
using Scada.Core.Entities;
using Scada.Core.Interfaces;
using Scada.Server.Devices.Dtos;
using Scada.Server.Devices.Validators;

namespace Scada.Server.Devices.Mappers;

public static class DeviceMapper
{
    public static DeviceAcquisitionInfo ToAcquisitionInfo(Device device, IDeviceAcquisitionPaths paths, DeviceAcquisitionState? state)
    {
        var route = paths.Resolve(device);
        var applied = paths.Apply(device);
        var activeId = DeviceAcquisitionRules.ResolveStatePathId(device, state);
        if (paths.CurrentPathId(device.Id) is int live) activeId = live;
        var list = DeviceAcquisitionRules.AllRoutes(device).Select(item => new DeviceAcquisitionPathInfo(
            item.PathId, item.SortOrder, item.Enabled, item.PathId == activeId, item.IsLocal,
            item.GatewayId, item.ChannelId, item.Host, item.Port, item.SerialPort)).ToList();
        return new DeviceAcquisitionInfo(
            device.Id, device.Name, device.AreaId, route.Kind, route.GatewayId, route.ChannelId, route.Host, route.Port,
            DeviceAcquisitionRules.HasStandby(device), state?.ManualLock == true, state?.Reason, state?.ChangedBy, state?.ChangedTs ?? 0,
            string.IsNullOrWhiteSpace(applied.SerialPort) ? null : applied.SerialPort,
            activeId, list, paths.SwitchEvidence(device.Id), paths.SwitchbackCondition(device, state));
    }

    public static string? ApplyOpcSettings(Device device, DeviceRequest request, IDeviceCredentials credentials) =>
        DeviceRules.ApplyOpcSettings(device, request, credentials);
}
