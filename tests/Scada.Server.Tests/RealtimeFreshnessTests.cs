using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Scada.Server.Tests;

public sealed class RealtimeFreshnessTests(AuthorizationTests.Site site) : IClassFixture<AuthorizationTests.Site>
{
    [Fact]
    public async Task ReturnsThresholdFromTagScanRateOverride()
    {
        var admin = await site.ClientAsync("admin");
        var created = await admin.PostAsJsonAsync("/api/tags", new
        {
            deviceId = site.DeviceA,
            name = "慢档测点",
            area = "HoldingRegister",
            address = site.NextTagAddress(),
            dataType = "Float",
            scale = 1.0,
            offset = 0.0,
            writable = true,
            archiveMode = "None",
            deadband = 0.0,
            archivePeriodSec = 600,
            scanRateMs = 20_000
        });
        Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync());
        var tagId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();

        var rows = await admin.GetFromJsonAsync<List<JsonElement>>($"/api/realtime/freshness?tagIds={tagId}");

        var row = Assert.Single(rows!);
        Assert.Equal(tagId, row.GetProperty("tagId").GetInt32());
        Assert.Equal(60_000, row.GetProperty("staleAfterMs").GetInt64());
    }

    [Fact]
    public async Task DoesNotReturnTagsOutsideTheCallersArea()
    {
        var cfgA = await site.ClientAsync("cfgA");

        var rows = await cfgA.GetFromJsonAsync<List<JsonElement>>($"/api/realtime/freshness?tagIds={site.TagB}");

        Assert.Empty(rows!);
    }
}