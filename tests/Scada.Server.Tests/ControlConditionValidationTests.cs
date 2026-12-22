using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Data;
using Scada.Engine.Control;

namespace Scada.Server.Tests;

// 评审项 01：控制联锁条件数据过期/缺失/仿真/非有限数校验的端到端验收。
public sealed class ControlConditionValidationTests : IClassFixture<ControlTests.ControlSite>
{
    private readonly ControlTests.ControlSite _site;
    public ControlConditionValidationTests(ControlTests.ControlSite site) => _site = site;

    private ControlTests.FakeCollector Collector => _site.Services.GetRequiredService<ControlTests.FakeCollector>();
    private IRealtimeCache Cache => _site.Services.GetRequiredService<IRealtimeCache>();

    private static string U() => Guid.NewGuid().ToString("N")[..5];

    private static async Task<JsonElement> Ok(HttpResponseMessage r)
    {
        Assert.True(r.IsSuccessStatusCode, $"{r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
        return r.StatusCode == HttpStatusCode.NoContent || r.StatusCode == HttpStatusCode.Accepted ? default : await r.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<int> TagAsync(HttpClient admin, string name) =>
        (await Ok(await admin.PostAsJsonAsync("/api/tags", _site.TagBody(_site.DeviceA, name + U())))).GetProperty("id").GetInt32();

    private static object Point(string? permit = null, string? permitMessage = null, double? min = null, double? max = null, double? step = null,
        string? feedback = null, int feedbackMs = 10000) =>
        new { requireConfirm = false, requireFreshReference = false, dualApproval = false, approvalTimeoutSec = 300, permitExpression = permit, permitMessage, limitMin = min, limitMax = max, maxStep = step, feedbackExpression = feedback, feedbackTimeoutMs = feedbackMs };

    private static async Task<JsonElement> CheckAsync(HttpClient c, int tag, double value) =>
        await Ok(await c.PostAsJsonAsync("/api/control/check", new { tagId = tag, value }));

    private static async Task<JsonElement> WriteAsync(HttpClient c, int tag, double value)
    {
        await CheckAsync(c, tag, value);
        return await Ok(await c.PostAsJsonAsync("/api/commands", new { tagId = tag, value, requestId = Guid.NewGuid(), confirmed = true }));
    }

    private static List<string> Refusals(JsonElement check) =>
        check.GetProperty("refusals").EnumerateArray().Select(x => x.GetString()!).ToList();

    private void SetFresh(int tagId, double value) => Cache.Set(new TagValue(tagId, value, TagQuality.Good, ScadaTime.NowMs()));

    [Fact]
    public async Task StaleGoodPermitData_IsRefusedForControlAndAuditLogContainsDetails()
    {
        var admin = await _site.ClientAsync("admin"); var op = await _site.ClientAsync("opA");
        var valve = await TagAsync(admin, "联锁阀"); var permit = await TagAsync(admin, "气压正常");
        await Ok(await admin.PutAsJsonAsync($"/api/control/points/{valve}", Point(permit: $"#{permit} > 0", permitMessage: "气压未就绪")));
        SetFresh(valve, 0);
        // Good 但已经停止更新超过有效期：不得再作为联锁条件放行。
        Cache.Set(new TagValue(permit, 1, TagQuality.Good, ScadaTime.NowMs() - 60_000));

        var check = await CheckAsync(op, valve, 1);
        var refusals = Refusals(check);
        Assert.Contains(refusals, x => x.Contains("气压正常") && x.Contains("数据已过期"));
        Assert.Contains(refusals, x => x.Contains("数据时间"));
        Assert.Contains(refusals, x => x.Contains("有效期"));
        Assert.Contains(refusals, x => x.Contains("已超时"));
        Assert.Contains(check.GetProperty("refusalItems").EnumerateArray(), x => x.GetProperty("code").GetString() == "permit.condition");

        var refused = await WriteAsync(op, valve, 1);
        Assert.False(refused.GetProperty("success").GetBoolean());
        Assert.Contains("数据已过期", refused.GetProperty("message").GetString());
        Assert.Equal(0, Collector.Count(valve));

        var log = await _site.LastLogAsync(x => x.TagId == valve && x.Action.StartsWith("控制被拒绝"));
        Assert.NotNull(log);
        Assert.Contains("联锁阀", log!.Action);
        Assert.Contains("气压正常", log.Result);
        Assert.Contains("数据时间", log.Result);
        Assert.Contains("有效期 15000 毫秒", log.Result);
        Assert.Contains("已超时", log.Result);
        Assert.Contains("数据已过期", log.Result);

        // 恢复为有效期内 Good 数据后正常参与判断并下发（仅一次写入）。
        SetFresh(permit, 1);
        Assert.Empty(Refusals(await CheckAsync(op, valve, 1)));
        var accepted = await WriteAsync(op, valve, 1);
        Assert.True(accepted.GetProperty("success").GetBoolean(), accepted.ToString());
        Assert.Equal(1, Collector.Count(valve));
    }

    [Fact]
    public async Task InvalidPermitValues_AreRefusedWithSpecificReasonsAndZeroWrites()
    {
        var admin = await _site.ClientAsync("admin"); var op = await _site.ClientAsync("opA");
        var valve = await TagAsync(admin, "条件阀"); var permit = await TagAsync(admin, "启动条件");
        await Ok(await admin.PutAsJsonAsync($"/api/control/points/{valve}", Point(permit: $"#{permit} > 0")));
        SetFresh(valve, 0);
        var now = ScadaTime.NowMs();
        var cases = new (string Label, TagValue Value, string Expected)[]
        {
            ("Bad", new TagValue(permit, 1, TagQuality.Bad, now), "数据质量为 Bad"),
            ("Uncertain", new TagValue(permit, 1, TagQuality.Uncertain, now), "数据质量为 Uncertain"),
            ("Future", new TagValue(permit, 1, TagQuality.Good, now + 60_000), "时间戳异常超前"),
            ("NaN", new TagValue(permit, double.NaN, TagQuality.Good, now), "数值无效（NaN）"),
            ("Infinity", new TagValue(permit, double.PositiveInfinity, TagQuality.Good, now), "数值无效（Infinity）"),
            ("Simulated", new TagValue(permit, 1, TagQuality.Good, now, Simulated: true), "为仿真值")
        };

        foreach (var (label, value, expected) in cases)
        {
            Cache.Set(value);
            var check = await CheckAsync(op, valve, 1);
            Assert.Contains(Refusals(check), x => x.Contains(expected) && x.Contains("启动条件"));
            var refused = await WriteAsync(op, valve, 1);
            Assert.False(refused.GetProperty("success").GetBoolean(), label);
            Assert.Contains(expected, refused.GetProperty("message").GetString());
            Assert.Equal(0, Collector.Count(valve));
        }

        // 联锁引用的测点被删除后，即使缓存里仍留有 Good 值，控制请求也必须拒绝且零写入。
        // 配置校验会阻止删除仍被联锁引用的测点；这里先解除引用走正常删除流程，再恢复表达式，模拟历史残留配置。
        var configFactory = _site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
        await using (var db = await configFactory.CreateDbContextAsync())
            await db.ControlPoints.Where(x => x.TagId == valve).ExecuteUpdateAsync(x => x.SetProperty(p => p.PermitExpression, (string?)null));
        var deletedTag = await admin.DeleteAsync($"/api/tags/{permit}");
        Assert.True(deletedTag.IsSuccessStatusCode, await deletedTag.Content.ReadAsStringAsync());
        await using (var db = await configFactory.CreateDbContextAsync())
            await db.ControlPoints.Where(x => x.TagId == valve).ExecuteUpdateAsync(x => x.SetProperty(p => p.PermitExpression, $"#{permit} > 0"));
        var deletedCheck = await CheckAsync(op, valve, 1);
        Assert.Contains(Refusals(deletedCheck), x => x.Contains("不存在或已删除"));
        var deleted = await WriteAsync(op, valve, 1);
        Assert.False(deleted.GetProperty("success").GetBoolean());
        Assert.Contains("不存在或已删除", deleted.GetProperty("message").GetString());
        Assert.Equal(0, Collector.Count(valve));
        var log = await _site.LastLogAsync(x => x.TagId == valve && x.Action.StartsWith("控制被拒绝"));
        Assert.NotNull(log);
        Assert.Contains("不存在或已删除", log!.Result);
    }

    [Fact]
    public async Task MaxStepWithStaleGoodCurrentValue_IsRefusedWithZeroWrites()
    {
        var admin = await _site.ClientAsync("admin"); var op = await _site.ClientAsync("opA");
        var valve = await TagAsync(admin, "限速阀");
        await Ok(await admin.PutAsJsonAsync($"/api/control/points/{valve}", Point(min: 0, max: 100, step: 10)));
        Cache.Set(new TagValue(valve, 5, TagQuality.Good, ScadaTime.NowMs() - 60_000));

        var check = await CheckAsync(op, valve, 12);
        Assert.Contains(Refusals(check), x => x.Contains("当前值无效，无法校验变化率") && x.Contains("数据已过期"));
        var refused = await WriteAsync(op, valve, 12);
        Assert.False(refused.GetProperty("success").GetBoolean());
        Assert.Equal(0, Collector.Count(valve));

        SetFresh(valve, 5);
        Assert.True((await WriteAsync(op, valve, 12)).GetProperty("success").GetBoolean());
        Assert.Equal(1, Collector.Count(valve));
    }

    [Fact]
    public async Task SequenceConditionWithStaleData_FailsBeforeAnyWrite()
    {
        var admin = await _site.ClientAsync("admin"); var op = await _site.ClientAsync("opA");
        var permit = await TagAsync(admin, "顺控许可"); var valve = await TagAsync(admin, "顺控阀");
        SetFresh(valve, 0);
        Cache.Set(new TagValue(permit, 1, TagQuality.Good, ScadaTime.NowMs() - 60_000));
        var steps = new object[]
        {
            new { id = "s1", type = "condition", name = "检查气压", expression = $"#{permit} > 0", then = "s2" },
            new { id = "s2", type = "write", name = "开阀", tagId = valve, value = 1.0 }
        };
        var sequence = await Ok(await admin.PostAsJsonAsync("/api/control/sequences", new { name = "联锁顺控" + U(), areaId = _site.AreaA, dualApproval = false, steps }));
        var id = sequence.GetProperty("id").GetInt32();
        var started = await Ok(await op.StartSequenceAsync(id));
        var runId = started.GetProperty("runId").GetInt32();
        await _site.Services.GetRequiredService<ControlWorkflowService>().WaitAsync(runId);
        var run = await Ok(await op.GetAsync($"/api/control/runs/{runId}"));

        Assert.Equal("Failed", run.GetProperty("status").GetString());
        Assert.Contains("条件无法判定", run.GetProperty("message").GetString());
        Assert.Contains("数据已过期", run.GetProperty("message").GetString());
        Assert.Equal(0, Collector.Count(valve));
        var statuses = run.GetProperty("steps").EnumerateArray().Select(x => x.GetProperty("status").GetString()!).ToArray();
        Assert.Equal(["failed", "skipped"], statuses);
    }

    [Fact]
    public async Task RecipeDownloadWithStalePermitData_IsRejectedBeforeAnyWrite()
    {
        var admin = await _site.ClientAsync("admin"); var op = await _site.ClientAsync("opA");
        var setpoint = await TagAsync(admin, "配方设定"); var permit = await TagAsync(admin, "配方许可");
        SetFresh(setpoint, 0);
        await Ok(await admin.PutAsJsonAsync($"/api/control/points/{setpoint}", Point(permit: $"#{permit} > 0")));
        var template = await Ok(await admin.PostAsJsonAsync("/api/recipes/templates", new
        {
            name = "许可模板" + U(), areaId = _site.AreaA, dualApproval = false,
            parameters = new[] { new { key = "value", name = "值", tagId = setpoint, unit = (string?)null, min = 0.0, max = 100.0 } }
        }));
        var recipe = await Ok(await admin.PostAsJsonAsync("/api/recipes", new
        {
            templateId = template.GetProperty("id").GetInt32(), name = "许可配方" + U(), description = (string?)null,
            values = new[] { new { key = "value", value = 50.0 } }, note = (string?)null
        }));
        var rid = recipe.GetProperty("recipe").GetProperty("id").GetInt32();
        await Ok(await admin.PostAsJsonAsync($"/api/recipes/{rid}/versions/1/publish", new { }));

        Cache.Set(new TagValue(permit, 1, TagQuality.Good, ScadaTime.NowMs() - 60_000));
        var check = await Ok(await op.PostAsJsonAsync($"/api/recipes/{rid}/check", new { version = 0 }));
        Assert.False(check.GetProperty("ok").GetBoolean());
        var parameter = check.GetProperty("parameters").EnumerateArray().Single();
        Assert.Contains(parameter.GetProperty("refusalItems").EnumerateArray(),
            item => item.GetProperty("message").GetString()!.Contains("数据已过期") && item.GetProperty("message").GetString()!.Contains("配方许可"));

        var download = await op.DownloadRecipeAsync(rid, 0);
        Assert.True(download.IsSuccessStatusCode, await download.Content.ReadAsStringAsync());
        var body = await download.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Rejected", body.GetProperty("status").GetString());
        Assert.Contains("数据已过期", body.GetProperty("message").GetString());
        Assert.Equal(0, Collector.Count(setpoint));
    }
}