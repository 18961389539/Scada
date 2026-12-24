using System.Diagnostics;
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

/// <summary>01 工程模板复制（B1）：规划器安全裁剪单测 + 预览/提交/冲突/权限端到端用例。</summary>
public sealed class ProjectCloneTests
{
    private static Dictionary<string, string> StationB(string ip = "192.168.10.32", string stationName = "2#吸尘器测试台") => new()
    {
        ["stationName"] = stationName,
        ["productModel"] = "VC-2000",
        ["tagPrefix"] = "VC2-",
        ["deviceIp"] = ip,
        ["plcAddress"] = "2",
        ["plcBaseAddress"] = "100"
    };

    [Fact]
    public void PlannerDisablesDevicesCalcJobsWriteTagsAndScrubsCredentialsWithoutTouchingSource()
    {
        var source = new ProjectPackage
        {
            Sections =
            {
                ["roles"] = [new ProjectItem { Key = "admin", Data = new JsonObject { ["name"] = "admin" } }],
                ["devices"] =
                [
                    new ProjectItem
                    {
                        Key = "站A",
                        Data = new JsonObject
                        {
                            ["name"] = "站A", ["protocol"] = "ModbusTcp", ["host"] = "10.0.0.5", ["port"] = 502,
                            ["stationNumber"] = 1, ["enabled"] = true, ["password"] = "test-pass",
                            ["nested"] = new JsonObject { ["token"] = "tok-123" }
                        }
                    }
                ],
                ["tags"] =
                [
                    new ProjectItem
                    {
                        Key = "站A/T1",
                        Data = new JsonObject { ["name"] = "T1", ["writable"] = true, ["unit"] = "{{unit}}" }
                    }
                ],
                ["controlPoints"] =
                [
                    new ProjectItem { Key = "站A/T1", Data = new JsonObject { ["tagRef"] = "站A/T1", ["dualApproval"] = true } }
                ],
                ["calcJobs"] =
                [
                    new ProjectItem
                    {
                        Key = "任务",
                        Data = new JsonObject { ["name"] = "任务", ["enabled"] = true, ["script"] = "return Address + offset;" }
                    }
                ],
                ["scriptLibraries"] =
                [
                    new ProjectItem { Key = "lib", Data = new JsonObject { ["name"] = "lib", ["script"] = "var addr = baseAddr + 1;" } }
                ],
                ["alarmRules"] =
                [
                    new ProjectItem { Key = "站A/T1|low", Data = new JsonObject { ["key"] = "low", ["enabled"] = true } }
                ]
            }
        };

        var prepared = ProjectClonePlanner.Prepare(source);

        // 角色/授权与写控制策略不随模板复制；其余对象保留并建立映射。
        Assert.Empty(prepared.Payload.Section("roles"));
        Assert.Empty(prepared.Payload.Section("controlPoints"));
        Assert.Equal(2, prepared.ExcludedSections.Count);
        Assert.Contains(prepared.ExcludedSections, item => item.Section == "roles" && item.Count == 1);
        Assert.Contains(prepared.ExcludedSections, item => item.Section == "controlPoints" && item.Count == 1);
        Assert.Contains(prepared.Objects, item => item.Section == "devices" && item.SourceKey == "站A" && item.TargetKey == "站A");
        Assert.Single(prepared.Payload.Section("alarmRules"));

        // 新设备停用、外部连接登记、凭据与未绑定占位符清空并列为待绑定项。
        var device = prepared.Payload.Section("devices").Single().Data!;
        Assert.False(device!["enabled"]!.GetValue<bool>());
        Assert.Equal("", device["password"]!.GetValue<string>());
        Assert.Equal("", device["nested"]!["token"]!.GetValue<string>());
        var external = Assert.Single(prepared.ExternalConnections);
        Assert.Equal(("ModbusTcp", "10.0.0.5", 502, "1", false), (external.Protocol, external.Host, external.Port, external.StationNumber, external.EnabledAfterClone));
        Assert.Contains(prepared.PendingBindings, item => item.Field == "$.password" && item.Reason.Contains("凭据", StringComparison.Ordinal));
        Assert.Contains(prepared.PendingBindings, item => item.Field == "$.nested.token");

        // 未绑定占位符清空并登记待绑定；测点可写性保持模板语义（配方校验依赖可写测点）。
        var tag = prepared.Payload.Section("tags").Single().Data!;
        Assert.True(tag["writable"]!.GetValue<bool>());
        Assert.Equal("", tag["unit"]!.GetValue<string>());
        Assert.Contains(prepared.PendingBindings, item => item.Section == "tags" && item.Field == "$.unit");
        // 脚本调度停用，脚本与动态地址进入人工复核。
        var job = prepared.Payload.Section("calcJobs").Single().Data!;
        Assert.False(job["enabled"]!.GetValue<bool>());
        Assert.Contains(prepared.ManualReviews, item => item.Section == "calcJobs" && item.Key == "任务");
        Assert.Contains(prepared.ManualReviews, item => item.Section == "scriptLibraries" && item.Key == "lib");
        Assert.Equal((1, 1, 1), (prepared.Safety.Devices, prepared.Safety.CalcJobs, prepared.Safety.ControlItems));
        Assert.True(prepared.Safety.DevicesDisabled && prepared.Safety.CalcJobsDisabled && prepared.Safety.WriteControlDisabled);
        Assert.Contains(prepared.Safety.Notes, note => note.Contains("新设备初始停用", StringComparison.Ordinal));

        // 原件不被修改（预览与提交可用同一份渲染结果重复计算）。
        Assert.True(source.Section("devices").Single().Data!["enabled"]!.GetValue<bool>());
        Assert.Equal("test-pass", source.Section("devices").Single().Data!["password"]!.GetValue<string>());
        Assert.Equal("{{unit}}", source.Section("tags").Single().Data!["unit"]!.GetValue<string>());
        Assert.Single(source.Section("roles"));
    }

