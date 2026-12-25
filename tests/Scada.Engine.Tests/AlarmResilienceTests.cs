using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data;
using Scada.Engine.Alarms;
using Scada.Engine.Health;
using Scada.Engine.Maintenance;
using Scada.Engine.Realtime;

namespace Scada.Engine.Tests;

public class AlarmResilienceTests
{
    [Fact]
    public void StateMachineTableCoversAckRecoverShelveExpireOutOfServiceAndHaTransitions()
    {
        var table = AlarmStateMachine.Table;
        foreach (var evt in new[]
                 {
                     AlarmLifecycleEvent.Raise, AlarmLifecycleEvent.Recover, AlarmLifecycleEvent.Ack,
                     AlarmLifecycleEvent.Shelve, AlarmLifecycleEvent.ShelveExpire, AlarmLifecycleEvent.Unshelve,
                     AlarmLifecycleEvent.OutOfService, AlarmLifecycleEvent.ReturnToService,
                     AlarmLifecycleEvent.EnterStandby, AlarmLifecycleEvent.BecomeActive, AlarmLifecycleEvent.Restart
                 })
            Assert.Contains(table, row => row.Event == evt);

        Assert.Contains(table, row => row.Scope == "alarm" && row.Event == AlarmLifecycleEvent.ShelveExpire && row.From == "Unack");
        Assert.Contains(table, row => row.Scope == "alarm" && row.Event == AlarmLifecycleEvent.OutOfService && row.From == "Unack" && row.To == "RtnUnack");
        Assert.Contains(table, row => row.Scope == "engine" && row.Event == AlarmLifecycleEvent.EnterStandby && row.From == "Active" && row.To == "Standby");
        Assert.Contains(table, row => row.Scope == "engine" && row.Event == AlarmLifecycleEvent.BecomeActive && row.From == "Standby" && row.To == "Active");
        Assert.Contains(table, row => row.Scope == "engine" && row.Event == AlarmLifecycleEvent.Restart);

        var ack = AlarmStateMachine.Decide(AlarmLifecycleState.Unack, AlarmLifecycleEvent.Ack);
        Assert.True(ack.Allowed);
        Assert.Equal(AlarmLifecycleState.Acked, ack.To);
        var rtnAck = AlarmStateMachine.Decide(AlarmLifecycleState.RtnUnack, AlarmLifecycleEvent.Ack);
        Assert.True(rtnAck.Allowed);
        Assert.Equal(AlarmLifecycleState.Normal, rtnAck.To);

        var recoverUnack = AlarmStateMachine.Decide(AlarmLifecycleState.Unack, AlarmLifecycleEvent.Recover);
        Assert.True(recoverUnack.Allowed);
        Assert.Equal(AlarmLifecycleState.RtnUnack, recoverUnack.To);
        var recoverAcked = AlarmStateMachine.Decide(AlarmLifecycleState.Acked, AlarmLifecycleEvent.Recover);
        Assert.True(recoverAcked.Allowed);
        Assert.Equal(AlarmLifecycleState.Normal, recoverAcked.To);
        Assert.False(AlarmStateMachine.Decide(AlarmLifecycleState.Normal, AlarmLifecycleEvent.Recover).Allowed);

        var raise = AlarmStateMachine.Decide(AlarmLifecycleState.Normal, AlarmLifecycleEvent.Raise);
        Assert.True(raise.Allowed);
        Assert.Equal(AlarmLifecycleState.Unack, raise.To);
        var duplicate = AlarmStateMachine.Decide(AlarmLifecycleState.Acked, AlarmLifecycleEvent.Raise);
        Assert.False(duplicate.Allowed);
        Assert.Equal("already-active", duplicate.RejectReason);

        Assert.Equal(AlarmLifecycleState.RtnUnack, AlarmStateMachine.Decide(AlarmLifecycleState.Unack, AlarmLifecycleEvent.OutOfService).To);
        Assert.Equal(AlarmLifecycleState.Normal, AlarmStateMachine.Decide(AlarmLifecycleState.Acked, AlarmLifecycleEvent.OutOfService).To);

        Assert.True(AlarmStateMachine.DecideMode(AlarmEngineMode.Active, AlarmLifecycleEvent.EnterStandby).Allowed);
        Assert.Equal(AlarmEngineMode.Standby, AlarmStateMachine.DecideMode(AlarmEngineMode.Active, AlarmLifecycleEvent.EnterStandby).To);
        Assert.True(AlarmStateMachine.DecideMode(AlarmEngineMode.Standby, AlarmLifecycleEvent.BecomeActive).Allowed);
        Assert.False(AlarmStateMachine.DecideMode(AlarmEngineMode.Active, AlarmLifecycleEvent.BecomeActive).Allowed);

        foreach (var active in new[] { true, false })
            foreach (var acked in new[] { true, false })
            {
                var alarm = new AlarmEvent
                {
                    StartTs = 1,
                    EndTs = active ? null : 2,
                    AckTs = acked ? 3 : null
                };
                Assert.Equal(AlarmStates.Of(alarm), AlarmStateMachine.LifecycleOf(alarm).ToString());
            }
    }

