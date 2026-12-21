using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Scada.Core.Entities;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Data;

namespace Scada.Server.Tests;

// 工程管理：导出→导入新环境（编号重映射）、冲突处理、全部回滚、区域授权、快照比较与回滚。
public sealed class ProjectApiTests : IClassFixture<AuthorizationTests.Site>
{
    private readonly AuthorizationTests.Site _site;
    public ProjectApiTests(AuthorizationTests.Site site) => _site = site;
    private IDbContextFactory<ConfigDbContext> Factory(AuthorizationTests.Site? site = null) => (site ?? _site).Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
    private IDbContextFactory<RuntimeDbContext> Runtime => _site.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();
    private static string U() => Guid.NewGuid().ToString("N")[..5];

    private static async Task<JsonElement> Ok(HttpResponseMessage r)
    {
        Assert.True(r.IsSuccessStatusCode, $"{r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
        return await r.Content.ReadFromJsonAsync<JsonElement>();
    }
    private static async Task<JsonObject> ExportAsync(HttpClient c) => JsonNode.Parse(await (await c.GetAsync("/api/project/export")).Content.ReadAsStringAsync())!.AsObject();
    private static async Task<JsonElement> PreviewAsync(HttpClient c, JsonObject package, string resolution = "Skip", object? resolutions = null) =>
        await Ok(await c.PostAsJsonAsync("/api/project/import/preview", new { package, resolution, resolutions }));
    private static JsonObject Item(JsonObject package, string section, string key) => package["sections"]![section]!.AsArray().OfType<JsonObject>().Single(x => x["key"]!.GetValue<string>() == key);

    // 在环境里建一套互相引用的配置：设备/测点 → 计算测点 → 计算任务（派生测点）→ 报警规则、报表模板、画面。
    private async Task<string> SeedAsync(HttpClient admin)
    {
        var u = U();
        var device = (await Ok(await admin.PostAsJsonAsync("/api/devices", AuthorizationTests.Site.DeviceRequest("泵站" + u, _site.AreaA)))).GetProperty("id").GetInt32();
        var flow = (await Ok(await admin.PostAsJsonAsync("/api/tags", _site.TagBody(device, "流量")))).GetProperty("id").GetInt32();
        var calc = (await Ok(await admin.PostAsJsonAsync("/api/calculated-tags", new { name = "双倍流量" + u, expression = $"#{flow} * 2", areaId = _site.AreaA }))).GetProperty("id").GetInt32();
        var job = await Ok(await admin.PostAsJsonAsync("/api/calc-jobs", new { name = "累计" + u, kind = "Accumulator", areaId = _site.AreaA, inputTagId = calc, mode = "Flow", factor = 1, resetPeriod = "Day", unit = "m³" }));
        await Ok(await admin.PostAsJsonAsync("/api/alarm-rules", new { tagId = calc, type = "High", threshold = 50, level = "Warning", delaySec = 0, recoverDeadband = 0, enabled = true, message = "高" + u }));
        await Ok(await admin.PostAsJsonAsync("/api/report-templates", new
        {
            name = "日报" + u, period = "Day", areaId = _site.AreaA,
            columns = new object[] { new { key = "q", title = "流量", kind = "TagAvg", tagId = calc, decimals = 1 }, new { key = "s", title = "累计", kind = "CalcSnapshot", jobId = job.GetProperty("id").GetInt32(), output = "period", decimals = 1 } }
        }));
        var screen = (await Ok(await admin.PostAsJsonAsync("/api/screens", new { name = "画面" + u }))).GetProperty("id").GetInt32();
        var document = new { schemaVersion = 1, width = 800, height = 600, background = "#101b2d", nodes = new object[] { new { id = "n1", type = "value", x = 10, y = 10, width = 100, height = 40, tagId = calc } } };
        await Ok(await admin.PutAsJsonAsync($"/api/screens/{screen}", new { name = "画面" + u, document, revision = 1 }));
        var published = await Ok(await admin.PostAsJsonAsync($"/api/screens/{screen}/publish", new { revision = 2 }));
        Assert.True(published.GetProperty("versionId").GetInt32() > 0); // 发布自动快照
        return u;
    }

    [Fact]
    public async Task ExportImportsIntoFreshEnvironmentWithRemappedReferences()
    {
        var admin = await _site.ClientAsync("admin");
        var u = await SeedAsync(admin);
        var package = await ExportAsync(admin);
        Assert.False(package["partial"]!.GetValue<bool>());
        Assert.Equal($"#{{泵站{u}/流量}} * 2", Item(package, "tags", $"@双倍流量{u}")["data"]!["expression"]!.GetValue<string>());

        var target = new AuthorizationTests.Site(); await target.InitializeAsync();
        try
        {
            var other = await target.ClientAsync("admin");
            // 让新环境的编号与源环境错开。
            await Ok(await other.PostAsJsonAsync("/api/devices", AuthorizationTests.Site.DeviceRequest("占位设备", target.AreaA)));
            var preview = await PreviewAsync(other, package);
            Assert.Empty(preview.GetProperty("errors").EnumerateArray());
            Assert.Contains(preview.GetProperty("entries").EnumerateArray(), x => x.GetProperty("section").GetString() == "screens" && x.GetProperty("action").GetString() == "add");
            await using (var db = await Factory(target).CreateDbContextAsync()) Assert.False(await db.Devices.AnyAsync(x => x.Name == "泵站" + u)); // 预览不落库
            var applied = await Ok(await other.PostAsJsonAsync("/api/project/import", new { package, resolution = "Skip", baseSha = preview.GetProperty("baseSha").GetString(), previewToken = preview.GetProperty("previewToken").GetString() }));
            Assert.True(applied.GetProperty("versionId").GetInt32() > 0);

            await using var check = await Factory(target).CreateDbContextAsync();
            var device = await check.Devices.SingleAsync(x => x.Name == "泵站" + u);
            var flow = await check.Tags.SingleAsync(x => x.DeviceId == device.Id && x.Name == "流量");
            var calc = await check.Tags.SingleAsync(x => x.Name == "双倍流量" + u);
            Assert.Equal($"#{flow.Id} * 2", calc.Expression);
            Assert.True(await check.TagDependencies.AnyAsync(x => x.TagId == calc.Id && x.InputTagId == flow.Id));
            var job = await check.CalcJobs.SingleAsync(x => x.Name == "累计" + u);
            Assert.Equal(calc.Id, job.InputTagId);
            Assert.True(await check.Tags.AnyAsync(x => x.JobId == job.Id && x.Unit == "m³"));
            Assert.True(await check.AlarmRules.AnyAsync(x => x.TagId == calc.Id && x.Threshold == 50));
            var report = await check.ReportTemplates.SingleAsync(x => x.Name == "日报" + u);
            Assert.True(report.ColumnsJson.Contains($"\"tagId\":{calc.Id}"), report.ColumnsJson); Assert.Contains($"\"jobId\":{job.Id}", report.ColumnsJson);
            var screen = await check.ProcessScreens.SingleAsync(x => x.Name == "画面" + u);
            Assert.Contains($"\"tagId\":{calc.Id}", screen.PublishedJson);
            // 再次预览：全部不变。
            var again = await PreviewAsync(other, package);
            Assert.Empty(again.GetProperty("entries").EnumerateArray());
            var log = await target.LastLogAsync(x => x.Action == "导入工程并发布");
            Assert.Contains("泵站" + u, log!.Details);
        }
        finally { await target.DisposeAsync(); }
    }

    [Fact]
    public async Task FrozenScreenPublicationsSurviveImportAndSnapshotRollbackWithRemappedReferences()
    {
        using var admin = await _site.ClientAsync("admin");
        var u = U();
        var name = "固化画面" + u;
        var destinationName = "目标画面" + u;
        var deviceName = "固化设备" + u;
        var templateKey = "frozenpanel" + u;
        var symbolKey = "frozensymbol" + u;
        var symbol = "user:" + symbolKey;
        var commandId = 0;
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        const string oldSvg = "<svg viewBox=\"0 0 100 100\"><rect width=\"80\" height=\"80\" fill=\"#123456\"/></svg>";
        const string newSvg = "<svg viewBox=\"0 0 100 100\"><circle cx=\"50\" cy=\"50\" r=\"40\" fill=\"#abcdef\"/></svg>";
        const string latestSvg = "<svg viewBox=\"0 0 100 100\"><path d=\"M0 0 L80 80\" stroke=\"#ffffff\"/></svg>";
        object SymbolBody(string svg, int revision = 0) => new { key = symbolKey, name = symbolKey, category = "工程回归", kind = "symbol", width = 100, height = 100, svg, revision };
        object TemplateBody(double value, string text, int revision = 0) => new
        {
            key = templateKey, name = templateKey, category = "工程回归", kind = "template", width = 640, height = 300,
            placeholders = new[] { "cmd" }, revision,
            document = new ScreenDocument
            {
                Width = 640, Height = 300,
                Nodes = [
                    new() { Id = "symbol", Type = "symbol", Width = 100, Height = 100, Symbol = symbol },
                    new() { Id = "start", Type = "button", X = 120, Width = 100, Height = 40, Text = text,
                        Action = new() { Type = "command", Bind = "cmd", Value = value } },
                    new() { Id = "panel", Type = "equipment-panel", X = 240, Width = 320, Height = 240,
                        Commands = [new() { Key = "start", Label = text, Bind = "cmd", Value = value }] },
                    new() { Id = "history", Type = "history-table", X = 560, Width = 80, Height = 100, TagBinds = ["cmd"] }
                ]
            }
        };
        void AssertPublication(ProcessScreen row, int tagId, int destinationId, double value, string text, string svg)
        {
            var frozen = JsonSerializer.Deserialize<ScreenDocument>(row.PublishedJson!, options)!;
            Assert.Equal(5, frozen.Nodes.Count);
            Assert.Equal([tagId], frozen.Nodes.Single(x => x.Id == "instance--history").Tags!);
            Assert.DoesNotContain(frozen.Nodes, x => x.Type == "template");
            Assert.All(frozen.Nodes, x => { Assert.Null(x.TemplateKey); Assert.Null(x.Bindings); Assert.Null(x.Action.Bind); });
            Assert.Equal(symbol, frozen.Nodes.Single(x => x.Id == "instance--symbol").Symbol);
            Assert.Equal(symbol, Assert.Single(frozen.SymbolAssets!).Key);
            Assert.Equal(svg, Assert.Single(frozen.SymbolAssets!).Value);
            var start = frozen.Nodes.Single(x => x.Id == "instance--start");
            Assert.Equal(text, start.Text);
            Assert.Equal(tagId, start.Action.TagId);
            Assert.Equal(value, start.Action.Value);
            var command = Assert.Single(frozen.Nodes.Single(x => x.Id == "instance--panel").Commands!);
            Assert.Equal(tagId, command.TagId);
            Assert.Equal(value, command.Value);
            Assert.Null(command.Bind);
            Assert.Equal(destinationId, frozen.Nodes.Single(x => x.Id == "next").Action.ScreenId);
            var draft = JsonSerializer.Deserialize<ScreenDocument>(row.DraftJson, options)!;
            Assert.Null(draft.SymbolAssets);
            var instance = draft.Nodes.Single(x => x.Id == "instance");
            Assert.Equal("template", instance.Type);
            Assert.Equal(templateKey, instance.TemplateKey);
            Assert.Equal(tagId, Assert.Single(instance.Bindings!).TagId);
            Assert.Equal(destinationId, draft.Nodes.Single(x => x.Id == "next").Action.ScreenId);
        }
        var deviceId = (await Ok(await admin.PostAsJsonAsync("/api/devices", AuthorizationTests.Site.DeviceRequest(deviceName, _site.AreaA)))).GetProperty("id").GetInt32();
        commandId = (await Ok(await admin.PostAsJsonAsync("/api/tags", _site.TagBody(deviceId, "控制")))).GetProperty("id").GetInt32();
        var destinationId = (await Ok(await admin.PostAsJsonAsync("/api/screens", new { name = destinationName }))).GetProperty("id").GetInt32();
        await Ok(await admin.PostAsJsonAsync($"/api/screens/{destinationId}/publish", new { revision = 1 }));
        var symbolItem = (await Ok(await admin.PostAsJsonAsync("/api/hmi/library", SymbolBody(oldSvg)))).GetProperty("item");
        var templateItem = (await Ok(await admin.PostAsJsonAsync("/api/hmi/library", TemplateBody(11, "旧命令")))).GetProperty("item");
        var screenId = (await Ok(await admin.PostAsJsonAsync("/api/screens", new { name }))).GetProperty("id").GetInt32();
        var document = new ScreenDocument
        {
            Width = 800, Height = 480,
            Nodes = [
                new() { Id = "instance", Type = "template", TemplateKey = templateKey, Width = 640, Height = 300,
                    Bindings = [new() { Key = "cmd", TagId = commandId }] },
                new() { Id = "next", Type = "button", Y = 320, Width = 120, Height = 40,
                    Action = new() { Type = "navigate", ScreenId = destinationId } }
            ]
        };
        await Ok(await admin.PutAsJsonAsync($"/api/screens/{screenId}", new { name, document, revision = 1 }));
        await Ok(await admin.PostAsJsonAsync($"/api/screens/{screenId}/publish", new { revision = 2 }));
        ProcessScreen original;
        await using (var db = await Factory().CreateDbContextAsync())
        {
            original = await db.ProcessScreens.AsNoTracking().SingleAsync(x => x.Id == screenId);
            AssertPublication(original, commandId, destinationId, 11, "旧命令", oldSvg);
        }
        await Ok(await admin.PutAsJsonAsync($"/api/hmi/library/{templateItem.GetProperty("id").GetInt32()}", TemplateBody(22, "新图库", templateItem.GetProperty("revision").GetInt32())));
        await Ok(await admin.PutAsJsonAsync($"/api/hmi/library/{symbolItem.GetProperty("id").GetInt32()}", SymbolBody(newSvg, symbolItem.GetProperty("revision").GetInt32())));
        await using (var db = await Factory().CreateDbContextAsync())
        {
            var unchanged = await db.ProcessScreens.AsNoTracking().SingleAsync(x => x.Id == screenId);
            Assert.Equal(original.PublishedJson, unchanged.PublishedJson);
            Assert.Equal(original.PublishedRevision, unchanged.PublishedRevision);
        }
        var package = await ExportAsync(admin);
        var exported = Item(package, "screens", name)["data"]!;
        var exportedNodes = exported["published"]!["nodes"]!.AsArray();
        Assert.DoesNotContain(exportedNodes, x => x!["type"]!.GetValue<string>() == "template");
        var exportedStart = exportedNodes.Single(x => x!["id"]!.GetValue<string>() == "instance--start")!;
        Assert.Equal(deviceName + "/控制", exportedStart["action"]!["tagRef"]!.GetValue<string>());
        Assert.Equal(11, exportedStart["action"]!["value"]!.GetValue<double>());
        var exportedPanel = exportedNodes.Single(x => x!["id"]!.GetValue<string>() == "instance--panel")!;
        Assert.Equal(deviceName + "/控制", exportedPanel["commands"]![0]!["tagRef"]!.GetValue<string>());
        var exportedHistory = exportedNodes.Single(x => x!["id"]!.GetValue<string>() == "instance--history")!;
        Assert.Equal(deviceName + "/控制", exportedHistory["tagRefs"]![0]!.GetValue<string>());
        Assert.Null(exportedHistory["tags"]);
        Assert.Equal(destinationName, exportedNodes.Single(x => x!["id"]!.GetValue<string>() == "next")!["action"]!["screenRef"]!.GetValue<string>());
        Assert.Equal(oldSvg, exported["published"]!["symbolAssets"]![symbol]!.GetValue<string>());
        Assert.Equal("template", exported["draft"]!["nodes"]![0]!["type"]!.GetValue<string>());
        Assert.Equal(newSvg, Item(package, "hmiLibrary", symbolKey)["data"]!["svg"]!.GetValue<string>());
        Assert.Equal(22, Item(package, "hmiLibrary", templateKey)["data"]!["document"]!["nodes"]![1]!["action"]!["value"]!.GetValue<double>());

        var target = new AuthorizationTests.Site(); await target.InitializeAsync();
        try
        {
            using var other = await target.ClientAsync("admin");
            await using (var db = await Factory(target).CreateDbContextAsync())
            {
                // 显式占位使编号必然错开，不依赖源环境中其他用例的执行顺序。
                db.Tags.Add(new Tag { Id = commandId + 1000, DeviceId = target.DeviceA, Name = "编号占位" + u, Writable = true });
                db.ProcessScreens.Add(new ProcessScreen { Id = Math.Max(screenId, destinationId) + 1000, Name = "编号占位画面" + u,
                    DraftJson = JsonSerializer.Serialize(new ScreenDocument(), options), UpdatedBy = "seed" });
                await db.SaveChangesAsync();
            }
            var preview = await PreviewAsync(other, package);
            Assert.Empty(preview.GetProperty("errors").EnumerateArray());
            await Ok(await other.PostAsJsonAsync("/api/project/import", new { package, resolution = "Skip", baseSha = preview.GetProperty("baseSha").GetString(), previewToken = preview.GetProperty("previewToken").GetString() }));
            ProcessScreen imported;
            int importedCommandId, importedDestinationId;
            HmiLibraryItem importedTemplate, importedSymbol;
            await using (var db = await Factory(target).CreateDbContextAsync())
            {
                var importedDevice = await db.Devices.AsNoTracking().SingleAsync(x => x.Name == deviceName);
                importedCommandId = (await db.Tags.AsNoTracking().SingleAsync(x => x.DeviceId == importedDevice.Id && x.Name == "控制")).Id;
                importedDestinationId = (await db.ProcessScreens.AsNoTracking().SingleAsync(x => x.Name == destinationName)).Id;
                imported = await db.ProcessScreens.AsNoTracking().SingleAsync(x => x.Name == name);
                importedTemplate = await db.HmiLibrary.AsNoTracking().SingleAsync(x => x.Key == templateKey);
                importedSymbol = await db.HmiLibrary.AsNoTracking().SingleAsync(x => x.Key == symbolKey);
                Assert.NotEqual(commandId, importedCommandId);
                Assert.NotEqual(screenId, imported.Id);
                Assert.NotEqual(destinationId, importedDestinationId);
                AssertPublication(imported, importedCommandId, importedDestinationId, 11, "旧命令", oldSvg);
                Assert.Equal(newSvg, importedSymbol.Svg);
                Assert.Equal(22, JsonSerializer.Deserialize<ScreenDocument>(importedTemplate.DocumentJson!, options)!.Nodes.Single(x => x.Id == "start").Action.Value);
            }
            var snapshotId = (await Ok(await other.PostAsJsonAsync("/api/project/versions", new { note = "旧发布与新图库分别固化" + u }))).GetProperty("id").GetInt32();
            await Ok(await other.PutAsJsonAsync($"/api/hmi/library/{importedTemplate.Id}", TemplateBody(33, "再改图库", importedTemplate.Revision)));
            await Ok(await other.PutAsJsonAsync($"/api/hmi/library/{importedSymbol.Id}", SymbolBody(latestSvg, importedSymbol.Revision)));
            var republished = await Ok(await other.PostAsJsonAsync($"/api/screens/{imported.Id}/publish", new { revision = imported.Revision }));
            var republishedRevision = republished.GetProperty("publishedRevision").GetInt32();
            Assert.True(republishedRevision > imported.PublishedRevision);
            await using (var db = await Factory(target).CreateDbContextAsync())
                AssertPublication(await db.ProcessScreens.AsNoTracking().SingleAsync(x => x.Id == imported.Id), importedCommandId, importedDestinationId, 33, "再改图库", latestSvg);
            var rollback = await Ok(await other.PostAsync($"/api/project/versions/{snapshotId}/rollback/preview", null));
            Assert.Empty(rollback.GetProperty("errors").EnumerateArray());
            await Ok(await other.PostAsJsonAsync($"/api/project/versions/{snapshotId}/rollback", new { baseSha = rollback.GetProperty("baseSha").GetString(), previewToken = rollback.GetProperty("previewToken").GetString() }));
            await using (var db = await Factory(target).CreateDbContextAsync())
            {
                var restored = await db.ProcessScreens.AsNoTracking().SingleAsync(x => x.Id == imported.Id);
                Assert.True(restored.PublishedRevision > republishedRevision);
                Assert.Equal(restored.Revision, restored.PublishedRevision);
                Assert.Equal(imported.PublishedJson, restored.PublishedJson);
                Assert.Equal(imported.DraftJson, restored.DraftJson);
                AssertPublication(restored, importedCommandId, importedDestinationId, 11, "旧命令", oldSvg);
                Assert.Equal(newSvg, (await db.HmiLibrary.AsNoTracking().SingleAsync(x => x.Key == symbolKey)).Svg);
                var restoredTemplate = await db.HmiLibrary.AsNoTracking().SingleAsync(x => x.Key == templateKey);
                Assert.Equal(22, JsonSerializer.Deserialize<ScreenDocument>(restoredTemplate.DocumentJson!, options)!.Nodes.Single(x => x.Id == "start").Action.Value);
            }
            var running = await Ok(await other.GetAsync($"/api/screens/{imported.Id}"));
            Assert.Equal(oldSvg, running.GetProperty("document").GetProperty("symbolAssets").GetProperty(symbol).GetString());
            Assert.Equal(11, running.GetProperty("document").GetProperty("nodes").EnumerateArray().Single(x => x.GetProperty("id").GetString() == "instance--start").GetProperty("action").GetProperty("value").GetDouble());
        }
        finally { await target.DisposeAsync(); }
    }

    [Fact]
    public async Task ProjectPreviewRejectsScriptInPublishedSymbolAssetsWithoutPersistingChanges()
    {
        await using var runtime = await Runtime.CreateDbContextAsync();
        using var admin = await _site.ClientAsync("admin");
        var u = U();
        var name = "恶意快照画面" + u;
        var symbolKey = "invalidasset" + u;
        var symbol = "user:" + symbolKey;
        var deviceName = "失败不得保留设备" + u;
        var package = await ExportAsync(admin);
        var device = (JsonObject)Item(package, "devices", "A区设备").DeepClone();
        device["key"] = deviceName; device["data"]!["name"] = deviceName;
        package["sections"]!["devices"]!.AsArray().Add(device);
        package["sections"]!["hmiLibrary"]!.AsArray().Add(new JsonObject
        {
            ["key"] = symbolKey,
            ["data"] = new JsonObject { ["key"] = symbolKey, ["name"] = symbolKey, ["category"] = "工程回归", ["kind"] = "symbol",
                ["width"] = 100, ["height"] = 100, ["svg"] = "<svg viewBox=\"0 0 100 100\"><rect width=\"80\" height=\"80\"/></svg>" }
        });
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        package["sections"]!["screens"]!.AsArray().Add(new JsonObject
        {
            ["key"] = name,
            ["data"] = new JsonObject
            {
                ["name"] = name, ["publishedName"] = name,
                ["draft"] = JsonSerializer.SerializeToNode(new ScreenDocument(), options),
                ["published"] = JsonSerializer.SerializeToNode(new ScreenDocument
                {
                    Nodes = [new() { Id = "symbol", Type = "symbol", Symbol = symbol, Width = 100, Height = 100 }],
                    SymbolAssets = new() { [symbol] = "<svg><script>alert(1)</script></svg>" }
                }, options)
            }
        });
        var projects = _site.Services.GetRequiredService<Scada.Server.Projects.ProjectService>();
        async Task<string> PersistedStateAsync()
        {
            await using var db = await Factory().CreateDbContextAsync();
            return JsonSerializer.Serialize(new
            {
                sections = (await projects.ExportAsync(null, "test", CancellationToken.None)).Sections,
                versions = await db.ConfigVersions.CountAsync(),
                screens = await db.ProcessScreens.AsNoTracking().OrderBy(x => x.Id).ToListAsync(),
                library = await db.HmiLibrary.AsNoTracking().OrderBy(x => x.Id).ToListAsync()
            });
        }
        var before = await PersistedStateAsync();
        int originalLogs;
        await using (var db = await Factory().CreateDbContextAsync()) originalLogs = await runtime.OperationLogs.CountAsync();
        var preview = await PreviewAsync(admin, package);
        Assert.Contains(preview.GetProperty("errors").EnumerateArray(), error => error.GetString()!.Contains("符号快照") && error.GetString()!.Contains("script", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(before, await PersistedStateAsync());
        await using (var db = await Factory().CreateDbContextAsync()) Assert.Equal(originalLogs, await runtime.OperationLogs.CountAsync());
        var refused = await admin.PostAsJsonAsync("/api/project/import", new { package, resolution = "Skip", baseSha = preview.GetProperty("baseSha").GetString(), previewToken = preview.GetProperty("previewToken").GetString() });
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal(before, await PersistedStateAsync());
        await using var check = await Factory().CreateDbContextAsync();
        Assert.False(await check.Devices.AnyAsync(x => x.Name == deviceName));
        Assert.False(await check.HmiLibrary.AnyAsync(x => x.Key == symbolKey));
        Assert.False(await check.ProcessScreens.AnyAsync(x => x.Name == name));
    }

    [Fact]
    public async Task ConflictsCanOverwriteSkipOrRenameAndFailuresRollBackEverything()
    {
        var admin = await _site.ClientAsync("admin");
        var u = await SeedAsync(admin);
        var package = await ExportAsync(admin);
        var device = Item(package, "devices", "泵站" + u)["data"]!.AsObject(); device["pollIntervalMs"] = 4321;
        var report = Item(package, "reportTemplates", "日报" + u)["data"]!.AsObject(); report["scheduleDelayMin"] = 33;
        var rule = package["sections"]!["alarmRules"]!.AsArray().OfType<JsonObject>().Single(x => x["data"]!["message"]?.GetValue<string>() == "高" + u)["data"]!.AsObject(); rule["threshold"] = 77;
        var resolutions = new Dictionary<string, string> { [$"devices:泵站{u}"] = "Overwrite", [$"reportTemplates:日报{u}"] = "Rename" };
        var preview = await PreviewAsync(admin, package, "Skip", resolutions);
        var actions = preview.GetProperty("entries").EnumerateArray().ToDictionary(x => x.GetProperty("key").GetString()!, x => x.GetProperty("action").GetString());
        Assert.Equal("update", actions["泵站" + u]); Assert.Equal("rename", actions["日报" + u]); Assert.Equal("skip", actions.Single(x => x.Key.StartsWith($"@双倍流量{u}|")).Value);
        var change = preview.GetProperty("entries").EnumerateArray().Single(x => x.GetProperty("key").GetString() == "泵站" + u).GetProperty("changes")[0];
        Assert.Equal("pollIntervalMs", change.GetProperty("field").GetString()); Assert.Equal("4321", change.GetProperty("new").GetString());
        await Ok(await admin.PostAsJsonAsync("/api/project/import", new { package, resolution = "Skip", resolutions, baseSha = preview.GetProperty("baseSha").GetString(), previewToken = preview.GetProperty("previewToken").GetString() }));
        await using (var db = await Factory().CreateDbContextAsync())
        {
            Assert.Equal(4321, (await db.Devices.SingleAsync(x => x.Name == "泵站" + u)).PollIntervalMs);
            Assert.Equal(10, (await db.ReportTemplates.SingleAsync(x => x.Name == "日报" + u)).ScheduleDelayMin);
            Assert.Equal(33, (await db.ReportTemplates.SingleAsync(x => x.Name == $"日报{u}_导入")).ScheduleDelayMin);
            Assert.Equal(50, (await db.AlarmRules.SingleAsync(x => x.Message == "高" + u)).Threshold);
        }

        // 一项坏数据导致整体失败：新增设备也不能留下。
        var bad = await ExportAsync(admin);
        var devices = bad["sections"]!["devices"]!.AsArray();
        var extra = (JsonObject)Item(bad, "devices", "泵站" + u).DeepClone(); extra["key"] = "新设备" + u; extra["data"]!["name"] = "新设备" + u; devices.Add(extra);
        var badRule = (JsonObject)bad["sections"]!["alarmRules"]![0]!.DeepClone(); badRule["key"] = "x|High|9"; badRule["data"]!["tagRef"] = "不存在/测点"; bad["sections"]!["alarmRules"]!.AsArray().Add(badRule);
        var badPreview = await PreviewAsync(admin, bad);
        Assert.Contains(badPreview.GetProperty("errors").EnumerateArray(), x => x.GetString()!.Contains("不存在/测点"));
        var failed = await admin.PostAsJsonAsync("/api/project/import", new { package = bad, resolution = "Skip", baseSha = badPreview.GetProperty("baseSha").GetString(), previewToken = badPreview.GetProperty("previewToken").GetString() });
        Assert.Equal(HttpStatusCode.BadRequest, failed.StatusCode);
        await using (var db = await Factory().CreateDbContextAsync()) Assert.False(await db.Devices.AnyAsync(x => x.Name == "新设备" + u));
        // 预览后配置被改动：拒绝应用。
        var stale = await admin.PostAsJsonAsync("/api/project/import", new { package, resolution = "Overwrite", baseSha = "0000", previewToken = "stale" });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
    }

    [Fact]
    public async Task ImportAndExportFollowAreaPermissions()
    {
        var admin = await _site.ClientAsync("admin"); var cfg = await _site.ClientAsync("cfgA"); var op = await _site.ClientAsync("opA");
        Assert.Equal(HttpStatusCode.Forbidden, (await op.GetAsync("/api/project/export")).StatusCode);
        var partial = await ExportAsync(cfg);
        Assert.True(partial["partial"]!.GetValue<bool>());
        Assert.DoesNotContain(partial["sections"]!["devices"]!.AsArray(), x => x!["key"]!.GetValue<string>() == "B区设备");
        Assert.Contains(partial["sections"]!["devices"]!.AsArray(), x => x!["key"]!.GetValue<string>() == "A区设备");
        Assert.Empty(partial["sections"]!["screens"]!.AsArray()); // 画面需全局配置权限

        var full = await ExportAsync(admin);
        Item(full, "devices", "B区设备")["data"]!["pollIntervalMs"] = 2222;
        var preview = await PreviewAsync(cfg, full, "Overwrite");
        Assert.Contains(preview.GetProperty("forbidden").EnumerateArray(), x => x.GetString()!.Contains("B区设备"));
        var denied = await cfg.PostAsJsonAsync("/api/project/import", new { package = full, resolution = "Overwrite", baseSha = preview.GetProperty("baseSha").GetString(), previewToken = preview.GetProperty("previewToken").GetString() });
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.StartsWith("拒绝", (await _site.LastLogAsync(x => x.UserName == "cfgA" && x.Action == "导入工程"))!.Result);
        await using var db = await Factory().CreateDbContextAsync();
        Assert.NotEqual(2222, (await db.Devices.SingleAsync(x => x.Name == "B区设备")).PollIntervalMs);
    }

    [Fact]
    public async Task SnapshotsCompareAndRollbackWithImpactPreview()
    {
        var admin = await _site.ClientAsync("admin");
        var u = U();
        var snapshot = await Ok(await admin.PostAsJsonAsync("/api/project/versions", new { note = "基线" + u }));
        var v1 = snapshot.GetProperty("id").GetInt32();
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/project/versions", new { note = "" })).StatusCode);
        var device = (await Ok(await admin.PostAsJsonAsync("/api/devices", AuthorizationTests.Site.DeviceRequest("临时" + u, _site.AreaA)))).GetProperty("id").GetInt32();
        await Ok(await admin.PostAsJsonAsync("/api/tags", _site.TagBody(device, "临时点")));
        var seeded = await SeedAsync(admin); // 计算测点、计算任务（派生测点）、报警规则、报表模板、已发布画面
        await using (var db = await Factory().CreateDbContextAsync())
            await db.Devices.Where(x => x.Id == _site.DeviceA).ExecuteUpdateAsync(x => x.SetProperty(d => d.PollIntervalMs, 3333));

        var diff = await Ok(await admin.GetAsync($"/api/project/diff?from={v1}&to=current"));
        var entries = diff.GetProperty("entries").EnumerateArray().ToList();
        Assert.Contains(entries, x => x.GetProperty("key").GetString() == "临时" + u && x.GetProperty("action").GetString() == "add");
        Assert.Contains(entries, x => x.GetProperty("key").GetString() == "A区设备" && x.GetProperty("action").GetString() == "update");

        var cfg = await _site.ClientAsync("cfgA");
        var cfgDiff = await Ok(await cfg.GetAsync($"/api/project/diff?from={v1}&to=current"));
        Assert.True(cfgDiff.GetProperty("hidden").GetInt32() > 0); // B 区与全局对象对 cfgA 隐藏

        var impact = await Ok(await admin.PostAsync($"/api/project/versions/{v1}/rollback/preview", null));
        var actions = impact.GetProperty("entries").EnumerateArray().ToDictionary(x => x.GetProperty("finalKey").GetString()!, x => x.GetProperty("action").GetString());
        Assert.Equal("delete", actions["临时" + u]); Assert.Equal("delete", actions[$"临时{u}/临时点"]); Assert.Equal("update", actions["A区设备"]);
        Assert.Empty(impact.GetProperty("errors").EnumerateArray());
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"/api/project/versions/{v1}/rollback", new { baseSha = "stale", previewToken = "stale" })).StatusCode);
        var rolled = await Ok(await admin.PostAsJsonAsync($"/api/project/versions/{v1}/rollback", new { baseSha = impact.GetProperty("baseSha").GetString(), previewToken = impact.GetProperty("previewToken").GetString() }));

        await using (var db = await Factory().CreateDbContextAsync())
        {
            Assert.False(await db.Devices.AnyAsync(x => x.Name == "临时" + u));
            Assert.False(await db.Tags.AnyAsync(x => x.Name.Contains(seeded)));
            Assert.False(await db.CalcJobs.AnyAsync(x => x.Name.Contains(seeded)));
            Assert.False(await db.ProcessScreens.AnyAsync(x => x.Name.Contains(seeded)));
            Assert.False(await db.ReportTemplates.AnyAsync(x => x.Name.Contains(seeded)));
            Assert.Equal(1000, (await db.Devices.SingleAsync(x => x.Id == _site.DeviceA)).PollIntervalMs); // 编号保留，只回写内容
            var versions = await db.ConfigVersions.AsNoTracking().OrderByDescending(x => x.Id).Take(2).ToListAsync();
            Assert.Equal("rollback", versions[0].Kind); Assert.Equal("pre-rollback", versions[1].Kind);
            Assert.Equal(snapshot.GetProperty("contentSha256").GetString(), versions[0].ContentSha256);
        }
        var after = await Ok(await admin.GetAsync($"/api/project/diff?from={v1}&to=current"));
        Assert.Empty(after.GetProperty("entries").EnumerateArray());
        var versionPage = await admin.GetFromJsonAsync<JsonElement>("/api/project/versions?pageSize=1");
        Assert.Equal(rolled.GetProperty("versionId").GetInt32(), versionPage.GetProperty("items")[0].GetProperty("id").GetInt32());
        var log = await _site.LastLogAsync(x => x.Action == $"回滚到配置版本 #{v1}");
        Assert.Contains("pollIntervalMs", log!.Details);
        Assert.Equal(HttpStatusCode.Forbidden, (await cfg.GetAsync($"/api/project/versions/{v1}/download")).StatusCode);
    }

