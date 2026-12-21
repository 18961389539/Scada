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

    // ---- helpers ----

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
