using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Scada.Core.Security;
using Scada.Core.Scripting;

namespace Scada.Core.Tests;

/// <summary>
/// 运行时内建统一信任校验：与 tools/release/runtime-trust.mjs 兼容的声明、签名、策略与三类运行时包接入。
/// </summary>
public sealed class RuntimePackageTrustTests
{
    private const string ValidFrom = "2026-01-01T00:00:00Z";
    private const string ValidTo = "2027-12-31T00:00:00Z";

    private static (string PrivatePem, string PublicPem) NewKey()
    {
        using var rsa = RSA.Create(2048);
        return (rsa.ExportPkcs8PrivateKeyPem(), rsa.ExportSubjectPublicKeyInfoPem());
    }

    private static string Sign(RuntimePackageTrustDeclaration declaration, string privatePem)
    {
        using var rsa = RSA.Create();
        rsa.ImportFromPem(privatePem);
        return Convert.ToBase64String(rsa.SignData(
            Encoding.UTF8.GetBytes(declaration.ToCanonicalJson()), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
    }

    private static RuntimePackageTrustDeclaration Declaration(
        string kind = "driver", string id = "example.modbus", string version = "2.0.0",
        string keyId = "key-2026", string from = ValidFrom, string to = ValidTo,
        string? dependencyDigest = null, IDictionary<string, string>? files = null) => new(
        1, kind, id, "Scada Release", version, "1.0.0",
        dependencyDigest ?? new string('a', 64), from, to, keyId,
        new SortedDictionary<string, string>(files ?? new Dictionary<string, string>
        {
            ["payload.json"] = new string('b', 64),
            ["dependencies.json"] = dependencyDigest ?? new string('a', 64)
        }, StringComparer.Ordinal));

    private static RuntimePackageTrustPolicy Policy(string keyId, string publicPem, IReadOnlySet<string>? revokedKeys = null,
        IReadOnlySet<string>? revokedFingerprints = null) => new(
        true, 30, new Dictionary<string, string>(StringComparer.Ordinal) { [keyId] = publicPem },
        revokedKeys ?? new HashSet<string>(StringComparer.Ordinal),
        revokedFingerprints ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase),
        new HashSet<string>(StringComparer.Ordinal));

    [Fact]
    public void ValidDeclarationPassesSignatureIntegrityAndPolicy()
    {
        var (priv, pub) = NewKey();
        var d = Declaration();
        var sig = Sign(d, priv);
        var hashes = d.Files.ToDictionary(x => x.Key, x => x.Value);
        var result = RuntimePackageTrustVerifier.Verify(d, sig, Policy("key-2026", pub), hashes,
            installedVersion: "1.0.0", currentRuntimeVersion: "1.0.0");
        Assert.True(result.Ok, string.Join("；", result.Reasons));
        Assert.Equal("key-2026", result.KeyId);
    }

    [Fact]
    public void ModifiedFileFailsIntegrityCheck()
    {
        var (priv, pub) = NewKey();
        var d = Declaration();
        var sig = Sign(d, priv);
        var hashes = d.Files.ToDictionary(x => x.Key, x => x.Value);
        hashes["payload.json"] = new string('c', 64);
        var result = RuntimePackageTrustVerifier.Verify(d, sig, Policy("key-2026", pub), hashes);
        Assert.False(result.Ok);
        Assert.Contains(result.Reasons, x => x.Contains("SHA-256 不匹配"));
    }

    [Fact]
    public void WrongPublicKeyAndUnregisteredKeyIdFail()
    {
        var (priv, _) = NewKey();
        var (_, otherPub) = NewKey();
        var d = Declaration();
        var sig = Sign(d, priv);
        var wrongKey = RuntimePackageTrustVerifier.Verify(d, sig, Policy("key-2026", otherPub), d.Files.ToDictionary(x => x.Key, x => x.Value));
        Assert.False(wrongKey.Ok);
        Assert.Contains(wrongKey.Reasons, x => x.Contains("签名验证失败"));
        var unregistered = RuntimePackageTrustVerifier.Verify(d, sig, Policy("other-key", otherPub), d.Files.ToDictionary(x => x.Key, x => x.Value));
        Assert.False(unregistered.Ok);
        Assert.Contains(unregistered.Reasons, x => x.Contains("不在当前信任策略"));
    }

    [Fact]
    public void ExpiredPackageFails()
    {
        var (priv, pub) = NewKey();
        var d = Declaration(from: "2024-01-01T00:00:00Z", to: "2025-12-31T00:00:00Z");
        var result = RuntimePackageTrustVerifier.Verify(d, Sign(d, priv), Policy("key-2026", pub),
            d.Files.ToDictionary(x => x.Key, x => x.Value), new DateTimeOffset(2026, 12, 26, 0, 0, 0, TimeSpan.Zero));
        Assert.False(result.Ok);
        Assert.Contains(result.Reasons, x => x.Contains("包已过期"));
    }

    [Fact]
    public void LowerVersionCannotReplaceHigherVersion()
    {
        var (priv, pub) = NewKey();
        var d = Declaration(version: "1.0.0");
        var result = RuntimePackageTrustVerifier.Verify(d, Sign(d, priv), Policy("key-2026", pub),
            d.Files.ToDictionary(x => x.Key, x => x.Value), installedVersion: "2.0.0");
        Assert.False(result.Ok);
        Assert.Contains(result.Reasons, x => x.Contains("禁止降级安装"));
    }

    [Fact]
    public void RevokedKeyIdAndFingerprintFail()
    {
        var (priv, pub) = NewKey();
        var d = Declaration();
        var sig = Sign(d, priv);
        var hashes = d.Files.ToDictionary(x => x.Key, x => x.Value);
        var byId = RuntimePackageTrustVerifier.Verify(d, sig, Policy("key-2026", pub, revokedKeys: new HashSet<string> { "key-2026" }), hashes);
        Assert.False(byId.Ok);
        Assert.Contains(byId.Reasons, x => x.Contains("签发密钥已吊销"));
        var byFingerprint = RuntimePackageTrustVerifier.Verify(d, sig,
            Policy("key-2026", pub, revokedFingerprints: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { RuntimePackageTrustVerifier.Fingerprint(pub) }), hashes);
        Assert.False(byFingerprint.Ok);
        Assert.Contains(byFingerprint.Reasons, x => x.Contains("验签公钥指纹已吊销") || x.Contains("签名验证失败"));
    }

    [Fact]
    public void KeyRotationAllowsNewKeyAndRevokesOldKey()
    {
        var (oldPriv, oldPub) = NewKey();
        var (newPriv, newPub) = NewKey();
        var oldD = Declaration(keyId: "key-2026", version: "2.1.0");
        var newD = Declaration(keyId: "key-2027", version: "2.2.0");
        var active = new Dictionary<string, string>(StringComparer.Ordinal) { ["key-2027"] = newPub };
        var policy = new RuntimePackageTrustPolicy(true, 30, active,
            new HashSet<string> { "key-2026" }, new HashSet<string>(StringComparer.OrdinalIgnoreCase), new HashSet<string>(StringComparer.Ordinal));
        var newResult = RuntimePackageTrustVerifier.Verify(newD, Sign(newD, newPriv), policy, newD.Files.ToDictionary(x => x.Key, x => x.Value));
        Assert.True(newResult.Ok, string.Join("；", newResult.Reasons));
        var oldResult = RuntimePackageTrustVerifier.Verify(oldD, Sign(oldD, oldPriv), policy, oldD.Files.ToDictionary(x => x.Key, x => x.Value));
        Assert.False(oldResult.Ok);
        Assert.Contains(oldResult.Reasons, x => x.Contains("签发密钥已吊销"));
    }

    [Theory]
    [InlineData("driver")]
    [InlineData("industry-pack")]
    [InlineData("script-pack")]
    public void AllThreeRuntimePackageKindsShareOneTrustFormat(string kind)
    {
        var (priv, pub) = NewKey();
        var d = Declaration(kind: kind, id: "verify-" + kind);
        var result = RuntimePackageTrustVerifier.Verify(d, Sign(d, priv), Policy("key-2026", pub),
            d.Files.ToDictionary(x => x.Key, x => x.Value));
        Assert.True(result.Ok, string.Join("；", result.Reasons));
        var viaScriptApi = ScriptPublicationSignature.VerifyWithTrustDeclaration(
            JsonDocument.Parse(d.ToCanonicalJson()).RootElement,
            Sign(d, priv), Policy("key-2026", pub), d.Files.ToDictionary(x => x.Key, x => x.Value));
        Assert.True(viaScriptApi.Ok, string.Join("；", viaScriptApi.Reasons));
    }

    [Fact]
    public void CrossLanguageProbeAcceptsNodeSignedDeclarations()
    {
        var probe = Path.Combine(Path.GetTempPath(), "scada-runtime-trust-cross-language.json");
        var repo = new DirectoryInfo(AppContext.BaseDirectory);
        while (repo is not null && !Directory.Exists(Path.Combine(repo.FullName, ".git"))) repo = repo.Parent;
        var repoProbe = repo is null ? null : Path.Combine(repo.FullName, "TestResults", "p0-3-runtime-probe", "cross-language.json");
        var path = repoProbe is not null && File.Exists(repoProbe) ? repoProbe : probe;
        Assert.True(File.Exists(path), "缺少 Node ↔ C# 跨语言探针夹具");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var root = doc.RootElement;
        var policy = RuntimePackageTrustPolicy.FromJson(root.GetProperty("policy"));
        foreach (var item in root.GetProperty("packages").EnumerateArray())
        {
            var declaration = RuntimePackageTrustDeclaration.Parse(item.GetProperty("declaration"));
            var signature = item.GetProperty("signature").GetString();
            var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var prop in item.GetProperty("files").EnumerateObject()) hashes[prop.Name] = prop.Value.GetString()!;
            var result = RuntimePackageTrustVerifier.Verify(declaration, signature, policy, hashes);
            Assert.True(result.Ok, $"{item.GetProperty("packageKind").GetString()} 跨语言校验失败：{string.Join("；", result.Reasons)}");
        }
    }
}
