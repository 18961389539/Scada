using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scada.Core.Entities;
using Scada.Data;
using Scada.Server.Projects;

namespace Scada.Server.Tests;

/// <summary>
/// B3-07 跨站同步：三方字段比较（B 上次母版 / N 新母版 / L 现场）、锁定字段保留现场、依赖与风险、
/// 站点注册/锁定/试点开关、逐站发布回执、失败站不推进基线与离线包下载。
/// </summary>
public sealed class ProjectSyncTests
{
    private static JsonObject DeviceData(string name, string host, int station, int poll, bool enabled = true) => new()
    {
        ["name"] = name,
        ["protocol"] = "ModbusTcp",
        ["host"] = host,
        ["port"] = 502,
        ["stationNumber"] = station,
        ["pollIntervalMs"] = poll,
        ["enabled"] = enabled
    };

    private static ProjectPackage DevicePackage(string name, string host, int station, int poll, bool enabled = true) => new()
    {
        Sections =
        {
            ["devices"] = [new ProjectItem { Key = name, Data = DeviceData(name, host, station, poll, enabled) }]
        }
    };

    private static JsonElement Json(ProjectPackage package) => JsonSerializer.SerializeToElement(package, ProjectFormat.Json);

    private static JsonElement Device(ProjectPackage package, string key = "1#工位") =>
        package.Section("devices").Single(x => x.Key == key).Data.Deserialize<JsonElement>(); // 保持同结构以便读取

    private static JsonElement FindChange(JsonElement plan, string section, string key, string field) =>
        plan.GetProperty("changes").EnumerateArray().Single(row =>
            row.GetProperty("section").GetString() == section &&
            row.GetProperty("objectKey").GetString() == key &&
            row.GetProperty("field").GetString() == field);

    [Fact]
    public void ThreeWayComparison_ListsAllThreeValues_KeepsLockedAndConflictingSiteValues()
    {
        // 基准 80 / 母版 85 / 现场 82：锁定字段（站号）保留现场；未锁定字段列三值、保留现场并阻断冲突。
        var baseline = DevicePackage("1#工位", "10.0.0.1", 80, 80);
        var master = DevicePackage("1#工位", "10.0.0.9", 85, 85);
        var live = DevicePackage("1#工位", "10.0.0.50", 82, 82);

        var result = ProjectSyncPlanner.Merge(baseline, master, live);
        var station = result.Changes.Single(x => x.Field == "stationNumber");
        Assert.Equal(("80", "85", "82", "82"), (station.BaseValue, station.MasterValue, station.LiveValue, station.ResultValue));
        Assert.True(station.Locked);
        Assert.False(station.Conflict);
        Assert.Equal(ProjectSyncPlanner.OutcomeLocked, station.Outcome);

        var host = result.Changes.Single(x => x.Field == "host");
        Assert.Equal(("10.0.0.1", "10.0.0.9", "10.0.0.50", "10.0.0.50"),
            (host.BaseValue, host.MasterValue, host.LiveValue, host.ResultValue));
        Assert.True(host.Locked);

        var poll = result.Changes.Single(x => x.Field == "pollIntervalMs");
        Assert.Equal(("80", "85", "82", "82"), (poll.BaseValue, poll.MasterValue, poll.LiveValue, poll.ResultValue));
        Assert.False(poll.Locked);
        Assert.True(poll.Conflict);
        Assert.Equal(ProjectSyncPlanner.OutcomeConflict, poll.Outcome);
        Assert.Equal(1, result.Conflicts);

        var merged = Device(result.Merged);
        Assert.Equal("10.0.0.50", merged.GetProperty("host").GetString());
        Assert.Equal(82, merged.GetProperty("stationNumber").GetInt32());
        Assert.Equal(82, merged.GetProperty("pollIntervalMs").GetInt32());
        Assert.Equal("10.0.0.1", baseline.Section("devices")[0].Data["host"]!.GetValue<string>());

        // 站点自定义锁定规则可把冲突字段转为锁定保留现场，且不再计入冲突。
        var locked = ProjectSyncPlanner.Merge(baseline, master, live, ["devices.pollIntervalMs"]);
        var pollLocked = locked.Changes.Single(x => x.Field == "pollIntervalMs");
        Assert.True(pollLocked.Locked);
        Assert.False(pollLocked.Conflict);
        Assert.Equal(ProjectSyncPlanner.OutcomeLocked, pollLocked.Outcome);
        Assert.Equal(0, locked.Conflicts);
        Assert.Equal(82, Device(locked.Merged).GetProperty("pollIntervalMs").GetInt32());

        // 授权（roles）、凭据、校准、序列号默认锁定。
        Assert.True(ProjectSyncPlanner.IsLocked("roles", "permissions"));
        Assert.True(ProjectSyncPlanner.IsLocked("devices", "nested.password"));
        Assert.True(ProjectSyncPlanner.IsLocked("tags", "calibrationOffset"));
        Assert.True(ProjectSyncPlanner.IsLocked("devices", "serialNumber"));
        Assert.True(ProjectSyncPlanner.IsLocked("alarmRules", "threshold", ["alarmRules.threshold"]));
        Assert.False(ProjectSyncPlanner.IsLocked("alarmRules", "threshold"));
    }

