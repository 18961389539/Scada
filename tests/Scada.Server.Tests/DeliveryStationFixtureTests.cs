using System.Net.Http.Json;
using System.Text.Json;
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
        var site = new AuthorizationTests.Site();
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

    private static async Task InstallTemplateAsync(HttpClient admin, Dictionary<string, string> parameters)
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
