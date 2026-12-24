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
/// B0-2 三站样机夹具：A/B/C 参数与差异在 tests/fixtures/delivery/stations.json 固定下来，
/// 并实际用吸尘器模板安装三站验证参数互不覆盖（B、C 不改写 A 的设备地址与测点前缀）。
/// </summary>
public sealed class DeliveryStationFixtureTests
{
    [Fact]
    public void StationFixtureCoversTemplateParametersAndDeclaresDifferences()
    {
        using var stationsDoc = JsonDocument.Parse(File.ReadAllText(FixturePath("stations.json")));
        using var templateDoc = JsonDocument.Parse(File.ReadAllText(RepoPath("packs", "vacuum-cleaner-test", "template.json")));
        var root = stationsDoc.RootElement;
        var template = templateDoc.RootElement;

        Assert.Equal("vacuum-cleaner-test", root.GetProperty("template").GetString());
        Assert.Equal("1.0.0", root.GetProperty("templateVersion").GetString());
        Assert.Equal("vacuum-cleaner-test", template.GetProperty("packId").GetString());
        Assert.Equal(root.GetProperty("templateVersion").GetString(), template.GetProperty("version").GetString());

        var requiredKeys = template.GetProperty("parameters").EnumerateArray()
            .Select(parameter => parameter.GetProperty("key").GetString()!).ToArray();
        var stations = root.GetProperty("stations").EnumerateArray().ToList();
        Assert.Equal(["A", "B", "C"], stations.Select(station => station.GetProperty("id").GetString()!).ToArray());

        foreach (var station in stations)
        {
            var parameters = station.GetProperty("parameters").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!);
            // 模板声明的每个参数都必须提供，且不得夹带模板未声明的参数（现场差异另放 fieldOverrides）。
            Assert.Equal(requiredKeys.OrderBy(k => k, StringComparer.Ordinal), parameters.Keys.OrderBy(k => k, StringComparer.Ordinal));
            Assert.All(parameters.Values, value => Assert.False(string.IsNullOrWhiteSpace(value)));
        }