    [Fact]
    public void ThreeWayMerge_AppliesMasterWhenSiteUntouched_PreservesSiteChangesAndSiteOnlyObjects()
    {
        static ProjectPackage Pack() => new()
        {
            Sections =
            {
                ["screens"] =
                [
                    new ProjectItem
                    {
                        Key = "主画面",
                        Data = new JsonObject
                        {
                            ["name"] = "主画面",
                            ["draft"] = new JsonObject
                            {
                                ["nodes"] = new JsonArray(new JsonObject { ["id"] = "t1", ["type"] = "text", ["text"] = "旧标题" })
                            }
                        }
                    }
                ],
                ["recipeTemplates"] =
                [
                    new ProjectItem
                    {
                        Key = "标准配方",
                        Data = new JsonObject
                        {
                            ["name"] = "标准配方",
                            ["description"] = "旧说明",
                            ["parameters"] = new JsonArray(new JsonObject { ["key"] = "p1", ["name"] = "目标真空度", ["unit"] = "kPa" })
                        }
                    }
                ]
            }
        };
        var baseline = Pack();
        var master = Pack();
        ((JsonObject)((JsonObject)master.Section("screens")[0].Data["draft"]!)["nodes"]![0]!)["text"] = "新标题";
        master.Section("devices").Add(new ProjectItem { Key = "2#工位", Data = DeviceData("2#工位", "10.0.0.2", 2, 1000) });
        var live = Pack();
        ((JsonObject)live.Section("recipeTemplates")[0].Data)["description"] = "现场说明";
        live.Section("devices").Add(new ProjectItem { Key = "现场临时工位", Data = DeviceData("现场临时工位", "10.0.0.88", 8, 1000) });

        var result = ProjectSyncPlanner.Merge(baseline, master, live);
        Assert.Equal(0, result.Conflicts);
        var text = result.Changes.Single(x => x.Field == "draft.nodes[0].text");
        Assert.Equal(ProjectSyncPlanner.OutcomeMasterUpdated, text.Outcome);
        Assert.Equal(("旧标题", "新标题", "旧标题", "新标题"), (text.BaseValue, text.MasterValue, text.LiveValue, text.ResultValue));
        Assert.Equal("新标题", result.Merged.Section("screens")[0].Data["draft"]!["nodes"]![0]!["text"]!.GetValue<string>());

        var desc = result.Changes.Single(x => x.Field == "description");
        Assert.Equal(ProjectSyncPlanner.OutcomeSiteKept, desc.Outcome);
        Assert.Equal(("旧说明", "旧说明", "现场说明", "现场说明"), (desc.BaseValue, desc.MasterValue, desc.LiveValue, desc.ResultValue));
        Assert.Equal("现场说明", result.Merged.Section("recipeTemplates")[0].Data["description"]!.GetValue<string>());

        Assert.Contains(result.Changes, x => x.ObjectKey == "2#工位" && x.Outcome == ProjectSyncPlanner.OutcomeAdded);
        Assert.Contains(result.Merged.Section("devices"), x => x.Key == "2#工位");
        Assert.Contains(result.Changes, x => x.ObjectKey == "现场临时工位" && x.Outcome == ProjectSyncPlanner.OutcomeSiteOnly);
        Assert.Contains(result.Merged.Section("devices"), x => x.Key == "现场临时工位");
    }

