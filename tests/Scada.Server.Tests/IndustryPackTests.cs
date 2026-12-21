using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scada.Core.Entities;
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
        var site = new AuthorizationTests.Site();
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
        var site = new AuthorizationTests.Site();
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
        var site = new AuthorizationTests.Site();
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