    [Fact]
    public async Task SustainedLoadAndShortExcursion_PreservesEdgesReplaysAfterDropAndKeepsTimersOnTime()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var factory = new Factory(connection);
        await using var runtimeConnection = TestRuntime.Open();
        var runtime = TestRuntime.Factory(runtimeConnection);
        var t0 = ScadaTime.NowMs();
        var shelfUntil = t0 + 1800;
        await using (var db = factory.CreateDbContext())
        {
            await db.Database.EnsureCreatedAsync();
            db.Devices.Add(new Device { Id = 1, Name = "d1" });
            db.Devices.Add(new Device { Id = 2, Name = "d2" });
            db.Tags.Add(new Tag { Id = 6, DeviceId = 2, Name = "暂挂" });
            db.AlarmRules.Add(new AlarmRule { Id = 6, TagId = 6, Type = AlarmRuleType.High, Threshold = 10, Level = AlarmLevel.Warning, Enabled = true });
            await db.SaveChangesAsync();
            db.AlarmShelves.Add(new AlarmShelve { RuleId = 6, Reason = "检修", User = "tester", StartTs = t0, UntilTs = shelfUntil });
            await db.SaveChangesAsync();
        }
        long seededEventId;
        await using (var db = runtime.CreateDbContext())
        {
            var seeded = new AlarmEvent
            {
                RuleId = 6, TagId = 6, DeviceId = 2, Level = AlarmLevel.Warning,
                StartTs = t0 - 10_000, Message = "暂挂报警", Shelved = true
            };
            db.AlarmEvents.Add(seeded);
            await db.SaveChangesAsync();
            seededEventId = seeded.Id;
        }

        var settings = new ScadaSettings
        {
            AlarmFloodThreshold = 2,
            AlarmFloodAutoSuppress = true,
            AlarmFloodFirstOut = true,
            AlarmFloodSuppressMaxLevel = AlarmLevel.Warning
        };
        using var bus = new RealtimeBus(edgeCapacity: 200_000);
        var cache = new RealtimeCache();
        var notifier = new GatedRecorder(gateFirstRaise: true);
        var shelf = new AlarmShelfService(factory, runtime, notifier);
        using var engine = new AlarmEngine(bus, new FullSnapshot(), cache, factory, runtime, notifier,
            NullLogger<AlarmEngine>.Instance, shelf, Options.Create(settings), new AlarmFloodGuard(settings));
        await engine.StartAsync(CancellationToken.None);
        await Task.Delay(150);

        long rawCount = 0;
        var tag10Ts = ScadaTime.NowMs();
        Publish(bus, cache, 10, 15, tag10Ts);
        rawCount++;
        await notifier.FirstRaiseStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

        // 引擎在第一次 raise 外发处被阻塞：同步灌满报警订阅（通道容量 20,000），
        // 并把一次短越限（15 → 0）、三条洪水报警都挤在丢弃窗口内发布。
        var burstTs = ScadaTime.NowMs();
        var noise = 0;
        for (var i = 0; i < RealtimeBus.SubscriberCapacity + 50; i++)
        {
            Publish(bus, cache, 99, ++noise, burstTs + i);
            rawCount++;
        }
        var shortRaiseTs = ScadaTime.NowMs();
        Publish(bus, cache, 2, 15, shortRaiseTs);
        rawCount++;
        var shortRecoverTs = ScadaTime.NowMs() + 1;
        Publish(bus, cache, 2, 0, shortRecoverTs);
        rawCount++;
        var floodTs = ScadaTime.NowMs() + 2;
        Publish(bus, cache, 3, 15, floodTs);
        Publish(bus, cache, 4, 15, floodTs + 1);
        Publish(bus, cache, 5, 15, floodTs + 2);
        rawCount += 3;

