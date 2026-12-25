using Microsoft.EntityFrameworkCore;
using Scada.Core;
using Scada.Core.Acquisition;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Engine.Acquisition;
using Scada.Server.Auth;
using Scada.Server.Devices.Dtos;
using Scada.Server.Devices.Mappers;
using Scada.Server.Devices.Validators;
using Scada.Server.Endpoints;
using Scada.Server.Infrastructure.Authorization;

namespace Scada.Server.Devices.Queries;

public static class DeviceQueries
{
    public static async Task<IResult> ListAcquisitionAsync(HttpContext http, IDeviceAcquisitionPaths paths,
        IDbContextFactory<ConfigDbContext> configFactory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        CancellationToken cancellationToken)
    {
        var access = await http.GetAccessAsync();
        await using var db = await configFactory.CreateDbContextAsync(cancellationToken);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(cancellationToken);
        var devices = await db.Devices.AsNoTracking().IncludeAcquisitionPaths()
            .WhereAreaVisible(access, x => x.AreaId, Permission.View)
            .OrderBy(x => x.Id).ToListAsync(cancellationToken);
        var states = await runtime.DeviceAcquisitionStates.AsNoTracking().ToDictionaryAsync(x => x.DeviceId, cancellationToken);
        return Results.Ok(devices.Select(device => DeviceMapper.ToAcquisitionInfo(device, paths, states.GetValueOrDefault(device.Id))));
    }

    public static async Task<IResult> GetAcquisitionAsync(int id, HttpContext http, IDeviceAcquisitionPaths paths,
        IDbContextFactory<ConfigDbContext> configFactory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        CancellationToken cancellationToken)
    {
        if (await EndpointHelpers.RequireDeviceAsync(http, id, Permission.View, $"查看设备采集路径 #{id}") is { } denied) return denied;
        await using var db = await configFactory.CreateDbContextAsync(cancellationToken);
        var device = await db.Devices.AsNoTracking().IncludeAcquisitionPaths().SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (device is null) return Results.NotFound();
        await using var runtime = await runtimeFactory.CreateDbContextAsync(cancellationToken);
        var state = await runtime.DeviceAcquisitionStates.AsNoTracking().SingleOrDefaultAsync(x => x.DeviceId == id, cancellationToken);
        return Results.Ok(DeviceMapper.ToAcquisitionInfo(device, paths, state));
    }

    // 切换采集路径前的影响范围：由服务端按主/备路径的通道求交集，避免前端只拿当前页设备估算。
    public static async Task<IResult> ListBusPeersAsync(int id, HttpContext http,
        IDbContextFactory<ConfigDbContext> contextFactory, CancellationToken cancellationToken)
    {
        if (await EndpointHelpers.RequireDeviceAsync(http, id, Permission.View, $"查看设备总线影响范围 #{id}") is { } denied) return denied;
        var access = await http.GetAccessAsync();
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        var devices = await db.Devices.AsNoTracking().IncludeAcquisitionPaths()
            .WhereAreaVisible(access, x => x.AreaId, Permission.View)
            .OrderBy(x => x.Id).ToListAsync(cancellationToken);
        var device = devices.FirstOrDefault(x => x.Id == id);
        if (device is null) return Results.NotFound();
        var channels = DeviceRules.BusChannelIds(device);
        var peers = devices
            .Where(x => x.Id != id && x.Enabled && DeviceRules.BusChannelIds(x).Overlaps(channels))
            .Select(x => new DeviceBusPeerInfo(x.Id, x.Name))
            .ToList();
        return Results.Ok(peers);
    }

