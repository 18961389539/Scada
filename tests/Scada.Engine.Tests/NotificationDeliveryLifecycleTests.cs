using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Text.Json;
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

namespace Scada.Engine.Tests;

// 通知投递标识、三阶段生命周期、超时后跨班重试的幂等/可能重复标记、跨班转交与备用渠道。
public class NotificationDeliveryLifecycleTests
{
    [Fact]
    public void DeliveryKeyIsStableForSameEventActionChannelAndRecipients()
    {
        var key = AlarmNotificationDispatcher.DeliveryKey(10, "raise", 1, AlarmNotificationDispatcher.SplitRecipients("A@x.com, b@x.com"));
        Assert.StartsWith("alarm:10:raise:ch:1:rcpt:", key);
        Assert.DoesNotContain("@", key);
        Assert.Equal(key, AlarmNotificationDispatcher.DeliveryKey(10, "raise", 1, AlarmNotificationDispatcher.SplitRecipients("b@x.com,a@x.com")));
        Assert.NotEqual(key, AlarmNotificationDispatcher.DeliveryKey(10, "raise", 2, AlarmNotificationDispatcher.SplitRecipients("a@x.com,b@x.com")));
        Assert.NotEqual(key, AlarmNotificationDispatcher.DeliveryKey(10, "raise", 1, AlarmNotificationDispatcher.SplitRecipients("a@x.com")));
        Assert.NotEqual(key, AlarmNotificationDispatcher.DeliveryKey(10, "recover", 1, AlarmNotificationDispatcher.SplitRecipients("a@x.com,b@x.com")));
        Assert.NotEqual(key, AlarmNotificationDispatcher.DeliveryKey(11, "raise", 1, AlarmNotificationDispatcher.SplitRecipients("a@x.com,b@x.com")));
        var webhook = AlarmNotificationDispatcher.DeliveryKey(10, "raise", 1, []);
        Assert.EndsWith(":rcpt:none", webhook);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TimeoutAfterProviderAcceptedRetriesAcrossShiftOnlyDuplicatesWithoutIdempotency(bool idempotent)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
        var factory = new Factory(connection);
        await using var runtimeConnection = TestRuntime.Open(); var runtime = TestRuntime.Factory(runtimeConnection);
        var settingsJson = JsonSerializer.Serialize(new NotificationChannelSettings { Url = "http://hook.local/alarm", TimeoutMs = 500, SupportsIdempotency = idempotent });
        await using (var db = factory.CreateDbContext())
        {
            await db.Database.EnsureCreatedAsync();
            db.Areas.Add(new Area { Id = 2, Name = "A车间" });
            db.NotificationChannels.Add(new NotificationChannel { Id = 1, Name = "webhook", Type = NotificationChannelType.Webhook, SettingsJson = settingsJson });
            db.DutyShifts.Add(new DutyShift { Id = 1, Name = "白班", StartMinute = 8 * 60, EndMinute = 20 * 60, Days = 127 });
            db.DutyShifts.Add(new DutyShift { Id = 2, Name = "夜班", StartMinute = 20 * 60, EndMinute = 8 * 60, Days = 127 });
            // 跨班重试规则保持原收件人：同一目标沿用同一投递标识。
            db.NotificationRoutes.Add(new NotificationRoute { Id = 1, Name = "A区白班", ChannelId = 1, AreaId = 2, ShiftId = 1, MinLevel = AlarmLevel.Info, OnRaise = true });
            await db.SaveChangesAsync();
        }
        var handler = new AcceptThenTimeoutHandler();
        using var http = new HttpClient(handler);
        var sender = new WebhookNotificationSender(http);
        var clock = new DateTimeOffset(2026, 10, 19, 19, 59, 0, TimeSpan.Zero);
        var settings = new ScadaSettings { ShiftTimeZone = "UTC", NotificationMaxAttempts = 3, NotificationRetryBaseSec = 30, NotificationRetryMaxSec = 3600 };
        var dispatcher = Dispatcher(factory, runtime, [sender], () => clock, settings);
        var alarm = await AddAlarmAsync(runtime, 1, AlarmLevel.Warning, clock.ToUnixTimeMilliseconds());

        var first = Assert.Single(await dispatcher.ProcessAsync(alarm, "raise"));
        Assert.False(first.Success);
        Assert.False(first.Final);
        Assert.Equal(1, first.Attempt);
        Assert.True(first.OutcomeUnknown);
        Assert.Equal(idempotent ? false : true, first.MayDuplicate);
        Assert.False(string.IsNullOrEmpty(first.DeliveryKey));
        Assert.Equal(1, handler.Accepted); // 服务商已受理第一次请求，只是应答超时

        await using (var db = runtime.CreateDbContext())
        {
            var row = await db.NotificationOutbox.SingleAsync();
            Assert.Equal(NotificationOutboxStatus.Pending, row.Status);
            Assert.True(row.OutcomeUnknown);
            Assert.Null(row.AcceptedTs);
            Assert.Equal(idempotent ? false : true, row.MayDuplicate);
            Assert.Equal(first.DeliveryKey, row.DeliveryKey);
        }

        // 越过白班→夜班边界后重试：同一目标、同一投递标识。
        clock = new DateTimeOffset(2026, 10, 20, 0, 30, 0, TimeSpan.Zero);
        var retry = Assert.Single(await dispatcher.DrainAsync());
        Assert.True(retry.Success);
        Assert.True(retry.Final);
        Assert.Equal(2, retry.Attempt);
        Assert.Equal(first.DeliveryKey, retry.DeliveryKey);
        Assert.Equal(idempotent ? false : true, retry.MayDuplicate);

        Assert.Equal(2, handler.Calls);
        if (idempotent)
        {
            // 下游按 Idempotency-Key 去重：两次请求同一键，只产生一条通知。
            Assert.Equal(1, handler.Accepted);
            Assert.All(handler.IdempotencyKeys, k => Assert.Equal(first.DeliveryKey, k));
            Assert.All(handler.DeliveryIds, id => Assert.Equal(first.DeliveryKey, id));
        }
        else
        {
            // 下游不支持幂等：重复请求真的产生了第二份通知，发件箱必须明确标记可能重复。
            Assert.Equal(2, handler.Accepted);
            Assert.All(handler.IdempotencyKeys, k => Assert.Null(k));
        }

        await using (var db = runtime.CreateDbContext())
        {
            var row = await db.NotificationOutbox.SingleAsync();
            Assert.Equal(NotificationOutboxStatus.Sent, row.Status);
            Assert.NotNull(row.AcceptedTs);
            Assert.False(row.OutcomeUnknown);
            Assert.Equal(idempotent ? false : true, row.MayDuplicate);
            Assert.Equal(NotificationDeliveryStage.Accepted, NotificationDeliveryStage.Of(row));
            Assert.Null(row.ConfirmedTs);
            var notes = await db.AlarmActivities.Where(x => x.AlarmEventId == alarm.Id).OrderBy(x => x.Id).Select(x => x.Note!).ToListAsync();
            Assert.Contains(notes, n => idempotent ? n.Contains("幂等") : n.Contains("可能重复"));
        }
    }

