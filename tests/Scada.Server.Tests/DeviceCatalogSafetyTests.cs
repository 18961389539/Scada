using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Scada.Core.Entities;
using Scada.Core.Interfaces;
using Scada.Core.Models;

namespace Scada.Server.Tests;

/// <summary>设备页五项改进中可由 HTTP 契约验证的部分：专用启停、删除影响、运行状态服务端筛选。</summary>
public sealed class DeviceCatalogSafetyTests(AuthorizationTests.Site site) : IClassFixture<AuthorizationTests.Site>
{
    [Fact]
    public async Task DisablingADeviceKeepsItsCriticalFlagAndStampsDisabledSince()
    {
        using var admin = await site.ClientAsync("admin");
        var name = "critical-" + Guid.NewGuid().ToString("N")[..8];
        using var created = await admin.PostAsJsonAsync("/api/devices", new
        {
            name,
            protocol = "ModbusTcp",
            host = "127.0.0.1",
            port = 1502,
            stationNumber = 1,
            byteOrder = "ABCD",
            pollIntervalMs = 1000,
            timeoutMs = 500,
            enabled = true,
            areaId = site.AreaA,
            critical = true
        });
        Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync());
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        var before = await admin.GetFromJsonAsync<JsonElement>($"/api/devices/{id}");
        var revision = before.GetProperty("revision").GetInt64();

        using var disabled = await admin.PostAsJsonAsync($"/api/devices/{id}/enabled", new { enabled = false, revision });
        Assert.Equal(HttpStatusCode.OK, disabled.StatusCode);

        var after = await admin.GetFromJsonAsync<JsonElement>($"/api/devices/{id}");
        Assert.False(after.GetProperty("enabled").GetBoolean());
        Assert.True(after.GetProperty("critical").GetBoolean(), "批量停用不得清掉关键设备标记");
        Assert.True(after.GetProperty("disabledSinceTs").GetInt64() > 0);

        // 带旧修订号的再次启停必须冲突，不能覆盖别人刚保存的配置。
        using var stale = await admin.PostAsJsonAsync($"/api/devices/{id}/enabled", new { enabled = true, revision });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
    }

    [Fact]
    public async Task BusPeersComeFromTheServerSideChannelIntersection()
    {
        using var admin = await site.ClientAsync("admin");
        var channelName = "bus-" + Guid.NewGuid().ToString("N")[..8];
        using var channel = await admin.PostAsJsonAsync("/api/channels", new
        {
            name = channelName,
            protocol = "ModbusTcp",
            host = "127.0.0.1",
            port = 1602
        });
        Assert.True(channel.IsSuccessStatusCode, await channel.Content.ReadAsStringAsync());
        var channelId = (await channel.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        var first = await CreateChannelDevice(admin, site.AreaA, channelId, 1, true);
        var second = await CreateChannelDevice(admin, site.AreaA, channelId, 2, true);
        await CreateChannelDevice(admin, site.AreaA, channelId, 3, false);

        var peers = await admin.GetFromJsonAsync<JsonElement[]>($"/api/devices/{first.Id}/bus-peers");
        var names = peers!.Select(item => item.GetProperty("name").GetString()).ToList();
        Assert.Single(names);
        Assert.Contains(second.Name, names);
    }

    private static async Task<(int Id, string Name)> CreateChannelDevice(
        HttpClient admin, int area, int channelId, byte station, bool enabled)
    {
        var name = "bus-peer-" + Guid.NewGuid().ToString("N")[..8];
        using var created = await admin.PostAsJsonAsync("/api/devices", new
        {
            name,
            protocol = "ModbusTcp",
            host = "127.0.0.1",
            port = 1602,
            stationNumber = station,
            byteOrder = "ABCD",
            pollIntervalMs = 1000,
            timeoutMs = 500,
            enabled,
            areaId = area,
            channelId
        });
        Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync());
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        return (id, name);
    }

    [Fact]
    public async Task DeleteImpactReportsTagCountAndBlockingReferences()
    {
        using var admin = await site.ClientAsync("admin");
        var name = "impact-" + Guid.NewGuid().ToString("N")[..8];
        using var created = await admin.PostAsJsonAsync("/api/devices", AuthorizationTests.Site.DeviceRequest(name, site.AreaA));
        Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync());
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        using var tagResponse = await admin.PostAsJsonAsync("/api/tags", site.TagBody(id, name + "-tag"));
        Assert.True(tagResponse.IsSuccessStatusCode, await tagResponse.Content.ReadAsStringAsync());
        var tagId = (await tagResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        using var rule = await admin.PostAsJsonAsync("/api/alarm-rules", new
        {
            tagId,
            type = "High",
            threshold = 10,
            level = "Warning",
            delaySec = 0,
            recoverDeadband = 0,
            enabled = true,
            message = name + "-rule"
        });
        Assert.True(rule.IsSuccessStatusCode, await rule.Content.ReadAsStringAsync());

        var impact = await admin.GetFromJsonAsync<JsonElement>($"/api/devices/{id}/delete-impact");
        Assert.Equal(id, impact.GetProperty("deviceId").GetInt32());
        Assert.Equal(1, impact.GetProperty("tagCount").GetInt32());
        var blocker = Assert.Single(impact.GetProperty("blockers").EnumerateArray().ToArray());
        Assert.Equal("configurationReferences", blocker.GetProperty("code").GetString());
        Assert.Equal(1, blocker.GetProperty("count").GetInt32());
        Assert.Contains("alarmRule", blocker.GetProperty("categories").EnumerateArray().Select(item => item.GetString()));
    }
}