        notifier.Release.TrySetResult(true);
        await Task.Delay(25);
        var delayedTs = ScadaTime.NowMs();
        Publish(bus, cache, 1, 15, delayedTs);
        rawCount++;

        // 持续高负载：每 20ms 发布 25 条噪声变化，持续 2.6s；延时报警（1s）与暂挂到期（~1.8s）都在此期间到点。
        var simulator = RunNoiseAsync(bus, cache, 99, noise, TimeSpan.FromMilliseconds(2600), batch: 25, intervalMs: 20);

        await notifier.WaitForAsync(ev =>
            ev.Count(x => x.Action == "raise") == 6
            && ev.Count(x => x.Action == "recover") == 1
            && ev.Count(x => x.Action == "unshelve") == 1
            && ev.Any(x => x.Action == "raise" && x.Alarm.TagId == 1), 30);

        rawCount += await simulator;

        AlarmEngineDiagnostics diagnostics = null!;
        await WaitUntilAsync(() =>
        {
            diagnostics = engine.Diagnostics();
            return diagnostics.EdgeCursor >= diagnostics.EdgeLatest && diagnostics.EdgeLag == 0
                && diagnostics.EdgeLatest >= rawCount;
        }, TimeSpan.FromSeconds(20));

        Assert.True(diagnostics.EdgeJournalEnabled);
        Assert.Equal("alarm-engine", diagnostics.SubscriptionName);
        Assert.Equal(rawCount, diagnostics.EdgeLatest); // 原始状态变化事件数全部进入边沿日志
        Assert.Equal(rawCount, diagnostics.EdgeCursor);
        Assert.True(diagnostics.SubscriptionDropped >= 55, $"订阅拒收量应至少包含 50 条噪声 + 5 条越限/洪水边沿，实际 {diagnostics.SubscriptionDropped}");
        Assert.True(diagnostics.EdgesReplayedAfterDrop > 0);
        Assert.Equal(0, diagnostics.EdgesLost);
        Assert.Equal(0, diagnostics.GapsRecorded);
        Assert.False(diagnostics.OpenGap);
        Assert.True(diagnostics.EdgesProcessed >= rawCount);
        Assert.True(diagnostics.Ticks > 0);
        Assert.False(string.IsNullOrEmpty(diagnostics.LastRoleTransition));
        Assert.True(diagnostics.RoleTransitions >= 1);
        Assert.Contains(diagnostics.SubscriptionName, bus.Subscriptions.Select(x => x.Name));
        Assert.Equal(RealtimeBus.SubscriberCapacity, bus.Subscriptions.Single(x => x.Name == "alarm-engine").Capacity);

        var notifications = notifier.Snapshot();
        Assert.Equal(6, notifications.Count(x => x.Action == "raise"));
        Assert.Equal(1, notifications.Count(x => x.Action == "recover"));
        var unshelve = Assert.Single(notifications, x => x.Action == "unshelve");
        Assert.Equal(seededEventId, unshelve.Alarm.Id);
        Assert.InRange(unshelve.At, shelfUntil, shelfUntil + 1500);

        await engine.StopAsync(CancellationToken.None);

