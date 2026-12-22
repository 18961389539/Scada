using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Data;
using Scada.Data.Auditing;
using Scada.Engine.Alarms;
using Scada.Engine.Control;
using Scada.Engine.Notifications;
using Scada.Server.Services;

namespace Scada.Server.Health;

// 报警：活动报警、未确认报警、洪水区域、报警引擎监控缺口。
public sealed class AlarmsHealthProbe(AlarmService alarms, AlarmFloodGuard floodGuard, AlarmEngine? engine) : ISystemHealthProbe
{
    private const string Detail = "/alarms";

    public string Module => "alarms";

    public async Task<SystemHealthModule> CollectAsync(SystemHealthProbeContext context, CancellationToken cancellationToken)
    {
        var counts = await alarms.CountStatesAsync(new AlarmQueryFilter(), cancellationToken);
        var floodAreas = floodGuard.Snapshot(context.NowMs).Count(x => x.InFlood);
        var active = counts.Unack + counts.Acked + counts.Shelved + counts.Suppressed;
        var unacknowledged = counts.Unack + counts.RtnUnack;
        var diagnostics = engine?.Diagnostics();
        var hasGap = diagnostics is not null && (diagnostics.OpenGap || diagnostics.SubscriptionDroppedCurrent > 0);

        var metrics = new List<SystemHealthMetric>
        {
            HealthProbe.Metric("activeAlarms", SystemHealthMetricKinds.Number, active),
            HealthProbe.Metric("unacknowledgedAlarms", SystemHealthMetricKinds.Number, unacknowledged,
                level: unacknowledged > 0 ? SystemHealthSeverities.Warning : null),
            HealthProbe.Metric("floodAreas", SystemHealthMetricKinds.Number, floodAreas,
                level: floodAreas > 0 ? SystemHealthSeverities.Warning : null),
            HealthProbe.Metric("chatteringAlarms", SystemHealthMetricKinds.Number, counts.Chattering),
            HealthProbe.Metric("simulatedUnacknowledged", SystemHealthMetricKinds.Number, counts.SimulatedUnack + counts.SimulatedRtnUnack)
        };
        var issues = new List<SystemHealthIssue>();
        if (floodAreas > 0)
        {
            issues.Add(HealthProbe.Issue("alarms_flood", Module, SystemHealthSeverities.Warning,
                SystemHealthIssueTexts.AlarmsFloodTitle, SystemHealthIssueTexts.AlarmsFloodCause,
                SystemHealthIssueTexts.AlarmsFloodImpact, SystemHealthIssueTexts.AlarmsFloodSuggestion,
                Detail, context.NowMs));
        }
        if (unacknowledged > 0)
        {
            issues.Add(HealthProbe.Issue("alarms_unacknowledged", Module, SystemHealthSeverities.Warning,
                SystemHealthIssueTexts.AlarmsUnackTitle, SystemHealthIssueTexts.AlarmsUnackCause,
                SystemHealthIssueTexts.AlarmsUnackImpact, SystemHealthIssueTexts.AlarmsUnackSuggestion,
                Detail, context.NowMs));
        }
        if (hasGap)
        {
            var diagnostic = context.IncludeSensitive && diagnostics is not null
                ? $"OpenGap={diagnostics.OpenGap}; SubscriptionDropped={diagnostics.SubscriptionDropped}; SubscriptionDroppedCurrent={diagnostics.SubscriptionDroppedCurrent}; OpenGapLostEdges={diagnostics.OpenGapLostEdges}"
                : null;
            issues.Add(HealthProbe.Issue("alarms_engine_gap", Module, SystemHealthSeverities.Warning,
                SystemHealthIssueTexts.AlarmsGapTitle, SystemHealthIssueTexts.AlarmsGapCause,
                SystemHealthIssueTexts.AlarmsGapImpact, SystemHealthIssueTexts.AlarmsGapSuggestion,
                Detail, context.NowMs, diagnostic));
        }
        return HealthProbe.Result(Module, Detail, metrics, issues);
    }
}

