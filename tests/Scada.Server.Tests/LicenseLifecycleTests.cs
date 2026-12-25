using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Licensing;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data;
using Scada.Server.Auth;
using Scada.Server.Licensing;
using Scada.Server.Services;

namespace Scada.Server.Tests;

/// <summary>
/// 评审项 36（产品许可与现场续期）的隔离验证：
/// 1) 纯函数与单服务层：五类能力处置、提醒节奏、离线续期申请、变更分类、换机、时钟回拨、闸门归类；
/// 2) 完整隔离站点：用测试许可走 临期 → 到期（断开会话、五类能力被拒）→ 生成续期申请 → 续期激活 → 恢复后复核会话与未决操作。
/// </summary>
public sealed class LicenseLifecycleTests : IDisposable
{
    private static readonly DateTimeOffset Start = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
    private readonly string _root = Path.Combine(Path.GetTempPath(), "scada-license-life-" + Guid.NewGuid().ToString("N"));
    private readonly ECDsa _signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly string _publicKeyPem;

    public LicenseLifecycleTests()
    {
        Directory.CreateDirectory(_root);
        _publicKeyPem = _signingKey.ExportSubjectPublicKeyInfoPem();
    }

    public void Dispose()
    {
        _signingKey.Dispose();
        TestSqlite.TryDeleteDirectory(_root);
    }

    private LicenseOptions TestOptions() => new() { PublicKey = _publicKeyPem };

    private LicenseService Create(TimeProvider time, LicenseOptions? options = null, SessionRegistry? sessions = null,
        string? machineId = null, string? root = null)
    {
        var dir = root ?? _root;
        Directory.CreateDirectory(dir);
        return new LicenseService(
            Options.Create(new ScadaSettings { ConfigDbPath = Path.Combine(dir, "config.db"), SiteName = "隔离测试站" }),
            Options.Create(options ?? TestOptions()),
            NullLogger<LicenseService>.Instance,
            time,
            sessions,
            machineId);
    }

    private string Sign(string licenseId, string machineId, DateTimeOffset expiresAt, int maxDevices = 100, int maxTags = 1000) =>
        LicenseToken.Create(new LicensePayload
        {
            KeyId = "test",
            LicenseId = licenseId,
            Customer = "测试客户",
            MachineId = machineId,
            IssuedAt = Start.AddDays(-30).ToUnixTimeSeconds(),
            ExpiresAt = expiresAt.ToUnixTimeSeconds(),
            MaxDevices = maxDevices,
            MaxTags = maxTags,
            Features = [LicenseFeatures.Ha]
        }, _signingKey);

    // ---------- 1. 能力归类 ----------

    [Theory]
    [InlineData("/api/auth/login", "POST", null)]
    [InlineData("/api/license", "GET", null)]
    [InlineData("/api/license/activate", "POST", null)]
    [InlineData("/api/localization/zh-CN", "GET", null)]
    [InlineData("/health/live", "GET", null)]
    [InlineData("/api/health", "GET", null)]
    [InlineData("/index.html", "GET", null)]
    [InlineData("/hubs/realtime", "POST", LicenseCapability.Monitoring)]
    [InlineData("/api/realtime", "GET", LicenseCapability.Monitoring)]
    [InlineData("/api/v1/tags", "GET", LicenseCapability.Monitoring)]
    [InlineData("/api/gateway-agent/snapshot", "POST", LicenseCapability.Monitoring)]
    [InlineData("/api/unknown-surface", "GET", LicenseCapability.Monitoring)]
    [InlineData("/api/alarms", "GET", LicenseCapability.Alarms)]
    [InlineData("/api/alarms/12/ack", "POST", LicenseCapability.Alarms)]
    [InlineData("/api/alarm-rules/3", "PUT", LicenseCapability.Alarms)]
    [InlineData("/api/notification-routes", "POST", LicenseCapability.Alarms)]
    [InlineData("/api/reports/export", "GET", LicenseCapability.Export)]
    [InlineData("/api/history/export", "GET", LicenseCapability.Export)]
    [InlineData("/api/maintenance/backups/site-20261220.zip", "GET", LicenseCapability.Export)]
    [InlineData("/api/maintenance/backups/runs", "GET", LicenseCapability.Maintenance)]
    [InlineData("/api/maintenance/backups/targets", "GET", LicenseCapability.Maintenance)]
    [InlineData("/api/maintenance/backups/security", "GET", LicenseCapability.Maintenance)]
    [InlineData("/api/maintenance/backups", "GET", LicenseCapability.Maintenance)]
    [InlineData("/api/maintenance/backups/foo/bar", "GET", LicenseCapability.Maintenance)]
    [InlineData("/api/maintenance/tasks", "POST", LicenseCapability.Maintenance)]
    [InlineData("/api/tags", "GET", LicenseCapability.Maintenance)]
    [InlineData("/api/users/1", "PUT", LicenseCapability.Maintenance)]
    [InlineData("/api/commands", "POST", LicenseCapability.WriteControl)]
    [InlineData("/api/control/point", "POST", LicenseCapability.WriteControl)]
    [InlineData("/api/gateway-agent/commands", "POST", LicenseCapability.WriteControl)]
    public void CapabilityMap_ClassifiesRoutesIntoFiveCapabilities(string path, string method, LicenseCapability? expected)
    {
        Assert.Equal(expected, LicenseCapabilityMap.Classify(new PathString(path), endpoint: null, method));
    }

    [Fact]
    public void CapabilityMap_UsesEndpointWriteClassification()
    {
        static Endpoint Endpoint(EndpointWriteKind kind) =>
            new(requestDelegate: null, new EndpointMetadataCollection(new EndpointWriteClassification(kind)), "test");

        // 端点标记为现场写（FieldControl）的，即使路径前缀是主数据/组态，也归写控制。
        Assert.Equal(LicenseCapability.WriteControl,
            LicenseCapabilityMap.Classify(new PathString("/api/tags/1/control"), Endpoint(EndpointWriteKind.FieldControl), "POST"));
        Assert.Equal(LicenseCapability.WriteControl,
            LicenseCapabilityMap.Classify(new PathString("/api/widgets/42/write"), Endpoint(EndpointWriteKind.FieldControl), "POST"));

        // 未知路径上带配置写/只读查询元数据的归维护（不随默认的监视放行）。
        Assert.Equal(LicenseCapability.Maintenance,
            LicenseCapabilityMap.Classify(new PathString("/api/widgets"), Endpoint(EndpointWriteKind.Configuration), "POST"));
        Assert.Equal(LicenseCapability.Maintenance,
            LicenseCapabilityMap.Classify(new PathString("/api/widgets"), Endpoint(EndpointWriteKind.ReadOnlyQuery), "POST"));

        // 恢复入口即使带元数据也不受能力判定影响。
        Assert.Null(LicenseCapabilityMap.Classify(new PathString("/api/license/ping"), Endpoint(EndpointWriteKind.Configuration), "POST"));
    }

