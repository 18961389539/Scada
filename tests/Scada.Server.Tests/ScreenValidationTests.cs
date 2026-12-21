using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Data;
using Scada.Server.Screens;

namespace Scada.Server.Tests;

// 组态画面发布前自动检查：12 类规则的等级与定位、发布门禁（错误阻断 / 警告确认）、
// 规则异常隔离、旧发布画面不受影响、1000 图元性能预算。
public sealed class ScreenValidationTests(ControlTests.ControlSite site) : IClassFixture<ControlTests.ControlSite>
{
    private static string Key() => "check" + Guid.NewGuid().ToString("N")[..8];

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

    private static object TagPayload(int deviceId, string name, int address, string dataType, bool writable) => new
    {
        deviceId, name, description = "", area = "HoldingRegister", address, dataType, scale = 1.0, offset = 0.0,
        writable, unit = "", archiveMode = "None", deadband = 0.0, archivePeriodSec = 600
    };

    private static JsonElement Item(JsonElement response, string ruleId, string? nodeId = null)
        => response.GetProperty("results").EnumerateArray().First(item =>
            item.GetProperty("ruleId").GetString() == ruleId
            && (nodeId is null || item.GetProperty("nodeId").GetString() == nodeId));

    [Fact]
    public async Task ValidateReportsEachRuleWithSeverityAndLocatableNode()
    {
        var admin = await site.ClientAsync("admin");
        var key = Key();
        async Task<int> CreateTag(string suffix, string dataType, bool writable)
        {
            var body = TagPayload(site.DeviceA, key + suffix, site.NextTagAddress(), dataType, writable);
            return (await Ok(await admin.PostAsJsonAsync("/api/tags", body))).GetProperty("id").GetInt32();
        }
        var writableTag = await CreateTag("可写", "Float", true);
        var readOnlyTag = await CreateTag("只读", "Float", false);
        var boolTag = await CreateTag("开关", "Bool", true);
        var background = "#ffffff";
        var document = new ScreenDocument
        {
            Background = background,
            Variables = new() { ["lineName"] = "A线" },
            StyleClasses = new() { ["bad"] = new ScreenStyleClass { Color = "not-a-color", FontSize = 200 } },
            Nodes =
            [
                new() { Id = "deleted", Type = "button", Action = new() { Type = "command", TagId = 987654321, Value = 1 } },
                new() { Id = "unbound", Type = "button", Action = new() { Type = "command", Value = 1 } },
                new() { Id = "readonly", Type = "button", Action = new() { Type = "command", TagId = readOnlyTag, Value = 1 } },
                new() { Id = "range", Type = "button", Action = new() { Type = "command", TagId = boolTag, Value = 5 } },
                new() { Id = "jog", Type = "jog", Action = new() { Type = "command", TagId = writableTag, Value = 1 }, X = 10, Y = 10 },
                new() { Id = "nav", Type = "button", Action = new() { Type = "navigate", ScreenId = 987654321 }, X = 10, Y = 60 },
                new() { Id = "expr", Type = "text", Text = "线别 ${missingVar}", X = 10, Y = 110 },
                new() { Id = "okexpr", Type = "text", Text = "线别 ${lineName} ${date}", X = 10, Y = 160 },
                new() { Id = "img", Type = "image", Text = "", X = 10, Y = 210 },
                new() { Id = "panel", Type = "equipment-panel", X = 10, Y = 260 },
                new() { Id = "rotated", Type = "rectangle", X = 0, Y = 300, Width = 80, Height = 80, Rotation = 45 },
                new() { Id = "faint", Type = "text", Text = "低对比", Color = "#fefefe", X = 300, Y = 10 },
                new() { Id = "noclass", Type = "text", Text = "样式缺失", StyleClass = "ghost", X = 300, Y = 60 }
            ]
        };
        // 五个可见图元几乎完全重叠在同一位置：应产生一条“大量重叠”警告并定位到组内第一个图元。
        for (var index = 0; index < 5; index++)
            document.Nodes.Add(new() { Id = $"dup{index}", Type = "rectangle", X = 500, Y = 300, Width = 60, Height = 40 });

        var created = await Ok(await admin.PostAsJsonAsync("/api/screens", new { name = key }));
        var id = created.GetProperty("id").GetInt32();
        var response = await Ok(await admin.PostAsJsonAsync($"/api/screens/validate?screenId={id}", document));
        Assert.True(response.GetProperty("durationMs").GetDouble() >= 0);

        Assert.Equal("error", Item(response, "tag-deleted", "deleted").GetProperty("severity").GetString());
        Assert.Equal("error", Item(response, "structure-invalid", "unbound").GetProperty("severity").GetString());
        Assert.Equal("error", Item(response, "control-readonly-tag", "readonly").GetProperty("severity").GetString());
        Assert.Equal("error", Item(response, "control-value-out-of-range", "range").GetProperty("severity").GetString());
        Assert.Equal("error", Item(response, "momentary-release-missing", "jog").GetProperty("severity").GetString());
        Assert.Equal("error", Item(response, "navigation-target-missing", "nav").GetProperty("severity").GetString());
        Assert.Equal("error", Item(response, "expression-unknown-variable", "expr").GetProperty("severity").GetString());
        Assert.Equal("error", Item(response, "image-resource-missing", "img").GetProperty("severity").GetString());
        Assert.Equal("error", Item(response, "device-panel-reference-invalid", "panel").GetProperty("severity").GetString());

        Assert.Equal("warning", Item(response, "node-outside-canvas", "rotated").GetProperty("severity").GetString());
        Assert.Equal("warning", Item(response, "overlap-crowded", "dup0").GetProperty("severity").GetString());
        Assert.Equal("warning", Item(response, "font-color-abnormal", "faint").GetProperty("severity").GetString());
        Assert.Equal("warning", Item(response, "font-color-abnormal", "noclass").GetProperty("severity").GetString());

        // 已定义变量与内置变量不应报错。
        Assert.DoesNotContain(response.GetProperty("results").EnumerateArray(),
            item => item.GetProperty("nodeId").GetString() == "okexpr");

        // 旧字段 issues / warnings 仍保持兼容投影。
        Assert.Contains(response.GetProperty("issues").EnumerateArray(),
            issue => issue.GetProperty("nodeId").GetString() == "deleted");
        Assert.Contains(response.GetProperty("warnings").EnumerateArray(),
            issue => issue.GetProperty("nodeId").GetString() == "rotated");
    }

