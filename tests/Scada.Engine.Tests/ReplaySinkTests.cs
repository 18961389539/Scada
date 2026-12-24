using System.Collections.Concurrent;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Replay;
using Scada.Data;
using Scada.Engine.Alarms;
using Scada.Engine.Realtime;

namespace Scada.Engine.Tests;

public sealed class ReplaySinkTests
{
    [Fact]
    public async Task AlarmEngineRecordsRaiseAndRecoverToReplaySinkAfterPersistence()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
        var factory = new Factory(connection);
        await using var runtimeConnection = TestRuntime.Open(); var runtime = TestRuntime.Factory(runtimeConnection);
        await using (var db = factory.CreateDbContext()) await db.Database.EnsureCreatedAsync();
        using var bus = new RealtimeBus();
        var cache = new RealtimeCache();
        var sink = new CaptureSink();
        using var engine = new AlarmEngine(bus, new Snapshot(), cache, factory, runtime, new NoopNotifier(),
            NullLogger<AlarmEngine>.Instance, replaySink: sink);
        await engine.StartAsync(default);

        var first = new TagValue(1, 15, TagQuality.Good, ScadaTime.NowMs());
        cache.Set(first); bus.Publish(first);
        var raised = await sink.Raised.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("raise", raised.Kind);
        Assert.Equal(1, raised.RuleId);
        Assert.Equal(15, raised.Value);

        await Task.Delay(350);
        var second = new TagValue(1, 5, TagQuality.Good, ScadaTime.NowMs());
        cache.Set(second); bus.Publish(second);
        var recovered = await sink.Recovered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("recover", recovered.Kind);
        Assert.Equal(5, recovered.Value);
        await engine.StopAsync(default);

        await using var check = runtime.CreateDbContext();
        Assert.Equal(1, await check.AlarmEvents.CountAsync(x => x.RuleId == 1 && x.EndTs != null));
        Assert.Contains(sink.Events, x => x.Kind == "raise");
        Assert.Contains(sink.Events, x => x.Kind == "recover");
    }

    private sealed class CaptureSink : IReplayEventSink
    {
        public ConcurrentQueue<ReplayAlarmEvent> Events { get; } = new();
        public TaskCompletionSource<ReplayAlarmEvent> Raised { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<ReplayAlarmEvent> Recovered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void RecordAlarm(ReplayAlarmEvent alarm)
        {
            Events.Enqueue(alarm);
            if (alarm.Kind == "raise") Raised.TrySetResult(alarm);
            if (alarm.Kind == "recover") Recovered.TrySetResult(alarm);
        }
        public void RecordCalculation(ReplayCalcSample sample) { }
    }

    private sealed class Factory(SqliteConnection connection) : IDbContextFactory<ConfigDbContext>
    {
        public ConfigDbContext CreateDbContext() => new(new DbContextOptionsBuilder<ConfigDbContext>().UseSqlite(connection).Options);
    }
    private sealed class NoopNotifier : IAlarmNotifier
    {
        public Task PublishAlarmAsync(AlarmEvent alarm, string action, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
    private sealed class Snapshot : IConfigSnapshot
    {
        public IReadOnlyList<Device> Devices => [new() { Id = 1, PollIntervalMs = 100 }];
        public IReadOnlyList<Tag> Tags => [new() { Id = 1, DeviceId = 1, Name = "温度" }];
        public IReadOnlyList<AlarmRule> AlarmRules => [new() { Id = 1, TagId = 1, Type = AlarmRuleType.High, Threshold = 10, Enabled = true }];
        public int Version => 1; public long LoadedAt => 0;
        public Task ReloadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public bool TryGetTag(int id, out Tag tag) { tag = Tags[0]; return id == 1; }
        public bool TryGetDevice(int id, out Device device) { device = Devices[0]; return id == 1; }
    }
}
