using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Data;
using Scada.Server.Auth;
using Scada.Server.Mcp;

namespace Scada.Server.Tests;

/// <summary>
/// P1-15 MCP 安全回归：路由、鉴权、作用域、区域边界、预览令牌、并发、超大输入、
/// 恶意参数、审计失败、控制失败与网关转发权限形成可重复的自动化门禁。
/// </summary>
public sealed class McpSecurityRegressionTests : IClassFixture<McpSecurityRegressionTests.Site>
{
    public sealed class Site : AuthorizationTests.Site
    {
        protected override void ConfigureSettings(IWebHostBuilder builder)
        {
            builder.UseSetting("Mcp:RequestsPerMinute", "2000");
            builder.UseSetting("Mcp:AllowedCidrs:0", "*");
            builder.UseSetting("Mcp:AllowControlWrites", "true");
            builder.UseSetting("Mcp:ControlUser", "admin");
            builder.UseSetting("Mcp:AllowProductionRecordWrites", "true");
            builder.UseSetting("Mcp:AllowMasterDataWrites", "true");
            builder.UseSetting("Mcp:AllowEngineeringPublishes", "true");
            builder.UseSetting("Scada:AggregationEnabled", "false");
        }
    }

    private readonly Site _site;
    public McpSecurityRegressionTests(Site site) => _site = site;

    private IDbContextFactory<ConfigDbContext> Config => _site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
    private IDbContextFactory<RuntimeDbContext> Runtime => _site.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();

    private static string Unique(string prefix) => prefix + "-" + Guid.NewGuid().ToString("N")[..8];

    private async Task<(int Id, string Name, string Secret)> CreateKeyAsync(HttpClient admin, string prefix,
        int[]? areaIds, params string[] scopes)
    {
        var name = Unique(prefix);
        var response = await admin.PostAsJsonAsync("/api/external/keys", new
        {
            name, scopes, areaIds, rateLimitPerMinute = 1000
        });
        Assert.True(response.IsSuccessStatusCode, response.StatusCode + ": " + await response.Content.ReadAsStringAsync());
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var id = json.RootElement.GetProperty("key").GetProperty("id").GetInt32();
        return (id, name, json.RootElement.GetProperty("secret").GetString()!);
    }

    private HttpClient McpClient(string? secret = null)
    {
        var client = _site.Server.CreateClient();
        if (secret is not null) client.DefaultRequestHeaders.Add("X-Api-Key", secret);
        return client;
    }

    private static string ErrorCode(JsonElement result)
    {
        Assert.True(result.TryGetProperty("isError", out var isError) && isError.GetBoolean(), result.ToString());
        return result.GetProperty("structuredContent").GetProperty("error").GetProperty("code").GetString()!;
    }

    private static JsonObject WithConfirm(object args, string token)
    {
        var node = JsonSerializer.SerializeToNode(args, McpEndpoints.Json) as JsonObject ?? new JsonObject();
        node["confirmToken"] = token;
        return node;
    }

    private async Task<int> CountAreasAsync(string name)
    {
        await using var db = await Config.CreateDbContextAsync();
        return await db.Areas.AsNoTracking().CountAsync(x => x.Name == name);
    }

    [Fact]
    public async Task Unauthenticated_InvalidKey_And_ExpiredJwt_AreRejected()
    {
        using var anonymous = _site.Server.CreateClient();
        using (var response = await anonymous.GetAsync("/api/v1/health"))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal("v1", response.Headers.GetValues("X-Api-Version").Single());
            Assert.False(string.IsNullOrWhiteSpace(response.Headers.GetValues("X-Trace-Id").Single()));
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/tags")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/exports/HJ-unknown")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/external/keys")).StatusCode);

        using var badRest = _site.Server.CreateClient();
        badRest.DefaultRequestHeaders.Add("X-Api-Key", "scada_" + new string('0', 48));
        Assert.Equal(HttpStatusCode.Unauthorized, (await badRest.GetAsync("/api/v1/health")).StatusCode);

