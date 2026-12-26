namespace Scada.Server.Services;

/// <summary>现场处置手册条目：告警与 SLO 命中时携带 ID/URL/处置建议，工程师无需登录数据库即可按步骤处理。</summary>
public sealed record RunbookEntry(
    string Id,
    string Title,
    string Url,
    string DocAnchor,
    string Category,
    string Summary,
    string SuggestedAction,
    IReadOnlyList<string> Steps,
    IReadOnlyList<string> RelatedMetrics);

/// <summary>指标告警 / SLO / 后台 Worker 告警共用的处理手册目录（docs/quality/operator-diagnostics.md §8 同步维护）。</summary>
public static class OperationalRunbooks
{
    public const string DiagnosticBundleUrl = "/api/maintenance/diagnostics";
    public const string TraceLookupUrlTemplate = "/api/logs?traceId={traceId}";
    public const string GenericId = "metric-threshold-generic";

    public static string UrlFor(string id) => $"/api/metrics/runbooks/{Uri.EscapeDataString(id)}";

    public static IReadOnlyList<RunbookEntry> All { get; } =
    [
        new("device-online-rate", "设备在线率低于 SLO", UrlFor("device-online-rate"), "runbook-device-online-rate", "采集",
            "当前在线设备占比低于目标值，可能由现场网络、PLC 停机、网关离线或采集进程异常导致。",
            "先看 /api/health 的离线设备与错误，再按设备诊断定位到具体链路，不要在数据库里逐个查设备状态。",
            [
                "打开「系统健康 / 设备诊断」或 GET /api/health，确认 offline 设备列表、最近错误与最后成功采集时间。",
                "按协议检查链路：网线/交换机、PLC 是否运行、串口/USB 转 RS485 是否松动；网关设备查看网关恢复报告与离线队列。",
                "对单台设备执行诊断探测（设备诊断/采集诊断），核对 scada_device_online、scada_device_comm_failures_total 与 scada_collector_poll_timeouts_total。",
                "恢复后确认设备回到 online 且连续采集正常；若仅个别点位异常，转入测点质量与地址排查。"
            ],
            ["scada_slo_device_online_ratio", "scada_devices_connected", "scada_devices_offline", "scada_devices_total", "scada_device_online"]),
        new("collection-timeout", "采集超时率超过 SLO", UrlFor("collection-timeout"), "runbook-collection-timeout", "采集",
            "采集轮次超时占比超过目标，通常是链路慢/断、站号或超时配置不合理、总线排队或设备负载过高。",
            "先按协议查看超时计数与设备通信耗时，缩小到具体设备/通道，再调整超时或修复现场链路。",
            [
                "查看 /api/health 中设备离线/错误与 /api/devices 诊断的通信耗时 P95、超时次数与总线等待。",
                "核对 scada_collector_poll_timeouts_total{protocol}、scada_collector_poll_failures_total 与 scada_collector_read_failure_ratio。",
                "检查串口参数（波特率/校验/站号）、共享通道是否被慢设备占用，以及设备 TimeoutMs 是否过短。",
                "修复后观察超时率回落；若为单设备慢响应，启用/确认自适应降速与慢设备隔离生效。"
            ],
            ["scada_slo_collection_timeout_rate", "scada_collector_poll_timeouts_total", "scada_collector_poll_failures_total", "scada_collector_read_failure_ratio", "scada_collector_latency_p95_ms"]),
        new("history-write-latency", "历史写入延迟超过 SLO", UrlFor("history-write-latency"), "runbook-history-write-latency", "历史",
            "最近一次历史写库耗时超过目标，可能由磁盘慢/满、数据库锁、PostgreSQL 连接或批量过大引起。",
            "检查历史写入指标与磁盘/暂存状态，优先保护数据不丢：不要直接删库，先观察 spool 与写失败。",
            [
                "查看 scada_slo_history_write_latency_ms、scada_db_operation_duration_last_ms{operation=\"history.write\"} 与 scada_history_writer_* 指标。",
                "检查 /api/health 的 historySpool、historyWriter 降级标记与磁盘可用空间；确认是否已自动溢写到暂存。",
                "确认数据库后端（SQLite/PostgreSQL）进程与连接池状态，排查备份/迁移/杀毒软件是否占用磁盘 IO。",
                "若持续降级，保持采集与暂存运行，按 docs/history-backends.md 处理数据库后观察自动补传与恢复耗时。"
            ],
            ["scada_slo_history_write_latency_ms", "scada_db_operation_duration_last_ms", "scada_history_writer_degraded", "scada_history_spool_pending_bytes", "scada_history_write_rate_per_second"]),
        new("alarm-ack-delay", "报警确认延迟超过 SLO", UrlFor("alarm-ack-delay"), "runbook-alarm-ack-delay", "报警",
            "最近 24 小时报警平均确认延迟超过目标，可能是值班无人、报警洪水或通知渠道未送达。",
            "先确认值班与通知链路，再处理积压的高等级报警；不要用批量确认掩盖未处理报警。",
            [
                "查看 scada_slo_alarm_ack_delay_seconds、scada_alarms_unacknowledged 与按等级的 scada_alarms_active。",
                "检查报警页/声光通知/通知发件箱是否失败（scada_notification_outbox_failed、scada_alarm_notifications_failed_total）。",
                "若处于报警洪水状态，按报警洪水分析先处理根因报警并核对被抑制清单。",
                "恢复值班或通知后确认平均确认延迟回落，并在交接班记录未确认报警处置。"
            ],
            ["scada_slo_alarm_ack_delay_seconds", "scada_alarm_ack_delay_seconds_avg", "scada_alarms_unacknowledged", "scada_alarm_notifications_failed_total", "scada_alarm_flood_active_areas"]),
        new("control-success-rate", "控制命令成功率低于 SLO", UrlFor("control-success-rate"), "runbook-control-success-rate", "控制",
            "控制命令成功率低于目标，可能由设备故障、就地模式、挂牌/联锁拒绝、超时或反馈不一致导致。",
            "先看控制失败分类与拒绝原因，再核对现场设备状态；失败命令不要盲目重复下发。",
            [
                "查看 scada_slo_control_success_rate、scada_control_failed_total、scada_control_rejected_total、scada_control_device_timeouts_total。",
                "打开控制页/命令跟踪，按 CorrelationId/TraceId 查看单条命令的预检查拒绝、挂牌、模式与回执。",
                "核对设备控制权（Local/Remote）、挂牌（NoOperate/Maintenance）、联锁许可与现场设备状态。",
                "排除现场原因后，对结果未知的命令先核对设备实际状态，禁止直接重发；恢复后确认成功率回升。"
            ],
            ["scada_slo_control_success_rate", "scada_control_requests_total", "scada_control_failed_total", "scada_control_rejected_total", "scada_control_device_timeouts_total"]),
        new("gateway-backlog", "网关补传积压超过阈值", UrlFor("gateway-backlog"), "runbook-gateway-backlog", "网关",
            "网关待上传批次/字节超过阈值，可能是中心不可达、上行带宽不足、中心收件箱拥塞或网关离线积压。",
            "检查网关在线状态、恢复报告与中心收件箱；优先保障实时上传，再处理历史补传。",
            [
                "查看 scada_gateway_pending_batches_total、scada_gateway_pending_bytes_total 与 scada_gateway_dead_letters。",
                "打开网关详情查看补传状态/预计恢复时间或调用 GET /api/gateways/{id}/recovery-report。",
                "检查中心收件箱积压与死信、网络链路与网关磁盘容量；确认是否需要扩容或排查上传预算限速。",
                "确认积压持续下降；死信按网关隔离与死信处置流程恢复，不要直接清空队列。"
            ],
            ["scada_gateway_pending_batches_total", "scada_gateway_pending_bytes_total", "scada_gateway_dead_letters", "scada_gateway_inbox_pending_batches"]),
        new("disk-capacity", "磁盘预计可用天数不足", UrlFor("disk-capacity"), "runbook-disk-capacity", "存储",
            "按近期历史净增长预测的磁盘可用天数低于阈值，继续增长将触发历史/数据库写入失败。",
            "先确认增长来源与保留策略，再清理/归档或扩容；处理前确保最近备份可用。",
            [
                "查看 scada_history_days_until_disk_warn、scada_disk_free_bytes/scada_disk_free_ratio 与 scada_history_growth_bytes_per_day。",
                "查看 /api/health 的 historyCapacity 与磁盘告警，确认是历史库、归档包、暂存还是备份占用。",
                "按保留策略执行历史清理/归档或扩容磁盘；不要在服务运行时手工删除 SQLite/PostgreSQL 数据文件。",
                "处理后在系统健康页确认预计天数回升且历史写入未降级。"
            ],
            ["scada_history_days_until_disk_warn", "scada_disk_free_bytes", "scada_disk_free_ratio", "scada_history_growth_bytes_per_day", "scada_history_storage_bytes"]),
        new("certificate-expiry", "证书剩余有效期不足", UrlFor("certificate-expiry"), "runbook-certificate-expiry", "安全",
            "服务/网关/OPC UA 证书即将到期，过期后会导致 HTTPS、mTLS 或 OPC UA 连接失败。",
            "提前签发并替换证书，保留旧证书回滚窗口；替换后验证网关与客户端重连正常。",
            [
                "查看 scada_certificate_min_days_to_expiry、scada_certificates_expiring/expired 与 /api/health 的证书告警。",
                "在系统/安全页确认到期证书的主体、用途与路径，按证书管理流程生成或续签。",
                "替换服务证书或网关证书并重载/重启相关组件，确认客户端与网关握手成功。",
                "确认 scada_certificate_min_days_to_expiry 恢复到预警天数以上，过期证书数归零。"
            ],
            ["scada_certificate_min_days_to_expiry", "scada_certificates_expiring", "scada_certificates_expired"]),
        new("history-write-failure", "历史写入失败", UrlFor("history-write-failure"), "runbook-history-write-failure", "历史",
            "历史写入数据库失败，样本已尽量转入暂存或内存缓冲，持续失败会造成数据缺口。",
            "先保留现场并查看历史写入/暂存诊断，修复数据库或磁盘后让自动补传恢复。",
            [
                "查看 scada_history_writer_db_failures_total、scada_history_writer_degraded、scada_history_spool_pending_bytes 与 scada_history_lost_samples_total。",
                "导出诊断包（/api/maintenance/diagnostics）查看 health.json、db-check.json、历史缺口与 logs。",
                "确认磁盘空间、数据库文件完整性与数据库进程；磁盘满/损坏按对应告警处理，禁止直接覆盖损坏文件。",
                "修复后观察 scada_history_write_rate_per_second 与 scada_history_writer_reconciliation_unaccounted 归零。"
            ],
            ["scada_history_writer_db_failures_total", "scada_history_writer_degraded", "scada_history_spool_pending_bytes", "scada_history_lost_samples_total"]),
        new("control-failure", "控制失败或联锁拒绝", UrlFor("control-failure"), "runbook-control-failure", "控制",
            "出现控制执行失败、联锁/许可拒绝或设备超时；现场设备可能未动作或状态未知。",
            "按命令 TraceId 核对预检查与回执，先确认现场设备状态，再决定是否重新操作。",
            [
                "查看 scada_control_failed_total、scada_control_interlock_failures_total、scada_control_device_timeouts_total 与告警详情中的 TraceId。",
                "在控制页/命令跟踪中按命令编号或 TraceId 查看拒绝原因、设备控制权、挂牌与联锁条件。",
                "现场核对设备实际位置与反馈；结果未知的命令不得直接重发，需人工确认后按流程处理。",
                "故障排除后确认控制成功率与失败计数不再增长，并在操作日志留痕。"
            ],
            ["scada_control_failed_total", "scada_control_interlock_failures_total", "scada_control_device_timeouts_total"]),
        new("alarm-flood", "报警洪水激活", UrlFor("alarm-flood"), "runbook-alarm-flood", "报警",
            "某区域报警触发速率进入洪水状态，非关键报警可能被自动抑制，根因报警需优先处理。",
            "打开报警洪水/根因分析，先处理首发根因报警并核对被抑制清单，禁止直接屏蔽关键报警。",
            [
                "查看 scada_alarm_flood_active_areas、scada_alarm_flood_suppressed 与 scada_alarm_flood_raises{area}。",
                "在报警分析页打开「洪水根因」面板，按首发报警与因果链处理根设备。",
                "核对被抑制/暂挂报警，确保 Critical 报警未被静默；根因消除后确认洪水状态退出。"
            ],
            ["scada_alarm_flood_active_areas", "scada_alarm_flood_suppressed", "scada_alarm_queue_rejected_total"]),
        new("worker-circuit-open", "后台服务熔断", UrlFor("worker-circuit-open"), "runbook-worker-circuit-open", "系统",
            "核心后台 Worker 连续失败进入熔断，可能导致采集、控制、报警、历史或主备路径降级。",
            "先看 /ready 与 Worker 健康快照中的失败原因，修复根因后等待冷却自动半开或按流程重启。",
            [
                "查看 /api/workers/health 的 LastError、连续失败次数与队列深度，确认 /ready 是否 503。",
                "导出诊断包（/api/maintenance/diagnostics）查看 health.json、metrics.prom 与日志中的同一 TraceId。",
                "针对失败原因处理数据库/磁盘/依赖服务或配置；核心安全路径故障时保持设备安全状态，不要重复下发控制。",
                "修复后确认 Worker 回到 Healthy、/ready 恢复 200。"
            ],
            ["scada_warnings", "scada_process_cpu_usage_ratio", "scada_process_working_set_bytes"]),
        new(GenericId, "通用指标阈值告警", UrlFor(GenericId), "runbook-metric-threshold-generic", "系统",
            "自定义指标阈值规则命中，需要结合指标含义与现场状态排查。",
            "打开诊断包查看指标与日志，按关联服务定位并处理；处理后在阈值配置中核对规则是否仍适用。",
            [
                "记录告警中的指标名/标签/当前值与阈值，并复制 TraceId。",
                "调用 GET /api/metrics 或查看诊断包 metrics.prom 核对该指标趋势与关联指标。",
                "调用 POST /api/maintenance/diagnostics 获取诊断包，按 TraceId 在日志中检索同链路错误。",
                "按关联模块手册处理；如阈值不合理，经评审后在 /api/metrics/thresholds 调整规则。"
            ],
            ["scada_warnings"])
    ];

