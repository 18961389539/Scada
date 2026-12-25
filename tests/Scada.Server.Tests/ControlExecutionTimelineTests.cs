using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Data;
using Scada.Engine.Control;
using Scada.Server.Services;

namespace Scada.Server.Tests;

// 评审项 18：顺控执行时间线、断线/切备/挂牌/反馈迟到的现场核对与禁止自动重复触发。
public sealed class ControlExecutionTimelineTests : IClassFixture<ControlExecutionTimelineTests.TimelineSite>
{
    public sealed class TimelineSite : ControlTests.ControlSite
    {
        public sealed class MutableRole : INodeRole
        {
            public volatile bool Active = true;
            public bool IsActive => Active;
            public long Generation => Active ? 1 : 2;
        }
        public readonly MutableRole Role = new();

        protected override void ConfigureServices(IServiceCollection services)
        {
            base.ConfigureServices(services);
            services.RemoveAll<INodeRole>(); services.AddSingleton<INodeRole>(Role);
        }
    }

    private readonly TimelineSite _site;
    public ControlExecutionTimelineTests(TimelineSite site) => _site = site;
    private ControlTests.FakeCollector Collector => _site.Services.GetRequiredService<ControlTests.FakeCollector>();
    private IDbContextFactory<RuntimeDbContext> Runtime => _site.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();
    private ControlWorkflowService Workflow => _site.Services.GetRequiredService<ControlWorkflowService>();
    private void Set(int tagId, double value) => _site.Services.GetRequiredService<IRealtimeCache>().Set(new TagValue(tagId, value, TagQuality.Good, ScadaTime.NowMs()));
    private static string U() => Guid.NewGuid().ToString("N")[..5];

