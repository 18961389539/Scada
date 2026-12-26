using System.Globalization;

namespace Scada.Server.Services;

/// <summary>SLO 定义：SLI 指标名、目标方向与阈值、风险预警线、统计口径、处理手册与建议。</summary>
public sealed record SloDefinition(
    string Id,
    string Name,
    string Description,
    string SliMetric,
    string SliUnit,
    string TargetComparator,
    double Target,
    double? AtRiskThreshold,
    string Window,
    string RunbookId,
    string SuggestedAction,
    IReadOnlyList<string> RelatedMetrics);

/// <summary>现场可读的 SLO 评估结果：当前值、健康状态、剩余错误预算与处理手册/诊断入口。</summary>
public sealed record SloEvaluation(
    string Id,
    string Name,
    string Description,
    string SliMetric,
    string SliUnit,
    double? SliValue,
    string TargetComparator,
    double Target,
    string Status,
    double? ErrorBudgetRemainingRatio,
    string Window,
    string RunbookId,
    string RunbookUrl,
    string DocAnchor,
    string SuggestedAction,
    string DiagnosticBundleUrl,
    IReadOnlyList<string> RelatedMetrics,
    long EvaluatedTs,
    string? TraceId = null);

public sealed record SloReport(
    long EvaluatedTs,
    string? TraceId,
    string DiagnosticBundleUrl,
    IReadOnlyList<SloEvaluation> Slos,
    IReadOnlyDictionary<string, string> StatusLabels);

/// <summary>
/// 把监控指标转成现场可用的 SLO：五项核心 SLO（设备在线率、采集超时率、历史写入延迟、
/// 报警确认延迟、控制成功率）+ 网关补传积压 / 磁盘预计可用天数 / 证书剩余有效期。
/// 状态口径：healthy=达到目标且未进入风险线；at-risk=达到目标但错误预算消耗过半；breached=未达目标；no-data=指标缺失/NaN。
/// </summary>
public static class SloCatalog
{
    public const string Healthy = "healthy";
    public const string AtRisk = "at-risk";
    public const string Breached = "breached";
    public const string NoData = "no-data";
    public const string DiagnosticBundleUrl = OperationalRunbooks.DiagnosticBundleUrl;

    public static IReadOnlyList<SloDefinition> Definitions { get; } =
    [
        new("device-online-rate", "设备在线率 SLO",
            "在线设备数 / 设备总数；目标 ≥ 99%，低于 99.5% 进入风险预警。",
            "scada_slo_device_online_ratio", "ratio", "gte", 0.99, 0.995, "当前快照（设备状态汇总）",
            "device-online-rate", "打开 /api/health 查看离线设备与错误，按设备诊断/链路逐台排查。",
            ["scada_slo_device_online_ratio", "scada_devices_connected", "scada_devices_offline", "scada_devices_total"]),
        new("collection-timeout-rate", "采集超时率 SLO",
            "超时失败轮次 / 采集尝试轮次；目标 ≤ 1%，高于 0.5% 进入风险预警。",
            "scada_slo_collection_timeout_rate", "ratio", "lte", 0.01, 0.005, "进程启动以来（采集协议可靠性累计）",
            "collection-timeout", "核对 scada_collector_poll_timeouts_total、设备通信耗时与串口/网络/超时配置。",
            ["scada_slo_collection_timeout_rate", "scada_collector_poll_timeouts_total", "scada_collector_poll_failures_total", "scada_collector_latency_p95_ms"]),
        new("history-write-latency", "历史写入延迟 SLO",
            "最近一次 history.write 数据库写入耗时；目标 ≤ 1000 ms，高于 500 ms 进入风险预警。",
            "scada_slo_history_write_latency_ms", "ms", "lte", 1000, 500, "最近一次写库样本",
            "history-write-latency", "检查历史暂存/写失败与磁盘/数据库负载，保护暂存并让自动补传恢复。",
            ["scada_slo_history_write_latency_ms", "scada_db_operation_duration_last_ms", "scada_history_writer_degraded", "scada_history_spool_pending_bytes"]),
        new("alarm-ack-delay", "报警确认延迟 SLO",
            "最近 24 小时已确认非演练报警的平均确认延迟；目标 ≤ 60 秒，高于 30 秒进入风险预警。",
            "scada_slo_alarm_ack_delay_seconds", "seconds", "lte", 60, 30, "最近 24 小时（最多采样 1000 条）",
            "alarm-ack-delay", "核对值班/声光通知与未确认报警积压，先处理高等级报警与通知失败。",
            ["scada_slo_alarm_ack_delay_seconds", "scada_alarm_ack_delay_seconds_avg", "scada_alarms_unacknowledged"]),
        new("control-success-rate", "控制命令成功率 SLO",
            "控制成功数 / 控制请求总数；目标 ≥ 98%，低于 99.5% 进入风险预警。",
            "scada_slo_control_success_rate", "ratio", "gte", 0.98, 0.995, "进程启动以来（控制命令累计）",
            "control-success-rate", "按控制失败分类/TraceId 核对挂牌、联锁、控制权与设备反馈，禁止盲目重发未知命令。",
            ["scada_slo_control_success_rate", "scada_control_failed_total", "scada_control_rejected_total", "scada_control_device_timeouts_total"]),
        new("gateway-backlog", "网关补传积压阈值",
            "所有网关待上传补传批次数合计；目标 ≤ 1000 批，高于 500 批进入风险预警。",
            "scada_gateway_pending_batches_total", "batches", "lte", 1000, 500, "当前心跳快照",
            "gateway-backlog", "查看网关恢复报告、中心收件箱与上行带宽，优先保障实时上传并处理死信。",
            ["scada_gateway_pending_batches_total", "scada_gateway_pending_bytes_total", "scada_gateway_dead_letters"]),
        new("disk-days-until-warn", "磁盘预计可用天数阈值",
            "按近期历史净增长估算的距磁盘告警阈值天数；目标 ≥ 14 天，低于 30 天进入风险预警。",
            "scada_history_days_until_disk_warn", "days", "gte", 14, 30, "当前容量预测",
            "disk-capacity", "检查历史容量/增长来源，按保留策略清理归档或扩容，禁止手工删除在线库文件。",
            ["scada_history_days_until_disk_warn", "scada_disk_free_bytes", "scada_history_growth_bytes_per_day"]),
        new("certificate-expiry-days", "证书剩余有效期阈值",
            "纳入监控的证书最小剩余天数；目标 ≥ 30 天，低于 60 天进入风险预警。",
            "scada_certificate_min_days_to_expiry", "days", "gte", 30, 60, "当前证书扫描",
            "certificate-expiry", "提前续签并替换服务/网关/OPC UA 证书，替换后验证客户端与网关握手。",
            ["scada_certificate_min_days_to_expiry", "scada_certificates_expiring", "scada_certificates_expired"]),
    ];

