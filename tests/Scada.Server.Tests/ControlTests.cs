using System.Diagnostics;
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

namespace Scada.Server.Tests;

// 现场控制闭环：确认、限幅/变化率、许可互锁、就地/远程、挂牌、双人复核、独立反馈超时、顺控、画面控制与自动化写入。
public sealed class ControlTests : IClassFixture<ControlTests.ControlSite>
{
    private IDbContextFactory<RuntimeDbContext> Runtime() => _site.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();

    public sealed class FakeCollector(IRealtimeCache cache) : ICollectorControl
    {
        public readonly List<(int TagId, double Value)> Writes = [];
        public IReadOnlyList<CollectorDeviceStatus> GetStatuses() => [];
        public void RequestReload() { }
        // 测试用：写入这些测点时模拟设备拒绝（未写入）。
        public readonly HashSet<int> Fail = [];
        // 测试用：底层已有效写入并更新实时值，但回执丢失（Unknown）。覆盖“按下后断网”。
        public readonly HashSet<int> UnknownAfterWrite = [];
        // 测试用：写入成功但回读值异常（模拟现场回读与目标不一致）。
        public readonly Dictionary<int, double> ReadBackOverride = [];
        private readonly Dictionary<int, Queue<GatewayCommandOutcome>> _scripted = [];
        public void Script(int tagId, params GatewayCommandOutcome[] outcomes)
        {
            lock (Writes) _scripted[tagId] = new Queue<GatewayCommandOutcome>(outcomes);
        }
        public Task<CommandExecutionResult> WriteAsync(int deviceId, Tag tag, double value, CancellationToken cancellationToken = default)
        {
            lock (Writes)
            {
                if (_scripted.TryGetValue(tag.Id, out var scripted) && scripted.Count > 0)
                {
                    var outcome = scripted.Dequeue();
                    if (scripted.Count == 0) _scripted.Remove(tag.Id);
                    if (outcome == GatewayCommandOutcome.Confirmed)
                    {
                        Writes.Add((tag.Id, value));
                        var scriptedReadBack = ReadBackOverride.TryGetValue(tag.Id, out var overrideValue) ? overrideValue : value;
                        cache.Set(new TagValue(tag.Id, scriptedReadBack, TagQuality.Good, ScadaTime.NowMs()));
                        return Task.FromResult(new CommandExecutionResult(true, "写入成功", scriptedReadBack, outcome));
                    }
                    var message = outcome switch
                    {
                        GatewayCommandOutcome.NotSent => "模拟未下发",
                        GatewayCommandOutcome.Unknown => "模拟结果未知",
                        _ => "模拟写入失败"
                    };
                    return Task.FromResult(new CommandExecutionResult(false, message, null, outcome));
                }
                if (Fail.Contains(tag.Id)) return Task.FromResult(new CommandExecutionResult(false, "模拟设备拒绝写入", null, GatewayCommandOutcome.Failed));
            }
            lock (Writes) Writes.Add((tag.Id, value));
            var actualReadBack = ReadBackOverride.TryGetValue(tag.Id, out var readBackOverride) ? readBackOverride : value;
            cache.Set(new TagValue(tag.Id, actualReadBack, TagQuality.Good, ScadaTime.NowMs()));
            if (UnknownAfterWrite.Contains(tag.Id))
                return Task.FromResult(new CommandExecutionResult(false, "已写入但回执丢失（模拟断网）", actualReadBack, GatewayCommandOutcome.Unknown));
            return Task.FromResult(new CommandExecutionResult(true, "写入成功", actualReadBack, GatewayCommandOutcome.Confirmed));
        }
        public int Count(int tagId) { lock (Writes) return Writes.Count(x => x.TagId == tagId); }
    }

    public class ControlSite : AuthorizationTests.Site
    {
        protected override void ConfigureSettings(IWebHostBuilder b)
        {
            b.UseSetting("Scada:ControlRequireConfirmByDefault", "false");
            b.UseSetting("Scada:ControlFeedbackPollMs", "20");
        }

