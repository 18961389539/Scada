using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Data;
using Scada.Engine.Control;

namespace Scada.Server.Tests;

// 带分支的顺控：条件分支、并行（all/any）汇合、跳转循环上限、失败处理（继续/转向）、静态校验、旧格式兼容与工程包。
public sealed class SequenceBranchTests : IClassFixture<ControlTests.ControlSite>
{
    private readonly ControlTests.ControlSite _site;
    public SequenceBranchTests(ControlTests.ControlSite site) => _site = site;
    private ControlTests.FakeCollector Collector => _site.Services.GetRequiredService<ControlTests.FakeCollector>();
    private void Set(int tagId, double value) => _site.Services.GetRequiredService<IRealtimeCache>().Set(new TagValue(tagId, value, TagQuality.Good, ScadaTime.NowMs()));
    private static string U() => Guid.NewGuid().ToString("N")[..5];

    private static async Task<JsonElement> Ok(HttpResponseMessage r)
    {
        Assert.True(r.IsSuccessStatusCode, $"{r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
        return r.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.Accepted ? default : await r.Content.ReadFromJsonAsync<JsonElement>();
    }
    private async Task<int> TagAsync(HttpClient admin, string name) =>
        (await Ok(await admin.PostAsJsonAsync("/api/tags", _site.TagBody(_site.DeviceA, name + U())))).GetProperty("id").GetInt32();
    private Task<HttpResponseMessage> SaveAsync(HttpClient c, string name, object[] steps) =>
        c.PostAsJsonAsync("/api/control/sequences", new { name, areaId = _site.AreaA, dualApproval = false, steps });
    private async Task<JsonElement> RunAsync(HttpClient c, int sequenceId)
    {
        var runId = (await Ok(await c.StartSequenceAsync(sequenceId))).GetProperty("runId").GetInt32();
        await _site.Services.GetRequiredService<ControlWorkflowService>().WaitAsync(runId);
        return await Ok(await c.GetAsync($"/api/control/runs/{runId}"));
    }
    private static JsonElement Step(JsonElement run, string id) => run.GetProperty("steps").EnumerateArray().Single(x => x.GetProperty("stepId").GetString() == id);
    private static object Write(string id, int tag, double value, string? next = null, string? onFailure = null, string? onFailureGoto = null, string? confirm = null, int timeoutMs = 2000) =>
        new { id, type = "write", name = id, tagId = tag, value, next, onFailure, onFailureGoto, confirmExpression = confirm, timeoutMs, delayMs = 0 };

    [Fact]
    public async Task ConditionalBranchWritesOnlyTheSelectedPath()
    {
        var admin = await _site.ClientAsync("admin");
        var sel = await TagAsync(admin, "选择"); var a = await TagAsync(admin, "甲"); var b = await TagAsync(admin, "乙");
        var seq = await Ok(await SaveAsync(admin, "条件" + U(), [
            new { id = "c", type = "condition", name = "选择", expression = $"#{sel} == 1", then = "wa", @else = "wb" },
            Write("wa", a, 5, next: "done"), Write("wb", b, 7, next: "done"), new { id = "done", type = "end", name = "结束" }]));
        Set(sel, 0);
        var run = await RunAsync(admin, seq.GetProperty("id").GetInt32());
        Assert.Equal("Completed", run.GetProperty("status").GetString());
        Assert.Equal(0, Collector.Count(a)); Assert.Equal(1, Collector.Count(b));
        Assert.Equal("skipped", Step(run, "wa").GetProperty("status").GetString());
        Assert.Contains("不成立", Step(run, "c").GetProperty("message").GetString());
        Assert.Equal("else", Step(run, "c").GetProperty("exitKind").GetString());
        Assert.Equal("wb", Step(run, "c").GetProperty("exitTo").GetString());

        // 条件引用的测点无有效值：按失败处理，不猜测分支
        _site.Services.GetRequiredService<IRealtimeCache>().Set(new TagValue(sel, 0, TagQuality.Bad, ScadaTime.NowMs()));
        var bad = await RunAsync(admin, seq.GetProperty("id").GetInt32());
        Assert.Equal("Failed", bad.GetProperty("status").GetString()); Assert.Contains("无法判定", bad.GetProperty("message").GetString());
        Assert.Equal(1, Collector.Count(b));
    }

    [Fact]
    public async Task ParallelAllAndAnyJoin()
    {
        var admin = await _site.ClientAsync("admin");
        var a = await TagAsync(admin, "并甲"); var b = await TagAsync(admin, "并乙"); var never = await TagAsync(admin, "永不"); var after = await TagAsync(admin, "汇后");
        Set(never, 0);
        var all = await Ok(await SaveAsync(admin, "并行全" + U(), [
            new { id = "p", type = "parallel", name = "同时开", branches = new[] { "ba", "bb" }, join = "j" },
            Write("ba", a, 1, next: "j"), Write("bb", b, 1, next: "j"),
            new { id = "j", type = "join", name = "汇合", joinMode = "all" }, Write("after", after, 1)]));
        var run = await RunAsync(admin, all.GetProperty("id").GetInt32());
        Assert.Equal("Completed", run.GetProperty("status").GetString());
        Assert.Equal(1, Collector.Count(a)); Assert.Equal(1, Collector.Count(b)); Assert.Equal(1, Collector.Count(after));
        Assert.Equal("done", Step(run, "j").GetProperty("status").GetString());
        Assert.Equal("join", Step(run, "p").GetProperty("exitKind").GetString());
        Assert.Equal("j", Step(run, "p").GetProperty("exitTo").GetString());
        Assert.Equal("next", Step(run, "ba").GetProperty("exitKind").GetString());
        Assert.Equal("j", Step(run, "ba").GetProperty("exitTo").GetString());
        Assert.Equal("next", Step(run, "j").GetProperty("exitKind").GetString());
        Assert.Equal("after", Step(run, "j").GetProperty("exitTo").GetString());

        // all：一个分支失败（完成条件永不成立）→ 整体失败，汇合后的步骤不执行
        var allFail = await Ok(await SaveAsync(admin, "并行全败" + U(), [
            new { id = "p", type = "parallel", name = "同时开", branches = new[] { "ba", "bb" }, join = "j" },
            Write("ba", a, 2, next: "j"), Write("bb", b, 2, next: "j", confirm: $"#{never} == 1", timeoutMs: 300),
            new { id = "j", type = "join", name = "汇合", joinMode = "all" }, Write("after", after, 2)]));
        var failed = await RunAsync(admin, allFail.GetProperty("id").GetInt32());
        Assert.Equal("Failed", failed.GetProperty("status").GetString());
        Assert.Equal(1, Collector.Count(after));
        Assert.Equal("failed", Step(failed, "j").GetProperty("status").GetString());

        // any：一个分支完成即汇合，另一条在等待中的分支被停止，不再继续写
        var any = await Ok(await SaveAsync(admin, "并行任一" + U(), [
            new { id = "p", type = "parallel", name = "任一", branches = new[] { "ba", "w" }, join = "j" },
            Write("ba", a, 3, next: "j"),
            new { id = "w", type = "wait", name = "长等", expression = $"#{never} == 1", timeoutMs = 600000 }, Write("bw", b, 99, next: "j"),
            new { id = "j", type = "join", name = "汇合", joinMode = "any" }, Write("after", after, 3)]));
        var started = DateTime.UtcNow;
        var anyRun = await RunAsync(admin, any.GetProperty("id").GetInt32());
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(20));
        Assert.Equal("Completed", anyRun.GetProperty("status").GetString());
        Assert.Equal(2, Collector.Count(after));
        Assert.DoesNotContain(Collector.Writes.ToArray(), x => x.TagId == b && x.Value == 99);
    }

