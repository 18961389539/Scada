using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data;
using Scada.Engine.Health;
using Scada.Engine.Maintenance;

namespace Scada.Engine.Notifications;

public sealed record NotificationDelivery(int RouteId, int ChannelId, string Action, bool Success, string? Error)
{
    public int AlarmEventId { get; init; }
    public int Attempt { get; init; }
    public bool Final { get; init; }
    public string? DeliveryKey { get; init; }
    // 本次失败后服务商是否可能已接收（如应答超时）。
    public bool OutcomeUnknown { get; init; }
    // 该投递是否属于“结果未知后在非幂等渠道上重试”，下游可能已产生重复通知。
    public bool MayDuplicate { get; init; }
}

// 报警通知分发：按优先级（等级）、区域、班次把报警路由到邮件/webhook/短信通道；未确认超时按升级路由再发。
// 入口只入队不等待网络；每次投递写 AlarmNotificationLog 并在报警时间线留痕。
public sealed class AlarmNotificationDispatcher : BackgroundService, IAlarmNotifier, IHealthContributor
{
    private readonly IDbContextFactory<ConfigDbContext> _factory;
    private readonly IDbContextFactory<RuntimeDbContext> _runtime;
    private readonly AccessModelProvider _access;
    private readonly ISecretProtector _secrets;
    private readonly IReadOnlyDictionary<NotificationChannelType, INotificationSender> _senders;
    private readonly ScadaSettings _settings;
    private readonly ILogger _logger;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Channel<(AlarmEvent Alarm, string Action)> _queue =
        Channel.CreateBounded<(AlarmEvent, string)>(new BoundedChannelOptions(1000) { FullMode = BoundedChannelFullMode.Wait, SingleReader = true });
    private readonly SemaphoreSlim _drainGate = new(1, 1);
    private long _sent, _failed, _dropped, _spilled;
    private string? _lastError;
    private readonly ILegacyAlarmWebhookDelivery? _legacyWebhook;

    public AlarmNotificationDispatcher(
        IDbContextFactory<ConfigDbContext> factory,
        IDbContextFactory<RuntimeDbContext> runtime,
        AccessModelProvider access,
        ISecretProtector secrets,
        IEnumerable<INotificationSender> senders,
        IOptions<ScadaSettings> options,
        ILogger<AlarmNotificationDispatcher> logger,
        Func<DateTimeOffset>? clock = null,
        ILegacyAlarmWebhookDelivery? legacyWebhook = null)
    {
        _factory = factory;
        _runtime = runtime;
        _access = access;
        _secrets = secrets;
        _senders = senders.GroupBy(x => x.Type).ToDictionary(g => g.Key, g => g.Last());
        _settings = options.Value;
        _logger = logger;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _legacyWebhook = legacyWebhook;
    }

    public const int EscalationScanBatchSize = 500;
    public const int EscalationScanMaxBatches = 20;

    // 稳定投递标识：事件+动作+渠道+接收方（规范化排序后取摘要）。重试与跨班沿用同一标识，
    // 只有目标（渠道或接收方）真正变化时才生成新标识。
    public static string DeliveryKey(int alarmEventId, string action, int channelId, IReadOnlyList<string> recipients) =>
        $"alarm:{alarmEventId}:{action}:ch:{channelId}:rcpt:{RecipientDigest(recipients)}";

    public static string ReportDeliveryKey(long runId, int channelId, IReadOnlyList<string> recipients) =>
        $"report:{runId}:ch:{channelId}:rcpt:{RecipientDigest(recipients)}";

