using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Scada.Core.Models;

namespace Scada.Core.Tests;

public sealed class HmiComponentManifestTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static HmiComponentManifest Sample(string folder = "custom-dashboard")
    {
        var path = Path.Combine(Repo.Root(), "samples", "hmi-components", folder, "manifest.json");
        return JsonSerializer.Deserialize<HmiComponentManifest>(File.ReadAllText(path), Json)!;
    }

    private static JsonElement Element(string json) => JsonDocument.Parse(json).RootElement.Clone();

    [Theory]
    [InlineData("custom-dashboard", "1.0.0")]
    [InlineData("custom-dashboard-v1.1.0", "1.1.0")]
    public void SignedSampleManifestsSatisfySdkV1Contract(string folder, string version)
    {
        var manifest = Sample(folder);

        Assert.Equal("example.custom-dashboard", manifest.Id);
        Assert.Equal(version, manifest.Version);
        Assert.Empty(HmiComponentManifestValidator.Validate(manifest));
    }

    [Fact]
    public void RejectsUnsupportedSdkHostPermissionsAndManifestShape()
    {
        var manifest = Sample();
        manifest.SdkVersion = 2;
        manifest.MinimumHostVersion = "2099.1";
        manifest.Permissions = ["view", "control.write"];
        Assert.Contains(HmiComponentManifestValidator.Validate(manifest), issue => issue.Code == "hmi.sdk_incompatible");
        Assert.Contains(HmiComponentManifestValidator.Validate(manifest), issue => issue.Code == "hmi.host_too_old");
        Assert.Contains(HmiComponentManifestValidator.Validate(manifest), issue => issue.Code == "hmi.permission_unsupported");

        manifest = Sample();
        manifest.MaximumHostVersion = "2020.1";
        manifest.Permissions = ["realtime.read"];
        manifest.PackageKind = "other";
        Assert.Contains(HmiComponentManifestValidator.Validate(manifest), issue => issue.Code == "hmi.host_too_new");
        Assert.Contains(HmiComponentManifestValidator.Validate(manifest), issue => issue.Code == "hmi.permission_view_required");
        Assert.Contains(HmiComponentManifestValidator.Validate(manifest), issue => issue.Code == "hmi.package_kind_invalid");
    }

    [Fact]
    public void ValidatesParameterDefaultsBindingsAndThemeTokens()
    {
        var manifest = Sample();
        manifest.Params[1].Default = Element("9");
        manifest.Params[5].Default = Element("\"unknown\"");
        manifest.Bindings[0].Type = "expression";
        manifest.Bindings[1].DataTypes = ["NotAType"];
        manifest.Themes!["dark"]["accent"] = "red";
        var issues = HmiComponentManifestValidator.Validate(manifest);
        Assert.Contains(issues, issue => issue.Code == "hmi.param_default_invalid");
        Assert.Contains(issues, issue => issue.Code == "hmi.binding_type_invalid");
        Assert.Contains(issues, issue => issue.Code == "hmi.binding_data_type_invalid");
        Assert.Contains(issues, issue => issue.Code == "hmi.theme_value_invalid");
    }

    [Fact]
    public void DeclarativeViewAllowsOnlyWhitelistedPrimitivesAndSafeInterpolation()
    {
        var manifest = Sample();
        manifest.View.Children![0].Type = "script";
        manifest.View.Children![0].Text = "{{constructor.constructor('alert(1)')()}}";
        var issues = HmiComponentManifestValidator.Validate(manifest);
        Assert.Contains(issues, issue => issue.Code == "hmi.view_type_invalid");
        Assert.Contains(issues, issue => issue.Code == "hmi.view_token_invalid");

        manifest = Sample();
        manifest.View.Type = "html";
        Assert.Contains(HmiComponentManifestValidator.Validate(manifest), issue => issue.Code == "hmi.view_type_invalid");
    }

    [Fact]
    public void DeclarativeViewRejectsExcessiveDepthNodeCountAndChildren()
    {
        var deep = Sample();
        var cursor = deep.View;
        for (var i = 0; i < HmiComponentSdk.MaxViewDepth; i++)
        {
            var child = new HmiComponentViewNode { Type = "stack", Children = [] };
            cursor.Children = [child];
            cursor = child;
        }
        Assert.Contains(HmiComponentManifestValidator.Validate(deep), issue => issue.Code == "hmi.view_too_deep");

        var large = Sample();
        large.View.Children = [];
        large.View.Children = Enumerable.Range(0, 32).Select(_ => new HmiComponentViewNode
        {
            Type = "stack",
            Children = Enumerable.Range(0, 4).Select(index => new HmiComponentViewNode { Type = "text", Text = $"v{index}" }).ToList()
        }).ToList();
        Assert.Contains(HmiComponentManifestValidator.Validate(large), issue => issue.Code == "hmi.view_too_large");

        var badChildren = Sample();
        badChildren.View.Children![0].Children![0].Children = [new HmiComponentViewNode { Type = "text", Text = "not a container" }];
        Assert.Contains(HmiComponentManifestValidator.Validate(badChildren), issue => issue.Code == "hmi.view_children_invalid");
    }

    [Fact]
    public void RsaSignatureDetectsTamperingAndWrongKeys()
    {
        using var rsa = RSA.Create(2048);
        using var other = RSA.Create(2048);
        var privatePem = rsa.ExportPkcs8PrivateKeyPem();
        var publicPem = HmiComponentSignature.PublicKeyFromPrivate(privatePem);
        var bytes = Encoding.UTF8.GetBytes("""{"packageKind":"hmi-component","id":"test.signature"}""");
        var signature = HmiComponentSignature.Sign(bytes, privatePem);

        Assert.True(HmiComponentSignature.Verify(bytes, signature, [publicPem]));
        var tampered = bytes.Concat(" "u8.ToArray()).ToArray();
        Assert.False(HmiComponentSignature.Verify(tampered, signature, [publicPem]));
        Assert.False(HmiComponentSignature.Verify(bytes, signature, [other.ExportSubjectPublicKeyInfoPem()]));
        Assert.False(HmiComponentSignature.Verify(bytes, "not-base64", [publicPem]));
        Assert.False(HmiComponentSignature.Verify(bytes, signature, []));
    }

    [Fact]
    public void WeakRsaKeysAreRejected()
    {
        using var weak = RSA.Create(1024);
        Assert.Throws<CryptographicException>(() =>
            HmiComponentSignature.Sign("{}"u8.ToArray(), weak.ExportPkcs8PrivateKeyPem()));
    }

    [Fact]
    public void VersionsCompareByNumericSegmentsAndPrereleaseSuffix()
    {
        Assert.True(HmiComponentVersions.IsValid("1.2.3"));
        Assert.True(HmiComponentVersions.IsValid("1.2.3-rc.1"));
        Assert.False(HmiComponentVersions.IsValid("1"));
        Assert.False(HmiComponentVersions.IsValid("v1.2.3"));
        Assert.True(HmiComponentVersions.Compare("1.0.0", "1.1.0") < 0);
        Assert.Equal(0, HmiComponentVersions.Compare("1.1.0", "1.1.0"));
        Assert.True(HmiComponentVersions.Compare("1.1.0-beta", "1.1.0") < 0);
    }
}
