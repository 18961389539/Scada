using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data;
using Scada.Engine.History;
using Scada.Engine.Reports;
using Scada.Server.Reports;
using HistoryValue = Scada.Core.Models.HistoryValue;

namespace Scada.Server.Tests;

// 可控慢查询历史库：用于验证取消长报表时查询与临时文件及时释放。
public sealed class SlowReportSite : AuthorizationTests.Site
{
    public static volatile bool Slow;
    public static int QueryStarted;

    protected override void ConfigureServices(IServiceCollection services)
    {
        services.RemoveAll<IHistoryStore>();
        services.AddSingleton<IHistoryStore>(sp => new SlowHistoryStore(sp.GetRequiredService<HistoryStore>()));
    }
}

internal sealed class SlowHistoryStore(HistoryStore inner) : IHistoryStore
{
    private async Task<T> SlowAsync<T>(Func<Task<T>> action, CancellationToken ct)
    {
        if (!SlowReportSite.Slow) return await action();
        Interlocked.Increment(ref SlowReportSite.QueryStarted);
        await Task.Delay(TimeSpan.FromSeconds(30), ct);
        return await action();
    }

    public Task WriteRawAsync(IReadOnlyCollection<HistoryValue> values, CancellationToken cancellationToken) => inner.WriteRawAsync(values, cancellationToken);
    public Task<IReadOnlyList<HistorySeries>> QueryRawAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) =>
        SlowAsync(() => inner.QueryRawAsync(tagIds, from, to, cancellationToken), cancellationToken);
    public Task WriteAggregate5MinAsync(IReadOnlyCollection<AggregateValue> values, CancellationToken cancellationToken) => inner.WriteAggregate5MinAsync(values, cancellationToken);
    public Task WriteAggregateHourAsync(IReadOnlyCollection<AggregateValue> values, CancellationToken cancellationToken) => inner.WriteAggregateHourAsync(values, cancellationToken);
    public Task<IReadOnlyList<HistorySeries>> QueryAggregate5MinAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) =>
        SlowAsync(() => inner.QueryAggregate5MinAsync(tagIds, from, to, cancellationToken), cancellationToken);
    public Task<IReadOnlyList<HistorySeries>> QueryAggregateHourAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) =>
        SlowAsync(() => inner.QueryAggregateHourAsync(tagIds, from, to, cancellationToken), cancellationToken);
    public Task<IReadOnlyList<AggregateValue>> QueryRawAggregatesAsync(long from, long to, CancellationToken cancellationToken) =>
        SlowAsync(() => inner.QueryRawAggregatesAsync(from, to, cancellationToken), cancellationToken);
    public Task<IReadOnlyList<AggregateValue>> Query5MinAggregatesAsync(long from, long to, CancellationToken cancellationToken) =>
        SlowAsync(() => inner.Query5MinAggregatesAsync(from, to, cancellationToken), cancellationToken);
    public Task<IReadOnlyList<AggregatePoint>> QueryHourAggregatePointsAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) =>
        SlowAsync(() => inner.QueryHourAggregatePointsAsync(tagIds, from, to, cancellationToken), cancellationToken);
    public Task<IReadOnlyList<AggregatePoint>> QueryAggregatePointsAsync(IReadOnlyCollection<int> tagIds, long from, long to, HistoryResolution resolution, CancellationToken cancellationToken) =>
        SlowAsync(() => inner.QueryAggregatePointsAsync(tagIds, from, to, resolution, cancellationToken), cancellationToken);
    public Task<long?> GetAggregateUpdatedTsAsync(IReadOnlyCollection<int> tagIds, long from, long to, HistoryResolution resolution, CancellationToken cancellationToken) =>
        inner.GetAggregateUpdatedTsAsync(tagIds, from, to, resolution, cancellationToken);
}

[Collection("report-archive")]
public sealed class ReportRevisionTests : IClassFixture<SlowReportSite>
{
    private readonly SlowReportSite _site;
    public ReportRevisionTests(SlowReportSite site) => _site = site;
    private IDbContextFactory<ConfigDbContext> Factory() => _site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
    private IDbContextFactory<RuntimeDbContext> Runtime() => _site.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();
    private IHistoryStore History() => _site.Services.GetRequiredService<IHistoryStore>();

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static object Sign(string step, string decision = "approved", string reason = "数据核对无误") =>
        new { step, decision, reason, password = "secret123" };