    [Fact]
    public async Task FollowOnDutyReassignsCrossShiftRetryToOnDutyRecipientsWithNewDeliveryKey()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
        var factory = new Factory(connection);
        await using var runtimeConnection = TestRuntime.Open(); var runtime = TestRuntime.Factory(runtimeConnection);
        await using (var db = factory.CreateDbContext())
        {
            await db.Database.EnsureCreatedAsync();
            db.Areas.Add(new Area { Id = 2, Name = "A车间" });
            db.NotificationChannels.Add(new NotificationChannel { Id = 1, Name = "邮件", Type = NotificationChannelType.Email, SettingsJson = "{}" });
            db.DutyShifts.Add(new DutyShift { Id = 1, Name = "白班", StartMinute = 8 * 60, EndMinute = 20 * 60, Days = 127 });
            db.DutyShifts.Add(new DutyShift { Id = 2, Name = "夜班", StartMinute = 20 * 60, EndMinute = 8 * 60, Days = 127 });
            db.NotificationRoutes.Add(new NotificationRoute
            {
                Id = 1, Name = "A区白班", ChannelId = 1, AreaId = 2, ShiftId = 1, MinLevel = AlarmLevel.Info, OnRaise = true,
                Recipients = "day@plant.local", ShiftSwitch = NotificationShiftSwitch.FollowOnDuty
            });
            db.NotificationRoutes.Add(new NotificationRoute
            {
                Id = 2, Name = "A区夜班", ChannelId = 1, AreaId = 2, ShiftId = 2, MinLevel = AlarmLevel.Info, OnRaise = true,
                Recipients = "night@plant.local"
            });
            await db.SaveChangesAsync();
        }
        var sender = new RecordingSender(NotificationChannelType.Email) { FailFirst = true };
        var clock = new DateTimeOffset(2026, 10, 19, 10, 0, 0, TimeSpan.Zero);
        var settings = new ScadaSettings { ShiftTimeZone = "UTC", NotificationMaxAttempts = 3, NotificationRetryBaseSec = 30, NotificationRetryMaxSec = 3600 };
        var dispatcher = Dispatcher(factory, runtime, [sender], () => clock, settings);
        var alarm = await AddAlarmAsync(runtime, 1, AlarmLevel.Warning, clock.ToUnixTimeMilliseconds());

        var first = Assert.Single(await dispatcher.ProcessAsync(alarm, "raise"));
        Assert.False(first.Success);
        Assert.False(first.Final);
        Assert.False(first.OutcomeUnknown); // 明确失败，不是结果未知
        Assert.False(first.MayDuplicate);

        clock = new DateTimeOffset(2026, 10, 19, 21, 0, 0, TimeSpan.Zero); // 夜班
        var second = Assert.Single(await dispatcher.DrainAsync());
        Assert.True(second.Success);
        Assert.Equal(2, second.RouteId);
        Assert.Equal(["day@plant.local"], sender.Calls[0].Recipients);
        Assert.Equal(["night@plant.local"], sender.Calls[1].Recipients);
        Assert.NotEqual(sender.Calls[0].Message.DeliveryKey, sender.Calls[1].Message.DeliveryKey);
        Assert.Equal(second.DeliveryKey, sender.Calls[1].Message.DeliveryKey);

