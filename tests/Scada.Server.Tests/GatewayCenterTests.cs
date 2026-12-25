using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scada.Collector;
using Scada.Core.Acquisition;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data;
using Scada.Data.Infrastructure;
using Scada.Engine.History;
using Scada.Engine.Realtime;
using Scada.Server.Services;
using Scada.Server.Auth;
using HistoryValue = Scada.Core.Models.HistoryValue;

namespace Scada.Server.Tests;

public partial class GatewayCenterTests
{
    // 行数棘轮：网关中心按会话/收件箱/管理面/命令/工程/死信/设备报警拆分后，任何一块都不能再长回巨型文件。
    [Fact]
    public void ServiceFilesStayWithinTheirResponsibilityBudget()
    {
        var services = Path.Combine(FindRoot(), "src", "Scada.Server", "Services");
        var boundaries = new (string File, int MaxLines)[]
        {
            ("GatewayCenterService.cs", 220),
            ("GatewayCenterService.Catalog.cs", 200),
            ("GatewayCenterService.Impact.cs", 120),
            ("GatewayCenterService.Sessions.cs", 220),
            ("GatewayCenterService.Authorization.cs", 100),
            ("GatewayCenterService.Ingest.cs", 260),
            ("GatewayCenterService.DeadLetterReplay.cs", 240),
            ("GatewayCenterCommands.cs", 340),
            ("GatewayCenterCommands.Status.cs", 180),
            ("GatewayCenterEngineering.cs", 260),
            ("GatewayDeviceAlarms.cs", 220)
        };
        var over = boundaries
            .Select(x => (x.File, x.MaxLines, Lines: File.ReadAllLines(Path.Combine(services, x.File)).Length))
            .Where(x => x.Lines > x.MaxLines)
            .Select(x => $"{x.File}: {x.Lines} > {x.MaxLines}")
            .ToArray();
        Assert.True(over.Length == 0, "网关中心服务重新变大，请按职责拆到对应 partial 或独立组件：\n" + string.Join("\n", over));
    }

    private static string FindRoot([CallerFilePath] string source = "")
    {
        foreach (var start in new[] { Path.GetDirectoryName(source), Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            if (string.IsNullOrEmpty(start)) continue;
            for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
                if (File.Exists(Path.Combine(dir.FullName, "Scada.sln"))) return dir.FullName;
        }
        throw new InvalidOperationException("repo root not found");
    }

    [Fact]
    public async Task GracefulGoodbyeOnlyReleasesTheCurrentAuthenticatedSession()
    {
        await using var rig = await Rig.CreateAsync();
        var invalid = await Assert.ThrowsAsync<GatewayRequestException>(() => rig.Service.GoodbyeAsync(rig.Caller, Guid.NewGuid(), default));
        Assert.Equal(409, invalid.StatusCode);
        var ack = await rig.Service.GoodbyeAsync(rig.Caller, rig.Session.SessionId, default); Assert.Equal(rig.Stream, ack.StreamId);
        var replacement = await rig.Service.HelloAsync(rig.Caller, new(1, Guid.NewGuid(), rig.Stream, "replacement"), default);
        Assert.NotEqual(rig.Session.SessionId, replacement.SessionId);
        await Assert.ThrowsAsync<GatewayRequestException>(() => rig.Service.GoodbyeAsync(rig.Caller, rig.Session.SessionId, default));
        Assert.True((await rig.Service.ListAsync(default)).Single().Connected);
    }

    [Fact]
    public async Task GatewayAuthenticationRequiresTlsUnlessLoopbackIsExplicitlyEnabled()
    {
        await using var rig = await Rig.CreateAsync(); var identity = await rig.Service.CreateAsync("auth-edge", 1, "test", default);
        await using var services = new ServiceCollection().AddLogging().AddSingleton<IDbContextFactory<ConfigDbContext>>(rig.Factory)
            .Configure<GatewaySettings>(_ => { }).AddAuthentication().AddScheme<AuthenticationSchemeOptions, GatewayAuthenticationHandler>(GatewayAuthenticationHandler.SchemeName, _ => { })
            .Services.BuildServiceProvider();
        async Task<bool> Authenticated(string scheme, System.Net.IPAddress? remoteAddress = null)
        {
            await using var scope = services.CreateAsyncScope();
            var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider }; context.Request.Scheme = scheme; context.Connection.RemoteIpAddress = remoteAddress ?? System.Net.IPAddress.Loopback;
            context.Request.Headers.Authorization = $"Gateway {identity.Id}:{identity.Token}";
            return (await context.AuthenticateAsync(GatewayAuthenticationHandler.SchemeName)).Succeeded;
        }
        Assert.False(await Authenticated("http")); Assert.True(await Authenticated("https"));
        services.GetRequiredService<IOptions<GatewaySettings>>().Value.AllowLoopbackHttp = true;
        Assert.True(await Authenticated("http")); Assert.False(await Authenticated("http", System.Net.IPAddress.Parse("198.51.100.1")));
    }

