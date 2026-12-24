using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Data.Sqlite;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Observability;
using Scada.Core.Options;
using Scada.Core.Security;
using Scada.Core.Scripting;
using Scada.Data;
using Scada.Engine.Alarms;
using Scada.Engine.Calculations;
using Scada.Engine.Realtime;

namespace Scada.Engine.Tests;

public sealed class StateMachineEngineTests
{
    [Fact]
    public void SixStateMachinesExposeNonEmptyRejectCodesAndRejectOrderingViolations()
    {
        Assert.Equal(6, StateMachineCatalog.All.Count);
        foreach (var machine in StateMachineCatalog.All)
        {
            Assert.NotEmpty(machine.States);
            Assert.NotEmpty(machine.Events);
            Assert.NotEmpty(machine.Transitions);
            Assert.NotEmpty(machine.Rejects);
            Assert.All(machine.Rejects, reject => Assert.False(string.IsNullOrWhiteSpace(reject.Code)));
            foreach (var row in machine.Transitions.Where(x => !x.Allowed))
                Assert.False(string.IsNullOrWhiteSpace(row.RejectCode), $"{machine.Name}:{row.Event}:{row.From}->{row.To}");
        }

        Assert.Equal(AlarmStateMachine.AlreadyActiveCode,
            AlarmStateMachine.Decide(AlarmLifecycleState.Unack, AlarmLifecycleEvent.Raise).RejectCode);
        Assert.Equal("control.command.result_unknown",
            ControlCommandStateMachine.Decide(LocalControlState.Unknown, LocalControlEvent.Complete).Reject!.Code);
        Assert.Equal("command_not_executable",
            GatewayCommandStateMachine.Decide(GatewayCommandState.Completed, GatewayCommandEvent.Authorize).Reject!.Code);
        Assert.Equal("project.publish.already_published",
            ProjectPublishStateMachine.Decide(ProjectPublishState.Published, ProjectPublishEvent.RuntimeFailed).Reject!.Code);
        Assert.Equal(ProjectPublishState.ScenariosPassed,
            ProjectPublishStateMachine.Decide(ProjectPublishState.Failed, ProjectPublishEvent.Retry).To);
        Assert.Equal("project.publish.runtime_failed", ProjectPublishStateMachine.ErrorCodeForStage("runtime"));
        Assert.Equal("control.command.in_progress",
            ControlCommandStateMachine.Decide(LocalControlState.Running, LocalControlEvent.Replay).Reject!.Code);
        Assert.Equal("script.task.stale_result",
            ScriptTaskStateMachine.Decide(ScriptTaskState.Completed, ScriptTaskEvent.LateComplete).Reject!.Code);
    }

    [Fact]
    public async Task AlarmAckDuplicateKeepsFirstConfirmationAndPersistsCorrelation()
    {
        await using var connection = TestRuntime.Open();
        var runtime = TestRuntime.Factory(connection);
        int alarmId;
        await using (var db = runtime.CreateDbContext())
        {
            var alarm = new AlarmEvent
            {
                TagId = 1, DeviceId = 1, Message = "超温", StartTs = ScadaTime.NowMs(),
                Level = AlarmLevel.Warning
            };
            db.AlarmEvents.Add(alarm);
            await db.SaveChangesAsync();
            alarmId = alarm.Id;
        }

        var service = new AlarmService(runtime, new NoopNotifier());
        var correlationId = "alarm-corr-" + Guid.NewGuid().ToString("N");
        using var scope = CorrelationContext.With(correlationId);
        var first = await service.AckAsync(alarmId, "operator-a", "首次确认");
        Assert.NotNull(first);
        var firstTs = first!.AckTs;
        var second = await service.AckAsync(alarmId, "operator-b", "补充说明");
        Assert.NotNull(second);
        Assert.Equal("operator-a", second!.AckUser);
        Assert.Equal(firstTs, second.AckTs);
        Assert.NotNull(await service.AddNoteAsync(alarmId, "operator-b", "补充备注"));

        await using var verify = runtime.CreateDbContext();
        var activities = await verify.AlarmActivities.AsNoTracking().Where(x => x.AlarmEventId == alarmId).OrderBy(x => x.Id).ToListAsync();
        Assert.Equal(3, activities.Count);
        Assert.Single(activities, x => x.Action == "ack");
        Assert.Equal(2, activities.Count(x => x.Action == "comment"));
        Assert.All(activities, x => Assert.Equal(correlationId, x.CorrelationId));
        var logs = await verify.OperationLogs.AsNoTracking().Where(x => x.TargetType == "AlarmEvent" && x.TargetId == alarmId.ToString()).ToListAsync();
        Assert.Single(logs);
        Assert.Equal(correlationId, logs[0].CorrelationId);
    }

