using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Scada.Server.Projects;

namespace Scada.Server.Tests;

public sealed class IndustryPackValidationTests
{
    private static IndustryPackManifest Clone(IndustryPackManifest manifest) =>
        JsonSerializer.Deserialize<IndustryPackManifest>(JsonSerializer.Serialize(manifest, ProjectFormat.Json), ProjectFormat.Json)!;

    private static IndustryPackManifest TestBench() => Clone(BuiltInIndustryPacks.Find("test-bench")!);

    private static void Rechecksum(IndustryPackManifest manifest) => manifest.Checksum = IndustryPackService.Checksum(manifest.Payload!);

    private static Dictionary<string, string> Defaults(IndustryPackManifest manifest) =>
        manifest.Parameters.ToDictionary(p => p.Key, p => p.Default ?? "");

    [Fact]
    public void AllBuiltInTemplatesPassFullStaticValidation()
    {
        var expectedChecks = new[]
        {
            "version", "structure", "parameters", "placeholders", "dependencies", "attachments", "checksum",
            "tag-ids", "alarm-bindings", "screen-bindings", "report-references", "recipe-fields", "simulation-coverage", "uninstall-restore"
        };
        foreach (var manifest in BuiltInIndustryPacks.All)
        {
            var report = IndustryPackService.ValidateAll(manifest);
            Assert.True(report.Valid, $"{manifest.PackId}: {string.Join(" | ", report.Errors)}");
            Assert.Empty(report.Errors);
            Assert.Equal(expectedChecks, report.Checks.Select(x => x.Id));
            Assert.DoesNotContain(report.Checks, x => x.Status == "fail");
            Assert.DoesNotContain(report.Checks.Where(x => x.Id is "tag-ids" or "alarm-bindings" or "screen-bindings" or "report-references" or "recipe-fields" or "uninstall-restore"), x => x.Status == "skip");
        }
        var simulation = IndustryPackService.ValidateAll(BuiltInIndustryPacks.Find("test-bench")!);
        Assert.Contains(simulation.Checks, x => x.Id == "simulation-coverage" && x.Status == "pass");
    }

    [Fact]
    public void ValidateAllCollectsEveryCategoryOfErrorForOneBrokenTemplate()
    {
        var manifest = TestBench();
        var sections = manifest.Payload!.Sections;
        // 1) duplicate tag ID + 2) missing alarm tagRef
        var tags = sections["tags"];
        tags.Add(new ProjectItem { Key = tags[0].Key, Data = (JsonObject)tags[0].Data.DeepClone() });
        sections["alarmRules"][0].Data["tagRef"] = "不存在的测点";
        // 3) missing screen tagRef
        var nodes = sections["screens"][1].Data["draft"]!["nodes"]!.AsArray();
        foreach (var node in nodes.OfType<JsonObject>())
        {
            if (node["tagRef"] is JsonValue value && value.TryGetValue<string>(out var tagRef))
            {
                node["tagRef"] = "不存在的画面测点";
                break;
            }
        }
        // 4) missing report tagRef
        var columns = sections["reportTemplates"][0].Data["columns"]!.AsArray();
        foreach (var column in columns.OfType<JsonObject>())
        {
            if (column["kind"]?.GetValue<string>() == "TagAvg") { column["tagRef"] = "不存在的报表测点"; break; }
        }
        // 5) recipe parameter value uses unknown key
        sections["recipeTemplates"][0].Data["recipes"]![0]!["values"]![0]!["key"] = "ghostParam";
        // 6) undefined placeholder; checksum becomes stale as well
        sections["devices"][0].Data["description"] = "{{missingParam}}";

        var report = IndustryPackService.ValidateAll(manifest);
        Assert.False(report.Valid);
        Assert.Contains(report.Errors, x => x.Contains("测点 ID 重复", StringComparison.Ordinal));
        Assert.Contains(report.Errors, x => x.Contains("报警规则", StringComparison.Ordinal) && x.Contains("引用的测点不存在", StringComparison.Ordinal));
        Assert.Contains(report.Errors, x => x.Contains("画面", StringComparison.Ordinal) && x.Contains("引用不存在的测点", StringComparison.Ordinal));
        Assert.Contains(report.Errors, x => x.Contains("报表", StringComparison.Ordinal) && x.Contains("引用了不存在的测点", StringComparison.Ordinal));
        Assert.Contains(report.Errors, x => x.Contains("配方", StringComparison.Ordinal) && x.Contains("未定义的参数", StringComparison.Ordinal));
        Assert.Contains(report.Errors, x => x.Contains("资源包占位符 missingParam 未在参数中定义", StringComparison.Ordinal));
        Assert.Contains(report.Errors, x => x.Contains("资源包校验和不匹配", StringComparison.Ordinal));
        Assert.Contains(report.Checks, x => x.Id == "tag-ids" && x.Status == "fail");
        Assert.Contains(report.Checks, x => x.Id == "placeholders" && x.Status == "fail");
        Assert.Contains(report.Checks, x => x.Id == "checksum" && x.Status == "fail");
        // Validate keeps returning the first error for legacy callers.
        Assert.Equal(report.Errors[0], IndustryPackService.Validate(manifest));
    }

