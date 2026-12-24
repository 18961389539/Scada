using Scada.Desktop.App;
using Scada.Desktop.Configuration;
using Scada.Desktop.Runtime;
using Scada.Tests;

namespace Scada.Desktop.Tests;

public sealed class SelfHealingTests
{
    private static string TempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "scada-desktop-selfheal", Guid.NewGuid().ToString("N"));
        TempCleanup.Track(path);
        Directory.CreateDirectory(path);
        return path;
    }

    private static DesktopSettings Settings(string url = "http://localhost:5080") => new()
    {
        ServerUrl = url, UserName = "kiosk01", PasswordCipher = PasswordProtector.Protect("secret"),
        SavePassword = true, Target = new DesktopTarget { Kind = "screen", ScreenId = 1 }, Display = new DesktopDisplay { FullScreen = true }
    };

    [Fact]
    public void WebViewRuntimeDistinguishesMissingBrokenAndUnsupportedWithExecutableActions()
    {
        var missing = WebViewRuntimeCheck.Classify(null, "0x80070002 找不到文件");
        Assert.Equal(WebViewRuntimeState.Missing, missing.State);
        Assert.False(missing.Usable);
        Assert.Contains(WebViewRepairAction.InstallPerUser, WebViewRuntimeCheck.RepairActions(missing));
        Assert.Contains("每用户安装", missing.Advice);

        var broken = WebViewRuntimeCheck.Classify(null, "0x8007000e 内存不足或运行库损坏");
        Assert.Equal(WebViewRuntimeState.Broken, broken.State);
        Assert.Contains(WebViewRepairAction.RepairRuntime, WebViewRuntimeCheck.RepairActions(broken));
        Assert.Contains(WebViewRepairAction.ResetUserDataFolder, WebViewRuntimeCheck.RepairActions(broken));
        Assert.Contains("修复", broken.Advice);

        var old = WebViewRuntimeCheck.Classify("100.0.1901.1", null);
        Assert.True(old.Available);
        Assert.Equal(WebViewRuntimeState.UnsupportedVersion, old.State);
        Assert.False(old.Usable);
        Assert.Contains(WebViewRepairAction.ReinstallRuntime, WebViewRuntimeCheck.RepairActions(old));
        Assert.Contains(WebViewRuntimeCheck.MinimumSupportedVersion.ToString(), WebViewRuntimeCheck.MissingMessage(old));

        var healthy = WebViewRuntimeCheck.Classify("131.0.2903.86", null);
        Assert.Equal(WebViewRuntimeState.Healthy, healthy.State);
        Assert.True(healthy.Usable);
        Assert.Empty(WebViewRuntimeCheck.RepairActions(healthy));
    }

    [Fact]
    public void SettingsStoreCreatesVersionedSnapshotsAndRestoresValidatedBackup()
    {
        var directory = TempDirectory();
        var file = Path.Combine(directory, "settings.json");
        var store = new SettingsStore(file);
        store.Save(Settings("http://localhost:5080"));
        store.Save(Settings("http://localhost:5081"));
        store.Save(Settings("http://localhost:5082"));
        var snapshots = new ConfigSnapshotStore(file);
        var list = snapshots.List();
        Assert.True(list.Count >= 2);
        var oldest = list.Last();
        Assert.Contains("localhost:5080", File.ReadAllText(oldest));

        snapshots.Restore(oldest);
        var restored = store.Load(out var error);
        Assert.Null(error);
        Assert.Equal("http://localhost:5080", restored!.ServerUrl);
        Assert.Contains("before-restore", File.ReadAllText(Path.ChangeExtension(snapshots.Latest()!, ".meta.json")));

        var invalid = Path.Combine(directory, "invalid.json");
        File.WriteAllText(invalid, "{\"version\":1,\"serverUrl\":\"ftp://bad\",\"target\":{\"kind\":\"screen\",\"screenId\":1}}");
        Assert.Throws<InvalidDataException>(() => snapshots.Restore(invalid));
        Assert.Equal("http://localhost:5080", store.Load(out _)!.ServerUrl);
    }

    [Fact]
    public void PortInspectorParsesOwnerAndNeverTreatsForeignProcessAsOwned()
    {
        const string netstat = """

          TCP    0.0.0.0:5080           0.0.0.0:0              LISTENING       4321
          TCP    127.0.0.1:5090         0.0.0.0:0              LISTENING       9999
          TCP    192.168.1.5:5080       192.168.1.8:50000      ESTABLISHED     5555
        """;
        Assert.Equal(4321, PortOwnershipInspector.FindListeningPid(netstat, 5080));
        Assert.Equal(9999, PortOwnershipInspector.FindListeningPid(netstat, 5090));
        Assert.Null(PortOwnershipInspector.FindListeningPid(netstat, 5081));
        var owner = new PortOwnerInfo(4321, "foreign", @"C:\Tools\other.exe", true);
        Assert.Equal(PortConflictKind.ForeignProcess, PortOwnershipInspector.Classify(owner, 100, @"C:\Scada\Scada.Server.exe"));
        Assert.Equal(PortConflictKind.OwnedBySelf, PortOwnershipInspector.Classify(owner, 4321, @"C:\Scada\Scada.Server.exe"));
        Assert.Equal(PortConflictKind.ConfiguredExecutable, PortOwnershipInspector.Classify(owner, 100, @"C:\Tools\other.exe"));
        Assert.Equal(PortConflictKind.Unknown, PortOwnershipInspector.Classify(owner with { IdentityReadable = false }, 100, @"C:\Scada\Scada.Server.exe"));
        Assert.Equal(PortConflictKind.Free, PortOwnershipInspector.Classify(null, 100, @"C:\Scada\Scada.Server.exe"));
    }

    [Fact]
    public void ManagedServerRecoveryUsesBackoffAndPausesAfterRepeatedCrashes()
    {
        var policy = new ManagedServerRecoveryPolicy();
        var now = DateTimeOffset.Parse("2026-01-01T00:00:00Z");
        Assert.Equal(ManagedServerRecoveryDecision.RestartScheduled, policy.OnExited(now, TimeSpan.FromMinutes(1)));
        Assert.Equal(2, policy.NextDelay!.Value.TotalSeconds);
        Assert.Equal(ManagedServerRecoveryDecision.RestartNow, policy.Due(now.AddSeconds(2)));
        policy.ResetHealthy(TimeSpan.FromMinutes(5));
        Assert.Equal(ManagedServerRecoveryDecision.RestartScheduled, policy.OnExited(now.AddMinutes(5), TimeSpan.FromMinutes(5)));
        Assert.Equal(5, policy.NextDelay!.Value.TotalSeconds);
        policy.ResetHealthy(TimeSpan.FromMinutes(11));
        var fresh = new ManagedServerRecoveryPolicy();
        now = now.AddMinutes(20);
        policy = fresh;
        var expected = new[] { 2, 5, 15, 30, 60 };
        foreach (var seconds in expected)
        {
            Assert.Equal(ManagedServerRecoveryDecision.RestartScheduled, policy.OnExited(now, TimeSpan.FromMinutes(1)));
            Assert.Equal(seconds, policy.NextDelay!.Value.TotalSeconds);
            Assert.Equal(ManagedServerRecoveryDecision.None, policy.Due(now.AddSeconds(seconds - 1)));
            Assert.Equal(ManagedServerRecoveryDecision.RestartNow, policy.Due(now.AddSeconds(seconds)));
        }
        Assert.Equal(ManagedServerRecoveryDecision.Paused, policy.OnExited(now, TimeSpan.FromMinutes(1)));
        Assert.True(policy.Paused);
        Assert.Equal(ManagedServerRecoveryDecision.Paused, policy.Due(now.AddHours(1)));
        policy.ResetHealthy();
        Assert.True(policy.Paused);
    }

    [Fact]
    public void LocalServerSettingsRequireAbsoluteManagedExecutableAndValidHealthUrl()
    {
        var settings = Settings();
        settings.LocalServer.Enabled = true;
        settings.LocalServer.Managed = true;
        settings.LocalServer.ExecutablePath = @"relative\Scada.Server.exe";
        Assert.Contains("绝对路径", SettingsValidator.Validate(settings, requirePassword: false));
        settings.LocalServer.ExecutablePath = @"C:\Scada\Scada.Server.exe";
        settings.LocalServer.HealthUrl = "ftp://localhost/health";
        Assert.Contains("健康检查", SettingsValidator.Validate(settings, requirePassword: false));
        settings.LocalServer.HealthUrl = "http://127.0.0.1:5080/health/live";
        Assert.Null(SettingsValidator.Validate(settings, requirePassword: false));
    }
}