    private static JsonObject[] Rules(JsonObject package, string message) => package["sections"]!["alarmRules"]!.AsArray().OfType<JsonObject>().Where(x => x["data"]!["message"]?.GetValue<string>() == message).ToArray();

    [Fact]
    public async Task AlarmRuleKeysAreStableAndLegacyOrdinalPackagesStillMatch()
    {
        var admin = await _site.ClientAsync("admin");
        var u = U();
        var tag = (await Ok(await admin.PostAsJsonAsync("/api/tags", _site.TagBody(_site.DeviceA, "规则点" + u)))).GetProperty("id").GetInt32();
        object Rule(double threshold, string message) => new { tagId = tag, type = "High", threshold, level = "Warning", delaySec = 0, recoverDeadband = 0, enabled = true, message };
        var first = (await Ok(await admin.PostAsJsonAsync("/api/alarm-rules", Rule(50, "一" + u)))).GetProperty("id").GetInt32();
        await Ok(await admin.PostAsJsonAsync("/api/alarm-rules", Rule(60, "二" + u)));
        var before = await ExportAsync(admin);
        var secondKey = Rules(before, "二" + u).Single()["key"]!.GetValue<string>();
        Assert.StartsWith($"A区设备/规则点{u}|", secondKey); Assert.DoesNotContain("|High|", secondKey);

        // 旧格式包（无稳定键、按 测点|类型|序号）：与当前库按序号对应，无差异。
        var legacy = (JsonObject)before.DeepClone();
        foreach (var item in legacy["sections"]!["alarmRules"]!.AsArray().OfType<JsonObject>())
        {
            var data = item["data"]!.AsObject(); data.Remove("key");
        }
        var n = 0;
        foreach (var item in Rules(legacy, "一" + u).Concat(Rules(legacy, "二" + u))) item["key"] = $"A区设备/规则点{u}|High|{++n}";
        foreach (var item in legacy["sections"]!["alarmRules"]!.AsArray().OfType<JsonObject>().Where(x => !x["key"]!.GetValue<string>().Contains($"规则点{u}|")))
            item["key"] = item["key"]!.GetValue<string>().Split('|')[0] + "|" + item["data"]!["type"]!.GetValue<string>() + "|1";
        var legacyPreview = await PreviewAsync(admin, legacy, "Overwrite");
        Assert.DoesNotContain(legacyPreview.GetProperty("entries").EnumerateArray(), x => x.GetProperty("section").GetString() == "alarmRules" && x.GetProperty("key").GetString()!.Contains($"规则点{u}"));

        // 删除第一条后，第二条的键不变（旧序号方案下会从 2 变为 1）。
        Assert.True((await admin.DeleteAsync($"/api/alarm-rules/{first}")).IsSuccessStatusCode);
        var after = await ExportAsync(admin);
        Assert.Equal(secondKey, Rules(after, "二" + u).Single()["key"]!.GetValue<string>());
        var diff = await Ok(await admin.PostAsJsonAsync("/api/project/import/preview", new { package = before, resolution = "Overwrite" }));
        var ruleEntries = diff.GetProperty("entries").EnumerateArray().Where(x => x.GetProperty("section").GetString() == "alarmRules" && x.GetProperty("key").GetString()!.Contains($"规则点{u}")).ToList();
        Assert.Equal("add", Assert.Single(ruleEntries).GetProperty("action").GetString()); // 只补回被删的那条，第二条不被误判为修改

        // 冲突选择“改名”：作为另一条规则以新键新增。
        var changed = (JsonObject)after.DeepClone(); Rules(changed, "二" + u).Single()["data"]!["threshold"] = 66;
        var renamed = await PreviewAsync(admin, changed, "Rename");
        var entry = renamed.GetProperty("entries").EnumerateArray().Single(x => x.GetProperty("key").GetString() == secondKey);
        Assert.Equal("rename", entry.GetProperty("action").GetString()); Assert.NotEqual(secondKey, entry.GetProperty("finalKey").GetString());
        await using var db = await Factory().CreateDbContextAsync();
        Assert.All(await db.AlarmRules.Where(x => x.TagId == tag).ToListAsync(), x => Assert.Equal(32, x.Key.Length));
    }

