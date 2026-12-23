using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Data;

namespace Scada.Server.Tests;

/// <summary>业务场景回归测试站点：一个电机设备上的电流/气压/运行/产量计数测点与一条产线。</summary>
public class BusinessScenarioSite : AuthorizationTests.Site
{
    public int DeviceId, CurrentTag, PressureTag, RunningTag, GoodTag, RejectTag, OverloadRule, LowPressureRule, LineId;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        var factory = Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
        await using var db = await factory.CreateDbContextAsync();
        var device = new Device { Name = "模拟电机", AreaId = AreaA, Enabled = true, PollIntervalMs = 1000, Protocol = ProtocolType.ModbusTcp, Host = "127.0.0.1", Port = 1502 };
        db.Devices.Add(device);
        await db.SaveChangesAsync();
        DeviceId = device.Id;

        var current = new Tag { Name = "电流", DeviceId = device.Id, DataType = TagDataType.Float, ArchiveMode = ArchiveMode.OnChange };
        var pressure = new Tag { Name = "气压", DeviceId = device.Id, DataType = TagDataType.Float, ArchiveMode = ArchiveMode.OnChange };
        var running = new Tag { Name = "运行", DeviceId = device.Id, DataType = TagDataType.Bool, ArchiveMode = ArchiveMode.OnChange };
        var good = new Tag { Name = "GoodCount", DeviceId = device.Id, DataType = TagDataType.UInt32, ArchiveMode = ArchiveMode.OnChange };
        var reject = new Tag { Name = "RejectCount", DeviceId = device.Id, DataType = TagDataType.UInt32, ArchiveMode = ArchiveMode.OnChange };
        db.Tags.AddRange(current, pressure, running, good, reject);
        await db.SaveChangesAsync();
        CurrentTag = current.Id; PressureTag = pressure.Id; RunningTag = running.Id; GoodTag = good.Id; RejectTag = reject.Id;

        var overload = new AlarmRule { Key = "sc-overload", TagId = current.Id, Type = AlarmRuleType.High, Threshold = 100, Level = AlarmLevel.Critical, Message = "电机过载", Cause = "负载过大", Action = "检查电机负载", Enabled = true };
        var low = new AlarmRule { Key = "sc-low-pressure", TagId = pressure.Id, Type = AlarmRuleType.Low, Threshold = 0.5, Level = AlarmLevel.Warning, Message = "气压不足", Enabled = true };
        db.AlarmRules.AddRange(overload, low);
        await db.SaveChangesAsync();
        OverloadRule = overload.Id; LowPressureRule = low.Id;

