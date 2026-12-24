using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Data;
using Scada.Server.Projects;

namespace Scada.Server.Tests;

public sealed class IndustryPackTests
{
    [Fact]
    public void TestBenchPackDeclaresVerifiedSourceVersionAndAttachments()
    {
        var manifest = LoadTestBenchManifest();
        Assert.Null(IndustryPackService.Validate(manifest));
        var verification = IndustryPackService.Verify(manifest);
        Assert.True(verification.SourceVerified);
        Assert.True(verification.VersionCompatible);
        Assert.True(verification.ChecksumVerified);
        Assert.Equal("scada-samples/test-bench@1.0.0", verification.Source);
        Assert.Equal("2026.12", verification.ProductVersion);
        Assert.Equal(["simulationPoints", "demoScreen", "alarmScript", "checklist"], verification.Attachments.Select(x => x.Kind));
        Assert.All(verification.Attachments, x => Assert.True(x.Verified));
        var template = manifest.Payload!.Sections["objectTemplates"].Single();
        var document = ObjectTemplateJson.Read<ObjectTemplateDocument>(template.Data["draft"]!.ToJsonString());
        Assert.True(ObjectTemplateJson.Equal(ObjectTemplateExamples.TestBench(), document));
        Assert.Equal(["state", "cycleTime", "vacuum", "flow", "verdict", "faultCode", "serialNumber"], document.Tags.Select(x => x.Key));
        Assert.Equal(3, document.Alarms.Count);

        var badSource = Clone(manifest); badSource.Source = "scada-samples/test-bench@9.9.9";
        Assert.Contains("来源标识中的版本须与包版本一致", IndustryPackService.Validate(badSource));
        var future = Clone(manifest); future.MinProductVersion = "2099.01";
        Assert.Contains("资源包需要产品版本 2099.01 或更高", IndustryPackService.Validate(future));
        var tampered = Clone(manifest); tampered.Attachments[0].Content += "tampered";
        Assert.Contains("资源包附件 simulation-points 校验和不匹配", IndustryPackService.Validate(tampered));
        var noSource = Clone(manifest); noSource.Source = "";
        Assert.Contains("须声明来源与版本标识", IndustryPackService.Validate(noSource));
    }

    [Fact]
    public async Task PreviewAndInstallAValidatedIndustryPack()
    {
        await using var site = new AuthorizationTests.Site();
        await site.InitializeAsync();
        using var admin = await site.ClientAsync("admin");
        var payload = new ProjectPackage
        {
            Product = "Scada",
            Sections =
            {
                ["hmiLibrary"] =
                [
                    new ProjectItem
                    {
                        Key = "pack-pump",
                        Data = new JsonObject
                        {
                            ["key"] = "pack-pump", ["name"] = "行业包泵", ["category"] = "泵站", ["kind"] = "symbol",
                            ["svg"] = "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 80 80\"><circle cx=\"40\" cy=\"40\" r=\"30\"/></svg>",
                            ["width"] = 80, ["height"] = 80, ["placeholders"] = new JsonArray()
                        }
                    }
                ]
            }
        };
        var manifest = new IndustryPackManifest
        {
            PackId = "pump-station-demo", Name = "泵站演示包", Version = "1.0.0",
            Source = "scada-tests/pump-station-demo@1.0.0",
            Checksum = IndustryPackService.Checksum(payload), Payload = payload
        };
        var preview = await admin.PostAsJsonAsync("/api/industry-packs/preview", new { manifest });
        Assert.True(preview.IsSuccessStatusCode, await preview.Content.ReadAsStringAsync());
        var previewBody = await preview.Content.ReadFromJsonAsync<JsonElement>();
        var baseSha = previewBody.GetProperty("baseSha").GetString();
        var previewToken = previewBody.GetProperty("previewToken").GetString();
        Assert.False(string.IsNullOrWhiteSpace(baseSha));

        var install = await admin.PostAsJsonAsync("/api/industry-packs/install", new { manifest, baseSha, previewToken });
        Assert.True(install.IsSuccessStatusCode, await install.Content.ReadAsStringAsync());
        Assert.Contains((await admin.GetFromJsonAsync<JsonElement[]>("/api/hmi/library"))!, x => x.GetProperty("key").GetString() == "pack-pump");
        Assert.Contains((await admin.GetFromJsonAsync<JsonElement[]>("/api/industry-packs"))!, x => x.GetProperty("packId").GetString() == "pump-station-demo");
    }

    [Fact]
    public async Task InstallRejectsMissingPreviewAndChecksumMismatch()
    {
        await using var site = new AuthorizationTests.Site();
        await site.InitializeAsync();
        using var admin = await site.ClientAsync("admin");
        var payload = new ProjectPackage { Sections = { ["hmiLibrary"] = [new ProjectItem { Key = "bad", Data = new JsonObject { ["key"] = "bad", ["name"] = "bad", ["category"] = "x", ["kind"] = "symbol", ["svg"] = "<svg/>", ["width"] = 16, ["height"] = 16, ["placeholders"] = new JsonArray() } }] } };
        var manifest = new IndustryPackManifest { PackId = "bad-pack", Name = "坏包", Version = "1.0.0", Source = "scada-tests/bad-pack@1.0.0", Checksum = "deadbeef", Payload = payload };
        var preview = await admin.PostAsJsonAsync("/api/industry-packs/preview", new { manifest });
        Assert.Equal(HttpStatusCode.BadRequest, preview.StatusCode);
        var install = await admin.PostAsJsonAsync("/api/industry-packs/install", new { manifest, baseSha = "x", previewToken = "x" });
        Assert.Equal(HttpStatusCode.BadRequest, install.StatusCode);
    }

