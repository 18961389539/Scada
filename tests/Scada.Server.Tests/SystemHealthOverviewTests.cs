using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data;
using Scada.Server.Health;
using Scada.Server.Localization;

namespace Scada.Server.Tests;

public sealed class SystemHealthOverviewServiceTests
{
    private static SystemHealthOverviewService Create(ScadaSettings settings, params ISystemHealthProbe[] probes) =>
        new(probes, Options.Create(settings));

    private sealed class DelegateProbe(string module, Func<SystemHealthProbeContext, CancellationToken, Task<SystemHealthModule>> collect) : ISystemHealthProbe
    {
        public string Module { get; } = module;
        public Task<SystemHealthModule> CollectAsync(SystemHealthProbeContext context, CancellationToken cancellationToken) => collect(context, cancellationToken);
    }

    private static SystemHealthModule Module(string module, string status, params SystemHealthMetric[] metrics) =>
        new(module, status, 0, 0, false, "", metrics, []);

    [Fact]
    public async Task TimedOutAndFailingProbesDoNotBlockOtherModules()
    {
        var settings = new ScadaSettings { SystemHealthRefreshSeconds = 12, SystemHealthModuleTimeoutMs = 100 };
        var service = Create(settings,
            new DelegateProbe("tags", (_, _) => throw new InvalidOperationException("probe boom")),
            new DelegateProbe("devices", async (_, _) =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, CancellationToken.None);
                throw new UnreachableException();
            }),
            new DelegateProbe("service", (_, _) => Task.FromResult(Module("service", SystemHealthStatuses.Ok,
                new SystemHealthMetric("cpuPercent", SystemHealthMetricKinds.Percent, 1.5)))));

        var watch = Stopwatch.StartNew();
        var overview = await service.CollectAsync(includeSensitive: true);
        watch.Stop();

        Assert.True(watch.ElapsedMilliseconds < 3000, $"aggregate took {watch.ElapsedMilliseconds}ms");
        Assert.Equal(12, overview.RefreshIntervalSeconds);
        Assert.Equal(100, overview.ModuleTimeoutMs);
        Assert.False(overview.Redacted);
        Assert.Equal("system", overview.ViewerScope);
        Assert.Equal(SystemHealthStatuses.Error, overview.Status);
        Assert.Equal(["service", "devices", "tags"], overview.Modules.Select(x => x.Module).ToArray());

        var ok = overview.Modules[0];
        Assert.Equal(SystemHealthStatuses.Ok, ok.Status);
        Assert.True(ok.SampledAt > 0);
        Assert.False(ok.TimedOut);
        Assert.Single(ok.Metrics);
        Assert.Equal(1.5, ok.Metrics[0].Value);

        var timeout = overview.Modules[1];
        Assert.Equal(SystemHealthStatuses.Timeout, timeout.Status);
        Assert.True(timeout.TimedOut);
        Assert.True(timeout.SampledAt > 0);
        Assert.InRange(timeout.DurationMs, 80, 3000);
        var timeoutIssue = Assert.Single(timeout.Issues);
        Assert.Equal("devices_timeout", timeoutIssue.Code);
        Assert.Equal(SystemHealthSeverities.Error, timeoutIssue.Severity);
        Assert.False(string.IsNullOrWhiteSpace(timeoutIssue.Cause));
        Assert.False(string.IsNullOrWhiteSpace(timeoutIssue.Impact));
        Assert.False(string.IsNullOrWhiteSpace(timeoutIssue.Suggestion));
        Assert.Equal("/system?tab=health", timeoutIssue.DetailPath);
        Assert.True(timeoutIssue.DetectedAt > 0);
        Assert.NotNull(timeoutIssue.DiagnosticDetail);

        var failed = overview.Modules[2];
        Assert.Equal(SystemHealthStatuses.Error, failed.Status);
        Assert.False(failed.TimedOut);
        var failIssue = Assert.Single(failed.Issues);
        Assert.Equal("tags_failed", failIssue.Code);
        Assert.Contains("probe boom", failIssue.DiagnosticDetail);

        Assert.Equal(2, overview.Issues.Count);
        Assert.All(overview.Issues, issue => Assert.False(string.IsNullOrWhiteSpace(issue.Title)));
    }

    [Fact]
    public async Task RestrictedOverviewStripsDiagnosticDetailButKeepsRemediationFields()
    {
        var settings = new ScadaSettings { SystemHealthModuleTimeoutMs = 500 };
        var service = Create(settings, new DelegateProbe("database", (ctx, _) =>
        {
            var issue = new SystemHealthIssue("database_disk_low", "database", SystemHealthSeverities.Warning,
                "title", "cause", "impact", "suggestion", "/trends", ctx.NowMs, ctx.IncludeSensitive ? "root=/secret/path" : null);
            return Task.FromResult(new SystemHealthModule("database", SystemHealthStatuses.Warning, 0, 0, false, "/trends", [], [issue]));
        }));

        var restricted = await service.CollectAsync(includeSensitive: false);
        Assert.True(restricted.Redacted);
        Assert.Equal("restricted", restricted.ViewerScope);
        var issue = Assert.Single(restricted.Issues);
        Assert.Null(issue.DiagnosticDetail);
        Assert.Equal("cause", issue.Cause);
        Assert.Equal("impact", issue.Impact);
        Assert.Equal("suggestion", issue.Suggestion);
        Assert.Equal("/trends", issue.DetailPath);

        var full = await service.CollectAsync(includeSensitive: true);
        Assert.Equal("root=/secret/path", Assert.Single(full.Issues).DiagnosticDetail);
    }

    [Fact]
    public async Task OverallStatusAggregatesWarningAndOrdering()
    {
        var service = Create(new ScadaSettings { SystemHealthModuleTimeoutMs = 500 },
            new DelegateProbe("gateway", (_, _) => Task.FromResult(new SystemHealthModule("gateway", SystemHealthStatuses.Ok, 0, 0, false, "/config/gateways", [], []))),
            new DelegateProbe("alarms", (ctx, _) => Task.FromResult(new SystemHealthModule("alarms", SystemHealthStatuses.Ok, 0, 0, false, "/alarms", [],
                [new SystemHealthIssue("alarms_unacknowledged", "alarms", SystemHealthSeverities.Warning, "t", "c", "i", "s", "/alarms", ctx.NowMs)]))));

        var overview = await service.CollectAsync(includeSensitive: false);
        Assert.Equal(SystemHealthStatuses.Warning, overview.Status);
        Assert.Equal(["alarms", "gateway"], overview.Modules.Select(x => x.Module).ToArray());
        Assert.Equal(SystemHealthStatuses.Warning, overview.Modules[0].Status);
        Assert.Equal("/alarms", overview.Modules[0].DetailPath);
        Assert.Equal("/config/gateways", overview.Modules[1].DetailPath);
    }

    [Theory]
    [InlineData("database", true, "/ops")]
    [InlineData("database", false, "/trends")]
    [InlineData("notifications", true, "/config/notifications?tab=failed")]
    [InlineData("notifications", false, "/alarms")]
    [InlineData("gateway", true, "/config/gateways")]
    [InlineData("gateway", false, "/overview")]
    [InlineData("audit", true, "/system?tab=logs")]
    [InlineData("audit", false, "/overview")]
    public void DefaultDetailPathsRespectViewerScope(string module, bool includeSensitive, string expected) =>
        Assert.Equal(expected, SystemHealthOverviewService.DefaultDetailPath(module, includeSensitive));

    [Fact]
    public void HealthIssueMessagesHaveEnglishTranslations()
    {
        Assert.Equal("Module query timed out", Localizer.T(SystemHealthIssueTexts.TimeoutTitle, Localizer.EnUs));
        Assert.Equal("Insufficient disk space for the database", Localizer.T(SystemHealthIssueTexts.DatabaseDiskLowTitle, Localizer.EnUs));
        Assert.Equal("Acquisition gateway is offline", Localizer.T(SystemHealthIssueTexts.GatewayOfflineTitle, Localizer.EnUs));
    }
}