        await using (var db = runtime.CreateDbContext())
        {
            var alarms = await db.AlarmEvents.AsNoTracking().OrderBy(x => x.Id).ToListAsync();
            // 洪水同时会产生一条无测点/无规则的系统级洪水告警（P1-9），这里只核对规则报警记录。
            var fresh = alarms.Where(x => x.RuleId != 6 && x.FloodAreaId == null).ToList();
            Assert.Equal(6, fresh.Count);
            Assert.Equal(new[] { 1, 2, 3, 4, 5, 10 }, fresh.Select(x => x.TagId!.Value).OrderBy(x => x).ToArray());

            var shortAlarm = fresh.Single(x => x.TagId == 2);
            Assert.Equal(shortRaiseTs, shortAlarm.StartTs);
            Assert.Equal(shortRecoverTs, shortAlarm.EndTs);
            Assert.False(shortAlarm.Suppressed);

            var trigger = fresh.Single(x => x.TagId == 10);
            Assert.True(trigger.FirstUp);
            Assert.True(trigger.FirstOut);
            Assert.Null(trigger.EndTs);

            var floodAlarms = fresh.Where(x => x.TagId is 3 or 4 or 5).ToList();
            Assert.Equal(3, floodAlarms.Count);
            Assert.All(floodAlarms, x => Assert.True(x.Suppressed));
            Assert.Equal(3, fresh.Count(x => x.Suppressed));
            Assert.Equal(1, fresh.Count(x => x.FirstUp));
            Assert.Equal(1, fresh.Count(x => x.FirstOut));
            Assert.All(fresh.Where(x => x.TagId is 3 or 4 or 5 or 1), x => Assert.Null(x.EndTs));

            var delayed = fresh.Single(x => x.TagId == 1);
            Assert.Equal(AlarmLevel.Critical, delayed.Level);
            Assert.False(delayed.Suppressed);
            Assert.InRange(delayed.StartTs, delayedTs + 1000, delayedTs + 3000);

            var seededAlarm = alarms.Single(x => x.Id == seededEventId);
            Assert.False(seededAlarm.Shelved);

            var activities = await db.AlarmActivities.AsNoTracking().ToListAsync();
            Assert.Equal(6, activities.Count(x => x.Action == "raise" && fresh.Any(a => a.Id == x.AlarmEventId)));
            Assert.Equal(1, activities.Count(x => x.Action == "recover"));
            Assert.Equal(1, activities.Count(x => x.Action == "firstout"));
            var unshelveActivity = Assert.Single(activities, x => x.Action == "unshelve" && x.AlarmEventId == seededEventId);
            Assert.Equal("暂挂到期自动解除", unshelveActivity.Note);
            Assert.InRange(unshelveActivity.Ts, shelfUntil, shelfUntil + 1500);

            Assert.Empty(await db.AlarmMonitoringGaps.AsNoTracking().ToListAsync());
        }

