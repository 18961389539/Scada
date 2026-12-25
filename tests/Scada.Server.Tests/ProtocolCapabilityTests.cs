using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Scada.Collector;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Protocols;
using Scada.Server.Endpoints;

namespace Scada.Server.Tests;

public sealed class ProtocolCapabilityTests
{
    private sealed class FakeAvailability(params ProtocolType[] installed) : IProtocolDriverAvailability
    {
        public bool IsDriverAvailable(ProtocolType protocol) => installed.Contains(protocol);
    }

    private static DriverRegistration Registration(ProtocolType protocol, bool plugin = false, DriverCapabilities? capabilities = null) =>
        new(protocol, protocol + "Driver", "1.0.0", plugin, plugin ? "/plugins/x.dll" : null, false, capabilities ?? DriverCapabilityCatalog.For(protocol));

    [Fact]
    public void DriverCapabilityCatalog_DeclaresCompleteMatrixForEveryBuiltInProtocol()
    {
        foreach (var protocol in Enum.GetValues<ProtocolType>())
        {
            Assert.True(DriverCapabilityCatalog.BuiltIn.ContainsKey(protocol), $"{protocol} 未在能力目录声明");
            var c = DriverCapabilityCatalog.For(protocol);
            Assert.InRange(c.RecommendedScanPeriodMs, 100, 600000);
            Assert.True(c.MaxBatchPoints > 0, $"{protocol} 最大批量点数必须大于 0");
            Assert.True(c.MaxAddressRange >= 0, $"{protocol} 最大地址范围不能为负");
            Assert.True(c.SupportsReconnect, $"{protocol} 内置驱动由采集循环断线重连");
            Assert.True(c.SupportsSimulation, $"{protocol} 内置驱动支持仿真运行");
            Assert.True(c.SupportsDiagnostics, $"{protocol} 内置驱动支持采集诊断");
            Assert.False(c.SupportsBatchWrite, $"{protocol} 写入接口按单测点下发，不得声明批量写");
            Assert.True(c.MaxReadTags > 0);
            Assert.InRange(c.ConnectTimeoutMs, 1, DriverSdkContract.MaxTimeoutMs);
            Assert.InRange(c.ReadTimeoutMs, 1, DriverSdkContract.MaxTimeoutMs);
            Assert.InRange(c.WriteTimeoutMs, 1, DriverSdkContract.MaxTimeoutMs);
            Assert.InRange(c.MaxConcurrency, 1, DriverSdkContract.MaxConcurrencyLimit);
            Assert.InRange(c.MaxBatchSize, 1, DriverSdkContract.MaxBatchSizeLimit);
            Assert.NotNull(c.Reconnect);
            Assert.NotEmpty(c.SupportedDataTypes);
            Assert.NotEmpty(c.SupportedByteOrders);
        }
    }

    [Fact]
    public void DriverCapabilityCatalog_DeclaresProtocolSpecificCapabilities()
    {
        var modbus = DriverCapabilityCatalog.For(ProtocolType.ModbusTcp);
        Assert.True(modbus.SupportsBatchRead);
        Assert.False(modbus.SupportsSubscription);
        Assert.False(modbus.SupportsTimestamp);
        Assert.False(modbus.SupportsQualityCode);
        Assert.Equal(65535, modbus.MaxAddressRange);
        Assert.Equal(125, modbus.MaxBatchPoints);
        Assert.Equal(1000, modbus.RecommendedScanPeriodMs);

        var s7 = DriverCapabilityCatalog.For(ProtocolType.SiemensS7);
        Assert.True(s7.SupportsBatchRead);
        Assert.Equal(65535, s7.MaxAddressRange);
        Assert.Equal(200, s7.MaxBatchPoints);
        Assert.Equal(500, s7.RecommendedScanPeriodMs);

        var opcUa = DriverCapabilityCatalog.For(ProtocolType.OpcUa);
        Assert.False(opcUa.SupportsBatchRead);
        Assert.True(opcUa.SupportsTimestamp);
        Assert.True(opcUa.SupportsQualityCode);
        Assert.Equal(0, opcUa.MaxAddressRange);
        Assert.Equal(100, opcUa.MaxBatchPoints);
        Assert.Equal(500, opcUa.RecommendedScanPeriodMs);

        foreach (var protocol in new[] { ProtocolType.Mqtt, ProtocolType.SparkplugB, ProtocolType.BacnetIp, ProtocolType.Dnp3 })
            Assert.True(DriverCapabilityCatalog.For(protocol).SupportsSubscription, $"{protocol} 应声明订阅");
        Assert.True(DriverCapabilityCatalog.For(ProtocolType.Mqtt).SupportsTimestamp);
        Assert.True(DriverCapabilityCatalog.For(ProtocolType.SparkplugB).SupportsTimestamp);
        Assert.True(DriverCapabilityCatalog.For(ProtocolType.BacnetIp).SupportsQualityCode);
        Assert.Equal(4_194_302, DriverCapabilityCatalog.For(ProtocolType.BacnetIp).MaxAddressRange);

        foreach (var protocol in new[] { ProtocolType.Iec104, ProtocolType.Dnp3, ProtocolType.OpcDa, ProtocolType.Iec61850 })
        {
            Assert.True(DriverCapabilityCatalog.For(protocol).SupportsTimestamp, $"{protocol} 应声明时间戳");
            Assert.True(DriverCapabilityCatalog.For(protocol).SupportsQualityCode, $"{protocol} 应声明质量码");
        }
        Assert.Equal(16_777_215, DriverCapabilityCatalog.For(ProtocolType.Iec104).MaxAddressRange);
        Assert.Equal(65535, DriverCapabilityCatalog.For(ProtocolType.Dnp3).MaxAddressRange);
        Assert.Contains("windows", DriverCapabilityCatalog.For(ProtocolType.OpcDa).SupportedPlatforms, StringComparer.OrdinalIgnoreCase);

        // IEC 61850 报告订阅由插件声明；未安装插件时兜底声明不得误报为支持订阅。
        Assert.False(DriverCapabilityCatalog.For(ProtocolType.Iec61850).SupportsSubscription);
    }

