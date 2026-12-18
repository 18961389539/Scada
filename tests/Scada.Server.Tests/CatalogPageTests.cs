using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Data;

namespace Scada.Server.Tests;

public sealed class CatalogPageTests(AuthorizationTests.Site site) : IClassFixture<AuthorizationTests.Site>
{
    [Fact]
    public async Task DevicePageFiltersInTheDatabaseAndKeepsTheUnpagedList()
    {
        using var admin = await site.ClientAsync("admin");
        var name = "Case" + Guid.NewGuid().ToString("N");
        var other = "page-" + Guid.NewGuid().ToString("N");
        await CreateDevice(admin, name, site.AreaA);
        await CreateDevice(admin, other, site.AreaA);

        using var page = await admin.GetAsync("/api/devices?take=1&skip=0");
        page.EnsureSuccessStatusCode();
        var total = Count(page);
        var first = await page.Content.ReadFromJsonAsync<JsonElement[]>();
        Assert.True(total > 1);
        Assert.Single(first!);

        using var next = await admin.GetAsync("/api/devices?take=1&skip=1");
        next.EnsureSuccessStatusCode();
        Assert.Equal(total, Count(next));
        var second = Assert.Single(await next.Content.ReadFromJsonAsync<JsonElement[]>() ?? []);
        Assert.NotEqual(first![0].GetProperty("id").GetInt32(), second.GetProperty("id").GetInt32());

        using var found = await admin.GetAsync("/api/devices?take=20&search=" + Uri.EscapeDataString(name));
        found.EnsureSuccessStatusCode();
        Assert.Equal(1, Count(found));
        var match = Assert.Single(await found.Content.ReadFromJsonAsync<JsonElement[]>() ?? []);
        Assert.Equal(name, match.GetProperty("name").GetString());

        using var wrongCase = await admin.GetAsync("/api/devices?take=20&search=" + Uri.EscapeDataString(name.ToLowerInvariant()));
        wrongCase.EnsureSuccessStatusCode();
        Assert.Equal(0, Count(wrongCase));
        Assert.Empty(await wrongCase.Content.ReadFromJsonAsync<JsonElement[]>() ?? []);

        using var sorted = await admin.GetAsync("/api/devices?take=2&sort=name&order=descending&protocol=ModbusTcp&enabled=disabled");
        sorted.EnsureSuccessStatusCode();
        Assert.True(Count(sorted) > 1);
        var sortedItems = await sorted.Content.ReadFromJsonAsync<JsonElement[]>() ?? [];
        Assert.Equal(2, sortedItems.Length);
        Assert.True(string.CompareOrdinal(sortedItems[0].GetProperty("name").GetString(), sortedItems[1].GetProperty("name").GetString()) >= 0);

        using var protocols = await admin.GetAsync("/api/devices?take=1");
        protocols.EnsureSuccessStatusCode();
        var names = Header(protocols, "X-Device-Protocols").Split(',', StringSplitOptions.RemoveEmptyEntries);
        Assert.Contains("ModbusTcp", names);
        Assert.Equal(names.OrderBy(item => item, StringComparer.Ordinal), names);

        using var all = await admin.GetAsync("/api/devices");
        all.EnsureSuccessStatusCode();
        Assert.False(all.Headers.Contains("X-Total-Count") || all.Content.Headers.Contains("X-Total-Count"));
        var listed = await all.Content.ReadFromJsonAsync<JsonElement[]>() ?? [];
        Assert.Equal(total, listed.Length);
        Assert.Contains(listed, item => item.GetProperty("name").GetString() == name);
        Assert.Contains(listed, item => item.GetProperty("name").GetString() == other);
    }

    [Fact]
    public async Task DevicePageHidesDevicesOutsideTheCallerAreas()
    {
        using var admin = await site.ClientAsync("admin");
        using var areaUser = await site.ClientAsync("opA");
        var hidden = "hidden-" + Guid.NewGuid().ToString("N");
        await CreateDevice(admin, hidden, site.AreaB);

        using var adminPage = await admin.GetAsync("/api/devices?take=1&search=" + Uri.EscapeDataString(hidden));
        using var areaPage = await areaUser.GetAsync("/api/devices?take=1&search=" + Uri.EscapeDataString(hidden));
        adminPage.EnsureSuccessStatusCode();
        areaPage.EnsureSuccessStatusCode();
        Assert.Equal(1, Count(adminPage));
        Assert.Equal(0, Count(areaPage));
        Assert.Empty(await areaPage.Content.ReadFromJsonAsync<JsonElement[]>() ?? []);

        using var adminAll = await admin.GetAsync("/api/devices?take=1");
        using var areaAll = await areaUser.GetAsync("/api/devices?take=1");
        Assert.True(Count(areaAll) < Count(adminAll));
    }