    [Fact]
    public async Task PreviewsHaveNoRuntimeOrOutOfTransactionSideEffects()
    {
        var admin = await _site.ClientAsync("admin");
        var v1 = (await Ok(await admin.PostAsJsonAsync("/api/project/versions", new { note = "副作用基线" }))).GetProperty("id").GetInt32();
        var u = await SeedAsync(admin);
        await Ok(await admin.PostAsJsonAsync("/api/alarm-rules", new { tagId = _site.TagA, type = "High", threshold = 1, level = "Warning", delaySec = 0, recoverDeadband = 0, enabled = true, message = "副作用" + u }));
        var package = await ExportAsync(admin);
        // 一个会动到所有分区的包：新区域/角色、改设备、加测点、改计算、删画面引用等。
        package["sections"]!["areas"]!.AsArray().Add(new JsonObject { ["key"] = "新区" + u, ["data"] = new JsonObject { ["name"] = "新区" + u, ["description"] = "" } });
        package["sections"]!["roles"]!.AsArray().Add(new JsonObject { ["key"] = "新角色" + u, ["data"] = new JsonObject { ["name"] = "新角色" + u, ["description"] = "", ["permissions"] = "View" } });
        Item(package, "devices", "A区设备")["data"]!["pollIntervalMs"] = 4321;
        foreach (var rule in package["sections"]!["alarmRules"]!.AsArray().OfType<JsonObject>()) rule["data"]!["threshold"] = 99;

        var reloader = _site.Services.GetRequiredService<Scada.Server.Services.ConfigReloader>();
        var engine = _site.Services.GetRequiredService<Scada.Engine.Calculations.CalcJobEngine>();
        var models = _site.Services.GetRequiredService<AccessModelProvider>();
        var snapshot = _site.Services.GetRequiredService<Scada.Core.Interfaces.IConfigSnapshot>();
        async Task<object> StateAsync()
        {
            await using var db = await Factory().CreateDbContextAsync();
            await using var runtime = await _site.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>().CreateDbContextAsync();
            return new
            {
                reloads = reloader.ReloadCount, engine = engine.ReloadRequestCount, generation = models.Generation,
                logs = await runtime.OperationLogs.CountAsync(), versions = await db.ConfigVersions.CountAsync(), events = await runtime.AlarmEvents.CountAsync(x => x.EndTs == null),
                areas = await db.Areas.CountAsync(), tags = snapshot.Tags.Count, snapshotVersion = snapshot.Version, sha = (await Ok(await admin.PostAsync($"/api/project/versions/{v1}/rollback/preview", null))).GetProperty("baseSha").GetString()
            };
        }
        var cfg = await _site.ClientAsync("cfgA"); // 登录本身会写审计，放在取基线之前
        var state = System.Text.Json.JsonSerializer.Serialize(await StateAsync());
        var preview = await PreviewAsync(admin, package, "Overwrite");
        Assert.Empty(preview.GetProperty("errors").EnumerateArray());
        Assert.Contains(preview.GetProperty("entries").EnumerateArray(), x => x.GetProperty("section").GetString() == "roles");
        var denied = await PreviewAsync(cfg, package, "Overwrite"); // 越权项只在预览结果中列出，不写拒绝审计
        Assert.NotEmpty(denied.GetProperty("forbidden").EnumerateArray());
        await Ok(await admin.PostAsync($"/api/project/versions/{v1}/rollback/preview", null)); // 镜像预览：删除计算任务（关闭报警事件）、删画面等
        var now = System.Text.Json.JsonSerializer.Serialize(await StateAsync());
        Assert.Equal(state, now);
    }