    private static readonly Dictionary<string, RunbookEntry> ById = All.ToDictionary(x => x.Id, StringComparer.OrdinalIgnoreCase);

    public static RunbookEntry Find(string? id) =>
        !string.IsNullOrWhiteSpace(id) && ById.TryGetValue(id.Trim(), out var entry) ? entry : ById[GenericId];

    public static RunbookEntry ForSlo(string sloId) => Find(sloId);

    public static RunbookEntry ForWorker(string workerName, string? code = null)
    {
        if (code is not null && code.Contains("queue_full", StringComparison.OrdinalIgnoreCase))
            return ById["gateway-backlog"];
        return ById["worker-circuit-open"];
    }

    public static RunbookEntry ForRule(string ruleId, string? metric, string? explicitRunbookId = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitRunbookId)) return Find(explicitRunbookId);
        var id = ruleId.ToLowerInvariant();
        var name = (metric ?? "").ToLowerInvariant();
        if (id.Contains("device-online") || name.Contains("device_online")) return ById["device-online-rate"];
        if (id.Contains("timeout") || name.Contains("timeout_rate") || name.Contains("poll_timeout")) return ById["collection-timeout"];
        if (id.Contains("history-write-latency") || name.Contains("history_write_latency")) return ById["history-write-latency"];
        if (id.Contains("alarm-ack") || name.Contains("alarm_ack_delay")) return ById["alarm-ack-delay"];
        if (id.Contains("control-success") || name.Contains("control_success_rate")) return ById["control-success-rate"];
        if (name.Contains("gateway_pending")) return ById["gateway-backlog"];
        if (id.Contains("disk") || name.Contains("disk")) return ById["disk-capacity"];
        if (id.Contains("cert") || name.Contains("certificate")) return ById["certificate-expiry"];
        if (name.Contains("history_writer") || name.Contains("history_spool") || id.Contains("history")) return ById["history-write-failure"];
        if (name.Contains("control_failed") || name.Contains("control_interlock")) return ById["control-failure"];
        if (name.Contains("alarm_flood")) return ById["alarm-flood"];
        if (name.Contains("worker")) return ById["worker-circuit-open"];
        return ById[GenericId];
    }
}

public sealed class OperationalRunbookDiagnosticContributor : Scada.Core.Observability.IDiagnosticBundleContributor
{
    public string FileName => "runbooks.json";
    public Task<string> RenderAsync(CancellationToken ct) =>
        Task.FromResult(System.Text.Json.JsonSerializer.Serialize(new
        {
            diagnosticBundleUrl = OperationalRunbooks.DiagnosticBundleUrl,
            traceLookupUrlTemplate = OperationalRunbooks.TraceLookupUrlTemplate,
            runbooks = OperationalRunbooks.All
        }, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web) { WriteIndented = true }));
}