    [Fact]
    public async Task PreviewAndCommitCloneStationBDisabledByDefaultAndStoresMapping()
    {
        await using var site = new AuthorizationTests.Site();
        await site.InitializeAsync();
        using var admin = await site.ClientAsync("admin");
        var parameters = StationB();

        var stopwatch = Stopwatch.StartNew();
        var previewResponse = await admin.PostAsJsonAsync("/api/project-clone/preview", new { packId = "vacuum-cleaner-test", parameters });
        stopwatch.Stop();
        Assert.True(previewResponse.IsSuccessStatusCode, await previewResponse.Content.ReadAsStringAsync());
        var preview = await previewResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(preview.GetProperty("ready").GetBoolean());
        Assert.True(stopwatch.ElapsedMilliseconds < 5000, $"预览耗时 {stopwatch.ElapsedMilliseconds}ms 超过 5 秒");

        var summary = preview.GetProperty("summary");
        var mappings = preview.GetProperty("mappings").EnumerateArray().ToList();
        Assert.True(summary.GetProperty("added").GetInt32() > 0);
        Assert.Equal(0, summary.GetProperty("conflicts").GetInt32());
        Assert.Equal(0, summary.GetProperty("excluded").GetInt32());
        Assert.Equal(summary.GetProperty("total").GetInt32(), mappings.Count);
        Assert.Equal(mappings.Count, summary.GetProperty("added").GetInt32() + summary.GetProperty("reused").GetInt32() + summary.GetProperty("conflicts").GetInt32());
        Assert.Contains(mappings, item => item.GetProperty("targetKey").GetString() == "2#吸尘器测试台/VC2-真空度"
            && item.GetProperty("action").GetString() == "add" && item.GetProperty("actionLabel").GetString() == "新增");
        Assert.All(mappings, item => Assert.False(string.IsNullOrWhiteSpace(item.GetProperty("targetKey").GetString())));

        var safety = preview.GetProperty("safety");
        Assert.True(safety.GetProperty("devicesDisabled").GetBoolean());
        Assert.True(safety.GetProperty("calcJobsDisabled").GetBoolean());
        Assert.True(safety.GetProperty("writeControlDisabled").GetBoolean());
        Assert.True(safety.GetProperty("devices").GetInt32() > 0);
        var external = preview.GetProperty("externalConnections")[0];
        Assert.Equal("192.168.10.32", external.GetProperty("host").GetString());
        Assert.Equal("2", external.GetProperty("stationNumber").GetString());
        Assert.Empty(preview.GetProperty("pendingBindings").EnumerateArray());

        var commitResponse = await admin.PostAsJsonAsync("/api/project-clone/commit", new
        {
            packId = "vacuum-cleaner-test", parameters,
            baseSha = preview.GetProperty("baseSha").GetString(),
            previewToken = preview.GetProperty("previewToken").GetString()
        });
        Assert.True(commitResponse.IsSuccessStatusCode, await commitResponse.Content.ReadAsStringAsync());
        var commit = await commitResponse.Content.ReadFromJsonAsync<JsonElement>();
        var apply = commit.GetProperty("apply");
        Assert.Equal(0, apply.GetProperty("errors").GetArrayLength());
        Assert.Equal(0, apply.GetProperty("forbidden").GetArrayLength());
        var versionId = apply.GetProperty("versionId").GetInt32();
        Assert.True(versionId > 0);
        Assert.Equal("done", apply.GetProperty("publish").GetProperty("stage").GetString());
        var recordId = commit.GetProperty("recordId").GetInt32();
        Assert.True(recordId > 0);

        var config = site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
        await using (var db = await config.CreateDbContextAsync())
        {
            var device = await db.Devices.AsNoTracking().SingleAsync(x => x.Name == "2#吸尘器测试台");
            Assert.False(device.Enabled);
            Assert.Equal("192.168.10.32", device.Host);
            Assert.Equal(2, device.StationNumber);
            var tags = await db.Tags.AsNoTracking().Where(x => x.DeviceId == device.Id).ToListAsync();
            Assert.NotEmpty(tags);
            Assert.All(tags, tag => Assert.StartsWith("VC2-", tag.Name, StringComparison.Ordinal));
            var record = await db.ProjectCloneRecords.AsNoTracking().SingleAsync(x => x.Id == recordId);
            Assert.Equal("vacuum-cleaner-test", record.PackId);
            Assert.Equal("1.0.0", record.PackVersion);
            Assert.Equal("scada-samples/vacuum-cleaner-test@1.0.0", record.PackSource);
            Assert.Equal(64, record.PackChecksum.Length);
            Assert.Equal(versionId, record.VersionId);
            Assert.Equal("admin", record.Operator);
            Assert.Contains("2#吸尘器测试台", record.ParametersJson);
            Assert.Contains("VC2-真空度", record.MappingJson);
            Assert.Contains("devicesDisabled", record.SafetyJson);
            // 提交后生成可追溯的配置版本快照（存在对应 import 版本，可回滚到克隆前）。
            var version = await db.ConfigVersions.AsNoTracking().SingleAsync(x => x.Id == versionId);
            Assert.Equal("import", version.Kind);
            Assert.Contains("2#吸尘器测试台", version.PackageJson);
        }
    }

