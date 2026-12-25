using System.IO.Compression;
using System.Security.Cryptography;
using Scada.Core.Models;
using Scada.Gateway.Hosting;

namespace Scada.Gateway.Tests;

public sealed class GatewayGovernanceTests
{
    private static GatewayLifecycleInput Input(
        bool confirmed = true, bool blocked = false, bool incompatible = false,
        bool upgradePending = false, bool upgradeActive = false, bool rollback = false,
        bool connected = true, bool applying = false, bool acquisition = true,
        bool upload = true, bool command = true, bool storagePaused = false,
        bool storageWarning = false, bool certExpiring = false, bool certExpired = false,
        bool backfill = false, long pending = 0, bool faulted = false) =>
        new(confirmed, blocked, incompatible, upgradePending, upgradeActive, rollback, connected, applying,
            acquisition, upload, command, storagePaused, storageWarning, certExpiring, certExpired, backfill, pending, faulted);

    [Fact]
    public void LifecycleStateMachineDefinesAllNineStatesAndUsesStablePriority()
    {
        Assert.Equal(GatewayLifecycleStates.Provisioning, GatewayLifecycleStateMachine.Resolve(Input(confirmed: false, connected: false)));
        Assert.Equal(GatewayLifecycleStates.Ready, GatewayLifecycleStateMachine.Resolve(Input()));
        Assert.Equal(GatewayLifecycleStates.Degraded, GatewayLifecycleStateMachine.Resolve(Input(upload: false)));
        Assert.Equal(GatewayLifecycleStates.Offline, GatewayLifecycleStateMachine.Resolve(Input(connected: false, upload: false, command: false)));
        Assert.Equal(GatewayLifecycleStates.Syncing, GatewayLifecycleStateMachine.Resolve(Input(backfill: true, pending: 10, upload: false, command: false)));
        Assert.Equal(GatewayLifecycleStates.UpgradePending, GatewayLifecycleStateMachine.Resolve(Input(upgradePending: true)));
        Assert.Equal(GatewayLifecycleStates.Upgrading, GatewayLifecycleStateMachine.Resolve(Input(upgradeActive: true)));
        Assert.Equal(GatewayLifecycleStates.Rollback, GatewayLifecycleStateMachine.Resolve(Input(rollback: true, upgradeActive: true)));
        Assert.Equal(GatewayLifecycleStates.Failed, GatewayLifecycleStateMachine.Resolve(Input(incompatible: true, rollback: true)));
        Assert.Equal(GatewayLifecycleStates.Failed, GatewayLifecycleStateMachine.Resolve(Input(certExpired: true)));
        Assert.Equal(GatewayLifecycleStates.Degraded, GatewayLifecycleStateMachine.Resolve(Input(connected: false, storagePaused: true, upload: false, command: false)));
        Assert.Equal(GatewayLifecycleStates.Degraded, GatewayLifecycleStateMachine.Resolve(Input(storageWarning: true, certExpiring: true)));
        Assert.Equal(9, GatewayLifecycleStates.All.Distinct().Count());
        Assert.All(GatewayLifecycleStates.All, state => Assert.True(GatewayLifecycleStates.IsValid(state)));

        var built = GatewayLifecycleStateMachine.Build(Input(incompatible: true), 123, new string('x', 500), "1.0.0", "2.0.0", "0.9.0", "op");
        Assert.Equal(GatewayLifecycleStates.Failed, built.State);
        Assert.Equal(GatewayLifecycleStatus.MaxReasonLength, built.Reason!.Length);
        Assert.True(GatewayLifecycleStatus.IsWellFormed(built));
    }

    [Fact]
    public async Task UpgradeFailureAutomaticallyRunsRollbackPersistsResultAndNeverReplaysCompletedOperation()
    {
        using var temp = new GatewayAgentStoreTests.StoreDirectory();
        var options = Options(temp.Root);
        var archive = PackageZip();
        var sha = Convert.ToHexString(SHA256.HashData(archive));
        var operation = UpgradeOperation(sha, archive.Length);
        var runner = new FakeRunner(upgradeSucceeds: false, rollbackSucceeds: true);
        var manager = new GatewayReleaseManager(options, runner);
        Directory.CreateDirectory(Path.GetDirectoryName(manager.DownloadPath(operation.Id))!);
        await File.WriteAllBytesAsync(manager.DownloadPath(operation.Id), archive);
        var phases = new List<string>();

        var report = await manager.ExecuteAsync(operation, (progress, _) => { phases.Add(progress.Phase); return Task.CompletedTask; }, default);

        Assert.Equal(GatewayReleaseReportPhases.RolledBack, report.Phase);
        Assert.Equal("1.0.0", report.CurrentVersion);
        Assert.Equal("upgrade_failed_rolled_back", report.ErrorCode);
        Assert.Equal(["Accepted", "Staging", "Applying", "RollingBack"], phases);
        Assert.Equal(GatewayReleaseReportPhases.RolledBack, (await manager.TryGetFinishedAsync(operation.Id, default))!.Phase);

        // 新进程/重连后同一操作只返回已持久化终态，不重复执行升级或回退。
        var restartedRunner = new FakeRunner(true, true);
        var restarted = new GatewayReleaseManager(options, restartedRunner);
        var replay = await restarted.ExecuteAsync(operation, null, default);
        Assert.Equal(GatewayReleaseReportPhases.RolledBack, replay.Phase);
        Assert.Empty(restartedRunner.Calls);
        Assert.Equal(["Upgrade", "Rollback"], runner.Calls);
    }