    [Fact]
    public async Task AlarmRulePageReturnsOneRuleAndKeepsTheUnpagedList()
    {
        using var admin = await site.ClientAsync("admin");
        var firstMessage = "rule-" + Guid.NewGuid().ToString("N");
        var secondMessage = "rule-" + Guid.NewGuid().ToString("N");
        await CreateRule(admin, site.TagA, firstMessage, 10);
        await CreateRule(admin, site.TagA, secondMessage, 20);

        using var page = await admin.GetAsync("/api/alarm-rules?take=1&skip=0");
        page.EnsureSuccessStatusCode();
        var total = Count(page);
        Assert.True(total > 1);
        Assert.Single(await page.Content.ReadFromJsonAsync<JsonElement[]>() ?? []);

        using var byTag = await admin.GetAsync("/api/alarm-rules?take=2&sort=tagName&order=ascending");
        byTag.EnsureSuccessStatusCode();
        Assert.Equal(2, (await byTag.Content.ReadFromJsonAsync<JsonElement[]>() ?? []).Length);
        using var byMessage = await admin.GetAsync("/api/alarm-rules?take=2&sort=message&order=descending&state=enabled&category=Process");
        byMessage.EnsureSuccessStatusCode();
        var messages = await byMessage.Content.ReadFromJsonAsync<JsonElement[]>() ?? [];
        Assert.Equal(2, messages.Length);
        Assert.True(string.CompareOrdinal(messages[0].GetProperty("message").GetString(), messages[1].GetProperty("message").GetString()) >= 0);

        using var found = await admin.GetAsync("/api/alarm-rules?take=10&search=" + Uri.EscapeDataString(firstMessage));
        found.EnsureSuccessStatusCode();
        Assert.Equal(1, Count(found));
        Assert.Equal(firstMessage, Assert.Single(await found.Content.ReadFromJsonAsync<JsonElement[]>() ?? []).GetProperty("message").GetString());

        using var all = await admin.GetAsync("/api/alarm-rules");
        all.EnsureSuccessStatusCode();
        var listed = await all.Content.ReadFromJsonAsync<JsonElement[]>() ?? [];
        Assert.Equal(total, listed.Length);
        Assert.Contains(listed, item => item.GetProperty("message").GetString() == firstMessage);
        Assert.Contains(listed, item => item.GetProperty("message").GetString() == secondMessage);
    }

    [Fact]
    public async Task TagPageSortsByNameBeforePaging()
    {
        using var admin = await site.ClientAsync("admin");
        var prefix = "sort-" + Guid.NewGuid().ToString("N")[..8];
        // 建点顺序 z → m → a，让 id 升序与名称升序相反：若实现先分页后排序，升序首页会拿到 z 而不是 a。
        await CreateTag(admin, site.DeviceA, prefix + "-z");
        await CreateTag(admin, site.DeviceA, prefix + "-m");
        await CreateTag(admin, site.DeviceA, prefix + "-a");

        using var asc = await admin.GetAsync($"/api/tags?take=1&skip=0&sort=name&order=asc&search={Uri.EscapeDataString(prefix)}");
        asc.EnsureSuccessStatusCode();
        Assert.Equal(3, Count(asc));
        Assert.Equal(prefix + "-a", Assert.Single(await asc.Content.ReadFromJsonAsync<JsonElement[]>() ?? []).GetProperty("name").GetString());

        using var second = await admin.GetAsync($"/api/tags?take=1&skip=1&sort=name&order=asc&search={Uri.EscapeDataString(prefix)}");
        second.EnsureSuccessStatusCode();
        Assert.Equal(prefix + "-m", Assert.Single(await second.Content.ReadFromJsonAsync<JsonElement[]>() ?? []).GetProperty("name").GetString());

        using var desc = await admin.GetAsync($"/api/tags?take=1&skip=0&sort=name&order=desc&search={Uri.EscapeDataString(prefix)}");
        desc.EnsureSuccessStatusCode();
        Assert.Equal(prefix + "-z", Assert.Single(await desc.Content.ReadFromJsonAsync<JsonElement[]>() ?? []).GetProperty("name").GetString());

        // 不传 sort/order 时仍保留原有的全量返回，供导出与引用检查等不翻页的调用方使用。
        using var all = await admin.GetAsync("/api/tags?search=" + Uri.EscapeDataString(prefix));
        all.EnsureSuccessStatusCode();
        Assert.Equal(3, (await all.Content.ReadFromJsonAsync<JsonElement[]>() ?? []).Length);
    }