    private async Task<JsonElement> CreateTemplate(HttpClient cfg, string name)
    {
        return await Json(await cfg.PostAsJsonAsync("/api/report-templates", new
        {
            name, period = "Day", areaId = _site.AreaA, scheduleEnabled = false,
            columns = new object[]
            {
                new { key = "total", title = "累计量", kind = "TagSum", tagId = _site.TagA, factor = 1, decimals = 2 }
            }
        }));
    }

    private async Task WaitJobAsync(HttpClient client, long jobId, string expected, int timeoutMs = 15000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        JsonElement job = default;
        while (Environment.TickCount64 < deadline)
        {
            job = await Json(await client.GetAsync($"/api/report-jobs/{jobId}"));
            if (job.GetProperty("status").GetString() == expected) return;
            await Task.Delay(50);
        }
        Assert.Fail($"作业 #{jobId} 未在 {timeoutMs}ms 内变为 {expected}，最后状态：{job}");
    }

    [Fact]
    public async Task RevisionAfterBackfillKeepsOriginalAndRequiresIndependentApproval()
    {
        var cfg = await _site.ClientAsync("cfgA");
        var op = await _site.ClientAsync("opA");
        var archive = _site.Services.GetRequiredService<ReportArchiveService>();
        var day = ReportPeriods.ToUtc(new DateTime(2026, 9, 1, 0, 0, 0), archive.Zone);
        const long hour = 3_600_000;
        var initial = Enumerable.Range(0, 24)
            .Select(h => new HistoryValue(_site.TagA, day + h * hour + 10 * 60_000, 10, TagQuality.Good)).ToList();
        await History().WriteRawAsync(initial, default);

        var template = await CreateTemplate(cfg, "修订日报" + Guid.NewGuid().ToString("N")[..4]);
        var templateId = template.GetProperty("id").GetInt32();
        var generated = await Json(await cfg.PostAsJsonAsync($"/api/report-templates/{templateId}/generate", new { at = day + 12 * hour }));
        var runId = generated.GetProperty("id").GetInt64();
        Assert.Equal(1, generated.GetProperty("templateRevision").GetInt32());
        Assert.True(generated.GetProperty("dataCutoffTs").GetInt64() > 0);
        Assert.True(generated.GetProperty("gapDurationMs").GetInt64() >= 0);
        Assert.True(generated.GetProperty("aggregationProgress").GetDouble() > 0);
        Assert.True(generated.GetProperty("calendarVersion").GetInt64() >= 0);

        var approvalsUrl = $"/api/report-runs/{runId}/approvals";
        await Json(await op.PostAsJsonAsync(approvalsUrl, Sign("review")));
        await Json(await cfg.PostAsJsonAsync(approvalsUrl, Sign("approve", reason: "首次批准")));
        var originalVerify = await Json(await op.GetAsync($"/api/report-runs/{runId}/verify"));
        Assert.True(originalVerify.GetProperty("ok").GetBoolean());
        Assert.Equal("approved", originalVerify.GetProperty("status").GetString());

        // 补传 20 条迟到样本：落在 08 时窗口内，累计量随之变化。
        var backfill = Enumerable.Range(0, 20)
            .Select(i => new HistoryValue(_site.TagA, day + 8 * hour + 20 * 60_000 + i * 2 * 60_000, 100, TagQuality.Good)).ToList();
        await History().WriteRawAsync(backfill, default);

        var preview = await Json(await op.PostAsJsonAsync($"/api/report-runs/{runId}/revision-preview", new { reason = "补传 20 条迟到样本" }));
        Assert.True(preview.GetProperty("hasChanges").GetBoolean());
        Assert.True(preview.GetProperty("changedRowCount").GetInt32() > 0);
        Assert.True(preview.GetProperty("changedCellCount").GetInt32() > 0);
        var changes = preview.GetProperty("changes").EnumerateArray().ToList();
        Assert.NotEmpty(changes);
        Assert.All(changes, change =>
        {
            Assert.Equal("补传 20 条迟到样本", change.GetProperty("reason").GetString());
            Assert.False(string.IsNullOrWhiteSpace(change.GetProperty("rowLabel").GetString()));
            Assert.Equal("total", change.GetProperty("columnKey").GetString());
        });
        Assert.Contains(changes, change => change.GetProperty("delta").ValueKind == JsonValueKind.Number && Math.Abs(change.GetProperty("delta").GetDouble()) > 0);
        Assert.True(preview.GetProperty("totalAbsDelta").GetDouble() > 0);
        Assert.True(preview.GetProperty("currentGapDurationMs").GetInt64() >= 0);

        // 修订理由必填。
        Assert.Equal(HttpStatusCode.BadRequest, (await cfg.PostAsJsonAsync($"/api/report-runs/{runId}/revisions", new { reason = "  " })).StatusCode);

        var revisionResponse = await cfg.PostAsJsonAsync($"/api/report-runs/{runId}/revisions", new { reason = "补传 20 条迟到样本" });
        Assert.Equal(HttpStatusCode.Created, revisionResponse.StatusCode);
        var revision = await revisionResponse.Content.ReadFromJsonAsync<JsonElement>();
        var revisionId = revision.GetProperty("runId").GetInt64();
        Assert.NotEqual(runId, revisionId);
        Assert.Equal(2, revision.GetProperty("version").GetInt32());
        var revisionRun = revision.GetProperty("run");
        Assert.Equal(runId, revisionRun.GetProperty("revisionOfRunId").GetInt64());
        Assert.Equal("补传 20 条迟到样本", revisionRun.GetProperty("revisionReason").GetString());
        Assert.True(revisionRun.GetProperty("isRevision").GetBoolean());
        Assert.True(revision.GetProperty("diff").GetProperty("hasChanges").GetBoolean());
        Assert.NotEqual(generated.GetProperty("xlsxSha256").GetString(), revisionRun.GetProperty("xlsxSha256").GetString());

        // 原版文件、签名与签批保持不变且仍可验证。
        var originalAfter = await Json(await op.GetAsync($"/api/report-runs/{runId}/verify"));
        Assert.True(originalAfter.GetProperty("ok").GetBoolean());
        Assert.Equal("approved", originalAfter.GetProperty("status").GetString());
        Assert.Equal(2, originalAfter.GetProperty("approvals").GetArrayLength());
        Assert.Equal(HttpStatusCode.OK, (await op.GetAsync($"/api/report-runs/{runId}/download?format=xlsx")).StatusCode);

        // 修订版需独立审核与批准，不继承原签批。
        var revisionApprovals = await Json(await op.GetAsync($"/api/report-runs/{revisionId}/approvals"));
        Assert.Equal("none", revisionApprovals.GetProperty("status").GetString());
        Assert.Empty(revisionApprovals.GetProperty("items").EnumerateArray());
        var revisionVerify = await Json(await op.GetAsync($"/api/report-runs/{revisionId}/verify"));
        Assert.True(revisionVerify.GetProperty("ok").GetBoolean());
        Assert.Equal("none", revisionVerify.GetProperty("status").GetString());
        await Json(await op.PostAsJsonAsync($"/api/report-runs/{revisionId}/approvals", Sign("review", reason: "复核修订")));
        var approvedRevision = await Json(await cfg.PostAsJsonAsync($"/api/report-runs/{revisionId}/approvals", Sign("approve", reason: "同意修订")));
        Assert.Equal("approved", approvedRevision.GetProperty("status").GetString());
        Assert.Equal("approved", (await Json(await op.GetAsync($"/api/report-runs/{runId}/verify"))).GetProperty("status").GetString());

        // 修订差异可按 run 查询，包含变更行、差额与理由。
        var storedDiff = await Json(await op.GetAsync($"/api/report-runs/{revisionId}/diff"));
        Assert.True(storedDiff.GetProperty("hasChanges").GetBoolean());
        Assert.Equal("补传 20 条迟到样本", storedDiff.GetProperty("reason").GetString());
        Assert.NotEmpty(storedDiff.GetProperty("changes").EnumerateArray());
        Assert.NotEmpty(storedDiff.GetProperty("rows").EnumerateArray());
    }

