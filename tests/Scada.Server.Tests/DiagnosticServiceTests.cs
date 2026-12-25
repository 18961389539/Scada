using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data;
using Scada.Data.Auditing;
using Scada.Engine.History;
using Scada.Engine.Maintenance;
using Scada.Engine.Realtime;

namespace Scada.Server.Tests;

public sealed class DiagnosticServiceTests
{
    [Theory]
    [InlineData("Jwt:Key=private-jwt-value", "Jwt:Key=***")]
    [InlineData("SCADA_SECRET_HA_SHARED_KEY: private-ha-value", "SCADA_SECRET_HA_SHARED_KEY: ***")]
    [InlineData("sharedKey=\"private-shared-key-value\"", "sharedKey=\"***\"")]
    public void RedactionCoversDeploymentSecretKeys(string input, string expected)
    {
        Assert.Equal(expected, DiagnosticService.Redact(input));
    }

    [Fact]
    public async Task BundleCarriesManifestHealthAndDatabaseCheck()
    {
        using var rig = new Rig();
        await rig.PrepareAsync();

        var bundle = await rig.Diagnostics.CreateAsync(default);

        Assert.StartsWith("diag_", bundle.FileName);
        using var zip = ZipFile.OpenRead(bundle.Path);
        var names = zip.Entries.Select(x => x.FullName).ToHashSet(StringComparer.Ordinal);
        Assert.Contains("manifest.json", names);
        Assert.Contains("health.json", names);
        Assert.Contains("db-check.json", names);

        using var manifest = JsonDocument.Parse(Read(zip, "manifest.json"));
        Assert.Equal(1, manifest.RootElement.GetProperty("counts").GetProperty("devices").GetInt32());
        Assert.Equal(2, manifest.RootElement.GetProperty("counts").GetProperty("tags").GetInt32());
        var settingsNode = manifest.RootElement.GetProperty("settings");
        Assert.Equal(512, settingsNode.GetProperty("historySpoolMinFreeMb").GetInt64());
        Assert.Equal(5, settingsNode.GetProperty("diskFreeWarnGb").GetDouble());

        using var check = JsonDocument.Parse(Read(zip, "db-check.json"));
        Assert.Equal("ok", check.RootElement.GetProperty("quickCheck").GetString());
        Assert.True(manifest.RootElement.GetProperty("version").GetString()!.Length > 0);
        Assert.True(manifest.RootElement.GetProperty("versionInfo").GetProperty("appVersion").GetString()!.Length > 0);
        Assert.Equal(JsonValueKind.Array, manifest.RootElement.GetProperty("recentConfigChanges").ValueKind);
        Assert.Equal(JsonValueKind.Object, manifest.RootElement.GetProperty("gatewayBacklog").ValueKind);
        Assert.Equal(JsonValueKind.Object, manifest.RootElement.GetProperty("historyRejections").ValueKind);
        Assert.Equal(JsonValueKind.Object, manifest.RootElement.GetProperty("auditDelay").ValueKind);
        Assert.Equal(JsonValueKind.Object, manifest.RootElement.GetProperty("timeSkew").ValueKind);
    }

