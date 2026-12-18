using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scada.Data;

namespace Scada.Server.Tests;

// 文本地址协议：设备参数 JSON 与地址校验经 API 生效，并完整进入工程包导出/导入。
// 该类的用例共享一个工程库并做导出/导入往返；与其它测试类并行时会争用同名临时模板和端口，固定为串行集合。
[CollectionDefinition("ProtocolDeviceApi", DisableParallelization = true)]
public sealed class ProtocolDeviceApiCollection : ICollectionFixture<AuthorizationTests.Site> { }

[Collection("ProtocolDeviceApi")]
public sealed class ProtocolDeviceApiTests
{
    private readonly AuthorizationTests.Site _site;
    public ProtocolDeviceApiTests(AuthorizationTests.Site site) => _site = site;


    [Fact]
    public async Task ProtocolCatalogIsServedFromIProtocolSpec()
    {
        var admin = await _site.ClientAsync("admin");
        var items = await admin.GetFromJsonAsync<JsonElement[]>("/api/protocols");
        Assert.NotNull(items);
        var names = items!.Select(x => x.GetProperty("value").GetString()).ToArray();
        Assert.Equal(new[] { "Mqtt", "SparkplugB", "MitsubishiMc", "OmronFins", "Iec104", "BacnetIp", "OpcDa", "Iec61850", "EtherNetIp", "Inovance", "Xinje", "Delta", "Dnp3", "Keyence" }, names);
        var mqtt = items.First(x => x.GetProperty("value").GetString() == "Mqtt");
        Assert.Equal(1883, mqtt.GetProperty("defaultPort").GetInt32());
        Assert.True(mqtt.GetProperty("hostPort").GetBoolean());
        Assert.True(mqtt.GetProperty("credentials").GetBoolean());
        Assert.Equal("protocols.mqttJsonTopicMapping", mqtt.GetProperty("labelKey").GetString());
        var keys = mqtt.GetProperty("fields").EnumerateArray().Select(x => x.GetProperty("key").GetString()).ToArray();
        Assert.Contains("clientId", keys);
        Assert.Contains("qos", keys);
        var anonymous = _site.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/protocols")).StatusCode);
    }


    public static TheoryData<string, int, string, string, string> Protocols => new()
    {
        // protocol, port, options, valid address, invalid address
        { "Mqtt", 1883, "{\"qos\":1}", "plant/a|$.v;w=plant/a/set", "plant/#" },
        { "MitsubishiMc", 5000, "{\"format\":\"Ascii\",\"transport\":\"Udp\"}", "D100", "Q100" },
        { "OmronFins", 9600, "{\"transport\":\"Udp\",\"destNode\":10,\"sourceNode\":20}", "D100", "CIO10.16" },
        { "Iec104", 2404, "{\"commonAddress\":7,\"commandMode\":\"Direct\"}", "M_ME_NC:3001;cmd=C_SE_NC:6001", "M_ME_NC:3001" },
        { "BacnetIp", 47808, "{\"deviceInstance\":1234,\"useCov\":true}", "AV:10;pri=12", "AV:10;pri=6" },
        { "OpcDa", 0, "{\"progId\":\"Kepware.KEPServerEX.V6\"}", "Channel1.Device1.Tag1", " Channel1" },
        { "Iec61850", 102, "{}", "IED1LD0/GGIO1.SP.SPCSO1.setVal", "IED1LD0/GGIO1.XX.SPCSO1" },
        { "SparkplugB", 1883, "{\"groupId\":\"G\",\"edgeNodeId\":\"N\",\"deviceId\":\"D\"}", "Inputs/Temp", " bad" },
        { "Inovance", 502, "{\"series\":\"H3U\",\"transport\":\"Tcp\"}", "D10", "W0" },
        { "Xinje", 502, "{\"series\":\"XC\",\"transport\":\"Tcp\"}", "D10", "SM0" },
        { "Delta", 502, "{\"series\":\"DVP\",\"transport\":\"Tcp\"}", "D10", "SM0" },
    };

