using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Core.Security;
using Scada.Data;
using Scada.Engine.Alarms;
using Scada.Engine.Notifications;
using Scada.Engine.Realtime;

namespace Scada.Engine.Tests;

/// <summary>
/// P1-9 报警完整状态机验收：统一 9 态、确认人/时间/处理说明、升级、人工抑制、设备维护自动屏蔽、
/// 报警合并、洪水系统级告警、恢复后完整历史与声音灯光策略边界。
/// </summary>
public sealed class AlarmCompleteStateMachineTests
{
    [Fact]
    public void UnifiedStateMachineDefinesNineStatesAndCompleteTransitions()
    {
        Assert.Equal(new[]
        {
            "Normal", "Active", "Acknowledged", "Shelved", "Suppressed",
            "OutOfService", "Returned", "Escalated", "Closed"
        }, Enum.GetNames<AlarmStatus>());

        // 9 态 × 全部事件都有显式转换行；拒绝行必须带稳定拒绝码。
        foreach (var state in Enum.GetValues<AlarmStatus>())
        foreach (var evt in Enum.GetValues<AlarmLifecycleEvent>())
        {
            var rows = AlarmStateMachine.UnifiedTable.Where(x => x.Scope == "alarm-unified" && x.From == state.ToString() && x.Event == evt).ToList();
            var row = Assert.Single(rows);
            if (!row.Allowed) Assert.False(string.IsNullOrWhiteSpace(row.RejectCode));
        }
        Assert.Contains("Active", AlarmStateMachine.States);
        Assert.Contains("Escalated", AlarmStateMachine.States);
        Assert.Contains(AlarmStateMachine.Transitions, x => x.Scope == "alarm-unified" && x.Event == "Escalate" && x.From == "Active" && x.To == "Escalated");

        // 状态投影：字段单一来源。
        Assert.Equal(AlarmStatus.Active, AlarmStateMachine.StatusOf(new AlarmEvent { StartTs = 1 }));
        Assert.Equal(AlarmStatus.Acknowledged, AlarmStateMachine.StatusOf(new AlarmEvent { StartTs = 1, AckTs = 2 }));
        Assert.Equal(AlarmStatus.Escalated, AlarmStateMachine.StatusOf(new AlarmEvent { StartTs = 1, Escalated = true }));
        Assert.Equal(AlarmStatus.Shelved, AlarmStateMachine.StatusOf(new AlarmEvent { StartTs = 1, Shelved = true }));
        Assert.Equal(AlarmStatus.Suppressed, AlarmStateMachine.StatusOf(new AlarmEvent { StartTs = 1, Suppressed = true }));
        Assert.Equal(AlarmStatus.Returned, AlarmStateMachine.StatusOf(new AlarmEvent { StartTs = 1, EndTs = 3 }));
        Assert.Equal(AlarmStatus.OutOfService, AlarmStateMachine.StatusOf(new AlarmEvent { StartTs = 1, EndTs = 3, OutOfService = true }));
        Assert.Equal(AlarmStatus.Closed, AlarmStateMachine.StatusOf(new AlarmEvent { StartTs = 1, EndTs = 3, AckTs = 4 }));
        Assert.Equal(AlarmStatus.Closed, AlarmStateMachine.StatusOf(new AlarmEvent { StartTs = 1, EndTs = 3, AckTs = 4, OutOfService = true }));

        // 关键转换与拒绝码。
        Assert.Equal(AlarmStatus.Active, AlarmStateMachine.DecideStatus(AlarmStatus.Normal, AlarmLifecycleEvent.Raise).To);
        Assert.Equal(AlarmStatus.Acknowledged, AlarmStateMachine.DecideStatus(AlarmStatus.Active, AlarmLifecycleEvent.Ack).To);
        Assert.Equal(AlarmStatus.Escalated, AlarmStateMachine.DecideStatus(AlarmStatus.Active, AlarmLifecycleEvent.Escalate).To);
        Assert.Equal(AlarmStatus.Acknowledged, AlarmStateMachine.DecideStatus(AlarmStatus.Escalated, AlarmLifecycleEvent.Ack).To);
        Assert.Equal(AlarmStatus.Suppressed, AlarmStateMachine.DecideStatus(AlarmStatus.Active, AlarmLifecycleEvent.Suppress).To);
        Assert.Equal(AlarmStatus.Active, AlarmStateMachine.DecideStatus(AlarmStatus.Suppressed, AlarmLifecycleEvent.Unsuppress).To);
        Assert.Equal(AlarmStatus.Acknowledged, AlarmStateMachine.DecideStatus(AlarmStatus.Suppressed, AlarmLifecycleEvent.Unsuppress, acknowledged: true).To);
        Assert.Equal(AlarmStatus.Acknowledged, AlarmStateMachine.DecideStatus(AlarmStatus.Shelved, AlarmLifecycleEvent.Unshelve, acknowledged: true).To);
        Assert.Equal(AlarmStatus.Returned, AlarmStateMachine.DecideStatus(AlarmStatus.Active, AlarmLifecycleEvent.Recover).To);
        Assert.Equal(AlarmStatus.Closed, AlarmStateMachine.DecideStatus(AlarmStatus.Acknowledged, AlarmLifecycleEvent.Recover).To);
        Assert.Equal(AlarmStatus.Closed, AlarmStateMachine.DecideStatus(AlarmStatus.Returned, AlarmLifecycleEvent.Ack).To);
        Assert.Equal(AlarmStatus.Closed, AlarmStateMachine.DecideStatus(AlarmStatus.OutOfService, AlarmLifecycleEvent.Ack).To);
        Assert.Equal(AlarmStatus.OutOfService, AlarmStateMachine.DecideStatus(AlarmStatus.Active, AlarmLifecycleEvent.OutOfService).To);
        Assert.Equal(AlarmStateMachine.AlreadyAcknowledgedCode, AlarmStateMachine.DecideStatus(AlarmStatus.Acknowledged, AlarmLifecycleEvent.Escalate).RejectCode);
        Assert.Equal(AlarmStateMachine.EscalationBlockedCode, AlarmStateMachine.DecideStatus(AlarmStatus.Suppressed, AlarmLifecycleEvent.Escalate).RejectCode);
        Assert.Equal(AlarmStateMachine.NotCloseReadyCode, AlarmStateMachine.DecideStatus(AlarmStatus.Active, AlarmLifecycleEvent.Close).RejectCode);
        Assert.Equal(AlarmStateMachine.AlreadyActiveCode, AlarmStateMachine.DecideStatus(AlarmStatus.Active, AlarmLifecycleEvent.Raise).RejectCode);
        Assert.Equal(AlarmStatus.Active, AlarmStateMachine.DecideStatus(AlarmStatus.Closed, AlarmLifecycleEvent.Raise).To);
    }

