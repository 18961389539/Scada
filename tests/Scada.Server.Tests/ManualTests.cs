using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scada.Core.Entities;
using Scada.Data;
using Scada.Server.Manual;

namespace Scada.Server.Tests;

public sealed class ManualTests : IAsyncLifetime
{
    private ProjectAcceptanceSite _site = null!;

    public async Task InitializeAsync()
    {
        _site = new ProjectAcceptanceSite();
        await _site.InitializeAsync();
    }

    public async Task DisposeAsync() => await _site.DisposeAsync();

    private async Task<int> SeedContentAsync()
    {
        var factory = _site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
        await using var db = await factory.CreateDbContextAsync();
        var json = "{\"schemaVersion\":1,\"width\":1000,\"height\":640,\"background\":\"#101b2d\",\"nodes\":[" +
                   "{\"id\":\"kpi\",\"type\":\"value\",\"x\":40,\"y\":80,\"width\":220,\"height\":96,\"text\":\"真空度\",\"tagRef\":\"A温度\",\"unit\":\"kPa\",\"min\":0,\"max\":60,\"decimals\":1}," +
                   "{\"id\":\"btn\",\"type\":\"button\",\"x\":40,\"y\":200,\"width\":120,\"height\":40,\"text\":\"启动\"}]}";
        var published = new ProcessScreen
        {
            Name = "主画面-" + Guid.NewGuid().ToString("N")[..4], AreaId = _site.AreaA, DraftJson = json,
            PublishedJson = json, PublishedRevision = 1, DraftDirty = false, UpdatedTs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            UpdatedBy = "admin"
        };
        var draft = new ProcessScreen
        {
            Name = "草稿画面-" + Guid.NewGuid().ToString("N")[..4], AreaId = _site.AreaA, DraftJson = json,
            PublishedJson = null, UpdatedTs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), UpdatedBy = "admin"
        };
        db.ProcessScreens.AddRange(published, draft);
        db.RecipeTemplates.Add(new RecipeTemplate
        {
            Name = "标准配方-" + Guid.NewGuid().ToString("N")[..4], AreaId = _site.AreaA, Description = "标准参数",
            ParametersJson = "[{\"name\":\"目标值\",\"tagId\":1}]"
        });
        db.AlarmRules.AddRange(
            new AlarmRule
            {
                Key = "manual-enabled-" + Guid.NewGuid().ToString("N")[..4], TagId = _site.TagA, Type = Scada.Core.Enums.AlarmRuleType.High,
                Threshold = 80, Level = Scada.Core.Enums.AlarmLevel.Warning, Enabled = true, Message = "温度高", DelaySec = 1
            },
            new AlarmRule
            {
                Key = "manual-disabled-" + Guid.NewGuid().ToString("N")[..4], TagId = _site.TagA, Type = Scada.Core.Enums.AlarmRuleType.High,
                Threshold = 90, Level = Scada.Core.Enums.AlarmLevel.Warning, Enabled = false, Message = "停用规则", DelaySec = 1
            });
        await db.SaveChangesAsync();
        return published.Id;
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {text}");
        return JsonSerializer.Deserialize<JsonElement>(text);
    }

    [Fact]
    public async Task Generate_FiltersObjectsByRole_BuildsNineSectionsAndIsolatedScreenshotsWithoutFieldWrites()
    {
        await SeedContentAsync();
        var admin = await _site.ClientAsync("admin");
        var runtimeFactory = _site.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();
        int requestsBefore, commandsBefore, logsBefore;
        await using (var runtime = await runtimeFactory.CreateDbContextAsync())
        {
            requestsBefore = await runtime.ControlRequests.CountAsync();
            commandsBefore = await runtime.GatewayCommands.CountAsync();
            logsBefore = await runtime.OperationLogs.CountAsync();
        }

        var operatorView = await JsonAsync(await admin.PostAsJsonAsync("/api/delivery-manual/generate", new { role = "operator" }));
        Assert.Equal("operator", operatorView.GetProperty("role").GetString());
        Assert.Equal("操作员", operatorView.GetProperty("roleLabel").GetString());
        Assert.Equal("draft", operatorView.GetProperty("status").GetString());
        Assert.Equal(0, operatorView.GetProperty("version").GetInt32());
        Assert.Equal(9, operatorView.GetProperty("sections").GetArrayLength());
        var sectionKeys = operatorView.GetProperty("sections").EnumerateArray().Select(item => item.GetProperty("key").GetString()!).ToArray();
        Assert.Equal(["overview", "login", "navigation", "operations", "recipes", "alarms", "maintenance", "backup", "support"], sectionKeys);
        var sections = operatorView.GetProperty("sections").EnumerateArray().ToList();
        var navigation = sections.Single(item => item.GetProperty("key").GetString() == "navigation");
        var navigationText = navigation.GetProperty("autoText").GetString()!;
        Assert.Contains("主画面-", navigationText);
        Assert.DoesNotContain("草稿画面-", navigationText);
        Assert.Contains("已发布", navigationText);
        var alarms = sections.Single(item => item.GetProperty("key").GetString() == "alarms");
        Assert.Contains("manual-enabled-", alarms.GetProperty("autoText").GetString());
        Assert.DoesNotContain("manual-disabled-", alarms.GetProperty("autoText").GetString());
        var maintenance = sections.Single(item => item.GetProperty("key").GetString() == "maintenance");
        Assert.Contains("无设备维护权限", maintenance.GetProperty("autoText").GetString());
        Assert.Equal(0, maintenance.GetProperty("visibleObjects").GetArrayLength());
        Assert.Equal(64, operatorView.GetProperty("sourceHash").GetString()!.Length);
        Assert.Empty(operatorView.GetProperty("conflicts").EnumerateArray());

        // 隔离副本截图：SVG 内标注模拟值，不包含现场实时数据。
        var screenshots = operatorView.GetProperty("screenshots").EnumerateArray().ToList();
        Assert.Single(screenshots);
        Assert.Contains("<svg", screenshots[0].GetProperty("svg").GetString());
        Assert.Contains("模拟值", screenshots[0].GetProperty("svg").GetString());
        Assert.Contains("隔离副本", screenshots[0].GetProperty("svg").GetString());
        var simulated = screenshots[0].GetProperty("simulatedValues").EnumerateArray().ToList();
        Assert.NotEmpty(simulated);
        Assert.All(simulated, item => Assert.True(item.GetProperty("simulated").GetBoolean()));
        Assert.Contains("模拟值", simulated[0].GetProperty("displayValue").GetString());

        // 集成商/交付角色可见草稿画面、停用规则与维护对象。
        var deliveryView = await JsonAsync(await admin.PostAsJsonAsync("/api/delivery-manual/generate", new { role = "delivery" }));
        Assert.Contains("草稿画面-", deliveryView.GetProperty("sections").EnumerateArray()
            .Single(item => item.GetProperty("key").GetString() == "navigation").GetProperty("autoText").GetString());
        Assert.Contains("manual-disabled-", deliveryView.GetProperty("sections").EnumerateArray()
            .Single(item => item.GetProperty("key").GetString() == "alarms").GetProperty("autoText").GetString());
        Assert.Equal(2, deliveryView.GetProperty("screenshots").GetArrayLength());
        Assert.NotEmpty(deliveryView.GetProperty("sections").EnumerateArray()
            .Single(item => item.GetProperty("key").GetString() == "maintenance").GetProperty("visibleObjects").EnumerateArray());

        // 生成手册不触碰控制请求、网关命令，也不改变运行命令表。
        await using (var runtime = await runtimeFactory.CreateDbContextAsync())
        {
            Assert.Equal(requestsBefore, await runtime.ControlRequests.CountAsync());
            Assert.Equal(commandsBefore, await runtime.GatewayCommands.CountAsync());
            Assert.True(await runtime.OperationLogs.CountAsync() >= logsBefore);
        }
    }

    [Fact]
    public async Task HumanEdit_PublishAndRegenerateConflict_BlocksPublishUntilResolved()
    {
        await SeedContentAsync();
        var admin = await _site.ClientAsync("admin");
        var generated = await JsonAsync(await admin.PostAsJsonAsync("/api/delivery-manual/generate", new { role = "maintenance" }));
        var id = generated.GetProperty("id").GetInt32();
        var conflict = await JsonAsync(await admin.PostAsJsonAsync("/api/delivery-manual/generate", new { role = "operator" }));
        var operatorId = conflict.GetProperty("id").GetInt32();

        var edited = await JsonAsync(await admin.PutAsJsonAsync($"/api/delivery-manual/{operatorId}/sections/navigation",
            new { humanText = "现场补充：开机前先点检急停与气源。" }));
        var nav = edited.GetProperty("sections").EnumerateArray().Single(item => item.GetProperty("key").GetString() == "navigation");
        Assert.True(nav.GetProperty("hasHumanEdit").GetBoolean());
        Assert.Equal("现场补充：开机前先点检急停与气源。", nav.GetProperty("humanText").GetString());
        Assert.Equal(nav.GetProperty("autoHash").GetString(), nav.GetProperty("baseAutoHash").GetString());

        var published = await JsonAsync(await admin.PostAsync($"/api/delivery-manual/{operatorId}/publish", null));
        Assert.Equal("published", published.GetProperty("status").GetString());
        Assert.Equal(1, published.GetProperty("version").GetInt32());
        Assert.Equal("admin", published.GetProperty("publishedBy").GetString());

        // 修改画面名称使自动内容变化：重新生成必须保留人工补充并标记冲突，发布被阻止。
        var factory = _site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
        await using (var db = await factory.CreateDbContextAsync())
        {
            var screen = await db.ProcessScreens.FirstAsync(item => item.PublishedJson != null);
            screen.Name += "-改版";
            await db.SaveChangesAsync();
        }
        var regenerated = await JsonAsync(await admin.PostAsJsonAsync("/api/delivery-manual/generate", new { role = "operator" }));
        Assert.Equal("draft", regenerated.GetProperty("status").GetString());
        var conflictView = Assert.Single(regenerated.GetProperty("conflicts").EnumerateArray());
        Assert.Equal("navigation", conflictView.GetProperty("sectionKey").GetString());
        Assert.Equal("现场补充：开机前先点检急停与气源。", regenerated.GetProperty("sections").EnumerateArray()
            .Single(item => item.GetProperty("key").GetString() == "navigation").GetProperty("humanText").GetString());
        var blocked = await admin.PostAsync($"/api/delivery-manual/{operatorId}/publish", null);
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Contains("未处理的手册冲突", await blocked.Content.ReadAsStringAsync());

        // 保留人工补充并确认新自动内容：清除冲突后可发布，人工文本保留。
        var resolvedKeep = await JsonAsync(await admin.PostAsJsonAsync($"/api/delivery-manual/{operatorId}/conflicts/navigation/resolve",
            new { acceptAuto = false }));
        Assert.Empty(resolvedKeep.GetProperty("conflicts").EnumerateArray());
        var navAfterResolve = resolvedKeep.GetProperty("sections").EnumerateArray()
            .Single(item => item.GetProperty("key").GetString() == "navigation");
        Assert.True(navAfterResolve.GetProperty("hasHumanEdit").GetBoolean());
        Assert.Equal(navAfterResolve.GetProperty("autoHash").GetString(), navAfterResolve.GetProperty("baseAutoHash").GetString());
        var published2 = await JsonAsync(await admin.PostAsync($"/api/delivery-manual/{operatorId}/publish", null));
        Assert.Equal(2, published2.GetProperty("version").GetInt32());

        // 再次改版后选择采用新自动内容：人工补充被清除。
        await using (var db = await factory.CreateDbContextAsync())
        {
            var screen = await db.ProcessScreens.FirstAsync(item => item.PublishedJson != null);
            screen.Name += "-再改";
            await db.SaveChangesAsync();
        }
        var regenerated2 = await JsonAsync(await admin.PostAsJsonAsync("/api/delivery-manual/generate", new { role = "operator" }));
        Assert.Single(regenerated2.GetProperty("conflicts").EnumerateArray());
        var resolvedAuto = await JsonAsync(await admin.PostAsJsonAsync($"/api/delivery-manual/{operatorId}/conflicts/navigation/resolve",
            new { acceptAuto = true }));
        var navAfterAuto = resolvedAuto.GetProperty("sections").EnumerateArray()
            .Single(item => item.GetProperty("key").GetString() == "navigation");
        Assert.False(navAfterAuto.GetProperty("hasHumanEdit").GetBoolean());
        Assert.Equal("", navAfterAuto.GetProperty("humanText").GetString());
        var published3 = await JsonAsync(await admin.PostAsync($"/api/delivery-manual/{operatorId}/publish", null));
        Assert.Equal(3, published3.GetProperty("version").GetInt32());
        Assert.True(id > 0);
    }

    [Fact]
    public async Task Render_OutputsOfflineHtmlWithInlineSvgAndPdf()
    {
        await SeedContentAsync();
        var admin = await _site.ClientAsync("admin");
        var view = await JsonAsync(await admin.PostAsJsonAsync("/api/delivery-manual/generate", new { role = "operator" }));
        var id = view.GetProperty("id").GetInt32();
        await JsonAsync(await admin.PutAsJsonAsync($"/api/delivery-manual/{id}/sections/support",
            new { humanText = "支持热线：400-000-0000（人工补充）" }));
        await JsonAsync(await admin.PostAsync($"/api/delivery-manual/{id}/publish", null));

        var htmlResponse = await admin.GetAsync($"/api/delivery-manual/{id}/render?format=html");
        Assert.Equal(HttpStatusCode.OK, htmlResponse.StatusCode);
        Assert.Equal("text/html", htmlResponse.Content.Headers.ContentType!.MediaType);
        var html = await htmlResponse.Content.ReadAsStringAsync();
        Assert.Contains("<!DOCTYPE html>", html);
        Assert.Contains("操作员操作手册", html);
        Assert.Contains("1. 项目概览", html);
        Assert.Contains("9. 支持与故障上报", html);
        Assert.Contains("支持热线：400-000-0000（人工补充）", html);
        Assert.Contains("<svg", html);
        Assert.Contains("隔离副本截图（模拟值，不连接现场）", html);
        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(" src=", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(" href=", html, StringComparison.OrdinalIgnoreCase);

        var pdfResponse = await admin.GetAsync($"/api/delivery-manual/{id}/render?format=pdf");
        Assert.Equal(HttpStatusCode.OK, pdfResponse.StatusCode);
        Assert.Equal("application/pdf", pdfResponse.Content.Headers.ContentType!.MediaType);
        var pdf = await pdfResponse.Content.ReadAsByteArrayAsync();
        Assert.True(pdf.Length > 1000);
        Assert.Equal("%PDF", Encoding.ASCII.GetString(pdf, 0, 4));

        var badFormat = await admin.GetAsync($"/api/delivery-manual/{id}/render?format=docx");
        Assert.Equal(HttpStatusCode.BadRequest, badFormat.StatusCode);
    }

    [Fact]
    public async Task ManualEndpoints_ValidateRoleSectionAndPermissions()
    {
        var admin = await _site.ClientAsync("admin");
        var opA = await _site.ClientAsync("opA");
        Assert.Equal(HttpStatusCode.Forbidden, (await opA.GetAsync("/api/delivery-manual/")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await opA.PostAsJsonAsync("/api/delivery-manual/generate", new { role = "operator" })).StatusCode);
        using var anonymous = _site.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/delivery-manual/")).StatusCode);

        var badRole = await admin.PostAsJsonAsync("/api/delivery-manual/generate", new { role = "superuser" });
        Assert.Equal(HttpStatusCode.BadRequest, badRole.StatusCode);
        Assert.Contains("未知的手册岗位角色", await badRole.Content.ReadAsStringAsync());

        var view = await JsonAsync(await admin.PostAsJsonAsync("/api/delivery-manual/generate", new { role = "operator" }));
        var id = view.GetProperty("id").GetInt32();
        var badSection = await admin.PutAsJsonAsync($"/api/delivery-manual/{id}/sections/nope", new { humanText = "x" });
        Assert.Equal(HttpStatusCode.BadRequest, badSection.StatusCode);
        var tooLong = await admin.PutAsJsonAsync($"/api/delivery-manual/{id}/sections/overview",
            new { humanText = new string('长', ManualService.MaxHumanTextLength + 1) });
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
        var missing = await admin.GetAsync("/api/delivery-manual/999999");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }
}