    [Fact]
    public void BuildCapabilities_ExposesEffectiveDriverCapabilityMatrix()
    {
        var pluginCaps = DriverCapabilityCatalog.For(ProtocolType.Iec61850) with
        {
            SupportsBatchRead = true,
            SupportsBatchWrite = true,
            SupportsSubscription = true,
            SupportsTimestamp = true,
            SupportsQualityCode = true,
            MaxAddressRange = 1024,
            MaxBatchPoints = 16,
            RecommendedScanPeriodMs = 250
        };
        var registrations = new[] { Registration(ProtocolType.Iec61850, plugin: true, capabilities: pluginCaps) };

        var items = ProtocolCatalogEndpoints.BuildCapabilities([], new Dictionary<int, long>(), null, registrations);
        var iec = items.Single(x => x.Protocol == nameof(ProtocolType.Iec61850));
        Assert.Equal(DriverCapabilitiesDto.From(pluginCaps), iec.Capabilities);

        // 没有注册信息时（如内置协议或驱动未装）回退到内置能力目录声明。
        var fallback = ProtocolCatalogEndpoints.BuildCapabilities([], new Dictionary<int, long>(), null, null)
            .Single(x => x.Protocol == nameof(ProtocolType.ModbusTcp));
        Assert.Equal(DriverCapabilitiesDto.From(DriverCapabilityCatalog.For(ProtocolType.ModbusTcp)), fallback.Capabilities);
    }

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

        // 列表接口携带每个协议的驱动能力矩阵。
        var capabilities = modbus.GetProperty("capabilities");
        Assert.True(capabilities.GetProperty("supportsBatchRead").GetBoolean());
        Assert.False(capabilities.GetProperty("supportsBatchWrite").GetBoolean());
        Assert.False(capabilities.GetProperty("supportsSubscription").GetBoolean());
        Assert.False(capabilities.GetProperty("supportsTimestamp").GetBoolean());
        Assert.False(capabilities.GetProperty("supportsQualityCode").GetBoolean());
        Assert.True(capabilities.GetProperty("supportsReconnect").GetBoolean());
        Assert.True(capabilities.GetProperty("supportsSimulation").GetBoolean());
        Assert.True(capabilities.GetProperty("supportsDiagnostics").GetBoolean());
        Assert.Equal(65535, capabilities.GetProperty("maxAddressRange").GetInt32());
        Assert.Equal(125, capabilities.GetProperty("maxBatchPoints").GetInt32());
        Assert.Equal(1000, capabilities.GetProperty("recommendedScanPeriodMs").GetInt32());
        Assert.Equal(3000, capabilities.GetProperty("connectTimeoutMs").GetInt32());
        Assert.Equal(1, capabilities.GetProperty("maxConcurrency").GetInt32());
        Assert.True(capabilities.GetProperty("reconnect").GetProperty("enabled").GetBoolean());
        Assert.Contains("UInt16", capabilities.GetProperty("supportedDataTypes").EnumerateArray().Select(x => x.GetString()));
    }

    [Fact]
    public async Task SingleProtocolCapabilitiesEndpoint_ReturnsMatrixAndValidatesProtocol()
    {
        using var anonymous = site.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/protocols/capabilities/SiemensS7")).StatusCode);

        var admin = await site.ClientAsync("admin");
        var response = await admin.GetAsync("/api/protocols/capabilities/SiemensS7");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var item = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(nameof(ProtocolType.SiemensS7), item.GetProperty("protocol").GetString());
        Assert.True(item.GetProperty("capabilities").GetProperty("supportsBatchRead").GetBoolean());
        Assert.Equal(200, item.GetProperty("capabilities").GetProperty("maxBatchPoints").GetInt32());
        Assert.Equal(500, item.GetProperty("capabilities").GetProperty("recommendedScanPeriodMs").GetInt32());

        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/api/protocols/capabilities/NotAProtocol")).StatusCode);
    }

    [Fact]
    public async Task ProtocolsCatalogEndpoint_MarksCapabilityDependentFields()
    {
        var admin = await site.ClientAsync("admin");
        var items = await admin.GetFromJsonAsync<JsonElement[]>("/api/protocols");
        Assert.NotNull(items);
        var byName = items!.ToDictionary(x => x.GetProperty("value").GetString()!);
        var bacnetFields = byName[nameof(ProtocolType.BacnetIp)].GetProperty("fields").EnumerateArray()
            .ToDictionary(x => x.GetProperty("key").GetString()!, x => x);
        Assert.Equal("subscription", bacnetFields["useCov"].GetProperty("capability").GetString());
        Assert.Equal("subscription", bacnetFields["covLifetimeSec"].GetProperty("capability").GetString());

        var dnp3Fields = byName[nameof(ProtocolType.Dnp3)].GetProperty("fields").EnumerateArray()
            .ToDictionary(x => x.GetProperty("key").GetString()!, x => x);
        Assert.Equal("timestamp", dnp3Fields["deviceTimeUtc"].GetProperty("capability").GetString());
        Assert.Equal("subscription", dnp3Fields["enableUnsolicited"].GetProperty("capability").GetString());
    }
}