    [Fact]
    public async Task AlarmServiceSuppressUnsuppressEscalateAckAndHistoryKeepOperatorTimeAndNote()
    {
        await using var connection = TestRuntime.Open();
        var runtime = TestRuntime.Factory(connection);
        var notifier = new RecordingNotifier();
        var service = new AlarmService(runtime, notifier);
        int id;
        await using (var db = await runtime.CreateDbContextAsync())
        {
            var seed = new AlarmEvent
            {
                TagId = 1, DeviceId = 1, RuleId = 1, Level = AlarmLevel.Critical,
                StartTs = 1_000, Message = "反应釜超温"
            };
            db.AlarmEvents.Add(seed);
            await db.SaveChangesAsync();
            id = seed.Id;
        }

        // 人工抑制：必须填写原因，记录抑制人/来源/到期时间、时间线与发件箱。
        var missingReason = await service.SuppressAsync(id, "op1", "  ", 30);
        Assert.False(missingReason.Success);
        Assert.Equal("alarm.suppress_reason_required", missingReason.RejectCode);

        var suppressed = await service.SuppressAsync(id, "op1", "计划检修旁路", 30);
        Assert.True(suppressed.Success, suppressed.Error);
        var alarm = suppressed.Alarm!;
        Assert.True(alarm.Suppressed);
        Assert.Equal("Manual", alarm.SuppressSource);
        Assert.Equal("op1", alarm.SuppressedBy);
        Assert.Equal("计划检修旁路", alarm.SuppressReason);
        Assert.NotNull(alarm.SuppressedTs);
        Assert.NotNull(alarm.SuppressUntilTs);
        Assert.Equal(AlarmStatus.Suppressed, AlarmStateMachine.StatusOf(alarm));
        Assert.False(AlarmStates.Annunciated(alarm));
        Assert.Contains(notifier.Items, x => x.Action == "suppress" && x.Alarm.Id == id);

        await using (var db = await runtime.CreateDbContextAsync())
        {
            Assert.True(await db.AlarmEventOutbox.AnyAsync(x => x.AlarmEventId == id && x.Action == "suppress"));
            Assert.Contains(await db.AlarmActivities.Where(x => x.AlarmEventId == id).ToListAsync(),
                x => x.Action == "suppress" && x.User == "op1" && x.Note!.Contains("计划检修旁路"));
            Assert.Contains(await db.OperationLogs.ToListAsync(), x => x.Action == $"报警抑制 #{id}" && x.UserName == "op1");
        }

        var unsuppressed = await service.UnsuppressAsync(id, "op2", "检修完成恢复监视");
        Assert.True(unsuppressed.Success);
        Assert.False(unsuppressed.Alarm!.Suppressed);
        Assert.Null(unsuppressed.Alarm.SuppressSource);
        Assert.Equal(AlarmStatus.Active, AlarmStateMachine.StatusOf(unsuppressed.Alarm));
        Assert.True(AlarmStates.Annunciated(unsuppressed.Alarm));

        // 人工升级：进入 Escalated，记录升级次数与操作者，重复升级累加次数。
        var escalated = await service.EscalateAsync(id, "op2", "联系值班长");
        Assert.True(escalated.Success, escalated.Error);
        Assert.True(escalated.Alarm!.Escalated);
        Assert.Equal(1, escalated.Alarm.EscalationCount);
        Assert.NotNull(escalated.Alarm.EscalatedTs);
        Assert.Equal(AlarmStatus.Escalated, AlarmStateMachine.StatusOf(escalated.Alarm));
        Assert.Contains(notifier.Items, x => x.Action == "escalate" && x.Alarm.Id == id);

        // 人工确认：记录确认人、确认时间与处理说明；确认后不再允许升级。
        var acked = await service.AckAsync(id, "op3", "已到现场处理并关闭旁路");
        Assert.NotNull(acked);
        Assert.Equal("op3", acked!.AckUser);
        Assert.NotNull(acked.AckTs);
        Assert.Equal("已到现场处理并关闭旁路", acked.AckNote);
        Assert.Equal(AlarmStatus.Acknowledged, AlarmStateMachine.StatusOf(acked));
        Assert.False((await service.EscalateAsync(id, "op3", "迟到升级")).Success);
        Assert.Equal(1, (await LoadAlarmAsync(runtime, id)).EscalationCount);

        // 恢复后进入 Closed；按历史窗口查询能拿到完整记录、确认信息、处理说明与时间线。
        await using (var db = await runtime.CreateDbContextAsync())
        {
            var row = await db.AlarmEvents.SingleAsync(x => x.Id == id);
            row.EndTs = acked.AckTs + 100;
            row.EndReason = "温度恢复";
            await db.SaveChangesAsync();
        }
        var recovered = await LoadAlarmAsync(runtime, id);
        Assert.Equal(AlarmStatus.Closed, AlarmStateMachine.StatusOf(recovered));
        var history = await service.QueryAsync(recovered.StartTs - 1, recovered.EndTs + 1, activeOnly: false,
            filter: new AlarmQueryFilter(State: AlarmListState.Closed));
        var rowInHistory = Assert.Single(history, x => x.Id == id);
        Assert.Equal("op3", rowInHistory.AckUser);
        Assert.Equal("已到现场处理并关闭旁路", rowInHistory.AckNote);
        Assert.NotNull(rowInHistory.EndTs);
        var timeline = await service.TimelineAsync(id);
        Assert.NotNull(timeline);
        var actions = timeline!.Value.Activities.Select(x => x.Action).ToList();
        Assert.Contains("suppress", actions);
        Assert.Contains("unsuppress", actions);
        Assert.Contains("escalate", actions);
        Assert.Contains("ack", actions);
        Assert.True(timeline.Value.Activities.Where(x => x.Action is "ack" or "suppress" or "unsuppress" or "escalate")
            .All(x => !string.IsNullOrWhiteSpace(x.User) && x.Ts > 0));
    }

