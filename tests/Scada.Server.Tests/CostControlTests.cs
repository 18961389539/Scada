using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Scada.Core.Options;
using Scada.Server.Services;

namespace Scada.Server.Tests;

/// <summary>
/// 评审项 09：脚本和 AI 功能成本限制。单元测试覆盖准入器语义（单用户/单站点/分区并发、优先级、
/// 每日配额持久化、后台任务不重复扣配额、大范围查询转后台判定）；HTTP 测试覆盖四条验收标准。
/// </summary>
public sealed class CostControlServiceTests
{
    private static (CostControlService Service, string Root, CostControlOptions Options) Create(Action<CostControlOptions>? configure = null)
    {
        var root = Path.Combine(Path.GetTempPath(), "scada-cost-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var options = new CostControlOptions { QuotaStatePath = Path.Combine(root, "quotas.json") };
        configure?.Invoke(options);
        var settings = new ScadaSettings { ConfigDbPath = Path.Combine(root, "config.db") };
        return (new CostControlService(Options.Create(options), Options.Create(settings)), root, options);
    }

    [Fact]
    public void EnforcesPerUserAndPerLaneConcurrencyAndReleasesOnDispose()
    {
        var (service, root, _) = Create(o =>
        {
            o.SiteMaxConcurrent = 6; o.UserMaxConcurrent = 1; o.HighPriorityReservedSlots = 0;
            o.AiMaxConcurrent = 1; o.HistoryMaxConcurrent = 2; o.UserDailyTaskQuota = 100;
        });
        try
        {
            Assert.True(service.TryAcquire(CostLane.Ai, "u1", CostTaskPriority.Normal, out var first, out _));

            // 单用户并发：同一用户的第二个任务被拒绝（即使分区还有空位）。
            Assert.False(service.TryAcquire(CostLane.History, "u1", CostTaskPriority.Normal, out _, out var userDenied));
            Assert.Equal(CostLimitCodes.UserConcurrency, userDenied!.Code);
            Assert.Equal("user", userDenied.Scope);

            // 单站点不同用户、但同一 AI 分区已满：分区并发拒绝。
            Assert.False(service.TryAcquire(CostLane.Ai, "u2", CostTaskPriority.Normal, out _, out var laneDenied));
            Assert.Equal(CostLimitCodes.LaneConcurrency, laneDenied!.Code);
            Assert.Equal("lane", laneDenied.Scope);

            // 其他用户进入空闲分区正常。
            Assert.True(service.TryAcquire(CostLane.History, "u2", CostTaskPriority.Normal, out var other, out _));
            other.Dispose();

            // 释放租约后可再次准入；重复 Dispose 不会把计数减成负数。
            first.Dispose();
            first.Dispose();
            Assert.True(service.TryAcquire(CostLane.Ai, "u1", CostTaskPriority.Normal, out var second, out _));
            second.Dispose();

            var snapshot = service.Snapshot();
            Assert.Equal(0, snapshot.SiteActive);
            Assert.Equal(snapshot.SiteLimit, snapshot.SiteNormalLimit);
            Assert.Contains(snapshot.Lanes, lane => lane.Lane == "ai" && lane.Limit == 1 && lane.Rejected >= 1);
            Assert.True(snapshot.Rejected >= 2);
            Assert.Contains(snapshot.RecentRejections, rejection => rejection.Code == CostLimitCodes.UserConcurrency);
            Assert.Contains(snapshot.RecentRejections, rejection => rejection.Code == CostLimitCodes.LaneConcurrency);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void EnforcesSiteConcurrencyAndReservesSlotForHighPriority()
    {
        var (service, root, _) = Create(o =>
        {
            o.SiteMaxConcurrent = 2; o.HighPriorityReservedSlots = 1; o.UserMaxConcurrent = 4;
            o.AiMaxConcurrent = 2; o.HistoryMaxConcurrent = 2; o.ReportMaxConcurrent = 1; o.UserDailyTaskQuota = 100;
        });
        try
        {
            Assert.True(service.TryAcquire(CostLane.Ai, "u1", CostTaskPriority.Normal, out var normal, out _));
            // 站点 2 个槽位中预留 1 个给高优先级：普通任务实际只能用 1 个。
            Assert.False(service.TryAcquire(CostLane.History, "u2", CostTaskPriority.Normal, out _, out var siteDenied));
            Assert.Equal(CostLimitCodes.SiteConcurrency, siteDenied!.Code);
            Assert.Equal("site", siteDenied.Scope);
            Assert.Equal(1, siteDenied.Limit);

            // 高优先级任务仍可占用预留槽位。
            Assert.True(service.TryAcquire(CostLane.Report, "u3", CostTaskPriority.High, out var high, out _));
            // 站点完全占满后，连高优先级也被拒绝。
            Assert.False(service.TryAcquire(CostLane.History, "u4", CostTaskPriority.High, out _, out var fullDenied));
            Assert.Equal(CostLimitCodes.SiteConcurrency, fullDenied!.Code);
            Assert.Equal(2, fullDenied.Limit);

            normal.Dispose();
            high.Dispose();
            Assert.True(service.TryAcquire(CostLane.Ai, "u2", CostTaskPriority.Normal, out var again, out _));
            again.Dispose();
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public async Task WaitingBackgroundTasksAreAdmittedInPriorityOrder()
    {
        var (service, root, _) = Create(o =>
        {
            o.SiteMaxConcurrent = 1; o.HighPriorityReservedSlots = 0; o.UserMaxConcurrent = 4;
            o.AiMaxConcurrent = 1; o.UserDailyTaskQuota = 100;
        });
        try
        {
            Assert.True(service.TryAcquire(CostLane.Ai, "holder", CostTaskPriority.Normal, out var holder, out _));

            var low = service.AcquireAsync(CostLane.Ai, "low", CostTaskPriority.Low, consumeQuota: false);
            await Task.Delay(120);
            var normal = service.AcquireAsync(CostLane.Ai, "normal", CostTaskPriority.Normal, consumeQuota: false);
            await Task.Delay(120);
            Assert.False(low.IsCompleted);
            Assert.False(normal.IsCompleted);

            holder.Dispose();
            // 高优先级等待者先拿到槽位，低优先级继续等待。
            var normalLease = await normal.WaitAsync(TimeSpan.FromSeconds(5));
            await Task.Delay(120);
            Assert.False(low.IsCompleted);

            normalLease.Dispose();
            var lowLease = await low.WaitAsync(TimeSpan.FromSeconds(5));
            lowLease.Dispose();
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public async Task DailyTaskAndAiQuotaAreConsumedPersistedAndSurviveRestart()
    {
        var (service, root, options) = Create(o =>
        {
            o.SiteMaxConcurrent = 4; o.UserMaxConcurrent = 4; o.AiMaxConcurrent = 4; o.HistoryMaxConcurrent = 4;
            o.UserDailyTaskQuota = 2; o.UserDailyAiQuota = 1; o.HighPriorityReservedSlots = 0;
        });
        try
        {
            Assert.True(service.TryAcquire(CostLane.Ai, "u1", CostTaskPriority.Normal, out var ai, out _));
            ai.Dispose();
            Assert.True(service.TryAcquire(CostLane.History, "u1", CostTaskPriority.Normal, out var history, out _));
            history.Dispose();

            // 任务配额耗尽：后续任何分区的准入都返回明确错误。
            Assert.False(service.TryAcquire(CostLane.Export, "u1", CostTaskPriority.Normal, out _, out var quotaDenied));
            Assert.Equal(CostLimitCodes.DailyQuota, quotaDenied!.Code);
            Assert.Contains("任务配额已用尽", quotaDenied.Message);

            // AI 每日配额单独封顶：u2 的任务配额还够，但第二个 AI 调用被拒绝。
            Assert.True(service.TryAcquire(CostLane.Ai, "u2", CostTaskPriority.Normal, out var firstAi, out _));
            firstAi.Dispose();
            Assert.False(service.TryAcquire(CostLane.Ai, "u2", CostTaskPriority.Normal, out _, out var aiDenied));
            Assert.Equal(CostLimitCodes.DailyQuota, aiDenied!.Code);
            Assert.Contains("AI 调用配额已用尽", aiDenied.Message);

            // 模拟进程重启：配额计数从磁盘恢复，不能靠重启清零。
            var reloaded = new CostControlService(Options.Create(options), Options.Create(new ScadaSettings { ConfigDbPath = Path.Combine(root, "config.db") }));
            Assert.False(reloaded.TryAcquire(CostLane.Ai, "u1", CostTaskPriority.Normal, out _, out var persistedDenied));
            Assert.Equal(CostLimitCodes.DailyQuota, persistedDenied!.Code);
            Assert.False(reloaded.TryAcquire(CostLane.Ai, "u2", CostTaskPriority.Normal, out _, out var persistedAiDenied));
            Assert.Contains("AI 调用配额已用尽", persistedAiDenied!.Message);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public async Task PreConsumedQuotaIsNotChargedTwiceForBackgroundJobAdmission()
    {
        var (service, root, _) = Create(o =>
        {
            o.SiteMaxConcurrent = 4; o.UserMaxConcurrent = 4; o.AiMaxConcurrent = 2; o.UserDailyTaskQuota = 2; o.UserDailyAiQuota = 10;
        });
        try
        {
            Assert.True(service.TryConsumeQuota(CostLane.Ai, "job-owner", out _));
            var lease = await service.AcquireAsync(CostLane.Ai, "job-owner", CostTaskPriority.Low, consumeQuota: false);
            lease.Dispose();
            Assert.True(service.TryConsumeQuota(CostLane.Ai, "job-owner", out _));
            Assert.False(service.TryConsumeQuota(CostLane.Ai, "job-owner", out var denial));
            Assert.Equal(CostLimitCodes.DailyQuota, denial!.Code);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void LargerHistoryQueriesAreMovedToBackgroundByRangeOrEstimatedRows()
    {
        var (service, root, _) = Create(o =>
        {
            o.HistoryBackgroundThresholdDays = 7;
            o.HistoryBackgroundThresholdRows = 500_000;
        });
        try
        {
            const long hour = 3_600_000;
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            // 1 小时 Raw 单点：同步查询。
            Assert.False(service.ShouldRunHistoryInBackground(1, now - hour, now, Core.Models.HistoryResolution.Raw));
            // 8 天跨度：超过天数阈值，自动转后台。
            Assert.True(service.ShouldRunHistoryInBackground(1, now - 8 * 24 * hour, now, Core.Models.HistoryResolution.Hour));
            // 6 小时 Raw × 50 测点：估算源行数 108 万，超过行数阈值，自动转后台。
            Assert.Equal(1_080_000, service.EstimateHistorySourceRows(50, now - 6 * hour, now, Core.Models.HistoryResolution.Raw));
            Assert.True(service.ShouldRunHistoryInBackground(50, now - 6 * hour, now, Core.Models.HistoryResolution.Raw));
            // 6 小时 Raw × 2 测点：4.32 万行，仍走同步。
            Assert.False(service.ShouldRunHistoryInBackground(2, now - 6 * hour, now, Core.Models.HistoryResolution.Raw));
        }
        finally { TryDelete(root); }
    }

    private static void TryDelete(string directory)
    {
        try { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

public sealed class CostControlApiTests : IClassFixture<CostControlApiTests.Site>
{
    private readonly Site _site;
    public CostControlApiTests(Site site) => _site = site;

    public sealed class Site : AuthorizationTests.Site
    {
        protected override void ConfigureSettings(IWebHostBuilder b)
        {
            b.UseSetting("CostControl:SiteMaxConcurrent", "4");
            b.UseSetting("CostControl:UserMaxConcurrent", "2");
            b.UseSetting("CostControl:HighPriorityReservedSlots", "0");
            b.UseSetting("CostControl:AiMaxConcurrent", "1");
            b.UseSetting("CostControl:HistoryMaxConcurrent", "1");
            b.UseSetting("CostControl:ExportMaxConcurrent", "1");
            b.UseSetting("CostControl:UserDailyTaskQuota", "1000");
            b.UseSetting("CostControl:UserDailyAiQuota", "1000");
            b.UseSetting("CostControl:HistoryBackgroundThresholdDays", "1");
            b.UseSetting("CostControl:HistoryBackgroundThresholdRows", "0");
            b.UseSetting("CostControl:ExportMaxRows", "50");
            b.UseSetting("CostControl:ExportMemoryBudgetMb", "128");
            b.UseSetting("CostControl:UserMaxQueuedJobs", "1");
            b.UseSetting("CostControl:MaxQueuedJobs", "16");
        }
    }

    [Fact]
    public async Task SaturatedAiLaneReturnsExplicit429WithoutSlowingRealtime()
    {
        using var admin = await _site.ClientAsync("admin");
        var cost = _site.Services.GetRequiredService<CostControlService>();
        Assert.True(cost.TryAcquire(CostLane.Ai, "test:holder", CostTaskPriority.Normal, out var holder, out _));
        try
        {
            using var denied = await admin.GetAsync($"/api/ai/realtime?tagIds={_site.TagA}");
            Assert.Equal(HttpStatusCode.TooManyRequests, denied.StatusCode);
            Assert.True(denied.Headers.RetryAfter is not null);
            Assert.Equal(CostLimitCodes.LaneConcurrency, denied.Headers.GetValues("X-Scada-Cost-Limit").Single());
            var problem = await denied.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(CostLimitCodes.LaneConcurrency, problem.GetProperty("code").GetString());
            Assert.Equal("ai", problem.GetProperty("lane").GetString());
            Assert.Equal("lane", problem.GetProperty("scope").GetString());
            Assert.True(problem.GetProperty("limit").GetInt32() >= 1);
            Assert.Contains("实时采集与控制不受影响", problem.GetProperty("message").GetString());

            // 验收标准：一个 AI 查询/饱和的 AI 分区不能拖慢实时采集读取链路。
            var stopwatch = Stopwatch.StartNew();
            using var realtime = await admin.GetAsync($"/api/realtime?tagIds={_site.TagA}");
            stopwatch.Stop();
            Assert.Equal(HttpStatusCode.OK, realtime.StatusCode);
            Assert.True(stopwatch.ElapsedMilliseconds < 1500, $"实时读取被拖慢：{stopwatch.ElapsedMilliseconds} ms");
        }
        finally { holder.Dispose(); }

        // 分区释放后 AI 查询恢复正常。
        using var recovered = await admin.GetAsync($"/api/ai/realtime?tagIds={_site.TagA}");
        Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
    }

    [Fact]
    public async Task LargeHistoryQueryAutomaticallyRunsAsBackgroundJob()
    {
        using var admin = await _site.ClientAsync("admin");
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var from = now - 5L * 24 * 3_600_000;

        using var response = await admin.GetAsync($"/api/history?tagIds={_site.TagA}&from={from}&to={now}");
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var accepted = await response.Content.ReadFromJsonAsync<JsonElement>();
        var jobId = accepted.GetProperty("jobId").GetString()!;
        Assert.StartsWith("HJ-", jobId);
        Assert.Equal($"/api/history/jobs/{jobId}", accepted.GetProperty("statusUrl").GetString());
        Assert.Equal($"/api/history/jobs/{jobId}", response.Headers.Location?.ToString());
        Assert.Equal("Low", accepted.GetProperty("priority").GetString());
        Assert.Equal("queued", accepted.GetProperty("status").GetString());

        var snapshot = await WaitForJobAsync(admin, jobId, "succeeded", "failed", "cancelled");
        Assert.Equal("succeeded", snapshot.GetProperty("job").GetProperty("status").GetString());
        Assert.True(snapshot.GetProperty("job").GetProperty("resultAvailable").GetBoolean());
        Assert.True(snapshot.GetProperty("job").GetProperty("progress").GetInt32() == 100);
        var result = snapshot.GetProperty("result");
        Assert.Equal("FiveMinute", result.GetProperty("resolution").GetString());
        Assert.NotEqual(JsonValueKind.Null, result.GetProperty("series").ValueKind);

        using var resultResponse = await admin.GetAsync($"/api/history/jobs/{jobId}/result");
        Assert.Equal(HttpStatusCode.OK, resultResponse.StatusCode);
        var direct = await resultResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("FiveMinute", direct.GetProperty("resolution").GetString());

        using var list = await admin.GetAsync("/api/history/jobs?limit=10");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        var items = await list.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains(items.GetProperty("items").EnumerateArray(), item => item.GetProperty("jobId").GetString() == jobId);
    }

    [Fact]
    public async Task QueuedHistoryJobsRespectPerUserQueueLimitAndCanBeCancelled()
    {
        using var admin = await _site.ClientAsync("admin");
        var cost = _site.Services.GetRequiredService<CostControlService>();
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var from = now - 5L * 24 * 3_600_000;
        var url = $"/api/history?tagIds={_site.TagA}&from={from}&to={now}";

        // 占住 History 分区，让后台任务停在等待槽位（running 但尚未执行），从而稳定复现排队与取消。
        Assert.True(cost.TryAcquire(CostLane.History, "test:holder", CostTaskPriority.Normal, out var holder, out _));
        string firstId;
        try
        {
            using var first = await admin.GetAsync(url);
            Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
            firstId = (await first.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("jobId").GetString()!;
            var running = await WaitForJobAsync(admin, firstId, "running", "succeeded", "failed");
            Assert.True(running.GetProperty("job").GetProperty("status").GetString() is "running" or "succeeded" or "failed");

            // 验收标准：超过资源限制时返回明确错误 —— 单用户同时排队/执行的后台作业上限为 1。
            using var second = await admin.GetAsync(url);
            Assert.Equal(HttpStatusCode.TooManyRequests, second.StatusCode);
            var problem = await second.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(CostLimitCodes.QueueLimit, problem.GetProperty("code").GetString());
            Assert.Equal("user", problem.GetProperty("scope").GetString());
            Assert.Contains("历史查询任务已达单用户上限", problem.GetProperty("message").GetString());

            if (running.GetProperty("job").GetProperty("status").GetString() == "running")
            {
                using var cancel = await admin.PostAsync($"/api/history/jobs/{firstId}/cancel", JsonContent.Create(new { }));
                Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
                var cancelled = await cancel.Content.ReadFromJsonAsync<JsonElement>();
                Assert.Equal("cancelled", cancelled.GetProperty("status").GetString());
            }
        }
        finally { holder.Dispose(); }

        // 即使后台工作线程恢复运行，也不能覆盖已取消的终态。
        await Task.Delay(300);
        using var after = await admin.GetAsync($"/api/history/jobs/{firstId}");
        Assert.Equal(HttpStatusCode.OK, after.StatusCode);
        var final = await after.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("cancelled", final.GetProperty("job").GetProperty("status").GetString());
    }

    [Fact]
    public async Task ReportExportRejectsOverLimitAndStreamsWorkbookWithinBudget()
    {
        using var admin = await _site.ClientAsync("admin");
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        // 7 天 × 1 测点的报表按小时展开约 170 行，超过 ExportMaxRows=50：直接 400 明确错误，不生成工作簿。
        using var rejected = await admin.GetAsync($"/api/reports/export?type=daily&tagIds={_site.TagA}&from={now - 7L * 24 * 3_600_000}&to={now}");
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        var problem = await rejected.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("export_row_limit_exceeded", problem.GetProperty("code").GetString());
        Assert.Contains("报表导出行数估算", problem.GetProperty("message").GetString());
        Assert.True(problem.GetProperty("limit").GetInt32() == 50);

        // 1 天内 25 行在预算内：返回可正常打开的 xlsx（临时文件 DeleteOnClose 流式返回）。
        using var ok = await admin.GetAsync($"/api/reports/export?type=daily&tagIds={_site.TagA}&from={now - 24 * 3_600_000}&to={now}");
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", ok.Content.Headers.ContentType?.MediaType);
        await using var stream = await ok.Content.ReadAsStreamAsync();
        using var workbook = new XLWorkbook(stream);
        var sheet = workbook.Worksheets.First();
        Assert.Equal("时间", sheet.Cell(1, 1).GetString());
        Assert.Equal("样本数", sheet.Cell(1, 6).GetString());
        Assert.True(sheet.LastRowUsed()!.RowNumber() >= 2);
    }

    [Fact]
    public async Task CostControlStatusReportsLanesAndQuota()
    {
        using var admin = await _site.ClientAsync("admin");
        using var response = await admin.GetAsync("/api/cost-control/status");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var snapshot = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(4, snapshot.GetProperty("siteLimit").GetInt32());
        Assert.Equal(2, snapshot.GetProperty("userMaxConcurrent").GetInt32());
        var lanes = snapshot.GetProperty("lanes").EnumerateArray().ToList();
        Assert.Contains(lanes, lane => lane.GetProperty("lane").GetString() == "ai" && lane.GetProperty("limit").GetInt32() == 1);
        Assert.Contains(lanes, lane => lane.GetProperty("lane").GetString() == "history" && lane.GetProperty("limit").GetInt32() == 1);
        Assert.False(string.IsNullOrWhiteSpace(snapshot.GetProperty("quotaDate").GetString()));
        Assert.Equal(JsonValueKind.Array, snapshot.GetProperty("quota").ValueKind);

        // 普通操作员没有系统/配置权限，不能查看全局成本限制状态。
        using var operatorClient = await _site.ClientAsync("opA");
        using var forbidden = await operatorClient.GetAsync("/api/cost-control/status");
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
    }

    private static async Task<JsonElement> WaitForJobAsync(HttpClient client, string jobId, params string[] terminal)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < deadline)
        {
            using var response = await client.GetAsync($"/api/history/jobs/{jobId}");
            if (response.StatusCode == HttpStatusCode.OK)
            {
                var snapshot = await response.Content.ReadFromJsonAsync<JsonElement>();
                var status = snapshot.GetProperty("job").GetProperty("status").GetString();
                if (terminal.Contains(status)) return snapshot;
            }
            await Task.Delay(50);
        }
        throw new TimeoutException($"历史查询后台任务 {jobId} 未在期限内进入状态：{string.Join('/', terminal)}");
    }
}

public sealed class CostControlLimitErrorTests : IClassFixture<CostControlLimitErrorTests.Site>
{
    private readonly Site _site;
    public CostControlLimitErrorTests(Site site) => _site = site;

    public sealed class Site : AuthorizationTests.Site
    {
        protected override void ConfigureSettings(IWebHostBuilder b)
        {
            b.UseSetting("CostControl:SiteMaxConcurrent", "4");
            b.UseSetting("CostControl:UserMaxConcurrent", "2");
            b.UseSetting("CostControl:HighPriorityReservedSlots", "0");
            b.UseSetting("CostControl:AiMaxConcurrent", "2");
            b.UseSetting("CostControl:HistoryMaxConcurrent", "1");
            b.UseSetting("CostControl:UserDailyTaskQuota", "1000");
            b.UseSetting("CostControl:UserDailyAiQuota", "1000");
            b.UseSetting("CostControl:HistoryBackgroundThresholdDays", "1");
            b.UseSetting("CostControl:HistoryBackgroundThresholdRows", "0");
            // 故意设小，验证各项资源预算超限时返回明确错误码。
            b.UseSetting("CostControl:AiMaxResponseBytes", "32");
            b.UseSetting("CostControl:HistoryJobMaxResultBytes", "10");
            b.UseSetting("CostControl:ExportMaxRows", "20000");
            b.UseSetting("CostControl:ExportMemoryBudgetMb", "1");
            b.UseSetting("CostControl:ExportBytesPerRowEstimate", "6144");
        }
    }

    [Fact]
    public async Task AiResponseOverSizeBudgetReturns413WithExplicitCode()
    {
        using var admin = await _site.ClientAsync("admin");
        using var response = await admin.GetAsync($"/api/ai/realtime?tagIds={_site.TagA}");
        Assert.Equal((HttpStatusCode)413, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(CostLimitCodes.OutputLimit, problem.GetProperty("code").GetString());
        Assert.Equal("ai", problem.GetProperty("lane").GetString());
        Assert.Contains("AI 查询响应大小", problem.GetProperty("message").GetString());
    }

    [Fact]
    public async Task ReportExportOverMemoryBudgetReturnsExplicitCode()
    {
        using var admin = await _site.ClientAsync("admin");
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        // 8 天约 193 行 × 6144 字节 ≈ 1.2 MB > 1 MB 预算（行数未超 20000）。
        using var response = await admin.GetAsync($"/api/reports/export?type=daily&tagIds={_site.TagA}&from={now - 8L * 24 * 3_600_000}&to={now}");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("export_memory_budget_exceeded", problem.GetProperty("code").GetString());
        Assert.Equal(1, problem.GetProperty("budgetMb").GetInt32());
        Assert.Contains("超过预算", problem.GetProperty("message").GetString());
    }

    [Fact]
    public async Task BackgroundHistoryJobOverOutputBudgetFailsWithExplicitCode()
    {
        using var admin = await _site.ClientAsync("admin");
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        using var response = await admin.GetAsync($"/api/history?tagIds={_site.TagA}&from={now - 3L * 24 * 3_600_000}&to={now}");
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var jobId = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("jobId").GetString()!;

        var deadline = DateTime.UtcNow.AddSeconds(15);
        JsonElement job = default;
        while (DateTime.UtcNow < deadline)
        {
            using var get = await admin.GetAsync($"/api/history/jobs/{jobId}");
            var snapshot = await get.Content.ReadFromJsonAsync<JsonElement>();
            job = snapshot.GetProperty("job");
            var status = job.GetProperty("status").GetString();
            if (status is "failed" or "succeeded" or "cancelled") break;
            await Task.Delay(50);
        }
        Assert.Equal("failed", job.GetProperty("status").GetString());
        Assert.Equal(CostLimitCodes.OutputLimit, job.GetProperty("errorCode").GetString());
        Assert.Contains("字节超过上限", job.GetProperty("failureReason").GetString());

        using var result = await admin.GetAsync($"/api/history/jobs/{jobId}/result");
        Assert.Equal(HttpStatusCode.Conflict, result.StatusCode);
        var conflict = await result.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(CostLimitCodes.OutputLimit, conflict.GetProperty("code").GetString());
    }
}