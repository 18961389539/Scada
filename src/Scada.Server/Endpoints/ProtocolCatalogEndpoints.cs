using Microsoft.EntityFrameworkCore;
using Scada.Collector;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Protocols;
using Scada.Data;
using Scada.Server.Auth;

namespace Scada.Server.Endpoints;

public sealed record ProtocolFieldDto(
    string Key,
    string Type,
    object Default,
    string? LabelKey,
    string? Label,
    IReadOnlyList<string>? Options,
    double? Min,
    double? Max,
    string? PlaceholderKey,
    string? Placeholder,
    string? HelpKey,
    string? Help,
    bool Locked);

public sealed record ProtocolCatalogItem(
    string Value,
    string? Label,
    string? LabelKey,
    int DefaultPort,
    bool HostPort,
    bool Credentials,
    IReadOnlyList<ProtocolFieldDto> Fields,
    string AddressPlaceholder,
    string? AddressPlaceholderKey,
    string? AddressHelpKey,
    string? NoticeKey);

/// <summary>
/// 协议能力三级状态：<c>Configurable</c> 支持组态、<c>DriverInstalled</c> 已装驱动、
/// <c>OnlineVerified</c> 已联机验证（至少一台非仿真设备经真实采集轮询成功）。
/// 三级逐级收窄：可组态不代表有驱动（如未装 MMS 插件的 IEC 61850），有驱动也不代表现场联机验证过。
/// </summary>
public sealed record ProtocolCapabilityItem(
    string Protocol,
    bool Configurable,
    bool DriverInstalled,
    string? DriverName,
    string? DriverSource,
    string? DriverVersion,
    bool OnlineVerified,
    int DeviceCount,
    int VerifiedDeviceCount,
    long? LastVerifiedTs);

public static class ProtocolCatalogEndpoints
{
    // 这些协议的表单在界面里直接写死（未经过 /api/protocols 提供字段元数据），但同样支持组态。
    private static readonly ProtocolType[] ClassicProtocols =
    [
        ProtocolType.ModbusTcp, ProtocolType.ModbusRtu, ProtocolType.ModbusAscii,
        ProtocolType.ModbusRtuOverTcp, ProtocolType.SiemensS7, ProtocolType.OpcUa
    ];

    public static void MapProtocolCatalogEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/protocols", () => Results.Ok(ProtocolCatalog.All.Select(From)))
            .RequireAuthorization(AccessPolicies.View)
            .WithSummary("List protocol form metadata sourced from IProtocolSpec");

        app.MapGet("/api/protocols/capabilities", async (
                HttpContext http,
                IDbContextFactory<ConfigDbContext> dbFactory,
                ICollectorControl collector,
                CancellationToken cancellationToken) =>
            {
                await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
                var rows = await db.Devices.AsNoTracking()
                    .Select(x => new { x.Id, x.Protocol, x.SimulationEnabled })
                    .ToListAsync(cancellationToken);
                var devices = rows.Select(x => (x.Id, x.Protocol, x.SimulationEnabled)).ToList();

                var lastPollTs = new Dictionary<int, long>();
                foreach (var status in collector.GetStatuses())
                    lastPollTs[status.DeviceId] = lastPollTs.TryGetValue(status.DeviceId, out var ts) ? Math.Max(ts, status.LastPollTs) : status.LastPollTs;

                var availability = http.RequestServices.GetService<IProtocolDriverAvailability>();
                var registrations = (http.RequestServices.GetService<IDeviceDriverFactory>() as DeviceDriverFactory)?.Snapshot().Drivers;
                return Results.Ok(BuildCapabilities(devices, lastPollTs, availability, registrations));
            })
            .RequireAuthorization(AccessPolicies.View)
            .WithSummary("List protocol capability levels: configurable, driver installed, online verified");
    }

    public static IReadOnlyList<ProtocolCapabilityItem> BuildCapabilities(
        IEnumerable<(int Id, ProtocolType Protocol, bool SimulationEnabled)> devices,
        IReadOnlyDictionary<int, long> lastPollTsByDevice,
        IProtocolDriverAvailability? drivers,
        IReadOnlyList<DriverRegistration>? registrations)
    {
        var deviceList = devices.ToList();
        var registrationsByProtocol = (registrations ?? []).GroupBy(x => x.Protocol).ToDictionary(g => g.Key, g => g.First());
        var result = new List<ProtocolCapabilityItem>();
        foreach (var protocol in Enum.GetValues<ProtocolType>().OrderBy(x => x))
        {
            registrationsByProtocol.TryGetValue(protocol, out var registration);
            var configurable = ProtocolCatalog.TryGet(protocol, out _) || ClassicProtocols.Contains(protocol);
            var driverInstalled = drivers?.IsDriverAvailable(protocol) ?? DeviceDriverFactory.BuiltInProtocols.Contains(protocol);
            // 仿真设备不连接现场，不计入联机验证。
            var realDevices = deviceList.Where(x => x.Protocol == protocol && !x.SimulationEnabled).ToList();
            var verified = realDevices.Where(x => lastPollTsByDevice.TryGetValue(x.Id, out var ts) && ts > 0).ToList();
            long? lastVerifiedTs = verified.Count == 0 ? null : verified.Max(x => lastPollTsByDevice[x.Id]);
            result.Add(new ProtocolCapabilityItem(
                protocol.ToString(),
                configurable,
                driverInstalled,
                registration?.Name,
                registration is null ? null : registration.IsPlugin ? "plugin" : "builtin",
                registration?.Version,
                verified.Count > 0,
                realDevices.Count,
                verified.Count,
                lastVerifiedTs));
        }
        return result;
    }

    public static ProtocolCatalogItem From(IProtocolSpec spec)
    {
        var form = spec.Form;
        return new(
            spec.Protocol.ToString(),
            form.Label,
            form.LabelKey,
            form.DefaultPort,
            spec.UsesHostPort,
            spec.UsesCredentials,
            form.Fields.Select(From).ToList(),
            form.AddressPlaceholder,
            form.AddressPlaceholderKey,
            form.AddressHelpKey,
            form.NoticeKey);
    }

    private static ProtocolFieldDto From(ProtocolFormField field) => new(
        field.Key,
        field.Type,
        field.Default,
        field.LabelKey,
        field.Label,
        field.Options,
        field.Min,
        field.Max,
        field.PlaceholderKey,
        field.Placeholder,
        field.HelpKey,
        field.Help,
        field.Locked);
}