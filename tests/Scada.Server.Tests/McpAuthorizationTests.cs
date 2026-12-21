using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Data;
using Scada.Server.Mcp;

namespace Scada.Server.Tests;

// 评审项 #35：MCP 写工具的四项独立授权、预览/确认绑定与审计留痕。
// 站点把全局写开关全部留在默认关闭，写权限只能来自外部 API 密钥上的 MCP 授权项。
public sealed class McpAuthorizationTests : IClassFixture<McpAuthorizationTests.Site>
{
    public sealed class Site : AuthorizationTests.Site
    {
        protected override void ConfigureSettings(IWebHostBuilder builder)
        {
            builder.UseSetting("Mcp:RequestsPerMinute", "1000");
            builder.UseSetting("Mcp:AllowedCidrs:0", "*");
            builder.UseSetting("Scada:AggregationEnabled", "false");
        }
    }

    private readonly Site _site;
    public McpAuthorizationTests(Site site) => _site = site;

    private IDbContextFactory<ConfigDbContext> Config =>
        _site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();

    private IDbContextFactory<RuntimeDbContext> Runtime =>
        _site.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();

    private static string Unique(string prefix) => prefix + "-" + Guid.NewGuid().ToString("N")[..8];

    private async Task<(int Id, string Name, string Secret, string[] Scopes)> CreateKeyAsync(
        HttpClient admin, string namePrefix, params string[] scopes)
    {
        var name = Unique(namePrefix);
        var response = await admin.PostAsJsonAsync("/api/external/keys", new
        {
            name, scopes, rateLimitPerMinute = 1000
        });
        Assert.True(response.IsSuccessStatusCode, response.StatusCode + ": " + await response.Content.ReadAsStringAsync());
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var key = json.RootElement.GetProperty("key");
        var storedScopes = key.GetProperty("scopes").EnumerateArray().Select(x => x.GetString()!).OrderBy(x => x).ToArray();
        Assert.Equal(scopes.OrderBy(x => x), storedScopes);
        return (key.GetProperty("id").GetInt32(), name, json.RootElement.GetProperty("secret").GetString()!, storedScopes);
    }

    private HttpClient McpClient(string secret, bool bearer = false)
    {
        var client = _site.Server.CreateClient();
        if (bearer)
            client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", secret);
        else
            client.DefaultRequestHeaders.Add("X-Api-Key", secret);
        return client;
    }

    private static async Task<string[]> ToolNamesAsync(HttpClient client)
    {
        var list = await McpApiTests.RpcAsync(client, "tools/list");
        return list.GetProperty("tools").EnumerateArray()
            .Select(x => x.GetProperty("name").GetString()!).OrderBy(x => x, StringComparer.Ordinal).ToArray();
    }

    private static JsonObject WithConfirm(object args, string token)
    {
        var node = JsonSerializer.SerializeToNode(args, McpEndpoints.Json) as JsonObject ?? new JsonObject();
        node["confirmToken"] = token;
        return node;
    }

    private static string ErrorCode(JsonElement result)
    {
        Assert.True(result.TryGetProperty("isError", out var isError) && isError.GetBoolean(), result.ToString());
        return result.GetProperty("structuredContent").GetProperty("error").GetProperty("code").GetString()!;
    }

    private async Task<int> CountAreasAsync(string name)
    {
        await using var db = await Config.CreateDbContextAsync();
        return await db.Areas.AsNoTracking().CountAsync(x => x.Name == name);
    }

    private async Task<long> SeedDowntimeAsync(bool confirmed)
    {
        var now = ScadaTime.NowMs();
        await using var config = await Config.CreateDbContextAsync();
        var line = new ProductionLine { Name = Unique("line"), AreaId = _site.AreaA, IdealCycleSec = 60, Enabled = true };
        var reason = new DowntimeReason
        {
            Code = "R" + Guid.NewGuid().ToString("N")[..6], Name = Unique("故障"), Category = OeeLossCategory.Availability,
            IsPlanned = false, Enabled = true
        };
        config.AddRange(line, reason);
        await config.SaveChangesAsync();
        await using var runtime = await Runtime.CreateDbContextAsync();
        var downtime = new DowntimeEvent
        {
            LineId = line.Id, StartTs = now - 3_600_000, EndTs = now - 1_800_000, ReasonId = reason.Id,
            State = LineState.Fault, Source = "alarm", Confirmed = confirmed, CreatedBy = "seed", CreatedTs = now - 3_600_000
        };
        runtime.DowntimeEvents.Add(downtime);
        await runtime.SaveChangesAsync();
        return downtime.Id;
    }