    [Fact]
    public async Task TagPageAppliesQualityFiltersAndAbnormalRankBeforePaging()
    {
        using var admin = await site.ClientAsync("admin");
        var prefix = "quality-" + Guid.NewGuid().ToString("N")[..8];
        var goodId = await CreateTag(admin, site.DeviceA, prefix + "-good");
        var badId = await CreateTag(admin, site.DeviceA, prefix + "-bad");
        await CreateTag(admin, site.DeviceA, prefix + "-stale");

        var cache = site.Services.GetRequiredService<IRealtimeCache>();
        cache.Set(new TagValue(goodId, 1, TagQuality.Good, ScadaTime.NowMs()));
        cache.Set(new TagValue(badId, 2, TagQuality.Bad, ScadaTime.NowMs()));

        using var good = await admin.GetAsync($"/api/tags?take=10&quality=good&search={Uri.EscapeDataString(prefix)}");
        good.EnsureSuccessStatusCode();
        Assert.Equal(1, Count(good));
        Assert.Equal(2, int.Parse(Header(good, "X-Abnormal-Count")));
        Assert.Equal(goodId, Assert.Single(await good.Content.ReadFromJsonAsync<JsonElement[]>() ?? []).GetProperty("id").GetInt32());

        using var abnormal = await admin.GetAsync($"/api/tags?take=10&quality=abnormal&search={Uri.EscapeDataString(prefix)}");
        abnormal.EnsureSuccessStatusCode();
        Assert.Equal(2, Count(abnormal));
        Assert.DoesNotContain(await abnormal.Content.ReadFromJsonAsync<JsonElement[]>() ?? [], item => item.GetProperty("id").GetInt32() == goodId);

        // 有活动 Critical 报警的测点即使质量是 Good，也要排在异常质量之前。
        await using (var runtime = await site.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>().CreateDbContextAsync())
        {
            runtime.AlarmEvents.Add(new AlarmEvent { TagId = goodId, Level = AlarmLevel.Critical, StartTs = ScadaTime.NowMs(), Message = "critical" });
            await runtime.SaveChangesAsync();
        }

        using var ranked = await admin.GetAsync($"/api/tags?take=1&sort=abnormal&search={Uri.EscapeDataString(prefix)}");
        ranked.EnsureSuccessStatusCode();
        Assert.Equal(3, Count(ranked));
        Assert.Equal(2, int.Parse(Header(ranked, "X-Abnormal-Count")));
        Assert.Equal(goodId, Assert.Single(await ranked.Content.ReadFromJsonAsync<JsonElement[]>() ?? []).GetProperty("id").GetInt32());
    }

    [Fact]
    public async Task TagPageCanSkipAbnormalAggregate()
    {
        using var admin = await site.ClientAsync("admin");
        var prefix = "no-abnormal-" + Guid.NewGuid().ToString("N")[..8];
        var goodId = await CreateTag(admin, site.DeviceA, prefix + "-good");
        var badId = await CreateTag(admin, site.DeviceA, prefix + "-bad");
        var cache = site.Services.GetRequiredService<IRealtimeCache>();
        cache.Set(new TagValue(goodId, 1, TagQuality.Good, ScadaTime.NowMs()));
        cache.Set(new TagValue(badId, 2, TagQuality.Bad, ScadaTime.NowMs()));

        using var skipped = await admin.GetAsync($"/api/tags?take=10&includeAbnormal=false&search={Uri.EscapeDataString(prefix)}");
        skipped.EnsureSuccessStatusCode();
        Assert.Equal(2, Count(skipped));
        Assert.Equal(0, int.Parse(Header(skipped, "X-Abnormal-Count")));

        using var included = await admin.GetAsync($"/api/tags?take=10&search={Uri.EscapeDataString(prefix)}");
        included.EnsureSuccessStatusCode();
        Assert.Equal(1, int.Parse(Header(included, "X-Abnormal-Count")));
    }

