using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Scada.Server.Services;

namespace Scada.Server.Tests;

public sealed class SloCatalogTests
{
    [Fact]
    public void EvaluatesHealthyAtRiskBreachedAndNoDataWithBudgetsAndRunbooks()
    {
        const string metrics = """
            # HELP scada_up 服务存活
            scada_up 1
            scada_slo_device_online_ratio 0.985
            scada_slo_collection_timeout_rate 0.002
            scada_slo_history_write_latency_ms 650
            scada_slo_alarm_ack_delay_seconds 75
            scada_slo_control_success_rate 0.97
            scada_gateway_pending_batches_total 200
            scada_history_days_until_disk_warn 25
            scada_certificate_min_days_to_expiry 10
            """;
        var slos = SloCatalog.EvaluateText(metrics, 12345, "0123456789abcdef0123456789abcdef").ToDictionary(x => x.Id);
        Assert.Equal(8, slos.Count);
        Assert.Equal(SloCatalog.Breached, slos["device-online-rate"].Status); // 0.985 < 0.99
        Assert.Equal(0.5, slos["device-online-rate"].ErrorBudgetRemainingRatio!.Value, 4); // (0.985-0.99) -> 50% budget remaining
        Assert.Equal(SloCatalog.Healthy, slos["collection-timeout-rate"].Status);
        Assert.Equal(SloCatalog.AtRisk, slos["history-write-latency"].Status); // <=1000 target met, >500 at-risk line
        Assert.Equal(SloCatalog.Breached, slos["alarm-ack-delay"].Status);
        Assert.Equal(SloCatalog.Breached, slos["control-success-rate"].Status);
        Assert.Equal(SloCatalog.Healthy, slos["gateway-backlog"].Status);
        Assert.Equal(SloCatalog.AtRisk, slos["disk-days-until-warn"].Status); // 25 days: >=14 but <30
        Assert.Equal(SloCatalog.Breached, slos["certificate-expiry-days"].Status);
        foreach (var slo in slos.Values)
        {
            Assert.StartsWith("/api/metrics/runbooks/", slo.RunbookUrl);
            Assert.False(string.IsNullOrWhiteSpace(slo.SuggestedAction));
            Assert.Equal(SloCatalog.DiagnosticBundleUrl, slo.DiagnosticBundleUrl);
            Assert.Equal("0123456789abcdef0123456789abcdef", slo.TraceId);
        }
        Assert.All(slos.Values, slo => Assert.Equal("0123456789abcdef0123456789abcdef", slo.TraceId));
        // 指标缺失/NaN -> no-data，不误报。
        var empty = SloCatalog.EvaluateText("scada_up 1\n", 1).ToDictionary(x => x.Id);
        Assert.All(empty.Values, slo => Assert.Equal(SloCatalog.NoData, slo.Status));
        Assert.All(empty.Values, slo => Assert.Null(slo.SliValue));
    }