    [Fact]
    public async Task ExcludedOperationalStateIsPreservedAcrossPreviewAndPublish()
    {
        var admin = await _site.ClientAsync("admin");
        var u = U();
        var rule = (await Ok(await admin.PostAsJsonAsync("/api/alarm-rules", new { tagId = _site.TagA, type = "Low", threshold = -5, level = "Warning", delaySec = 0, recoverDeadband = 0, enabled = true, message = "停用" + u }))).GetProperty("id").GetInt32();
        var package = await ExportAsync(admin);
        Rules(package, "停用" + u).Single()["data"]!["threshold"] = -6;
        var preview = await PreviewAsync(admin, package, "Overwrite");
        // 预览之后有人把规则停用：停用状态不入包也不入冲突哈希，发布不报 409，且停用状态被保留。
        await Ok(await admin.PostAsJsonAsync($"/api/alarm-rules/{rule}/out-of-service", new { outOfService = true, reason = "检修" }));
        await Ok(await admin.PostAsJsonAsync("/api/project/import", new { package, resolution = "Overwrite", baseSha = preview.GetProperty("baseSha").GetString(), previewToken = preview.GetProperty("previewToken").GetString() }));
        await using var db = await Factory().CreateDbContextAsync();
        var saved = await db.AlarmRules.SingleAsync(x => x.Id == rule);
        Assert.Equal(-6, saved.Threshold); Assert.True(saved.OutOfService); Assert.Equal("检修", saved.OutOfServiceReason);
    }

