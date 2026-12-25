using System.Collections.Concurrent;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Connections.Features;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Core.Security;
using Scada.Data;
using Scada.Engine.Realtime;
using Scada.Server.Auth;
using Scada.Server.Hubs;
using Scada.Server.Services;

namespace Scada.Server.Tests;

/// <summary>
/// P1-8 SignalR 断线恢复与数据连续性验收：事件序号/质量/时间戳/订阅版本、重连补发与最后确认序号、
/// 重复订阅幂等、订阅上限、客户端速率限制、慢客户端背压、无权限订阅清理、空闲订阅回收与心跳状态。
/// </summary>
public sealed class RealtimeContinuityTests
{
    private static readonly long T0 = 1_760_000_000_000;

    [Fact]
    public async Task PushEventsCarrySequenceQualityTimestampsAndSubscriptionVersionWithoutDuplicateOnResubscribe()
    {
        var settings = new ScadaSettings { PushIntervalMs = 50, RealtimeHeartbeatMs = 5_000, RealtimeEventBufferCapacity = 32 };
        var options = Options.Create(settings);
        var continuity = new RealtimeContinuityStore(options, () => T0);
        var store = new RealtimeSubscriptionStore();
        var cache = new RealtimeCache();
        var sessions = new SessionRegistry();
        var access = new MutableAccess(BuildModel(tagCount: 2));
        var bus = new TestBus();
        var proxy = new RecordingProxy();
        var hubContext = new RecordingHubContext();
        hubContext.Clients.Register("browser", proxy);
        var caller = new RecordingProxy();
        var hub = CreateHub(store, sessions, access.Provider, cache, options, continuity, connectionId: "browser", clients: new TestCallerClients(caller));

        // 重复订阅同一批测点必须幂等：返回值相同、服务端订阅不重复、订阅版本只推进一次。
        Assert.Equal(new[] { 1, 2 }, await hub.Subscribe([1, 2, 2, 0]));
        Assert.Equal(new[] { 1, 2 }, await hub.Subscribe([1, 2]));
        var info = continuity.GetInfo("browser");
        Assert.NotNull(info);
        Assert.Equal(1, info!.SubscriptionVersion);
        Assert.Equal(2, store.CountOf("browser"));
        Assert.Equal(new[] { "browser" }, store.SubscribersOf(1));
        var sessionEvents = caller.CallsOf("session").ToArray();
        Assert.Single(sessionEvents);

        using var broadcaster = CreateBroadcaster(bus, hubContext, store, cache, options, access.Provider, sessions, continuity);
        await broadcaster.StartAsync(default);
        await bus.Ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
        const long sampleTs = 1_760_000_000_000;
        bus.Publish(new TagValue(1, 23.5, TagQuality.Good, sampleTs, Source: "device:1", Sequence: 7, SourceGeneration: 2));
        bus.Publish(new TagValue(2, 88.0, TagQuality.Bad, sampleTs, Error: "comm timeout"));

        var first = await proxy.NextAsync("values");
        var values = Assert.IsAssignableFrom<IReadOnlyList<RealtimeValueEvent>>(first);
        Assert.Equal(2, values.Count);
        var tag1 = values.Single(x => x.TagId == 1);
        Assert.Equal(1, tag1.Sequence);
        Assert.Equal(23.5, tag1.Value);
        Assert.Equal(TagQuality.Good, tag1.Quality);
        Assert.Equal(sampleTs, tag1.Timestamp);
        Assert.Equal(sampleTs, tag1.Ts);
        Assert.Equal("device:1", tag1.Source);
        Assert.Equal(7, tag1.SampleSequence);
        Assert.Equal(2, tag1.SourceGeneration);
        Assert.True(tag1.ServerTimestamp > 0);
        Assert.Equal(1, tag1.SubscriptionVersion);
        var tag2 = values.Single(x => x.TagId == 2);
        Assert.Equal(TagQuality.Bad, tag2.Quality);
        Assert.Equal("comm timeout", tag2.Error);
        Assert.Equal(2, tag2.Sequence);

        // 推荐消息结构：camelCase JSON 必须包含序号、质量、数据时间戳、服务端时间戳与订阅版本。
        var json = JsonSerializer.Serialize(tag1, new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            Converters = { new JsonStringEnumConverter() }
        });
        foreach (var key in new[] { "\"sequence\":1", "\"tagId\":1", "\"value\":23.5", "\"quality\":\"Good\"", "\"timestamp\":1760000000000", "\"serverTimestamp\":", "\"subscriptionVersion\":1" })
            Assert.Contains(key, json);

