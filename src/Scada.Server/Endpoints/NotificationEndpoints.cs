using Scada.Core.Models;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Options;
using Scada.Core.Security;
using Scada.Data;
using Scada.Engine.Notifications;
using Scada.Server.Auth;
using Scada.Server.Infrastructure.Paging;
using Scada.Core.Configuration;
using Microsoft.Extensions.Options;

namespace Scada.Server.Endpoints;

public sealed record NotificationChannelRequest(string Name, NotificationChannelType Type, bool Enabled, NotificationChannelSettings? Settings, string? Secret, long? Revision = null);
public sealed record DutyShiftRequest(string Name, int StartMinute, int EndMinute, int Days, bool Enabled);
public sealed record NotificationRouteRequest(string Name, bool Enabled, int ChannelId, int? AreaId, AlarmLevel MinLevel, int? ShiftId, string? Recipients, bool OnRaise, bool OnRecover, int? EscalateAfterMinutes, long? Revision = null, bool IncludeSimulated = false,
    NotificationShiftSwitch ShiftSwitch = NotificationShiftSwitch.Keep, int? FallbackChannelId = null);
public sealed record ChannelTestRequest(string? Recipients);
public sealed record OutboxAcknowledgeRequest(long[]? Ids);
public sealed record OutboxRetryRequest(long[]? Ids);
public sealed record OutboxConfirmRequest(string? Note);

/// <summary>通知通道的对外视图：凭据只回显是否已设置与掩码，永不返回明文。</summary>
public sealed record NotificationChannelView(int Id, string Name, NotificationChannelType Type, bool Enabled, long Revision,
    NotificationChannelSettings? Settings, bool HasSecret, string? Secret);
public sealed record NotificationChannelStatusView(int ChannelId, string Name, string Type, bool Enabled, string Status,
    int Pending, int Retrying, int Sent24h, int Failed24h, int DeadLetter, int Reassigned24h,
    long? LastSuccessTs, long? LastFailureTs, string? LastError, int Routes, long Revision);
public sealed record NotificationOutboxSummary(int Pending, int Retrying, int Sent24h, int FinalFailed, int DeadLetter,
    int AcknowledgedDeadLetter, int Reassigned24h, int MaxAttempts, int RetryBaseSec, int RetryMaxSec, int RetentionDays);

// 报警通知配置：通道（含加密凭据）与班次是跨区域对象，需全局配置权限；路由按区域授权，区域管理员只能管理本区域路由。
public static class NotificationEndpoints
{
    public const string Mask = "***";

    // 对外/审计视图：凭据永不回显，只给出是否已设置。
    public static NotificationChannelView View(NotificationChannel c) => new(
        c.Id, c.Name, c.Type, c.Enabled, c.Revision,
        NotificationChannelSettings.Parse(c.SettingsJson),
        !string.IsNullOrEmpty(c.SecretProtected),
        string.IsNullOrEmpty(c.SecretProtected) ? null : Mask);