    [Fact]
    public void Authorization_Items_Are_Independent_And_Cover_All_Write_Tools()
    {
        Assert.Equal(35, McpAuthorization.ChangeTools.Count);
        Assert.All(McpApiTests.WriteTools, tool => Assert.True(McpAuthorization.IsChangeTool(tool), tool));
        Assert.Equal(McpAuthorizationItem.None, McpAuthorization.GlobalScopes(new McpOptions()));
        Assert.Equal(McpAuthorizationItem.ProductionRecordWrite,
            McpAuthorization.GlobalScopes(new McpOptions { AllowProductionRecordWrites = true }));
        Assert.Equal(McpAuthorizationItem.MasterDataWrite,
            McpAuthorization.GlobalScopes(new McpOptions { AllowMasterDataWrites = true }));
        Assert.Equal(McpAuthorizationItem.EngineeringPublish,
            McpAuthorization.GlobalScopes(new McpOptions { AllowEngineeringPublishes = true }));
        Assert.Equal(McpAuthorizationItem.FieldControl,
            McpAuthorization.GlobalScopes(new McpOptions { AllowControlWrites = true }));
        // 旧合并开关只覆盖三类非控制写，不包含现场控制。
        Assert.Equal(McpAuthorizationItem.ProductionRecordWrite | McpAuthorizationItem.MasterDataWrite
            | McpAuthorizationItem.EngineeringPublish,
            McpAuthorization.GlobalScopes(new McpOptions { AllowConfigurationWrites = true }));
        // REST 的 Write / All 不等于任何 MCP 写授权项。
        Assert.Equal(McpAuthorizationItem.None, McpAuthorization.FromExternalScopes(ExternalApiScope.All));
        Assert.Equal(McpAuthorizationItem.None, McpAuthorization.FromExternalScopes(ExternalApiScope.Write));
        Assert.Equal(McpAuthorizationItem.ProductionRecordWrite,
            McpAuthorization.FromExternalScopes(ExternalApiScope.McpProductionRecordWrite));
        Assert.Equal(McpAuthorizationItem.MasterDataWrite,
            McpAuthorization.FromExternalScopes(ExternalApiScope.McpMasterDataWrite));
        Assert.Equal(McpAuthorizationItem.EngineeringPublish,
            McpAuthorization.FromExternalScopes(ExternalApiScope.McpEngineeringPublish));
        Assert.Equal(McpAuthorizationItem.FieldControl,
            McpAuthorization.FromExternalScopes(ExternalApiScope.McpFieldControl));
        Assert.Equal(McpAuthorizationItem.All,
            McpAuthorization.FromExternalScopes(ExternalApiScope.McpProductionRecordWrite
                | ExternalApiScope.McpMasterDataWrite | ExternalApiScope.McpEngineeringPublish | ExternalApiScope.McpFieldControl));
    }