    private static string RecipientDigest(IEnumerable<string> recipients)
    {
        var canonical = string.Join("\n", recipients.Select(x => x.Trim().ToLowerInvariant()).Where(x => x.Length > 0)
            .Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal));
        if (canonical.Length == 0) return "none";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)))[..16].ToLowerInvariant();
    }

    // 抢占期限：须大于任何通道的发送超时上限（见 NotificationChannelSettings.MaxTimeoutMs）。
    public const long LeaseMs = 5 * 60_000L;
    public long Sent => Interlocked.Read(ref _sent);
    public long Failed => Interlocked.Read(ref _failed);
    public long Dropped => Interlocked.Read(ref _dropped);
    public long Spilled => Interlocked.Read(ref _spilled);
    public string? LastError => _lastError;
    // 最近一次投递后的发件箱快照：待发（含重试中）与最终失败条数，供 /health 同步读取。
    public int Pending => Volatile.Read(ref _pending);
    // 主备部署时由宿主设置：备机不发送通知、不做升级扫描，避免与主机重复外发。
    public Func<bool> IsActive { get; set; } = () => true;
    public int FinalFailed => Volatile.Read(ref _finalFailed);
    private int _pending, _finalFailed;

    public IReadOnlyList<string> Warnings()
    {
        var warnings = new List<string>();
        if (FinalFailed > 0)
            warnings.Add($"最近 24 小时有 {FinalFailed} 条报警通知最终发送失败（未知悉），详见报警通知页、报警时间线或诊断包 notifications.json");
        var spilled = Spilled;
        if (spilled > 0)
            warnings.Add($"报警外发队列已满 {spilled} 次，这些通知已直接写入发件箱，等待后续投递");
        var dropped = Dropped;
        if (dropped > 0)
            warnings.Add($"报警外发有 {dropped} 次在队列满且写入发件箱失败后丢失");
        return warnings;
    }

    // 健康聚合通过接口收集；此处统一成 SystemWarning，代码值沿用 /health 客户端已有的分类。
    IEnumerable<SystemWarning> IHealthContributor.HealthWarnings() =>
        Warnings().Select(message => new SystemWarning("alarm_notification_failed", message));

    public async Task PublishAlarmAsync(AlarmEvent alarm, string action, CancellationToken cancellationToken = default)
    {
        if (action is not ("raise" or "recover" or "unshelve" or "unsuppress")) return;
        var copy = Clone(alarm);
        if (_queue.Writer.TryWrite((copy, action))) return;
        // 备机不外发。队列满时不再丢弃：直接写入发件箱，由后续 Drain 投递。
        if (!IsActive()) return;
        try
        {
            await EnqueueMatchingAsync(copy, action, cancellationToken);
            Interlocked.Increment(ref _spilled);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            Interlocked.Increment(ref _dropped);
            _logger.LogError(ex, "报警外发队列已满，改写入发件箱失败");
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var scan = Task.Run(() => EscalationLoopAsync(stoppingToken), stoppingToken);
        try
        {
            await foreach (var (alarm, action) in _queue.Reader.ReadAllAsync(stoppingToken))
            {
                if (!IsActive()) continue;
                try { await ProcessAsync(alarm, action, stoppingToken); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                catch (Exception ex) { _logger.LogWarning(ex, "报警通知分发失败"); }
            }
        }
        catch (OperationCanceledException) { }
        try { await scan; } catch (OperationCanceledException) { }
    }

    private async Task EscalationLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(_settings.AlarmEscalationScanSec, 1)));
        var nextPurge = 0L;
        while (await timer.WaitForNextTickAsync(ct))
        {
            if (!IsActive()) continue;
            if (Environment.TickCount64 >= nextPurge)
            {
                nextPurge = Environment.TickCount64 + 3_600_000;
                try { await PurgeAsync(ct); }
                catch (Exception ex) when (ex is not OperationCanceledException) { _logger.LogWarning(ex, "发件箱清理失败"); }
            }
            try { await ScanEscalationsAsync(ct); } // 内含 DrainAsync：顺带重试到期的失败通知
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { _logger.LogWarning(ex, "报警升级扫描失败"); }
        }
    }

    // 处理一条报警事件：匹配路由写入发件箱（幂等），随即投递到期条目；返回本报警的投递结果（测试与诊断用）。
    public async Task<IReadOnlyList<NotificationDelivery>> ProcessAsync(AlarmEvent alarm, string action, CancellationToken ct = default)
    {
        await EnqueueMatchingAsync(alarm, action, ct);
        return (await DrainAsync(ct)).Where(x => x.AlarmEventId == alarm.Id).ToList();
    }

    // 只入队、不在调用方线程上发送。队列溢出时走这里，避免报警引擎被邮件发送堵住，也不把通知丢掉。
    private async Task EnqueueMatchingAsync(AlarmEvent alarm, string action, CancellationToken ct)
    {
        if (action is "unshelve" or "unsuppress")
        {
            // 暂挂/抑制解除后仍活动且未确认，按新触发补发（已入发件箱的路由不重复）。
            if (alarm.EndTs is not null || alarm.AckTs is not null) return;
            action = "raise";
        }
        if (!AlarmStates.Annunciated(alarm)) return;

        await using var db = await _factory.CreateDbContextAsync(ct);
        var routes = await MatchingRoutesAsync(db, alarm, escalation: false, ct);
        foreach (var (route, channel) in routes.Where(r => action == "raise" ? r.Route.OnRaise : r.Route.OnRecover))
            await EnqueueAsync(alarm.Id, route.Id, channel.Id, action, route.Recipients, ct);
    }

    public async Task<IReadOnlyList<NotificationDelivery>> ScanEscalationsAsync(CancellationToken ct = default)
    {
        await using (var db = await _factory.CreateDbContextAsync(ct))
        await using (var runtime = await _runtime.CreateDbContextAsync(ct))
        {
            var escalations = await db.NotificationRoutes.AsNoTracking().Where(x => x.Enabled && x.EscalateAfterMinutes != null).ToListAsync(ct);
            if (escalations.Count > 0)
            {
                var now = _clock().ToUnixTimeMilliseconds();
                var minMs = escalations.Min(x => Math.Max(x.EscalateAfterMinutes!.Value, 0)) * 60_000L;
                long? afterStart = null;
                var afterId = 0;
                for (var batch = 0; batch < EscalationScanMaxBatches; batch++)
                {
                    var query = runtime.AlarmEvents.AsNoTracking()
                        .Where(x => x.EndTs == null && x.AckTs == null && !x.Shelved && !x.Suppressed && !x.Chattering && x.StartTs <= now - minMs);
                    if (afterStart is long start)
                        query = query.Where(x => x.StartTs > start || x.StartTs == start && x.Id > afterId);
                    var candidates = await query.OrderBy(x => x.StartTs).ThenBy(x => x.Id).Take(EscalationScanBatchSize).ToListAsync(ct);
                    if (candidates.Count == 0) break;
                    var ids = candidates.Select(x => x.Id).ToList();
                    var existing = (await runtime.NotificationOutbox.AsNoTracking()
                        .Where(x => x.Action == "escalate" && x.AlarmEventId != null && ids.Contains(x.AlarmEventId.Value))
                        .Select(x => new { x.DedupKey, x.DeliveryKey })
                        .ToListAsync(ct))
                        .SelectMany(x => new[] { x.DedupKey, x.DeliveryKey ?? "" })
                        .ToHashSet(StringComparer.Ordinal);
                    foreach (var alarm in candidates)
                        foreach (var (route, channel) in await MatchingRoutesAsync(db, alarm, escalation: true, ct))
                            if (now - alarm.StartTs >= route.EscalateAfterMinutes!.Value * 60_000L
                                && !existing.Contains(DeliveryKey(alarm.Id, "escalate", channel.Id, SplitRecipients(route.Recipients)))
                                && !existing.Contains($"escalate:{alarm.Id}:{route.Id}")) // 升级前旧版发件箱行按路由去重，升级后不重复补发
                                await EnqueueAsync(alarm.Id, route.Id, channel.Id, "escalate", route.Recipients, ct);
                    afterStart = candidates[^1].StartTs;
                    afterId = candidates[^1].Id;
                    if (candidates.Count < EscalationScanBatchSize) break;
                }
            }
        }
        return await DrainAsync(ct);
    }

    // 幂等入队：DedupKey/DeliveryKey 唯一约束保证同一“事件+动作+渠道+接收方”只有一行，
    // 扫描、手动与事件触发并发时也只发一次；路由改动但目标相同不会重复通知。
    private async Task<bool> EnqueueAsync(int alarmId, int routeId, int channelId, string action, string? recipients, CancellationToken ct)
    {
        if (alarmId <= 0) return false;
        var key = DeliveryKey(alarmId, action, channelId, SplitRecipients(recipients));
        var legacyKey = $"{action}:{alarmId}:{routeId}"; // 升级前旧版幂等键：已有行视为同一投递，避免重启后补发
        await using var db = await _runtime.CreateDbContextAsync(ct);
        if (await db.NotificationOutbox.AnyAsync(x => x.DedupKey == key || x.DeliveryKey == key || x.DedupKey == legacyKey, ct)) return false;
        var now = _clock().ToUnixTimeMilliseconds();
        db.NotificationOutbox.Add(new NotificationOutbox
        {
            DedupKey = key, DeliveryKey = key, AlarmEventId = alarmId, RouteId = routeId, ChannelId = channelId, Action = action,
            MaxAttempts = Math.Max(_settings.NotificationMaxAttempts, 1), NextAttemptTs = now, CreatedTs = now
        });
        try { await db.SaveChangesAsync(ct); return true; }
        catch (DbUpdateException) { return false; } // 并发入队撞上唯一约束：已有人入队
    }

    // 报表邮件入队：与报警通知共用发件箱（重试、退避、重启续发、去重、清理一致）。只支持邮件通道（需要附件）。
    public async Task<bool> EnqueueReportAsync(long runId, int channelId, string recipients, CancellationToken ct = default)
    {
        await using var db = await _runtime.CreateDbContextAsync(ct);
        // 报表按“报表运行×通道”去重（收件人变化不重复发送）；投递标识仍包含收件方摘要供下游幂等。
        var key = $"report:{runId}:{channelId}";
        var deliveryKey = ReportDeliveryKey(runId, channelId, SplitRecipients(recipients));
        if (await db.NotificationOutbox.AnyAsync(x => x.DedupKey == key || x.DeliveryKey == deliveryKey, ct)) return false;
        var now = _clock().ToUnixTimeMilliseconds();
        db.NotificationOutbox.Add(new NotificationOutbox
        {
            DedupKey = key, DeliveryKey = deliveryKey, ReportRunId = runId, RouteId = 0, ChannelId = channelId, Action = "report", Recipients = recipients,
            MaxAttempts = Math.Max(_settings.NotificationMaxAttempts, 1), NextAttemptTs = now, CreatedTs = now
        });
        try { await db.SaveChangesAsync(ct); return true; }
        catch (DbUpdateException) { return false; }
    }

    private async Task<NotificationDelivery> DeliverReportAsync(ConfigDbContext config, RuntimeDbContext runtime, NotificationOutbox item, long runId, CancellationToken ct)
    {
        var run = await runtime.ReportRuns.AsNoTracking().FirstOrDefaultAsync(x => x.Id == runId, ct);
        var channel = await config.NotificationChannels.AsNoTracking().FirstOrDefaultAsync(x => x.Id == item.ChannelId, ct);
        var deliveryKey = item.DeliveryKey ?? item.DedupKey;
        string? error = null; var permanent = false; var ambiguous = false;
        var idempotent = channel is not null && NotificationChannelSettings.Parse(channel.SettingsJson).SupportsIdempotency;
        if (run is null || channel is null) { error = "报表或通道已删除"; permanent = true; }
        else if (!channel.Enabled) { error = "通道已停用"; permanent = true; }
        else if (channel.Type != NotificationChannelType.Email || !_senders.TryGetValue(channel.Type, out var sender)) { error = "报表只能经邮件通道发送"; permanent = true; }
        else
        {
            try
            {
                var attachments = new List<NotificationAttachment>();
                foreach (var (stored, hash, type) in new[] { (run.XlsxPath, run.XlsxSha256, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"), (run.PdfPath, run.PdfSha256, "application/pdf") })
                {
                    if (string.IsNullOrEmpty(stored)) continue;
                    var path = ReportArchivePaths.Resolve(_settings.ReportsRoot, stored);
                    if (!File.Exists(path)) { permanent = true; throw new FileNotFoundException($"归档文件不存在：{Path.GetFileName(path)}"); }
                    var bytes = await File.ReadAllBytesAsync(path, ct);
                    if (!string.Equals(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)), hash, StringComparison.OrdinalIgnoreCase))
                    { permanent = true; throw new InvalidDataException($"归档文件校验失败：{Path.GetFileName(path)}"); }
                    attachments.Add(new(Path.GetFileName(path), bytes, type));
                }
                var settings = NotificationChannelSettings.Parse(channel.SettingsJson);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(settings.EffectiveTimeoutMs(channel.Type) + 1000);
                var subject = $"[SCADA 报表] {run.TemplateName} {run.PeriodKey} v{run.Version}";
                var body = $"{run.TemplateName}\n周期：{run.PeriodKey}\n版本：v{run.Version}（{run.Trigger}，{run.GeneratedBy}）\n附件为归档文件，内容不可修改。";
                try { await sender.SendAsync(settings, Secret(channel), SplitRecipients(item.Recipients), new NotificationMessage(subject, body, new { reportRunId = run.Id }) { DeliveryKey = deliveryKey, Attachments = attachments }, timeout.Token); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new TimeoutException($"发送超时（{settings.EffectiveTimeoutMs(channel.Type)} ms）"); }
                Interlocked.Increment(ref _sent);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                error = ex.Message.Length > 480 ? ex.Message[..480] : ex.Message;
                ambiguous = ex is TimeoutException or HttpRequestException or IOException or System.Net.Sockets.SocketException;
                Interlocked.Increment(ref _failed); _lastError = error;
            }
        }
        var now = _clock().ToUnixTimeMilliseconds();
        item.LeaseUntilTs = null; item.LastError = error;
        item.OutcomeUnknown = error is not null && ambiguous;
        if (error is null) { item.Status = NotificationOutboxStatus.Sent; item.SentTs = now; item.AcceptedTs = now; item.FinishedTs = now; item.OutcomeUnknown = false; }
        else if (permanent || item.Attempts >= item.MaxAttempts) { item.Status = NotificationOutboxStatus.Failed; item.FinishedTs = now; }
        else
        {
            item.Status = NotificationOutboxStatus.Pending;
            if (ambiguous && !idempotent) item.MayDuplicate = true;
            var backoff = Math.Min(Math.Max(_settings.NotificationRetryBaseSec, 0) * Math.Pow(2, item.Attempts - 1), Math.Max(_settings.NotificationRetryMaxSec, 0));
            item.NextAttemptTs = now + (long)(backoff * 1000);
        }
        await runtime.SaveChangesAsync(ct);
        return new(0, item.ChannelId, item.Action, error is null, error) { Attempt = item.Attempts, Final = item.Status != NotificationOutboxStatus.Pending, DeliveryKey = deliveryKey, OutcomeUnknown = item.OutcomeUnknown, MayDuplicate = item.MayDuplicate };
    }

    // 投递所有到期条目。每条先以条件更新“认领”（Pending→Sending 并占租约），认领成功者才发送，避免多处并发重复发送。
    // 租约过期的 Sending（进程在发送中崩溃）会被重新认领；这类情况下接收端可能收到一次重复，属于至少一次语义。
    public async Task<IReadOnlyList<NotificationDelivery>> DrainAsync(CancellationToken ct = default)
    {
        var results = new List<NotificationDelivery>();
        await _drainGate.WaitAsync(ct);
        try
        {
            var now = _clock().ToUnixTimeMilliseconds();
            List<long> due;
            await using (var db = await _runtime.CreateDbContextAsync(ct))
            {
                due = await db.NotificationOutbox.AsNoTracking()
                    .Where(x => (x.Status == NotificationOutboxStatus.Pending && x.NextAttemptTs <= now)
                        || (x.Status == NotificationOutboxStatus.Sending && x.LeaseUntilTs < now))
                    .OrderBy(x => x.NextAttemptTs).Select(x => x.Id).Take(200).ToListAsync(ct);
            }
            foreach (var id in due)
                if (await DeliverOutboxAsync(id, now, ct) is { } delivery) results.Add(delivery);
        }
        finally { _drainGate.Release(); }
        try
        {
            var stats = await OutboxStatsAsync(ct);
            _pending = stats.Pending; _finalFailed = stats.Failed;
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { _logger.LogDebug(ex, "统计发件箱失败"); }
        return results;
    }

    // Failed 只统计最近 24 小时内最终失败且未“已知悉”的条目。
    public async Task<(int Pending, int Failed, int Sent)> OutboxStatsAsync(CancellationToken ct = default)
    {
        await using var db = await _runtime.CreateDbContextAsync(ct);
        var since = _clock().ToUnixTimeMilliseconds() - 24 * 3_600_000L;
        var groups = await db.NotificationOutbox.AsNoTracking().Where(x => x.Status != NotificationOutboxStatus.Failed).GroupBy(x => x.Status).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        int Count(string s) => groups.FirstOrDefault(x => x.Key == s)?.Count ?? 0;
        var failed = await db.NotificationOutbox.CountAsync(x => x.Status == NotificationOutboxStatus.Failed && x.AcknowledgedTs == null && x.FinishedTs >= since, ct);
        return (Count(NotificationOutboxStatus.Pending) + Count(NotificationOutboxStatus.Sending), failed, Count(NotificationOutboxStatus.Sent));
    }

    public async Task RefreshStatsAsync(CancellationToken ct = default)
    {
        var stats = await OutboxStatsAsync(ct);
        _pending = stats.Pending; _finalFailed = stats.Failed;
    }

    public sealed record OutboxRetryResult(int Retried, int Skipped, IReadOnlyList<string> Reasons);

    // 人工重试：重置尝试次数并重新进入待发。已确认/已恢复的升级跳过。知悉标记保留，因此重试本身不重新构成健康缺口。
    public async Task<OutboxRetryResult> RetryFailedAsync(IReadOnlyCollection<long> ids, CancellationToken ct = default)
    {
        if (ids.Count == 0) return new(0, 0, []);
        await using var runtime = await _runtime.CreateDbContextAsync(ct);
        var items = await runtime.NotificationOutbox.Where(x => ids.Contains(x.Id) && x.Status == NotificationOutboxStatus.Failed).ToListAsync(ct);
        var retried = 0;
        var skipped = 0;
        var reasons = new List<string>();
        var now = _clock().ToUnixTimeMilliseconds();
        foreach (var item in items)
        {
            if (item.Action == "escalate" && item.AlarmEventId is int alarmId)
            {
                var alarm = await runtime.AlarmEvents.AsNoTracking().FirstOrDefaultAsync(x => x.Id == alarmId, ct);
                if (alarm is not null && (alarm.AckTs is not null || alarm.EndTs is not null))
                {
                    skipped++;
                    reasons.Add($"#{item.Id} 报警已确认或已恢复，升级不再发送");
                    continue;
                }
            }
            item.Status = NotificationOutboxStatus.Pending;
            item.Attempts = 0;
            item.NextAttemptTs = now;
            item.FinishedTs = null;
            item.LeaseUntilTs = null;
            item.LastError = null;
            retried++;
        }
        if (retried > 0) await runtime.SaveChangesAsync(ct);
        return new(retried, skipped, reasons);
    }

    private async Task<NotificationDelivery> DeliverLegacyOutboxAsync(RuntimeDbContext runtime, NotificationOutbox item, CancellationToken ct)
    {
        var alarm = item.AlarmEventId is int alarmId
            ? await runtime.AlarmEvents.AsNoTracking().FirstOrDefaultAsync(x => x.Id == alarmId, ct)
            : null;
        string? error;
        if (_legacyWebhook is null || !_legacyWebhook.Enabled) error = "未配置 AlarmWebhookUrl";
        else if (alarm is null) error = "报警已删除";
        else error = await _legacyWebhook.DeliverAsync(alarm, item.Action, ct);

        var finalNow = _clock().ToUnixTimeMilliseconds();
        var permanent = alarm is null || _legacyWebhook is null || !_legacyWebhook.Enabled;
        item.LeaseUntilTs = null;
        item.LastError = error;
        if (error is null)
        {
            item.Status = NotificationOutboxStatus.Sent;
            item.SentTs = finalNow; item.AcceptedTs = finalNow; item.FinishedTs = finalNow;
        }
        else if (permanent || item.Attempts >= item.MaxAttempts)
        {
            item.Status = NotificationOutboxStatus.Failed; item.FinishedTs = finalNow;
        }
        else
        {
            item.Status = NotificationOutboxStatus.Pending;
            var backoff = Math.Min(Math.Max(_settings.NotificationRetryBaseSec, 0) * Math.Pow(2, item.Attempts - 1), Math.Max(_settings.NotificationRetryMaxSec, 0));
            item.NextAttemptTs = finalNow + (long)(backoff * 1000);
        }

        if (alarm is not null)
        {
            var label = "旧版 webhook";
            if (error is null)
                runtime.AlarmNotificationLogs.Add(new AlarmNotificationLog { AlarmEventId = alarm.Id, RouteId = 0, ChannelId = 0, Action = item.Action, Ts = finalNow, Success = true, Error = null });
            else
                runtime.AlarmNotificationLogs.Add(new AlarmNotificationLog { AlarmEventId = alarm.Id, RouteId = 0, ChannelId = 0, Action = item.Action, Ts = finalNow, Success = false, Error = error });
            string? note = error is null
                ? $"{label}：已发送（第 {item.Attempts} 次）"
                : item.Status == NotificationOutboxStatus.Failed
                    ? $"{label}：最终失败（共 {item.Attempts} 次）{error}"
                    : $"{label}：第 {item.Attempts} 次失败，稍后重试：{error}";
            runtime.AlarmActivities.Add(new AlarmActivity
            {
                AlarmEventId = alarm.Id, Ts = finalNow,
                Action = item.Status == NotificationOutboxStatus.Failed ? "notify-failed" : "notify",
                Note = note
            });
        }
        await runtime.SaveChangesAsync(ct);
        return new(item.RouteId, item.ChannelId, item.Action, error is null, error) { AlarmEventId = item.AlarmEventId ?? 0, Attempt = item.Attempts, Final = item.Status != NotificationOutboxStatus.Pending, DeliveryKey = item.DeliveryKey ?? item.DedupKey };
    }

    // 保留期清理：删除早于保留天数的已发送/最终失败/已转交记录；待发与发送中的记录永不清理。
    public async Task<int> PurgeAsync(CancellationToken ct = default)
    {
        var cutoff = _clock().ToUnixTimeMilliseconds() - Math.Max(1, _settings.NotificationOutboxRetentionDays) * 86_400_000L;
        await using var db = await _runtime.CreateDbContextAsync(ct);
        var removed = await db.NotificationOutbox
            .Where(x => (x.Status == NotificationOutboxStatus.Sent || x.Status == NotificationOutboxStatus.Failed || x.Status == NotificationOutboxStatus.Reassigned) && (x.FinishedTs ?? x.CreatedTs) < cutoff)
            .ExecuteDeleteAsync(ct);
        if (removed > 0) _logger.LogInformation("已清理 {Count} 条过期发件箱记录", removed);
        return removed;
    }

    private async Task<NotificationDelivery?> DeliverOutboxAsync(long id, long now, CancellationToken ct)
    {
        var (delivery, followUpId) = await DeliverOnceAsync(id, now, ct);
        if (followUpId is long next)
            return await DeliverOutboxAsync(next, now, ct) ?? delivery;
        return delivery;
    }

    // 单次投递步骤：返回投递结果；若按规则转交到新投递行，则返回后续行号，由调用方在上下文释放后再发送。
    private async Task<(NotificationDelivery? Delivery, long? FollowUpId)> DeliverOnceAsync(long id, long now, CancellationToken ct)
    {
        await using var runtime = await _runtime.CreateDbContextAsync(ct);
        await using var config = await _factory.CreateDbContextAsync(ct);
        var lease = now + LeaseMs;
        var claimed = await runtime.NotificationOutbox
            .Where(x => x.Id == id && ((x.Status == NotificationOutboxStatus.Pending && x.NextAttemptTs <= now) || (x.Status == NotificationOutboxStatus.Sending && x.LeaseUntilTs < now)))
            .ExecuteUpdateAsync(u => u.SetProperty(x => x.Status, NotificationOutboxStatus.Sending).SetProperty(x => x.LeaseUntilTs, lease).SetProperty(x => x.Attempts, x => x.Attempts + 1), ct);
        if (claimed != 1) return (null, null);

        var item = await runtime.NotificationOutbox.SingleAsync(x => x.Id == id, ct);
        var deliveryKey = item.DeliveryKey ?? item.DedupKey;
        item.DeliveryKey ??= deliveryKey;
        if (item.ReportRunId is long reportRunId) return (await DeliverReportAsync(config, runtime, item, reportRunId, ct), null);
        if (_legacyWebhook is not null && _legacyWebhook.IsLegacy(item))
            return (await DeliverLegacyOutboxAsync(runtime, item, ct), null);
        var alarm = await runtime.AlarmEvents.AsNoTracking().FirstOrDefaultAsync(x => x.Id == item.AlarmEventId, ct);
        var route = await config.NotificationRoutes.AsNoTracking().FirstOrDefaultAsync(x => x.Id == item.RouteId, ct);
        var channel = await config.NotificationChannels.AsNoTracking().FirstOrDefaultAsync(x => x.Id == item.ChannelId, ct);
        var channelSettings = channel is null ? null : NotificationChannelSettings.Parse(channel.SettingsJson);
        var priorOutcomeUnknown = item.OutcomeUnknown;

        // 跨班重试：原路由绑定的班次已结束，按规则转交当前在班的匹配路由（新目标产生新的投递标识，原行保留为已转交）。
        if (alarm is not null && route is not null && item.Attempts > 1
            && route.ShiftSwitch == NotificationShiftSwitch.FollowOnDuty
            && !await ShiftStillActiveAsync(config, route, ct))
        {
            var replacement = await FindOnDutyRouteAsync(config, route, alarm, item.Action, ct);
            if (replacement is not null && (replacement.ChannelId != item.ChannelId || !SameRecipients(replacement.Recipients, route.Recipients)))
            {
                var followUp = await ReassignAsync(runtime, item, alarm, route, channel, replacement.Id, replacement.ChannelId, replacement.Recipients,
                    $"跨班重试：转交当班路由「{replacement.Name}」", now, ct);
                if (followUp is long nextId) return (null, nextId);
                return (new NotificationDelivery(route.Id, item.ChannelId, item.Action, true, null)
                { AlarmEventId = alarm.Id, Attempt = item.Attempts, Final = true, DeliveryKey = deliveryKey }, null);
            }
        }

        string? error = null;
        var ambiguous = false;
        var skipped = false;
        if (alarm is null || route is null || channel is null) error = "报警、路由或通道已删除";
        else if (!route.Enabled) error = "路由或通道已停用";
        else if (item.Action == "escalate" && (alarm.AckTs is not null || alarm.EndTs is not null)) skipped = true; // 已确认/恢复：升级不再需要，按完成处理
        else if (!channel.Enabled)
        {
            var fallback = route.FallbackChannelId is int fbId && fbId != channel.Id
                ? await config.NotificationChannels.AsNoTracking().FirstOrDefaultAsync(x => x.Id == fbId, ct) : null;
            if (fallback is not null && fallback.Enabled)
            {
                var followUp = await ReassignAsync(runtime, item, alarm, route, channel, route.Id, fallback.Id, route.Recipients,
                    $"主通道「{channel.Name}」已停用，转备用渠道「{fallback.Name}」", now, ct);
                if (followUp is long nextId) return (null, nextId);
                return (new NotificationDelivery(route.Id, fallback.Id, item.Action, true, null)
                { AlarmEventId = alarm.Id, Attempt = item.Attempts, Final = true, DeliveryKey = deliveryKey }, null);
            }
            error = "路由或通道已停用";
        }
        else
        {
            // 上一次结果未知（如应答超时）后重试：幂等渠道沿用同一投递标识由下游去重；非幂等渠道明确标记可能重复。
            if (priorOutcomeUnknown && channelSettings?.SupportsIdempotency != true) item.MayDuplicate = true;
            item.OutcomeUnknown = false;
            var outcome = await SendAsync(config, alarm, route, channel, item.Action, deliveryKey, ct);
            error = outcome.Error;
            ambiguous = outcome.Ambiguous;
            if (error is not null && route.FallbackChannelId is int fallbackId && fallbackId != channel.Id)
            {
                var fallback = await config.NotificationChannels.AsNoTracking().FirstOrDefaultAsync(x => x.Id == fallbackId, ct);
                if (fallback is not null && fallback.Enabled)
                {
                    var followUp = await ReassignAsync(runtime, item, alarm, route, channel, route.Id, fallback.Id, route.Recipients,
                        $"主通道「{channel.Name}」发送失败，转备用渠道「{fallback.Name}」", now, ct, originalError: error);
                    if (followUp is long nextId) return (null, nextId);
                    return (new NotificationDelivery(route.Id, fallback.Id, item.Action, true, null)
                    { AlarmEventId = alarm.Id, Attempt = item.Attempts, Final = true, DeliveryKey = deliveryKey }, null);
                }
            }
        }

        var finalNow = _clock().ToUnixTimeMilliseconds();
        var permanent = alarm is null || route is null || channel is null || !route.Enabled || !channel.Enabled;
        item.LeaseUntilTs = null;
        item.LastError = error;
        item.OutcomeUnknown = error is not null && ambiguous;
        if (error is null)
        {
            item.Status = NotificationOutboxStatus.Sent;
            item.SentTs = finalNow; item.FinishedTs = finalNow;
            // 升级因已确认/恢复而跳过时并未经服务商受理，不能写服务商受理时间。
            if (!skipped) item.AcceptedTs = finalNow;
            item.OutcomeUnknown = false;
        }
        else if (permanent || item.Attempts >= item.MaxAttempts)
        {
            item.Status = NotificationOutboxStatus.Failed; item.FinishedTs = finalNow;
        }
        else
        {
            item.Status = NotificationOutboxStatus.Pending;
            if (ambiguous && channelSettings?.SupportsIdempotency != true) item.MayDuplicate = true;
            var backoff = Math.Min(Math.Max(_settings.NotificationRetryBaseSec, 0) * Math.Pow(2, item.Attempts - 1), Math.Max(_settings.NotificationRetryMaxSec, 0));
            item.NextAttemptTs = finalNow + (long)(backoff * 1000);
        }

        if (alarm is not null)
        {
            var label = item.Action == "escalate" ? "升级通知" : "通知";
            var name = route?.Name ?? $"#{item.RouteId}";
            var via = channel?.Name ?? $"#{item.ChannelId}";
            var priorNote = priorOutcomeUnknown
                ? (channelSettings?.SupportsIdempotency == true ? "（上次应答未知，按幂等键重试）" : "（上次应答未知且未启用幂等，可能重复）")
                : "";
            var retryNote = ambiguous
                ? (channelSettings?.SupportsIdempotency == true ? "（应答超时，结果未知；重试将带幂等键）" : "（应答超时，结果未知；重试可能重复）")
                : "";
            if (!skipped)
                runtime.AlarmNotificationLogs.Add(new AlarmNotificationLog { AlarmEventId = alarm.Id, RouteId = item.RouteId, ChannelId = item.ChannelId, Action = item.Action, Ts = finalNow, Success = error is null, Error = error });
            string? note = skipped ? null
                : error is null ? $"{label}「{name}」经 {via}：已发送（第 {item.Attempts} 次）{priorNote}"
                : item.Status == NotificationOutboxStatus.Failed ? $"{label}「{name}」经 {via}：最终失败（共 {item.Attempts} 次）{error}{retryNote}"
                : $"{label}「{name}」经 {via}：第 {item.Attempts} 次失败，{TimeSpan.FromMilliseconds(item.NextAttemptTs - finalNow).TotalSeconds:0} 秒后重试：{error}{retryNote}";
            if (note is not null)
                runtime.AlarmActivities.Add(new AlarmActivity
                {
                    AlarmEventId = alarm.Id, Ts = finalNow,
                    Action = item.Status == NotificationOutboxStatus.Failed ? "notify-failed" : item.Action == "escalate" ? "escalate" : "notify",
                    Note = note
                });
        }
        await runtime.SaveChangesAsync(ct);
        return (new NotificationDelivery(item.RouteId, item.ChannelId, item.Action, error is null, error)
        {
            AlarmEventId = item.AlarmEventId ?? 0, Attempt = item.Attempts, Final = item.Status != NotificationOutboxStatus.Pending,
            DeliveryKey = deliveryKey, OutcomeUnknown = item.OutcomeUnknown, MayDuplicate = item.MayDuplicate
        }, null);
    }

    // 转交当班路由或备用渠道：旧行标记为 Reassigned 留痕，新目标按“事件+动作+新渠道+新接收方”生成新投递行。
    private async Task<long?> ReassignAsync(RuntimeDbContext runtime, NotificationOutbox item, AlarmEvent alarm, NotificationRoute route, NotificationChannel? channel,
        int newRouteId, int newChannelId, string newRecipients, string reason, long now, CancellationToken ct, string? originalError = null)
    {
        var key = DeliveryKey(alarm.Id, item.Action, newChannelId, SplitRecipients(newRecipients));
        var finalNow = _clock().ToUnixTimeMilliseconds();
        var detail = originalError is null ? reason : $"{reason}：{originalError}";
        if (detail.Length > 480) detail = detail[..480];
        item.LeaseUntilTs = null;
        item.Status = NotificationOutboxStatus.Reassigned;
        item.FinishedTs = finalNow;
        item.LastError = detail;

        var target = await runtime.NotificationOutbox.FirstOrDefaultAsync(x => x.DedupKey == key || x.DeliveryKey == key, ct);
        long? pendingId = null;
        NotificationOutbox? created = null;
        if (target is not null)
        {
            if (target.Status == NotificationOutboxStatus.Pending || target.Status == NotificationOutboxStatus.Sending)
            {
                if (target.NextAttemptTs > now) target.NextAttemptTs = now;
                pendingId = target.Id;
            }
        }
        else
        {
            created = new NotificationOutbox
            {
                DedupKey = key, DeliveryKey = key, AlarmEventId = alarm.Id, RouteId = newRouteId, ChannelId = newChannelId, Action = item.Action,
                MaxAttempts = Math.Max(_settings.NotificationMaxAttempts, 1), NextAttemptTs = now, CreatedTs = now
            };
            runtime.NotificationOutbox.Add(created);
        }
        runtime.AlarmNotificationLogs.Add(new AlarmNotificationLog { AlarmEventId = alarm.Id, RouteId = item.RouteId, ChannelId = item.ChannelId, Action = item.Action, Ts = finalNow, Success = false, Error = detail });
        runtime.AlarmActivities.Add(new AlarmActivity
        {
            AlarmEventId = alarm.Id, Ts = finalNow, Action = "notify",
            Note = $"通知「{route.Name}」经 {channel?.Name ?? $"#{item.ChannelId}"}：{detail}"
        });
        await runtime.SaveChangesAsync(ct);
        return created?.Id ?? pendingId;
    }

    private async Task<bool> ShiftStillActiveAsync(ConfigDbContext config, NotificationRoute route, CancellationToken ct)
    {
        if (route.ShiftId is not int shiftId) return true;
        var shift = await config.DutyShifts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == shiftId, ct);
        if (shift is null) return false;
        return ShiftActive(shift, AlarmNotificationComposer.ToShiftTime(_clock(), _settings.ShiftTimeZone));
    }

    // 当前在班、与失败路由同区域/同升降级类型、满足等级与触发条件的启用路由；优先沿用同一渠道。
    private async Task<NotificationRoute?> FindOnDutyRouteAsync(ConfigDbContext config, NotificationRoute current, AlarmEvent alarm, string action, CancellationToken ct)
    {
        var local = AlarmNotificationComposer.ToShiftTime(_clock(), _settings.ShiftTimeZone);
        var shifts = await config.DutyShifts.AsNoTracking().ToDictionaryAsync(x => x.Id, ct);
        var channelIds = (await config.NotificationChannels.AsNoTracking().Where(x => x.Enabled).Select(x => x.Id).ToListAsync(ct)).ToHashSet();
        var routes = await config.NotificationRoutes.AsNoTracking()
            .Where(x => x.Enabled && x.Id != current.Id && x.AreaId == current.AreaId && (x.EscalateAfterMinutes != null) == (current.EscalateAfterMinutes != null))
            .OrderBy(x => x.Id).ToListAsync(ct);
        return routes
            .Where(r => r.ShiftId is int sid && shifts.TryGetValue(sid, out var shift) && ShiftActive(shift, local))
            .Where(r => r.MinLevel <= alarm.Level && channelIds.Contains(r.ChannelId))
            .Where(r => !alarm.Simulated || r.IncludeSimulated)
            .Where(r => action == "escalate" ? r.EscalateAfterMinutes is not null
                : action == "recover" ? r.EscalateAfterMinutes is null && r.OnRecover
                : r.EscalateAfterMinutes is null && r.OnRaise)
            .OrderBy(r => r.ChannelId == current.ChannelId ? 0 : 1).ThenBy(r => r.Id)
            .FirstOrDefault();
    }

    private static bool SameRecipients(string? left, string? right)
    {
        var a = SplitRecipients(left).Select(x => x.ToLowerInvariant()).OrderBy(x => x, StringComparer.Ordinal);
        var b = SplitRecipients(right).Select(x => x.ToLowerInvariant()).OrderBy(x => x, StringComparer.Ordinal);
        return a.SequenceEqual(b);
    }

    public async Task SendTestAsync(NotificationChannel channel, IReadOnlyList<string> recipients, CancellationToken ct)
    {
        if (!_senders.TryGetValue(channel.Type, out var sender)) throw new InvalidOperationException("不支持的通道类型");
        var alarm = new AlarmEvent { Id = 0, Level = AlarmLevel.Info, Message = $"SCADA 通知通道测试：{channel.Name}", StartTs = _clock().ToUnixTimeMilliseconds() };
        await sender.SendAsync(NotificationChannelSettings.Parse(channel.SettingsJson), Secret(channel), recipients,
            AlarmNotificationComposer.Compose(alarm, "test", "通道测试", [], AlarmNotificationComposer.AlarmContext.Empty, _settings.ShiftTimeZone), ct);
    }

    private async Task<List<(NotificationRoute Route, NotificationChannel Channel)>> MatchingRoutesAsync(ConfigDbContext db, AlarmEvent alarm, bool escalation, CancellationToken ct)
    {
        var routes = await db.NotificationRoutes.AsNoTracking().Where(x => x.Enabled && (x.EscalateAfterMinutes != null) == escalation).ToListAsync(ct);
        if (routes.Count == 0) return [];
        var channels = await db.NotificationChannels.AsNoTracking().Where(x => x.Enabled).ToDictionaryAsync(x => x.Id, ct);
        var shifts = await db.DutyShifts.AsNoTracking().ToDictionaryAsync(x => x.Id, ct);
        var areas = await AreasOfAsync(alarm, ct);
        var local = AlarmNotificationComposer.ToShiftTime(_clock(), _settings.ShiftTimeZone);
        return routes
            .Where(r => alarm.Level >= r.MinLevel)
            .Where(r => r.AreaId is not int area || areas.Contains(area))
            .Where(r => r.ShiftId is not int s || (shifts.TryGetValue(s, out var shift) && ShiftActive(shift, local)))
            .Where(r => !alarm.Simulated || r.IncludeSimulated)
            .Where(r => channels.ContainsKey(r.ChannelId))
            .Select(r => (r, channels[r.ChannelId]))
            .ToList();
    }

    // 报警所属区域：测点按授权模型推导（计算测点可能跨多个区域），设备按设备区域；网关级报警不属于任何区域，只走全区域路由。
    public async Task<IReadOnlyList<int>> AreasOfAsync(AlarmEvent alarm, CancellationToken ct)
    {
        var model = await _access.GetAsync(ct);
        if (alarm.TagId is int tag) return model.AreasOfTag(tag);
        if (alarm.DeviceId is int device) return model.DeviceAreas.TryGetValue(device, out var area) ? [area] : [Area.DefaultId];
        return [];
    }

    // 返回错误信息，并标明失败是否属于“结果未知”（请求可能已被服务商接收，如来电应答超时/连接中断）。
    private async Task<(string? Error, bool Ambiguous)> SendAsync(ConfigDbContext db, AlarmEvent alarm, NotificationRoute route, NotificationChannel channel, string action, string deliveryKey, CancellationToken ct)
    {
        try
        {
            if (!_senders.TryGetValue(channel.Type, out var sender)) throw new InvalidOperationException("不支持的通道类型");
            var areaNames = await db.Areas.AsNoTracking().Select(a => new { a.Id, a.Name }).ToListAsync(ct);
            var ids = await AreasOfAsync(alarm, ct);
            var names = areaNames.Where(a => ids.Contains(a.Id)).Select(a => a.Name).ToList();
            var settings = NotificationChannelSettings.Parse(channel.SettingsJson);
            // 强制超时：即使通道实现未遵守超时，也在抢占期限前中止。
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(settings.EffectiveTimeoutMs(channel.Type) + 1000);
            var message = AlarmNotificationComposer.Compose(alarm, action, route.Name, names,
                await AlarmNotificationComposer.ContextAsync(db, alarm, ct), _settings.ShiftTimeZone, deliveryKey: deliveryKey);
            try { await sender.SendAsync(settings, Secret(channel), SplitRecipients(route.Recipients), message, timeout.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new TimeoutException($"发送超时（{settings.EffectiveTimeoutMs(channel.Type)} ms）"); }
            Interlocked.Increment(ref _sent);
            return (null, false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            var error = ex.Message.Length > 480 ? ex.Message[..480] : ex.Message;
            _lastError = error;
            Interlocked.Increment(ref _failed);
            _logger.LogWarning("报警通知 {Route} 经通道 {Channel} 发送失败：{Error}", route.Name, channel.Name, error);
            // 明确拒绝（HTTP 非 2xx / 输入校验）可确定未被受理；超时、连接中断等无法确认，保守视为结果未知。
            var ambiguous = (ex is TimeoutException or HttpRequestException or IOException or System.Net.Sockets.SocketException)
                && ex is not NotificationRejectedException;
            return (error, ambiguous);
        }
    }

    private string? Secret(NotificationChannel channel)
    {
        if (string.IsNullOrEmpty(channel.SecretProtected)) return null;
        try { return _secrets.Unprotect(channel.SecretProtected); }
        catch (Exception) { throw new InvalidOperationException("通道凭据无法解密，请重新填写"); }
    }

    public static bool ShiftActive(DutyShift shift, DateTimeOffset local)
    {
        if (!shift.Enabled) return false;
        var minute = local.Hour * 60 + local.Minute;
        bool Day(DayOfWeek d) => (shift.Days & (1 << (int)d)) != 0;
        var today = local.DayOfWeek;
        var yesterday = (DayOfWeek)(((int)today + 6) % 7);
        if (shift.StartMinute == shift.EndMinute) return Day(today);
        if (shift.StartMinute < shift.EndMinute) return Day(today) && minute >= shift.StartMinute && minute < shift.EndMinute;
        return (Day(today) && minute >= shift.StartMinute) || (Day(yesterday) && minute < shift.EndMinute);
    }

    public static IReadOnlyList<string> SplitRecipients(string? text) =>
        (text ?? "").Split([',', ';', '\n', '\r', '，', '；', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToList();

    private static AlarmEvent Clone(AlarmEvent a) => new()
    {
        Id = a.Id, TagId = a.TagId, DeviceId = a.DeviceId, GatewayId = a.GatewayId, EndReason = a.EndReason, RuleId = a.RuleId, Level = a.Level,
        Value = a.Value, StartTs = a.StartTs, EndTs = a.EndTs, AckUser = a.AckUser, AckTs = a.AckTs, Message = a.Message,
        Shelved = a.Shelved, Suppressed = a.Suppressed, SuppressReason = a.SuppressReason, Chattering = a.Chattering,
        Simulated = a.Simulated
    };
}