    [Fact]
    public async Task TagPageSeparatesBadQualityStaleAndMissingCounts()
    {
        using var admin = await site.ClientAsync("admin");
        var prefix = "anomaly-" + Guid.NewGuid().ToString("N")[..8];
        var goodId = await CreateTag(admin, site.DeviceA, prefix + "-good");
        var staleId = await CreateTag(admin, site.DeviceA, prefix + "-stale");
        await CreateTag(admin, site.DeviceA, prefix + "-missing");
        var cache = site.Services.GetRequiredService<IRealtimeCache>();
        cache.Set(new TagValue(goodId, 1, TagQuality.Good, ScadaTime.NowMs()));
        cache.Set(new TagValue(staleId, 2, TagQuality.Good, ScadaTime.NowMs() - 60_000));

        using var all = await admin.GetAsync($"/api/tags?take=10&search={Uri.EscapeDataString(prefix)}");
        Assert.Equal(1, int.Parse(Header(all, "X-Abnormal-Count")));
        Assert.Equal(0, int.Parse(Header(all, "X-Bad-Quality-Count")));
        Assert.Equal(1, int.Parse(Header(all, "X-Stale-Count")));
        Assert.Equal(1, int.Parse(Header(all, "X-Missing-Count")));

        using var stale = await admin.GetAsync($"/api/tags?take=10&state=stale&search={Uri.EscapeDataString(prefix)}");
        Assert.Equal(staleId, Assert.Single(await stale.Content.ReadFromJsonAsync<JsonElement[]>() ?? []).GetProperty("id").GetInt32());
        using var missing = await admin.GetAsync($"/api/tags?take=10&state=missing&search={Uri.EscapeDataString(prefix)}");
        Assert.Single(await missing.Content.ReadFromJsonAsync<JsonElement[]>() ?? []);

        using var summary = await admin.GetAsync($"/api/tags/anomaly-summary?groupBy=device&search={Uri.EscapeDataString(prefix)}");
        summary.EnsureSuccessStatusCode();
        var group = Assert.Single(await summary.Content.ReadFromJsonAsync<JsonElement[]>() ?? []);
        Assert.Equal(3, group.GetProperty("total").GetInt32());
        Assert.Equal(0, group.GetProperty("badQuality").GetInt32());
        Assert.Equal(1, group.GetProperty("stale").GetInt32());
        Assert.Equal(1, group.GetProperty("missing").GetInt32());
    }

    private static async Task CreateDevice(HttpClient admin, string name, int area)
    {
        using var response = await admin.PostAsJsonAsync("/api/devices", AuthorizationTests.Site.DeviceRequest(name, area));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private static async Task<int> CreateTag(HttpClient admin, int deviceId, string name)
    {
        using var response = await admin.PostAsJsonAsync("/api/tags", new
        {
            deviceId,
            name,
            area = "HoldingRegister",
            address = 0,
            dataType = "Float",
            scale = 1.0,
            offset = 0.0,
            writable = false,
            archiveMode = "None",
            deadband = 0.0,
            archivePeriodSec = 600
        });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
    }

    private static async Task CreateRule(HttpClient admin, int tagId, string message, double threshold)
    {
        using var response = await admin.PostAsJsonAsync("/api/alarm-rules", new
        {
            tagId,
            type = "High",
            threshold,
            level = "Warning",
            delaySec = 0,
            recoverDeadband = 0,
            enabled = true,
            message
        });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private static string Header(HttpResponseMessage response, string name)
    {
        if (response.Headers.TryGetValues(name, out var values) || response.Content.Headers.TryGetValues(name, out values))
            return values.Single();
        throw new InvalidOperationException($"响应缺少 {name}");
    }

    private static int Count(HttpResponseMessage response) => int.Parse(Header(response, "X-Total-Count"));
}