        using var badMcp = McpClient("scada_" + new string('f', 48));
        using (var response = await McpApiTests.SendAsync(badMcp, "tools/list"))
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);

        // 过期 JWT：即使签名、issuer、audience 正确，也不能访问外部 REST。
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes("authorization-tests-signing-key-0123456789abcdef"));
        var token = new JwtSecurityToken(
            issuer: "ScadaServer", audience: "ScadaWeb",
            claims: [new Claim(ClaimTypes.NameIdentifier, "1"), new Claim(ClaimTypes.Name, "admin")],
            notBefore: DateTime.UtcNow.AddHours(-2),
            expires: DateTime.UtcNow.AddMinutes(-10),
            signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256));
        using var expired = _site.Server.CreateClient();
        expired.DefaultRequestHeaders.Authorization = new("Bearer", new JwtSecurityTokenHandler().WriteToken(token));
        Assert.Equal(HttpStatusCode.Unauthorized, (await expired.GetAsync("/api/v1/health")).StatusCode);
    }

    [Fact]
    public async Task WrongScope_IsForbidden_ForRestAndMcp_AndHiddenFromToolsList()
    {
        var admin = await _site.ClientAsync("admin");
        var (_, _, readOnly) = await CreateKeyAsync(admin, "scope", [_site.AreaA], "ReadTags");
        using var rest = _site.Server.CreateClient();
        rest.DefaultRequestHeaders.Add("X-Api-Key", readOnly);
        Assert.Equal(HttpStatusCode.OK, (await rest.GetAsync("/api/v1/health")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await rest.GetAsync("/api/v1/history?tagIds=" + _site.TagA)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await rest.GetAsync("/api/v1/alarms?activeOnly=true")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await rest.PostAsJsonAsync("/api/v1/commands",
            new { tagId = _site.TagA, value = 1, confirmed = true, requestId = Guid.NewGuid() })).StatusCode);

        using var mcp = McpClient(readOnly);
        var tools = (await McpApiTests.RpcAsync(mcp, "tools/list")).GetProperty("tools")
            .EnumerateArray().Select(x => x.GetProperty("name").GetString()).ToHashSet();
        Assert.Contains("search_tags", tools);
        Assert.DoesNotContain("write_tag_value", tools);
        Assert.DoesNotContain("delete_tag", tools);
        Assert.Equal("forbidden", ErrorCode(await McpApiTests.CallAsync(mcp, "write_tag_value",
            new { tagId = _site.TagA, value = 1 }, confirm: false)));
    }

    [Fact]
    public async Task AreaRestrictedKey_IsConfinedAcrossMcpReadsResourcesAndWrites()
    {
        var admin = await _site.ClientAsync("admin");
        var (_, _, scoped) = await CreateKeyAsync(admin, "area-a", [_site.AreaA],
            "ReadTags", "ReadHistory", "ReadAlarms", "McpMasterDataWrite", "McpFieldControl", "McpProductionRecordWrite");
        var cache = _site.Services.GetRequiredService<IRealtimeCache>();
        cache.Set(new TagValue(_site.TagA, 11, TagQuality.Good, ScadaTime.NowMs()));
        cache.Set(new TagValue(_site.TagB, 22, TagQuality.Good, ScadaTime.NowMs()));

        using var mcp = McpClient(scoped);
        var tags = McpApiTests.Data(await McpApiTests.CallAsync(mcp, "search_tags", new { limit = 100 }, confirm: false));
        var ids = tags.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("id").GetInt32()).ToHashSet();
        Assert.Contains(_site.TagA, ids);
        Assert.DoesNotContain(_site.TagB, ids);
        Assert.All(tags.GetProperty("items").EnumerateArray(),
            item => Assert.Equal(_site.AreaA, item.GetProperty("areaId").GetInt32()));

        Assert.Equal("forbidden", ErrorCode(await McpApiTests.CallAsync(mcp, "get_realtime",
            new { tagIds = new[] { _site.TagB } }, confirm: false)));
        var now = ScadaTime.NowMs();
        Assert.Equal("forbidden", ErrorCode(await McpApiTests.CallAsync(mcp, "query_history",
            new { tagIds = new[] { _site.TagB }, from = now - 60_000, to = now }, confirm: false)));
        var alarms = McpApiTests.Data(await McpApiTests.CallAsync(mcp, "query_alarms",
            new { activeOnly = true, limit = 100 }, confirm: false));
        Assert.DoesNotContain(alarms.GetProperty("items").EnumerateArray(),
            item => item.GetProperty("id").GetInt32() == _site.AlarmB);

        var areas = McpApiTests.Data(await McpApiTests.CallAsync(mcp, "list_areas", new { }, confirm: false));
        var areaIds = areas.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("id").GetInt32()).ToHashSet();
        Assert.Contains(_site.AreaA, areaIds);
        Assert.DoesNotContain(_site.AreaB, areaIds);

        // 跨区域写入在预览阶段即被拒绝，确认阶段同样会重新校验。
        Assert.Equal("forbidden", ErrorCode(await McpApiTests.CallAsync(mcp, "delete_tag",
            new { tagId = _site.TagB }, confirm: false)));
        Assert.Equal("forbidden", ErrorCode(await McpApiTests.CallAsync(mcp, "write_tag_value",
            new { tagId = _site.TagB, value = 3 }, confirm: false)));
        Assert.Equal("forbidden", ErrorCode(await McpApiTests.CallAsync(mcp, "create_device",
            new { name = Unique("越权设备"), areaId = _site.AreaB }, confirm: false)));
        await using (var db = await Config.CreateDbContextAsync())
            Assert.False(await db.Devices.AsNoTracking().AnyAsync(x => x.AreaId == _site.AreaB && x.Name.StartsWith("越权设备")));

        // 资源读取同样受区域约束。
        using var resourceResponse = await McpApiTests.SendAsync(mcp, "resources/read", new { uri = $"scada://tags/{_site.TagB}" });
        var resourceBody = await resourceResponse.Content.ReadAsStringAsync();
        Assert.DoesNotContain("B温度", resourceBody);

        // 对照：全厂密钥可以看到区域 B，证明上述限制来自区域边界而不是数据不存在。
        var (_, _, global) = await CreateKeyAsync(admin, "global", null, "ReadTags");
        using var globalMcp = McpClient(global);
        var allTags = McpApiTests.Data(await McpApiTests.CallAsync(globalMcp, "search_tags", new { limit = 100 }, confirm: false));
        Assert.Contains(allTags.GetProperty("items").EnumerateArray(), x => x.GetProperty("id").GetInt32() == _site.TagB);
    }

    [Fact]
    public async Task Confirmation_RejectsChangedArguments_ExpiredOrStaleTarget_AndReplaysOnlyOnce()
    {
        var admin = await _site.ClientAsync("admin");
        var (_, _, secret) = await CreateKeyAsync(admin, "confirm", null, "McpMasterDataWrite");
        using var mcp = McpClient(secret);

        var originalName = Unique("幂等区域");
        var args = new { name = originalName, requestId = Guid.NewGuid() };
        var preview = McpApiTests.Data(await McpApiTests.CallAsync(mcp, "create_area", args, confirm: false));
        var token = preview.GetProperty("confirmToken").GetString()!;

        // 修改参数后重放同一确认令牌：preview_invalid，不落库。
        var changedName = originalName + "-changed";
        Assert.Equal("preview_invalid", ErrorCode(await McpApiTests.CallAsync(mcp, "create_area",
            WithConfirm(new { name = changedName, requestId = args.requestId }, token), confirm: false)));
        Assert.Equal(0, await CountAreasAsync(originalName));
        Assert.Equal(0, await CountAreasAsync(changedName));

        // 同一令牌并发确认：只创建一次；并发中的请求返回可重试错误或首次结果。
        var tasks = Enumerable.Range(0, 8).Select(_ => McpApiTests.CallAsync(mcp, "create_area",
            WithConfirm(args, token), confirm: false)).ToArray();
        var results = await Task.WhenAll(tasks);
        var dataResults = results.Where(r => !(r.TryGetProperty("isError", out var e) && e.GetBoolean()))
            .Select(McpApiTests.Data).ToArray();
        Assert.NotEmpty(dataResults);
        Assert.All(dataResults, x => Assert.Equal(dataResults[0].GetProperty("areaId").GetInt32(), x.GetProperty("areaId").GetInt32()));
        foreach (var error in results.Where(r => r.TryGetProperty("isError", out var e) && e.GetBoolean()))
            Assert.Equal(McpErrorCodes.IdempotencyInProgress, error.GetProperty("structuredContent").GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(1, await CountAreasAsync(originalName));
        var areaId = dataResults[0].GetProperty("areaId").GetInt32();

        // 成功后的重复确认直接返回首次结果。
        var replay = McpApiTests.Data(await McpApiTests.CallAsync(mcp, "create_area", WithConfirm(args, token), confirm: false));
        Assert.Equal(areaId, replay.GetProperty("areaId").GetInt32());
        Assert.Equal(1, await CountAreasAsync(originalName));

        // 修改目标对象后旧预览失效：preview_stale，删除不执行。
        var tagName = Unique("陈旧测点");
        using var createTag = await admin.PostAsJsonAsync("/api/tags", _site.TagBody(_site.DeviceA, tagName));
        Assert.True(createTag.IsSuccessStatusCode, await createTag.Content.ReadAsStringAsync());
        using var createdTag = JsonDocument.Parse(await createTag.Content.ReadAsStringAsync());
        var tagId = createdTag.RootElement.GetProperty("id").GetInt32();
        var deleteArgs = new { tagId };
        var deletePreview = McpApiTests.Data(await McpApiTests.CallAsync(mcp, "delete_tag", deleteArgs, confirm: false));
        var deleteToken = deletePreview.GetProperty("confirmToken").GetString()!;
        await using (var db = await Config.CreateDbContextAsync())
        {
            var tag = await db.Tags.SingleAsync(x => x.Id == tagId);
            tag.CalculationRevision++;
            await db.SaveChangesAsync();
        }
        Assert.Equal("preview_stale", ErrorCode(await McpApiTests.CallAsync(mcp, "delete_tag",
            WithConfirm(deleteArgs, deleteToken), confirm: false)));
        await using (var db = await Config.CreateDbContextAsync())
            Assert.True(await db.Tags.AsNoTracking().AnyAsync(x => x.Id == tagId));
    }

    [Fact]
    public async Task MaliciousArguments_ReturnStableErrors_AndOversizedMcpBodyIsRejected()
    {
        using var mcp = McpClient();
        var sql = McpApiTests.Data(await McpApiTests.CallAsync(mcp, "search_tags",
            new { keyword = "' OR 1=1; DROP TABLE Tags; --", limit = 10 }, confirm: false));
        Assert.Empty(sql.GetProperty("items").EnumerateArray());
        Assert.Equal("invalid_argument", ErrorCode(await McpApiTests.CallAsync(mcp, "get_realtime",
            new { tagIds = new[] { -1, 0 } }, confirm: false)));
        Assert.Equal("invalid_argument", ErrorCode(await McpApiTests.CallAsync(mcp, "search_tags",
            new { keyword = "<script>alert(1)</script>", afterId = -1 }, confirm: false)));
        var now = ScadaTime.NowMs();
        Assert.Equal("invalid_argument", ErrorCode(await McpApiTests.CallAsync(mcp, "query_history",
            new { tagIds = new[] { _site.TagA }, from = now - 40L * 86_400_000, to = now }, confirm: false)));

        var oversized = new
        {
            name = "search_tags",
            arguments = new { keyword = new string('x', 70_000) }
        };
        using var response = await McpApiTests.SendAsync(mcp, "tools/call", oversized);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Fact]
    public async Task ControlWriteFailure_IsStructured_AndAuditedWithoutFieldChange()
    {
        var admin = await _site.ClientAsync("admin");
        using var create = await admin.PostAsJsonAsync("/api/tags", _site.TagBody(_site.DeviceA, Unique("不可写控制")));
        Assert.True(create.IsSuccessStatusCode, await create.Content.ReadAsStringAsync());
        using var created = JsonDocument.Parse(await create.Content.ReadAsStringAsync());
        var tagId = created.RootElement.GetProperty("id").GetInt32();
        await using (var db = await Config.CreateDbContextAsync())
        {
            var tag = await db.Tags.SingleAsync(x => x.Id == tagId);
            tag.Writable = false;
            await db.SaveChangesAsync();
        }

        var (_, _, secret) = await CreateKeyAsync(admin, "control-fail", [_site.AreaA], "McpFieldControl");
        using var mcp = McpClient(secret);
        var result = McpApiTests.Data(await McpApiTests.CallAsync(mcp, "write_tag_value",
            new { tagId, value = 42.0 }, confirm: true));
        Assert.False(result.GetProperty("success").GetBoolean(), result.ToString());
        Assert.False(string.IsNullOrWhiteSpace(result.GetProperty("message").GetString()));

        await using var runtime = await Runtime.CreateDbContextAsync();
        var log = await runtime.OperationLogs.AsNoTracking()
            .Where(x => x.TargetType == "McpTool" && x.Action == "MCP write_tag_value")
            .OrderByDescending(x => x.Id).FirstAsync();
        Assert.Equal("失败：操作未成功", log.Result);
        using var details = JsonDocument.Parse(log.Details!);
        Assert.False(details.RootElement.GetProperty("fieldChanged").GetBoolean());
        Assert.Equal("write_tag_value", details.RootElement.GetProperty("tool").GetString());
    }

    [Fact]
    public async Task AuditStoreFailure_DoesNotChangeMcpOrRestResponse_AndIsCounted()
    {
        var admin = await _site.ClientAsync("admin");
        var (_, _, secret) = await CreateKeyAsync(admin, "audit-fail", [_site.AreaA], "ReadTags");
        var factory = Runtime;
        await using (var db = await factory.CreateDbContextAsync())
            await db.Database.ExecuteSqlRawAsync(
                "CREATE TRIGGER IF NOT EXISTS fail_operation_log BEFORE INSERT ON OperationLog " +
                "BEGIN SELECT RAISE(ABORT, 'audit store unavailable'); END;");
        var auditFailuresBefore = AuditFailures.Count;
        var writer = _site.Services.GetRequiredService<McpAuditWriter>();
        var writerFailuresBefore = writer.Failed;
        try
        {
            using var mcp = McpClient(secret);
            var traceId = "trace-mcp-audit-fail-" + Guid.NewGuid().ToString("N")[..8];
            mcp.DefaultRequestHeaders.Add("X-Trace-Id", traceId);
            var data = McpApiTests.Data(await McpApiTests.CallAsync(mcp, "search_tags", new { limit = 1 }, confirm: false));
            Assert.Contains(data.GetProperty("items").EnumerateArray(), x => x.GetProperty("id").GetInt32() == _site.TagA);
            Assert.True(writer.Failed > writerFailuresBefore);

            using var rest = _site.Server.CreateClient();
            rest.DefaultRequestHeaders.Add("X-Api-Key", secret);
            using var health = await rest.GetAsync("/api/v1/health");
            Assert.Equal(HttpStatusCode.OK, health.StatusCode);
            await using var runtime = await factory.CreateDbContextAsync();
            Assert.False(await runtime.OperationLogs.AsNoTracking().AnyAsync(x => x.CorrelationId == traceId));
        }
        finally
        {
            await using var db = await factory.CreateDbContextAsync();
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER IF EXISTS fail_operation_log;");
        }
        Assert.True(AuditFailures.Count > auditFailuresBefore);
    }
}