    [Fact]
    public void ValidateAllChecksVersionDependenciesAttachmentsAndUninstallClosure()
    {
        var manifest = TestBench();
        manifest.Version = "01.0.0";
        manifest.Source = "scada-samples/test-bench@01.0.0";
        manifest.Dependencies = [new IndustryPackDependency { PackId = "test-bench", Version = "1.0" }, new IndustryPackDependency { PackId = "test-bench", Version = "1.0.0" }];
        manifest.Attachments[0].Content += "tampered";
        manifest.Payload!.Sections["screens"][0].Data["draft"]!["nodes"]!.AsArray().Add(new JsonObject
        {
            ["id"] = "bad-ref", ["type"] = "value", ["x"] = 0, ["y"] = 0, ["width"] = 10, ["height"] = 10, ["text"] = "",
            ["tagRef"] = "不存在的测点"
        });
        var report = IndustryPackService.ValidateAll(manifest);
        Assert.False(report.Valid);
        Assert.Contains(report.Errors, x => x == "资源包版本须为 x.y.z");
        Assert.Contains(report.Errors, x => x.Contains("资源包须声明来源与版本标识", StringComparison.Ordinal));
        Assert.Contains(report.Errors, x => x.Contains("依赖项版本须为 x.y.z", StringComparison.Ordinal));
        Assert.Contains(report.Errors, x => x == "模板不能依赖自身");
        Assert.Contains(report.Errors, x => x.Contains("依赖项重复", StringComparison.Ordinal));
        Assert.Contains(report.Errors, x => x.Contains("资源包附件 simulation-points 校验和不匹配", StringComparison.Ordinal));
        Assert.Contains(report.Errors, x => x.Contains("引用不存在的测点：不存在的测点", StringComparison.Ordinal));
    }

