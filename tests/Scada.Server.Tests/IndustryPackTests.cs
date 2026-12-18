using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Scada.Server.Projects;

namespace Scada.Server.Tests;

public sealed class IndustryPackTests
{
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
        var manifest = new IndustryPackManifest { PackId = "bad-pack", Name = "坏包", Version = "1.0.0", Checksum = "deadbeef", Payload = payload };
        var preview = await admin.PostAsJsonAsync("/api/industry-packs/preview", new { manifest });
        Assert.Equal(HttpStatusCode.BadRequest, preview.StatusCode);
        var install = await admin.PostAsJsonAsync("/api/industry-packs/install", new { manifest, baseSha = "x", previewToken = "x" });
        Assert.Equal(HttpStatusCode.BadRequest, install.StatusCode);
    }
}