    [Fact]
    public async Task LoopGuardAndFailureHandling()
    {
        var admin = await _site.ClientAsync("admin");
        var a = await TagAsync(admin, "循环"); var safe = await TagAsync(admin, "安全");
        var loop = await Ok(await SaveAsync(admin, "循环" + U(), [Write("w", a, 1), new { id = "again", type = "jump", name = "再来", target = "w", maxIterations = 2 }]));
        var run = await RunAsync(admin, loop.GetProperty("id").GetInt32());
        Assert.Equal("Failed", run.GetProperty("status").GetString());
        Assert.Contains("循环超过上限 2 次", run.GetProperty("message").GetString());
        Assert.Equal(3, Step(run, "w").GetProperty("executions").GetInt32());
        Assert.Equal(3, Collector.Count(a));
        Assert.Equal("next", Step(run, "w").GetProperty("exitKind").GetString());
        Assert.Equal("again", Step(run, "w").GetProperty("exitTo").GetString());
        Assert.Equal(JsonValueKind.Null, Step(run, "again").GetProperty("exitKind").ValueKind);

        // 用等待超时制造运行时失败：锁定测点会在 check-start 预检阶段被拒，到不了 OnFailure 处理。
        var divert = await Ok(await SaveAsync(admin, "失败转向" + U(), [
            new { id = "x", type = "wait", name = "等", expression = "1 == 0", timeoutMs = 300, onFailure = "goto", onFailureGoto = "safe" },
            Write("normal", a, 5, next: "end"), Write("safe", safe, 0, next: "end"), new { id = "end", type = "end", name = "结束" }]));
        var d = await RunAsync(admin, divert.GetProperty("id").GetInt32());
        Assert.Equal("Failed", d.GetProperty("status").GetString());
        Assert.Contains("失败处理", d.GetProperty("message").GetString());
        Assert.Equal(1, Collector.Count(safe)); Assert.Equal("skipped", Step(d, "normal").GetProperty("status").GetString());
        Assert.Equal("fail", Step(d, "x").GetProperty("exitKind").GetString());
        Assert.Equal("safe", Step(d, "x").GetProperty("exitTo").GetString());
        Assert.Equal("next", Step(d, "safe").GetProperty("exitKind").GetString());
        Assert.Equal("end", Step(d, "safe").GetProperty("exitTo").GetString());

        var cont = await Ok(await SaveAsync(admin, "失败继续" + U(), [
            new { id = "x", type = "wait", name = "等", expression = "1 == 0", timeoutMs = 300, onFailure = "continue" },
            Write("y", safe, 2)]));
        var c = await RunAsync(admin, cont.GetProperty("id").GetInt32());
        Assert.Equal("Completed", c.GetProperty("status").GetString());
        Assert.Contains("按配置继续", c.GetProperty("message").GetString());
        Assert.Equal(2, Collector.Count(safe));
        Assert.Equal("next", Step(c, "x").GetProperty("exitKind").GetString());
        Assert.Equal("y", Step(c, "x").GetProperty("exitTo").GetString());
    }