        var line = new ProductionLine
        {
            Name = "1号产线", AreaId = AreaA, Enabled = true, IdealCycleSec = 1,
            StateTagId = running.Id, StateMapJson = "{\"0\":\"Stopped\",\"1\":\"Running\"}",
            StateFreshnessSec = 600, CountFreshnessSec = 600,
            GoodCountTagId = good.Id, RejectCountTagId = reject.Id
        };
        db.ProductionLines.Add(line);
        await db.SaveChangesAsync();
        LineId = line.Id;
    }

    public async Task<JsonElement> CreateScenarioAsync(HttpClient client, object body)
    {
        var response = await client.PostAsJsonAsync("/api/project-scenarios", body);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"创建场景失败：{response.StatusCode} {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    public async Task<JsonElement> RunScenarioAsync(HttpClient client, int id)
    {
        var response = await client.PostAsync($"/api/project-scenarios/{id}/run", null);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"运行场景失败：{response.StatusCode} {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }
}

public sealed class BusinessScenarioTests(BusinessScenarioSite site) : IClassFixture<BusinessScenarioSite>
{
    private readonly BusinessScenarioSite _site = site;

    private static string Text(JsonElement element, string name) => element.GetProperty(name).GetString() ?? "";

    [Fact]
    public async Task ScenarioCrudValidatesReferencesAndPermissions()
    {
        var admin = await _site.ClientAsync("admin");
        var created = await _site.CreateScenarioAsync(admin, new
        {
            name = "过载与低压报警",
            description = "电流 120 触发过载，气压 0.3 触发低压",
            enabled = true,
            blockPublish = true,
            steps = new object[]
            {
                new { action = "set", tagId = _site.CurrentTag, value = 120 },
                new { action = "set", tagId = _site.PressureTag, value = 0.3 }
            },
            assertions = new object[]
            {
                new { kind = "alarm-raised", ruleId = _site.OverloadRule },
                new { kind = "alarm-raised", ruleId = _site.LowPressureRule }
            }
        });
        var id = created.GetProperty("id").GetInt32();
        Assert.Equal("过载与低压报警", Text(created, "name"));
        Assert.Equal(2, created.GetProperty("steps").GetArrayLength());
        Assert.Equal(2, created.GetProperty("assertions").GetArrayLength());
        Assert.Equal(64, Text(created, "stepsHash").Length);

        var list = await admin.GetFromJsonAsync<JsonElement>("/api/project-scenarios");
        Assert.Contains(list.EnumerateArray(), item => item.GetProperty("id").GetInt32() == id);

        var updated = await admin.PutAsJsonAsync($"/api/project-scenarios/{id}", new
        {
            name = "过载与低压报警-改",
            description = "改名",
            enabled = true,
            blockPublish = false,
            steps = new object[] { new { action = "set", tagId = _site.CurrentTag, value = 120 } },
            assertions = new object[] { new { kind = "alarm-raised", ruleId = _site.OverloadRule } }
        });
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var updatedBody = await updated.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("过载与低压报警-改", Text(updatedBody, "name"));
        Assert.False(updatedBody.GetProperty("blockPublish").GetBoolean());

        // 同名冲突、未知测点、未知动作、未知规则、缺少断言都必须拒绝。
        var duplicate = await admin.PostAsJsonAsync("/api/project-scenarios", new
        {
            name = "过载与低压报警-改", steps = new object[] { new { action = "set", tagId = _site.CurrentTag, value = 1 } },
            assertions = new object[] { new { kind = "alarm-raised", ruleId = _site.OverloadRule } }
        });
        Assert.Equal(HttpStatusCode.BadRequest, duplicate.StatusCode);
        var badTag = await admin.PostAsJsonAsync("/api/project-scenarios", new
        {
            name = "坏测点", steps = new object[] { new { action = "set", tagId = 999999, value = 1 } },
            assertions = new object[] { new { kind = "alarm-raised", ruleId = _site.OverloadRule } }
        });
        Assert.Equal(HttpStatusCode.BadRequest, badTag.StatusCode);
        var badAction = await admin.PostAsJsonAsync("/api/project-scenarios", new
        {
            name = "坏动作", steps = new object[] { new { action = "explode", tagId = _site.CurrentTag } },
            assertions = new object[] { new { kind = "alarm-raised", ruleId = _site.OverloadRule } }
        });
        Assert.Equal(HttpStatusCode.BadRequest, badAction.StatusCode);
        var badRule = await admin.PostAsJsonAsync("/api/project-scenarios", new
        {
            name = "坏规则", steps = new object[] { new { action = "set", tagId = _site.CurrentTag, value = 1 } },
            assertions = new object[] { new { kind = "alarm-raised", ruleId = 999999 } }
        });
        Assert.Equal(HttpStatusCode.BadRequest, badRule.StatusCode);
        var noAssertion = await admin.PostAsJsonAsync("/api/project-scenarios", new
        {
            name = "无断言", steps = new object[] { new { action = "set", tagId = _site.CurrentTag, value = 1 } },
            assertions = Array.Empty<object>()
        });
        Assert.Equal(HttpStatusCode.BadRequest, noAssertion.StatusCode);

        var deleted = await admin.DeleteAsync($"/api/project-scenarios/{id}");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        var missing = await admin.GetAsync($"/api/project-scenarios/{id}");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task RunAlarmScenarioPassesWhenConfiguredRuleTriggers()
    {
        var admin = await _site.ClientAsync("admin");
        var created = await _site.CreateScenarioAsync(admin, new
        {
            name = "报警触发回归",
            steps = new object[]
            {
                new { action = "set", tagId = _site.CurrentTag, value = 120 },
                new { action = "set", tagId = _site.PressureTag, value = 0.3 }
            },
            assertions = new object[]
            {
                new { kind = "alarm-raised", ruleId = _site.OverloadRule },
                new { kind = "alarm-raised", ruleId = _site.LowPressureRule }
            }
        });
        var run = await _site.RunScenarioAsync(admin, created.GetProperty("id").GetInt32());
        Assert.True(run.GetProperty("passed").GetBoolean(), run.ToString());
        Assert.Equal(2, run.GetProperty("totalAssertions").GetInt32());
        Assert.Equal(2, run.GetProperty("passedAssertions").GetInt32());
        Assert.Equal(0, run.GetProperty("failedAssertions").GetInt32());
        Assert.All(run.GetProperty("assertions").EnumerateArray(), item => Assert.True(item.GetProperty("passed").GetBoolean()));
        Assert.StartsWith("SR-", Text(run, "id"));

        // 实际未触发时必须是明确失败，并给出期望与实际。
        var failing = await _site.CreateScenarioAsync(admin, new
        {
            name = "报警未触发回归",
            steps = new object[] { new { action = "set", tagId = _site.CurrentTag, value = 50 } },
            assertions = new object[] { new { kind = "alarm-raised", ruleId = _site.OverloadRule } }
        });
        var failedRun = await _site.RunScenarioAsync(admin, failing.GetProperty("id").GetInt32());
        Assert.False(failedRun.GetProperty("passed").GetBoolean());
        var onlyAssertion = failedRun.GetProperty("assertions").EnumerateArray().Single();
        Assert.False(onlyAssertion.GetProperty("passed").GetBoolean());
        Assert.Equal("产生报警", Text(onlyAssertion, "expected"));
        Assert.Equal("未触发报警", Text(onlyAssertion, "actual"));
        Assert.Contains("未通过", Text(failedRun, "summary"));
    }

    [Fact]
    public async Task RunDowntimeAndCounterScenarioPasses()
    {
        var admin = await _site.ClientAsync("admin");
        var created = await _site.CreateScenarioAsync(admin, new
        {
            name = "停机计时与产量计数",
            steps = new object[]
            {
                new { action = "set", tagId = _site.RunningTag, value = 1, waitMs = 1000 },
                new { action = "set", tagId = _site.GoodTag, value = 0 },
                new { action = "set", tagId = _site.RejectTag, value = 0, waitMs = 1000 },
                new { action = "set", tagId = _site.GoodTag, value = 1, waitMs = 1000 },
                new { action = "set", tagId = _site.RejectTag, value = 1, waitMs = 1000 },
                new { action = "set", tagId = _site.RunningTag, value = 0, waitMs = 1000 }
            },
            assertions = new object[]
            {
                new { kind = "counter-delta", lineId = _site.LineId, counter = "Good", expected = 1 },
                new { kind = "counter-delta", lineId = _site.LineId, counter = "Reject", expected = 1 },
                new { kind = "downtime-open", lineId = _site.LineId, state = "Stopped" }
            }
        });
        var run = await _site.RunScenarioAsync(admin, created.GetProperty("id").GetInt32());
        Assert.True(run.GetProperty("passed").GetBoolean(), run.ToString());
        Assert.Equal(3, run.GetProperty("passedAssertions").GetInt32());
        Assert.Equal(6, run.GetProperty("steps").GetArrayLength());
    }

    [Fact]
    public async Task RunDeviceOfflineScenarioTurnsTagQualityBad()
    {
        var admin = await _site.ClientAsync("admin");
        var created = await _site.CreateScenarioAsync(admin, new
        {
            name = "通信中断质量无效",
            steps = new object[]
            {
                new { action = "set", tagId = _site.CurrentTag, value = 12.5 },
                new { action = "device-offline", deviceId = _site.DeviceId }
            },
            assertions = new object[]
            {
                new { kind = "tag-quality", tagId = _site.CurrentTag, quality = "Bad" },
                new { kind = "tag-quality", tagId = _site.PressureTag, quality = "Bad" }
            }
        });
        var run = await _site.RunScenarioAsync(admin, created.GetProperty("id").GetInt32());
        Assert.True(run.GetProperty("passed").GetBoolean(), run.ToString());
        Assert.Equal(2, run.GetProperty("passedAssertions").GetInt32());
        Assert.Equal(0, run.GetProperty("failedAssertions").GetInt32());
    }
}