    [Fact]
    public void FirstSyncTakesMasterForUnlockedFields_AndKeepsLockedSiteValues()
    {
        var master = DevicePackage("1#工位", "10.0.0.1", 80, 1000);
        var live = DevicePackage("1#工位", "10.0.0.50", 82, 800);
        var result = ProjectSyncPlanner.Merge(null, master, live);
        Assert.Equal(0, result.Conflicts);
        var host = result.Changes.Single(x => x.Field == "host");
        Assert.Equal(ProjectSyncPlanner.OutcomeLocked, host.Outcome);
        Assert.Equal("10.0.0.50", Device(result.Merged).GetProperty("host").GetString());
        var poll = result.Changes.Single(x => x.Field == "pollIntervalMs");
        Assert.Equal(ProjectSyncPlanner.OutcomeMasterUpdated, poll.Outcome);
        Assert.Equal("800", poll.LiveValue);
        Assert.Equal("1000", poll.ResultValue);
        Assert.Equal(1000, Device(result.Merged).GetProperty("pollIntervalMs").GetInt32());
    }

    [Fact]
    public void DependenciesAndRisks_DetectMissingReferenceAndHighRiskSections()
    {
        var baseline = DevicePackage("1#工位", "10.0.0.1", 1, 1000);
        baseline.Section("scriptLibraries").Add(new ProjectItem { Key = "脚本A", Data = new JsonObject { ["name"] = "脚本A", ["content"] = "v1" } });
        var master = DevicePackage("1#工位", "10.0.0.1", 1, 1000);
        master.Section("scriptLibraries").Add(new ProjectItem { Key = "脚本A", Data = new JsonObject { ["name"] = "脚本A", ["content"] = "v2" } });
        master.Section("alarmRules").Add(new ProjectItem
        {
            Key = "1#工位/不存在|1000",
            Data = new JsonObject { ["key"] = "1000", ["tagRef"] = "1#工位/不存在", ["type"] = "High", ["threshold"] = 10 }
        });
        var live = DevicePackage("1#工位", "10.0.0.1", 1, 1000);
        live.Section("scriptLibraries").Add(new ProjectItem { Key = "脚本A", Data = new JsonObject { ["name"] = "脚本A", ["content"] = "v1" } });

        var merged = ProjectSyncPlanner.Merge(baseline, master, live);
        var (dependencies, errors) = ProjectSyncPlanner.CollectDependencies(merged.Merged);
        Assert.Contains(dependencies, d => d.Kind == "tags" && d.Target == "1#工位/不存在" && !d.Satisfied);
        Assert.Contains(errors, e => e.Contains("依赖缺失") && e.Contains("1#工位/不存在"));
        var risks = ProjectSyncPlanner.BuildRisks(merged);
        Assert.Contains(risks, r => r.Level == "high" && r.Code == "script-calc");
        Assert.Contains(risks, r => r.Code == "alarm-rules");
    }

    private static async Task<JsonElement> Ok(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, text);
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    private static async Task<JsonElement> CreateBaseline(HttpClient admin, string key, string name, ProjectPackage package)
    {
        var response = await admin.PostAsJsonAsync("/api/project-sync/baselines", new { baselineKey = key, name, package = Json(package) });
        return await Ok(response);
    }