    [Fact]
    public async Task FailedStreamRetainsItsPacketWhileAnotherGatewayContinuesProcessing()
    {
        await using var rig = await Rig.CreateAsync(); await rig.AcceptAsync(rig.Packet(1, 12));
        var identity = await rig.Service.CreateAsync("second-edge", 1, "test", default); var caller = new GatewayCaller(identity.Id, GatewayCenterService.TokenHash(identity.Token));
        int deviceId, tagId;
        await using (var db = rig.Factory.CreateDbContext())
        {
            var device = new Device { Name = "second-remote", GatewayId = identity.Id }; db.Devices.Add(device); await db.SaveChangesAsync(); deviceId = device.Id;
            var tag = new Tag { DeviceId = deviceId, Name = "second-value", ArchiveMode = ArchiveMode.OnChange }; db.Tags.Add(tag); await db.SaveChangesAsync(); tagId = tag.Id;
        }
        await rig.Config.ReloadAsync(); var stream = Guid.NewGuid(); var session = await rig.Service.HelloAsync(caller, new(1, Guid.NewGuid(), stream, "test"), default);
        var configuration = await rig.Service.ConfigurationAsync(caller, session.SessionId, default);
        await rig.Service.HeartbeatAsync(caller, session.SessionId, new(configuration.Revision, 0, 0, null, null), default);
        var packet = new GatewayTelemetry(1, stream, 1, deviceId, configuration.Revision, rig.Clock.Now, [new(tagId, 33, TagQuality.Good, rig.Clock.Now)]);
        var payload = JsonSerializer.Serialize(packet, GatewayProtocol.Json);
        await rig.Service.AcceptAsync(caller, session.SessionId, payload, GatewayCenterService.TokenHash(payload), default);
        var service = rig.MakeService(new FailOneTag(rig.History, rig.TagId));
        await Assert.ThrowsAsync<IOException>(() => service.ProcessOneAsync(default));
        Assert.True(await service.ProcessOneAsync(default)); Assert.Equal(33, rig.Cache.Get(tagId)!.Value);
        await using var verify = rig.Runtime.CreateDbContext(); var pending = await verify.GatewayInbox.SingleAsync();
        Assert.Equal(rig.Caller.Id, pending.GatewayId); Assert.NotNull(pending.ProcessingError); Assert.True(pending.NextAttemptTs > rig.Clock.Now);
    }
    [Fact]
    public async Task LeaseExpiryAndKeyRotationFencePreviouslyAuthorizedCallers()
    {
        await using var rig = await Rig.CreateAsync(audit: true); var original = rig.Session;
        rig.Clock.Now += 31_000;
        var expired = await Assert.ThrowsAsync<GatewayRequestException>(() => rig.Service.HeartbeatAsync(rig.Caller, original.SessionId, new(rig.Revision, 0, 0, null, null), default));
        Assert.Equal(409, expired.StatusCode);
        var fresh = await rig.Service.HelloAsync(rig.Caller, new(1, rig.Instance, rig.Stream, "test"), default); Assert.NotEqual(original.SessionId, fresh.SessionId);

        // 第一阶段：只登记待生效的新密钥并给出宽限期，不清会话、不打断旧密钥上仍在工作的网关，避免目标机尚未切换就失联。
        var issued = await rig.Service.ChangeAsync(rig.Caller.Id, null, null, true, false, 1, "test", default);
        Assert.NotNull(issued); Assert.True(issued!.ExpiresTs > rig.Clock.Now);
        Assert.Equal(rig.Revision, (await rig.Service.ConfigurationAsync(rig.Caller, fresh.SessionId, default)).Revision);
        var pending = (await rig.Service.ListAsync(default)).Single();
        Assert.Equal(GatewayKeyRotationPhases.Pending, pending.KeyRotation!.Phase); Assert.Equal(issued.ExpiresTs, pending.KeyRotation.ExpiresTs);
        var duplicate = await Assert.ThrowsAsync<GatewayRequestException>(() => rig.Service.ChangeAsync(rig.Caller.Id, null, null, true, false, 1, "test", default));
        Assert.Equal(409, duplicate.StatusCode); Assert.Equal("key_rotation_pending", duplicate.Code);

        // 第二阶段：目标机首次用新密钥握手时新密钥转正、旧密钥作废、旧会话结束。
        var rotated = new GatewayCaller(rig.Caller.Id, GatewayCenterService.TokenHash(issued.Token));
        var rotatedSession = await rig.Service.HelloAsync(rotated, new(1, Guid.NewGuid(), Guid.NewGuid(), "test"), default);
        Assert.NotEqual(fresh.SessionId, rotatedSession.SessionId);
        var revoked = await Assert.ThrowsAsync<GatewayRequestException>(() => rig.Service.ConfigurationAsync(rig.Caller, rotatedSession.SessionId, default)); Assert.Equal(401, revoked.StatusCode);
        var oldHello = await Assert.ThrowsAsync<GatewayRequestException>(() => rig.Service.HelloAsync(rig.Caller, new(1, Guid.NewGuid(), Guid.NewGuid(), "test"), default)); Assert.Equal(401, oldHello.StatusCode);
        Assert.Equal(rig.Revision, (await rig.Service.ConfigurationAsync(rotated, rotatedSession.SessionId, default)).Revision);
        var completed = (await rig.Service.ListAsync(default)).Single();
        Assert.Equal(GatewayKeyRotationPhases.Completed, completed.KeyRotation!.Phase); Assert.NotNull(completed.KeyRotation.CompletedTs);
        await using (var db = rig.Factory.CreateDbContext())
        {
            Assert.True(await db.AuditOutbox.AnyAsync(x => x.Payload.Contains("发起网关密钥轮换（第一阶段）")));
            Assert.True(await db.AuditOutbox.AnyAsync(x => x.Payload.Contains("完成网关密钥轮换（第二阶段）")));
        }
    }

    [Fact]
    public async Task HostHealthReportedInHeartbeatIsExposedSeparatelyAndFallsBackWhenSessionEnds()
    {
        await using var rig = await Rig.CreateAsync();
        var reported = new GatewayHostHealth(new(true, "进程运行中"), new(true, null), new(false, "驱动不可用"), new(true, null), new(false, "采集无效，不允许下发"), rig.Clock.Now);
        await rig.Service.HeartbeatAsync(rig.Caller, rig.Session.SessionId, new(rig.Revision, 0, 0, null, null, Health: reported), default);
        Assert.Equal(reported, (await rig.Service.ListAsync(default)).Single().Health);
        // 五态不完整的心跳被拒绝，不会覆盖已上报的五态。
        var malformed = reported with { CommandDispatchAllowed = null! };
        var bad = await Assert.ThrowsAsync<GatewayRequestException>(() => rig.Service.HeartbeatAsync(rig.Caller, rig.Session.SessionId, new(rig.Revision, 0, 0, null, null, Health: malformed), default));
        Assert.Equal(400, bad.StatusCode); Assert.Equal(reported, (await rig.Service.ListAsync(default)).Single().Health);
        // 会话释放后不再沿用上一次进程自报的五态，而是按中心已知信息保守推算，五项仍分别给出。
        await rig.Service.GoodbyeAsync(rig.Caller, rig.Session.SessionId, default);
        var offline = (await rig.Service.ListAsync(default)).Single().Health!;
        Assert.False(offline.ProcessAlive.Ok); Assert.False(offline.ConfigurationUsable.Ok); Assert.False(offline.AcquisitionValid.Ok);
        Assert.False(offline.UploadSmooth.Ok); Assert.False(offline.CommandDispatchAllowed.Ok); Assert.NotNull(offline.ProcessAlive.Detail);
    }

    [Fact]
    public async Task PendingKeyRotationCanBeCancelledOrExpiresWithoutStrandingTheGateway()
    {
        await using var rig = await Rig.CreateAsync(audit: true);
        var absent = await Assert.ThrowsAsync<GatewayRequestException>(() => rig.Service.CancelKeyRotationAsync(rig.Caller.Id, 1, "test", default));
        Assert.Equal(409, absent.StatusCode); Assert.Equal("key_rotation_absent", absent.Code);

        var first = await rig.Service.ChangeAsync(rig.Caller.Id, null, null, true, false, 1, "test", default);
        await rig.Service.CancelKeyRotationAsync(rig.Caller.Id, 1, "test", default);
        Assert.Equal(GatewayKeyRotationPhases.None, (await rig.Service.ListAsync(default)).Single().KeyRotation!.Phase);
        // 取消后旧密钥继续服务、原会话不中断；已丢弃的新密钥不能认证。
        Assert.Equal(rig.Revision, (await rig.Service.ConfigurationAsync(rig.Caller, rig.Session.SessionId, default)).Revision);
        var discarded = new GatewayCaller(rig.Caller.Id, GatewayCenterService.TokenHash(first!.Token));
        Assert.Equal(401, (await Assert.ThrowsAsync<GatewayRequestException>(() => rig.Service.ConfigurationAsync(discarded, rig.Session.SessionId, default))).StatusCode);

        // 宽限期过期：新密钥既不能认证也不能被转正，展示为 expired；旧密钥仍有效，管理员可取消后重新发起。
        var second = await rig.Service.ChangeAsync(rig.Caller.Id, null, null, true, false, 1, "test", default);
        rig.Clock.Now = second!.ExpiresTs + 1;
        await rig.Service.HelloAsync(rig.Caller, new(1, Guid.NewGuid(), Guid.NewGuid(), "test"), default);
        Assert.Equal(GatewayKeyRotationPhases.Expired, (await rig.Service.ListAsync(default)).Single().KeyRotation!.Phase);
        var stale = new GatewayCaller(rig.Caller.Id, GatewayCenterService.TokenHash(second.Token));
        Assert.Equal(401, (await Assert.ThrowsAsync<GatewayRequestException>(() => rig.Service.HelloAsync(stale, new(1, Guid.NewGuid(), Guid.NewGuid(), "test"), default))).StatusCode);
        await rig.Service.CancelKeyRotationAsync(rig.Caller.Id, 1, "test", default);
        Assert.Equal(GatewayKeyRotationPhases.None, (await rig.Service.ListAsync(default)).Single().KeyRotation!.Phase);
        await using var db = rig.Factory.CreateDbContext();
        Assert.True(await db.AuditOutbox.AnyAsync(x => x.Payload.Contains("取消网关密钥轮换")));
    }

