using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scada.Core.Entities;
using Scada.Data;
using Scada.Engine.Control;

namespace Scada.Server.Tests;

public sealed class ProcessUnitFolderProjectTests : IClassFixture<AuthorizationTests.Site>
{
    private readonly AuthorizationTests.Site _site;
    public ProcessUnitFolderProjectTests(AuthorizationTests.Site site) => _site = site;
    private IDbContextFactory<ConfigDbContext> Factory(AuthorizationTests.Site? site = null) =>
        (site ?? _site).Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
    private static string U() => Guid.NewGuid().ToString("N")[..5];
    private static async Task<JsonElement> Ok(HttpResponseMessage r)
    {
        Assert.True(r.IsSuccessStatusCode, $"{r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
        return r.StatusCode is HttpStatusCode.NoContent ? default : await r.Content.ReadFromJsonAsync<JsonElement>();
    }
    private static async Task<JsonObject> ExportAsync(HttpClient c) =>
        JsonNode.Parse(await (await c.GetAsync("/api/project/export")).Content.ReadAsStringAsync())!.AsObject();
    private static JsonObject Item(JsonObject package, string section, string key) =>
        package["sections"]![section]!.AsArray().OfType<JsonObject>().Single(x => x["key"]!.GetValue<string>() == key);

    [Fact]
    public async Task ExportAndImportKeepProcessUnitAndScreenFolderRefs()
    {
        var admin = await _site.ClientAsync("admin");
        var u = U();
        var unit = await Ok(await admin.PostAsJsonAsync("/api/process-units", new { name = "单元" + u, areaId = _site.AreaA, description = "过程单元", equipmentModules = new[] { "模块A" } }));
        var folder = await Ok(await admin.PostAsJsonAsync("/api/screens/folders", new { name = "工艺段" + u, areaId = _site.AreaA }));
        var child = await Ok(await admin.PostAsJsonAsync("/api/screens/folders", new { name = "子目录" + u, areaId = _site.AreaA, parentId = folder.GetProperty("id").GetInt32() }));
        var screen = await Ok(await admin.PostAsJsonAsync("/api/screens", new { name = "单元画面" + u, areaId = _site.AreaA, folderId = child.GetProperty("id").GetInt32() }));
        var device = await Ok(await admin.PostAsJsonAsync("/api/devices", AuthorizationTests.Site.DeviceRequest("单元设备" + u, _site.AreaA)));
        var tag = await Ok(await admin.PostAsJsonAsync("/api/tags", _site.TagBody(device.GetProperty("id").GetInt32(), "设定")));
        var template = await Ok(await admin.PostAsJsonAsync("/api/recipes/templates", new
        {
            name = "单元配方模板" + u,
            areaId = _site.AreaA,
            unitId = unit.GetProperty("id").GetInt32(),
            parameters = new object[] { new { key = "sp", name = "设定", tagId = tag.GetProperty("id").GetInt32(), unit = "℃", min = 0, max = 200 } }
        }));

        var package = await ExportAsync(admin);
        var unitKey = "A车间/单元" + u;
        var folderKey = "A车间/工艺段" + u;
        var childKey = folderKey + "/子目录" + u;
        var unitItem = Item(package, "processUnits", unitKey);
        Assert.Equal("A车间", unitItem["data"]!["areaRef"]!.GetValue<string>());
        Assert.False(unitItem["data"]!.AsObject().ContainsKey("unitId") || unitItem["data"]!.AsObject().ContainsKey("id"));
        var childItem = Item(package, "screenFolders", childKey);
        Assert.Equal(folderKey, childItem["data"]!["parentRef"]!.GetValue<string>());
        var screenItem = Item(package, "screens", "单元画面" + u);
        Assert.Equal(childKey, screenItem["data"]!["folderRef"]!.GetValue<string>());
        Assert.False(screenItem["data"]!.AsObject().ContainsKey("folderId"));
        var recipeItem = Item(package, "recipeTemplates", "单元配方模板" + u);
        Assert.Equal(unitKey, recipeItem["data"]!["unitRef"]!.GetValue<string>());
        Assert.False(recipeItem["data"]!.AsObject().ContainsKey("unitId"));

        var target = new AuthorizationTests.Site(); await target.InitializeAsync();
        try
        {
            var other = await target.ClientAsync("admin");
            var preview = await Ok(await other.PostAsJsonAsync("/api/project/import/preview", new { package, resolution = "Skip" }));
            Assert.Empty(preview.GetProperty("errors").EnumerateArray());
            var applied = await Ok(await other.PostAsJsonAsync("/api/project/import", new { package, resolution = "Skip", baseSha = preview.GetProperty("baseSha").GetString(), previewToken = preview.GetProperty("previewToken").GetString() }));
            Assert.True(applied.GetProperty("versionId").GetInt32() > 0);

            await using var check = await Factory(target).CreateDbContextAsync();
            var importedUnit = await check.ProcessUnits.SingleAsync(x => x.Name == "单元" + u);
            Assert.Equal(target.AreaA, importedUnit.AreaId);
            Assert.Equal(["模块A"], ProcessUnitRules.ParseModules(importedUnit.EquipmentModulesJson));
            var importedFolder = await check.ProcessScreenFolders.SingleAsync(x => x.Name == "工艺段" + u);
            var importedChild = await check.ProcessScreenFolders.SingleAsync(x => x.Name == "子目录" + u);
            Assert.Equal(importedFolder.Id, importedChild.ParentId);
            var importedScreen = await check.ProcessScreens.SingleAsync(x => x.Name == "单元画面" + u);
            Assert.Equal(importedChild.Id, importedScreen.FolderId);
            var importedTemplate = await check.RecipeTemplates.SingleAsync(x => x.Name == "单元配方模板" + u);
            Assert.Equal(importedUnit.Id, importedTemplate.UnitId);
        }
        finally { await target.DisposeAsync(); }
    }

    [Fact]
    public async Task RevisionRejectsAStaleWriteAndTheChangeIsAudited()
    {
        var admin = await _site.ClientAsync("admin");
        var name = "修订" + U();
        var created = await Ok(await admin.PostAsJsonAsync("/api/process-units", new { name, areaId = _site.AreaA, equipmentModules = Array.Empty<string>() }));
        var id = created.GetProperty("id").GetInt32();
        Assert.Equal(1, created.GetProperty("revision").GetInt64());

        var updated = await Ok(await admin.PutAsJsonAsync($"/api/process-units/{id}", new { name, areaId = _site.AreaA, equipmentModules = new[] { "泵" }, revision = 1 }));
        Assert.Equal(2, updated.GetProperty("revision").GetInt64());
        var stale = await admin.PutAsJsonAsync($"/api/process-units/{id}", new { name, areaId = _site.AreaA, revision = 1 });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Contains("config.revision.conflict", await stale.Content.ReadAsStringAsync());
        var legacy = await Ok(await admin.PutAsJsonAsync($"/api/process-units/{id}", new { name, areaId = _site.AreaA, equipmentModules = new[] { "泵" } }));
        Assert.Equal(3, legacy.GetProperty("revision").GetInt64());

        var folderName = "目录" + U();
        var folder = await Ok(await admin.PostAsJsonAsync("/api/screens/folders", new { name = folderName, areaId = _site.AreaA }));
        var folderId = folder.GetProperty("id").GetInt32();
        Assert.Equal(1, folder.GetProperty("revision").GetInt64());
        var renamed = await Ok(await admin.PutAsJsonAsync($"/api/screens/folders/{folderId}", new { name = folderName + "b", areaId = _site.AreaA, revision = 1 }));
        Assert.Equal(2, renamed.GetProperty("revision").GetInt64());
        var folderStale = await admin.PutAsJsonAsync($"/api/screens/folders/{folderId}", new { name = folderName + "c", areaId = _site.AreaA, revision = 1 });
        Assert.Equal(HttpStatusCode.Conflict, folderStale.StatusCode);

        var runtime = _site.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();
        await using var db = await runtime.CreateDbContextAsync();
        Assert.Equal("ProcessUnit", (await db.OperationLogs.AsNoTracking().SingleAsync(x => x.Action == "创建过程单元：" + name)).TargetType);
        Assert.Equal("ProcessScreenFolder", (await db.OperationLogs.AsNoTracking().SingleAsync(x => x.Action == "创建画面文件夹：" + folderName)).TargetType);
    }
}