    [Fact]
    public void DefaultThresholdRulesCoverSloBacklogDiskAndCertificateAndEnrichFindings()
    {
        var defaults = MetricThresholdStore.Defaults;
        foreach (var metric in new[]
        {
            "scada_slo_device_online_ratio", "scada_slo_collection_timeout_rate", "scada_slo_history_write_latency_ms",
            "scada_slo_alarm_ack_delay_seconds", "scada_slo_control_success_rate", "scada_gateway_pending_batches_total",
            "scada_history_days_until_disk_warn", "scada_certificate_min_days_to_expiry"
        })
            Assert.Contains(defaults, rule => rule.Metric == metric && rule.Enabled);
        Assert.Contains(defaults, rule => rule.Metric == "scada_gateway_pending_batches_total" && rule.Threshold == 1000);
        Assert.Contains(defaults, rule => rule.Metric == "scada_history_days_until_disk_warn" && rule.Threshold == 14);
        Assert.Contains(defaults, rule => rule.Metric == "scada_history_days_until_disk_warn" && rule.Threshold == 7 && rule.Severity == "critical");
        Assert.Contains(defaults, rule => rule.Metric == "scada_certificate_min_days_to_expiry" && rule.Threshold == 30);
        Assert.Contains(defaults, rule => rule.Metric == "scada_certificate_min_days_to_expiry" && rule.Threshold == 7 && rule.Severity == "critical");
        Assert.All(defaults, rule => Assert.False(string.IsNullOrWhiteSpace(rule.RunbookId)));

        const string metrics = """
            scada_slo_device_online_ratio 0.95
            scada_slo_collection_timeout_rate 0.02
            scada_slo_history_write_latency_ms 1500
            scada_slo_alarm_ack_delay_seconds 120
            scada_slo_control_success_rate 0.9
            scada_gateway_pending_batches_total 1500
            scada_history_days_until_disk_warn 5
            scada_certificate_min_days_to_expiry 3
            """;
        var evaluation = MetricAlertService.EvaluateText(metrics, MetricThresholdStore.Defaults, 1234, 7, "ffffffffffffffffffffffffffffffff");
        Assert.Equal("ffffffffffffffffffffffffffffffff", evaluation.EvaluationTraceId);
        Assert.Equal(8, evaluation.Slos!.Count);
        Assert.Contains(evaluation.Slos!, slo => slo.Id == "device-online-rate" && slo.Status == SloCatalog.Breached && slo.TraceId == evaluation.EvaluationTraceId);
        Assert.Contains(evaluation.Findings, x => x.RuleId == "slo-device-online-rate" && x.RunbookId == "device-online-rate");
        Assert.Contains(evaluation.Findings, x => x.RuleId == "gateway-pending-batches" && x.RunbookId == "gateway-backlog");
        Assert.Contains(evaluation.Findings, x => x.RuleId == "disk-days-until-warn-critical" && x.Severity == "critical");
        Assert.Contains(evaluation.Findings, x => x.RuleId == "certificate-min-days-critical" && x.RunbookId == "certificate-expiry");
        Assert.All(evaluation.Findings, finding =>
        {
            Assert.Matches("^[0-9a-f]{32}$", finding.TraceId!);
            Assert.Equal("/api/metrics/runbooks/" + finding.RunbookId, finding.RunbookUrl);
            Assert.False(string.IsNullOrWhiteSpace(finding.SuggestedAction));
            Assert.Equal(OperationalRunbooks.DiagnosticBundleUrl, finding.DiagnosticBundleUrl);
            Assert.Contains("处置建议", finding.Message);
            Assert.Contains("处理手册", finding.Message);
        });
    }

    [Fact]
    public void EveryRuleAndWorkerWarningResolvesToAConcreteRunbook()
    {
        foreach (var rule in MetricThresholdStore.Defaults)
        {
            var runbook = OperationalRunbooks.ForRule(rule.Id, rule.Metric, rule.RunbookId);
            Assert.NotEqual(OperationalRunbooks.GenericId, runbook.Id);
            Assert.NotEmpty(runbook.Steps);
            Assert.Contains(rule.RunbookId, OperationalRunbooks.All.Select(x => x.Id));
        }
        var registry = new WorkerHealthRegistry();
        registry.Register("HistoryWriterService", WorkerTier.CoreData);
        for (var i = 0; i < 3; i++) registry.RecordFailure("HistoryWriterService", "注入：磁盘写失败");
        var warning = Assert.Single(registry.HealthWarnings());
        Assert.Equal("worker_historywriterservice_circuit_open", warning.Code);
        Assert.Equal("worker-circuit-open", warning.RunbookId);
        Assert.Equal(OperationalRunbooks.UrlFor("worker-circuit-open"), warning.RunbookUrl);
        Assert.False(string.IsNullOrWhiteSpace(warning.SuggestedAction));
        Assert.Matches("^[0-9a-f]{32}$", warning.TraceId!);
        Assert.Equal(OperationalRunbooks.DiagnosticBundleUrl, warning.DiagnosticBundleUrl);
        var entry = Assert.Single(registry.Snapshot().Workers);
        Assert.Equal("worker-circuit-open", entry.RunbookId);
        Assert.Equal(warning.TraceId, entry.TraceId);
        Assert.Equal(WorkerHealthStatus.CircuitOpen, entry.Status);
    }
}