    [Fact]
    public async Task AcceptedPacketSurvivesServiceRecreationBeforeConsumerRuns()
    {
        await using var rig = await Rig.CreateAsync(); var packet = rig.Packet(1, 12.5);
        var receipt = await rig.AcceptAsync(packet); Assert.Equal(1, receipt.Sequence); Assert.Null(rig.Cache.Get(rig.TagId));
        await using (var db = rig.Runtime.CreateDbContext()) Assert.Equal(1, (await db.GatewayStreams.SingleAsync()).ReceivedThrough);
        await using (var runtime = rig.Runtime.CreateDbContext()) Assert.Equal(1, await runtime.GatewayInbox.CountAsync());
        var restored = rig.MakeService(rig.History); Assert.True(await restored.ProcessOneAsync(default));
        Assert.Equal(12.5, rig.Cache.Get(rig.TagId)!.Value);
        Assert.Single(await rig.ReadHistoryAsync());
        await rig.AcceptAsync(packet); Assert.False(await restored.ProcessOneAsync(default)); Assert.Single(await rig.ReadHistoryAsync());
    }

    [Fact]
    public async Task GatewayStringHistoryPreservesTextAndSuppressesUnchangedPoints()
    {
        await using var rig = await Rig.CreateAsync(includeText: true);
        rig.Clock.Now += 10; await rig.AcceptAsync(rig.TextPacket(1, "LOT-A")); Assert.True(await rig.Service.ProcessOneAsync(default));
        rig.Clock.Now += 10; await rig.AcceptAsync(rig.TextPacket(2, "LOT-A")); Assert.True(await rig.Service.ProcessOneAsync(default));
        rig.Clock.Now += 10; await rig.AcceptAsync(rig.TextPacket(3, "LOT-B")); Assert.True(await rig.Service.ProcessOneAsync(default));

        var points = await rig.ReadTextHistoryAsync();
        Assert.Equal(["LOT-A", "LOT-B"], points.Select(x => x.Text));
        await using var db = await rig.Runtime.CreateDbContextAsync();
        Assert.Equal("LOT-B", (await db.GatewayArchiveCursors.SingleAsync(x => x.TagId == rig.TextTagId)).Text);
    }

    [Fact]
    public async Task FailureAfterHistoryCommitKeepsInboxAndRetryDoesNotDuplicateHistory()
    {
        await using var rig = await Rig.CreateAsync(); await rig.AcceptAsync(rig.Packet(1, 22));
        var failing = rig.MakeService(new FailAfterWrite(rig.History));
        await Assert.ThrowsAsync<IOException>(() => failing.ProcessOneAsync(default));
        await using (var db = rig.Runtime.CreateDbContext())
        { Assert.Equal(0, await db.GatewayArchiveCursors.CountAsync()); Assert.Equal(0, (await db.GatewayStreams.SingleAsync()).ProcessedThrough); }
        await using (var runtime = rig.Runtime.CreateDbContext()) Assert.Equal(1, await runtime.GatewayInbox.CountAsync());
        Assert.Single(await rig.ReadHistoryAsync()); Assert.Null(rig.Cache.Get(rig.TagId));
        rig.Clock.Now += 1001;
        Assert.True(await rig.Service.ProcessOneAsync(default)); Assert.Single(await rig.ReadHistoryAsync()); Assert.Equal(22, rig.Cache.Get(rig.TagId)!.Value);
    }

    [Fact]
    public async Task BackfillAndOldConfigurationArchiveWithoutPublishingCurrentAlarmInputs()
    {
        await using var rig = await Rig.CreateAsync(); var reader = rig.Bus.Subscribe();
        await rig.AcceptAsync(rig.Packet(1, 10)); Assert.True(await rig.Service.ProcessOneAsync(default)); Assert.True(reader.TryRead(out _));
        await rig.AcceptAsync(rig.Packet(2, 999, rig.Clock.Now - 3600000)); Assert.True(await rig.Service.ProcessOneAsync(default));
        Assert.False(reader.TryRead(out _)); Assert.Equal(10, rig.Cache.Get(rig.TagId)!.Value);
        await using (var db = rig.Factory.CreateDbContext()) { (await db.Tags.SingleAsync()).Scale = 2; await db.SaveChangesAsync(); }
        await rig.Config.ReloadAsync(); rig.Clock.Now += 10;
        await rig.AcceptAsync(rig.Packet(3, 88)); Assert.True(await rig.Service.ProcessOneAsync(default));
        Assert.False(reader.TryRead(out _)); Assert.Equal(10, rig.Cache.Get(rig.TagId)!.Value); Assert.Equal(3, (await rig.ReadHistoryAsync()).Count);
        await using var verify = rig.Factory.CreateDbContext(); Assert.Single(await verify.GatewayConfigurations.ToListAsync());
    }

    [Fact]
    public async Task FullInboxRefusesAcknowledgementAndCanResumeWithoutSkippingASequence()
    {
        await using var rig = await Rig.CreateAsync(1024); long sequence = 1;
        while (true)
        {
            try { await rig.AcceptAsync(rig.Packet(sequence, sequence)); sequence++; }
            catch (GatewayRequestException ex) when (ex.StatusCode == 429) { break; }
        }
        Assert.True(sequence > 1);
        await using (var db = rig.Runtime.CreateDbContext()) Assert.Equal(sequence - 1, (await db.GatewayStreams.SingleAsync()).ReceivedThrough);
        Assert.True(await rig.Service.ProcessOneAsync(default)); Assert.Equal(sequence, (await rig.AcceptAsync(rig.Packet(sequence, sequence))).Sequence);
    }