        protected override void ConfigureServices(IServiceCollection services)
        {
            services.RemoveAll<ICollectorControl>();
            services.AddSingleton<FakeCollector>(); services.AddSingleton<ICollectorControl>(sp => sp.GetRequiredService<FakeCollector>());
        }
        public override async Task InitializeAsync()
        {
            await base.InitializeAsync();
            // 控制测试用 FakeCollector 代替下发；真实采集引擎仍作为后台服务运行时，会轮询已启用的设备 A（地址不可达）
            // 并把其测点批量标为通信故障，覆盖测试直接写入的实时值（FeedbackTimeout 偶发失败的根因）。因此停止真实采集。
            await Services.GetRequiredService<Scada.Collector.CollectorEngine>().StopAsync(CancellationToken.None);
            var admin = await ClientAsync("admin");
            var device = await admin.GetFromJsonAsync<JsonElement>($"/api/devices/{DeviceA}");
            var body = JsonSerializer.SerializeToNode(DeviceBody(device, AreaA))!.AsObject(); body["enabled"] = true;
            var r = await admin.PutAsJsonAsync($"/api/devices/{DeviceA}", body); r.EnsureSuccessStatusCode();
        }
    }

    private readonly ControlSite _site;
    public ControlTests(ControlSite site) => _site = site;
    private FakeCollector Collector => _site.Services.GetRequiredService<FakeCollector>();
    private void Set(int tagId, double value) => _site.Services.GetRequiredService<IRealtimeCache>().Set(new TagValue(tagId, value, TagQuality.Good, ScadaTime.NowMs()));
    private static string U() => Guid.NewGuid().ToString("N")[..5];

    private static async Task<JsonElement> Ok(HttpResponseMessage r)
    {
        Assert.True(r.IsSuccessStatusCode, $"{r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
        return r.StatusCode == HttpStatusCode.NoContent || r.StatusCode == HttpStatusCode.Accepted ? default : await r.Content.ReadFromJsonAsync<JsonElement>();
    }
    private async Task<int> TagAsync(HttpClient admin, string name, int? device = null) =>
        (await Ok(await admin.PostAsJsonAsync("/api/tags", _site.TagBody(device ?? _site.DeviceA, name + U())))).GetProperty("id").GetInt32();
    private static object Point(bool confirm = false, bool dual = false, string? permit = null, string? permitMessage = null, double? min = null, double? max = null, double? step = null,
        string? feedback = null, int feedbackMs = 10000, bool freshReference = false) =>
        new { requireConfirm = confirm, requireFreshReference = freshReference, dualApproval = dual, approvalTimeoutSec = 300, permitExpression = permit, permitMessage, limitMin = min, limitMax = max, maxStep = step, feedbackExpression = feedback, feedbackTimeoutMs = feedbackMs };
    private static async Task<JsonElement> WriteAsync(HttpClient c, int tag, double value, bool confirmed = true)
    {
        if (confirmed) await Ok(await c.PostAsJsonAsync("/api/control/check", new { tagId = tag, value }));
        return await Ok(await c.PostAsJsonAsync("/api/commands", new { tagId = tag, value, requestId = Guid.NewGuid(), confirmed }));
    }

    [Fact]
    public async Task ConfirmLimitsRateAndPermitAreEnforcedAndAudited()
    {
        var admin = await _site.ClientAsync("admin"); var op = await _site.ClientAsync("opA");
        var tag = await TagAsync(admin, "阀位"); var permit = await TagAsync(admin, "许可");
        Assert.Equal(HttpStatusCode.Forbidden, (await op.PutAsJsonAsync($"/api/control/points/{tag}", Point())).StatusCode); // 操作员无配置权限
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync($"/api/control/points/{tag}", Point(permit: "#999999 > 0"))).StatusCode);
        await Ok(await admin.PutAsJsonAsync($"/api/control/points/{tag}", Point(confirm: true, permit: $"#{permit} > 0", permitMessage: "泵未就绪", min: 0, max: 100, step: 20)));
        Set(tag, 10); Set(permit, 0);

        var check = await Ok(await op.PostAsJsonAsync("/api/control/check", new { tagId = tag, value = 50 }));
        var reasons = check.GetProperty("refusals").EnumerateArray().Select(x => x.GetString()!).ToList();
        Assert.Contains(reasons, x => x.Contains("单次变化 40 超过限制 20")); Assert.Contains(reasons, x => x.Contains("泵未就绪"));
        Assert.True(check.GetProperty("requireConfirm").GetBoolean());

