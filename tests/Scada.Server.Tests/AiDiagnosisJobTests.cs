using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Scada.Core.Security;
using Scada.Server.Ai;

namespace Scada.Server.Tests;

/// <summary>
/// AI 故障诊断后台任务：提交快速返回 jobId、状态轮询、结果获取、失败原因与 traceId、取消后不落结果、Idempotency-Key 与同步 API 兼容。
/// </summary>
public sealed class AiDiagnosisJobTests : IClassFixture<AiDiagnosisJobTests.Site>
{
    private readonly Site _site;

    public AiDiagnosisJobTests(Site site) => _site = site;

    public sealed class Site : AuthorizationTests.Site
    {
        public ControllableRunner Runner { get; private set; } = null!;

        protected override void ConfigureServices(IServiceCollection services)
        {
            services.AddSingleton<ControllableRunner>();
            services.AddSingleton<IAiDiagnosisJobRunner>(sp => sp.GetRequiredService<ControllableRunner>());
        }

        public override async Task InitializeAsync()
        {
            await base.InitializeAsync();
            Runner = Services.GetRequiredService<ControllableRunner>();
        }

        public void RefreshRunner() => Runner = Services.GetRequiredService<ControllableRunner>();
    }

    public sealed class ControllableRunner : IAiDiagnosisJobRunner
    {
        private readonly AiDiagnosisJobRunner _inner = new();
        private Func<AiDiagnosisJobSpec, AccessContext, IServiceProvider, CancellationToken, Task<AiFaultDiagnosisResult>>? _handler;

        public void SetHandler(Func<AiDiagnosisJobSpec, AccessContext, IServiceProvider, CancellationToken, Task<AiFaultDiagnosisResult>> handler) =>
            _handler = handler;

        public void Reset() => _handler = null;

        public Task<AiFaultDiagnosisResult> RunAsync(AiDiagnosisJobSpec spec, AccessContext access, IServiceProvider services, CancellationToken ct) =>
            _handler is { } handler ? handler(spec, access, services, ct) : _inner.RunAsync(spec, access, services, ct);
    }

    [Fact]
    public async Task SubmitReturnsJobIdAndCompletesWithResultWhileSyncApiStillWorks()
    {
        _site.Runner.Reset();
        using var admin = await _site.ClientAsync("admin");

        using var response = await admin.PostAsJsonAsync("/api/diagnosis/jobs", new { kind = "downtime" });
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var accepted = await response.Content.ReadFromJsonAsync<JsonElement>();
        var jobId = accepted.GetProperty("jobId").GetString();
        Assert.False(string.IsNullOrWhiteSpace(jobId));
        Assert.Equal(jobId, accepted.GetProperty("id").GetString());
        Assert.Contains(accepted.GetProperty("status").GetString(), new[] { "queued", "running", "completed" });
        Assert.Equal(accepted.GetProperty("status").GetString(), accepted.GetProperty("state").GetString());
        Assert.False(string.IsNullOrWhiteSpace(accepted.GetProperty("traceId").GetString()));

        var job = await WaitTerminalAsync(admin, jobId!);
        Assert.Equal("completed", job.GetProperty("status").GetString());
        Assert.Equal("completed", job.GetProperty("state").GetString());
        Assert.True(job.GetProperty("resultAvailable").GetBoolean());
        Assert.Equal(JsonValueKind.Null, job.GetProperty("failureReason").ValueKind);

        using var resultResponse = await admin.GetAsync($"/api/diagnosis/jobs/{jobId}/result");
        Assert.Equal(HttpStatusCode.OK, resultResponse.StatusCode);
        var report = await resultResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("downtime", report.GetProperty("diagnosis").GetString());
        Assert.True(report.TryGetProperty("summary", out _));

        // 原有同步接口保持兼容。
        using var sync = await admin.GetAsync("/api/ai/diagnose/downtime");
        Assert.Equal(HttpStatusCode.OK, sync.StatusCode);
    }

