using Microsoft.EntityFrameworkCore;
using Scada.Core;
using Scada.Core.Acquisition;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Protocols;
using Scada.Core.Security;
using Scada.Data;
using Scada.Engine.Acquisition;
using Scada.Server.Auth;
using Scada.Server.Devices.Dtos;
using Scada.Server.Devices.Validators;
using Scada.Server.Endpoints;
using Scada.Server.Services;

namespace Scada.Server.Devices.Commands;

public static class DeviceCommands
{
    public static async Task<IResult> CreateAsync(DeviceRequest request, HttpContext http,
        IDeviceCredentials credentials, IDbContextFactory<ConfigDbContext> contextFactory,
        DeviceCommandService deviceCommands, CancellationToken cancellationToken)
    {
        var areaId = request.AreaId ?? Area.DefaultId;
        if (await EndpointHelpers.RequireAreaAsync(http, areaId, Permission.Configure, $"创建设备：{request.Name}") is { } denied) return denied;
        var device = new Device
        {
            AreaId = areaId,
            Name = request.Name?.Trim() ?? "",
            Protocol = request.Protocol,
            Host = request.Host?.Trim() ?? "",
            Port = request.Port,
            ChannelId = request.ChannelId,
            StationNumber = request.StationNumber,
            ByteOrder = request.ByteOrder,
            PollIntervalMs = request.PollIntervalMs,
            TimeoutMs = request.TimeoutMs,
            Enabled = request.Enabled,
            Critical = request.Critical,
            DisabledSinceTs = request.Enabled ? 0 : ScadaTime.NowMs(),
            SerialPort = request.SerialPort?.Trim() ?? "", BaudRate = request.BaudRate, DataBits = request.DataBits,
            Parity = request.Parity, StopBits = request.StopBits, Cpu = request.Cpu, Rack = request.Rack, Slot = request.Slot
        };
        DeviceRules.ApplyStandbySettings(device, request);
        var credentialError = DeviceRules.ApplyOpcSettings(device, request, credentials);
        if (credentialError is not null)
            return EndpointHelpers.ValidationProblem(
                [EndpointHelpers.Issue("device.opc.password", nameof(request.OpcPassword), credentialError)]);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        // 审计行由 AuditInterceptor 在保存后自动写入（Device 实现了 IAuditedEntity）。
        var result = await deviceCommands.CreateAsync(db, device, cancellationToken);
        return result.Success
            ? Results.Created($"/api/devices/{device.Id}", device)
            : EndpointHelpers.ValidationProblem(result.Issues.Select(issue => issue.ToApiIssue()).ToArray(), result.Message);
    }

    public static async Task<IResult> UpdateAsync(int id, DeviceRequest request, HttpContext http,
        IDeviceCredentials credentials, IDbContextFactory<ConfigDbContext> contextFactory,
        DeviceCommandService deviceCommands, CancellationToken cancellationToken)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        var device = await db.Devices.IncludeAcquisitionPaths().FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (device is null) return Results.NotFound();
        if (await EndpointHelpers.RequireDeviceAsync(http, id, Permission.Configure, $"修改设备 #{id}") is { } denied) return denied;
        if (request.AreaId is int newArea && newArea != device.AreaId)
        {
            if (await EndpointHelpers.RequireAreaAsync(http, newArea, Permission.Configure, $"移动设备 #{id} 到区域 #{newArea}") is { } deniedMove) return deniedMove;
            if (!await db.Areas.AnyAsync(x => x.Id == newArea, cancellationToken))
                return EndpointHelpers.ValidationProblem(
                    [EndpointHelpers.Issue("device.area.notFound", nameof(request.AreaId), "区域不存在")]);
        }