/// <summary>运行状态筛选：状态来自同一份采集快照，服务端负责分页和总数。</summary>
public sealed class DeviceHealthFilterTests(DeviceHealthFilterTests.StatusSite site) : IClassFixture<DeviceHealthFilterTests.StatusSite>
{
    private const string SampledAtHeader = "X-Health-Sampled-At";
    private readonly DeviceHealthFilterTests.StatusSite StatusSiteInstance = site;

    [Fact]
    public async Task HealthFilterReturnsPageAndTotalFromOneSnapshot()
    {
        var status = (StatusStub)StatusSiteInstance.Services.GetRequiredService<ICollectorControl>();
        status.Statuses =
        [
            new(StatusSiteInstance.DeviceA, "A区设备", true, null, ScadaTime.NowMs(), 1, 1, 0, 0),
            new(StatusSiteInstance.DeviceB, "B区设备", false, "timeout", ScadaTime.NowMs(), 1, 1, 0, 0)
        ];
        using var admin = await StatusSiteInstance.ClientAsync("admin");

        using var online = await admin.GetAsync($"/api/devices?take=10&health=online&search={Uri.EscapeDataString("A区设备")}");
        online.EnsureSuccessStatusCode();
        Assert.Equal(1, Count(online));
        Assert.Equal(StatusSiteInstance.DeviceA, Assert.Single(await online.Content.ReadFromJsonAsync<JsonElement[]>() ?? []).GetProperty("id").GetInt32());
        Assert.True(long.Parse(Header(online, SampledAtHeader)) > 0);

        using var fault = await admin.GetAsync("/api/devices?take=1&health=fault");
        fault.EnsureSuccessStatusCode();
        Assert.Equal(1, Count(fault));
        var page = Assert.Single(await fault.Content.ReadFromJsonAsync<JsonElement[]>() ?? []);
        Assert.Equal(StatusSiteInstance.DeviceB, page.GetProperty("id").GetInt32());

        // 区域用户看不到 B 区设备：同一份故障快照按权限裁剪后计数为 0，而不是泄露设备名。
        using var areaUser = await StatusSiteInstance.ClientAsync("opA");
        using var scoped = await areaUser.GetAsync("/api/devices?take=10&health=fault");
        scoped.EnsureSuccessStatusCode();
        Assert.Equal(0, Count(scoped));
    }


    private static string Header(HttpResponseMessage response, string name)
    {
        Assert.True(response.Headers.TryGetValues(name, out var values), $"响应缺少 {name}");
        return values.Single();
    }

    private static int Count(HttpResponseMessage response) => int.Parse(Header(response, "X-Total-Count"));

    public sealed class StatusSite : AuthorizationTests.Site
    {
        protected override void ConfigureServices(IServiceCollection services)
        {
            services.RemoveAll<ICollectorControl>();
            services.AddSingleton<ICollectorControl, StatusStub>();
        }
    }

    public sealed class StatusStub : ICollectorControl
    {
        public IReadOnlyList<CollectorDeviceStatus> Statuses { get; set; } = [];
        public IReadOnlyList<CollectorDeviceStatus> GetStatuses() => Statuses;
        public Task<CommandExecutionResult> WriteAsync(int deviceId, Tag tag, double value, CancellationToken cancellationToken = default)
            => Task.FromResult(new CommandExecutionResult(false, "unused"));
        public void RequestReload() { }
    }
}