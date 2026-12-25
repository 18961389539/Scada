using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scada.Core.Entities;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Engine.Control;
using Scada.Server.Services;

namespace Scada.Server.Tests;

/// <summary>
/// P1-02 验收：六类显式状态机、稳定拒绝码、重复/乱序保护、重启恢复与 CorrelationId 全链路追踪。
/// </summary>
public sealed class StateMachineAcceptanceTests : IClassFixture<CommandTrackingTests.TrackingSite>
{
    private readonly CommandTrackingTests.TrackingSite _site;
    public StateMachineAcceptanceTests(CommandTrackingTests.TrackingSite site) => _site = site;

    private static async Task<JsonElement> Ok(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<int> TagAsync(HttpClient admin, string name)
    {
        var response = await admin.PostAsJsonAsync("/api/tags", new
        {
            deviceId = _site.DeviceA, name = name + Guid.NewGuid().ToString("N")[..6], area = "HoldingRegister",
            address = _site.NextTagAddress(), dataType = "Float", scale = 1.0, offset = 0.0,
            writable = true, archiveMode = "None", deadband = 0.0, archivePeriodSec = 600
        });
        return (await Ok(response)).GetProperty("id").GetInt32();
    }

    private static Task<HttpResponseMessage> PostCommandAsync(HttpClient client, int tagId, double value, Guid requestId, string correlationId)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/commands")
        {
            Content = JsonContent.Create(new { tagId, value, requestId, confirmed = true })
        };
        request.Headers.Add(CorrelationContext.HeaderName, correlationId);
        return client.SendAsync(request);
    }

