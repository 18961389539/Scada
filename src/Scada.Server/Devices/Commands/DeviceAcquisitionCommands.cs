using Scada.Core.Acquisition;
using Scada.Core.Enums;
using Scada.Core.Security;
using Scada.Engine.Acquisition;
using Scada.Server.Auth;
using Scada.Server.Devices.Dtos;
using Scada.Server.Endpoints;

namespace Scada.Server.Devices.Commands;

public static class DeviceAcquisitionCommands
{
    public static async Task<IResult> SwitchPathAsync(int id, DeviceAcquisitionPathRequest request, HttpContext http,
        DeviceAcquisitionPathService paths, CancellationToken cancellationToken)
    {
        if (await EndpointHelpers.RequireDeviceAsync(http, id, Permission.Control, $"切换设备采集路径 #{id}") is { } denied) return denied;
        try
        {
            var user = http.User.Identity?.Name ?? "user";
            if (request.PathId is int pathId)
                await paths.SwitchManualAsync(id, pathId, request.Reason ?? "", user, cancellationToken);
            else if (request.Path is AcquisitionPathKind kind)
                await paths.SwitchManualAsync(id, kind, request.Reason ?? "", user, cancellationToken);
            else throw new InvalidOperationException("请指定要切换的采集路径");
            return Results.Ok();
        }
        catch (InvalidOperationException ex)
        {
            return EndpointHelpers.ValidationProblem([EndpointHelpers.Issue("device.acquisition.switch", "path", ex.Message)]);
        }
    }

    public static async Task<IResult> ResumeAutoPathAsync(int id, HttpContext http,
        DeviceAcquisitionPathService paths, CancellationToken cancellationToken)
    {
        if (await EndpointHelpers.RequireDeviceAsync(http, id, Permission.Control, $"恢复设备采集自动回切 #{id}") is { } denied) return denied;
        try
        {
            var user = http.User.Identity?.Name ?? "user";
            await paths.ResumeAutoAsync(id, user, cancellationToken);
            return Results.Ok();
        }
        catch (InvalidOperationException ex)
        {
            return EndpointHelpers.ValidationProblem([EndpointHelpers.Issue("device.acquisition.resume", "path", ex.Message)]);
        }
    }
}
