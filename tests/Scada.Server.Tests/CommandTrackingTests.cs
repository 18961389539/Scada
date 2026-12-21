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
using Scada.Server.Services;

namespace Scada.Server.Tests;

/// <summary>
/// 项 17：单点数值/文本命令共用本机持久账本，统一查询汇总本机、网关、待复核与最终反馈；
/// 并发提交同编号只写一次，写成功但客户端未收到响应时重启后仍可查回结果或明确未知。
/// </summary>
public sealed class CommandTrackingTests : IClassFixture<CommandTrackingTests.TrackingSite>
{
    public sealed class FakeLocalCollector(IRealtimeCache cache) : ILocalCollector
    {
        public readonly List<(int TagId, double Value)> Writes = [];
        public readonly List<(int TagId, string Text)> TextWrites = [];
        public TaskCompletionSource? TextGate;
        public TaskCompletionSource? TextStarted;
        public IReadOnlyList<CollectorDeviceStatus> GetStatuses() => [];
        public void RequestReload() { }
        public bool IsDeviceQuiescent(int deviceId) => true;
        public CollectorDeviceDiagnostics? GetDiagnostics(int deviceId) => null;
        public CollectorReconnectResult RequestReconnect(int deviceId) => CollectorReconnectResult.Ok;
        public Task<IReadOnlyList<TagValue>> ReadAsync(int deviceId, IReadOnlyList<int> tagIds, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<TagValue>>([]);
        public Task<CommandExecutionResult> WriteAsync(int deviceId, Tag tag, double value, CancellationToken cancellationToken = default)
        {
            lock (Writes) Writes.Add((tag.Id, value));
            cache.Set(new TagValue(tag.Id, value, TagQuality.Good, ScadaTime.NowMs()));
            return Task.FromResult(new CommandExecutionResult(true, "写入成功", value, GatewayCommandOutcome.Confirmed));
        }
        public Task<CommandExecutionResult> WriteIdentifiedAsync(int deviceId, Tag tag, double value, CollectorCommandContext context, CancellationToken cancellationToken = default) =>
            WriteAsync(deviceId, tag, value, cancellationToken);
        public async Task<CommandExecutionResult> WriteTextAsync(int deviceId, Tag tag, string text, CancellationToken cancellationToken = default)
        {
            TextStarted?.TrySetResult();
            if (TextGate is { } gate) await gate.Task;
            lock (TextWrites) TextWrites.Add((tag.Id, text));
            cache.Set(new TagValue(tag.Id, 0, TagQuality.Good, ScadaTime.NowMs(), Text: text));
            return new CommandExecutionResult(true, "文本写入成功", Outcome: GatewayCommandOutcome.Confirmed, ReadBackText: text);
        }
        public Task<CommandExecutionResult> WriteTextIdentifiedAsync(int deviceId, Tag tag, string text, CollectorCommandContext context, CancellationToken cancellationToken = default) =>
            WriteTextAsync(deviceId, tag, text, cancellationToken);
        public int Count(int tagId) { lock (Writes) return Writes.Count(x => x.TagId == tagId); }
        public int TextCount(int tagId) { lock (TextWrites) return TextWrites.Count(x => x.TagId == tagId); }
    }

    public sealed class TrackingSite : ControlTests.ControlSite
    {
        protected override void ConfigureServices(IServiceCollection services)
        {
            // 保留真实的 GatewayCollectorCoordinator + LocalCommandLedger 链路，只把本机采集执行替换为可控替身。
            services.RemoveAll<ILocalCollector>();
            services.AddSingleton<FakeLocalCollector>();
            services.AddSingleton<ILocalCollector>(sp => sp.GetRequiredService<FakeLocalCollector>());
        }

        public async Task RestartQuietAsync(params int[] goodTags)
        {
            await RestartAsync();
            try { await Services.GetRequiredService<Scada.Collector.CollectorEngine>().StopAsync(CancellationToken.None); } catch { }
            var cache = Services.GetRequiredService<IRealtimeCache>();
            foreach (var tag in goodTags) cache.Set(new TagValue(tag, 0, TagQuality.Good, ScadaTime.NowMs()));
        }
    }

    private readonly TrackingSite _site;
    public CommandTrackingTests(TrackingSite site) => _site = site;
    private FakeLocalCollector Collector => _site.Services.GetRequiredService<FakeLocalCollector>();