    [Fact]
    public async Task RegeneratingApprovedReportAfterBackfillCreatesRevisionAutomatically()
    {
        var cfg = await _site.ClientAsync("cfgA");
        var op = await _site.ClientAsync("opA");
        var archive = _site.Services.GetRequiredService<ReportArchiveService>();
        var day = ReportPeriods.ToUtc(new DateTime(2026, 9, 2, 0, 0, 0), archive.Zone);
        const long hour = 3_600_000;
        await History().WriteRawAsync(Enumerable.Range(0, 24)
            .Select(h => new HistoryValue(_site.TagA, day + h * hour + 10 * 60_000, 5, TagQuality.Good)).ToList(), default);
        var template = await CreateTemplate(cfg, "自动修订日报" + Guid.NewGuid().ToString("N")[..4]);
        var templateId = template.GetProperty("id").GetInt32();
        var v1 = await Json(await cfg.PostAsJsonAsync($"/api/report-templates/{templateId}/generate", new { at = day + 12 * hour }));
        var v1Id = v1.GetProperty("id").GetInt64();
        await Json(await op.PostAsJsonAsync($"/api/report-runs/{v1Id}/approvals", Sign("review")));
        await Json(await cfg.PostAsJsonAsync($"/api/report-runs/{v1Id}/approvals", Sign("approve")));
        await History().WriteRawAsync(Enumerable.Range(0, 20)
            .Select(i => new HistoryValue(_site.TagA, day + 9 * hour + 5 * 60_000 + i * 2 * 60_000, 50, TagQuality.Good)).ToList(), default);
        var regenerated = await Json(await cfg.PostAsJsonAsync($"/api/report-templates/{templateId}/generate", new { at = day + 12 * hour }));
        Assert.Equal(2, regenerated.GetProperty("version").GetInt32());
        Assert.Equal(v1Id, regenerated.GetProperty("run").GetProperty("revisionOfRunId").GetInt64());
        Assert.True(regenerated.GetProperty("diff").GetProperty("hasChanges").GetBoolean());
        Assert.Equal("approved", (await Json(await op.GetAsync($"/api/report-runs/{v1Id}/verify"))).GetProperty("status").GetString());
        Assert.Equal("none", (await Json(await op.GetAsync($"/api/report-runs/{regenerated.GetProperty("runId").GetInt64()}/verify"))).GetProperty("status").GetString());
    }