// 通知：待发送、失败、重试中、隔离待人工核对。
public sealed class NotificationsHealthProbe(
    AlarmNotificationDispatcher dispatcher,
    IDbContextFactory<RuntimeDbContext> runtimeFactory) : ISystemHealthProbe
{
    public string Module => "notifications";

    public async Task<SystemHealthModule> CollectAsync(SystemHealthProbeContext context, CancellationToken cancellationToken)
    {
        var detail = context.DetailPath("/config/notifications?tab=failed", "/alarms");
        var now = context.NowMs;
        await using var db = await runtimeFactory.CreateDbContextAsync(cancellationToken);
        var outbox = db.NotificationOutbox.AsNoTracking();
        var pending = await outbox.CountAsync(x => x.Status == NotificationOutboxStatus.Pending || x.Status == NotificationOutboxStatus.Sending, cancellationToken);
        var failed = await outbox.CountAsync(x => x.Status == NotificationOutboxStatus.Failed && x.AcknowledgedTs == null, cancellationToken);
        var retrying = await outbox.CountAsync(x => x.Status == NotificationOutboxStatus.Pending && x.Attempts > 0, cancellationToken);
        var quarantined = await outbox.CountAsync(x =>
            (x.OutcomeUnknown || x.MayDuplicate)
            && x.Status != NotificationOutboxStatus.Sent && x.Status != NotificationOutboxStatus.Reassigned
            && (x.Status != NotificationOutboxStatus.Failed || x.AcknowledgedTs == null), cancellationToken);
        var oldestPendingTs = await outbox
            .Where(x => x.Status == NotificationOutboxStatus.Pending || x.Status == NotificationOutboxStatus.Sending)
            .Select(x => (long?)x.CreatedTs).MinAsync(cancellationToken);
        var oldestPendingAge = oldestPendingTs is long ts ? Math.Max(0, (now - ts) / 1000d) : (double?)null;

        var metrics = new List<SystemHealthMetric>
        {
            HealthProbe.Metric("pending", SystemHealthMetricKinds.Number, pending),
            HealthProbe.Metric("failed", SystemHealthMetricKinds.Number, failed, level: failed > 0 ? SystemHealthSeverities.Warning : null),
            HealthProbe.Metric("retrying", SystemHealthMetricKinds.Number, retrying),
            HealthProbe.Metric("quarantined", SystemHealthMetricKinds.Number, quarantined, level: quarantined > 0 ? SystemHealthSeverities.Warning : null),
            HealthProbe.Metric("oldestPendingAgeSeconds", SystemHealthMetricKinds.Seconds, oldestPendingAge),
            HealthProbe.Metric("finalFailed24h", SystemHealthMetricKinds.Number, dispatcher.FinalFailed)
        };
        var issues = new List<SystemHealthIssue>();
        if (failed > 0 || dispatcher.FinalFailed > 0)
        {
            var diagnostic = context.IncludeSensitive
                ? $"dbFailed={failed}; finalFailed24h={dispatcher.FinalFailed}; dropped={dispatcher.Dropped}; spilled={dispatcher.Spilled}; lastError={dispatcher.LastError}"
                : null;
            issues.Add(HealthProbe.Issue("notifications_failed", Module, SystemHealthSeverities.Warning,
                SystemHealthIssueTexts.NotificationsFailedTitle, SystemHealthIssueTexts.NotificationsFailedCause,
                SystemHealthIssueTexts.NotificationsFailedImpact, SystemHealthIssueTexts.NotificationsFailedSuggestion,
                detail, now, diagnostic));
        }
        if (pending > 0 && oldestPendingAge > 300)
        {
            issues.Add(HealthProbe.Issue("notifications_pending", Module, SystemHealthSeverities.Warning,
                SystemHealthIssueTexts.NotificationsPendingTitle, SystemHealthIssueTexts.NotificationsPendingCause,
                SystemHealthIssueTexts.NotificationsPendingImpact, SystemHealthIssueTexts.NotificationsPendingSuggestion,
                detail, now));
        }
        if (quarantined > 0)
        {
            issues.Add(HealthProbe.Issue("notifications_quarantined", Module, SystemHealthSeverities.Warning,
                SystemHealthIssueTexts.NotificationsQuarantinedTitle, SystemHealthIssueTexts.NotificationsQuarantinedCause,
                SystemHealthIssueTexts.NotificationsQuarantinedImpact, SystemHealthIssueTexts.NotificationsQuarantinedSuggestion,
                detail, now));
        }
        return HealthProbe.Result(Module, detail, metrics, issues);
    }
}