    [Fact]
    public async Task DuplicateDeviceOfflineRaiseMergesIntoOneOpenRecordAndRecoveryClosesIt()
    {
        await using var connection = TestRuntime.Open();
        var runtime = TestRuntime.Factory(connection);
        var notifier = new RecordingNotifier();
        var sink = new AlarmSink(runtime, notifier, NullLogger<AlarmSink>.Instance);
        var device = new Device { Id = 9, Name = "1#泵", AreaId = 1 };
        var ts = ScadaTime.NowMs();
        var first = await sink.RaiseDeviceOfflineAsync(device, "通信超时", ts);
        var second = await sink.RaiseDeviceOfflineAsync(device, "通信超时", ts + 100);
        var third = await sink.RaiseDeviceOfflineAsync(device, "仍离线", ts + 200);
        Assert.Equal(first, second);
        Assert.Equal(first, third);
        await using (var db = await runtime.CreateDbContextAsync())
        {
            var only = Assert.Single(await db.AlarmEvents.ToListAsync());
            Assert.Equal(first, only.Id);
            Assert.Equal(2, only.MergedCount);
            Assert.Null(only.EndTs);
            Assert.Equal(2, await db.AlarmActivities.CountAsync(x => x.AlarmEventId == first && x.Action == "merge"));
        }
        await sink.RecoverDeviceOfflineAsync(first, ts + 500);
        var recovered = await LoadAlarmAsync(runtime, first);
        Assert.NotNull(recovered.EndTs);
        Assert.Equal(AlarmStatus.Returned, AlarmStateMachine.StatusOf(recovered));
        var reopened = await sink.RaiseDeviceOfflineAsync(device, "再次离线", ts + 1_000);
        Assert.NotEqual(first, reopened);
        await using (var db = await runtime.CreateDbContextAsync())
            Assert.Equal(2, await db.AlarmEvents.CountAsync()); // 恢复后再次离线才新建第二条历史记录
    }