    [Fact]
    public async Task TestBenchPackSupportsTenDevicesAndExplicitThresholdResolutionOnUpgrade()
    {
        await using var site = new AuthorizationTests.Site();
        await site.InitializeAsync();
        using var admin = await site.ClientAsync("admin");
        var manifest = LoadTestBenchManifest();
        var previewResponse = await admin.PostAsJsonAsync("/api/industry-packs/preview", new { manifest });
        Assert.True(previewResponse.IsSuccessStatusCode, await previewResponse.Content.ReadAsStringAsync());
        var preview = await previewResponse.Content.ReadFromJsonAsync<JsonElement>();
        var pack = preview.GetProperty("pack");
        Assert.Equal("test-bench", pack.GetProperty("packId").GetString());
        Assert.Equal("1.0.0", pack.GetProperty("version").GetString());
        Assert.Equal("scada-samples/test-bench@1.0.0", pack.GetProperty("source").GetString());
        Assert.True(pack.GetProperty("sourceVerified").GetBoolean());
        Assert.True(pack.GetProperty("versionCompatible").GetBoolean());
        Assert.True(pack.GetProperty("checksumVerified").GetBoolean());
        Assert.All(pack.GetProperty("attachments").EnumerateArray(), x => Assert.True(x.GetProperty("verified").GetBoolean()));
        var installedResponse = await admin.PostAsJsonAsync("/api/industry-packs/install", new
        {
            manifest, baseSha = preview.GetProperty("baseSha").GetString(), previewToken = preview.GetProperty("previewToken").GetString()
        });
        Assert.True(installedResponse.IsSuccessStatusCode, await installedResponse.Content.ReadAsStringAsync());
        var installed = await installedResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("done", installed.GetProperty("publish").GetProperty("stage").GetString());
        Assert.Equal("scada-samples/test-bench@1.0.0", installed.GetProperty("pack").GetProperty("source").GetString());
        var listed = await admin.GetFromJsonAsync<JsonElement[]>("/api/industry-packs");
        var installedRow = Assert.Single(listed!, x => x.GetProperty("packId").GetString() == "test-bench");
        Assert.Equal("scada-samples/test-bench@1.0.0", installedRow.GetProperty("source").GetString());
        Assert.Equal(4, installedRow.GetProperty("attachmentCount").GetInt32());

        var template = Assert.Single((await admin.GetFromJsonAsync<JsonElement[]>("/api/object-templates"))!, x => x.GetProperty("name").GetString() == "测试台设备");
        var templateId = template.GetProperty("id").GetInt32();
        Assert.Equal(1, template.GetProperty("latestVersion").GetInt32());
        var device = await admin.PostAsJsonAsync("/api/devices", AuthorizationTests.Site.DeviceRequest("测试台PLC" + Guid.NewGuid().ToString("N")[..6], site.AreaA));
        var deviceId = (await device.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        var parameters = Enumerable.Range(0, 10)
            .Select(i => new { name = $"TB-{i + 1:00}", deviceId, baseAddress = i * 20, startAddress = (string?)null }).ToArray();
        var createdResponse = await admin.PostAsJsonAsync($"/api/object-templates/{templateId}/instantiate", new { version = 1, instances = parameters });
        Assert.True(createdResponse.IsSuccessStatusCode, await createdResponse.Content.ReadAsStringAsync());
        Assert.Equal(10, (await createdResponse.Content.ReadFromJsonAsync<JsonElement[]>())!.Length);

        var config = site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
        await using (var db = await config.CreateDbContextAsync())
        {
            var seededInstances = await db.ObjectInstances.Where(x => x.TemplateId == templateId).OrderBy(x => x.Name).ToListAsync();
            Assert.Equal(10, seededInstances.Count);
            Assert.Equal(70, await db.Tags.CountAsync(x => x.DeviceId == deviceId));
            Assert.Equal(30, await db.AlarmRules.CountAsync(x => db.Tags.Any(t => t.Id == x.TagId && t.DeviceId == deviceId)));
            var first = seededInstances[0];
            var baseline = ObjectTemplateJson.Read<ObjectInstanceBaseline>(first.BaselineJson);
            Assert.Equal(7, baseline.Tags.Count);
            Assert.Equal(3, baseline.Alarms.Count);
            Assert.Equal("TB-01.序列号", baseline.Tags["serialNumber"].Name);
            Assert.Equal(20, baseline.Tags["serialNumber"].TextLength);
        }

        // 再次安装同一资源包：不重复建模板、不重复建点。
        var againPreviewResponse = await admin.PostAsJsonAsync("/api/industry-packs/preview", new { manifest });
        var againPreview = await againPreviewResponse.Content.ReadFromJsonAsync<JsonElement>();
        var againInstall = await admin.PostAsJsonAsync("/api/industry-packs/install", new
        {
            manifest, baseSha = againPreview.GetProperty("baseSha").GetString(), previewToken = againPreview.GetProperty("previewToken").GetString()
        });
        Assert.True(againInstall.IsSuccessStatusCode, await againInstall.Content.ReadAsStringAsync());
        await using (var db = await config.CreateDbContextAsync())
        {
            Assert.Single(await db.ObjectTemplates.Where(x => x.Name == "测试台设备").ToListAsync());
            Assert.Equal(10, await db.ObjectInstances.CountAsync(x => x.TemplateId == templateId));
            Assert.Equal(70, await db.Tags.CountAsync(x => x.DeviceId == deviceId));
        }
        Assert.Single((await admin.GetFromJsonAsync<JsonElement[]>("/api/industry-packs"))!, x => x.GetProperty("packId").GetString() == "test-bench");

        // 单独修改一台设备的报警阈值作为现场覆盖值。
        int firstAlarmRuleId;
        await using (var db = await config.CreateDbContextAsync())
        {
            var first = await db.ObjectInstances.SingleAsync(x => x.TemplateId == templateId && x.Name == "TB-01");
            var baseline = ObjectTemplateJson.Read<ObjectInstanceBaseline>(first.BaselineJson);
            firstAlarmRuleId = baseline.Alarms["cycleHigh"].Id;
            var rule = await db.AlarmRules.SingleAsync(x => x.Id == firstAlarmRuleId);
            rule.Threshold = 45;
            await db.SaveChangesAsync();
        }

        // 发布模板 v2：节拍报警默认阈值 30 -> 25。
        var detail = await admin.GetFromJsonAsync<JsonElement>($"/api/object-templates/{templateId}");
        var document = ObjectTemplateJson.Read<ObjectTemplateDocument>(detail.GetProperty("document").GetRawText());
        document.Alarms.Single(x => x.Key == "cycleHigh").Properties.Threshold = 25;
        var savedResponse = await admin.PutAsJsonAsync($"/api/object-templates/{templateId}", new
        {
            name = "测试台设备", revision = detail.GetProperty("revision").GetInt32(), document
        });
        Assert.True(savedResponse.IsSuccessStatusCode, await savedResponse.Content.ReadAsStringAsync());
        var saved = await savedResponse.Content.ReadFromJsonAsync<JsonElement>();
        var publishedResponse = await admin.PostAsJsonAsync($"/api/object-templates/{templateId}/publish", new { revision = saved.GetProperty("revision").GetInt32() });
        Assert.True(publishedResponse.IsSuccessStatusCode, await publishedResponse.Content.ReadAsStringAsync());
        Assert.Equal(2, (await publishedResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("latestVersion").GetInt32());

        var instances = await admin.GetFromJsonAsync<JsonElement[]>("/api/object-instances?templateId=" + templateId);
        Assert.Equal(10, instances!.Length);
        var plans = new Dictionary<int, JsonElement>();
        foreach (var instance in instances)
        {
            var id = instance.GetProperty("id").GetInt32();
            var response = await admin.PostAsJsonAsync($"/api/object-instances/{id}/upgrade/preview", new
            {
                version = 2, revision = instance.GetProperty("revision").GetInt32(), resolutions = new Dictionary<string, string>()
            });
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
            var plan = await response.Content.ReadFromJsonAsync<JsonElement>();
            plans[id] = plan;
            if (instance.GetProperty("name").GetString() == "TB-01")
            {
                Assert.False(plan.GetProperty("canApply").GetBoolean());
                var conflict = Assert.Single(plan.GetProperty("conflicts").EnumerateArray(), x => x.GetProperty("key").GetString() == "alarm.cycleHigh.Threshold");
                Assert.Equal("30", conflict.GetProperty("baseline").GetString());
                Assert.Equal("45", conflict.GetProperty("local").GetString());
                Assert.Equal("25", conflict.GetProperty("incoming").GetString());
                Assert.Equal(["keepLocal", "useTemplate"], conflict.GetProperty("choices").EnumerateArray().Select(x => x.GetString()));
            }
            else
            {
                Assert.True(plan.GetProperty("canApply").GetBoolean(), plan.GetRawText());
                Assert.Empty(plan.GetProperty("conflicts").EnumerateArray());
                Assert.Contains(plan.GetProperty("changes").EnumerateArray(), x => x.GetProperty("key").GetString() == "alarm.cycleHigh");
            }
        }

        object UpgradeItem(JsonElement instance, JsonElement plan, Dictionary<string, string>? resolutions = null) => new
        {
            id = instance.GetProperty("id").GetInt32(), version = 2, revision = instance.GetProperty("revision").GetInt32(),
            expectedState = plan.GetProperty("state").GetString(), resolutions = resolutions ?? new Dictionary<string, string>()
        };
        // 不选择处理方式直接提交：整批拒绝，所有实例保持 v1。
        var blocked = await admin.PostAsJsonAsync("/api/object-instances/upgrade", new
        {
            items = instances.Select(i => UpgradeItem(i, plans[i.GetProperty("id").GetInt32()])).ToArray()
        });
        Assert.Equal(HttpStatusCode.BadRequest, blocked.StatusCode);
        await using (var db = await config.CreateDbContextAsync())
        {
            Assert.All(await db.ObjectInstances.Where(x => x.TemplateId == templateId).ToListAsync(), i => Assert.Equal(1, i.AppliedVersion));
            Assert.Equal(45, (await db.AlarmRules.SingleAsync(x => x.Id == firstAlarmRuleId)).Threshold);
        }

        // 显式为 TB-01 选择保留现场值，其余 9 台按预览更新。
        var firstInstance = instances.Single(x => x.GetProperty("name").GetString() == "TB-01");
        var firstId = firstInstance.GetProperty("id").GetInt32();
        var resolutions = new Dictionary<string, string> { ["alarm.cycleHigh.Threshold"] = "keepLocal" };
        var resolvedPreview = await (await admin.PostAsJsonAsync($"/api/object-instances/{firstId}/upgrade/preview", new
        {
            version = 2, revision = firstInstance.GetProperty("revision").GetInt32(), resolutions
        })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(resolvedPreview.GetProperty("canApply").GetBoolean(), resolvedPreview.GetRawText());
        var upgradeResponse = await admin.PostAsJsonAsync("/api/object-instances/upgrade", new
        {
            items = instances.Select(i =>
            {
                var id = i.GetProperty("id").GetInt32();
                return id == firstId ? UpgradeItem(i, resolvedPreview, resolutions) : UpgradeItem(i, plans[id]);
            }).ToArray()
        });
        Assert.True(upgradeResponse.IsSuccessStatusCode, await upgradeResponse.Content.ReadAsStringAsync());
        await using (var db = await config.CreateDbContextAsync())
        {
            var after = await db.ObjectInstances.Where(x => x.TemplateId == templateId).ToListAsync();
            Assert.All(after, i => Assert.Equal(2, i.AppliedVersion));
            Assert.Equal(70, await db.Tags.CountAsync(x => x.DeviceId == deviceId));
            Assert.Equal(30, await db.AlarmRules.CountAsync(x => db.Tags.Any(t => t.Id == x.TagId && t.DeviceId == deviceId)));
            Assert.Equal(45, (await db.AlarmRules.SingleAsync(x => x.Id == firstAlarmRuleId)).Threshold);
            foreach (var instance in after.Where(x => x.Name != "TB-01"))
            {
                var baseline = ObjectTemplateJson.Read<ObjectInstanceBaseline>(instance.BaselineJson);
                var rule = await db.AlarmRules.SingleAsync(x => x.Id == baseline.Alarms["cycleHigh"].Id);
                Assert.Equal(25, rule.Threshold);
            }
        }

        // 升级后再安装同一旧资源包：不重复建点，也不把模板草稿降级回 v1。
        var finalPreview = await (await admin.PostAsJsonAsync("/api/industry-packs/preview", new { manifest })).Content.ReadFromJsonAsync<JsonElement>();
        var finalInstall = await admin.PostAsJsonAsync("/api/industry-packs/install", new
        {
            manifest, baseSha = finalPreview.GetProperty("baseSha").GetString(), previewToken = finalPreview.GetProperty("previewToken").GetString()
        });
        Assert.True(finalInstall.IsSuccessStatusCode, await finalInstall.Content.ReadAsStringAsync());
        await using (var db = await config.CreateDbContextAsync())
        {
            var storedTemplate = await db.ObjectTemplates.SingleAsync(x => x.Id == templateId);
            Assert.Equal(2, storedTemplate.LatestVersion);
            Assert.Equal(25, ObjectTemplateJson.Read<ObjectTemplateDocument>(storedTemplate.DraftJson).Alarms.Single(x => x.Key == "cycleHigh").Properties.Threshold);
            Assert.Equal(10, await db.ObjectInstances.CountAsync(x => x.TemplateId == templateId));
            Assert.Equal(70, await db.Tags.CountAsync(x => x.DeviceId == deviceId));
        }
    }

    private static readonly string[] BuiltInTemplateIds =
        ["test-bench", "vacuum-cleaner-test", "assembly-line", "vision-inspection", "tightening", "leak-test", "burn-in-test"];

    [Fact]
    public void BuiltInIndustryTemplatesHaveUnifiedLayoutParametersAndVerifiedChecksums()
    {
        var manifests = BuiltInIndustryPacks.All;
        Assert.Equal(BuiltInTemplateIds, manifests.Select(x => x.PackId));
        var root = Path.Combine(FindRepoRoot(), "packs");
        var requiredParameters = new[] { "stationName", "productModel", "tagPrefix", "deviceIp", "plcAddress", "plcBaseAddress" };
        foreach (var manifest in manifests)
        {
            Assert.Null(IndustryPackService.Validate(manifest));
            var verification = IndustryPackService.Verify(manifest);
            Assert.True(verification.ChecksumVerified, manifest.PackId);
            Assert.True(verification.SourceVerified, manifest.PackId);
            Assert.True(verification.VersionCompatible, manifest.PackId);
            Assert.All(verification.Attachments, x => Assert.True(x.Verified, manifest.PackId));
            Assert.Equal(requiredParameters, manifest.Parameters.Select(x => x.Key));
            Assert.NotEmpty(manifest.Industry);
            Assert.NotEmpty(manifest.Description);
            var sections = manifest.Payload!.Sections;
            Assert.NotEmpty(sections["devices"]);
            Assert.All(sections["devices"], d => Assert.True(d.Data!["simulationEnabled"]!.GetValue<bool>(), manifest.PackId));
            Assert.NotEmpty(sections["tags"]);
            Assert.NotEmpty(sections["alarmRules"]);
            Assert.NotEmpty(sections["screens"]);
            Assert.NotEmpty(sections["reportTemplates"]);
            Assert.NotEmpty(sections["recipeTemplates"]);

            var folder = Path.Combine(root, manifest.PackId);
            foreach (var dir in new[] { "devices", "tags", "alarms", "screens", "reports", "recipes", "simulation", "acceptance" })
                Assert.True(Directory.Exists(Path.Combine(folder, dir)), $"{manifest.PackId}/{dir}");
            Assert.True(File.Exists(Path.Combine(folder, "template.json")));
            Assert.True(File.Exists(Path.Combine(folder, "README.md")));
            Assert.True(File.Exists(Path.Combine(folder, "acceptance", "acceptance.md")));
            Assert.True(File.Exists(Path.Combine(folder, "simulation", "simulation.md")));
        }

        // 标准测试台演示项目应在 30 分钟内完成初始配置。
        var checklist = JsonNode.Parse(File.ReadAllText(Path.Combine(root, "test-bench", "acceptance", "checklist.json")))!;
        Assert.InRange(checklist["estimatedMinutes"]!.GetValue<int>(), 1, 30);
        Assert.Contains("30 分钟", File.ReadAllText(Path.Combine(root, "test-bench", "README.md")));
    }

    [Fact]
    public async Task EveryBuiltInTemplateInstallsOfflineWithValidBindingsAndSimulation()
    {
        await using var site = new AuthorizationTests.Site();
        await site.InitializeAsync();
        using var admin = await site.ClientAsync("admin");
        var templates = await admin.GetFromJsonAsync<JsonElement[]>("/api/industry-packs/templates");
        Assert.NotNull(templates);
        Assert.Equal(BuiltInTemplateIds, templates!.Select(x => x.GetProperty("packId").GetString()));
        Assert.All(templates, x => Assert.Equal(6, x.GetProperty("parameters").GetArrayLength()));
        Assert.All(templates, x => Assert.False(x.GetProperty("installed").GetBoolean()));

        var baselineFactory = site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
        HashSet<int> baselineDeviceIds, baselineTagIds;
        await using (var db = await baselineFactory.CreateDbContextAsync())
        {
            baselineDeviceIds = (await db.Devices.AsNoTracking().Select(x => x.Id).ToListAsync()).ToHashSet();
            baselineTagIds = (await db.Tags.AsNoTracking().Select(x => x.Id).ToListAsync()).ToHashSet();
        }
        foreach (var id in BuiltInTemplateIds)
        {
            var installed = await InstallTemplateAsync(admin, id, null);
            Assert.Empty(installed.GetProperty("errors").EnumerateArray());
            Assert.Equal("done", installed.GetProperty("publish").GetProperty("stage").GetString());
            Assert.True(installed.GetProperty("saved").GetBoolean(), id);
            Assert.True(installed.GetProperty("pack").GetProperty("checksumVerified").GetBoolean(), id);
            Assert.Equal(6, installed.GetProperty("parameters").EnumerateObject().Count());
        }
        var listed = await admin.GetFromJsonAsync<JsonElement[]>("/api/industry-packs/templates");
        Assert.All(listed!, x => Assert.True(x.GetProperty("installed").GetBoolean()));

        var config = site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
        await using (var db = await config.CreateDbContextAsync())
        {
            var devices = (await db.Devices.AsNoTracking().ToListAsync()).Where(d => !baselineDeviceIds.Contains(d.Id)).ToList();
            Assert.Equal(BuiltInTemplateIds.Length, devices.Count);
            Assert.All(devices, d => Assert.True(d.SimulationEnabled));
            Assert.All(devices, d => Assert.False(string.IsNullOrWhiteSpace(d.SimulationOptions)));
            var tagIds = (await db.Tags.AsNoTracking().Select(x => x.Id).ToListAsync()).ToHashSet();
            var expectedScreens = BuiltInIndustryPacks.All.Sum(x => x.Payload!.Sections["screens"].Count);
            Assert.Equal(expectedScreens, await db.ProcessScreens.CountAsync());
            Assert.Equal(BuiltInTemplateIds.Length, await db.ReportTemplates.CountAsync());
            Assert.Equal(BuiltInTemplateIds.Length, await db.RecipeTemplates.CountAsync());
            foreach (var screen in await db.ProcessScreens.AsNoTracking().ToListAsync())
            {
                Assert.False(string.IsNullOrWhiteSpace(screen.PublishedJson));
                foreach (var json in new[] { screen.DraftJson, screen.PublishedJson! })
                {
                    var refs = CollectTagReferences(JsonNode.Parse(json)!);
                    if (screen.Name != "测试台示例画面") Assert.NotEmpty(refs);
                    Assert.All(refs, id => Assert.Contains(id, tagIds));
                }
            }
            foreach (var report in await db.ReportTemplates.AsNoTracking().ToListAsync())
            {
                var columns = JsonNode.Parse(report.ColumnsJson)!.AsArray();
                Assert.NotEmpty(columns);
                foreach (var column in columns)
                    if (column!["tagId"] is JsonValue value && value.TryGetValue<int>(out var tagId)) Assert.Contains(tagId, tagIds);
                Assert.Contains(columns, x => x!["kind"]?.GetValue<string>() == "AlarmCount");
            }
            foreach (var recipe in await db.RecipeTemplates.AsNoTracking().ToListAsync())
            {
                var parameters = JsonNode.Parse(recipe.ParametersJson)!.AsArray();
                Assert.True(parameters.Count >= 2);
                foreach (var parameter in parameters) Assert.Contains(parameter!["tagId"]!.GetValue<int>(), tagIds);
                Assert.Contains(await db.Recipes.AsNoTracking().ToListAsync(), r => r.TemplateId == recipe.Id);
            }
            // 模板测点只增不改：基线测点仍保留，模板新增测点都带前缀。
            Assert.True(tagIds.Count > baselineTagIds.Count);
            Assert.Subset(tagIds, baselineTagIds);
            foreach (var rule in await db.AlarmRules.AsNoTracking().ToListAsync()) Assert.Contains(rule.TagId, tagIds);

            // 每个模板设备都能直接打开仿真快照，且覆盖全部物理测点，支持离线演示。
            foreach (var device in devices)
            {
                var physicalCount = await db.Tags.CountAsync(x => x.DeviceId == device.Id && x.Kind == TagKind.Physical);
                var response = await admin.GetAsync($"/api/simulation/{device.Id}");
                Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
                var view = await response.Content.ReadFromJsonAsync<JsonElement>();
                Assert.True(view.GetProperty("enabled").GetBoolean());
                Assert.Equal(physicalCount, view.GetProperty("items").GetArrayLength());
            }
        }
    }

    [Fact]
    public async Task TemplateParametersReplaceNetworkAddressesPrefixStationAndProductModel()
    {
        await using var site = new AuthorizationTests.Site();
        await site.InitializeAsync();
        using var admin = await site.ClientAsync("admin");
        var parameters = new Dictionary<string, string>
        {
            ["stationName"] = "2#拧紧工位", ["productModel"] = "M10-BOLT", ["tagPrefix"] = "TN2-",
            ["deviceIp"] = "192.168.10.25", ["plcAddress"] = "7", ["plcBaseAddress"] = "100"
        };
        var installed = await InstallTemplateAsync(admin, "tightening", parameters);
        Assert.Empty(installed.GetProperty("errors").EnumerateArray());
        Assert.Equal("done", installed.GetProperty("publish").GetProperty("stage").GetString());
        var applied = installed.GetProperty("parameters");
        Assert.Equal("2#拧紧工位", applied.GetProperty("stationName").GetString());
        Assert.Equal("7", applied.GetProperty("plcAddress").GetString());

        var config = site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
        await using (var db = await config.CreateDbContextAsync())
        {
            var device = await db.Devices.AsNoTracking().SingleAsync(x => x.Name == "2#拧紧工位");
            Assert.Equal("192.168.10.25", device.Host);
            Assert.Equal(7, device.StationNumber);
            Assert.True(device.SimulationEnabled);
            var tags = await db.Tags.AsNoTracking().Where(x => x.DeviceId == device.Id).ToListAsync();
            Assert.NotEmpty(tags);
            Assert.All(tags, t => Assert.StartsWith("TN2-", t.Name));
            var torque = Assert.Single(tags, t => t.Name == "TN2-扭矩");
            var angle = Assert.Single(tags, t => t.Name == "TN2-角度");
            Assert.Equal(100, torque.Address);
            Assert.Equal(102, angle.Address);
            var screen = await db.ProcessScreens.AsNoTracking().SingleAsync();
            Assert.Equal("2#拧紧工位主画面", screen.Name);
            var title = JsonNode.Parse(screen.PublishedJson!)!["nodes"]!.AsArray().Single(x => x!["id"]?.GetValue<string>() == "title");
            Assert.Equal("2#拧紧工位 · M10-BOLT 拧紧曲线", title!["text"]?.GetValue<string>());
            Assert.Contains("M10-BOLT", screen.DraftJson);
            Assert.Equal("2#拧紧工位测试报表", (await db.ReportTemplates.AsNoTracking().SingleAsync()).Name);
            Assert.Equal("2#拧紧工位测试配方", (await db.RecipeTemplates.AsNoTracking().SingleAsync()).Name);
        }

        // 必填、格式、类型与范围校验都在预览阶段拦截。
        async Task AssertRejected(Dictionary<string, string> overrides, string expected)
        {
            var response = await admin.PostAsJsonAsync("/api/industry-packs/templates/tightening/preview", new { parameters = overrides });
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Contains(expected, await response.Content.ReadAsStringAsync());
        }
        async Task<Dictionary<string, string>> With(string key, string value)
        {
            var copy = new Dictionary<string, string>(parameters) { [key] = value };
            return copy;
        }
        await AssertRejected(await With("stationName", "  "), "请填写模板参数：工站名称");
        await AssertRejected(await With("deviceIp", "bad ip"), "模板参数格式无效：设备 IP");
        await AssertRejected(await With("plcAddress", "999"), "模板参数超出允许范围：PLC 站号");
        await AssertRejected(await With("plcAddress", "abc"), "模板参数须为数字：PLC 站号");
        await AssertRejected(new Dictionary<string, string> { ["unknown"] = "x" }, "未知模板参数：unknown");
    }

    [Fact]
    public async Task SameTemplateCreatesMultipleIndependentStationsAndDoesNotOverwriteExistingConfig()
    {
        await using var site = new AuthorizationTests.Site();
        await site.InitializeAsync();
        using var admin = await site.ClientAsync("admin");
        var stationA = new Dictionary<string, string>
        {
            ["stationName"] = "A#拧紧工位", ["productModel"] = "M8-A", ["tagPrefix"] = "TNA-",
            ["deviceIp"] = "127.0.0.1", ["plcAddress"] = "1", ["plcBaseAddress"] = "0"
        };
        var stationB = new Dictionary<string, string>
        {
            ["stationName"] = "B#拧紧工位", ["productModel"] = "M8-B", ["tagPrefix"] = "TNB-",
            ["deviceIp"] = "127.0.0.1", ["plcAddress"] = "2", ["plcBaseAddress"] = "100"
        };
        Assert.Empty((await InstallTemplateAsync(admin, "tightening", stationA)).GetProperty("errors").EnumerateArray());
        var second = await InstallTemplateAsync(admin, "tightening", stationB);
        Assert.Empty(second.GetProperty("errors").EnumerateArray());
        Assert.Equal("done", second.GetProperty("publish").GetProperty("stage").GetString());

        var config = site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
        int tagsPerStation;
        await using (var db = await config.CreateDbContextAsync())
        {
            var devices = await db.Devices.AsNoTracking().Where(x => x.Name.Contains("拧紧工位")).OrderBy(x => x.Name).ToListAsync();
            Assert.Equal(["A#拧紧工位", "B#拧紧工位"], devices.Select(x => x.Name));
            Assert.Equal([1, 2], devices.Select(x => (int)x.StationNumber));
            var tagsA = await db.Tags.AsNoTracking().Where(x => x.DeviceId == devices[0].Id).ToListAsync();
            var tagsB = await db.Tags.AsNoTracking().Where(x => x.DeviceId == devices[1].Id).ToListAsync();
            tagsPerStation = tagsA.Count;
            Assert.Equal(tagsA.Count, tagsB.Count);
            Assert.All(tagsA, t => Assert.StartsWith("TNA-", t.Name));
            Assert.All(tagsB, t => Assert.StartsWith("TNB-", t.Name));
            Assert.Equal(100, Assert.Single(tagsB, t => t.Name == "TNB-扭矩").Address);
            Assert.Equal(102, Assert.Single(tagsB, t => t.Name == "TNB-角度").Address);
            Assert.Equal(2, await db.ProcessScreens.CountAsync());
            Assert.Equal(2, await db.ReportTemplates.CountAsync());
            Assert.Equal(2, await db.RecipeTemplates.CountAsync());
            var screens = await db.ProcessScreens.AsNoTracking().OrderBy(x => x.Name).ToListAsync();
            Assert.Equal(["A#拧紧工位主画面", "B#拧紧工位主画面"], screens.Select(x => x.Name));
            Assert.Contains("M8-B", screens[1].DraftJson);
            Assert.Equal(2 * tagsPerStation, await db.Tags.CountAsync(x => x.DeviceId == devices[0].Id || x.DeviceId == devices[1].Id));
        }

        // 现场修改 A 工站的设备 IP 与测点描述后，带新参数再次安装同一模板：跳过已有对象，不覆盖配置。
        await using (var db = await config.CreateDbContextAsync())
        {
            var deviceA = await db.Devices.SingleAsync(x => x.Name == "A#拧紧工位");
            deviceA.Host = "10.0.0.9";
            var tagA = await db.Tags.SingleAsync(x => x.DeviceId == deviceA.Id && x.Name == "TNA-扭矩");
            tagA.Description = "现场修改";
            await db.SaveChangesAsync();
        }
        var changedA = new Dictionary<string, string>(stationA) { ["deviceIp"] = "10.9.9.9", ["productModel"] = "M8-A2" };
        var reinstallPreviewResponse = await admin.PostAsJsonAsync("/api/industry-packs/templates/tightening/preview", new { parameters = changedA });
        Assert.True(reinstallPreviewResponse.IsSuccessStatusCode, await reinstallPreviewResponse.Content.ReadAsStringAsync());
        var reinstallPreview = await reinstallPreviewResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Empty(reinstallPreview.GetProperty("errors").EnumerateArray());
        var reinstallResponse = await admin.PostAsJsonAsync("/api/industry-packs/templates/tightening/install", new
        {
            parameters = changedA, baseSha = reinstallPreview.GetProperty("baseSha").GetString(), previewToken = reinstallPreview.GetProperty("previewToken").GetString()
        });
        Assert.True(reinstallResponse.IsSuccessStatusCode, await reinstallResponse.Content.ReadAsStringAsync());
        var reinstalled = await reinstallResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Empty(reinstalled.GetProperty("errors").EnumerateArray());
        Assert.True(reinstalled.GetProperty("skipped").GetInt32() > 0);
        await using (var db = await config.CreateDbContextAsync())
        {
            Assert.Equal(2, await db.Devices.CountAsync(x => x.Name.Contains("拧紧工位")));
            var deviceA = await db.Devices.SingleAsync(x => x.Name == "A#拧紧工位");
            Assert.Equal("10.0.0.9", deviceA.Host);
            Assert.Equal("现场修改", (await db.Tags.SingleAsync(x => x.DeviceId == deviceA.Id && x.Name == "TNA-扭矩")).Description);
            var stationIds = await db.Devices.Where(x => x.Name.Contains("拧紧工位")).Select(x => x.Id).ToListAsync();
            Assert.Equal(2 * tagsPerStation, await db.Tags.CountAsync(x => stationIds.Contains(x.DeviceId ?? 0)));
            Assert.Equal(2, await db.ProcessScreens.CountAsync());
            Assert.Equal(2, await db.ReportTemplates.CountAsync());
            Assert.Equal(2, await db.RecipeTemplates.CountAsync());
        }
    }

    [Fact]
    public async Task ExportedInstalledPackImportsOnAnotherSiteWithFreshParameters()
    {
        await using var siteA = new AuthorizationTests.Site();
        await siteA.InitializeAsync();
        using var adminA = await siteA.ClientAsync("admin");
        Assert.Empty((await InstallTemplateAsync(adminA, "vacuum-cleaner-test", new Dictionary<string, string>
        {
            ["stationName"] = "1#吸尘器测试台", ["productModel"] = "V1-Air", ["tagPrefix"] = "VC1-",
            ["deviceIp"] = "192.168.1.20", ["plcAddress"] = "3", ["plcBaseAddress"] = "0"
        })).GetProperty("errors").EnumerateArray());

        var export = await adminA.GetAsync("/api/industry-packs/vacuum-cleaner-test/export");
        Assert.True(export.IsSuccessStatusCode, await export.Content.ReadAsStringAsync());
        Assert.Contains(".scadapack", export.Content.Headers.ContentDisposition?.FileName ?? "");
        var bytes = await export.Content.ReadAsByteArrayAsync();
        var manifest = JsonSerializer.Deserialize<IndustryPackManifest>(Encoding.UTF8.GetString(bytes), ProjectFormat.Json)!;
        Assert.Equal("vacuum-cleaner-test", manifest.PackId);
        Assert.Equal("1.0.0", manifest.Version);
        Assert.NotNull(manifest.Payload);
        Assert.Equal(6, manifest.Parameters.Count);
        var verification = IndustryPackService.Verify(manifest);
        Assert.True(verification.ChecksumVerified);
        Assert.True(verification.SourceVerified);
        Assert.True(verification.VersionCompatible);

        // 另一台电脑（全新站点）：先把导出的文件导入临时站点验证；未安装的包不能导出。
        await using var siteB = new AuthorizationTests.Site();
        await siteB.InitializeAsync();
        using var adminB = await siteB.ClientAsync("admin");
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.GetAsync("/api/industry-packs/vacuum-cleaner-test/export")).StatusCode);
        var parameters = new Dictionary<string, string>
        {
            ["stationName"] = "2#吸尘器测试台", ["productModel"] = "V2-Pro", ["tagPrefix"] = "VC2-",
            ["deviceIp"] = "10.1.2.3", ["plcAddress"] = "5", ["plcBaseAddress"] = "200"
        };
        var previewResponse = await adminB.PostAsJsonAsync("/api/industry-packs/preview", new { manifest, parameters });
        Assert.True(previewResponse.IsSuccessStatusCode, await previewResponse.Content.ReadAsStringAsync());
        var preview = await previewResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Empty(preview.GetProperty("errors").EnumerateArray());
        var installResponse = await adminB.PostAsJsonAsync("/api/industry-packs/install", new
        {
            manifest, parameters, baseSha = preview.GetProperty("baseSha").GetString(), previewToken = preview.GetProperty("previewToken").GetString()
        });
        Assert.True(installResponse.IsSuccessStatusCode, await installResponse.Content.ReadAsStringAsync());
        var installed = await installResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Empty(installed.GetProperty("errors").EnumerateArray());
        Assert.Equal("done", installed.GetProperty("publish").GetProperty("stage").GetString());
        Assert.True(installed.GetProperty("pack").GetProperty("checksumVerified").GetBoolean());

        var config = siteB.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
        await using (var db = await config.CreateDbContextAsync())
        {
            var device = await db.Devices.AsNoTracking().SingleAsync(x => x.Name == "2#吸尘器测试台");
            Assert.Equal("10.1.2.3", device.Host);
            Assert.Equal(5, device.StationNumber);
            var tags = await db.Tags.AsNoTracking().Where(x => x.DeviceId == device.Id).ToListAsync();
            Assert.NotEmpty(tags);
            Assert.All(tags, t => Assert.StartsWith("VC2-", t.Name));
            Assert.Contains(tags, t => t.Address == 200);
            Assert.Equal("2#吸尘器测试台主画面", (await db.ProcessScreens.AsNoTracking().SingleAsync(x => x.Name == "2#吸尘器测试台主画面")).Name);
        }
        var listed = await adminB.GetFromJsonAsync<JsonElement[]>("/api/industry-packs");
        Assert.Contains(listed!, x => x.GetProperty("packId").GetString() == "vacuum-cleaner-test");
    }

    [Fact]
    public async Task TestBenchTemplateInstallsCompleteOfflineDemoWithinThirtyMinutes()
    {
        await using var site = new AuthorizationTests.Site();
        await site.InitializeAsync();
        using var admin = await site.ClientAsync("admin");
        var installed = await InstallTemplateAsync(admin, "test-bench", null);
        Assert.Empty(installed.GetProperty("errors").EnumerateArray());
        Assert.Equal("done", installed.GetProperty("publish").GetProperty("stage").GetString());

        var config = site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
        await using (var db = await config.CreateDbContextAsync())
        {
            var device = await db.Devices.AsNoTracking().SingleAsync(x => x.Name == "1#测试台");
            Assert.True(device.SimulationEnabled);
            var tags = await db.Tags.AsNoTracking().Where(x => x.DeviceId == device.Id).ToListAsync();
            Assert.Equal(9, tags.Count);
            Assert.Contains(tags, t => t.Name == "TB1-真空度");
            var template = await db.ObjectTemplates.AsNoTracking().SingleAsync(x => x.Name == "测试台设备");
            Assert.Equal("测试台设备", template.Name);
            Assert.Equal(3, await db.AlarmRules.CountAsync(x => db.Tags.Any(t => t.Id == x.TagId && t.DeviceId == device.Id)));
            var screen = await db.ProcessScreens.AsNoTracking().SingleAsync(x => x.Name == "1#测试台主画面");
            Assert.Contains("TB-100", screen.PublishedJson!);
            var report = await db.ReportTemplates.AsNoTracking().SingleAsync(x => x.Name == "1#测试台测试报表");
            Assert.Equal("1#测试台测试报表", report.Name);
            var recipe = await db.RecipeTemplates.AsNoTracking().SingleAsync(x => x.Name == "1#测试台测试配方");
            Assert.Equal("1#测试台测试配方", recipe.Name);
            var simulation = await admin.GetFromJsonAsync<JsonElement>($"/api/simulation/{device.Id}");
            Assert.True(simulation.GetProperty("enabled").GetBoolean());
            Assert.Equal(9, simulation.GetProperty("items").GetArrayLength());
        }
        var row = Assert.Single((await admin.GetFromJsonAsync<JsonElement[]>("/api/industry-packs"))!, x => x.GetProperty("packId").GetString() == "test-bench");
        Assert.Equal(4, row.GetProperty("attachmentCount").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(row.GetProperty("checksum").GetString()));
    }

    private static async Task<JsonElement> InstallTemplateAsync(HttpClient admin, string packId, Dictionary<string, string>? parameters)
    {
        var previewResponse = await admin.PostAsJsonAsync($"/api/industry-packs/templates/{packId}/preview", new { parameters });
        Assert.True(previewResponse.IsSuccessStatusCode, await previewResponse.Content.ReadAsStringAsync());
        var preview = await previewResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Empty(preview.GetProperty("errors").EnumerateArray());
        var installResponse = await admin.PostAsJsonAsync($"/api/industry-packs/templates/{packId}/install", new
        {
            parameters, baseSha = preview.GetProperty("baseSha").GetString(), previewToken = preview.GetProperty("previewToken").GetString()
        });
        Assert.True(installResponse.IsSuccessStatusCode, await installResponse.Content.ReadAsStringAsync());
        return await installResponse.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static List<int> CollectTagReferences(JsonNode node)
    {
        var ids = new List<int>();
        Walk(node);
        return ids;

        void Walk(JsonNode? current)
        {
            switch (current)
            {
                case JsonObject obj:
                    foreach (var (name, value) in obj)
                    {
                        if (string.Equals(name, "tagId", StringComparison.OrdinalIgnoreCase) && value is JsonValue single && single.TryGetValue<int>(out var id))
                            ids.Add(id);
                        else if (string.Equals(name, "tags", StringComparison.OrdinalIgnoreCase) && value is JsonArray array)
                        {
                            foreach (var item in array)
                                if (item is JsonValue element && element.TryGetValue<int>(out var tagId)) ids.Add(tagId);
                        }
                        else Walk(value);
                    }
                    break;
                case JsonArray items:
                    foreach (var item in items) Walk(item);
                    break;
            }
        }
    }

    private static IndustryPackManifest LoadTestBenchManifest()
    {
        var folder = Path.Combine(FindRepoRoot(), "packs", "test-bench");
        var manifest = JsonSerializer.Deserialize<IndustryPackManifest>(File.ReadAllText(Path.Combine(folder, "manifest.json"), Encoding.UTF8), ProjectFormat.Json)!;
        manifest.Payload = JsonSerializer.Deserialize<ProjectPackage>(File.ReadAllText(Path.Combine(folder, "payload.json"), Encoding.UTF8), ProjectFormat.Json)!;
        foreach (var attachment in manifest.Attachments)
        {
            var content = File.ReadAllText(Path.Combine(folder, attachment.File!), Encoding.UTF8);
            attachment.Content = content;
            attachment.Sha256 = IndustryPackService.Sha256(content);
        }
        manifest.Checksum = IndustryPackService.Checksum(manifest.Payload);
        return manifest;
    }

    private static IndustryPackManifest Clone(IndustryPackManifest manifest) =>
        JsonSerializer.Deserialize<IndustryPackManifest>(JsonSerializer.Serialize(manifest, ProjectFormat.Json), ProjectFormat.Json)!;

    private static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Scada.sln"))) return dir.FullName;
        throw new InvalidOperationException("找不到解决方案根目录（Scada.sln）");
    }
}