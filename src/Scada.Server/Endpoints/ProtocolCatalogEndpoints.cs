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
    bool Locked,
    string? Capability = null);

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

public sealed record DriverReconnectPolicyDto(
    bool Enabled,
    int MaxAttempts,
    int InitialDelayMs,
    int MaxDelayMs,
    double BackoffFactor,
    int StableResetMs);

/// <summary>驱动能力矩阵：前端按此动态显示配置项，配置校验按此拒绝驱动不支持的功能。</summary>
public sealed record DriverCapabilitiesDto(
    bool SupportsBatchRead,
    bool SupportsBatchWrite,
    bool SupportsSubscription,
    bool SupportsTimestamp,
    bool SupportsQualityCode,
    bool SupportsReconnect,
    bool SupportsSimulation,
    bool SupportsDiagnostics,
    int MaxAddressRange,
    int MaxBatchPoints,
    int RecommendedScanPeriodMs,
    int MaxReadRegisters,
    int MaxReadBits,
    int MaxReadBytes,
    int MaxReadBlocks,
    int MaxReadTags,
    bool SupportsText,
    bool SupportsImmediateRead,
    int ReadBackDelayMs,
    IReadOnlyList<string> SupportedPlatforms,
    int ConnectTimeoutMs,
    int ReadTimeoutMs,
    int WriteTimeoutMs,
    int MaxConcurrency,
    int MaxBatchSize,
    IReadOnlyList<TagDataType> SupportedDataTypes,
    IReadOnlyList<ByteOrder> SupportedByteOrders,
    DriverReconnectPolicyDto Reconnect)
{
    public static DriverCapabilitiesDto From(DriverCapabilities capabilities) => new(
        capabilities.SupportsBatchRead,
        capabilities.SupportsBatchWrite,
        capabilities.SupportsSubscription,
        capabilities.SupportsTimestamp,
        capabilities.SupportsQualityCode,
        capabilities.SupportsReconnect,
        capabilities.SupportsSimulation,
        capabilities.SupportsDiagnostics,
        capabilities.MaxAddressRange,
        capabilities.MaxBatchPoints,
        capabilities.RecommendedScanPeriodMs,
        capabilities.MaxReadRegisters,
        capabilities.MaxReadBits,
        capabilities.MaxReadBytes,
        capabilities.MaxReadBlocks,
        capabilities.MaxReadTags,
        capabilities.SupportsText,
        capabilities.SupportsImmediateRead,
        capabilities.ReadBackDelayMs,
        capabilities.SupportedPlatforms,
        capabilities.ConnectTimeoutMs,
        capabilities.ReadTimeoutMs,
        capabilities.WriteTimeoutMs,
        capabilities.MaxConcurrency,
        capabilities.MaxBatchSize,
        capabilities.SupportedDataTypes,
        capabilities.SupportedByteOrders,
        new DriverReconnectPolicyDto(
            capabilities.Reconnect.Enabled,
            capabilities.Reconnect.MaxAttempts,
            capabilities.Reconnect.InitialDelayMs,
            capabilities.Reconnect.MaxDelayMs,
            capabilities.Reconnect.BackoffFactor,
            capabilities.Reconnect.StableResetMs));
}

/// <summary>
/// 协议能力三级状态：<c>Configurable</c> 支持组态、<c>DriverInstalled</c> 已装驱动、
/// <c>OnlineVerified</c> 已联机验证（至少一台非仿真设备经真实采集轮询成功）。
/// 三级逐级收窄：可组态不代表有驱动（如未装 MMS 插件的 IEC 61850），有驱动也不代表现场联机验证过。
/// <see cref="Capabilities"/> 是该协议当前有效驱动的能力矩阵（插件已加载取插件声明，否则取内置声明）。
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
    long? LastVerifiedTs,
    DriverCapabilitiesDto Capabilities);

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
                var items = await LoadCapabilitiesAsync(http, dbFactory, collector, cancellationToken);
                return Results.Ok(items);
            })
            .RequireAuthorization(AccessPolicies.View)
            .WithSummary("List protocol capability levels and driver capability matrix");

        app.MapGet("/api/protocols/capabilities/{protocol}", async (
                string protocol,
                HttpContext http,
                IDbContextFactory<ConfigDbContext> dbFactory,
                ICollectorControl collector,
                CancellationToken cancellationToken) =>
            {
                if (!Enum.TryParse<ProtocolType>(protocol, ignoreCase: true, out var parsed) || !Enum.IsDefined(parsed))
                    return Results.NotFound();
                var items = await LoadCapabilitiesAsync(http, dbFactory, collector, cancellationToken);
                return Results.Ok(items.Single(x => x.Protocol == parsed.ToString()));
            })
            .RequireAuthorization(AccessPolicies.View)
            .Produces<ProtocolCapabilityItem>()
            .Produces(StatusCodes.Status404NotFound)
            .WithSummary("Get one protocol's capability level and driver capability matrix");
    }

    private static async Task<IReadOnlyList<ProtocolCapabilityItem>> LoadCapabilitiesAsync(
        HttpContext http,
        IDbContextFactory<ConfigDbContext> dbFactory,
        ICollectorControl collector,
        CancellationToken cancellationToken)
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
        return BuildCapabilities(devices, lastPollTs, availability, registrations);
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
            // 能力矩阵以当前有效驱动的声明为准：插件已覆盖时取插件声明，否则取内置目录声明。
            var capabilities = registration?.Capabilities ?? DriverCapabilityCatalog.For(protocol);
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
                lastVerifiedTs,
                DriverCapabilitiesDto.From(capabilities)));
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
        field.Locked,
        field.Capability);
}
