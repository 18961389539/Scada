using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Data;

namespace Scada.Server.Tests;

public sealed class ScreenConfigSchemaAcceptanceTests(ControlTests.ControlSite site) : IClassFixture<ControlTests.ControlSite>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static string Key() => "schema" + Guid.NewGuid().ToString("N")[..8];

    private static async Task<JsonElement> Ok(HttpResponseMessage response)
    {
        using (response)
        {
            Assert.True(response.IsSuccessStatusCode, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }
    }

    private static ScreenNode Text(string id, string text = "文本") =>
        new() { Id = id, Type = "text", X = 10, Y = 10, Width = 160, Height = 50, Text = text };

    private IDbContextFactory<ConfigDbContext> Db => site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();

    [Fact]
    public async Task SchemaEndpointAndLegacyConfigAutoMigrateOnReadValidateAndPublish()
    {
        using var client = await site.ClientAsync("admin");
        using var schemaResponse = await client.GetAsync("/api/screens/schema");
        Assert.Equal(HttpStatusCode.OK, schemaResponse.StatusCode);
        Assert.Equal("application/schema+json", schemaResponse.Content.Headers.ContentType?.MediaType);
        var schema = JsonNode.Parse(await schemaResponse.Content.ReadAsStringAsync())!;
        Assert.Equal("https://json-schema.org/draft/2020-12/schema", schema["$schema"]!.GetValue<string>());
        Assert.Equal(1, schema["properties"]!["schemaVersion"]!["const"]!.GetValue<int>());
        Assert.Contains("nodes", schema["required"]!.AsArray().Select(item => item!.GetValue<string>()));

        var name = Key();
        var created = await Ok(await client.PostAsJsonAsync("/api/screens", new { name }));
        var id = created.GetProperty("id").GetInt32();
        var revision = created.GetProperty("revision").GetInt32();
        const string legacyJson = """
            {
              "width": 800,
              "nodes": [
                { "id": "legacy-button", "type": "button", "x": 12, "y": 24, "text": "历史按钮" }
              ]
            }
            """;
        await using (var db = await Db.CreateDbContextAsync())
        {
            var screen = await db.ProcessScreens.SingleAsync(x => x.Id == id);
            screen.DraftJson = legacyJson;
            await db.SaveChangesAsync();
        }

        // 读取草稿即自动迁移到 v1，并补齐画布、图元与动作默认值。
        var draft = await Ok(await client.GetAsync($"/api/screens/{id}?draft=true"));
        var draftDocument = draft.GetProperty("document");
        Assert.Equal(1, draftDocument.GetProperty("schemaVersion").GetInt32());
        Assert.Equal(720, draftDocument.GetProperty("height").GetDouble());
        var migratedNode = Assert.Single(draftDocument.GetProperty("nodes").EnumerateArray());
        Assert.Equal(120, migratedNode.GetProperty("width").GetDouble());
        Assert.Equal("none", migratedNode.GetProperty("action").GetProperty("type").GetString());
        Assert.Equal("#7394b8", migratedNode.GetProperty("color").GetString());

        // 未保存的 v0 请求体也能通过校验接口迁移后再检查。
        var legacyBody = new ScreenDocument
        {
            SchemaVersion = 0,
            Nodes = [new ScreenNode { Id = "legacy-draft", Type = "text", X = 10, Y = 10, Width = 120, Height = 48, Text = "旧草稿" }]
        };
        var validation = await Ok(await client.PostAsJsonAsync($"/api/screens/validate?screenId={id}", legacyBody));
        Assert.Equal(1, validation.GetProperty("schemaVersion").GetInt32());
        Assert.Equal(0, validation.GetProperty("migration").GetProperty("fromVersion").GetInt32());
        Assert.Equal(1, validation.GetProperty("migration").GetProperty("toVersion").GetInt32());
        Assert.DoesNotContain(validation.GetProperty("results").EnumerateArray(),
            item => item.GetProperty("message").GetString()!.Contains("格式版本不支持", StringComparison.Ordinal));

        var published = await Ok(await client.PostAsJsonAsync($"/api/screens/{id}/publish", new { revision, confirmWarnings = true }));
        var publishedRevision = published.GetProperty("publishedRevision").GetInt32();
        var runtime = await Ok(await client.GetAsync($"/api/screens/{id}"));
        Assert.Equal(publishedRevision, runtime.GetProperty("publishedRevision").GetInt32());
        var runtimeDocument = runtime.GetProperty("document");
        Assert.Equal(1, runtimeDocument.GetProperty("schemaVersion").GetInt32());
        Assert.Equal("none", Assert.Single(runtimeDocument.GetProperty("nodes").EnumerateArray()).GetProperty("action").GetProperty("type").GetString());
        await using (var db = await Db.CreateDbContextAsync())
        {
            var stored = await db.ProcessScreens.AsNoTracking().SingleAsync(x => x.Id == id);
            using var migratedDraft = JsonDocument.Parse(stored.DraftJson);
            Assert.Equal(1, migratedDraft.RootElement.GetProperty("schemaVersion").GetInt32());
        }
        var history = await Ok(await client.GetAsync($"/api/screens/{id}/versions"));
        Assert.Equal(publishedRevision, Assert.Single(history.EnumerateArray()).GetProperty("revision").GetInt32());
    }

    [Fact]
    public async Task InvalidJsonShapeCannotPublishOrOverwriteTheRunningVersion()
    {
        using var client = await site.ClientAsync("admin");
        var name = Key();
        var created = await Ok(await client.PostAsJsonAsync("/api/screens", new { name }));
        var id = created.GetProperty("id").GetInt32();
        var first = await Ok(await client.PutAsJsonAsync($"/api/screens/{id}", new
        {
            name, revision = created.GetProperty("revision").GetInt32(),
            document = new ScreenDocument { Nodes = [Text("live", "运行版本")] }
        }));
        var live = await Ok(await client.PostAsJsonAsync($"/api/screens/{id}/publish",
            new { revision = first.GetProperty("revision").GetInt32() }));
        var liveRevision = live.GetProperty("publishedRevision").GetInt32();

        await using (var db = await Db.CreateDbContextAsync())
        {
            var screen = await db.ProcessScreens.SingleAsync(x => x.Id == id);
            // 结构非法：缺少 nodes 数组（JSON Schema required），不得发布。
            screen.DraftJson = """{"schemaVersion":1,"width":800,"height":600,"background":"#101b2d"}""";
            screen.Revision++;
            screen.DraftDirty = true;
            await db.SaveChangesAsync();
            first = JsonSerializer.SerializeToElement(new { revision = screen.Revision });
        }

        using var rejected = await client.PostAsJsonAsync($"/api/screens/{id}/publish",
            new { revision = first.GetProperty("revision").GetInt32(), confirmWarnings = true });
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Contains("nodes", await rejected.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var running = await Ok(await client.GetAsync($"/api/screens/{id}"));
        Assert.Equal(liveRevision, running.GetProperty("publishedRevision").GetInt32());
        Assert.Equal("运行版本", Assert.Single(running.GetProperty("document").GetProperty("nodes").EnumerateArray()).GetProperty("text").GetString());

        // 结构合法但节点缺少 Schema 必填属性时，同样拒绝发布并给出精确 JSON 路径。
        string missingColor;
        int brokenRevision;
        await using (var db = await Db.CreateDbContextAsync())
        {
            var screen = await db.ProcessScreens.SingleAsync(x => x.Id == id);
            var json = JsonNode.Parse(ScreenDocumentCodec.Serialize(new ScreenDocument { Nodes = [Text("draft", "缺少颜色字段")] }))!.AsObject();
            json["nodes"]!.AsArray()[0]!.AsObject().Remove("color");
            missingColor = json.ToJsonString();
            screen.DraftJson = missingColor;
            screen.Revision++;
            screen.DraftDirty = true;
            await db.SaveChangesAsync();
            brokenRevision = screen.Revision;
        }
        using var missingField = await client.PostAsJsonAsync($"/api/screens/{id}/publish",
            new { revision = brokenRevision, confirmWarnings = true });
        Assert.Equal(HttpStatusCode.BadRequest, missingField.StatusCode);
        Assert.Contains("$.nodes[0].color", await missingField.Content.ReadAsStringAsync());

        var stillRunning = await Ok(await client.GetAsync($"/api/screens/{id}"));
        Assert.Equal(liveRevision, stillRunning.GetProperty("publishedRevision").GetInt32());
        Assert.Equal("运行版本", Assert.Single(stillRunning.GetProperty("document").GetProperty("nodes").EnumerateArray()).GetProperty("text").GetString());
    }

    [Fact]
    public async Task ValidationLocatesMissingTagsWithNodeIdAndTagId()
    {
        using var client = await site.ClientAsync("admin");
        var created = await Ok(await client.PostAsJsonAsync("/api/screens", new { name = Key() }));
        var id = created.GetProperty("id").GetInt32();
        var draft = new ScreenDocument
        {
            Nodes =
            [
                new ScreenNode { Id = "value-missing", Type = "value", TagId = 987654321, X = 10, Y = 10, Width = 120, Height = 48 },
                new ScreenNode { Id = "button-missing", Type = "button", X = 10, Y = 70, Width = 120, Height = 48,
                    Action = new() { Type = "command", TagId = 987654322, Value = 1 } }
            ]
        };

        var validation = await Ok(await client.PostAsJsonAsync($"/api/screens/validate?screenId={id}", draft));
        var results = validation.GetProperty("results").EnumerateArray().ToList();
        var valueIssue = Assert.Single(results, item =>
            item.GetProperty("ruleId").GetString() == "tag-deleted" && item.GetProperty("nodeId").GetString() == "value-missing");
        Assert.Contains("987654321", valueIssue.GetProperty("message").GetString(), StringComparison.Ordinal);
        var buttonIssue = Assert.Single(results, item =>
            item.GetProperty("ruleId").GetString() == "tag-deleted" && item.GetProperty("nodeId").GetString() == "button-missing");
        Assert.Contains("987654322", buttonIssue.GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ValidationLocatesIncompatibleFieldsComponentCyclesAndNavigationCycles()
    {
        using var client = await site.ClientAsync("admin");
        var nameA = Key();
        var createdA = await Ok(await client.PostAsJsonAsync("/api/screens", new { name = nameA }));
        var idA = createdA.GetProperty("id").GetInt32();
        var savedA = await Ok(await client.PutAsJsonAsync($"/api/screens/{idA}", new
        {
            name = nameA, revision = createdA.GetProperty("revision").GetInt32(),
            document = new ScreenDocument { Nodes = [Text("home", "首页")] }
        }));
        await Ok(await client.PostAsJsonAsync($"/api/screens/{idA}/publish", new { revision = savedA.GetProperty("revision").GetInt32() }));

        var nameB = Key();
        var createdB = await Ok(await client.PostAsJsonAsync("/api/screens", new { name = nameB }));
        var idB = createdB.GetProperty("id").GetInt32();
        var savedB = await Ok(await client.PutAsJsonAsync($"/api/screens/{idB}", new
        {
            name = nameB, revision = createdB.GetProperty("revision").GetInt32(),
            document = new ScreenDocument { Nodes = [
                new ScreenNode { Id = "back-a", Type = "button", Action = new() { Type = "navigate", ScreenId = idA } }
            ] }
        }));
        await Ok(await client.PostAsJsonAsync($"/api/screens/{idB}/publish", new { revision = savedB.GetProperty("revision").GetInt32() }));

        // 建立一对互相引用的旧图库模板（模拟历史/外部导入数据绕过图库保存校验）。
        var keyA = Key() + "a";
        var keyB = Key() + "b";
        await using (var db = await Db.CreateDbContextAsync())
        {
            string TemplateJson(string target) => ScreenDocumentCodec.Serialize(new ScreenDocument
            {
                Width = 200, Height = 200,
                Nodes = [new ScreenNode { Id = "nested", Type = "template", TemplateKey = target, Width = 100, Height = 100 }]
            });
            db.HmiLibrary.AddRange(
                new HmiLibraryItem { Key = keyA, Name = keyA, Kind = "template", Width = 200, Height = 200, DocumentJson = TemplateJson(keyB), UpdatedTs = 1, UpdatedBy = "test" },
                new HmiLibraryItem { Key = keyB, Name = keyB, Kind = "template", Width = 200, Height = 200, DocumentJson = TemplateJson(keyA), UpdatedTs = 1, UpdatedBy = "test" });
            await db.SaveChangesAsync();
        }

        var draft = new ScreenDocument
        {
            Nodes =
            [
                new ScreenNode
                {
                    Id = "bad-fields", Type = "text", X = 10, Y = 10, Width = 160, Height = 50, Text = "不兼容",
                    States = [new ScreenState(0, "停止", "#111111"), new ScreenState(1, "运行", "#22aa22")]
                },
                new ScreenNode { Id = "to-b", Type = "button", X = 10, Y = 80, Width = 120, Height = 48, Action = new() { Type = "navigate", ScreenId = idB } },
                new ScreenNode { Id = "cyclic-instance", Type = "template", X = 10, Y = 150, Width = 100, Height = 100, TemplateKey = keyA }
            ]
        };
        var validation = await Ok(await client.PostAsJsonAsync($"/api/screens/validate?screenId={idA}", draft));
        var results = validation.GetProperty("results").EnumerateArray().ToList();
        var incompatible = Assert.Single(results, item => item.GetProperty("ruleId").GetString() == "component-incompatible" && item.GetProperty("nodeId").GetString() == "bad-fields");
        Assert.Contains("states", incompatible.GetProperty("message").GetString(), StringComparison.Ordinal);
        var cycle = Assert.Single(results, item => item.GetProperty("ruleId").GetString() == "component-cycle" && item.GetProperty("nodeId").GetString() == "cyclic-instance");
        Assert.Contains(keyA, cycle.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Contains(keyB, cycle.GetProperty("message").GetString(), StringComparison.Ordinal);
        var navigation = Assert.Single(results, item => item.GetProperty("ruleId").GetString() == "screen-navigation-cycle");
        Assert.Equal("to-b", navigation.GetProperty("nodeId").GetString());
        Assert.Equal("warning", navigation.GetProperty("severity").GetString());
        Assert.Contains(nameA, navigation.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Contains(nameB, navigation.GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RollbackAuditContainsStructuredFromToRevisionAndSchemaVersion()
    {
        using var client = await site.ClientAsync("admin");
        var name = Key();
        var created = await Ok(await client.PostAsJsonAsync("/api/screens", new { name }));
        var id = created.GetProperty("id").GetInt32();
        var revision = created.GetProperty("revision").GetInt32();

        async Task<int> SaveAndPublish(string text)
        {
            var saved = await Ok(await client.PutAsJsonAsync($"/api/screens/{id}", new
            {
                name, revision, document = new ScreenDocument { Nodes = [Text("label", text)] }
            }));
            revision = saved.GetProperty("revision").GetInt32();
            var published = await Ok(await client.PostAsJsonAsync($"/api/screens/{id}/publish", new { revision }));
            revision = published.GetProperty("revision").GetInt32();
            return revision;
        }

        var firstPublished = await SaveAndPublish("回滚目标版本");
        await SaveAndPublish("待回退版本");
        var draft = await Ok(await client.PutAsJsonAsync($"/api/screens/{id}", new
        {
            name, revision, document = new ScreenDocument { Nodes = [Text("label", "保留草稿")] }
        }));
        revision = draft.GetProperty("revision").GetInt32();
        var previousPublishedRevision = revision - 1;
        var rollbackRevision = revision + 1;
        await Ok(await client.PostAsJsonAsync($"/api/screens/{id}/rollback",
            new { revision, targetRevision = firstPublished, note = "恢复已验证版本" }));

        var history = await Ok(await client.GetAsync($"/api/screens/{id}/versions"));
        var rollback = history.EnumerateArray().First(item => item.GetProperty("revision").GetInt32() == rollbackRevision);
        Assert.Equal("rollback", rollback.GetProperty("kind").GetString());
        Assert.Equal(firstPublished, rollback.GetProperty("restoredFromRevision").GetInt32());

        var runtime = site.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();
        JsonElement? detail = null;
        string? auditActor = null, auditAction = null, auditResult = null, auditTargetId = null;
        for (var attempt = 0; attempt < 40 && detail is null; attempt++)
        {
            await using var db = await runtime.CreateDbContextAsync();
            var log = await db.OperationLogs.AsNoTracking()
                .Where(x => x.TargetType == "ProcessScreen" && x.TargetId == id.ToString()
                    && x.Action.StartsWith("回退画面"))
                .OrderByDescending(x => x.Id).FirstOrDefaultAsync();
            if (!string.IsNullOrWhiteSpace(log?.Details))
            {
                auditActor = log!.UserName;
                auditAction = log.Action;
                auditResult = log.Result;
                auditTargetId = log.TargetId;
                detail = JsonSerializer.Deserialize<JsonElement>(log.Details!, Json);
            }
            else await Task.Delay(100);
        }
        Assert.True(detail.HasValue, "回滚操作审计未在预期时间内落入运行库");
        Assert.Equal("admin", auditActor);
        Assert.Contains("回退画面", auditAction);
        Assert.Equal("成功", auditResult);
        Assert.Equal(id.ToString(), auditTargetId);
        Assert.Equal("rollback", detail!.Value.GetProperty("kind").GetString());
        Assert.Equal(firstPublished, detail.Value.GetProperty("fromRevision").GetInt32());
        Assert.Equal(firstPublished, detail.Value.GetProperty("restoredFromRevision").GetInt32());
        Assert.Equal(previousPublishedRevision, detail.Value.GetProperty("previousPublishedRevision").GetInt32());
        Assert.Equal(rollbackRevision, detail.Value.GetProperty("toRevision").GetInt32());
        Assert.Equal(rollbackRevision, detail.Value.GetProperty("publishedRevision").GetInt32());
        Assert.Equal("恢复已验证版本", detail.Value.GetProperty("note").GetString());
        Assert.Equal(1, detail.Value.GetProperty("schemaVersion").GetInt32());
    }
}
