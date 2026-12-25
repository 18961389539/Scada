using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Scada.Core.Options;
using Scada.Server.Ha;

namespace Scada.Server.Tests;

public sealed class HaPreflightTests
{
    // 由测试用途文本确定性派生，避免仓库里出现形似真实密钥的长字面量触发 secret scan。
    private static readonly string PeerKeyMaterial = Convert.ToHexString(SHA256.HashData("ha-preflight-tests"u8));

    [Fact]
    public void DisabledHaReportsSingleSkippedCheck()
    {
        var root = NewRoot();
        try
        {
            var service = CreateService(new HaOptions { Enabled = false }, root);
            var report = service.Evaluate();
            Assert.False(report.Enabled);
            Assert.True(report.Ready);
            var check = Assert.Single(report.Checks);
            Assert.Equal("ha_mode", check.Code);
            Assert.True(check.Ok);
        }
        finally { Cleanup(root); }
    }

    [Fact]
    public void ProductionPreflightFlagsPlaintextPeerMissingKeyAndUnprotectedKeyring()
    {
        var root = NewRoot();
        try
        {
            var options = new HaOptions
            {
                Enabled = true,
                NodeId = "A",
                PeerUrl = "http://10.0.0.12:5080/",
                SelfUrl = "http://10.0.0.11:5080/",
                SharedKey = "short",
                WitnessPath = Path.Combine(root, "witness"),
                AutoFailover = true,
                StateDir = Path.Combine(root, "ha")
            };
            var report = CreateService(options, root).Evaluate();
            Assert.True(report.Enabled);
            Assert.True(report.Production);
            Assert.False(report.Ready);
            Assert.False(Check(report, HaPreflightService.PeerTransportCode).Ok);
            Assert.True(Check(report, HaPreflightService.PeerTransportCode).Blocking);
            Assert.False(Check(report, HaPreflightService.SharedKeyCode).Ok);
            Assert.False(Check(report, HaPreflightService.KeyRingCertificateCode).Ok);
            Assert.False(Check(report, HaPreflightService.KeyRingSentinelCode).Ok);
            Assert.False(Check(report, HaPreflightService.KeyRingSentinelCode).Blocking);
            Assert.True(Check(report, HaPreflightService.WitnessCode).Ok);
            Assert.True(Check(report, HaPreflightService.StateDirCode).Ok);
        }
        finally { Cleanup(root); }
    }

    [Fact]
    public void ProductionPreflightPassesWithHttpsSharedKeyKeyringAndWritableWitness()
    {
        var root = NewRoot();
        try
        {
            var keysDir = new DirectoryInfo(Path.Combine(root, "keys"));
            var protection = DataProtectionProvider.Create(keysDir, builder => HaDataProtection.Configure(builder, keysDir, haEnabled: true, PeerKeyMaterial));
            var sentinel = protection.CreateProtector(HaDataProtection.SentinelPurpose).Protect("ok");
            File.WriteAllText(Path.Combine(root, "keys", HaDataProtection.SentinelFileName), sentinel);
            var options = new HaOptions
            {
                Enabled = true,
                NodeId = "A",
                PeerUrl = "https://10.0.0.12:5080/",
                SelfUrl = "https://10.0.0.11:5080/",
                SharedKey = PeerKeyMaterial,
                WitnessPath = Path.Combine(root, "witness"),
                AutoFailover = true,
                StateDir = Path.Combine(root, "ha")
            };
            var report = CreateService(options, root, protection).Evaluate();
            Assert.True(report.Ready, string.Join("; ", report.Checks.Where(x => !x.Ok).Select(x => x.Message)));
            Assert.All(report.Checks, x => Assert.True(x.Ok, x.Code + ": " + x.Message));
        }
        finally { Cleanup(root); }
    }

    [Fact]
    public void PreflightBlocksWhenAutoFailoverHasNoWitnessOrWitnessIsNotWritable()
    {
        var root = NewRoot();
        try
        {
            var options = new HaOptions
            {
                Enabled = true,
                NodeId = "A",
                PeerUrl = "http://127.0.0.1:5081/",
                SelfUrl = "http://127.0.0.1:5080/",
                SharedKey = PeerKeyMaterial,
                WitnessPath = null,
                AutoFailover = true,
                StateDir = Path.Combine(root, "ha")
            };
            var noWitness = CreateService(options, root).Evaluate();
            Assert.False(noWitness.Ready);
            Assert.False(Check(noWitness, HaPreflightService.WitnessCode).Ok);
            Assert.True(Check(noWitness, HaPreflightService.WitnessCode).Blocking);

            // 仲裁路径被同名文件占用：CreateDirectory 抛 IOException，预检必须判为阻断
            var blockedPath = Path.Combine(root, "witness-is-file");
            Directory.CreateDirectory(root);
            File.WriteAllText(blockedPath, "x");
            options.WitnessPath = blockedPath;
            var blockedWitness = CreateService(options, root).Evaluate();
            Assert.False(Check(blockedWitness, HaPreflightService.WitnessCode).Ok);
            Assert.True(Check(blockedWitness, HaPreflightService.WitnessCode).Blocking);
        }
        finally { Cleanup(root); }
    }

    [Fact]
    public void PreflightBlocksWhenCertificateKeyOrSentinelCannotBeOpened()
    {
        var root = NewRoot();
        try
        {
            var keysDir = new DirectoryInfo(Path.Combine(root, "keys"));
            var protection = DataProtectionProvider.Create(keysDir, builder => HaDataProtection.Configure(builder, keysDir, haEnabled: true, PeerKeyMaterial));
            File.WriteAllText(Path.Combine(root, "keys", HaDataProtection.SentinelFileName), protection.CreateProtector(HaDataProtection.SentinelPurpose).Protect("ok"));
            // 换一把 SharedKey：证书无法用错误口令打开，哨兵也无法解密
            var wrongKey = "fedcba9876543210fedcba9876543210fedcba98";
            var options = new HaOptions
            {
                Enabled = true,
                NodeId = "A",
                PeerUrl = "https://10.0.0.12:5080/",
                SharedKey = wrongKey,
                WitnessPath = Path.Combine(root, "witness"),
                AutoFailover = true,
                StateDir = Path.Combine(root, "ha")
            };
            var report = CreateService(options, root).Evaluate();
            Assert.False(report.Ready);
            Assert.False(Check(report, HaPreflightService.KeyRingCertificateCode).Ok);
            Assert.True(Check(report, HaPreflightService.KeyRingCertificateCode).Blocking);
        }
        finally { Cleanup(root); }
    }

    private static HaPreflightService CreateService(HaOptions options, string root, IDataProtectionProvider? protection = null) =>
        new(Options.Create(options),
            Options.Create(new ScadaSettings { ConfigDbPath = Path.Combine(root, "config.db") }),
            new FakeEnvironment("Production"),
            protection);

    private static HaPreflightCheck Check(HaPreflightReport report, string code) => report.Checks.Single(x => x.Code == code);

    private static string NewRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "ha-preflight-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static void Cleanup(string root)
    {
        try { Directory.Delete(root, true); } catch { /* Windows 证书私钥句柄释放可能稍慢 */ }
    }

    private sealed class FakeEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "Scada.Server.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