        await using (var db = factory.CreateDbContext())
            Assert.Equal("night@plant.local", (await db.NotificationRoutes.AsNoTracking().SingleAsync(x => x.Id == 2)).Recipients);
        await using (var db = runtime.CreateDbContext())
        {
            var rows = await db.NotificationOutbox.OrderBy(x => x.Id).ToListAsync();
            Assert.Equal(2, rows.Count);
            Assert.Equal(NotificationOutboxStatus.Reassigned, rows[0].Status);
            Assert.Equal(1, rows[0].RouteId);
            Assert.Contains("转交当班路由", rows[0].LastError);
            Assert.Equal(NotificationOutboxStatus.Sent, rows[1].Status);
            Assert.Equal(2, rows[1].RouteId);
            var notes = await db.AlarmActivities.Where(x => x.AlarmEventId == alarm.Id).Select(x => x.Note!).ToListAsync();
            Assert.Contains(notes, n => n.Contains("转交当班路由"));
        }
    }

    [Fact]
    public async Task FallbackChannelTakesOverWhenPrimaryChannelFails()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
        var factory = new Factory(connection);
        await using var runtimeConnection = TestRuntime.Open(); var runtime = TestRuntime.Factory(runtimeConnection);
        await using (var db = factory.CreateDbContext())
        {
            await db.Database.EnsureCreatedAsync();
            db.Areas.Add(new Area { Id = 2, Name = "A车间" });
            db.NotificationChannels.Add(new NotificationChannel { Id = 1, Name = "邮件", Type = NotificationChannelType.Email, SettingsJson = "{}" });
            db.NotificationChannels.Add(new NotificationChannel { Id = 2, Name = "短信", Type = NotificationChannelType.SmsHttp, SettingsJson = "{}" });
            db.NotificationRoutes.Add(new NotificationRoute
            {
                Id = 1, Name = "A区运维", ChannelId = 1, AreaId = 2, MinLevel = AlarmLevel.Info, OnRaise = true,
                Recipients = "ops@plant.local", ShiftSwitch = NotificationShiftSwitch.FallbackChannel, FallbackChannelId = 2
            });
            await db.SaveChangesAsync();
        }
        var email = new RecordingSender(NotificationChannelType.Email) { FailFirst = true };
        var sms = new RecordingSender(NotificationChannelType.SmsHttp);
        var clock = new DateTimeOffset(2026, 10, 19, 10, 0, 0, TimeSpan.Zero);
        var settings = new ScadaSettings { ShiftTimeZone = "UTC", NotificationMaxAttempts = 3, NotificationRetryBaseSec = 30, NotificationRetryMaxSec = 3600 };
        var dispatcher = Dispatcher(factory, runtime, [email, sms], () => clock, settings);
        var alarm = await AddAlarmAsync(runtime, 1, AlarmLevel.Warning, clock.ToUnixTimeMilliseconds());

        var result = Assert.Single(await dispatcher.ProcessAsync(alarm, "raise"));
        Assert.True(result.Success);
        Assert.Equal(2, result.ChannelId);
        Assert.Single(email.Calls);
        var fallback = Assert.Single(sms.Calls);
        Assert.Equal(["ops@plant.local"], fallback.Recipients);
        Assert.NotEqual(email.Calls[0].Message.DeliveryKey, fallback.Message.DeliveryKey);

        await using (var db = runtime.CreateDbContext())
        {
            var rows = await db.NotificationOutbox.OrderBy(x => x.Id).ToListAsync();
            Assert.Equal(2, rows.Count);
            Assert.Equal(NotificationOutboxStatus.Reassigned, rows[0].Status);
            Assert.Equal(1, rows[0].ChannelId);
            Assert.Contains("转备用渠道", rows[0].LastError);
            Assert.Equal(NotificationOutboxStatus.Sent, rows[1].Status);
            Assert.Equal(2, rows[1].ChannelId);
            Assert.NotNull(rows[1].AcceptedTs);
            var notes = await db.AlarmActivities.Where(x => x.AlarmEventId == alarm.Id).Select(x => x.Note!).ToListAsync();
            Assert.Contains(notes, n => n.Contains("转备用渠道"));
        }
    }

    // ---- 报警事件持久化与故障注入验收 ----

    [Fact]
    public async Task ExitBeforeAlarmTransactionCommitProducesNoOrphanNotification()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
        var factory = new Factory(connection);
        await using var runtimeConnection = TestRuntime.Open(); var runtime = TestRuntime.Factory(runtimeConnection);
        await SetupEmailRouteAsync(factory);
        var clock = new DateTimeOffset(2026, 10, 19, 10, 0, 0, TimeSpan.Zero);
        var ts = clock.ToUnixTimeMilliseconds();

        await using (var db = runtime.CreateDbContext())
        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            var alarm = new AlarmEvent { TagId = 1, Level = AlarmLevel.Warning, StartTs = ts, Message = "尚未提交的报警" };
            db.AlarmEvents.Add(alarm);
            await AlarmEventOutboxWriter.AddAsync(db, alarm, "raise", ts);
            await db.SaveChangesAsync();
            await tx.RollbackAsync(); // 模拟事务提交前进程退出/回滚
        }

        var sender = new ToggleSender(NotificationChannelType.Email);
        var dispatcher = Dispatcher(factory, runtime, [sender], () => clock);
        Assert.Equal(0, await dispatcher.ProcessEventOutboxAsync());
        await using (var db = runtime.CreateDbContext())
        {
            Assert.Equal(0, await db.AlarmEvents.CountAsync());
            Assert.Equal(0, await db.AlarmEventOutbox.CountAsync());
            Assert.Equal(0, await db.NotificationOutbox.CountAsync());
        }
        Assert.Equal(0, sender.SuccessCalls);
    }

    [Fact]
    public async Task ExitRightAfterAlarmCommitRecoversNotificationAfterRestart()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
        var factory = new Factory(connection);
        await using var runtimeConnection = TestRuntime.Open(); var runtime = TestRuntime.Factory(runtimeConnection);
        await SetupEmailRouteAsync(factory);
        var clock = DateTimeOffset.UtcNow;
        var ts = clock.ToUnixTimeMilliseconds();

        // 通知调用模拟进程在报警事务提交后立即退出：抛异常也不能影响已提交的报警与事件行。
        var sink = new AlarmSink(runtime, new ThrowingNotifier(), NullLogger<AlarmSink>.Instance);
        var alarmId = await sink.RaiseDeviceOfflineAsync(new Device { Id = 1, Name = "泵A" }, "通信超时", ts);
        clock = DateTimeOffset.FromUnixTimeMilliseconds(ScadaTime.NowMs() + 1000);

        string eventId;
        await using (var db = runtime.CreateDbContext())
        {
            var evt = await db.AlarmEventOutbox.SingleAsync();
            eventId = evt.EventId;
            Assert.Equal(alarmId, evt.AlarmEventId);
            Assert.Equal("raise", evt.Action);
            Assert.True(evt.CreatedTs > 0);
            Assert.Equal(AlarmEventOutboxStatus.Pending, evt.Status);
            Assert.Equal(1, evt.EventVersion);
            Assert.Equal(0, evt.Attempts);
            Assert.Null(evt.ProcessedTs);
            Assert.Null(evt.LastError);
            Assert.Equal(0, await db.NotificationOutbox.CountAsync());
        }

        var sender = new ToggleSender(NotificationChannelType.Email);
        var restarted = Dispatcher(factory, runtime, [sender], () => clock);
        Assert.Equal(1, await restarted.ProcessEventOutboxAsync());

        Assert.Equal(1, sender.SuccessCalls);
        await using (var db = runtime.CreateDbContext())
        {
            var evt = await db.AlarmEventOutbox.SingleAsync();
            Assert.Equal(AlarmEventOutboxStatus.Processed, evt.Status);
            Assert.Equal(1, evt.Attempts);
            Assert.NotNull(evt.ProcessedTs);
            Assert.Null(evt.LastError);
            var row = await db.NotificationOutbox.SingleAsync();
            Assert.Equal(NotificationOutboxStatus.Sent, row.Status);
            Assert.Equal(eventId, row.SourceEventId);
        }
    }

    [Fact]
    public async Task ExitAfterMemoryWakeStillRecoversFromPersistedEvent()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
        var factory = new Factory(connection);
        await using var runtimeConnection = TestRuntime.Open(); var runtime = TestRuntime.Factory(runtimeConnection);
        await SetupEmailRouteAsync(factory);
        var clock = DateTimeOffset.UtcNow;
        var ts = clock.ToUnixTimeMilliseconds();

        // 进程内分发器未启动后台循环：PublishAlarmAsync 只写入内存唤醒信号，信号丢失后事件仍在库中。
        var sender = new ToggleSender(NotificationChannelType.Email);
        var notRunning = Dispatcher(factory, runtime, [sender], () => clock);
        var sink = new AlarmSink(runtime, notRunning, NullLogger<AlarmSink>.Instance);
        var alarmId = await sink.RaiseDeviceOfflineAsync(new Device { Id = 1, Name = "泵A" }, "通信超时", ts);
        clock = DateTimeOffset.FromUnixTimeMilliseconds(ScadaTime.NowMs() + 1000);

        await using (var db = runtime.CreateDbContext())
        {
            Assert.Equal(AlarmEventOutboxStatus.Pending, (await db.AlarmEventOutbox.SingleAsync()).Status);
            Assert.Equal(0, await db.NotificationOutbox.CountAsync());
        }
        Assert.Equal(0, sender.SuccessCalls);

        // 重启后的新实例轮询即可恢复该事件，不依赖原内存信号。
        var restarted = Dispatcher(factory, runtime, [sender], () => clock);
        Assert.Equal(1, await restarted.ProcessEventOutboxAsync());
        Assert.Equal(1, sender.SuccessCalls);
        await using (var db = runtime.CreateDbContext())
        {
            Assert.Equal(alarmId, (await db.NotificationOutbox.SingleAsync()).AlarmEventId);
        }
    }

    [Fact]
    public async Task ExitAfterNotificationOutboxWriteDoesNotDuplicateLogicalTask()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
        var factory = new Factory(connection);
        await using var runtimeConnection = TestRuntime.Open(); var runtime = TestRuntime.Factory(runtimeConnection);
        await SetupEmailRouteAsync(factory);
        var clock = new DateTimeOffset(2026, 10, 19, 10, 0, 0, TimeSpan.Zero);
        var ts = clock.ToUnixTimeMilliseconds();
        var (alarm, evt) = await AddAlarmWithEventAsync(runtime, 1, AlarmLevel.Warning, ts, "raise", ts);

        // 注入场景：NotificationOutbox 已写入，但事件尚未标记 Processed 时进程退出。
        var key = AlarmNotificationDispatcher.DeliveryKey(alarm.Id, "raise", 1, AlarmNotificationDispatcher.SplitRecipients("ops@plant.local"));
        await using (var db = runtime.CreateDbContext())
        {
            db.NotificationOutbox.Add(new NotificationOutbox
            {
                DedupKey = key, DeliveryKey = key, AlarmEventId = alarm.Id, RouteId = 1, ChannelId = 1, Action = "raise",
                MaxAttempts = 5, NextAttemptTs = ts, CreatedTs = ts
            });
            await db.SaveChangesAsync();
        }

        var sender = new ToggleSender(NotificationChannelType.Email);
        var dispatcher = Dispatcher(factory, runtime, [sender], () => clock);
        Assert.Equal(1, await dispatcher.ProcessEventOutboxAsync());

        await using (var db = runtime.CreateDbContext())
        {
            var outbox = await db.NotificationOutbox.SingleAsync();
            Assert.Equal(NotificationOutboxStatus.Sent, outbox.Status);
            Assert.Equal(key, outbox.DeliveryKey);
            var processed = await db.AlarmEventOutbox.SingleAsync();
            Assert.Equal(evt.EventId, processed.EventId);
            Assert.Equal(AlarmEventOutboxStatus.Processed, processed.Status);
            Assert.Null(processed.LastError);
        }
        Assert.Equal(1, sender.SuccessCalls);

        // 再补一条同报警同动作的后续逻辑事件：路由匹配命中幂等键，不重复创建投递任务。
        await using (var db = runtime.CreateDbContext())
        {
            await AlarmEventOutboxWriter.AddAsync(db, await db.AlarmEvents.SingleAsync(x => x.Id == alarm.Id), "raise", ts);
            await db.SaveChangesAsync();
        }
        await dispatcher.ProcessEventOutboxAsync();
        await using (var db = runtime.CreateDbContext())
        {
            Assert.Equal(1, await db.NotificationOutbox.CountAsync());
            Assert.Equal(2, await db.AlarmEventOutbox.CountAsync());
            Assert.Equal(2, await db.AlarmEventOutbox.CountAsync(x => x.Status == AlarmEventOutboxStatus.Processed));
            Assert.Equal(2, (await db.AlarmEventOutbox.Select(x => x.EventVersion).ToListAsync()).Distinct().Count());
        }
        Assert.Equal(1, sender.SuccessCalls);
    }

    [Fact]
    public async Task MailServerOfflineTwoHoursResumesDeliveryByRetryPolicy()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
        var factory = new Factory(connection);
        await using var runtimeConnection = TestRuntime.Open(); var runtime = TestRuntime.Factory(runtimeConnection);
        await SetupEmailRouteAsync(factory);
        var start = new DateTimeOffset(2026, 10, 19, 10, 0, 0, TimeSpan.Zero);
        var clock = start;
        var settings = new ScadaSettings { ShiftTimeZone = "UTC" };
        Assert.Equal(20, settings.NotificationMaxAttempts); // 默认策略须覆盖 2 小时离线
        var sender = new ToggleSender(NotificationChannelType.Email) { Offline = true };
        var dispatcher = Dispatcher(factory, runtime, [sender], () => clock, settings);
        var (alarm, _) = await AddAlarmWithEventAsync(runtime, 1, AlarmLevel.Warning, start.ToUnixTimeMilliseconds(), "raise", start.ToUnixTimeMilliseconds());

        Assert.Equal(1, await dispatcher.ProcessEventOutboxAsync()); // 事件已路由进发件箱，首次投递失败进入重试
        await using (var db = runtime.CreateDbContext())
        {
            var row = await db.NotificationOutbox.SingleAsync();
            Assert.Equal(NotificationOutboxStatus.Pending, row.Status);
            Assert.Equal(1, row.Attempts);
            Assert.Equal(AlarmEventOutboxStatus.Processed, (await db.AlarmEventOutbox.SingleAsync()).Status);
        }

        var outageEnd = start.AddHours(2);
        while (clock < outageEnd)
        {
            long nextDue;
            await using (var db = runtime.CreateDbContext())
                nextDue = (await db.NotificationOutbox.AsNoTracking().SingleAsync()).NextAttemptTs;
            var dueAt = DateTimeOffset.FromUnixTimeMilliseconds(nextDue);
            clock = dueAt < outageEnd ? dueAt : outageEnd;
            await dispatcher.DrainAsync();
        }
        Assert.True(sender.FailCalls >= 5); // 2 小时内按退避策略持续重试
        await using (var db = runtime.CreateDbContext())
        {
            var row = await db.NotificationOutbox.SingleAsync();
            Assert.Equal(NotificationOutboxStatus.Pending, row.Status);
            Assert.True(row.Attempts < row.MaxAttempts);
        }

        sender.Offline = false;
        long resumeDue;
        await using (var db = runtime.CreateDbContext())
            resumeDue = (await db.NotificationOutbox.AsNoTracking().SingleAsync()).NextAttemptTs;
        clock = DateTimeOffset.FromUnixTimeMilliseconds(Math.Max(resumeDue, clock.ToUnixTimeMilliseconds()));
        var delivered = Assert.Single(await dispatcher.DrainAsync());
        Assert.True(delivered.Success);
        Assert.True(delivered.Final);
        Assert.Equal(alarm.Id, delivered.AlarmEventId);
        Assert.Equal(1, sender.SuccessCalls);
        await using (var db = runtime.CreateDbContext())
        {
            var row = await db.NotificationOutbox.SingleAsync();
            Assert.Equal(NotificationOutboxStatus.Sent, row.Status);
            Assert.NotNull(row.SentTs);
            Assert.NotNull(row.AcceptedTs);
            Assert.False(row.OutcomeUnknown);
        }
    }

    [Fact]
    public async Task TenThousandConsecutiveAlarmsAreAllTraceableFromEventToDelivery()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
        var factory = new Factory(connection);
        await using var runtimeConnection = TestRuntime.Open(); var runtime = TestRuntime.Factory(runtimeConnection);
        await SetupEmailRouteAsync(factory);
        var clock = new DateTimeOffset(2026, 10, 19, 10, 0, 0, TimeSpan.Zero);
        var start = clock.ToUnixTimeMilliseconds();
        const int total = 10_000, batchSize = 500;

        for (var offset = 0; offset < total; offset += batchSize)
        {
            await using var db = runtime.CreateDbContext();
            var alarms = Enumerable.Range(offset, batchSize)
                .Select(i => new AlarmEvent { TagId = 1, Level = AlarmLevel.Warning, StartTs = start + i, Message = $"连续报警 {i}" })
                .ToList();
            db.AlarmEvents.AddRange(alarms);
            await AlarmEventOutboxWriter.AddRangeAsync(db, alarms.Select(a => (a, "raise")), start, CancellationToken.None);
            await db.SaveChangesAsync();
        }

        var sender = new CountingSender(NotificationChannelType.Email);
        var dispatcher = Dispatcher(factory, runtime, [sender], () => clock);
        Assert.Equal(total, await dispatcher.ProcessEventOutboxAsync());
        // 事件处理末尾会顺带投递首批到期通知，其余保持待投递由后台循环继续发送。
        Assert.True(sender.SuccessCalls > 0);

        await using (var db = runtime.CreateDbContext())
        {
            var events = await db.AlarmEventOutbox.AsNoTracking().ToListAsync();
            Assert.Equal(total, events.Count);
            Assert.All(events, e =>
            {
                Assert.False(string.IsNullOrEmpty(e.EventId));
                Assert.Equal(AlarmEventOutboxStatus.Processed, e.Status);
                Assert.NotNull(e.ProcessedTs);
                Assert.Equal(1, e.EventVersion);
                Assert.Equal(1, e.Attempts);
                Assert.Null(e.LastError);
            });
            Assert.Equal(total, events.Select(e => e.EventId).Distinct().Count());

            var outbox = await db.NotificationOutbox.AsNoTracking().ToListAsync();
            Assert.Equal(total, outbox.Count);
            Assert.All(outbox, row =>
            {
                Assert.True(row.Status is NotificationOutboxStatus.Sent or NotificationOutboxStatus.Pending);
                Assert.False(string.IsNullOrEmpty(row.SourceEventId));
            });
            var eventIds = events.Select(e => e.EventId).ToHashSet(StringComparer.Ordinal);
            Assert.All(outbox, row => Assert.Contains(row.SourceEventId!, eventIds));
            Assert.Equal(total, outbox.Select(row => row.SourceEventId).Distinct().Count());
        }

        // 重复扫描不产生新任务。
        var deliveredBefore = sender.SuccessCalls;
        Assert.Equal(0, await dispatcher.ProcessEventOutboxAsync());
        await using (var db = runtime.CreateDbContext())
            Assert.Equal(total, await db.NotificationOutbox.CountAsync());
        Assert.True(sender.SuccessCalls >= deliveredBefore);
    }

    [Fact]
    public async Task StandbyTakeoverProcessesExpiredEventLeaseOnceWithoutDuplicateLogicalTask()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
        var factory = new Factory(connection);
        await using var runtimeConnection = TestRuntime.Open(); var runtime = TestRuntime.Factory(runtimeConnection);
        await SetupEmailRouteAsync(factory);
        var clock = new DateTimeOffset(2026, 10, 19, 10, 0, 0, TimeSpan.Zero);
        var ts = clock.ToUnixTimeMilliseconds();
        var (alarm, evt) = await AddAlarmWithEventAsync(runtime, 1, AlarmLevel.Warning, ts, "raise", ts);

        // 模拟主机 A 已认领事件后在处理中崩溃：事件停在 Processing 且租约过期。
        await using (var db = runtime.CreateDbContext())
        {
            var row = await db.AlarmEventOutbox.SingleAsync();
            row.Status = AlarmEventOutboxStatus.Processing;
            row.Attempts = 1;
            row.LeaseUntilTs = ts - 1;
            await db.SaveChangesAsync();
        }

        var sender = new ToggleSender(NotificationChannelType.Email);
        var standby = Dispatcher(factory, runtime, [sender], () => clock);
        standby.IsActive = () => false;
        Assert.Equal(0, await standby.ProcessEventOutboxAsync()); // 备机不处理
        Assert.Equal(0, sender.SuccessCalls);

        // 主备切换：主机 B 接管，过期租约事件被继续处理且只生成一条逻辑投递。
        var takeover = Dispatcher(factory, runtime, [sender], () => clock);
        Assert.Equal(1, await takeover.ProcessEventOutboxAsync());
        Assert.Equal(1, sender.SuccessCalls);
        await using (var db = runtime.CreateDbContext())
        {
            var row = await db.AlarmEventOutbox.SingleAsync();
            Assert.Equal(AlarmEventOutboxStatus.Processed, row.Status);
            Assert.Equal(2, row.Attempts);
            Assert.Null(row.LeaseUntilTs);
            Assert.Equal(evt.EventId, row.EventId);
            var outbox = await db.NotificationOutbox.SingleAsync();
            Assert.Equal(NotificationOutboxStatus.Sent, outbox.Status);
            Assert.Equal(alarm.Id, outbox.AlarmEventId);
            Assert.Equal(evt.EventId, outbox.SourceEventId);
        }

        // 原主机恢复后再次扫描：事件已完成，不重复入队也不重复发送。
        Assert.Equal(0, await takeover.ProcessEventOutboxAsync());
        Assert.Equal(0, await standby.ProcessEventOutboxAsync());
        await using (var db = runtime.CreateDbContext())
            Assert.Equal(1, await db.NotificationOutbox.CountAsync());
        Assert.Equal(1, sender.SuccessCalls);
    }

    [Fact]
    public async Task ExpiredSendingLeaseWithoutIdempotentConfirmationMarksUnknownOutcomeAndMayDuplicate()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
        var factory = new Factory(connection);
        await using var runtimeConnection = TestRuntime.Open(); var runtime = TestRuntime.Factory(runtimeConnection);
        await SetupEmailRouteAsync(factory);
        var clock = new DateTimeOffset(2026, 10, 19, 10, 0, 0, TimeSpan.Zero);
        var ts = clock.ToUnixTimeMilliseconds();
        var alarm = await AddAlarmAsync(runtime, 1, AlarmLevel.Warning, ts);
        var key = AlarmNotificationDispatcher.DeliveryKey(alarm.Id, "raise", 1, AlarmNotificationDispatcher.SplitRecipients("ops@plant.local"));
        await using (var db = runtime.CreateDbContext())
        {
            db.NotificationOutbox.Add(new NotificationOutbox
            {
                DedupKey = key, DeliveryKey = key, AlarmEventId = alarm.Id, RouteId = 1, ChannelId = 1, Action = "raise",
                Status = NotificationOutboxStatus.Sending, Attempts = 1, MaxAttempts = 3,
                LeaseUntilTs = ts - 1, NextAttemptTs = ts, CreatedTs = ts
            });
            await db.SaveChangesAsync();
        }

        // 发送中进程崩溃后接管重试：邮件不支持幂等确认，无法确认上次是否已经发出，重试失败必须明确标记结果未知/可能重复。
        var sender = new ToggleSender(NotificationChannelType.Email) { Offline = true };
        var dispatcher = Dispatcher(factory, runtime, [sender], () => clock);
        var failed = Assert.Single(await dispatcher.DrainAsync());
        Assert.False(failed.Success);
        Assert.Equal(2, failed.Attempt);
        Assert.True(failed.OutcomeUnknown);
        Assert.True(failed.MayDuplicate);
        await using (var db = runtime.CreateDbContext())
        {
            var row = await db.NotificationOutbox.SingleAsync();
            Assert.Equal(NotificationOutboxStatus.Pending, row.Status);
            Assert.True(row.OutcomeUnknown);
            Assert.True(row.MayDuplicate);
        }

        sender.Offline = false;
        clock = DateTimeOffset.FromUnixTimeMilliseconds(ts + 60_000);
        var delivered = Assert.Single(await dispatcher.DrainAsync());
        Assert.True(delivered.Success);
        Assert.Equal(3, delivered.Attempt);
        Assert.False(delivered.OutcomeUnknown);
        Assert.True(delivered.MayDuplicate);
        await using (var db = runtime.CreateDbContext())
        {
            var row = await db.NotificationOutbox.SingleAsync();
            Assert.Equal(NotificationOutboxStatus.Sent, row.Status);
            Assert.False(row.OutcomeUnknown);
            Assert.True(row.MayDuplicate);
            Assert.Equal(NotificationDeliveryStage.Accepted, NotificationDeliveryStage.Of(row));
            var notes = await db.AlarmActivities.Where(x => x.AlarmEventId == alarm.Id).Select(x => x.Note!).ToListAsync();
            Assert.Contains(notes, n => n.Contains("上次结果未知") && n.Contains("可能重复"));
        }
    }

    [Fact]
    public async Task RaiseAndRecoverEventsPersistWithAlarmTransactionAndKeepIncreasingVersions()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
        var factory = new Factory(connection);
        await using var runtimeConnection = TestRuntime.Open(); var runtime = TestRuntime.Factory(runtimeConnection);
        await SetupEmailRouteAsync(factory);
        var clock = DateTimeOffset.UtcNow;
        var ts = clock.ToUnixTimeMilliseconds();
        var sink = new AlarmSink(runtime, new NullAlarmNotifier(), NullLogger<AlarmSink>.Instance);

        var alarmId = await sink.RaiseDeviceOfflineAsync(new Device { Id = 1, Name = "泵A" }, "通信超时", ts);
        await sink.RecoverDeviceOfflineAsync(alarmId, ts + 1000);
        clock = DateTimeOffset.FromUnixTimeMilliseconds(ScadaTime.NowMs() + 1000);

        await using (var db = runtime.CreateDbContext())
        {
            var events = await db.AlarmEventOutbox.AsNoTracking().OrderBy(x => x.Id).ToListAsync();
            Assert.Equal(2, events.Count);
            Assert.Equal(["raise", "recover"], events.Select(x => x.Action).ToArray());
            Assert.Equal([1, 2], events.Select(x => x.EventVersion).ToArray());
            Assert.Equal(2, events.Select(x => x.EventId).Distinct().Count());
            Assert.All(events, e => Assert.Equal(alarmId, e.AlarmEventId));
            Assert.NotNull((await db.AlarmEvents.SingleAsync(x => x.Id == alarmId)).EndTs);
        }

        var sender = new ToggleSender(NotificationChannelType.Email);
        var dispatcher = Dispatcher(factory, runtime, [sender], () => clock);
        Assert.Equal(2, await dispatcher.ProcessEventOutboxAsync());
        await using (var db = runtime.CreateDbContext())
        {
            var events = await db.AlarmEventOutbox.AsNoTracking().OrderBy(x => x.Id).ToListAsync();
            var rows = await db.NotificationOutbox.AsNoTracking().OrderBy(x => x.Id).ToListAsync();
            Assert.Equal(["raise", "recover"], rows.Select(x => x.Action).ToArray());
            Assert.Equal(events[0].EventId, rows[0].SourceEventId);
            Assert.Equal(events[1].EventId, rows[1].SourceEventId);
            Assert.All(rows, row => Assert.Equal(NotificationOutboxStatus.Sent, row.Status));
        }
        Assert.Equal(2, sender.SuccessCalls);
    }

    // ---- helpers ----

    private static async Task SetupEmailRouteAsync(Factory factory)
    {
        await using var db = factory.CreateDbContext();
        await db.Database.EnsureCreatedAsync();
        db.Areas.Add(new Area { Id = 2, Name = "A车间" });
        db.NotificationChannels.Add(new NotificationChannel { Id = 1, Name = "邮件", Type = NotificationChannelType.Email, SettingsJson = "{}" });
        db.NotificationRoutes.Add(new NotificationRoute
        {
            Id = 1, Name = "A区运维", ChannelId = 1, AreaId = 2, MinLevel = AlarmLevel.Info,
            OnRaise = true, OnRecover = true, Recipients = "ops@plant.local"
        });
        await db.SaveChangesAsync();
    }

    private static async Task<(AlarmEvent Alarm, AlarmEventOutbox Event)> AddAlarmWithEventAsync(
        IDbContextFactory<RuntimeDbContext> runtime, int tagId, AlarmLevel level, long start, string action, long createdTs)
    {
        await using var db = runtime.CreateDbContext();
        var alarm = new AlarmEvent { TagId = tagId, Level = level, StartTs = start, Message = $"测点{tagId}报警" };
        db.AlarmEvents.Add(alarm);
        await AlarmEventOutboxWriter.AddAsync(db, alarm, action, createdTs);
        await db.SaveChangesAsync();
        return (alarm, await db.AlarmEventOutbox.SingleAsync());
    }

    private static AlarmNotificationDispatcher Dispatcher(Factory factory, IDbContextFactory<RuntimeDbContext> runtime, IEnumerable<INotificationSender> senders, Func<DateTimeOffset> clock, ScadaSettings? settings = null) => new(
        factory, runtime,
        new AccessModelProvider(_ => Task.FromResult(AccessModel.Build([(1, 2), (2, 3)], [(1, TagKind.Physical, 1, null), (2, TagKind.Physical, 2, null)], [], [], [], 0))),
        new FakeProtector(), senders, Options.Create(settings ?? new ScadaSettings { ShiftTimeZone = "UTC" }), NullLogger<AlarmNotificationDispatcher>.Instance, clock);

    private static async Task<AlarmEvent> AddAlarmAsync(IDbContextFactory<RuntimeDbContext> runtime, int tagId, AlarmLevel level, long start)
    {
        await using var db = runtime.CreateDbContext();
        var alarm = new AlarmEvent { TagId = tagId, Level = level, StartTs = start, Message = $"测点{tagId}报警" };
        db.AlarmEvents.Add(alarm); await db.SaveChangesAsync(); return alarm;
    }

    private sealed class Factory(SqliteConnection connection) : IDbContextFactory<ConfigDbContext>
    {
        public ConfigDbContext CreateDbContext() => new(new DbContextOptionsBuilder<ConfigDbContext>().UseSqlite(connection).Options);
    }

    private sealed class FakeProtector : ISecretProtector
    {
        public string Protect(string plain) => "enc:" + plain;
        public string Unprotect(string value) => value.StartsWith("enc:") ? value[4..] : throw new InvalidOperationException();
    }

    private sealed class RecordingSender(NotificationChannelType type) : INotificationSender
    {
        public NotificationChannelType Type => type;
        public bool FailFirst { get; set; }
        public List<(IReadOnlyList<string> Recipients, NotificationMessage Message)> Calls { get; } = new();
        public Task SendAsync(NotificationChannelSettings settings, string? secret, IReadOnlyList<string> recipients, NotificationMessage message, CancellationToken ct)
        {
            Calls.Add((recipients, message));
            if (FailFirst && Calls.Count == 1) throw new InvalidOperationException("模拟渠道故障");
            return Task.CompletedTask;
        }
    }

    // 可切换在线/离线状态的邮件发送器：离线时模拟 SMTP 明确拒绝（非结果未知），用于长时间故障与恢复测试。
    private sealed class ToggleSender(NotificationChannelType type) : INotificationSender
    {
        public NotificationChannelType Type => type;
        public bool Offline { get; set; }
        public int SuccessCalls;
        public int FailCalls;
        public Task SendAsync(NotificationChannelSettings settings, string? secret, IReadOnlyList<string> recipients, NotificationMessage message, CancellationToken ct)
        {
            if (Offline)
            {
                Interlocked.Increment(ref FailCalls);
                throw new InvalidOperationException("模拟邮件服务器离线");
            }
            Interlocked.Increment(ref SuccessCalls);
            return Task.CompletedTask;
        }
    }

    private sealed class CountingSender(NotificationChannelType type) : INotificationSender
    {
        public NotificationChannelType Type => type;
        public int SuccessCalls;
        public Task SendAsync(NotificationChannelSettings settings, string? secret, IReadOnlyList<string> recipients, NotificationMessage message, CancellationToken ct)
        {
            Interlocked.Increment(ref SuccessCalls);
            return Task.CompletedTask;
        }
    }

    // 模拟通知阶段进程退出/通道整体不可用：报警已提交后调用通知直接抛异常。
    private sealed class ThrowingNotifier : IAlarmNotifier
    {
        public Task PublishAlarmAsync(AlarmEvent alarm, string action, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("模拟通知前进程退出");
    }

    // 模拟“服务商已接收但应答超时”：第一次请求记录幂等键后挂起到取消；第二次按 Idempotency-Key 去重。
    private sealed class AcceptThenTimeoutHandler : HttpMessageHandler
    {
        private readonly HashSet<string> _acceptedKeys = new(StringComparer.Ordinal);
        private readonly object _gate = new();
        public int Calls, Accepted;
        public List<string?> IdempotencyKeys { get; } = [];
        public List<string?> DeliveryIds { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = await request.Content!.ReadAsStringAsync(CancellationToken.None);
            var key = request.Headers.TryGetValues("Idempotency-Key", out var values) ? values.Single() : null;
            string? deliveryId = null;
            try { using var doc = JsonDocument.Parse(body); if (doc.RootElement.TryGetProperty("deliveryId", out var p)) deliveryId = p.GetString(); }
            catch (JsonException) { }
            int call;
            lock (_gate)
            {
                call = ++Calls;
                IdempotencyKeys.Add(key);
                DeliveryIds.Add(deliveryId);
                if (call == 1)
                {
                    Accepted++; // 第一次：服务商已接收
                    if (key is not null) _acceptedKeys.Add(key);
                }
                else if (key is null || _acceptedKeys.Add(key))
                {
                    Accepted++; // 无幂等键，或键未见过：产生第二份通知
                }
            }
            if (call == 1) await Task.Delay(Timeout.Infinite, ct); // 应答超时（取消）
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }
}