// 过期确认令牌单独一站点：TTL=1 秒，验证过期后返回 preview_expired 且不落变更。
public sealed class McpSecurityPreviewExpiryTests : IClassFixture<McpSecurityPreviewExpiryTests.Site>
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
    public McpSecurityPreviewExpiryTests(Site site) => _site = site;

    [Fact]
    public async Task ExpiredConfirmationToken_IsRejected_AndTargetIsUnchanged()
    {
        var admin = await _site.ClientAsync("admin");
        var name = "expiry-" + Guid.NewGuid().ToString("N")[..8];
        var created = await admin.PostAsJsonAsync("/api/external/keys", new { name, scopes = new[] { "McpMasterDataWrite" } });
        Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync());
        using var json = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        using var mcp = _site.Server.CreateClient();
        mcp.DefaultRequestHeaders.Add("X-Api-Key", json.RootElement.GetProperty("secret").GetString()!);
        var areaName = "expired-area-" + Guid.NewGuid().ToString("N")[..8];
        var preview = McpApiTests.Data(await McpApiTests.CallAsync(mcp, "create_area", new { name = areaName }, confirm: false));
        var token = preview.GetProperty("confirmToken").GetString()!;
        await Task.Delay(1300);
        var expired = await McpApiTests.CallAsync(mcp, "create_area",
            new JsonObject { ["name"] = areaName, ["confirmToken"] = token }, confirm: false);
        Assert.True(expired.GetProperty("isError").GetBoolean(), expired.ToString());
        Assert.Equal("preview_expired", expired.GetProperty("structuredContent").GetProperty("error").GetProperty("code").GetString());
        await using var db = await _site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>().CreateDbContextAsync();
        Assert.False(await db.Areas.AsNoTracking().AnyAsync(x => x.Name == areaName));
    }
}