    // ---------- 2. 闸门按能力处置 ----------

    private static async Task<(int Status, bool NextCalled, JsonElement Body)> InvokeGateAsync(
        LicenseService license, string path, string method = "GET")
    {
        var http = new DefaultHttpContext();
        http.Request.Path = path;
        http.Request.Method = method;
        http.Response.Body = new MemoryStream();
        var called = false;
        var gate = new LicenseGateMiddleware(_ => { called = true; return Task.CompletedTask; });

        await gate.InvokeAsync(http, license);

        JsonElement body = default;
        if (http.Response.Body.Length > 0)
        {
            http.Response.Body.Position = 0;
            using var doc = await JsonDocument.ParseAsync(http.Response.Body);
            body = doc.RootElement.Clone();
        }
        return (http.Response.StatusCode, called, body);
    }

    private LicenseService BlockedService(LicenseOptions? options = null)
    {
        var dir = Path.Combine(_root, "blocked-" + Guid.NewGuid().ToString("N"));
        var clock = new MutableTimeProvider(Start);
        var service = Create(clock, options, root: dir);
        var code = Sign("SC-BLOCK", service.Current.MachineId, Start.AddDays(5));
        Assert.True(service.Activate(code).Ok);
        clock.Advance(TimeSpan.FromDays(6));
        service.Reevaluate();
        Assert.True(service.Current.Blocked);
        Assert.Equal(LicenseStatus.Expired, service.Current.Status);
        return service;
    }

