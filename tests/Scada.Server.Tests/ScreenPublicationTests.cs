using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Data;

namespace Scada.Server.Tests;

public sealed class ScreenPublicationTests(ControlTests.ControlSite site) : IClassFixture<ControlTests.ControlSite>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static string Key() => "frozen" + Guid.NewGuid().ToString("N")[..8];
    private static async Task<JsonElement> Ok(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }
    private static async Task<(int Id, int Revision)> Save(HttpClient client, ScreenDocument document)
    {
        var name = Key();
        var created = await Ok(await client.PostAsJsonAsync("/api/screens", new { name }));
        var id = created.GetProperty("id").GetInt32();
        var saved = await Ok(await client.PutAsJsonAsync($"/api/screens/{id}", new { name, revision = 1, document }));
        return (id, saved.GetProperty("revision").GetInt32());
    }

    [Fact]
    public async Task SymbolAssetsAreFrozenAndRemainUsableAfterTheLibraryItemIsRemoved()
    {
        var client = await site.ClientAsync("admin");
        var key = Key();
        const string oldSvg = "<svg viewBox=\"0 0 100 100\"><rect width=\"80\" height=\"80\"/></svg>";
        const string newSvg = "<svg viewBox=\"0 0 100 100\"><circle cx=\"50\" cy=\"50\" r=\"40\"/></svg>";
        object Symbol(string svg, int revision = 0) => new { key, name = key, kind = "symbol", width = 100, height = 100, svg, revision };
        var item = (await Ok(await client.PostAsJsonAsync("/api/hmi/library", Symbol(oldSvg)))).GetProperty("item");
        var (id, revision) = await Save(client, new() { Nodes = [new() { Id = "symbol", Type = "symbol", Symbol = $"user:{key}" }] });
        var first = await Ok(await client.PostAsJsonAsync($"/api/screens/{id}/publish", new { revision }));
        var pubRevision = first.GetProperty("publishedRevision").GetInt32();
        var itemId = item.GetProperty("id").GetInt32();
        await Ok(await client.PutAsJsonAsync($"/api/hmi/library/{itemId}", Symbol(newSvg, item.GetProperty("revision").GetInt32())));
        var frozen = await Ok(await client.GetAsync($"/api/screens/{id}"));
        Assert.Equal(pubRevision, frozen.GetProperty("publishedRevision").GetInt32());
        Assert.Equal(oldSvg, frozen.GetProperty("document").GetProperty("symbolAssets").GetProperty($"user:{key}").GetString());
        var draft = await Ok(await client.GetAsync($"/api/screens/{id}?draft=true"));
        Assert.False(draft.GetProperty("document").TryGetProperty("symbolAssets", out _));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.DeleteAsync($"/api/hmi/library/{itemId}")).StatusCode);
        var saved = await Ok(await client.PutAsJsonAsync($"/api/screens/{id}", new { name = key, revision = pubRevision, document = new ScreenDocument() }));
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/hmi/library/{itemId}")).StatusCode);
        var afterRemoval = await Ok(await client.GetAsync($"/api/screens/{id}"));
        Assert.Equal(frozen.GetProperty("document").GetRawText(), afterRemoval.GetProperty("document").GetRawText());
        Assert.True(saved.GetProperty("revision").GetInt32() > pubRevision);
    }

    [Theory]
    [InlineData("template")]
    [InlineData("symbol")]
    public async Task LegacyLibraryPublicationsRequireExplicitRepublishingForDisplayAndControl(string kind)
    {
        var client = await site.ClientAsync("admin");
        var key = Key();
        var tag = (await Ok(await client.PostAsJsonAsync("/api/tags", site.TagBody(site.DeviceA, key)))).GetProperty("id").GetInt32();
        var libraryDocument = new ScreenDocument { Nodes = [new() { Id = "text", Type = "text", Width = 100, Height = 40 }] };
        await Ok(await client.PostAsJsonAsync("/api/hmi/library", new { key, name = key, kind, width = 200, height = 200, svg = "<svg></svg>", document = libraryDocument, placeholders = Array.Empty<string>() }));
        var document = new ScreenDocument { Nodes = [
            new() { Id = "dependency", Type = kind, Width = 200, Height = 200, TemplateKey = kind == "template" ? key : null, Symbol = kind == "symbol" ? $"user:{key}" : null },
            new() { Id = "command", Type = "button", Y = 220, Action = new() { Type = "command", TagId = tag, Value = 1 } }
        ] };
        var json = JsonSerializer.Serialize(document, Json);
        var factory = site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
        int id;
        await using (var db = await factory.CreateDbContextAsync())
        {
            var row = db.ProcessScreens.Add(new ProcessScreen { Name = key, PublishedName = key, DraftJson = json, PublishedJson = json, Revision = 2, PublishedRevision = 2, UpdatedBy = "legacy" }).Entity;
            await db.SaveChangesAsync(); id = row.Id;
        }
        var unavailable = await Ok(await client.GetAsync($"/api/screens/{id}"));
        Assert.True(unavailable.GetProperty("requiresRepublish").GetBoolean());
        Assert.Contains("重新发布", unavailable.GetProperty("message").GetString());
        Assert.Equal(2, unavailable.GetProperty("document").GetProperty("nodes").GetArrayLength());
        await Ok(await client.GetAsync($"/api/screens/{id}?draft=true"));
        var collector = site.Services.GetRequiredService<ControlTests.FakeCollector>();
        var before = collector.Count(tag);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync($"/api/screens/{id}/actions/command", new { publishedRevision = 2, confirmed = true, requestId = Guid.NewGuid() })).StatusCode);
        Assert.Equal(before, collector.Count(tag));
        var published = await Ok(await client.PostAsJsonAsync($"/api/screens/{id}/publish", new { revision = 2 }));
        var publishedRevision = published.GetProperty("publishedRevision").GetInt32();
        await Ok(await client.GetAsync($"/api/screens/{id}"));
        var result = await Ok(await client.PostAsJsonAsync($"/api/screens/{id}/actions/command", new { publishedRevision, confirmed = true, requestId = Guid.NewGuid() }));
        Assert.True(result.GetProperty("success").GetBoolean(), result.ToString());
        Assert.Equal(before + 1, collector.Count(tag));
    }

    [Fact]
    public async Task DraftsCannotInjectPublishedSymbolAssets()
    {
        var client = await site.ClientAsync("admin");
        var created = await Ok(await client.PostAsJsonAsync("/api/screens", new { name = Key() }));
        var id = created.GetProperty("id").GetInt32();
        var document = new ScreenDocument { SymbolAssets = new() { ["user:injected"] = "<svg><script/></svg>" } };
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync($"/api/screens/{id}", new { name = Key(), revision = 1, document })).StatusCode);
        var issues = (await Ok(await client.PostAsJsonAsync($"/api/screens/validate?screenId={id}", document))).GetProperty("issues");
        Assert.Contains(issues.EnumerateArray(), issue => issue.GetProperty("message").GetString()!.Contains("符号快照"));
        var draft = await Ok(await client.GetAsync($"/api/screens/{id}?draft=true"));
        Assert.Equal(1, draft.GetProperty("revision").GetInt32());
        Assert.False(draft.GetProperty("document").TryGetProperty("symbolAssets", out _));
        document.SymbolAssets = null;
        document.Nodes = [new() { Id = "instance", Type = "template", TemplateKey = "test", Bindings = [new() { Key = "same" }, new() { Key = "same" }] }];
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync($"/api/screens/{id}", new { name = Key(), revision = 1, document })).StatusCode);
    }

    [Fact]
    public async Task TemplateFramePipeConnectionsKeepTheirPublishedGeometry()
    {
        var client = await site.ClientAsync("admin");
        var key = Key();
        await Ok(await client.PostAsJsonAsync("/api/hmi/library", new { key, name = key, kind = "template", width = 200, height = 200, placeholders = Array.Empty<string>(),
            document = new ScreenDocument { Nodes = [new() { Id = "inner", Type = "text", Width = 100, Height = 40 }] } }));
        var document = new ScreenDocument { Nodes = [
            new() { Id = "frame", Type = "template", TemplateKey = key, X = 100, Y = 100, Width = 200, Height = 200 },
            new() { Id = "motor", Type = "motor", X = 500, Y = 100, Width = 100, Height = 100 },
            new() { Id = "pipe", Type = "polyline", X = 200, Y = 100, Width = 200, Height = 100,
                Source = new("frame", "right"), Target = new("motor", "left") }
        ] };
        var (id, revision) = await Save(client, document);
        await Ok(await client.PostAsJsonAsync($"/api/screens/{id}/publish", new { revision }));
        var publication = (await Ok(await client.GetAsync($"/api/screens/{id}"))).GetProperty("document").Deserialize<ScreenDocument>(Json)!;
        var pipe = publication.Nodes.Single(node => node.Id == "pipe");
        Assert.Equal(300, pipe.X); Assert.Equal(150, pipe.Y);
        Assert.Equal(200, pipe.Width); Assert.Equal(50, pipe.Height);
        Assert.Equal([new ScreenPoint(0, 100), new(50, 100), new(50, 0), new(100, 0)], pipe.Points!);
        Assert.Null(pipe.Source); Assert.Null(pipe.Target);
        Assert.Contains(publication.Nodes, node => node.Id == "frame--inner");
        var draft = (await Ok(await client.GetAsync($"/api/screens/{id}?draft=true"))).GetProperty("document").Deserialize<ScreenDocument>(Json)!;
        Assert.Equal("frame", draft.Nodes.Single(node => node.Id == "pipe").Source!.NodeId);
        Assert.Equal("frame", document.Nodes.Single(node => node.Id == "pipe").Source!.NodeId);
    }

    [Fact]
    public async Task PublicationRejectsTheExpandedNodeLimitAndDraftsCannotClaimTheExpansionSeparator()
    {
        var client = await site.ClientAsync("admin");
        var key = Key();
        var template = new ScreenDocument { Nodes = Enumerable.Range(0, 200).Select(index => new ScreenNode { Id = $"n{index}", Type = "text", Width = 16, Height = 16 }).ToList() };
        await Ok(await client.PostAsJsonAsync("/api/hmi/library", new { key, name = key, kind = "template", width = 200, height = 200, placeholders = Array.Empty<string>(), document = template }));
        var document = new ScreenDocument { Nodes = Enumerable.Range(0, 6).Select(index => new ScreenNode { Id = $"instance{index}", Type = "template", TemplateKey = key, Width = 200, Height = 200 }).ToList() };
        var (id, revision) = await Save(client, document);
        var tooMany = await client.PostAsJsonAsync($"/api/screens/{id}/publish", new { revision });
        Assert.Equal(HttpStatusCode.BadRequest, tooMany.StatusCode);
        Assert.Contains("1000", await tooMany.Content.ReadAsStringAsync());
        document.Nodes = [document.Nodes[0], new() { Id = "instance0--n0", Type = "text" }];
        var reserved = await client.PutAsJsonAsync($"/api/screens/{id}", new { name = key, revision, document });
        Assert.Equal(HttpStatusCode.BadRequest, reserved.StatusCode);
        Assert.Contains("图元编号无效", await reserved.Content.ReadAsStringAsync());
        var unchanged = await Ok(await client.GetAsync($"/api/screens/{id}?draft=true"));
        Assert.Equal(JsonValueKind.Null, unchanged.GetProperty("publishedRevision").ValueKind);
        Assert.Equal(6, unchanged.GetProperty("document").GetProperty("nodes").GetArrayLength());
    }

    [Fact]
    public async Task UsageNamesObjectInstancesAndPublishedJumpsThatBlockDelete()
    {
        var client = await site.ClientAsync("admin");
        var (targetId, targetRevision) = await Save(client, new ScreenDocument { Nodes = [new ScreenNode { Id = "t", Type = "text", Text = "target" }] });
        await Ok(await client.PostAsJsonAsync($"/api/screens/{targetId}/publish", new { revision = targetRevision }));
        var (jumpId, jumpRevision) = await Save(client, new ScreenDocument { Nodes = [new ScreenNode { Id = "jump", Type = "text", Text = "go", Action = new ScreenAction { Type = "navigate", ScreenId = targetId } }] });
        await Ok(await client.PostAsJsonAsync($"/api/screens/{jumpId}/publish", new { revision = jumpRevision }));
        var (popupId, popupRevision) = await Save(client, new ScreenDocument { Nodes = [new ScreenNode { Id = "pop", Type = "text", Text = "pop", Action = new ScreenAction { Type = "popup", ScreenId = targetId } }] });
        await Ok(await client.PostAsJsonAsync($"/api/screens/{popupId}/publish", new { revision = popupRevision }));
        var (plainId, plainRevision) = await Save(client, new ScreenDocument { Nodes = [new ScreenNode { Id = "plain", Type = "text", Text = "plain" }] });
        await Ok(await client.PostAsJsonAsync($"/api/screens/{plainId}/publish", new { revision = plainRevision }));
        await Save(client, new ScreenDocument { Nodes = [new ScreenNode { Id = "draft", Type = "text", Text = "draft", Action = new ScreenAction { Type = "navigate", ScreenId = targetId } }] });
        var (brokenId, brokenRevision) = await Save(client, new ScreenDocument { Nodes = [new ScreenNode { Id = "broken", Type = "text", Text = "broken" }] });
        await Ok(await client.PostAsJsonAsync($"/api/screens/{brokenId}/publish", new { revision = brokenRevision }));

        await using var db = await site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>().CreateDbContextAsync();
        var device = new Device { Name = Key(), Enabled = false };
        var template = new DeviceObjectTemplate { Name = Key(), UpdatedBy = "test" };
        db.Devices.Add(device);
        db.ObjectTemplates.Add(template);
        await db.SaveChangesAsync();
        db.ObjectInstances.Add(new DeviceObjectInstance { TemplateId = template.Id, DeviceId = device.Id, Name = "泵对象", ScreenId = targetId, UpdatedBy = "test" });
        var broken = await db.ProcessScreens.SingleAsync(x => x.Id == brokenId);
        var original = broken.PublishedJson;
        broken.PublishedJson = "{";
        await db.SaveChangesAsync();
        try
        {
            var usage = await Ok(await client.GetAsync($"/api/screens/{targetId}/usage"));
            var names = usage.GetProperty("referencedBy").EnumerateArray().Select(item => item.GetProperty("name").GetString()).ToArray();
            Assert.Contains((await Ok(await client.GetAsync($"/api/screens/{jumpId}"))).GetProperty("name").GetString(), names);
            Assert.Contains((await Ok(await client.GetAsync($"/api/screens/{popupId}"))).GetProperty("name").GetString(), names);
            Assert.DoesNotContain((await Ok(await client.GetAsync($"/api/screens/{plainId}"))).GetProperty("name").GetString(), names);
            Assert.Equal("泵对象", usage.GetProperty("objectInstances").EnumerateArray().Single().GetProperty("name").GetString());
            Assert.True(usage.GetProperty("unreadable").GetBoolean());
            Assert.Equal(JsonValueKind.Array, usage.GetProperty("layouts").ValueKind);
        }
        finally
        {
            broken.PublishedJson = original;
            await db.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task TagIndexListsEachPublishedScreenOnceAndSkipsUnreadableDocuments()
    {
        var client = await site.ClientAsync("admin");
        var tag = site.TagA;
        var bound = site.TagB;
        var factory = site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
        async Task<int> Insert(string? published, string draft)
        {
            await using var db = await factory.CreateDbContextAsync();
            var row = db.ProcessScreens.Add(new ProcessScreen
            {
                Name = Key(), PublishedName = published is null ? null : Key(), DraftJson = draft, PublishedJson = published,
                Revision = 1, PublishedRevision = published is null ? null : 1, UpdatedBy = "test"
            }).Entity;
            await db.SaveChangesAsync();
            return row.Id;
        }
        var firstJson = JsonSerializer.Serialize(new ScreenDocument
        {
            Nodes = [new() { Id = "value", Type = "value", TagId = tag, Tags = [tag, 0], Bindings = [new() { Key = "level", TagId = bound }] }]
        }, Json);
        var secondJson = JsonSerializer.Serialize(new ScreenDocument
        {
            Nodes = [new() { Id = "value", Type = "value", TagId = tag }]
        }, Json);
        var firstId = await Insert(firstJson, firstJson);
        var secondId = await Insert(secondJson, secondJson);
        var draftId = await Insert(null, secondJson);
        var corruptId = await Insert("{", "{}");

        var index = await Ok(await client.GetAsync("/api/screens/tag-index"));
        var tagRow = index.EnumerateArray().Single(row => row.GetProperty("tagId").GetInt32() == tag);
        var ids = tagRow.GetProperty("screens").EnumerateArray().Select(screen => screen.GetProperty("id").GetInt32()).ToArray();
        Assert.Contains(firstId, ids);
        Assert.Contains(secondId, ids);
        Assert.DoesNotContain(draftId, ids);
        Assert.DoesNotContain(corruptId, ids);
        Assert.True(Array.IndexOf(ids, firstId) < Array.IndexOf(ids, secondId));
        Assert.Equal(1, ids.Count(id => id == firstId));
        var boundIds = index.EnumerateArray().Single(row => row.GetProperty("tagId").GetInt32() == bound)
            .GetProperty("screens").EnumerateArray().Select(screen => screen.GetProperty("id").GetInt32());
        Assert.Contains(firstId, boundIds);
    }

    private static object TagPayload(int deviceId, string name, int address, bool writable, string unit = "") => new
    {
        deviceId, name, description = "", area = "HoldingRegister", address, dataType = "Float", scale = 1.0, offset = 0.0,
        writable, unit, archiveMode = "None", deadband = 0.0, archivePeriodSec = 600
    };

    [Fact]
    public async Task ValidateCategorizesDeletedBindingNonWritableUnitHiddenActionAndRestrictedNavigation()
    {
        var admin = await site.ClientAsync("admin");
        var cfgA = await site.ClientAsync("cfgA");
        var key = Key();
        async Task<int> CreateTag(string name, bool writable, string unit)
        {
            var created = await Ok(await admin.PostAsJsonAsync("/api/tags", TagPayload(site.DeviceA, name, site.NextTagAddress(), writable, unit)));
            return created.GetProperty("id").GetInt32();
        }
        var unitTag = await CreateTag(key + "温度", true, "℃");
        var readOnlyTag = await CreateTag(key + "只读", false, "");
        var writableTag = await CreateTag(key + "可写", true, "");

        var targetName = key + "-B区目标";
        var target = await Ok(await admin.PostAsJsonAsync("/api/screens", new { name = targetName, areaId = site.AreaB }));
        var targetId = target.GetProperty("id").GetInt32();
        var targetSaved = await Ok(await admin.PutAsJsonAsync($"/api/screens/{targetId}", new
        {
            name = targetName, revision = target.GetProperty("revision").GetInt32(),
            document = new ScreenDocument { Nodes = [new ScreenNode { Id = "t", Type = "text", Text = "target" }] }
        }));
        await Ok(await admin.PostAsJsonAsync($"/api/screens/{targetId}/publish", new { revision = targetSaved.GetProperty("revision").GetInt32() }));

        var document = new ScreenDocument
        {
            Nodes =
            [
                new() { Id = "deleted", Type = "button", Action = new() { Type = "command", Value = 1 } },
                new() { Id = "readonly", Type = "button", Action = new() { Type = "command", TagId = readOnlyTag, Value = 1 } },
                new() { Id = "unit", Type = "value", TagId = unitTag, Unit = "K" },
                new() { Id = "hidden", Type = "button", Hidden = true, Action = new() { Type = "command", TagId = writableTag, Value = 1 } },
                new() { Id = "nav", Type = "button", Action = new() { Type = "navigate", ScreenId = targetId } }
            ]
        };

        // cfgA 只拥有 A 区域的查看与配置权限：跳转到 B 区域已发布画面应作为权限提示列出。
        // 发布检查直接作用于设计器当前文档（尚未保存的改动也能一次列全）。
        var screenName = key + "-A区画面";
        var created = await Ok(await cfgA.PostAsJsonAsync("/api/screens", new { name = screenName, areaId = site.AreaA }));
        var id = created.GetProperty("id").GetInt32();

        var cfgResult = await Ok(await cfgA.PostAsJsonAsync($"/api/screens/validate?screenId={id}", document));
        var issues = cfgResult.GetProperty("issues").EnumerateArray().ToList();
        var warnings = cfgResult.GetProperty("warnings").EnumerateArray().ToList();
        var deleted = Assert.Single(issues, issue => issue.GetProperty("nodeId").GetString() == "deleted");
        Assert.Equal("missing-binding", deleted.GetProperty("category").GetString());
        var readOnly = Assert.Single(issues, issue => issue.GetProperty("nodeId").GetString() == "readonly");
        Assert.Equal("non-writable", readOnly.GetProperty("category").GetString());
        CheckWarning("unit", "unit-mismatch", "单位不一致");
        CheckWarning("hidden", "hidden-action", "隐藏控件仍关联动作");
        var nav = CheckWarning("nav", "restricted-navigation", "受区域权限限制");
        Assert.Contains(targetName, nav.GetProperty("message").GetString());
        Assert.Contains("B车间", nav.GetProperty("message").GetString());

        JsonElement CheckWarning(string nodeId, string category, string text)
        {
            var warning = Assert.Single(warnings, item => item.GetProperty("nodeId").GetString() == nodeId);
            Assert.Equal(category, warning.GetProperty("category").GetString());
            Assert.Contains(text, warning.GetProperty("message").GetString());
            return warning;
        }

        // 管理员拥有全部区域查看权限，同一画面不应出现跨区域权限提示。
        var adminResult = await Ok(await admin.PostAsJsonAsync($"/api/screens/validate?screenId={id}", document));
        Assert.DoesNotContain(adminResult.GetProperty("warnings").EnumerateArray(),
            item => item.GetProperty("category").GetString() == "restricted-navigation");
    }

    [Fact]
    public async Task CopiedScreenCheckLocatesClearedBindingAndReadOnlyTargetWhileRuntimeRefusesAndOldVersionRestores()
    {
        var admin = await site.ClientAsync("admin");
        var collector = site.Services.GetRequiredService<ControlTests.FakeCollector>();
        var key = Key();
        var deletedTag = (await Ok(await admin.PostAsJsonAsync("/api/tags", site.TagBody(site.DeviceA, key + "释放")))).GetProperty("id").GetInt32();
        var readOnlyName = key + "改只读";
        var readOnlyAddress = site.NextTagAddress();
        var readOnlyTag = (await Ok(await admin.PostAsJsonAsync("/api/tags", TagPayload(site.DeviceA, readOnlyName, readOnlyAddress, true)))).GetProperty("id").GetInt32();

        // 原画面：先发布仅含标题的 r1，再发布带两个控制按钮的 r2，最后保留一份未发布的草稿 r3。
        var screenName = key + "-主画面";
        var created = await Ok(await admin.PostAsJsonAsync("/api/screens", new { name = screenName, areaId = site.AreaA }));
        var id = created.GetProperty("id").GetInt32();
        var titleOnly = new ScreenDocument { Nodes = [new ScreenNode { Id = "title", Type = "text", Text = "原版标题" }] };
        var firstSave = await Ok(await admin.PutAsJsonAsync($"/api/screens/{id}", new { name = screenName, revision = created.GetProperty("revision").GetInt32(), document = titleOnly }));
        var firstPublished = await Ok(await admin.PostAsJsonAsync($"/api/screens/{id}/publish", new { revision = firstSave.GetProperty("revision").GetInt32() }));
        var oldPublishedRevision = firstPublished.GetProperty("publishedRevision").GetInt32();

        ScreenNode Cmd(string nodeId, int tagId) => new() { Id = nodeId, Type = "button", Action = new() { Type = "command", TagId = tagId, Value = 1 } };
        var withControls = new ScreenDocument { Nodes = [new() { Id = "title", Type = "text", Text = "原版标题" }, Cmd("cmdA", deletedTag), Cmd("cmdB", readOnlyTag)] };
        var secondSave = await Ok(await admin.PutAsJsonAsync($"/api/screens/{id}", new { name = screenName, revision = firstPublished.GetProperty("revision").GetInt32(), document = withControls }));
        var secondPublished = await Ok(await admin.PostAsJsonAsync($"/api/screens/{id}/publish", new { revision = secondSave.GetProperty("revision").GetInt32() }));
        var publishedRevision = secondPublished.GetProperty("publishedRevision").GetInt32();
        var draftDoc = new ScreenDocument { Nodes = [new() { Id = "title", Type = "text", Text = "草稿标题" }, Cmd("cmdA", deletedTag), Cmd("cmdB", readOnlyTag)] };
        var thirdSave = await Ok(await admin.PutAsJsonAsync($"/api/screens/{id}", new { name = screenName, revision = secondPublished.GetProperty("revision").GetInt32(), document = draftDoc }));
        var draftRevision = thirdSave.GetProperty("revision").GetInt32();

        // 复制画面：读取原画面草稿另存为新画面副本。
        var copied = JsonSerializer.Deserialize<ScreenDocument>(JsonSerializer.Serialize(draftDoc, Json), Json)!;
        var copyName = key + "-副本";
        var copyCreated = await Ok(await admin.PostAsJsonAsync("/api/screens", new { name = copyName, areaId = site.AreaA }));
        var copyId = copyCreated.GetProperty("id").GetInt32();
        var copySave = await Ok(await admin.PutAsJsonAsync($"/api/screens/{copyId}", new { name = copyName, revision = copyCreated.GetProperty("revision").GetInt32(), document = copied }));

        // 副本里删除 cmdA 的绑定点（尚未保存的编辑），并把 cmdB 指向的写点改为只读。
        copied.Nodes.Single(node => node.Id == "cmdA").Action.TagId = null;
        await Ok(await admin.PutAsJsonAsync($"/api/tags/{readOnlyTag}", TagPayload(site.DeviceA, readOnlyName, readOnlyAddress, false)));

        // 发布检查能按图元定位两个控件，并分别归类为已删除绑定与不可写目标。
        var validation = await Ok(await admin.PostAsJsonAsync($"/api/screens/validate?screenId={copyId}", copied));
        var blocking = validation.GetProperty("issues").EnumerateArray().ToList();
        Assert.Equal(2, blocking.Count);
        var clearedIssue = Assert.Single(blocking, item => item.GetProperty("nodeId").GetString() == "cmdA");
        Assert.Equal("missing-binding", clearedIssue.GetProperty("category").GetString());
        var readOnlyIssue = Assert.Single(blocking, item => item.GetProperty("nodeId").GetString() == "cmdB");
        Assert.Equal("non-writable", readOnlyIssue.GetProperty("category").GetString());
        Assert.Contains("动作必须绑定可写测点", readOnlyIssue.GetProperty("message").GetString());

        // 清空控制绑定的副本直接保存会被画面格式校验拒绝，并同样定位到 cmdA。
        var copyRevision = copySave.GetProperty("revision").GetInt32();
        var invalidSave = await admin.PutAsJsonAsync($"/api/screens/{copyId}", new { name = copyName, revision = copyRevision, document = copied });
        Assert.Equal(HttpStatusCode.BadRequest, invalidSave.StatusCode);
        var invalidSaveBody = await invalidSave.Content.ReadAsStringAsync();
        Assert.Contains("cmdA", invalidSaveBody);
        Assert.Contains("missing-binding", invalidSaveBody);

        // 副本已保存的草稿仍发布不了：cmdB 指向的测点已改为只读，发布结果定位到 cmdB。
        var rejected = await admin.PostAsJsonAsync($"/api/screens/{copyId}/publish", new { revision = copyRevision });
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        var rejectedBody = await rejected.Content.ReadAsStringAsync();
        Assert.Contains("cmdB", rejectedBody);
        Assert.Contains("non-writable", rejectedBody);
        Assert.DoesNotContain("cmdA", rejectedBody);
        var copyDraft = await Ok(await admin.GetAsync($"/api/screens/{copyId}?draft=true"));
        Assert.Equal(JsonValueKind.Null, copyDraft.GetProperty("publishedRevision").ValueKind);
        Assert.Equal(deletedTag, copyDraft.GetProperty("document").GetProperty("nodes").EnumerateArray()
            .Single(node => node.GetProperty("id").GetString() == "cmdA").GetProperty("action").GetProperty("tagId").GetInt32());

        // 运行端：已发布画面中的 cmdB 指向只读测点，拒绝下发且采集器无写入；cmdA 仍可正常控制。
        var readOnlyBefore = collector.Count(readOnlyTag);
        var deletedBefore = collector.Count(deletedTag);
        var refused = await Ok(await admin.PostAsJsonAsync($"/api/screens/{id}/actions/cmdB",
            new { publishedRevision, confirmed = true, requestId = Guid.NewGuid() }));
        Assert.False(refused.GetProperty("success").GetBoolean(), refused.ToString());
        Assert.Contains("不可写", refused.GetProperty("message").GetString());
        Assert.Equal(readOnlyBefore, collector.Count(readOnlyTag));
        var allowed = await Ok(await admin.PostAsJsonAsync($"/api/screens/{id}/actions/cmdA",
            new { publishedRevision, confirmed = true, requestId = Guid.NewGuid() }));
        Assert.True(allowed.GetProperty("success").GetBoolean(), allowed.ToString());
        Assert.Equal(deletedBefore + 1, collector.Count(deletedTag));

        // 旧发布版可恢复：回退到仅含标题的 r1，已发布文档回到旧版，草稿与修订号照常保留。
        var rolledBack = await Ok(await admin.PostAsJsonAsync($"/api/screens/{id}/rollback",
            new { revision = draftRevision, targetRevision = oldPublishedRevision, note = "恢复旧版" }));
        var restoredRevision = rolledBack.GetProperty("publishedRevision").GetInt32();
        Assert.True(restoredRevision > publishedRevision);
        var restored = await Ok(await admin.GetAsync($"/api/screens/{id}"));
        Assert.Equal(restoredRevision, restored.GetProperty("publishedRevision").GetInt32());
        var restoredNodes = restored.GetProperty("document").GetProperty("nodes").EnumerateArray().ToList();
        var restoredTitle = Assert.Single(restoredNodes);
        Assert.Equal("title", restoredTitle.GetProperty("id").GetString());
        Assert.Equal("原版标题", restoredTitle.GetProperty("text").GetString());
        var keptDraft = await Ok(await admin.GetAsync($"/api/screens/{id}?draft=true"));
        Assert.Equal(restoredRevision, keptDraft.GetProperty("revision").GetInt32());
        var keptNodes = keptDraft.GetProperty("document").GetProperty("nodes").EnumerateArray().ToList();
        Assert.Equal("title,cmdA,cmdB", string.Join(",", keptNodes.Select(node => node.GetProperty("id").GetString())));
        Assert.Equal("草稿标题", keptNodes[0].GetProperty("text").GetString());
        Assert.Equal(deletedTag, keptNodes[1].GetProperty("action").GetProperty("tagId").GetInt32());
        Assert.Equal(readOnlyTag, keptNodes[2].GetProperty("action").GetProperty("tagId").GetInt32());
    }
}