    public static async Task<IResult> ListAsync(string? search, string? protocol, string? enabled,
        string? health, int? gatewayId, int? skip, int? take, string? sort, string? order,
        HttpContext http, IDbContextFactory<ConfigDbContext> contextFactory, ICollectorControl collector,
        CancellationToken cancellationToken)
    {
        var access = await http.GetAccessAsync();
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        var paths = http.RequestServices.GetService<IDeviceAcquisitionPaths>() ?? PrimaryDeviceAcquisitionPaths.Instance;
        // take 省略时保持原行为：一次返回调用方可见的全部设备，已有 list() 不用改。
        if (take is not int requestedTake)
        {
            var visible = await db.Devices.AsNoTracking().IncludeAcquisitionPaths()
                .WhereAreaVisible(access, x => x.AreaId, Permission.View)
                .OrderBy(x => x.Id).ToListAsync(cancellationToken);
            if (gatewayId is int unpagedGateway)
                visible = visible.Where(x => paths.Resolve(x).GatewayId == unpagedGateway).ToList();
            foreach (var device in visible) DeviceRules.StampListRoute(device, paths, gatewayId);
            return Results.Ok(visible);
        }

        var scoped = db.Devices.AsNoTracking().IncludeAcquisitionPaths().AsQueryable();
        if (access.AreasWith(Permission.View) is { } areas)
        {
            if (areas.Count == 0)
            {
                http.Response.Headers["X-Total-Count"] = "0";
                http.Response.Headers["X-Device-Protocols"] = "";
                return Results.Ok(Array.Empty<Device>());
            }
        }
        scoped = scoped.WhereAreaVisible(access, x => x.AreaId, Permission.View);

        var protocols = await scoped.Select(x => x.Protocol).Distinct().ToListAsync(cancellationToken);
        http.Response.Headers["X-Device-Protocols"] = string.Join(',',
            protocols.Select(item => item.ToString()).OrderBy(item => item, StringComparer.Ordinal));

        var filtered = scoped;
        if (!string.IsNullOrWhiteSpace(search))
        {
            var keyword = search.Trim();
            filtered = filtered.Where(x =>
                x.Name.Contains(keyword) ||
                x.Host.Contains(keyword) ||
                x.SerialPort.Contains(keyword) ||
                x.OpcEndpointUrl.Contains(keyword) ||
                x.Port.ToString().Contains(keyword));
        }

        if (!DeviceRules.IsAll(protocol))
        {
            if (Enum.TryParse(protocol, ignoreCase: false, out ProtocolType parsedProtocol) && parsedProtocol.ToString() == protocol)
                filtered = filtered.Where(x => x.Protocol == parsedProtocol);
            else
                filtered = filtered.Where(_ => false);
        }

        if (!DeviceRules.IsAll(enabled))
        {
            if (enabled == "enabled") filtered = filtered.Where(x => x.Enabled);
            else if (enabled == "disabled") filtered = filtered.Where(x => !x.Enabled);
            else filtered = filtered.Where(_ => false);
        }

        if (gatewayId is int gateway)
            filtered = filtered.UsingGateway(gateway);

        IReadOnlyList<Device> page;
        int total;
        var healthFilter = DeviceRules.IsAll(health) ? null : health;
        Dictionary<int, CollectorDeviceStatus>? statuses = null;
        if (healthFilter is not null)
        {
            // 过滤与计数共用同一次采集状态读取：两套快照会让当前页和 X-Total-Count 对不上。
            statuses = collector.GetStatuses().ToDictionary(x => x.DeviceId);
            var sampledAt = statuses.Count == 0 ? 0 : statuses.Values.Max(x => x.StatusTs ?? 0);
            http.Response.Headers["X-Health-Sampled-At"] =
                (sampledAt > 0 ? sampledAt : ScadaTime.NowMs()).ToString();
        }
        if (gatewayId is int activeGateway)
        {
            var matches = DeviceRules.FilterByActiveGateway(
                await DeviceRules.OrderDevices(filtered, sort, order).ToListAsync(cancellationToken), paths, activeGateway);
            if (healthFilter is not null)
                matches = matches.Where(x => DeviceRules.MatchesHealthFilter(statuses!.GetValueOrDefault(x.Id), healthFilter)).ToList();
            total = matches.Count;
            var pageSize = Math.Clamp(requestedTake, 1, 500);
            page = matches.Skip(Math.Max(0, skip ?? 0)).Take(pageSize).ToList();
        }
        else if (healthFilter is not null)
        {
            var matches = await DeviceRules.OrderDevices(filtered, sort, order).ToListAsync(cancellationToken);
            matches = matches.Where(x => DeviceRules.MatchesHealthFilter(statuses!.GetValueOrDefault(x.Id), healthFilter)).ToList();
            total = matches.Count;
            var pageSize = Math.Clamp(requestedTake, 1, 500);
            page = matches.Skip(Math.Max(0, skip ?? 0)).Take(pageSize).ToList();
            foreach (var device in page) DeviceRules.StampListRoute(device, paths, null);
        }
        else
        {
            total = await filtered.CountAsync(cancellationToken);
            var pageSize = Math.Clamp(requestedTake, 1, 500);
            page = await DeviceRules.OrderDevices(filtered, sort, order)
                .Skip(Math.Max(0, skip ?? 0))
                .Take(pageSize)
                .ToListAsync(cancellationToken);
            foreach (var device in page) DeviceRules.StampListRoute(device, paths, null);
        }
        http.Response.Headers["X-Total-Count"] = total.ToString();
        return Results.Ok(page);
    }

    public static async Task<IResult> GetAsync(int id, HttpContext http,
        IDbContextFactory<ConfigDbContext> contextFactory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        CancellationToken cancellationToken)
    {
        var access = await http.GetAccessAsync();
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        var device = await db.Devices.AsNoTracking().IncludeAcquisitionPaths().FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        return device is null || !access.Has(Permission.View, device.AreaId) ? Results.NotFound() : Results.Ok(device);
    }
}
