using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Server;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Data;
using Scada.Server.Mcp;

namespace Scada.Server.Tests;

/// <summary>
/// AI / MCP 四类调用治理：只读 / 分析 / 配置 / 控制的分级不变量、站点边界、
/// 九项审计字段、TraceId 回放，以及 AI 生成内容不得绕过控制审批。
/// </summary>
public sealed class McpTierGovernanceTests : IClassFixture<McpApiTests.Site>
{
    private readonly McpApiTests.Site _site;
    public McpTierGovernanceTests(McpApiTests.Site site) => _site = site;

    private IDbContextFactory<RuntimeDbContext> Runtime =>
        _site.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();

    private static string Unique(string prefix) => prefix + "-" + Guid.NewGuid().ToString("N")[..8];

    [Fact]
    public void All_Registered_Tools_Are_Classified_Into_Four_Tiers_With_Consistent_Invariants()
    {
        var declared = typeof(McpEndpoints).Assembly.GetTypes()
            .Where(t => t.GetCustomAttribute<McpServerToolTypeAttribute>() is not null)
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance))
            .Select(m => (Method: m, Attr: m.GetCustomAttribute<McpServerToolAttribute>()))
            .Where(x => x.Attr is not null && !string.IsNullOrEmpty(x.Attr.Name))
            .ToDictionary(x => x.Attr!.Name!, x => x.Method, StringComparer.Ordinal);

        Assert.Equal(McpApiTests.ExpectedTools.Length, declared.Count);
        Assert.Empty(McpApiTests.ExpectedTools.Except(McpToolTiers.Tiers.Keys));
        Assert.Empty(McpToolTiers.Tiers.Keys.Except(McpApiTests.ExpectedTools));
        Assert.Equal(McpApiTests.ExpectedTools.Length,
            McpToolTiers.ReadOnlyTools.Count + McpToolTiers.AnalysisTools.Count
            + McpToolTiers.ConfigurationTools.Count + McpToolTiers.ControlTools.Count);

        foreach (var (name, method) in declared)
        {
            var attr = method.GetCustomAttribute<McpServerToolAttribute>()!;
            var tier = McpToolTiers.TierOf(name);
            var required = McpAuthorization.RequiredFor(name);
            switch (tier)
            {
                case McpTier.ReadOnly:
                case McpTier.Analysis:
                    Assert.True(attr.ReadOnly, $"{name} must be annotated ReadOnly for tier {tier}");
                    Assert.Equal(McpAuthorizationItem.None, required);
                    break;
                case McpTier.Configuration:
                    Assert.False(attr.ReadOnly, $"{name} must not be annotated ReadOnly for tier {tier}");
                    Assert.True(required is McpAuthorizationItem.ProductionRecordWrite
                        or McpAuthorizationItem.MasterDataWrite or McpAuthorizationItem.EngineeringPublish, name);
                    break;
                case McpTier.Control:
                    Assert.False(attr.ReadOnly, $"{name} must not be annotated ReadOnly for tier {tier}");
                    Assert.Equal(McpAuthorizationItem.FieldControl, required);
                    break;
                default:
                    Assert.Fail($"unexpected tier for {name}");
                    break;
            }
            // 不变量守卫必须接受所有合法工具，且拒绝任何越级授权组合。
            McpToolTiers.ValidateInvocation(name, required, required);
        }
    }

    [Theory]
    // 只读 / 分析工具即使面对持有全部授权的调用方，也不能进入写接口。
    [InlineData("search_tags", McpAuthorizationItem.MasterDataWrite)]
    [InlineData("analyze_alarms", McpAuthorizationItem.ProductionRecordWrite)]
    [InlineData("ask_fault_diagnosis", McpAuthorizationItem.FieldControl)]
    [InlineData("query_audit_log", McpAuthorizationItem.MasterDataWrite)]
    // 配置工具不得越级调用现场控制；控制工具不得降格使用配置授权。
    [InlineData("create_area", McpAuthorizationItem.FieldControl)]
    [InlineData("write_tag_value", McpAuthorizationItem.MasterDataWrite)]
    public void Tier_Guard_Rejects_Write_Api_Calls_From_Lower_Tiers(string tool, McpAuthorizationItem attemptedRequired)
    {
        var ex = Assert.Throws<McpToolException>(() =>
            McpToolTiers.ValidateInvocation(tool, attemptedRequired, McpAuthorizationItem.All));
        Assert.Equal(McpErrorCodes.Forbidden, ex.Code);
    }

    [Fact]
    public void Tier_Guard_Rejects_Unknown_Tool_Fail_Closed()
    {
        Assert.Equal(McpTier.Control, McpToolTiers.TierOf("brand_new_unregistered_tool"));
        Assert.Throws<McpToolException>(() => McpToolTiers.AssertChangeEligible("search_tags"));
        Assert.Throws<McpToolException>(() => McpToolTiers.AssertChangeEligible("analyze_history"));
    }

    [Fact]
    public async Task Cross_Site_MCP_Header_And_Argument_Are_Rejected()
    {
        var client = _site.Server.CreateClient();
        var traceId = "trace-cross-site-" + Guid.NewGuid().ToString("N")[..8];
        client.DefaultRequestHeaders.Add("X-Trace-Id", traceId);
        client.DefaultRequestHeaders.Add(McpSiteScope.HeaderName, "OTHER-SITE");
        using var denied = await McpApiTests.SendAsync(client, "tools/call", new { name = "search_tags", arguments = new { limit = 1 } });
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        var client2 = _site.Server.CreateClient();
        client2.DefaultRequestHeaders.Add("X-Trace-Id", traceId);
        using var denied2 = await McpApiTests.SendAsync(client2, "tools/call",
            new { name = "search_tags", arguments = new { limit = 1, siteId = "OTHER-SITE" } });
        var envelope = await denied2.Content.ReadAsStringAsync();
        Assert.Contains(McpErrorCodes.Forbidden, envelope);
    }

    [Fact]
    public async Task Control_Tool_Requires_Confirm_Token_And_Only_Confirmation_Changes_Field()
    {
        var traceId = "trace-confirm-" + Guid.NewGuid().ToString("N")[..8];
        var client = _site.Server.CreateClient();
        client.DefaultRequestHeaders.Add("X-Trace-Id", traceId);
        var name = Unique("gov-area");

        var preview = await McpApiTests.CallAsync(client, "create_area", new { name }, confirm: false);
        var previewData = McpApiTests.Data(preview);
        Assert.True(previewData.GetProperty("requiresConfirmation").GetBoolean());
        Assert.Contains(await LogsOfTraceAsync(traceId), x => x.Tool == "create_area" && x.Outcome == "成功：预览");

        using var denied = await McpApiTests.SendAsync(client, "tools/call",
            new { name = "create_area", arguments = new { name, confirmToken = "not-a-valid-token" } });
        var deniedBody = await denied.Content.ReadAsStringAsync();
        Assert.Contains(McpErrorCodes.PreviewInvalid, deniedBody);

        var confirmed = await McpApiTests.CallAsync(client, "create_area", new { name });
        Assert.True(McpApiTests.Data(confirmed).GetProperty("success").GetBoolean());

        var logs = await LogsOfTraceAsync(traceId);
        Assert.Contains(logs, x => x.Tier == "configuration" && x.Tool == "create_area"
            && x.Outcome == "成功：预览" && !x.FieldChanged);
        Assert.Contains(logs, x => x.Tier == "configuration" && x.Tool == "create_area"
            && x.Outcome == "成功" && x.FieldChanged);
        Assert.Contains(logs, x => x.Tool == "create_area" && x.Outcome.Contains(McpErrorCodes.PreviewInvalid)
            && !x.FieldChanged);
    }

    [Fact]
    public async Task Nine_Field_Audit_Envelope_And_TraceId_Replay_Are_Complete()
    {
        var traceId = "trace-envelope-" + Guid.NewGuid().ToString("N")[..8];
        var client = _site.Server.CreateClient();
        client.DefaultRequestHeaders.Add("X-Trace-Id", traceId);

        McpApiTests.Data(await McpApiTests.CallAsync(client, "search_tags", new { limit = 1 }));
        var now = ScadaTime.NowMs();
        McpApiTests.Data(await McpApiTests.CallAsync(client, "analyze_alarms",
            new { from = now - 3_600_000, to = now, top = 1 }));
        McpApiTests.Data(await McpApiTests.CallAsync(client, "create_area", new { name = Unique("gov-preview") }, confirm: false));

        var logs = await LogsOfTraceAsync(traceId);
        Assert.Equal(3, logs.Count);
        Assert.Equal(new[] { "analysis", "configuration", "read-only" }, logs.Select(x => x.Tier).OrderBy(x => x).ToArray());
        foreach (var log in logs)
        {
            Assert.Equal(traceId, log.TraceId);
            Assert.Equal("anonymous", log.CallerKind);
            Assert.Equal("session:" + traceId, log.ApiKeyOrSession);
            Assert.Equal("SCADA", log.SiteScope);
            Assert.Equal("all", log.AreaScope);
            Assert.False(string.IsNullOrWhiteSpace(log.InputDigest));
            Assert.StartsWith("sha256:", log.InputDigest);
            Assert.StartsWith("sha256:", log.OutputDigest);
            Assert.False(log.FieldChanged);
            Assert.False(string.IsNullOrWhiteSpace(log.Outcome));
        }

        var admin = await _site.ClientAsync("admin");
        using var response = await admin.GetAsync("/api/audit/replay/" + traceId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        Assert.Equal(traceId, root.GetProperty("summary").GetProperty("traceId").GetString());
        Assert.Equal(3, root.GetProperty("summary").GetProperty("steps").GetInt32());
        Assert.Equal(0, root.GetProperty("summary").GetProperty("fieldChanges").GetInt32());
        Assert.Equal(3, root.GetProperty("steps").GetArrayLength());

        using var list = await admin.GetAsync("/api/audit/invocations?traceId=" + traceId + "&tier=read-only");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        using var listDoc = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
        Assert.Equal(1, listDoc.RootElement.GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task Ai_Tools_Manifest_And_Audit_Enforce_No_Control_Bypass()
    {
        var client = _site.Server.CreateClient();
        using var manifestResponse = await client.GetAsync("/api/ai/tools");
        Assert.Equal(HttpStatusCode.OK, manifestResponse.StatusCode);
        using var manifest = JsonDocument.Parse(await manifestResponse.Content.ReadAsStringAsync());
        Assert.True(manifest.RootElement.GetProperty("readOnly").GetBoolean());
        var governance = manifest.RootElement.GetProperty("governance");
        Assert.Equal("analysis", governance.GetProperty("tier").GetString());
        Assert.True(governance.GetProperty("siteBound").GetBoolean());
        Assert.True(governance.GetProperty("controlApprovalRequired").GetBoolean());
        Assert.False(governance.GetProperty("aiGeneratedContentCanBypassControlApproval").GetBoolean());

        var aiEndpoints = _site.Services.GetServices<EndpointDataSource>()
            .SelectMany(s => s.Endpoints)
            .OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.Contains("/api/ai", StringComparison.OrdinalIgnoreCase) == true)
            .ToList();
        Assert.NotEmpty(aiEndpoints);
        Assert.All(aiEndpoints, e =>
        {
            var methods = e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? [];
            Assert.Contains("GET", methods);
            Assert.DoesNotContain("POST", methods);
            Assert.DoesNotContain("PUT", methods);
            Assert.DoesNotContain("DELETE", methods);
        });

        var traceId = "trace-ai-" + Guid.NewGuid().ToString("N")[..8];
        var aiClient = await _site.ClientAsync("admin");
        aiClient.DefaultRequestHeaders.Add("X-Trace-Id", traceId);
        using var aiCall = await aiClient.GetAsync("/api/ai/devices?limit=1");
        Assert.Equal(HttpStatusCode.OK, aiCall.StatusCode);
        var logs = await LogsOfTraceAsync(traceId);
        var log = Assert.Single(logs);
        Assert.Equal("analysis", log.Tier);
        Assert.False(log.FieldChanged);
        Assert.Equal("SCADA", log.SiteScope);
        Assert.StartsWith("sha256:", log.InputDigest);
        Assert.StartsWith("sha256:", log.OutputDigest);
    }

    private async Task<List<InvocationAudit>> LogsOfTraceAsync(string traceId)
    {
        await using var runtime = await Runtime.CreateDbContextAsync();
        var rows = await runtime.OperationLogs.AsNoTracking()
            .Where(x => x.CorrelationId == traceId)
            .OrderBy(x => x.Id)
            .ToListAsync();
        return rows.Select(x => InvocationAudit.Parse(x.Details))
            .Where(x => x is not null)
            .Cast<InvocationAudit>()
            .ToList();
    }
}
