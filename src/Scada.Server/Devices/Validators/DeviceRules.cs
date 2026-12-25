using Scada.Core.Acquisition;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Server.Devices.Dtos;

namespace Scada.Server.Devices.Validators;

public static class DeviceRules
{
    public static bool IsAll(string? value) =>
        string.IsNullOrWhiteSpace(value) || string.Equals(value, "all", StringComparison.Ordinal);

    // 与前端 deviceStateKind 保持同一口径：只按统一设备状态归类，不再从 online/error 各自推导。
    public static bool MatchesHealthFilter(CollectorDeviceStatus? status, string? filter) =>
        filter switch
        {
            "online" => status is not null && DeviceStateMachine.IsOnline(DeviceStateProjection.Resolve(status)),
            "offline" => status is not null && DeviceStateProjection.Resolve(status) is DeviceState.Created or DeviceState.Connecting or DeviceState.Disconnected or DeviceState.Recovering or DeviceState.Disabled,
            "fault" => status is not null && DeviceStateProjection.Resolve(status) == DeviceState.Faulted,
            "unknown" => status is null,
            _ => true
        };

    public static IOrderedQueryable<Device> OrderDevices(IQueryable<Device> query, string? sort, string? order)
    {
        var descending = string.Equals(order, "descending", StringComparison.Ordinal);
        return sort switch
        {
            "name" => descending ? query.OrderByDescending(x => x.Name).ThenBy(x => x.Id) : query.OrderBy(x => x.Name).ThenBy(x => x.Id),
            "stationNumber" => descending ? query.OrderByDescending(x => x.StationNumber).ThenBy(x => x.Id) : query.OrderBy(x => x.StationNumber).ThenBy(x => x.Id),
            "pollIntervalMs" => descending ? query.OrderByDescending(x => x.PollIntervalMs).ThenBy(x => x.Id) : query.OrderBy(x => x.PollIntervalMs).ThenBy(x => x.Id),
            "timeoutMs" => descending ? query.OrderByDescending(x => x.TimeoutMs).ThenBy(x => x.Id) : query.OrderBy(x => x.TimeoutMs).ThenBy(x => x.Id),
            "id" when descending => query.OrderByDescending(x => x.Id),
            _ => query.OrderBy(x => x.Id)
        };
    }

    public static List<Device> FilterByActiveGateway(IEnumerable<Device> devices, IDeviceAcquisitionPaths paths, int gatewayId)
    {
        var matches = devices.Where(x => paths.Resolve(x).GatewayId == gatewayId).ToList();
        foreach (var device in matches) StampListRoute(device, paths, gatewayId);
        return matches;
    }

    // 主路径通道与每条备路径通道都算同一条总线：切换任何一条路径都会与同一批设备争用链路。
    public static HashSet<int> BusChannelIds(Device device)
    {
        var ids = new HashSet<int>();
        if (device.ChannelId is int channelId) ids.Add(channelId);
        foreach (var path in device.AcquisitionPaths)
            if (path.ChannelId is int pathChannelId) ids.Add(pathChannelId);
        return ids;
    }

    public static void StampListRoute(Device device, IDeviceAcquisitionPaths paths, int? filteredGatewayId)
    {
        var route = paths.Resolve(device);
        device.ActiveGatewayId = route.GatewayId;
        device.ConfiguredStandby = filteredGatewayId is int gateway
            && DeviceAcquisitionRules.AllRoutes(device).Any(item => !item.IsPrimary && item.GatewayId == gateway);
    }

    public static void ApplyStandbySettings(Device device, DeviceRequest request)
    {
        device.FailoverHoldMs = request.FailoverHoldMs;
        device.SwitchbackHoldMs = request.SwitchbackHoldMs;
        if (request.AcquisitionPaths is { } drafts)
            DeviceAcquisitionRules.ReplaceStoredPaths(device, drafts.Select(ToPathEntity));
    }

    public static DeviceAcquisitionPath ToPathEntity(DevicePathDraft draft) => new()
    {
        Id = draft.Id,
        SortOrder = draft.SortOrder <= 0 ? 1 : draft.SortOrder,
        Enabled = draft.Enabled,
        GatewayId = draft.GatewayId,
        ChannelId = draft.ChannelId,
        Host = string.IsNullOrWhiteSpace(draft.Host) ? null : draft.Host.Trim(),
        Port = draft.Port,
        SerialPort = draft.SerialPort,
        BaudRate = draft.BaudRate,
        DataBits = draft.DataBits,
        Parity = draft.Parity,
        StopBits = draft.StopBits,
        TimeoutMs = draft.TimeoutMs
    };

    public static string? ApplyOpcSettings(Device device, DeviceRequest request, IDeviceCredentials credentials)
    {
        if (request.OpcPassword?.Length > 4096) return "OPC UA 密码过长";
        device.OpcEndpointUrl = request.OpcEndpointUrl?.Trim() ?? ""; device.OpcUserName = request.OpcUserName?.Trim() ?? "";
        device.ProtocolOptions = request.ProtocolOptions?.Trim() ?? "";
        device.SimulationEnabled = request.SimulationEnabled;
        device.SimulationOptions = request.SimulationOptions?.Trim() ?? "";
        device.OpcSecurityMode = request.OpcSecurityMode; device.OpcSecurityPolicy = request.OpcSecurityPolicy;
        if (request.ClearOpcPassword) device.OpcPasswordProtected = null;
        else if (request.OpcPassword is not null) device.OpcPasswordProtected = credentials.Protect(request.OpcPassword);
        return null;
    }
}