    [Fact]
    public async Task SuccessfulUpgradeAndRequestedRollbackUseTheConfiguredHooks()
    {
        using var temp = new GatewayAgentStoreTests.StoreDirectory();
        var options = Options(temp.Root);
        var archive = PackageZip();
        var sha = Convert.ToHexString(SHA256.HashData(archive));
        var runner = new FakeRunner(upgradeSucceeds: true, rollbackSucceeds: true);
        var manager = new GatewayReleaseManager(options, runner);
        var upgrade = UpgradeOperation(sha, archive.Length);
        Directory.CreateDirectory(Path.GetDirectoryName(manager.DownloadPath(upgrade.Id))!);
        await File.WriteAllBytesAsync(manager.DownloadPath(upgrade.Id), archive);

        var success = await manager.ExecuteAsync(upgrade, null, default);
        Assert.Equal(GatewayReleaseReportPhases.Succeeded, success.Phase);
        Assert.Equal("2.0.0", success.CurrentVersion);
        Assert.Equal(["Upgrade"], runner.Calls);

        var rollback = new GatewayReleaseOperation(Guid.NewGuid(), GatewayReleaseOperationKinds.Rollback, "previous",
            null, null, null, null, ScadaTime.NowMs() + 60_000, false, "2.0.0");
        var rolled = await manager.ExecuteAsync(rollback, null, default);
        Assert.Equal(GatewayReleaseReportPhases.Succeeded, rolled.Phase);
        Assert.Equal(["Upgrade", "Rollback"], runner.Calls);
    }

    [Fact]
    public async Task ChecksumMismatchAndZipSlipAreRejectedBeforeAnyUpgradeHookRuns()
    {
        using var temp = new GatewayAgentStoreTests.StoreDirectory();
        var options = Options(temp.Root);
        var archive = PackageZip();
        var runner = new FakeRunner(true, true);
        var manager = new GatewayReleaseManager(options, runner);
        var operation = UpgradeOperation(new string('0', 64), archive.Length);
        Directory.CreateDirectory(Path.GetDirectoryName(manager.DownloadPath(operation.Id))!);
        await File.WriteAllBytesAsync(manager.DownloadPath(operation.Id), archive);

        var mismatch = await manager.ExecuteAsync(operation, null, default);
        Assert.Equal(GatewayReleaseReportPhases.Failed, mismatch.Phase);
        Assert.Equal("release_checksum_mismatch", mismatch.ErrorCode);
        Assert.Empty(runner.Calls);

        var escaped = Path.Combine(temp.Root, "escaped.txt");
        var malicious = PackageZip("../escaped.txt");
        var maliciousSha = Convert.ToHexString(SHA256.HashData(malicious));
        var second = UpgradeOperation(maliciousSha, malicious.Length);
        Directory.CreateDirectory(Path.GetDirectoryName(manager.DownloadPath(second.Id))!);
        await File.WriteAllBytesAsync(manager.DownloadPath(second.Id), malicious);
        var invalid = await manager.ExecuteAsync(second, null, default);
        Assert.Equal(GatewayReleaseReportPhases.Failed, invalid.Phase);
        Assert.Equal("release_package_invalid", invalid.ErrorCode);
        Assert.False(File.Exists(escaped));
        Assert.Empty(runner.Calls);
    }

    private static GatewayAgentOptions Options(string root)
    {
        var options = new GatewayAgentOptions
        {
            ServerUrl = "https://center.example/", GatewayId = 1, Token = new string('t', 43), DataRoot = root,
            RemoteUpgradeEnabled = true, UpgradeCommandPath = Path.Combine(root, "upgrade.ps1"),
            RollbackCommandPath = Path.Combine(root, "rollback.ps1"), RemoteReleaseRoot = Path.Combine(root, "releases")
        };
        options.Validate();
        return options;
    }

    private static GatewayReleaseOperation UpgradeOperation(string sha, long size) =>
        new(Guid.NewGuid(), GatewayReleaseOperationKinds.Upgrade, "2.0.0", Guid.NewGuid().ToString("N"), sha, size,
            null, ScadaTime.NowMs() + 600_000, true, "1.0.0");

    private static byte[] PackageZip(params string[] extraEntries)
    {
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var name in extraEntries) Write(archive, name, [9]);
            Write(archive, "Scada.Gateway.Host.dll", [1, 2, 3, 4]);
            Write(archive, "Scada.Gateway.Host.runtimeconfig.json", System.Text.Encoding.UTF8.GetBytes("{\"runtimeOptions\":{}}"));
        }
        return output.ToArray();

        static void Write(ZipArchive archive, string name, byte[] bytes)
        {
            var entry = archive.CreateEntry(name, CompressionLevel.NoCompression);
            using var stream = entry.Open(); stream.Write(bytes);
        }
    }

    private sealed class FakeRunner(bool upgradeSucceeds, bool rollbackSucceeds) : IGatewayReleaseCommandRunner
    {
        public List<string> Calls { get; } = [];
        public Task<GatewayReleaseCommandResult> RunAsync(GatewayReleaseCommand command, CancellationToken ct)
        {
            Calls.Add(command.Kind);
            var success = command.Kind == GatewayReleaseOperationKinds.Upgrade ? upgradeSucceeds : rollbackSucceeds;
            return Task.FromResult(new GatewayReleaseCommandResult(success, success ? 0 : 1, success ? "ok" : "simulated failure"));
        }
    }
}