    [Fact]
    public async Task ScreenPublishSnapshotFailureIsReportedInResultAndHealth()
    {
        var site = new AuthorizationTests.Site(); await site.InitializeAsync();
        try
        {
            var admin = await site.ClientAsync("admin");
            var screen = (await Ok(await admin.PostAsJsonAsync("/api/screens", new { name = "快照失败画面" }))).GetProperty("id").GetInt32();
            await using (var db = await Factory(site).CreateDbContextAsync()) await db.Database.ExecuteSqlRawAsync("ALTER TABLE ConfigVersions RENAME TO ConfigVersionsBroken");
            var published = await Ok(await admin.PostAsJsonAsync($"/api/screens/{screen}/publish", new { revision = 1 }));
            Assert.Equal(JsonValueKind.Null, published.GetProperty("versionId").ValueKind);
            Assert.Contains("快照失败", published.GetProperty("warning").GetString());
            var health = await Ok(await admin.GetAsync("/api/health"));
            Assert.Contains(health.GetProperty("warnings").EnumerateArray(), x => x.GetProperty("code").GetString() == "config_snapshot_failed");
            await using (var db = await Factory(site).CreateDbContextAsync()) await db.Database.ExecuteSqlRawAsync("ALTER TABLE ConfigVersionsBroken RENAME TO ConfigVersions");
            await Ok(await admin.PostAsJsonAsync("/api/project/versions", new { note = "补快照" }));
            health = await Ok(await admin.GetAsync("/api/health"));
            Assert.DoesNotContain(health.GetProperty("warnings").EnumerateArray(), x => x.GetProperty("code").GetString() == "config_snapshot_failed");
        }
        finally { await site.DisposeAsync(); }
    }