        Set(permit, 1);
        var unconfirmed = await WriteAsync(op, tag, 15, confirmed: false);
        Assert.False(unconfirmed.GetProperty("success").GetBoolean()); Assert.Contains("确认", unconfirmed.GetProperty("message").GetString());
        var unconfirmedError = unconfirmed.GetProperty("error");
        Assert.Equal("control.confirm_required", unconfirmedError.GetProperty("code").GetString());
        Assert.Equal("business", unconfirmedError.GetProperty("category").GetString());
        Assert.False(unconfirmedError.GetProperty("retryable").GetBoolean());
        Assert.False(unconfirmedError.GetProperty("details").GetProperty("deviceTimeout").GetBoolean());
        Assert.Contains("超出操作限幅", (await WriteAsync(op, tag, 120)).GetProperty("message").GetString());
        Assert.Equal(0, Collector.Count(tag));
        var ok = await WriteAsync(op, tag, 25);
        Assert.True(ok.GetProperty("success").GetBoolean(), ok.ToString()); Assert.Equal(25, ok.GetProperty("readBack").GetDouble()); Assert.Equal(1, Collector.Count(tag));
        Assert.NotNull(await _site.LastLogAsync(x => x.TagId == tag && x.Action.StartsWith("控制被拒绝") && x.Result!.Contains("超出操作限幅")));
        Assert.NotNull(await _site.LastLogAsync(x => x.TagId == tag && x.Action.StartsWith("控制写入") && x.Result!.StartsWith("成功")));
        // 许可条件引用的测点无有效值视为不满足
        _site.Services.GetRequiredService<IRealtimeCache>().Set(new TagValue(permit, 1, TagQuality.Bad, ScadaTime.NowMs()));
        Assert.Contains("无有效值", (await WriteAsync(op, tag, 30)).GetProperty("message").GetString());
    }

    [Fact]
    public async Task LocalModeAndLockoutsBlockCommandsWithAreaPermissions()
    {
        var admin = await _site.ClientAsync("admin"); var op = await _site.ClientAsync("opA"); var cfg = await _site.ClientAsync("cfgA");
        var tag = await TagAsync(admin, "开关"); Set(tag, 0);
        Assert.Equal(HttpStatusCode.Forbidden, (await op.PutAsJsonAsync($"/api/control/modes/{_site.DeviceB}", new { mode = "Local", reason = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await op.PutAsJsonAsync($"/api/control/modes/{_site.DeviceA}", new { mode = "Local", reason = "" })).StatusCode);
        await Ok(await op.PutAsJsonAsync($"/api/control/modes/{_site.DeviceA}", new { mode = "Local", reason = "现场调试" }));
        var localDenied = await WriteAsync(op, tag, 1);
        Assert.Contains("就地控制", localDenied.GetProperty("message").GetString());
        Assert.Equal("control.device_local", localDenied.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal("business", localDenied.GetProperty("error").GetProperty("category").GetString());
        Assert.False(localDenied.GetProperty("error").GetProperty("retryable").GetBoolean());
        await Ok(await op.PutAsJsonAsync($"/api/control/modes/{_site.DeviceA}", new { mode = "Remote", reason = "调试结束" }));
        Assert.NotNull(await _site.LastLogAsync(x => x.Action.Contains("切换控制权") && x.Action.Contains("就地")));

        Assert.Equal(HttpStatusCode.Forbidden, (await op.PostAsJsonAsync("/api/control/lockouts", new { tagId = _site.TagB, kind = "NoOperate", reason = "x" })).StatusCode);
        var no = await Ok(await op.PostAsJsonAsync("/api/control/lockouts", new { tagId = tag, kind = "NoOperate", reason = "管线泄漏" }));
        Assert.Contains("禁止操作", (await WriteAsync(op, tag, 1)).GetProperty("message").GetString());
        Assert.Contains("禁止操作", (await WriteAsync(admin, tag, 1)).GetProperty("message").GetString()); // 管理员同样被拒
        await Ok(await op.PostAsJsonAsync($"/api/control/lockouts/{no.GetProperty("id").GetInt32()}/remove", new { reason = "已修复" }));

        var maint = await Ok(await admin.PostAsJsonAsync("/api/control/lockouts", new { deviceId = _site.DeviceA, kind = "Maintenance", reason = "检修 A 区" }));
        Assert.Contains("仅挂牌人可操作", (await WriteAsync(op, tag, 1)).GetProperty("message").GetString());
        Assert.True((await WriteAsync(admin, tag, 1)).GetProperty("success").GetBoolean()); // 挂牌人本人可检修调试
        var id = maint.GetProperty("id").GetInt32();
        Assert.Equal(HttpStatusCode.Forbidden, (await op.PostAsJsonAsync($"/api/control/lockouts/{id}/remove", new { reason = "x" })).StatusCode); // 非挂牌人
        await Ok(await cfg.PostAsJsonAsync($"/api/control/lockouts/{id}/remove", new { reason = "检修完成，代为摘牌" })); // 区域配置管理员
        Assert.True((await WriteAsync(op, tag, 0)).GetProperty("success").GetBoolean());
        Assert.NotNull(await _site.LastLogAsync(x => x.Action.StartsWith("摘牌") && x.UserName == "cfgA"));
    }

    [Fact]
    public async Task DualApprovalNeedsAnotherAuthorizedUserAndRechecksOnApproval()
    {
        await using var runtime = await Runtime().CreateDbContextAsync();
        var admin = await _site.ClientAsync("admin"); var op = await _site.ClientAsync("opA"); var second = await _site.ClientAsync("watchA");
        var tag = await TagAsync(admin, "主阀"); Set(tag, 0);
        await Ok(await admin.PutAsJsonAsync($"/api/control/points/{tag}", Point(dual: true, max: 100)));
        var pending = await WriteAsync(op, tag, 40);
        Assert.True(pending.GetProperty("pending").GetBoolean()); Assert.Equal(0, Collector.Count(tag));
        var id = pending.GetProperty("approvalId").GetGuid();
        Assert.Equal(HttpStatusCode.Forbidden, (await op.PostAsJsonAsync($"/api/control/requests/{id}/approve", new { comment = "" })).StatusCode); // 不能自批
        var list = await Ok(await second.GetAsync("/api/control/requests?status=Pending"));
        Assert.Contains(list.EnumerateArray(), x => x.GetProperty("request").GetProperty("id").GetGuid() == id);
        var approved = await Ok(await second.PostAsJsonAsync($"/api/control/requests/{id}/approve", new { comment = "已核对" }));
        Assert.True(approved.GetProperty("result").GetProperty("success").GetBoolean()); Assert.Equal(1, Collector.Count(tag));
        Assert.Equal(HttpStatusCode.Conflict, (await second.PostAsJsonAsync($"/api/control/requests/{id}/approve", new { comment = "" })).StatusCode); // 不会重复执行
        var log = await _site.LastLogAsync(x => x.TagId == tag && x.Action.StartsWith("控制写入"));
        Assert.Contains("watchA", log!.Details); Assert.Equal("opA", log.UserName);

        // 批准时重新检查：申请后挂了禁止操作牌，批准也不执行。
        var again = (await WriteAsync(op, tag, 50)).GetProperty("approvalId").GetGuid();
        var lockout = await Ok(await admin.PostAsJsonAsync("/api/control/lockouts", new { tagId = tag, kind = "NoOperate", reason = "临时禁止" }));
        var refused = await Ok(await second.PostAsJsonAsync($"/api/control/requests/{again}/approve", new { comment = "" }));
        Assert.False(refused.GetProperty("result").GetProperty("success").GetBoolean()); Assert.Equal("Failed", refused.GetProperty("request").GetProperty("status").GetString());
        await Ok(await admin.PostAsJsonAsync($"/api/control/lockouts/{lockout.GetProperty("id").GetInt32()}/remove", new { reason = "解除" }));
        // 驳回与超时
        var rejected = (await WriteAsync(op, tag, 60)).GetProperty("approvalId").GetGuid();
        Assert.Equal("Rejected", (await Ok(await second.PostAsJsonAsync($"/api/control/requests/{rejected}/reject", new { comment = "不需要" }))).GetProperty("request").GetProperty("status").GetString());
        var expired = (await WriteAsync(op, tag, 60)).GetProperty("approvalId").GetGuid();
        await using (var db = await _site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>().CreateDbContextAsync())
            await runtime.ControlRequests.Where(x => x.Id == expired).ExecuteUpdateAsync(x => x.SetProperty(r => r.ExpiresTs, 1));
        Assert.Equal(HttpStatusCode.Conflict, (await second.PostAsJsonAsync($"/api/control/requests/{expired}/approve", new { comment = "" })).StatusCode);
        Assert.Equal(1, Collector.Count(tag));
        // 自动化（计算脚本）不能写需要复核的测点
        var script = await _site.Services.GetRequiredService<ControlCommandService>().ExecuteAsync(tag, 10, null, "脚本");
        Assert.False(script.Success); Assert.Contains("双人复核", script.Message);
    }

    [Fact]
    public async Task ConcurrentApprovalsExecuteControlOnlyOnce()
    {
        var admin = await _site.ClientAsync("admin"); var op = await _site.ClientAsync("opA"); var second = await _site.ClientAsync("watchA");
        var tag = await TagAsync(admin, "并发阀"); Set(tag, 0);
        await Ok(await admin.PutAsJsonAsync($"/api/control/points/{tag}", Point(dual: true, max: 100)));
        var id = (await WriteAsync(op, tag, 40)).GetProperty("approvalId").GetGuid();

        // 两个复核请求同时到达：旧实现是无条件更新状态，两人都能通过 Pending 检查，控制会下发两次。
        // 现在用条件更新抢占（Pending → Executing），只有一个复核人能继续执行。
        var responses = await Task.WhenAll(
            second.PostAsJsonAsync($"/api/control/requests/{id}/approve", new { comment = "并发 A" }),
            second.PostAsJsonAsync($"/api/control/requests/{id}/approve", new { comment = "并发 B" }));

        Assert.Equal(1, responses.Count(x => x.IsSuccessStatusCode));
        Assert.Equal(1, responses.Count(x => x.StatusCode == HttpStatusCode.Conflict));
        Assert.Equal(1, Collector.Count(tag));

        await using var runtime = await Runtime().CreateDbContextAsync();
        var stored = await runtime.ControlRequests.AsNoTracking().SingleAsync(x => x.Id == id);
        Assert.Equal(ControlRequestStatus.Executed, stored.Status);
    }

    [Fact]
    public async Task RequestCancellationStopsFeedbackWaitAndMarksResultUnknown()
    {
        var admin = await _site.ClientAsync("admin");
        var valve = await TagAsync(admin, "取消阀"); var position = await TagAsync(admin, "取消反馈");
        Set(valve, 0); Set(position, 0);
        await Ok(await admin.PutAsJsonAsync($"/api/control/points/{valve}", Point(feedback: $"#{position} >= 90", feedbackMs: 600_000)));
        var service = _site.Services.GetRequiredService<ControlCommandService>();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        var result = await service.SubmitAsync(new ControlSubmission(valve, 1, new ControlActor(null, "cancel-test"), ControlOrigin.Operator,
            "请求取消测试", Confirmed: true, RequestId: Guid.NewGuid()), cancellation.Token).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(result.Success);
        Assert.Equal(GatewayCommandOutcome.Unknown, result.Outcome);
        Assert.Contains("取消", result.Message);
        Assert.NotNull(await _site.LastLogAsync(x => x.TagId == valve && x.Action.StartsWith("控制写入") && x.Result!.Contains("取消")));
    }

    [Fact]
    public async Task FeedbackOutcomesAreClassifiedAndUnknownNeverRetriesWrite()
    {
        var admin = await _site.ClientAsync("admin");
        var valve = await TagAsync(admin, "分类阀"); var position = await TagAsync(admin, "分类反馈");
        Set(valve, 0); Set(position, 0);
        await Ok(await admin.PutAsJsonAsync($"/api/control/points/{valve}", Point(feedback: $"#{position} >= 90", feedbackMs: 5000)));
        var cache = _site.Services.GetRequiredService<IRealtimeCache>();

        // 数据质量异常：立即失败并给出明确原因，命令结果未知，写入只发生一次。
        cache.Set(new TagValue(position, 0, TagQuality.Bad, ScadaTime.NowMs(), Error: "反馈通道故障"));
        var sw = Stopwatch.StartNew();
        var bad = await WriteAsync(admin, valve, 1);
        sw.Stop();
        Assert.False(bad.GetProperty("success").GetBoolean());
        Assert.Equal("Unknown", bad.GetProperty("outcome").GetString());
        var badMessage = bad.GetProperty("message").GetString()!;
        Assert.Contains("数据质量异常", badMessage);
        Assert.Contains("反馈通道故障", badMessage);
        Assert.True(sw.ElapsedMilliseconds < 2000);
        Assert.Equal(1, Collector.Count(valve));

        // 数据过期：立即按 Stale 判定，不空等到 5 秒超时，也不自动重发。
        cache.Set(new TagValue(position, 0, TagQuality.Good, ScadaTime.NowMs() - 60_000));
        sw.Restart();
        var stale = await WriteAsync(admin, valve, 0.5);
        sw.Stop();
        Assert.False(stale.GetProperty("success").GetBoolean());
        Assert.Equal("Unknown", stale.GetProperty("outcome").GetString());
        Assert.Contains("数据过期", stale.GetProperty("message").GetString());
        Assert.True(sw.ElapsedMilliseconds < 2000);
        Assert.Equal(2, Collector.Count(valve));

        // 仿真输入属于无法判定：返回明确原因，结果未知，仍不自动重发。
        cache.Set(new TagValue(position, 0, TagQuality.Good, ScadaTime.NowMs(), Simulated: true));
        var simulated = await WriteAsync(admin, valve, 0.25);
        Assert.False(simulated.GetProperty("success").GetBoolean());
        Assert.Equal("Unknown", simulated.GetProperty("outcome").GetString());
        Assert.Contains("无法判定", simulated.GetProperty("message").GetString());
        Assert.Equal(3, Collector.Count(valve));
    }

    [Fact]
    public async Task FeedbackTimeoutIsFailureAndSequencesStopAtFirstFailedStep()
    {
        var admin = await _site.ClientAsync("admin"); var op = await _site.ClientAsync("opA");
        var valve = await TagAsync(admin, "阀门"); var position = await TagAsync(admin, "阀位反馈"); var pump = await TagAsync(admin, "泵"); var last = await TagAsync(admin, "末步");
        Set(valve, 0); Set(position, 0); Set(pump, 0); Set(last, 0);
        await Ok(await admin.PutAsJsonAsync($"/api/control/points/{valve}", Point(feedback: $"#{position} >= 90", feedbackMs: 300)));
        var timedOut = await WriteAsync(op, valve, 1);
        Assert.False(timedOut.GetProperty("success").GetBoolean()); Assert.Contains("反馈超时", timedOut.GetProperty("message").GetString());
        Assert.Equal("Unknown", timedOut.GetProperty("outcome").GetString());
        var timeoutError = timedOut.GetProperty("error");
        Assert.Equal("control.feedback_timeout", timeoutError.GetProperty("code").GetString());
        Assert.Equal("communication", timeoutError.GetProperty("category").GetString());
        Assert.True(timeoutError.GetProperty("retryable").GetBoolean());
        Assert.True(timeoutError.GetProperty("details").GetProperty("deviceTimeout").GetBoolean());
        Assert.True(timeoutError.GetProperty("details").GetProperty("requiresReconciliation").GetBoolean());
        Assert.False(string.IsNullOrWhiteSpace(timeoutError.GetProperty("traceId").GetString()));
        Set(position, 95);
        Assert.True((await WriteAsync(op, valve, 1)).GetProperty("success").GetBoolean());

        Set(position, 0);
        object Step(string name, int tag, double value, string? confirm = null, int timeout = 300) => new { name, tagId = tag, value, confirmExpression = confirm, timeoutMs = timeout, delayMs = 0 };
        var bad = await op.PostAsJsonAsync("/api/control/sequences", new { name = "x", areaId = _site.AreaA, steps = new[] { Step("a", valve, 1) } });
        Assert.Equal(HttpStatusCode.Forbidden, bad.StatusCode);
        var name = "启泵" + U();
        var sequence = await Ok(await admin.PostAsJsonAsync("/api/control/sequences", new
        {
            name, areaId = _site.AreaA, description = "开阀→等反馈→启泵→末步", dualApproval = false,
            steps = new[] { Step("开泵前确认", pump, 0, $"#{pump} == 0"), Step("启泵", pump, 1, $"#{position} >= 90"), Step("末步", last, 1) }
        }));
        var id = sequence.GetProperty("id").GetInt32();
        Assert.Equal(HttpStatusCode.BadRequest, (await op.PostAsJsonAsync($"/api/control/sequences/{id}/start", new { confirmed = false })).StatusCode);
        var started = await Ok(await op.StartSequenceAsync(id));
        var runId = started.GetProperty("runId").GetInt32();
        await _site.Services.GetRequiredService<ControlWorkflowService>().WaitAsync(runId);
        var run = await Ok(await op.GetAsync($"/api/control/runs/{runId}"));
        Assert.Equal("Failed", run.GetProperty("status").GetString()); Assert.Contains("第 2 步", run.GetProperty("message").GetString());
        var steps = run.GetProperty("steps").EnumerateArray().Select(x => x.GetProperty("status").GetString()!).ToArray();
        Assert.Equal(["done", "failed", "skipped"], steps);
        Assert.Equal(0, Collector.Count(last));
        Assert.NotNull(await _site.LastLogAsync(x => x.Action == $"顺控结束 {name}" && x.Result!.StartsWith("失败")));

        // 需复核的顺控：另一人批准后执行，且完成条件满足时全部完成。
        Set(position, 95);
        var current = await Ok(await admin.GetAsync("/api/control/sequences"));
        var revision = current.EnumerateArray().Single(x => x.GetProperty("id").GetInt32() == id).GetProperty("revision").GetInt64();
        await Ok(await admin.PutAsJsonAsync($"/api/control/sequences/{id}", new { name, areaId = _site.AreaA, dualApproval = true, revision,
            steps = new[] { Step("启泵", pump, 1, $"#{position} >= 90"), Step("末步", last, 1) } }));
        await Ok(await admin.PutAsJsonAsync($"/api/control/points/{last}", Point(dual: true))); // 步骤测点需复核：只有已复核的顺控可写
        var pending = await Ok(await op.StartSequenceAsync(id));
        Assert.True(pending.GetProperty("pending").GetBoolean());
        var approval = await Ok(await (await _site.ClientAsync("watchA")).PostAsJsonAsync($"/api/control/requests/{pending.GetProperty("approvalId").GetGuid()}/approve", new { comment = "同意" }));
        var second = approval.GetProperty("runId").GetInt32();
        await _site.Services.GetRequiredService<ControlWorkflowService>().WaitAsync(second);
        var done = await Ok(await op.GetAsync($"/api/control/runs/{second}"));
        Assert.True(done.GetProperty("status").GetString() == "Completed", done.GetRawText()); Assert.Equal("watchA", done.GetProperty("approvedBy").GetString());
        Assert.Equal(1, Collector.Count(last));
    }

    [Fact]
    public async Task ScreenRuntimeCommandsGoThroughTheSameControlChecks()
    {
        var admin = await _site.ClientAsync("admin"); var op = await _site.ClientAsync("opA");
        var tag = await TagAsync(admin, "画面阀"); Set(tag, 0);
        await Ok(await admin.PutAsJsonAsync($"/api/control/points/{tag}", Point(confirm: true, max: 50)));
        var u = U();
        var screen = (await Ok(await admin.PostAsJsonAsync("/api/screens", new { name = "控制画面" + u }))).GetProperty("id").GetInt32();
        var document = new { schemaVersion = 1, width = 800, height = 600, background = "#101b2d", nodes = new object[] {
            new { id = "open", type = "button", x = 10, y = 10, width = 100, height = 40, text = "开", action = new { type = "command", tagId = tag, value = 30 } },
            new { id = "over", type = "button", x = 10, y = 60, width = 100, height = 40, text = "超限", action = new { type = "command", tagId = tag, value = 80 } } } };
        await Ok(await admin.PutAsJsonAsync($"/api/screens/{screen}", new { name = "控制画面" + u, document, revision = 1 }));
        var published = await Ok(await admin.PostAsJsonAsync($"/api/screens/{screen}/publish", new { revision = 2 }));
        var rev = published.GetProperty("publishedRevision").GetInt32();
        async Task<JsonElement> Act(string node, bool confirmed) => await Ok(await op.PostAsJsonAsync($"/api/screens/{screen}/actions/{node}", new { publishedRevision = rev, requestId = Guid.NewGuid(), confirmed }));
        Assert.Contains("确认", (await Act("open", false)).GetProperty("message").GetString());
        Assert.Contains("超出操作限幅", (await Act("over", true)).GetProperty("message").GetString());
        await Ok(await op.PostAsJsonAsync("/api/control/check", new { tagId = tag, value = 30 }));
        Assert.True((await Act("open", true)).GetProperty("success").GetBoolean());
        var log = await _site.LastLogAsync(x => x.TagId == tag && x.Action.StartsWith("控制写入"));
        Assert.Contains("Screen", log!.Details); Assert.Contains("控制画面", log.Details);
    }

    [Fact]
    public async Task AreaUserStillSeesOwnLockoutWhenNewerForeignLockoutsFillThePage()
    {
        await using var runtime = await Runtime().CreateDbContextAsync();
        var op = await _site.ClientAsync("opA");
        var reason = "本区挂牌" + U();
        var factory = _site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
        await using var db = await factory.CreateDbContextAsync();
        var own = new ControlLockout { DeviceId = _site.DeviceA, Kind = ControlLockoutKind.NoOperate, Reason = reason, PlacedBy = "admin", PlacedTs = 1 };
        var foreign = Enumerable.Range(0, 500).Select(i => new ControlLockout { DeviceId = _site.DeviceB, Kind = ControlLockoutKind.NoOperate, Reason = "外区" + i, PlacedBy = "admin", PlacedTs = 2 }).ToList();
        runtime.ControlLockouts.Add(own);
        runtime.ControlLockouts.AddRange(foreign);
        await db.SaveChangesAsync();
        await runtime.SaveChangesAsync();
        try
        {
            var listed = await op.GetFromJsonAsync<JsonElement[]>("/api/control/lockouts?all=true");
            Assert.Contains(listed!, x => x.GetProperty("reason").GetString() == reason);
            Assert.DoesNotContain(listed!, x => x.GetProperty("deviceId").ValueKind != JsonValueKind.Null && x.GetProperty("deviceId").GetInt32() == _site.DeviceB);
        }
        finally
        {
            runtime.ControlLockouts.Remove(own);
            runtime.ControlLockouts.RemoveRange(foreign);
            await db.SaveChangesAsync();
            await runtime.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task PendingApprovalStaysVisibleWhenNewerRequestsFillThePage()
    {
        await using var runtime = await Runtime().CreateDbContextAsync();
        var op = await _site.ClientAsync("opA");
        var marker = "待复核" + U();
        var factory = _site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
        await using var db = await factory.CreateDbContextAsync();
        var pending = new ControlRequest
        {
            Id = Guid.NewGuid(), Kind = "command", TagId = _site.TagA, Value = 1, Source = marker,
            RequestedByUserId = 1, RequestedBy = "admin", RequestedTs = 1, ExpiresTs = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeMilliseconds(),
            Status = ControlRequestStatus.Pending
        };
        var newer = Enumerable.Range(0, 300).Select(i => new ControlRequest
        {
            Id = Guid.NewGuid(), Kind = "command", TagId = _site.TagA, Value = i, Source = "本区已完成" + i,
            RequestedByUserId = 1, RequestedBy = "admin", RequestedTs = 3_000 + i, ExpiresTs = 1,
            Status = ControlRequestStatus.Executed
        }).ToList();
        var foreign = Enumerable.Range(0, 300).Select(i => new ControlRequest
        {
            Id = Guid.NewGuid(), Kind = "command", TagId = _site.TagB, Value = i, Source = "外区" + i,
            RequestedByUserId = 1, RequestedBy = "admin", RequestedTs = 2_000 + i, ExpiresTs = 1,
            Status = ControlRequestStatus.Executed
        }).ToList();
        runtime.ControlRequests.Add(pending);
        runtime.ControlRequests.AddRange(newer);
        runtime.ControlRequests.AddRange(foreign);
        await db.SaveChangesAsync();
        await runtime.SaveChangesAsync();
        try
        {
            var listed = await op.GetFromJsonAsync<JsonElement[]>("/api/control/requests");
            Assert.Contains(listed!, x => x.GetProperty("request").GetProperty("source").GetString() == marker);
            Assert.DoesNotContain(listed!, x => x.GetProperty("request").GetProperty("tagId").ValueKind != JsonValueKind.Null && x.GetProperty("request").GetProperty("tagId").GetInt32() == _site.TagB);
        }
        finally
        {
            runtime.ControlRequests.Remove(pending);
            runtime.ControlRequests.RemoveRange(newer);
            runtime.ControlRequests.RemoveRange(foreign);
            await db.SaveChangesAsync();
            await runtime.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task RequireFreshReferenceBlocksMissingAndStaleValues()
    {
        var admin = await _site.ClientAsync("admin"); var op = await _site.ClientAsync("opA");
        var tag = await TagAsync(admin, "参考值");
        await Ok(await admin.PutAsJsonAsync($"/api/control/points/{tag}", Point(freshReference: true)));

        static List<string> Refusals(JsonElement check) =>
            check.GetProperty("refusals").EnumerateArray().Select(x => x.GetString()!).ToList();
        Assert.Contains(Refusals(await Ok(await op.PostAsJsonAsync("/api/control/check", new { tagId = tag, value = 1 }))), x => x.Contains("参考值不可用"));

        Set(tag, 5);
        Assert.Empty(Refusals(await Ok(await op.PostAsJsonAsync("/api/control/check", new { tagId = tag, value = 1 }))));

        _site.Services.GetRequiredService<IRealtimeCache>().Set(new TagValue(tag, 5, TagQuality.Good, ScadaTime.NowMs() - 60_000));
        Assert.Contains(Refusals(await Ok(await op.PostAsJsonAsync("/api/control/check", new { tagId = tag, value = 1 }))), x => x.Contains("参考值不可用"));
    }
}