    [Fact]
    public async Task ProductionRecordOnlyKey_CannotListOrCallPublishAndControlTools()
    {
        var admin = await _site.ClientAsync("admin");
        var (_, name, secret, _) = await CreateKeyAsync(admin, "prod-only", "McpProductionRecordWrite");
        using var mcp = McpClient(secret);

        var tools = await ToolNamesAsync(mcp);
        Assert.Contains("confirm_downtime", tools);
        Assert.Contains("save_report_template", tools);
        Assert.Contains("generate_report", tools);
        Assert.Contains("search_tags", tools);
        foreach (var forbidden in new[]
                 {
                     "create_screen", "save_screen_draft", "publish_screen", "save_hmi_layout", "publish_hmi_layout",
                     "save_object_template", "publish_object_template",
                     "start_control_sequence", "abort_control_sequence", "write_tag_value", "write_tag_text",
                     "acknowledge_alarm", "apply_recipe", "set_device_control_mode", "reconnect_device",
                     "create_area", "update_tag", "delete_device", "create_alarm_rule"
                 })
            Assert.DoesNotContain(forbidden, tools);

        // 未出现在 tools/list 的写工具直接调用也必须被拦截，而不是只靠模型自觉。
        Assert.Equal("forbidden", ErrorCode(await McpApiTests.CallAsync(mcp, "publish_screen", new { screenId = 1 }, confirm: false)));
        Assert.Equal("forbidden", ErrorCode(await McpApiTests.CallAsync(mcp, "start_control_sequence", new { sequenceId = 1 }, confirm: false)));
        Assert.Equal("forbidden", ErrorCode(await McpApiTests.CallAsync(mcp, "write_tag_value", new { tagId = _site.TagA, value = 99 }, confirm: false)));
        var areaName = Unique("越权区域");
        Assert.Equal("forbidden", ErrorCode(await McpApiTests.CallAsync(mcp, "create_area", new { name = areaName }, confirm: false)));
        Assert.Equal(0, await CountAreasAsync(areaName));

        // 生产记录写授权本身可用：预览不落变更，确认后才生效，并绑定调用方与对象版本。
        var downtimeId = await SeedDowntimeAsync(confirmed: false);
        var args = new { downtimeId, note = "planned maintenance" };
        var preview = McpApiTests.Data(await McpApiTests.CallAsync(mcp, "confirm_downtime", args, confirm: false));
        Assert.True(preview.GetProperty("requiresConfirmation").GetBoolean());
        Assert.Equal("production-record-write", preview.GetProperty("authorization").GetString());
        Assert.Equal($"apikey:{name}#{(await KeyIdOfAsync(name))}", preview.GetProperty("caller").GetString());
        Assert.Equal("DowntimeEvent", preview.GetProperty("object").GetProperty("type").GetString());
        Assert.Equal(downtimeId.ToString(), preview.GetProperty("object").GetProperty("id").GetString());
        Assert.False(string.IsNullOrWhiteSpace(preview.GetProperty("object").GetProperty("version").GetString()));
        Assert.True(preview.GetProperty("issuedTs").GetInt64() > 0);
        Assert.True(preview.GetProperty("expiresTs").GetInt64() > preview.GetProperty("issuedTs").GetInt64());
        Assert.Equal(downtimeId, preview.GetProperty("impact").GetProperty("downtimeId").GetInt64());
        Assert.Equal(JsonValueKind.Array, preview.GetProperty("diff").ValueKind);
        Assert.Contains(preview.GetProperty("diff").EnumerateArray(),
            entry => entry.GetProperty("field").GetString() == "confirmed");
        Assert.Contains("\"confirmToken\"", preview.GetProperty("message").GetString());
        await using (var runtime = await Runtime.CreateDbContextAsync())
            Assert.False((await runtime.DowntimeEvents.AsNoTracking().SingleAsync(x => x.Id == downtimeId)).Confirmed);

        var token = preview.GetProperty("confirmToken").GetString()!;
        var confirmed = McpApiTests.Data(await McpApiTests.CallAsync(mcp, "confirm_downtime", WithConfirm(args, token), confirm: false));
        Assert.True(confirmed.GetProperty("success").GetBoolean());
        await using (var runtime = await Runtime.CreateDbContextAsync())
            Assert.True((await runtime.DowntimeEvents.AsNoTracking().SingleAsync(x => x.Id == downtimeId)).Confirmed);
    }

    private async Task<int> KeyIdOfAsync(string name)
    {
        await using var db = await Config.CreateDbContextAsync();
        return await db.ExternalApiKeys.AsNoTracking().Where(x => x.Name == name).Select(x => x.Id).SingleAsync();
    }

