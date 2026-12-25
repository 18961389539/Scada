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
using Scada.Engine.ActionTiming;
using Scada.Engine.Alarms;
using Scada.Engine.Health;
using Scada.Engine.History;
using Scada.Engine.Maintenance;
using Scada.Server.Ha;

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
    IDbContextFactory<ConfigDbContext>? configDb = null)
{
    public async Task<string> RenderAsync(ScadaSettings settings, IDbContextFactory<RuntimeDbContext> runtime, CancellationToken ct)
    {
        var w = new Writer();
        var now = ScadaTime.NowMs();
        w.Gauge("scada_up", "服务存活", 1);
        w.Gauge("scada_uptime_seconds", "进程运行秒数", (DateTime.UtcNow - System.Diagnostics.Process.GetCurrentProcess().StartTime.ToUniversalTime()).TotalSeconds);
        w.Gauge("scada_process_working_set_bytes", "进程工作集", Environment.WorkingSet);
        // 正式长稳必需指标：GC 次数、线程数与 CPU 时间（进程级，供固定机采样器记录曲线）。
        var proc = System.Diagnostics.Process.GetCurrentProcess();
        w.Counter("scada_process_gc_gen0_total", "Gen0 GC 次数", GC.CollectionCount(0));
        w.Counter("scada_process_gc_gen1_total", "Gen1 GC 次数", GC.CollectionCount(1));
        w.Counter("scada_process_gc_gen2_total", "Gen2 GC 次数", GC.CollectionCount(2));
        w.Gauge("scada_process_thread_count", "进程线程数", proc.Threads.Count);
        w.Counter("scada_process_cpu_seconds_total", "进程累计 CPU 秒数", proc.TotalProcessorTime.TotalSeconds);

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
            w.Gauge("scada_gateway_inbox_pending_batches", "中心网关收件箱待处理批次", await db.GatewayInbox.AsNoTracking().CountAsync(ct));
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
            w.Counter("scada_history_writer_spool_failures_total", "历史写入暂存失败次数", h.SpoolWriteFailures);
            w.Counter("scada_history_writer_drain_budget_stops_total", "暂存补传因单次时长预算暂停次数", h.DrainBudgetStops);
            w.Gauge("scada_history_writer_recovery_seconds", "最近一次历史写入降级恢复耗时秒数", (h.LastRecoveryDurationMs ?? 0) / 1000.0);
            w.Gauge("scada_history_writer_reconciliation_unaccounted", "历史样本对账未归类数量", h.Unaccounted);
        }
        else
        {
            w.Counter("scada_history_writer_db_failures_total", "历史写入数据库失败次数", 0);
            w.Counter("scada_history_write_failures_total", "历史写入失败次数（兼容别名）", 0);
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

        var configPath = Path.GetFullPath(settings.ConfigDbPath);
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(configPath)!);
            w.Gauge("scada_disk_free_bytes", "数据盘可用空间", drive.AvailableFreeSpace);
            w.Gauge("scada_disk_total_bytes", "数据盘总空间", drive.TotalSize);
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
        }
        w.Help("scada_db_operations_total", "数据库关键操作次数（operation + result）", "counter");
        w.Help("scada_db_failures_total", "数据库关键操作失败次数（operation）", "counter");
        w.Help("scada_db_operation_duration_ms_total", "数据库关键操作累计耗时（operation，毫秒）", "gauge");
        w.Help("scada_db_operation_duration_last_ms", "数据库关键操作最近一次耗时（operation，毫秒）", "gauge");
        foreach (var db in DatabaseMetrics.Snapshot())
        {
            var operation = new[] { ("operation", db.Operation) };
            w.Sample("scada_db_operations_total", db.Successes, ("operation", db.Operation), ("result", "success"));
            w.Sample("scada_db_operations_total", db.Failures, ("operation", db.Operation), ("result", "failure"));
            w.Sample("scada_db_failures_total", db.Failures, operation);
            w.Sample("scada_db_operation_duration_ms_total", db.TotalDurationMs, operation);
            w.Sample("scada_db_operation_duration_last_ms", db.LastDurationMs, operation);
        }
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
