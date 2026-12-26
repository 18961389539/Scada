using System.Globalization;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Observability;
using Scada.Core.Options;
using Scada.Data;
using Scada.Engine.Health;
using Scada.Engine.Maintenance;
using Scada.Server.Reports;

namespace Scada.Server.Services;

public sealed record MetricAlertFinding(string RuleId, string Metric, string Labels, double Value,
    string Comparator, double Threshold, string Severity, string Message,
    string? RunbookId = null, string? RunbookUrl = null, string? SuggestedAction = null,
    string? TraceId = null, string? DiagnosticBundleUrl = null);

public sealed record MetricAlertEvaluation(long EvaluatedTs, int Revision, int Samples, int RulesEvaluated,
    IReadOnlyList<MetricAlertFinding> Findings, string? EvaluationTraceId = null,
    IReadOnlyList<SloEvaluation>? Slos = null, string? DiagnosticBundleUrl = null);

/// <summary>统一指标阈值告警：周期读取 Prometheus 文本指标并按可配置规则评估，结果进入 /health 与诊断包。</summary>
public sealed class MetricAlertService(
    IServiceProvider services,
    IOptions<ScadaSettings> settings,
    IDbContextFactory<RuntimeDbContext> runtimeFactory,
    MetricThresholdStore store,
    ILogger<MetricAlertService> logger,
    TimeProvider? clock = null) : BackgroundService, IHealthContributor
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private volatile MetricAlertEvaluation? _evaluation;
    private volatile IReadOnlyList<SystemWarning> _warnings = [];

    public MetricAlertEvaluation? Latest => _evaluation;
    public IEnumerable<SystemWarning> HealthWarnings() => _warnings;
    public Task<MetricThresholdDocument> GetThresholdsAsync(CancellationToken ct = default) => store.LoadAsync(ct);
    public async Task<IReadOnlyList<SloEvaluation>> GetSlosAsync(CancellationToken ct = default) =>
        (Latest ?? await EvaluateAsync(ct)).Slos ?? [];
    public async Task<string> RenderThresholdsAsync(CancellationToken ct = default) =>
        JsonSerializer.Serialize(await store.LoadAsync(ct), Json);
    public async Task<string> RenderAlertsAsync(CancellationToken ct = default)
    {
        if (_evaluation is null) await EvaluateAsync(ct);
        return JsonSerializer.Serialize(_evaluation, Json);
    }

    public async Task<MetricAlertEvaluation> EvaluateAsync(CancellationToken ct = default)
    {
        var document = await store.LoadAsync(ct);
        // 延迟解析 MetricsReport：它聚合全部 IHealthContributor，直接构造注入会与本服务形成依赖环。
        var report = services.GetRequiredService<MetricsReport>();
        var text = await report.RenderAsync(settings.Value, runtimeFactory, ct);
        var traceId = Activity.Current is { TraceId: var activityTrace } && activityTrace != default
            ? activityTrace.ToHexString()
            : ActivityTraceId.CreateRandom().ToHexString();
        var evaluation = EvaluateText(text, document.Rules, _clock.GetUtcNow().ToUnixTimeMilliseconds(), document.Revision, traceId);
        _evaluation = evaluation;
        var warnings = evaluation.Findings.Select(x => new SystemWarning($"metric_threshold_{x.RuleId}",
            x.Message, x.Severity, x.RunbookId, x.RunbookUrl, x.SuggestedAction, x.TraceId, OperationalRunbooks.DiagnosticBundleUrl)).ToList();
        // SLO 风险/违约在没有同名阈值命中时也生成健康告警，保证现场先看到 SLO 影响与处理手册。
        var findingMetrics = evaluation.Findings.Select(x => x.Metric).ToHashSet(StringComparer.Ordinal);
        foreach (var slo in evaluation.Slos ?? [])
        {
            if (slo.Status is not (SloCatalog.AtRisk or SloCatalog.Breached) || findingMetrics.Contains(slo.SliMetric)) continue;
            var severity = slo.Status == SloCatalog.Breached ? "critical" : "warning";
            var current = slo.SliValue is double v ? v.ToString("G6", CultureInfo.InvariantCulture) : "无数据";
            var target = slo.Target.ToString("G6", CultureInfo.InvariantCulture);
            var op = slo.TargetComparator == "gte" ? "≥" : "≤";
            warnings.Add(new SystemWarning($"slo_{slo.Id}_{slo.Status}",
                $"SLO {slo.Name} {SloCatalog.StatusText(slo.Status)}：当前 {current}{slo.SliUnit}，目标 {op} {target}{slo.SliUnit}（{slo.Window}）；处置建议：{slo.SuggestedAction}；处理手册：{slo.RunbookUrl}",
                severity, slo.RunbookId, slo.RunbookUrl, slo.SuggestedAction, traceId, OperationalRunbooks.DiagnosticBundleUrl));
        }
        _warnings = warnings;
        if (evaluation.Findings.Count > 0 || warnings.Any(x => x.Code.StartsWith("slo_", StringComparison.Ordinal)))
        {
            logger.LogWarning("指标告警评估 traceId={TraceId} 命中阈值 {FindingCount} 条、SLO 告警 {SloWarnings} 条；诊断包 {DiagnosticBundleUrl}；示例：{Sample}",
                traceId, evaluation.Findings.Count, warnings.Count(x => x.Code.StartsWith("slo_", StringComparison.Ordinal)), OperationalRunbooks.DiagnosticBundleUrl,
                evaluation.Findings.FirstOrDefault()?.Message ?? warnings.FirstOrDefault(x => x.Code.StartsWith("slo_", StringComparison.Ordinal))?.Message);
        }
        return evaluation;
    }

    public async Task<MetricThresholdDocument> UpdateThresholdsAsync(int expectedRevision,
        IReadOnlyList<MetricThresholdRule> rules, int userId, string userName, CancellationToken ct = default)
    {
        var before = await store.LoadAsync(ct);
        var updated = await store.SaveAsync(expectedRevision, rules, userName, ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        runtime.OperationLogs.Add(new OperationLog
        {
            UserId = userId > 0 ? userId : null, UserName = userName, Ts = _clock.GetUtcNow().ToUnixTimeMilliseconds(),
            Action = $"更新指标告警阈值（修订 {before.Revision} → {updated.Revision}）",
            Result = $"共 {updated.Rules.Count} 条规则", TargetType = "MetricThreshold", TargetId = "1",
            OldValue = JsonSerializer.Serialize(before.Rules, Json), NewValue = JsonSerializer.Serialize(updated.Rules, Json)
        });
        await runtime.SaveChangesAsync(ct);
        await EvaluateAsync(ct);
        return updated;
    }

    public static MetricAlertEvaluation EvaluateText(string text, IReadOnlyList<MetricThresholdRule> rules, long ts, int revision, string? traceId = null)
    {
        var samples = ParseSamples(text);
        var evaluationTraceId = !string.IsNullOrWhiteSpace(traceId)
            ? traceId.Trim().ToLowerInvariant()
            : Activity.Current is { TraceId: var activityTrace } && activityTrace != default
                ? activityTrace.ToHexString()
                : ActivityTraceId.CreateRandom().ToHexString();
        var active = rules.Where(x => x.Enabled).ToArray();
        var findings = new List<MetricAlertFinding>();
        foreach (var rule in active)
        {
            var comparator = rule.Comparator.ToLowerInvariant();
            foreach (var sample in samples)
            {
                if (!string.Equals(sample.Name, rule.Metric, StringComparison.Ordinal)) continue;
                if (!Compare(sample.Value, comparator, rule.Threshold)) continue;
                var labels = string.IsNullOrEmpty(sample.Labels) ? "" : "{" + sample.Labels + "}";
                var valueText = sample.Value.ToString("G6", CultureInfo.InvariantCulture);
                var thresholdText = rule.Threshold.ToString("G6", CultureInfo.InvariantCulture);
                var runbook = OperationalRunbooks.ForRule(rule.Id, rule.Metric, rule.RunbookId);
                var message = $"指标阈值告警：{rule.Description ?? rule.Metric}{labels} 当前值 {valueText} {ComparatorText(comparator)} 阈值 {thresholdText}（{rule.Severity}）；处置建议：{runbook.SuggestedAction}；处理手册：{runbook.Url}";
                findings.Add(new MetricAlertFinding(rule.Id, rule.Metric, sample.Labels, sample.Value, comparator,
                    rule.Threshold, rule.Severity, message, runbook.Id, runbook.Url, runbook.SuggestedAction,
                    evaluationTraceId, OperationalRunbooks.DiagnosticBundleUrl));
                if (findings.Count >= 500) break;
            }
            if (findings.Count >= 500) break;
        }
        var slos = SloCatalog.EvaluateText(text, ts, evaluationTraceId);
        return new MetricAlertEvaluation(ts, revision, samples.Count, active.Length, findings, evaluationTraceId, slos, OperationalRunbooks.DiagnosticBundleUrl);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                try { await EvaluateAsync(stoppingToken); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                { logger.LogWarning(ex, "指标阈值评估失败，保留上一次结果"); }
                await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    private static bool Compare(double value, string comparator, double threshold) => comparator switch
    {
        "gt" => value > threshold, "gte" => value >= threshold, "lt" => value < threshold,
        "lte" => value <= threshold, "eq" => Math.Abs(value - threshold) < 1e-9, "ne" => Math.Abs(value - threshold) >= 1e-9,
        _ => false
    };

    private static string ComparatorText(string comparator) => comparator switch
    {
        "gt" => ">", "gte" => "≥", "lt" => "<", "lte" => "≤", "eq" => "=", _ => "≠"
    };

    internal static List<(string Name, string Labels, double Value)> ParseSamples(string text)
    {
        var result = new List<(string, string, double)>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            var space = line.LastIndexOf(' ');
            if (space <= 0) continue;
            if (!double.TryParse(line[(space + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                || !double.IsFinite(value)) continue;
            var head = line[..space];
            var brace = head.IndexOf('{');
            var name = brace >= 0 ? head[..brace] : head;
            var labels = brace >= 0 && head.EndsWith('}') ? head[(brace + 1)..^1] : "";
            result.Add((name, labels, value));
        }
        return result;
    }
}

public sealed class PrometheusDiagnosticMetricsProvider(MetricsReport report, IOptions<ScadaSettings> settings,
    IDbContextFactory<RuntimeDbContext> runtime) : IDiagnosticMetricsProvider
{
    public Task<string> RenderPrometheusAsync(CancellationToken ct) => report.RenderAsync(settings.Value, runtime, ct);
}

public sealed class MetricThresholdDiagnosticContributor(MetricAlertService alerts) : IDiagnosticBundleContributor
{
    public string FileName => "metric-thresholds.json";
    public Task<string> RenderAsync(CancellationToken ct) => alerts.RenderThresholdsAsync(ct);
}

public sealed class MetricAlertDiagnosticContributor(MetricAlertService alerts) : IDiagnosticBundleContributor
{
    public string FileName => "metric-alerts.json";
    public Task<string> RenderAsync(CancellationToken ct) => alerts.RenderAlertsAsync(ct);
}