    [Fact]
    public async Task Confirmation_Is_Bound_To_Caller_Arguments_And_Repeated_Submission_Changes_Once()
    {
        var admin = await _site.ClientAsync("admin");
        var (_, _, secretA, _) = await CreateKeyAsync(admin, "master-a", "McpMasterDataWrite");
        var (_, _, secretB, _) = await CreateKeyAsync(admin, "master-b", "McpMasterDataWrite");
        using var callerA = McpClient(secretA, bearer: true);
        using var callerB = McpClient(secretB);

        var areaName = Unique("授权测试区");
        var requestId = Guid.NewGuid();
        var args = new { name = areaName, requestId };
        var preview = McpApiTests.Data(await McpApiTests.CallAsync(callerA, "create_area", args, confirm: false));
        Assert.Equal("master-data-write", preview.GetProperty("authorization").GetString());
        var token = preview.GetProperty("confirmToken").GetString()!;
        Assert.Equal(0, await CountAreasAsync(areaName));

        // 另一个调用方拿到令牌也不能确认（令牌绑定调用方）。
        Assert.Equal("preview_invalid",
            ErrorCode(await McpApiTests.CallAsync(callerB, "create_area", WithConfirm(args, token), confirm: false)));
        // 同一调用方换了参数也不能确认（令牌绑定参数指纹）。
        var changed = new { name = areaName + "-changed", requestId };
        Assert.Equal("preview_invalid",
            ErrorCode(await McpApiTests.CallAsync(callerA, "create_area", WithConfirm(changed, token), confirm: false)));
        Assert.Equal(0, await CountAreasAsync(areaName));
        Assert.Equal(0, await CountAreasAsync(areaName + "-changed"));
        // 伪造/未知令牌被拒绝。
        Assert.Equal("preview_invalid",
            ErrorCode(await McpApiTests.CallAsync(callerA, "create_area", WithConfirm(args, "not-a-real-token"), confirm: false)));

        // 首次确认执行一次；同一令牌重复确认返回首次结果，不重复创建。
        var first = McpApiTests.Data(await McpApiTests.CallAsync(callerA, "create_area", WithConfirm(args, token), confirm: false));
        Assert.True(first.GetProperty("success").GetBoolean());
        var areaId = first.GetProperty("areaId").GetInt32();
        var replay = McpApiTests.Data(await McpApiTests.CallAsync(callerA, "create_area", WithConfirm(args, token), confirm: false));
        Assert.Equal(areaId, replay.GetProperty("areaId").GetInt32());
        Assert.Equal(1, await CountAreasAsync(areaName));

        // 相同请求（相同 requestId）重新预览再确认：业务幂等仍只产生一次变更。
        var secondPreview = McpApiTests.Data(await McpApiTests.CallAsync(callerA, "create_area", args, confirm: false));
        var secondReplay = McpApiTests.Data(await McpApiTests.CallAsync(callerA, "create_area",
            WithConfirm(args, secondPreview.GetProperty("confirmToken").GetString()!), confirm: false));
        Assert.Equal(areaId, secondReplay.GetProperty("areaId").GetInt32());
        Assert.Equal(1, await CountAreasAsync(areaName));

        // 审计留痕：外部调用方、站内执行身份、业务编号、授权项与结果。
        var previewId = preview.GetProperty("previewId").GetString()!;
        await using var runtime = await Runtime.CreateDbContextAsync();
        var logs = await runtime.OperationLogs.AsNoTracking()
            .Where(x => x.TargetType == "McpTool" && x.Action == "MCP create_area")
            .OrderByDescending(x => x.Id).Take(20).ToListAsync();
        var executed = logs.First(x => x.Result == "成功" && x.CommandId == requestId.ToString());
        Assert.Equal("mcp:lan", executed.UserName);
        Assert.Null(executed.UserId);
        var (keyId, keyName, _, _) = await KeyOfAsync(secretA);
        Assert.Equal($"apikey:{keyName}#{keyId}", executed.Source);
        using (var details = JsonDocument.Parse(executed.Details!))
        {
            var root = details.RootElement;
            Assert.Equal($"apikey:{keyName}#{keyId}", root.GetProperty("externalCaller").GetString());
            Assert.Equal("api-key", root.GetProperty("callerKind").GetString());
            Assert.Equal(keyName, root.GetProperty("callerName").GetString());
            Assert.Equal(keyId, root.GetProperty("callerKeyId").GetInt32());
            Assert.Equal("mcp:lan", root.GetProperty("executionIdentity").GetString());
            Assert.Equal("master-data-write", root.GetProperty("authorization").GetString());
            Assert.Equal(requestId.ToString(), root.GetProperty("businessId").GetString());
            Assert.Equal("成功", root.GetProperty("result").GetString());
            Assert.Equal("create_area", root.GetProperty("tool").GetString());
        }
        var previewLog = logs.First(x => x.Result == "成功：预览" && x.CommandId == previewId);
        Assert.Equal($"apikey:{keyName}#{keyId}", previewLog.Source);
        Assert.Contains("\"previewId\":\"" + previewId + "\"", previewLog.Details);
    }

