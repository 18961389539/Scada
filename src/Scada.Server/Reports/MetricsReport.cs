using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Scada.Collector.Observability;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Observability;
using Scada.Core.Options;
using Scada.Data;
using Scada.Data.Auditing;
using Scada.Engine.Aggregation;
using Scada.Engine.ActionTiming;
using Scada.Engine.Alarms;
using Scada.Engine.Health;
using Scada.Engine.History;
using Scada.Engine.Maintenance;
using Scada.Server.Ha;
using Scada.Server.Health;
using Scada.Server.Infrastructure.Query;
using Scada.Server.Services;

namespace Scada.Server.Reports;

/// <summary>
/// Prometheus 文本格式指标的渲染器。
///
/// 从 <c>MetricsEndpoints</c> 拆出来的原因：原来是一个 <c>static RenderAsync(IServiceProvider, ...)</c>，
/// 里面用 <c>GetRequiredService&lt;T&gt;()</c> 反查了 9 个服务。那种写法有三个代价：
/// 依赖关系编译期不可见、单测必须搭一整棵 DI 树、抓到 NullReference 才知道漏注册。
/// 改成构造函数注入后，<see cref="MetricsEndpoints"/> 只负责鉴权与内容类型，渲染逻辑可以独立构造与验证。
///
/// 注意：抓取频率高（Prometheus 默认 15s），<see cref="RenderAsync"/> 必须保持只读；
/// 唯一的 IO 是一次聚合查询与几个文件大小读取。
/// </summary>
public sealed class MetricsReport(
    HaCoordinator ha,
    ICollectorControl collector,
    HistorySpool spool,
    IRealtimeBus bus,
    SystemWatch watch,
    BackupScheduler scheduler,
    BackupService backups,
    IEnumerable<IHealthContributor> contributors,
    // 可选依赖：未注册时指标里就少这几组，而不是让 /metrics 直接 500。
    HistoryQueryService? queries = null,
    LivenessRegistry? liveness = null,
    MigrationTelemetry? migrations = null,
    AlarmEngine? alarms = null,
    AuditOutboxHealthState? auditOutbox = null,
    HistoryWriterService? historyWriter = null,
    ActionTimingService? actionTiming = null,
    IDbContextFactory<ConfigDbContext>? configDb = null,
    QueryGovernanceMonitor? queryGovernance = null,
    AccessModelProvider? accessModels = null,
    IRealtimeCache? cache = null,
    HistoryLossLog? lossLog = null,
    AggregationService? aggregation = null,
    AlarmFloodGuard? floodGuard = null,
    SessionRegistry? sessions = null,
    CertificateExpiryHealth? certificates = null,
    GatewayReleaseStore? releaseStore = null)
{
    private readonly object _rateLock = new();
    private long _lastRateTick;
    private TimeSpan _lastCpuTime;
    private long _lastStoredSamples = -1;
    private long _lastSignalRIn = -1;
    private long _lastSignalROut = -1;

    public async Task<string> RenderAsync(ScadaSettings settings, IDbContextFactory<RuntimeDbContext> runtime, CancellationToken ct)
    {
        var w = new Writer();
        var now = ScadaTime.NowMs();
        var proc = System.Diagnostics.Process.GetCurrentProcess();
        var uptimeSeconds = Math.Max(0, (DateTime.UtcNow - proc.StartTime.ToUniversalTime()).TotalSeconds);
        w.Gauge("scada_up", "服务存活", 1);
        w.Gauge("scada_uptime_seconds", "进程运行秒数", uptimeSeconds);
        w.Gauge("scada_process_working_set_bytes", "进程工作集", proc.WorkingSet64);
        w.Gauge("scada_process_private_memory_bytes", "进程私有内存", proc.PrivateMemorySize64);
        w.Gauge("scada_process_managed_memory_bytes", "托管堆已提交内存", GC.GetTotalMemory(false));
        w.Gauge("scada_process_gc_heap_bytes", "GC 堆估算大小", GC.GetGCMemoryInfo().HeapSizeBytes);
        // 正式长稳必需指标：GC 次数/暂停、线程池、CPU 利用率与线程数。
        w.Counter("scada_process_gc_gen0_total", "Gen0 GC 次数", GC.CollectionCount(0));
        w.Counter("scada_process_gc_gen1_total", "Gen1 GC 次数", GC.CollectionCount(1));
        w.Counter("scada_process_gc_gen2_total", "Gen2 GC 次数", GC.CollectionCount(2));
        w.Counter("scada_process_gc_pause_seconds_total", "GC 累计暂停秒数", GC.GetTotalPauseDuration().TotalSeconds);
        w.Gauge("scada_process_thread_count", "进程线程数", proc.Threads.Count);
        w.Counter("scada_process_cpu_seconds_total", "进程累计 CPU 秒数", proc.TotalProcessorTime.TotalSeconds);
        w.Gauge("scada_threadpool_threads", "线程池线程数", ThreadPool.ThreadCount);
        w.Gauge("scada_threadpool_queue_length", "线程池待处理工作项数", ThreadPool.PendingWorkItemCount);
        w.Counter("scada_threadpool_completed_total", "线程池累计完成工作项", ThreadPool.CompletedWorkItemCount);
        double cpuRatio;
        lock (_rateLock)
        {
            var elapsed = _lastRateTick > 0 ? (now - _lastRateTick) / 1000.0 : 0;
            cpuRatio = elapsed > 0 ? Math.Clamp((proc.TotalProcessorTime - _lastCpuTime).TotalSeconds / (elapsed * Environment.ProcessorCount), 0, 1)
                : uptimeSeconds > 0 ? Math.Clamp(proc.TotalProcessorTime.TotalSeconds / (uptimeSeconds * Environment.ProcessorCount), 0, 1) : 0;
            _lastRateTick = now;
            _lastCpuTime = proc.TotalProcessorTime;
        }
        w.Gauge("scada_process_cpu_usage_ratio", "进程 CPU 利用率（0～1，按采样间隔与逻辑核数归一）", cpuRatio);

        var status = ha.Status();
        w.Gauge("scada_ha_enabled", "是否启用主备", ha.Enabled ? 1 : 0);
        w.Gauge("scada_ha_primary", "本节点是否为主机（单机恒为 1）", ha.IsActive ? 1 : 0, ("node", status.NodeId));
        w.Gauge("scada_ha_term", "主备任期", status.Term);
        w.Gauge("scada_ha_peer_up", "主备对端是否可达", status.Peer is null ? 0 : 1);
        w.Counter("scada_ha_role_changes_total", "本进程内角色变化次数", status.Generation);
        w.Gauge("scada_ha_replication_age_seconds", "备机距上次成功配置复制的秒数（主机为 0）", ha.IsActive || status.ConfigSyncTs == 0 ? 0 : (now - status.ConfigSyncTs) / 1000.0);
        w.Gauge("scada_ha_history_rows_behind", "备机历史复制落后行数", ha.IsActive ? 0 : status.HistoryRowsBehind);
        w.Gauge("scada_ha_runtime_rows_behind", "备机运行库复制落后行数", ha.IsActive ? 0 : status.RuntimeRowsBehind);

        var devices = collector.GetStatuses();
        w.Gauge("scada_devices_total", "采集设备总数", devices.Count);
        w.Gauge("scada_devices_connected", "当前在线设备连接数", devices.Count(x => x.Online));
        w.Gauge("scada_devices_offline", "当前离线设备数", devices.Count(x => !x.Online));
        w.Gauge("scada_slo_device_online_ratio", "设备在线率 SLI（在线/(在线+离线)，无设备时为 NaN）",
            devices.Count == 0 ? double.NaN : devices.Count(x => x.Online) / (double)devices.Count);
        w.Help("scada_device_online", "设备在线（1/0）", "gauge");
        foreach (var d in devices) w.Sample("scada_device_online", d.Online ? 1 : 0, Labels(d));
        w.Help("scada_device_cycle_ms", "最近一次采集周期耗时（采集延迟）", "gauge");
        foreach (var d in devices) w.Sample("scada_device_cycle_ms", d.LastCycleMs, Labels(d));
        w.Help("scada_device_poll_age_seconds", "距最近一次成功采集的秒数", "gauge");
        foreach (var d in devices.Where(x => x.LastPollTs > 0)) w.Sample("scada_device_poll_age_seconds", (now - d.LastPollTs) / 1000.0, Labels(d));
        w.Help("scada_device_comm_failures_total", "通信错误累计", "counter");
        foreach (var d in devices) w.Sample("scada_device_comm_failures_total", d.CommFailures, Labels(d));
        w.Help("scada_device_reconnects_total", "重连次数", "counter");
        foreach (var d in devices) w.Sample("scada_device_reconnects_total", d.ReconnectAttempts, Labels(d));
        w.Help("scada_driver_queue_length", "设备驱动读写命令等待队列长度", "gauge");
        foreach (var d in devices) w.Sample("scada_driver_queue_length", d.QueueLength, Labels(d));
        w.Help("scada_collector_lost_points_total", "设备采集失败未得到有效样本的测点数", "counter");
        foreach (var d in devices) w.Sample("scada_collector_lost_points_total", d.LostPoints, Labels(d));

        // 采集可靠性（读取失败率、写入耗时、写入失败、丢失点数）：按协议聚合，标签只用固定枚举值。
        w.Help("scada_collector_polls_total", "采集轮次总数", "counter");
        w.Help("scada_collector_poll_failures_total", "采集失败轮次", "counter");
        w.Help("scada_collector_read_failure_ratio", "采集读取失败率（失败/(成功+失败)）", "gauge");
        w.Help("scada_collector_points_lost_total", "按协议累计丢失点数", "counter");
        w.Help("scada_collector_commands_total", "设备写入命令数（含成功/失败/未知/未下发）", "counter");
        w.Help("scada_collector_command_failures_total", "设备写入命令失败数", "counter");
        w.Help("scada_collector_write_duration_avg_ms", "设备写入及回读平均耗时", "gauge");
        w.Help("scada_collector_write_duration_count", "设备写入耗时样本数", "counter");
        w.Help("scada_collector_poll_timeouts_total", "采集超时失败轮次（按协议）", "counter");
        long compatibilityPolls = 0, compatibilityFailures = 0, compatibilityTimeouts = 0;
        foreach (var item in CollectorMetrics.SnapshotReliability())
        {
            var labels = new[] { ("protocol", item.Protocol) };
            w.Sample("scada_collector_polls_total", item.Polls, labels);
            w.Sample("scada_collector_poll_failures_total", item.PollFailures, labels);
            w.Sample("scada_collector_poll_timeouts_total", item.PollTimeouts, labels);
            w.Sample("scada_collector_read_failure_ratio", item.ReadFailureRate, labels);
            w.Sample("scada_collector_points_lost_total", item.LostPoints, labels);
            w.Sample("scada_collector_commands_total", item.Commands, labels);
            w.Sample("scada_collector_command_failures_total", item.CommandFailures, labels);
            w.Sample("scada_collector_write_duration_avg_ms", item.WriteDurationAvgMs, labels);
            w.Sample("scada_collector_write_duration_count", item.WriteDurationCount, labels);
            compatibilityPolls += item.Polls;
            compatibilityFailures += item.PollFailures;
            compatibilityTimeouts += item.PollTimeouts;
        }
        var compatibilityAttempts = compatibilityPolls + compatibilityFailures;
        w.Gauge("scada_slo_collection_timeout_rate", "采集超时率 SLI（超时失败/采集尝试，无样本时为 NaN）",
            compatibilityAttempts == 0 ? double.NaN : compatibilityTimeouts / (double)compatibilityAttempts);

        // 实时数据质量分布：只输出质量枚举聚合计数，不输出测点名称。
        if (cache is not null)
        {
            var snapshot = cache.Snapshot();
            var qualities = snapshot.Values.GroupBy(x => x.Quality).ToDictionary(g => g.Key, g => g.Count());
            w.Help("scada_data_quality_points", "实时缓存测点质量分布", "gauge");
            foreach (var quality in Enum.GetValues<TagQuality>())
                w.Sample("scada_data_quality_points", qualities.GetValueOrDefault(quality), ("quality", quality.ToString()));
            w.Gauge("scada_data_quality_points_total", "实时缓存测点总数", snapshot.Count);
        }

        // 采集延迟分位数：滑动窗口最多 2048 个样本/协议，按固定协议枚举值打标签，不含测点名称。
        w.Help("scada_collector_latency_p50_ms", "采集延迟 P50（按协议滑动窗口，毫秒）", "gauge");
        w.Help("scada_collector_latency_p95_ms", "采集延迟 P95（按协议滑动窗口，毫秒）", "gauge");
        w.Help("scada_collector_latency_p99_ms", "采集延迟 P99（按协议滑动窗口，毫秒）", "gauge");
        w.Help("scada_collector_latency_samples", "采集延迟滑动窗口样本数", "gauge");
        foreach (var latency in CollectorMetrics.Snapshot())
        {
            var labels = new[] { ("protocol", latency.Protocol) };
            w.Sample("scada_collector_latency_p50_ms", latency.P50Ms, labels);
            w.Sample("scada_collector_latency_p95_ms", latency.P95Ms, labels);
            w.Sample("scada_collector_latency_p99_ms", latency.P99Ms, labels);
            w.Sample("scada_collector_latency_samples", latency.Samples, labels);
        }

        await using (var db = await runtime.CreateDbContextAsync(ct))
        {
            var active = await db.AlarmEvents.AsNoTracking().Where(x => x.EndTs == null && !x.Simulated).GroupBy(x => x.Level).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
            var simulatedActive = await db.AlarmEvents.AsNoTracking().Where(x => x.EndTs == null && x.Simulated).GroupBy(x => x.Level).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
            w.Help("scada_alarms_active", "官方活动报警数（按等级，不含演练）", "gauge");
            foreach (var level in Enum.GetValues<AlarmLevel>()) w.Sample("scada_alarms_active", active.FirstOrDefault(x => x.Key == level)?.Count ?? 0, ("level", level.ToString()));
            w.Help("scada_alarms_active_simulated", "演练活动报警数（按等级）", "gauge");
            foreach (var level in Enum.GetValues<AlarmLevel>()) w.Sample("scada_alarms_active_simulated", simulatedActive.FirstOrDefault(x => x.Key == level)?.Count ?? 0, ("level", level.ToString()));
            w.Gauge("scada_alarms_unacknowledged", "官方未确认报警数（不含演练）", await db.AlarmEvents.AsNoTracking().CountAsync(x => x.AckTs == null && !x.Shelved && !x.Simulated, ct));
            w.Gauge("scada_alarms_unacknowledged_simulated", "演练未确认报警数", await db.AlarmEvents.AsNoTracking().CountAsync(x => x.AckTs == null && !x.Shelved && x.Simulated, ct));
            w.Gauge("scada_notification_outbox_pending", "发件箱积压（待发/发送中）", await db.NotificationOutbox.AsNoTracking()
                .CountAsync(x => x.Status == NotificationOutboxStatus.Pending || x.Status == NotificationOutboxStatus.Sending, ct));
            w.Gauge("scada_notification_outbox_failed", "发件箱最终失败条数", await db.NotificationOutbox.AsNoTracking().CountAsync(x => x.Status == NotificationOutboxStatus.Failed, ct));
            w.Gauge("scada_alarm_notifications_failed_total", "报警通知累计最终失败条数", await db.NotificationOutbox.AsNoTracking().CountAsync(x => x.Status == NotificationOutboxStatus.Failed, ct));
            w.Gauge("scada_alarm_notifications_sent_total", "报警通知累计发送成功条数", await db.NotificationOutbox.AsNoTracking().CountAsync(x => x.Status == NotificationOutboxStatus.Sent, ct));
            w.Gauge("scada_gateway_inbox_pending_batches", "中心网关收件箱待处理批次", await db.GatewayInbox.AsNoTracking().CountAsync(ct));
            w.Gauge("scada_gateway_dead_letters", "中心网关收件箱死信批次", await db.GatewayInbox.AsNoTracking().CountAsync(x => x.DeadLetteredTs != null, ct));
            var ackRows = await db.AlarmEvents.AsNoTracking().Where(x => x.AckTs != null && !x.Simulated && x.StartTs >= now - 86_400_000)
                .OrderByDescending(x => x.AckTs).Take(1000).Select(x => new { x.StartTs, x.AckTs }).ToListAsync(ct);
            var ackDelays = ackRows.Where(x => x.AckTs >= x.StartTs).Select(x => (x.AckTs!.Value - x.StartTs) / 1000.0).ToArray();
            w.Gauge("scada_alarm_ack_delay_seconds_avg", "最近 24 小时报警确认平均延迟秒数（最多采样 1000 条）", ackDelays.Length == 0 ? 0 : ackDelays.Average());
            w.Gauge("scada_alarm_ack_delay_seconds_max", "最近 24 小时报警确认最大延迟秒数（最多采样 1000 条）", ackDelays.Length == 0 ? 0 : ackDelays.Max());
            w.Gauge("scada_slo_alarm_ack_delay_seconds", "报警确认延迟 SLI（最近 24 小时平均秒数，无已确认样本时为 NaN）",
                ackDelays.Length == 0 ? double.NaN : ackDelays.Average());
        }
        if (auditOutbox is not null)
            w.Gauge("scada_audit_dead_letters", "审计发件箱隔离的损坏记录数", auditOutbox.Snapshot().DeadLetterCount);
        if (floodGuard is not null)
        {
            var areas = floodGuard.Snapshot(now);
            w.Gauge("scada_alarm_flood_active_areas", "当前处于报警洪水状态的区域数", areas.Count(x => x.InFlood));
            w.Gauge("scada_alarm_flood_suppressed", "当前因洪水被自动抑制的报警数", areas.Sum(x => x.SuppressedCount));
            w.Help("scada_alarm_flood_raises", "各区域当前洪水窗口内报警触发数（area 标签）", "gauge");
            foreach (var area in areas)
                w.Sample("scada_alarm_flood_raises", area.Count, ("area", (area.AreaId?.ToString(CultureInfo.InvariantCulture) ?? "all")));
        }
        if (releaseStore is not null)
        {
            var operations = await releaseStore.ListOperationsAsync(null, ct);
            w.Counter("scada_gateway_upgrades_total", "网关远程升级操作累计数", operations.LongCount(x => x.Kind == GatewayReleaseOperationKinds.Upgrade));
            w.Counter("scada_gateway_rollbacks_total", "网关远程回退操作累计数", operations.LongCount(x => x.Kind == GatewayReleaseOperationKinds.Rollback));
            w.Gauge("scada_gateway_upgrades_pending", "排队/执行中的网关升级回退操作数", operations.Count(x => !GatewayReleaseOperationStates.IsTerminal(x.State)));
            w.Gauge("scada_gateway_upgrades_failed", "失败或已自动回退的网关升级操作数", operations.Count(x => x.State is GatewayReleaseOperationStates.Failed or GatewayReleaseOperationStates.RolledBack));
        }

        w.Gauge("scada_history_spool_pending_bytes", "历史暂存积压字节", spool.PendingBytes);
        w.Gauge("scada_history_spool_segments", "历史暂存分段数", spool.SegmentCount);
        w.Counter("scada_history_spool_spilled_batches_total", "写入暂存的批次", spool.SpilledBatches);
        w.Counter("scada_history_spool_rejected_batches_total", "暂存拒收的批次（丢数）", spool.DroppedBatches);
        w.Counter("scada_history_spool_corrupt_lines_total", "暂存损坏行（已隔离）", spool.CorruptLines);
        w.Counter("scada_history_spool_isolate_failures_total", "暂存损坏隔离失败次数", spool.IsolateFailures);
        w.Gauge("scada_history_quarantine_records", "历史损坏隔离记录总数", spool.QuarantineRecordCount);
        w.Gauge("scada_history_quarantine_pending", "待修复的历史隔离记录数", spool.QuarantinePendingCount);
        if (historyWriter is not null)
        {
            var h = historyWriter.Diagnostics();
            w.Gauge("scada_history_writer_degraded", "历史写入是否处于降级（1/0）", h.Degraded ? 1 : 0);
            w.Gauge("scada_history_writer_memory_records", "历史写入内存缓冲当前记录数", h.PendingMemoryRecords);
            w.Gauge("scada_history_writer_memory_bytes", "历史写入内存缓冲当前估算字节", h.PendingMemoryBytes);
            w.Gauge("scada_history_writer_memory_peak_records", "历史写入内存缓冲记录数峰值", h.PeakMemoryRecords);
            w.Gauge("scada_history_writer_memory_peak_bytes", "历史写入内存缓冲字节峰值", h.PeakMemoryBytes);
            w.Gauge("scada_history_writer_spool_pending_samples", "历史写入暂存待补传样本数", h.PendingSpoolRecords);
            w.Counter("scada_history_writer_lost_samples_total", "历史写入明确损失的样本数", h.Lost);
            w.Counter("scada_history_writer_retry_attempts_total", "历史写入失败重试次数", h.RetryAttempts);
            w.Gauge("scada_history_writer_retry_attempts_last_minute", "最近一分钟历史写入重试次数", h.RetryAttemptsLastMinute);
            w.Gauge("scada_history_writer_max_retry_attempts_per_minute", "历史写入单分钟重试次数峰值", h.MaxRetryAttemptsPerMinute);
            w.Counter("scada_history_writer_db_failures_total", "历史写入数据库失败次数", h.DbWriteFailures);
            w.Counter("scada_history_write_failures_total", "历史写入失败次数（兼容别名）", h.DbWriteFailures);
            w.Counter("scada_history_writer_stored_samples_total", "历史样本成功写入数据库累计数", h.Stored);
            w.Counter("scada_history_writer_accepted_samples_total", "历史写入服务接收样本累计数", h.Accepted);
            double writeRate;
            lock (_rateLock)
            {
                var elapsed = _lastRateTick > 0 ? Math.Max(0.001, (now - _lastRateTick) / 1000.0) : 0;
                writeRate = _lastStoredSamples >= 0 && elapsed > 0 ? Math.Max(0, (h.Stored - _lastStoredSamples) / elapsed) : 0;
                _lastStoredSamples = h.Stored;
            }
            w.Gauge("scada_history_write_rate_per_second", "历史样本写入速率（最近两次抓取间隔）", writeRate);
            w.Counter("scada_history_writer_spool_failures_total", "历史写入暂存失败次数", h.SpoolWriteFailures);
            w.Counter("scada_history_writer_drain_budget_stops_total", "暂存补传因单次时长预算暂停次数", h.DrainBudgetStops);
            w.Gauge("scada_history_writer_recovery_seconds", "最近一次历史写入降级恢复耗时秒数", (h.LastRecoveryDurationMs ?? 0) / 1000.0);
            w.Gauge("scada_history_writer_reconciliation_unaccounted", "历史样本对账未归类数量", h.Unaccounted);
        }
        else
        {
            w.Counter("scada_history_writer_db_failures_total", "历史写入数据库失败次数", 0);
            w.Counter("scada_history_write_failures_total", "历史写入失败次数（兼容别名）", 0);
            w.Gauge("scada_history_write_rate_per_second", "历史样本写入速率（最近两次抓取间隔）", 0);
        }
        if (aggregation is not null)
        {
            var a = aggregation.Diagnostics();
            w.Gauge("scada_history_aggregation_enabled", "历史聚合是否启用（1/0）", a.Enabled ? 1 : 0);
            w.Gauge("scada_history_aggregation_active", "本节点是否正在执行聚合（1/0）", a.Active ? 1 : 0);
            w.Gauge("scada_history_aggregation_last_run_timestamp_seconds", "聚合最近一次运行时间", a.LastRunTs / 1000.0);
            w.Gauge("scada_history_aggregation_last_success_timestamp_seconds", "聚合最近一次成功时间", a.LastSuccessTs / 1000.0);
            w.Gauge("scada_history_aggregation_last_processed_windows", "聚合最近一轮处理窗口数", a.LastProcessedWindows);
            w.Gauge("scada_history_aggregation_last_duration_ms", "聚合最近一轮耗时毫秒", a.LastDurationMs);
            w.Gauge("scada_history_aggregation_pending_windows_observed", "聚合最近一轮看到的待处理窗口数", a.PendingWindowsObserved);
            w.Gauge("scada_history_aggregation_lag_ms", "聚合最老待处理窗口滞后毫秒", a.OldestPendingLagMs);
            w.Counter("scada_history_aggregation_failures_total", "聚合窗口处理失败次数", a.Failures);
        }
        if (lossLog is not null)
        {
            var summary = lossLog.Summary();
            w.Gauge("scada_history_gap_windows", "历史缺口窗口总数", summary.Windows);
            w.Gauge("scada_history_gap_pending", "历史缺口待恢复窗口数", summary.RecoveryPendingWindows);
            w.Counter("scada_history_lost_samples_total", "历史实际丢失样本累计数", summary.ActualLostSamples);
            w.Help("scada_history_gap_windows_by_kind", "按缺口类型统计的历史缺口窗口数", "gauge");
            w.Help("scada_history_gap_lost_samples_by_kind", "按缺口类型统计的实际丢失样本数", "counter");
            foreach (var kind in summary.ByKind)
            {
                var labels = new[] { ("kind", kind.Kind.ToString()) };
                w.Sample("scada_history_gap_windows_by_kind", kind.Windows, labels);
                w.Sample("scada_history_gap_lost_samples_by_kind", kind.ActualLostSamples, labels);
            }
        }
        w.Gauge("scada_bus_backlog", "实时总线积压", bus.Backlog);
        w.Counter("scada_bus_dropped_total", "实时总线界面订阅丢弃", bus.DroppedTotal);
        w.Counter("scada_bus_history_rejected_total", "实时总线历史订阅拒收", bus.HistoryRejected);
        w.Counter("scada_bus_history_gap_rejected_total", "实时总线历史缺口标记队列溢出", bus.HistoryGapRejected);
        // 报警、界面、历史三条通道分别给出深度、容量、使用率、分级、供需速率、最老待处理等待时长、预计占满时间与拒收累计。
        foreach (var lane in new[] { RealtimeLane.Alarm, RealtimeLane.Ui, RealtimeLane.History })
        {
            var metrics = bus.LaneMetrics(lane);
            var name = lane.ToString().ToLowerInvariant();
            w.Gauge($"scada_bus_{name}_queue_depth", "实时总线分通道队列深度", metrics.Depth);
            w.Gauge($"scada_bus_{name}_queue_capacity", "实时总线分通道队列容量", metrics.Capacity);
            w.Gauge($"scada_bus_{name}_queue_usage_ratio", "实时总线分通道队列使用率（0～1）", metrics.UsageRatio);
            w.Gauge($"scada_bus_{name}_queue_capacity_level", "实时总线分通道容量分级（0正常 1关注 2警告 3严重）", (int)metrics.CapacityLevel);
            w.Gauge($"scada_bus_{name}_produced_per_second", "实时总线分通道每秒入队样本数（10 秒滑动窗口）", metrics.ProducedPerSecond);
            w.Gauge($"scada_bus_{name}_consumed_per_second", "实时总线分通道每秒出队样本数（10 秒滑动窗口）", metrics.ConsumedPerSecond);
            w.Gauge($"scada_bus_{name}_oldest_pending_seconds", "实时总线分通道最老待处理样本等待秒数", metrics.OldestPendingAgeMs / 1000.0);
            w.Gauge($"scada_bus_{name}_estimated_full_seconds", "按当前净流入速率预计队列占满秒数（不增长为 NaN）", metrics.EstimatedFullSeconds ?? double.NaN);
            w.Counter($"scada_bus_{name}_rejected_total", "实时总线分通道拒收/合并丢弃累计", metrics.Rejected);
            if (lane == RealtimeLane.Alarm)
            {
                w.Gauge("scada_bus_alarm_edge_journal_depth", "报警可回放边沿日志当前留存条数", metrics.EdgeJournalDepth);
                w.Gauge("scada_bus_alarm_edge_journal_capacity", "报警可回放边沿日志容量", metrics.EdgeJournalCapacity);
                w.Gauge("scada_bus_alarm_edge_journal_usage_ratio", "报警可回放边沿日志占用率（0～1）", metrics.EdgeJournalCapacity > 0 ? (double)metrics.EdgeJournalDepth / metrics.EdgeJournalCapacity : 0);
                w.Counter("scada_alarm_queue_rejected_total", "报警队列拒收/合并丢弃累计", metrics.Rejected);
            }
        }
        if (configDb is not null)
        {
            await using var config = await configDb.CreateDbContextAsync(ct);
            var gateways = await config.Gateways.AsNoTracking()
                .Select(x => new { x.Id, x.PendingBatches, x.PendingBytes }).ToListAsync(ct);
            w.Help("scada_gateway_pending_batches", "各网关待上传积压批次数（心跳上报）", "gauge");
            w.Help("scada_gateway_pending_bytes", "各网关待上传积压字节数（心跳上报）", "gauge");
            long totalBatches = 0, totalBytes = 0;
            foreach (var gateway in gateways)
            {
                var batches = Math.Max(0, gateway.PendingBatches);
                var bytes = Math.Max(0, gateway.PendingBytes);
                totalBatches += batches; totalBytes += bytes;
                var gatewayLabels = new[] { ("gateway_id", gateway.Id.ToString(CultureInfo.InvariantCulture)) };
                w.Sample("scada_gateway_pending_batches", batches, gatewayLabels);
                w.Sample("scada_gateway_pending_bytes", bytes, gatewayLabels);
            }
            w.Gauge("scada_gateway_pending_batches_total", "所有网关待上传积压批次数合计", totalBatches);
            w.Gauge("scada_gateway_pending_bytes_total", "所有网关待上传积压字节数合计", totalBytes);
        }
        // 报警引擎：先看报警订阅自己被拒收多少、边沿补放/丢失与缺口，再看积压。
        if (alarms is { } engine)
        {
            var d = engine.Diagnostics();
            w.Counter("scada_alarm_engine_subscription_dropped_total", "报警订阅自身被拒收的采样累计", d.SubscriptionDropped);
            w.Gauge("scada_alarm_engine_subscription_backlog", "报警订阅队列当前积压", d.SubscriptionBacklog);
            w.Counter("scada_alarm_engine_edges_processed_total", "报警关键边沿已处理条数", d.EdgesProcessed);
            w.Counter("scada_alarm_engine_edges_replayed_total", "报警订阅拒收后由边沿日志补放条数", d.EdgesReplayedAfterDrop);
            w.Counter("scada_alarm_engine_edges_lost_total", "关键边沿日志覆盖导致无法回放的丢失边沿条数", d.EdgesLost);
            w.Gauge("scada_alarm_engine_edge_lag", "尚未消费的关键边沿数", d.EdgeLag);
            w.Gauge("scada_alarm_engine_gap_open", "是否存在未闭合报警监控缺口（1/0）", d.OpenGap ? 1 : 0);
            w.Counter("scada_alarm_engine_gaps_total", "已记录的报警监控缺口次数", d.GapsRecorded);
        }
        // 动作时序分析：丢包直接读订阅租约计数；处理延迟、分配速率与快照分析耗时由服务按诊断周期汇总。
        if (actionTiming is { } timing)
        {
            var d = timing.Diagnostics();
            w.Counter("scada_action_timing_samples_processed_total", "动作时序分析已消费的采样数", d.SamplesProcessed);
            w.Counter("scada_action_timing_samples_filtered_total", "动作时序分析入口提前过滤的非相关测点采样数", d.SamplesFiltered);
            w.Counter("scada_action_timing_bus_drops_total", "动作时序订阅被拒收并计入丢包统计的采样数", d.ReportedBusDrops);
            w.Gauge("scada_action_timing_subscription_dropped_total", "动作时序订阅自身当前拒收累计（直接读订阅计数）", d.SubscriptionDropped);
            w.Gauge("scada_action_timing_subscription_backlog", "动作时序订阅队列当前积压", d.SubscriptionBacklog);
            w.Gauge("scada_action_timing_observe_avg_ms", "动作时序单样本处理平均延迟（毫秒）", d.AverageObserveMs);
            w.Gauge("scada_action_timing_observe_max_ms", "动作时序单样本处理最大延迟（毫秒，进程内峰值）", d.MaxObserveMs);
            w.Gauge("scada_action_timing_analyze_last_ms", "动作时序最近一次运行快照分析耗时（毫秒）", d.LastAnalyzeMs);
            w.Gauge("scada_action_timing_analyze_max_ms", "动作时序运行快照分析最大耗时（毫秒，进程内峰值）", d.MaxAnalyzeMs);
            w.Gauge("scada_action_timing_allocation_bytes_per_second", "动作时序读循环与快照分析最近一个诊断周期的内存分配速率（字节/秒）", d.AllocationBytesPerSecond);
            w.Gauge("scada_action_timing_allocation_peak_bytes_per_second", "动作时序内存分配速率峰值（字节/秒）", d.PeakAllocationBytesPerSecond);
            w.Gauge("scada_action_timing_tracked_tags", "动作时序当前参与分析的测点数", d.TrackedTagCount);
        }
        var control = ScadaMetrics.SnapshotControl();
        w.Counter("scada_control_requests_total", "控制请求总数", control.Requests);
        w.Counter("scada_control_success_total", "控制成功数", control.Succeeded);
        w.Counter("scada_control_failed_total", "控制执行失败数", control.Failed);
        w.Counter("scada_control_rejected_total", "控制被拒绝数（含审批待处理/未下发）", control.Rejected);
        w.Counter("scada_control_duplicate_commands_total", "重复控制命令数", control.DuplicateCommands);
        w.Counter("scada_control_interlock_failures_total", "联锁/许可/挂牌/参考值安全条件拒绝数", control.InterlockFailures);
        w.Counter("scada_control_device_timeouts_total", "控制设备或反馈超时数", control.DeviceTimeouts);
        w.Gauge("scada_control_success_rate", "控制成功率（0～1）", control.SuccessRate);
        w.Gauge("scada_slo_control_success_rate", "控制命令成功率 SLI（控制成功/请求，无请求时为 NaN）",
            control.Requests > 0 ? control.SuccessRate : double.NaN);
        w.Gauge("scada_control_avg_response_ms", "控制平均响应时间毫秒（含校验、写入与反馈等待）", control.AverageResponseMs);
        if (sessions is not null) w.Gauge("scada_signalr_connections", "当前 SignalR 已认证会话连接数", sessions.Connections().Count);
        var signalR = ScadaMetrics.SnapshotSignalR();
        double signalRInRate, signalROutRate;
        lock (_rateLock)
        {
            var elapsed = _lastRateTick > 0 ? Math.Max(0.001, (now - _lastRateTick) / 1000.0) : 0;
            signalRInRate = _lastSignalRIn >= 0 && elapsed > 0 ? Math.Max(0, (signalR.Inbound - _lastSignalRIn) / elapsed) : 0;
            signalROutRate = _lastSignalROut >= 0 && elapsed > 0 ? Math.Max(0, (signalR.Outbound - _lastSignalROut) / elapsed) : 0;
            _lastSignalRIn = signalR.Inbound; _lastSignalROut = signalR.Outbound;
        }
        w.Counter("scada_signalr_websocket_messages_in_total", "SignalR 入站消息累计数", signalR.Inbound);
        w.Counter("scada_signalr_websocket_messages_out_total", "SignalR 出站消息累计数", signalR.Outbound);
        w.Gauge("scada_signalr_websocket_messages_in_per_second", "SignalR 入站消息速率（最近两次抓取间隔）", signalRInRate);
        w.Gauge("scada_signalr_websocket_messages_out_per_second", "SignalR 出站消息速率（最近两次抓取间隔）", signalROutRate);
        if (certificates is not null)
        {
            var certs = certificates.AllCertificates().Where(x => x.NotAfter != default).ToArray();
            var nowLocal = DateTime.Now;
            w.Gauge("scada_certificates_total", "纳入监控的证书总数", certs.Length);
            w.Gauge("scada_certificates_expiring", "已进入到期预警窗口的证书数", certs.Count(x => x.NotAfter > nowLocal && x.NotAfter <= nowLocal.AddDays(30)));
            w.Gauge("scada_certificates_expired", "已过期证书数", certs.Count(x => x.NotAfter <= nowLocal));
            // 无证书时输出 NaN 而不是 -1：避免默认阈值规则（<30 天/<7 天）与 SLO 把“未纳管证书”误报为证书即将过期。
            w.Gauge("scada_certificate_min_days_to_expiry", "最近到期证书剩余天数（无证书时为 NaN，不参与阈值告警）", certs.Length == 0 ? double.NaN : certs.Min(x => (x.NotAfter - nowLocal).TotalDays));
        }

        var configPath = Path.GetFullPath(settings.ConfigDbPath);
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(configPath)!);
            w.Gauge("scada_disk_free_bytes", "数据盘可用空间", drive.AvailableFreeSpace);
            w.Gauge("scada_disk_total_bytes", "数据盘总空间", drive.TotalSize);
            w.Gauge("scada_disk_free_ratio", "数据盘可用空间比例（0～1）", drive.TotalSize > 0 ? (double)drive.AvailableFreeSpace / drive.TotalSize : 0);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException) { }
        w.Gauge("scada_config_db_bytes", "配置库大小", File.Exists(configPath) ? new FileInfo(configPath).Length : 0);
        // 迁移链健康度：迁移越多、单次耗时越长，新装与升级的启动窗口越久。
        // 这几个值是本次启动的快照（gauge），重启后重新记录，不是累计量。
        if (migrations is { Recorded: true })
        {
            w.Gauge("scada_migrations_applied", "本次启动应用的配置库迁移条数", migrations.Applied);
            w.Gauge("scada_migrations_total", "配置库迁移链总条数", migrations.Total);
            w.Gauge("scada_migrations_duration_seconds", "本次启动配置库迁移耗时（秒）", migrations.DurationSeconds);
            w.Gauge("scada_migrations_recorded_timestamp_seconds", "迁移快照记录时间", migrations.RecordedAt.ToUnixTimeSeconds());
            if (migrations.Runs.Count > 0)
            {
                w.Help("scada_migration_run_duration_seconds", "各数据库本次启动迁移总耗时（秒，database=config/runtime/history:文件）", "gauge");
                w.Help("scada_migration_run_pending", "各数据库迁移前待应用条数", "gauge");
                w.Help("scada_migration_run_applied", "各数据库本次实际应用条数", "gauge");
                w.Help("scada_migration_run_total", "各数据库迁移链总条数", "gauge");
                w.Help("scada_migration_step_duration_ms", "单条迁移应用耗时（毫秒，database + migration）", "gauge");
                foreach (var run in migrations.Runs)
                {
                    w.Sample("scada_migration_run_duration_seconds", run.DurationSeconds, ("database", run.Database));
                    w.Sample("scada_migration_run_pending", run.Pending, ("database", run.Database));
                    w.Sample("scada_migration_run_applied", run.Applied, ("database", run.Database));
                    w.Sample("scada_migration_run_total", run.Total, ("database", run.Database));
                    foreach (var step in run.Steps)
                        w.Sample("scada_migration_step_duration_ms", step.DurationMs,
                            ("database", run.Database), ("migration", step.MigrationId));
                }
            }
        }
        w.Help("scada_db_operations_total", "数据库关键操作次数（operation + result）", "counter");
        w.Help("scada_db_failures_total", "数据库关键操作失败次数（operation）", "counter");
        w.Help("scada_db_operation_duration_ms_total", "数据库关键操作累计耗时（operation，毫秒）", "gauge");
        w.Help("scada_db_operation_duration_last_ms", "数据库关键操作最近一次耗时（operation，毫秒）", "gauge");
        var dbMetrics = DatabaseMetrics.Snapshot();
        foreach (var db in dbMetrics)
        {
            var operation = new[] { ("operation", db.Operation) };
            w.Sample("scada_db_operations_total", db.Successes, ("operation", db.Operation), ("result", "success"));
            w.Sample("scada_db_operations_total", db.Failures, ("operation", db.Operation), ("result", "failure"));
            w.Sample("scada_db_failures_total", db.Failures, operation);
            w.Sample("scada_db_operation_duration_ms_total", db.TotalDurationMs, operation);
            w.Sample("scada_db_operation_duration_last_ms", db.LastDurationMs, operation);
        }
        var historyWriteMetric = dbMetrics.FirstOrDefault(x => x.Operation == DatabaseMetrics.HistoryWrite);
        w.Gauge("scada_slo_history_write_latency_ms", "历史写入延迟 SLI（最近一次 history.write 耗时毫秒，无样本时为 NaN）",
            historyWriteMetric is { Total: > 0 } ? historyWriteMetric.LastDurationMs : double.NaN);
        // SQLite 由单次操作持有连接；PostgreSQL/Npgsql 默认连接池上限为 100，可由连接串 MaxPoolSize 覆盖。
        // 现场诊断包会同时导出数据库后端实际状态，便于确认连接池配置。
        w.Gauge("scada_db_connection_pool_max_connections", "数据库连接池最大连接数配置（默认上限）", 100, ("backend", "configured"));
        if (auditOutbox is not null)
        {
            // 审计积压水位：条数看积压规模，最老一条的时间戳/已积压秒数看影响持续了多久。
            var snapshot = auditOutbox.Snapshot();
            w.Gauge("scada_audit_outbox_pending", "审计发件箱待投递条数", snapshot.PendingCount);
            w.Gauge("scada_audit_outbox_oldest_pending_timestamp_seconds",
                "审计发件箱最老待投递记录的写入时间（无积压为 0）", snapshot.OldestPendingTs / 1000.0);
            w.Gauge("scada_audit_outbox_oldest_pending_age_seconds",
                "审计发件箱最老待投递记录已积压秒数",
                snapshot.OldestPendingTs > 0 ? Math.Max(0, (now - snapshot.OldestPendingTs) / 1000.0) : 0);
        }
        var capacity = watch.Current.History;
        w.Gauge("scada_history_db_bytes", "历史库总大小", (capacity?.RawBytes ?? 0) + (capacity?.AggregateBytes ?? 0));
        if (capacity is not null)
        {
            w.Gauge("scada_history_storage_bytes", "历史目录实际总占用（包含日志与暂存）", capacity.TotalBytes);
            w.Gauge("scada_history_raw_bytes", "原始历史库占用", capacity.RawBytes);
            w.Gauge("scada_history_aggregate_bytes", "聚合历史库占用", capacity.AggregateBytes);
            w.Gauge("scada_history_archive_bytes", "归档库（归档包与清理前快照）占用", capacity.ArchiveBytes);
            w.Gauge("scada_history_archive_files", "归档包与清理前快照文件数", capacity.ArchiveFiles);
            w.Gauge("scada_history_journal_bytes", "历史库 WAL 与 SHM 占用", capacity.JournalBytes);
            w.Gauge("scada_history_disk_free_bytes", "历史目录所在盘可用空间", capacity.Disk.FreeBytes ?? double.NaN);
            w.Gauge("scada_history_disk_total_bytes", "历史目录所在盘总空间", capacity.Disk.TotalBytes ?? double.NaN);
            w.Gauge("scada_history_capacity_scan_complete", "历史容量扫描是否完整", capacity.ScanComplete ? 1 : 0);
            w.Gauge("scada_history_capacity_checked_timestamp_seconds", "历史容量最后检查时间", capacity.CheckedAt.ToUnixTimeSeconds());
            w.Gauge("scada_history_growth_bytes_per_day", "历史目录近期每日净增长估计", capacity.GrowthBytesPerDay ?? double.NaN);
            w.Gauge("scada_history_days_until_disk_warn", "预计距磁盘告警阈值天数", capacity.DaysUntilDiskWarn ?? double.NaN);
            w.Gauge("scada_history_data_footprint_bytes", "历史目录加配置/运行库的数据体积（临时空间估算基数）", capacity.DataFootprintBytes);
            w.Gauge("scada_history_temp_space_bytes", "备份暂存与恢复临时空间预留总量（估算）", capacity.TempSpaceBytes);
            w.Gauge("scada_history_temp_space_on_history_disk_bytes", "其中落在历史盘上的临时空间预留", capacity.TempSpaceOnHistoryDiskBytes);
        }
        if (queries is not null)
        {
            w.Gauge("scada_history_queries_active", "正在执行的历史查询数", queries.ActiveQueries);
            w.Gauge("scada_history_queries_limit", "历史查询并发上限", queries.MaxConcurrent);
            w.Counter("scada_history_queries_rejected_total", "历史查询并发拒绝数", queries.RejectedQueries);
            w.Counter("scada_history_queries_timed_out_total", "历史查询超时数", queries.TimedOutQueries);
            w.Counter("scada_history_queries_read_limited_total", "历史查询读取超限数", queries.ReadLimitedQueries);
            w.Counter("scada_history_queries_completed_total", "历史查询已完成数（含超时/失败）", queries.CompletedQueries);
            w.Gauge("scada_history_query_duration_avg_ms", "历史查询平均耗时毫秒", queries.AverageDurationMs);
            w.Gauge("scada_history_query_duration_max_ms", "历史查询最大耗时毫秒", queries.MaxDurationMs);
        }
        if (queryGovernance is not null)
        {
            var q = queryGovernance.Snapshot();
            w.Counter("scada_query_governed_requests_total", "统一分页治理的 GET /api 请求数", q.GovernedRequests);
            w.Counter("scada_query_oversized_responses_total", "响应体超过设定大小的告警次数", q.OversizedResponses);
            w.Counter("scada_query_slow_responses_total", "响应时间超过慢查询阈值的告警次数", q.SlowResponses);
            w.Gauge("scada_query_max_response_bytes", "进程内观测到的最大 GET /api 响应字节", q.MaxResponseBytes);
            w.Gauge("scada_query_last_time_ms", "最近一次 GET /api 请求耗时（毫秒）", q.LastQueryTimeMs);
            w.Counter("scada_export_jobs_queued_total", "后台导出任务入队数", q.ExportJobsQueued);
            w.Counter("scada_export_jobs_completed_total", "后台导出任务完成数", q.ExportJobsCompleted);
            w.Counter("scada_export_jobs_failed_total", "后台导出任务失败数", q.ExportJobsFailed);
        }

        var runs = scheduler.Runs();
        var lastOk = runs.FirstOrDefault(x => x.FileName is not null);
        w.Gauge("scada_backup_last_success_timestamp_seconds", "最近一次成功生成备份的时间", lastOk is null ? 0 : lastOk.FinishedAt.ToUnixTimeSeconds());
        w.Gauge("scada_backup_last_drill_ok", "最近一次恢复演练是否通过（无记录为 -1）", runs.FirstOrDefault(x => x.Drill is not null)?.Drill is { } drill ? (drill.Ok ? 1 : 0) : -1);
        w.Gauge("scada_backup_last_offsite_ok", "最近一次异地拷贝是否全部成功（无目标为 -1）", runs.FirstOrDefault() is { Targets.Count: > 0 } last ? (last.Targets.All(x => x.Ok) ? 1 : 0) : -1);
        w.Gauge("scada_backup_local_count", "本地完整备份份数", backups.List().Count);

        // 走贡献者集合：此前只统计了 HA 与备份两处，漏掉通知/计算/工程快照，指标与 /health 的告警数会对不上。
        var contributedWarnings = contributors.SelectMany(x => x.HealthWarnings()).Count();
        w.Gauge("scada_warnings", "当前健康告警条数", watch.Current.Warnings.Count + contributedWarnings);
        if (accessModels is not null)
        {
            var d = accessModels.Diagnostics();
            w.Gauge("scada_access_model_version", "授权模型数据版本号", d.Version);
            w.Gauge("scada_access_model_changed_at_seconds", "授权模型最近变更时间（UTC 秒）", d.ChangedAt / 1000.0);
            w.Gauge("scada_access_model_build_duration_ms", "最近一次授权模型构建耗时（毫秒）", d.BuildDurationMs);
            w.Gauge("scada_access_model_build_duration_max_ms", "授权模型构建耗时峰值（毫秒）", d.MaxBuildDurationMs);
            w.Gauge("scada_access_model_items", "授权模型缓存项目总数（设备+测点+用户）", d.ItemCount);
            w.Gauge("scada_access_model_devices", "授权模型缓存设备数", d.DeviceCount);
            w.Gauge("scada_access_model_tags", "授权模型缓存测点数", d.TagCount);
            w.Gauge("scada_access_model_users", "授权模型缓存用户数", d.UserCount);
            w.Gauge("scada_access_model_cache_hit_ratio", "授权模型缓存命中率（0～1）", d.HitRate);
            w.Counter("scada_access_model_cache_hits_total", "授权模型缓存命中次数", d.Hits);
            w.Counter("scada_access_model_cache_misses_total", "授权模型缓存未命中次数", d.Misses);
            w.Counter("scada_access_model_rebuilds_total", "授权模型重建次数", d.Rebuilds);
            w.Help("scada_access_model_invalidations_total", "授权模型缓存失效次数（reason 为最近一次失效原因）", "counter");
            w.Sample("scada_access_model_invalidations_total", d.Invalidations, ("reason", d.LastInvalidationReason));
            w.Counter("scada_access_model_version_checks_total", "授权模型版本检查次数", d.VersionChecks);
            w.Counter("scada_access_model_version_check_failures_total", "授权模型版本检查失败次数", d.VersionCheckFailures);
            w.Counter("scada_access_model_fail_closed_total", "授权模型版本不可验证时拒绝授权次数", d.FailClosedCount);
            w.Gauge("scada_access_model_degraded", "授权模型是否处于 fail-closed 降级（1/0）", d.Degraded ? 1 : 0);
        }
        if (liveness is not null)
        {
            w.Help("scada_loop_age_seconds", "关键后台循环距上次心跳的秒数（看门狗）", "gauge");
            foreach (var (name, age) in liveness.Ages()) w.Sample("scada_loop_age_seconds", age.TotalSeconds, ("loop", name));
        }
        return w.ToString();
    }

    private static (string, string)[] Labels(CollectorDeviceStatus d) => [("device_id", d.DeviceId.ToString(CultureInfo.InvariantCulture)), ("device", d.Name)];

    private sealed class Writer
    {
        private readonly StringBuilder _sb = new();
        public void Help(string name, string help, string type) => _sb.Append("# HELP ").Append(name).Append(' ').Append(help).Append('\n').Append("# TYPE ").Append(name).Append(' ').Append(type).Append('\n');
        public void Gauge(string name, string help, double value, params (string, string)[] labels) { Help(name, help, "gauge"); Sample(name, value, labels); }
        public void Counter(string name, string help, double value) { Help(name, help, "counter"); Sample(name, value); }
        public void Sample(string name, double value, params (string Key, string Value)[] labels)
        {
            _sb.Append(name);
            if (labels.Length > 0) _sb.Append('{').Append(string.Join(',', labels.Select(l => $"{l.Key}=\"{Escape(l.Value)}\""))).Append('}');
            _sb.Append(' ').Append(double.IsFinite(value) ? value.ToString("G17", CultureInfo.InvariantCulture) : "NaN").Append('\n');
        }
        private static string Escape(string v) => v.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n");
        public override string ToString() => _sb.ToString();
    }
}
