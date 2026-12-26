using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using Scada.Core.Options;

namespace Scada.Server.Services;

public sealed record MetricThresholdRule(string Id, string Metric, string Comparator, double Threshold,
    string Severity = "warning", bool Enabled = true, string? Description = null, string? RunbookId = null);

public sealed record MetricThresholdDocument(int Revision, long UpdatedTs, string UpdatedBy,
    IReadOnlyList<MetricThresholdRule> Rules);

public sealed record MetricThresholdUpdateRequest(int Revision, IReadOnlyList<MetricThresholdRule> Rules);

public sealed class MetricThresholdException(int statusCode, string code, string message) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
    public string Code { get; } = code;
}

/// <summary>指标告警阈值配置：保存在配置库同目录 metric-thresholds.json，原子替换并带修订号乐观锁。</summary>
public sealed partial class MetricThresholdStore(IOptions<ScadaSettings> settings, TimeProvider? clock = null)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public string Path { get; } = System.IO.Path.Combine(
        System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(settings.Value.ConfigDbPath))!, "metric-thresholds.json");

    public static IReadOnlyList<MetricThresholdRule> Defaults { get; } =
    [
        new("control-failures", "scada_control_failed_total", "gt", 0, "critical", true, "控制执行失败", "control-failure"),
        new("control-interlock-failures", "scada_control_interlock_failures_total", "gt", 0, "warning", true, "联锁/许可/挂牌条件拒绝", "control-failure"),
        new("history-write-failures", "scada_history_writer_db_failures_total", "gt", 0, "critical", true, "历史写入数据库失败", "history-write-failure"),
        new("history-query-rejected", "scada_history_queries_rejected_total", "gt", 0, "warning", true, "历史查询并发拒绝", "history-write-latency"),
        new("alarm-flood-active", "scada_alarm_flood_active_areas", "gt", 0, "warning", true, "报警洪水激活区域", "alarm-flood"),
        new("gateway-dead-letters", "scada_gateway_dead_letters", "gt", 0, "warning", true, "网关死信批次", "gateway-backlog"),
        new("history-spool-bytes", "scada_history_spool_pending_bytes", "gt", 256L * 1024 * 1024, "warning", true, "历史暂存积压", "history-write-failure"),
        new("gateway-pending-bytes", "scada_gateway_pending_bytes_total", "gt", 128L * 1024 * 1024, "warning", true, "网关待传积压", "gateway-backlog"),
        new("disk-free-ratio", "scada_disk_free_ratio", "lt", 0.1, "critical", true, "数据盘剩余空间不足", "disk-capacity"),
        // 现场 SLO / 阈值（与 SloCatalog 及 docs/quality/operator-diagnostics.md §8 对齐）
        new("slo-device-online-rate", "scada_slo_device_online_ratio", "lt", 0.99, "critical", true, "设备在线率低于 99% SLO", "device-online-rate"),
        new("slo-collection-timeout-rate", "scada_slo_collection_timeout_rate", "gt", 0.01, "critical", true, "采集超时率超过 1% SLO", "collection-timeout"),
        new("slo-history-write-latency", "scada_slo_history_write_latency_ms", "gt", 1000, "warning", true, "历史写入延迟超过 1000ms SLO", "history-write-latency"),
        new("slo-alarm-ack-delay", "scada_slo_alarm_ack_delay_seconds", "gt", 60, "warning", true, "报警确认平均延迟超过 60s SLO", "alarm-ack-delay"),
        new("slo-control-success-rate", "scada_slo_control_success_rate", "lt", 0.98, "critical", true, "控制命令成功率低于 98% SLO", "control-success-rate"),
        new("gateway-pending-batches", "scada_gateway_pending_batches_total", "gt", 1000, "warning", true, "网关补传积压超过 1000 批", "gateway-backlog"),
        new("disk-days-until-warn", "scada_history_days_until_disk_warn", "lt", 14, "warning", true, "磁盘预计可用天数低于 14 天", "disk-capacity"),
        new("disk-days-until-warn-critical", "scada_history_days_until_disk_warn", "lt", 7, "critical", true, "磁盘预计可用天数低于 7 天", "disk-capacity"),
        new("certificate-min-days", "scada_certificate_min_days_to_expiry", "lt", 30, "warning", true, "证书剩余有效期低于 30 天", "certificate-expiry"),
        new("certificate-min-days-critical", "scada_certificate_min_days_to_expiry", "lt", 7, "critical", true, "证书剩余有效期低于 7 天", "certificate-expiry"),
    ];

    public async Task<MetricThresholdDocument> LoadAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try { return await LoadCoreAsync(ct); }
        finally { _gate.Release(); }
    }

    public async Task<MetricThresholdDocument> SaveAsync(int expectedRevision, IReadOnlyList<MetricThresholdRule> rules,
        string updatedBy, CancellationToken ct = default)
    {
        Validate(rules);
        await _gate.WaitAsync(ct);
        try
        {
            var current = await LoadCoreAsync(ct);
            if (current.Revision != expectedRevision)
                throw new MetricThresholdException(409, "metric_threshold_revision_conflict", "指标阈值配置已被他人修改，请刷新后重试");
            var document = new MetricThresholdDocument(current.Revision + 1, _clock.GetUtcNow().ToUnixTimeMilliseconds(),
                string.IsNullOrWhiteSpace(updatedBy) ? "unknown" : updatedBy, rules.Select(x => x with
                {
                    Id = x.Id.Trim(), Metric = x.Metric.Trim(), Comparator = x.Comparator.Trim().ToLowerInvariant(),
                    Severity = x.Severity.Trim().ToLowerInvariant(), Description = string.IsNullOrWhiteSpace(x.Description) ? null : x.Description.Trim(),
                    RunbookId = string.IsNullOrWhiteSpace(x.RunbookId) ? null : x.RunbookId.Trim()
                }).ToArray());
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            var temp = Path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(document, Json), ct);
                File.Move(temp, Path, overwrite: true);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
            return document;
        }
        finally { _gate.Release(); }
    }

    private async Task<MetricThresholdDocument> LoadCoreAsync(CancellationToken ct)
    {
        if (!File.Exists(Path)) return new(0, 0, "defaults", Defaults);
        try
        {
            var doc = JsonSerializer.Deserialize<MetricThresholdDocument>(await File.ReadAllTextAsync(Path, ct), Json);
            if (doc is null) return new(0, 0, "defaults", Defaults);
            Validate(doc.Rules);
            return doc with { Rules = doc.Rules.OrderBy(x => x.Id, StringComparer.Ordinal).ToArray() };
        }
        catch (Exception ex) when (ex is JsonException or IOException or MetricThresholdException)
        {
            return new(0, 0, "defaults-after-invalid-file", Defaults);
        }
    }

    private static void Validate(IReadOnlyList<MetricThresholdRule>? rules)
    {
        if (rules is null || rules.Count > 100) throw new MetricThresholdException(400, "metric_threshold_invalid", "阈值规则最多 100 条");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rule in rules)
        {
            if (rule is null || string.IsNullOrWhiteSpace(rule.Id) || rule.Id.Length > 64 || !IdPattern().IsMatch(rule.Id.Trim()) || !ids.Add(rule.Id.Trim()))
                throw new MetricThresholdException(400, "metric_threshold_invalid", "阈值规则编号无效或重复");
            if (string.IsNullOrWhiteSpace(rule.Metric) || rule.Metric.Trim().Length > 160 || !MetricPattern().IsMatch(rule.Metric.Trim()))
                throw new MetricThresholdException(400, "metric_threshold_invalid", $"指标名无效：{rule.Metric}");
            if (rule.Comparator.Trim().ToLowerInvariant() is not ("gt" or "gte" or "lt" or "lte" or "eq" or "ne"))
                throw new MetricThresholdException(400, "metric_threshold_invalid", "比较符仅支持 gt/gte/lt/lte/eq/ne");
            if (rule.Severity.Trim().ToLowerInvariant() is not ("warning" or "critical"))
                throw new MetricThresholdException(400, "metric_threshold_invalid", "级别仅支持 warning/critical");
            if (!double.IsFinite(rule.Threshold)) throw new MetricThresholdException(400, "metric_threshold_invalid", "阈值必须为有限数值");
            if ((rule.Description?.Length ?? 0) > 200) throw new MetricThresholdException(400, "metric_threshold_invalid", "阈值说明最多 200 个字符");
            if (!string.IsNullOrWhiteSpace(rule.RunbookId) && (rule.RunbookId.Trim().Length > 64 || !IdPattern().IsMatch(rule.RunbookId.Trim())))
                throw new MetricThresholdException(400, "metric_threshold_invalid", "处理手册编号无效（最多 64 位字母/数字/下划线/连字符）");
        }
    }

    [GeneratedRegex("^[a-zA-Z0-9][a-zA-Z0-9_-]*$")]
    private static partial Regex IdPattern();

    [GeneratedRegex("^scada_[a-z0-9_]+$")]
    private static partial Regex MetricPattern();
}