    private async Task<(int Id, string Name, string Secret, string[] Scopes)> KeyOfAsync(string secret)
    {
        var hash = Scada.Server.External.ExternalApiKeyService.Hash(secret);
        await using var db = await Config.CreateDbContextAsync();
        var key = await db.ExternalApiKeys.AsNoTracking().SingleAsync(x => x.KeyHash == hash);
        return (key.Id, key.Name, secret, Array.Empty<string>());
    }

    [Fact]
    public async Task RevokedOrDisabledKey_InvalidatesOldPreview_AndOldTokenStaysDeadAfterReEnable()
    {
        var admin = await _site.ClientAsync("admin");

        // 1) 吊销密钥：旧预览确认直接 403，业务没有发生。
        var (revokedId, _, revokedSecret, _) = await CreateKeyAsync(admin, "revoked", "McpMasterDataWrite");
        using var revokedClient = McpClient(revokedSecret);
        var revokedArea = Unique("吊销区");
        var revokedArgs = new { name = revokedArea };
        var revokedPreview = McpApiTests.Data(await McpApiTests.CallAsync(revokedClient, "create_area", revokedArgs, confirm: false));
        var revokedToken = revokedPreview.GetProperty("confirmToken").GetString()!;
        var revokeResponse = await admin.PostAsJsonAsync($"/api/external/keys/{revokedId}/revoke", new { });
        Assert.True(revokeResponse.IsSuccessStatusCode);
        using (var denied = await McpApiTests.SendAsync(revokedClient, "tools/call",
                   new { name = "create_area", arguments = WithConfirm(revokedArgs, revokedToken) }))
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal(0, await CountAreasAsync(revokedArea));

        // 2) 停用再启用：停用期间的确认请求 403 并作废旧预览；重新启用后旧令牌返回 preview_invalid。
        var (disabledId, _, disabledSecret, _) = await CreateKeyAsync(admin, "disabled", "McpMasterDataWrite");
        using var disabledClient = McpClient(disabledSecret);
        var disabledArea = Unique("停用区");
        var disabledArgs = new { name = disabledArea };
        var disabledPreview = McpApiTests.Data(await McpApiTests.CallAsync(disabledClient, "create_area", disabledArgs, confirm: false));
        var disabledToken = disabledPreview.GetProperty("confirmToken").GetString()!;
        Assert.True((await admin.PutAsJsonAsync($"/api/external/keys/{disabledId}/enabled", new { enabled = false })).IsSuccessStatusCode);
        using (var denied = await McpApiTests.SendAsync(disabledClient, "tools/call",
                   new { name = "create_area", arguments = WithConfirm(disabledArgs, disabledToken) }))
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.True((await admin.PutAsJsonAsync($"/api/external/keys/{disabledId}/enabled", new { enabled = true })).IsSuccessStatusCode);
        Assert.Equal("preview_invalid",
            ErrorCode(await McpApiTests.CallAsync(disabledClient, "create_area", WithConfirm(disabledArgs, disabledToken), confirm: false)));
        Assert.Equal(0, await CountAreasAsync(disabledArea));
    }

