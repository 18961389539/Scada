using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Scada.Server.Projects;

namespace Scada.Server.Tests;

/// <summary>
/// B3-07 跨站同步：三方字段比较（B 上次母版 / N 新母版 / L 现场）、锁定字段保留现场、依赖与风险、
/// 站点注册/锁定/试点开关、预览、生成离线升级包、现场应用回执确认、重复导入幂等、
/// 锁定规则变化使旧计划失效、失败站不推进基线与离线包下载。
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

    private static async Task<JsonElement> Preview(HttpClient admin, string siteId) =>
        await Ok(await admin.PostAsJsonAsync("/api/project-sync/plans/preview", new { siteId }));

    private static async Task<JsonElement> Publish(HttpClient admin, string planId) =>
        await Ok(await admin.PostAsJsonAsync($"/api/project-sync/plans/{planId}/publish", new { }));

    private static async Task<JsonElement> Apply(HttpClient admin, string receiptId, object body) =>
        await Ok(await admin.PostAsJsonAsync($"/api/project-sync/receipts/{receiptId}/apply", body));

    /// <summary>预览 → 生成升级包 → 现场回执确认成功的完整流程，返回应用确认后的站点视图。</summary>
    private static async Task<JsonElement> PreviewPackageAndApply(HttpClient admin, string siteId)
    {
        var plan = await Preview(admin, siteId);
        Assert.True(plan.GetProperty("ready").GetBoolean(), plan.ToString());
        var published = await Publish(admin, plan.GetProperty("planId").GetString()!);
        var receipt = published.GetProperty("receipt");
        Assert.Equal("awaiting-apply", receipt.GetProperty("status").GetString());
        var applied = await Apply(admin, receipt.GetProperty("receiptId").GetString()!, new
        {
            siteId,
            baselineVersion = receipt.GetProperty("baselineVersion").GetInt32(),
            targetSha256 = receipt.GetProperty("targetSha256").GetString(),
            success = true
        });
        Assert.Equal("applied", applied.GetProperty("receipt").GetProperty("status").GetString());
        return applied.GetProperty("site");
    }

    [Fact]
    public async Task SyncFlow_PackageGenerationDoesNotAdvance_ApplyReceiptIsIdempotent_AndFailedApplyKeepsOriginalBaseline()
    {
        await using var site = new AuthorizationTests.Site();
        await site.InitializeAsync();
        using var admin = await site.ClientAsync("admin");

        var v1 = await CreateBaseline(admin, "vc-model", "吸尘器母版", DevicePackage("1#工位", "10.0.0.1", 1, 1000));
        Assert.Equal(1, v1.GetProperty("version").GetInt32());

        // 注册目标站：现场 IP/站号与母版不同（默认锁定），首次同步保留现场值。
        var liveV1 = DevicePackage("1#工位", "10.0.0.50", 82, 1000);
        var registered = await Ok(await admin.PostAsJsonAsync("/api/project-sync/sites", new
        {
            siteId = "site-a", name = "A 车间测试站", baselineKey = "vc-model", livePackage = Json(liveV1)
        }));
        Assert.Equal("site-a", registered.GetProperty("siteId").GetString());
        var liveShaV1 = registered.GetProperty("liveSha256").GetString();
        Assert.Equal("idle", registered.GetProperty("publishState").GetString());

        var plan1 = await Preview(admin, "site-a");
        Assert.True(plan1.GetProperty("ready").GetBoolean());
        var lockedHost = FindChange(plan1, "devices", "1#工位", "host");
        Assert.Equal(("", "10.0.0.1", "10.0.0.50", "10.0.0.50"),
            (lockedHost.GetProperty("baseValue").GetString(), lockedHost.GetProperty("masterValue").GetString(),
             lockedHost.GetProperty("liveValue").GetString(), lockedHost.GetProperty("resultValue").GetString()));
        Assert.Equal("locked", lockedHost.GetProperty("outcome").GetString());
        Assert.True(lockedHost.GetProperty("locked").GetBoolean());

        // 只生成离线升级包：已应用基线保持不变，现场快照保持不变，回执等待现场导入确认。
        var published1 = await Publish(admin, plan1.GetProperty("planId").GetString()!);
        var receipt1 = published1.GetProperty("receipt");
        var receipt1Id = receipt1.GetProperty("receiptId").GetString()!;
        var targetSha1 = receipt1.GetProperty("targetSha256").GetString()!;
        Assert.Equal("awaiting-apply", receipt1.GetProperty("status").GetString());
        Assert.False(receipt1.GetProperty("baselineAdvanced").GetBoolean());
        var siteAfterPackage1 = published1.GetProperty("site");
        Assert.Equal(JsonValueKind.Null, siteAfterPackage1.GetProperty("appliedBaselineId").ValueKind);
        Assert.Equal(JsonValueKind.Null, siteAfterPackage1.GetProperty("appliedBaselineVersion").ValueKind);
        Assert.Equal(liveShaV1, siteAfterPackage1.GetProperty("liveSha256").GetString());
        Assert.Equal("awaiting-apply", siteAfterPackage1.GetProperty("publishState").GetString());
        Assert.Equal(receipt1Id, siteAfterPackage1.GetProperty("pendingReceiptId").GetString());
        Assert.Equal(1, siteAfterPackage1.GetProperty("pendingBaselineVersion").GetInt32());
        Assert.Equal(targetSha1, siteAfterPackage1.GetProperty("pendingTargetSha256").GetString());
        var planAfterPackage1 = await Ok(await admin.GetAsync($"/api/project-sync/plans/{plan1.GetProperty("planId").GetString()}"));
        Assert.Equal("awaiting-apply", planAfterPackage1.GetProperty("status").GetString());

        var packageText = await (await admin.GetAsync($"/api/project-sync/receipts/{receipt1Id}/package")).Content.ReadAsStringAsync();
        using (var envelope = JsonDocument.Parse(packageText))
        {
            Assert.Equal("site-a", envelope.RootElement.GetProperty("targetSite").GetString());
            Assert.Equal("vc-model", envelope.RootElement.GetProperty("baselineKey").GetString());
            Assert.Equal(1, envelope.RootElement.GetProperty("baselineVersion").GetInt32());
            Assert.Equal(receipt1Id, envelope.RootElement.GetProperty("receiptId").GetString());
            Assert.Equal(targetSha1, envelope.RootElement.GetProperty("targetSha256").GetString());
            Assert.Equal("10.0.0.50", envelope.RootElement.GetProperty("targetPackage").GetProperty("sections")
                .GetProperty("devices")[0].GetProperty("data").GetProperty("host").GetString());
            Assert.True(envelope.RootElement.GetProperty("dependencies").GetArrayLength() >= 0);
            Assert.True(envelope.RootElement.GetProperty("risks").GetArrayLength() > 0);
        }
        var snapshotResponse = await admin.GetAsync($"/api/project-sync/receipts/{receipt1Id}/snapshot");
        Assert.True(snapshotResponse.IsSuccessStatusCode);
        Assert.Contains("10.0.0.50", await snapshotResponse.Content.ReadAsStringAsync());

        // 已生成升级包等待回执期间不能重复生成。
        var repeatPublish = await admin.PostAsJsonAsync($"/api/project-sync/plans/{plan1.GetProperty("planId").GetString()}/publish", new { });
        Assert.Equal(HttpStatusCode.Conflict, repeatPublish.StatusCode);

        // 现场回传应用回执（校验成功）：此时才推进已应用版本并更新现场快照。
        var applied1 = await Apply(admin, receipt1Id, new
        {
            receiptId = receipt1Id, siteId = "site-a", baselineVersion = 1, targetSha256 = targetSha1,
            success = true, appliedBy = "site-engineer"
        });
        Assert.False(applied1.GetProperty("duplicate").GetBoolean());
        var appliedReceipt1 = applied1.GetProperty("receipt");
        Assert.Equal("applied", appliedReceipt1.GetProperty("status").GetString());
        Assert.True(appliedReceipt1.GetProperty("baselineAdvanced").GetBoolean());
        Assert.Equal("site-engineer", appliedReceipt1.GetProperty("appliedBy").GetString());
        Assert.Equal(targetSha1, appliedReceipt1.GetProperty("appliedSha256").GetString());
        Assert.Equal(1, appliedReceipt1.GetProperty("applyAttempts").GetInt32());
        var siteApplied1 = applied1.GetProperty("site");
        Assert.Equal(1, siteApplied1.GetProperty("appliedBaselineVersion").GetInt32());
        Assert.Equal(plan1.GetProperty("baselineSha256").GetString(), siteApplied1.GetProperty("appliedBaselineSha256").GetString());
        Assert.Equal(targetSha1, siteApplied1.GetProperty("liveSha256").GetString());
        Assert.Equal("idle", siteApplied1.GetProperty("publishState").GetString());
        Assert.Equal(JsonValueKind.Null, siteApplied1.GetProperty("pendingReceiptId").ValueKind);
        var appliedSiteUpdatedTs = siteApplied1.GetProperty("updatedTs").GetInt64();

        // 同一回执重复导入：幂等返回 duplicate=true，不再更新站点、回执次数或时间。
        var duplicateApply = await Apply(admin, receipt1Id, new
        {
            receiptId = receipt1Id, siteId = "site-a", baselineVersion = 1, targetSha256 = targetSha1,
            success = true, appliedBy = "site-engineer"
        });
        Assert.True(duplicateApply.GetProperty("duplicate").GetBoolean());
        Assert.Equal("applied", duplicateApply.GetProperty("receipt").GetProperty("status").GetString());
        Assert.Equal(1, duplicateApply.GetProperty("receipt").GetProperty("applyAttempts").GetInt32());
        Assert.Equal(1, duplicateApply.GetProperty("site").GetProperty("appliedBaselineVersion").GetInt32());
        Assert.Equal(appliedSiteUpdatedTs, duplicateApply.GetProperty("site").GetProperty("updatedTs").GetInt64());
        var appliedAgain = await admin.PostAsJsonAsync($"/api/project-sync/receipts/{receipt1Id}/apply", new { success = false, error = "重复" });
        Assert.Equal(HttpStatusCode.Conflict, appliedAgain.StatusCode);
        var aliasDuplicate = await Ok(await admin.PostAsJsonAsync("/api/project-sync/receipts/apply", new
        {
            receiptId = receipt1Id, siteId = "site-a", baselineVersion = 1, targetSha256 = targetSha1, success = true
        }));
        Assert.True(aliasDuplicate.GetProperty("duplicate").GetBoolean());
        Assert.Equal(1, aliasDuplicate.GetProperty("site").GetProperty("appliedBaselineVersion").GetInt32());
        var missingReceiptId = await admin.PostAsJsonAsync("/api/project-sync/receipts/apply", new { success = true });
        Assert.Equal(HttpStatusCode.BadRequest, missingReceiptId.StatusCode);

        // 母版 v2：锁定字段（IP/站号）保留现场，未锁定 pollIntervalMs 采用母版。
        await CreateBaseline(admin, "vc-model", "吸尘器母版", DevicePackage("1#工位", "10.0.0.9", 9, 500));
        var plan2 = await Preview(admin, "site-a");
        Assert.Equal(2, plan2.GetProperty("baselineVersion").GetInt32());
        Assert.Equal(1, plan2.GetProperty("previousBaselineVersion").GetInt32());
        Assert.True(plan2.GetProperty("ready").GetBoolean());
        Assert.Equal("locked", FindChange(plan2, "devices", "1#工位", "host").GetProperty("outcome").GetString());
        var pollRow = FindChange(plan2, "devices", "1#工位", "pollIntervalMs");
        Assert.Equal(("1000", "500", "1000", "500"), (pollRow.GetProperty("baseValue").GetString(),
            pollRow.GetProperty("masterValue").GetString(), pollRow.GetProperty("liveValue").GetString(), pollRow.GetProperty("resultValue").GetString()));
        Assert.Equal("master-updated", pollRow.GetProperty("outcome").GetString());
        var published2 = await Publish(admin, plan2.GetProperty("planId").GetString()!);
        var receipt2 = published2.GetProperty("receipt");
        var receipt2Id = receipt2.GetProperty("receiptId").GetString()!;
        Assert.Equal("awaiting-apply", receipt2.GetProperty("status").GetString());
        Assert.Equal(1, published2.GetProperty("site").GetProperty("appliedBaselineVersion").GetInt32());
        Assert.Equal(targetSha1, published2.GetProperty("site").GetProperty("liveSha256").GetString());

        // 现场应用校验失败（目标摘要不一致）：记录失败、保留原基线与原现场快照，可重新应用同一升级包。
        var failedApply = await Apply(admin, receipt2Id, new
        {
            receiptId = receipt2Id, siteId = "site-a", baselineVersion = 2,
            targetSha256 = new string('0', 64), success = true, error = "现场导入后发现摘要不一致"
        });
        Assert.False(failedApply.GetProperty("duplicate").GetBoolean());
        var failedReceipt2 = failedApply.GetProperty("receipt");
        Assert.Equal("apply-failed", failedReceipt2.GetProperty("status").GetString());
        Assert.False(failedReceipt2.GetProperty("baselineAdvanced").GetBoolean());
        Assert.Contains("摘要", failedReceipt2.GetProperty("error").GetString());
        var siteAfterFailedApply = failedApply.GetProperty("site");
        Assert.Equal(1, siteAfterFailedApply.GetProperty("appliedBaselineVersion").GetInt32());
        Assert.Equal(targetSha1, siteAfterFailedApply.GetProperty("liveSha256").GetString());
        Assert.Equal("apply-failed", siteAfterFailedApply.GetProperty("publishState").GetString());
        Assert.Equal(receipt2Id, siteAfterFailedApply.GetProperty("pendingReceiptId").GetString());

        // 同一失败回执重复导入也不重复更新。
        var failedTs = siteAfterFailedApply.GetProperty("updatedTs").GetInt64();
        var duplicateFailed = await Apply(admin, receipt2Id, new
        {
            receiptId = receipt2Id, siteId = "site-a", baselineVersion = 2,
            targetSha256 = new string('0', 64), success = true, error = "现场导入后发现摘要不一致"
        });
        Assert.True(duplicateFailed.GetProperty("duplicate").GetBoolean());
        Assert.Equal(1, duplicateFailed.GetProperty("receipt").GetProperty("applyAttempts").GetInt32());
        Assert.Equal(failedTs, duplicateFailed.GetProperty("site").GetProperty("updatedTs").GetInt64());

        // 重新应用同一升级包并校验成功：推进到 v2（尝试次数累计为 2）。
        var retryApply2 = await Apply(admin, receipt2Id, new
        {
            receiptId = receipt2Id, siteId = "site-a", baselineVersion = 2,
            targetSha256 = receipt2.GetProperty("targetSha256").GetString(), success = true, appliedBy = "site-engineer"
        });
        Assert.False(retryApply2.GetProperty("duplicate").GetBoolean());
        Assert.Equal("applied", retryApply2.GetProperty("receipt").GetProperty("status").GetString());
        Assert.Equal(2, retryApply2.GetProperty("receipt").GetProperty("applyAttempts").GetInt32());
        Assert.True(retryApply2.GetProperty("receipt").GetProperty("baselineAdvanced").GetBoolean());
        Assert.Equal(2, retryApply2.GetProperty("site").GetProperty("appliedBaselineVersion").GetInt32());
        var targetSha2 = receipt2.GetProperty("targetSha256").GetString()!;
        Assert.Equal(targetSha2, retryApply2.GetProperty("site").GetProperty("liveSha256").GetString());
        var appliedShaBeforeFailure = retryApply2.GetProperty("site").GetProperty("appliedBaselineSha256").GetString();

        // 母版 v3：现场也改了 pollIntervalMs → 三方分歧、未锁定冲突，保留现场 650 并阻断发布。
        await CreateBaseline(admin, "vc-model", "吸尘器母版", DevicePackage("1#工位", "10.0.0.8", 8, 850));
        var liveV3 = DevicePackage("1#工位", "10.0.0.50", 82, 650);
        var snapshot3 = await Ok(await admin.PostAsJsonAsync("/api/project-sync/sites/site-a/snapshot", new { package = Json(liveV3) }));
        var liveShaBeforeFailure = snapshot3.GetProperty("liveSha256").GetString();
        var plan3 = await Preview(admin, "site-a");
        Assert.False(plan3.GetProperty("ready").GetBoolean());
        var conflictRow = FindChange(plan3, "devices", "1#工位", "pollIntervalMs");
        Assert.Equal(("500", "850", "650", "650"), (conflictRow.GetProperty("baseValue").GetString(),
            conflictRow.GetProperty("masterValue").GetString(), conflictRow.GetProperty("liveValue").GetString(), conflictRow.GetProperty("resultValue").GetString()));
        Assert.True(conflictRow.GetProperty("conflict").GetBoolean());
        Assert.Equal(1, plan3.GetProperty("summary").GetProperty("conflicts").GetInt32());

        var failed = await Publish(admin, plan3.GetProperty("planId").GetString()!);
        Assert.Equal("failed", failed.GetProperty("receipt").GetProperty("status").GetString());
        Assert.False(failed.GetProperty("receipt").GetProperty("baselineAdvanced").GetBoolean());
        Assert.Contains("未就绪", failed.GetProperty("receipt").GetProperty("error").GetString());
        Assert.Equal(2, failed.GetProperty("site").GetProperty("appliedBaselineVersion").GetInt32());
        Assert.Equal(appliedShaBeforeFailure, failed.GetProperty("site").GetProperty("appliedBaselineSha256").GetString());
        Assert.Equal(liveShaBeforeFailure, failed.GetProperty("site").GetProperty("liveSha256").GetString());

        // 站点把 pollIntervalMs 加入锁定规则后：冲突消失、保留现场 650，发布并确认后推进基线到 v3。
        var lockedSite = await Ok(await admin.PutAsJsonAsync("/api/project-sync/sites/site-a/locks", new { fields = new[] { "devices.pollIntervalMs" } }));
        Assert.Contains("devices.pollIntervalMs", lockedSite.GetProperty("lockedFields").EnumerateArray().Select(x => x.GetString()));
        var plan3b = await Preview(admin, "site-a");
        Assert.True(plan3b.GetProperty("ready").GetBoolean());
        Assert.Contains("devices.pollIntervalMs", plan3b.GetProperty("lockedFields").EnumerateArray().Select(x => x.GetString()));
        var lockedPoll = FindChange(plan3b, "devices", "1#工位", "pollIntervalMs");
        Assert.Equal("locked", lockedPoll.GetProperty("outcome").GetString());
        Assert.Equal("650", lockedPoll.GetProperty("resultValue").GetString());
        var published3 = await Publish(admin, plan3b.GetProperty("planId").GetString()!);
        var receipt3 = published3.GetProperty("receipt");
        Assert.Equal("awaiting-apply", receipt3.GetProperty("status").GetString());
        Assert.Equal(2, published3.GetProperty("site").GetProperty("appliedBaselineVersion").GetInt32());
        var applied3 = await Apply(admin, receipt3.GetProperty("receiptId").GetString()!, new
        {
            siteId = "site-a", baselineVersion = 3, targetSha256 = receipt3.GetProperty("targetSha256").GetString(), success = true
        });
        Assert.Equal(3, applied3.GetProperty("site").GetProperty("appliedBaselineVersion").GetInt32());

        // 预览后现场快照又变化：生成升级包失败、写失败回执、基线仍停在 v3。
        await CreateBaseline(admin, "vc-model", "吸尘器母版", DevicePackage("1#工位", "10.0.0.7", 7, 700));
        var plan4 = await Preview(admin, "site-a");
        Assert.True(plan4.GetProperty("ready").GetBoolean());
        var liveV4 = DevicePackage("1#工位", "10.0.0.50", 82, 640);
        await Ok(await admin.PostAsJsonAsync("/api/project-sync/sites/site-a/snapshot", new { package = Json(liveV4) }));
        var stalePublish = await Publish(admin, plan4.GetProperty("planId").GetString()!);
        Assert.Equal("failed", stalePublish.GetProperty("receipt").GetProperty("status").GetString());
        Assert.False(stalePublish.GetProperty("receipt").GetProperty("baselineAdvanced").GetBoolean());
        Assert.Contains("现场快照已变化", stalePublish.GetProperty("receipt").GetProperty("error").GetString());
        Assert.Equal(3, stalePublish.GetProperty("site").GetProperty("appliedBaselineVersion").GetInt32());

        // 回执列表包含等待/应用/失败记录；旧基线预览被拒绝。
        var receipts = await Ok(await admin.GetAsync("/api/project-sync/sites/site-a/receipts"));
        Assert.Contains(receipts.EnumerateArray(), r => r.GetProperty("status").GetString() == "applied");
        Assert.Contains(receipts.EnumerateArray(), r => r.GetProperty("status").GetString() == "failed");
        var oldBaseline = await admin.PostAsJsonAsync("/api/project-sync/plans/preview", new { siteId = "site-a", baselineId = v1.GetProperty("id").GetInt32() });
        Assert.Equal(HttpStatusCode.BadRequest, oldBaseline.StatusCode);

        // 非全局配置账号无权访问同步接口。
        using var operatorClient = await site.ClientAsync("opA");
        using var areaConfigurator = await site.ClientAsync("cfgA");
        Assert.Equal(HttpStatusCode.Forbidden, (await operatorClient.GetAsync("/api/project-sync/baselines")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await areaConfigurator.PostAsJsonAsync("/api/project-sync/baselines", new { baselineKey = "x", name = "x" })).StatusCode);
    }

    [Fact]
    public async Task LockRuleChange_InvalidatesOldPreviewPlanAndPendingPackage_RequiresRepreview()
    {
        await using var site = new AuthorizationTests.Site();
        await site.InitializeAsync();
        using var admin = await site.ClientAsync("admin");

        await CreateBaseline(admin, "lock-model", "锁定规则母版", DevicePackage("1#工位", "10.0.0.1", 1, 1000));
        var live = DevicePackage("1#工位", "10.0.0.50", 82, 1000);
        var registered = await Ok(await admin.PostAsJsonAsync("/api/project-sync/sites", new
        {
            siteId = "site-lock", name = "锁定验证站", baselineKey = "lock-model", livePackage = Json(live)
        }));

        // 第一次同步：先应用 v1，建立原基线。
        var appliedSite = await PreviewPackageAndApply(admin, "site-lock");
        Assert.Equal(1, appliedSite.GetProperty("appliedBaselineVersion").GetInt32());

        // 母版 v2（现场也改了 pollIntervalMs，原本会冲突）→ 预览计划。
        await CreateBaseline(admin, "lock-model", "锁定规则母版", DevicePackage("1#工位", "10.0.0.9", 9, 500));
        var liveV2 = DevicePackage("1#工位", "10.0.0.50", 82, 900);
        var snapshot2 = await Ok(await admin.PostAsJsonAsync("/api/project-sync/sites/site-lock/snapshot", new { package = Json(liveV2) }));
        var liveSha2 = snapshot2.GetProperty("liveSha256").GetString();
        var oldPlan = await Preview(admin, "site-lock");
        Assert.Equal("previewed", oldPlan.GetProperty("status").GetString());
        Assert.False(oldPlan.GetProperty("ready").GetBoolean());

        // 预览后工程师修改字段锁定规则：原预览计划立即失效，不能用旧合并结果发布。
        var locks1 = await Ok(await admin.PutAsJsonAsync("/api/project-sync/sites/site-lock/locks", new { fields = new[] { "devices.pollIntervalMs" } }));
        Assert.Equal("idle", locks1.GetProperty("publishState").GetString());
        var invalidatedPlan = await Ok(await admin.GetAsync($"/api/project-sync/plans/{oldPlan.GetProperty("planId").GetString()}"));
        Assert.Equal("invalidated", invalidatedPlan.GetProperty("status").GetString());
        Assert.False(invalidatedPlan.GetProperty("ready").GetBoolean());
        Assert.Contains(invalidatedPlan.GetProperty("errors").EnumerateArray(), e => e.GetString()!.Contains("锁定字段已变化"));

        var stalePublish = await Publish(admin, oldPlan.GetProperty("planId").GetString()!);
        Assert.Equal("failed", stalePublish.GetProperty("receipt").GetProperty("status").GetString());
        Assert.False(stalePublish.GetProperty("receipt").GetProperty("baselineAdvanced").GetBoolean());
        Assert.Contains("失效", stalePublish.GetProperty("receipt").GetProperty("error").GetString());
        Assert.Equal(1, stalePublish.GetProperty("site").GetProperty("appliedBaselineVersion").GetInt32());

        // 重新预览后冲突因锁定消失；生成升级包后仍未推进基线。
        var newPlan = await Preview(admin, "site-lock");
        Assert.True(newPlan.GetProperty("ready").GetBoolean());
        Assert.Equal("locked", FindChange(newPlan, "devices", "1#工位", "pollIntervalMs").GetProperty("outcome").GetString());
        var packaged = await Publish(admin, newPlan.GetProperty("planId").GetString()!);
        var pendingReceipt = packaged.GetProperty("receipt");
        var pendingReceiptId = pendingReceipt.GetProperty("receiptId").GetString()!;
        Assert.Equal("awaiting-apply", pendingReceipt.GetProperty("status").GetString());
        Assert.Equal(1, packaged.GetProperty("site").GetProperty("appliedBaselineVersion").GetInt32());
        Assert.Equal(liveSha2, packaged.GetProperty("site").GetProperty("liveSha256").GetString());

        // 待应用期间再次修改锁定规则：待应用升级包失效，旧回执不能再确认推进基线。
        var locks2 = await Ok(await admin.PutAsJsonAsync("/api/project-sync/sites/site-lock/locks", new { fields = new[] { "devices.pollIntervalMs", "devices.enabled" } }));
        Assert.Equal("idle", locks2.GetProperty("publishState").GetString());
        Assert.Equal(JsonValueKind.Null, locks2.GetProperty("pendingReceiptId").ValueKind);
        var supersededPlan = await Ok(await admin.GetAsync($"/api/project-sync/plans/{newPlan.GetProperty("planId").GetString()}"));
        Assert.Equal("superseded", supersededPlan.GetProperty("status").GetString());
        var receipts = await Ok(await admin.GetAsync("/api/project-sync/sites/site-lock/receipts"));
        Assert.Contains(receipts.EnumerateArray(), r => r.GetProperty("receiptId").GetString() == pendingReceiptId
            && r.GetProperty("status").GetString() == "superseded");
        var oldConfirm = await admin.PostAsJsonAsync($"/api/project-sync/receipts/{pendingReceiptId}/apply", new
        {
            siteId = "site-lock", baselineVersion = 2, targetSha256 = pendingReceipt.GetProperty("targetSha256").GetString(), success = true
        });
        Assert.Equal(HttpStatusCode.Conflict, oldConfirm.StatusCode);
        var sitesAfterOldConfirm = await Ok(await admin.GetAsync("/api/project-sync/sites"));
        Assert.Equal(1, sitesAfterOldConfirm.EnumerateArray().Single(s => s.GetProperty("siteId").GetString() == "site-lock")
            .GetProperty("appliedBaselineVersion").GetInt32());

        // 再次重新预览并生成升级包，现场回执确认成功后才推进到 v2。
        var finalSite = await PreviewPackageAndApply(admin, "site-lock");
        Assert.Equal(2, finalSite.GetProperty("appliedBaselineVersion").GetInt32());
        Assert.Equal("idle", finalSite.GetProperty("publishState").GetString());
    }

    [Fact]
    public async Task FailedDeviceKeepsOriginalBaseline_NextUpgradeUsesAppliedVersionAsThreeWayBase()
    {
        await using var site = new AuthorizationTests.Site();
        await site.InitializeAsync();
        using var admin = await site.ClientAsync("admin");

        var v1 = await CreateBaseline(admin, "device-model", "设备母版", DevicePackage("1#工位", "10.0.0.1", 1, 1000));
        await Ok(await admin.PostAsJsonAsync("/api/project-sync/sites", new
        {
            siteId = "site-3", name = "第3台设备", baselineKey = "device-model",
            livePackage = Json(DevicePackage("1#工位", "10.0.0.50", 82, 1000))
        }));
        var siteAfterV1 = await PreviewPackageAndApply(admin, "site-3");
        Assert.Equal(1, siteAfterV1.GetProperty("appliedBaselineVersion").GetInt32());
        var liveShaV1 = siteAfterV1.GetProperty("liveSha256").GetString();

        // v2：生成升级包但现场应用失败（例如第 3 台设备没有实际导入）→ 仍停留在 v1。
        await CreateBaseline(admin, "device-model", "设备母版", DevicePackage("1#工位", "10.0.0.9", 9, 500));
        var planV2 = await Preview(admin, "site-3");
        var packagedV2 = await Publish(admin, planV2.GetProperty("planId").GetString()!);
        var receiptV2 = packagedV2.GetProperty("receipt");
        var failedApply = await Apply(admin, receiptV2.GetProperty("receiptId").GetString()!, new
        {
            siteId = "site-3", baselineVersion = 2, targetSha256 = receiptV2.GetProperty("targetSha256").GetString(),
            success = false, error = "第 3 台设备未导入升级包"
        });
        Assert.Equal("apply-failed", failedApply.GetProperty("receipt").GetProperty("status").GetString());
        Assert.False(failedApply.GetProperty("receipt").GetProperty("baselineAdvanced").GetBoolean());
        Assert.Equal(1, failedApply.GetProperty("site").GetProperty("appliedBaselineVersion").GetInt32());
        Assert.Equal(liveShaV1, failedApply.GetProperty("site").GetProperty("liveSha256").GetString());

        // 升级到 v3：三方比较的基准 B 必须是现场实际已应用的 v1（1000），不能是未导入的 v2（500）。
        await CreateBaseline(admin, "device-model", "设备母版", DevicePackage("1#工位", "10.0.0.7", 7, 300));
        var planV3 = await Preview(admin, "site-3");
        Assert.True(planV3.GetProperty("ready").GetBoolean());
        Assert.Equal(v1.GetProperty("id").GetInt32(), planV3.GetProperty("previousBaselineId").GetInt32());
        Assert.Equal(1, planV3.GetProperty("previousBaselineVersion").GetInt32());
        var pollRow = FindChange(planV3, "devices", "1#工位", "pollIntervalMs");
        Assert.Equal(("1000", "300", "1000", "300"), (pollRow.GetProperty("baseValue").GetString(),
            pollRow.GetProperty("masterValue").GetString(), pollRow.GetProperty("liveValue").GetString(), pollRow.GetProperty("resultValue").GetString()));
        Assert.Equal("master-updated", pollRow.GetProperty("outcome").GetString());

        // 生成 v3 升级包会替代 v2 的待应用失败回执；旧回执失效，不能拿旧包推进基线。
        var packagedV3 = await Publish(admin, planV3.GetProperty("planId").GetString()!);
        var receiptV3 = packagedV3.GetProperty("receipt");
        Assert.Equal("awaiting-apply", receiptV3.GetProperty("status").GetString());
        Assert.Equal(1, packagedV3.GetProperty("site").GetProperty("appliedBaselineVersion").GetInt32());
        var oldReceipts = await Ok(await admin.GetAsync("/api/project-sync/sites/site-3/receipts"));
        Assert.Contains(oldReceipts.EnumerateArray(), r => r.GetProperty("receiptId").GetString() == receiptV2.GetProperty("receiptId").GetString()
            && r.GetProperty("status").GetString() == "superseded");
        var oldV2Confirm = await admin.PostAsJsonAsync($"/api/project-sync/receipts/{receiptV2.GetProperty("receiptId").GetString()}/apply", new
        {
            siteId = "site-3", baselineVersion = 2, targetSha256 = receiptV2.GetProperty("targetSha256").GetString(), success = true
        });
        Assert.Equal(HttpStatusCode.Conflict, oldV2Confirm.StatusCode);

        // v3 现场确认成功后才推进到 v3。
        var appliedV3 = await Apply(admin, receiptV3.GetProperty("receiptId").GetString()!, new
        {
            siteId = "site-3", baselineVersion = 3, targetSha256 = receiptV3.GetProperty("targetSha256").GetString(), success = true
        });
        Assert.Equal("applied", appliedV3.GetProperty("receipt").GetProperty("status").GetString());
        Assert.Equal(3, appliedV3.GetProperty("site").GetProperty("appliedBaselineVersion").GetInt32());
        Assert.Equal(receiptV3.GetProperty("targetSha256").GetString(), appliedV3.GetProperty("site").GetProperty("liveSha256").GetString());
    }

    [Fact]
    public async Task SyncPreview_CreatesBaselineFromTemplateAndRejectsDisabledSitePublish()
    {
        await using var site = new AuthorizationTests.Site();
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

        // 目标站现场直接使用基线（除锁定 IP 不同）；关闭试点后预览未就绪、生成升级包失败且不推进基线。
        var live = DevicePackage("1#吸尘器测试台", "192.168.10.50", 1, 1000);
        await Ok(await admin.PostAsJsonAsync("/api/project-sync/sites", new
        {
            siteId = "site-offline", name = "未开放站点", baselineKey = "vacuum-cleaner",
            livePackage = Json(live), enabled = false
        }));
        var plan = await Preview(admin, "site-offline");
        Assert.False(plan.GetProperty("ready").GetBoolean());
        Assert.Contains(plan.GetProperty("errors").EnumerateArray(), e => e.GetString()!.Contains("站点未开放同步试点"));
        var published = await Publish(admin, plan.GetProperty("planId").GetString()!);
        Assert.Equal("failed", published.GetProperty("receipt").GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, published.GetProperty("site").GetProperty("appliedBaselineId").ValueKind);

        // 开启试点后重新预览可生成升级包；现场回执确认成功后才推进到 v1。
        await Ok(await admin.PutAsJsonAsync("/api/project-sync/sites/site-offline/enabled", new { enabled = true }));
        var enabledPlan = await Preview(admin, "site-offline");
        Assert.True(enabledPlan.GetProperty("ready").GetBoolean());
        var done = await Publish(admin, enabledPlan.GetProperty("planId").GetString()!);
        var doneReceipt = done.GetProperty("receipt");
        Assert.Equal("awaiting-apply", doneReceipt.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, done.GetProperty("site").GetProperty("appliedBaselineId").ValueKind);
        var confirmed = await Apply(admin, doneReceipt.GetProperty("receiptId").GetString()!, new
        {
            siteId = "site-offline", baselineVersion = 1, targetSha256 = doneReceipt.GetProperty("targetSha256").GetString(), success = true
        });
        Assert.Equal("applied", confirmed.GetProperty("receipt").GetProperty("status").GetString());
        Assert.Equal(1, confirmed.GetProperty("site").GetProperty("appliedBaselineVersion").GetInt32());
        Assert.True(package.GetProperty("sections").TryGetProperty("screens", out _));
    }
}