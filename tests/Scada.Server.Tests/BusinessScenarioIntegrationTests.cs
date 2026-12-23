using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Scada.Server.Tests;

public sealed class BusinessScenarioGateSite : BusinessScenarioSite;
public sealed class BusinessScenarioAcceptanceSite : BusinessScenarioSite;

public sealed class BusinessScenarioGateTests(BusinessScenarioGateSite site) : IClassFixture<BusinessScenarioGateSite>
{
    private readonly BusinessScenarioGateSite _site = site;

    [Fact]
    public async Task FailedBlockingScenarioBlocksPublishUntilFixed()
    {
        var admin = await _site.ClientAsync("admin");
        var created = await _site.CreateScenarioAsync(admin, new
        {
            name = "发布门禁-过载报警未配置",
            blockPublish = true,
            steps = new object[] { new { action = "set", tagId = _site.CurrentTag, value = 50 } },
            assertions = new object[] { new { kind = "alarm-raised", ruleId = _site.OverloadRule } }
        });
        var scenarioId = created.GetProperty("id").GetInt32();

        var snapshot = await admin.PostAsJsonAsync("/api/project/versions", new { note = "发布门禁测试基线" });
        var snapshotText = await snapshot.Content.ReadAsStringAsync();
        Assert.True(snapshot.StatusCode == HttpStatusCode.Created, $"创建配置快照失败：{snapshot.StatusCode} {snapshotText}");
        var versionId = JsonDocument.Parse(snapshotText).RootElement.GetProperty("id").GetInt32();

        var blocked = await admin.PostAsync($"/api/project/versions/{versionId}/publish", null);
        var blockedText = await blocked.Content.ReadAsStringAsync();
        Assert.True(blocked.StatusCode == HttpStatusCode.OK, $"发布接口返回异常：{blocked.StatusCode} {blockedText}");
        var blockedBody = JsonDocument.Parse(blockedText).RootElement;
        Assert.Equal("scenarios", blockedBody.GetProperty("stage").GetString());
        Assert.Contains("发布门禁-过载报警未配置", blockedBody.GetProperty("error").GetString());
        Assert.False(blockedBody.GetProperty("status").GetProperty("runtimeLoaded").GetBoolean());

        // 场景删除后重试发布：门禁放行，进入运行时发布阶段。
        var deleted = await admin.DeleteAsync($"/api/project-scenarios/{scenarioId}");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        var retry = await admin.PostAsync($"/api/project/versions/{versionId}/publish", null);
        var retryText = await retry.Content.ReadAsStringAsync();
        Assert.True(retry.StatusCode == HttpStatusCode.OK, $"重试发布失败：{retry.StatusCode} {retryText}");
        Assert.Equal("done", JsonDocument.Parse(retryText).RootElement.GetProperty("stage").GetString());
    }
}

public sealed class BusinessScenarioAcceptanceTests(BusinessScenarioAcceptanceSite site) : IClassFixture<BusinessScenarioAcceptanceSite>
{
    private readonly BusinessScenarioAcceptanceSite _site = site;

    private static async Task<JsonElement> RunAcceptanceAsync(HttpClient admin)
    {
        var response = await admin.PostAsync("/api/project-acceptance/runs?phase=precheck", null);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"验收失败：{response.StatusCode} {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    private static JsonElement? FindScenarioCheck(JsonElement report)
    {
        foreach (var category in report.GetProperty("categories").EnumerateArray())
        foreach (var check in category.GetProperty("checks").EnumerateArray())
            if (check.GetProperty("ruleKey").GetString() == "config-scenarios") return check;
        return null;
    }

    [Fact]
    public async Task AcceptanceCenterReflectsScenarioRegressionResults()
    {
        var admin = await _site.ClientAsync("admin");

        // 未定义场景：检查项为不适用，不能被当作通过。
        var empty = FindScenarioCheck(await RunAcceptanceAsync(admin));
        Assert.NotNull(empty);
        Assert.Equal("not-applicable", empty!.Value.GetProperty("status").GetString());

        var passing = await _site.CreateScenarioAsync(admin, new
        {
            name = "验收-过载报警",
            steps = new object[] { new { action = "set", tagId = _site.CurrentTag, value = 120 } },
            assertions = new object[] { new { kind = "alarm-raised", ruleId = _site.OverloadRule } }
        });
        var passingId = passing.GetProperty("id").GetInt32();
        var ok = FindScenarioCheck(await RunAcceptanceAsync(admin));
        Assert.NotNull(ok);
        Assert.Equal("pass", ok!.Value.GetProperty("status").GetString());
        Assert.Contains("1 个业务回归场景全部通过", ok.Value.GetProperty("summary").GetString());

        var failing = await _site.CreateScenarioAsync(admin, new
        {
            name = "验收-故意失败场景",
            steps = new object[] { new { action = "set", tagId = _site.CurrentTag, value = 10 } },
            assertions = new object[] { new { kind = "alarm-raised", ruleId = _site.OverloadRule } }
        });
        var failingId = failing.GetProperty("id").GetInt32();
        var bad = FindScenarioCheck(await RunAcceptanceAsync(admin));
        Assert.NotNull(bad);
        Assert.Equal("fail", bad!.Value.GetProperty("status").GetString());
        var finding = bad.Value.GetProperty("findings").EnumerateArray().First();
        Assert.Equal("scenario", finding.GetProperty("targetType").GetString());
        Assert.Contains("验收-故意失败场景", finding.GetProperty("detail").GetString());
        Assert.Contains("验收-故意失败场景", finding.GetProperty("title").GetString());

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/project-scenarios/{failingId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/project-scenarios/{passingId}")).StatusCode);
    }
}