    [Fact]
    public async Task BundleNeverContainsPasswordHashesOrCredentialsAfterDecompressingEveryTextEntry()
    {
        using var rig = new Rig();
        await rig.PrepareAsync();

        var bundle = await rig.Diagnostics.CreateAsync(default);
        using var zip = ZipFile.OpenRead(bundle.Path);
        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in zip.Entries)
        {
            if (entry.FullName.EndsWith('/')) continue;
            using var stream = entry.Open();
            using var reader = new StreamReader(stream, Encoding.UTF8);
            texts[entry.FullName] = reader.ReadToEnd();
        }
        Assert.NotEmpty(texts);
        foreach (var (name, text) in texts)
        {
            Assert.DoesNotContain("secret-hash-value", text);
            Assert.DoesNotContain("opc-private-credential", text);
            Assert.DoesNotContain("log-password-value", text);
            Assert.DoesNotContain("log-bearer-value", text);
            Assert.DoesNotContain("log-basic-value", text);
            Assert.DoesNotContain("db-password-value", text);
            Assert.True(name.Length > 0);
        }
        var log = Assert.Single(texts, x => x.Key.StartsWith("logs/", StringComparison.Ordinal)).Value;
        Assert.Contains("password=***", log);
        Assert.Contains("Bearer ***", log);
        Assert.Contains("Password=***", log);
    }

    [Fact]
    public async Task FailedNotificationAndCalcJobErrorAreReportedInNotificationsEntry()
    {
        using var rig = new Rig();
        await rig.PrepareAsync();
        var now = ScadaTime.NowMs();
        await using (var runtime = await rig.RuntimeFactory.CreateDbContextAsync())
        {
            runtime.NotificationOutbox.Add(new NotificationOutbox
            {
                DedupKey = "diag-failed", AlarmEventId = null, RouteId = 1, ChannelId = 1, Action = "notify",
                Status = NotificationOutboxStatus.Failed, Attempts = 3, MaxAttempts = 3, CreatedTs = now,
                LastError = "smtp auth failed password=channel-secret-value"
            });
            runtime.CalcJobStates.Add(new CalcJobState { JobId = 7, Revision = 1, StateJson = "{}", UpdatedTs = now, LastError = "script failed token=calc-secret-value" });
            await runtime.SaveChangesAsync();
        }
        await using (var config = rig.ConfigFactory.CreateDbContext())
        {
            config.CalcJobs.Add(new CalcJob { Id = 7, Name = "能耗累计", Kind = CalcJobKind.Accumulator, RunAsUserName = "opA" });
            await config.SaveChangesAsync();
        }

        var bundle = await rig.Diagnostics.CreateAsync(default);
        using var zip = ZipFile.OpenRead(bundle.Path);
        using var doc = JsonDocument.Parse(Read(zip, "notifications.json"));
        var root = doc.RootElement;
        var counts = root.GetProperty("counts").EnumerateArray().ToList();
        var failed = Assert.Single(counts, x => x.GetProperty("status").GetString() == "Failed");
        Assert.Equal(1, failed.GetProperty("count").GetInt32());
        var recent = Assert.Single(root.GetProperty("recentFailed").EnumerateArray());
        Assert.Equal("notify", recent.GetProperty("action").GetString());
        Assert.Equal("smtp auth failed password=***", recent.GetProperty("lastError").GetString());
        var calc = Assert.Single(root.GetProperty("calcJobErrors").EnumerateArray());
        Assert.Equal(7, calc.GetProperty("id").GetInt32());
        Assert.Equal("能耗累计", calc.GetProperty("name").GetString());
        Assert.Equal("Accumulator", calc.GetProperty("kind").GetString());
        Assert.Equal("opA", calc.GetProperty("runAsUserName").GetString());
        Assert.Equal("script failed token=***", calc.GetProperty("lastError").GetString());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("notificationError").ValueKind);
        Assert.Equal(JsonValueKind.Null, root.GetProperty("calcJobError").ValueKind);
        var text = Read(zip, "notifications.json");
        Assert.DoesNotContain("channel-secret-value", text);
        Assert.DoesNotContain("calc-secret-value", text);
    }

    [Fact]
    public async Task UnreadableConfigDatabaseKeepsNotificationStatsAndReportsIndependentErrors()
    {
        using var rig = new Rig();
        await rig.PrepareAsync();
        await using (var runtime = await rig.RuntimeFactory.CreateDbContextAsync())
        {
            runtime.NotificationOutbox.Add(new NotificationOutbox
            {
                DedupKey = "diag-config-down", RouteId = 1, ChannelId = 1, Action = "notify",
                Status = NotificationOutboxStatus.Failed, Attempts = 2, MaxAttempts = 3, CreatedTs = ScadaTime.NowMs(), LastError = "gateway down"
            });
            runtime.CalcJobStates.Add(new CalcJobState { JobId = 9, Revision = 1, StateJson = "{}", UpdatedTs = ScadaTime.NowMs(), LastError = "job error" });
            await runtime.SaveChangesAsync();
        }
        await File.WriteAllBytesAsync(rig.ConfigPath, Encoding.UTF8.GetBytes("not a sqlite database"));

        var bundle = await rig.Diagnostics.CreateAsync(default);
        using var zip = ZipFile.OpenRead(bundle.Path);
        using var notifications = JsonDocument.Parse(Read(zip, "notifications.json"));
        var root = notifications.RootElement;
        var failed = Assert.Single(root.GetProperty("counts").EnumerateArray(), x => x.GetProperty("status").GetString() == "Failed");
        Assert.Equal(1, failed.GetProperty("count").GetInt32());
        Assert.Single(root.GetProperty("recentFailed").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("notificationError").ValueKind);
        Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("calcJobError").GetString()));
        Assert.Single(root.GetProperty("calcJobErrors").EnumerateArray());
        using var manifest = JsonDocument.Parse(Read(zip, "manifest.json"));
        Assert.False(string.IsNullOrWhiteSpace(manifest.RootElement.GetProperty("counts").GetProperty("configError").GetString()));
        using var check = JsonDocument.Parse(Read(zip, "db-check.json"));
        Assert.False(string.IsNullOrWhiteSpace(check.RootElement.GetProperty("error").GetString()));
    }

    [Fact]
    public async Task ManifestIncludesRecentConfigChangesGatewayBacklogAuditDelayAndTimeSkew()
    {
        using var rig = new Rig();
        await rig.PrepareAsync();
        var now = ScadaTime.NowMs();
        rig.Audit.RecordBacklog(now - 5000, 3);
        rig.Audit.RecordFailure(now - 1000, "runtime.db locked password=audit-secret-value");
        await using (var runtime = await rig.RuntimeFactory.CreateDbContextAsync())
        {
            runtime.OperationLogs.Add(new OperationLog { UserName = "cfgA", Ts = now, Action = "修改设备", Result = "成功", TargetType = "Device", TargetId = "1", Source = "http:127.0.0.1" });
            runtime.GatewayInbox.Add(new GatewayInboxBatch { GatewayId = 1, StreamId = Guid.NewGuid(), Sequence = 1, SessionId = Guid.NewGuid(), DeviceId = 1, PayloadJson = "{}", PayloadHash = "h", PayloadBytes = 123, ReceivedTs = now - 2000, NextAttemptTs = now });
            runtime.GatewayInbox.Add(new GatewayInboxBatch { GatewayId = 1, StreamId = Guid.NewGuid(), Sequence = 2, SessionId = Guid.NewGuid(), DeviceId = 1, PayloadJson = "{}", PayloadHash = "h", PayloadBytes = 10, ReceivedTs = now - 1000, NextAttemptTs = now, DeadLetteredTs = now });
            runtime.GatewayStreams.Add(new GatewayDataStream { GatewayId = 1, StreamId = Guid.NewGuid(), ReceivedThrough = 5, ProcessedThrough = 2 });
            await runtime.SaveChangesAsync();
        }

        var bundle = await rig.Diagnostics.CreateAsync(default);
        using var zip = ZipFile.OpenRead(bundle.Path);
        using var manifest = JsonDocument.Parse(Read(zip, "manifest.json"));
        var root = manifest.RootElement;
        var change = Assert.Single(root.GetProperty("recentConfigChanges").EnumerateArray());
        Assert.Equal("修改设备", change.GetProperty("action").GetString());
        Assert.Equal("Device", change.GetProperty("targetType").GetString());
        var backlog = root.GetProperty("gatewayBacklog");
        Assert.Equal(1, backlog.GetProperty("pendingBatches").GetInt32());
        Assert.Equal(123, backlog.GetProperty("pendingBytes").GetInt64());
        Assert.Equal(1, backlog.GetProperty("deadLetters").GetInt32());
        Assert.Equal(1, backlog.GetProperty("streamsBehind").GetInt32());
        Assert.Equal(3, backlog.GetProperty("maxSequenceLag").GetInt64());
        Assert.True(backlog.GetProperty("oldestPendingAgeMs").GetInt64() >= 0);
        var audit = root.GetProperty("auditDelay");
        Assert.Equal(3, audit.GetProperty("pendingCount").GetInt32());
        Assert.Equal(1, audit.GetProperty("consecutiveFailures").GetInt32());
        Assert.Contains("password=***", audit.GetProperty("lastError").GetString());
        Assert.Equal("outbox", audit.GetProperty("source").GetString());
        var rejections = root.GetProperty("historyRejections");
        Assert.True(rejections.TryGetProperty("busHistoryRejected", out _));
        Assert.True(rejections.TryGetProperty("spoolDroppedBatches", out _));
        Assert.True(rejections.TryGetProperty("writerLost", out _));
        var skew = root.GetProperty("timeSkew");
        Assert.True(skew.TryGetProperty("skewMs", out _));
        Assert.True(skew.TryGetProperty("warnThresholdMs", out _));
        Assert.True(skew.TryGetProperty("lastCheckedTs", out _));
        using var health = JsonDocument.Parse(Read(zip, "health.json"));
        Assert.Equal(1, health.RootElement.GetProperty("gatewayBacklog").GetProperty("pendingBatches").GetInt32());
        Assert.Equal(3, health.RootElement.GetProperty("auditDelay").GetProperty("pendingCount").GetInt32());
    }

    [Fact]
    public async Task HealthSnapshotReflectsCollectorAndBusState()
    {
        using var rig = new Rig();
        await rig.PrepareAsync();
        rig.Bus.Subscribe();
        rig.Bus.Publish(new TagValue(1, 1, TagQuality.Good, ScadaTime.NowMs(), 0));

        var bundle = await rig.Diagnostics.CreateAsync(default);
        using var zip = ZipFile.OpenRead(bundle.Path);
        using var health = JsonDocument.Parse(Read(zip, "health.json"));

        Assert.Equal(1, health.RootElement.GetProperty("busBacklog").GetInt32());
        var lanes = health.RootElement.GetProperty("busLanes").EnumerateArray()
            .ToDictionary(x => x.GetProperty("lane").GetString()!, x => x);
        Assert.Equal(3, lanes.Count);
        Assert.Equal(1, lanes["Ui"].GetProperty("depth").GetInt32());
        Assert.Equal(20_000, lanes["Ui"].GetProperty("capacity").GetInt32());
        Assert.True(lanes["Ui"].GetProperty("usageRatio").GetDouble() > 0);
        Assert.True(lanes["Ui"].GetProperty("producedPerSecond").GetDouble() >= 0);
        Assert.True(lanes["Ui"].TryGetProperty("consumedPerSecond", out _));
        Assert.True(lanes["Ui"].TryGetProperty("estimatedFullSeconds", out _));
        Assert.Equal("Normal", lanes["Ui"].GetProperty("capacityLevel").GetString());
        Assert.True(lanes["Ui"].GetProperty("oldestPendingTs").GetInt64() > 0);
        Assert.Equal(0, lanes["Alarm"].GetProperty("depth").GetInt32());
        Assert.Equal(65_536, lanes["Alarm"].GetProperty("edgeJournalCapacity").GetInt32());
        Assert.Equal(0, lanes["History"].GetProperty("depth").GetInt32());
        var edgeJournal = health.RootElement.GetProperty("busEdgeJournal");
        Assert.Equal(65_536, edgeJournal.GetProperty("capacity").GetInt32());
        Assert.Equal(1, health.RootElement.GetProperty("totalDevices").GetInt32());
        Assert.Equal("ok", health.RootElement.GetProperty("status").GetString());
    }

    private static string Read(ZipArchive zip, string name)
    {
        using var stream = zip.GetEntry(name)!.Open();
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private sealed class Rig : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "scada-diag-test-" + Guid.NewGuid().ToString("N"));
        public string ConfigPath { get; private set; } = "";
        public RealtimeBus Bus { get; } = new();
        public AuditOutboxHealthState Audit { get; } = new();
        public Factory ConfigFactory { get; private set; } = null!;
        public IDbContextFactory<RuntimeDbContext> RuntimeFactory { get; private set; } = null!;
        public DiagnosticService Diagnostics { get; private set; } = null!;

        public Rig() => Directory.CreateDirectory(Root);

        public async Task PrepareAsync()
        {
            ConfigPath = Path.Combine(Root, "config", "scada.db");
            Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
            ConfigFactory = new Factory(ConfigPath);
            await using (var db = ConfigFactory.CreateDbContext())
            {
                await db.Database.MigrateAsync();
                var device = new Device { Name = "1号线 PLC", Protocol = ProtocolType.ModbusTcp, OpcPasswordProtected = "opc-private-credential" };
                db.Devices.Add(device);
                await db.SaveChangesAsync();
                db.Tags.AddRange(
                    new Tag { DeviceId = device.Id, Name = "温度", Address = 0 },
                    new Tag { DeviceId = device.Id, Name = "压力", Address = 1 });
                db.Users.Add(new User { UserName = "operator", PasswordHash = "secret-hash-value", Role = UserRole.Operator });
                await db.SaveChangesAsync();
            }

            var logRoot = Path.Combine(Root, "logs");
            Directory.CreateDirectory(logRoot);
            await File.WriteAllTextAsync(Path.Combine(logRoot, "app.txt"),
                "startup password=log-password-value\nproxy Bearer log-bearer-value\nAuthorization: Basic log-basic-value\nServer=x;Password=db-password-value;User=sa\n");
            var settings = new ScadaSettings
            {
                ConfigDbPath = ConfigPath,
                HistoryRoot = Path.Combine(Root, "history"),
                BackupRoot = Path.Combine(Root, "backups"),
                DiagnosticsRoot = Path.Combine(Root, "diagnostics"),
                LogRoot = logRoot
            };
            var spool = new HistorySpool(settings.HistoryRoot);
            var watch = new SystemWatch(Options.Create(settings), Bus, spool, NullLogger<SystemWatch>.Instance);
            RuntimeFactory = TestRuntime.Factory(Path.Combine(Path.GetDirectoryName(ConfigPath)!, "runtime.db"));
            Diagnostics = new DiagnosticService(
                Options.Create(settings), new Collector(), Bus, spool, watch, ConfigFactory, RuntimeFactory, NullLogger<DiagnosticService>.Instance,
                auditOutbox: Audit);
        }

        public void Dispose()
        {
            TestSqlite.TryDeleteDirectory(Root);
        }
    }

    private sealed class Factory(string path) : IDbContextFactory<ConfigDbContext>
    {
        public ConfigDbContext CreateDbContext() => new(new DbContextOptionsBuilder<ConfigDbContext>().UseSqlite($"Data Source={path};Pooling=False").Options);
        public Task<ConfigDbContext> CreateDbContextAsync(CancellationToken ct = default) => Task.FromResult(CreateDbContext());
    }

    private sealed class Collector : ICollectorControl
    {
        public IReadOnlyList<CollectorDeviceStatus> GetStatuses() => new[] { new CollectorDeviceStatus(1, "1号线 PLC", true, null, 0, 0, 12, 0, 0, null) };
        public Task<CommandExecutionResult> WriteAsync(int deviceId, Tag tag, double value, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public void RequestReload() { }
    }
}