    [Fact]
    public async Task GraphValidationRejectsBadSequences()
    {
        var admin = await _site.ClientAsync("admin"); var a = await TagAsync(admin, "校验");
        async Task Bad(string expected, object[] steps)
        {
            var r = await SaveAsync(admin, "坏" + U(), steps);
            Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode); Assert.Contains(expected, await r.Content.ReadAsStringAsync());
        }
        await Bad("没有次数上限的循环", [Write("a", a, 1), Write("b", a, 2, next: "a")]);
        await Bad("不可达", [Write("a", a, 1, next: "c"), Write("b", a, 2), new { id = "c", type = "end", name = "c" }]);
        await Bad("缺少汇合", [new { id = "p", type = "parallel", name = "p", branches = new[] { "a", "b" } }, Write("a", a, 1), Write("b", a, 2)]);
        await Bad("循环上限", [Write("a", a, 1), new { id = "j", type = "jump", name = "j", target = "a" }]);
        await Bad("测点 #999999 不存在", [new { id = "c", type = "condition", name = "c", expression = "#999999 > 0", then = "a" }, Write("a", a, 1)]);
    }

    [Fact]
    public async Task LegacySequencesStillRunAndBranchingSequencesRoundTripThroughPackage()
    {
        var admin = await _site.ClientAsync("admin");
        var a = await TagAsync(admin, "旧甲"); var b = await TagAsync(admin, "旧乙"); var sel = await TagAsync(admin, "包选");
        var legacyName = "旧顺控" + U(); int legacyId;
        await using (var db = await _site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>().CreateDbContextAsync())
        {
            // 升级前保存的旧格式步骤（无 id/type）
            var legacy = new ControlSequence { Name = legacyName, AreaId = _site.AreaA, StepsJson = $"[{{\"name\":\"一\",\"tagId\":{a},\"value\":1,\"timeoutMs\":1000,\"delayMs\":0}},{{\"name\":\"二\",\"tagId\":{b},\"value\":2,\"timeoutMs\":1000,\"delayMs\":0}}]" };
            db.ControlSequences.Add(legacy); await db.SaveChangesAsync(); legacyId = legacy.Id;
        }
        var run = await RunAsync(admin, legacyId);
        Assert.Equal("Completed", run.GetProperty("status").GetString());
        Assert.Equal(["s1", "s2"], run.GetProperty("steps").EnumerateArray().Select(x => x.GetProperty("stepId").GetString()));

        var name = "包分支" + U();
        await Ok(await SaveAsync(admin, name, [
            new { id = "c", type = "condition", name = "选择", expression = $"#{sel} == 1", then = "wa", @else = "wb" },
            Write("wa", a, 5, next: "done"), Write("wb", b, 7, next: "done"), new { id = "done", type = "end", name = "结束" }]));
        var package = JsonNode.Parse(await (await admin.GetAsync("/api/project/export")).Content.ReadAsStringAsync())!.AsObject();
        var sequences = package["sections"]!["controlSequences"]!.AsArray();
        var legacyNode = sequences.Single(x => x!["key"]!.GetValue<string>() == legacyName)!["data"]!["steps"]![0]!.AsObject();
        Assert.False(legacyNode.ContainsKey("type")); Assert.False(legacyNode.ContainsKey("id")); // 旧格式导出不变
        var branchNode = sequences.Single(x => x!["key"]!.GetValue<string>() == name)!["data"]!["steps"]![0]!;
        Assert.Equal("c", branchNode["id"]!.GetValue<string>()); Assert.Contains("#{", branchNode["expression"]!.GetValue<string>());

        var v1 = (await Ok(await admin.PostAsJsonAsync("/api/project/versions", new { note = "分支基线" + U() }))).GetProperty("id").GetInt32();
        var seq = (await Ok(await admin.GetAsync("/api/control/sequences"))).EnumerateArray().Single(x => x.GetProperty("name").GetString() == name);
        await Ok(await admin.DeleteAsync($"/api/control/sequences/{seq.GetProperty("id").GetInt32()}"));
        var impact = await Ok(await admin.PostAsync($"/api/project/versions/{v1}/rollback/preview", null));
        await Ok(await admin.PostAsJsonAsync($"/api/project/versions/{v1}/rollback", new { baseSha = impact.GetProperty("baseSha").GetString(), previewToken = impact.GetProperty("previewToken").GetString() }));
        var back = (await Ok(await admin.GetAsync("/api/control/sequences"))).EnumerateArray().Single(x => x.GetProperty("name").GetString() == name);
        var steps = back.GetProperty("steps");
        Assert.Equal("condition", steps[0].GetProperty("type").GetString()); Assert.Equal("wb", steps[0].GetProperty("else").GetString());
        Assert.Equal($"#{sel} == 1", steps[0].GetProperty("expression").GetString());
    }

    [Fact]
    public async Task ValidateEndpointReportsOffendingStepsAndKeepsLayout()
    {
        var admin = await _site.ClientAsync("admin");
        var a = await TagAsync(admin, "图");
        var bad = await Ok(await admin.PostAsJsonAsync("/api/control/sequences/validate", new { name = "v", areaId = _site.AreaA, steps = new object[] {
            Write("s1", a, 1, next: "e"), Write("s10", a, 2), new { id = "e", type = "end", name = "结束" } } }));
        Assert.False(bad.GetProperty("ok").GetBoolean());
        Assert.Equal(["s10"], bad.GetProperty("stepIds").EnumerateArray().Select(x => x.GetString()!).ToArray());
        var good = await Ok(await admin.PostAsJsonAsync("/api/control/sequences/validate", new { name = "v", areaId = _site.AreaA, steps = new object[] { Write("s1", a, 1) } }));
        Assert.True(good.GetProperty("ok").GetBoolean());

        var saved = await Ok(await SaveAsync(admin, "布局" + U(), [new { id = "s1", type = "write", name = "s1", tagId = a, value = 1, timeoutMs = 2000, x = 120.5, y = 40 }]));
        var step = saved.GetProperty("steps")[0];
        Assert.Equal(120.5, step.GetProperty("x").GetDouble()); Assert.Equal(40, step.GetProperty("y").GetDouble());
    }

    [Fact]
    public async Task WaitAndCompleteConditionsFailImmediatelyOnBadQualityButStillWaitWhenFalse()
    {
        var admin = await _site.ClientAsync("admin");
        var cond = await TagAsync(admin, "等质");
        var output = await TagAsync(admin, "等出");
        var cache = _site.Services.GetRequiredService<IRealtimeCache>();
        var workflow = _site.Services.GetRequiredService<ControlWorkflowService>();

        cache.Set(new TagValue(cond, 1, TagQuality.Bad, ScadaTime.NowMs()));
        var waitBad = await Ok(await SaveAsync(admin, "等坏" + U(), [
            new { id = "w", type = "wait", name = "等", expression = $"#{cond} == 1", timeoutMs = 60_000 }
        ]));
        var sw = Stopwatch.StartNew();
        var waitBadRun = await RunAsync(admin, waitBad.GetProperty("id").GetInt32());
        sw.Stop();
        Assert.Equal("Failed", waitBadRun.GetProperty("status").GetString());
        Assert.Contains("无法判定", waitBadRun.GetProperty("message").GetString());
        Assert.True(sw.ElapsedMilliseconds < 10_000, $"坏质量等待应立即失败，实际 {sw.ElapsedMilliseconds} ms");

        Set(output, 0);
        cache.Set(new TagValue(cond, 0, TagQuality.CommFailure, ScadaTime.NowMs()));
        var confirmBad = await Ok(await SaveAsync(admin, "完成坏" + U(), [
            Write("w", output, 1, confirm: $"#{cond} == 1", timeoutMs: 60_000)
        ]));
        sw.Restart();
        var confirmBadRun = await RunAsync(admin, confirmBad.GetProperty("id").GetInt32());
        sw.Stop();
        Assert.Equal("Failed", confirmBadRun.GetProperty("status").GetString());
        Assert.Contains("无法判定", confirmBadRun.GetProperty("message").GetString());
        Assert.True(sw.ElapsedMilliseconds < 10_000, $"坏质量完成条件应立即失败，实际 {sw.ElapsedMilliseconds} ms");

        Set(cond, 0);
        var waitTimeout = await Ok(await SaveAsync(admin, "等假" + U(), [
            new { id = "w", type = "wait", name = "等", expression = $"#{cond} == 1", timeoutMs = 400 }
        ]));
        sw.Restart();
        var timedOut = await RunAsync(admin, waitTimeout.GetProperty("id").GetInt32());
        sw.Stop();
        Assert.Equal("Failed", timedOut.GetProperty("status").GetString());
        Assert.DoesNotContain("无法判定", timedOut.GetProperty("message").GetString());
        Assert.Contains("超时", timedOut.GetProperty("message").GetString());
        Assert.True(sw.ElapsedMilliseconds >= 300, $"假条件应等到超时，实际 {sw.ElapsedMilliseconds} ms");

        Set(output, 0);
        Set(cond, 0);
        var confirmTimeout = await Ok(await SaveAsync(admin, "完成假" + U(), [
            Write("w", output, 1, confirm: $"#{cond} == 1", timeoutMs: 400)
        ]));
        sw.Restart();
        var confirmTimedOut = await RunAsync(admin, confirmTimeout.GetProperty("id").GetInt32());
        sw.Stop();
        Assert.Equal("Failed", confirmTimedOut.GetProperty("status").GetString());
        Assert.DoesNotContain("无法判定", confirmTimedOut.GetProperty("message").GetString());
        Assert.Contains("未满足", confirmTimedOut.GetProperty("message").GetString());
        Assert.True(sw.ElapsedMilliseconds >= 300, $"假完成条件应等到超时，实际 {sw.ElapsedMilliseconds} ms");

        Set(cond, 0);
        var waitOkSeq = await Ok(await SaveAsync(admin, "等到" + U(), [
            new { id = "w", type = "wait", name = "等", expression = $"#{cond} == 1", timeoutMs = 5000 }
        ]));
        var waitOkId = (await Ok(await admin.StartSequenceAsync(waitOkSeq.GetProperty("id").GetInt32()))).GetProperty("runId").GetInt32();
        _ = Task.Run(async () => { await Task.Delay(250); Set(cond, 1); });
        await workflow.WaitAsync(waitOkId);
        var waitOkRun = await Ok(await admin.GetAsync($"/api/control/runs/{waitOkId}"));
        Assert.Equal("Completed", waitOkRun.GetProperty("status").GetString());

        Set(output, 0);
        Set(cond, 0);
        var confirmOkSeq = await Ok(await SaveAsync(admin, "完成到" + U(), [
            Write("w", output, 1, confirm: $"#{cond} == 1", timeoutMs: 5000)
        ]));
        var confirmOkId = (await Ok(await admin.StartSequenceAsync(confirmOkSeq.GetProperty("id").GetInt32()))).GetProperty("runId").GetInt32();
        _ = Task.Run(async () => { await Task.Delay(250); Set(cond, 1); });
        await workflow.WaitAsync(confirmOkId);
        var confirmOkRun = await Ok(await admin.GetAsync($"/api/control/runs/{confirmOkId}"));
        Assert.Equal("Completed", confirmOkRun.GetProperty("status").GetString());
    }

    [Fact]
    public async Task RunRecordsTheEdgeEachStepLeftBy()
    {
        var admin = await _site.ClientAsync("admin");
        var branch = await Ok(await SaveAsync(admin, "出口条件" + U(), [
            new { id = "c", type = "condition", name = "选择", expression = "1 == 0", then = "yes", @else = "no" },
            new { id = "yes", type = "end", name = "成立" },
            new { id = "no", type = "end", name = "不成立" }]));
        var chosen = await RunAsync(admin, branch.GetProperty("id").GetInt32());
        Assert.Equal("else", Step(chosen, "c").GetProperty("exitKind").GetString());
        Assert.Equal("no", Step(chosen, "c").GetProperty("exitTo").GetString());
        Assert.Equal(JsonValueKind.Null, Step(chosen, "no").GetProperty("exitKind").ValueKind);

        var truth = await Ok(await SaveAsync(admin, "出口成立" + U(), [
            new { id = "c", type = "condition", name = "选择", expression = "1 == 1", then = "yes", @else = "no" },
            new { id = "yes", type = "end", name = "成立" },
            new { id = "no", type = "end", name = "不成立" }]));
        var taken = await RunAsync(admin, truth.GetProperty("id").GetInt32());
        Assert.Equal("then", Step(taken, "c").GetProperty("exitKind").GetString());
        Assert.Equal("yes", Step(taken, "c").GetProperty("exitTo").GetString());

        var loop = await Ok(await SaveAsync(admin, "出口循环" + U(), [
            new { id = "w", type = "wait", name = "等", expression = "1 == 1", timeoutMs = 1000 },
            new { id = "again", type = "jump", name = "再来", target = "w", maxIterations = 1 }]));
        var spun = await RunAsync(admin, loop.GetProperty("id").GetInt32());
        Assert.Equal("Failed", spun.GetProperty("status").GetString());
        Assert.Equal("next", Step(spun, "w").GetProperty("exitKind").GetString());
        Assert.Equal("again", Step(spun, "w").GetProperty("exitTo").GetString());
        Assert.Equal(JsonValueKind.Null, Step(spun, "again").GetProperty("exitKind").ValueKind);
        var waits = Step(spun, "w").GetProperty("recent").EnumerateArray().ToArray();
        Assert.Equal(1, waits[0].GetProperty("execution").GetInt32());
        Assert.Equal(2, waits[1].GetProperty("execution").GetInt32());
        Assert.Equal("again", waits[1].GetProperty("exitTo").GetString());
        var jumps = Step(spun, "again").GetProperty("recent").EnumerateArray().ToArray();
        Assert.Equal("target", jumps[0].GetProperty("exitKind").GetString());
        Assert.Equal("w", jumps[0].GetProperty("exitTo").GetString());
        Assert.Equal("failed", jumps[1].GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, jumps[1].GetProperty("exitKind").ValueKind);

        var parallel = await Ok(await SaveAsync(admin, "出口并行" + U(), [
            new { id = "p", type = "parallel", name = "同时", branches = new[] { "a", "b" }, join = "j" },
            new { id = "a", type = "wait", name = "甲", expression = "1 == 1", timeoutMs = 1000, next = "j" },
            new { id = "b", type = "wait", name = "乙", expression = "1 == 1", timeoutMs = 1000, next = "j" },
            new { id = "j", type = "join", name = "汇合", joinMode = "all" },
            new { id = "end", type = "end", name = "结束" }]));
        var joined = await RunAsync(admin, parallel.GetProperty("id").GetInt32());
        Assert.Equal("Completed", joined.GetProperty("status").GetString());
        Assert.Equal("join", Step(joined, "p").GetProperty("exitKind").GetString());
        Assert.Equal("j", Step(joined, "p").GetProperty("exitTo").GetString());
        Assert.Equal("next", Step(joined, "a").GetProperty("exitKind").GetString());
        Assert.Equal("j", Step(joined, "a").GetProperty("exitTo").GetString());
        Assert.Equal("next", Step(joined, "j").GetProperty("exitKind").GetString());
        Assert.Equal("end", Step(joined, "j").GetProperty("exitTo").GetString());

        var divert = await Ok(await SaveAsync(admin, "出口转向" + U(), [
            new { id = "w", type = "wait", name = "等", expression = "1 == 0", timeoutMs = 300, onFailure = "goto", onFailureGoto = "safe" },
            new { id = "normal", type = "end", name = "正常" },
            new { id = "safe", type = "end", name = "安全" }]));
        var diverted = await RunAsync(admin, divert.GetProperty("id").GetInt32());
        Assert.Equal("fail", Step(diverted, "w").GetProperty("exitKind").GetString());
        Assert.Equal("safe", Step(diverted, "w").GetProperty("exitTo").GetString());

        var cont = await Ok(await SaveAsync(admin, "出口继续" + U(), [
            new { id = "w", type = "wait", name = "等", expression = "1 == 0", timeoutMs = 300, onFailure = "continue" },
            new { id = "y", type = "end", name = "继续" }]));
        var continued = await RunAsync(admin, cont.GetProperty("id").GetInt32());
        Assert.Equal("Completed", continued.GetProperty("status").GetString());
        Assert.Equal("next", Step(continued, "w").GetProperty("exitKind").GetString());
        Assert.Equal("y", Step(continued, "w").GetProperty("exitTo").GetString());
    }

    [Fact]
    public async Task RunKeepsTheLastPassesOfALoop()
    {
        var admin = await _site.ClientAsync("admin");
        var loop = await Ok(await SaveAsync(admin, "多次循环" + U(), [
            new { id = "w", type = "wait", name = "等", expression = "1 == 1", timeoutMs = 1000 },
            new { id = "again", type = "jump", name = "再来", target = "w", maxIterations = 9 }]));
        var spun = await RunAsync(admin, loop.GetProperty("id").GetInt32());
        Assert.Equal("Failed", spun.GetProperty("status").GetString());
        Assert.Equal(10, Step(spun, "w").GetProperty("executions").GetInt32());
        var waits = Step(spun, "w").GetProperty("recent").EnumerateArray().ToArray();
        Assert.Equal(ControlWorkflowService.RecentPassLimit, waits.Length);
        Assert.Equal(10 - ControlWorkflowService.RecentPassLimit + 1, waits[0].GetProperty("execution").GetInt32());
        Assert.Equal(10, waits[^1].GetProperty("execution").GetInt32());
        Assert.Equal("next", waits[^1].GetProperty("exitKind").GetString());
        Assert.Equal("again", waits[^1].GetProperty("exitTo").GetString());
        Assert.True(waits[^1].GetProperty("endedTs").GetInt64() >= waits[^1].GetProperty("startedTs").GetInt64());
        var jumps = Step(spun, "again").GetProperty("recent").EnumerateArray().ToArray();
        Assert.Equal(ControlWorkflowService.RecentPassLimit, jumps.Length);
        Assert.Equal(10, jumps[^1].GetProperty("execution").GetInt32());
        Assert.Contains("循环超过上限", jumps[^1].GetProperty("message").GetString());
        Assert.Equal(JsonValueKind.Null, jumps[^1].GetProperty("exitKind").ValueKind);
        Assert.Equal("target", jumps[^2].GetProperty("exitKind").GetString());
        Assert.Equal("w", jumps[^2].GetProperty("exitTo").GetString());
        // 列表接口每秒轮询，只给摘要；最近几次执行只随单条详情返回。
        var listed = (await Ok(await admin.GetAsync($"/api/control/runs?sequenceId={loop.GetProperty("id").GetInt32()}"))).EnumerateArray().Single();
        Assert.Empty(Step(listed, "w").GetProperty("recent").EnumerateArray());
    }

    [Fact]
    public async Task RunKeepsTheDefinitionItStartedWith()
    {
        var admin = await _site.ClientAsync("admin");
        var name = "冻结" + U();
        var created = await Ok(await SaveAsync(admin, name, [
            new { id = "s1", type = "wait", name = "等", expression = "1 == 1", timeoutMs = 1000, next = "s2" },
            new { id = "s2", type = "end", name = "结束" }]));
        var id = created.GetProperty("id").GetInt32();
        var revision = created.GetProperty("revision").GetInt64();
        var run = await RunAsync(admin, id);
        Assert.Equal(["s1", "s2"], run.GetProperty("definition").EnumerateArray().Select(x => x.GetProperty("id").GetString()!));

        var listed = (await Ok(await admin.GetAsync($"/api/control/runs?sequenceId={id}"))).EnumerateArray().Single();
        Assert.False(listed.TryGetProperty("definition", out _));

        await Ok(await admin.PutAsJsonAsync($"/api/control/sequences/{id}", new
        {
            name, areaId = _site.AreaA, dualApproval = false, revision,
            steps = new object[] { new { id = "s9", type = "end", name = "新结束" } }
        }));
        var again = await Ok(await admin.GetAsync($"/api/control/runs/{run.GetProperty("id").GetInt32()}"));
        Assert.Equal(["s1", "s2"], again.GetProperty("definition").EnumerateArray().Select(x => x.GetProperty("id").GetString()!));
        var current = (await Ok(await admin.GetAsync("/api/control/sequences"))).EnumerateArray().Single(x => x.GetProperty("id").GetInt32() == id);
        Assert.Equal("s9", current.GetProperty("steps")[0].GetProperty("id").GetString());
    }
}