    [Fact]
    public void ValidateAllDetectsCyclesAndExplicitNumbersInTemplates()
    {
        var manifest = TestBench();
        var sections = manifest.Payload!.Sections;
        // Self-contained template must not hard-code numeric IDs.
        sections["screens"][0].Data["draft"]!["nodes"]![0]!["tagId"] = 42;
        // Foreign environment reference breaks full uninstall.
        sections["devices"][0].Data["gatewayRef"] = "现场网关";
        var report = IndustryPackService.ValidateAll(manifest);
        Assert.Contains(report.Errors, x => x.Contains("不能写死内部编号 tagId=42", StringComparison.Ordinal));
        Assert.Contains(report.Errors, x => x.Contains("引用外部环境对象", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ValidateEndpointReturnsCompleteErrorListAndPreviewReturnsErrorsArray()
    {
        await using var site = new AuthorizationTests.Site();
        await site.InitializeAsync();
        using var admin = await site.ClientAsync("admin");
        var manifest = TestBench();
        var sections = manifest.Payload!.Sections;
        sections["alarmRules"][0].Data["tagRef"] = "missing-tag";
        sections["screens"][0].Data["draft"]!["nodes"]![0]!["tagId"] = 42;
        sections["screens"][1].Data["draft"]!["nodes"]![2]!["tagRef"] = "missing-screen-tag";
        sections["devices"][0].Data["description"] = "{{notDefined}}";

        var validateResponse = await admin.PostAsJsonAsync("/api/industry-packs/validate", new { manifest });
        Assert.True(validateResponse.IsSuccessStatusCode, await validateResponse.Content.ReadAsStringAsync());
        var validated = await validateResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(validated.GetProperty("valid").GetBoolean());
        Assert.True(validated.GetProperty("errors").GetArrayLength() >= 3);
        Assert.True(validated.GetProperty("checks").GetArrayLength() >= 10);
        Assert.Contains(validated.GetProperty("errors").EnumerateArray(), x => x.GetString()!.Contains("未在参数中定义", StringComparison.Ordinal));

        var preview = await admin.PostAsJsonAsync("/api/industry-packs/preview", new { manifest });
        Assert.Equal(HttpStatusCode.BadRequest, preview.StatusCode);
        var problem = await preview.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(problem.GetProperty("errors").GetArrayLength() >= 3);
        Assert.True(problem.GetProperty("issues").GetArrayLength() >= 3);

        var templateValidation = await admin.PostAsJsonAsync("/api/industry-packs/templates/vacuum-cleaner-test/validate", new { });
        Assert.True(templateValidation.IsSuccessStatusCode, await templateValidation.Content.ReadAsStringAsync());
        var templateValid = await templateValidation.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(templateValid.GetProperty("valid").GetBoolean());
        Assert.Empty(templateValid.GetProperty("errors").EnumerateArray());
    }

    [Fact]
    public async Task UpgradeDiffShowsCompatibilityParameterObjectAndDependencyChanges()
    {
        await using var site = new AuthorizationTests.Site();
        await site.InitializeAsync();
        using var admin = await site.ClientAsync("admin");

        // Not installed yet: compatibility reports a new install and does not block.
        var fresh = await admin.GetFromJsonAsync<JsonElement>("/api/industry-packs/templates/test-bench/upgrade-diff");
        Assert.False(fresh.GetProperty("installed").GetBoolean());
        Assert.False(fresh.GetProperty("comparable").GetBoolean());
        Assert.True(fresh.GetProperty("compatible").GetBoolean());
        Assert.Equal("new", fresh.GetProperty("installKind").GetString());

        var manifest = TestBench();
        var parameters = Defaults(manifest);
        var previewResponse = await admin.PostAsJsonAsync("/api/industry-packs/templates/test-bench/preview", new { parameters });
        Assert.True(previewResponse.IsSuccessStatusCode, await previewResponse.Content.ReadAsStringAsync());
        var preview = await previewResponse.Content.ReadFromJsonAsync<JsonElement>();
        var installResponse = await admin.PostAsJsonAsync("/api/industry-packs/templates/test-bench/install", new
        {
            parameters, baseSha = preview.GetProperty("baseSha").GetString(), previewToken = preview.GetProperty("previewToken").GetString()
        });
        Assert.True(installResponse.IsSuccessStatusCode, await installResponse.Content.ReadAsStringAsync());

        var same = await admin.GetFromJsonAsync<JsonElement>("/api/industry-packs/templates/test-bench/upgrade-diff");
        Assert.True(same.GetProperty("installed").GetBoolean());
        Assert.True(same.GetProperty("comparable").GetBoolean());
        Assert.Equal("reinstall", same.GetProperty("installKind").GetString());
        Assert.True(same.GetProperty("isSameVersion").GetBoolean());
        Assert.True(same.GetProperty("compatible").GetBoolean());
        Assert.Equal("1.0.0", same.GetProperty("installedVersion").GetString());
        Assert.Equal("1.0.0", same.GetProperty("targetVersion").GetString());
        Assert.Empty(same.GetProperty("added").EnumerateArray());
        Assert.Empty(same.GetProperty("removed").EnumerateArray());
        Assert.Empty(same.GetProperty("changed").EnumerateArray());

        // Candidate v2.0.0: changed device field, added parameter/object, missing dependency -> blocker + full diff.
        var candidate = Clone(manifest);
        candidate.Version = "2.0.0";
        candidate.Source = "scada-samples/test-bench@2.0.0";
        candidate.Payload!.Sections["devices"][0].Data["pollIntervalMs"] = 2000;
        candidate.Parameters.Add(new IndustryPackParameter { Key = "lineCode", Label = "产线编号", Type = "string", Default = "L1", Required = false });
        candidate.Payload.Sections["areas"] = [new ProjectItem { Key = "新增区域", Data = new JsonObject { ["name"] = "新增区域" } }];
        candidate.Dependencies = [new IndustryPackDependency { PackId = "base-pack", Version = "1.0.0" }];
        Rechecksum(candidate);
        Assert.True(IndustryPackService.ValidateAll(candidate).Valid);

        var response = await admin.PostAsJsonAsync("/api/industry-packs/compatibility", new { manifest = candidate });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        var diff = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(diff.GetProperty("installed").GetBoolean());
        Assert.True(diff.GetProperty("isUpgrade").GetBoolean());
        Assert.False(diff.GetProperty("isDowngrade").GetBoolean());
        Assert.Equal("upgrade", diff.GetProperty("installKind").GetString());
        Assert.Equal("1.0.0", diff.GetProperty("installedVersion").GetString());
        Assert.Equal("2.0.0", diff.GetProperty("targetVersion").GetString());
        Assert.False(diff.GetProperty("compatible").GetBoolean());
        Assert.False(diff.GetProperty("canInstall").GetBoolean());
        Assert.Contains(diff.GetProperty("blockers").EnumerateArray(), x => x.GetString()!.Contains("缺少依赖包 base-pack 1.0.0", StringComparison.Ordinal));
        Assert.Contains(diff.GetProperty("parameterChanges").EnumerateArray(), x =>
            x.GetProperty("key").GetString() == "lineCode" && x.GetProperty("change").GetString() == "added" && x.GetProperty("after").GetString()!.Contains("default=L1", StringComparison.Ordinal));
        var changed = diff.GetProperty("changed").EnumerateArray().Single(x => x.GetProperty("section").GetString() == "devices");
        Assert.Equal("{{stationName}}", changed.GetProperty("key").GetString());
        Assert.Contains(changed.GetProperty("fields").EnumerateArray(), x =>
            x.GetProperty("field").GetString() == "pollIntervalMs" && x.GetProperty("before").GetString() == "1000" && x.GetProperty("after").GetString() == "2000");
        Assert.Contains(diff.GetProperty("added").EnumerateArray(), x => x.GetProperty("section").GetString() == "areas" && x.GetProperty("key").GetString() == "新增区域");
        Assert.Contains(diff.GetProperty("dependencyChanges").EnumerateArray(), x =>
            x.GetProperty("packId").GetString() == "base-pack" && x.GetProperty("change").GetString() == "added" && !x.GetProperty("satisfied").GetBoolean());

        // Downgrade is blocked.
        var downgrade = Clone(manifest);
        downgrade.Version = "0.9.0";
        downgrade.Source = "scada-samples/test-bench@0.9.0";
        Rechecksum(downgrade);
        var downgradeResponse = await admin.PostAsJsonAsync("/api/industry-packs/compatibility", new { manifest = downgrade });
        var downgradeDiff = await downgradeResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("downgrade", downgradeDiff.GetProperty("installKind").GetString());
        Assert.False(downgradeDiff.GetProperty("compatible").GetBoolean());
        Assert.Contains(downgradeDiff.GetProperty("blockers").EnumerateArray(), x => x.GetString()!.Contains("不能降级安装", StringComparison.Ordinal));
    }

    [Fact]
    public void CompatibilityCompareHandlesDependenciesMinProductAndBreakingParameterChanges()
    {
        var oldManifest = TestBench();
        oldManifest.Version = "1.0.0";
        oldManifest.Source = "scada-samples/test-bench@1.0.0";
        var candidate = Clone(oldManifest);
        candidate.Version = "1.1.0";
        candidate.Source = "scada-samples/test-bench@1.1.0";
        candidate.MinProductVersion = "2099.01";
        candidate.Dependencies = [new IndustryPackDependency { PackId = "helper-pack", Version = "1.2.0" }];
        var plc = candidate.Parameters.Single(x => x.Key == "plcBaseAddress");
        plc.Type = "string";
        var report = IndustryPackCompatibility.Compare(oldManifest, candidate, new Dictionary<string, string> { ["helper-pack"] = "1.0.0" });
        Assert.True(report.IsUpgrade);
        Assert.False(report.Compatible);
        Assert.Contains(report.Blockers, x => x.Contains("资源包需要产品版本 2099.01 或更高", StringComparison.Ordinal));
        Assert.Contains(report.Blockers, x => x.Contains("依赖包 helper-pack 版本过低：需要 1.2.0，已安装 1.0.0", StringComparison.Ordinal));
        Assert.Contains(report.ParameterChanges, x => x.Key == "plcBaseAddress" && x.Change == "changed" && x.Breaking);
        Assert.Contains(report.Warnings, x => x.Contains("plcBaseAddress", StringComparison.Ordinal));
    }
}