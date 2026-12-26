using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Scada.Core.Models;

namespace Scada.Server.Tests;

public sealed class HmiComponentApiTests : IClassFixture<HmiComponentApiTests.Site>
{
    private readonly Site _site;
    public HmiComponentApiTests(Site site) => _site = site;

    public sealed class Site : AuthorizationTests.Site
    {
        public string ComponentRoot { get; } = Path.Combine(Path.GetTempPath(), "scada-hmi-api-" + Guid.NewGuid().ToString("N"));
        public string PrivateKeyPem { get; }
        public string PublicKeyPem { get; }

        public Site()
        {
            using var rsa = RSA.Create(2048);
            PrivateKeyPem = rsa.ExportPkcs8PrivateKeyPem();
            PublicKeyPem = rsa.ExportSubjectPublicKeyInfoPem();
        }

        protected override void ConfigureSettings(IWebHostBuilder b)
        {
            b.UseSetting("Scada:HmiComponentRoot", ComponentRoot);
            b.UseSetting("Scada:HmiComponentRequireSignature", "true");
            b.UseSetting("Scada:HmiComponentTrustedPublicKeys:0", PublicKeyPem);
        }

        public override async Task DisposeAsync()
        {
            await base.DisposeAsync();
            TestSqlite.TryDeleteDirectory(ComponentRoot);
        }
    }

    private static string U() => Guid.NewGuid().ToString("N")[..6];

