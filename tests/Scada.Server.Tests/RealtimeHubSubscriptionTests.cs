using System.Security.Claims;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Core.Security;
using Scada.Data;
using Scada.Engine.Realtime;
using Scada.Server.Hubs;
using Scada.Server.Services;

namespace Scada.Server.Tests;

public sealed class RealtimeHubSubscriptionTests
{
    [Fact]
    public async Task SubscribeReturnsOnlyAllowedTagsAndRemovesDeniedTagsFromServerStore()
    {
        // 用户只在区域 1 有查看（实时订阅）权限：测点 1 允许，测点 2 拒绝。
        var access = new AccessModelProvider(_ => Task.FromResult(AccessModel.Build(
            devices: [(1, 1), (2, 2)],
            tags: [(1, TagKind.Physical, 1, null), (2, TagKind.Physical, 2, null)],
            dependencies: [],
            users: [(1, UserRole.None, true)],
            assignments: [(1, Permission.View, 1)],
            builtAt: ScadaTime.NowMs())));
        var store = new RealtimeSubscriptionStore();
        var hub = new RealtimeHub(store, new SessionRegistry(), access, new RealtimeCache())
        {
            Context = new TestHubCallerContext("browser", new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, "1")], "test")))
        };

        var allowed = await hub.Subscribe([1, 2, 2, 0]);

        Assert.Equal([1], allowed);
        Assert.Equal(["browser"], store.SubscribersOf(1));
        Assert.Empty(store.SubscribersOf(2));

        // 模拟该连接历史上已订阅测点 2，随后权限被撤销：再次申请时不能继续留在服务端订阅表。
        store.Subscribe("browser", [2]);
        allowed = await hub.Subscribe([1, 2]);

        Assert.Equal([1], allowed);
        Assert.Equal(["browser"], store.SubscribersOf(1));
        Assert.Empty(store.SubscribersOf(2));
    }

    [Fact]
    public async Task SubscribeUnsubscribeAndSnapshotRejectRequestsExceedingConfiguredBatchLimits()
    {
        var access = BuildAccess(tagCount: 10);
        var store = new RealtimeSubscriptionStore();
        var cache = new RealtimeCache();
        // 自定义上限：订阅单批 3 个、快照单批 2 个。
        var settings = Options.Create(new ScadaSettings
        {
            RealtimeMaxSubscribeBatchSize = 3,
            RealtimeMaxSnapshotBatchSize = 2
        });
        var hub = CreateHub(store, access, cache, settings);

        var subscribeError = await Assert.ThrowsAsync<HubException>(() => hub.Subscribe([1, 2, 3, 4]));
        Assert.Contains("realtime_subscribe_batch_too_large", subscribeError.Message);
        Assert.Contains("3", subscribeError.Message);
        Assert.Contains("4", subscribeError.Message);
        Assert.Empty(store.SubscribersOf(1));

        // 上限内的分批请求正常生效，每批不超过配置上限。
        Assert.Equal(new[] { 1, 2, 3 }, await hub.Subscribe(new[] { 1, 2, 3 }));
        Assert.Equal(new[] { 4 }, await hub.Subscribe(new[] { 4 }));
        Assert.Equal(["browser"], store.SubscribersOf(1));
        Assert.Equal(["browser"], store.SubscribersOf(4));

        var unsubscribeError = Assert.Throws<HubException>(() => hub.Unsubscribe([1, 2, 3, 4]));
        Assert.Contains("realtime_unsubscribe_batch_too_large", unsubscribeError.Message);
        Assert.Contains("3", unsubscribeError.Message);

        var snapshotError = await Assert.ThrowsAsync<HubException>(() => hub.Snapshot([1, 2, 3]));
        Assert.Contains("realtime_snapshot_batch_too_large", snapshotError.Message);
        Assert.Contains("2", snapshotError.Message);
        Assert.Contains("Scada:RealtimeMaxSnapshotBatchSize", snapshotError.Message);

        cache.Set(new TagValue(1, 12.5, TagQuality.Good, 1000));
        cache.Set(new TagValue(2, 13.5, TagQuality.Good, 1000));
        var snapshot = await hub.Snapshot([1, 2]);
        Assert.Equal([1, 2], snapshot.Select(value => value.TagId).ToArray());
    }

    [Fact]
    public async Task DefaultBatchLimitsAllow500AndRejectOverflowWithClearMessage()
    {
        var access = BuildAccess(tagCount: 501);
        var store = new RealtimeSubscriptionStore();
        var hub = CreateHub(store, access, new RealtimeCache());

        var allowed = await hub.Subscribe(Enumerable.Range(1, 500).ToArray());
        Assert.Equal(500, allowed.Length);
        Assert.Equal(["browser"], store.SubscribersOf(1));
        Assert.Equal(["browser"], store.SubscribersOf(500));

        var subscribeError = await Assert.ThrowsAsync<HubException>(() => hub.Subscribe(Enumerable.Range(1, 501).ToArray()));
        Assert.Contains("realtime_subscribe_batch_too_large", subscribeError.Message);
        Assert.Contains("500", subscribeError.Message);
        Assert.Contains("501", subscribeError.Message);

        var snapshotError = await Assert.ThrowsAsync<HubException>(() => hub.Snapshot(Enumerable.Range(1, 501).ToArray()));
        Assert.Contains("realtime_snapshot_batch_too_large", snapshotError.Message);
        Assert.Contains("500", snapshotError.Message);

        // 恰好 500 个测点的快照可以正常返回。
        Assert.Empty(await hub.Snapshot(Enumerable.Range(1, 500).ToArray()));
    }

    [Fact]
    public async Task SnapshotReturnsOnlyAuthorizedCachedValuesWithValueQualityAndTimestamp()
    {
        var access = new AccessModelProvider(_ => Task.FromResult(AccessModel.Build(
            devices: [(1, 1), (2, 2)],
            tags: [(1, TagKind.Physical, 1, null), (2, TagKind.Physical, 2, null)],
            dependencies: [],
            users: [(1, UserRole.None, true)],
            assignments: [(1, Permission.View, 1)],
            builtAt: ScadaTime.NowMs())));
        var cache = new RealtimeCache();
        var ts = ScadaTime.NowMs();
        cache.Set(new TagValue(1, 12.5, TagQuality.Good, ts));
        cache.Set(new TagValue(2, 99.5, TagQuality.Bad, ts));
        var hub = CreateHub(new RealtimeSubscriptionStore(), access, cache);

        var snapshot = await hub.Snapshot([1, 2, 1, 0, -3, 999]);

        var only = Assert.Single(snapshot);
        Assert.Equal(1, only.TagId);
        Assert.Equal(12.5, only.Value);
        Assert.Equal(TagQuality.Good, only.Quality);
        Assert.Equal(ts, only.Ts);
    }

    [Fact]
    public async Task SnapshotReturnsEmptyArrayWhenCacheHasNoValues()
    {
        var hub = CreateHub(new RealtimeSubscriptionStore(), BuildAccess(tagCount: 2), new RealtimeCache());

        Assert.Empty(await hub.Snapshot([1, 2]));
        Assert.Empty(await hub.Snapshot([]));
        Assert.Empty(await hub.Snapshot(null!));
    }

    [Fact]
    public async Task SnapshotDoesNotRegressAfterStaleOldConnectionValueArrives()
    {
        var cache = new RealtimeCache();
        var hub = CreateHub(new RealtimeSubscriptionStore(), BuildAccess(tagCount: 1), cache);
        // 新连接写入的新值：带来源、代次与序号。
        cache.Set(new TagValue(1, 42.5, TagQuality.Good, 5_000, Source: "device:1", Sequence: 10, SourceGeneration: 200));
        // 旧连接迟到样本：无来源且时间戳更早、同来源但代次更旧（即使时间戳更大）、
        // 同代次但序号更旧、来源不同且时间戳更早，都不能覆盖当前值。
        cache.Set(new TagValue(1, 1.5, TagQuality.Bad, 4_000));
        cache.Set(new TagValue(1, 2.5, TagQuality.Bad, 9_000, Source: "device:1", Sequence: 99, SourceGeneration: 100));
        cache.Set(new TagValue(1, 2.8, TagQuality.Bad, 9_000, Source: "device:1", Sequence: 5, SourceGeneration: 200));
        cache.Set(new TagValue(1, 2.9, TagQuality.Bad, 4_000, Source: "device:2", Sequence: 99, SourceGeneration: 999));

        var snapshot = await hub.Snapshot([1]);
        var only = Assert.Single(snapshot);
        Assert.Equal(42.5, only.Value);
        Assert.Equal(TagQuality.Good, only.Quality);
        Assert.Equal(5_000, only.Ts);

        // 更高代次的新连接样本正常接替，时间戳回到新样本值。
        cache.Set(new TagValue(1, 43.5, TagQuality.Good, 4_500, Source: "device:1", Sequence: 1, SourceGeneration: 300));
        var latest = Assert.Single(await hub.Snapshot([1]));
        Assert.Equal(43.5, latest.Value);
        Assert.Equal(4_500, latest.Ts);
    }

    private static AccessModelProvider BuildAccess(int tagCount) => new(_ => Task.FromResult(AccessModel.Build(
        devices: [(1, 1)],
        tags: Enumerable.Range(1, tagCount).Select(id => ((int Id, TagKind Kind, int? DeviceId, int? AreaId))(id, TagKind.Physical, 1, null)).ToArray(),
        dependencies: [],
        users: [(1, UserRole.None, true)],
        assignments: [(1, Permission.View, 1)],
        builtAt: ScadaTime.NowMs())));

    private static RealtimeHub CreateHub(RealtimeSubscriptionStore store, AccessModelProvider access, IRealtimeCache cache, IOptions<ScadaSettings>? settings = null) =>
        new(store, new SessionRegistry(), access, cache, settings)
        {
            Context = new TestHubCallerContext("browser", new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, "1")], "test")))
        };

    private sealed class TestHubCallerContext(string connectionId, ClaimsPrincipal user) : HubCallerContext
    {
        public override string ConnectionId { get; } = connectionId;
        public override string UserIdentifier => "1";
        public override ClaimsPrincipal User { get; } = user;
        public override IDictionary<object, object?> Items { get; } = new Dictionary<object, object?>();
        public override IFeatureCollection Features { get; } = new FeatureCollection();
        public override CancellationToken ConnectionAborted => CancellationToken.None;
        public override void Abort() { }
    }
}