// 控制：未完成命令、未知结果、待复核请求、点动租约。
public sealed class ControlHealthProbe(IDbContextFactory<RuntimeDbContext> runtimeFactory) : ISystemHealthProbe
{
    private const string Detail = "/control";

    public string Module => "control";

    public async Task<SystemHealthModule> CollectAsync(SystemHealthProbeContext context, CancellationToken cancellationToken)
    {
        var now = context.NowMs;
        await using var db = await runtimeFactory.CreateDbContextAsync(cancellationToken);
        var localUnfinished = await db.LocalControlCommands.CountAsync(
            x => (x.State == "Running" || x.State == "Pending") && (x.ResultJson == null || x.ResultJson == ""), cancellationToken);
        var gatewayUnfinished = await db.GatewayCommands.CountAsync(x => x.ResultJson == null, cancellationToken);
        var pendingApprovals = await db.ControlRequests.CountAsync(
            x => x.Status == ControlRequestStatus.Pending || x.Status == ControlRequestStatus.Executing, cancellationToken);
        var localUnknown = await db.LocalControlCommands.CountAsync(x => x.State == "Unknown", cancellationToken);
        var gatewayUnknown = await db.GatewayCommands.CountAsync(x => x.State == "Unknown", cancellationToken);
        var leaseCount = await db.MomentaryLeases.CountAsync(cancellationToken);
        var leaseOverdue = await db.MomentaryLeases.CountAsync(x => x.ExpiresTs < now, cancellationToken);
        var oldestLocal = await db.LocalControlCommands
            .Where(x => (x.State == "Running" || x.State == "Pending") && (x.ResultJson == null || x.ResultJson == ""))
            .Select(x => (long?)x.CreatedTs).MinAsync(cancellationToken);
        var oldestGateway = await db.GatewayCommands
            .Where(x => x.ResultJson == null)
            .Select(x => (long?)x.CreatedTs).MinAsync(cancellationToken);

        var unfinished = localUnfinished + gatewayUnfinished;
        var unknown = localUnknown + gatewayUnknown;
        var oldestTs = new[] { oldestLocal, oldestGateway }.Where(x => x.HasValue).Select(x => x!.Value).DefaultIfEmpty(0).Min();
        double? oldestAgeSec = unfinished > 0 && oldestTs > 0 ? Math.Max(0, (now - oldestTs) / 1000d) : null;

        var metrics = new List<SystemHealthMetric>
        {
            HealthProbe.Metric("unfinishedCommands", SystemHealthMetricKinds.Number, unfinished,
                level: oldestAgeSec > 60 ? SystemHealthSeverities.Warning : null),
            HealthProbe.Metric("unknownResults", SystemHealthMetricKinds.Number, unknown, level: unknown > 0 ? SystemHealthSeverities.Warning : null),
            HealthProbe.Metric("momentaryLeases", SystemHealthMetricKinds.Number, leaseCount),
            HealthProbe.Metric("overdueLeases", SystemHealthMetricKinds.Number, leaseOverdue, level: leaseOverdue > 0 ? SystemHealthSeverities.Warning : null),
            HealthProbe.Metric("pendingApprovals", SystemHealthMetricKinds.Number, pendingApprovals),
            HealthProbe.Metric("oldestUnfinishedAgeSeconds", SystemHealthMetricKinds.Seconds, oldestAgeSec)
        };
        var issues = new List<SystemHealthIssue>();
        if (unknown > 0)
        {
            issues.Add(HealthProbe.Issue("control_unknown", Module, SystemHealthSeverities.Warning,
                SystemHealthIssueTexts.ControlUnknownTitle, SystemHealthIssueTexts.ControlUnknownCause,
                SystemHealthIssueTexts.ControlUnknownImpact, SystemHealthIssueTexts.ControlUnknownSuggestion,
                Detail, now, context.IncludeSensitive ? $"localUnknown={localUnknown}; gatewayUnknown={gatewayUnknown}" : null));
        }
        if (unfinished > 0 && oldestAgeSec > 60)
        {
            issues.Add(HealthProbe.Issue("control_unfinished", Module, SystemHealthSeverities.Warning,
                SystemHealthIssueTexts.ControlUnfinishedTitle, SystemHealthIssueTexts.ControlUnfinishedCause,
                SystemHealthIssueTexts.ControlUnfinishedImpact, SystemHealthIssueTexts.ControlUnfinishedSuggestion,
                Detail, now, context.IncludeSensitive ? $"localUnfinished={localUnfinished}; gatewayUnfinished={gatewayUnfinished}; pendingApprovals={pendingApprovals}" : null));
        }
        if (leaseOverdue > 0)
        {
            issues.Add(HealthProbe.Issue("control_lease_overdue", Module, SystemHealthSeverities.Warning,
                SystemHealthIssueTexts.ControlLeaseOverdueTitle, SystemHealthIssueTexts.ControlLeaseOverdueCause,
                SystemHealthIssueTexts.ControlLeaseOverdueImpact, SystemHealthIssueTexts.ControlLeaseOverdueSuggestion,
                Detail, now));
        }
        return HealthProbe.Result(Module, Detail, metrics, issues);
    }
}