    [Fact]
    public async Task ObjectVersionChange_InvalidatesOldPreview()
    {
        var admin = await _site.ClientAsync("admin");
        var tagName = Unique("待删测点");
        var createdResponse = await admin.PostAsJsonAsync("/api/tags", _site.TagBody(_site.DeviceA, tagName));
        Assert.True(createdResponse.IsSuccessStatusCode, await createdResponse.Content.ReadAsStringAsync());
        using var createdJson = JsonDocument.Parse(await createdResponse.Content.ReadAsStringAsync());
        var tagId = createdJson.RootElement.GetProperty("id").GetInt32();

        var (_, _, secret, _) = await CreateKeyAsync(admin, "stale", "McpMasterDataWrite");
        using var mcp = McpClient(secret);
        var args = new { tagId };
        var preview = McpApiTests.Data(await McpApiTests.CallAsync(mcp, "delete_tag", args, confirm: false));
        Assert.Equal("Tag", preview.GetProperty("object").GetProperty("type").GetString());
        var oldVersion = preview.GetProperty("object").GetProperty("version").GetString();
        var token = preview.GetProperty("confirmToken").GetString()!;

        // 预览之后对象被别处修改：版本摘要变化，旧预览作废，删除不执行。
        await using (var db = await Config.CreateDbContextAsync())
        {
            var tag = await db.Tags.SingleAsync(x => x.Id == tagId);
            tag.CalculationRevision++;
            await db.SaveChangesAsync();
        }
        Assert.Equal("preview_stale",
            ErrorCode(await McpApiTests.CallAsync(mcp, "delete_tag", WithConfirm(args, token), confirm: false)));
        await using (var db = await Config.CreateDbContextAsync())
            Assert.True(await db.Tags.AsNoTracking().AnyAsync(x => x.Id == tagId));

        // 重新预览会得到新的对象版本，确认后可以正常删除。
        var fresh = McpApiTests.Data(await McpApiTests.CallAsync(mcp, "delete_tag", args, confirm: false));
        Assert.NotEqual(oldVersion, fresh.GetProperty("object").GetProperty("version").GetString());
        var deleted = McpApiTests.Data(await McpApiTests.CallAsync(mcp, "delete_tag",
            WithConfirm(args, fresh.GetProperty("confirmToken").GetString()!), confirm: false));
        Assert.True(deleted.GetProperty("success").GetBoolean());
        await using (var db = await Config.CreateDbContextAsync())
            Assert.False(await db.Tags.AsNoTracking().AnyAsync(x => x.Id == tagId));
    }
}

// 预览有效期单独一个站点：TTL=1 秒，验证过期令牌返回 preview_expired 且不执行变更。
public sealed class McpPreviewExpiryTests : IClassFixture<McpPreviewExpiryTests.Site>
{
    public sealed class Site : AuthorizationTests.Site
    {
        protected override void ConfigureSettings(IWebHostBuilder builder)
        {
            builder.UseSetting("Mcp:RequestsPerMinute", "1000");
            builder.UseSetting("Mcp:AllowedCidrs:0", "*");
            builder.UseSetting("Mcp:PreviewTtlSeconds", "1");
            builder.UseSetting("Scada:AggregationEnabled", "false");
        }
    }

    private readonly Site _site;
    public McpPreviewExpiryTests(Site site) => _site = site;

    [Fact]
    public async Task ExpiredPreview_CannotBeConfirmed()
    {
        var admin = await _site.ClientAsync("admin");
        var name = "expiry-" + Guid.NewGuid().ToString("N")[..8];
        var create = await admin.PostAsJsonAsync("/api/external/keys", new { name, scopes = new[] { "McpMasterDataWrite" } });
        Assert.True(create.IsSuccessStatusCode, await create.Content.ReadAsStringAsync());
        using var created = JsonDocument.Parse(await create.Content.ReadAsStringAsync());
        var secret = created.RootElement.GetProperty("secret").GetString()!;
        using var mcp = _site.Server.CreateClient();
        mcp.DefaultRequestHeaders.Add("X-Api-Key", secret);

        var areaName = "expiry-area-" + Guid.NewGuid().ToString("N")[..8];
        var args = new { name = areaName };
        var preview = McpApiTests.Data(await McpApiTests.CallAsync(mcp, "create_area", args, confirm: false));
        var token = preview.GetProperty("confirmToken").GetString()!;
        Assert.True(preview.GetProperty("expiresTs").GetInt64() > preview.GetProperty("issuedTs").GetInt64());
        await Task.Delay(1300);
        var expired = await McpApiTests.CallAsync(mcp, "create_area",
            new JsonObject { ["name"] = areaName, ["confirmToken"] = token }, confirm: false);
        Assert.True(expired.GetProperty("isError").GetBoolean(), expired.ToString());
        Assert.Equal("preview_expired", expired.GetProperty("structuredContent").GetProperty("error").GetProperty("code").GetString());
        await using var db = await _site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>().CreateDbContextAsync();
        Assert.False(await db.Areas.AsNoTracking().AnyAsync(x => x.Name == areaName));
    }
}