using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.Extensions.Configuration;
using Scada.Core.Options;
using Scada.Server.Ai;
using Scada.Server.Auth;
using Scada.Server.Ha;
using Scada.Server.Mcp;
using Scada.Server.Security;

namespace Scada.Server.Tests;

/// <summary>P0-03 主备安全：HTTPS 强制、密钥轮换、证书信任与目录权限启动门。</summary>
public sealed class HaSecurityHardeningTests
{
    private static string Key(string label) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(label)));

    [Fact]
    public void PeerKeyAcceptsCurrentAndPreviousDuringRotationThenRejectsRetiredKey()
    {
        var current = Key("ha-current");
        var previous = Key("ha-previous");
        var options = new HaOptions
        {
            Enabled = true, NodeId = "A", PeerUrl = "https://10.0.0.12:5080/", SharedKey = current, SharedKeyPrevious = previous
        };
        options.Validate();
        Assert.True(HaPeerKey.Matches(options, current));
        Assert.True(HaPeerKey.Matches(options, previous));
        Assert.False(HaPeerKey.Matches(options, Key("ha-wrong")));
        Assert.False(HaPeerKey.Matches(options, null));

        options.SharedKeyPrevious = null;
        Assert.True(HaPeerKey.Matches(options, current));
        Assert.False(HaPeerKey.Matches(options, previous));
    }

    [Fact]
    public void ProductionEvaluationRejectsPlaintextNonLoopbackPeer()
    {
        var root = NewRoot();
        try
        {
            var secrets = WriteSecrets(root, ("jwt-key", Key("jwt")), ("ha-shared-key", Key("ha")));
            var configuration = Config("https://0.0.0.0:5443");
            var resolver = SecretResolver.Create(configuration, secrets);
            var ha = new HaOptions
            {
                Enabled = true, NodeId = "A", PeerUrl = "http://10.0.0.12:5080/", SelfUrl = "https://10.0.0.11:5443/",
                SharedKey = Key("ha"), WitnessPath = Path.Combine(root, "witness"), AutoFailover = true, StateDir = Path.Combine(root, "ha")
            };
            Directory.CreateDirectory(ha.WitnessPath!);

            var report = SecurityConfigurationEvaluator.Evaluate(false, "Production", configuration, resolver,
                Settings(root), new SecurityOptions(), new JwtOptions { Key = Key("jwt"), RequireSecureCookies = true },
                ha, new McpOptions { Enabled = false }, new AiOptions { Enabled = false }, new ExternalIntegrationOptions(), false);

            Assert.False(report.Ready);
            Assert.Contains(report.Checks, x => x.Code == "ha_peer_transport" && x.Severity == SecuritySeverity.Error);
        }
        finally { TestSqlite.TryDeleteDirectory(root); }
    }

    [Fact]
    public void ProductionEvaluationRequiresProtectedSharedKeySourceAndWitnessForAutoFailover()
    {
        var root = NewRoot();
        try
        {
            var secrets = WriteSecrets(root, ("jwt-key", Key("jwt")));
            var shared = Key("ha");
            var configuration = Config("https://0.0.0.0:5443", new Dictionary<string, string?> { ["Ha:SharedKey"] = shared });
            var resolver = SecretResolver.Create(configuration, secrets);
            var ha = new HaOptions
            {
                Enabled = true, NodeId = "A", PeerUrl = "https://10.0.0.12:5443/", SelfUrl = "https://10.0.0.11:5443/",
                SharedKey = shared, WitnessPath = null, AutoFailover = true, StateDir = Path.Combine(root, "ha")
            };
            var report = SecurityConfigurationEvaluator.Evaluate(false, "Production", configuration, resolver,
                Settings(root), new SecurityOptions(), new JwtOptions { Key = Key("jwt"), RequireSecureCookies = true },
                ha, new McpOptions { Enabled = false }, new AiOptions { Enabled = false }, new ExternalIntegrationOptions(), false);

            Assert.False(report.Ready);
            Assert.Contains(report.Checks, x => x.Code == "ha_shared_key_source" && x.Severity == SecuritySeverity.Error);
            Assert.Contains(report.Checks, x => x.Code == "ha_witness_missing" && x.Severity == SecuritySeverity.Error);
        }
        finally { TestSqlite.TryDeleteDirectory(root); }
    }

    [Fact]
    public void KeyRingCertificateIsReencryptedFromPreviousKeyToCurrentAndOldKeyStopsWorking()
    {
        var root = NewRoot();
        try
        {
            var keys = Path.Combine(root, "keys");
            var oldKey = Key("old-ha-key");
            var newKey = Key("new-ha-key");
            using (HaDataProtection.GetOrCreateCertificate(keys, oldKey)) { }
            Assert.True(HaDataProtection.CanOpenCertificate(keys, oldKey));
            var rotated = HaDataProtection.GetOrCreateCertificate(keys, newKey, oldKey);
            Assert.NotNull(rotated);
            rotated!.Dispose();

            Assert.True(HaDataProtection.CanOpenCertificate(keys, newKey));
            Assert.False(HaDataProtection.CanOpenCertificate(keys, oldKey));
            Assert.True(HaDataProtection.CanOpenCertificate(keys, newKey, oldKey));
            using var again = HaDataProtection.GetOrCreateCertificate(keys, newKey);
            Assert.NotNull(again);
        }
        finally { TestSqlite.TryDeleteDirectory(root); }
    }

    [Fact]
    public void PinnedPeerCertificateAcceptsExactUnexpiredCertificateAndRejectsMismatchOrExpiry()
    {
        using var rsa = RSA.Create(2048);
        var validRequest = new CertificateRequest("CN=scada-peer", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var valid = validRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        var pin = Convert.ToHexString(SHA256.HashData(valid.RawData));
        var options = new HaOptions
        {
            Enabled = true, NodeId = "A", PeerUrl = "https://10.0.0.12:5443/", SharedKey = Key("ha"), PeerCertificateSha256 = pin
        };
        options.Validate();
        Assert.True(HaPeerTls.ValidateServerCertificate(valid, null, SslPolicyErrors.RemoteCertificateChainErrors, options));

        options.PeerCertificateSha256 = Key("wrong-pin");
        Assert.False(HaPeerTls.ValidateServerCertificate(valid, null, SslPolicyErrors.RemoteCertificateChainErrors, options));

        options.PeerCertificateSha256 = Convert.ToHexString(SHA256.HashData(valid!.RawData));
        Assert.False(HaPeerTls.ValidateServerCertificate(valid, null, SslPolicyErrors.None, options, DateTimeOffset.UtcNow.AddDays(60)));
    }

    [Fact]
    public void WindowsCertificateMaterialExportIsStableStrongAndContainsPrivateKey()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=scada-secret-provider-test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        var first = WindowsCertificateSecretProvider.ExportMaterial(certificate);
        var second = WindowsCertificateSecretProvider.ExportMaterial(certificate);
        Assert.Equal(first, second);
        Assert.True(Encoding.UTF8.GetByteCount(first) >= 32);
        var exported = Convert.FromBase64String(first);
        using var roundTrip = RSA.Create();
        roundTrip.ImportPkcs8PrivateKey(exported, out _);
        Assert.Equal(rsa.ExportParameters(false).Modulus, roundTrip.ExportParameters(false).Modulus);
    }

    [Fact]
    public void WindowsCertificateStoreProviderLoadsConfiguredPrivateKeyAndReportsMissingThumbprint()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=scada-secret-store-test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1));
        // CreateSelfSigned 的私钥默认是临时密钥；写入 CurrentUser\My 时需显式持久化私钥，
        // 否则从证书存储重新读取的证书没有可用私钥，无法代表真实安装到证书存储的服务证书。
        var pfx = certificate.Export(X509ContentType.Pfx, "scada-test");
        using var storedCertificate = X509CertificateLoader.LoadPkcs12(
            pfx, "scada-test", X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.PersistKeySet | X509KeyStorageFlags.Exportable);
        using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadWrite);
        store.Add(storedCertificate);
        try
        {
            var provider = new WindowsCertificateSecretProvider(
                new Dictionary<string, string> { ["jwt-key"] = Convert.ToHexString(SHA256.HashData(storedCertificate.RawData)) }, "CurrentUser");
            var hit = provider.TryResolve(DeploymentSecrets.JwtKey);
            Assert.NotNull(hit);
            Assert.True(hit!.Found, hit.Error);
            Assert.Equal(SecretSource.External, hit.Source);
            Assert.True(hit.IsProtected);
            var decoded = Convert.FromBase64String(hit.Value!);
            using var imported = RSA.Create();
            imported.ImportPkcs8PrivateKey(decoded, out _);
            Assert.Equal(rsa.ExportParameters(false).Modulus, imported.ExportParameters(false).Modulus);

            var missing = new WindowsCertificateSecretProvider(
                new Dictionary<string, string> { ["jwt-key"] = new string('0', 64) }, "CurrentUser").TryResolve(DeploymentSecrets.JwtKey);
            Assert.NotNull(missing);
            Assert.False(missing!.Found);
            Assert.Contains("未找到", missing.Error);
        }
        finally
        {
            store.Remove(storedCertificate);
            store.Close();
        }
    }

    private static ScadaSettings Settings(string root) => new() { ConfigDbPath = Path.Combine(root, "config.db") };

    private static IConfiguration Config(string kestrelUrl, Dictionary<string, string?>? extra = null)
    {
        var values = new Dictionary<string, string?> { ["Kestrel:Endpoints:Https:Url"] = kestrelUrl };
        if (extra is not null) foreach (var (key, value) in extra) values[key] = value;
        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    private static string WriteSecrets(string root, params (string Name, string Value)[] values)
    {
        var directory = Path.Combine(root, "secrets");
        Directory.CreateDirectory(directory);
        foreach (var (name, value) in values)
        {
            var path = Path.Combine(directory, name);
            File.WriteAllText(path, value);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        return directory;
    }

    private static string NewRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "scada-ha-security-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }
}