        // 重复订阅之后再来新值：事件序号连续递增且不会重复推送同一事件。
        bus.Publish(new TagValue(1, 24.5, TagQuality.Good, sampleTs + 10));
        var next = Assert.IsAssignableFrom<IReadOnlyList<RealtimeValueEvent>>(await proxy.NextAsync("values"));
        var single = Assert.Single(next);
        Assert.Equal(3, single.Sequence);
        Assert.Equal(24.5, single.Value);
        Assert.Equal(1, single.SubscriptionVersion);
        await Task.Delay(180);
        Assert.Equal(2, proxy.CallsOf("values").Length);
        await broadcaster.StopAsync(default);
    }

    [Fact]
    public async Task ReconnectWithinResumeWindowReplaysMissedEventsUsingLastAcknowledgedSequenceAndKeepsVersion()
    {
        var settings = new ScadaSettings { PushIntervalMs = 50, RealtimeMaxSubscriptionsPerClient = 20, RealtimeClientRateLimitBurst = 100 };
        var options = Options.Create(settings);
        var continuity = new RealtimeContinuityStore(options, () => T0);
        var store = new RealtimeSubscriptionStore();
        var sessions = new SessionRegistry();
        var access = new MutableAccess(BuildModel(tagCount: 2));
        var cache = new RealtimeCache();
        var caller1 = new RecordingProxy();
        var hub1 = CreateHub(store, sessions, access.Provider, cache, options, continuity, "c1", new TestCallerClients(caller1), userId: 1, clientId: "tab1");

        await hub1.OnConnectedAsync();
        Assert.Equal("connected", SessionReason(caller1.CallsOf("session").Single()));
        Assert.Equal(new[] { 1, 2 }, await hub1.Subscribe([1, 2]));
        Assert.Equal(1, continuity.SubscriptionVersionOf("c1"));

        // 已交付事件 seq=1，客户端确认到 1。
        var first = continuity.AppendValues("c1", [new TagValue(1, 10, TagQuality.Good, 1_000)], T0 + 1);
        Assert.Equal(1, first.Single().Sequence);
        Assert.Equal(1, await hub1.Ack(1));

        // 断线：恢复窗口内保留停放订阅索引与补发缓冲，不立即清空。
        await hub1.OnDisconnectedAsync(null);
        Assert.Equal(new[] { "c1" }, store.SubscribersOf(1));
        Assert.False(continuity.IsActive("c1"));
        Assert.Equal(1, continuity.UserIdFor("c1"));

        // 断线期间发布侧仍把订阅测点写入逻辑会话补发缓冲（不实际发送），序号继续推进。
        var bus = new TestBus();
        var parkedHubContext = new RecordingHubContext();
        var parkedProxy = new RecordingProxy();
        parkedHubContext.Clients.Register("c1", parkedProxy);
        using var broadcaster = CreateBroadcaster(bus, parkedHubContext, store, cache, options, access.Provider, sessions, continuity);
        await broadcaster.StartAsync(default);
        await bus.Ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
        bus.Publish(new TagValue(1, 11, TagQuality.Good, 2_000));
        bus.Publish(new TagValue(2, 20, TagQuality.Uncertain, 2_000, Error: "stale"));
        await WaitUntilAsync(() => continuity.LastSequenceOf("c1") == 3);
        Assert.Empty(parkedProxy.CallsOf("values"));
        Assert.Equal(["c1"], store.SubscribersOf(1));
        await broadcaster.StopAsync(default);

        // 同一 用户 + clientId 重连：旧停放连接标识被返回用于迁移订阅，订阅版本保持 1。
        var caller2 = new RecordingProxy();
        var hub2 = CreateHub(store, sessions, access.Provider, cache, options, continuity, "c2", new TestCallerClients(caller2), userId: 1, clientId: "tab1");
        await hub2.OnConnectedAsync();
        Assert.Equal("resumed", SessionReason(caller2.CallsOf("session").Single()));
        Assert.Equal(new[] { "c2" }, store.SubscribersOf(1));
        Assert.Empty(store.TagsOf("c1"));
        Assert.Equal(1, continuity.SubscriptionVersionOf("c2"));
        Assert.Equal(new[] { 1, 2 }, store.TagsOf("c2").Order().ToArray());

        // 重复 Subscribe 幂等，不推进版本、也不产生重复补发。
        Assert.Equal(new[] { 1, 2 }, await hub2.Subscribe([1, 2]));
        Assert.Equal(1, continuity.SubscriptionVersionOf("c2"));

        var resume = await hub2.Resume(lastAcknowledgedSequence: 1, knownSubscriptionVersion: 1, desiredTagIds: [1, 2]);
        Assert.True(resume.ReplayAvailable);
        Assert.False(resume.ReplayTruncated);
        Assert.Equal(1, resume.SubscriptionVersion);
        Assert.Equal(1, resume.LastAcknowledgedSequence);
        Assert.Equal(3, resume.LastSequence);
        Assert.Equal(new long[] { 2, 3 }, resume.Replay.Select(x => x.Sequence).ToArray());
        Assert.Equal(new[] { 1, 2 }, resume.Replay.Select(x => x.TagId).ToArray());
        Assert.Equal(new[] { 11d, 20d }, resume.Replay.Select(x => x.Value).ToArray());
        Assert.All(resume.Replay, evt => Assert.Equal(1, evt.SubscriptionVersion));
        Assert.Equal(TagQuality.Uncertain, resume.Replay[1].Quality);
        Assert.Equal(2_000, resume.Replay[1].Timestamp);
        Assert.Equal(3, await hub2.Ack(3));
        Assert.Equal(3, continuity.LastAcknowledgedSequenceOf("c2"));

        // 客户端在断线期间释放了 tag2：重连后 Resume 携带期望订阅集合，服务端回收多余订阅并推进版本，
        // 版本不一致时不再补发旧版本事件，由后续 Snapshot 按新集合补齐。
        var resync = await hub2.Resume(lastAcknowledgedSequence: 3, knownSubscriptionVersion: 1, desiredTagIds: [1]);
        Assert.Equal(2, resync.SubscriptionVersion);
        Assert.False(resync.ReplayAvailable);
        Assert.True(resync.ReplayTruncated);
        Assert.Empty(resync.Replay);
        Assert.Equal(new[] { 1 }, store.TagsOf("c2"));
        Assert.Empty(store.SubscribersOf(2));
    }

    [Fact]
    public async Task ReplayEvictionAndUnauthorizedCleanupNeverLeakDeniedTags()
    {
        var settings = new ScadaSettings { RealtimeEventBufferCapacity = 2, RealtimeMaxSubscriptionsPerClient = 10, RealtimeClientRateLimitBurst = 100 };
        var options = Options.Create(settings);
        var continuity = new RealtimeContinuityStore(options, () => T0);
        var store = new RealtimeSubscriptionStore();
        var sessions = new SessionRegistry();
        var access = new MutableAccess(BuildModel(tagCount: 2));
        var cache = new RealtimeCache();
        var hub1 = CreateHub(store, sessions, access.Provider, cache, options, continuity, "c1", new TestCallerClients(new RecordingProxy()), userId: 1, clientId: "tab1");
        await hub1.OnConnectedAsync();
        Assert.Equal(new[] { 1, 2 }, await hub1.Subscribe([1, 2]));
        Assert.Equal(1, continuity.SubscriptionVersionOf("c1"));

        // 缓冲容量 2：seq 1..4 写入后只保留 seq 3、4；客户端确认到 1 时 seq 2 已被淘汰 → 补发截断。
        for (var i = 1; i <= 4; i++)
            continuity.AppendValues("c1", [new TagValue(1, i, TagQuality.Good, 1_000 + i)], T0 + i);
        await hub1.Ack(1);
        await hub1.OnDisconnectedAsync(null);

        // 断线期间权限撤销 tag2；重连时搬运订阅后立即清理无权限 tag2 并推进版本。
        access.Set(BuildModel(tagCount: 2, allowedMax: 1));
        var caller2 = new RecordingProxy();
        var hub2 = CreateHub(store, sessions, access.Provider, cache, options, continuity, "c2", new TestCallerClients(caller2), userId: 1, clientId: "tab1");
        await hub2.OnConnectedAsync();
        Assert.Equal("unauthorized_cleanup", SessionReason(caller2.CallsOf("session").Single()));
        Assert.Equal(new[] { 1 }, store.TagsOf("c2"));
        Assert.Empty(store.SubscribersOf(2));
        Assert.Equal(2, continuity.SubscriptionVersionOf("c2"));

        // 版本已变化：Resume 不返回旧版本事件（tag2 无权限、且版本不一致），只标记截断让客户端走 Snapshot。
        var mismatch = await hub2.Resume(1, 1, [1, 2]);
        Assert.False(mismatch.ReplayAvailable);
        Assert.True(mismatch.ReplayTruncated);
        Assert.Empty(mismatch.Replay);
        Assert.Equal(2, mismatch.SubscriptionVersion);

        // 即使客户端显式传入旧版本号，也不会把无权测点事件补发出去。
        var staleVersion = await hub2.Resume(1, 2, [1, 2]);
        Assert.Empty(staleVersion.Replay);
        Assert.All(staleVersion.Replay, evt => Assert.Equal(1, evt.TagId));

        // 构造一个仍匹配版本的补发请求验证环形缓冲淘汰：新会话版本为当前版本，写入 4 条只保留 2 条。
        continuity.AppendValues("c2", [new TagValue(1, 10, TagQuality.Good, 2_000)], T0 + 10);
        var version = continuity.SubscriptionVersionOf("c2");
        continuity.AppendValues("c2", [new TagValue(1, 11, TagQuality.Good, 2_001)], T0 + 11);
        var truncated = await hub2.Resume(lastAcknowledgedSequence: 1, knownSubscriptionVersion: version, desiredTagIds: [1]);
        Assert.True(truncated.ReplayAvailable);
        Assert.True(truncated.ReplayTruncated);
        Assert.DoesNotContain(truncated.Replay, evt => evt.TagId == 2);
    }

    [Fact]
    public async Task SubscriptionLimitCapsTotalPerClientAndAllowsNewSubscriptionsAfterRelease()
    {
        var settings = new ScadaSettings { RealtimeMaxSubscriptionsPerClient = 3, RealtimeMaxSubscribeBatchSize = 100, RealtimeClientRateLimitBurst = 100 };
        var options = Options.Create(settings);
        var continuity = new RealtimeContinuityStore(options, () => T0);
        var store = new RealtimeSubscriptionStore();
        var sessions = new SessionRegistry();
        var access = new MutableAccess(BuildModel(tagCount: 5));
        var hub = CreateHub(store, sessions, access.Provider, new RealtimeCache(), options, continuity, "c1", new TestCallerClients(new RecordingProxy()));

        // 单次申请 5 个：只允许前 3 个，其余被总量上限限制（不会报错破坏后续订阅）。
        Assert.Equal(new[] { 1, 2, 3 }, await hub.Subscribe([1, 2, 3, 4, 5]));
        Assert.Equal(3, store.CountOf("c1"));
        Assert.Equal(1, continuity.SubscriptionVersionOf("c1"));
        Assert.Empty(store.SubscribersOf(4));
        Assert.Empty(store.SubscribersOf(5));

        // 已订阅的测点重复申请仍返回允许；新测点继续被上限拦截，且被拦截不推进版本。
        Assert.Equal(new[] { 1 }, await hub.Subscribe([1, 4]));
        Assert.Equal(3, store.CountOf("c1"));
        Assert.Equal(1, continuity.SubscriptionVersionOf("c1"));

        // 释放一个后再申请：仅补入名额内的测点，超出的继续被拒。
        hub.Unsubscribe([2]);
        Assert.Equal(2, continuity.SubscriptionVersionOf("c1"));
        Assert.Equal(new[] { 4 }, await hub.Subscribe([4, 5]));
        Assert.Equal(3, store.CountOf("c1"));
        Assert.Equal(new[] { 1, 3, 4 }, store.TagsOf("c1").Order().ToArray());
        Assert.Equal(3, continuity.SubscriptionVersionOf("c1"));
        Assert.Empty(store.SubscribersOf(5));
    }

    [Fact]
    public async Task ClientRateLimitRejectsExcessRequestsWithoutMutatingStateAndRecoversAfterRefill()
    {
        var settings = new ScadaSettings { RealtimeClientRateLimitPerSecond = 1, RealtimeClientRateLimitBurst = 2, RealtimeMaxSubscriptionsPerClient = 10 };
        var options = Options.Create(settings);
        var clockNow = T0;
        var continuity = new RealtimeContinuityStore(options, () => clockNow);
        var store = new RealtimeSubscriptionStore();
        var sessions = new SessionRegistry();
        var access = new MutableAccess(BuildModel(tagCount: 5));
        var hub = CreateHub(store, sessions, access.Provider, new RealtimeCache(), options, continuity, "c1", new TestCallerClients(new RecordingProxy()));

        Assert.Equal(new[] { 1 }, await hub.Subscribe([1]));
        Assert.Equal(new[] { 2 }, await hub.Subscribe([2]));
        var versionBefore = continuity.SubscriptionVersionOf("c1");
        var error = await Assert.ThrowsAsync<HubException>(() => hub.Subscribe([3]));
        Assert.Contains("realtime_rate_limited", error.Message);
        Assert.Equal(2, store.CountOf("c1"));
        Assert.Empty(store.SubscribersOf(3));
        Assert.Equal(versionBefore, continuity.SubscriptionVersionOf("c1"));

        // 经过 1 秒补充一个令牌后恢复正常；再立即请求又会被限流。
        clockNow += 1_000;
        Assert.Equal(new[] { 3 }, await hub.Subscribe([3]));
        Assert.Equal(3, store.CountOf("c1"));
        var limitedAgain = await Assert.ThrowsAsync<HubException>(() => hub.Subscribe([4]));
        Assert.Contains("realtime_rate_limited", limitedAgain.Message);
        Assert.Equal(3, continuity.SubscriptionVersionOf("c1"));
    }

    [Fact]
    public async Task SlowClientBackpressureBoundsPendingValuesCoalescesAndAbortsWithoutBlockingOtherClients()
    {
        var settings = new ScadaSettings
        {
            RealtimeHeartbeatMs = 0,
            RealtimeMaxSubscriptionsPerClient = 10,
            RealtimeOutboundBatchSize = 2,
            RealtimeSlowClientSendTimeoutMs = 150,
            RealtimeOutboundMaxPendingValues = 4
        };
        var options = Options.Create(settings);
        var continuity = new RealtimeContinuityStore(options, () => T0);
        var sessions = new SessionRegistry();
        var slowAborted = 0;
        sessions.Register("slow", 1, "Admin", "v", () => Interlocked.Increment(ref slowAborted));
        var hubContext = new RecordingHubContext();
        var slow = new RecordingProxy { BlockValues = true };
        var fast = new RecordingProxy();
        hubContext.Clients.Register("slow", slow);
        hubContext.Clients.Register("fast", fast);
        var dispatcher = new RealtimeOutboundDispatcher(hubContext, continuity, sessions, NullLogger<RealtimeOutboundDispatcher>.Instance, () => T0);

        long sequence = 0;
        RealtimeValueEvent Event(int tagId, double value) =>
            new(++sequence, tagId, value, TagQuality.Good, T0, T0, 1);

        // 先塞入首批（batch size 2）让发送泵进入在途阻塞状态。
        dispatcher.EnqueueValues("slow", [Event(1, 1), Event(2, 2)]);
        await WaitUntilAsync(() => dispatcher.GetMetrics("slow")?.InFlight == true);

        // 慢客户端在途期间持续产生 5 个测点 × 20 轮更新：入队必须立即返回，待发队列按测点合并保持有界。
        for (var round = 0; round < 20; round++)
            for (var tag = 1; tag <= 5; tag++)
                dispatcher.EnqueueValues("slow", [Event(tag, round * 10 + tag)]);

        var during = dispatcher.GetMetrics("slow")!;
        Assert.True(during.PendingValues <= 5, $"待发测点数应受测点数约束，实际 {during.PendingValues}");
        Assert.True(during.MaxPendingValues <= 7, $"在途 2 条 + 待发最多 5 个测点，实际峰值 {during.MaxPendingValues}");
        Assert.True(during.CoalescedValues > 0);
        Assert.Equal(0, during.OverflowDropped);
        Assert.True(dispatcher.CoalescedTotal > 0);

        // 同一边界下快客户端不受慢客户端阻塞，照常收到推送。
        dispatcher.EnqueueValues("fast", [Event(10, 99)]);
        var fastValues = Assert.IsAssignableFrom<IReadOnlyList<RealtimeValueEvent>>(await fast.NextAsync("values"));
        Assert.Equal(10, Assert.Single(fastValues).TagId);
        Assert.True(dispatcher.GetMetrics("slow")!.InFlight);

        // 超过发送超时后慢客户端被断开（调用登记的 Abort），待发队列清空、不再继续堆积。
        await WaitUntilAsync(() => dispatcher.SendTimeoutsTotal >= 1);
        Assert.Equal(1, Volatile.Read(ref slowAborted));
        Assert.True(dispatcher.SlowClientsAbortedTotal >= 1);
        var after = dispatcher.GetMetrics("slow")!;
        Assert.True(after.Closed);
        Assert.Equal(0, after.PendingValues);
        Assert.False(after.InFlight);
        Assert.Equal(1, after.SendTimeouts);
        Assert.True(after.SentValues <= 2, $"慢客户端超时前最多发出一批，实际 {after.SentValues}");
        dispatcher.RemoveConnection("slow");
        dispatcher.RemoveConnection("fast");
    }

    [Fact]
    public async Task JanitorReclaimsIdleSubscriptionsRemovesUnauthorizedTagsAndPurgesExpiredDisconnectedSessions()
    {
        var settings = new ScadaSettings
        {
            RealtimeHeartbeatMs = 0,
            RealtimeSubscriptionIdleTimeoutMs = 1_000,
            RealtimeResumeWindowMs = 1_000,
            RealtimeClientRateLimitBurst = 100,
            RealtimeMaxSubscriptionsPerClient = 10
        };
        var options = Options.Create(settings);
        var clockNow = T0;
        var continuity = new RealtimeContinuityStore(options, () => clockNow);
        var store = new RealtimeSubscriptionStore();
        var sessions = new SessionRegistry();
        var access = new MutableAccess(BuildModel(tagCount: 2));
        var hubContext = new RecordingHubContext();
        var proxy = new RecordingProxy();
        hubContext.Clients.Register("c1", proxy);
        var caller = new RecordingProxy();
        var hub = CreateHub(store, sessions, access.Provider, new RealtimeCache(), options, continuity, "c1", new TestCallerClients(caller), userId: 1, clientId: "tab1");
        await hub.OnConnectedAsync();
        Assert.Equal(new[] { 1, 2 }, await hub.Subscribe([1, 2]));
        var janitor = new RealtimeSubscriptionJanitor(store, continuity, access.Provider, hubContext, NullLogger<RealtimeSubscriptionJanitor>.Instance);

        // 未超过空闲时限：不回收。
        clockNow += 500;
        var early = await janitor.SweepAsync(clockNow);
        Assert.Equal(0, early.ReclaimedTags);
        Assert.Equal(2, store.CountOf("c1"));

        // 超过空闲时限：清空订阅、推进版本并通知客户端重新申请（session reason=idle_reclaim）。
        clockNow += 600;
        var idle = await janitor.SweepAsync(clockNow);
        Assert.Equal(2, idle.ReclaimedTags);
        Assert.Equal(0, store.CountOf("c1"));
        Assert.Equal(2, continuity.SubscriptionVersionOf("c1"));
        var idleEvent = proxy.CallsOf("session").Select(ParseSession).Last();
        Assert.Equal("idle_reclaim", idleEvent.Reason);
        Assert.Equal(2, idleEvent.SubscriptionVersion);
        Assert.Equal(0, idleEvent.ActiveSubscriptions);
        var info = continuity.GetInfo("c1")!;
        Assert.Equal(2, info.ReclaimedSubscriptions);
        Assert.Equal(clockNow, info.LastReclaimedAt);

        // 重新订阅后权限被撤销：巡检在空闲时限内清理无权限测点，推送侧不再看到该订阅。
        Assert.Equal(new[] { 1, 2 }, await hub.Subscribe([1, 2]));
        access.Set(BuildModel(tagCount: 2, allowedMax: 1));
        clockNow += 100;
        var cleanup = await janitor.SweepAsync(clockNow);
        Assert.Equal(1, cleanup.UnauthorizedRemovedTags);
        Assert.Equal(new[] { 1 }, store.TagsOf("c1"));
        Assert.Empty(store.SubscribersOf(2));
        var cleanupEvent = proxy.CallsOf("session").Select(ParseSession).Last();
        Assert.Equal("unauthorized_cleanup", cleanupEvent.Reason);

        // 断线后停放订阅保留；超过恢复窗口由巡检连同停放索引一起回收。
        await hub.OnDisconnectedAsync(null);
        Assert.Equal(new[] { "c1" }, store.SubscribersOf(1));
        clockNow += 1_100;
        var expired = await janitor.SweepAsync(clockNow);
        Assert.Equal(1, expired.PurgedSessions);
        Assert.Empty(store.SubscribersOf(1));
        Assert.Null(continuity.Resolve("c1"));
        Assert.DoesNotContain(continuity.Snapshot(), s => s.SessionKey.Contains("tab1", StringComparison.Ordinal));
    }

    [Fact]
    public async Task HeartbeatReportsServerStateAndBroadcasterEmitsPeriodicHeartbeatEvents()
    {
        var settings = new ScadaSettings { PushIntervalMs = 50, RealtimeHeartbeatMs = 100, RealtimeClientRateLimitBurst = 100 };
        var options = Options.Create(settings);
        var clockNow = T0;
        var continuity = new RealtimeContinuityStore(options, () => clockNow);
        var store = new RealtimeSubscriptionStore();
        var sessions = new SessionRegistry();
        var access = new MutableAccess(BuildModel(tagCount: 1));
        var cache = new RealtimeCache();
        var caller = new RecordingProxy();
        var hub = CreateHub(store, sessions, access.Provider, cache, options, continuity, "browser", new TestCallerClients(caller));
        Assert.Equal(new[] { 1 }, await hub.Subscribe([1]));
        continuity.AppendValues("browser", [new TagValue(1, 5, TagQuality.Good, 1_000)], T0 + 1);
        var info = await hub.Heartbeat();
        Assert.Equal(clockNow, info.ServerTimestamp);
        Assert.Equal(1, info.SubscriptionVersion);
        Assert.Equal(1, info.ActiveSubscriptions);
        Assert.Equal(1, info.LastSequence);
        Assert.Equal(100, info.HeartbeatIntervalMs);
        Assert.Equal(15_000, info.HeartbeatTimeoutMs);
        Assert.True(info.MaxClientRequestsPerSecond > 0);
        Assert.True(info.MaxSubscriptions > 0);

        var hubContext = new RecordingHubContext();
        var proxy = new RecordingProxy();
        hubContext.Clients.Register("browser", proxy);
        var bus = new TestBus();
        using var broadcaster = CreateBroadcaster(bus, hubContext, store, cache, options, access.Provider, sessions, continuity);
        await broadcaster.StartAsync(default);
        await bus.Ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var heartbeat = Assert.IsType<RealtimeHeartbeatEvent>(await proxy.NextAsync("heartbeat"));
        Assert.True(heartbeat.ServerTimestamp > 0);
        Assert.Equal(1, heartbeat.SubscriptionVersion);
        Assert.Equal(1, heartbeat.ActiveSubscriptions);
        Assert.Equal(1, heartbeat.LastSequence);
        await broadcaster.StopAsync(default);
    }

    [Fact]
    public async Task LegacyClientsWithoutClientIdStillCleanSubscriptionsImmediatelyOnDisconnect()
    {
        var settings = new ScadaSettings { RealtimeHeartbeatMs = 0 };
        var options = Options.Create(settings);
        var continuity = new RealtimeContinuityStore(options, () => T0);
        var store = new RealtimeSubscriptionStore();
        var sessions = new SessionRegistry();
        var access = new MutableAccess(BuildModel(tagCount: 1));
        var hub = CreateHub(store, sessions, access.Provider, new RealtimeCache(), options, continuity, "legacy-1", new TestCallerClients(new RecordingProxy()), userId: 1, clientId: null);
        await hub.OnConnectedAsync();
        Assert.Equal(new[] { 1 }, await hub.Subscribe([1]));
        Assert.Equal(new[] { "legacy-1" }, store.SubscribersOf(1));
        await hub.OnDisconnectedAsync(null);
        Assert.Empty(store.SubscribersOf(1));
        Assert.Null(continuity.Resolve("legacy-1"));
    }

    private static AccessModel BuildModel(int tagCount, int allowedMax = int.MaxValue, bool allowAll = true)
    {
        var tags = Enumerable.Range(1, tagCount)
            .Select(id => ((int Id, TagKind Kind, int? DeviceId, int? AreaId))(id, TagKind.Physical, (int?)(id <= allowedMax ? 1 : 2), null))
            .ToArray();
        return AccessModel.Build(
            devices: [(1, 1), (2, 2)],
            tags: tags,
            dependencies: [],
            users: [(1, UserRole.None, true)],
            assignments: allowAll ? [(1, Permission.View, 1)] : [],
            builtAt: ScadaTime.NowMs());
    }

    private static RealtimeHub CreateHub(
        RealtimeSubscriptionStore store,
        SessionRegistry sessions,
        AccessModelProvider access,
        IRealtimeCache cache,
        IOptions<ScadaSettings> options,
        RealtimeContinuityStore continuity,
        string connectionId,
        IHubCallerClients clients,
        int userId = 1,
        string? clientId = null)
    {
        return new RealtimeHub(store, sessions, access, cache, options, continuity)
        {
            Context = new TestHubCallerContext(connectionId, User(userId), clientId),
            Clients = clients
        };
    }

    private static ClaimsPrincipal User(int userId) =>
        new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, userId.ToString())], "test"));

    private static SignalRRealtimeBroadcaster CreateBroadcaster(
        TestBus bus,
        RecordingHubContext hubContext,
        RealtimeSubscriptionStore store,
        IRealtimeCache cache,
        IOptions<ScadaSettings> options,
        AccessModelProvider access,
        SessionRegistry sessions,
        RealtimeContinuityStore continuity) =>
        new(bus, hubContext, store, cache, options, NullLogger<SignalRRealtimeBroadcaster>.Instance,
            new Snapshot(Math.Max(2, options.Value.RealtimeMaxSubscriptionsPerClient)), access, sessions,
            continuity: continuity);

    private static string SessionReason(object? payload) =>
        payload is RealtimeSessionEvent evt ? evt.Reason : ParseSession(payload).Reason;

    private static RealtimeSessionEvent ParseSession(object? payload) =>
        Assert.IsType<RealtimeSessionEvent>(payload);

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 5_000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition())
        {
            if (Environment.TickCount64 > deadline) throw new TimeoutException("等待条件超时");
            await Task.Delay(10);
        }
    }

    private sealed class MutableAccess
    {
        public MutableAccess(AccessModel current)
        {
            Current = current;
            Provider = new AccessModelProvider(_ => Task.FromResult(Current), new StaticVersionSource());
        }

        public AccessModel Current { get; private set; }
        public AccessModelProvider Provider { get; }

        public void Set(AccessModel next)
        {
            Current = next;
            Provider.Invalidate();
        }
    }

    private sealed class StaticVersionSource : IAuthorizationVersionSource
    {
        public Task<AuthorizationVersionSnapshot> ReadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new AuthorizationVersionSnapshot(1, 0, "test", "access"));
    }

    private sealed class TestBus : IRealtimeBus
    {
        private readonly Channel<TagValue> _channel = Channel.CreateUnbounded<TagValue>();
        public TaskCompletionSource Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Backlog => 0;
        public long DroppedTotal => 0;
        public void Publish(TagValue value) => _channel.Writer.TryWrite(value);
        public ChannelReader<TagValue> Subscribe() { Ready.TrySetResult(); return _channel.Reader; }
    }

    private sealed class Snapshot(int tagCount) : IConfigSnapshot
    {
        public IReadOnlyList<Device> Devices => [];
        public IReadOnlyList<Tag> Tags { get; } = Enumerable.Range(1, tagCount).Select(id => new Tag { Id = id, DeviceId = 1 }).ToArray();
        public IReadOnlyList<AlarmRule> AlarmRules => [];
        public int Version => 1;
        public long LoadedAt => 0;
        public Task ReloadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public bool TryGetTag(int id, out Tag tag)
        {
            tag = Tags.FirstOrDefault(x => x.Id == id)!;
            return tag is not null;
        }
        public bool TryGetDevice(int id, out Device device) { device = null!; return false; }
    }

    private sealed class RecordingProxy : IClientProxy, ISingleClientProxy
    {
        private readonly Channel<(string Method, object? Payload)> _events = Channel.CreateUnbounded<(string, object?)>();
        private readonly ConcurrentQueue<(string Method, object? Payload)> _calls = new();
        public bool BlockValues { get; init; }

        public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default)
        {
            var payload = args.Length > 0 ? args[0] : null;
            _calls.Enqueue((method, payload));
            _events.Writer.TryWrite((method, payload));
            if (BlockValues && method == "values")
                return Task.Delay(Timeout.Infinite, cancellationToken);
            return Task.CompletedTask;
        }

        public Task<T> InvokeCoreAsync<T>(string method, object?[] args, CancellationToken cancellationToken = default) =>
            Task.FromResult(default(T)!);

        public object?[] CallsOf(string method) => _calls.Where(x => x.Method == method).Select(x => x.Payload).ToArray();

        public async Task<object?> NextAsync(string method, int timeoutMs = 5_000)
        {
            using var timeout = new CancellationTokenSource(timeoutMs);
            while (await _events.Reader.WaitToReadAsync(timeout.Token))
            {
                while (_events.Reader.TryRead(out var next))
                    if (next.Method == method) return next.Payload;
            }
            throw new TimeoutException($"未收到 {method} 推送");
        }
    }

    private sealed class RecordingHubContext : IHubContext<RealtimeHub>
    {
        public RecordingHubClients Clients { get; } = new();
        IHubClients IHubContext<RealtimeHub>.Clients => Clients;
        public IGroupManager Groups => throw new NotSupportedException();
    }

    private sealed class RecordingHubClients : IHubClients
    {
        private readonly ConcurrentDictionary<string, RecordingProxy> _proxies = new(StringComparer.Ordinal);
        public void Register(string connectionId, RecordingProxy proxy) => _proxies[connectionId] = proxy;
        private RecordingProxy Proxy(string connectionId) => _proxies.GetOrAdd(connectionId, _ => new RecordingProxy());
        public IClientProxy All => throw new NotSupportedException();
        public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => throw new NotSupportedException();
        public IClientProxy Client(string connectionId) => Proxy(connectionId);
        public IClientProxy Clients(IReadOnlyList<string> connectionIds) => throw new NotSupportedException();
        public IClientProxy Group(string groupName) => throw new NotSupportedException();
        public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => throw new NotSupportedException();
        public IClientProxy Groups(IReadOnlyList<string> groupNames) => throw new NotSupportedException();
        public IClientProxy User(string userId) => throw new NotSupportedException();
        public IClientProxy Users(IReadOnlyList<string> userIds) => throw new NotSupportedException();
    }

    private sealed class TestCallerClients(RecordingProxy caller) : IHubCallerClients, IHubCallerClients<IClientProxy>, IHubClients<IClientProxy>
    {
        public ISingleClientProxy Caller => caller;
        ISingleClientProxy IHubCallerClients.Client(string connectionId) => caller;
        IClientProxy IHubCallerClients<IClientProxy>.Caller => caller;
        IClientProxy IHubCallerClients<IClientProxy>.Others => caller;
        public IClientProxy OthersInGroup(string groupName) => caller;
        public IClientProxy All => caller;
        public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => caller;
        public IClientProxy Client(string connectionId) => caller;
        public IClientProxy Clients(IReadOnlyList<string> connectionIds) => caller;
        public IClientProxy Group(string groupName) => caller;
        public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => caller;
        public IClientProxy Groups(IReadOnlyList<string> groupNames) => caller;
        public IClientProxy User(string userId) => caller;
        public IClientProxy Users(IReadOnlyList<string> userIds) => caller;
    }

    private sealed class TestHubCallerContext : HubCallerContext
    {
        private readonly ClaimsPrincipal _user;

        public TestHubCallerContext(string connectionId, ClaimsPrincipal user, string? clientId)
        {
            ConnectionId = connectionId;
            _user = user;
            Features = BuildFeatures(clientId);
        }

        public override string ConnectionId { get; }
        public override string UserIdentifier => _user.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        public override ClaimsPrincipal User => _user;
        public override IDictionary<object, object?> Items { get; } = new Dictionary<object, object?>();
        public override IFeatureCollection Features { get; }
        public override CancellationToken ConnectionAborted => CancellationToken.None;
        public override void Abort() { }

        private static IFeatureCollection BuildFeatures(string? clientId)
        {
            var features = new FeatureCollection();
            if (clientId is null) return features;
            var http = new DefaultHttpContext();
            http.Request.QueryString = new QueryString($"?clientId={Uri.EscapeDataString(clientId)}");
            features.Set<IHttpContextFeature>(new HttpContextFeature { HttpContext = http });
            return features;
        }

        private sealed class HttpContextFeature : IHttpContextFeature
        {
            public HttpContext? HttpContext { get; set; }
        }
    }
}
