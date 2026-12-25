using System.Threading.Channels;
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
using Scada.Server.Hubs;
using Scada.Server.Services;

namespace Scada.Server.Tests;

public class CalculatedValueBroadcastTests
{
    [Fact]
    public async Task QueuedOldDefinitionsAndDeletedTagsAreNotPushedAndDisabledValuesCannotRemainGood()
    {
        var bus = new Bus(); var client = new Client(); var subscriptions = new RealtimeSubscriptionStore(); subscriptions.Subscribe("browser", [1, 2, 3, 4]);
        var sessions = new SessionRegistry(); sessions.Register("browser", 1, "Admin", "v", () => { });
        var access = new AccessModelProvider(_ => Task.FromResult(AccessModel.Build([], [], [], [(1, UserRole.Admin, true)], [], ScadaTime.NowMs())));
        using var service = new SignalRRealtimeBroadcaster(bus, new Hub(client), subscriptions, new RealtimeCache(new Snapshot()), Options.Create(new ScadaSettings { PushIntervalMs = 100 }), NullLogger<SignalRRealtimeBroadcaster>.Instance, new Snapshot(), access, sessions);
        await service.StartAsync(default); await bus.Ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
        bus.Publish(new(1, 10, TagQuality.Good, 2000, DefinitionRevision: 1));
        bus.Publish(new(1, 20, TagQuality.Good, 1000, DefinitionRevision: 2));
        bus.Publish(new(1, 30, TagQuality.Good, 2001, DefinitionRevision: 2));
        bus.Publish(new(2, 40, TagQuality.Good, 2001, DefinitionRevision: 3));
        bus.Publish(new(3, 50, TagQuality.Good, 2001)); bus.Publish(new(4, 60, TagQuality.Good, 2001));
        var values = await client.Received.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(new[] { 1, 2, 3 }, values.Select(x => x.TagId)); Assert.Equal(30, values[0].Value);
        Assert.Equal(TagQuality.Uncertain, values[1].Quality); Assert.Equal(TagQuality.Good, values[2].Quality);
        await service.StopAsync(default);
    }

    [Fact]
    public async Task PushWindow_KeepsTheLatestDisplayableSamplePerTag()
    {
        var sessions = new SessionRegistry(); sessions.Register("browser", 1, "Admin", "v", () => { });
        var access = new AccessModelProvider(_ => Task.FromResult(AccessModel.Build([], [], [], [(1, UserRole.Admin, true)], [], ScadaTime.NowMs())));
        var subscriptions = new RealtimeSubscriptionStore();
        subscriptions.Subscribe("browser", [1, 3]);
        using var service = new SignalRRealtimeBroadcaster(new Bus(), new Hub(new Client()), subscriptions, new RealtimeCache(), Options.Create(new ScadaSettings()), NullLogger<SignalRRealtimeBroadcaster>.Instance, new Snapshot(), access, sessions);
        var payloads = await service.BuildPayloadsAsync([
            new TagValue(3, 50, TagQuality.Good, 2001),
            new TagValue(1, 30, TagQuality.Good, 2001, DefinitionRevision: 2),
            new TagValue(3, 77, TagQuality.Good, 2002),
            new TagValue(1, 10, TagQuality.Good, 2500, DefinitionRevision: 1)
        ], CancellationToken.None);
        var sent = Assert.Single(payloads).Value;
        Assert.Equal([3, 1], sent.Select(x => x.TagId));
        Assert.Equal(77, sent[0].Value);
        Assert.Equal(30, sent[1].Value);
    }