        if (request.AreaId is int targetArea) device.AreaId = targetArea;
        var name = request.Name?.Trim() ?? "";
        var host = request.Host?.Trim() ?? "";
        // 重名检查统一在 DeviceCommandService 里做，这里不再先查一遍。
        device.Name = name;
        device.Protocol = request.Protocol;
        device.Host = host;
        device.Port = request.Port;
        device.ChannelId = request.ChannelId;
        device.StationNumber = request.StationNumber;
        device.ByteOrder = request.ByteOrder;
        device.PollIntervalMs = request.PollIntervalMs;
        device.TimeoutMs = request.TimeoutMs;
        if (device.Enabled && !request.Enabled) device.DisabledSinceTs = ScadaTime.NowMs();
        device.Enabled = request.Enabled;
        device.Critical = request.Critical;
        device.SerialPort = request.SerialPort?.Trim() ?? ""; device.BaudRate = request.BaudRate; device.DataBits = request.DataBits;
        device.Parity = request.Parity; device.StopBits = request.StopBits; device.Cpu = request.Cpu; device.Rack = request.Rack; device.Slot = request.Slot;
        DeviceRules.ApplyStandbySettings(device, request);
        var credentialError = DeviceRules.ApplyOpcSettings(device, request, credentials);
        if (credentialError is not null)
            return EndpointHelpers.ValidationProblem(
                [EndpointHelpers.Issue("device.opc.password", nameof(request.OpcPassword), credentialError)]);