public sealed class SloAlertingApiTests(AuthorizationTests.Site site) : IClassFixture<AuthorizationTests.Site>
{
    [Fact]
    public async Task InjectedFaultProducesStructuredAlertTraceRunbookDiagnosticBundleAndStructuredHealthWarning()
    {
        var admin = await site.ClientAsync("admin");
        // 注入一条必定命中的网关积压阈值规则（同时绑定处理手册）。
        var document = await admin.GetFromJsonAsync<MetricThresholdDocument>("/api/metrics/thresholds");
        var injected = await admin.PutAsJsonAsync("/api/metrics/thresholds", new MetricThresholdUpdateRequest(document!.Revision,
            [new MetricThresholdRule("fault-gateway-backlog", "scada_gateway_pending_batches_total", "gte", 0, "critical", true,
                "注入故障：网关补传积压超阈值", "gateway-backlog")]));
        Assert.True(injected.IsSuccessStatusCode, await injected.Content.ReadAsStringAsync());

        var alerts = site.Services.GetRequiredService<MetricAlertService>();
        var evaluation = await alerts.EvaluateAsync();
        var finding = Assert.Single(evaluation.Findings, x => x.RuleId == "fault-gateway-backlog");
        Assert.Matches("^[0-9a-f]{32}$", evaluation.EvaluationTraceId!);
        Assert.Equal(evaluation.EvaluationTraceId, finding.TraceId);
        Assert.Equal("gateway-backlog", finding.RunbookId);
        Assert.Equal("/api/metrics/runbooks/gateway-backlog", finding.RunbookUrl);
        Assert.False(string.IsNullOrWhiteSpace(finding.SuggestedAction));
        Assert.Equal(OperationalRunbooks.DiagnosticBundleUrl, finding.DiagnosticBundleUrl);
        Assert.Contains("处置建议", finding.Message);
        Assert.Contains("处理手册", finding.Message);
        Assert.Equal(8, evaluation.Slos!.Count);

        var warning = Assert.Single(alerts.HealthWarnings(), x => x.Code == "metric_threshold_fault-gateway-backlog");
        Assert.Equal(evaluation.EvaluationTraceId, warning.TraceId);
        Assert.Equal("gateway-backlog", warning.RunbookId);
        Assert.Equal("/api/metrics/runbooks/gateway-backlog", warning.RunbookUrl);
        Assert.False(string.IsNullOrWhiteSpace(warning.SuggestedAction));
        Assert.Equal(OperationalRunbooks.DiagnosticBundleUrl, warning.DiagnosticBundleUrl);

        // /health 与 /api/metrics/alerts 都输出同一结构化告警与 TraceId。
        using var health = await admin.GetAsync("/api/health");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        using (var healthJson = JsonDocument.Parse(await health.Content.ReadAsStringAsync()))
        {
            var healthWarning = healthJson.RootElement.GetProperty("warnings").EnumerateArray()
                .Single(x => x.GetProperty("code").GetString() == "metric_threshold_fault-gateway-backlog");
            Assert.Equal(evaluation.EvaluationTraceId, healthWarning.GetProperty("traceId").GetString());
            Assert.Equal("/api/metrics/runbooks/gateway-backlog", healthWarning.GetProperty("runbookUrl").GetString());
            Assert.Equal(OperationalRunbooks.DiagnosticBundleUrl, healthWarning.GetProperty("diagnosticBundleUrl").GetString());
        }
        var latest = await admin.GetFromJsonAsync<MetricAlertEvaluation>("/api/metrics/alerts");
        Assert.Contains(latest!.Findings, x => x.RuleId == "fault-gateway-backlog" && x.RunbookUrl == "/api/metrics/runbooks/gateway-backlog");
        var sloReport = await admin.GetFromJsonAsync<SloReport>("/api/metrics/slos");
        Assert.Equal(8, sloReport!.Slos.Count);
        Assert.All(sloReport.Slos, x => Assert.NotEmpty(x.RelatedMetrics));
        Assert.All(sloReport.Slos, x => Assert.StartsWith("/api/metrics/runbooks/", x.RunbookUrl));

        // 处理手册接口：登录用户可读，包含具体排查步骤与诊断入口。
        var operatorA = await site.ClientAsync("opA");
        var runbookResponse = await operatorA.GetAsync("/api/metrics/runbooks/gateway-backlog");
        Assert.Equal(HttpStatusCode.OK, runbookResponse.StatusCode);
        var runbook = await runbookResponse.Content.ReadFromJsonAsync<RunbookEntry>();
        Assert.Equal("gateway-backlog", runbook!.Id);
        Assert.NotEmpty(runbook.Steps);
        var runbooks = await operatorA.GetFromJsonAsync<JsonElement>("/api/metrics/runbooks");
        Assert.True(runbooks.GetProperty("runbooks").GetArrayLength() >= 10);
        var missing = await operatorA.GetAsync("/api/metrics/runbooks/no-such-runbook");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

        // 诊断包：一次导出即包含结构化告警、TraceId、SLO 状态与处理手册，无需登库排查。
        using var diagnostics = await admin.PostAsync("/api/maintenance/diagnostics", null);
        Assert.True(diagnostics.IsSuccessStatusCode, await diagnostics.Content.ReadAsStringAsync());
        var headerTrace = Assert.Single(diagnostics.Headers.GetValues("X-Trace-Id"));
        Assert.Matches("^[0-9a-f]{32}$", headerTrace);
        await using var stream = await diagnostics.Content.ReadAsStreamAsync();
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        var names = zip.Entries.Select(x => x.FullName).ToArray();
        Assert.Contains("metric-alerts.json", names);
        Assert.Contains("metric-thresholds.json", names);
        Assert.Contains("runbooks.json", names);
        Assert.Contains("metrics.prom", names);
        using (var reader = new StreamReader(zip.GetEntry("metric-alerts.json")!.Open()))
        using (var alertsJson = JsonDocument.Parse(await reader.ReadToEndAsync()))
        {
            Assert.Equal(evaluation.EvaluationTraceId, alertsJson.RootElement.GetProperty("evaluationTraceId").GetString());
            var bundled = alertsJson.RootElement.GetProperty("findings").EnumerateArray()
                .Single(x => x.GetProperty("ruleId").GetString() == "fault-gateway-backlog");
            Assert.Equal("/api/metrics/runbooks/gateway-backlog", bundled.GetProperty("runbookUrl").GetString());
            Assert.False(string.IsNullOrWhiteSpace(bundled.GetProperty("suggestedAction").GetString()));
            Assert.Equal(8, alertsJson.RootElement.GetProperty("slos").GetArrayLength());
        }
        using (var reader = new StreamReader(zip.GetEntry("runbooks.json")!.Open()))
        {
            var text = await reader.ReadToEndAsync();
            Assert.Contains("gateway-backlog", text);
            Assert.Contains("scada_gateway_pending_batches_total", text);
            Assert.Contains("/api/metrics/runbooks/", text);
        }
        using (var reader = new StreamReader(zip.GetEntry("metrics.prom")!.Open()))
        {
            var prom = await reader.ReadToEndAsync();
            foreach (var metric in new[]
            {
                "scada_slo_device_online_ratio", "scada_slo_collection_timeout_rate",
                "scada_slo_history_write_latency_ms", "scada_slo_alarm_ack_delay_seconds",
                "scada_slo_control_success_rate"
            })
                Assert.Contains(metric, prom);
            Assert.Matches(@"scada_slo_collection_timeout_rate (NaN|-?\d)", prom); // 无采集样本时为 NaN，不伪造 0
        }
    }
}