        var byId = stations.ToDictionary(s => s.GetProperty("id").GetString()!, s =>
            s.GetProperty("parameters").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!));
        // 三站必须使用互不相同的设备标识，避免误连原设备。
        Assert.Equal(3, new[] { byId["A"]["stationName"], byId["B"]["stationName"], byId["C"]["stationName"] }.Distinct().Count());
        Assert.Equal(3, new[] { byId["A"]["tagPrefix"], byId["B"]["tagPrefix"], byId["C"]["tagPrefix"] }.Distinct().Count());
        Assert.Equal(3, new[] { byId["A"]["deviceIp"], byId["B"]["deviceIp"], byId["C"]["deviceIp"] }.Distinct().Count());
        Assert.Equal(3, new[] { byId["A"]["plcAddress"], byId["B"]["plcAddress"], byId["C"]["plcAddress"] }.Distinct().Count());
        Assert.NotEqual(byId["A"]["productModel"], byId["B"]["productModel"]);

        // A 为已验收样机，不声明现场覆盖；B 与 A 差异全部通过模板参数表达；C 额外保留独立阈值。
        Assert.Empty(stations[0].GetProperty("fieldOverrides").EnumerateObject());
        Assert.Empty(stations[1].GetProperty("fieldOverrides").EnumerateObject());
        var overrides = stations[2].GetProperty("fieldOverrides").EnumerateObject().ToList();
        var threshold = Assert.Single(overrides);
        Assert.Equal("vacuumAlarmThreshold", threshold.Name);
        Assert.Equal(JsonValueKind.Number, threshold.Value.ValueKind);
        Assert.False(byId["C"].ContainsKey("vacuumAlarmThreshold"));
    }

    [Fact]
    public async Task ThreeStationsInstallIndependentlyFromSameFixture()
    {
        var fixture = LoadStations();
        await using var site = new AuthorizationTests.Site();
        await site.InitializeAsync();
        using var admin = await site.ClientAsync("admin");

        foreach (var station in fixture)
            await InstallTemplateAsync(admin, station.Parameters);

        var config = site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
        await using var db = await config.CreateDbContextAsync();
        foreach (var station in fixture)
        {
            var device = await db.Devices.AsNoTracking().SingleAsync(x => x.Name == station.StationName);
            Assert.Equal(station.Parameters["deviceIp"], device.Host);
            Assert.Equal(int.Parse(station.Parameters["plcAddress"]), device.StationNumber);
            var tags = await db.Tags.AsNoTracking().Where(x => x.DeviceId == device.Id).ToListAsync();
            Assert.NotEmpty(tags);
            Assert.All(tags, tag => Assert.StartsWith(station.Parameters["tagPrefix"], tag.Name, StringComparison.Ordinal));
        }
        Assert.Equal(3, await db.Devices.CountAsync(x => x.Name.EndsWith("吸尘器测试台") || x.Name.Contains("吸尘器测试台")));
        // 装完 C 后 A/B 仍指向各自 PLC，未被后装的站覆盖。
        var deviceA = await db.Devices.AsNoTracking().SingleAsync(x => x.Name == fixture[0].StationName);
        var deviceB = await db.Devices.AsNoTracking().SingleAsync(x => x.Name == fixture[1].StationName);
        Assert.Equal(fixture[0].Parameters["deviceIp"], deviceA.Host);
        Assert.Equal(fixture[1].Parameters["deviceIp"], deviceB.Host);
        Assert.NotEqual(deviceA.Host, deviceB.Host);
    }

    [Fact]
    public async Task InvalidStationPreviewReturnsProblemDetailsWithCodeMessageAndTraceId()
    {
        await using var site = new AuthorizationTests.Site();
        await site.InitializeAsync();
        using var admin = await site.ClientAsync("admin");
        var parameters = new Dictionary<string, string>(LoadStations()[0].Parameters) { ["plcAddress"] = "999" };

        var response = await admin.PostAsJsonAsync("/api/industry-packs/templates/vacuum-cleaner-test/preview", new { parameters });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("bad_request", body.RootElement.GetProperty("code").GetString());
        Assert.Contains("PLC 站号", body.RootElement.GetProperty("message").GetString());
        Assert.False(string.IsNullOrWhiteSpace(body.RootElement.GetProperty("traceId").GetString()));
    }

    [Fact]
    public async Task RepeatedStationInstallIsIdempotentAndKeepsSingleCopyOfTagsAndAlarms()
    {
        await using var site = new AuthorizationTests.Site();
        await site.InitializeAsync();
        using var admin = await site.ClientAsync("admin");
        var station = LoadStations()[0];
        await InstallTemplateAsync(admin, station.Parameters);

        var config = site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
        async Task<(int Devices, int Tags, int Alarms, int Screens, int Reports, int Recipes, int InstalledPacks)> CountAsync()
        {
            await using var db = await config.CreateDbContextAsync();
            var deviceIds = await db.Devices.Where(x => x.Name == station.StationName).Select(x => x.Id).ToListAsync();
            var tagIds = await db.Tags.Where(x => x.DeviceId != null && deviceIds.Contains(x.DeviceId.Value)).Select(x => x.Id).ToListAsync();
            return (
                deviceIds.Count,
                tagIds.Count,
                await db.AlarmRules.CountAsync(x => tagIds.Contains(x.TagId)),
                await db.ProcessScreens.CountAsync(x => x.Name == station.StationName + "主画面"),
                await db.ReportTemplates.CountAsync(x => x.Name == station.StationName + "测试报表"),
                await db.RecipeTemplates.CountAsync(x => x.Name == station.StationName + "测试配方"),
                await db.InstalledIndustryPacks.CountAsync(x => x.PackId == "vacuum-cleaner-test" && x.Version == "1.0.0"));
        }

        var before = await CountAsync();
        Assert.Equal((1, 11, 3, 1, 1, 1, 1), before);

        var second = await InstallTemplateAsync(admin, station.Parameters);
        Assert.Empty(second.GetProperty("errors").EnumerateArray());
        Assert.False(second.GetProperty("saved").GetBoolean());
        Assert.Equal(before, await CountAsync());
        await using (var db = await config.CreateDbContextAsync())
        {
            var device = await db.Devices.AsNoTracking().SingleAsync(x => x.Name == station.StationName);
            Assert.Equal(station.Parameters["deviceIp"], device.Host);
            Assert.Equal(int.Parse(station.Parameters["plcAddress"]), device.StationNumber);
        }
    }

    [Fact]
    public async Task FailedStationApplyRollsBackWithoutPollutingExistingOrLaterStations()
    {
        var fixture = LoadStations();
        await using var site = new AuthorizationTests.Site();
        await site.InitializeAsync();
        using var admin = await site.ClientAsync("admin");
        await InstallTemplateAsync(admin, fixture[0].Parameters);

        // 坏工站：设备和测点本身合法，但报警规则引用了不存在的测点，应用阶段必然失败并整体回滚。
        var template = BuiltInIndustryPacks.Find("vacuum-cleaner-test")!;
        var payload = JsonSerializer.Deserialize<ProjectPackage>(
            JsonSerializer.Serialize(template.Payload!, ProjectFormat.Json), ProjectFormat.Json)!;
        var device = payload.Sections["devices"][0];
        device.Key = "坏工站"; device.Data["name"] = "坏工站"; device.Data["host"] = "127.0.0.1"; device.Data["stationNumber"] = 9;
        var tag = payload.Sections["tags"][0];
        tag.Key = "坏工站/坏测点"; tag.Data["deviceRef"] = "坏工站"; tag.Data["name"] = "坏测点"; tag.Data["address"] = 0;
        var rule = payload.Sections["alarmRules"][0];
        rule.Key = "坏工站/坏测点|vacuumLow"; rule.Data["tagRef"] = "不存在工站/不存在测点";
        payload.Sections["devices"] = [device];
        payload.Sections["tags"] = [tag];
        payload.Sections["alarmRules"] = [rule];
        payload.Sections["screens"] = [];
        payload.Sections["reportTemplates"] = [];
        payload.Sections["recipeTemplates"] = [];
        var badManifest = new IndustryPackManifest
        {
            PackId = "bad-station-pack", Name = "坏工站测试包", Version = "1.0.0",
            Source = "scada-tests/bad-station-pack@1.0.0",
            Checksum = IndustryPackService.Checksum(payload), Payload = payload
        };

        var previewResponse = await admin.PostAsJsonAsync("/api/industry-packs/preview", new { manifest = badManifest });
        Assert.True(previewResponse.IsSuccessStatusCode, await previewResponse.Content.ReadAsStringAsync());
        var preview = await previewResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.NotEmpty(preview.GetProperty("errors").EnumerateArray());
        var badInstallResponse = await admin.PostAsJsonAsync("/api/industry-packs/install", new
        {
            manifest = badManifest,
            baseSha = preview.GetProperty("baseSha").GetString(),
            previewToken = preview.GetProperty("previewToken").GetString()
        });
        Assert.True(badInstallResponse.IsSuccessStatusCode, await badInstallResponse.Content.ReadAsStringAsync());
        Assert.NotEmpty((await badInstallResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors").EnumerateArray());

        var config = site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
        await using (var db = await config.CreateDbContextAsync())
        {
            Assert.False(await db.Devices.AnyAsync(x => x.Name == "坏工站"));
            Assert.False(await db.Tags.AnyAsync(x => x.Name == "坏测点"));
            Assert.False(await db.InstalledIndustryPacks.AnyAsync(x => x.PackId == "bad-station-pack"));
            var stationA = await db.Devices.AsNoTracking().SingleAsync(x => x.Name == fixture[0].StationName);
            Assert.Equal(fixture[0].Parameters["deviceIp"], stationA.Host);
            var tagsA = await db.Tags.AsNoTracking().Where(x => x.DeviceId == stationA.Id).ToListAsync();
            Assert.Equal(11, tagsA.Count);
            Assert.Equal(3, await db.AlarmRules.CountAsync(x => tagsA.Select(t => t.Id).Contains(x.TagId)));
        }

        // 失败工站不影响后续工站：B 照常安装且与 A 互不覆盖。
        await InstallTemplateAsync(admin, fixture[1].Parameters);
        await using (var db = await config.CreateDbContextAsync())
        {
            Assert.Equal(2, await db.Devices.CountAsync(x => x.Name.Contains("吸尘器测试台")));
            var stationA = await db.Devices.AsNoTracking().SingleAsync(x => x.Name == fixture[0].StationName);
            var stationB = await db.Devices.AsNoTracking().SingleAsync(x => x.Name == fixture[1].StationName);
            Assert.Equal(fixture[0].Parameters["deviceIp"], stationA.Host);
            Assert.Equal(fixture[1].Parameters["deviceIp"], stationB.Host);
            Assert.Equal(int.Parse(fixture[1].Parameters["plcAddress"]), stationB.StationNumber);
        }
    }

    [Fact]
    public async Task EmptyOptionalNumericParameterReturnsValidationErrorInsteadOf500()
    {
        await using var site = new AuthorizationTests.Site();
        await site.InitializeAsync();
        using var admin = await site.ClientAsync("admin");
        var template = BuiltInIndustryPacks.Find("vacuum-cleaner-test")!;
        var payload = JsonSerializer.Deserialize<ProjectPackage>(
            JsonSerializer.Serialize(template.Payload!, ProjectFormat.Json), ProjectFormat.Json)!;
        payload.Sections["tags"][0].Data["address"] = "{{offset}}";
        payload.Sections["devices"] = [payload.Sections["devices"][0]];
        payload.Sections["tags"] = [payload.Sections["tags"][0]];
        payload.Sections["alarmRules"] = [];
        payload.Sections["screens"] = [];
        payload.Sections["reportTemplates"] = [];
        payload.Sections["recipeTemplates"] = [];
        var manifest = new IndustryPackManifest
        {
            PackId = "optional-number-pack", Name = "可选数值参数包", Version = "1.0.0",
            Source = "scada-tests/optional-number-pack@1.0.0",
            Parameters = [.. template.Parameters, new IndustryPackParameter { Key = "offset", Label = "起始地址", Type = "number", Required = false }],
            Checksum = IndustryPackService.Checksum(payload), Payload = payload
        };

        var response = await admin.PostAsJsonAsync("/api/industry-packs/preview", new { manifest, parameters = new Dictionary<string, string>() });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("bad_request", body.RootElement.GetProperty("code").GetString());
        Assert.Contains("起始地址", body.RootElement.GetProperty("message").GetString());
        Assert.False(string.IsNullOrWhiteSpace(body.RootElement.GetProperty("traceId").GetString()));
    }

    [Fact]
    public void TemplatePlaceholderOffsetOverflowIsRejectedByManifestValidation()
    {
        var template = BuiltInIndustryPacks.Find("vacuum-cleaner-test")!;
        var payload = JsonSerializer.Deserialize<ProjectPackage>(
            JsonSerializer.Serialize(template.Payload!, ProjectFormat.Json), ProjectFormat.Json)!;
        payload.Sections["tags"][0].Data["address"] = "{{plcBaseAddress+99999999999999999999}}";
        var manifest = JsonSerializer.Deserialize<IndustryPackManifest>(
            JsonSerializer.Serialize(template, ProjectFormat.Json), ProjectFormat.Json)!;
        manifest.Payload = payload;
        Assert.Contains("占位符偏移量无效", IndustryPackService.Validate(manifest));
    }

    private sealed record StationFixture(string Id, Dictionary<string, string> Parameters)
    {
        public string StationName => Parameters["stationName"];
    }

    private static List<StationFixture> LoadStations()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(FixturePath("stations.json")));
        return doc.RootElement.GetProperty("stations").EnumerateArray()
            .Select(station => new StationFixture(
                station.GetProperty("id").GetString()!,
                station.GetProperty("parameters").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!)))
            .ToList();
    }

    private static async Task<JsonElement> InstallTemplateAsync(HttpClient admin, Dictionary<string, string> parameters)
    {
        var previewResponse = await admin.PostAsJsonAsync("/api/industry-packs/templates/vacuum-cleaner-test/preview", new { parameters });
        Assert.True(previewResponse.IsSuccessStatusCode, await previewResponse.Content.ReadAsStringAsync());
        var preview = await previewResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Empty(preview.GetProperty("errors").EnumerateArray());
        var installResponse = await admin.PostAsJsonAsync("/api/industry-packs/templates/vacuum-cleaner-test/install", new
        {
            parameters,
            baseSha = preview.GetProperty("baseSha").GetString(),
            previewToken = preview.GetProperty("previewToken").GetString()
        });
        Assert.True(installResponse.IsSuccessStatusCode, await installResponse.Content.ReadAsStringAsync());
        var installed = await installResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Empty(installed.GetProperty("errors").EnumerateArray());
        return installed;
    }

    private static string FixturePath(string fileName) => RepoPath("tests", "fixtures", "delivery", fileName);

    private static string RepoPath(params string[] parts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Scada.sln")))
            directory = directory.Parent;
        Assert.NotNull(directory);
        return Path.Combine([directory!.FullName, .. parts]);
    }
}