    [Fact]
    public async Task PreviewTokenBindsPackageAndConflictStrategy()
    {
        var site = new AuthorizationTests.Site(); await site.InitializeAsync();
        try
        {
            var admin = await site.ClientAsync("admin");
            var package = JsonNode.Parse(await (await admin.GetAsync("/api/project/export")).Content.ReadAsStringAsync())!.AsObject();
            Item(package, "devices", "A区设备")["data"]!["pollIntervalMs"] = 1234;
            var preview = await Ok(await admin.PostAsJsonAsync("/api/project/import/preview", new { package, resolution = "Overwrite" }));
            var baseSha = preview.GetProperty("baseSha").GetString();
            var token = preview.GetProperty("previewToken").GetString();
            Assert.False(string.IsNullOrWhiteSpace(token));

            // 换冲突策略：凭据不再匹配。
            var changedStrategy = await admin.PostAsJsonAsync("/api/project/import",
                new { package, resolution = "Skip", baseSha, previewToken = token });
            Assert.Equal(HttpStatusCode.Conflict, changedStrategy.StatusCode);

            // 换工程包：凭据不再匹配。
            var other = JsonNode.Parse(await (await admin.GetAsync("/api/project/export")).Content.ReadAsStringAsync())!.AsObject();
            Item(other, "devices", "A区设备")["data"]!["pollIntervalMs"] = 4321;
            var changedPackage = await admin.PostAsJsonAsync("/api/project/import",
                new { package = other, resolution = "Overwrite", baseSha, previewToken = token });
            Assert.Equal(HttpStatusCode.Conflict, changedPackage.StatusCode);

            // 与预览一致时才允许发布。
            var applied = await Ok(await admin.PostAsJsonAsync("/api/project/import",
                new { package, resolution = "Overwrite", baseSha, previewToken = token }));
            Assert.Equal("done", applied.GetProperty("publish").GetProperty("stage").GetString());
        }
        finally { await site.DisposeAsync(); }
    }