    [Fact]
    public async Task RepeatedCommitIsRejectedAndDoesNotDuplicateObjects()
    {
        await using var site = new AuthorizationTests.Site();
        await site.InitializeAsync();
        using var admin = await site.ClientAsync("admin");
        var parameters = StationB();
        var preview = await PreviewAsync(admin, parameters);
        var body = new
        {
            packId = "vacuum-cleaner-test", parameters,
            baseSha = preview.GetProperty("baseSha").GetString(),
            previewToken = preview.GetProperty("previewToken").GetString()
        };
        var first = await admin.PostAsJsonAsync("/api/project-clone/commit", body);
        Assert.True(first.IsSuccessStatusCode, await first.Content.ReadAsStringAsync());

        // 同一申请重复提交：配置基线已变化，返回 409，不重复建对象。
        var second = await admin.PostAsJsonAsync("/api/project-clone/commit", body);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);

        var config = site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
        await using var db = await config.CreateDbContextAsync();
        Assert.Equal(1, await db.Devices.CountAsync(x => x.Name == "2#吸尘器测试台"));
        Assert.Equal(1, await db.ProjectCloneRecords.CountAsync());
        Assert.Equal(1, await db.ConfigVersions.CountAsync(x => x.Kind == "import"));
    }

    [Fact]
    public async Task ConflictPreviewIsNotReadyAndCommitIsBlockedWithoutPartialWrites()
    {
        await using var site = new AuthorizationTests.Site();
        await site.InitializeAsync();
        using var admin = await site.ClientAsync("admin");
        var firstPreview = await PreviewAsync(admin, StationB());
        var firstCommit = await admin.PostAsJsonAsync("/api/project-clone/commit", new
        {
            packId = "vacuum-cleaner-test", parameters = StationB(),
            baseSha = firstPreview.GetProperty("baseSha").GetString(),
            previewToken = firstPreview.GetProperty("previewToken").GetString()
        });
        Assert.True(firstCommit.IsSuccessStatusCode, await firstCommit.Content.ReadAsStringAsync());

        // 同名工站但 PLC 地址不同：冲突项定位到对象，预览不可提交，提交返回 409 且目标库不变。
        var conflicting = StationB(ip: "192.168.10.99");
        var preview = await PreviewAsync(admin, conflicting);
        Assert.False(preview.GetProperty("ready").GetBoolean());
        var summary = preview.GetProperty("summary");
        Assert.True(summary.GetProperty("conflicts").GetInt32() > 0);
        var conflict = preview.GetProperty("mappings").EnumerateArray()
            .Single(item => item.GetProperty("targetKey").GetString() == "2#吸尘器测试台");
        Assert.Equal("skip", conflict.GetProperty("action").GetString());
        Assert.Equal("冲突（跳过）", conflict.GetProperty("actionLabel").GetString());

        var commit = await admin.PostAsJsonAsync("/api/project-clone/commit", new
        {
            packId = "vacuum-cleaner-test", parameters = conflicting,
            baseSha = preview.GetProperty("baseSha").GetString(),
            previewToken = preview.GetProperty("previewToken").GetString()
        });
        Assert.Equal(HttpStatusCode.Conflict, commit.StatusCode);

        var config = site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
        await using var db = await config.CreateDbContextAsync();
        var device = await db.Devices.AsNoTracking().SingleAsync(x => x.Name == "2#吸尘器测试台");
        Assert.Equal("192.168.10.32", device.Host);
        Assert.False(device.Enabled);
        Assert.Equal(1, await db.ProjectCloneRecords.CountAsync());
    }

    [Fact]
    public async Task MissingInvalidOrUnknownParametersAndMissingPreviewTokenAreRejectedWithoutWrites()
    {
        await using var site = new AuthorizationTests.Site();
        await site.InitializeAsync();
        using var admin = await site.ClientAsync("admin");

        var missing = StationB();
        missing["stationName"] = " ";
        var missingResponse = await admin.PostAsJsonAsync("/api/project-clone/preview", new { packId = "vacuum-cleaner-test", parameters = missing });
        Assert.Equal(HttpStatusCode.BadRequest, missingResponse.StatusCode);
        Assert.Contains("工站名称", await missingResponse.Content.ReadAsStringAsync());

        var invalid = StationB();
        invalid["plcAddress"] = "abc";
        var invalidResponse = await admin.PostAsJsonAsync("/api/project-clone/preview", new { packId = "vacuum-cleaner-test", parameters = invalid });
        Assert.Equal(HttpStatusCode.BadRequest, invalidResponse.StatusCode);
        Assert.Contains("PLC 站号", await invalidResponse.Content.ReadAsStringAsync());

        var unknown = StationB();
        unknown["serialNumber"] = "SN-001";
        var unknownResponse = await admin.PostAsJsonAsync("/api/project-clone/preview", new { packId = "vacuum-cleaner-test", parameters = unknown });
        Assert.Equal(HttpStatusCode.BadRequest, unknownResponse.StatusCode);
        Assert.Contains("serialNumber", await unknownResponse.Content.ReadAsStringAsync());

        var unknownPack = await admin.PostAsJsonAsync("/api/project-clone/preview", new { packId = "no-such-pack", parameters = StationB() });
        Assert.Equal(HttpStatusCode.NotFound, unknownPack.StatusCode);

        // 缺预览凭据的提交被拒绝，目标库无部分写入。
        var noToken = await admin.PostAsJsonAsync("/api/project-clone/commit", new { packId = "vacuum-cleaner-test", parameters = StationB() });
        Assert.Equal(HttpStatusCode.BadRequest, noToken.StatusCode);

        var config = site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
        await using var db = await config.CreateDbContextAsync();
        Assert.Equal(0, await db.Devices.CountAsync(x => x.Name == "2#吸尘器测试台"));
        Assert.Equal(0, await db.ProjectCloneRecords.CountAsync());
    }

    [Fact]
    public async Task CloneEndpointsRequireGlobalConfigurePermission()
    {
        await using var site = new AuthorizationTests.Site();
        await site.InitializeAsync();
        using var operatorClient = await site.ClientAsync("opA");
        using var areaConfigurator = await site.ClientAsync("cfgA");

        var opPreview = await operatorClient.PostAsJsonAsync("/api/project-clone/preview", new { packId = "vacuum-cleaner-test", parameters = StationB() });
        Assert.Equal(HttpStatusCode.Forbidden, opPreview.StatusCode);
        var cfgCommit = await areaConfigurator.PostAsJsonAsync("/api/project-clone/commit", new { packId = "vacuum-cleaner-test", parameters = StationB() });
        Assert.Equal(HttpStatusCode.Forbidden, cfgCommit.StatusCode);
    }

    private static async Task<JsonElement> PreviewAsync(HttpClient admin, Dictionary<string, string> parameters)
    {
        var response = await admin.PostAsJsonAsync("/api/project-clone/preview", new { packId = "vacuum-cleaner-test", parameters });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }
}