    [Fact]
    public async Task SyncFlow_ThreeWayLockConflictPublishReceiptsAndFailedSiteDoesNotAdvanceBaseline()
    {
        var site = new AuthorizationTests.Site();
        await site.InitializeAsync();
        using var admin = await site.ClientAsync("admin");

        var v1 = await CreateBaseline(admin, "vc-model", "吸尘器母版", DevicePackage("1#工位", "10.0.0.1", 1, 1000));
        Assert.Equal(1, v1.GetProperty("version").GetInt32());

        // 注册目标站：现场 IP/站号与母版不同（默认锁定），首次同步保留现场值并成功发布。
        var liveV1 = DevicePackage("1#工位", "10.0.0.50", 82, 1000);
        var registered = await Ok(await admin.PostAsJsonAsync("/api/project-sync/sites", new
        {
            siteId = "site-a", name = "A 车间测试站", baselineKey = "vc-model", livePackage = Json(liveV1)
        }));
        Assert.Equal("site-a", registered.GetProperty("siteId").GetString());
        var liveShaV1 = registered.GetProperty("liveSha256").GetString();

        var plan1 = await Ok(await admin.PostAsJsonAsync("/api/project-sync/plans/preview", new { siteId = "site-a" }));
        Assert.True(plan1.GetProperty("ready").GetBoolean());
        var lockedHost = FindChange(plan1, "devices", "1#工位", "host");
        Assert.Equal(("", "10.0.0.1", "10.0.0.50", "10.0.0.50"),
            (lockedHost.GetProperty("baseValue").GetString(), lockedHost.GetProperty("masterValue").GetString(),
             lockedHost.GetProperty("liveValue").GetString(), lockedHost.GetProperty("resultValue").GetString()));
        Assert.Equal("locked", lockedHost.GetProperty("outcome").GetString());
        Assert.True(lockedHost.GetProperty("locked").GetBoolean());
        var existingHostRow = FindChange(plan1, "devices", "1#工位", "stationNumber");
        Assert.Equal(("", "1", "82", "82"), (existingHostRow.GetProperty("baseValue").GetString(),
            existingHostRow.GetProperty("masterValue").GetString(), existingHostRow.GetProperty("liveValue").GetString(),
            existingHostRow.GetProperty("resultValue").GetString()));

        var published1 = await Ok(await admin.PostAsJsonAsync($"/api/project-sync/plans/{plan1.GetProperty("planId").GetString()}/publish", new { }));
        Assert.Equal("published", published1.GetProperty("receipt").GetProperty("status").GetString());
        Assert.True(published1.GetProperty("receipt").GetProperty("baselineAdvanced").GetBoolean());
        Assert.Equal(1, published1.GetProperty("site").GetProperty("appliedBaselineVersion").GetInt32());
        Assert.NotEqual(liveShaV1, published1.GetProperty("site").GetProperty("liveSha256").GetString());

        var receipt1Id = published1.GetProperty("receipt").GetProperty("receiptId").GetString()!;
        var packageText = await (await admin.GetAsync($"/api/project-sync/receipts/{receipt1Id}/package")).Content.ReadAsStringAsync();
        using (var envelope = JsonDocument.Parse(packageText))
        {
            Assert.Equal("site-a", envelope.RootElement.GetProperty("targetSite").GetString());
            Assert.Equal("vc-model", envelope.RootElement.GetProperty("baselineKey").GetString());
            Assert.Equal(1, envelope.RootElement.GetProperty("baselineVersion").GetInt32());
            Assert.Equal("10.0.0.50", envelope.RootElement.GetProperty("targetPackage").GetProperty("sections")
                .GetProperty("devices")[0].GetProperty("data").GetProperty("host").GetString());
            Assert.True(envelope.RootElement.GetProperty("dependencies").GetArrayLength() >= 0);
            Assert.True(envelope.RootElement.GetProperty("risks").GetArrayLength() > 0);
        }
        var snapshotResponse = await admin.GetAsync($"/api/project-sync/receipts/{receipt1Id}/snapshot");
        Assert.True(snapshotResponse.IsSuccessStatusCode);
        Assert.Contains("10.0.0.50", await snapshotResponse.Content.ReadAsStringAsync());

        // 母版 v2：锁定字段（IP/站号）保留现场，未锁定 pollIntervalMs 采用母版。
        var v2 = await CreateBaseline(admin, "vc-model", "吸尘器母版", DevicePackage("1#工位", "10.0.0.9", 9, 500));
        var plan2 = await Ok(await admin.PostAsJsonAsync("/api/project-sync/plans/preview", new { siteId = "site-a" }));
        Assert.Equal(2, plan2.GetProperty("baselineVersion").GetInt32());
        Assert.True(plan2.GetProperty("ready").GetBoolean());
        Assert.Equal("locked", FindChange(plan2, "devices", "1#工位", "host").GetProperty("outcome").GetString());
        var pollRow = FindChange(plan2, "devices", "1#工位", "pollIntervalMs");
        Assert.Equal(("1000", "500", "1000", "500"), (pollRow.GetProperty("baseValue").GetString(),
            pollRow.GetProperty("masterValue").GetString(), pollRow.GetProperty("liveValue").GetString(), pollRow.GetProperty("resultValue").GetString()));
        Assert.Equal("master-updated", pollRow.GetProperty("outcome").GetString());
        var published2 = await Ok(await admin.PostAsJsonAsync($"/api/project-sync/plans/{plan2.GetProperty("planId").GetString()}/publish", new { }));
        Assert.Equal("published", published2.GetProperty("receipt").GetProperty("status").GetString());
        Assert.Equal(2, published2.GetProperty("site").GetProperty("appliedBaselineVersion").GetInt32());
        var appliedShaBeforeFailure = published2.GetProperty("site").GetProperty("appliedBaselineSha256").GetString();

        // 母版 v3：现场也改了 pollIntervalMs → 三方分歧、未锁定冲突，保留现场 650 并阻断发布。
        await CreateBaseline(admin, "vc-model", "吸尘器母版", DevicePackage("1#工位", "10.0.0.8", 8, 850));
        var liveV3 = DevicePackage("1#工位", "10.0.0.50", 82, 650);
        var snapshot3 = await Ok(await admin.PostAsJsonAsync("/api/project-sync/sites/site-a/snapshot", new { package = Json(liveV3) }));
        var liveShaBeforeFailure = snapshot3.GetProperty("liveSha256").GetString();
        var plan3 = await Ok(await admin.PostAsJsonAsync("/api/project-sync/plans/preview", new { siteId = "site-a" }));
        Assert.False(plan3.GetProperty("ready").GetBoolean());
        var conflictRow = FindChange(plan3, "devices", "1#工位", "pollIntervalMs");
        Assert.Equal(("500", "850", "650", "650"), (conflictRow.GetProperty("baseValue").GetString(),
            conflictRow.GetProperty("masterValue").GetString(), conflictRow.GetProperty("liveValue").GetString(), conflictRow.GetProperty("resultValue").GetString()));
        Assert.True(conflictRow.GetProperty("conflict").GetBoolean());
        Assert.Equal(1, plan3.GetProperty("summary").GetProperty("conflicts").GetInt32());

        var failed = await Ok(await admin.PostAsJsonAsync($"/api/project-sync/plans/{plan3.GetProperty("planId").GetString()}/publish", new { }));
        Assert.Equal("failed", failed.GetProperty("receipt").GetProperty("status").GetString());
        Assert.False(failed.GetProperty("receipt").GetProperty("baselineAdvanced").GetBoolean());
        Assert.Contains("未就绪", failed.GetProperty("receipt").GetProperty("error").GetString());
        Assert.Equal(2, failed.GetProperty("site").GetProperty("appliedBaselineVersion").GetInt32());
        Assert.Equal(appliedShaBeforeFailure, failed.GetProperty("site").GetProperty("appliedBaselineSha256").GetString());
        Assert.Equal(liveShaBeforeFailure, failed.GetProperty("site").GetProperty("liveSha256").GetString());

        // 站点把 pollIntervalMs 加入锁定规则后：冲突消失、保留现场 650，发布成功并推进基线到 v3。
        var lockedSite = await Ok(await admin.PutAsJsonAsync("/api/project-sync/sites/site-a/locks", new { fields = new[] { "devices.pollIntervalMs" } }));
        Assert.Contains("devices.pollIntervalMs", lockedSite.GetProperty("lockedFields").EnumerateArray().Select(x => x.GetString()));
        var plan3b = await Ok(await admin.PostAsJsonAsync("/api/project-sync/plans/preview", new { siteId = "site-a" }));
        Assert.True(plan3b.GetProperty("ready").GetBoolean());
        var lockedPoll = FindChange(plan3b, "devices", "1#工位", "pollIntervalMs");
        Assert.Equal("locked", lockedPoll.GetProperty("outcome").GetString());
        Assert.Equal("650", lockedPoll.GetProperty("resultValue").GetString());
        var published3 = await Ok(await admin.PostAsJsonAsync($"/api/project-sync/plans/{plan3b.GetProperty("planId").GetString()}/publish", new { }));
        Assert.Equal("published", published3.GetProperty("receipt").GetProperty("status").GetString());
        Assert.Equal(3, published3.GetProperty("site").GetProperty("appliedBaselineVersion").GetInt32());

        // 预览后现场快照又变化：发布失败、写失败回执、基线仍停在 v3。
        await CreateBaseline(admin, "vc-model", "吸尘器母版", DevicePackage("1#工位", "10.0.0.7", 7, 700));
        var plan4 = await Ok(await admin.PostAsJsonAsync("/api/project-sync/plans/preview", new { siteId = "site-a" }));
        Assert.True(plan4.GetProperty("ready").GetBoolean());
        var liveV4 = DevicePackage("1#工位", "10.0.0.50", 82, 640);
        await Ok(await admin.PostAsJsonAsync("/api/project-sync/sites/site-a/snapshot", new { package = Json(liveV4) }));
        var stalePublish = await Ok(await admin.PostAsJsonAsync($"/api/project-sync/plans/{plan4.GetProperty("planId").GetString()}/publish", new { }));
        Assert.Equal("failed", stalePublish.GetProperty("receipt").GetProperty("status").GetString());
        Assert.False(stalePublish.GetProperty("receipt").GetProperty("baselineAdvanced").GetBoolean());
        Assert.Contains("现场快照已变化", stalePublish.GetProperty("receipt").GetProperty("error").GetString());
        Assert.Equal(3, stalePublish.GetProperty("site").GetProperty("appliedBaselineVersion").GetInt32());

        // 回执列表包含成功与失败记录；重复发布已发布计划返回 409；旧基线预览被拒绝。
        var receipts = await Ok(await admin.GetAsync("/api/project-sync/sites/site-a/receipts"));
        Assert.Contains(receipts.EnumerateArray(), r => r.GetProperty("status").GetString() == "published");
        Assert.Contains(receipts.EnumerateArray(), r => r.GetProperty("status").GetString() == "failed");
        var repeat = await admin.PostAsJsonAsync($"/api/project-sync/plans/{plan3b.GetProperty("planId").GetString()}/publish", new { });
        Assert.Equal(HttpStatusCode.Conflict, repeat.StatusCode);
        var oldBaseline = await admin.PostAsJsonAsync("/api/project-sync/plans/preview", new { siteId = "site-a", baselineId = v2.GetProperty("id").GetInt32() });
        Assert.Equal(HttpStatusCode.BadRequest, oldBaseline.StatusCode);

        // 非全局配置账号无权访问同步接口。
        using var operatorClient = await site.ClientAsync("opA");
        using var areaConfigurator = await site.ClientAsync("cfgA");
        Assert.Equal(HttpStatusCode.Forbidden, (await operatorClient.GetAsync("/api/project-sync/baselines")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await areaConfigurator.PostAsJsonAsync("/api/project-sync/baselines", new { baselineKey = "x", name = "x" })).StatusCode);
    }