    private static readonly Dictionary<string, SloDefinition> ById = Definitions.ToDictionary(x => x.Id, StringComparer.Ordinal);

    public static SloDefinition? Find(string id) => ById.GetValueOrDefault(id);
    public static SloReport Report(MetricAlertEvaluation evaluation) => new(
        evaluation.EvaluatedTs,
        evaluation.EvaluationTraceId,
        DiagnosticBundleUrl,
        evaluation.Slos ?? [],
        Definitions.ToDictionary(x => x.Id, x => StatusText(evaluation.Slos?.FirstOrDefault(s => s.Id == x.Id)?.Status ?? NoData)));

    public static IReadOnlyList<SloEvaluation> EvaluateText(string metricsText, long evaluatedTs, string? traceId = null)
    {
        var samples = MetricAlertService.ParseSamples(metricsText);
        var result = new List<SloEvaluation>(Definitions.Count);
        foreach (var def in Definitions)
        {
            var sample = samples.FirstOrDefault(x => string.Equals(x.Name, def.SliMetric, StringComparison.Ordinal));
            var value = sample.Name is null || !double.IsFinite(sample.Value) ? (double?)null : sample.Value;
            var status = NoData;
            double? remaining = null;
            if (value is double v)
            {
                var targetMet = def.TargetComparator == "gte" ? v >= def.Target : v <= def.Target;
                var healthyZone = def.AtRiskThreshold is not double risk
                    || (def.TargetComparator == "gte" ? v >= risk : v <= risk);
                status = !targetMet ? Breached : healthyZone ? Healthy : AtRisk;
                remaining = RemainingBudget(def, v);
            }
            var runbook = OperationalRunbooks.ForSlo(def.RunbookId);
            result.Add(new SloEvaluation(def.Id, def.Name, def.Description, def.SliMetric, def.SliUnit,
                value is double x ? Math.Round(x, 6) : null, def.TargetComparator, def.Target, status,
                remaining is double r ? Math.Round(r, 4) : null, def.Window,
                runbook.Id, runbook.Url, runbook.DocAnchor, def.SuggestedAction,
                DiagnosticBundleUrl, def.RelatedMetrics, evaluatedTs, traceId));
        }
        return result;
    }

    private static double RemainingBudget(SloDefinition def, double value)
    {
        if (def.TargetComparator == "gte")
        {
            var headroom = 1d - def.Target;
            if (headroom <= 1e-9) return value >= def.Target ? 1 : 0;
            return Math.Clamp(1d - Math.Max(0d, def.Target - value) / headroom, 0d, 1d);
        }
        var allowance = Math.Max(Math.Abs(def.Target), 1e-9);
        return Math.Clamp(1d - Math.Max(0d, value - def.Target) / allowance, 0d, 1d);
    }

    public static string StatusText(string status) => status switch
    {
        Healthy => "正常",
        AtRisk => "风险预警（错误预算消耗过半）",
        Breached => "已违约",
        _ => "无数据"
    };
}
