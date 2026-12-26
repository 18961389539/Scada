using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Server.Hmi;

namespace Scada.Server.Tests;

public sealed class HmiComponentCatalogTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static byte[] ManifestBytes(string id, string version, string name = "Custom dashboard", Action<HmiComponentManifest>? customize = null)
    {
        var manifest = new HmiComponentManifest
        {
            Id = id,
            Version = version,
            Name = name,
            Description = "HMI component SDK contract test",
            MinimumHostVersion = "2026.1",
            Size = new HmiComponentSize { DefaultWidth = 360, DefaultHeight = 220, MinWidth = 160, MinHeight = 100 },
            Params =
            [
                new HmiComponentParamDefinition
                {
                    Key = "title", Type = "string", Label = "Title", Required = true,
                    Default = JsonDocument.Parse("\"Demo\"").RootElement.Clone(), MaxLength = 80
                },
                new HmiComponentParamDefinition
                {
                    Key = "decimals", Type = "number", Label = "Decimals",
                    Default = JsonDocument.Parse("1").RootElement.Clone(), Min = 0, Max = 4
                }
            ],
            Bindings =
            [
                new HmiComponentBindingDefinition
                {
                    Key = "primary", Type = "tag", Label = "Primary", Required = true,
                    DataTypes = ["Float", "Double"]
                }
            ],
            Permissions = ["view", "realtime.read"],
            Subscription = new HmiComponentSubscriptionDefinition { Mode = "realtime", ThrottleMs = 250 },
            Lifecycle = new HmiComponentLifecycleDefinition(),
            View = new HmiComponentViewNode
            {
                Type = "stack",
                Children =
                [
                    new HmiComponentViewNode { Type = "text", Text = "{{params.title}}" },
                    new HmiComponentViewNode { Type = "value", Binding = "primary", PrecisionParam = "decimals" }
                ]
            }
        };
        customize?.Invoke(manifest);
        return JsonSerializer.SerializeToUtf8Bytes(manifest, Json);
    }

    private static byte[] Sign(byte[] manifest, string privateKeyPem) =>
        Encoding.UTF8.GetBytes(HmiComponentSignature.Sign(manifest, privateKeyPem) + "\n");

    private static byte[] Zip(params (string Name, byte[] Data)[] entries)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, data) in entries)
            {
                var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
                using var output = entry.Open();
                output.Write(data);
            }
        }
        return stream.ToArray();
    }

    private static HmiComponentCatalog Catalog(string root, bool requireSignature = false, params string[] trustedKeys) =>
        new(Options.Create(new ScadaSettings
        {
            HmiComponentRoot = root,
            HmiComponentRequireSignature = requireSignature,
            HmiComponentTrustedPublicKeys = trustedKeys
        }), NullLogger<HmiComponentCatalog>.Instance);

    private static ScreenNode ComponentNode(string key, string? version = null, string paramTitle = "Configured") => new()
    {
        Id = "dash",
        Type = "component",
        Width = 420,
        Height = 280,
        ComponentKey = key,
        ComponentVersion = version,
        ComponentBindings = [new ScreenBinding { Key = "primary", TagId = 10 }],
        ComponentParams = new Dictionary<string, JsonElement>
        {
            ["title"] = JsonDocument.Parse(JsonSerializer.Serialize(paramTitle)).RootElement.Clone(),
            ["decimals"] = JsonDocument.Parse("2").RootElement.Clone()
        }
    };

    [Fact]
    public void InstallUpgradeRollbackPinVersionsAndReloadState()
    {
        using var temp = new TempDir("scada-hmi-catalog-");
        var catalog = Catalog(temp.Path);
        var id = "test.dashboard";
        var v1 = ManifestBytes(id, "1.0.0", "Dashboard v1");
        var v2 = ManifestBytes(id, "1.1.0", "Dashboard v2");

        var installed = catalog.InstallZip(Zip(("manifest.json", v1)));
        Assert.True(installed.Ok, installed.Message);
        Assert.Equal("1.0.0", installed.ActiveVersion);

        var upgraded = catalog.UpgradeZip(Zip(("manifest.json", v2)));
        Assert.True(upgraded.Ok, upgraded.Message);
        Assert.Equal("1.1.0", upgraded.ActiveVersion);
        Assert.Equal("1.0.0", upgraded.PreviousVersion);
        Assert.Equal(2, upgraded.Lifecycle!.InstalledVersions.Count);

        var document = new ScreenDocument { Nodes = [ComponentNode(id)] };
        var pinIssues = catalog.PinVersions(document);
        Assert.Empty(pinIssues);
        Assert.Equal("1.1.0", document.Nodes[0].ComponentVersion);
        Assert.Equal("Dashboard v2", catalog.Resolve(id)!.Manifest.Name);
        Assert.Equal("Dashboard v1", catalog.Resolve(id, "1.0.0")!.Manifest.Name);
        Assert.False(catalog.Resolve(id, "1.0.0")!.Active);

        var rolledBack = catalog.Rollback(id);
        Assert.True(rolledBack.Ok, rolledBack.Message);
        Assert.Equal("1.0.0", rolledBack.ActiveVersion);
        Assert.Equal("1.1.0", rolledBack.PreviousVersion);
        Assert.Equal("Dashboard v1", catalog.Resolve(id)!.Manifest.Name);
        Assert.Equal("Dashboard v2", catalog.Resolve(id, "1.1.0")!.Manifest.Name);
        Assert.False(catalog.Resolve(id, "1.1.0")!.Active);

        // 已发布画面固定 1.1.0 后，组件活动版本回滚到 1.0.0 仍能按固定版本校验与解析。
        Assert.Equal("1.1.0", document.Nodes[0].ComponentVersion);
        Assert.Empty(catalog.ValidateNode(document.Nodes[0]));
        var next = new ScreenDocument { Nodes = [ComponentNode(id)] };
        Assert.Empty(catalog.PinVersions(next));
        Assert.Equal("1.0.0", next.Nodes[0].ComponentVersion);

        var reloaded = Catalog(temp.Path);
        Assert.Equal("1.0.0", reloaded.Resolve(id)!.Version);
        Assert.Equal(2, reloaded.Lifecycle().Single(entry => entry.ComponentKey == id).InstalledVersions.Count);
        Assert.Equal("1.1.0", reloaded.Resolve(id, "1.1.0")!.Version);

        // 同一目标版本内容变更后不得覆盖已安装包，即使当前活动版本更低。
        var changedV2 = ManifestBytes(id, "1.1.0", "Dashboard v2 changed");
        var conflict = reloaded.UpgradeZip(Zip(("manifest.json", changedV2)));
        Assert.False(conflict.Ok);
        Assert.Contains("内容不一致", conflict.Message);
        Assert.Equal("Dashboard v2", reloaded.Resolve(id, "1.1.0")!.Manifest.Name);
    }

    [Fact]
    public void PrecheckEnforcesSignatureAndZipBoundaries()
    {
        using var temp = new TempDir("scada-hmi-sign-");
        using var rsa = RSA.Create(2048);
        using var wrong = RSA.Create(2048);
        var privatePem = rsa.ExportPkcs8PrivateKeyPem();
        var publicPem = rsa.ExportSubjectPublicKeyInfoPem();
        var catalog = Catalog(temp.Path, requireSignature: true, publicPem);
        var id = "test.signed";
        var manifest = ManifestBytes(id, "1.0.0");

        var unsigned = catalog.PrecheckZip(Zip(("manifest.json", manifest)));
        Assert.False(unsigned.Ok);
        Assert.Contains(unsigned.Issues, issue => issue.Code == "hmi.signature_invalid");

        var wrongSignature = catalog.PrecheckZip(Zip(("manifest.json", manifest), ("manifest.sig", Sign(manifest, wrong.ExportPkcs8PrivateKeyPem()))));
        Assert.False(wrongSignature.Ok);
        Assert.Contains(wrongSignature.Issues, issue => issue.Code == "hmi.signature_invalid");

        var valid = catalog.PrecheckZip(Zip(("manifest.json", manifest), ("manifest.sig", Sign(manifest, privatePem))));
        Assert.True(valid.Ok, string.Join("; ", valid.Issues.Select(issue => issue.Message)));
        Assert.True(valid.SignatureVerified);

        var tampered = catalog.PrecheckZip(Zip(("manifest.json", manifest.Concat(" "u8.ToArray()).ToArray()), ("manifest.sig", Sign(manifest, privatePem))));
        Assert.False(tampered.Ok);
        Assert.Contains(tampered.Issues, issue => issue.Code == "hmi.signature_invalid");

        var traversal = catalog.PrecheckZip(Zip(("../evil.txt", "x"u8.ToArray()), ("manifest.json", manifest), ("manifest.sig", Sign(manifest, privatePem))));
        Assert.False(traversal.Ok);
        Assert.Contains(traversal.Issues, issue => issue.Code == "hmi.package_path_invalid");

        var unexpected = catalog.PrecheckZip(Zip(("manifest.json", manifest), ("manifest.sig", Sign(manifest, privatePem)), ("payload.js", "alert(1)"u8.ToArray())));
        Assert.False(unexpected.Ok);
        Assert.Contains(unexpected.Issues, issue => issue.Code == "hmi.package_unexpected_file");

        var missing = catalog.PrecheckZip(Zip(("README.md", "readme"u8.ToArray())));
        Assert.False(missing.Ok);
        Assert.Contains(missing.Issues, issue => issue.Code == "hmi.manifest_missing");
    }

    [Fact]
    public void InstallDirectoryAcceptsAllowedFilesAndRejectsUnexpectedEntries()
    {
        using var temp = new TempDir("scada-hmi-dir-");
        var packageDir = Path.Combine(temp.Path, "source");
        Directory.CreateDirectory(packageDir);
        File.WriteAllBytes(Path.Combine(packageDir, "manifest.json"), ManifestBytes("test.directory", "1.0.0"));
        File.WriteAllText(Path.Combine(packageDir, "README.md"), "readme");
        var catalog = Catalog(Path.Combine(temp.Path, "catalog"));

        Assert.True(catalog.PrecheckDirectory(packageDir).Ok);
        var installed = catalog.InstallDirectory(packageDir);
        Assert.True(installed.Ok, installed.Message);
        Assert.Equal("1.0.0", catalog.Resolve("test.directory")!.Version);

        File.WriteAllText(Path.Combine(packageDir, "payload.js"), "alert(1)");
        var refused = catalog.PrecheckDirectory(packageDir);
        Assert.False(refused.Ok);
        Assert.Contains(refused.Issues, issue => issue.Code == "hmi.package_unexpected_file");
    }

    [Fact]
    public void ValidateNodeChecksParametersBindingsVersionsAndTagTypes()
    {
        using var temp = new TempDir("scada-hmi-validate-");
        var catalog = Catalog(temp.Path);
        var id = "test.validate";
        Assert.True(catalog.InstallZip(Zip(("manifest.json", ManifestBytes(id, "1.0.0")))).Ok);

        var node = ComponentNode(id, "1.0.0", "");
        node.ComponentParams!["decimals"] = JsonDocument.Parse("9").RootElement.Clone();
        node.ComponentParams!["extra"] = JsonDocument.Parse("1").RootElement.Clone();
        node.ComponentBindings = [];
        var issues = catalog.ValidateNode(node, new Dictionary<int, Tag>());
        Assert.Contains(issues, issue => issue.Code == "hmi.param_value_invalid");
        Assert.Contains(issues, issue => issue.Code == "hmi.param_unknown");
        Assert.Contains(issues, issue => issue.Code == "hmi.binding_required");

        node = ComponentNode(id, "9.9.9");
        Assert.Contains(catalog.ValidateNode(node), issue => issue.Code == "hmi.component_version_missing");

        node = ComponentNode(id, "1.0.0");
        var tags = new Dictionary<int, Tag> { [10] = new() { Id = 10, DataType = TagDataType.String } };
        Assert.Contains(catalog.ValidateNode(node, tags), issue => issue.Code == "hmi.binding_data_type_mismatch");
        tags[10] = new Tag { Id = 10, DataType = TagDataType.Float };
        Assert.Empty(catalog.ValidateNode(node, tags));
    }
}
