using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Server.Auth;
using Scada.Server.Health;
using Scada.Server.Services;

namespace Scada.Server.Tests;

// P1-19：网关版本/数据版本协商、九态生命周期、证书到期告警、配置变更审计、远程升级/回退与幂等补传。
public partial class GatewayCenterTests
{
    [Fact]
    public async Task IncompatibleGatewayProtocolAndDataVersionsAreRejectedBeforeStartingASession()
    {
        await using var rig = await Rig.CreateAsync();
        Assert.True(GatewayProtocol.IsDataSchemaCompatible(0));
        Assert.True(GatewayProtocol.IsConfigurationSchemaCompatible(0));
        var protocol = await Assert.ThrowsAsync<GatewayRequestException>(() => rig.Service.HelloAsync(rig.Caller,
            new(GatewayProtocol.Version + 1, Guid.NewGuid(), Guid.NewGuid(), "future-agent"), default));
        Assert.Equal(426, protocol.StatusCode); Assert.Equal("gateway.version_incompatible", protocol.Code);
        Assert.Contains("拒绝连接", protocol.Message);

        var data = await Assert.ThrowsAsync<GatewayRequestException>(() => rig.Service.HelloAsync(rig.Caller,
            new(GatewayProtocol.Version, Guid.NewGuid(), Guid.NewGuid(), "future-data",
                DataVersion: GatewayProtocol.DataSchemaVersion + 1), default));
        Assert.Equal(426, data.StatusCode); Assert.Equal("gateway.data_version_incompatible", data.Code);

        // 已建立会话的数据包同样做版本校验，且不推进接收序号、不落收件箱。
        var packet = rig.Packet(1, 12) with { DataVersion = GatewayProtocol.DataSchemaVersion + 1 };
        var payload = JsonSerializer.Serialize(packet, GatewayProtocol.Json);
        var rejected = await Assert.ThrowsAsync<GatewayRequestException>(() => rig.Service.AcceptAsync(rig.Caller,
            rig.Session.SessionId, payload, GatewayCenterService.TokenHash(payload), default));
        Assert.Equal(400, rejected.StatusCode); Assert.Equal("gateway.data_version_incompatible", rejected.Code);
        await using var runtime = rig.Runtime.CreateDbContext();
        Assert.Equal(0, await runtime.GatewayInbox.CountAsync());
        Assert.Equal(0, (await runtime.GatewayStreams.SingleAsync()).ReceivedThrough);
    }

    [Fact]
    public async Task ExpiringGatewayCertificateReportProducesCenterHealthAlertAndDiagnosticWarning()
    {
        await using var rig = await Rig.CreateAsync();
        var now = rig.Clock.Now;
        var report = new GatewayCertificateReport("CN=gateway:1", new string('A', 40), now + 5L * 86_400_000,
            ExpiringSoon: true, Expired: false, DaysRemaining: 5, Warning: "证书将于 5 天后过期，请提前轮换");
        var lifecycle = GatewayLifecycleStateMachine.Build(new GatewayLifecycleInput(
            true, false, false, false, false, false, true, false, true, true, true,
            false, false, true, false, false, 0, false), now, report.Warning, "1.0.0", detailedState: "Running");
        await rig.Service.HeartbeatAsync(rig.Caller, rig.Session.SessionId,
            new(rig.Revision, 0, 0, null, null, Lifecycle: lifecycle, Certificate: report), default);

        var listed = (await rig.Service.ListAsync(default)).Single();
        Assert.Equal(report, listed.Certificate);
        Assert.Equal(lifecycle, listed.Lifecycle);

        var options = Options.Create(rig.Settings);
        var trust = new GatewayMtlsTrustStore(options, Options.Create(new ScadaSettings { ConfigDbPath = rig.ConfigPath }), clock: rig.Clock);
        var health = new CertificateExpiryHealth(null, null, trust, options, rig.CertReports, rig.Clock);
        await health.StartAsync(default);
        try
        {
            var warning = Assert.Single(health.HealthWarnings(), x => x.Code == "gateway_client_cert_expiring");
            Assert.Contains("网关 #1", warning.Message);
            Assert.Contains("过期", warning.Message);
        }
        finally { await health.StopAsync(default); health.Dispose(); }

        var diagnostics = await rig.Service.GetDiagnosticReportAsync(rig.Caller.Id, default);
        Assert.Contains(diagnostics.Warnings, x => x.Code == "certificate_expiring");
        Assert.Equal(GatewayLifecycleStates.Degraded, diagnostics.Gateway.Lifecycle!.State);
    }

