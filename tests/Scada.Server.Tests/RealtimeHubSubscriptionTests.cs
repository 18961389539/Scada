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