    [Fact]
    public async Task SyncPreview_CreatesBaselineFromTemplateAndRejectsDisabledSitePublish()
    {
        var site = new AuthorizationTests.Site();
        await site.InitializeAsync();
        using var admin = await site.ClientAsync("admin");
        var created = await Ok(await admin.PostAsJsonAsync("/api/project-sync/baselines", new
        {
            baselineKey = "vacuum-cleaner", name = "吸尘器模板基线", packId = "vacuum-cleaner-test",
            parameters = new Dictionary<string, string>
            {
                ["stationName"] = "1#吸尘器测试台", ["productModel"] = "VC-1000", ["tagPrefix"] = "VC1-",
                ["deviceIp"] = "192.168.10.21", ["plcAddress"] = "1", ["plcBaseAddress"] = "100"
            }
        }));
        Assert.Equal("template", created.GetProperty("source").GetString());
        var baselineId = created.GetProperty("id").GetInt32();
        var detail = await Ok(await admin.GetAsync($"/api/project-sync/baselines/{baselineId}"));
        var package = detail.GetProperty("package");

        // 目标站现场直接使用基线（除锁定 IP 不同）；关闭试点后预览未就绪、发布失败且不推进基线。
        var live = DevicePackage("1#吸尘器测试台", "192.168.10.50", 1, 1000);
        await Ok(await admin.PostAsJsonAsync("/api/project-sync/sites", new
        {
            siteId = "site-offline", name = "未开放站点", baselineKey = "vacuum-cleaner",
            livePackage = Json(live), enabled = false
        }));
        var plan = await Ok(await admin.PostAsJsonAsync("/api/project-sync/plans/preview", new { siteId = "site-offline" }));
        Assert.False(plan.GetProperty("ready").GetBoolean());
        Assert.Contains(plan.GetProperty("errors").EnumerateArray(), e => e.GetString()!.Contains("站点未开放同步试点"));
        var published = await Ok(await admin.PostAsJsonAsync($"/api/project-sync/plans/{plan.GetProperty("planId").GetString()}/publish", new { }));
        Assert.Equal("failed", published.GetProperty("receipt").GetProperty("status").GetString());
        Assert.Null(published.GetProperty("site").GetProperty("appliedBaselineId").GetString() is null ? null : "x");
        Assert.Equal(JsonValueKind.Null, published.GetProperty("site").GetProperty("appliedBaselineId").ValueKind);

        // 开启试点后重新预览可发布；模板基线包含多个分区且生产现场 IP 保留。
        await Ok(await admin.PutAsJsonAsync("/api/project-sync/sites/site-offline/enabled", new { enabled = true }));
        var enabledPlan = await Ok(await admin.PostAsJsonAsync("/api/project-sync/plans/preview", new { siteId = "site-offline" }));
        Assert.True(enabledPlan.GetProperty("ready").GetBoolean());
        var done = await Ok(await admin.PostAsJsonAsync($"/api/project-sync/plans/{enabledPlan.GetProperty("planId").GetString()}/publish", new { }));
        Assert.Equal("published", done.GetProperty("receipt").GetProperty("status").GetString());
        Assert.Equal(1, done.GetProperty("site").GetProperty("appliedBaselineVersion").GetInt32());
        Assert.True(package.GetProperty("sections").TryGetProperty("screens", out _));
    }
}
