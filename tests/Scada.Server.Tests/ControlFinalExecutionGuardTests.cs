using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Engine.Control;
using Scada.Server.Services;

namespace Scada.Server.Tests;

/// <summary>
/// P0-10 控制操作最终执行校验：入口通过后、真正写入前再次检查用户、权限、设备在线/状态、模式、急停、
/// 联锁、期限、值域、设备占用和幂等；所有拒绝都有稳定结果码，审计记录请求/执行/结果三阶段。
/// </summary>
public sealed class ControlFinalExecutionGuardTests : IClassFixture<ControlFinalExecutionGuardTests.FinalGuardSite>
{
    public sealed class GuardLocalCollector(IRealtimeCache cache) : ILocalCollector
    {
        public readonly List<(int TagId, double Value)> Writes = [];
        public readonly List<(int TagId, string Text)> TextWrites = [];
        public IReadOnlyList<CollectorDeviceStatus> Statuses { get; set; } = [];
        public Func<int, string?, Task>? BeforeWrite { get; set; }

        public IReadOnlyList<CollectorDeviceStatus> GetStatuses() => Statuses;
        public void RequestReload() { }
        public bool IsDeviceQuiescent(int deviceId) => true;
        public CollectorDeviceDiagnostics? GetDiagnostics(int deviceId) => null;
        public CollectorReconnectResult RequestReconnect(int deviceId) => CollectorReconnectResult.Ok;
        public Task<IReadOnlyList<TagValue>> ReadAsync(int deviceId, IReadOnlyList<int> tagIds, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<TagValue>>([]);

        public async Task<CommandExecutionResult> WriteAsync(int deviceId, Tag tag, double value, CancellationToken cancellationToken = default) =>
            await WriteCoreAsync(deviceId, tag, value, null, new CollectorCommandContext(Guid.NewGuid(), null, "test"), cancellationToken);

        public Task<CommandExecutionResult> WriteIdentifiedAsync(int deviceId, Tag tag, double value, CollectorCommandContext context, CancellationToken cancellationToken = default) =>
            WriteCoreAsync(deviceId, tag, value, null, context, cancellationToken);

        public async Task<CommandExecutionResult> WriteTextAsync(int deviceId, Tag tag, string text, CancellationToken cancellationToken = default) =>
            await WriteCoreAsync(deviceId, tag, 0, text, new CollectorCommandContext(Guid.NewGuid(), null, "test"), cancellationToken);

        public Task<CommandExecutionResult> WriteTextIdentifiedAsync(int deviceId, Tag tag, string text, CollectorCommandContext context, CancellationToken cancellationToken = default) =>
            WriteCoreAsync(deviceId, tag, 0, text, context, cancellationToken);

        private async Task<CommandExecutionResult> WriteCoreAsync(int deviceId, Tag tag, double value, string? text,
            CollectorCommandContext context, CancellationToken ct)
        {
            if (BeforeWrite is { } before) await before(tag.Id, text);
            if (context.FinalValidation is { } validate)
            {
                var decision = await validate(ct);
                if (!decision.Allowed)
                    return new(false, decision.Message ?? "执行前校验未通过", Outcome: GatewayCommandOutcome.NotSent,
                        CommandId: context.RequestId, ErrorCode: decision.ResultCode);
            }
            if (text is null)
            {
                lock (Writes) Writes.Add((tag.Id, value));
                cache.Set(new TagValue(tag.Id, value, TagQuality.Good, ScadaTime.NowMs()));
                return new(true, "写入成功", value, GatewayCommandOutcome.Confirmed);
            }
            lock (TextWrites) TextWrites.Add((tag.Id, text));
            cache.Set(new TagValue(tag.Id, 0, TagQuality.Good, ScadaTime.NowMs(), Text: text));
            return new(true, "文本写入成功", Outcome: GatewayCommandOutcome.Confirmed, ReadBackText: text);
        }

        public int Count(int tagId) { lock (Writes) return Writes.Count(x => x.TagId == tagId); }
        public int TextCount(int tagId) { lock (TextWrites) return TextWrites.Count(x => x.TagId == tagId); }
    }

