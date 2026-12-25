using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using Scada.Core.Options;

namespace Scada.Server.Services;

public sealed record MetricThresholdRule(string Id, string Metric, string Comparator, double Threshold,
    string Severity = "warning", bool Enabled = true, string? Description = null);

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
        new("control-failures", "scada_control_failed_total", "gt", 0, "critical", true, "控制执行失败"),
        new("control-interlock-failures", "scada_control_interlock_failures_total", "gt", 0, "warning", true, "联锁/许可/挂牌条件拒绝"),
        new("history-write-failures", "scada_history_writer_db_failures_total", "gt", 0, "critical", true, "历史写入数据库失败"),
        new("history-query-rejected", "scada_history_queries_rejected_total", "gt", 0, "warning", true, "历史查询并发拒绝"),
        new("alarm-flood-active", "scada_alarm_flood_active_areas", "gt", 0, "warning", true, "报警洪水激活区域"),
        new("gateway-dead-letters", "scada_gateway_dead_letters", "gt", 0, "warning", true, "网关死信批次"),
        new("history-spool-bytes", "scada_history_spool_pending_bytes", "gt", 256L * 1024 * 1024, "warning", true, "历史暂存积压"),
        new("gateway-pending-bytes", "scada_gateway_pending_bytes_total", "gt", 128L * 1024 * 1024, "warning", true, "网关待传积压"),
        new("disk-free-ratio", "scada_disk_free_ratio", "lt", 0.1, "critical", true, "数据盘剩余空间不足"),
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
                    Severity = x.Severity.Trim().ToLowerInvariant(), Description = string.IsNullOrWhiteSpace(x.Description) ? null : x.Description.Trim()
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
        }
    }

    [GeneratedRegex("^[a-zA-Z0-9][a-zA-Z0-9_-]*$")]
    private static partial Regex IdPattern();

    [GeneratedRegex("^scada_[a-z0-9_]+$")]
    private static partial Regex MetricPattern();
}