// 审计：配置审计未投递记录、损坏/隔离记录、连续投递失败；控制审计持久化补偿队列积压。
public sealed class AuditHealthProbe(AuditOutboxHealthState state, ControlAuditService? controlAudit = null) : ISystemHealthProbe
{
    public string Module => "audit";

    public async Task<SystemHealthModule> CollectAsync(SystemHealthProbeContext context, CancellationToken cancellationToken)
    {
        var detail = context.DetailPath("/system?tab=logs", "/overview");
        var snapshot = state.Snapshot();
        var now = context.NowMs;
        var oldestPendingAge = snapshot.OldestPendingTs > 0 ? Math.Max(0, (now - snapshot.OldestPendingTs) / 1000d) : (double?)null;

        var metrics = new List<SystemHealthMetric>
        {
            HealthProbe.Metric("undeliveredRecords", SystemHealthMetricKinds.Number, snapshot.PendingCount,
                level: snapshot.PendingCount > 0 ? SystemHealthSeverities.Warning : null),
            HealthProbe.Metric("corruptRecords", SystemHealthMetricKinds.Number, snapshot.DeadLetterCount,
                level: snapshot.DeadLetterCount > 0 ? SystemHealthSeverities.Warning : null),
            HealthProbe.Metric("consecutiveFailures", SystemHealthMetricKinds.Number, snapshot.ConsecutiveFailures,
                level: snapshot.ConsecutiveFailures > 0 ? SystemHealthSeverities.Warning : null),
            HealthProbe.Metric("oldestPendingAgeSeconds", SystemHealthMetricKinds.Seconds, oldestPendingAge),
            HealthProbe.Metric("lastSuccessAt", SystemHealthMetricKinds.Timestamp, snapshot.LastSuccessTs > 0 ? snapshot.LastSuccessTs : null)
        };
        if (controlAudit is not null)
        {
            var backlog = await controlAudit.GetBacklogAsync(cancellationToken);
            var controlOldestAge = backlog.OldestPendingTs > 0 ? Math.Max(0, (now - backlog.OldestPendingTs) / 1000d) : (double?)null;
            metrics.Add(HealthProbe.Metric("controlAuditPendingRecords", SystemHealthMetricKinds.Number, backlog.PendingCount,
                level: backlog.PendingCount > 0 ? SystemHealthSeverities.Warning : null));
            metrics.Add(HealthProbe.Metric("controlAuditOldestPendingAt", SystemHealthMetricKinds.Timestamp,
                backlog.OldestPendingTs > 0 ? backlog.OldestPendingTs : null));
            metrics.Add(HealthProbe.Metric("controlAuditOldestPendingAgeSeconds", SystemHealthMetricKinds.Seconds, controlOldestAge));
            metrics.Add(HealthProbe.Metric("controlAuditCorruptRecords", SystemHealthMetricKinds.Number, backlog.CorruptCount,
                level: backlog.CorruptCount > 0 ? SystemHealthSeverities.Warning : null));
        }
        var issues = new List<SystemHealthIssue>();
        if (snapshot.ConsecutiveFailures > 0)
        {
            var severity = snapshot.ConsecutiveFailures >= 3 ? SystemHealthSeverities.Error : SystemHealthSeverities.Warning;
            issues.Add(HealthProbe.Issue("audit_delivery_failed", Module, severity,
                SystemHealthIssueTexts.AuditFailedTitle, SystemHealthIssueTexts.AuditFailedCause,
                SystemHealthIssueTexts.AuditFailedImpact, SystemHealthIssueTexts.AuditFailedSuggestion,
                detail, now, context.IncludeSensitive ? snapshot.LastError : null));
        }
        if (snapshot.PendingCount > 0 && oldestPendingAge > 60)
        {
            issues.Add(HealthProbe.Issue("audit_pending", Module, SystemHealthSeverities.Warning,
                SystemHealthIssueTexts.AuditPendingTitle, SystemHealthIssueTexts.AuditPendingCause,
                SystemHealthIssueTexts.AuditPendingImpact, SystemHealthIssueTexts.AuditPendingSuggestion,
                detail, now));
        }
        if (snapshot.DeadLetterCount > 0)
        {
            issues.Add(HealthProbe.Issue("audit_dead_letters", Module, SystemHealthSeverities.Warning,
                SystemHealthIssueTexts.AuditDeadLettersTitle, SystemHealthIssueTexts.AuditDeadLettersCause,
                SystemHealthIssueTexts.AuditDeadLettersImpact, SystemHealthIssueTexts.AuditDeadLettersSuggestion,
                detail, now));
        }
        return HealthProbe.Result(Module, detail, metrics, issues);
    }
}