    [Fact]
    public async Task IdempotencyKeyReturnsSameJobAndRejectsDifferentRequest()
    {
        _site.Runner.Reset();
        using var admin = await _site.ClientAsync("admin");

        async Task<HttpResponseMessage> PostAsync(object body, string? key)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, "/api/diagnosis/jobs") { Content = JsonContent.Create(body) };
            if (key is not null) request.Headers.Add("Idempotency-Key", key);
            return await admin.SendAsync(request);
        }

        var key = "diag-job-" + Guid.NewGuid().ToString("N");
        using var first = await PostAsync(new { kind = "alarm" }, key);
        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        var firstBody = await first.Content.ReadFromJsonAsync<JsonElement>();
        var firstId = firstBody.GetProperty("jobId").GetString();

        using var replay = await PostAsync(new { kind = "alarm" }, key);
        Assert.Equal(HttpStatusCode.Accepted, replay.StatusCode);
        Assert.True(replay.Headers.TryGetValues("Idempotent-Replayed", out var replayValues));
        Assert.Equal("true", replayValues!.Single());
        var replayBody = await replay.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(firstId, replayBody.GetProperty("jobId").GetString());

        using var conflict = await PostAsync(new { kind = "device" }, key);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        var conflictBody = await conflict.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("idempotency_key_conflict", conflictBody.GetProperty("code").GetString());

        // 不同幂等键创建不同任务。
        using var another = await PostAsync(new { kind = "alarm" }, key + "-2");
        Assert.Equal(HttpStatusCode.Accepted, another.StatusCode);
        var anotherBody = await another.Content.ReadFromJsonAsync<JsonElement>();
        Assert.NotEqual(firstId, anotherBody.GetProperty("jobId").GetString());
    }

    [Fact]
    public async Task FailedJobStoresFailureReasonAndTraceId()
    {
        using var admin = await _site.ClientAsync("admin");
        _site.Runner.SetHandler((_, _, _, _) =>
            Task.FromException<AiFaultDiagnosisResult>(new InvalidOperationException("模拟诊断引擎异常")));
        try
        {
            using var response = await admin.PostAsJsonAsync("/api/diagnosis/jobs", new { kind = "downtime" });
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            var jobId = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("jobId").GetString()!;
            var job = await WaitTerminalAsync(admin, jobId);
            Assert.Equal("failed", job.GetProperty("status").GetString());
            Assert.Equal("模拟诊断引擎异常", job.GetProperty("failureReason").GetString());
            Assert.Equal("模拟诊断引擎异常", job.GetProperty("error").GetString());
            Assert.False(string.IsNullOrWhiteSpace(job.GetProperty("traceId").GetString()));
            Assert.False(job.GetProperty("resultAvailable").GetBoolean());

            using var resultResponse = await admin.GetAsync($"/api/diagnosis/jobs/{jobId}/result");
            Assert.Equal(HttpStatusCode.Conflict, resultResponse.StatusCode);
            var problem = await resultResponse.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("diagnosis_job_failed", problem.GetProperty("code").GetString());
            Assert.Equal("模拟诊断引擎异常", problem.GetProperty("failureReason").GetString());
            Assert.Equal(job.GetProperty("traceId").GetString(), problem.GetProperty("traceId").GetString());
        }
        finally
        {
            _site.Runner.Reset();
        }

        // 真实诊断引擎返回的业务校验失败（非法时间）同样落到 failed 并保存原因。
        using var engineFailedResponse = await admin.PostAsJsonAsync("/api/diagnosis/jobs", new { kind = "downtime", from = "not-a-time" });
        Assert.Equal(HttpStatusCode.Accepted, engineFailedResponse.StatusCode);
        var engineJobId = (await engineFailedResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("jobId").GetString()!;
        var engineJob = await WaitTerminalAsync(admin, engineJobId);
        Assert.Equal("failed", engineJob.GetProperty("status").GetString());
        Assert.Contains("from 时间格式无效", engineJob.GetProperty("failureReason").GetString());
        Assert.False(string.IsNullOrWhiteSpace(engineJob.GetProperty("traceId").GetString()));
    }

    [Fact]
    public async Task CancelledJobNeverSavesResultEvenIfEngineFinishesLater()
    {
        using var admin = await _site.ClientAsync("admin");
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _site.Runner.SetHandler(async (spec, access, sp, ct) =>
        {
            started.TrySetResult(true);
            await release.Task; // 故意忽略 ct：模拟引擎在取消后才返回一份完整结果
            return await new AiDiagnosisJobRunner().RunAsync(spec, access, sp, CancellationToken.None);
        });
        try
        {
            using var response = await admin.PostAsJsonAsync("/api/diagnosis/jobs", new { kind = "downtime" });
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            var jobId = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("jobId").GetString()!;
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10));

            using var cancelResponse = await admin.PostAsync($"/api/diagnosis/jobs/{jobId}/cancel", null);
            Assert.Equal(HttpStatusCode.OK, cancelResponse.StatusCode);
            var cancelled = await cancelResponse.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("cancelled", cancelled.GetProperty("status").GetString());
            Assert.False(cancelled.GetProperty("resultAvailable").GetBoolean());

            // 放行引擎，让它带着完整结果返回；任务已被取消，结果必须被丢弃且不落盘。
            release.TrySetResult(true);
            await Task.Delay(500);

            using var statusResponse = await admin.GetAsync($"/api/diagnosis/jobs/{jobId}");
            var status = await statusResponse.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("cancelled", status.GetProperty("status").GetString());
            Assert.False(status.GetProperty("resultAvailable").GetBoolean());
            Assert.Equal(JsonValueKind.Null, status.GetProperty("failureReason").ValueKind);

            using var resultResponse = await admin.GetAsync($"/api/diagnosis/jobs/{jobId}/result");
            Assert.Equal(HttpStatusCode.Conflict, resultResponse.StatusCode);
            var problem = await resultResponse.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("diagnosis_job_cancelled", problem.GetProperty("code").GetString());

            var jobFile = Path.Combine(Path.GetDirectoryName(_site.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<Scada.Core.Options.ScadaSettings>>().Value.ConfigDbPath)!,
                "ai-diagnosis", "jobs", jobId + ".json");
            Assert.True(File.Exists(jobFile));
            using var fileJson = JsonDocument.Parse(await File.ReadAllTextAsync(jobFile));
            Assert.Equal("cancelled", fileJson.RootElement.GetProperty("status").GetString());
            Assert.Equal(JsonValueKind.Null, fileJson.RootElement.GetProperty("result").ValueKind);
        }
        finally
        {
            release.TrySetResult(true);
            _site.Runner.Reset();
        }
    }

    [Fact]
    public async Task CompletedJobAndIdempotencyKeySurviveRestart()
    {
        _site.Runner.Reset();
        var key = "diag-restart-" + Guid.NewGuid().ToString("N");
        string jobId;
        string traceId;
        using (var admin = await _site.ClientAsync("admin"))
        {
            var request = new HttpRequestMessage(HttpMethod.Post, "/api/diagnosis/jobs")
            {
                Content = JsonContent.Create(new { kind = "downtime" })
            };
            request.Headers.Add("Idempotency-Key", key);
            using var response = await admin.SendAsync(request);
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            jobId = body.GetProperty("jobId").GetString()!;
            traceId = body.GetProperty("traceId").GetString()!;
            var done = await WaitTerminalAsync(admin, jobId);
            Assert.Equal("completed", done.GetProperty("status").GetString());
        }

        await _site.RestartAsync();
        _site.RefreshRunner();
        using var adminAfter = await _site.ClientAsync("admin");

        var replayRequest = new HttpRequestMessage(HttpMethod.Post, "/api/diagnosis/jobs")
        {
            Content = JsonContent.Create(new { kind = "downtime" })
        };
        replayRequest.Headers.Add("Idempotency-Key", key);
        using var replay = await adminAfter.SendAsync(replayRequest);
        Assert.Equal(HttpStatusCode.Accepted, replay.StatusCode);
        var replayBody = await replay.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(jobId, replayBody.GetProperty("jobId").GetString());
        Assert.Equal("completed", replayBody.GetProperty("status").GetString());
        Assert.Equal(traceId, replayBody.GetProperty("traceId").GetString());

        using var result = await adminAfter.GetAsync($"/api/diagnosis/jobs/{jobId}/result");
        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        var report = await result.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("downtime", report.GetProperty("diagnosis").GetString());
    }

    [Fact]
    public async Task SubmitRequiresAuthentication()
    {
        using var anonymous = _site.CreateClient();
        using var response = await anonymous.PostAsJsonAsync("/api/diagnosis/jobs", new { kind = "downtime" });
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    private static async Task<JsonElement> WaitTerminalAsync(HttpClient client, string jobId)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            using var response = await client.GetAsync($"/api/diagnosis/jobs/{jobId}");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            var status = body.GetProperty("status").GetString();
            if (status is "completed" or "failed" or "cancelled") return body;
            await Task.Delay(100);
        }
        throw new TimeoutException($"诊断任务 {jobId} 未在 10 秒内结束");
    }
}