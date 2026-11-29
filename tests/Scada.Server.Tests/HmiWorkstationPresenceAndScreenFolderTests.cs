using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Scada.Server.Tests;

public sealed class HmiWorkstationPresenceAndScreenFolderTests : IClassFixture<ControlTests.ControlSite>
{
    private readonly ControlTests.ControlSite _site;
    public HmiWorkstationPresenceAndScreenFolderTests(ControlTests.ControlSite site) => _site = site;
    private static string U() => Guid.NewGuid().ToString("N")[..6];
    private static async Task<JsonElement> Ok(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return response.StatusCode is HttpStatusCode.NoContent ? default : await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Fact]
    public async Task WorkstationMonitorMapAndHeartbeatMarkOnline()
    {
        var admin = await _site.ClientAsync("admin");
        var name = "ws-" + U();
        var created = await Ok(await admin.PostAsJsonAsync("/api/hmi/workstations", new { name, allowControl = true }));
        var id = created.GetProperty("id").GetInt32();
        var saved = await Ok(await admin.PutAsJsonAsync($"/api/hmi/workstations/{id}/monitor-map", new[]
        {
            new { logicalIndex = 0, deviceName = "DISPLAY1", label = "主屏" },
            new { logicalIndex = 1, deviceName = "DISPLAY2", label = "副屏" }
        }));
        Assert.True(saved.GetProperty("online").GetBoolean());
        Assert.Equal(2, saved.GetProperty("monitorMap").GetArrayLength());
        Assert.Equal("DISPLAY1", saved.GetProperty("monitorMap")[0].GetProperty("deviceName").GetString());

        var beat = await Ok(await admin.PostAsync($"/api/hmi/workstations/{id}/heartbeat", null));
        Assert.True(beat.GetProperty("online").GetBoolean());
        Assert.True(beat.GetProperty("lastSeenTs").GetInt64() > 0);

        var list = await Ok(await admin.GetAsync("/api/hmi/workstations"));
        var row = list.EnumerateArray().Single(item => item.GetProperty("id").GetInt32() == id);
        Assert.True(row.GetProperty("online").GetBoolean());
        Assert.Equal(2, row.GetProperty("monitorMap").GetArrayLength());
    }

    [Fact]
    public async Task ScreenFoldersStayInAreaAndOpenBatchTree()
    {
        var admin = await _site.ClientAsync("admin");
        var area = await Ok(await admin.PostAsJsonAsync("/api/areas", new { name = "区域" + U() }));
        var areaId = area.GetProperty("id").GetInt32();
        var folder = await Ok(await admin.PostAsJsonAsync("/api/screens/folders", new { name = "工艺段" + U(), areaId }));
        var folderId = folder.GetProperty("id").GetInt32();
        var child = await Ok(await admin.PostAsJsonAsync("/api/screens/folders", new { name = "子目录" + U(), areaId, parentId = folderId }));
        var childId = child.GetProperty("id").GetInt32();
        var clash = await admin.PostAsJsonAsync("/api/screens/folders", new { name = folder.GetProperty("name").GetString(), areaId });
        Assert.Equal(HttpStatusCode.BadRequest, clash.StatusCode);
        Assert.Contains("同名", await clash.Content.ReadAsStringAsync());

        var screen = await Ok(await admin.PostAsJsonAsync("/api/screens", new { name = "画面" + U(), areaId, folderId = childId }));
        Assert.Equal(childId, screen.GetProperty("folderId").GetInt32());
        var moved = await Ok(await admin.PutAsJsonAsync($"/api/screens/{screen.GetProperty("id").GetInt32()}/folder", new { folderId }));
        Assert.Equal(folderId, moved.GetProperty("folderId").GetInt32());

        var other = await Ok(await admin.PostAsJsonAsync("/api/areas", new { name = "另一区" + U() }));
        var otherFolder = await Ok(await admin.PostAsJsonAsync("/api/screens/folders", new { name = "外区" + U(), areaId = other.GetProperty("id").GetInt32() }));
        var invalid = await admin.PutAsJsonAsync($"/api/screens/{screen.GetProperty("id").GetInt32()}/folder", new { folderId = otherFolder.GetProperty("id").GetInt32() });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Contains("同一区域", await invalid.Content.ReadAsStringAsync());

        var listed = await Ok(await admin.GetAsync("/api/screens?draft=true"));
        var row = listed.EnumerateArray().Single(item => item.GetProperty("id").GetInt32() == screen.GetProperty("id").GetInt32());
        Assert.Equal(folderId, row.GetProperty("folderId").GetInt32());
        Assert.Equal(areaId, row.GetProperty("areaId").GetInt32());
    }
}