    [Fact]
    public async Task MaintenanceWorkOrderAutoSuppressesAndReleasesAlarm()
    {
        var root = Path.Combine(Path.GetTempPath(), "scada-alarm-p9-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var configPath = Path.Combine(root, "config.db");
        try
        {
            await using var runtimeConnection = TestRuntime.Open();
            var runtime = TestRuntime.Factory(runtimeConnection);
            var config = new ConfigFileFactory(configPath);
            var ts = ScadaTime.NowMs();
            await using (var db = config.CreateDbContext())
            {
                await db.Database.EnsureCreatedAsync();
                db.Devices.Add(new Device { Id = 1, Name = "1#炉", AreaId = 1 });
                db.Tags.Add(new Tag { Id = 1, DeviceId = 1, Name = "炉温" });
                db.AlarmRules.Add(new AlarmRule { Id = 1, TagId = 1, Type = AlarmRuleType.High, Threshold = 10, Level = AlarmLevel.Warning, Enabled = true });
                db.MaintenanceWorkOrders.Add(new MaintenanceWorkOrder
                {
                    Number = "WO-9001", Title = "更换热电偶", DeviceId = 1, AreaId = 1,
                    Status = WorkOrderStatus.InProgress, StartedTs = ts, CreatedTs = ts, UpdatedTs = ts
                });
                await db.SaveChangesAsync();
            }

            using var bus = new RealtimeBus();
            var cache = new RealtimeCache();
            var notifier = new RecordingNotifier();
            using var engine = new AlarmEngine(bus, new OneTagSnapshot(), cache, config, runtime, notifier,
                NullLogger<AlarmEngine>.Instance, options: Options.Create(new ScadaSettings { AlarmFloodThreshold = 100 }));
            await engine.StartAsync(CancellationToken.None);

            var value = new TagValue(1, 15, TagQuality.Good, ts);
            cache.Set(value);
            bus.Publish(value);
            await notifier.WaitForAsync(x => x.Any(y => y.Action == "raise" && y.Alarm.TagId == 1));
            var raised = notifier.Snapshot().Single(x => x.Action == "raise" && x.Alarm.TagId == 1).Alarm;
            Assert.True(raised.Suppressed);
            Assert.Equal("Maintenance", raised.SuppressSource);
            Assert.Contains("WO-9001", raised.SuppressReason);
            Assert.Equal(AlarmStatus.Suppressed, AlarmStateMachine.StatusOf(raised));
            Assert.False(AlarmStates.Annunciated(raised));

            // 工单完成：下一轮巡检自动解除维护屏蔽（先不再满足抑制条件）。
            await using (var db = config.CreateDbContext())
            {
                var order = await db.MaintenanceWorkOrders.SingleAsync();
                order.Status = WorkOrderStatus.Completed;
                order.CompletedTs = ts + 500;
                order.UpdatedTs = ts + 500;
                await db.SaveChangesAsync();
            }
            await notifier.WaitForAsync(x => x.Any(y => y.Action == "unsuppress" && y.Alarm.Id == raised.Id), timeoutSeconds: 15);
            var released = notifier.Snapshot().Last(x => x.Action == "unsuppress" && x.Alarm.Id == raised.Id).Alarm;
            Assert.False(released.Suppressed);
            Assert.Null(released.SuppressSource);
            Assert.Equal(AlarmStatus.Active, AlarmStateMachine.StatusOf(released));
            Assert.True(AlarmStates.Annunciated(released));
            await engine.StopAsync(CancellationToken.None);

            await using var check = await runtime.CreateDbContextAsync();
            var stored = await check.AlarmEvents.SingleAsync(x => x.Id == raised.Id);
            Assert.False(stored.Suppressed);
            Assert.Contains(await check.AlarmActivities.Where(x => x.AlarmEventId == raised.Id).ToListAsync(), x => x.Action == "suppress" && x.Note!.Contains("WO-9001"));
            Assert.Contains(await check.AlarmActivities.Where(x => x.AlarmEventId == raised.Id).ToListAsync(), x => x.Action == "unsuppress");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task FloodRaisesSystemLevelAlarmAndClosesItWhenFloodEnds()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var config = new InMemoryConfigFactory(connection);
        await using var runtimeConnection = TestRuntime.Open();
        var runtime = TestRuntime.Factory(runtimeConnection);
        await using (var db = config.CreateDbContext()) await db.Database.EnsureCreatedAsync();
        using var bus = new RealtimeBus();
        var cache = new RealtimeCache();
        var notifier = new RecordingNotifier();
        var settings = new ScadaSettings
        {
            AlarmFloodThreshold = 1, AlarmFloodAutoSuppress = true, AlarmFloodFirstOut = true,
            AlarmFloodSuppressMaxLevel = AlarmLevel.Warning
        };
        using var engine = new AlarmEngine(bus, new FloodSnapshot(), cache, config, runtime, notifier,
            NullLogger<AlarmEngine>.Instance, options: Options.Create(settings), floodGuard: new AlarmFloodGuard(settings));
        await engine.StartAsync(CancellationToken.None);
        var ts = ScadaTime.NowMs();
        Publish(bus, cache, 1, 15, ts);
        Publish(bus, cache, 2, 15, ts + 1);
        Publish(bus, cache, 3, 15, ts + 2);
        await notifier.WaitForAsync(x => x.Count(y => y.Action == "raise") == 3 && x.Any(y => y.Action == "suppress"));

        var systemEvent = Assert.Single(notifier.Snapshot(), x => x.Action == "system");
        Assert.Null(systemEvent.Alarm.TagId);
        Assert.Null(systemEvent.Alarm.DeviceId);
        Assert.Null(systemEvent.Alarm.RuleId);
        Assert.Equal(1, systemEvent.Alarm.FloodAreaId);
        Assert.Equal(AlarmCategory.Diagnostic, systemEvent.Alarm.Category);
        Assert.Equal(AlarmLevel.Critical, systemEvent.Alarm.Level);
        Assert.Contains("报警洪水", systemEvent.Alarm.Message);
        await engine.StopAsync(CancellationToken.None);

        await using (var check = await runtime.CreateDbContextAsync())
        {
            var alarms = await check.AlarmEvents.OrderBy(x => x.Id).ToListAsync();
            var systemAlarm = Assert.Single(alarms, x => x.FloodAreaId == 1);
            Assert.Null(systemAlarm.TagId);
            Assert.Null(systemAlarm.DeviceId);
            Assert.Null(systemAlarm.EndTs);
            Assert.Contains(await check.AlarmEventOutbox.Where(x => x.AlarmEventId == systemAlarm.Id).ToListAsync(), x => x.Action == "raise");
            Assert.Contains(await check.AlarmActivities.Where(x => x.AlarmEventId == systemAlarm.Id).ToListAsync(), x => x.Action == "raise" && x.Note!.Contains("系统级"));
            Assert.Equal(4, alarms.Count); // 3 条测点报警 + 1 条系统级洪水告警
        }

        // 洪水退出路径：关闭系统级告警并写入恢复事件与发件箱，状态进入 Returned（恢复未确认）。
        await engine.CloseFloodSystemAlarmAsync(1, CancellationToken.None);
        await using (var check = await runtime.CreateDbContextAsync())
        {
            var closed = await check.AlarmEvents.SingleAsync(x => x.FloodAreaId == 1);
            Assert.NotNull(closed.EndTs);
            Assert.Equal("报警洪水结束", closed.EndReason);
            Assert.Equal(AlarmStatus.Returned, AlarmStateMachine.StatusOf(closed));
            Assert.Contains(await check.AlarmEventOutbox.Where(x => x.AlarmEventId == closed.Id).ToListAsync(), x => x.Action == "recover");
            Assert.Contains(await check.AlarmActivities.Where(x => x.AlarmEventId == closed.Id).ToListAsync(), x => x.Action == "recover");
            Assert.Contains(notifier.Snapshot(), x => x.Action == "system-recover" && x.Alarm.Id == closed.Id);
        }
    }

    [Fact]
    public async Task EscalationNotificationMarksAlarmEscalatedAndIsIdempotent()
    {
        await using var configConnection = new SqliteConnection("Data Source=:memory:");
        await configConnection.OpenAsync();
        var config = new InMemoryConfigFactory(configConnection);
        await using (var db = config.CreateDbContext())
        {
            await db.Database.EnsureCreatedAsync();
            db.NotificationChannels.Add(new NotificationChannel
            {
                Id = 1, Name = "值班Webhook", Type = NotificationChannelType.Webhook,
                SettingsJson = "{\"url\":\"http://127.0.0.1/hook\"}", SecretProtected = "enc:token"
            });
            db.NotificationRoutes.Add(new NotificationRoute
            {
                Id = 1, Name = "A区升级", ChannelId = 1, AreaId = 2, MinLevel = AlarmLevel.Info,
                EscalateAfterMinutes = 1, OnRaise = false, Recipients = "oncall"
            });
            await db.SaveChangesAsync();
        }
        await using var runtimeConnection = TestRuntime.Open();
        var runtime = TestRuntime.Factory(runtimeConnection);
        var clock = new DateTimeOffset(2026, 10, 19, 10, 10, 0, TimeSpan.Zero);
        var access = new AccessModelProvider(
            _ => Task.FromResult(AccessModel.Build([(1, 2)], [(1, TagKind.Physical, 1, null)], [], [], [], 0)),
            new StaticVersionSource());
        var sender = new CapturingSender();
        var dispatcher = new AlarmNotificationDispatcher(config, runtime, access, new FakeProtector(), [sender],
            Options.Create(new ScadaSettings { ShiftTimeZone = "UTC" }), NullLogger<AlarmNotificationDispatcher>.Instance, () => clock);
        int alarmId;
        await using (var db = await runtime.CreateDbContextAsync())
        {
            var alarm = new AlarmEvent
            {
                TagId = 1, DeviceId = 1, Level = AlarmLevel.Warning,
                StartTs = clock.ToUnixTimeMilliseconds() - 2 * 60_000L, Message = "未确认超时升级"
            };
            db.AlarmEvents.Add(alarm);
            await db.SaveChangesAsync();
            alarmId = alarm.Id;
        }

        var delivered = await dispatcher.ScanEscalationsAsync();
        Assert.Equal([1], delivered.Select(x => x.RouteId).ToArray());
        var escalated = await LoadAlarmAsync(runtime, alarmId);
        Assert.True(escalated.Escalated);
        Assert.Equal(1, escalated.EscalationCount);
        Assert.Equal(clock.ToUnixTimeMilliseconds(), escalated.EscalatedTs);
        Assert.Equal(AlarmStatus.Escalated, AlarmStateMachine.StatusOf(escalated));
        await using (var db = await runtime.CreateDbContextAsync())
        {
            Assert.Contains(await db.AlarmActivities.Where(x => x.AlarmEventId == alarmId).ToListAsync(), x => x.Action == "escalate");
            Assert.True(await db.NotificationOutbox.AnyAsync(x => x.AlarmEventId == alarmId && x.Action == "escalate"));
        }

        // 重复扫描不重复发送升级通知、不重复累加升级次数。
        Assert.Empty(await dispatcher.ScanEscalationsAsync());
        Assert.Equal(1, (await LoadAlarmAsync(runtime, alarmId)).EscalationCount);
        Assert.Single(sender.Calls);
    }

    private static async Task<AlarmEvent> LoadAlarmAsync(IDbContextFactory<RuntimeDbContext> runtime, int id)
    {
        await using var db = await runtime.CreateDbContextAsync();
        return await db.AlarmEvents.AsNoTracking().SingleAsync(x => x.Id == id);
    }

    private static void Publish(RealtimeBus bus, RealtimeCache cache, int tagId, double value, long ts)
    {
        var tagValue = new TagValue(tagId, value, TagQuality.Good, ts);
        cache.Set(tagValue);
        bus.Publish(tagValue);
    }

    private sealed class RecordingNotifier : IAlarmNotifier
    {
        private readonly List<(AlarmEvent Alarm, string Action)> _items = [];
        private readonly SemaphoreSlim _published = new(0, int.MaxValue);
        public IReadOnlyList<(AlarmEvent Alarm, string Action)> Snapshot() { lock (_items) return _items.ToList(); }
        public IReadOnlyList<(AlarmEvent Alarm, string Action)> Items => Snapshot();
        public async Task WaitForAsync(Func<IReadOnlyList<(AlarmEvent Alarm, string Action)>, bool> predicate, int timeoutSeconds = 30)
        {
            var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
            while (true)
            {
                var snapshot = Snapshot();
                if (predicate(snapshot)) return;
                var remaining = deadline - DateTime.UtcNow;
                if (remaining <= TimeSpan.Zero)
                    Assert.Fail($"等待报警推送超时：{string.Join(", ", snapshot.Select(x => $"{x.Action}:tag{x.Alarm.TagId}"))}");
                await _published.WaitAsync(remaining < TimeSpan.FromMilliseconds(200) ? remaining : TimeSpan.FromMilliseconds(200));
            }
        }
        public Task PublishAlarmAsync(AlarmEvent alarm, string action, CancellationToken cancellationToken = default)
        {
            lock (_items) _items.Add((alarm, action));
            _published.Release();
            return Task.CompletedTask;
        }
    }

    private sealed class ConfigFileFactory(string path) : IDbContextFactory<ConfigDbContext>
    {
        public ConfigDbContext CreateDbContext() => new(new DbContextOptionsBuilder<ConfigDbContext>().UseSqlite($"Data Source={path}").Options);
        public Task<ConfigDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
    }

    private sealed class InMemoryConfigFactory(SqliteConnection connection) : IDbContextFactory<ConfigDbContext>
    {
        public ConfigDbContext CreateDbContext() => new(new DbContextOptionsBuilder<ConfigDbContext>().UseSqlite(connection).Options);
        public Task<ConfigDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
    }

    private sealed class OneTagSnapshot : IConfigSnapshot
    {
        public IReadOnlyList<Device> Devices => [new() { Id = 1, AreaId = 1, PollIntervalMs = 100 }];
        public IReadOnlyList<Tag> Tags => [new() { Id = 1, DeviceId = 1, Name = "炉温" }];
        public IReadOnlyList<AlarmRule> AlarmRules => [new() { Id = 1, TagId = 1, Type = AlarmRuleType.High, Threshold = 10, Level = AlarmLevel.Warning, Enabled = true }];
        public int Version => 1;
        public long LoadedAt => 0;
        public Task ReloadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public bool TryGetTag(int id, out Tag tag) { tag = Tags.FirstOrDefault(x => x.Id == id)!; return tag is not null; }
        public bool TryGetDevice(int id, out Device device) { device = Devices.FirstOrDefault(x => x.Id == id)!; return device is not null; }
    }

    private sealed class StaticVersionSource : IAuthorizationVersionSource
    {
        public Task<AuthorizationVersionSnapshot> ReadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new AuthorizationVersionSnapshot(1, 0, "test", "access"));
    }

    private sealed class FakeProtector : ISecretProtector
    {
        public string Protect(string plain) => "enc:" + plain;
        public string Unprotect(string value) => value.StartsWith("enc:", StringComparison.Ordinal) ? value[4..] : throw new InvalidOperationException();
    }

    private sealed class CapturingSender : INotificationSender
    {
        public List<(string? Secret, IReadOnlyList<string> Recipients, NotificationMessage Message)> Calls { get; } = [];
        public NotificationChannelType Type => NotificationChannelType.Webhook;
        public Task SendAsync(NotificationChannelSettings settings, string? secret, IReadOnlyList<string> recipients, NotificationMessage message, CancellationToken ct)
        {
            Calls.Add((secret, recipients, message));
            return Task.CompletedTask;
        }
    }

    private sealed class FloodSnapshot : IConfigSnapshot
    {
        public IReadOnlyList<Device> Devices => [new() { Id = 1, AreaId = 1, PollIntervalMs = 100 }];
        public IReadOnlyList<Tag> Tags =>
        [
            new() { Id = 1, DeviceId = 1, Name = "info" },
            new() { Id = 2, DeviceId = 1, Name = "warning" },
            new() { Id = 3, DeviceId = 1, Name = "critical" }
        ];
        public IReadOnlyList<AlarmRule> AlarmRules =>
        [
            new() { Id = 1, TagId = 1, Type = AlarmRuleType.High, Threshold = 10, Level = AlarmLevel.Info, Enabled = true },
            new() { Id = 2, TagId = 2, Type = AlarmRuleType.High, Threshold = 10, Level = AlarmLevel.Warning, Enabled = true },
            new() { Id = 3, TagId = 3, Type = AlarmRuleType.High, Threshold = 10, Level = AlarmLevel.Critical, Enabled = true }
        ];
        public int Version => 1;
        public long LoadedAt => 0;
        public Task ReloadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public bool TryGetTag(int id, out Tag tag) { tag = Tags.FirstOrDefault(x => x.Id == id)!; return tag is not null; }
        public bool TryGetDevice(int id, out Device device) { device = Devices.FirstOrDefault(x => x.Id == id)!; return device is not null; }
    }
}