// 网关：在线状态、配置版本一致性、缓存积压与死信。
public sealed class GatewayHealthProbe(GatewayCenterService gateways) : ISystemHealthProbe
{
    public string Module => "gateway";

    public async Task<SystemHealthModule> CollectAsync(SystemHealthProbeContext context, CancellationToken cancellationToken)
    {
        var detail = context.DetailPath("/config/gateways", "/overview");
        var now = context.NowMs;
        var all = await gateways.ListAsync(cancellationToken);
        var enabled = all.Where(x => x.Enabled).ToList();
        var connected = enabled.Count(x => x.Connected);
        var offline = enabled.Where(x => !x.Connected).ToList();
        var configMismatch = enabled.Where(x => !x.ConfigurationConfirmed || !string.Equals(x.AppliedRevision, x.CurrentRevision, StringComparison.Ordinal)).ToList();

        var pendingBatches = enabled.Sum(x => x.PendingBatches);
        var pendingBytes = enabled.Sum(x => x.PendingBytes);
        var deadLetters = enabled.Sum(x => x.DeadLetterBatches);
        var oldestPending = enabled.Where(x => x.OldestPendingTs.HasValue).Select(x => x.OldestPendingTs!.Value).DefaultIfEmpty(0).Min();
        double? oldestPendingAge = oldestPending > 0 ? Math.Max(0, (now - oldestPending) / 1000d) : null;
        var storageFull = enabled.Any(x => x.Storage?.Level == GatewayCapacityLevels.Full);
        var storageWarning = enabled.Any(x => x.Storage?.Level == GatewayCapacityLevels.Warning);

        var metrics = new List<SystemHealthMetric>
        {
            HealthProbe.Metric("onlineGateways", SystemHealthMetricKinds.Ratio, connected, enabled.Count,
                level: enabled.Count > 0 && connected < enabled.Count ? SystemHealthSeverities.Warning : null),
            HealthProbe.Metric("configMismatches", SystemHealthMetricKinds.Number, configMismatch.Count,
                level: configMismatch.Count > 0 ? SystemHealthSeverities.Warning : null),
            HealthProbe.Metric("pendingBatches", SystemHealthMetricKinds.Number, pendingBatches),
            HealthProbe.Metric("pendingBytes", SystemHealthMetricKinds.Bytes, pendingBytes),
            HealthProbe.Metric("oldestPendingAgeSeconds", SystemHealthMetricKinds.Seconds, oldestPendingAge),
            HealthProbe.Metric("deadLetterBatches", SystemHealthMetricKinds.Number, deadLetters,
                level: deadLetters > 0 ? SystemHealthSeverities.Warning : null),
            HealthProbe.Metric("totalGateways", SystemHealthMetricKinds.Number, all.Count)
        };
        var issues = new List<SystemHealthIssue>();
        if (offline.Count > 0)
        {
            var severity = connected == 0 ? SystemHealthSeverities.Error : SystemHealthSeverities.Warning;
            var diagnostic = context.IncludeSensitive
                ? string.Join("; ", offline.Take(8).Select(x => $"{x.Name}: {(string.IsNullOrWhiteSpace(x.ReportedError) ? x.Error ?? "offline" : x.ReportedError)}"))
                : null;
            issues.Add(HealthProbe.Issue("gateway_offline", Module, severity,
                SystemHealthIssueTexts.GatewayOfflineTitle, SystemHealthIssueTexts.GatewayOfflineCause,
                SystemHealthIssueTexts.GatewayOfflineImpact, SystemHealthIssueTexts.GatewayOfflineSuggestion,
                detail, now, diagnostic));
        }
        if (configMismatch.Count > 0)
        {
            var diagnostic = context.IncludeSensitive
                ? string.Join("; ", configMismatch.Take(8).Select(x => $"{x.Name}: applied={x.AppliedRevision ?? "-"} current={x.CurrentRevision} confirmed={x.ConfigurationConfirmed}"))
                : null;
            issues.Add(HealthProbe.Issue("gateway_config_unconfirmed", Module, SystemHealthSeverities.Warning,
                SystemHealthIssueTexts.GatewayConfigTitle, SystemHealthIssueTexts.GatewayConfigCause,
                SystemHealthIssueTexts.GatewayConfigImpact, SystemHealthIssueTexts.GatewayConfigSuggestion,
                detail, now, diagnostic));
        }
        var backlogOld = oldestPendingAge > 60;
        if (storageFull || storageWarning || backlogOld)
        {
            var severity = storageFull ? SystemHealthSeverities.Error : SystemHealthSeverities.Warning;
            var diagnostic = context.IncludeSensitive
                ? string.Join("; ", enabled.Where(x => x.Storage?.Level is GatewayCapacityLevels.Full or GatewayCapacityLevels.Warning)
                    .Select(x => $"{x.Name}: storage={x.Storage!.Level}; pendingBatches={x.PendingBatches}; pendingBytes={x.PendingBytes}; reasons={string.Join(",", x.Storage.Reasons)}"))
                : null;
            issues.Add(HealthProbe.Issue("gateway_backlog", Module, severity,
                SystemHealthIssueTexts.GatewayBacklogTitle, SystemHealthIssueTexts.GatewayBacklogCause,
                SystemHealthIssueTexts.GatewayBacklogImpact, SystemHealthIssueTexts.GatewayBacklogSuggestion,
                detail, now, diagnostic));
        }
        if (deadLetters > 0)
        {
            issues.Add(HealthProbe.Issue("gateway_dead_letters", Module, SystemHealthSeverities.Warning,
                SystemHealthIssueTexts.GatewayDeadLettersTitle, SystemHealthIssueTexts.GatewayDeadLettersCause,
                SystemHealthIssueTexts.GatewayDeadLettersImpact, SystemHealthIssueTexts.GatewayDeadLettersSuggestion,
                detail, now, context.IncludeSensitive ? $"deadLetterBatches={deadLetters}" : null));
        }
        return HealthProbe.Result(Module, detail, metrics, issues);
    }
}