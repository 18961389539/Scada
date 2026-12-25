using Scada.Server.Auth;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Server.Devices.Commands;
using Scada.Server.Devices.Dtos;
using Scada.Server.Devices.Queries;
using Scada.Server.Endpoints;
using Scada.Server.Services;

namespace Scada.Server.Devices;

public static class DeviceEndpointRegistration
{
    public static void MapDeviceEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/devices").AddEndpointFilter<AuditFailuresFilter>();

        group.MapGet("/acquisition", DeviceQueries.ListAcquisitionAsync).RequireAuthorization();
        group.MapGet("/{id:int}/acquisition", DeviceQueries.GetAcquisitionAsync).RequireAuthorization();
        group.MapPost("/{id:int}/acquisition-path", DeviceAcquisitionCommands.SwitchPathAsync)
            .RequireAuthorization(AccessPolicies.Control).RequireControlSession();
        group.MapPost("/{id:int}/acquisition-path/auto", DeviceAcquisitionCommands.ResumeAutoPathAsync)
            .RequireAuthorization(AccessPolicies.Control).RequireControlSession();
        group.MapGet("/{id:int}/bus-peers", DeviceQueries.ListBusPeersAsync)
            .Produces<List<DeviceBusPeerInfo>>(StatusCodes.Status200OK).RequireAuthorization();
        group.MapGet("", DeviceQueries.ListAsync).Produces<List<Device>>(StatusCodes.Status200OK);
        group.MapGet("/{id:int}", DeviceQueries.GetAsync).Produces<Device>(StatusCodes.Status200OK);
        group.MapPost("", DeviceCommands.CreateAsync)
            .Produces<Device>(StatusCodes.Status201Created).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();
        group.MapPut("/{id:int}", DeviceCommands.UpdateAsync)
            .Produces<Device>(StatusCodes.Status200OK).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();
        // 专用启停：只改启用状态与停用时间。批量启停不再重提整份设备配置，关键设备标记不会被清掉。
        group.MapPost("/{id:int}/enabled", DeviceCommands.SetEnabledAsync)
            .Produces<Device>(StatusCodes.Status200OK).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();
        group.MapGet("/{id:int}/delete-impact", DeviceCommands.InspectDeleteImpactAsync)
            .Produces<DeviceDeleteImpact>(StatusCodes.Status200OK).RequireAuthorization(AccessPolicies.Configure);
        group.MapDelete("/{id:int}", DeviceCommands.DeleteAsync)
            .Produces(StatusCodes.Status204NoContent).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();
        group.MapPost("/{id:int}/test", DeviceCommands.TestAsync)
            .Produces<DeviceProbeResult>(StatusCodes.Status200OK).RequireAuthorization(AccessPolicies.Control).RequireControlSession();
        group.MapPost("/test-draft", DeviceCommands.TestDraftAsync)
            .Produces<DeviceProbeResult>(StatusCodes.Status200OK).RequireAuthorization(AccessPolicies.Control).RequireControlSession();
    }
}