    [Fact]
    public async Task ConstantValueGetsPeriodicCalibrationWithFreshTimestampButStopsWhenSamplingFreezes()
    {
        var bus = new Bus(); var client = new Client(); var subscriptions = new RealtimeSubscriptionStore();
        subscriptions.Subscribe("browser", [3]);
        var sessions = new SessionRegistry(); sessions.Register("browser", 1, "Admin", "v", () => { });
        var access = new AccessModelProvider(_ => Task.FromResult(AccessModel.Build([], [], [], [(1, UserRole.Admin, true)], [], ScadaTime.NowMs())));
        var cache = new RealtimeCache(new Snapshot());
        // 恒定温度：值和质量始终不变，只有采样时间戳随采样推进。
        cache.Set(new TagValue(3, 10, TagQuality.Good, 1_000));
        using var service = new SignalRRealtimeBroadcaster(bus, new Hub(client), subscriptions, cache,
            Options.Create(new ScadaSettings { PushIntervalMs = 100, RealtimeHeartbeatMs = 150 }),
            NullLogger<SignalRRealtimeBroadcaster>.Instance, new Snapshot(), access, sessions);
        await service.StartAsync(default); await bus.Ready.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var first = await ReadValuesAsync(client, values => values.Any(x => x.TagId == 3 && x.Ts == 1_000));
        Assert.Equal(10, first[0].Value);

        // 下一轮采样值相同、时间戳推进：校准补发新时间戳，界面新鲜度得以刷新。
        cache.Set(new TagValue(3, 10, TagQuality.Good, 2_000));
        await ReadValuesAsync(client, values => values.Any(x => x.TagId == 3 && x.Ts == 2_000));

        // 冻结采样：缓存时间戳不再推进，校准不再推送，客户端按 TagFreshness 的阈值自然判过期。
        while (client.All.Reader.TryRead(out _)) { }
        await Task.Delay(400);
        Assert.False(client.All.Reader.TryRead(out _));
        await service.StopAsync(default);
    }

    private static async Task<IReadOnlyList<RealtimeValueEvent>> ReadValuesAsync(Client client, Func<IReadOnlyList<RealtimeValueEvent>, bool> predicate)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (await client.All.Reader.WaitToReadAsync(timeout.Token))
        {
            while (client.All.Reader.TryRead(out var batch))
                if (predicate(batch)) return batch;
        }
        throw new TimeoutException("未收到期望的实时推送");
    }
    private sealed class Bus : IRealtimeBus
    {
        private readonly Channel<TagValue> _channel = Channel.CreateUnbounded<TagValue>();
        public TaskCompletionSource Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Backlog => 0; public long DroppedTotal => 0;
        public void Publish(TagValue value) => _channel.Writer.TryWrite(value);
        public ChannelReader<TagValue> Subscribe() { Ready.TrySetResult(); return _channel.Reader; }
    }
    private sealed class Client : IClientProxy
    {
        public TaskCompletionSource<IReadOnlyList<RealtimeValueEvent>> Received { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Channel<IReadOnlyList<RealtimeValueEvent>> All { get; } = Channel.CreateUnbounded<IReadOnlyList<RealtimeValueEvent>>();
        public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default)
        {
            if (method == "values")
            {
                var values = (IReadOnlyList<RealtimeValueEvent>)args[0]!;
                Received.TrySetResult(values);
                All.Writer.TryWrite(values);
            }
            return Task.CompletedTask;
        }
    }
    private sealed class Hub(Client client) : IHubContext<RealtimeHub>
    { public IHubClients Clients { get; } = new HubClients(client); public IGroupManager Groups => throw new NotSupportedException(); }
    private sealed class HubClients(Client client) : IHubClients
    {
        public IClientProxy All => client;
        public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => client;
        public IClientProxy Client(string connectionId) => client;
        public IClientProxy Clients(IReadOnlyList<string> connectionIds) => client;
        public IClientProxy Group(string groupName) => client;
        public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => client;
        public IClientProxy Groups(IReadOnlyList<string> groupNames) => client;
        public IClientProxy User(string userId) => client;
        public IClientProxy Users(IReadOnlyList<string> userIds) => client;
    }
    private sealed class Snapshot : IConfigSnapshot
    {
        public IReadOnlyList<Device> Devices => [];
        public IReadOnlyList<Tag> Tags => [new() { Id = 1, Kind = TagKind.Calculated, CalculationRevision = 2 }, new() { Id = 2, Kind = TagKind.Calculated, CalculationRevision = 3, CalculationEnabled = false }, new() { Id = 3, DeviceId = 1 }];
        public IReadOnlyList<AlarmRule> AlarmRules => []; public int Version => 1; public long LoadedAt => 1000;
        public Task ReloadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public bool TryGetTag(int id, out Tag tag) { tag = Tags.FirstOrDefault(x => x.Id == id)!; return tag != null; }
        public bool TryGetDevice(int id, out Device device) { device = null!; return false; }
    }
}