    [Theory]
    [InlineData("/api/realtime", "GET", "Monitoring")]
    [InlineData("/hubs/realtime", "POST", "Monitoring")]
    [InlineData("/api/alarms/1/ack", "POST", "Alarms")]
    [InlineData("/api/reports/export", "GET", "Export")]
    [InlineData("/api/tags", "GET", "Maintenance")]
    [InlineData("/api/commands", "POST", "WriteControl")]
    public async Task Middleware_DeniesBlockedCapabilitiesWithCodeCapabilityAndDisposition(string path, string method, string capability)
    {
        var service = BlockedService();

        var (status, next, body) = await InvokeGateAsync(service, path, method);

        Assert.Equal(403, status);
        Assert.False(next);
        Assert.Equal("license_blocked", body.GetProperty("code").GetString());
        Assert.Equal(capability, body.GetProperty("capability").GetString());
        Assert.Equal("Denied", body.GetProperty("disposition").GetString());
        Assert.Equal(403, body.GetProperty("status").GetInt32());
        Assert.Equal("Expired", body.GetProperty("details").GetProperty("status").GetString());
        Assert.Equal("Expired", body.GetProperty("licenseStatus").GetString());
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("message").GetString()));
    }

    [Theory]
    [InlineData("/api/license", "GET")]
    [InlineData("/api/license/activate", "POST")]
    [InlineData("/api/auth/login", "POST")]
    [InlineData("/api/localization/en-US", "GET")]
    [InlineData("/health/live", "GET")]
    public async Task Middleware_AlwaysAllowsRecoveryEntriesWhenBlocked(string path, string method)
    {
        var service = BlockedService();

        var (_, next, _) = await InvokeGateAsync(service, path, method);

        Assert.True(next);
    }

    [Fact]
    public async Task Middleware_ContractAllowedWhenBlocked_ReleasesOnlyListedCapabilities()
    {
        var options = TestOptions();
        options.AllowedWhenBlocked = [LicenseCapability.Monitoring, LicenseCapability.Alarms];
        options.RenewalContact = "张工 400-000-0000";
        var service = BlockedService(options);

        Assert.Equal(LicenseDisposition.Allowed, service.Current.Impact.Single(x => x.Capability == LicenseCapability.Monitoring).Current);
        Assert.Equal(LicenseDisposition.Allowed, service.Current.Impact.Single(x => x.Capability == LicenseCapability.Alarms).Current);
        Assert.Equal(LicenseDisposition.Denied, service.Current.Impact.Single(x => x.Capability == LicenseCapability.Export).Current);
        Assert.Equal(LicenseDisposition.Denied, service.Current.Impact.Single(x => x.Capability == LicenseCapability.Maintenance).Current);
        Assert.Equal(LicenseDisposition.Denied, service.Current.Impact.Single(x => x.Capability == LicenseCapability.WriteControl).Current);

        Assert.True((await InvokeGateAsync(service, "/api/realtime")).NextCalled);
        Assert.True((await InvokeGateAsync(service, "/hubs/realtime", "POST")).NextCalled);
        Assert.True((await InvokeGateAsync(service, "/api/alarms")).NextCalled);

        var export = await InvokeGateAsync(service, "/api/reports/export");
        Assert.Equal(403, export.Status);
        Assert.Equal("Export", export.Body.GetProperty("capability").GetString());

        var maintenance = await InvokeGateAsync(service, "/api/tags");
        Assert.Equal(403, maintenance.Status);
        Assert.Equal("Maintenance", maintenance.Body.GetProperty("capability").GetString());

        var control = await InvokeGateAsync(service, "/api/commands", "POST");
        Assert.Equal(403, control.Status);
        Assert.Equal("WriteControl", control.Body.GetProperty("capability").GetString());
    }

    [Fact]
    public async Task Middleware_AllowsEverythingWhenNotBlocked()
    {
        var service = Create(new MutableTimeProvider(Start));
        Assert.Equal(LicenseStatus.Trial, service.Current.Status);

        Assert.True((await InvokeGateAsync(service, "/api/commands", "POST")).NextCalled);
        Assert.True((await InvokeGateAsync(service, "/api/tags")).NextCalled);
        Assert.True((await InvokeGateAsync(service, "/hubs/realtime", "POST")).NextCalled);
    }

    // ---------- 3. 状态机：提醒节奏、断开、变更分类、换机、时钟回拨 ----------

    [Fact]
    public void Service_TracksRemindersTransitionsToBlockedAndAbortsSessions()
    {
        var clock = new MutableTimeProvider(Start);
        var sessions = new SessionRegistry();
        var aborted = false;
        sessions.Register("conn-1", 7, "Operator", "v1", () => aborted = true);
        var options = TestOptions();
        options.RenewalContact = "张工 400-000-0000";
        var service = Create(clock, options, sessions, root: Path.Combine(_root, "reminders"));
        var code = Sign("SC-LIFE", service.Current.MachineId, Start.AddDays(10));

        Assert.True(service.Activate(code).Ok);
        var snapshot = service.Current;
        Assert.Equal(LicenseStatus.ExpiringSoon, snapshot.Status);
        Assert.False(snapshot.Blocked);
        Assert.Equal([30, 15, 7, 3, 1], snapshot.Reminders.Select(x => x.DaysBefore));
        Assert.Equal([true, true, false, false, false], snapshot.Reminders.Select(x => x.Reached));
        Assert.Equal(Start.AddDays(10).AddDays(-7), snapshot.NextReminderAt);
        Assert.Equal("张工 400-000-0000", snapshot.RenewalContact);
        Assert.All(snapshot.Impact, item => Assert.Equal(LicenseDisposition.Warned, item.Current));
        Assert.All(snapshot.Impact, item => Assert.Equal(LicenseDisposition.Denied, item.AfterExpiry));

        // 8 天后：7 天与 3 天档已到达，下一档是到期前 1 天。
        clock.Advance(TimeSpan.FromDays(8));
        service.Reevaluate();
        Assert.Equal(LicenseStatus.ExpiringSoon, service.Current.Status);
        Assert.Equal([true, true, true, true, false], service.Current.Reminders.Select(x => x.Reached));
        Assert.Equal(Start.AddDays(10).AddDays(-1), service.Current.NextReminderAt);
        Assert.False(aborted);
        Assert.Equal(1, sessions.Count);

        // 到期：进入受限，主动断开已建立的实时会话并记录状态迁移。
        clock.Advance(TimeSpan.FromDays(3));
        service.Reevaluate();
        Assert.Equal(LicenseStatus.Expired, service.Current.Status);
        Assert.True(service.Current.Blocked);
        Assert.All(service.Current.Impact, item => Assert.Equal(LicenseDisposition.Denied, item.Current));
        Assert.True(aborted);
        Assert.Equal(0, sessions.Count);
        Assert.Equal(1, service.SessionsAbortedOnBlock);
        Assert.Null(service.Current.NextReminderAt);

        var events = service.History.Select(x => x.Event).ToArray();
        Assert.Contains(LicenseHistoryEvents.ExpiringSoon, events);
        Assert.Contains(LicenseHistoryEvents.Expired, events);
        Assert.Equal(LicenseHistoryEvents.Expired, events[^1]);
    }

    [Fact]
    public void Service_ClassifiesRenewalAndRecordsHistory()
    {
        var clock = new MutableTimeProvider(Start);
        var service = Create(clock, TestOptions(), root: Path.Combine(_root, "renewal"));
        var machine = service.Current.MachineId;
        var code1 = Sign("SC-SITE-01", machine, Start.AddDays(20));
        Assert.True(service.Activate(code1).Ok);
        Assert.Equal(LicenseStatus.Active, service.Current.Status);

        var code2 = Sign("SC-SITE-01", machine, Start.AddDays(60));
        var (preview, error) = service.Preview(code2, devices: 3, tags: 40);
        Assert.Null(error);
        Assert.NotNull(preview);
        Assert.Equal(LicenseChangeKind.Renewal, preview!.ChangeKind);
        Assert.Equal("SC-SITE-01", preview.PreviousLicenseId);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(code1Expires(code1)), preview.PreviousExpiresAt);
        Assert.Equal(60, preview.DaysRemaining);

        Assert.True(service.Activate(code2).Ok);
        Assert.Equal(LicenseStatus.Active, service.Current.Status);
        var renewed = service.History[^1];
        Assert.Equal(LicenseHistoryEvents.Renewed, renewed.Event);
        Assert.Equal("Active", renewed.Status);
        Assert.StartsWith("Renewal；", renewed.Detail);
        Assert.Equal("SC-SITE-01", service.History.Single(x => x.Event == LicenseHistoryEvents.Activated).LicenseId);

        var request = service.GenerateRenewalRequest(LicenseRenewalPurpose.Renewal, null, "年度续期");
        Assert.Equal(machine, request.MachineId);
        Assert.Equal(LicenseRenewalPurpose.Renewal, request.Purpose);
        Assert.Equal("SC-SITE-01", request.LicenseId);
        Assert.Equal("隔离测试站", request.SiteName);
        Assert.Equal("年度续期", request.Note);
        Assert.True(request.VerifyChecksum());
        Assert.StartsWith("LR-", request.RequestId);
        Assert.Contains(request.RequestId, request.Text);

        long code1Expires(string code)
        {
            var parsed = LicenseToken.Parse(code, _signingKey);
            Assert.True(parsed.Valid);
            return parsed.Payload!.ExpiresAt;
        }
    }

    [Fact]
    public void Service_ClassifiesMachineReplacementOnNewMachine()
    {
        var dir = Path.Combine(_root, "replace");
        Directory.CreateDirectory(dir);
        const string oldMachine = "OLDPC-00001";
        const string newMachine = "NEWPC-00002";
        var oldCode = Sign("SC-OLD", oldMachine, Start.AddDays(20));
        new LicenseStateStore(Path.Combine(dir, "config.db")).Save(new LicenseStateFile
        {
            TrialStartedAt = Start.AddDays(-40).ToUnixTimeSeconds(),
            ActivationCode = oldCode,
            LastSeenUtc = Start.AddDays(-1).ToUnixTimeSeconds()
        });

        var clock = new MutableTimeProvider(Start);
        var service = Create(clock, TestOptions(), machineId: newMachine, root: dir);
        Assert.Equal(LicenseStatus.Invalid, service.Current.Status);
        Assert.True(service.Current.Blocked);

        var newCode = Sign("SC-NEW", newMachine, Start.AddDays(60));
        var (preview, error) = service.Preview(newCode, devices: 0, tags: 0);
        Assert.Null(error);
        Assert.Equal(LicenseChangeKind.MachineReplacement, preview!.ChangeKind);
        Assert.Equal("SC-OLD", preview.PreviousLicenseId);

        Assert.True(service.Activate(newCode).Ok);
        Assert.Equal(LicenseStatus.Active, service.Current.Status);
        var replaceEvents = service.History.Select(x => x.Event).ToArray();
        Assert.Contains(LicenseHistoryEvents.MachineReplaced, replaceEvents);
        Assert.Equal(LicenseHistoryEvents.Recovered, replaceEvents[^1]);
        var replaced = service.History.Single(x => x.Event == LicenseHistoryEvents.MachineReplaced);
        Assert.Equal("Active", replaced.Status);
        Assert.StartsWith("MachineReplacement；", replaced.Detail);
        Assert.Equal(newMachine, service.Current.MachineId);

        var request = service.GenerateRenewalRequest(LicenseRenewalPurpose.MachineReplacement, oldMachine, "更换工控机");
        Assert.Equal(newMachine, request.MachineId);
        Assert.Equal(oldMachine, request.PreviousMachineId);
        Assert.True(request.VerifyChecksum());
        Assert.Contains("换机", request.Text);
    }

    [Fact]
    public void Service_ReplacementLedgerStaysPendingUntilDeactivationProofRecorded()
    {
        var dir = Path.Combine(_root, "writeoff");
        Directory.CreateDirectory(dir);
        const string oldMachine = "OLDPC-00001";
        const string newMachine = "NEWPC-00002";
        var oldCode = Sign("SC-OLD", oldMachine, Start.AddDays(20));
        new LicenseStateStore(Path.Combine(dir, "config.db")).Save(new LicenseStateFile
        {
            TrialStartedAt = Start.AddDays(-40).ToUnixTimeSeconds(),
            ActivationCode = oldCode,
            LastSeenUtc = Start.AddDays(-1).ToUnixTimeSeconds()
        });

        var clock = new MutableTimeProvider(Start);
        var service = Create(clock, TestOptions(), machineId: newMachine, root: dir);
        var newCode = Sign("SC-NEW", newMachine, Start.AddDays(60));
        Assert.True(service.Activate(newCode).Ok);

        // 离线换机只登记新站回执与待核销记录，不自动声称旧机已停用。
        var record = Assert.Single(service.MachineReplacements);
        Assert.StartsWith("MR-", record.Id);
        Assert.Equal("OLDPC00001", record.PreviousMachineId);
        Assert.Equal("NEWPC00002", record.NewMachineId);
        Assert.Equal("SC-NEW", record.LicenseId);
        Assert.Equal(MachineWriteOffStatus.Pending, record.Status);
        Assert.Null(record.OldSiteDeactivationProof);
        Assert.Null(record.ClosedTs);
        Assert.Contains("SC-NEW", record.NewSiteReceipt);
        Assert.Contains(newMachine, record.NewSiteReceipt); // 新站回执保留当前机器的展示形式

        // 没有停用凭证不能核销；凭证为空被拒绝且状态不变。
        var (none, emptyError) = service.RecordMachineWriteOffProof(record.Id, "  ", "admin", null);
        Assert.Null(none);
        Assert.Contains("凭证", emptyError);
        Assert.Equal(MachineWriteOffStatus.Pending, service.MachineReplacements.Single().Status);

        // 登记旧站停用凭证后核销，记录凭证、登记人与时间，并写入事件历史。
        var (closed, error) = service.RecordMachineWriteOffProof(record.Id, "DECOM-2026-001", "admin", "旧机已断电封存");
        Assert.Null(error);
        Assert.NotNull(closed);
        Assert.Equal(MachineWriteOffStatus.Closed, closed!.Status);
        Assert.Equal("DECOM-2026-001", closed.OldSiteDeactivationProof);
        Assert.Equal("admin", closed.ClosedBy);
        Assert.NotNull(closed.ClosedTs);
        Assert.Equal("旧机已断电封存", closed.Note);
        var writeOffEvent = service.History.Single(x => x.Event == LicenseHistoryEvents.MachineWriteOffClosed);
        Assert.Contains(record.Id, writeOffEvent.Detail);
        Assert.Contains("OLDPC00001", writeOffEvent.Detail);

        // 已核销记录不可重复核销；台账与事件中不得出现完整激活码。
        var (again, againError) = service.RecordMachineWriteOffProof(record.Id, "OTHER", "admin", null);
        Assert.Null(again);
        Assert.Contains("已核销", againError);
        var auditText = string.Join("|", service.History.Select(x => $"{x.Event}:{x.Detail}"))
            + "|" + string.Join("|", service.MachineReplacements.Select(x => $"{x.NewSiteReceipt}:{x.Note}"));
        Assert.DoesNotContain(newCode, auditText);
        Assert.DoesNotContain(oldCode, auditText);

        // 重启后换机台账与核销状态保留。
        var restarted = Create(clock, TestOptions(), machineId: newMachine, root: dir);
        var persisted = Assert.Single(restarted.MachineReplacements);
        Assert.Equal(MachineWriteOffStatus.Closed, persisted.Status);
        Assert.Equal("DECOM-2026-001", persisted.OldSiteDeactivationProof);
        Assert.Equal("admin", persisted.ClosedBy);
    }

    [Fact]
    public void Service_DrillRequestAndDrillLicenseNeverChangeProductionLicense()
    {
        var clock = new MutableTimeProvider(Start);
        var service = Create(clock);
        var machine = service.Current.MachineId;
        var realCode = Sign("SC-REAL", machine, Start.AddDays(20));
        Assert.True(service.Activate(realCode).Ok);
        var before = service.Current;

        // 生成演练申请不改变当前生产许可。
        var drillRequest = service.GenerateRenewalRequest(LicenseRenewalPurpose.RecoveryDrill, machine, "演练", devices: 3, tags: 40);
        Assert.Equal(LicenseRenewalPurpose.RecoveryDrill, drillRequest.Purpose);
        Assert.Equal("SC-REAL", drillRequest.LicenseId);
        Assert.Equal(3, drillRequest.Devices);
        Assert.Equal(40, drillRequest.Tags);
        Assert.True(drillRequest.VerifyChecksum());
        Assert.Equal(before.LicenseId, service.Current.LicenseId);
        Assert.Equal(before.Status, service.Current.Status);
        Assert.Equal(before.ExpiresAt, service.Current.ExpiresAt);

        // 厂商按演练申请签发的许可带演练标记，生产站点预览与激活都拒绝。
        var drillCode = LicenseToken.Create(new LicensePayload
        {
            KeyId = "test",
            LicenseId = "SC-DRILL",
            Customer = "测试客户",
            MachineId = machine,
            IssuedAt = Start.ToUnixTimeSeconds(),
            ExpiresAt = Start.AddDays(30).ToUnixTimeSeconds(),
            RecoveryDrill = true
        }, _signingKey);
        var parsedDrill = LicenseToken.Parse(drillCode, _signingKey);
        Assert.True(parsedDrill.Valid);
        Assert.True(parsedDrill.Payload!.RecoveryDrill);

        var (preview, previewError) = service.Preview(drillCode, devices: 3, tags: 40);
        Assert.Null(preview);
        Assert.Contains("恢复演练", previewError);
        var (ok, activateError) = service.Activate(drillCode);
        Assert.False(ok);
        Assert.Contains("恢复演练", activateError);
        Assert.Equal("SC-REAL", service.Current.LicenseId);
        Assert.False(service.Current.Blocked);

        // 用量进入申请校验：篡改用量后校验码不匹配；旧申请（用量 0）仍可校验。
        var usageRequest = service.GenerateRenewalRequest(LicenseRenewalPurpose.Renewal, null, "usage", devices: 12, tags: 345);
        Assert.Equal(12, usageRequest.Devices);
        Assert.Equal(345, usageRequest.Tags);
        Assert.True(usageRequest.VerifyChecksum());
        Assert.Contains("当前用量：设备 12 / 测点 345", usageRequest.Text);
        Assert.False((usageRequest with { Devices = 13 }).VerifyChecksum());
        var legacy = LicenseRenewalRequest.Sign(new LicenseRenewalRequest
        {
            RequestId = "LR-LEGACY", Purpose = LicenseRenewalPurpose.Renewal, SiteName = "隔离测试站",
            MachineId = machine, RequestedAt = Start
        });
        Assert.True(legacy.VerifyChecksum());
        var web = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var roundTrip = JsonSerializer.Deserialize<LicenseRenewalRequest>(JsonSerializer.Serialize(usageRequest, web), web)!;
        Assert.True(roundTrip.VerifyChecksum());
        Assert.Equal(usageRequest.Devices, roundTrip.Devices);
    }

    [Fact]
    public async Task IsolatedSite_RenewalRequestCarriesUsageAndDrillLicenseIsRejectedWithoutCodeInLogs()
    {
        await using var site = new LicenseSite(_publicKeyPem);
        await site.InitializeAsync();
        try
        {
            var admin = await site.AdminAsync();
            var initial = await GetSnapshotAsync(admin);
            var machine = initial.GetProperty("machineId").GetString()!;
            var code = SignCode("SC-SITE-USAGE", machine, site.Clock.GetUtcNow().AddDays(20));
            await EnsureOk(await admin.PostAsJsonAsync("/api/license/activate", new { code }));
            var activeBefore = await GetSnapshotAsync(admin);

            var config = site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
            int devices, tags;
            await using (var db = await config.CreateDbContextAsync())
            {
                devices = await db.Devices.CountAsync();
                tags = await db.Tags.CountAsync();
            }

            // 离线申请文件带申请编号、用途、站点、机器码、当前许可编号与设备/测点用量。
            var renewalResponse = await admin.PostAsJsonAsync("/api/license/renewal-request", new { purpose = "Renewal", note = "用量核对" });
            await EnsureOk(renewalResponse);
            var web = new JsonSerializerOptions(JsonSerializerDefaults.Web);
            var renewal = await renewalResponse.Content.ReadFromJsonAsync<LicenseRenewalRequest>(web);
            Assert.NotNull(renewal);
            Assert.StartsWith("LR-", renewal!.RequestId);
            Assert.Equal("SCADA", renewal.SiteName);
            Assert.Equal(machine, renewal.MachineId);
            Assert.Equal("SC-SITE-USAGE", renewal.LicenseId);
            Assert.Equal(devices, renewal.Devices);
            Assert.Equal(tags, renewal.Tags);
            Assert.True(renewal.VerifyChecksum());
            Assert.Contains($"当前用量：设备 {devices} / 测点 {tags}", renewal.Text);

            // 演练申请不改变生产许可；演练标记的激活码在生产站点预览/激活均被拒绝。
            var drillRequestResponse = await admin.PostAsJsonAsync("/api/license/renewal-request", new { purpose = "RecoveryDrill", note = "隔离演练" });
            await EnsureOk(drillRequestResponse);
            var drillRequest = await drillRequestResponse.Content.ReadFromJsonAsync<LicenseRenewalRequest>(web);
            Assert.Equal(LicenseRenewalPurpose.RecoveryDrill, drillRequest!.Purpose);
            var afterDrillRequest = await GetSnapshotAsync(admin);
            Assert.Equal(activeBefore.GetProperty("licenseId").GetString(), afterDrillRequest.GetProperty("licenseId").GetString());
            Assert.Equal(activeBefore.GetProperty("status").GetString(), afterDrillRequest.GetProperty("status").GetString());
            Assert.Equal(activeBefore.GetProperty("expiresAt").GetString(), afterDrillRequest.GetProperty("expiresAt").GetString());

            var drillCode = LicenseToken.Create(new LicensePayload
            {
                KeyId = "test",
                LicenseId = "SC-DRILL",
                Customer = "测试客户",
                MachineId = machine,
                IssuedAt = site.Clock.GetUtcNow().ToUnixTimeSeconds(),
                ExpiresAt = site.Clock.GetUtcNow().AddDays(30).ToUnixTimeSeconds(),
                RecoveryDrill = true
            }, _signingKey);
            var drillPreview = await admin.PostAsJsonAsync("/api/license/preview", new { code = drillCode });
            Assert.Equal(HttpStatusCode.BadRequest, drillPreview.StatusCode);
            Assert.Contains("恢复演练", await drillPreview.Content.ReadAsStringAsync());
            var drillActivate = await admin.PostAsJsonAsync("/api/license/activate", new { code = drillCode });
            Assert.Equal(HttpStatusCode.BadRequest, drillActivate.StatusCode);
            Assert.Contains("恢复演练", await drillActivate.Content.ReadAsStringAsync());
            var afterDrillRejected = await GetSnapshotAsync(admin);
            Assert.Equal("SC-SITE-USAGE", afterDrillRejected.GetProperty("licenseId").GetString());
            Assert.Equal("Active", afterDrillRejected.GetProperty("status").GetString());

            // 换机台账接口可用；不存在的记录不能登记核销凭证。
            var replacements = await admin.GetAsync("/api/license/machine-replacements");
            await EnsureOk(replacements);
            Assert.Equal(0, (await replacements.Content.ReadFromJsonAsync<JsonElement>()).GetArrayLength());
            var missingWriteOff = await admin.PostAsJsonAsync("/api/license/machine-replacements/MR-MISSING/writeoff", new { proof = "DECOM-1" });
            Assert.Equal(HttpStatusCode.BadRequest, missingWriteOff.StatusCode);
            Assert.Contains("换机记录不存在", await missingWriteOff.Content.ReadAsStringAsync());

            // 审计日志与授权状态不保存完整激活码。
            var runtimeFactory = site.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();
            await using (var runtime = await runtimeFactory.CreateDbContextAsync())
            {
                var logs = await runtime.OperationLogs.AsNoTracking().Select(x => new { x.Action, x.Result, x.Details }).ToListAsync();
                var combined = string.Join("|", logs.Select(x => $"{x.Action}:{x.Result}:{x.Details}"));
                Assert.DoesNotContain(code, combined);
                Assert.DoesNotContain(drillCode, combined);
            }
        }
        finally
        {
            await site.CleanupAsync();
        }
    }

    [Fact]
    public void Service_DetectsClockRollbackAndActivationRecovers()
    {
        var dir = Path.Combine(_root, "tamper");
        var first = Create(new MutableTimeProvider(Start), TestOptions(), root: dir);
        var machine = first.Current.MachineId;
        var code = Sign("SC-ROLL", machine, Start.AddDays(20));
        Assert.True(first.Activate(code).Ok);

        var rolledBack = Create(new MutableTimeProvider(Start.AddHours(-2)), TestOptions(), root: dir);
        Assert.Equal(LicenseStatus.Tampered, rolledBack.Current.Status);
        Assert.True(rolledBack.Current.Blocked);

        // 时钟校准后重新激活可恢复，历史里留下两条记录。
        var restored = Create(new MutableTimeProvider(Start), TestOptions(), root: dir);
        Assert.True(restored.Activate(Sign("SC-ROLL", machine, Start.AddDays(30))).Ok);
        Assert.Equal(LicenseStatus.Active, restored.Current.Status);
        var events = restored.History.Select(x => x.Event).ToArray();
        Assert.Contains(LicenseHistoryEvents.Tampered, events);
        Assert.Contains(LicenseHistoryEvents.Renewed, events);
        Assert.Equal(LicenseHistoryEvents.Recovered, events[^1]);
    }

    [Fact]
    public void Service_PersistsHistoryAndLastRecoveryAcrossRestart()
    {
        var dir = Path.Combine(_root, "persist");
        var clock = new MutableTimeProvider(Start);
        var service = Create(clock, TestOptions(), root: dir);
        var machine = service.Current.MachineId;
        Assert.True(service.Activate(Sign("SC-PERSIST", machine, Start.AddDays(20))).Ok);
        var report = new LicenseRecoveryReport(Start, "manual", nameof(LicenseStatus.Active), "SC-PERSIST", "测试客户",
            Start.AddDays(20), 0, 2, 0, 0, 0, 0, "实时会话 0 个（进入受限时断开 2 个）");
        service.RecordRecovery(report);

        var restarted = Create(new MutableTimeProvider(Start.AddMinutes(1)), TestOptions(), root: dir);
        Assert.Equal(LicenseStatus.Active, restarted.Current.Status);
        Assert.Equal("SC-PERSIST", restarted.Current.LicenseId);
        Assert.Contains(restarted.History, x => x.Event == LicenseHistoryEvents.Activated);
        Assert.Equal("manual", restarted.LastRecovery!.Trigger);
        Assert.Equal(2, restarted.LastRecovery.RealtimeSessionsAborted);
    }

    // ---------- 4. 隔离站点端到端：临期 → 到期 → 续期 → 恢复复核 ----------

    [Fact]
    public async Task IsolatedSite_ExpiryRenewalAndRecoveryRevalidatesSessionsAndPendingOperations()
    {
        await using var site = new LicenseSite(_publicKeyPem);
        await site.InitializeAsync();
        try
        {
            var admin = await site.AdminAsync();
            var token = await site.TokenAsync();

            // 试用中：五类能力全部可用，尚无提醒到达。
            var initial = await GetSnapshotAsync(admin);
            Assert.Equal("Trial", initial.GetProperty("status").GetString());
            Assert.False(initial.GetProperty("blocked").GetBoolean());
            Assert.Equal("张工 400-000-0000", initial.GetProperty("renewalContact").GetString());
            var machine = initial.GetProperty("machineId").GetString()!;
            Assert.False(string.IsNullOrWhiteSpace(machine));
            Assert.Equal(5, initial.GetProperty("impact").GetArrayLength());
            Assert.All(initial.GetProperty("impact").EnumerateArray(), item =>
                Assert.Equal("Allowed", item.GetProperty("current").GetString()));

            // 激活 10 天有效的测试许可：进入临期，提醒节奏与影响范围随快照下发。
            var clock = site.Clock;
            var code1 = SignCode("SC-SITE-01", machine, clock.GetUtcNow().AddDays(10));
            var activate1 = await admin.PostAsJsonAsync("/api/license/activate", new { code = code1 });
            await EnsureOk(activate1);
            var expiring = await activate1.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("ExpiringSoon", expiring.GetProperty("status").GetString());
            Assert.False(expiring.GetProperty("blocked").GetBoolean());
            Assert.Equal("SC-SITE-01", expiring.GetProperty("licenseId").GetString());
            Assert.Equal([30, 15, 7, 3, 1], expiring.GetProperty("reminders").EnumerateArray().Select(x => x.GetProperty("daysBefore").GetInt32()));
            Assert.Equal(JsonValueKind.String, expiring.GetProperty("nextReminderAt").ValueKind);
            Assert.All(expiring.GetProperty("impact").EnumerateArray(), item =>
            {
                Assert.Equal("Warned", item.GetProperty("current").GetString());
                Assert.Equal("Denied", item.GetProperty("afterExpiry").GetString());
            });
            var monitoringImpact = expiring.GetProperty("impact").EnumerateArray().Single(x => x.GetProperty("capability").GetString() == "Monitoring");
            Assert.True(monitoringImpact.GetProperty("backgroundContinues").GetBoolean());
            var controlImpact = expiring.GetProperty("impact").EnumerateArray().Single(x => x.GetProperty("capability").GetString() == "WriteControl");
            Assert.False(controlImpact.GetProperty("backgroundContinues").GetBoolean());

            // 续期码预览：识别为续期（同一台机器、到期时间延后）。
            var code2 = SignCode("SC-SITE-01", machine, clock.GetUtcNow().AddDays(40));
            var preview = await admin.PostAsJsonAsync("/api/license/preview", new { code = code2 });
            await EnsureOk(preview);
            var previewJson = await preview.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("Renewal", previewJson.GetProperty("changeKind").GetString());
            Assert.Equal("SC-SITE-01", previewJson.GetProperty("previousLicenseId").GetString());

            // 临期时建立实时连接（成功），并准备一条未决的双人复核控制请求（已过期，将在恢复复核时作废）。
            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var connection = site.BuildHubConnection(token);
            connection.Closed += _ => { closed.TrySetResult(); return Task.CompletedTask; };
            await connection.StartAsync();
            var registry = site.Services.GetRequiredService<SessionRegistry>();
            await WaitUntilAsync(() => registry.Count >= 1);
            var pendingId = await site.SeedPendingControlRequestAsync();

            // 到期：任何受保护能力都按五类能力拒绝，白名单入口与登录仍可用。
            clock.Advance(TimeSpan.FromDays(11));
            var expired = await GetSnapshotAsync(admin);
            Assert.Equal("Expired", expired.GetProperty("status").GetString());
            Assert.True(expired.GetProperty("blocked").GetBoolean());
            Assert.All(expired.GetProperty("impact").EnumerateArray(), item =>
                Assert.Equal("Denied", item.GetProperty("current").GetString()));
            Assert.False(string.IsNullOrWhiteSpace(expired.GetProperty("message").GetString()));

            // 进入受限时主动断开已建立的实时连接，客户端重连被闸门拒绝。
            await closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(HubConnectionState.Disconnected, connection.State);
            await WaitUntilAsync(() => registry.Count == 0);
            await using (var rejected = site.BuildHubConnection(token))
            {
                await Assert.ThrowsAnyAsync<Exception>(() => rejected.StartAsync());
            }

            await AssertBlockedAsync(admin, "/api/realtime", "GET", "Monitoring");
            await AssertBlockedAsync(admin, "/api/alarms?limit=1", "GET", "Alarms");
            await AssertBlockedAsync(admin, "/api/reports/export", "GET", "Export");
            await AssertBlockedAsync(admin, "/api/tags", "GET", "Maintenance");
            await AssertBlockedAsync(admin, "/api/commands", "POST", "WriteControl");

            // 恢复入口：健康检查（匿名）、授权读取与重新登录都可用。
            using (var anonymous = site.CreateClient())
            {
                var live = await anonymous.GetAsync("/health/live");
                Assert.Equal(HttpStatusCode.OK, live.StatusCode);
            }
            // 恢复入口：重新登录仍可成功，读取授权仍返回 200（带 blocked=true）。
            var blockedAdmin = await site.ReloginAsync();
            using var stillReadable = await blockedAdmin.GetAsync("/api/license");
            await EnsureOk(stillReadable);
            Assert.True((await stillReadable.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("blocked").GetBoolean());

            // 断网续期材料：批量生成申请（校验码自校验、带当前授权摘要），此时不依赖任何受保护能力。
            var requestResponse = await blockedAdmin.PostAsJsonAsync("/api/license/renewal-request",
                new { purpose = "Renewal", note = "隔离站点验收续期" });
            await EnsureOk(requestResponse);
            var web = new JsonSerializerOptions(JsonSerializerDefaults.Web);
            var renewal = await requestResponse.Content.ReadFromJsonAsync<LicenseRenewalRequest>(web);
            Assert.NotNull(renewal);
            Assert.True(renewal!.VerifyChecksum());
            Assert.Equal(LicenseRenewalPurpose.Renewal, renewal.Purpose);
            Assert.Equal(machine, renewal.MachineId);
            Assert.Equal("SC-SITE-01", renewal.LicenseId);
            Assert.Equal("隔离站点验收续期", renewal.Note);
            Assert.Contains(renewal.RequestId, renewal.Text);

            // 厂商侧用续期申请签发的激活码兼容申请里的机器码与授权编号（此处直接使用同机同编号的新码）。
            var renewed = await blockedAdmin.PostAsJsonAsync("/api/license/activate", new { code = code2 });
            await EnsureOk(renewed);
            var active = await renewed.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("Active", active.GetProperty("status").GetString());
            Assert.False(active.GetProperty("blocked").GetBoolean());
            Assert.Equal("SC-SITE-01", active.GetProperty("licenseId").GetString());

            // 事件历史：临期 → 到期 → 续期 → 恢复。
            var historyResponse = await admin.GetAsync("/api/license/history");
            await EnsureOk(historyResponse);
            var events = (await historyResponse.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray()
                .Select(x => x.GetProperty("event").GetString()).ToArray();
            Assert.Contains("expiring-soon", events);
            Assert.Contains("expired", events);
            Assert.Contains("renewed", events);
            Assert.Contains("recovered", events);
            Assert.Equal("recovered", events[^1]);

            // 恢复后复核：会话已随受限断开并已重连；过期未决控制请求在恢复时被作废，不会自动执行。
            var recoveryResponse = await admin.GetAsync("/api/license/recovery");
            await EnsureOk(recoveryResponse);
            var report = await recoveryResponse.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("recovery", report.GetProperty("trigger").GetString());
            Assert.Equal("Active", report.GetProperty("status").GetString());
            Assert.Equal(1, report.GetProperty("expiredControlRequests").GetInt32());
            Assert.Equal(0, report.GetProperty("pendingControlRequests").GetInt32());
            Assert.True(report.GetProperty("realtimeSessionsAborted").GetInt32() >= 1);
            Assert.Contains("本次作废 1 个", report.GetProperty("summary").GetString());

            var runtimeFactory = site.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();
            await using (var runtime = await runtimeFactory.CreateDbContextAsync())
            {
                var pending = await runtime.ControlRequests.AsNoTracking().SingleAsync(x => x.Id == pendingId);
                Assert.Equal(ControlRequestStatus.Expired, pending.Status);
                Assert.Contains(runtime.OperationLogs.AsNoTracking().Select(x => x.Action), action => action == "授权恢复复核");
            }

            // 恢复后能力面重新可用，实时连接可重新建立（新会话经过闸门与权限校验）。
            using (var live = await admin.GetAsync("/api/realtime"))
                Assert.Equal(HttpStatusCode.OK, live.StatusCode);
            using (var alarms = await admin.GetAsync("/api/alarms?limit=1"))
                Assert.Equal(HttpStatusCode.OK, alarms.StatusCode);
            await using (var reconnected = site.BuildHubConnection(token))
            {
                await reconnected.StartAsync();
                Assert.Equal(HubConnectionState.Connected, reconnected.State);
                await WaitUntilAsync(() => registry.Count >= 1);
            }

            // 手动恢复校验（演练/验收入口）：再次复核无遗留，报告被覆盖并写审计。
            var manual = await admin.PostAsync("/api/license/recovery/verify", content: null);
            await EnsureOk(manual);
            var manualJson = await manual.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("manual", manualJson.GetProperty("trigger").GetString());
            Assert.Equal(0, manualJson.GetProperty("expiredControlRequests").GetInt32());
            Assert.Equal(0, manualJson.GetProperty("pendingControlRequests").GetInt32());
            var storedRecovery = await (await admin.GetAsync("/api/license/recovery")).Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("manual", storedRecovery.GetProperty("trigger").GetString());
        }
        finally
        {
            await site.CleanupAsync();
        }
    }

    private string SignCode(string licenseId, string machineId, DateTimeOffset expiresAt) =>
        Sign(licenseId, machineId, expiresAt);

    private static async Task<JsonElement> GetSnapshotAsync(HttpClient client)
    {
        var response = await client.GetAsync("/api/license");
        await EnsureOk(response);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task AssertBlockedAsync(HttpClient client, string path, string method, string capability)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (method == "POST") request.Content = JsonContent.Create(new { });
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("license_blocked", body.GetProperty("code").GetString());
        Assert.Equal(capability, body.GetProperty("capability").GetString());
        Assert.Equal("Denied", body.GetProperty("disposition").GetString());
    }

    private static async Task EnsureOk(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
    }

    private static async Task WaitUntilAsync(Func<bool> predicate, int timeoutMs = 10_000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!predicate())
        {
            if (Environment.TickCount64 > deadline) throw new TimeoutException("等待条件超时");
            await Task.Delay(50);
        }
    }

    private sealed class MutableTimeProvider : TimeProvider
    {
        private long _unixMs;

        public MutableTimeProvider(DateTimeOffset now) => _unixMs = now.ToUnixTimeMilliseconds();

        public override DateTimeOffset GetUtcNow() => DateTimeOffset.FromUnixTimeMilliseconds(Interlocked.Read(ref _unixMs));

        public void Advance(TimeSpan delta) => Interlocked.Add(ref _unixMs, (long)delta.TotalMilliseconds);
    }

    /// <summary>隔离站点：独立数据目录 + 测试公钥 + 可控时钟，模拟断网站点的完整许可生命周期。</summary>
    private sealed class LicenseSite(string publicKeyPem) : IAsyncDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "scada-license-site-" + Guid.NewGuid().ToString("N"));
        private WebApplicationFactory<Program>? _factory;
        private string? _token;
        private bool _disposed;

        public MutableTimeProvider Clock { get; } = new(DateTimeOffset.UtcNow);
        public Microsoft.AspNetCore.TestHost.TestServer Server => _factory!.Server;
        public IServiceProvider Services => _factory!.Services;

        public async Task InitializeAsync()
        {
            Directory.CreateDirectory(_root);
            await TestDatabaseTemplate.CopyToAsync(_root);
            _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
            {
                b.UseEnvironment("Development");
                b.UseSetting("Scada:ConfigDbPath", Path.Combine(_root, "config.db"));
                b.UseSetting("Scada:RuntimeDbPath", Path.Combine(_root, "runtime.db"));
                b.UseSetting("Scada:HistoryRoot", Path.Combine(_root, "history"));
                b.UseSetting("Scada:BackupRoot", Path.Combine(_root, "backups"));
                b.UseSetting("Scada:DiagnosticsRoot", Path.Combine(_root, "diag"));
                b.UseSetting("Scada:ReportsRoot", Path.Combine(_root, "reports"));
                b.UseSetting("Scada:ReportSchedulerEnabled", "false");
                b.UseSetting("Scada:SeedDemoData", "false");
                b.UseSetting("Scada:RequirePasswordChangeOnFirstLogin", "false");
                b.UseSetting("Scada:FullBackupIntervalHours", "0");
                b.UseSetting("Scada:PushIntervalMs", "100");
                b.UseSetting("Jwt:Key", "license-lifecycle-tests-signing-key-0123456789abcdef");
                b.UseSetting("Scada:License:PublicKey", publicKeyPem);
                b.UseSetting("Scada:License:TrialDays", "30");
                b.UseSetting("Scada:License:WarningDays", "15");
                b.UseSetting("Scada:License:RenewalContact", "张工 400-000-0000");
                b.ConfigureTestServices(services =>
                {
                    services.RemoveAll<TimeProvider>();
                    services.AddSingleton<TimeProvider>(Clock);
                });
            });
            _ = _factory.Server;
        }

        public HttpClient CreateClient() => _factory!.CreateClient();

        public async Task<string> TokenAsync()
        {
            if (_token is not null) return _token;
            using var anonymous = CreateClient();
            var response = await anonymous.PostAsJsonAsync("/api/auth/login", new { userName = "admin", password = "admin123" });
            await EnsureOk(response);
            _token = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;
            return _token;
        }

        public async Task<HttpClient> AdminAsync()
        {
            var client = CreateClient();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await TokenAsync());
            return client;
        }

        /// <summary>受限状态下用全新凭据重新登录，验证登录入口（白名单）不被许可闸门拦截。</summary>
        public async Task<HttpClient> ReloginAsync()
        {
            using var anonymous = CreateClient();
            var response = await anonymous.PostAsJsonAsync("/api/auth/login", new { userName = "admin", password = "admin123" });
            await EnsureOk(response);
            _token = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString();
            return await AdminAsync();
        }

        public HubConnection BuildHubConnection(string token) =>
            new HubConnectionBuilder()
                .WithUrl(new Uri(Server.BaseAddress, "/hubs/realtime"), o =>
                {
                    o.AccessTokenProvider = () => Task.FromResult<string?>(token);
                    o.HttpMessageHandlerFactory = _ => Server.CreateHandler();
                    o.Transports = HttpTransportType.LongPolling;
                })
                .Build();

        public async Task<Guid> SeedPendingControlRequestAsync()
        {
            var runtimeFactory = Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();
            await using var runtime = await runtimeFactory.CreateDbContextAsync();
            var pending = new ControlRequest
            {
                Id = Guid.NewGuid(),
                Kind = "command",
                Source = "license-drill",
                RequestedByUserId = 1,
                RequestedBy = "admin",
                RequestedTs = ScadaTime.NowMs() - 600_000,
                ExpiresTs = ScadaTime.NowMs() - 60_000,
                Status = ControlRequestStatus.Pending
            };
            runtime.ControlRequests.Add(pending);
            await runtime.SaveChangesAsync();
            return pending.Id;
        }

        public async Task CleanupAsync()
        {
            if (_factory is not null)
            {
                await _factory.DisposeAsync();
                _factory = null;
            }
            _disposed = true;
            await TestSqlite.TryDeleteDirectoryAsync(_root);
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed) return;
            await CleanupAsync();
        }
    }
}