    [Fact]
    public async Task ReportJobQueuesReportsSupportsProgressCancelAndRetry()
    {
        var cfg = await _site.ClientAsync("cfgA");
        var archive = _site.Services.GetRequiredService<ReportArchiveService>();
        var template = await CreateTemplate(cfg, "长报表" + Guid.NewGuid().ToString("N")[..4]);
        var templateId = template.GetProperty("id").GetInt32();
        SlowReportSite.QueryStarted = 0;
        SlowReportSite.Slow = true;
        long jobId;
        try
        {
            var queued = await cfg.PostAsJsonAsync($"/api/report-templates/{templateId}/jobs", new { });
            Assert.Equal(HttpStatusCode.Accepted, queued.StatusCode);
            var job = await queued.Content.ReadFromJsonAsync<JsonElement>();
            jobId = job.GetProperty("id").GetInt64();
            Assert.Equal("Queued", job.GetProperty("status").GetString());

            // 等待作业进入历史查询，再取消。
            var deadline = Environment.TickCount64 + 10000;
            while (Volatile.Read(ref SlowReportSite.QueryStarted) == 0 && Environment.TickCount64 < deadline) await Task.Delay(25);
            Assert.True(Volatile.Read(ref SlowReportSite.QueryStarted) > 0, "报表作业未开始历史查询");

            var cancel = await cfg.PostAsync($"/api/report-jobs/{jobId}/cancel", null);
            Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
            var cancelled = await cancel.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("Cancelled", cancelled.GetProperty("status").GetString());
            Assert.Equal("已取消", cancelled.GetProperty("error").GetString());
            Assert.Equal(JsonValueKind.Null, cancelled.GetProperty("runId").ValueKind);

            // 取消后不应留下临时/归档文件。
            var directory = Path.Combine(archive.Root, templateId.ToString());
            Assert.True(!Directory.Exists(directory) || Directory.GetFiles(directory).Length == 0);
        }
        finally { SlowReportSite.Slow = false; }

        // 取消后可重试：作业重新入队并成功生成归档。
        var retry = await cfg.PostAsync($"/api/report-jobs/{jobId}/retry", null);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        await WaitJobAsync(cfg, jobId, "Succeeded");
        var done = await Json(await cfg.GetAsync($"/api/report-jobs/{jobId}"));
        Assert.Equal(100, done.GetProperty("progress").GetInt32());
        Assert.True(done.GetProperty("attempts").GetInt32() >= 2);
        Assert.True(done.GetProperty("runId").GetInt64() > 0);
        var runs = await Json(await cfg.GetAsync($"/api/report-runs?templateId={templateId}"));
        Assert.Contains(runs.EnumerateArray(), run => run.GetProperty("id").GetInt64() == done.GetProperty("runId").GetInt64());
    }
}
