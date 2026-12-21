using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Engine.History;

namespace Scada.Server.Tests;

public sealed class HistoryQuarantineEndpointTests(AuthorizationTests.Site site) : IClassFixture<AuthorizationTests.Site>
{
    [Fact]
    public async Task QuarantineRecordsCanBeViewedValidatedAndReimportedWithPermissionChecks()
    {
        var store = site.Services.GetRequiredService<HistoryQuarantineStore>();
        var raw = "[{\"tagId\":1,\"ts\":1000,\"value\":1";
        var record = store.Save(HistoryQuarantineStore.CreateRecord(
            "history-spool-000001.ndjson", 0, 1, 1, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            HistoryQuarantineErrorTypes.InvalidJson, "bad json", raw));

        var viewer = await site.ClientAsync("opA");
        var list = await viewer.GetFromJsonAsync<JsonElement>("/api/history/quarantine");
        Assert.True(list.GetProperty("total").GetInt32() >= 1);
        var item = list.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("id").GetString() == record.Id);
        Assert.Equal(JsonValueKind.Null, item.GetProperty("missingSamples").ValueKind);
        Assert.Equal("Pending", item.GetProperty("recoveryStatus").GetString());
        Assert.Equal(1, item.GetProperty("lineCount").GetInt32());

        var detail = await viewer.GetFromJsonAsync<JsonElement>($"/api/history/quarantine/{record.Id}");
        Assert.Equal(raw, detail.GetProperty("rawContent").GetString());
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("record").GetProperty("missingSamples").ValueKind);

        var invalid = await viewer.PostAsJsonAsync($"/api/history/quarantine/{record.Id}/validate", new { content = "{broken" });
        Assert.Equal(HttpStatusCode.OK, invalid.StatusCode);
        var invalidBody = await invalid.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(invalidBody.GetProperty("valid").GetBoolean());

        var repaired = JsonSerializer.Serialize(new[] { new HistoryValue(1, 1000, 1, TagQuality.Good) }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var valid = await viewer.PostAsJsonAsync($"/api/history/quarantine/{record.Id}/validate", new { content = repaired });
        Assert.Equal(HttpStatusCode.OK, valid.StatusCode);
        var validBody = await valid.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(validBody.GetProperty("valid").GetBoolean());
        Assert.Equal(1, validBody.GetProperty("sampleCount").GetInt32());

        var denied = await viewer.PostAsJsonAsync($"/api/history/quarantine/{record.Id}/reimport", new { content = repaired });
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        var admin = await site.ClientAsync("admin");
        var reimported = await admin.PostAsJsonAsync($"/api/history/quarantine/{record.Id}/reimport", new { content = repaired, note = "api test" });
        Assert.Equal(HttpStatusCode.OK, reimported.StatusCode);
        var body = await reimported.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body.GetProperty("ok").GetBoolean());
        Assert.Equal("Reimported", body.GetProperty("record").GetProperty("recoveryStatus").GetString());
        Assert.Equal(1, body.GetProperty("record").GetProperty("importedSamples").GetInt32());
    }
}