    [Fact]
    public async Task DeadLettersPageByFailureTimeWithoutRepeatingTheBoundary()
    {
        await using var rig = await Rig.CreateAsync();
        var other = Guid.NewGuid();
        await using (var db = rig.Runtime.CreateDbContext())
        {
            db.GatewayStreams.Add(new GatewayDataStream { GatewayId = rig.Caller.Id, StreamId = other });
            await db.SaveChangesAsync();
        }
        await using (var runtime = rig.Runtime.CreateDbContext())
        {
            for (var i = 1; i <= 3; i++)
                runtime.GatewayInbox.Add(Letter(rig.Caller.Id, rig.Stream, i, i));
            runtime.GatewayInbox.Add(Letter(rig.Caller.Id, other, 2, 2));
            await runtime.SaveChangesAsync();
        }
        var first = await rig.Service.ListDeadLettersAsync(rig.Caller.Id, default, take: 2);
        Assert.True(first.HasMore);
        Assert.Equal(2, first.Items.Count);
        var cursor = first.Items[^1];
        var second = await rig.Service.ListDeadLettersAsync(rig.Caller.Id, default, cursor.FailedTs, cursor.Sequence, cursor.StreamId, 2);
        Assert.NotEmpty(second.Items);
        Assert.DoesNotContain(second.Items, x => x.StreamId == cursor.StreamId && x.Sequence == cursor.Sequence);
        var seen = first.Items.Concat(second.Items).Select(x => (x.StreamId, x.Sequence)).ToList();
        Assert.Equal(seen.Count, seen.Distinct().Count());
        Assert.Contains(seen, x => x.Sequence == 1);
    }

    private static GatewayInboxBatch Letter(int gatewayId, Guid streamId, long sequence, long failedTs) => new()
    {
        GatewayId = gatewayId, StreamId = streamId, Sequence = sequence, SessionId = Guid.NewGuid(), DeviceId = 1,
        Revision = "r", PayloadJson = "{}", PayloadHash = "ab", PayloadBytes = 2, ReceivedTs = failedTs, NextAttemptTs = failedTs,
        Attempts = 1, DeadLetteredTs = failedTs, ProcessingError = "e"
    };

    [Fact]
    public async Task PoisonBatchIsDeadLetteredAndLaterSequencesContinue()
    {
        await using var rig = await Rig.CreateAsync(maxAttempts: 2, retryBaseMs: 10, retryMaxMs: 10);
        await rig.AcceptAsync(rig.Packet(1, 11));
        var poisoned = rig.MakeService(new PoisonHistory());
        await Assert.ThrowsAsync<InvalidDataException>(() => poisoned.ProcessOneAsync(default));
        await using (var runtime = rig.Runtime.CreateDbContext())
        {
            var pending = await runtime.GatewayInbox.SingleAsync();
            Assert.Equal(1, pending.Attempts); Assert.Null(pending.DeadLetteredTs); Assert.True(pending.NextAttemptTs > rig.Clock.Now);
        }
        rig.Clock.Now += 20;
        Assert.True(await poisoned.ProcessOneAsync(default));
        await using (var runtime = rig.Runtime.CreateDbContext())
        {
            var dead = await runtime.GatewayInbox.SingleAsync();
            Assert.Equal(2, dead.Attempts); Assert.NotNull(dead.DeadLetteredTs);
        }
        await using (var db = rig.Runtime.CreateDbContext())
            Assert.Equal(1, (await db.GatewayStreams.SingleAsync()).ProcessedThrough);
        await rig.AcceptAsync(rig.Packet(2, 22));
        Assert.True(await rig.Service.ProcessOneAsync(default));
        Assert.Equal(22, rig.Cache.Get(rig.TagId)!.Value);
        await using (var verify = rig.Runtime.CreateDbContext())
        {
            Assert.Equal(2, (await verify.GatewayStreams.SingleAsync()).ProcessedThrough);
            Assert.True(await verify.OperationLogs.AnyAsync(x => x.Action.Contains("转死信")));
        }
        await using (var runtime = rig.Runtime.CreateDbContext())
            Assert.Single(await runtime.GatewayInbox.Where(x => x.DeadLetteredTs != null).ToListAsync());
    }

    [Fact]
    public async Task TransientHistoryFailureIsRetriedBeyondThresholdWithoutDeadLetter()
    {
        await using var rig = await Rig.CreateAsync(maxAttempts: 2, retryBaseMs: 10, retryMaxMs: 10);
        await rig.AcceptAsync(rig.Packet(1, 33));
        var failing = rig.MakeService(new FailOneTag(rig.History, rig.TagId));
        for (var i = 0; i < 3; i++)
        {
            await Assert.ThrowsAsync<IOException>(() => failing.ProcessOneAsync(default));
            rig.Clock.Now += 20;
        }
        await using (var runtime = rig.Runtime.CreateDbContext())
        {
            var pending = await runtime.GatewayInbox.SingleAsync();
            Assert.Equal(3, pending.Attempts); Assert.Null(pending.DeadLetteredTs);
        }
        await using (var db = rig.Runtime.CreateDbContext())
            Assert.Equal(0, (await db.GatewayStreams.SingleAsync()).ProcessedThrough);
        Assert.True(await rig.Service.ProcessOneAsync(default));
        Assert.Equal(33, rig.Cache.Get(rig.TagId)!.Value);
    }

    [Fact]
    public async Task MissingConfigurationSnapshotDeadLettersAfterThresholdWhileOtherGatewaysContinue()
    {
        await using var rig = await Rig.CreateAsync(maxAttempts: 2, retryBaseMs: 10, retryMaxMs: 10);
        await rig.AcceptAsync(rig.Packet(1, 11));
        await using (var runtime = rig.Runtime.CreateDbContext())
        {
            var pending = await runtime.GatewayInbox.SingleAsync();
            pending.Revision = new string('F', 64);
            await runtime.SaveChangesAsync();
        }

        // 配置快照缺失发生在认领之后：第一次失败也必须落库并退避，而不是让同一批无限重选。
        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Service.ProcessOneAsync(default));
        await using (var runtime = rig.Runtime.CreateDbContext())
        {
            var pending = await runtime.GatewayInbox.SingleAsync();
            Assert.Equal(1, pending.Attempts); Assert.Null(pending.DeadLetteredTs); Assert.True(pending.NextAttemptTs > rig.Clock.Now);
        }