    [Fact]
    public async Task StateMachineCatalogExposesSixMachinesAndEveryRejectionHasCode()
    {
        var admin = await _site.ClientAsync("admin");
        var machines = await Ok(await admin.GetAsync("/api/state-machines"));
        Assert.Equal(6, machines.GetArrayLength());
        var names = machines.EnumerateArray().Select(x => x.GetProperty("name").GetString()).ToHashSet();
        Assert.Equal(new[]
        {
            DeviceStateMachine.NameValue, AlarmStateMachine.NameValue, ControlCommandStateMachine.NameValue,
            GatewayCommandStateMachine.NameValue, ProjectPublishStateMachine.NameValue, ScriptTaskStateMachine.NameValue
        }.Order().ToArray(), names.Order().ToArray());
        foreach (var machine in machines.EnumerateArray())
        {
            Assert.True(machine.GetProperty("states").GetArrayLength() > 0);
            Assert.True(machine.GetProperty("events").GetArrayLength() > 0);
            Assert.True(machine.GetProperty("rejects").GetArrayLength() > 0);
            Assert.All(machine.GetProperty("rejects").EnumerateArray(),
                x => Assert.False(string.IsNullOrWhiteSpace(x.GetProperty("code").GetString())));
            foreach (var row in machine.GetProperty("transitions").EnumerateArray())
                if (!row.GetProperty("allowed").GetBoolean())
                    Assert.False(string.IsNullOrWhiteSpace(row.GetProperty("rejectCode").GetString()));
        }
        var control = await Ok(await admin.GetAsync($"/api/state-machines/{ControlCommandStateMachine.NameValue}"));
        Assert.Equal(ControlCommandStateMachine.NameValue, control.GetProperty("name").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/api/state-machines/unknown-machine")).StatusCode);
        var device = await Ok(await admin.GetAsync("/api/devices/state-machine"));
        Assert.True(device.GetProperty("events").GetArrayLength() > 0);
        Assert.True(device.GetProperty("rejects").GetArrayLength() > 0);
    }

    [Fact]
    public async Task ControlCommandDuplicateReplayConflictAndCorrelationTraceSurviveRestart()
    {
        var admin = await _site.ClientAsync("admin");
        var op = await _site.ClientAsync("opA");
        var watch = await _site.ClientAsync("watchA");
        var tagId = await TagAsync(admin, "状态机阀位");
        var requestId = Guid.NewGuid();
        var correlationId = "control-corr-" + Guid.NewGuid().ToString("N");

        var firstResponse = await PostCommandAsync(op, tagId, 12.5, requestId, correlationId);
        var first = await Ok(firstResponse);
        Assert.True(first.GetProperty("success").GetBoolean(), first.ToString());
        Assert.Equal(correlationId, first.GetProperty("correlationId").GetString());
        Assert.Equal(JsonValueKind.Null, first.GetProperty("errorCode").ValueKind);
        Assert.Equal(requestId, first.GetProperty("commandId").GetGuid());
        Assert.Equal(correlationId, firstResponse.Headers.GetValues(CorrelationContext.HeaderName).Single());

        // 同一命令号重复提交只回放首次结果，不新增设备写入或审计。
        for (var i = 0; i < 4; i++)
        {
            var replay = await Ok(await PostCommandAsync(op, tagId, 12.5, requestId, correlationId));
            Assert.True(replay.GetProperty("success").GetBoolean());
            Assert.Equal(requestId, replay.GetProperty("commandId").GetGuid());
            Assert.Equal(correlationId, replay.GetProperty("correlationId").GetString());
        }
        var collector = _site.Services.GetRequiredService<CommandTrackingTests.FakeLocalCollector>();
        Assert.Equal(1, collector.Count(tagId));

        // 同键不同请求体：稳定 409/业务错误码，不启动第二次写入。
        var conflictCorrelation = "control-conflict-" + Guid.NewGuid().ToString("N");
        var conflict = await Ok(await PostCommandAsync(op, tagId, 13.5, requestId, conflictCorrelation));
        Assert.False(conflict.GetProperty("success").GetBoolean());
        Assert.Equal("NotSent", conflict.GetProperty("outcome").GetString());
        Assert.Equal("control.command.payload_conflict", conflict.GetProperty("errorCode").GetString());
        Assert.Equal(conflictCorrelation, conflict.GetProperty("correlationId").GetString());
        Assert.Equal(1, collector.Count(tagId));

        var runtimeFactory = _site.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();
        await using (var runtime = await runtimeFactory.CreateDbContextAsync())
        {
            var row = await runtime.LocalControlCommands.AsNoTracking().SingleAsync(x => x.Id == requestId);
            Assert.Equal("Completed", row.State);
            Assert.Equal(correlationId, row.CorrelationId);
            Assert.Null(row.ErrorCode);
            var logs = await runtime.OperationLogs.AsNoTracking()
                .Where(x => x.CommandId == requestId.ToString("D") && x.EventPhase != null).ToListAsync();
            Assert.Equal(3, logs.Count);
            Assert.All(logs, x => Assert.Equal(correlationId, x.CorrelationId));
            Assert.Contains(logs, x => x.EventPhase == ControlAuditPhases.Intent);
            Assert.Contains(logs, x => x.EventPhase == ControlAuditPhases.Execution);
            Assert.Contains(logs, x => x.EventPhase == ControlAuditPhases.Result);
        }

        var status = await Ok(await op.GetAsync($"/api/commands/{requestId}"));
        Assert.Equal(correlationId, status.GetProperty("correlationId").GetString());
        Assert.Equal(JsonValueKind.Null, status.GetProperty("errorCode").ValueKind);

        var trace = await Ok(await op.GetAsync($"/api/commands/trace/{Uri.EscapeDataString(correlationId)}"));
        Assert.Equal(correlationId, trace.GetProperty("correlationId").GetString());
        var command = Assert.Single(trace.GetProperty("commands").EnumerateArray());
        Assert.Equal(requestId, command.GetProperty("id").GetGuid());
        Assert.Equal(correlationId, command.GetProperty("correlationId").GetString());
        var audit = trace.GetProperty("audit").EnumerateArray().ToList();
        Assert.Contains(audit, x => x.GetProperty("eventPhase").GetString() == ControlAuditPhases.Intent);
        Assert.Contains(audit, x => x.GetProperty("eventPhase").GetString() == ControlAuditPhases.Execution);
        Assert.Contains(audit, x => x.GetProperty("eventPhase").GetString() == ControlAuditPhases.Result);
        Assert.All(audit, x => Assert.Equal(correlationId, x.GetProperty("correlationId").GetString()));
        var byQuery = await Ok(await op.GetAsync($"/api/commands?correlationId={Uri.EscapeDataString(correlationId)}"));
        Assert.Equal(correlationId, byQuery.GetProperty("correlationId").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await watch.GetAsync($"/api/commands/trace/{Uri.EscapeDataString(correlationId)}")).StatusCode);

        // 重启后同命令号仍回放首次结果，账本与追踪记录不重复。
        await _site.RestartQuietAsync(tagId);
        op = await _site.ClientAsync("opA");
        var afterRestart = await Ok(await PostCommandAsync(op, tagId, 12.5, requestId, correlationId));
        Assert.True(afterRestart.GetProperty("success").GetBoolean());
        Assert.Equal(correlationId, afterRestart.GetProperty("correlationId").GetString());
        runtimeFactory = _site.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();
        await using (var runtime = await runtimeFactory.CreateDbContextAsync())
            Assert.Equal(1, await runtime.LocalControlCommands.CountAsync(x => x.Id == requestId));
        var traceAfterRestart = await Ok(await op.GetAsync($"/api/commands/trace/{Uri.EscapeDataString(correlationId)}"));
        Assert.Equal(requestId, Assert.Single(traceAfterRestart.GetProperty("commands").EnumerateArray()).GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task LateCompletionAfterReconcileCannotOverwriteUnknownAndReplayKeepsCorrelation()
    {
        await using var connection = TestRuntime.Open();
        var factory = TestRuntime.Factory(connection);
        var ledger = new LocalCommandLedger(factory);
        var control = new BlockingLocalControl();
        var tag = new Tag { Id = 7, DeviceId = 3, Name = "valve" };
        var id = Guid.NewGuid();
        var correlationId = "ledger-corr-" + Guid.NewGuid().ToString("N");
        using var scope = CorrelationContext.With(correlationId);

        var execution = ledger.ExecuteAsync(control, 3, tag, 1, new CollectorCommandContext(id, 1, "op"), default);
        await control.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, await ledger.ReconcileStaleAsync(TimeSpan.Zero));
        await using (var mid = factory.CreateDbContext())
        {
            var row = await mid.LocalControlCommands.AsNoTracking().SingleAsync(x => x.Id == id);
            Assert.Equal("Unknown", row.State);
            Assert.Equal("control.command.reconcile_unknown", row.ErrorCode);
            Assert.Equal(correlationId, row.CorrelationId);
        }
        control.Release.TrySetResult();
        var completed = await execution.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(completed.Success);
        Assert.Equal(correlationId, completed.CorrelationId);
        await using (var verify = factory.CreateDbContext())
        {
            var row = await verify.LocalControlCommands.AsNoTracking().SingleAsync(x => x.Id == id);
            Assert.Equal("Unknown", row.State);
            Assert.Equal("control.command.reconcile_unknown", row.ErrorCode);
            Assert.Equal(correlationId, row.CorrelationId);
        }

        var replay = await ledger.ExecuteAsync(control, 3, tag, 1, new CollectorCommandContext(id, 1, "op"), default);
        Assert.False(replay.Success);
        Assert.Equal(GatewayCommandOutcome.Unknown, replay.Outcome);
        Assert.Equal("control.command.reconcile_unknown", replay.ErrorCode);
        Assert.Equal(correlationId, replay.CorrelationId);
        Assert.Equal(1, control.Writes);
    }

    [Fact]
    public async Task DualApprovalSharesOriginalCorrelationAcrossRequestApprovalCommandAndAudit()
    {
        var admin = await _site.ClientAsync("admin");
        var op = await _site.ClientAsync("opA");
        var approver = await _site.ClientAsync("watchA");
        var tagId = await TagAsync(admin, "复核状态点");
        var point = await admin.PutAsJsonAsync($"/api/control/points/{tagId}", new
        {
            requireConfirm = false, requireFreshReference = false, dualApproval = true, approvalTimeoutSec = 300,
            permitExpression = (string?)null, permitMessage = (string?)null,
            limitMin = (double?)null, limitMax = (double?)null, maxStep = (double?)null,
            feedbackExpression = (string?)null, feedbackTimeoutMs = 10000
        });
        Assert.True(point.IsSuccessStatusCode, await point.Content.ReadAsStringAsync());

        var requestId = Guid.NewGuid();
        var correlationId = "approval-corr-" + Guid.NewGuid().ToString("N");
        var pending = await Ok(await PostCommandAsync(op, tagId, 8.5, requestId, correlationId));
        Assert.True(pending.GetProperty("pending").GetBoolean());
        Assert.Equal("control.approval_pending", pending.GetProperty("errorCode").GetString());
        Assert.Equal(correlationId, pending.GetProperty("correlationId").GetString());

        var approve = new HttpRequestMessage(HttpMethod.Post, $"/api/control/requests/{requestId}/approve")
        {
            Content = JsonContent.Create(new { comment = "已核对" })
        };
        approve.Headers.Add(CorrelationContext.HeaderName, "approver-request-" + Guid.NewGuid().ToString("N"));
        var approved = await Ok(await approver.SendAsync(approve));
        Assert.True(approved.GetProperty("result").GetProperty("success").GetBoolean(), approved.ToString());
        Assert.Equal(correlationId, approved.GetProperty("result").GetProperty("correlationId").GetString());

        var status = await Ok(await op.GetAsync($"/api/commands/{requestId}"));
        Assert.Equal("Local", status.GetProperty("source").GetString());
        Assert.Equal("Completed", status.GetProperty("state").GetString());
        Assert.Equal(correlationId, status.GetProperty("correlationId").GetString());
        Assert.Equal(correlationId, status.GetProperty("approval").GetProperty("correlationId").GetString());
        Assert.Equal("Executed", status.GetProperty("approval").GetProperty("status").GetString());

        var trace = await Ok(await op.GetAsync($"/api/commands/trace/{Uri.EscapeDataString(correlationId)}"));
        Assert.Equal(requestId, Assert.Single(trace.GetProperty("approvals").EnumerateArray()).GetProperty("id").GetGuid());
        var command = Assert.Single(trace.GetProperty("commands").EnumerateArray());
        Assert.Equal(requestId, command.GetProperty("id").GetGuid());
        Assert.Equal(correlationId, command.GetProperty("correlationId").GetString());
        Assert.Contains(trace.GetProperty("audit").EnumerateArray(),
            x => x.GetProperty("eventPhase").GetString() == ControlAuditPhases.Intent);
        Assert.Contains(trace.GetProperty("audit").EnumerateArray(),
            x => x.GetProperty("eventPhase").GetString() == ControlAuditPhases.Execution);
        Assert.Contains(trace.GetProperty("audit").EnumerateArray(),
            x => x.GetProperty("eventPhase").GetString() == ControlAuditPhases.Result);
        Assert.All(trace.GetProperty("audit").EnumerateArray(),
            x => Assert.Equal(correlationId, x.GetProperty("correlationId").GetString()));
    }

    [Fact]
    public async Task ProjectPublishStatePersistsAndPublishedRetryIsIdempotent()
    {
        var admin = await _site.ClientAsync("admin");
        var snapshotId = (await Ok(await admin.PostAsJsonAsync("/api/project/versions", new { note = "发布状态基线" + Guid.NewGuid().ToString("N")[..6] })))
            .GetProperty("id").GetInt32();
        await Ok(await admin.PostAsJsonAsync("/api/devices", AuthorizationTests.Site.DeviceRequest("发布状态设备" + Guid.NewGuid().ToString("N")[..6], _site.AreaA)));
        var preview = await Ok(await admin.PostAsync($"/api/project/versions/{snapshotId}/rollback/preview", null));
        var correlationId = "project-corr-" + Guid.NewGuid().ToString("N");
        var rollback = new HttpRequestMessage(HttpMethod.Post, $"/api/project/versions/{snapshotId}/rollback")
        {
            Content = JsonContent.Create(new
            {
                baseSha = preview.GetProperty("baseSha").GetString(),
                previewToken = preview.GetProperty("previewToken").GetString()
            })
        };
        rollback.Headers.Add(CorrelationContext.HeaderName, correlationId);
        var applied = await Ok(await admin.SendAsync(rollback));
        var versionId = applied.GetProperty("versionId").GetInt32();
        var publish = applied.GetProperty("publish");
        Assert.Equal("done", publish.GetProperty("stage").GetString());
        Assert.Equal("Published", publish.GetProperty("status").GetProperty("state").GetString());
        Assert.Equal(correlationId, publish.GetProperty("status").GetProperty("correlationId").GetString());
        Assert.Equal(JsonValueKind.Null, publish.GetProperty("errorCode").ValueKind);

        var configFactory = _site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
        await using (var config = await configFactory.CreateDbContextAsync())
        {
            var version = await config.ConfigVersions.AsNoTracking().SingleAsync(x => x.Id == versionId);
            Assert.Equal(nameof(ProjectPublishState.Published), version.PublishState);
            Assert.Null(version.PublishErrorCode);
            Assert.Equal(correlationId, version.PublishCorrelationId);
        }

        // 已发布后重复重试：保持首次状态与关联号，不回退、不重复执行业务步骤。
        var retryCorrelation = "project-retry-" + Guid.NewGuid().ToString("N");
        var retry = new HttpRequestMessage(HttpMethod.Post, $"/api/project/versions/{versionId}/publish");
        retry.Headers.Add(CorrelationContext.HeaderName, retryCorrelation);
        var retried = await Ok(await admin.SendAsync(retry));
        Assert.Equal("done", retried.GetProperty("stage").GetString());
        Assert.Equal("Published", retried.GetProperty("status").GetProperty("state").GetString());
        Assert.Equal(correlationId, retried.GetProperty("status").GetProperty("correlationId").GetString());
        await using (var config = await configFactory.CreateDbContextAsync())
        {
            var version = await config.ConfigVersions.AsNoTracking().SingleAsync(x => x.Id == versionId);
            Assert.Equal(nameof(ProjectPublishState.Published), version.PublishState);
            Assert.Equal(correlationId, version.PublishCorrelationId);
        }
        Assert.Equal("project.publish.already_published",
            ProjectPublishStateMachine.Decide(ProjectPublishState.Published, ProjectPublishEvent.RuntimeFailed).Reject!.Code);
    }

    private sealed class BlockingLocalControl : ICollectorControl
    {
        public int Writes;
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public IReadOnlyList<CollectorDeviceStatus> GetStatuses() => [];
        public async Task<CommandExecutionResult> WriteAsync(int deviceId, Tag tag, double value, CancellationToken cancellationToken = default)
        {
            Started.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
            Interlocked.Increment(ref Writes);
            return new CommandExecutionResult(true, "ok", value, GatewayCommandOutcome.Confirmed);
        }
        public void RequestReload() { }
    }
}
