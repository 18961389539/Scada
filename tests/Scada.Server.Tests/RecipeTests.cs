using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Data;
using Scada.Engine.Control;

namespace Scada.Server.Tests;

// 配方管理：模板/配方/版本、比较、上载、经控制闭环下发（整体预检查、整批复核、回读、部分失败明确报告）、权限、审计、工程包与回滚、重启中断。
public sealed class RecipeTests : IClassFixture<ControlTests.ControlSite>
{
    private readonly ControlTests.ControlSite _site;
    public RecipeTests(ControlTests.ControlSite site) => _site = site;
    private ControlTests.FakeCollector Collector => _site.Services.GetRequiredService<ControlTests.FakeCollector>();
    private void Set(int tagId, double value) => _site.Services.GetRequiredService<IRealtimeCache>().Set(new TagValue(tagId, value, TagQuality.Good, ScadaTime.NowMs()));
    private static string U() => Guid.NewGuid().ToString("N")[..5];
    private IDbContextFactory<ConfigDbContext> Db => _site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
    private IDbContextFactory<RuntimeDbContext> Runtime => _site.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();

    private static async Task<JsonElement> Ok(HttpResponseMessage r)
    {
        Assert.True(r.IsSuccessStatusCode, $"{r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
        return r.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.Accepted ? default : await r.Content.ReadFromJsonAsync<JsonElement>();
    }
    private async Task<int> TagAsync(HttpClient admin, string name)
    {
        // 站点夹具里已有 address=0 的可写测点，这里避开地址重叠；并发/多测试共享夹具时遇到随机地址冲突则重试。
        for (var attempt = 0; attempt < 50; attempt++)
        {
            var payload = new
            {
                deviceId = _site.DeviceA,
                name = name + U(),
                area = "HoldingRegister",
                address = Random.Shared.Next(2000, 30000) * 2,
                dataType = "Float",
                scale = 1.0,
                offset = 0.0,
                writable = true,
                archiveMode = "None",
                deadband = 0.0,
                archivePeriodSec = 600
            };
            var response = await admin.PostAsJsonAsync("/api/tags", payload);
            if (response.IsSuccessStatusCode)
                return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        }
        throw new InvalidOperationException("无法为测试测点分配不冲突的地址");
    }

    private async Task<(int Template, int Recipe, int[] Tags, string Name)> SetupAsync(HttpClient admin, bool dual = false, double[]? values = null)
    {
        var tags = new[] { await TagAsync(admin, "温度设定"), await TagAsync(admin, "压力设定"), await TagAsync(admin, "时间设定") };
        foreach (var t in tags) Set(t, 1);
        var name = "配方模板" + U();
        var template = await Ok(await admin.PostAsJsonAsync("/api/recipes/templates", new
        {
            name, areaId = _site.AreaA, dualApproval = dual,
            parameters = new object[]
            {
                new { key = "temp", name = "温度", tagId = tags[0], unit = "℃", min = 0, max = 200 },
                new { key = "press", name = "压力", tagId = tags[1], unit = "kPa", min = 0, max = 100 },
                new { key = "time", name = "时间", tagId = tags[2], unit = "s", min = 0, max = 1000 }
            }
        }));
        var tid = template.GetProperty("id").GetInt32();
        var v = values ?? [120, 50, 300];
        var recipe = await Ok(await admin.PostAsJsonAsync("/api/recipes", new
        {
            templateId = tid, name = "产品A", values = new[] { new { key = "temp", value = v[0] }, new { key = "press", value = v[1] }, new { key = "time", value = v[2] } }, note = "初版"
        }));
        var rid = recipe.GetProperty("recipe").GetProperty("id").GetInt32();
        await Ok(await admin.PostAsJsonAsync($"/api/recipes/{rid}/versions/1/publish", new { }));
        return (tid, rid, tags, name);
    }

    private async Task<JsonElement> WaitDownloadAsync(HttpClient c, int id)
    {
        await _site.Services.GetRequiredService<RecipeService>().WaitAsync(id);
        return await Ok(await c.GetAsync($"/api/recipes/downloads/{id}"));
    }

    [Fact]
    public async Task TemplatesRecipesVersionsCompareAndUploadAreValidatedAndAudited()
    {
        await using var runtime = await Runtime.CreateDbContextAsync();
        var admin = await _site.ClientAsync("admin"); var op = await _site.ClientAsync("opA"); var cfg = await _site.ClientAsync("cfgA");
        var tag = await TagAsync(admin, "校验");
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/recipes/templates", new { name = "坏" + U(), areaId = _site.AreaA, parameters = new[] { new { key = "1bad", name = "x", tagId = tag } } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/recipes/templates", new { name = "坏" + U(), areaId = _site.AreaA, parameters = new[] { new { key = "a", name = "x", tagId = tag, min = 5, max = 1 } } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/recipes/templates", new { name = "坏" + U(), areaId = _site.AreaA, parameters = new[] { new { key = "a", name = "x", tagId = _site.TagB + 99999 } } })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await op.PostAsJsonAsync("/api/recipes/templates", new { name = "无权" + U(), areaId = _site.AreaA, parameters = new[] { new { key = "a", name = "x", tagId = tag } } })).StatusCode);
        // 配置员不能把 B 区测点放进模板
        Assert.Equal(HttpStatusCode.Forbidden, (await cfg.PostAsJsonAsync("/api/recipes/templates", new { name = "越区" + U(), areaId = _site.AreaA, parameters = new[] { new { key = "a", name = "x", tagId = _site.TagB } } })).StatusCode);

        var (tid, rid, tags, _) = await SetupAsync(admin);
        // 越限、缺参数、多余参数都拒绝
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync($"/api/recipes/{rid}", new { templateId = tid, name = "产品A", version = 1, values = new[] { new { key = "temp", value = 999 }, new { key = "press", value = 1 }, new { key = "time", value = 1 } } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync($"/api/recipes/{rid}", new { templateId = tid, name = "产品A", version = 1, values = new[] { new { key = "temp", value = 1 } } })).StatusCode);
        var v2 = await Ok(await cfg.PutAsJsonAsync($"/api/recipes/{rid}", new { templateId = tid, name = "产品A", version = 1, note = "升温", values = new[] { new { key = "temp", value = 130 }, new { key = "press", value = 50 }, new { key = "time", value = 300 } } }));
        Assert.Equal(2, v2.GetProperty("recipe").GetProperty("version").GetInt32());
        Assert.Equal(HttpStatusCode.Conflict, (await cfg.PutAsJsonAsync($"/api/recipes/{rid}", new { templateId = tid, name = "产品A", version = 1, values = new[] { new { key = "temp", value = 1 }, new { key = "press", value = 1 }, new { key = "time", value = 1 } } })).StatusCode);
        var versions = await Ok(await op.GetAsync($"/api/recipes/{rid}/versions"));
        Assert.Equal(2, versions.GetArrayLength());
        Assert.Equal(120, versions[1].GetProperty("values")[0].GetProperty("value").GetDouble()); // 旧版本不可变

        var cmp = await Ok(await op.GetAsync($"/api/recipes/compare?left={rid}&leftVersion=1&right={rid}&rightVersion=2"));
        Assert.Equal(1, cmp.GetProperty("differences").GetInt32());
        Set(tags[0], 130); Set(tags[1], 50); Set(tags[2], 300);
        var live = await Ok(await op.GetAsync($"/api/recipes/compare?left={rid}&right=live"));
        Assert.Equal(0, live.GetProperty("differences").GetInt32());

        // 上载：操作员无配置权限；某个参数无有效值时拒绝；成功生成新配方
        Assert.Equal(HttpStatusCode.Forbidden, (await op.PostAsJsonAsync("/api/recipes/upload", new { templateId = tid, name = "现场" })).StatusCode);
        Set(tags[0], 130); Set(tags[1], 50);
        _site.Services.GetRequiredService<IRealtimeCache>().Set(new TagValue(tags[2], 0, TagQuality.Bad, ScadaTime.NowMs()));
        var bad = await cfg.PostAsJsonAsync("/api/recipes/upload", new { templateId = tid, name = "现场" });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode); Assert.Contains("时间", await bad.Content.ReadAsStringAsync());
        // 配置重载可能清空实时缓存（全量并行运行时偶发），上载前重新写入全部现场值。
        Set(tags[0], 130); Set(tags[1], 50); Set(tags[2], 2000); // 超出模板上限：如实上载并提示
        var up = await Ok(await cfg.PostAsJsonAsync("/api/recipes/upload", new { templateId = tid, name = "现场" + U() }));
        Assert.Equal("upload", up.GetProperty("recipe").GetProperty("source").GetString());
        Assert.NotEmpty(up.GetProperty("warnings").EnumerateArray());
        Set(tags[0], 130); Set(tags[1], 50); Set(tags[2], 2000);
        var upAgain = await Ok(await cfg.PostAsJsonAsync("/api/recipes/upload", new { templateId = tid, recipeId = rid }));
        Assert.Equal(3, upAgain.GetProperty("recipe").GetProperty("version").GetInt32());

        await using var db = await Db.CreateDbContextAsync();
        var log = await runtime.OperationLogs.AsNoTracking().Where(x => x.TargetType == "Recipe" && x.TargetId == rid.ToString() && x.Action.Contains("v2")).SingleAsync();
        Assert.Contains("130", log.Details);
    }

    [Fact]
    public async Task DownloadPrechecksAllParametersWritesThroughControlPipelineAndVerifiesReadback()
    {
        await using var runtime = await Runtime.CreateDbContextAsync();
        var admin = await _site.ClientAsync("admin"); var op = await _site.ClientAsync("opA"); var cfg = await _site.ClientAsync("cfgA");
        var (_, rid, tags, _) = await SetupAsync(admin);
        Assert.Equal(HttpStatusCode.Forbidden, (await cfg.PostAsJsonAsync($"/api/recipes/{rid}/download", new { version = 0, confirmed = true })).StatusCode); // 配置员无控制权
        Assert.Equal(HttpStatusCode.BadRequest, (await op.PostAsJsonAsync($"/api/recipes/{rid}/download", new { version = 0, confirmed = false })).StatusCode);

        // 第二个参数挂“禁止操作”牌：整体预检查不通过，一个参数都不写。
        var lockout = await Ok(await admin.PostAsJsonAsync("/api/control/lockouts", new { tagId = tags[1], kind = "NoOperate", reason = "检修" }));
        var check = await Ok(await op.PostAsJsonAsync($"/api/recipes/{rid}/check", new { version = 0 }));
        Assert.False(check.GetProperty("ok").GetBoolean());
        var rejected = await Ok(await op.DownloadRecipeAsync(rid, 0));
        Assert.Equal("Rejected", rejected.GetProperty("status").GetString());
        Assert.Contains("未下发任何参数", rejected.GetProperty("message").GetString());
        Assert.All(tags, t => Assert.Equal(0, Collector.Count(t)));
        await Ok(await admin.PostAsJsonAsync($"/api/control/lockouts/{lockout.GetProperty("id").GetInt32()}/remove", new { reason = "完成" }));

        // 控制策略限幅比配方范围更严：同样在预检查拦下
        await Ok(await admin.PutAsJsonAsync($"/api/control/points/{tags[0]}", new { requireConfirm = true, dualApproval = false, approvalTimeoutSec = 300, limitMin = 0, limitMax = 100, feedbackTimeoutMs = 10000 }));
        Assert.Equal("Rejected", (await Ok(await op.DownloadRecipeAsync(rid, 0))).GetProperty("status").GetString());
        await Ok(await admin.DeleteAsync($"/api/control/points/{tags[0]}"));
        foreach (var t in tags) Set(t, 1);

        var started = await Ok(await op.DownloadRecipeAsync(rid, 0));
        Assert.NotEqual("Pending", started.GetProperty("status").GetString());
        var done = await WaitDownloadAsync(op, started.GetProperty("id").GetInt32());
        Assert.Equal("Completed", done.GetProperty("status").GetString());
        Assert.Equal(3, done.GetProperty("written").GetInt32());
        Assert.All(done.GetProperty("results").EnumerateArray(), r => { Assert.Equal("done", r.GetProperty("status").GetString()); Assert.Equal(r.GetProperty("target").GetDouble(), r.GetProperty("readBack").GetDouble()); });
        Assert.True(done.GetProperty("results")[0].GetProperty("before").ValueKind == JsonValueKind.Number, done.GetRawText());
        Assert.Equal(1, done.GetProperty("results")[0].GetProperty("before").GetDouble());
        await using var db = await Db.CreateDbContextAsync();
        // 每个参数都走控制闭环并留下控制写入审计（来源为配方）
        var writes = await runtime.OperationLogs.AsNoTracking().Where(x => x.TagId == tags[0] && x.Action.StartsWith("控制写入")).ToListAsync();
        Assert.Contains(writes, x => x.Details!.Contains("Recipe") && x.Details.Contains("产品A"));
        Assert.True(await runtime.OperationLogs.AnyAsync(x => x.TargetType == "RecipeDownload" && x.Action.StartsWith("配方下发结束") && x.Result.StartsWith("完成")));
    }

    [Fact]
    public async Task PartialFailureStopsAndIsReportedClearly()
    {
        var admin = await _site.ClientAsync("admin"); var op = await _site.ClientAsync("opA");
        var (_, rid, tags, _) = await SetupAsync(admin);
        lock (Collector.Writes) Collector.Fail.Add(tags[1]);
        try
        {
            var started = await Ok(await op.DownloadRecipeAsync(rid, 0));
            var d = await WaitDownloadAsync(op, started.GetProperty("id").GetInt32());
            Assert.Equal("PartiallyApplied", d.GetProperty("status").GetString());
            var results = d.GetProperty("results");
            Assert.Equal("done", results[0].GetProperty("status").GetString());
            Assert.Equal("failed", results[1].GetProperty("status").GetString());
            Assert.Equal("skipped", results[2].GetProperty("status").GetString());
            Assert.Equal(0, Collector.Count(tags[2])); // 失败后不再继续写
            var message = d.GetProperty("message").GetString()!;
            Assert.Contains("部分下发", message); Assert.Contains("已写入 1/3", message); Assert.Contains("温度（原值", message);
        }
        finally { lock (Collector.Writes) Collector.Fail.Remove(tags[1]); }
    }

    [Fact]
    public async Task BatchDualApprovalRequiresAnotherOperator()
    {
        var admin = await _site.ClientAsync("admin"); var op = await _site.ClientAsync("opA"); var other = await _site.ClientAsync("watchA");
        var (_, rid, tags, _) = await SetupAsync(admin, dual: true);
        var pending = await Ok(await op.DownloadRecipeAsync(rid, 0));
        Assert.Equal("Pending", pending.GetProperty("status").GetString());
        Assert.All(tags, t => Assert.Equal(0, Collector.Count(t)));
        var approval = pending.GetProperty("approvalId").GetString();
        var list = await Ok(await other.GetAsync("/api/control/requests?status=Pending"));
        Assert.Contains(list.EnumerateArray(), x => x.GetProperty("request").GetProperty("id").GetString() == approval && x.GetProperty("recipe").GetProperty("recipeName").GetString() == "产品A");
        Assert.Equal(HttpStatusCode.Forbidden, (await op.PostAsJsonAsync($"/api/control/requests/{approval}/approve", new { comment = "自己批" })).StatusCode);
        await Ok(await other.PostAsJsonAsync($"/api/control/requests/{approval}/approve", new { comment = "核对无误" }));
        var d = await WaitDownloadAsync(op, pending.GetProperty("id").GetInt32());
        Assert.Equal("Completed", d.GetProperty("status").GetString());
        Assert.Equal("watchA", d.GetProperty("approvedBy").GetString());

        // 驳回：不写任何参数
        var again = await Ok(await op.DownloadRecipeAsync(rid, 0));
        var before = Collector.Count(tags[0]);
        await Ok(await other.PostAsJsonAsync($"/api/control/requests/{again.GetProperty("approvalId").GetString()}/reject", new { comment = "不对" }));
        var rejected = await Ok(await op.GetAsync($"/api/recipes/downloads/{again.GetProperty("id").GetInt32()}"));
        Assert.Equal("Rejected", rejected.GetProperty("status").GetString());
        Assert.Equal(before, Collector.Count(tags[0]));
    }

    [Fact]
    public async Task RecipesAreInProjectPackageAndRollBack()
    {
        var admin = await _site.ClientAsync("admin");
        var (tid, rid, _, name) = await SetupAsync(admin);
        var package = JsonNode.Parse(await (await admin.GetAsync("/api/project/export")).Content.ReadAsStringAsync())!.AsObject();
        var node = package["sections"]!["recipeTemplates"]!.AsArray().Single(x => x!["key"]!.GetValue<string>() == name)!["data"]!;
        Assert.DoesNotContain("tagId", node.ToJsonString());
        Assert.Contains("tagRef", node["parameters"]![0]!.ToJsonString());
        Assert.Equal(120, node["recipes"]![0]!["values"]![0]!["value"]!.GetValue<double>());

        var v1 = (await Ok(await admin.PostAsJsonAsync("/api/project/versions", new { note = "配方基线" + U() }))).GetProperty("id").GetInt32();
        await Ok(await admin.PutAsJsonAsync($"/api/recipes/{rid}", new { templateId = tid, name = "产品A", version = 1, values = new[] { new { key = "temp", value = 150 }, new { key = "press", value = 50 }, new { key = "time", value = 300 } } }));
        await Ok(await admin.PostAsJsonAsync("/api/recipes", new { templateId = tid, name = "产品B", values = new[] { new { key = "temp", value = 1 }, new { key = "press", value = 1 }, new { key = "time", value = 1 } } }));
        var diff = await Ok(await admin.GetAsync($"/api/project/diff?from={v1}&to=current"));
        Assert.Contains("recipeTemplates", diff.GetRawText());
        var impact = await Ok(await admin.PostAsync($"/api/project/versions/{v1}/rollback/preview", null));
        await Ok(await admin.PostAsJsonAsync($"/api/project/versions/{v1}/rollback", new { baseSha = impact.GetProperty("baseSha").GetString(), previewToken = impact.GetProperty("previewToken").GetString() }));
        await using var db = await Db.CreateDbContextAsync();
        var recipe = await db.Recipes.AsNoTracking().SingleAsync(x => x.Id == rid);
        Assert.Equal(3, recipe.CurrentVersion); // 回滚追加新版本，历史保留
        var current = await db.RecipeVersions.AsNoTracking().SingleAsync(x => x.RecipeId == rid && x.Version == 3);
        Assert.Contains("120", current.ValuesJson); Assert.Equal("project", current.Source);
        Assert.False(await db.Recipes.AnyAsync(x => x.TemplateId == tid && x.Name == "产品B"));
    }

    [Fact]
    public async Task RunningDownloadIsMarkedInterruptedAfterRestart()
    {
        int stale;
        await using (var runtimeDb = await Runtime.CreateDbContextAsync())
        {
            var orphan = new RecipeDownload
            {
                RecipeId = 0, RecipeName = "崩溃配方", Version = 1, AreaId = _site.AreaA, Status = RecipeDownloadStatus.Running, RequestedBy = "admin", CreatedTs = ScadaTime.NowMs(), Written = 1,
                ResultsJson = JsonSerializer.Serialize(new[] { new RecipeParameterResult { Key = "a", Name = "甲", Status = "done", Target = 1 }, new RecipeParameterResult { Key = "b", Name = "乙", Target = 2 } }, RecipeService.Json)
            };
            runtimeDb.RecipeDownloads.Add(orphan);
            await runtimeDb.SaveChangesAsync();
            stale = orphan.Id;
        }
        await _site.RestartAsync();
        RecipeDownload? d = null;
        for (var i = 0; i < 50; i++)
        {
            await using var after = await Runtime.CreateDbContextAsync();
            d = await after.RecipeDownloads.AsNoTracking().SingleAsync(x => x.Id == stale);
            if (d.Status != RecipeDownloadStatus.Running) break;
            await Task.Delay(100);
        }
        Assert.Equal(RecipeDownloadStatus.PartiallyApplied, d!.Status);
        Assert.Contains("中断", d.Message); Assert.Contains("不会自动续发", d.Message);
        Assert.Contains("\"skipped\"", d.ResultsJson);
    }


    [Fact]
    public async Task UploadRejectsSimulatedLiveValuesUnlessExplicitlyConfirmed()
    {
        var admin = await _site.ClientAsync("admin");
        var cfg = await _site.ClientAsync("cfgA");
        var (tid, rid, tags, _) = await SetupAsync(admin);
        Set(tags[0], 130); Set(tags[1], 50); Set(tags[2], 300);
        _site.Services.GetRequiredService<IRealtimeCache>().Set(new TagValue(tags[0], 130, TagQuality.Good, ScadaTime.NowMs(), Simulated: true));
        var refused = await cfg.PostAsJsonAsync("/api/recipes/upload", new { templateId = tid, name = "仿真上载" + U() });
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        var body = await refused.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("recipe.simulated", body.GetProperty("code").GetString());
        Assert.Contains("温度", body.GetProperty("message").GetString());
        var confirmed = await Ok(await cfg.PostAsJsonAsync("/api/recipes/upload", new { templateId = tid, name = "仿真上载" + U(), confirmSimulated = true }));
        Assert.Equal("upload", confirmed.GetProperty("recipe").GetProperty("source").GetString());
        Assert.Contains("仿真", confirmed.GetProperty("recipe").GetProperty("note").GetString());
        _ = rid;
    }

    [Fact]
    public async Task ConfirmationAcceptsFieldDriftWithinParameterTolerance()
    {
        var admin = await _site.ClientAsync("admin");
        var (_, rid, tags, _) = await SetupAsync(admin);
        var check = await Ok(await admin.PostAsJsonAsync($"/api/recipes/{rid}/check", new { version = 0 }));
        Set(tags[0], 1.2);
        var started = await Ok(await admin.PostAsJsonAsync($"/api/recipes/{rid}/download",
            new { version = 0, confirmed = true, challenge = check.GetProperty("confirmationChallenge").GetString() }));
        var d = await WaitDownloadAsync(admin, started.GetProperty("id").GetInt32());
        Assert.Equal("Completed", d.GetProperty("status").GetString());
    }

    [Fact]
    public async Task DownloadsAttentionFilterReturnsOnlyPartialOrFailedWrites()
    {
        var admin = await _site.ClientAsync("admin");
        var (tid, rid, _, _) = await SetupAsync(admin);
        var started = await Ok(await admin.DownloadRecipeAsync(rid, 0));
        Assert.Equal("Completed", (await WaitDownloadAsync(admin, started.GetProperty("id").GetInt32())).GetProperty("status").GetString());
        await using (var runtime = await Runtime.CreateDbContextAsync())
        {
            runtime.RecipeDownloads.Add(new RecipeDownload
            {
                RecipeId = rid, RecipeName = "产品A", Version = 1, TemplateId = tid, AreaId = _site.AreaA,
                Status = RecipeDownloadStatus.PartiallyApplied, RequestedBy = "admin", CreatedTs = ScadaTime.NowMs(), Written = 1,
                ResultsJson = JsonSerializer.Serialize(new List<RecipeParameterResult>
                {
                    new() { Key = "temp", Name = "温度", TagId = _site.TagA, Target = 120, Status = "unknown", Message = "结果未知" }
                }, RecipeService.Json)
            });
            await runtime.SaveChangesAsync();
        }
        var attention = await Ok(await admin.GetAsync($"/api/recipes/downloads?attentionOnly=true&recipeId={rid}"));
        Assert.Single(attention.EnumerateArray());
        Assert.Equal("PartiallyApplied", attention[0].GetProperty("status").GetString());
        Assert.Equal(1, attention[0].GetProperty("unknownCount").GetInt32());
        var all = await Ok(await admin.GetAsync($"/api/recipes/downloads?recipeId={rid}"));
        Assert.Equal(2, all.GetArrayLength());
    }

    [Fact]
    public async Task NeverPublishedRecipeIsBadRequestAndRetiredRecipeIsConflict()
    {
        var admin = await _site.ClientAsync("admin");
        var tag = await TagAsync(admin, "未发布配方");
        var template = await Ok(await admin.PostAsJsonAsync("/api/recipes/templates", new
        {
            name = "未发布模板" + U(), areaId = _site.AreaA, dualApproval = false,
            parameters = new[] { new { key = "temp", name = "温度", tagId = tag, unit = "℃", min = 0, max = 200 } }
        }));
        var recipe = await Ok(await admin.PostAsJsonAsync("/api/recipes", new
        {
            templateId = template.GetProperty("id").GetInt32(), name = "未发布配方" + U(),
            values = new[] { new { key = "temp", value = 100 } }, note = ""
        }));
        var rid = recipe.GetProperty("recipe").GetProperty("id").GetInt32();
        Assert.Equal(HttpStatusCode.BadRequest,
            (await admin.PostAsJsonAsync($"/api/recipes/{rid}/download", new { version = 0, confirmed = true })).StatusCode);
        await Ok(await admin.PostAsJsonAsync($"/api/recipes/{rid}/versions/1/publish", new { }));
        var started = await Ok(await admin.DownloadRecipeAsync(rid, 0));
        Assert.Equal("Completed", (await WaitDownloadAsync(admin, started.GetProperty("id").GetInt32())).GetProperty("status").GetString());
        await Ok(await admin.PostAsJsonAsync($"/api/recipes/{rid}/retire", new { }));
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DownloadRecipeAsync(rid, 0)).StatusCode);
    }

    [Fact]
    public async Task CheckExposesToleranceLastDownloadAndStructuredRefusals()
    {
        var admin = await _site.ClientAsync("admin");
        var (_, rid, tags, _) = await SetupAsync(admin);
        var initial = await Ok(await admin.PostAsJsonAsync($"/api/recipes/{rid}/check", new { version = 0 }));
        Assert.Equal(JsonValueKind.Null, initial.GetProperty("lastDownload").ValueKind);
        var initialTemp = initial.GetProperty("parameters").EnumerateArray().Single(x => x.GetProperty("key").GetString() == "temp");
        Assert.Equal(JsonValueKind.Null, initialTemp.GetProperty("lastValue").ValueKind);
        Assert.Equal(0, initialTemp.GetProperty("refusalItems").GetArrayLength());
        Assert.True(initialTemp.GetProperty("currentTolerance").GetDouble() > 0);

        var lockout = await Ok(await admin.PostAsJsonAsync("/api/control/lockouts", new { tagId = tags[1], kind = "NoOperate", reason = "检修" }));
        var blocked = await Ok(await admin.PostAsJsonAsync($"/api/recipes/{rid}/check", new { version = 0 }));
        Assert.False(blocked.GetProperty("ok").GetBoolean());
        var blockedPress = blocked.GetProperty("parameters").EnumerateArray().Single(x => x.GetProperty("key").GetString() == "press");
        Assert.Contains(blockedPress.GetProperty("refusalItems").EnumerateArray(), item => item.GetProperty("code").GetString() == "lockout.noOperate");
        await Ok(await admin.PostAsJsonAsync($"/api/control/lockouts/{lockout.GetProperty("id").GetInt32()}/remove", new { reason = "完成" }));

        var started = await Ok(await admin.DownloadRecipeAsync(rid, 0));
        Assert.Equal("Completed", (await WaitDownloadAsync(admin, started.GetProperty("id").GetInt32())).GetProperty("status").GetString());
        var after = await Ok(await admin.PostAsJsonAsync($"/api/recipes/{rid}/check", new { version = 0 }));
        Assert.NotEqual(JsonValueKind.Null, after.GetProperty("lastDownload").ValueKind);
        Assert.Equal(started.GetProperty("id").GetInt32(), after.GetProperty("lastDownload").GetProperty("id").GetInt32());
        var afterTemp = after.GetProperty("parameters").EnumerateArray().Single(x => x.GetProperty("key").GetString() == "temp");
        Assert.Equal(120, afterTemp.GetProperty("lastValue").GetDouble());
    }

    [Fact]
    public async Task DownloadRejectsWhenFieldValueChangedBeyondToleranceAfterConfirmation()
    {
        var admin = await _site.ClientAsync("admin");
        var (_, rid, tags, _) = await SetupAsync(admin);
        var check = await Ok(await admin.PostAsJsonAsync($"/api/recipes/{rid}/check", new { version = 0 }));
        Set(tags[0], 100);
        var d = await Ok(await admin.PostAsJsonAsync($"/api/recipes/{rid}/download",
            new { version = 0, confirmed = true, challenge = check.GetProperty("confirmationChallenge").GetString() }));
        Assert.Equal("Rejected", d.GetProperty("status").GetString());
        Assert.Contains("核对结果已变化", d.GetProperty("message").GetString());
        Assert.Equal(0, Collector.Count(tags[0]));
    }

    [Fact]
    public async Task PartialDownloadCanBeVerifiedOnceWithCountsAndCheckedTime()
    {
        var admin = await _site.ClientAsync("admin"); var op = await _site.ClientAsync("opA");
        var (_, rid, tags, _) = await SetupAsync(admin);
        lock (Collector.Writes) Collector.Fail.Add(tags[1]);
        try
        {
            var started = await Ok(await op.DownloadRecipeAsync(rid, 0));
            var d = await WaitDownloadAsync(op, started.GetProperty("id").GetInt32());
            Assert.Equal("PartiallyApplied", d.GetProperty("status").GetString());
            Assert.Equal(1, d.GetProperty("doneCount").GetInt32());
            Assert.Equal(1, d.GetProperty("failedCount").GetInt32());
            Assert.True(d.GetProperty("needsFieldCheck").GetBoolean());
            Assert.NotEqual(JsonValueKind.Null, d.GetProperty("results")[0].GetProperty("checkedTs").ValueKind);
            var id = d.GetProperty("id").GetInt32();
            var missingNote = await op.PostAsJsonAsync($"/api/recipes/downloads/{id}/verify", new { result = 2, note = "" });
            Assert.Equal(HttpStatusCode.BadRequest, missingNote.StatusCode);
            var verified = await Ok(await op.PostAsJsonAsync($"/api/recipes/downloads/{id}/verify", new { result = 2, note = "已按现场恢复压力" }));
            Assert.Equal("Adjusted", verified.GetProperty("verifyResult").GetString());
            Assert.False(string.IsNullOrWhiteSpace(verified.GetProperty("verifiedBy").GetString()));
            Assert.NotEqual(JsonValueKind.Null, verified.GetProperty("verifiedTs").ValueKind);
            var again = await op.PostAsJsonAsync($"/api/recipes/downloads/{id}/verify", new { result = 1 });
            Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        }
        finally { lock (Collector.Writes) Collector.Fail.Remove(tags[1]); }
    }

    [Fact]
    public async Task UnresolvedVerificationStaysOpenAndNextShiftCanAppendWithoutOverwriting()
    {
        var admin = await _site.ClientAsync("admin"); var op = await _site.ClientAsync("opA");
        var (_, rid, tags, _) = await SetupAsync(admin);
        lock (Collector.Writes) Collector.Fail.Add(tags[1]);
        try
        {
            var started = await Ok(await op.DownloadRecipeAsync(rid, 0));
            var d = await WaitDownloadAsync(op, started.GetProperty("id").GetInt32());
            var id = d.GetProperty("id").GetInt32();
            Assert.Equal("PartiallyApplied", d.GetProperty("status").GetString());

            var unresolved = await Ok(await op.PostAsJsonAsync($"/api/recipes/downloads/{id}/verify", new { result = 3, note = "现场仍有偏差" }));
            Assert.Equal("Unresolved", unresolved.GetProperty("verifyResult").GetString());
            Assert.Equal(JsonValueKind.Null, unresolved.GetProperty("verifyResolvedTs").ValueKind);
            Assert.True(unresolved.GetProperty("needsVerification").GetBoolean());
            Assert.Single(unresolved.GetProperty("verifications").EnumerateArray());
            var attention = await Ok(await admin.GetAsync($"/api/recipes/downloads?attentionOnly=true&recipeId={rid}"));
            Assert.Contains(attention.EnumerateArray(), x => x.GetProperty("id").GetInt32() == id);

            var pending = await Ok(await op.PostAsJsonAsync($"/api/recipes/downloads/{id}/verify", new { result = 4, note = "下一班再核实" }));
            Assert.Equal("Pending", pending.GetProperty("verifyResult").GetString());
            Assert.Equal(JsonValueKind.Null, pending.GetProperty("verifyResolvedTs").ValueKind);
            Assert.Equal(2, pending.GetProperty("verifications").GetArrayLength());
            Assert.Contains(pending.GetProperty("verifications").EnumerateArray(), x => x.GetProperty("note").GetString() == "现场仍有偏差");
            Assert.Contains(pending.GetProperty("verifications").EnumerateArray(), x => x.GetProperty("note").GetString() == "下一班再核实");

            var matched = await Ok(await op.PostAsJsonAsync($"/api/recipes/downloads/{id}/verify", new { result = 1, note = "现场确认一致" }));
            Assert.NotEqual(JsonValueKind.Null, matched.GetProperty("verifyResolvedTs").ValueKind);
            Assert.False(matched.GetProperty("needsVerification").GetBoolean());
            Assert.Equal(3, matched.GetProperty("verifications").GetArrayLength());
            attention = await Ok(await admin.GetAsync($"/api/recipes/downloads?attentionOnly=true&recipeId={rid}"));
            Assert.DoesNotContain(attention.EnumerateArray(), x => x.GetProperty("id").GetInt32() == id);
            Assert.Equal(HttpStatusCode.Conflict, (await op.PostAsJsonAsync($"/api/recipes/downloads/{id}/verify", new { result = 1 })).StatusCode);
        }
        finally { lock (Collector.Writes) Collector.Fail.Remove(tags[1]); }
    }

    [Fact]
    public async Task MatchedVerificationRequiresBasisWhenReadBackMissing()
    {
        var admin = await _site.ClientAsync("admin"); var op = await _site.ClientAsync("opA");
        var (_, rid, tags, _) = await SetupAsync(admin);
        lock (Collector.Writes) Collector.Fail.Add(tags[1]);
        try
        {
            var started = await Ok(await op.DownloadRecipeAsync(rid, 0));
            var id = (await WaitDownloadAsync(op, started.GetProperty("id").GetInt32())).GetProperty("id").GetInt32();
            var rejected = await op.PostAsJsonAsync($"/api/recipes/downloads/{id}/verify", new { result = 1 });
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
            Assert.Contains("核对依据", await rejected.Content.ReadAsStringAsync());
            var accepted = await Ok(await op.PostAsJsonAsync($"/api/recipes/downloads/{id}/verify", new { result = 1, note = "现场表读数与目标一致" }));
            Assert.Equal("Matched", accepted.GetProperty("verifyResult").GetString());
            Assert.NotEqual(JsonValueKind.Null, accepted.GetProperty("verifyResolvedTs").ValueKind);
        }
        finally { lock (Collector.Writes) Collector.Fail.Remove(tags[1]); }
    }

    [Fact]
    public async Task CompareReportsUnitAndTagBindingChanges()
    {
        var admin = await _site.ClientAsync("admin");
        var (tid, rid, tags, name) = await SetupAsync(admin);
        var newTag = await TagAsync(admin, "新温度测点");
        var templates = await Ok(await admin.GetAsync("/api/recipes/templates"));
        var revision = templates.EnumerateArray().Single(x => x.GetProperty("id").GetInt32() == tid).GetProperty("revision").GetInt64();
        await Ok(await admin.PutAsJsonAsync($"/api/recipes/templates/{tid}", new
        {
            name, areaId = _site.AreaA, description = (string?)null, dualApproval = false, revision, unitId = (int?)null,
            parameters = new object[]
            {
                new { key = "temp", name = "温度", tagId = newTag, unit = "K", min = 0, max = 200 },
                new { key = "press", name = "压力", tagId = tags[1], unit = "kPa", min = 0, max = 100 },
                new { key = "time", name = "时间", tagId = tags[2], unit = "s", min = 0, max = 1000 }
            }
        }));
        var v2 = await Ok(await admin.PutAsJsonAsync($"/api/recipes/{rid}", new
        {
            templateId = tid, name = "产品A", version = 1, note = "模板改为 K 与新的温度测点",
            values = new[] { new { key = "temp", value = 120 }, new { key = "press", value = 50 }, new { key = "time", value = 300 } }
        }));
        Assert.Equal(2, v2.GetProperty("recipe").GetProperty("version").GetInt32());
        var cmp = await Ok(await admin.GetAsync($"/api/recipes/compare?left={rid}&leftVersion=1&right={rid}&rightVersion=2"));
        var temp = cmp.GetProperty("rows").EnumerateArray().Single(x => x.GetProperty("key").GetString() == "temp");
        Assert.Equal("℃", temp.GetProperty("leftUnit").GetString());
        Assert.Equal("K", temp.GetProperty("rightUnit").GetString());
        Assert.Equal(tags[0], temp.GetProperty("leftTagId").GetInt32());
        Assert.Equal(newTag, temp.GetProperty("rightTagId").GetInt32());
        Assert.True(temp.GetProperty("different").GetBoolean());
    }

    [Fact]
    public async Task CompletedDownloadRejectsFieldVerification()
    {
        var admin = await _site.ClientAsync("admin");
        var (_, rid, _, _) = await SetupAsync(admin);
        var started = await Ok(await admin.DownloadRecipeAsync(rid, 0));
        var d = await WaitDownloadAsync(admin, started.GetProperty("id").GetInt32());
        Assert.Equal("Completed", d.GetProperty("status").GetString());
        Assert.False(d.GetProperty("needsFieldCheck").GetBoolean());
        var verify = await admin.PostAsJsonAsync($"/api/recipes/downloads/{d.GetProperty("id").GetInt32()}/verify", new { result = 1 });
        Assert.Equal(HttpStatusCode.Conflict, verify.StatusCode);
    }

    [Fact]
    public async Task DraftVersionCannotBeDownloadedUntilPublished()
    {
        var admin = await _site.ClientAsync("admin");
        var (tid, rid, _, _) = await SetupAsync(admin);
        var v2 = await Ok(await admin.PutAsJsonAsync($"/api/recipes/{rid}", new
        {
            templateId = tid, name = "产品A", version = 1, note = "草稿",
            values = new[] { new { key = "temp", value = 130 }, new { key = "press", value = 50 }, new { key = "time", value = 300 } }
        }));
        Assert.Equal(2, v2.GetProperty("recipe").GetProperty("version").GetInt32());
        Assert.Equal(1, v2.GetProperty("recipe").GetProperty("publishedVersion").GetInt32());
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DownloadRecipeAsync(rid, 2)).StatusCode);
        var started = await Ok(await admin.DownloadRecipeAsync(rid, 0));
        var done = await WaitDownloadAsync(admin, started.GetProperty("id").GetInt32());
        Assert.Equal("Completed", done.GetProperty("status").GetString());
    }

    [Fact]
    public async Task PublishRetireRestoreLifecycle()
    {
        var admin = await _site.ClientAsync("admin");
        var (tid, rid, _, _) = await SetupAsync(admin);
        await Ok(await admin.PutAsJsonAsync($"/api/recipes/{rid}", new
        {
            templateId = tid, name = "产品A", version = 1, note = "v2",
            values = new[] { new { key = "temp", value = 130 }, new { key = "press", value = 50 }, new { key = "time", value = 300 } }
        }));
        var published = await Ok(await admin.PostAsJsonAsync($"/api/recipes/{rid}/versions/2/publish", new { }));
        Assert.Equal(2, published.GetProperty("publishedVersion").GetInt32());
        var started = await Ok(await admin.DownloadRecipeAsync(rid, 0));
        Assert.Equal("Completed", (await WaitDownloadAsync(admin, started.GetProperty("id").GetInt32())).GetProperty("status").GetString());
        var retired = await Ok(await admin.PostAsJsonAsync($"/api/recipes/{rid}/retire", new { }));
        Assert.Equal(JsonValueKind.Null, retired.GetProperty("publishedVersion").ValueKind);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DownloadRecipeAsync(rid, 0)).StatusCode);
        var restored = await Ok(await admin.PostAsJsonAsync($"/api/recipes/{rid}/versions/1/restore", new { }));
        Assert.Equal(3, restored.GetProperty("version").GetInt32());
        Assert.Equal("Draft", restored.GetProperty("versionStatus").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DownloadRecipeAsync(rid, 0)).StatusCode);
        await Ok(await admin.PostAsJsonAsync($"/api/recipes/{rid}/versions/3/publish", new { }));
        var again = await Ok(await admin.DownloadRecipeAsync(rid, 0));
        Assert.Equal("Completed", (await WaitDownloadAsync(admin, again.GetProperty("id").GetInt32())).GetProperty("status").GetString());
    }

    [Fact]
    public async Task PublishedVersionKeepsFrozenTagBindingWhenTemplateChanges()
    {
        var admin = await _site.ClientAsync("admin");
        var (tid, rid, tags, name) = await SetupAsync(admin);
        var newTag = await TagAsync(admin, "新温度测点");
        var templates = await Ok(await admin.GetAsync("/api/recipes/templates"));
        var revision = templates.EnumerateArray().Single(x => x.GetProperty("id").GetInt32() == tid).GetProperty("revision").GetInt64();
        var updated = await Ok(await admin.PutAsJsonAsync($"/api/recipes/templates/{tid}", new
        {
            name, areaId = _site.AreaA, description = (string?)null, dualApproval = false, revision, unitId = (int?)null,
            parameters = new object[]
            {
                new { key = "temp", name = "温度", tagId = newTag, unit = "℃", min = 0, max = 200 },
                new { key = "press", name = "压力", tagId = tags[1], unit = "kPa", min = 0, max = 100 },
                new { key = "time", name = "时间", tagId = tags[2], unit = "s", min = 0, max = 1000 }
            }
        }));
        Assert.Equal(revision + 1, updated.GetProperty("revision").GetInt64());
        var started = await Ok(await admin.DownloadRecipeAsync(rid, 0));
        Assert.Equal("Completed", (await WaitDownloadAsync(admin, started.GetProperty("id").GetInt32())).GetProperty("status").GetString());
        Assert.Equal(1, Collector.Count(tags[0]));
        Assert.Equal(0, Collector.Count(newTag));
    }

    [Fact]
    public async Task PartialDownloadCheckPageShowsGroupsRechecksReadOnlyAndStaysIneffectiveUntilVerified()
    {
        var admin = await _site.ClientAsync("admin"); var op = await _site.ClientAsync("opA");
        var tags = new int[10];
        for (var i = 0; i < tags.Length; i++) { tags[i] = await TagAsync(admin, $"参数{i + 1}"); Set(tags[i], 1); }
        var template = await Ok(await admin.PostAsJsonAsync("/api/recipes/templates", new
        {
            name = "十参数模板" + U(), areaId = _site.AreaA, dualApproval = false,
            parameters = Enumerable.Range(0, tags.Length).Select(i => (object)new { key = $"p{i + 1}", name = $"参数{i + 1}", tagId = tags[i], unit = "u", min = 0, max = 500 }).ToArray()
        }));
        var tid = template.GetProperty("id").GetInt32();
        var recipe = await Ok(await admin.PostAsJsonAsync("/api/recipes", new
        {
            templateId = tid, name = "十参数产品" + U(),
            values = Enumerable.Range(0, tags.Length).Select(i => new { key = $"p{i + 1}", value = (i + 1) * 10.0 }).ToArray(), note = "十参数"
        }));
        var rid = recipe.GetProperty("recipe").GetProperty("id").GetInt32();
        await Ok(await admin.PostAsJsonAsync($"/api/recipes/{rid}/versions/1/publish", new { }));

        lock (Collector.Writes) Collector.ReadBackOverride[tags[5]] = 999;
        try
        {
            var started = await Ok(await op.DownloadRecipeAsync(rid, 0));
            var id = started.GetProperty("id").GetInt32();
            var d = await WaitDownloadAsync(op, id);
            Assert.Equal("PartiallyApplied", d.GetProperty("status").GetString());
            Assert.False(d.GetProperty("effective").GetBoolean());
            Assert.True(d.GetProperty("needsVerification").GetBoolean());
            Assert.Equal(5, d.GetProperty("doneCount").GetInt32());
            Assert.Equal(1, d.GetProperty("unknownCount").GetInt32());
            Assert.Equal(4, d.GetProperty("skippedCount").GetInt32());
            var results = d.GetProperty("results");
            for (var i = 0; i < 10; i++)
            {
                var r = results[i];
                Assert.Equal(i < 5 ? "done" : i == 5 ? "unknown" : "skipped", r.GetProperty("status").GetString());
                Assert.Equal(1, r.GetProperty("before").GetDouble());
                Assert.Equal((i + 1) * 10.0, r.GetProperty("target").GetDouble());
                Assert.True(r.GetProperty("tolerance").GetDouble() > 0);
                if (i <= 5) Assert.False(string.IsNullOrWhiteSpace(r.GetProperty("commandId").GetString()));
                else Assert.Equal(JsonValueKind.Null, r.GetProperty("commandId").ValueKind);
                Assert.Equal("opA", r.GetProperty("confirmedBy").GetString());
            }
            var groups = d.GetProperty("groups");
            Assert.Equal(5, groups.GetProperty("succeeded").GetArrayLength());
            Assert.Equal(1, groups.GetProperty("unknown").GetArrayLength());
            Assert.Equal(4, groups.GetProperty("notExecuted").GetArrayLength());
            Assert.Equal(0, groups.GetProperty("staged").GetArrayLength());

            // 已成功的 5 项各写 1 次，第 6 项写 1 次（回读异常），未执行 4 项未写。
            for (var i = 0; i < 5; i++) Assert.Equal(1, Collector.Count(tags[i]));
            Assert.Equal(1, Collector.Count(tags[5]));
            for (var i = 6; i < 10; i++) Assert.Equal(0, Collector.Count(tags[i]));

            var rechecked = await Ok(await op.PostAsJsonAsync($"/api/recipes/downloads/{id}/recheck", new { }));
            Assert.Equal("PartiallyApplied", rechecked.GetProperty("status").GetString());
            Assert.False(rechecked.GetProperty("effective").GetBoolean());
            var rr = rechecked.GetProperty("results");
            for (var i = 0; i < 5; i++)
            {
                Assert.Equal(1, Collector.Count(tags[i])); // 重新核对不重发前五项
                Assert.True(rr[i].GetProperty("latestMatches").GetBoolean());
                Assert.Equal("opA", rr[i].GetProperty("latestCheckedBy").GetString());
                Assert.NotEqual(JsonValueKind.Null, rr[i].GetProperty("latestCheckedTs").ValueKind);
            }
            Assert.Equal(1, Collector.Count(tags[5]));
            Assert.False(rr[5].GetProperty("latestMatches").GetBoolean());
            Assert.Equal(999, rr[5].GetProperty("latestReadBack").GetDouble());
            for (var i = 6; i < 10; i++)
            {
                Assert.Equal(0, Collector.Count(tags[i]));
                Assert.False(rr[i].GetProperty("latestMatches").GetBoolean());
            }

            var verified = await Ok(await op.PostAsJsonAsync($"/api/recipes/downloads/{id}/verify", new { result = 1, note = "现场确认第 6 项已按目标处理" }));
            Assert.True(verified.GetProperty("effective").GetBoolean());
            Assert.False(verified.GetProperty("needsVerification").GetBoolean());
        }
        finally { lock (Collector.Writes) Collector.ReadBackOverride.Remove(tags[5]); }
    }

    [Fact]
    public async Task StagingAreaWritesAndVerifiesThenGroupApplySignalActivatesRecipe()
    {
        var admin = await _site.ClientAsync("admin"); var op = await _site.ClientAsync("opA");
        var main = new int[4]; var staging = new int[4];
        for (var i = 0; i < 4; i++)
        {
            main[i] = await TagAsync(admin, $"主参数{i}"); staging[i] = await TagAsync(admin, $"暂存参数{i}");
            Set(main[i], 1); Set(staging[i], 0);
        }
        var apply = await TagAsync(admin, "整组生效"); Set(apply, 0);
        var template = await Ok(await admin.PostAsJsonAsync("/api/recipes/templates", new
        {
            name = "暂存区模板" + U(), areaId = _site.AreaA, dualApproval = false, stagingApplyTagId = apply,
            parameters = Enumerable.Range(0, 4).Select(i => (object)new { key = $"p{i + 1}", name = $"参数{i + 1}", tagId = main[i], stagingTagId = staging[i], unit = "u", min = 0, max = 500 }).ToArray()
        }));
        Assert.True(template.GetProperty("staging").GetBoolean());
        var tid = template.GetProperty("id").GetInt32();
        var recipe = await Ok(await admin.PostAsJsonAsync("/api/recipes", new
        {
            templateId = tid, name = "暂存产品" + U(),
            values = Enumerable.Range(0, 4).Select(i => new { key = $"p{i + 1}", value = (i + 1) * 10.0 }).ToArray(), note = "暂存"
        }));
        var rid = recipe.GetProperty("recipe").GetProperty("id").GetInt32();
        await Ok(await admin.PostAsJsonAsync($"/api/recipes/{rid}/versions/1/publish", new { }));

        var started = await Ok(await op.DownloadRecipeAsync(rid, 0));
        var d = await WaitDownloadAsync(op, started.GetProperty("id").GetInt32());
        Assert.Equal("Completed", d.GetProperty("status").GetString());
        Assert.True(d.GetProperty("effective").GetBoolean());
        Assert.Equal("done", d.GetProperty("staging").GetProperty("status").GetString());
        Assert.Equal(apply, d.GetProperty("staging").GetProperty("applyTagId").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(d.GetProperty("staging").GetProperty("commandId").GetString()));
        for (var i = 0; i < 4; i++)
        {
            Assert.Equal(0, Collector.Count(main[i])); // 不直接写主参数
            Assert.Equal(1, Collector.Count(staging[i]));
            var stagedValue = _site.Services.GetRequiredService<IRealtimeCache>().Get(staging[i]);
            Assert.True(stagedValue is not null);
            Assert.Equal((i + 1) * 10.0, stagedValue!.Value);
            Assert.Equal("done", d.GetProperty("results")[i].GetProperty("status").GetString());
            Assert.Equal(1, d.GetProperty("results")[i].GetProperty("before").GetDouble());
        }
        Assert.Equal(1, Collector.Count(apply));
        var applyValue = _site.Services.GetRequiredService<IRealtimeCache>().Get(apply);
        Assert.True(applyValue is not null);
        Assert.Equal(1, applyValue!.Value);
    }

    [Fact]
    public async Task StagingPartialFailureDoesNotSendApplySignalAndRequiresVerification()
    {
        var admin = await _site.ClientAsync("admin"); var op = await _site.ClientAsync("opA");
        var main = new int[4]; var staging = new int[4];
        for (var i = 0; i < 4; i++)
        {
            main[i] = await TagAsync(admin, $"主参数{i}"); staging[i] = await TagAsync(admin, $"暂存参数{i}");
            Set(main[i], 1); Set(staging[i], 0);
        }
        var apply = await TagAsync(admin, "整组生效"); Set(apply, 0);
        var template = await Ok(await admin.PostAsJsonAsync("/api/recipes/templates", new
        {
            name = "暂存区模板" + U(), areaId = _site.AreaA, dualApproval = false, stagingApplyTagId = apply,
            parameters = Enumerable.Range(0, 4).Select(i => (object)new { key = $"p{i + 1}", name = $"参数{i + 1}", tagId = main[i], stagingTagId = staging[i], unit = "u", min = 0, max = 500 }).ToArray()
        }));
        var tid = template.GetProperty("id").GetInt32();
        var recipe = await Ok(await admin.PostAsJsonAsync("/api/recipes", new
        {
            templateId = tid, name = "暂存产品" + U(),
            values = Enumerable.Range(0, 4).Select(i => new { key = $"p{i + 1}", value = (i + 1) * 10.0 }).ToArray(), note = "暂存"
        }));
        var rid = recipe.GetProperty("recipe").GetProperty("id").GetInt32();
        await Ok(await admin.PostAsJsonAsync($"/api/recipes/{rid}/versions/1/publish", new { }));

        Collector.Script(staging[2], GatewayCommandOutcome.Unknown);
        var started = await Ok(await op.DownloadRecipeAsync(rid, 0));
        var id = started.GetProperty("id").GetInt32();
        var d = await WaitDownloadAsync(op, id);
        Assert.Equal("PartiallyApplied", d.GetProperty("status").GetString());
        Assert.False(d.GetProperty("effective").GetBoolean());
        Assert.Equal(2, d.GetProperty("stagedCount").GetInt32());
        Assert.Equal(1, d.GetProperty("unknownCount").GetInt32());
        Assert.Equal(1, d.GetProperty("skippedCount").GetInt32());
        Assert.Equal(0, Collector.Count(apply)); // 未确认生效，不写整组生效信号
        Assert.Equal("staged", d.GetProperty("results")[0].GetProperty("status").GetString());
        Assert.Equal("unknown", d.GetProperty("results")[2].GetProperty("status").GetString());
        Assert.Equal("skipped", d.GetProperty("results")[3].GetProperty("status").GetString());
        Assert.Equal(2, d.GetProperty("groups").GetProperty("staged").GetArrayLength());
        Assert.Equal(1, d.GetProperty("groups").GetProperty("unknown").GetArrayLength());
        Assert.Equal(1, d.GetProperty("groups").GetProperty("notExecuted").GetArrayLength());
        Assert.Contains("暂存区", d.GetProperty("message").GetString());
        Assert.False(d.GetProperty("effective").GetBoolean());

        var before = Enumerable.Range(0, 4).Select(i => Collector.Count(staging[i])).ToArray();
        var rechecked = await Ok(await op.PostAsJsonAsync($"/api/recipes/downloads/{id}/recheck", new { }));
        Assert.Equal(0, Collector.Count(apply));
        for (var i = 0; i < 4; i++) Assert.Equal(before[i], Collector.Count(staging[i]));
        Assert.False(rechecked.GetProperty("effective").GetBoolean());
        Assert.True(rechecked.GetProperty("results")[0].GetProperty("latestMatches").GetBoolean());
        Assert.False(rechecked.GetProperty("results")[2].GetProperty("latestMatches").GetBoolean());
    }

    [Fact]
    public async Task StagingConfigurationRequiresAllStagingTagsAndApplySignal()
    {
        var admin = await _site.ClientAsync("admin");
        var tag = await TagAsync(admin, "暂存校验");
        var apply = await TagAsync(admin, "生效校验");
        var missingApply = await admin.PostAsJsonAsync("/api/recipes/templates", new
        {
            name = "缺生效" + U(), areaId = _site.AreaA, parameters = new[] { new { key = "a", name = "参数", tagId = tag, stagingTagId = apply } }
        });
        Assert.Equal(HttpStatusCode.BadRequest, missingApply.StatusCode);
        var missingStaging = await admin.PostAsJsonAsync("/api/recipes/templates", new
        {
            name = "缺暂存" + U(), areaId = _site.AreaA, stagingApplyTagId = apply, parameters = new[] { new { key = "a", name = "参数", tagId = tag } }
        });
        Assert.Equal(HttpStatusCode.BadRequest, missingStaging.StatusCode);
    }
}