        // 另一个网关的批次不受这个坏批影响。
        var identity = await rig.Service.CreateAsync("second-edge", 1, "test", default);
        var caller = new GatewayCaller(identity.Id, GatewayCenterService.TokenHash(identity.Token));
        int deviceId, tagId;
        await using (var db = rig.Factory.CreateDbContext())
        {
            var device = new Device { Name = "second-remote", GatewayId = identity.Id }; db.Devices.Add(device); await db.SaveChangesAsync(); deviceId = device.Id;
            var tag = new Tag { DeviceId = deviceId, Name = "second-value", ArchiveMode = ArchiveMode.OnChange }; db.Tags.Add(tag); await db.SaveChangesAsync(); tagId = tag.Id;
        }
        await rig.Config.ReloadAsync();
        var stream = Guid.NewGuid(); var session = await rig.Service.HelloAsync(caller, new(1, Guid.NewGuid(), stream, "test"), default);
        var configuration = await rig.Service.ConfigurationAsync(caller, session.SessionId, default);
        await rig.Service.HeartbeatAsync(caller, session.SessionId, new(configuration.Revision, 0, 0, null, null), default);
        var other = new GatewayTelemetry(1, stream, 1, deviceId, configuration.Revision, rig.Clock.Now, [new(tagId, 33, TagQuality.Good, rig.Clock.Now)]);
        var payload = JsonSerializer.Serialize(other, GatewayProtocol.Json);
        await rig.Service.AcceptAsync(caller, session.SessionId, payload, GatewayCenterService.TokenHash(payload), default);
        Assert.True(await rig.Service.ProcessOneAsync(default));
        Assert.Equal(33, rig.Cache.Get(tagId)!.Value);

        rig.Clock.Now += 20;
        Assert.True(await rig.Service.ProcessOneAsync(default));
        await using (var runtime = rig.Runtime.CreateDbContext())
        {
            var dead = await runtime.GatewayInbox.SingleAsync();
            Assert.Equal(2, dead.Attempts); Assert.NotNull(dead.DeadLetteredTs);
            Assert.Contains("已转死信", dead.ProcessingError!);
            Assert.True(await runtime.OperationLogs.AnyAsync(x => x.Action.Contains("转死信")));
        }
        await using (var db = rig.Runtime.CreateDbContext()) Assert.Equal(1, (await db.GatewayStreams.SingleAsync(x => x.StreamId == rig.Stream)).ProcessedThrough);