    private static string RepoRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null && !File.Exists(Path.Combine(current.FullName, "Scada.sln"))) current = current.Parent;
        return current?.FullName ?? throw new InvalidOperationException("repository root not found");
    }

    private static byte[] SampleManifest(string folder) =>
        File.ReadAllBytes(Path.Combine(RepoRoot(), "samples", "hmi-components", folder, "manifest.json"));

    private static byte[] SignedZip(byte[] manifest, string privateKeyPem)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            Write(archive, "manifest.json", manifest);
            Write(archive, "manifest.sig", Encoding.UTF8.GetBytes(HmiComponentSignature.Sign(manifest, privateKeyPem) + "\n"));
        }
        return stream.ToArray();
    }

    private static byte[] ZipOnly(params (string Name, byte[] Data)[] entries)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, data) in entries) Write(archive, name, data);
        return stream.ToArray();
    }

    private static void Write(ZipArchive archive, string name, byte[] data)
    {
        var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
        using var output = entry.Open();
        output.Write(data);
    }

    private static async Task<HttpResponseMessage> Upload(HttpClient client, string path, byte[] zip)
    {
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(zip);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
        form.Add(file, "file", "component.zip");
        return await client.PostAsync(path, form);
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static object ScreenDocument(string? componentKey, string? version, bool includeBinding, object? componentParams = null) => new
    {
        schemaVersion = 1,
        width = 1200,
        height = 720,
        background = "#101b2d",
        nodes = new object[]
        {
            new
            {
                id = "dash",
                type = "component",
                x = 20,
                y = 20,
                width = 420,
                height = 280,
                rotation = 0,
                text = "{{i18n.name}}",
                color = "#7394b8",
                activeColor = "#34d399",
                unit = "",
                decimals = 1,
                min = 0,
                max = 100,
                activeThreshold = 0.5,
                tagId = (int?)null,
                componentKey,
                componentVersion = version,
                componentBindings = includeBinding
                    ? new object[] { new { key = "primary", tagId = 0 } }
                    : Array.Empty<object>(),
                componentParams = componentParams ?? new
                {
                    title = "锅炉 A",
                    decimals = 1,
                    warningThreshold = 75,
                    accent = "#63e6be",
                    showQuality = true,
                    density = "comfortable"
                },
                componentTheme = "dark",
                action = new { type = "none", screenId = (int?)null, tagId = (int?)null, value = 0 }
            }
        }
    };

    private static JsonElement PublishedNode(JsonElement screen) =>
        screen.GetProperty("document").GetProperty("nodes").EnumerateArray().Single(node => node.GetProperty("id").GetString() == "dash");

    [Fact]
    public async Task SignedDashboardInstallConfigurePublishUpgradeRollbackAndAudit()
    {
        var admin = await _site.ClientAsync("admin");
        var viewer = await _site.ClientAsync("opA");
        var key = "example.custom-dashboard";
        var zip1 = SignedZip(SampleManifest("custom-dashboard"), _site.PrivateKeyPem);
        var zip2 = SignedZip(SampleManifest("custom-dashboard-v1.1.0"), _site.PrivateKeyPem);

        var precheck = await Json(await Upload(admin, "/api/hmi/components/precheck", zip1));
        Assert.True(precheck.GetProperty("ok").GetBoolean(), precheck.ToString());
        Assert.True(precheck.GetProperty("signatureVerified").GetBoolean());
        Assert.Equal(key, precheck.GetProperty("manifest").GetProperty("id").GetString());

        var installed = await Json(await Upload(admin, "/api/hmi/components/install", zip1));
        Assert.True(installed.GetProperty("ok").GetBoolean(), installed.ToString());
        Assert.Equal("1.0.0", installed.GetProperty("activeVersion").GetString());

        var listForViewer = await Json(await viewer.GetAsync("/api/hmi/components"));
        var listed = listForViewer.EnumerateArray().Single(item =>
            item.GetProperty("id").GetString() == key && item.GetProperty("version").GetString() == "1.0.0");
        Assert.True(listed.GetProperty("signatureVerified").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden, (await Upload(viewer, "/api/hmi/components/precheck", zip1)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync("/api/hmi/components/lifecycle")).StatusCode);

        var tagId = (await Json(await admin.PostAsJsonAsync("/api/tags", _site.TagBody(_site.DeviceA, "HMI primary " + U())))).GetProperty("id").GetInt32();
        var screenId = (await Json(await admin.PostAsJsonAsync("/api/screens", new { name = "HMI SDK " + U() }))).GetProperty("id").GetInt32();
        object Document() => new
        {
            schemaVersion = 1,
            width = 1200,
            height = 720,
            background = "#101b2d",
            nodes = new object[]
            {
                new
                {
                    id = "dash", type = "component", x = 20, y = 20, width = 420, height = 280, rotation = 0,
                    text = "{{i18n.name}}", color = "#7394b8", activeColor = "#34d399", unit = "", decimals = 1,
                    min = 0, max = 100, activeThreshold = 0.5, tagId = (int?)null,
                    componentKey = key, componentVersion = (string?)null,
                    componentBindings = new object[] { new { key = "primary", tagId }, new { key = "reference", tagId = (int?)null } },
                    componentParams = new { title = "锅炉 A", decimals = 2, warningThreshold = 75, accent = "#63e6be", showQuality = true, density = "comfortable" },
                    componentTheme = "dark",
                    action = new { type = "none", screenId = (int?)null, tagId = (int?)null, value = 0 }
                }
            }
        };
        var revision = (await Json(await admin.PutAsJsonAsync($"/api/screens/{screenId}", new { name = "HMI SDK", revision = 1, document = Document() }))).GetProperty("revision").GetInt32();
        var validation = await Json(await admin.PostAsJsonAsync($"/api/screens/validate?screenId={screenId}", Document()));
        Assert.Empty(validation.GetProperty("issues").EnumerateArray());
        var publishedRevision = (await Json(await admin.PostAsJsonAsync($"/api/screens/{screenId}/publish", new { revision }))).GetProperty("publishedRevision").GetInt32();
        Assert.True(publishedRevision > 0);

        var published = await Json(await admin.GetAsync($"/api/screens/{screenId}"));
        var pinned = PublishedNode(published);
        Assert.Equal("1.0.0", pinned.GetProperty("componentVersion").GetString());
        Assert.Equal("锅炉 A", pinned.GetProperty("componentParams").GetProperty("title").GetString());
        Assert.Equal(2, pinned.GetProperty("componentParams").GetProperty("decimals").GetInt32());
        var draft = await Json(await admin.GetAsync($"/api/screens/{screenId}?draft=true"));
        Assert.False(PublishedNode(draft).TryGetProperty("componentVersion", out var draftVersion) && draftVersion.ValueKind != JsonValueKind.Null);

        var upgraded = await Json(await Upload(admin, "/api/hmi/components/upgrade", zip2));
        Assert.True(upgraded.GetProperty("ok").GetBoolean(), upgraded.ToString());
        Assert.Equal("1.1.0", upgraded.GetProperty("activeVersion").GetString());
        Assert.Equal("1.0.0", upgraded.GetProperty("previousVersion").GetString());

        // 已发布画面固定旧版本，不因组件升级而漂移。
        var afterUpgrade = await Json(await admin.GetAsync($"/api/screens/{screenId}"));
        Assert.Equal("1.0.0", PublishedNode(afterUpgrade).GetProperty("componentVersion").GetString());
        var packages = await Json(await admin.GetAsync("/api/hmi/components"));
        Assert.Contains(packages.EnumerateArray(), item => item.GetProperty("id").GetString() == key
            && item.GetProperty("version").GetString() == "1.1.0" && item.GetProperty("active").GetBoolean());
        Assert.Contains(packages.EnumerateArray(), item => item.GetProperty("id").GetString() == key
            && item.GetProperty("version").GetString() == "1.0.0" && !item.GetProperty("active").GetBoolean());

        var rollback = await Json(await admin.PostAsJsonAsync($"/api/hmi/components/{key}/rollback", new { }));
        Assert.True(rollback.GetProperty("ok").GetBoolean(), rollback.ToString());
        Assert.Equal("1.0.0", rollback.GetProperty("activeVersion").GetString());
        Assert.Equal("1.1.0", rollback.GetProperty("previousVersion").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsJsonAsync($"/api/hmi/components/{key}/rollback", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/hmi/components/missing.component/rollback", new { })).StatusCode);

        var afterRollback = await Json(await admin.GetAsync($"/api/screens/{screenId}"));
        Assert.Equal("1.0.0", PublishedNode(afterRollback).GetProperty("componentVersion").GetString());
        var oldVersion = await Json(await admin.GetAsync($"/api/hmi/components/{key}/versions/1.1.0"));
        Assert.Equal("1.1.0", oldVersion.GetProperty("version").GetString());
        Assert.False(oldVersion.GetProperty("active").GetBoolean());

        var installLog = await _site.LastLogAsync(log => log.TargetType == "HmiComponent" && log.TargetId == key && log.Action == "安装 HMI 组件");
        var upgradeLog = await _site.LastLogAsync(log => log.TargetType == "HmiComponent" && log.TargetId == key && log.Action == "升级 HMI 组件");
        var rollbackLog = await _site.LastLogAsync(log => log.TargetType == "HmiComponent" && log.TargetId == key && log.Action == "回滚 HMI 组件");
        Assert.NotNull(installLog);
        Assert.NotNull(upgradeLog);
        Assert.NotNull(rollbackLog);
        Assert.Contains("成功", rollbackLog!.Result);
    }

    [Fact]
    public async Task PrecheckRejectsUnsignedWrongKeyIncompatibleAndTraversalPackages()
    {
        var admin = await _site.ClientAsync("admin");
        var manifest = SampleManifest("custom-dashboard");

        var unsigned = await Json(await Upload(admin, "/api/hmi/components/precheck", ZipOnly(("manifest.json", manifest))));
        Assert.False(unsigned.GetProperty("ok").GetBoolean());
        Assert.Contains(unsigned.GetProperty("issues").EnumerateArray(), issue => issue.GetProperty("code").GetString() == "hmi.signature_invalid");

        using var wrong = RSA.Create(2048);
        var wrongKey = await Json(await Upload(admin, "/api/hmi/components/precheck", SignedZip(manifest, wrong.ExportPkcs8PrivateKeyPem())));
        Assert.False(wrongKey.GetProperty("ok").GetBoolean());
        Assert.Contains(wrongKey.GetProperty("issues").EnumerateArray(), issue => issue.GetProperty("code").GetString() == "hmi.signature_invalid");

        var node = JsonNode.Parse(Encoding.UTF8.GetString(manifest))!.AsObject();
        node["sdkVersion"] = 2;
        var incompatibleBytes = JsonSerializer.SerializeToUtf8Bytes(node, new JsonSerializerOptions { WriteIndented = true });
        var incompatible = await Json(await Upload(admin, "/api/hmi/components/precheck", SignedZip(incompatibleBytes, _site.PrivateKeyPem)));
        Assert.False(incompatible.GetProperty("ok").GetBoolean());
        Assert.Contains(incompatible.GetProperty("issues").EnumerateArray(), issue => issue.GetProperty("code").GetString() == "hmi.sdk_incompatible");

        var traversal = await Json(await Upload(admin, "/api/hmi/components/precheck",
            SignedZipAdd(manifest, _site.PrivateKeyPem, "../payload.js", "alert(1)"u8.ToArray())));
        Assert.False(traversal.GetProperty("ok").GetBoolean());
        Assert.Contains(traversal.GetProperty("issues").EnumerateArray(), issue => issue.GetProperty("code").GetString() == "hmi.package_path_invalid");
    }

    [Fact]
    public async Task ServerValidationRejectsMissingBindingAndInvalidComponentParams()
    {
        var admin = await _site.ClientAsync("admin");
        var folder = "custom-dashboard";
        var raw = SampleManifest(folder);
        var node = JsonNode.Parse(Encoding.UTF8.GetString(raw))!.AsObject();
        var id = "example.validation." + U();
        node["id"] = id;
        node["version"] = "1.0.0";
        var manifest = JsonSerializer.SerializeToUtf8Bytes(node, new JsonSerializerOptions { WriteIndented = true });
        var installed = await Json(await Upload(admin, "/api/hmi/components/install", SignedZip(manifest, _site.PrivateKeyPem)));
        Assert.True(installed.GetProperty("ok").GetBoolean(), installed.ToString());

        var screenId = (await Json(await admin.PostAsJsonAsync("/api/screens", new { name = "HMI validation " + U() }))).GetProperty("id").GetInt32();
        var document = ScreenDocument(id, null, includeBinding: false, new { title = "", decimals = 9, unknown = 1 });
        var revision = (await Json(await admin.PutAsJsonAsync($"/api/screens/{screenId}", new { name = "HMI validation", revision = 1, document }))).GetProperty("revision").GetInt32();
        var validation = await Json(await admin.PostAsJsonAsync($"/api/screens/validate?screenId={screenId}", document));
        var issues = validation.GetProperty("issues").EnumerateArray().Select(item => item.GetProperty("message").GetString() ?? "").ToList();
        Assert.Contains(issues, message => message.Contains("主测点") || message.Contains("primary"));
        Assert.Contains(issues, message => message.Contains("decimals"));
        Assert.Contains(issues, message => message.Contains("unknown"));
        var rejected = await admin.PostAsJsonAsync($"/api/screens/{screenId}/publish", new { revision });
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Equal("validation_failed", (await rejected.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
    }

    private static byte[] SignedZipAdd(byte[] manifest, string privateKeyPem, string extraName, byte[] extraData)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            Write(archive, "manifest.json", manifest);
            Write(archive, "manifest.sig", Encoding.UTF8.GetBytes(HmiComponentSignature.Sign(manifest, privateKeyPem) + "\n"));
            Write(archive, extraName, extraData);
        }
        return stream.ToArray();
    }
}