    [Fact]
    public async Task PublishBlocksErrorsAndRequiresConfirmationForWarningsOnly()
    {
        var admin = await site.ClientAsync("admin");
        // 只有警告：旋转图元越出画布边界。未确认时 409 且不产生新发布版本，确认后发布成功。
        var warningDocument = new ScreenDocument
        {
            Nodes = [new() { Id = "rotated", Type = "rectangle", X = 0, Y = 0, Width = 80, Height = 80, Rotation = 45 }]
        };
        var (warningId, warningRevision) = await Save(admin, warningDocument);
        var blocked = await admin.PostAsJsonAsync($"/api/screens/{warningId}/publish", new { revision = warningRevision });
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        var problem = await blocked.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("warnings_require_confirmation", problem.GetProperty("code").GetString());
        Assert.Contains(problem.GetProperty("warnings").EnumerateArray(),
            warning => warning.GetProperty("nodeId").GetString() == "rotated");
        var before = await Ok(await admin.GetAsync($"/api/screens/{warningId}?draft=true"));
        Assert.Equal(JsonValueKind.Null, before.GetProperty("publishedRevision").ValueKind);

        var confirmed = await Ok(await admin.PostAsJsonAsync($"/api/screens/{warningId}/publish",
            new { revision = warningRevision, confirmWarnings = true }));
        Assert.True(confirmed.GetProperty("publishedRevision").GetInt32() >= warningRevision);

        // 严重错误：即使确认警告也必须阻断发布。先把控件绑定到可写测点并保存，再把测点改为只读模拟发布前配置变化。
        var tagName = Key() + "控制";
        var tagAddress = site.NextTagAddress();
        var tagId = (await Ok(await admin.PostAsJsonAsync("/api/tags",
            TagPayload(site.DeviceA, tagName, tagAddress, "Float", true)))).GetProperty("id").GetInt32();
        var errorDocument = new ScreenDocument
        {
            Nodes = [new() { Id = "readonly", Type = "button", Action = new() { Type = "command", TagId = tagId, Value = 1 }, X = 10, Y = 10 }]
        };
        var (errorId, errorRevision) = await Save(admin, errorDocument);
        await Ok(await admin.PutAsJsonAsync($"/api/tags/{tagId}", TagPayload(site.DeviceA, tagName, tagAddress, "Float", false)));
        var rejected = await admin.PostAsJsonAsync($"/api/screens/{errorId}/publish",
            new { revision = errorRevision, confirmWarnings = true });
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        var errorProblem = await rejected.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("validation_failed", errorProblem.GetProperty("code").GetString());
        Assert.Contains(errorProblem.GetProperty("validation").GetProperty("items").EnumerateArray(),
            item => item.GetProperty("ruleId").GetString() == "control-readonly-tag" && item.GetProperty("nodeId").GetString() == "readonly");
    }

