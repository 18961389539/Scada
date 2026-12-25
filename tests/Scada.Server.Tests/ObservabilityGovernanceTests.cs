using System.IO.Compression;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Scada.Collector.Observability;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Observability;
using Scada.Core.Options;
using Scada.Data;
using Scada.Server.Services;

namespace Scada.Server.Tests;

public sealed class ObservabilityMetricRuleTests
{
    [Fact]
    public void ControlMetricsClassifySuccessFailureRejectDuplicateInterlockAndTimeout()
    {
        var before = ScadaMetrics.SnapshotControl();
        ScadaMetrics.RecordControl(true, GatewayCommandOutcome.Confirmed, false, false, null, "ok", 20);
        ScadaMetrics.RecordControl(false, GatewayCommandOutcome.Failed, false, false, null, "设备超时", 30);
        ScadaMetrics.RecordControl(false, GatewayCommandOutcome.NotSent, false, true, "permit.condition", "联锁不满足", 2);
        ScadaMetrics.RecordControl(false, GatewayCommandOutcome.NotSent, false, false, "control.approval_duplicate", "重复", 1);
        var after = ScadaMetrics.SnapshotControl();
        Assert.Equal(before.Requests + 4, after.Requests);
        Assert.Equal(before.Succeeded + 1, after.Succeeded);
        Assert.Equal(before.Failed + 1, after.Failed);
        Assert.Equal(before.Rejected + 2, after.Rejected);
        Assert.Equal(before.InterlockFailures + 1, after.InterlockFailures);
        Assert.Equal(before.DeviceTimeouts + 1, after.DeviceTimeouts);
        Assert.Equal(before.DuplicateCommands + 1, after.DuplicateCommands);
        Assert.True(after.AverageResponseMs > 0);
    }

    [Fact]
    public void ThresholdEvaluatorSupportsComparatorsLabelsAndDisabledRules()
    {
        const string text = "# HELP scada_up 服务存活\nscada_up 1\nscada_history_spool_pending_bytes 300\nscada_device_cycle_ms{device_id=\"7\",device=\"PLC\"} 25\n";
        var rules = new[]
        {
            new MetricThresholdRule("spool", "scada_history_spool_pending_bytes", "gt", 256, "warning", true, "暂存积压"),
            new MetricThresholdRule("slow", "scada_device_cycle_ms", "gte", 20, "critical", true),
            new MetricThresholdRule("disabled", "scada_up", "eq", 1, "warning", false)
        };
        var result = MetricAlertService.EvaluateText(text, rules, 1234, 3);
        Assert.Equal(3, result.Samples);
        Assert.Equal(2, result.Findings.Count);
        Assert.Contains(result.Findings, x => x.RuleId == "spool" && x.Value == 300);
        var labeled = Assert.Single(result.Findings, x => x.RuleId == "slow");
        Assert.Contains("device_id=\"7\"", labeled.Labels);
        Assert.Contains("≥", labeled.Message);
        Assert.DoesNotContain(result.Findings, x => x.RuleId == "disabled");
    }

    [Fact]
    public async Task ThresholdStoreValidatesRulesAndRejectsStaleRevision()
    {
        var root = Path.Combine(Path.GetTempPath(), "scada-metric-rules-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var store = new MetricThresholdStore(Options.Create(new ScadaSettings { ConfigDbPath = Path.Combine(root, "config.db") }));
            var initial = await store.LoadAsync();
            var rules = new[] { new MetricThresholdRule("slow", "scada_device_cycle_ms", "gt", 1000, "warning", true, "慢采集") };
            var saved = await store.SaveAsync(initial.Revision, rules, "tester");
            Assert.Equal(initial.Revision + 1, saved.Revision);
            var conflict = await Assert.ThrowsAsync<MetricThresholdException>(() => store.SaveAsync(initial.Revision, rules, "tester"));
            Assert.Equal(409, conflict.StatusCode);
            var invalid = await Assert.ThrowsAsync<MetricThresholdException>(() => store.SaveAsync(saved.Revision,
                [new("bad", "not_a_metric", "gt", 1)], "tester"));
            Assert.Equal(400, invalid.StatusCode);
        }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } }
    }

    [Fact]
    public void CollectorReliabilityAndSignalRMetricsExposeRequiredCounters()
    {
        var beforeCollector = CollectorMetrics.SnapshotReliability().Single(x => x.Protocol == nameof(ProtocolType.BacnetIp));
        CollectorMetrics.Polled(ProtocolType.BacnetIp, 12, 0);
        CollectorMetrics.PollFailed(ProtocolType.BacnetIp, CollectorErrorKind.Timeout);
        CollectorMetrics.PointsLost(ProtocolType.BacnetIp, 5);
        CollectorMetrics.Commanded(ProtocolType.BacnetIp, nameof(GatewayCommandOutcome.Confirmed), 25);
        var afterCollector = CollectorMetrics.SnapshotReliability().Single(x => x.Protocol == nameof(ProtocolType.BacnetIp));
        Assert.True(afterCollector.Polls >= beforeCollector.Polls + 1);
        Assert.True(afterCollector.PollFailures >= beforeCollector.PollFailures + 1);
        Assert.True(afterCollector.LostPoints >= beforeCollector.LostPoints + 5);
        Assert.True(afterCollector.Commands >= beforeCollector.Commands + 1);
        Assert.True(afterCollector.WriteDurationCount >= beforeCollector.WriteDurationCount + 1);
        Assert.True(afterCollector.ReadFailureRate > 0);

        var signalRBefore = ScadaMetrics.SnapshotSignalR();
        ScadaMetrics.SignalRMessage(inbound: true, 2);
        ScadaMetrics.SignalRMessage(inbound: false, 3);
        var signalRAfter = ScadaMetrics.SnapshotSignalR();
        Assert.Equal(signalRBefore.Inbound + 2, signalRAfter.Inbound);
        Assert.Equal(signalRBefore.Outbound + 3, signalRAfter.Outbound);
    }
}