    [Fact]
    public async Task GatewayConfigurationGenerateDeliverAndApplyEventsRemainAuditableWithoutSecrets()
    {
        await using var rig = await Rig.CreateAsync();
        await using (var db = rig.Factory.CreateDbContext())
        {
            var device = await db.Devices.SingleAsync(x => x.Id == rig.DeviceId);
            device.Host = "10.20.30.40"; device.Name = "remote-audited";
            await db.SaveChangesAsync();
        }
        await rig.Config.ReloadAsync();
        var changed = await rig.Service.ConfigurationAsync(rig.Caller, rig.Session.SessionId, default);
        Assert.NotEqual(rig.Revision, changed.Revision);
        await rig.Service.HeartbeatAsync(rig.Caller, rig.Session.SessionId, new(changed.Revision, 0, 0, null, null), default);

        var audit = await rig.Service.GetConfigurationAuditAsync(rig.Caller.Id, 100, default);
        Assert.Equal(changed.Revision, audit.CurrentRevision);
        Assert.Equal(changed.Revision, audit.AppliedRevision);
        Assert.Equal(2, audit.Revisions.Count(x => x.Revision == changed.Revision || x.Revision == rig.Revision));
        Assert.Contains(audit.Revisions, x => x.Revision == changed.Revision && x.Current && x.Applied && x.DeviceCount == 1);
        Assert.Contains(audit.Audit, x => x.Action.Contains("生成网关") && x.Revision == changed.Revision);
        Assert.Contains(audit.Audit, x => x.Action.Contains("下发网关") && x.Revision == changed.Revision);
        Assert.Contains(audit.Audit, x => x.Action.Contains("应用配置修订") && x.Revision == changed.Revision);
        Assert.DoesNotContain(audit.Audit, x => (x.Details ?? "").Contains("password", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task RemoteUpgradeRollbackAndDiagnosticsFollowPersistedOperationStateMachine()
    {
        await using var rig = await Rig.CreateAsync();
        var zip = GatewayPackageZip("2.0.0");
        var sha = Convert.ToHexString(SHA256.HashData(zip));
        using var body = new MemoryStream(zip);
        var package = await rig.Service.UploadReleaseAsync(body, "2.0.0", sha, "tester", default);
        Assert.Equal(sha, package.Sha256);
        Assert.True(Assert.Single(await rig.Service.ListReleasesAsync(default)).FileCount > 0);

        // 网关宣布支持 upgrade-v1 后才可领取升级操作。
        await rig.Service.HeartbeatAsync(rig.Caller, rig.Session.SessionId,
            new(rig.Revision, 0, 0, null, null, Capabilities: [GatewayProtocol.EngineeringCapability, GatewayProtocol.UpgradeCapability]), default);
        var upgrade = await rig.Service.QueueUpgradeAsync(rig.Caller.Id, new(package.Id), 1, "tester", default);
        Assert.Equal(GatewayReleaseOperationStates.Pending, upgrade.State);
        Assert.Equal(GatewayLifecycleStates.UpgradePending, (await rig.Service.ListAsync(default)).Single().Lifecycle!.State);
        var duplicate = await Assert.ThrowsAsync<GatewayRequestException>(() =>
            rig.Service.QueueUpgradeAsync(rig.Caller.Id, new(package.Id), 1, "tester", default));
        Assert.Equal(409, duplicate.StatusCode);

        var offer = await rig.Service.ReleaseOfferAsync(rig.Caller, rig.Session.SessionId, null, default);
        Assert.Equal(upgrade.Id, offer.Operation!.Id);
        Assert.Equal($"releases/{package.Id}/download", offer.Operation.DownloadPath);
        Assert.True(File.Exists(await rig.Service.ReleaseDownloadPathAsync(rig.Caller, rig.Session.SessionId, package.Id, default)));

        Assert.Equal(GatewayReleaseOperationStates.Downloading,
            (await rig.Service.ReceiveReleaseReportAsync(rig.Caller, rig.Session.SessionId,
                new(upgrade.Id, GatewayReleaseReportPhases.Accepted, "accepted"), default)).State);
        Assert.Equal(GatewayReleaseOperationStates.Applying,
            (await rig.Service.ReceiveReleaseReportAsync(rig.Caller, rig.Session.SessionId,
                new(upgrade.Id, GatewayReleaseReportPhases.Applying, "applying", "2.0.0"), default)).State);
        Assert.Equal(GatewayLifecycleStates.Upgrading, (await rig.Service.ListAsync(default)).Single().Lifecycle!.State);
        await rig.Service.ReceiveReleaseReportAsync(rig.Caller, rig.Session.SessionId,
            new(upgrade.Id, GatewayReleaseReportPhases.RollingBack, "rolling back"), default);
        Assert.Equal(GatewayLifecycleStates.Rollback, (await rig.Service.ListAsync(default)).Single().Lifecycle!.State);
        var rolledBack = await rig.Service.ReceiveReleaseReportAsync(rig.Caller, rig.Session.SessionId,
            new(upgrade.Id, GatewayReleaseReportPhases.RolledBack, "upgrade failed; rolled back", "1.0.0", "upgrade_failed_rolled_back"), default);
        Assert.Equal(GatewayReleaseOperationStates.RolledBack, rolledBack.State);
        var closed = Assert.Single(await rig.Service.ListReleaseOperationsAsync(rig.Caller.Id, default));
        Assert.Equal(GatewayReleaseOperationStates.RolledBack, closed.State);
        Assert.NotNull(closed.CompletedTs);
        Assert.Equal("1.0.0", closed.ResultVersion);

        var diagnostics = await rig.Service.GetDiagnosticReportAsync(rig.Caller.Id, default);
        Assert.Contains(diagnostics.Warnings, x => x.Code == "release_failed");
        Assert.Single(diagnostics.Releases);
        Assert.NotEmpty(diagnostics.Configuration.Revisions);

        var rollback = await rig.Service.QueueRollbackAsync(rig.Caller.Id, new("现场核对后回退"), 1, "tester", default);
        var secondOffer = await rig.Service.ReleaseOfferAsync(rig.Caller, rig.Session.SessionId, null, default);
        Assert.Equal(rollback.Id, secondOffer.Operation!.Id);
        Assert.Equal(GatewayReleaseOperationStates.RollingBack,
            (await rig.Service.ReceiveReleaseReportAsync(rig.Caller, rig.Session.SessionId,
                new(rollback.Id, GatewayReleaseReportPhases.RollingBack, "rolling back"), default)).State);
        Assert.Equal(GatewayReleaseOperationStates.Succeeded,
            (await rig.Service.ReceiveReleaseReportAsync(rig.Caller, rig.Session.SessionId,
                new(rollback.Id, GatewayReleaseReportPhases.Succeeded, "rolled back", "1.0.0"), default)).State);

        await using var runtime = rig.Runtime.CreateDbContext();
        var audits = await runtime.OperationLogs.AsNoTracking()
            .Where(x => x.TargetType == "GatewayReleaseOperation").OrderBy(x => x.Id).ToListAsync();
        Assert.True(audits.Count >= 4);
        Assert.Contains(audits, x => x.Action.Contains("排队网关 #1 升级到 2.0.0"));
        Assert.Contains(audits, x => x.Action.Contains("RolledBack"));
        Assert.Contains(audits, x => x.Action.Contains("排队网关 #1 回退"));
    }

    [Fact]
    public async Task RedeliveryAfterReconnectIsAcknowledgedButNeverWritesHistoryTwice()
    {
        await using var rig = await Rig.CreateAsync();
        var packet = rig.Packet(1, 42.5);
        await rig.AcceptAsync(packet);
        Assert.True(await rig.Service.ProcessOneAsync(default));
        Assert.Single(await rig.ReadHistoryAsync());

        await rig.Service.GoodbyeAsync(rig.Caller, rig.Session.SessionId, default);
        rig.UseSession(await rig.Service.HelloAsync(rig.Caller, new(1, rig.Instance, rig.Stream, "reconnected"), default));
        var acknowledgement = await rig.AcceptAsync(packet);
        Assert.Equal(1, acknowledgement.Sequence);
        Assert.False(await rig.Service.ProcessOneAsync(default));
        Assert.Single(await rig.ReadHistoryAsync());
        await using var runtime = rig.Runtime.CreateDbContext();
        Assert.Equal(0, await runtime.GatewayInbox.CountAsync());
        Assert.Equal(1, (await runtime.GatewayStreams.SingleAsync()).ReceivedThrough);
    }

    [Fact]
    public async Task RestartedTargetVersionReconcilesApplyingUpgradeWithoutDuplicateExecution()
    {
        await using var rig = await Rig.CreateAsync();
        var zip = GatewayPackageZip("2.1.0");
        var sha = Convert.ToHexString(SHA256.HashData(zip));
        using var body = new MemoryStream(zip);
        var package = await rig.Service.UploadReleaseAsync(body, "2.1.0", sha, "tester", default);
        await rig.Service.HeartbeatAsync(rig.Caller, rig.Session.SessionId,
            new(rig.Revision, 0, 0, null, null, Capabilities: [GatewayProtocol.UpgradeCapability]), default);
        var operation = await rig.Service.QueueUpgradeAsync(rig.Caller.Id, new(package.Id), 1, "tester", default);
        await rig.Service.ReleaseOfferAsync(rig.Caller, rig.Session.SessionId, null, default);
        await rig.Service.ReceiveReleaseReportAsync(rig.Caller, rig.Session.SessionId,
            new(operation.Id, GatewayReleaseReportPhases.Applying, "applying", "2.1.0"), default);

        // 模拟旧进程完成替换后被重启：新进程用目标版本重新握手并续租，心跳即把 Applying 收敛为 Succeeded。
        await rig.Service.ChangeAsync(rig.Caller.Id, null, null, false, true, 1, "test", default);
        rig.UseSession(await rig.Service.HelloAsync(rig.Caller, new(1, Guid.NewGuid(), Guid.NewGuid(), "2.1.0",
            [GatewayProtocol.UpgradeCapability]), default));
        var configuration = await rig.Service.ConfigurationAsync(rig.Caller, rig.Session.SessionId, default);
        await rig.Service.HeartbeatAsync(rig.Caller, rig.Session.SessionId, new(configuration.Revision, 0, 0, null, null), default);
        var closed = Assert.Single(await rig.Service.ListReleaseOperationsAsync(rig.Caller.Id, default));
        Assert.Equal(GatewayReleaseOperationStates.Succeeded, closed.State);
        Assert.Equal("2.1.0", closed.ResultVersion);
        Assert.NotNull(closed.CompletedTs);
        await using var runtime = rig.Runtime.CreateDbContext();
        Assert.Contains(await runtime.OperationLogs.AsNoTracking().Where(x => x.TargetType == "GatewayReleaseOperation").ToListAsync(),
            x => x.Action.Contains("结束：Succeeded") && x.Result.Contains("新版本首次心跳确认"));
    }

    private static byte[] GatewayPackageZip(string version)
    {
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            Write(archive, "Scada.Gateway.Host.dll", [1, 2, 3, 4]);
            Write(archive, "Scada.Gateway.Host.runtimeconfig.json", System.Text.Encoding.UTF8.GetBytes("{\"runtimeOptions\":{}}"));
            Write(archive, "build-info.json", System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { version })));
        }
        return output.ToArray();

        static void Write(ZipArchive archive, string name, byte[] bytes)
        {
            var entry = archive.CreateEntry(name, CompressionLevel.NoCompression);
            using var stream = entry.Open();
            stream.Write(bytes);
        }
    }
}