    private static async Task<JsonElement> Ok(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<int> TagAsync(HttpClient admin, string name, bool text = false)
    {
        var body = new
        {
            deviceId = _site.DeviceA, name = name + Guid.NewGuid().ToString("N")[..6], area = "HoldingRegister",
            address = _site.NextTagAddress(), dataType = text ? "String" : "Float", textLength = text ? 16 : 0,
            scale = 1.0, offset = 0.0, writable = true, archiveMode = "None", deadband = 0.0, archivePeriodSec = 600
        };
        var created = await admin.PostAsJsonAsync("/api/tags", body);
        Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync());
        return (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
    }

    private static Task<HttpResponseMessage> PostTextAsync(HttpClient client, int tagId, Guid id, string text) =>
        client.PostAsJsonAsync("/api/commands", new { tagId, value = 0, requestId = id, confirmed = true, text });

    [Fact]
    public async Task LocalNumberAndTextCommandsShareLedgerAndUnifiedQueryKeepsPermissions()
    {
        var admin = await _site.ClientAsync("admin"); var op = await _site.ClientAsync("opA"); var watch = await _site.ClientAsync("watchA"); var cfg = await _site.ClientAsync("cfgA");
        var numberTag = await TagAsync(admin, "阀位"); var otherNumberTag = await TagAsync(admin, "阀位二");
        var textTag = await TagAsync(admin, "批号", text: true); var otherTextTag = await TagAsync(admin, "批号二", text: true);

        var numberId = Guid.NewGuid();
        var firstNumber = await Ok(await op.PostAsJsonAsync("/api/commands", new { tagId = numberTag, value = 12.5, requestId = numberId, confirmed = true }));
        Assert.True(firstNumber.GetProperty("success").GetBoolean(), firstNumber.ToString());
        Assert.Equal(1, Collector.Count(numberTag));
        var numberStatus = await Ok(await op.GetAsync($"/api/commands/{numberId}"));
        Assert.Equal("Local", numberStatus.GetProperty("source").GetString());
        Assert.Equal("Number", numberStatus.GetProperty("payloadType").GetString());
        Assert.Equal("Completed", numberStatus.GetProperty("state").GetString());
        Assert.Equal("Confirmed", numberStatus.GetProperty("result").GetProperty("outcome").GetString());
        Assert.Equal(12.5, numberStatus.GetProperty("result").GetProperty("readBack").GetDouble());
        Assert.False(numberStatus.GetProperty("manualCheckRequired").GetBoolean());
        Assert.Contains(numberStatus.GetProperty("feedback").EnumerateArray(), x => x.GetProperty("action").GetString()!.StartsWith("控制写入"));

        Assert.True((await Ok(await op.PostAsJsonAsync("/api/commands", new { tagId = numberTag, value = 12.5, requestId = numberId, confirmed = true }))).GetProperty("success").GetBoolean());
        Assert.Equal(1, Collector.Count(numberTag));
        var numberConflict = await Ok(await op.PostAsJsonAsync("/api/commands", new { tagId = numberTag, value = 13, requestId = numberId, confirmed = true }));
        Assert.False(numberConflict.GetProperty("success").GetBoolean());
        Assert.Equal("NotSent", numberConflict.GetProperty("outcome").GetString());
        Assert.Contains("不一致", numberConflict.GetProperty("message").GetString());
        var numberOtherTag = await Ok(await op.PostAsJsonAsync("/api/commands", new { tagId = otherNumberTag, value = 12.5, requestId = numberId, confirmed = true }));
        Assert.Equal("NotSent", numberOtherTag.GetProperty("outcome").GetString());
        Assert.Equal(1, Collector.Count(numberTag));

        var textId = Guid.NewGuid();
        var firstText = await Ok(await PostTextAsync(op, textTag, textId, "LOT-A"));
        Assert.True(firstText.GetProperty("success").GetBoolean(), firstText.ToString());
        Assert.Equal("LOT-A", firstText.GetProperty("readBackText").GetString());
        Assert.Equal(1, Collector.TextCount(textTag));
        var textStatus = await Ok(await op.GetAsync($"/api/commands/{textId}"));
        Assert.Equal("Local", textStatus.GetProperty("source").GetString());
        Assert.Equal("Text", textStatus.GetProperty("payloadType").GetString());
        Assert.Equal("LOT-A", textStatus.GetProperty("text").GetString());
        Assert.Equal(JsonValueKind.Null, textStatus.GetProperty("value").ValueKind);
        Assert.Equal("LOT-A", textStatus.GetProperty("result").GetProperty("readBackText").GetString());
        Assert.Equal("Completed", textStatus.GetProperty("state").GetString());

        var replayText = await Ok(await PostTextAsync(op, textTag, textId, "LOT-A"));
        Assert.True(replayText.GetProperty("success").GetBoolean());
        Assert.Equal("LOT-A", replayText.GetProperty("readBackText").GetString());
        Assert.Equal(1, Collector.TextCount(textTag));
        var differentText = await Ok(await PostTextAsync(op, textTag, textId, "LOT-B"));
        Assert.False(differentText.GetProperty("success").GetBoolean());
        Assert.Equal("NotSent", differentText.GetProperty("outcome").GetString());
        Assert.Contains("不一致", differentText.GetProperty("message").GetString());
        var otherOperator = await Ok(await PostTextAsync(watch, textTag, textId, "LOT-A"));
        Assert.Equal("NotSent", otherOperator.GetProperty("outcome").GetString());
        Assert.Contains("账户或内容不一致", otherOperator.GetProperty("message").GetString());
        var otherTag = await Ok(await PostTextAsync(op, otherTextTag, textId, "LOT-A"));
        Assert.Equal("NotSent", otherTag.GetProperty("outcome").GetString());
        Assert.Equal(1, Collector.TextCount(textTag));
        Assert.Equal(0, Collector.TextCount(otherTextTag));

        // 资源权限保留：非操作者看不到（404），无控制权限在授权策略层被拒（403），管理员可查。
        Assert.Equal(HttpStatusCode.NotFound, (await watch.GetAsync($"/api/commands/{textId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await cfg.GetAsync($"/api/commands/{textId}")).StatusCode);
        var adminStatus = await Ok(await admin.GetAsync($"/api/commands/{textId}"));
        Assert.Equal(textId, adminStatus.GetProperty("id").GetGuid());

        await using var db = await _site.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>().CreateDbContextAsync();
        var row = await db.LocalControlCommands.AsNoTracking().SingleAsync(x => x.Id == textId);
        Assert.Equal(CommandPayloadTypes.Text, row.PayloadType);
        Assert.Equal(CommandPayloadIdentity.Hash(CommandPayloadTypes.Text, 0, "LOT-A"), row.ContentHash);
    }

    [Fact]
    public async Task ConcurrentTextCommandsWriteOnceAndLostResponseIsRecoverableAfterRestart()
    {
        var admin = await _site.ClientAsync("admin"); var op = await _site.ClientAsync("opA"); var watch = await _site.ClientAsync("watchA");
        var tag = await TagAsync(admin, "并发批号", text: true);
        var id = Guid.NewGuid();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Collector.TextGate = gate; Collector.TextStarted = started;

        var firstTask = PostTextAsync(op, tag, id, "LOT-C");
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        // 首个请求已把账本落成 Running 并在写入中；相同编号并发提交不得再次下发。
        var sameOperator1 = PostTextAsync(op, tag, id, "LOT-C");
        var sameOperator2 = PostTextAsync(op, tag, id, "LOT-C");
        var otherOperatorInFlight = PostTextAsync(watch, tag, id, "LOT-C");
        foreach (var response in await Task.WhenAll(sameOperator1, sameOperator2))
        {
            var body = await Ok(response);
            Assert.False(body.GetProperty("success").GetBoolean());
            Assert.Equal("Unknown", body.GetProperty("outcome").GetString());
            Assert.Contains("尚未结束", body.GetProperty("message").GetString());
        }
        var conflictInFlight = await Ok(await otherOperatorInFlight);
        Assert.False(conflictInFlight.GetProperty("success").GetBoolean());
        Assert.Equal("NotSent", conflictInFlight.GetProperty("outcome").GetString());
        Assert.Contains("账户或内容不一致", conflictInFlight.GetProperty("message").GetString());
        Assert.Equal(0, Collector.TextCount(tag));
        gate.SetResult();
        var first = await Ok(await firstTask.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.True(first.GetProperty("success").GetBoolean(), first.ToString());
        Assert.Equal("LOT-C", first.GetProperty("readBackText").GetString());
        Assert.Equal(1, Collector.TextCount(tag));

        // 丢弃刚才的响应并重启：用同编号再查仍取回已保存的结果，再次提交不再写。
        await _site.RestartQuietAsync(tag);
        op = await _site.ClientAsync("opA"); watch = await _site.ClientAsync("watchA");
        var status = await Ok(await op.GetAsync($"/api/commands/{id}"));
        Assert.Equal("Local", status.GetProperty("source").GetString());
        Assert.Equal("Text", status.GetProperty("payloadType").GetString());
        Assert.Equal("Completed", status.GetProperty("state").GetString());
        Assert.Equal("Confirmed", status.GetProperty("result").GetProperty("outcome").GetString());
        Assert.Equal("LOT-C", status.GetProperty("result").GetProperty("readBackText").GetString());
        Assert.False(status.GetProperty("manualCheckRequired").GetBoolean());

        var replay = await Ok(await PostTextAsync(op, tag, id, "LOT-C"));
        Assert.True(replay.GetProperty("success").GetBoolean(), replay.ToString());
        Assert.Equal("LOT-C", replay.GetProperty("readBackText").GetString());
        Assert.Equal(0, Collector.TextCount(tag));
        var conflict = await Ok(await PostTextAsync(op, tag, id, "LOT-D"));
        Assert.False(conflict.GetProperty("success").GetBoolean());
        Assert.Equal("NotSent", conflict.GetProperty("outcome").GetString());
        Assert.Contains("不一致", conflict.GetProperty("message").GetString());
        var otherOperator = await Ok(await PostTextAsync(watch, tag, id, "LOT-C"));
        Assert.Equal("NotSent", otherOperator.GetProperty("outcome").GetString());
        Assert.Equal(0, Collector.TextCount(tag));
    }

    [Fact]
    public async Task CrashedTextCommandBecomesExplicitUnknownAndManualCheckAfterRestart()
    {
        var admin = await _site.ClientAsync("admin");
        var tag = await TagAsync(admin, "崩溃批号", text: true);
        var me = await Ok(await admin.GetAsync("/api/auth/me"));
        var adminId = me.GetProperty("id").GetInt32();
        var id = Guid.NewGuid();
        await using (var db = await _site.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>().CreateDbContextAsync())
        {
            // 模拟底层写入完成但服务在写回结果前退出：记录停在 Running 且没有结果。
            db.LocalControlCommands.Add(new LocalControlCommand
            {
                Id = id, DeviceId = _site.DeviceA, TagId = tag, Value = 0, PayloadType = CommandPayloadTypes.Text,
                Text = "LOT-U", ContentHash = CommandPayloadIdentity.Hash(CommandPayloadTypes.Text, 0, "LOT-U"),
                UserId = adminId, UserName = "admin", State = "Running", Attempt = 1, CreatedTs = ScadaTime.NowMs()
            });
            await db.SaveChangesAsync();
        }
        await _site.RestartQuietAsync(tag);
        admin = await _site.ClientAsync("admin");

        var status = await Ok(await admin.GetAsync($"/api/commands/{id}"));
        Assert.Equal("Local", status.GetProperty("source").GetString());
        Assert.Equal("Text", status.GetProperty("payloadType").GetString());
        Assert.Equal("LOT-U", status.GetProperty("text").GetString());
        Assert.Equal("Unknown", status.GetProperty("state").GetString());
        Assert.Equal("Unknown", status.GetProperty("result").GetProperty("outcome").GetString());
        Assert.True(status.GetProperty("manualCheckRequired").GetBoolean());
        Assert.False(string.IsNullOrWhiteSpace(status.GetProperty("manualCheckMessage").GetString()));

        var repeat = await Ok(await PostTextAsync(admin, tag, id, "LOT-U"));
        Assert.False(repeat.GetProperty("success").GetBoolean());
        Assert.Equal("Unknown", repeat.GetProperty("outcome").GetString());
        Assert.Contains("结果未知", repeat.GetProperty("message").GetString());
        var different = await Ok(await PostTextAsync(admin, tag, id, "LOT-X"));
        Assert.False(different.GetProperty("success").GetBoolean());
        Assert.Equal("NotSent", different.GetProperty("outcome").GetString());
        Assert.Contains("不一致", different.GetProperty("message").GetString());
        Assert.Equal(0, Collector.TextCount(tag));
    }

    [Fact]
    public async Task UnifiedQueryAggregatesApprovalAndFinalFeedbackForNumberAndText()
    {
        var admin = await _site.ClientAsync("admin"); var op = await _site.ClientAsync("opA"); var watch = await _site.ClientAsync("watchA");
        object Point(bool dual) => new
        {
            requireConfirm = false, requireFreshReference = false, dualApproval = dual, approvalTimeoutSec = 300,
            permitExpression = (string?)null, permitMessage = (string?)null, limitMin = (double?)null, limitMax = (double?)null,
            maxStep = (double?)null, feedbackExpression = (string?)null, feedbackTimeoutMs = 10000
        };

        var numberTag = await TagAsync(admin, "复核阀");
        Assert.True((await admin.PutAsJsonAsync($"/api/control/points/{numberTag}", Point(true))).IsSuccessStatusCode);
        var numberId = Guid.NewGuid();
        var pendingNumber = await Ok(await op.PostAsJsonAsync("/api/commands", new { tagId = numberTag, value = 33, requestId = numberId, confirmed = true }));
        Assert.True(pendingNumber.GetProperty("pending").GetBoolean());
        var numberPending = await Ok(await op.GetAsync($"/api/commands/{numberId}"));
        Assert.Equal("Approval", numberPending.GetProperty("source").GetString());
        Assert.Equal("Number", numberPending.GetProperty("payloadType").GetString());
        Assert.Equal("Pending", numberPending.GetProperty("state").GetString());
        Assert.Equal("Pending", numberPending.GetProperty("approval").GetProperty("status").GetString());
        Assert.Equal("opA", numberPending.GetProperty("approval").GetProperty("requestedBy").GetString());
        Assert.Equal(JsonValueKind.Null, numberPending.GetProperty("result").ValueKind);
        Assert.Equal(HttpStatusCode.NotFound, (await watch.GetAsync($"/api/commands/{numberId}")).StatusCode);

        var approved = await Ok(await watch.PostAsJsonAsync($"/api/control/requests/{numberId}/approve", new { comment = "已核对" }));
        Assert.True(approved.GetProperty("result").GetProperty("success").GetBoolean(), approved.ToString());
        Assert.Equal(1, Collector.Count(numberTag));
        var numberDone = await Ok(await op.GetAsync($"/api/commands/{numberId}"));
        Assert.Equal("Local", numberDone.GetProperty("source").GetString());
        Assert.Equal("Completed", numberDone.GetProperty("state").GetString());
        Assert.Equal("Confirmed", numberDone.GetProperty("result").GetProperty("outcome").GetString());
        Assert.Equal(33, numberDone.GetProperty("result").GetProperty("readBack").GetDouble());
        Assert.Equal("Executed", numberDone.GetProperty("approval").GetProperty("status").GetString());
        Assert.Equal("watchA", numberDone.GetProperty("approval").GetProperty("decidedBy").GetString());
        Assert.Contains(numberDone.GetProperty("feedback").EnumerateArray(), x => x.GetProperty("action").GetString()!.StartsWith("控制写入"));

        var textTag = await TagAsync(admin, "复核批号", text: true);
        Assert.True((await admin.PutAsJsonAsync($"/api/control/points/{textTag}", Point(true))).IsSuccessStatusCode);
        var textId = Guid.NewGuid();
        var pendingText = await Ok(await PostTextAsync(op, textTag, textId, "LOT-P"));
        Assert.True(pendingText.GetProperty("pending").GetBoolean());
        var textPending = await Ok(await op.GetAsync($"/api/commands/{textId}"));
        Assert.Equal("Approval", textPending.GetProperty("source").GetString());
        Assert.Equal("Text", textPending.GetProperty("payloadType").GetString());
        Assert.Equal("LOT-P", textPending.GetProperty("text").GetString());
        Assert.Equal("Pending", textPending.GetProperty("approval").GetProperty("status").GetString());

        var approvedText = await Ok(await watch.PostAsJsonAsync($"/api/control/requests/{textId}/approve", new { comment = "同意" }));
        Assert.True(approvedText.GetProperty("result").GetProperty("success").GetBoolean(), approvedText.ToString());
        Assert.Equal(1, Collector.TextCount(textTag));
        var textDone = await Ok(await op.GetAsync($"/api/commands/{textId}"));
        Assert.Equal("Local", textDone.GetProperty("source").GetString());
        Assert.Equal("Text", textDone.GetProperty("payloadType").GetString());
        Assert.Equal("LOT-P", textDone.GetProperty("result").GetProperty("readBackText").GetString());
        Assert.Equal("Executed", textDone.GetProperty("approval").GetProperty("status").GetString());
    }
}