public sealed class ObservabilityApiTests(ControlTests.ControlSite site) : IClassFixture<ControlTests.ControlSite>
{
    [Fact]
    public async Task EveryRequestCarriesTraceIdAndErrorBodyMatchesHeader()
    {
        var anonymous = site.CreateClient();
        using var live = await anonymous.GetAsync("/health/live");
        var liveTrace = Assert.Single(live.Headers.GetValues("X-Trace-Id"));
        Assert.Matches("^[0-9a-f]{32}$", liveTrace);

        var admin = await site.ClientAsync("admin");
        using var missing = await admin.GetAsync("/api/observability-missing-endpoint");
        var errorTrace = Assert.Single(missing.Headers.GetValues("X-Trace-Id"));
        using var json = JsonDocument.Parse(await missing.Content.ReadAsStringAsync());
        Assert.Equal(errorTrace, json.RootElement.GetProperty("traceId").GetString());
    }

    [Fact]
    public async Task MetricThresholdsAreEditableAuditedAndProduceHealthWarnings()
    {
        var admin = await site.ClientAsync("admin");
        var document = await admin.GetFromJsonAsync<MetricThresholdDocument>("/api/metrics/thresholds");
        Assert.NotNull(document);
        var updated = await admin.PutAsJsonAsync("/api/metrics/thresholds", new MetricThresholdUpdateRequest(document!.Revision,
            [new MetricThresholdRule("up-sentinel", "scada_up", "eq", 1, "critical", true, "测试指标规则")]));
        Assert.True(updated.IsSuccessStatusCode, await updated.Content.ReadAsStringAsync());
        var saved = await updated.Content.ReadFromJsonAsync<MetricThresholdDocument>();
        Assert.Equal(document.Revision + 1, saved!.Revision);
        var alerts = site.Services.GetRequiredService<MetricAlertService>();
        var evaluation = await alerts.EvaluateAsync();
        Assert.Contains(evaluation.Findings, x => x.RuleId == "up-sentinel");
        Assert.Contains(alerts.HealthWarnings(), x => x.Code == "metric_threshold_up-sentinel");
        var latest = await admin.GetFromJsonAsync<MetricAlertEvaluation>("/api/metrics/alerts");
        Assert.Contains(latest!.Findings, x => x.RuleId == "up-sentinel");
        await using var runtime = await site.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>().CreateDbContextAsync();
        Assert.True(await runtime.OperationLogs.AnyAsync(x => x.TargetType == "MetricThreshold" && x.Action.StartsWith("更新指标告警阈值")));
    }

    [Fact]
    public async Task DiagnosticBundleContainsMetricsThresholdsAlertsAndHistoryGaps()
    {
        var admin = await site.ClientAsync("admin");
        using var response = await admin.PostAsync("/api/maintenance/diagnostics", null);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        Assert.True(response.Headers.Contains("X-Trace-Id"));
        await using var stream = await response.Content.ReadAsStreamAsync();
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        var names = zip.Entries.Select(x => x.FullName).ToArray();
        foreach (var expected in new[] { "manifest.json", "health.json", "metrics.prom", "metric-thresholds.json", "metric-alerts.json", "history-gaps.json" })
            Assert.Contains(expected, names);
        using var reader = new StreamReader(zip.GetEntry("metrics.prom")!.Open());
        var metrics = await reader.ReadToEndAsync();
        Assert.Contains("scada_control_requests_total", metrics);
        Assert.Contains("scada_process_cpu_usage_ratio", metrics);
        Assert.Contains("scada_signalr_connections", metrics);
    }
}