    private static async Task<JsonElement> Ok(HttpResponseMessage r)
    {
        Assert.True(r.IsSuccessStatusCode, $"{r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
        return await r.Content.ReadFromJsonAsync<JsonElement>();
    }
    private async Task<int> TagAsync(HttpClient admin, string name) =>
        (await Ok(await admin.PostAsJsonAsync("/api/tags", _site.TagBody(_site.DeviceA, name + U())))).GetProperty("id").GetInt32();
    private async Task<int> SaveAsync(HttpClient admin, string name, object[] steps) =>
        (await Ok(await admin.PostAsJsonAsync("/api/control/sequences", new { name, areaId = _site.AreaA, dualApproval = false, steps }))).GetProperty("id").GetInt32();
    private async Task<int> StartAsync(HttpClient client, int sequenceId) =>
        (await Ok(await client.StartSequenceAsync(sequenceId))).GetProperty("runId").GetInt32();
    private async Task<JsonElement> RunDetailAsync(HttpClient client, int runId) => await Ok(await client.GetAsync($"/api/control/runs/{runId}"));
    private static JsonElement Step(JsonElement run, string id) => run.GetProperty("steps").EnumerateArray().Single(x => x.GetProperty("stepId").GetString() == id);
    private static string[] Kinds(JsonElement step) => step.GetProperty("events").EnumerateArray().Select(x => x.GetProperty("kind").GetString()!).ToArray();
    private static object Write(string id, int tag, double value, string? next = null, string? confirm = null, int timeoutMs = 2000) =>
        new { id, type = "write", name = id, tagId = tag, value, next, confirmExpression = confirm, timeoutMs, delayMs = 0 };

    private async Task WaitForStepAsync(int runId, string stepId, string status, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        while (!cts.IsCancellationRequested)
        {
            var run = await RunDetailAsync(await _site.ClientAsync("admin"), runId);
            var step = run.GetProperty("steps").EnumerateArray().FirstOrDefault(x => x.GetProperty("stepId").GetString() == stepId);
            if (step.ValueKind != JsonValueKind.Undefined && step.GetProperty("status").GetString() == status) return;
            await Task.Delay(30, cts.Token);
        }
        Assert.Fail($"步骤 {stepId} 未在 {timeout} 内进入 {status}");
    }

    // 等待步骤已经实际写下命令并进入反馈等待，再制造切备/挂牌，避免测试在“命令还没发出”的窗口里抢先操作，
    // 把“从未下发”误判成“已动作但结果未知”。
    private async Task WaitForCommandEventAsync(int runId, string stepId, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        JsonElement last = default;
        while (DateTime.UtcNow < deadline)
        {
            var run = await RunDetailAsync(await _site.ClientAsync("admin"), runId);
            var step = run.GetProperty("steps").EnumerateArray().FirstOrDefault(x => x.GetProperty("stepId").GetString() == stepId);
            last = step;
            if (step.ValueKind != JsonValueKind.Undefined
                && step.GetProperty("events").EnumerateArray().Any(x => x.GetProperty("kind").GetString() == "readback"))
                return;
            await Task.Delay(20);
        }
        Assert.Fail($"步骤 {stepId} 未在 {timeout} 内完成命令回读：{last}");
    }

    [Fact]
    public async Task PressThenDisconnectMarksStepUnknownAndNeverRetries()
    {
        var admin = await _site.ClientAsync("admin");
        var tag = await TagAsync(admin, "断网写");
        Collector.UnknownAfterWrite.Clear(); Collector.UnknownAfterWrite.Add(tag);
        var seq = await SaveAsync(admin, "按下断网" + U(), [Write("w", tag, 7), new { id = "after", type = "end", name = "结束" }]);
        var runId = await StartAsync(admin, seq);
        await Workflow.WaitAsync(runId);

        var run = await RunDetailAsync(admin, runId);
        Assert.Equal("Failed", run.GetProperty("status").GetString());
        Assert.Contains("现场核对", run.GetProperty("message").GetString());
        var step = Step(run, "w");
        Assert.Equal("failed", step.GetProperty("status").GetString());
        Assert.True(step.GetProperty("needsFieldCheck").GetBoolean());
        Assert.Contains("command", Kinds(step));
        Assert.Contains("interruption", Kinds(step));
        Assert.Contains("exit", Kinds(step));
        Assert.False(string.IsNullOrWhiteSpace(step.GetProperty("continueAuthority").GetString()));
        // 底层只写了一次；失败后不得自动重发。
        Assert.Equal(1, Collector.Count(tag));
        var handoff = run.GetProperty("handoff");
        Assert.True(handoff.GetProperty("needsFieldCheck").GetBoolean());
        Assert.Single(handoff.GetProperty("stoppedAt").EnumerateArray());
        Assert.Contains(ControlWorkflowService.ResponsibilityBoundary, handoff.GetProperty("responsibilityBoundary").GetString());
        Collector.UnknownAfterWrite.Remove(tag);
    }

    [Fact]
    public async Task StandbyDuringStepHandsOffAndPageNamesStoppedStep()
    {
        var admin = await _site.ClientAsync("admin");
        var tag = await TagAsync(admin, "切备写"); var feedback = await TagAsync(admin, "切备反馈");
        Set(feedback, 0);
        var seq = await SaveAsync(admin, "切备" + U(), [Write("w", tag, 3, next: "after", confirm: $"#{feedback} == 1", timeoutMs: 600000),
            new { id = "after", type = "end", name = "结束" }]);
        var runId = await StartAsync(admin, seq);
        await WaitForStepAsync(runId, "w", "running", TimeSpan.FromSeconds(5));
        await WaitForCommandEventAsync(runId, "w", TimeSpan.FromSeconds(5));
        _site.Role.Active = false;
        try
        {
            await Workflow.WaitAsync(runId);
            var run = await RunDetailAsync(admin, runId);
            Assert.Equal("Failed", run.GetProperty("status").GetString());
            var step = Step(run, "w");
            Assert.True(step.GetProperty("needsFieldCheck").GetBoolean());
            Assert.Contains("interruption", Kinds(step));
            Assert.Contains("现场核对", run.GetProperty("message").GetString());
            Assert.Equal(1, Collector.Count(tag));
            Assert.Empty(run.GetProperty("handoff").GetProperty("confirmedActions").EnumerateArray());
        }
        finally { _site.Role.Active = true; }
    }

    [Fact]
    public async Task TagoutDuringStepHandsOffAndConfirmedActionsAreListed()
    {
        var admin = await _site.ClientAsync("admin");
        var tag = await TagAsync(admin, "挂牌写"); var feedback = await TagAsync(admin, "挂牌反馈");
        Set(feedback, 0);
        var seq = await SaveAsync(admin, "挂牌" + U(), [Write("w", tag, 4, next: "after", confirm: $"#{feedback} == 1", timeoutMs: 600000),
            new { id = "after", type = "end", name = "结束" }]);
        var runId = await StartAsync(admin, seq);
        await WaitForStepAsync(runId, "w", "running", TimeSpan.FromSeconds(5));
        await WaitForCommandEventAsync(runId, "w", TimeSpan.FromSeconds(5));
        var placed = await admin.PostAsJsonAsync("/api/control/lockouts", new { deviceId = (int?)null, tagId = (int?)tag, kind = "NoOperate", reason = "顺控执行中挂牌演练" });
        Assert.Equal(HttpStatusCode.Created, placed.StatusCode);
        var lockoutId = (await Ok(placed)).GetProperty("id").GetInt32();
        try
        {
            await Workflow.WaitAsync(runId);
            var run = await RunDetailAsync(admin, runId);
            Assert.Equal("Failed", run.GetProperty("status").GetString());
            var step = Step(run, "w");
            Assert.True(step.GetProperty("needsFieldCheck").GetBoolean());
            Assert.Contains("interruption", Kinds(step));
            Assert.Equal(1, Collector.Count(tag));
        }
        finally { await admin.PostAsJsonAsync($"/api/control/lockouts/{lockoutId}/remove", new { reason = "演练结束" }); }
    }

    [Fact]
    public async Task LateFeedbackDoesNotAutoContinueAndFieldCheckIsRecorded()
    {
        var admin = await _site.ClientAsync("admin");
        var tag = await TagAsync(admin, "迟到写"); var feedback = await TagAsync(admin, "迟到反馈");
        Set(feedback, 0);
        var seq = await SaveAsync(admin, "反馈迟到" + U(), [Write("w", tag, 5, next: "after", confirm: $"#{feedback} == 1", timeoutMs: 400),
            new { id = "after", type = "end", name = "结束" }]);
        var runId = await StartAsync(admin, seq);
        await Workflow.WaitAsync(runId);
        var run = await RunDetailAsync(admin, runId);
        Assert.Equal("Failed", run.GetProperty("status").GetString());
        var step = Step(run, "w");
        Assert.Contains("timeout", Kinds(step));
        Assert.True(step.GetProperty("needsFieldCheck").GetBoolean());
        // 迟到反馈到位也不得自动续跑。
        Set(feedback, 1);
        await Task.Delay(300);
        var after = await RunDetailAsync(admin, runId);
        Assert.Equal("Failed", after.GetProperty("status").GetString());
        Assert.Equal(1, Collector.Count(tag));

        var bad = await admin.PostAsJsonAsync($"/api/control/runs/{runId}/field-check", new { stepIndex = 1, resolution = "wrong", note = "x" });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var ok = await admin.PostAsJsonAsync($"/api/control/runs/{runId}/field-check", new { stepIndex = 1, resolution = "confirmed", note = "现场确认已执行，人工核对" });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.True((await Ok(ok)).GetProperty("recorded").GetBoolean());
        var checkedRun = await RunDetailAsync(admin, runId);
        Assert.Contains("field-check", Kinds(Step(checkedRun, "w")));
        Assert.False(checkedRun.GetProperty("handoff").GetProperty("needsFieldCheck").GetBoolean());
        // 运行不因现场核对而恢复，也不产生新的写入。
        Assert.Equal("Failed", checkedRun.GetProperty("status").GetString());
        Assert.Equal(1, Collector.Count(tag));
        var duplicate = await admin.PostAsJsonAsync($"/api/control/runs/{runId}/field-check", new { stepIndex = 1, resolution = "confirmed", note = "再次登记" });
        Assert.False((await Ok(duplicate)).GetProperty("recorded").GetBoolean());
        // 普通步骤不接受现场核对登记。
        var notUncertain = await admin.PostAsJsonAsync($"/api/control/runs/{runId}/field-check", new { stepIndex = 2, resolution = "confirmed", note = "x" });
        Assert.Equal(HttpStatusCode.Conflict, notUncertain.StatusCode);
    }

    [Fact]
    public async Task FieldCheckRequiresAreaControlPermission()
    {
        var admin = await _site.ClientAsync("admin");
        var tag = await TagAsync(admin, "权限写");
        Collector.UnknownAfterWrite.Add(tag);
        var seq = await SaveAsync(admin, "核对权限" + U(), [Write("w", tag, 9), new { id = "after", type = "end", name = "结束" }]);
        var runId = await StartAsync(admin, seq);
        await Workflow.WaitAsync(runId);
        Collector.UnknownAfterWrite.Remove(tag);
        var operateRole = (await Ok(await admin.PostAsJsonAsync("/api/roles", new { name = "B区操作" + U(), permissions = new[] { "View", "Control", "AckAlarm" } }))).GetProperty("id").GetInt32();
        var userId = (await Ok(await admin.PostAsJsonAsync("/api/users", new { userName = "opB", password = "secret123", displayName = "B区操作员", role = "None", enabled = true }))).GetProperty("id").GetInt32();
        await Ok(await admin.PutAsJsonAsync($"/api/users/{userId}/assignments", new { assignments = new[] { new { roleId = operateRole, areaId = _site.AreaB } } }));
        var other = await _site.ClientAsync("opB"); // B 区操作员，无 A 区控制权限
        var denied = await other.PostAsJsonAsync($"/api/control/runs/{runId}/field-check", new { stepIndex = 1, resolution = "confirmed", note = "越权核对" });
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        await using var db = await Runtime.CreateDbContextAsync();
        Assert.False(await db.OperationLogs.AnyAsync(x => x.TargetType == ControlFieldCheckService.TargetType && x.TargetId == $"{runId}:1"));
    }
}