    public sealed class FinalGuardSite : ControlTests.ControlSite
    {
        protected override void ConfigureServices(IServiceCollection services)
        {
            // 保留真实的 GatewayCollectorCoordinator + LocalCommandLedger + DeviceWorker 前置链路，
            // 只替换最末端本机执行器；执行器会主动调用上下文里的最终校验回调，等价于 DeviceWorker 出队前校验。
            services.RemoveAll<ILocalCollector>();
            services.AddSingleton<GuardLocalCollector>();
            services.AddSingleton<ILocalCollector>(sp => sp.GetRequiredService<GuardLocalCollector>());
        }
    }

    private readonly FinalGuardSite _site;
    public ControlFinalExecutionGuardTests(FinalGuardSite site) => _site = site;

    private GuardLocalCollector Collector => _site.Services.GetRequiredService<GuardLocalCollector>();
    private IDbContextFactory<ConfigDbContext> Config => _site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
    private IDbContextFactory<RuntimeDbContext> Runtime => _site.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();
    private ControlCommandService Commands => _site.Services.GetRequiredService<ControlCommandService>();

    private static string U() => Guid.NewGuid().ToString("N")[..6];

    private static async Task<JsonElement> Ok(HttpResponseMessage response, bool allowBusinessFailure = false)
    {
        if (!allowBusinessFailure)
            Assert.True(response.IsSuccessStatusCode, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        var body = await response.Content.ReadAsStringAsync();
        if (response.StatusCode == HttpStatusCode.NoContent || string.IsNullOrWhiteSpace(body)) return default;
        var json = JsonDocument.Parse(body).RootElement.Clone();
        if (!allowBusinessFailure && json.TryGetProperty("success", out var success))
            Assert.True(success.GetBoolean(), json.ToString());
        return json;
    }

    private async Task<int> TagAsync(HttpClient admin, string name, bool text = false)
    {
        var body = new
        {
            deviceId = _site.DeviceA, name = name + U(), area = "HoldingRegister",
            address = _site.NextTagAddress(), dataType = text ? "String" : "Float",
            textLength = text ? 16 : 0, scale = 1.0, offset = 0.0, writable = true,
            archiveMode = "None", deadband = 0.0, archivePeriodSec = 600
        };
        var created = await Ok(await admin.PostAsJsonAsync("/api/tags", body));
        return created.GetProperty("id").GetInt32();
    }

    private void SetCache(int tagId, double value) =>
        _site.Services.GetRequiredService<IRealtimeCache>().Set(new TagValue(tagId, value, TagQuality.Good, ScadaTime.NowMs()));

    private static object Point(bool confirm = false, string? permit = null, double? max = null) =>
        new
        {
            requireConfirm = confirm, requireFreshReference = false, dualApproval = false, approvalTimeoutSec = 300,
            permitExpression = permit, permitMessage = (string?)null, limitMin = (double?)null, limitMax = max,
            maxStep = (double?)null, feedbackExpression = (string?)null, feedbackTimeoutMs = 10000
        };

    private static Task<HttpResponseMessage> PostCommandAsync(HttpClient client, object body) =>
        client.PostAsJsonAsync("/api/commands", body);

    private static CollectorDeviceStatus Status(int deviceId, bool online, DeviceState state) =>
        new(deviceId, "A区设备", online, online ? null : "离线", ScadaTime.NowMs(), 10, 1, 0, 0,
            State: state, StateReason: online ? "在线" : "离线");

    [Fact]
    public async Task DuplicateIdempotencyKeyAcrossDifferentCommandIdsExecutesOnceAndConflictsOnDifferentPayload()
    {
        var admin = await _site.ClientAsync("admin");
        var op = await _site.ClientAsync("opA");
        var tag = await TagAsync(admin, "幂等最终执行");
        SetCache(tag, 0);
        var key = "p010-key-" + Guid.NewGuid().ToString("N");
        var firstId = Guid.NewGuid();
        var secondId = Guid.NewGuid();
        var first = await Commands.SubmitAsync(new ControlSubmission(tag, 7, new ControlActor(_site.RevokeUserId, "unused"), ControlOrigin.Operator,
            "最终校验测试", Confirmed: true, RequestId: firstId, IdempotencyKey: key), default);
        Assert.True(first.Success, first.Message);
        var second = await Commands.SubmitAsync(new ControlSubmission(tag, 7, new ControlActor(_site.RevokeUserId, "unused"), ControlOrigin.Operator,
            "最终校验测试", Confirmed: true, RequestId: secondId, IdempotencyKey: key), default);
        Assert.True(second.Success, second.Message);
        Assert.Equal(first.CommandId, second.CommandId);
        Assert.True(second.IdempotentReplay);
        Assert.Equal(1, Collector.Count(tag));

        var conflict = await Commands.SubmitAsync(new ControlSubmission(tag, 8, new ControlActor(_site.RevokeUserId, "unused"), ControlOrigin.Operator,
            "最终校验测试", Confirmed: true, RequestId: Guid.NewGuid(), IdempotencyKey: key), default);
        Assert.False(conflict.Success);
        Assert.Equal(ControlResultCodes.PayloadConflict, conflict.ErrorCode);
        Assert.Equal(1, Collector.Count(tag));

        await using var runtime = await Runtime.CreateDbContextAsync();
        var rows = await runtime.ControlCommands.AsNoTracking().Where(x => x.IdempotencyKey == key).ToListAsync();
        Assert.Single(rows);
        Assert.Equal(ControlCommandStatus.Completed, rows[0].Status);
        Assert.Equal(firstId, rows[0].Id);
        Assert.NotNull(rows[0].ExecutedAt);
    }

    [Fact]
    public async Task OfflineCommandIsRejectedAtExecutionAndNeverQueuedForLater()
    {
        var admin = await _site.ClientAsync("admin");
        var op = await _site.ClientAsync("opA");
        var tag = await TagAsync(admin, "离线不排队");
        SetCache(tag, 0);
        Collector.Statuses = [Status(_site.DeviceA, online: false, DeviceState.Disconnected)];
        try
        {
            var requestId = Guid.NewGuid();
            var response = await PostCommandAsync(op, new { tagId = tag, value = 11, requestId, confirmed = true });
            var body = await Ok(response, allowBusinessFailure: true);
            Assert.False(body.GetProperty("success").GetBoolean(), body.ToString());
            Assert.Equal(ControlResultCodes.DeviceOffline, body.GetProperty("errorCode").GetString());
            var status = await Ok(await op.GetAsync($"/api/commands/{requestId}"));
            Assert.Equal("Control", status.GetProperty("source").GetString());
            Assert.Equal("Rejected", status.GetProperty("state").GetString());
            Assert.Equal(ControlResultCodes.DeviceOffline, status.GetProperty("resultCode").GetString());
            Assert.Equal(0, Collector.Count(tag));

            // 设备恢复后旧命令仍不会补执行：没有留下排队项。
            Collector.Statuses = [];
            await Task.Delay(150);
            Assert.Equal(0, Collector.Count(tag));
            await using var runtime = await Runtime.CreateDbContextAsync();
            Assert.False(await runtime.LocalControlCommands.AsNoTracking().AnyAsync(x => x.TagId == tag && x.State == "Pending"));
        }
        finally { Collector.Statuses = []; }
    }

    [Fact]
    public async Task FinalCheckRejectsDisabledUserAndRevokedPermission()
    {
        var admin = await _site.ClientAsync("admin");
        var op = await _site.ClientAsync("opA");
        var revoke = await _site.ClientAsync("revokeA");
        var tag = await TagAsync(admin, "撤权不执行");
        SetCache(tag, 0);

        // 1) 用户停用：命令已通过入口，在真正写入回调前用户被停用，最终校验必须再次查库。
        Collector.BeforeWrite = async (_, _) =>
        {
            await using var cfg = await Config.CreateDbContextAsync();
            (await cfg.Users.SingleAsync(x => x.Id == _site.RevokeUserId)).Enabled = false;
            await cfg.SaveChangesAsync();
        };
        try
        {
            var disabled = await Ok(await PostCommandAsync(revoke, new { tagId = tag, value = 1, requestId = Guid.NewGuid(), confirmed = true }), true);
            Assert.Equal(ControlResultCodes.UserDisabled, disabled.GetProperty("errorCode").GetString());
            Assert.Equal(0, Collector.Count(tag));
        }
        finally
        {
            Collector.BeforeWrite = null;
            await using var cfg = await Config.CreateDbContextAsync();
            (await cfg.Users.SingleAsync(x => x.Id == _site.RevokeUserId)).Enabled = true;
            await cfg.SaveChangesAsync();
        }

        // 2) 权限撤销：模拟“提交后权限被收回”，在真正写入回调前删除区域授权。
        List<UserRoleAssignment> saved;
        await using (var cfg = await Config.CreateDbContextAsync())
            saved = await cfg.UserRoleAssignments.AsNoTracking().Where(x => x.UserId == _site.RevokeUserId).ToListAsync();
        Assert.NotEmpty(saved);
        Collector.BeforeWrite = async (_, _) =>
        {
            await using var cfg = await Config.CreateDbContextAsync();
            await cfg.UserRoleAssignments.Where(x => x.UserId == _site.RevokeUserId).ExecuteDeleteAsync();
        };
        try
        {
            var revoked = await Ok(await PostCommandAsync(revoke, new { tagId = tag, value = 2, requestId = Guid.NewGuid(), confirmed = true }), true);
            Assert.Equal(ControlResultCodes.PermissionRevoked, revoked.GetProperty("errorCode").GetString());
            Assert.Equal(0, Collector.Count(tag));
        }
        finally
        {
            Collector.BeforeWrite = null;
            await using var cfg = await Config.CreateDbContextAsync();
            cfg.UserRoleAssignments.AddRange(saved);
            await cfg.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task FinalCheckRejectsModeChangeInterlockValueChangeAndBusyDeviceWithDistinctCodes()
    {
        var admin = await _site.ClientAsync("admin");
        var op = await _site.ClientAsync("opA");
        var tag = await TagAsync(admin, "最终条件");
        var permit = await TagAsync(admin, "最终许可");
        SetCache(tag, 0); SetCache(permit, 1);
        var point = await Ok(await admin.PutAsJsonAsync($"/api/control/points/{tag}", Point(permit: $"#{permit} > 0", max: 100)));
        Assert.Equal(tag, point.GetProperty("tagId").GetInt32());

        // 模式在真正写入前变为就地：旧命令失效。
        Collector.BeforeWrite = async (_, _) =>
        {
            await using var runtime = await Runtime.CreateDbContextAsync();
            var state = await runtime.DeviceControlStates.SingleOrDefaultAsync(x => x.DeviceId == _site.DeviceA);
            if (state is null)
                runtime.DeviceControlStates.Add(new DeviceControlState
                {
                    DeviceId = _site.DeviceA, Mode = DeviceControlMode.Local, Reason = "现场接管",
                    ChangedBy = "test", ChangedTs = ScadaTime.NowMs()
                });
            else state.Mode = DeviceControlMode.Local;
            await runtime.SaveChangesAsync();
        };
        try
        {
            var local = await Ok(await PostCommandAsync(op, new { tagId = tag, value = 30, requestId = Guid.NewGuid(), confirmed = true }), true);
            Assert.Equal(ControlResultCodes.DeviceLocal, local.GetProperty("errorCode").GetString());
            Assert.Equal(0, Collector.Count(tag));
        }
        finally
        {
            await using var runtime = await Runtime.CreateDbContextAsync();
            await runtime.DeviceControlStates.Where(x => x.DeviceId == _site.DeviceA).ExecuteDeleteAsync();
        }

        // 联锁条件在真正写入前变为不满足。
        Collector.BeforeWrite = (_, _) => { SetCache(permit, 0); return Task.CompletedTask; };
        try
        {
            var interlock = await Ok(await PostCommandAsync(op, new { tagId = tag, value = 30, requestId = Guid.NewGuid(), confirmed = true }), true);
            Assert.Equal(ControlResultCodes.InterlockUnmet, interlock.GetProperty("errorCode").GetString());
            Assert.Equal(0, Collector.Count(tag));
        }
        finally { Collector.BeforeWrite = null; SetCache(permit, 1); }

        // 目标值配置在执行前被收紧。
        Collector.BeforeWrite = async (_, _) =>
        {
            await using var cfg = await Config.CreateDbContextAsync();
            await cfg.ControlPoints.Where(x => x.TagId == tag).ExecuteUpdateAsync(x => x.SetProperty(p => p.LimitMax, 10d));
        };
        try
        {
            var limited = await Ok(await PostCommandAsync(op, new { tagId = tag, value = 60, requestId = Guid.NewGuid(), confirmed = true }), true);
            Assert.Equal(ControlResultCodes.LimitExceeded, limited.GetProperty("errorCode").GetString());
            Assert.Equal(0, Collector.Count(tag));
        }
        finally
        {
            Collector.BeforeWrite = null;
            await using var cfg = await Config.CreateDbContextAsync();
            await cfg.ControlPoints.Where(x => x.TagId == tag).ExecuteUpdateAsync(x => x.SetProperty(p => p.LimitMax, 100d));
        }

        // 同一设备被另一条执行中命令占用。
        var busyId = Guid.NewGuid();
        Collector.BeforeWrite = async (_, _) =>
        {
            await using var runtime = await Runtime.CreateDbContextAsync();
            runtime.LocalControlCommands.Add(new LocalControlCommand
            {
                Id = busyId, DeviceId = _site.DeviceA, TagId = tag, Value = 1, UserId = _site.RevokeUserId,
                UserName = "revokeA", State = "Running", Attempt = 1, CreatedTs = ScadaTime.NowMs()
            });
            await runtime.SaveChangesAsync();
        };
        try
        {
            var busy = await Ok(await PostCommandAsync(op, new { tagId = tag, value = 20, requestId = Guid.NewGuid(), confirmed = true }), true);
            Assert.Equal(ControlResultCodes.DeviceBusy, busy.GetProperty("errorCode").GetString());
            Assert.Equal(0, Collector.Count(tag));
        }
        finally
        {
            Collector.BeforeWrite = null;
            await using var runtime = await Runtime.CreateDbContextAsync();
            await runtime.LocalControlCommands.Where(x => x.Id == busyId).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task ExpiredEmergencyStopAndDeviceStateBlockedProduceExplicitResultCodes()
    {
        var admin = await _site.ClientAsync("admin");
        var op = await _site.ClientAsync("opA");
        var tag = await TagAsync(admin, "期限与急停");
        SetCache(tag, 0);

        var expired = await Ok(await PostCommandAsync(op, new
        {
            tagId = tag, value = 1, requestId = Guid.NewGuid(), confirmed = true, expireAt = ScadaTime.NowMs() - 1000
        }), true);
        Assert.Equal(ControlResultCodes.CommandExpired, expired.GetProperty("errorCode").GetString());
        Assert.Equal(0, Collector.Count(tag));

        var estop = await TagAsync(admin, "急停按钮");
        SetCache(estop, 1);
        var stopped = await Ok(await PostCommandAsync(op, new { tagId = tag, value = 1, requestId = Guid.NewGuid(), confirmed = true }), true);
        Assert.Equal(ControlResultCodes.EmergencyStop, stopped.GetProperty("errorCode").GetString());
        Assert.Equal(0, Collector.Count(tag));
        SetCache(estop, 0);

        Collector.Statuses = [Status(_site.DeviceA, online: false, DeviceState.Faulted)];
        try
        {
            var faulted = await Ok(await PostCommandAsync(op, new { tagId = tag, value = 1, requestId = Guid.NewGuid(), confirmed = true }), true);
            Assert.Equal(ControlResultCodes.DeviceStateBlocked, faulted.GetProperty("errorCode").GetString());
            Assert.Equal(0, Collector.Count(tag));
        }
        finally { Collector.Statuses = []; }
    }

    [Fact]
    public async Task SimulationAndRealDevicesUseTheSameFinalGuardAndAuditRequestExecutionResult()
    {
        var admin = await _site.ClientAsync("admin");
        var op = await _site.ClientAsync("opA");
        var tag = await TagAsync(admin, "模式一致");
        SetCache(tag, 0);
        var original = false;
        await using (var cfg = await Config.CreateDbContextAsync())
            original = (await cfg.Devices.SingleAsync(x => x.Id == _site.DeviceA)).SimulationEnabled;

        try
        {
            foreach (var simulated in new[] { false, true })
            {
                await using (var cfg = await Config.CreateDbContextAsync())
                {
                    var device = await cfg.Devices.SingleAsync(x => x.Id == _site.DeviceA);
                    device.SimulationEnabled = simulated;
                    await cfg.SaveChangesAsync();
                }
                Collector.BeforeWrite = async (_, _) =>
                {
                    await using var runtime = await Runtime.CreateDbContextAsync();
                    runtime.DeviceControlStates.Add(new DeviceControlState
                    { DeviceId = _site.DeviceA, Mode = DeviceControlMode.Local, Reason = "最终校验", ChangedBy = "test", ChangedTs = ScadaTime.NowMs() });
                    await runtime.SaveChangesAsync();
                };
                try
                {
                    var response = await Ok(await PostCommandAsync(op, new { tagId = tag, value = 5, requestId = Guid.NewGuid(), confirmed = true }), true);
                    Assert.True(response.TryGetProperty("errorCode", out var code) && code.GetString() == ControlResultCodes.DeviceLocal, response.ToString());
                    Assert.Equal(0, Collector.Count(tag));
                }
                finally
                {
                    Collector.BeforeWrite = null;
                    await using var runtime = await Runtime.CreateDbContextAsync();
                    await runtime.DeviceControlStates.Where(x => x.DeviceId == _site.DeviceA).ExecuteDeleteAsync();
                }
            }
        }
        finally
        {
            await using var cfg = await Config.CreateDbContextAsync();
            (await cfg.Devices.SingleAsync(x => x.Id == _site.DeviceA)).SimulationEnabled = original;
            await cfg.SaveChangesAsync();
        }

        // 成功命令的审计必须包含请求(Intent)、执行(Execution)、结果(Result)三阶段且带命令号。
        var commandId = Guid.NewGuid();
        var correlationId = "p010-audit-" + Guid.NewGuid().ToString("N");
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/commands")
        {
            Content = JsonContent.Create(new { tagId = tag, value = 8, requestId = commandId, confirmed = true })
        };
        request.Headers.TryAddWithoutValidation(CorrelationContext.HeaderName, correlationId);
        var success = await Ok(await op.SendAsync(request));
        Assert.True(success.GetProperty("success").GetBoolean());
        Assert.Equal(1, Collector.Count(tag));
        await using (var runtime = await Runtime.CreateDbContextAsync())
        {
            var phases = await runtime.OperationLogs.AsNoTracking()
                .Where(x => x.CommandId == commandId.ToString("D"))
                .Select(x => x.EventPhase)
                .ToListAsync();
            Assert.Contains(ControlAuditPhases.Intent, phases);
            Assert.Contains(ControlAuditPhases.Execution, phases);
            Assert.Contains(ControlAuditPhases.Result, phases);
            var command = await runtime.ControlCommands.AsNoTracking().SingleAsync(x => x.Id == commandId);
            Assert.Equal(ControlCommandStatus.Completed, command.Status);
            Assert.Equal(_site.DeviceA, command.DeviceId);
            Assert.Equal(tag, command.TagId);
            Assert.True(command.RequestedAt > 0);
            Assert.NotNull(command.InterlockSnapshot);
            Assert.NotNull(command.ExecutedAt);
        }
    }
}