    [Fact]
    public async Task FailedValidationLeavesPublishedScreenAndRuntimeIntact()
    {
        var admin = await site.ClientAsync("admin");
        var tagName = Key() + "控制";
        var tagAddress = site.NextTagAddress();
        var tagId = (await Ok(await admin.PostAsJsonAsync("/api/tags",
            TagPayload(site.DeviceA, tagName, tagAddress, "Float", true)))).GetProperty("id").GetInt32();
        ScreenNode Command() => new() { Id = "cmd", Type = "button", Action = new() { Type = "command", TagId = tagId, Value = 1 }, X = 10, Y = 60 };
        var liveDocument = new ScreenDocument
        {
            Nodes = [new() { Id = "title", Type = "text", Text = "运行中画面", X = 10, Y = 10 }, Command()]
        };
        var name = Key();
        var created = await Ok(await admin.PostAsJsonAsync("/api/screens", new { name }));
        var id = created.GetProperty("id").GetInt32();
        var firstSave = await Ok(await admin.PutAsJsonAsync($"/api/screens/{id}", new { name, revision = 1, document = liveDocument }));
        var published = await Ok(await admin.PostAsJsonAsync($"/api/screens/{id}/publish", new { revision = firstSave.GetProperty("revision").GetInt32() }));
        var liveRevision = published.GetProperty("publishedRevision").GetInt32();

        // 草稿修改标题后再把测点改为只读：发布被阻断，已发布画面与线上文档保持原样。
        var draftDocument = new ScreenDocument
        {
            Nodes = [new() { Id = "title", Type = "text", Text = "草稿标题", X = 10, Y = 10 }, Command()]
        };
        var secondSave = await Ok(await admin.PutAsJsonAsync($"/api/screens/{id}", new { name, revision = liveRevision, document = draftDocument }));
        var draftRevision = secondSave.GetProperty("revision").GetInt32();
        await Ok(await admin.PutAsJsonAsync($"/api/tags/{tagId}", TagPayload(site.DeviceA, tagName, tagAddress, "Float", false)));
        var rejected = await admin.PostAsJsonAsync($"/api/screens/{id}/publish", new { revision = draftRevision, confirmWarnings = true });
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Contains("readonly", await rejected.Content.ReadAsStringAsync());

        var state = await Ok(await admin.GetAsync($"/api/screens/{id}"));
        Assert.Equal(liveRevision, state.GetProperty("publishedRevision").GetInt32());
        var nodes = state.GetProperty("document").GetProperty("nodes").EnumerateArray().ToList();
        var title = nodes.Single(node => node.GetProperty("id").GetString() == "title");
        Assert.Equal("运行中画面", title.GetProperty("text").GetString());
    }

    [Fact]
    public async Task LegacyPublishedScreenWithNewRuleViolationsStaysServedUntilFixed()
    {
        var admin = await site.ClientAsync("admin");
        var key = Key();
        var document = new ScreenDocument
        {
            Nodes =
            [
                new() { Id = "expr", Type = "text", Text = "${missing}", X = 10, Y = 10 },
                .. Enumerable.Range(0, 5).Select(index => new ScreenNode { Id = $"dup{index}", Type = "rectangle", X = 300, Y = 200, Width = 60, Height = 40 })
            ]
        };
        var json = JsonSerializer.Serialize(document);
        var factory = site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
        int id;
        await using (var db = await factory.CreateDbContextAsync())
        {
            var row = db.ProcessScreens.Add(new ProcessScreen
            {
                Name = key, PublishedName = key, DraftJson = json, PublishedJson = json, Revision = 2, PublishedRevision = 2, UpdatedBy = "legacy"
            }).Entity;
            await db.SaveChangesAsync(); id = row.Id;
        }

        // 已发布旧画面不因新增检查规则自动失效：读取运行画面与重新发布被拒后，线上文档保持原样。
        var live = await Ok(await admin.GetAsync($"/api/screens/{id}"));
        Assert.Equal(2, live.GetProperty("publishedRevision").GetInt32());
        Assert.Equal(6, live.GetProperty("document").GetProperty("nodes").GetArrayLength());
        var rejected = await admin.PostAsJsonAsync($"/api/screens/{id}/publish", new { revision = 2, confirmWarnings = true });
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        var after = await Ok(await admin.GetAsync($"/api/screens/{id}"));
        Assert.Equal(2, after.GetProperty("publishedRevision").GetInt32());
        Assert.Contains(after.GetProperty("document").GetProperty("nodes").EnumerateArray(),
            node => node.GetProperty("id").GetString() == "expr");
    }