        var result = await deviceCommands.UpdateAsync(db, device, cancellationToken, request.Revision);
        if (result.Error == DeviceCommandError.Conflict)
            return ApiProblem.Conflict(result.Message ?? Scada.Core.Configuration.ConfigRevision.ConflictMessage,
                result.Issues.Select(issue => issue.ToApiIssue()).ToArray());
        return result.Success
            ? Results.Ok(device)
            : EndpointHelpers.ValidationProblem(result.Issues.Select(issue => issue.ToApiIssue()).ToArray(), result.Message);
    }

    // 专用启停：只改启用状态与停用时间。批量启停不再重提整份设备配置，关键设备标记不会被清掉。
    public static async Task<IResult> SetEnabledAsync(int id, DeviceEnabledRequest request, HttpContext http,
        IDbContextFactory<ConfigDbContext> contextFactory, DeviceCommandService deviceCommands,
        CancellationToken cancellationToken)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        var device = await db.Devices.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (device is null) return Results.NotFound();
        if (await EndpointHelpers.RequireDeviceAsync(http, id, Permission.Configure, $"{(request.Enabled ? "启用" : "停用")}设备 #{id}") is { } denied) return denied;
        var result = await deviceCommands.SetEnabledAsync(db, device, request.Enabled, cancellationToken, request.Revision);
        if (result.Error == DeviceCommandError.Conflict)
            return ApiProblem.Conflict(result.Message ?? Scada.Core.Configuration.ConfigRevision.ConflictMessage,
                result.Issues.Select(issue => issue.ToApiIssue()).ToArray());
        return result.Success
            ? Results.Ok(device)
            : EndpointHelpers.ValidationProblem(result.Issues.Select(issue => issue.ToApiIssue()).ToArray(), result.Message);
    }

    // 删除影响预览：确认框必须先说清会删多少测点、哪些引用会阻止删除。
    public static async Task<IResult> InspectDeleteImpactAsync(int id, HttpContext http,
        IDbContextFactory<ConfigDbContext> contextFactory, DeviceCommandService deviceCommands,
        CancellationToken cancellationToken)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        var device = await db.Devices.IncludeAcquisitionPaths().FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (device is null) return Results.NotFound();
        if (await EndpointHelpers.RequireDeviceAsync(http, id, Permission.Configure, $"查看设备删除影响 #{id}") is { } denied) return denied;
        return Results.Ok(await deviceCommands.InspectDeleteImpactAsync(db, device, cancellationToken));
    }

    public static async Task<IResult> DeleteAsync(int id, HttpContext http,
        IDbContextFactory<ConfigDbContext> contextFactory, DeviceCommandService deviceCommands,
        CancellationToken cancellationToken)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        var device = await db.Devices.IncludeAcquisitionPaths().FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (device is null) return Results.NotFound();
        if (await EndpointHelpers.RequireDeviceAsync(http, id, Permission.Configure, $"删除设备 #{id}") is { } denied) return denied;
        var result = await deviceCommands.DeleteAsync(db, device, cancellationToken);
        if (result.Success) return Results.NoContent();
        return result.Error == DeviceCommandError.Conflict
            ? ApiProblem.Conflict(result.Message, result.Issues.Select(issue => issue.ToApiIssue()).ToArray())
            : EndpointHelpers.ValidationProblem(result.Issues.Select(issue => issue.ToApiIssue()).ToArray(), result.Message);
    }

    public static Task<IResult> TestAsync(int id, DeviceProbeRequest? request,
        IDbContextFactory<ConfigDbContext> contextFactory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        IDeviceDriverFactory driverFactory, IReadPlanBuilder planBuilder, ICollectorControl collector,
        GatewayCenterService gateways, HttpContext http, CancellationToken cancellationToken) =>
        GatewayEndpoints.Run(http, async () =>
        {
            await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
            var device = await db.Devices.AsNoTracking().IncludeAcquisitionPaths().FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
            if (device is null) return Results.NotFound();
            if (await EndpointHelpers.RequireDeviceAsync(http, id, Permission.Control, $"设备连通测试 #{id}") is { } denied) return denied;
            var paths = http.RequestServices.GetService<IDeviceAcquisitionPaths>() ?? PrimaryDeviceAcquisitionPaths.Instance;
            var live = paths.Apply(device);
            if (paths.Resolve(device).GatewayId != null)
                return Results.Ok(await gateways.EngineerAsync<DeviceProbeResult>(id, GatewayEngineeringOperation.Probe,
                    request ?? new DeviceProbeRequest(), http.User.GetUserId()!.Value, cancellationToken));
            if (DeviceHttp.Settings(http) is { LocalCollectionEnabled: false })
                return ApiProblem.Conflict(LocalCollection.DisabledMessage);
            try
            {
                return Results.Ok(await DeviceProbe.ReadAsync(live, request, driverFactory, planBuilder, cancellationToken, collector));
            }
            catch (ArgumentException ex) { return EndpointHelpers.BadRequest(ex.Message); }
        });

    public static async Task<IResult> TestDraftAsync(DeviceDraftTestRequest request, HttpContext http,
        IDeviceCredentials credentials, IDbContextFactory<ConfigDbContext> contextFactory,
        IDbContextFactory<RuntimeDbContext> runtimeFactory, IDeviceDriverFactory driverFactory,
        IReadPlanBuilder planBuilder, DeviceCommandService deviceCommands, CancellationToken cancellationToken)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        Device? stored = null;
        if (request.Id is int id)
            stored = await db.Devices.AsNoTracking().IncludeAcquisitionPaths().FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

        if (stored is not null)
        {
            // 编辑场景必须同时具备已保存设备所在区域的配置与控制权，避免借用其已保存凭据发起试连。
            if (await EndpointHelpers.RequireAreaAsync(http, stored.AreaId, Permission.Configure, $"测试设备 #{stored.Id}") is { } deniedStoredConfigure) return deniedStoredConfigure;
            if (await EndpointHelpers.RequireAreaAsync(http, stored.AreaId, Permission.Control, $"测试设备 #{stored.Id}") is { } deniedStoredControl) return deniedStoredControl;
        }

        if (stored is not null && (http.RequestServices.GetService<IDeviceAcquisitionPaths>() ?? PrimaryDeviceAcquisitionPaths.Instance).Resolve(stored).GatewayId != null)
            return EndpointHelpers.BadRequest("该设备由网关采集，请保存后通过网关诊断测试连接");

        var areaId = request.Device.AreaId ?? stored?.AreaId ?? Area.DefaultId;
        if (await EndpointHelpers.RequireAreaAsync(http, areaId, Permission.Configure, $"测试未保存设备：{request.Device.Name}") is { } deniedConfigure) return deniedConfigure;
        if (await EndpointHelpers.RequireAreaAsync(http, areaId, Permission.Control, $"测试未保存设备：{request.Device.Name}") is { } deniedControl) return deniedControl;

        if (DeviceHttp.Settings(http) is { LocalCollectionEnabled: false })
            return ApiProblem.Conflict(LocalCollection.DisabledMessage);

        var device = new Device
        {
            // 新设备尚无主键；试连探针校验要求正的设备号，这里用占位值且不落库。
            Id = request.Id ?? 1,
            AreaId = areaId,
            Name = request.Device.Name?.Trim() ?? "",
            Protocol = request.Device.Protocol,
            Host = request.Device.Host?.Trim() ?? "",
            Port = request.Device.Port,
            StationNumber = request.Device.StationNumber,
            ByteOrder = request.Device.ByteOrder,
            PollIntervalMs = request.Device.PollIntervalMs,
            TimeoutMs = request.Device.TimeoutMs,
            Enabled = request.Device.Enabled,
            Critical = request.Device.Critical,
            DisabledSinceTs = 0,
            SerialPort = request.Device.SerialPort?.Trim() ?? "", BaudRate = request.Device.BaudRate, DataBits = request.Device.DataBits,
            Parity = request.Device.Parity, StopBits = request.Device.StopBits, Cpu = request.Device.Cpu, Rack = request.Device.Rack, Slot = request.Device.Slot,
            ChannelId = request.Device.ChannelId
        };
        DeviceRules.ApplyStandbySettings(device, request.Device);
        var credentialError = DeviceRules.ApplyOpcSettings(device, request.Device, credentials);
        if (credentialError is not null)
            return EndpointHelpers.ValidationProblem(
                [EndpointHelpers.Issue("device.opc.password", nameof(request.Device.OpcPassword), credentialError)]);
        // 试连按通道端点发起：否则用户改了通道地址再点"测试"会打到旧地址。
        var channelIssues = await DeviceCommandService.ApplyChannelEndpointIssuesAsync(db, device, cancellationToken);
        if (channelIssues.Count > 0)
            return EndpointHelpers.ValidationProblem(channelIssues.Select(issue => issue.ToApiIssue()).ToArray());
        var standbyChannelIssues = await DeviceCommandService.ApplyStandbyChannelEndpointIssuesAsync(db, device, cancellationToken);
        if (standbyChannelIssues.Count > 0)
            return EndpointHelpers.ValidationProblem(standbyChannelIssues.Select(issue => issue.ToApiIssue()).ToArray());

        // 编辑时留空密码表示沿用已保存口令；试连也不要求用户重新输入。
        var usesCredentials = device.Protocol == ProtocolType.OpcUa
            || (ProtocolCatalog.TryGet(device.Protocol, out var spec) && spec.UsesCredentials);
        if (usesCredentials && device.OpcPasswordProtected is null && !request.Device.ClearOpcPassword && stored?.OpcPasswordProtected is not null)
            device.OpcPasswordProtected = stored.OpcPasswordProtected;

        var deviceIssues = ConfigurationValidator.DeviceIssues(device, DeviceHttp.Settings(http), DeviceHttp.Drivers(http));
        if (deviceIssues.Count > 0)
            return EndpointHelpers.ValidationProblem(deviceIssues.Select(issue => issue.ToApiIssue()).ToArray());

        try
        {
            if (request.Probe is null && (ProtocolCatalog.IsTextAddress(device.Protocol) || device.Protocol == ProtocolType.OpcUa))
                return Results.Ok(await DeviceProbe.ConnectAsync(device, driverFactory, cancellationToken));
            return Results.Ok(await DeviceProbe.ReadAsync(device, request.Probe, driverFactory, planBuilder, cancellationToken));
        }
        catch (ArgumentException ex)
        {
            return EndpointHelpers.BadRequest(ex.Message);
        }
    }
}
