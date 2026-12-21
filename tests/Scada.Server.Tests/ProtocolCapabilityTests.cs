using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Scada.Collector;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Server.Endpoints;

namespace Scada.Server.Tests;

public sealed class ProtocolCapabilityTests
{
    private sealed class FakeAvailability(params ProtocolType[] installed) : IProtocolDriverAvailability
    {
        public bool IsDriverAvailable(ProtocolType protocol) => installed.Contains(protocol);
    }

    private static DriverRegistration Registration(ProtocolType protocol, bool plugin = false) =>
        new(protocol, protocol + "Driver", "1.0.0", plugin, plugin ? "/plugins/x.dll" : null, false, DriverCapabilities.Default);

    [Fact]
    public void BuildCapabilities_DistinguishesConfigurableDriverInstalledAndOnlineVerified()
    {
        var devices = new (int Id, ProtocolType Protocol, bool SimulationEnabled)[]
        {
            (1, ProtocolType.ModbusTcp, false),
            (2, ProtocolType.ModbusTcp, true),
            (3, ProtocolType.Mqtt, false),
            (4, ProtocolType.Iec61850, false),
        };
        var lastPoll = new Dictionary<int, long> { [1] = 1_700_000_000_000, [2] = 1_700_000_000_500, [3] = 0, [4] = 0 };
        var availability = new FakeAvailability(ProtocolType.ModbusTcp, ProtocolType.Mqtt);
        var registrations = new[]
        {
            Registration(ProtocolType.ModbusTcp),
            Registration(ProtocolType.Mqtt),
        };

        var items = ProtocolCatalogEndpoints.BuildCapabilities(devices, lastPoll, availability, registrations);
        var byProtocol = items.ToDictionary(x => x.Protocol);

        Assert.Equal(Enum.GetValues<ProtocolType>().Select(x => x.ToString()).OrderBy(x => x), byProtocol.Keys.OrderBy(x => x));
        Assert.All(items, x => Assert.True(x.Configurable, $"{x.Protocol} 应支持组态"));

        var modbus = byProtocol[nameof(ProtocolType.ModbusTcp)];
        Assert.True(modbus.DriverInstalled);
        Assert.Equal("ModbusTcpDriver", modbus.DriverName);
        Assert.Equal("builtin", modbus.DriverSource);
        Assert.True(modbus.OnlineVerified);
        Assert.Equal(1, modbus.DeviceCount); // 仿真设备不计入
        Assert.Equal(1, modbus.VerifiedDeviceCount);
        Assert.Equal(1_700_000_000_000, modbus.LastVerifiedTs);

        var mqtt = byProtocol[nameof(ProtocolType.Mqtt)];
        Assert.True(mqtt.Configurable);
        Assert.True(mqtt.DriverInstalled);
        Assert.False(mqtt.OnlineVerified); // 已装驱动但从未轮询成功
        Assert.Equal(1, mqtt.DeviceCount);
        Assert.Equal(0, mqtt.VerifiedDeviceCount);
        Assert.Null(mqtt.LastVerifiedTs);

        var iec = byProtocol[nameof(ProtocolType.Iec61850)];
        Assert.True(iec.Configurable); // 可预配置
        Assert.False(iec.DriverInstalled); // 未装 MMS 插件
        Assert.False(iec.OnlineVerified);
        Assert.Null(iec.DriverName);
        Assert.Equal(1, iec.DeviceCount);
    }

    [Fact]
    public void BuildCapabilities_PluginDriverReportsPluginSource()
    {
        var availability = new FakeAvailability(ProtocolType.Iec61850);
        var registrations = new[] { Registration(ProtocolType.Iec61850, plugin: true) };
        var items = ProtocolCatalogEndpoints.BuildCapabilities([], new Dictionary<int, long>(), availability, registrations);
        var iec = items.Single(x => x.Protocol == nameof(ProtocolType.Iec61850));
        Assert.True(iec.DriverInstalled);
        Assert.Equal("plugin", iec.DriverSource);
        Assert.Equal("Iec61850Driver", iec.DriverName);
        Assert.False(iec.OnlineVerified);

        // 缺少插件目录/注册表时回退到内置驱动的可用性，不把 IEC 61850 误报为已装。
        var fallback = ProtocolCatalogEndpoints.BuildCapabilities([], new Dictionary<int, long>(), null, null).ToDictionary(x => x.Protocol);
        Assert.True(fallback[nameof(ProtocolType.ModbusTcp)].DriverInstalled);
        Assert.False(fallback[nameof(ProtocolType.Iec61850)].DriverInstalled);
    }
}

public sealed class ProtocolCapabilityEndpointTests(AuthorizationTests.Site site) : IClassFixture<AuthorizationTests.Site>
{
    [Fact]
    public async Task CapabilitiesEndpoint_RequiresViewPermissionAndListsAllProtocols()
    {
        using var anonymous = site.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/protocols/capabilities")).StatusCode);

        var admin = await site.ClientAsync("admin");
        var response = await admin.GetAsync("/api/protocols/capabilities");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var items = await response.Content.ReadFromJsonAsync<JsonElement[]>();
        Assert.NotNull(items);
        Assert.Equal(Enum.GetValues<ProtocolType>().Length, items!.Length);

        var byName = items.ToDictionary(x => x.GetProperty("protocol").GetString()!);
        var modbus = byName[nameof(ProtocolType.ModbusTcp)];
        Assert.True(modbus.GetProperty("configurable").GetBoolean());
        Assert.True(modbus.GetProperty("driverInstalled").GetBoolean());
        Assert.True(modbus.GetProperty("onlineVerified").ValueKind is JsonValueKind.True or JsonValueKind.False);
        Assert.True(modbus.TryGetProperty("deviceCount", out _));
        Assert.True(modbus.TryGetProperty("verifiedDeviceCount", out _));
        Assert.True(modbus.TryGetProperty("lastVerifiedTs", out _));

        var iec = byName[nameof(ProtocolType.Iec61850)];
        Assert.True(iec.GetProperty("configurable").GetBoolean());
        Assert.False(iec.GetProperty("driverInstalled").GetBoolean());
        Assert.False(iec.GetProperty("onlineVerified").GetBoolean());
    }
}