    [Fact]
    public async Task VersionHistorySupportsPagingAndFilters()
    {
        var admin = await _site.ClientAsync("admin");
        var note = "分页检索" + U();
        var ids = new List<int>();
        for (var i = 0; i < 3; i++)
            ids.Add((await Ok(await admin.PostAsJsonAsync("/api/project/versions", new { note = $"{note}-{i}" }))).GetProperty("id").GetInt32());

        var page = await Ok(await admin.GetAsync($"/api/project/versions?page=2&pageSize=2&note={Uri.EscapeDataString(note)}"));
        Assert.Equal(3, page.GetProperty("total").GetInt32());
        Assert.Equal(1, page.GetProperty("items").GetArrayLength());
        Assert.Equal(ids[0], page.GetProperty("items")[0].GetProperty("id").GetInt32());

        var exact = await Ok(await admin.GetAsync($"/api/project/versions?version={ids[1]}"));
        Assert.Equal(ids[1], Assert.Single(exact.GetProperty("items").EnumerateArray()).GetProperty("id").GetInt32());

        var byUser = await Ok(await admin.GetAsync($"/api/project/versions?createdBy=admin&note={Uri.EscapeDataString(note)}"));
        Assert.Equal(3, byUser.GetProperty("total").GetInt32());

        var tomorrow = DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeMilliseconds();
        var future = await Ok(await admin.GetAsync($"/api/project/versions?fromTs={tomorrow}&note={Uri.EscapeDataString(note)}"));
        Assert.Equal(0, future.GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task PublishRuntimeFailureReportsSavedVersionAndRetryApplies()
    {
        var site = new FailingReloadSite(); await site.InitializeAsync();
        try
        {
            var admin = await site.ClientAsync("admin");
            var u = U();
            var snapshotId = (await Ok(await admin.PostAsJsonAsync("/api/project/versions", new { note = "运行失败基线" + u }))).GetProperty("id").GetInt32();
            await Ok(await admin.PostAsJsonAsync("/api/devices", AuthorizationTests.Site.DeviceRequest("重载失败设备" + u, site.AreaA)));
            var preview = await Ok(await admin.PostAsync($"/api/project/versions/{snapshotId}/rollback/preview", null));
            var failing = (FailingReloadSnapshot)site.Services.GetRequiredService<IConfigSnapshot>();
            failing.FailReload = true;
            var applied = await Ok(await admin.PostAsJsonAsync($"/api/project/versions/{snapshotId}/rollback",
                new { baseSha = preview.GetProperty("baseSha").GetString(), previewToken = preview.GetProperty("previewToken").GetString() }));
            var versionId = applied.GetProperty("versionId").GetInt32();
            Assert.True(versionId > 0);
            Assert.Equal("runtime", applied.GetProperty("publish").GetProperty("stage").GetString());
            Assert.Contains("模拟运行时重载失败", applied.GetProperty("publish").GetProperty("error").GetString());
            var failedStatus = applied.GetProperty("publish").GetProperty("status");
            Assert.True(failedStatus.GetProperty("saved").GetBoolean());
            Assert.False(failedStatus.GetProperty("runtimeLoaded").GetBoolean());
            Assert.Contains("模拟运行时重载失败", failedStatus.GetProperty("runtimeError").GetString());
            Assert.True(failedStatus.GetProperty("gatewaysApplied").GetBoolean());
            await using (var db = await Factory(site).CreateDbContextAsync())
                Assert.False(await db.Devices.AnyAsync(x => x.Name == "重载失败设备" + u));

            failing.FailReload = false;
            var retried = await Ok(await admin.PostAsync($"/api/project/versions/{versionId}/publish", null));
            Assert.Equal("done", retried.GetProperty("stage").GetString());
            var retriedStatus = retried.GetProperty("status");
            Assert.True(retriedStatus.GetProperty("saved").GetBoolean());
            Assert.True(retriedStatus.GetProperty("runtimeLoaded").GetBoolean());
            Assert.Equal(JsonValueKind.Null, retriedStatus.GetProperty("runtimeError").ValueKind);
        }
        finally { await site.DisposeAsync(); }
    }

    [Fact]
    public async Task PublishStatusSeparatesSavedRuntimeAndGatewayStages()
    {
        var site = new AuthorizationTests.Site(); await site.InitializeAsync();
        try
        {
            var admin = await site.ClientAsync("admin");
            var u = U();
            var gatewayName = "待应用网关" + u;
            await using (var db = await Factory(site).CreateDbContextAsync())
            {
                db.Gateways.Add(new AcquisitionGateway { Name = gatewayName, Enabled = true, TokenHash = "hash-" + u });
                await db.SaveChangesAsync();
            }
            var tag = await Ok(await admin.PostAsJsonAsync("/api/tags", site.TagBody(site.DeviceA, "三阶段点" + u)));
            var tagId = tag.GetProperty("id").GetInt32();
            var package = await ExportAsync(admin);
            var key = $"A区设备/三阶段点{u}";
            Item(package, "tags", key)["data"]!["scale"] = 2.0;
            var preview = await PreviewAsync(admin, package, "Overwrite");
            Assert.Empty(preview.GetProperty("errors").EnumerateArray());
            Assert.Equal(JsonValueKind.Null, preview.GetProperty("status").ValueKind);
            var applied = await Ok(await admin.PostAsJsonAsync("/api/project/import", new { package, resolution = "Overwrite", baseSha = preview.GetProperty("baseSha").GetString(), previewToken = preview.GetProperty("previewToken").GetString() }));
            Assert.Equal("done", applied.GetProperty("publish").GetProperty("stage").GetString());
            var status = applied.GetProperty("status");
            Assert.True(status.GetProperty("saved").GetBoolean());
            Assert.Equal(applied.GetProperty("versionId").GetInt32(), status.GetProperty("versionId").GetInt32());
            Assert.True(status.GetProperty("runtimeLoaded").GetBoolean());
            Assert.False(status.GetProperty("gatewaysApplied").GetBoolean());
            var gateway = Assert.Single(status.GetProperty("gateways").EnumerateArray());
            Assert.Equal(gatewayName, gateway.GetProperty("name").GetString());
            Assert.True(gateway.GetProperty("enabled").GetBoolean());
            Assert.False(gateway.GetProperty("applied").GetBoolean());

            // 网关停用后不再要求它应用配置：三阶段状态中仅网关阶段通过。
            await using (var db = await Factory(site).CreateDbContextAsync())
            {
                var row = await db.Gateways.SingleAsync(x => x.Name == gatewayName);
                row.Enabled = false; await db.SaveChangesAsync();
            }
            var second = await ExportAsync(admin);
            Item(second, "tags", key)["data"]!["scale"] = 3.0;
            var preview2 = await PreviewAsync(admin, second, "Overwrite");
            var applied2 = await Ok(await admin.PostAsJsonAsync("/api/project/import", new { package = second, resolution = "Overwrite", baseSha = preview2.GetProperty("baseSha").GetString(), previewToken = preview2.GetProperty("previewToken").GetString() }));
            var status2 = applied2.GetProperty("status");
            Assert.True(status2.GetProperty("saved").GetBoolean());
            Assert.True(status2.GetProperty("runtimeLoaded").GetBoolean());
            Assert.True(status2.GetProperty("gatewaysApplied").GetBoolean());
            Assert.True(Assert.Single(status2.GetProperty("gateways").EnumerateArray()).GetProperty("applied").GetBoolean());
            await using (var db = await Factory(site).CreateDbContextAsync())
                Assert.Equal(3.0, (await db.Tags.SingleAsync(x => x.Id == tagId)).Scale);
        }
        finally { await site.DisposeAsync(); }
    }

    [Fact]
    public async Task StalePreviewIsRejectedWhenAnotherEngineerChangesSameTag()
    {
        var site = new AuthorizationTests.Site(); await site.InitializeAsync();
        try
        {
            var admin = await site.ClientAsync("admin");
            var package = await ExportAsync(admin);
            const string key = "A区设备/A温度";
            Item(package, "tags", key)["data"]!["scale"] = 5.0;
            var preview = await PreviewAsync(admin, package, "Overwrite");
            Assert.Empty(preview.GetProperty("errors").EnumerateArray());
            var oldBase = preview.GetProperty("baseSha").GetString();
            var oldToken = preview.GetProperty("previewToken").GetString();
            Assert.Contains(preview.GetProperty("impact").GetProperty("writableTags").EnumerateArray(),
                x => x.GetProperty("name").GetString() == key && x.GetProperty("action").GetString() == "update");

            // 工程师乙在甲预览之后把同一测点量程改为 9：甲手里的旧基准与凭据必须失效。
            await Ok(await admin.PutAsJsonAsync($"/api/tags/{site.TagA}", new
            {
                deviceId = site.DeviceA, name = "A温度", description = "乙修改", area = "HoldingRegister", address = 0,
                dataType = "Float", scale = 9.0, offset = 0.0, writable = true, archiveMode = "None", deadband = 0.0, archivePeriodSec = 600
            }));
            await using (var db = await Factory(site).CreateDbContextAsync())
                Assert.Equal(9.0, (await db.Tags.SingleAsync(x => x.Id == site.TagA)).Scale);
            var stale = await admin.PostAsJsonAsync("/api/project/import",
                new { package, resolution = "Overwrite", baseSha = oldBase, previewToken = oldToken });
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
            Assert.Contains("预览之后工程配置已被修改", await stale.Content.ReadAsStringAsync());
            await using (var db = await Factory(site).CreateDbContextAsync())
                Assert.Equal(9.0, (await db.Tags.SingleAsync(x => x.Id == site.TagA)).Scale);

            // 重新预览会基于乙的新值计算差异；确认后才允许发布。
            var fresh = await PreviewAsync(admin, package, "Overwrite");
            Assert.NotEqual(oldBase, fresh.GetProperty("baseSha").GetString());
            Assert.NotEqual(oldToken, fresh.GetProperty("previewToken").GetString());
            Assert.Contains(fresh.GetProperty("entries").EnumerateArray(),
                x => x.GetProperty("section").GetString() == "tags" && x.GetProperty("key").GetString() == key);
            await Ok(await admin.PostAsJsonAsync("/api/project/import",
                new { package, resolution = "Overwrite", baseSha = fresh.GetProperty("baseSha").GetString(), previewToken = fresh.GetProperty("previewToken").GetString() }));
            await using (var db = await Factory(site).CreateDbContextAsync())
                Assert.Equal(5.0, (await db.Tags.SingleAsync(x => x.Id == site.TagA)).Scale);
        }
        finally { await site.DisposeAsync(); }
    }

    [Fact]
    public async Task PreviewReportsImpactedRuntimeObjectsForImportAndRollback()
    {
        var site = new AuthorizationTests.Site(); await site.InitializeAsync();
        try
        {
            var admin = await site.ClientAsync("admin");
            var u = U();
            var tagName = "影响点" + u;
            var tagId = (await Ok(await admin.PostAsJsonAsync("/api/tags", site.TagBody(site.DeviceA, tagName)))).GetProperty("id").GetInt32();
            var tagKey = $"A区设备/{tagName}";
            await Ok(await admin.PostAsJsonAsync("/api/alarm-rules", new
            {
                tagId, type = "High", threshold = 50, level = "Warning", delaySec = 0, recoverDeadband = 0, enabled = true, message = "影响告警" + u
            }));

            var screenName = "影响画面" + u;
            var screenId = (await Ok(await admin.PostAsJsonAsync("/api/screens", new { name = screenName }))).GetProperty("id").GetInt32();
            var document = new
            {
                schemaVersion = 1, width = 800, height = 600, background = "#101b2d",
                nodes = new object[] { new { id = "n1", type = "value", x = 10, y = 10, width = 100, height = 40, tagId } }
            };
            await Ok(await admin.PutAsJsonAsync($"/api/screens/{screenId}", new { name = screenName, document, revision = 1 }));
            await Ok(await admin.PostAsJsonAsync($"/api/screens/{screenId}/publish", new { revision = 2 }));

            var layoutName = "影响布局" + u;
            var layout = await Ok(await admin.PostAsJsonAsync("/api/hmi/layouts", new
            {
                name = layoutName,
                document = new
                {
                    monitors = new object[]
                    {
                        new
                        {
                            name = "左屏", columns = 12, rows = 12,
                            regions = new object[] { new { id = "main", kind = "screen", screenId, row = 1, col = 1, rowSpan = 12, colSpan = 12 } }
                        }
                    }
                }
            }));
            await Ok(await admin.PostAsJsonAsync($"/api/hmi/layouts/{layout.GetProperty("id").GetInt32()}/publish",
                new { revision = layout.GetProperty("revision").GetInt32(), note = "运行" }));

            var templateName = "影响模板" + u;
            var recipeName = "影响配方" + u;
            var template = await Ok(await admin.PostAsJsonAsync("/api/recipes/templates", new
            {
                name = templateName, areaId = site.AreaA, dualApproval = false,
                parameters = new object[] { new { key = "temp", name = "温度", tagId, unit = "C", min = 0, max = 200 } }
            }));
            var templateId = template.GetProperty("id").GetInt32();
            var recipe = await Ok(await admin.PostAsJsonAsync("/api/recipes", new
            {
                templateId, name = recipeName, values = new[] { new { key = "temp", value = 50 } }, note = "初版"
            }));
            var recipeId = recipe.GetProperty("recipe").GetProperty("id").GetInt32();
            await Ok(await admin.PostAsJsonAsync($"/api/recipes/{recipeId}/versions/1/publish", new { }));
            var batchNumber = "BN-" + u;
            var runtimeFactory = site.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();
            await using (var runtime = await runtimeFactory.CreateDbContextAsync())
            {
                runtime.ProductionBatches.Add(new ProductionBatch
                {
                    BatchNumber = batchNumber, AreaId = site.AreaA, UnitId = 0, UnitName = "",
                    RecipeId = recipeId, RecipeName = recipeName, RecipeVersion = 1,
                    Status = ProductionBatchStatus.Running, StartedTs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), StartedBy = "admin"
                });
                await runtime.SaveChangesAsync();
            }

            var package = await ExportAsync(admin);
            var ruleItem = package["sections"]!["alarmRules"]!.AsArray().OfType<JsonObject>()
                .Single(x => x["data"]!["tagRef"]?.GetValue<string>() == tagKey);
            var ruleKey = ruleItem["key"]!.GetValue<string>();
            Item(package, "tags", tagKey)["data"]!["scale"] = 7.0;
            var preview = await PreviewAsync(admin, package, "Overwrite");
            Assert.Empty(preview.GetProperty("errors").EnumerateArray());
            var impact = preview.GetProperty("impact");
            Assert.Contains(impact.GetProperty("writableTags").EnumerateArray(), x => x.GetProperty("name").GetString() == tagKey && x.GetProperty("action").GetString() == "update");
            Assert.Contains(impact.GetProperty("alarmRules").EnumerateArray(), x => x.GetProperty("name").GetString() == ruleKey && x.GetProperty("action").GetString() == "affected");
            Assert.Contains(impact.GetProperty("runningScreens").EnumerateArray(), x => x.GetProperty("name").GetString() == screenName && x.GetProperty("action").GetString() == "affected"
                && x.GetProperty("refs").EnumerateArray().Any(r => r.GetString() == layoutName));
            Assert.Contains(impact.GetProperty("runningScreens").EnumerateArray(), x => x.GetProperty("name").GetString() == layoutName
                && x.GetProperty("refs").EnumerateArray().Any(r => r.GetString() == screenName));
            var recipeImpact = Assert.Single(impact.GetProperty("inUseRecipes").EnumerateArray(), x => x.GetProperty("name").GetString() == $"{templateName}/{recipeName}");
            Assert.Equal("affected", recipeImpact.GetProperty("action").GetString());
            Assert.Contains(recipeImpact.GetProperty("refs").EnumerateArray(), r => r.GetString() == batchNumber);
            Assert.Contains(impact.GetProperty("activeBatches").EnumerateArray(), x => x.GetProperty("name").GetString() == batchNumber
                && x.GetProperty("refs").EnumerateArray().Any(r => r.GetString() == recipeName));

            // 回滚预览：先留快照，再把测点量程改回当前环境，预览回滚到快照同样给出五类影响。
            var baseline = (await Ok(await admin.PostAsJsonAsync("/api/project/versions", new { note = "影响基线" + u }))).GetProperty("id").GetInt32();
            await Ok(await admin.PutAsJsonAsync($"/api/tags/{tagId}", new
            {
                deviceId = site.DeviceA, name = tagName, description = "", area = "HoldingRegister", address = site.NextTagAddress(),
                dataType = "Float", scale = 8.0, offset = 0.0, writable = true, archiveMode = "None", deadband = 0.0, archivePeriodSec = 600
            }));
            var rollbackPreview = await Ok(await admin.PostAsync($"/api/project/versions/{baseline}/rollback/preview", null));
            var rollbackImpact = rollbackPreview.GetProperty("impact");
            Assert.Contains(rollbackImpact.GetProperty("writableTags").EnumerateArray(), x => x.GetProperty("name").GetString() == tagKey);
            Assert.Contains(rollbackImpact.GetProperty("alarmRules").EnumerateArray(), x => x.GetProperty("name").GetString() == ruleKey);
            Assert.Contains(rollbackImpact.GetProperty("runningScreens").EnumerateArray(), x => x.GetProperty("name").GetString() == screenName);
            Assert.Contains(rollbackImpact.GetProperty("inUseRecipes").EnumerateArray(), x => x.GetProperty("name").GetString() == $"{templateName}/{recipeName}");
            Assert.Contains(rollbackImpact.GetProperty("activeBatches").EnumerateArray(), x => x.GetProperty("name").GetString() == batchNumber);
        }
        finally { await site.DisposeAsync(); }
    }

    [Fact]
    public async Task RollbackVerifiesRuntimeDevicesGatewaysAndPreservesSiteAndCredentials()
    {
        var site = new RollbackVerifySite(); await site.InitializeAsync();
        try
        {
            var admin = await site.ClientAsync("admin");
            var u = U();
            var opcName = "凭据设备" + u;
            var created = await admin.PostAsJsonAsync("/api/devices", new
            {
                name = opcName, protocol = "OpcUa", host = "127.0.0.1", port = 4840, stationNumber = 1, byteOrder = "ABCD",
                pollIntervalMs = 1000, timeoutMs = 500, enabled = false, areaId = site.AreaA,
                opcEndpointUrl = "opc.tcp://127.0.0.1:4840", opcPassword = "Secret123!"
            });
            Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync());
            var opcDeviceId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
            string? protectedBefore;
            await using (var db = await Factory(site).CreateDbContextAsync())
            {
                var device = await db.Devices.SingleAsync(x => x.Id == opcDeviceId);
                protectedBefore = device.OpcPasswordProtected;
                Assert.False(string.IsNullOrEmpty(protectedBefore));
            }
            var siteBefore = await Ok(await admin.GetAsync("/api/external/status"));
            Assert.Equal("127.0.0.1", siteBefore.GetProperty("modbusSlave").GetProperty("listenAddress").GetString());
            Assert.Equal(15511, siteBefore.GetProperty("modbusSlave").GetProperty("port").GetInt32());

            var baseline = (await Ok(await admin.PostAsJsonAsync("/api/project/versions", new { note = "回滚核对基线" + u }))).GetProperty("id").GetInt32();
            var extraName = "回滚前新增设备" + u;
            await Ok(await admin.PostAsJsonAsync("/api/devices", AuthorizationTests.Site.DeviceRequest(extraName, site.AreaA)));
            var preview = await Ok(await admin.PostAsync($"/api/project/versions/{baseline}/rollback/preview", null));
            Assert.Contains(preview.GetProperty("entries").EnumerateArray(),
                x => x.GetProperty("section").GetString() == "devices" && x.GetProperty("key").GetString() == extraName && x.GetProperty("action").GetString() == "delete");
            var applied = await Ok(await admin.PostAsJsonAsync($"/api/project/versions/{baseline}/rollback",
                new { baseSha = preview.GetProperty("baseSha").GetString(), previewToken = preview.GetProperty("previewToken").GetString() }));
            Assert.Equal("done", applied.GetProperty("publish").GetProperty("stage").GetString());
            var status = applied.GetProperty("status");
            Assert.True(status.GetProperty("saved").GetBoolean());
            Assert.True(status.GetProperty("runtimeLoaded").GetBoolean());
            Assert.True(status.GetProperty("gatewaysApplied").GetBoolean());

            var verification = applied.GetProperty("verification");
            Assert.Equal(applied.GetProperty("versionId").GetInt32(), verification.GetProperty("versionId").GetInt32());
            Assert.True(verification.GetProperty("runtime").GetProperty("version").GetInt32() > 0);
            Assert.True(verification.GetProperty("runtime").GetProperty("deviceCount").GetInt32() >= 3);
            Assert.Contains(verification.GetProperty("devices").EnumerateArray(), x => x.GetProperty("id").GetInt32() == opcDeviceId && x.GetProperty("name").GetString() == opcName);
            Assert.DoesNotContain(verification.GetProperty("devices").EnumerateArray(), x => x.GetProperty("name").GetString() == extraName);
            Assert.True(verification.GetProperty("gatewaysApplied").GetBoolean());
            Assert.True(verification.GetProperty("siteSettingsPreserved").GetBoolean());
            Assert.True(verification.GetProperty("localCredentialsPreserved").GetBoolean());
            Assert.Contains(verification.GetProperty("listenAddresses").EnumerateArray(), x => x.GetString() == "modbusSlave 127.0.0.1:15511");

            var siteAfter = await Ok(await admin.GetAsync("/api/external/status"));
            Assert.Equal(siteBefore.GetProperty("modbusSlave").GetProperty("listenAddress").GetString(), siteAfter.GetProperty("modbusSlave").GetProperty("listenAddress").GetString());
            Assert.Equal(siteBefore.GetProperty("modbusSlave").GetProperty("port").GetInt32(), siteAfter.GetProperty("modbusSlave").GetProperty("port").GetInt32());
            await using (var db = await Factory(site).CreateDbContextAsync())
            {
                Assert.False(await db.Devices.AnyAsync(x => x.Name == extraName));
                var device = await db.Devices.SingleAsync(x => x.Id == opcDeviceId);
                Assert.Equal(protectedBefore, device.OpcPasswordProtected);
                Assert.NotEmpty(await db.Users.ToListAsync());
            }
            // 本机账号凭据未被回滚覆盖：仍能用原密码重新登录。
            var login = await admin.PostAsJsonAsync("/api/auth/login", new { userName = "admin", password = "admin123" });
            Assert.True(login.IsSuccessStatusCode, await login.Content.ReadAsStringAsync());
        }
        finally { await site.DisposeAsync(); }
    }