    private static async Task<JsonElement> Ok(HttpResponseMessage r)
    {
        Assert.True(r.IsSuccessStatusCode, $"{r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
        return await r.Content.ReadFromJsonAsync<JsonElement>();
    }

    private object Device(string name, string protocol, int port, string options) => new
    {
        name, protocol, host = "127.0.0.1", port, stationNumber = 1, byteOrder = "ABCD", pollIntervalMs = 1000, timeoutMs = 500, enabled = false,
        areaId = _site.AreaA, protocolOptions = options
    };

    private static object TagBody(int deviceId, string name, string address) => new
    {
        deviceId, name, area = "Address", nodeId = address, address = 0, dataType = "Float", scale = 1.0, offset = 0.0, writable = true, archiveMode = "None", deadband = 0.0, archivePeriodSec = 600
    };

    private static object BatchTag(string name, int address) => new
    {
        name, area = "HoldingRegister", address, dataType = "Float", scale = 1.0, offset = 0.0, writable = false, archiveMode = "OnChange", deadband = 0.0, archivePeriodSec = 600
    };

    [Fact]
    public async Task BatchTagCreationIsAtomicAndRejectsInvalidRows()
    {
        var admin = await _site.ClientAsync("admin");
        var u = Guid.NewGuid().ToString("N")[..5];
        var deviceId = (await Ok(await admin.PostAsJsonAsync("/api/devices", Device("批量设备" + u, "ModbusTcp", 1502, "")))).GetProperty("id").GetInt32();

        var created = await Ok(await admin.PostAsJsonAsync("/api/tags/batch", new { deviceId, tags = new[] { BatchTag("批" + u + "-1", 10), BatchTag("批" + u + "-2", 12), BatchTag("批" + u + "-3", 14) } }));
        Assert.Equal(3, created.GetProperty("created").GetInt32());
        var tags = await admin.GetFromJsonAsync<JsonElement[]>($"/api/tags?deviceId={deviceId}");
        Assert.Equal(3, tags!.Length);

        // 重名和非法地址都必须整体拒绝，不能留下部分测点。
        var duplicate = await admin.PostAsJsonAsync("/api/tags/batch", new { deviceId, tags = new[] { BatchTag("批" + u + "-4", 20), BatchTag("批" + u + "-4", 22) } });
        Assert.Equal(HttpStatusCode.BadRequest, duplicate.StatusCode);
        var duplicateBody = await duplicate.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("tag.name.duplicateInBatch", duplicateBody.GetProperty("issues")[0].GetProperty("code").GetString());

        var invalid = await admin.PostAsJsonAsync("/api/tags/batch", new { deviceId, tags = new[] { BatchTag("批" + u + "-5", 30), BatchTag("批" + u + "-6", 70000) } });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var invalidBody = await invalid.Content.ReadFromJsonAsync<JsonElement>();
        var invalidIssues = invalidBody.GetProperty("issues").EnumerateArray().ToArray();
        Assert.Single(invalidIssues);
        Assert.Equal(2, invalidIssues[0].GetProperty("row").GetInt32());
        Assert.Equal("address", invalidIssues[0].GetProperty("field").GetString());
        Assert.Equal("tag.address.range", invalidIssues[0].GetProperty("code").GetString());

        // 一次返回多行问题：不再让用户改一条、提交、再看下一条。
        var multi = await admin.PostAsJsonAsync("/api/tags/batch", new { deviceId, tags = new[] { BatchTag("", 40), BatchTag("批" + u + "-7", 70000) } });
        var multiIssues = (await multi.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("issues").EnumerateArray().ToArray();
        Assert.Contains(multiIssues, issue => issue.GetProperty("row").GetInt32() == 1 && issue.GetProperty("field").GetString() == "name");
        Assert.Contains(multiIssues, issue => issue.GetProperty("row").GetInt32() == 2 && issue.GetProperty("field").GetString() == "address");
        Assert.Equal(3, (await admin.GetFromJsonAsync<JsonElement[]>($"/api/tags?deviceId={deviceId}"))!.Length);
    }

    [Fact]
    public async Task BatchTagCreationRejectsAddressOverlap()
    {
        var admin = await _site.ClientAsync("admin");
        var u = Guid.NewGuid().ToString("N")[..5];
        var deviceId = (await Ok(await admin.PostAsJsonAsync("/api/devices", Device("重叠设备" + u, "ModbusTcp", 1502, "")))).GetProperty("id").GetInt32();
        await Ok(await admin.PostAsJsonAsync("/api/tags/batch", new { deviceId, tags = new[] { BatchTag("批" + u + "-ok", 10) } }));
        var overlap = await admin.PostAsJsonAsync("/api/tags/batch", new { deviceId, tags = new[] { BatchTag("批" + u + "-hit", 11) } });
        Assert.Equal(HttpStatusCode.BadRequest, overlap.StatusCode);
        var body = await overlap.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("tag.address.overlap", body.GetProperty("issues")[0].GetProperty("code").GetString());
        Assert.Single((await admin.GetFromJsonAsync<JsonElement[]>($"/api/tags?deviceId={deviceId}"))!);
        var inBatch = await admin.PostAsJsonAsync("/api/tags/batch", new { deviceId, tags = new[] { BatchTag("批" + u + "-a", 30), BatchTag("批" + u + "-b", 31) } });
        Assert.Equal(HttpStatusCode.BadRequest, inBatch.StatusCode);
        Assert.Single((await admin.GetFromJsonAsync<JsonElement[]>($"/api/tags?deviceId={deviceId}"))!);
    }

    [Fact]
    public async Task DraftDeviceTestConnectsWithFormValuesAndRequiresControlPermission()
    {
        var admin = await _site.ClientAsync("admin");
        var u = Guid.NewGuid().ToString("N")[..5];
        object Draft(string name) => new
        {
            name, protocol = "ModbusTcp", host = "127.0.0.1", port = 1, stationNumber = 1, byteOrder = "ABCD",
            pollIntervalMs = 1000, timeoutMs = 300, enabled = false, areaId = _site.AreaA, protocolOptions = ""
        };

        var response = await admin.PostAsJsonAsync("/api/devices/test-draft", new { id = (int?)null, device = Draft("试连" + u) });
        var result = await Ok(response);
        Assert.False(result.GetProperty("connected").GetBoolean());
        Assert.False(string.IsNullOrWhiteSpace(result.GetProperty("message").GetString()));
        // 试连不落库。
        var devices = await admin.GetFromJsonAsync<JsonElement[]>("/api/devices");
        Assert.DoesNotContain(devices!, x => x.GetProperty("name").GetString() == "试连" + u);

        // 只有配置权、没有控制权的角色不能借用试连接口探测任意地址。
        var configureOnly = await _site.ClientAsync("cfgA");
        Assert.Equal(HttpStatusCode.Forbidden, (await configureOnly.PostAsJsonAsync("/api/devices/test-draft", new { id = (int?)null, device = Draft("越权" + u) })).StatusCode);
    }

    [Theory]
    [MemberData(nameof(Protocols))]
    public async Task DeviceAndTagValidationAndProjectRoundTrip(string protocol, int port, string options, string address, string invalid)
    {
        var admin = await _site.ClientAsync("admin");
        var u = Guid.NewGuid().ToString("N")[..5];
        var bad = await admin.PostAsJsonAsync("/api/devices", Device("坏参数" + u, protocol, port, "{\"nope\":1}"));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var id = (await Ok(await admin.PostAsJsonAsync("/api/devices", Device(protocol + u, protocol, port, options)))).GetProperty("id").GetInt32();
        var badTag = await admin.PostAsJsonAsync("/api/tags", TagBody(id, "坏地址" + u, invalid));
        Assert.Equal(HttpStatusCode.BadRequest, badTag.StatusCode);
        var wrongArea = await admin.PostAsJsonAsync("/api/tags", new { deviceId = id, name = "错区" + u, area = "HoldingRegister", address = 0, dataType = "Float", scale = 1.0, offset = 0.0, archiveMode = "None", deadband = 0.0, archivePeriodSec = 600 });
        Assert.Equal(HttpStatusCode.BadRequest, wrongArea.StatusCode);
        await Ok(await admin.PostAsJsonAsync("/api/tags", TagBody(id, "点" + u, address)));

        var package = JsonNode.Parse(await (await admin.GetAsync("/api/project/export")).Content.ReadAsStringAsync())!.AsObject();
        var device = package["sections"]!["devices"]!.AsArray().OfType<JsonObject>().Single(x => x["key"]!.GetValue<string>() == protocol + u);
        Assert.Equal(options, device["data"]!["protocolOptions"]!.GetValue<string>());

        var target = new AuthorizationTests.Site(); await target.InitializeAsync();
        try
        {
            var other = await target.ClientAsync("admin");
            var preview = await Ok(await other.PostAsJsonAsync("/api/project/import/preview", new { package, resolution = "Skip" }));
            Assert.Empty(preview.GetProperty("errors").EnumerateArray());
            await Ok(await other.PostAsJsonAsync("/api/project/import", new { package, resolution = "Skip", baseSha = preview.GetProperty("baseSha").GetString(), previewToken = preview.GetProperty("previewToken").GetString() }));
            await using var db = await target.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>().CreateDbContextAsync();
            var imported = await db.Devices.SingleAsync(x => x.Name == protocol + u);
            Assert.Equal(options, imported.ProtocolOptions);
            Assert.Equal(address, (await db.Tags.SingleAsync(x => x.DeviceId == imported.Id)).NodeId);
        }
        finally { await target.DisposeAsync(); }
    }

    [Fact]
    public async Task Iec61850CanBeSavedDisabledButCannotBeEnabled()
    {
        var admin = await _site.ClientAsync("admin");
        var u = Guid.NewGuid().ToString("N")[..5];
        var id = (await Ok(await admin.PostAsJsonAsync("/api/devices", Device("iec" + u, "Iec61850", 102, "{}")))).GetProperty("id").GetInt32();
        var reports = await admin.PutAsJsonAsync($"/api/devices/{id}", new
        {
            name = "iec" + u, protocol = "Iec61850", host = "127.0.0.1", port = 102, stationNumber = 1, byteOrder = "ABCD",
            pollIntervalMs = 1000, timeoutMs = 500, enabled = false, areaId = _site.AreaA, protocolOptions = """{"useReports":true}"""
        });
        Assert.Equal(HttpStatusCode.BadRequest, reports.StatusCode);
        Assert.Contains("使用报告尚未接入", await reports.Content.ReadAsStringAsync());
        var enabled = await admin.PutAsJsonAsync($"/api/devices/{id}", new
        {
            name = "iec" + u, protocol = "Iec61850", host = "127.0.0.1", port = 102, stationNumber = 1, byteOrder = "ABCD",
            pollIntervalMs = 1000, timeoutMs = 500, enabled = true, areaId = _site.AreaA, protocolOptions = "{}"
        });
        Assert.Equal(HttpStatusCode.BadRequest, enabled.StatusCode);
        // 文案由 Iec61850Spec.NotInstalledMessage 维护，断言常量而不是手抄一句话：
        // 插件化改造后这句话已经改过一次，手抄的副本没跟着改，用例就一直红着。
        Assert.Contains(Scada.Core.Protocols.Iec61850Spec.NotInstalledMessage, await enabled.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task CriticalDeviceFlagRoundTripsThroughApi()
    {
        var admin = await _site.ClientAsync("admin");
        var name = "critical-" + Guid.NewGuid().ToString("N")[..8];
        var created = await Ok(await admin.PostAsJsonAsync("/api/devices", new
        {
            name, protocol = "ModbusTcp", host = "127.0.0.1", port = 1502, stationNumber = 1, byteOrder = "ABCD",
            pollIntervalMs = 1000, timeoutMs = 500, enabled = false, critical = true, areaId = _site.AreaA
        }));
        Assert.True(created.GetProperty("critical").GetBoolean());
        var id = created.GetProperty("id").GetInt32();
        var devices = await admin.GetFromJsonAsync<JsonElement[]>("/api/devices");
        Assert.NotNull(devices);
        var listed = devices!.Single(x => x.GetProperty("id").GetInt32() == id);
        Assert.True(listed.GetProperty("critical").GetBoolean());
        var updated = await Ok(await admin.PutAsJsonAsync($"/api/devices/{id}", new
        {
            name, protocol = "ModbusTcp", host = "127.0.0.1", port = 1502, stationNumber = 1, byteOrder = "ABCD",
            pollIntervalMs = 1000, timeoutMs = 500, enabled = false, critical = false, areaId = _site.AreaA,
            revision = created.GetProperty("revision").GetInt64()
        }));
        Assert.False(updated.GetProperty("critical").GetBoolean());
    }
}