    [Fact]
    public async Task TooManySubscribedTagsIsWarned()
    {
        var admin = await site.ClientAsync("admin");
        var document = new ScreenDocument
        {
            Nodes =
            [
                new()
                {
                    Id = "many", Type = "table",
                    Tags = Enumerable.Range(1, ScreenValidationService.MaxSubscribedTags + 5).ToList(),
                    X = 10, Y = 10
                }
            ]
        };
        var created = await Ok(await admin.PostAsJsonAsync("/api/screens", new { name = Key() }));
        var id = created.GetProperty("id").GetInt32();
        var response = await Ok(await admin.PostAsJsonAsync($"/api/screens/validate?screenId={id}", document));
        var item = Item(response, "too-many-tag-subscriptions", "many");
        Assert.Equal("warning", item.GetProperty("severity").GetString());
        Assert.Contains(ScreenValidationService.MaxSubscribedTags.ToString(), item.GetProperty("message").GetString());
    }

    [Fact]
    public async Task RuleExceptionIsIsolatedAsBlockingItemAndOtherRulesStillRun()
    {
        var factory = site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
        await using var db = await factory.CreateDbContextAsync();
        var service = new ThrowingOverlapValidationService();
        var document = new ScreenDocument
        {
            Nodes =
            [
                new() { Id = "expr", Type = "text", Text = "${unknown}", X = 10, Y = 10 },
                new() { Id = "rotated", Type = "rectangle", X = 0, Y = 0, Width = 80, Height = 80, Rotation = 45 }
            ]
        };
        var result = await service.ValidateAsync(db, document, null, CancellationToken.None);
        var failure = Assert.Single(result.Items, item => item.RuleId == ScreenValidationRules.OverlapCrowded);
        Assert.Equal(ScreenValidationSeverities.Error, failure.Severity);
        Assert.Contains("执行失败", failure.Message);
        Assert.Contains(result.Items, item => item.RuleId == ScreenValidationRules.ExpressionUnknownVariable && item.NodeId == "expr");
        Assert.Contains(result.Items, item => item.RuleId == ScreenValidationRules.NodeOutsideCanvas && item.NodeId == "rotated");
    }

    [Fact]
    public async Task ThousandNodesValidateWithinTwoSeconds()
    {
        var factory = site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
        await using var db = await factory.CreateDbContextAsync();
        var service = new ScreenValidationService();
        var nodes = new List<ScreenNode>(1000);
        for (var index = 0; index < 1000; index++)
            nodes.Add(new()
            {
                Id = $"n{index}", Type = "rectangle", X = (index % 40) * 50, Y = (index / 40) * 50, Width = 20, Height = 20
            });
        var document = new ScreenDocument { Width = 2000, Height = 2000, Nodes = nodes };
        var watch = Stopwatch.StartNew();
        var result = await service.ValidateAsync(db, document, null, CancellationToken.None);
        watch.Stop();
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"1000 图元检查耗时 {watch.ElapsedMilliseconds} ms，超过 2 秒预算");
        Assert.True(result.DurationMs < 2000);
        Assert.Empty(result.Issues);
        Assert.DoesNotContain(result.Items, item => item.RuleId is ScreenValidationRules.OverlapCrowded or ScreenValidationRules.TooManyTagSubscriptions);
    }

    private sealed class ThrowingOverlapValidationService : ScreenValidationService
    {
        protected override void CheckOverlap(ScreenDocument document, List<ScreenValidationItem> items)
            => throw new InvalidOperationException("simulated overlap failure");
    }
}