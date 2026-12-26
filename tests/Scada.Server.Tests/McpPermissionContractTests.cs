using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using ModelContextProtocol.Server;
using Scada.Core.Entities;
using Scada.Server.Mcp;

namespace Scada.Server.Tests;

/// <summary>
/// P1-23 MCP 权限契约：四项写授权与真实工具注解一一对应，
/// 任意单项授权只能看到并调用该类别工具，REST Write/All 不得隐式升级为 MCP 写权限。
/// </summary>
public sealed class McpPermissionContractTests : IClassFixture<McpAuthorizationTests.Site>
{
    private readonly McpAuthorizationTests.Site _site;
    public McpPermissionContractTests(McpAuthorizationTests.Site site) => _site = site;

    private static readonly McpAuthorizationItem[] Categories =
    [
        McpAuthorizationItem.ProductionRecordWrite,
        McpAuthorizationItem.MasterDataWrite,
        McpAuthorizationItem.EngineeringPublish,
        McpAuthorizationItem.FieldControl
    ];

    [Fact]
    public void EveryNonReadOnlyToolHasExactlyOneExplicitAuthorizationCategory()
    {
        var declaredWrites = typeof(McpEndpoints).Assembly.GetTypes()
            .Where(type => type.GetCustomAttribute<McpServerToolTypeAttribute>() is not null)
            .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.Instance))
            .Select(method => (Method: method, Attribute: method.GetCustomAttribute<McpServerToolAttribute>()))
            .Where(item => item.Attribute is { Name: not null, ReadOnly: false })
            .Select(item => item.Attribute!.Name!)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(
            McpAuthorization.ChangeTools.Keys.OrderBy(name => name, StringComparer.Ordinal).ToArray(),
            declaredWrites);
        Assert.Equal(
            McpApiTests.WriteTools.OrderBy(name => name, StringComparer.Ordinal).ToArray(),
            declaredWrites);
        Assert.Equal(35, declaredWrites.Length);
        Assert.Equal(4, McpAuthorization.ChangeTools.Values.Distinct().Count());

        foreach (var (tool, item) in McpAuthorization.ChangeTools)
        {
            Assert.True(Categories.Contains(item), $"{tool} 的授权项不是四项独立授权之一：{item}");
            Assert.NotEqual(McpAuthorizationItem.None, item);
            Assert.NotEqual(McpAuthorizationItem.All, item);
            Assert.Equal(0, ((int)item) & (((int)item) - 1));
            Assert.Equal(item, McpAuthorization.RequiredFor(tool));
            Assert.True(McpAuthorization.IsChangeTool(tool));
            Assert.Equal(McpAuthorization.Describe(item), McpAuthorization.Describe(item & item));
        }
        Assert.Equal(McpAuthorizationItem.None, McpAuthorization.RequiredFor("unknown_tool"));
        Assert.False(McpAuthorization.IsChangeTool("unknown_tool"));
        Assert.False(McpAuthorization.IsChangeTool("search_tags"));
        Assert.Equal("none", McpAuthorization.Describe(McpAuthorizationItem.None));
    }

    [Fact]
    public void RestScopesAndGlobalSwitchesMapThroughAnExhaustiveTruthTable()
    {
        // REST 的 Write/All/读权限绝不隐含任何 MCP 写授权项。
        foreach (var rest in new[]
                 {
                     ExternalApiScope.None, ExternalApiScope.ReadTags, ExternalApiScope.ReadHistory,
                     ExternalApiScope.ReadAlarms, ExternalApiScope.Write, ExternalApiScope.All
                 })
            Assert.Equal(McpAuthorizationItem.None, McpAuthorization.FromExternalScopes(rest));

        for (var mask = 0; mask < 16; mask++)
        {
            var scopes = ExternalApiScope.All;
            var expected = McpAuthorizationItem.None;
            if ((mask & 1) != 0)
            {
                scopes |= ExternalApiScope.McpProductionRecordWrite;
                expected |= McpAuthorizationItem.ProductionRecordWrite;
            }
            if ((mask & 2) != 0)
            {
                scopes |= ExternalApiScope.McpMasterDataWrite;
                expected |= McpAuthorizationItem.MasterDataWrite;
            }
            if ((mask & 4) != 0)
            {
                scopes |= ExternalApiScope.McpEngineeringPublish;
                expected |= McpAuthorizationItem.EngineeringPublish;
            }
            if ((mask & 8) != 0)
            {
                scopes |= ExternalApiScope.McpFieldControl;
                expected |= McpAuthorizationItem.FieldControl;
            }
            Assert.Equal(expected, McpAuthorization.FromExternalScopes(scopes));
            Assert.Equal(expected, McpAuthorization.FromExternalScopes(scopes & ~ExternalApiScope.All));
        }

        for (var mask = 0; mask < 32; mask++)
        {
            var options = new McpOptions
            {
                AllowProductionRecordWrites = (mask & 1) != 0,
                AllowMasterDataWrites = (mask & 2) != 0,
                AllowEngineeringPublishes = (mask & 4) != 0,
                AllowControlWrites = (mask & 8) != 0,
                AllowConfigurationWrites = (mask & 16) != 0
            };
            var expected = McpAuthorizationItem.None;
            if (options.AllowConfigurationWrites || options.AllowProductionRecordWrites)
                expected |= McpAuthorizationItem.ProductionRecordWrite;
            if (options.AllowConfigurationWrites || options.AllowMasterDataWrites)
                expected |= McpAuthorizationItem.MasterDataWrite;
            if (options.AllowConfigurationWrites || options.AllowEngineeringPublishes)
                expected |= McpAuthorizationItem.EngineeringPublish;
            if (options.AllowControlWrites)
                expected |= McpAuthorizationItem.FieldControl;
            Assert.Equal(expected, McpAuthorization.GlobalScopes(options));
        }
    }

    [Theory]
    [InlineData("McpProductionRecordWrite", McpAuthorizationItem.ProductionRecordWrite)]
    [InlineData("McpMasterDataWrite", McpAuthorizationItem.MasterDataWrite)]
    [InlineData("McpEngineeringPublish", McpAuthorizationItem.EngineeringPublish)]
    [InlineData("McpFieldControl", McpAuthorizationItem.FieldControl)]
    public async Task SingleAuthorizationKeyListsExactlyOneCategoryAndCannotCallAnother(
        string scopeName, McpAuthorizationItem category)
    {
        var admin = await _site.ClientAsync("admin");
        var name = "perm-" + Guid.NewGuid().ToString("N")[..8];
        using var createdResponse = await admin.PostAsJsonAsync("/api/external/keys", new
        {
            name, scopes = new[] { scopeName }, areaIds = (int[]?)null, rateLimitPerMinute = 1000
        });
        Assert.True(createdResponse.IsSuccessStatusCode, await createdResponse.Content.ReadAsStringAsync());
        using var created = JsonDocument.Parse(await createdResponse.Content.ReadAsStringAsync());
        var keyId = created.RootElement.GetProperty("key").GetProperty("id").GetInt32();
        var secret = created.RootElement.GetProperty("secret").GetString()!;
        using var mcp = _site.Server.CreateClient();
        mcp.DefaultRequestHeaders.Add("X-Api-Key", secret);
        try
        {
            var list = await McpApiTests.RpcAsync(mcp, "tools/list");
            var actual = list.GetProperty("tools").EnumerateArray()
                .Select(tool => tool.GetProperty("name").GetString()!)
                .OrderBy(tool => tool, StringComparer.Ordinal)
                .ToArray();
            var expected = McpApiTests.ExpectedTools
                .Where(tool => !McpAuthorization.IsChangeTool(tool) || McpAuthorization.RequiredFor(tool) == category)
                .OrderBy(tool => tool, StringComparer.Ordinal)
                .ToArray();
            Assert.Equal(expected, actual);

            var forbiddenTool = McpAuthorization.ChangeTools
                .First(pair => pair.Value != category).Key;
            var denied = await McpApiTests.CallAsync(mcp, forbiddenTool, new { }, confirm: false);
            Assert.True(denied.GetProperty("isError").GetBoolean(), denied.ToString());
            Assert.Equal("forbidden",
                denied.GetProperty("structuredContent").GetProperty("error").GetProperty("code").GetString());
        }
        finally
        {
            await admin.PostAsJsonAsync($"/api/external/keys/{keyId}/revoke", new { });
        }
    }
}