public sealed class SystemHealthOverviewApiTests : IAsyncLifetime
{
    private readonly AuthorizationTests.Site _site = new();

    public Task InitializeAsync() => _site.InitializeAsync();

    public Task DisposeAsync() => _site.DisposeAsync();

    private static readonly string[] ExpectedModules =
        ["service", "devices", "tags", "history", "database", "alarms", "notifications", "control", "audit", "gateway"];

    [Fact]
    public async Task OverviewRequiresLoginAndRedactsSensitiveDataForOperators()
    {
        using var anonymous = _site.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/system-health/overview")).StatusCode);

        using var admin = await _site.ClientAsync("admin", "admin123");
        var adminResponse = await admin.GetAsync("/api/system-health/overview");
        Assert.Equal(HttpStatusCode.OK, adminResponse.StatusCode);
        var adminJson = await adminResponse.Content.ReadAsStringAsync();
        using var adminDoc = JsonDocument.Parse(adminJson);
        var adminRoot = adminDoc.RootElement;
        Assert.False(adminRoot.GetProperty("redacted").GetBoolean());
        Assert.Equal("system", adminRoot.GetProperty("viewerScope").GetString());
        Assert.Equal(5, adminRoot.GetProperty("refreshIntervalSeconds").GetInt32());
        Assert.Equal(2000, adminRoot.GetProperty("moduleTimeoutMs").GetInt32());
        Assert.Equal(ExpectedModules, adminRoot.GetProperty("modules").EnumerateArray().Select(x => x.GetProperty("module").GetString()!).ToArray());
        var generatedAt = adminRoot.GetProperty("generatedAt").GetInt64();
        Assert.True(generatedAt > 0);
        foreach (var module in adminRoot.GetProperty("modules").EnumerateArray())
        {
            Assert.True(module.GetProperty("sampledAt").GetInt64() > 0, $"{module.GetProperty("module").GetString()} missing sampledAt");
            Assert.True(module.GetProperty("durationMs").GetInt64() >= 0);
            Assert.False(module.GetProperty("timedOut").GetBoolean(), $"{module.GetProperty("module").GetString()} timed out");
            Assert.False(string.IsNullOrWhiteSpace(module.GetProperty("detailPath").GetString()));
            Assert.True(module.TryGetProperty("metrics", out _));
            Assert.True(module.TryGetProperty("issues", out _));
        }

        var settings = _site.Services.GetRequiredService<IOptions<ScadaSettings>>().Value;
        var configDbPath = Path.GetFullPath(settings.ConfigDbPath);
        var database = adminRoot.GetProperty("modules").EnumerateArray().Single(x => x.GetProperty("module").GetString() == "database");
        var adminMetricKeys = database.GetProperty("metrics").EnumerateArray().Select(x => x.GetProperty("key").GetString()!).ToArray();
        Assert.Contains("writeLatencyMs", adminMetricKeys);
        Assert.Contains("lockWaitMs", adminMetricKeys);
        Assert.Contains("configDbPath", adminMetricKeys);
        var configDbMetric = database.GetProperty("metrics").EnumerateArray().Single(x => x.GetProperty("key").GetString() == "configDbPath");
        Assert.Equal(configDbPath, configDbMetric.GetProperty("text").GetString());

        using var opA = await _site.ClientAsync("opA");
        var opResponse = await opA.GetAsync("/api/system-health/overview");
        Assert.Equal(HttpStatusCode.OK, opResponse.StatusCode);
        var opJson = await opResponse.Content.ReadAsStringAsync();
        using var opDoc = JsonDocument.Parse(opJson);
        var opRoot = opDoc.RootElement;
        Assert.True(opRoot.GetProperty("redacted").GetBoolean());
        Assert.Equal("restricted", opRoot.GetProperty("viewerScope").GetString());
        Assert.Equal(ExpectedModules, opRoot.GetProperty("modules").EnumerateArray().Select(x => x.GetProperty("module").GetString()!).ToArray());
        var opDecoded = opJson.Replace("\\\\", "\\");
        Assert.DoesNotContain(configDbPath, opDecoded, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Path.GetFullPath(settings.HistoryRoot), opDecoded, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("configDbPath", opJson, StringComparison.OrdinalIgnoreCase);
        var opDatabase = opRoot.GetProperty("modules").EnumerateArray().Single(x => x.GetProperty("module").GetString() == "database");
        Assert.DoesNotContain("configDbPath", opDatabase.GetProperty("metrics").EnumerateArray().Select(x => x.GetProperty("key").GetString()!));
        foreach (var issue in opRoot.GetProperty("issues").EnumerateArray())
        {
            Assert.False(issue.TryGetProperty("diagnosticDetail", out var detail) && detail.ValueKind == JsonValueKind.String,
                $"operator saw diagnosticDetail for {issue.GetProperty("code").GetString()}");
        }
    }

    [Fact]
    public async Task ExportReturnsDiagnosticReportInBothScopes()
    {
        using var admin = await _site.ClientAsync("admin", "admin123");
        var adminResponse = await admin.GetAsync("/api/system-health/export");
        Assert.Equal(HttpStatusCode.OK, adminResponse.StatusCode);
        Assert.Contains("attachment", adminResponse.Content.Headers.ContentDisposition?.ToString() ?? "");
        Assert.Contains("system-health-", adminResponse.Content.Headers.ContentDisposition?.FileName ?? adminResponse.Content.Headers.ContentDisposition?.ToString() ?? "");
        var adminBody = await adminResponse.Content.ReadAsStringAsync();
        using var adminDoc = JsonDocument.Parse(adminBody);
        Assert.Equal(1, adminDoc.RootElement.GetProperty("reportVersion").GetInt32());
        Assert.True(adminDoc.RootElement.GetProperty("exportedAt").GetInt64() > 0);
        Assert.False(adminDoc.RootElement.GetProperty("redacted").GetBoolean());
        Assert.Equal(ExpectedModules, adminDoc.RootElement.GetProperty("overview").GetProperty("modules").EnumerateArray().Select(x => x.GetProperty("module").GetString()!).ToArray());

        using var opA = await _site.ClientAsync("opA");
        var opResponse = await opA.GetAsync("/api/system-health/export");
        Assert.Equal(HttpStatusCode.OK, opResponse.StatusCode);
        var opBody = await opResponse.Content.ReadAsStringAsync();
        using var opDoc = JsonDocument.Parse(opBody);
        Assert.True(opDoc.RootElement.GetProperty("redacted").GetBoolean());
        Assert.Equal("restricted", opDoc.RootElement.GetProperty("viewerScope").GetString());
        var settings = _site.Services.GetRequiredService<IOptions<ScadaSettings>>().Value;
        Assert.DoesNotContain(Path.GetFullPath(settings.ConfigDbPath), opBody.Replace("\\\\", "\\"), StringComparison.OrdinalIgnoreCase);
    }
}