    private sealed class RollbackVerifySite : AuthorizationTests.Site
    {
        protected override void ConfigureSettings(Microsoft.AspNetCore.Hosting.IWebHostBuilder b)
        {
            b.UseSetting("External:ModbusSlave:ListenAddress", "127.0.0.1");
            b.UseSetting("External:ModbusSlave:Port", "15511");
        }
    }

    [Fact]
    public async Task AlarmCloseFailureReportsSavedVersionAndRetryClosesOrphans()
    {
        var site = new AuthorizationTests.Site(); await site.InitializeAsync();
        try
        {
            var admin = await site.ClientAsync("admin");
            var u = U();
            var snapshotId = (await Ok(await admin.PostAsJsonAsync("/api/project/versions", new { note = "告警失败基线" + u }))).GetProperty("id").GetInt32();
            var deviceId = (await Ok(await admin.PostAsJsonAsync("/api/devices", AuthorizationTests.Site.DeviceRequest("告警失败设备" + u, site.AreaA)))).GetProperty("id").GetInt32();
            await Ok(await admin.PostAsJsonAsync("/api/tags", site.TagBody(deviceId, "告警失败点")));
            var preview = await Ok(await admin.PostAsync($"/api/project/versions/{snapshotId}/rollback/preview", null));
            var runtimeFactory = site.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();
            await using (var runtime = await runtimeFactory.CreateDbContextAsync())
                await runtime.Database.ExecuteSqlRawAsync("ALTER TABLE AlarmEvent RENAME TO AlarmEventBroken");
            var applied = await Ok(await admin.PostAsJsonAsync($"/api/project/versions/{snapshotId}/rollback",
                new { baseSha = preview.GetProperty("baseSha").GetString(), previewToken = preview.GetProperty("previewToken").GetString() }));
            var versionId = applied.GetProperty("versionId").GetInt32();
            Assert.True(versionId > 0);
            Assert.Equal("alarms", applied.GetProperty("publish").GetProperty("stage").GetString());
            await using (var runtime = await runtimeFactory.CreateDbContextAsync())
                await runtime.Database.ExecuteSqlRawAsync("ALTER TABLE AlarmEventBroken RENAME TO AlarmEvent");

            var retried = await Ok(await admin.PostAsync($"/api/project/versions/{versionId}/publish", null));
            Assert.Equal("done", retried.GetProperty("stage").GetString());
        }
        finally { await site.DisposeAsync(); }
    }

    [Fact]
    public async Task RetryPublishRejectsMissingVersion()
    {
        var admin = await _site.ClientAsync("admin");
        var response = await admin.PostAsync("/api/project/versions/999999/publish", null);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private sealed class FailingReloadSite : AuthorizationTests.Site
    {
        protected override void ConfigureServices(IServiceCollection services)
        {
            services.RemoveAll<IConfigSnapshot>();
            services.AddSingleton<IConfigSnapshot>(sp => new FailingReloadSnapshot(
                new ConfigSnapshot(sp.GetRequiredService<IDbContextFactory<ConfigDbContext>>())));
        }
    }

    private sealed class FailingReloadSnapshot(IConfigSnapshot inner) : IConfigSnapshot
    {
        public bool FailReload { get; set; }
        public IReadOnlyList<Device> Devices => inner.Devices;
        public IReadOnlyList<Tag> Tags => inner.Tags;
        public IReadOnlyList<Area> Areas => inner.Areas;
        public IReadOnlyList<AlarmRule> AlarmRules => inner.AlarmRules;
        public int Version => inner.Version;
        public int CollectionVersion => inner.CollectionVersion;
        public int AlarmVersion => inner.AlarmVersion;
        public int AddressSpaceVersion => inner.AddressSpaceVersion;
        public long LoadedAt => inner.LoadedAt;
        public Task ReloadAsync(CancellationToken cancellationToken = default) =>
            FailReload ? throw new InvalidOperationException("模拟运行时重载失败") : inner.ReloadAsync(cancellationToken);
        public bool TryGetTag(int tagId, out Tag tag) => inner.TryGetTag(tagId, out tag);
        public bool TryGetDevice(int deviceId, out Device device) => inner.TryGetDevice(deviceId, out device);
        public IReadOnlyList<Tag> TagsOfDevice(int deviceId) => inner.TagsOfDevice(deviceId);
        public bool TryGetArea(int areaId, out Area area) => inner.TryGetArea(areaId, out area);
    }
}