        await using (var db = factory.CreateDbContext())
        {
            var row = await db.AlarmShelves.AsNoTracking().SingleAsync();
            Assert.NotNull(row.ClearedTs);
            Assert.Equal("system", row.ClearedBy);
        }
    }

    [Fact]
    public async Task EvictedEdgeJournal_RecordsMonitoringGapAndExposesItInDiagnosticsDbAndHealth()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var factory = new Factory(connection);
        await using var runtimeConnection = TestRuntime.Open();
        var runtime = TestRuntime.Factory(runtimeConnection);
        await using (var db = factory.CreateDbContext()) await db.Database.EnsureCreatedAsync();

        using var bus = new RealtimeBus(edgeCapacity: 8);
        var cache = new RealtimeCache();
        var notifier = new GatedRecorder(gateFirstRaise: true);
        using var engine = new AlarmEngine(bus, new GapSnapshot(), cache, factory, runtime, notifier, NullLogger<AlarmEngine>.Instance);
        await engine.StartAsync(CancellationToken.None);
        await Task.Delay(150);

        var tag10Ts = ScadaTime.NowMs();
        Publish(bus, cache, 10, 15, tag10Ts); // 边沿 1：触发第一次 raise，随后引擎被阻塞
        await notifier.FirstRaiseStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

        // 阻塞期间再产生 12 条 tag1 边沿（序号 2..13）；边沿日志容量 8，未消费区段 2..5 被覆盖。
        var firstTag1Ts = ScadaTime.NowMs();
        for (var i = 0; i < 12; i++) Publish(bus, cache, 1, 100 + i, firstTag1Ts + i);
        Assert.Equal(13, bus.EdgeCount);
        Assert.Equal(5, bus.EdgeEvictedThrough);

        notifier.Release.TrySetResult(true);

        AlarmEngineDiagnostics diagnostics = null!;
        await WaitUntilAsync(() =>
        {
            diagnostics = engine.Diagnostics();
            return diagnostics.EdgeCursor >= diagnostics.EdgeLatest && diagnostics.EdgeLatest == 13
                && diagnostics.GapsRecorded == 1 && !diagnostics.OpenGap;
        }, TimeSpan.FromSeconds(15));

        Assert.True(diagnostics.EdgeJournalEnabled);
        Assert.Equal(13, diagnostics.EdgeLatest);
        Assert.Equal(13, diagnostics.EdgeCursor);
        Assert.Equal(4, diagnostics.EdgesLost); // 序号 2..5：13 - 1 条未消费，保留 8 条
        Assert.Equal(1, diagnostics.GapsRecorded);
        Assert.True(diagnostics.LastGapTs > 0);
        Assert.Equal(9, diagnostics.EdgesProcessed); // tag10 + 保留的 8 条边沿
        Assert.False(diagnostics.OpenGap);

        var health = ((IHealthContributor)engine).HealthWarnings().ToList();
        Assert.Contains(health, x => x.Code == "alarm_edge_gap");

        await engine.StopAsync(CancellationToken.None);

        await using (var db = runtime.CreateDbContext())
        {
            var gap = Assert.Single(await db.AlarmMonitoringGaps.AsNoTracking().ToListAsync());
            Assert.Equal(2, gap.FromEdge);
            Assert.Equal(5, gap.ToEdge);
            Assert.Equal(4, gap.LostEdges);
            Assert.Equal(0, gap.SubscriptionDropped);
            Assert.Contains("关键边沿日志", gap.Reason);
            Assert.NotNull(gap.EndTs);
            Assert.Contains("追平", gap.EndNote);
            Assert.Equal("1", gap.AreaIds);

            var alarms = await db.AlarmEvents.AsNoTracking().ToListAsync();
            Assert.Contains(alarms, x => x.RuleId == 10);
            var replayed = Assert.Single(alarms, x => x.RuleId == 1);
            Assert.Equal(firstTag1Ts + 4, replayed.StartTs); // 保留下来的第一条 tag1 边沿是序号 6（value=104）
        }
    }

    private static void Publish(RealtimeBus bus, RealtimeCache cache, int tagId, double value, long ts)
    {
        var tagValue = new TagValue(tagId, value, TagQuality.Good, ts);
        cache.Set(tagValue);
        bus.Publish(tagValue);
    }

    private static async Task<long> RunNoiseAsync(RealtimeBus bus, RealtimeCache cache, int tagId, int startValue, TimeSpan duration, int batch, int intervalMs)
    {
        long published = 0;
        var value = startValue;
        var end = Environment.TickCount64 + (long)duration.TotalMilliseconds;
        while (Environment.TickCount64 < end)
        {
            var ts = ScadaTime.NowMs();
            for (var i = 0; i < batch; i++)
            {
                Publish(bus, cache, tagId, ++value, ts + i);
                published++;
            }
            await Task.Delay(intervalMs);
        }
        return published;
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline) Assert.Fail($"等待条件超时（{timeout.TotalSeconds:0}s）");
            await Task.Delay(20);
        }
    }

    private sealed class Factory(SqliteConnection connection) : IDbContextFactory<ConfigDbContext>
    {
        public ConfigDbContext CreateDbContext() => new(new DbContextOptionsBuilder<ConfigDbContext>().UseSqlite(connection).Options);
    }

    private sealed class GatedRecorder(bool gateFirstRaise) : IAlarmNotifier
    {
        private readonly object _gate = new();
        private readonly List<(string Action, AlarmEvent Alarm, long At)> _events = [];
        private readonly SemaphoreSlim _published = new(0, int.MaxValue);
        private int _gated;

        public TaskCompletionSource<bool> FirstRaiseStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IReadOnlyList<(string Action, AlarmEvent Alarm, long At)> Snapshot()
        {
            lock (_gate) return _events.ToList();
        }

        public async Task PublishAlarmAsync(AlarmEvent alarm, string action, CancellationToken cancellationToken = default)
        {
            if (gateFirstRaise && action == "raise" && Interlocked.Exchange(ref _gated, 1) == 0)
            {
                FirstRaiseStarted.TrySetResult(true);
                await Release.Task.WaitAsync(cancellationToken);
            }
            lock (_gate) _events.Add((action, alarm, ScadaTime.NowMs()));
            _published.Release();
        }

        public async Task WaitForAsync(Func<IReadOnlyList<(string Action, AlarmEvent Alarm, long At)>, bool> predicate, int timeoutSeconds = 20)
        {
            var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
            while (true)
            {
                var snapshot = Snapshot();
                if (predicate(snapshot)) return;
                var remaining = deadline - DateTime.UtcNow;
                if (remaining <= TimeSpan.Zero)
                    Assert.Fail($"等待报警推送超时（{timeoutSeconds}s）。已收到：{string.Join(", ", snapshot.Select(x => $"{x.Action}:tag{x.Alarm.TagId}"))}");
                await _published.WaitAsync(remaining < TimeSpan.FromMilliseconds(200) ? remaining : TimeSpan.FromMilliseconds(200));
            }
        }
    }

    private sealed class FullSnapshot : IConfigSnapshot
    {
        public IReadOnlyList<Device> Devices =>
        [
            new() { Id = 1, AreaId = 1, PollIntervalMs = 100 },
            new() { Id = 2, AreaId = 2, PollIntervalMs = 100 }
        ];

        public IReadOnlyList<Tag> Tags =>
        [
            new() { Id = 1, DeviceId = 1, Name = "延时" },
            new() { Id = 2, DeviceId = 1, Name = "短越限" },
            new() { Id = 3, DeviceId = 1, Name = "洪水1" },
            new() { Id = 4, DeviceId = 1, Name = "洪水2" },
            new() { Id = 5, DeviceId = 1, Name = "洪水3" },
            new() { Id = 6, DeviceId = 2, Name = "暂挂" },
            new() { Id = 10, DeviceId = 1, Name = "触发" },
            new() { Id = 99, DeviceId = 1, Name = "噪声" }
        ];

        public IReadOnlyList<AlarmRule> AlarmRules =>
        [
            new() { Id = 1, TagId = 1, Type = AlarmRuleType.High, Threshold = 10, Level = AlarmLevel.Critical, DelaySec = 1, Enabled = true },
            new() { Id = 2, TagId = 2, Type = AlarmRuleType.High, Threshold = 10, Level = AlarmLevel.Warning, Enabled = true },
            new() { Id = 3, TagId = 3, Type = AlarmRuleType.High, Threshold = 10, Level = AlarmLevel.Warning, Enabled = true },
            new() { Id = 4, TagId = 4, Type = AlarmRuleType.High, Threshold = 10, Level = AlarmLevel.Warning, Enabled = true },
            new() { Id = 5, TagId = 5, Type = AlarmRuleType.High, Threshold = 10, Level = AlarmLevel.Warning, Enabled = true },
            new() { Id = 6, TagId = 6, Type = AlarmRuleType.High, Threshold = 10, Level = AlarmLevel.Warning, Enabled = true },
            new() { Id = 10, TagId = 10, Type = AlarmRuleType.High, Threshold = 10, Level = AlarmLevel.Warning, Enabled = true }
        ];

        public int Version => 1;
        public long LoadedAt => 0;
        public Task ReloadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public bool TryGetTag(int id, out Tag tag) => (tag = Tags.FirstOrDefault(x => x.Id == id)!) is not null;
        public bool TryGetDevice(int id, out Device device) => (device = Devices.FirstOrDefault(x => x.Id == id)!) is not null;
    }

    private sealed class GapSnapshot : IConfigSnapshot
    {
        public IReadOnlyList<Device> Devices => [new() { Id = 1, AreaId = 1, PollIntervalMs = 100 }];
        public IReadOnlyList<Tag> Tags =>
        [
            new() { Id = 1, DeviceId = 1, Name = "边沿丢失" },
            new() { Id = 10, DeviceId = 1, Name = "触发" }
        ];
        public IReadOnlyList<AlarmRule> AlarmRules =>
        [
            new() { Id = 1, TagId = 1, Type = AlarmRuleType.High, Threshold = 10, Level = AlarmLevel.Warning, Enabled = true },
            new() { Id = 10, TagId = 10, Type = AlarmRuleType.High, Threshold = 10, Level = AlarmLevel.Warning, Enabled = true }
        ];
        public int Version => 1;
        public long LoadedAt => 0;
        public Task ReloadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public bool TryGetTag(int id, out Tag tag) => (tag = Tags.FirstOrDefault(x => x.Id == id)!) is not null;
        public bool TryGetDevice(int id, out Device device) => (device = Devices.FirstOrDefault(x => x.Id == id)!) is not null;
    }
}