    private static object AuditView(NotificationChannel c) => new
    {
        c.Name, c.Type, c.Enabled, settings = c.SettingsJson,
        // AuditDiff 对 secret 字段只记录“已变化”；这里用密文摘要让差分能看出凭据被改过，但不泄露内容。
        secret = string.IsNullOrEmpty(c.SecretProtected) ? null : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(c.SecretProtected)))[..12]
    };

    public static void MapNotificationEndpoints(this IEndpointRouteBuilder app)
    {
        // 发件箱最终失败：按报警所在区域的配置权限查看与“已知悉/清除”；知悉后不再计入 /health 告警。
        var outbox = app.MapGroup("/api/notification-outbox").AddEndpointFilter<AuditFailuresFilter>().RequireAuthorization(AccessPolicies.Configure);
        outbox.MapGet("/failed", async (bool? includeAcknowledged, long? before, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtime, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            var page = await FailedAsync(factory, runtime, includeAcknowledged == true, ct, visibleTo: access, before: before);
            EndpointHelpers.MarkPage(http, page.HasMore, page.Next);
            PageGovernance.Apply(http, FailedLimit, page.Rows, page.HasMore, setLegacyHeaders: false);
            return Results.Ok(page.Rows.Select(x => new { x.Item.Id, x.Item.AlarmEventId, alarmMessage = x.Message, x.Item.ReportRunId, x.Item.RouteId, x.Item.ChannelId, x.Item.Action, x.Item.Attempts, x.Item.LastError, x.Item.FinishedTs, x.Item.AcknowledgedTs, x.Item.AcknowledgedBy, x.Item.DeliveryKey, x.Item.OutcomeUnknown, x.Item.MayDuplicate, x.Item.AcceptedTs, x.Item.ConfirmedTs, x.Item.ConfirmedBy }));
        });
        outbox.MapPost("/acknowledge", async (OutboxAcknowledgeRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtime, AlarmNotificationDispatcher dispatcher, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            if (request.Ids is { Length: > FailedLimit }) return EndpointHelpers.BadRequest($"单次最多知悉 {FailedLimit} 条");
            var rows = (request.Ids is { Length: > 0 } ids ? await FailedAsync(factory, runtime, false, ct, ids: ids) : await FailedAsync(factory, runtime, false, ct, visibleTo: access)).Rows;
            var denied = rows.Where(x => !x.Can(access)).Select(x => x.Item.Id).ToArray();
            if (request.Ids is { Length: > 0 } && denied.Length > 0)
                return await Audit.ForbidAsync(http, "知悉通知最终失败", $"无权处理通知：{string.Join(",", denied.Take(20))}", "NotificationOutbox", string.Join(",", denied.Take(20)));
            var allowed = rows.Where(x => !denied.Contains(x.Item.Id)).Select(x => x.Item.Id).ToArray();
            var now = ScadaTime.NowMs(); var user = http.User.GetUserName();
            await using var operational = await runtime.CreateDbContextAsync(ct);
            var updated = allowed.Length == 0 ? 0 : await operational.NotificationOutbox.Where(x => allowed.Contains(x.Id) && x.AcknowledgedTs == null)
                .ExecuteUpdateAsync(set => set.SetProperty(x => x.AcknowledgedTs, now).SetProperty(x => x.AcknowledgedBy, user), ct);
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtimeDb = await runtime.CreateDbContextAsync(ct);
            runtimeDb.OperationLogs.Add(Audit.Change(http, "知悉通知最终失败", "NotificationOutbox", string.Join(",", allowed.Take(50)), new { acknowledged = 0 }, new { acknowledged = updated, ids = allowed.Take(50) }));
            await db.SaveChangesAsync(ct);
            await runtimeDb.SaveChangesAsync(ct);
            await dispatcher.RefreshStatsAsync(ct);
            return Results.Ok(new { acknowledged = updated });
        }).MarkConfigurationWrite();
        outbox.MapPost("/retry", async (OutboxRetryRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtime, AlarmNotificationDispatcher dispatcher, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            if (request.Ids is not { Length: > 0 }) return EndpointHelpers.BadRequest("请指定要重试的发件箱条目");
            if (request.Ids.Length > FailedLimit) return EndpointHelpers.BadRequest($"单次最多重试 {FailedLimit} 条");
            var rows = (await FailedAsync(factory, runtime, true, ct, ids: request.Ids)).Rows;
            var denied = rows.Where(x => !x.Can(access)).Select(x => x.Item.Id).ToArray();
            if (denied.Length > 0)
                return await Audit.ForbidAsync(http, "重试通知最终失败", $"无权处理通知：{string.Join(",", denied.Take(20))}", "NotificationOutbox", string.Join(",", denied.Take(20)));
            var allowed = rows.Where(x => x.Item.Status == NotificationOutboxStatus.Failed).Select(x => x.Item.Id).ToArray();
            var result = await dispatcher.RetryFailedAsync(allowed, ct);
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtimeDb = await runtime.CreateDbContextAsync(ct);
            runtimeDb.OperationLogs.Add(Audit.Change(http, "重试通知最终失败", "NotificationOutbox", string.Join(",", allowed.Take(50)), new { retried = 0 }, new { result.Retried, result.Skipped, ids = allowed.Take(50) }));
            await db.SaveChangesAsync(ct);
            await runtimeDb.SaveChangesAsync(ct);
            if (result.Retried > 0) await dispatcher.DrainAsync(ct);
            else await dispatcher.RefreshStatsAsync(ct);
            return Results.Ok(new { retried = result.Retried, skipped = result.Skipped, reasons = result.Reasons });
        }).MarkConfigurationWrite();
        // 发件箱汇总：待发/重试中/已发送/最终失败（死信）/已转交与重试策略参数，供运维判断通知通道健康度。
        outbox.MapGet("/summary", async (IDbContextFactory<RuntimeDbContext> runtime, IOptions<ScadaSettings> options, CancellationToken ct) =>
        {
            await using var db = await runtime.CreateDbContextAsync(ct);
            var rows = await db.NotificationOutbox.AsNoTracking()
                .Where(x => x.Status != NotificationOutboxStatus.Sent && x.Status != NotificationOutboxStatus.Reassigned
                    || x.FinishedTs >= ScadaTime.NowMs() - 86_400_000L)
                .Select(x => new { x.Status, x.Attempts, x.AcknowledgedTs, x.AlarmEventId, x.ReportRunId })
                .ToListAsync(ct);
            var settings = options.Value;
            return Results.Ok(new NotificationOutboxSummary(
                rows.Count(x => x.Status == NotificationOutboxStatus.Pending || x.Status == NotificationOutboxStatus.Sending),
                rows.Count(x => (x.Status == NotificationOutboxStatus.Pending || x.Status == NotificationOutboxStatus.Sending) && x.Attempts > 0),
                rows.Count(x => x.Status == NotificationOutboxStatus.Sent),
                rows.Count(x => x.Status == NotificationOutboxStatus.Failed && x.AcknowledgedTs == null),
                rows.Count(x => x.Status == NotificationOutboxStatus.Failed),
                rows.Count(x => x.Status == NotificationOutboxStatus.Failed && x.AcknowledgedTs != null),
                rows.Count(x => x.Status == NotificationOutboxStatus.Reassigned),
                Math.Max(settings.NotificationMaxAttempts, 1),
                Math.Max(settings.NotificationRetryBaseSec, 0),
                Math.Max(settings.NotificationRetryMaxSec, 0),
                Math.Max(settings.NotificationOutboxRetentionDays, 1)));
        }).Produces<NotificationOutboxSummary>();

        // 投递记录与人员确认：值班人员（AckAlarm）按报警区域可见，确认是独立于报警确认的“人员确认”阶段。
        var deliveries = app.MapGroup("/api/notification-outbox").AddEndpointFilter<AuditFailuresFilter>();
        deliveries.MapGet("/recent", async (HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtime, int? take, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            var size = PageLimits.Resolve(access, take);
            var rows = await RecentAsync(factory, runtime, access, size, ct);
            PageGovernance.Apply(http, size, rows, rows.Count >= size);
            return Results.Ok(rows);
        }).RequireAuthorization(AccessPolicies.AckAlarm);
        deliveries.MapPost("/{id:long}/confirm", async (long id, OutboxConfirmRequest? body, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtime, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            var now = ScadaTime.NowMs(); var user = http.User.GetUserName();
            var note = string.IsNullOrWhiteSpace(body?.Note) ? null : body!.Note!.Trim();
            await using var operational = await runtime.CreateDbContextAsync(ct);
            await using var config = await factory.CreateDbContextAsync(ct);
            var item = await operational.NotificationOutbox.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (item is null) return Results.NotFound();
            AlarmEvent? alarm = item.AlarmEventId is int alarmId ? await operational.AlarmEvents.AsNoTracking().FirstOrDefaultAsync(x => x.Id == alarmId, ct) : null;
            ReportRun? run = item.ReportRunId is long runId ? await operational.ReportRuns.AsNoTracking().FirstOrDefaultAsync(x => x.Id == runId, ct) : null;
            var allowed = alarm is not null ? EndpointHelpers.CanAlarm(access, Permission.AckAlarm, alarm)
                : run is not null ? access.Has(Permission.AckAlarm, run.AreaId)
                : access.HasAny(Permission.AckAlarm);
            if (!allowed) return await Audit.ForbidAsync(http, "人员确认通知", $"无权确认通知 #{id}", "NotificationOutbox", id.ToString(System.Globalization.CultureInfo.InvariantCulture));
            var deliveryKey = item.DeliveryKey ?? item.DedupKey;
            var first = item.ConfirmedTs is null;
            if (first)
            {
                item.ConfirmedTs = now;
                item.ConfirmedBy = user;
            }
            // 人员确认单独留痕：操作审计按 NotificationOutbox 记录，同时追加到报警时间线（action=notify-confirm，区别于 ack）。
            operational.OperationLogs.Add(Audit.Change(http, $"人员确认通知 #{id}", "NotificationOutbox", id.ToString(System.Globalization.CultureInfo.InvariantCulture), null,
                new { deliveryKey, alarmEventId = item.AlarmEventId, confirmed = first, note }));
            if (alarm is not null && first)
                operational.AlarmActivities.Add(new AlarmActivity
                {
                    AlarmEventId = alarm.Id, Ts = now, User = user, Action = "notify-confirm",
                    Note = note is null ? $"人员确认通知（{deliveryKey}）" : $"人员确认通知（{deliveryKey}）：{note}",
                    CorrelationId = CorrelationContext.Current
                });
            await operational.SaveChangesAsync(ct);
            var updated = await RecentRowAsync(operational, config, item, alarm, run, ct);
            return Results.Ok(updated);
        }).RequireAuthorization(AccessPolicies.AckAlarm).MarkConfigurationWrite();

        var channels = app.MapGroup("/api/notification-channels").AddEndpointFilter<AuditFailuresFilter>();
        // 路由编辑需要选通道，区域配置员可读通道列表（凭据已脱敏）。
        channels.MapGet("", async (int? take, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            var size = PageLimits.Resolve(await http.GetAccessAsync(), take);
            await using var db = await factory.CreateDbContextAsync(ct);
            var page = await PagedQuery.ExecuteAsync(http,
                db.NotificationChannels.AsNoTracking().OrderBy(x => x.Name).ThenBy(x => x.Id), size, ct);
            return Results.Ok(page.Items.Select(View).ToList());
        }).RequireAuthorization(AccessPolicies.Configure).Produces<List<NotificationChannelView>>();

        channels.MapPost("", async (NotificationChannelRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, ISecretProtector secrets, CancellationToken ct) =>
        {
            var channel = new NotificationChannel();
            if (Apply(channel, request, secrets) is { } error) return EndpointHelpers.BadRequest(error);
            await using var db = await factory.CreateDbContextAsync(ct);
            if (await db.NotificationChannels.AnyAsync(x => x.Name == channel.Name, ct)) return EndpointHelpers.BadRequest("通道名称已存在");
            if (channel.Revision < 1) channel.Revision = ConfigRevision.Initial;
            db.NotificationChannels.Add(channel);
            Audit.Enqueue(db, http, $"创建通知通道：{channel.Name}", "NotificationChannel", null, null, AuditView(channel), lateTargetId: () => channel.Id);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/notification-channels/{channel.Id}", View(channel));
        }).RequireAuthorization(AccessPolicies.GlobalConfigure).MarkConfigurationWrite().Produces<NotificationChannelView>(StatusCodes.Status201Created);

        channels.MapPut("/{id:int}", async (int id, NotificationChannelRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, ISecretProtector secrets, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var channel = await db.NotificationChannels.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (channel is null) return Results.NotFound();
            if (!ConfigRevision.TryAccept(channel.Revision, request.Revision, out var channelRevisionIssue))
                return ApiProblem.Conflict(ConfigRevision.ConflictMessage, new[] { channelRevisionIssue!.Value.ToApiIssue() });
            var before = AuditView(channel);
            if (Apply(channel, request, secrets) is { } error) return EndpointHelpers.BadRequest(error);
            channel.Revision = ConfigRevision.Next(channel.Revision);
            if (await db.NotificationChannels.AnyAsync(x => x.Id != id && x.Name == channel.Name, ct)) return EndpointHelpers.BadRequest("通道名称已存在");
            Audit.Enqueue(db, http, $"修改通知通道：{channel.Name}", "NotificationChannel", channel.Id, before, AuditView(channel));
            await db.SaveChangesAsync(ct);
            return Results.Ok(View(channel));
        }).RequireAuthorization(AccessPolicies.GlobalConfigure).MarkConfigurationWrite().Produces<NotificationChannelView>();

        channels.MapDelete("/{id:int}", async (int id, HttpContext http, IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var channel = await db.NotificationChannels.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (channel is null) return Results.NotFound();
            if (await db.NotificationRoutes.AnyAsync(x => x.ChannelId == id || x.FallbackChannelId == id, ct)) return EndpointHelpers.BadRequest("仍有通知路由使用该通道，请先删除路由");
            db.NotificationChannels.Remove(channel);
            Audit.Enqueue(db, http, $"删除通知通道：{channel.Name}", "NotificationChannel", channel.Id, AuditView(channel), null);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequireAuthorization(AccessPolicies.GlobalConfigure).MarkConfigurationWrite();
        // 通知渠道状态（邮件/短信/Webhook（含企业微信机器人））：按运行库发件箱统计待发、重试、最终失败（死信）、
        // 最近成功/失败时间与错误，给出 healthy/degraded/dead-letter/disabled 状态，供运维与现场验收核对。
        channels.MapGet("/status", async (HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtime, CancellationToken ct) =>
        {
            await using var config = await factory.CreateDbContextAsync(ct);
            await using var operational = await runtime.CreateDbContextAsync(ct);
            var now = ScadaTime.NowMs();
            var since = now - 86_400_000L;
            var channels = await config.NotificationChannels.AsNoTracking().OrderBy(x => x.Name).ThenBy(x => x.Id).ToListAsync(ct);
            var routes = await config.NotificationRoutes.AsNoTracking()
                .Select(x => new { x.Id, x.ChannelId, x.Enabled, x.FallbackChannelId }).ToListAsync(ct);
            var rows = await operational.NotificationOutbox.AsNoTracking()
                .Where(x => x.Status == NotificationOutboxStatus.Pending || x.Status == NotificationOutboxStatus.Sending
                    || x.Status == NotificationOutboxStatus.Failed || x.FinishedTs >= since)
                .Select(x => new { x.ChannelId, x.Status, x.Attempts, x.FinishedTs, x.CreatedTs, x.AcceptedTs, x.SentTs, x.AcknowledgedTs, x.LastError })
                .ToListAsync(ct);
            var items = channels.Select(channel =>
            {
                var own = rows.Where(x => x.ChannelId == channel.Id).ToList();
                var pending = own.Count(x => x.Status == NotificationOutboxStatus.Pending || x.Status == NotificationOutboxStatus.Sending);
                var retrying = own.Count(x => (x.Status == NotificationOutboxStatus.Pending || x.Status == NotificationOutboxStatus.Sending) && x.Attempts > 0);
                var sent24h = own.Count(x => x.Status == NotificationOutboxStatus.Sent);
                var failed24h = own.Count(x => x.Status == NotificationOutboxStatus.Failed);
                var deadLetter = own.Count(x => x.Status == NotificationOutboxStatus.Failed && x.AcknowledgedTs == null);
                var reassigned = own.Count(x => x.Status == NotificationOutboxStatus.Reassigned);
                var lastSuccessTs = own.Where(x => x.Status == NotificationOutboxStatus.Sent).Select(x => x.AcceptedTs ?? x.SentTs).Where(x => x != null).DefaultIfEmpty(null).Max();
                var lastFailure = own.Where(x => x.Status == NotificationOutboxStatus.Failed)
                    .OrderByDescending(x => x.FinishedTs ?? x.CreatedTs).FirstOrDefault();
                var status = !channel.Enabled ? "disabled"
                    : deadLetter > 0 ? "dead-letter"
                    : failed24h > 0 ? "degraded"
                    : retrying > 0 ? "retrying" : "healthy";
                return new NotificationChannelStatusView(channel.Id, channel.Name, channel.Type.ToString(), channel.Enabled, status,
                    pending, retrying, sent24h, failed24h, deadLetter, reassigned, lastSuccessTs,
                    lastFailure?.FinishedTs ?? lastFailure?.CreatedTs, lastFailure?.LastError,
                    routes.Count(x => x.Enabled && (x.ChannelId == channel.Id || x.FallbackChannelId == channel.Id)),
                    channel.Revision);
            }).ToList();
            return Results.Ok(items);
        }).Produces<List<NotificationChannelStatusView>>().RequireAuthorization(AccessPolicies.Configure);

        channels.MapPost("/{id:int}/test", async (int id, ChannelTestRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, AlarmNotificationDispatcher dispatcher, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtimeDb = await runtimeFactory.CreateDbContextAsync(ct);
            var channel = await db.NotificationChannels.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (channel is null) return Results.NotFound();
            string result;
            try
            {
                await dispatcher.SendTestAsync(channel, AlarmNotificationDispatcher.SplitRecipients(request.Recipients), ct);
                result = "成功";
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                result = $"失败：{ex.Message}";
            }
            runtimeDb.OperationLogs.Add(Audit.Change(http, $"测试通知通道：{channel.Name}", "NotificationChannel", channel.Id, null, null, result));
            await db.SaveChangesAsync(ct);
            await runtimeDb.SaveChangesAsync(ct);
            return Results.Ok(new { success = result == "成功", message = result });
        }).RequireAuthorization(AccessPolicies.GlobalConfigure).MarkConfigurationWrite();

        var shifts = app.MapGroup("/api/duty-shifts").AddEndpointFilter<AuditFailuresFilter>();
        shifts.MapGet("", async (int? take, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            var size = PageLimits.Resolve(await http.GetAccessAsync(), take);
            await using var db = await factory.CreateDbContextAsync(ct);
            var page = await PagedQuery.ExecuteAsync(http,
                db.DutyShifts.AsNoTracking().OrderBy(x => x.StartMinute).ThenBy(x => x.Id), size, ct);
            return Results.Ok(page.Items);
        }).RequireAuthorization(AccessPolicies.Configure).Produces<List<DutyShift>>();

        shifts.MapPost("", async (DutyShiftRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            var shift = new DutyShift();
            if (Apply(shift, request) is { } error) return EndpointHelpers.BadRequest(error);
            await using var db = await factory.CreateDbContextAsync(ct);
            if (await db.DutyShifts.AnyAsync(x => x.Name == shift.Name, ct)) return EndpointHelpers.BadRequest("班次名称已存在");
            db.DutyShifts.Add(shift);
            Audit.Enqueue(db, http, $"创建班次：{shift.Name}", "DutyShift", null, null, shift, lateTargetId: () => shift.Id);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/duty-shifts/{shift.Id}", shift);
        }).RequireAuthorization(AccessPolicies.GlobalConfigure).MarkConfigurationWrite().Produces<DutyShift>(StatusCodes.Status201Created);

        shifts.MapPut("/{id:int}", async (int id, DutyShiftRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var shift = await db.DutyShifts.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (shift is null) return Results.NotFound();
            var before = new DutyShift { Id = shift.Id, Name = shift.Name, StartMinute = shift.StartMinute, EndMinute = shift.EndMinute, Days = shift.Days, Enabled = shift.Enabled };
            if (Apply(shift, request) is { } error) return EndpointHelpers.BadRequest(error);
            if (await db.DutyShifts.AnyAsync(x => x.Id != id && x.Name == shift.Name, ct)) return EndpointHelpers.BadRequest("班次名称已存在");
            Audit.Enqueue(db, http, $"修改班次：{shift.Name}", "DutyShift", shift.Id, before, shift);
            await db.SaveChangesAsync(ct);
            return Results.Ok(shift);
        }).RequireAuthorization(AccessPolicies.GlobalConfigure).MarkConfigurationWrite().Produces<DutyShift>();

        shifts.MapDelete("/{id:int}", async (int id, HttpContext http, IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var shift = await db.DutyShifts.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (shift is null) return Results.NotFound();
            if (await db.NotificationRoutes.AnyAsync(x => x.ShiftId == id, ct)) return EndpointHelpers.BadRequest("仍有通知路由引用该班次");
            db.DutyShifts.Remove(shift);
            Audit.Enqueue(db, http, $"删除班次：{shift.Name}", "DutyShift", shift.Id, shift, null);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequireAuthorization(AccessPolicies.GlobalConfigure).MarkConfigurationWrite();

        var routes = app.MapGroup("/api/notification-routes").AddEndpointFilter<AuditFailuresFilter>();
        routes.MapGet("", async (int? take, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            var size = PageLimits.Resolve(access, take);
            await using var db = await factory.CreateDbContextAsync(ct);
            var query = db.NotificationRoutes.AsNoTracking();
            if (!access.HasGlobal(Permission.Configure))
            {
                var areas = access.AreasWith(Permission.Configure)?.ToArray() ?? [];
                query = query.Where(x => x.AreaId != null && areas.Contains(x.AreaId.Value));
            }
            var page = await PagedQuery.ExecuteAsync(http,
                query.OrderBy(x => x.AreaId).ThenBy(x => x.Name).ThenBy(x => x.Id), size, ct);
            return Results.Ok(page.Items);
        }).RequireAuthorization(AccessPolicies.Configure).Produces<List<NotificationRoute>>();

        routes.MapPost("", async (NotificationRouteRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            if (await RequireRouteAreaAsync(http, request.AreaId, $"创建通知路由：{request.Name}") is { } denied) return denied;
            await using var db = await factory.CreateDbContextAsync(ct);
            var route = new NotificationRoute();
            if (await ApplyAsync(db, route, request, ct) is { } error) return EndpointHelpers.BadRequest(error);
            db.NotificationRoutes.Add(route);
            Audit.Enqueue(db, http, $"创建通知路由：{route.Name}", "NotificationRoute", null, null, route, lateTargetId: () => route.Id);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/notification-routes/{route.Id}", route);
        }).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite().Produces<NotificationRoute>(StatusCodes.Status201Created);

        routes.MapPut("/{id:int}", async (int id, NotificationRouteRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var route = await db.NotificationRoutes.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (route is null) return Results.NotFound();
            // 改区域需新旧两个区域都有配置权限。
            if (await RequireRouteAreaAsync(http, route.AreaId, $"修改通知路由 #{id}") is { } denied) return denied;
            if (await RequireRouteAreaAsync(http, request.AreaId, $"修改通知路由 #{id}") is { } denied2) return denied2;
            var before = CopyRoute(route);
            if (!ConfigRevision.TryAccept(route.Revision, request.Revision, out var revisionIssue))
                return ApiProblem.Conflict(ConfigRevision.ConflictMessage, new[] { revisionIssue!.Value.ToApiIssue() });
            if (await ApplyAsync(db, route, request, ct) is { } error) return EndpointHelpers.BadRequest(error);
            route.Revision = ConfigRevision.Next(before.Revision);
            Audit.Enqueue(db, http, $"修改通知路由：{route.Name}", "NotificationRoute", route.Id, before, route);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException)
            {
                return ApiProblem.Conflict(ConfigRevision.ConflictMessage);
            }
            return Results.Ok(route);
        }).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite().Produces<NotificationRoute>();

        routes.MapDelete("/{id:int}", async (int id, HttpContext http, IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var route = await db.NotificationRoutes.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (route is null) return Results.NotFound();
            if (await RequireRouteAreaAsync(http, route.AreaId, $"删除通知路由 #{id}") is { } denied) return denied;
            db.NotificationRoutes.Remove(route);
            Audit.Enqueue(db, http, $"删除通知路由：{route.Name}", "NotificationRoute", route.Id, route, null);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();
    }

    private static bool CanRoute(AccessContext access, int? areaId) =>
        areaId is int area ? access.Has(Permission.Configure, area) : access.HasGlobal(Permission.Configure);

    private static async Task<IResult?> RequireRouteAreaAsync(HttpContext http, int? areaId, string action)
    {
        var access = await http.GetAccessAsync();
        if (CanRoute(access, areaId)) return null;
        return await Audit.ForbidAsync(http, action, areaId is null ? "全区域路由需要全局配置权限" : $"无权配置区域 #{areaId} 的通知", "NotificationRoute", areaId);
    }

    private static string? Apply(NotificationChannel channel, NotificationChannelRequest request, ISecretProtector secrets)
    {
        var name = request.Name?.Trim() ?? "";
        if (name.Length is 0 or > 100) return "通道名称不能为空且不超过 100 字";
        if (!Enum.IsDefined(request.Type)) return "通道类型无效";
        var settings = request.Settings ?? new NotificationChannelSettings();
        settings.Host = settings.Host?.Trim(); settings.Url = settings.Url?.Trim(); settings.From = settings.From?.Trim();
        settings.UserName = string.IsNullOrWhiteSpace(settings.UserName) ? null : settings.UserName.Trim();
        settings.HeaderName = string.IsNullOrWhiteSpace(settings.HeaderName) ? null : settings.HeaderName.Trim();
        if (settings.Validate(request.Type) is { } error) return error;
        channel.Name = name;
        channel.Type = request.Type;
        channel.Enabled = request.Enabled;
        channel.SettingsJson = settings.ToJson();
        // 凭据：null 或 *** 表示保持不变，空串表示清除，其他值加密保存。
        if (request.Secret is not null && request.Secret != Mask)
        {
            if (request.Secret.Length > 2000) return "凭据过长";
            channel.SecretProtected = request.Secret.Length == 0 ? null : secrets.Protect(request.Secret);
        }
        return null;
    }

    private static string? Apply(DutyShift shift, DutyShiftRequest request)
    {
        var name = request.Name?.Trim() ?? "";
        if (name.Length is 0 or > 100) return "班次名称不能为空且不超过 100 字";
        if (request.StartMinute is < 0 or > 1439 || request.EndMinute is < 0 or > 1439) return "班次起止时间无效";
        if (request.Days is < 1 or > 127) return "至少选择一天";
        shift.Name = name; shift.StartMinute = request.StartMinute; shift.EndMinute = request.EndMinute; shift.Days = request.Days; shift.Enabled = request.Enabled;
        return null;
    }

    private static async Task<string?> ApplyAsync(ConfigDbContext db, NotificationRoute route, NotificationRouteRequest request, CancellationToken ct)
    {
        var name = request.Name?.Trim() ?? "";
        if (name.Length is 0 or > 100) return "路由名称不能为空且不超过 100 字";
        var channel = await db.NotificationChannels.AsNoTracking().FirstOrDefaultAsync(x => x.Id == request.ChannelId, ct);
        if (channel is null) return "通知通道不存在";
        if (request.AreaId is int area && !await db.Areas.AnyAsync(x => x.Id == area, ct)) return "区域不存在";
        if (request.ShiftId is int shift && !await db.DutyShifts.AnyAsync(x => x.Id == shift, ct)) return "班次不存在";
        if (!Enum.IsDefined(request.MinLevel)) return "等级无效";
        if (request.EscalateAfterMinutes is < 1 or > 10080) return "升级时间须在 1～10080 分钟之间";
        if (!Enum.IsDefined(request.ShiftSwitch)) return "跨班重试规则无效";
        var recipients = AlarmNotificationDispatcher.SplitRecipients(request.Recipients);
        if (channel.Type != NotificationChannelType.Webhook && recipients.Count == 0) return "邮件/短信路由必须填写收件人";
        if (channel.Type == NotificationChannelType.Email && recipients.Any(x => !System.Net.Mail.MailAddress.TryCreate(x, out _))) return "收件邮箱格式无效";
        if (channel.Type == NotificationChannelType.SmsHttp && recipients.Any(x => !System.Text.RegularExpressions.Regex.IsMatch(x, @"^\+?[0-9]{5,20}$"))) return "手机号格式无效";
        if (request.EscalateAfterMinutes is null && !request.OnRaise && !request.OnRecover) return "请至少选择触发或恢复通知，或设置升级时间";
        if (request.ShiftSwitch == NotificationShiftSwitch.FallbackChannel && request.FallbackChannelId is null) return "按备用渠道切换时须选择备用渠道";
        if (request.FallbackChannelId is int fallbackId)
        {
            var fallback = await db.NotificationChannels.FirstOrDefaultAsync(x => x.Id == fallbackId, ct);
            if (fallback is null) return "备用渠道不存在";
            if (fallback.Id == request.ChannelId) return "备用渠道不能与主渠道相同";
            if (fallback.Type != NotificationChannelType.Webhook && recipients.Count == 0) return "备用渠道为邮件或短信时必须填写收件人";
            if (fallback.Type == NotificationChannelType.Email && recipients.Any(x => !System.Net.Mail.MailAddress.TryCreate(x, out _))) return "备用渠道收件邮箱格式无效";
            if (fallback.Type == NotificationChannelType.SmsHttp && recipients.Any(x => !System.Text.RegularExpressions.Regex.IsMatch(x, @"^\+?[0-9]{5,20}$"))) return "备用渠道手机号格式无效";
        }
        route.Name = name; route.Enabled = request.Enabled; route.ChannelId = request.ChannelId; route.AreaId = request.AreaId;
        route.MinLevel = request.MinLevel; route.ShiftId = request.ShiftId; route.Recipients = string.Join(",", recipients);
        route.OnRaise = request.EscalateAfterMinutes is null && request.OnRaise;
        route.OnRecover = request.EscalateAfterMinutes is null && request.OnRecover;
        route.EscalateAfterMinutes = request.EscalateAfterMinutes;
        route.IncludeSimulated = request.IncludeSimulated;
        route.ShiftSwitch = request.ShiftSwitch;
        route.FallbackChannelId = request.FallbackChannelId;
        return null;
    }

    private static NotificationRoute CopyRoute(NotificationRoute r) => new()
    {
        Id = r.Id, Name = r.Name, Enabled = r.Enabled, ChannelId = r.ChannelId, AreaId = r.AreaId, MinLevel = r.MinLevel, ShiftId = r.ShiftId,
        Recipients = r.Recipients, OnRaise = r.OnRaise, OnRecover = r.OnRecover, EscalateAfterMinutes = r.EscalateAfterMinutes, IncludeSimulated = r.IncludeSimulated,
        ShiftSwitch = r.ShiftSwitch, FallbackChannelId = r.FallbackChannelId, Revision = r.Revision
    };

    // 投递记录对外视图：区分发送请求（requestedTs）、服务商受理（acceptedTs）与人员确认（confirmedTs），并标注重复风险。
    private static object View(NotificationOutbox item, AlarmEvent? alarm, ReportRun? run) => new
    {
        item.Id, deliveryKey = item.DeliveryKey ?? item.DedupKey, item.AlarmEventId,
        alarmMessage = alarm?.Message ?? (run is null ? null : $"报表 {run.TemplateName} {run.PeriodKey} v{run.Version}"),
        item.ReportRunId, item.RouteId, item.ChannelId, item.Action, item.Status,
        stage = NotificationDeliveryStage.Of(item),
        requestedTs = item.CreatedTs, acceptedTs = item.AcceptedTs, confirmedTs = item.ConfirmedTs, confirmedBy = item.ConfirmedBy,
        item.Attempts, item.MaxAttempts, item.OutcomeUnknown, item.MayDuplicate, item.LastError, item.FinishedTs,
        item.AcknowledgedTs, item.AcknowledgedBy
    };

    private static Task<object> RecentRowAsync(RuntimeDbContext operational, ConfigDbContext config, NotificationOutbox item, AlarmEvent? alarm, ReportRun? run, CancellationToken ct) =>
        Task.FromResult<object>(View(item, alarm, run));

    private static async Task<IReadOnlyList<object>> RecentAsync(IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtime, AccessContext access, int take, CancellationToken ct)
    {
        await using var operational = await runtime.CreateDbContextAsync(ct);
        await using var config = await factory.CreateDbContextAsync(ct);
        var items = await operational.NotificationOutbox.AsNoTracking().OrderByDescending(x => x.Id).Take(400).ToListAsync(ct);
        var alarmIds = items.Where(x => x.AlarmEventId != null).Select(x => x.AlarmEventId!.Value).Distinct().ToList();
        var runIds = items.Where(x => x.ReportRunId != null).Select(x => x.ReportRunId!.Value).Distinct().ToList();
        var alarms = await operational.AlarmEvents.AsNoTracking().Where(x => alarmIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        var runs = await operational.ReportRuns.AsNoTracking().Where(x => runIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        var result = new List<object>();
        foreach (var item in items)
        {
            var alarm = item.AlarmEventId is int alarmId ? alarms.GetValueOrDefault(alarmId) : null;
            var run = item.ReportRunId is long runId ? runs.GetValueOrDefault(runId) : null;
            var allowed = alarm is not null ? EndpointHelpers.CanAlarm(access, Permission.AckAlarm, alarm)
                : run is not null ? access.Has(Permission.AckAlarm, run.AreaId)
                : access.HasAny(Permission.AckAlarm);
            if (!allowed) continue;
            result.Add(await RecentRowAsync(operational, config, item, alarm, run, ct));
            if (result.Count >= take) break;
        }
        return result;
    }

    // 报警通知按报警所在区域、报表投递按报表区域判定权限。
    private sealed record FailedPage(List<FailedRow> Rows, bool HasMore, long? Next);
    private sealed record FailedRow(NotificationOutbox Item, AlarmEvent? Alarm, ReportRun? Run)
    {
        public bool Can(AccessContext access) => Alarm is not null ? EndpointHelpers.CanAlarm(access, Permission.Configure, Alarm)
            : Run is not null ? access.Has(Permission.Configure, Run.AreaId) : access.HasGlobal(Permission.Configure);
        public string Message => Alarm?.Message ?? (Run is null ? "（对象已删除）" : $"报表 {Run.TemplateName} {Run.PeriodKey} v{Run.Version}");
    }
    public const int FailedLimit = 500;
    private const int FailedScanPages = 20;

    // 上限按「当前用户有权处理的条数」计。先按权限留下能处理的，凑满一页后用 before 继续取更早的。
    // 指定 ids 时直接按 id 取（不受上限与可见范围影响），由调用方判定越权。
    private static async Task<FailedPage> FailedAsync(IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtime, bool includeAcknowledged, CancellationToken ct,
        AccessContext? visibleTo = null, long[]? ids = null, long? before = null)
    {
        await using var operational = await runtime.CreateDbContextAsync(ct);
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtimeDb = await runtime.CreateDbContextAsync(ct);
        var query = operational.NotificationOutbox.AsNoTracking().Where(x => x.Status == NotificationOutboxStatus.Failed);
        if (!includeAcknowledged) query = query.Where(x => x.AcknowledgedTs == null);
        if (ids is { Length: > 0 }) query = query.Where(x => ids.Contains(x.Id));
        var limit = ids is { Length: > 0 } ? ids.Length : FailedLimit;
        var want = limit + 1;
        var result = new List<FailedRow>();
        long? scanned = before;
        var hasMore = false;
        for (var page = 0; page < FailedScanPages && result.Count < want; page++)
        {
            var batch = scanned is long b ? query.Where(x => x.Id < b) : query;
            var items = await batch.OrderByDescending(x => x.Id).Take(FailedLimit).ToListAsync(ct);
            if (items.Count == 0) { hasMore = false; break; }
            var alarmIds = items.Where(x => x.AlarmEventId != null).Select(x => x.AlarmEventId!.Value).ToList();
            var runIds = items.Where(x => x.ReportRunId != null).Select(x => x.ReportRunId!.Value).ToList();
            var alarms = await operational.AlarmEvents.AsNoTracking().Where(x => alarmIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
            var runs = await runtimeDb.ReportRuns.AsNoTracking().Where(x => runIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
            var rows = items.Select(x => new FailedRow(x, x.AlarmEventId is int a ? alarms.GetValueOrDefault(a) : null, x.ReportRunId is long r ? runs.GetValueOrDefault(r) : null));
            result.AddRange(visibleTo is null ? rows : rows.Where(x => x.Can(visibleTo)));
            scanned = items[^1].Id;
            if (result.Count >= want) { hasMore = true; break; }
            if (items.Count < FailedLimit) { hasMore = false; break; }
            if (page == FailedScanPages - 1) hasMore = true;
        }
        var trimmed = result.Count > limit ? result.Take(limit).ToList() : result;
        if (trimmed.Count < result.Count) hasMore = true;
        var next = hasMore ? trimmed.Count > 0 ? trimmed.Min(x => x.Item.Id) : scanned : null;
        return new FailedPage(trimmed, hasMore, next);
    }
}