    [Fact]
    public async Task ScriptTaskStateAndCorrelationSurviveRestartAndStaleRunningBecomesFailed()
    {
        var path = Path.Combine(Path.GetTempPath(), "calc-state-" + Guid.NewGuid().ToString("N") + ".db");
        var factory = new CalcJobTests.FileFactory(path);
        var scriptSpans = new ConcurrentBag<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == ScadaTelemetry.ScriptSourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                if (activity.OperationName.StartsWith("script.task.", StringComparison.Ordinal)) scriptSpans.Add(activity);
            }
        };
        ActivitySource.AddActivityListener(listener);
        await using var runtimeConnection = TestRuntime.Open();
        var runtime = TestRuntime.Factory(runtimeConnection);
        try
        {
            await using (var db = factory.CreateDbContext())
            {
                await db.Database.EnsureCreatedAsync();
                db.Devices.Add(new Device { Id = 7, Name = "plc", AreaId = Area.DefaultId });
                db.Tags.Add(new Tag { Id = 1, DeviceId = 7, Name = "input" });
                await db.SaveChangesAsync();
            }
            var cache = new RealtimeCache();
            using var bus = new RealtimeBus();
            var settings = Options.Create(new ScadaSettings { ShiftTimeZone = "UTC", CalcStatePersistSec = 3600 });
            CalcJobEngine CreateEngine() => new(factory, new CalcJobTests.Snapshot(), cache, bus, new NullWriter(),
                settings, NullLogger<CalcJobEngine>.Instance, runtime);

            using var engine = CreateEngine();
            var configuration = new CalcJobConfiguration(factory, runtime, engine);
            var draft = await configuration.SaveAsync(null,
                new("state-machine-script", CalcJobKind.Script, Script: "@answer = #1 * 2;", ReadTags: "1", IntervalMs: 1000),
                1, "admin", default);
            await configuration.PublishAsync(draft.Id, draft.Revision, 1, "admin", default);
            var now = ScadaTime.NowMs();
            cache.Set(new TagValue(1, 21, TagQuality.Good, now));
            await engine.TickAsync(now);
            await engine.WaitForScriptsAsync();
            var first = Assert.Single(await engine.StatusAsync());
            Assert.Equal(ScriptTaskState.Completed, first.TaskState);
            Assert.Equal(ScriptTerminationReasons.Completed, first.LastTerminationReason);
            Assert.Null(first.ErrorCode);
            Assert.False(string.IsNullOrWhiteSpace(first.CorrelationId));
            Assert.Equal(42, first.Values["answer"]);
            var taskSpan = Assert.Single(scriptSpans, x => x.OperationName == "script.task.expression"
                && Equals(x.GetTagItem("scada.job_id"), draft.Id));
            Assert.Equal(first.CorrelationId, taskSpan.GetTagItem("scada.correlation_id"));

            await using (var db = runtime.CreateDbContext())
            {
                var saved = await db.CalcJobStates.AsNoTracking().SingleAsync(x => x.JobId == draft.Id);
                Assert.Equal(nameof(ScriptTaskState.Completed), saved.TaskState);
                Assert.Equal(first.CorrelationId, saved.CorrelationId);
                Assert.Null(saved.ErrorCode);
            }

            using (var restarted = CreateEngine())
            {
                Assert.True(await restarted.AcknowledgeWritesAsync(draft.Id));
                var recovered = Assert.Single(await restarted.StatusAsync());
                Assert.Equal(ScriptTaskState.Completed, recovered.TaskState);
                Assert.Equal(ScriptTerminationReasons.Completed, recovered.LastTerminationReason);
                Assert.Equal(first.CorrelationId, recovered.CorrelationId);
            }

            cache.Set(new TagValue(1, 0, TagQuality.Bad, now + 1500));
            using (var failing = CreateEngine())
            {
                await failing.TickAsync(now + 2000);
                await failing.WaitForScriptsAsync();
                var failed = Assert.Single(await failing.StatusAsync());
                Assert.Equal(ScriptTaskState.Failed, failed.TaskState);
                Assert.Equal("script.error", failed.ErrorCode);
                Assert.Equal(ScriptTerminationReasons.ScriptError, failed.LastTerminationReason);
                Assert.False(string.IsNullOrWhiteSpace(failed.LastError));
            }

            await using (var db = runtime.CreateDbContext())
            {
                await db.CalcJobStates.Where(x => x.JobId == draft.Id).ExecuteUpdateAsync(set => set
                    .SetProperty(x => x.TaskState, nameof(ScriptTaskState.Running))
                    .SetProperty(x => x.CorrelationId, "stale-run-corr")
                    .SetProperty(x => x.ErrorCode, (string?)null)
                    .SetProperty(x => x.LastTerminationReason, (string?)null));
            }
            using (var afterCrash = CreateEngine())
            {
                Assert.True(await afterCrash.AcknowledgeWritesAsync(draft.Id));
                var recovered = Assert.Single(await afterCrash.StatusAsync());
                Assert.Equal(ScriptTaskState.Failed, recovered.TaskState);
                Assert.Equal(ScriptTerminationReasons.WorkerExited, recovered.LastTerminationReason);
                Assert.Equal("script.worker_exited", recovered.ErrorCode);
                Assert.Equal("stale-run-corr", recovered.CorrelationId);
            }
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { File.Delete(path); } catch { }
        }
    }

    [Fact]
    public async Task AlarmEngineIgnoresOutOfOrderRecoverAndKeepsSingleActiveAlarm()
    {
        await using var configConnection = TestRuntime.Open();
        var configFactory = new ConfigFactory(configConnection);
        var device = new Device { Id = 1, Name = "泵", AreaId = Area.DefaultId, PollIntervalMs = 100, Enabled = true };
        var tag = new Tag { Id = 10, DeviceId = 1, Name = "压力", Kind = TagKind.Physical, DataType = TagDataType.Float };
        var rule = new AlarmRule { Id = 1, TagId = 10, Type = AlarmRuleType.High, Threshold = 10, Level = AlarmLevel.Warning, Enabled = true };
        await using (var db = configFactory.CreateDbContext())
        {
            await db.Database.EnsureCreatedAsync();
            db.Devices.Add(device); db.Tags.Add(tag); db.AlarmRules.Add(rule);
            await db.SaveChangesAsync();
        }
        await using var runtimeConnection = TestRuntime.Open();
        var runtime = TestRuntime.Factory(runtimeConnection);
        using var bus = new RealtimeBus();
        var cache = new RealtimeCache();
        using var engine = new AlarmEngine(bus, new AlarmSnapshot(device, tag, rule), cache, configFactory, runtime,
            new NoopNotifier(), NullLogger<AlarmEngine>.Instance, options: Options.Create(new ScadaSettings()));
        await engine.StartAsync(CancellationToken.None);
        try
        {
            await WaitUntilAsync(async () => await CountAlarmsAsync(runtime) == 0 && engine.Diagnostics().EdgeCursor >= engine.Diagnostics().EdgeLatest);
            var baseTs = ScadaTime.NowMs() + 100;
            var high = new TagValue(10, 15, TagQuality.Good, baseTs);
            cache.Set(high); bus.Publish(high);
            await WaitUntilAsync(async () => await CountAlarmsAsync(runtime) == 1);
            var cursor = engine.Diagnostics().EdgeCursor;
            var staleRecover = new TagValue(10, 0, TagQuality.Good, baseTs - 50);
            cache.Set(staleRecover); bus.Publish(staleRecover);
            await WaitUntilAsync(() => Task.FromResult(engine.Diagnostics().EdgeCursor > cursor));
            await Task.Delay(100);

            await using var check = await runtime.CreateDbContextAsync();
            var alarm = await check.AlarmEvents.AsNoTracking().SingleAsync();
            Assert.Null(alarm.EndTs);
            Assert.Equal(baseTs, alarm.StartTs);
            Assert.Single(await check.AlarmActivities.AsNoTracking().Where(x => x.AlarmEventId == alarm.Id).ToListAsync(), x => x.Action == "raise");
        }
        finally { await engine.StopAsync(CancellationToken.None); }
    }

    private static async Task<int> CountAlarmsAsync(IDbContextFactory<RuntimeDbContext> runtime)
    {
        await using var db = await runtime.CreateDbContextAsync();
        return await db.AlarmEvents.CountAsync();
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            if (await condition()) return;
            await Task.Delay(25);
        }
        Assert.True(await condition(), "条件未在 5 秒内满足");
    }

    private sealed class ConfigFactory(SqliteConnection connection) : IDbContextFactory<ConfigDbContext>
    {
        public ConfigDbContext CreateDbContext() =>
            new(new DbContextOptionsBuilder<ConfigDbContext>().UseSqlite(connection).Options);
    }

    private sealed class AlarmSnapshot(Device device, Tag tag, AlarmRule rule) : IConfigSnapshot
    {
        public IReadOnlyList<Device> Devices { get; } = [device];
        public IReadOnlyList<Tag> Tags { get; } = [tag];
        public IReadOnlyList<AlarmRule> AlarmRules { get; } = [rule];
        public int Version => 1;
        public long LoadedAt => 0;
        public Task ReloadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public bool TryGetTag(int id, out Tag value)
        {
            value = id == tag.Id ? tag : null!;
            return value is not null;
        }
        public bool TryGetDevice(int id, out Device value)
        {
            value = id == device.Id ? device : null!;
            return value is not null;
        }
    }

    private sealed class NullWriter : ICalcTagWriter
    {
        public Task<string?> CheckIdentityAsync(CalcJob job, IReadOnlyCollection<int> writeTags, CancellationToken ct) => Task.FromResult<string?>(null);
        public Task<CalcWriteResult> WriteAsync(CalcJob job, int tagId, double value, Guid commandId, CancellationToken ct) =>
            Task.FromResult(new CalcWriteResult(true));
    }

    private sealed class NoopNotifier : IAlarmNotifier
    {
        public Task PublishAlarmAsync(AlarmEvent alarm, string action, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