        // 同一数据流的后续批次有明确结果。
        await rig.AcceptAsync(rig.Packet(2, 22));
        Assert.True(await rig.Service.ProcessOneAsync(default));
        Assert.Equal(22, rig.Cache.Get(rig.TagId)!.Value);
        await using var verify = rig.Runtime.CreateDbContext();
        Assert.Equal(2, (await verify.GatewayStreams.SingleAsync(x => x.StreamId == rig.Stream)).ProcessedThrough);
    }

    [Fact]
    public async Task UnparseableInboxPayloadIsDeadLetteredWithPayloadAndAuditRetained()
    {
        await using var rig = await Rig.CreateAsync(maxAttempts: 2, retryBaseMs: 10, retryMaxMs: 10);
        const string payload = "{not-valid-json";
        await using (var runtime = rig.Runtime.CreateDbContext())
        {
            var stream = await runtime.GatewayStreams.SingleAsync(x => x.StreamId == rig.Stream);
            stream.ReceivedThrough = 1;
            runtime.GatewayInbox.Add(new GatewayInboxBatch
            {
                GatewayId = rig.Caller.Id, StreamId = rig.Stream, Sequence = 1, SessionId = rig.Session.SessionId,
                DeviceId = rig.DeviceId, Revision = rig.Revision, PayloadJson = payload,
                PayloadHash = GatewayCenterService.TokenHash(payload), PayloadBytes = Encoding.UTF8.GetByteCount(payload),
                ReceivedTs = rig.Clock.Now
            });
            await runtime.SaveChangesAsync();
        }

        await Assert.ThrowsAsync<JsonException>(() => rig.Service.ProcessOneAsync(default));
        await using (var runtime = rig.Runtime.CreateDbContext())
        {
            var pending = await runtime.GatewayInbox.SingleAsync();
            Assert.Equal(1, pending.Attempts); Assert.Null(pending.DeadLetteredTs); Assert.True(pending.NextAttemptTs > rig.Clock.Now);
        }
        rig.Clock.Now += 20;
        Assert.True(await rig.Service.ProcessOneAsync(default));
        await using (var runtime = rig.Runtime.CreateDbContext())
        {
            var dead = await runtime.GatewayInbox.SingleAsync();
            Assert.Equal(2, dead.Attempts); Assert.NotNull(dead.DeadLetteredTs);
            Assert.Equal(payload, dead.PayloadJson); Assert.Equal(GatewayCenterService.TokenHash(payload), dead.PayloadHash);
            Assert.Contains("已转死信", dead.ProcessingError!);
            Assert.True(await runtime.OperationLogs.AnyAsync(x => x.Action.Contains("转死信")));
        }
        await rig.AcceptAsync(rig.Packet(2, 22));
        Assert.True(await rig.Service.ProcessOneAsync(default));
        Assert.Equal(22, rig.Cache.Get(rig.TagId)!.Value);
        await using var verify = rig.Runtime.CreateDbContext();
        Assert.Equal(2, (await verify.GatewayStreams.SingleAsync(x => x.StreamId == rig.Stream)).ProcessedThrough);
    }

    [Fact]
    public async Task TransientHistoryBusyRetriesBeyondThresholdAndResumesAfterRecovery()
    {
        await using var rig = await Rig.CreateAsync(maxAttempts: 2, retryBaseMs: 10, retryMaxMs: 10);
        await rig.AcceptAsync(rig.Packet(1, 33));
        var busy = rig.MakeService(new BusyHistory(rig.History, 3));
        for (var i = 0; i < 3; i++)
        {
            await Assert.ThrowsAsync<SqliteException>(() => busy.ProcessOneAsync(default));
            rig.Clock.Now += 20;
        }
        await using (var runtime = rig.Runtime.CreateDbContext())
        {
            var pending = await runtime.GatewayInbox.SingleAsync();
            Assert.Equal(3, pending.Attempts); Assert.Null(pending.DeadLetteredTs);
        }
        await using (var db = rig.Runtime.CreateDbContext())
            Assert.Equal(0, (await db.GatewayStreams.SingleAsync(x => x.StreamId == rig.Stream)).ProcessedThrough);

        Assert.True(await busy.ProcessOneAsync(default));
        Assert.Equal(33, rig.Cache.Get(rig.TagId)!.Value);
        Assert.Single(await rig.ReadHistoryAsync());
        await using var verify = rig.Runtime.CreateDbContext();
        Assert.Equal(1, (await verify.GatewayStreams.SingleAsync(x => x.StreamId == rig.Stream)).ProcessedThrough);
        Assert.False(await verify.GatewayInbox.AnyAsync());
    }

    [Fact]
    public async Task DeadLetterReplayOnlyWritesMissingHistoryAndIsIdempotent()
    {
        await using var rig = await Rig.CreateAsync(maxAttempts: 2, retryBaseMs: 10, retryMaxMs: 10, includeText: true);
        var ts = rig.Clock.Now;
        await rig.AcceptAsync(rig.Packet(1, 10, ts));
        Assert.True(await rig.Service.ProcessOneAsync(default));
        Assert.Single(await rig.ReadHistoryAsync());

        // 第 2 批：浮点测点时标与已归档点相同（应跳过），文本测点尚未写入（应补齐）。
        rig.Clock.Now += 10;
        var mixed = new GatewayTelemetry(1, rig.Stream, 2, rig.DeviceId, rig.Revision, rig.Clock.Now,
            [new(rig.TagId, 99, TagQuality.Good, ts), new(rig.TextTagId, 0, TagQuality.Good, ts, Text: "LOT-A")]);
        await rig.AcceptAsync(mixed);
        var poisoned = rig.MakeService(new PoisonHistory());
        await Assert.ThrowsAsync<InvalidDataException>(() => poisoned.ProcessOneAsync(default));
        rig.Clock.Now += 20;
        Assert.True(await poisoned.ProcessOneAsync(default));

        var preview = await rig.Service.PreviewDeadLetterAsync(rig.Caller.Id, rig.Stream, 2, default);
        Assert.True(preview.CanReplay); Assert.False(preview.AlreadyReplayed);
        Assert.Equal(1, preview.WriteCount); Assert.Equal(1, preview.SkipCount);

        var replay = await rig.Service.ReplayDeadLetterAsync(rig.Caller.Id, rig.Stream, 2, 1, "tester", default);
        Assert.True(replay.AlreadyReplayed); Assert.Equal(1, replay.WriteCount); Assert.Equal(1, replay.SkipCount);
        var points = await rig.ReadHistoryAsync();
        Assert.Single(points); Assert.Equal(10, points[0].Value);      // 已归档点不被重放覆盖
        Assert.Equal(["LOT-A"], (await rig.ReadTextHistoryAsync()).Select(x => x.Text));
        await using (var runtime = rig.Runtime.CreateDbContext())
        {
            var dead = await runtime.GatewayInbox.SingleAsync(x => x.Sequence == 2);
            Assert.StartsWith(GatewayCenterService.ReplayedPrefix, dead.ProcessingError!);
            Assert.True(await runtime.OperationLogs.AnyAsync(x => x.Action.Contains("回放")));
        }

        var again = await rig.Service.ReplayDeadLetterAsync(rig.Caller.Id, rig.Stream, 2, 1, "tester", default);
        Assert.True(again.AlreadyReplayed); Assert.Equal(0, again.WriteCount); Assert.Equal(0, again.SkipCount);
        Assert.Single(await rig.ReadHistoryAsync());
        Assert.Single(await rig.ReadTextHistoryAsync());
    }

    private sealed class BusyHistory(IGatewayHistoryWriter history, int failures) : IGatewayHistoryWriter
    {
        private int _remaining = failures;
        public Task WriteGatewayHistoryAsync(IReadOnlyCollection<HistoryValue> values, CancellationToken ct)
            => _remaining-- > 0
                ? Task.FromException(new SqliteException("database is locked", 5))
                : history.WriteGatewayHistoryAsync(values, ct);
    }

    private sealed class PoisonHistory : IGatewayHistoryWriter
    {
        public Task WriteGatewayHistoryAsync(IReadOnlyCollection<HistoryValue> values, CancellationToken ct)
            => Task.FromException(new InvalidDataException("simulated poison packet"));
    }

    [Fact]
    public async Task SwitchingAcquisitionLocationWritesOneAuditRow()
    {
        await using var rig = await Rig.CreateAsync(audit: true);
        int idleId;
        await using (var db = rig.Factory.CreateDbContext())
        {
            // 一台从未分配过网关、已停用的设备：不触发「原网关尚未确认停用」的前置检查。
            var idle = new Device { Name = "idle", Enabled = false, DisabledSinceTs = rig.Clock.Now };
            db.Devices.Add(idle);
            await db.SaveChangesAsync();
            idleId = idle.Id;
        }

        await rig.Service.AssignAsync(idleId, rig.Caller.Id, 1, "tester", default);

        await using var verify = rig.Factory.CreateDbContext();
        // 切换本身只留业务化那一行；Device 的自动审计被抑制，不会再来一条「修改设备」。
        Assert.Equal(1, await verify.AuditOutbox.CountAsync(x => x.Payload.Contains("切换设备采集位置")));
        Assert.Equal(0, await verify.AuditOutbox.CountAsync(x => x.Payload.Contains("修改设备")));
        Assert.Equal(rig.Caller.Id, (await verify.Devices.AsNoTracking().SingleAsync(x => x.Id == idleId)).GatewayId);
    }

    [Fact]
    public async Task ManagementPlaneAuditCommitsWithTheConfigurationChange()
    {
        await using var rig = await Rig.CreateAsync();
        await using (var db = rig.Factory.CreateDbContext())
            Assert.Equal(1, await db.AuditOutbox.CountAsync(x => x.Payload.Contains("创建采集网关")));

        await rig.Service.ChangeAsync(rig.Caller.Id, "edge-renamed", null, rotateKey: false, release: false, 1, "test", default);

        // 审计和网关改名同一个配置事务：提交后审计就在发件箱里，不需要再写运行库。
        await using (var db = rig.Factory.CreateDbContext())
            Assert.Equal(1, await db.AuditOutbox.CountAsync(x => x.Payload.Contains("修改采集网关") && x.Payload.Contains("edge-renamed")));
        // 运行库被锁时，原先“提交后补写审计”会让接口报错但网关已经改好；现在管理面不再碰运行库。
        await using (var runtime = rig.Runtime.CreateDbContext())
            Assert.False(await runtime.OperationLogs.AnyAsync(x => x.Action.Contains("采集网关")));
    }

    [Fact]
    public async Task DiscardingDeadLetterAuditsInTheSameRuntimeTransaction()
    {
        await using var rig = await Rig.CreateAsync(maxAttempts: 2, retryBaseMs: 10, retryMaxMs: 10);
        await rig.AcceptAsync(rig.Packet(1, 11));
        var poisoned = rig.MakeService(new PoisonHistory());
        await Assert.ThrowsAsync<InvalidDataException>(() => poisoned.ProcessOneAsync(default));
        rig.Clock.Now += 20;
        Assert.True(await poisoned.ProcessOneAsync(default));

        Guid stream; long sequence;
        await using (var runtime = rig.Runtime.CreateDbContext())
        {
            var dead = await runtime.GatewayInbox.SingleAsync(x => x.DeadLetteredTs != null);
            stream = dead.StreamId; sequence = dead.Sequence;
        }
        await rig.Service.DiscardDeadLetterAsync(rig.Caller.Id, stream, sequence, 1, "tester", default);

        await using (var runtime = rig.Runtime.CreateDbContext())
        {
            Assert.Empty(await runtime.GatewayInbox.Where(x => x.DeadLetteredTs != null).ToListAsync());
            // 删除与审计都在运行库，同一个事务落库：不会再出现“死信已删、审计没写”。
            Assert.True(await runtime.OperationLogs.AnyAsync(x => x.Action.Contains("死信") && x.UserName == "tester"));
        }
        // 死信删除不需要配置库写事务，配置库被锁也不影响这个操作。
        await using (var db = rig.Factory.CreateDbContext())
            Assert.False(await db.AuditOutbox.AnyAsync(x => x.Payload.Contains("死信")));
    }

    private sealed class PromotedRole : INodeRole
    {
        private readonly HashSet<Guid> _used = [];
        public bool IsActive => true;
        public long Generation => 1;
        public bool ConsumeFailoverGap(int gatewayId, Guid streamId) => _used.Add(streamId);
    }

    [Fact]
    public async Task SequenceGapIsAcceptedOnceAfterFailoverAndAudited()
    {
        await using var rig = await Rig.CreateAsync();
        Assert.Equal(1, (await rig.AcceptAsync(rig.Packet(1, 1))).Sequence);
        var gap = await Assert.ThrowsAsync<GatewayRequestException>(() => rig.AcceptAsync(rig.Packet(4, 4)));
        Assert.Equal(409, gap.StatusCode);
        // 主备切换后的新主机：复制到的接收序号落后于网关已确认的序号，第一次跳跃放行并记审计，之后恢复严格顺序。
        using var promoted = rig.MakeService(rig.History, new PromotedRole());
        var payload = JsonSerializer.Serialize(rig.Packet(4, 4), GatewayProtocol.Json);
        Assert.Equal(4, (await promoted.AcceptAsync(rig.Caller, rig.Session.SessionId, payload, GatewayCenterService.TokenHash(payload), default)).Sequence);
        await using (var db = rig.Runtime.CreateDbContext())
        {
            Assert.Equal(4, (await db.GatewayStreams.SingleAsync()).ReceivedThrough);
            Assert.True(await db.OperationLogs.AnyAsync(x => x.Action.Contains("数据序号接续：2～3")));
        }
        var again = JsonSerializer.Serialize(rig.Packet(7, 7), GatewayProtocol.Json);
        Assert.Equal(409, (await Assert.ThrowsAsync<GatewayRequestException>(() => promoted.AcceptAsync(rig.Caller, rig.Session.SessionId, again, GatewayCenterService.TokenHash(again), default))).StatusCode);
    }

    private sealed class FailAfterWrite(IGatewayHistoryWriter history) : IGatewayHistoryWriter
    {
        public async Task WriteGatewayHistoryAsync(IReadOnlyCollection<HistoryValue> values, CancellationToken ct)
        { await history.WriteGatewayHistoryAsync(values, ct); throw new IOException("simulated crash after history commit"); }
    }
    private sealed class FailOneTag(IGatewayHistoryWriter history, int tagId) : IGatewayHistoryWriter
    {
        public Task WriteGatewayHistoryAsync(IReadOnlyCollection<HistoryValue> values, CancellationToken ct)
        { if (values.Any(x => x.TagId == tagId)) throw new IOException("simulated isolated history failure"); return history.WriteGatewayHistoryAsync(values, ct); }
    }
    private sealed class Clock : TimeProvider
    { public long Now = ScadaTime.NowMs(); public override DateTimeOffset GetUtcNow() => DateTimeOffset.FromUnixTimeMilliseconds(Now); }
    private sealed class Rig : IAsyncDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "scada-center-test-" + Guid.NewGuid().ToString("N"));
        public Factory Factory { get; private set; } = null!; public IDbContextFactory<RuntimeDbContext> Runtime { get; private set; } = null!;
        public string ConfigPath { get; private set; } = "";
        public ConfigSnapshot Config { get; private set; } = null!;
        public RealtimeCache Cache { get; } = new(); public RealtimeBus Bus { get; } = new(); public Clock Clock { get; } = new();
        public HistoryStore History { get; private set; } = null!; public GatewayCenterService Service { get; private set; } = null!;
        public GatewayCertificateReportRegistry CertReports { get; private set; } = null!;
        public GatewayReleaseStore Releases { get; private set; } = null!;
        public GatewayCaller Caller { get; private set; } = null!; public GatewaySession Session { get; private set; } = null!;
        public string Token { get; private set; } = "";
        public Guid Instance { get; } = Guid.NewGuid(); public Guid Stream { get; } = Guid.NewGuid(); public string Revision { get; private set; } = "";
        public int DeviceId, TagId; public int TextTagId; private CollectorEngine _local = null!; private IDeviceCredentials _credentials = null!; private GatewaySettings _settings = null!;
        public GatewaySettings Settings => _settings;
        public void UseSession(GatewaySession session) => Session = session;
        public int OperatorId;
        public readonly AlarmNotifications Notifications = new();
        public async Task EnableCommandsAsync()
        {
            await using (var db = Factory.CreateDbContext())
            {
                var tag = await db.Tags.SingleAsync(x => x.Id == TagId); tag.Writable = true;
                var user = new User { UserName = "operator", Role = UserRole.Operator, PasswordHash = "test-only" }; db.Users.Add(user); await db.SaveChangesAsync(); OperatorId = user.Id;
            }
            await Config.ReloadAsync(); Revision = (await Service.ConfigurationAsync(Caller, Session.SessionId, default)).Revision;
            await Service.HeartbeatAsync(Caller, Session.SessionId, new(Revision, 0, 0, null, null, [new(DeviceId, "remote", true, null, Clock.Now, 1, 1, 0, 0)]), default);
        }
        public static async Task<Rig> CreateAsync(long maxInboxBytes = 1024 * 1024, int maxAttempts = 10, int retryBaseMs = 1000, int retryMaxMs = 60000, bool includeText = false, IDeviceAcquisitionPaths? paths = null, Func<Rig, Task>? configure = null, IOptions<ScadaSettings>? scadaSettings = null, bool audit = false)
        {
            var rig = new Rig(); Directory.CreateDirectory(rig._root);
            var configPath = Path.Combine(rig._root, "config.db");
            rig.ConfigPath = configPath;
            rig.Factory = new Factory(configPath, audit);
            rig.Runtime = TestRuntime.Factory(Path.Combine(Path.GetDirectoryName(configPath)!, "runtime.db"));
            await using (var db = rig.Factory.CreateDbContext()) await db.Database.MigrateAsync();
            rig.Config = new ConfigSnapshot(rig.Factory); await rig.Config.ReloadAsync();
            rig._settings = new GatewaySettings
            {
                MaxInboxPendingBytes = maxInboxBytes, MaxInboxAttempts = maxAttempts,
                InboxRetryBaseMs = retryBaseMs, InboxRetryMaxMs = retryMaxMs
            };
            rig.History = new HistoryStore(new HistoryFactory(rig._root));
            rig._credentials = new DeviceCredentials(new EphemeralDataProtectionProvider());
            rig._local = new CollectorEngine(rig.Config, new NoDriver(), new ReadPlanBuilder(), rig.Cache, rig.Bus, new Sink(), Options.Create(new ScadaSettings()), NullLogger<CollectorEngine>.Instance);
            rig.CertReports = new GatewayCertificateReportRegistry();
            rig.Releases = new GatewayReleaseStore(Path.Combine(rig._root, "releases"), TimeSpan.FromHours(1), maxPackageBytes: 4 * 1024 * 1024, clock: rig.Clock);
            rig.Service = rig.MakeService(rig.History, paths: paths, scadaSettings: scadaSettings);
            var identity = await rig.Service.CreateAsync("edge", 1, "test", default); rig.Token = identity.Token; rig.Caller = new(identity.Id, GatewayCenterService.TokenHash(identity.Token));
            await using (var db = rig.Factory.CreateDbContext())
            {
                var device = new Device { Name = "remote", GatewayId = identity.Id, Enabled = true }; db.Devices.Add(device); await db.SaveChangesAsync(); rig.DeviceId = device.Id;
                var tag = new Tag { DeviceId = device.Id, Name = "value", DataType = TagDataType.Float, ArchiveMode = ArchiveMode.Periodic, Deadband = .1 }; db.Tags.Add(tag); await db.SaveChangesAsync(); rig.TagId = tag.Id;
                if (includeText)
                {
                    var textTag = new Tag { DeviceId = device.Id, Name = "text", DataType = TagDataType.String, TextLength = 32, ArchiveMode = ArchiveMode.OnChange };
                    db.Tags.Add(textTag); await db.SaveChangesAsync(); rig.TextTagId = textTag.Id;
                }
            }
            if (configure is not null) await configure(rig);
            await rig.Config.ReloadAsync(); rig.Session = await rig.Service.HelloAsync(rig.Caller, new(1, rig.Instance, rig.Stream, "test"), default);
            var configuration = await rig.Service.ConfigurationAsync(rig.Caller, rig.Session.SessionId, default); rig.Revision = configuration.Revision;
            await rig.Service.HeartbeatAsync(rig.Caller, rig.Session.SessionId, new(rig.Revision, 0, 0, null, null), default); return rig;
        }
        public GatewayCenterService MakeService(IGatewayHistoryWriter history, INodeRole? role = null, IDeviceAcquisitionPaths? paths = null, IOptions<ScadaSettings>? scadaSettings = null,
            GatewayCertificateReportRegistry? certReports = null, GatewayReleaseStore? releases = null) =>
            new(Factory, Runtime, _credentials, Config, Cache, Bus, history, _local, Options.Create(_settings), NullLogger<GatewayCenterService>.Instance, Clock, Notifications,
                role, paths, scadaSettings, mtlsTrust: null, certificateReports: certReports ?? CertReports, releases: releases ?? Releases);
        public GatewayTelemetry Packet(long sequence, double value, long? timestamp = null) => new(1, Stream, sequence, DeviceId, Revision, Clock.Now, [new(TagId, value, TagQuality.Good, timestamp ?? Clock.Now)]);
        public GatewayTelemetry TextPacket(long sequence, string text, long? timestamp = null) => new(1, Stream, sequence, DeviceId, Revision, Clock.Now, [new(TextTagId, 0, TagQuality.Good, timestamp ?? Clock.Now, Text: text)]);
        public Task<GatewayAcknowledgement> AcceptAsync(GatewayTelemetry packet)
        { var payload = JsonSerializer.Serialize(packet, GatewayProtocol.Json); return Service.AcceptAsync(Caller, Session.SessionId, payload, GatewayCenterService.TokenHash(payload), default); }
        public async Task<IReadOnlyList<HistoryPoint>> ReadHistoryAsync() => (await History.QueryRawAsync([TagId], Clock.Now - 7200000, Clock.Now + 10000, default)).SelectMany(x => x.Points).ToList();
        public async Task<IReadOnlyList<HistoryPoint>> ReadTextHistoryAsync() => (await History.QueryRawAsync([TextTagId], Clock.Now - 7200000, Clock.Now + 10000, default)).SelectMany(x => x.Points).ToList();
        public async ValueTask DisposeAsync()
        {
            Service.Dispose(); _local.Dispose(); Bus.Dispose();
            // 连接池会持有 config.db / runtime.db 的句柄：不清池，Windows 上删临时目录直接报"文件被占用"。
            // 而且关闭是异步的（并行跑时更慢），所以用带等待窗口的版本，删不掉再交给进程退出兜底。
            var path = Path.GetFullPath(_root); var parent = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar);
            if (string.Equals(Path.GetDirectoryName(path), parent, StringComparison.OrdinalIgnoreCase) && Path.GetFileName(path).StartsWith("scada-center-test-"))
                await TestSqlite.TryDeleteDirectoryAsync(path);
        }
    }
    private sealed class AlarmNotifications : IAlarmNotifier
    {
        public readonly System.Collections.Concurrent.ConcurrentQueue<(int Id, string Action)> Events = new();
        public bool Fail;
        public Task PublishAlarmAsync(AlarmEvent alarm, string action, CancellationToken ct = default)
        { Events.Enqueue((alarm.Id, action)); return Fail ? Task.FromException(new IOException("notification unavailable")) : Task.CompletedTask; }
    }
    private sealed class Factory(string path, bool audit = false) : IDbContextFactory<ConfigDbContext>
    {
        // 拦截器只用 GetService 取发件箱投递器与日志工厂；测试里两者都不需要，空容器即可。
        private static readonly IServiceProvider NoServices = new ServiceCollection().BuildServiceProvider();
        public ConfigDbContext CreateDbContext()
        {
            var builder = new DbContextOptionsBuilder<ConfigDbContext>().UseSqlite($"Data Source={path};Pooling=False");
            if (audit) builder.AddInterceptors(new Scada.Data.Auditing.AuditInterceptor(NoServices));
            return new ConfigDbContext(builder.Options);
        }
        public Task<ConfigDbContext> CreateDbContextAsync(CancellationToken ct = default) => Task.FromResult(CreateDbContext());
    }
    private sealed class HistoryFactory(string root) : IHistoryDbFactory
    {
        public string HistoryRoot => root;
        public ScadaSettings Settings { get; } = new() { HistoryRoot = root };
        public string GetRawPath(int year, int month) => Path.Combine(root, $"raw_{year}{month:00}.db");
        public string GetAggregatePath(int year) => Path.Combine(root, $"agg_{year}.db");
        public HistoryDbContext CreateRaw(int year, int month) => Create(GetRawPath(year, month));
        public HistoryDbContext CreateAggregate(int year) => Create(GetAggregatePath(year));
        // 接口新增的异步重载：这个 fake 是同步建库，异步版本直接委托即可。
        public Task<HistoryDbContext> CreateRawAsync(int year, int month, CancellationToken cancellationToken = default)
            => Task.FromResult(CreateRaw(year, month));
        public Task<HistoryDbContext> CreateAggregateAsync(int year, CancellationToken cancellationToken = default)
            => Task.FromResult(CreateAggregate(year));
        private HistoryDbContext Create(string path) { var db = new HistoryDbContext(new DbContextOptionsBuilder<HistoryDbContext>().UseSqlite($"Data Source={path};Pooling=False").Options); EnsureCreated(db); return db; }
        public void EnsureCreated(HistoryDbContext db) => db.Database.Migrate();
    }
    private sealed class NoDriver : IDeviceDriverFactory { public IDeviceDriver Create(Device device) => throw new InvalidOperationException("remote devices must never run locally"); }
    private sealed class Sink : IAlarmSink
    {
        public Task<int> RaiseDeviceOfflineAsync(Device device, string? message, long ts, CancellationToken ct = default) => Task.FromResult(1);
        public Task RecoverDeviceOfflineAsync(int id, long ts, CancellationToken ct = default) => Task.CompletedTask;
    }
}
