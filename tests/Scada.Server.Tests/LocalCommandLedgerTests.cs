using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Scada.Core.Entities;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Server.Services;
using Scada.Data;

namespace Scada.Server.Tests;

public sealed class LocalCommandLedgerTests
{
    [Fact]
    public async Task NewRequestIdIsWrittenOnceAndReplayReturnsStoredResult()
    {
        await using var connection = TestRuntime.Open();
        var ledger = new LocalCommandLedger(TestRuntime.Factory(connection));
        var control = new FakeControl();
        var tag = new Tag { Id = 7, DeviceId = 3, Name = "valve" };
        var id = Guid.NewGuid();
        var ctx = new CollectorCommandContext(id, 1, "op");

        var first = await ledger.ExecuteAsync(control, 3, tag, 1, ctx, default);
        Assert.True(first.Success);
        Assert.Equal(GatewayCommandOutcome.Confirmed, first.Outcome);
        Assert.Equal(1, control.Writes);

        var replay = await ledger.ExecuteAsync(control, 3, tag, 1, ctx, default);
        Assert.True(replay.Success);
        Assert.Equal(GatewayCommandOutcome.Confirmed, replay.Outcome);
        Assert.Equal(1, control.Writes);
    }

    [Fact]
    public async Task RunningCommandWithoutResultIsNotRewrittenAndStartupMarksUnknown()
    {
        await using var connection = TestRuntime.Open();
        var factory = TestRuntime.Factory(connection);
        var id = Guid.NewGuid();
        await using (var db = factory.CreateDbContext())
        {
            db.LocalControlCommands.Add(new LocalControlCommand
            {
                Id = id, DeviceId = 3, TagId = 7, Value = 1, UserId = 1, UserName = "op",
                State = "Running", Attempt = 1, CreatedTs = ScadaTime.NowMs()
            });
            await db.SaveChangesAsync();
        }

        var ledger = new LocalCommandLedger(factory);
        var control = new FakeControl();
        var tag = new Tag { Id = 7, DeviceId = 3, Name = "valve" };
        var ctx = new CollectorCommandContext(id, 1, "op");

        var inflight = await ledger.ExecuteAsync(control, 3, tag, 1, ctx, default);
        Assert.False(inflight.Success);
        Assert.Equal(GatewayCommandOutcome.Unknown, inflight.Outcome);
        Assert.Contains("尚未结束", inflight.Message);
        Assert.Equal(0, control.Writes);

        Assert.Equal(1, await ledger.ReconcileStaleAsync(TimeSpan.Zero));
        var unknown = await ledger.ExecuteAsync(control, 3, tag, 1, ctx, default);
        Assert.False(unknown.Success);
        Assert.Equal(GatewayCommandOutcome.Unknown, unknown.Outcome);
        Assert.Contains("结果未知", unknown.Message);
        Assert.Contains("不会自动重发", unknown.Message);
        Assert.Equal(0, control.Writes);
    }

    [Fact]
    public async Task StaleRunningCommandIsMarkedUnknownOnClaimWithoutWriting()
    {
        await using var connection = TestRuntime.Open();
        var factory = TestRuntime.Factory(connection);
        var id = Guid.NewGuid();
        await using (var db = factory.CreateDbContext())
        {
            db.LocalControlCommands.Add(new LocalControlCommand
            {
                Id = id, DeviceId = 3, TagId = 7, Value = 1, UserId = 1, UserName = "op",
                State = "Running", Attempt = 1, CreatedTs = ScadaTime.NowMs() - LocalCommandLedger.StaleRunningMs - 1
            });
            await db.SaveChangesAsync();
        }

        var ledger = new LocalCommandLedger(factory);
        var control = new FakeControl();
        var result = await ledger.ExecuteAsync(control, 3, new Tag { Id = 7, DeviceId = 3, Name = "valve" }, 1,
            new CollectorCommandContext(id, 1, "op"), default);
        Assert.Equal(GatewayCommandOutcome.Unknown, result.Outcome);
        Assert.Contains("结果未知", result.Message);
        Assert.Equal(0, control.Writes);
    }

    [Fact]
    public async Task TextCommandIsWrittenOnceReplaysReadBackTextAndRejectsConflictingReuse()
    {
        await using var connection = TestRuntime.Open();
        var factory = TestRuntime.Factory(connection);
        var ledger = new LocalCommandLedger(factory);
        var control = new FakeControl();
        var tag = new Tag { Id = 8, DeviceId = 3, Name = "lot", DataType = Scada.Core.Enums.TagDataType.String, TextLength = 16 };
        var id = Guid.NewGuid();
        var ctx = new CollectorCommandContext(id, 1, "op");

        var first = await ledger.ExecuteTextAsync(control, 3, tag, "LOT-A", ctx, default);
        Assert.True(first.Success);
        Assert.Equal("LOT-A", first.ReadBackText);
        Assert.Equal(1, control.TextWrites);

        var replay = await ledger.ExecuteTextAsync(control, 3, tag, "LOT-A", ctx, default);
        Assert.True(replay.Success);
        Assert.Equal("LOT-A", replay.ReadBackText);
        Assert.Equal(1, control.TextWrites);

        var different = await ledger.ExecuteTextAsync(control, 3, tag, "LOT-B", ctx, default);
        Assert.False(different.Success);
        Assert.Equal(GatewayCommandOutcome.NotSent, different.Outcome);
        Assert.Contains("不一致", different.Message);
        Assert.Equal(1, control.TextWrites);

        var otherOperator = await ledger.ExecuteTextAsync(control, 3, tag, "LOT-A", new CollectorCommandContext(id, 2, "op2"), default);
        Assert.Equal(GatewayCommandOutcome.NotSent, otherOperator.Outcome);
        Assert.Equal(1, control.TextWrites);

        var numericSameId = await ledger.ExecuteAsync(control, 3, tag, 1, ctx, default);
        Assert.Equal(GatewayCommandOutcome.NotSent, numericSameId.Outcome);
        Assert.Contains("不一致", numericSameId.Message);
        Assert.Equal(0, control.Writes);

        await using var db = factory.CreateDbContext();
        var row = await db.LocalControlCommands.AsNoTracking().SingleAsync(x => x.Id == id);
        Assert.Equal(CommandPayloadTypes.Text, row.PayloadType);
        Assert.Equal("LOT-A", row.Text);
        Assert.Equal(CommandPayloadIdentity.Hash(CommandPayloadTypes.Text, 0, "LOT-A"), row.ContentHash);
    }

    [Fact]
    public async Task InFlightTextCommandBlocksSecondWriteAndCrashLeavesExplicitUnknownAfterRestart()
    {
        var root = Path.Combine(Path.GetTempPath(), "scada-ledger-text-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "runtime.db");
            var factory = TestRuntime.Factory(path);
            var ledger = new LocalCommandLedger(factory);
            var control = new FakeControl();
            var tag = new Tag { Id = 8, DeviceId = 3, Name = "lot", DataType = Scada.Core.Enums.TagDataType.String, TextLength = 16 };
            var id = Guid.NewGuid();
            var ctx = new CollectorCommandContext(id, 1, "op");

            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            control.TextGate = gate;
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            control.TextStarted = started;
            var firstTask = ledger.ExecuteTextAsync(control, 3, tag, "LOT-C", ctx, default);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var concurrent = await ledger.ExecuteTextAsync(control, 3, tag, "LOT-C", ctx, default);
            Assert.False(concurrent.Success);
            Assert.Equal(GatewayCommandOutcome.Unknown, concurrent.Outcome);
            Assert.Contains("尚未结束", concurrent.Message);
            Assert.Equal(0, control.TextWrites);
            gate.SetResult();
            var first = await firstTask.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(first.Success);
            Assert.Equal(1, control.TextWrites);

            // 模拟写成功后进程在落结果前退出：仅剩 Running、无结果。
            var crashedId = Guid.NewGuid();
            await using (var db = factory.CreateDbContext())
            {
                db.LocalControlCommands.Add(new LocalControlCommand
                {
                    Id = crashedId, DeviceId = 3, TagId = 8, PayloadType = CommandPayloadTypes.Text, Text = "LOT-CRASH",
                    ContentHash = CommandPayloadIdentity.Hash(CommandPayloadTypes.Text, 0, "LOT-CRASH"),
                    UserId = 1, UserName = "op", State = "Running", Attempt = 1, CreatedTs = ScadaTime.NowMs()
                });
                await db.SaveChangesAsync();
            }
            // 重启：新账本实例启动收口把滞留命令标为 Unknown，同编号不再写。
            var restarted = new LocalCommandLedger(factory);
            Assert.True(await restarted.ReconcileStaleAsync(TimeSpan.Zero) >= 1);
            var unknown = await restarted.ExecuteTextAsync(control, 3, tag, "LOT-CRASH", new CollectorCommandContext(crashedId, 1, "op"), default);
            Assert.False(unknown.Success);
            Assert.Equal(GatewayCommandOutcome.Unknown, unknown.Outcome);
            Assert.Contains("结果未知", unknown.Message);
            Assert.Equal(1, control.TextWrites);
        }
        finally { await TestSqlite.TryDeleteDirectoryAsync(root); }
    }

    [Fact]
    public async Task LegacyNumericRecordWithoutPayloadTypeIsTreatedAsNumber()
    {
        await using var connection = TestRuntime.Open();
        var factory = TestRuntime.Factory(connection);
        var tag = new Tag { Id = 7, DeviceId = 3, Name = "valve" };
        var id = Guid.NewGuid();
        await using (var db = factory.CreateDbContext())
        {
            db.LocalControlCommands.Add(new LocalControlCommand
            {
                Id = id, DeviceId = 3, TagId = 7, Value = 2.5, PayloadType = "", Text = null, ContentHash = null,
                UserId = 1, UserName = "op", State = "Completed", Attempt = 1, CreatedTs = ScadaTime.NowMs(), CompletedTs = ScadaTime.NowMs(),
                ResultJson = System.Text.Json.JsonSerializer.Serialize(new GatewayCommandResult(GatewayCommandOutcome.Confirmed, "ok", 2.5),
                    new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))
            });
            await db.SaveChangesAsync();
        }
        var ledger = new LocalCommandLedger(factory);
        var control = new FakeControl();
        var ctx = new CollectorCommandContext(id, 1, "op");

        var replay = await ledger.ExecuteAsync(control, 3, tag, 2.5, ctx, default);
        Assert.True(replay.Success);
        Assert.Equal(2.5, replay.ReadBack);
        Assert.Equal(0, control.Writes);

        var textReuse = await ledger.ExecuteTextAsync(control, 3, tag, "2.5", ctx, default);
        Assert.Equal(GatewayCommandOutcome.NotSent, textReuse.Outcome);
        Assert.Contains("不一致", textReuse.Message);
        var valueConflict = await ledger.ExecuteAsync(control, 3, tag, 3.5, ctx, default);
        Assert.Equal(GatewayCommandOutcome.NotSent, valueConflict.Outcome);
        Assert.Equal(0, control.Writes);
        Assert.Equal(0, control.TextWrites);
    }

    // 评审项 05：主备切换/接管后只收口上一代主机的在途命令为结果未知，绝不重复执行控制命令。
    [Fact]
    public async Task StandbyPromotionReconcilesOldPrimaryCommandWithoutReExecuting()
    {
        await using var connection = TestRuntime.Open();
        var factory = TestRuntime.Factory(connection);
        var id = Guid.NewGuid();
        await using (var db = factory.CreateDbContext())
        {
            db.LocalControlCommands.Add(new LocalControlCommand
            {
                Id = id, DeviceId = 3, TagId = 7, Value = 1, UserId = 1, UserName = "op",
                State = "Running", Attempt = 1, CreatedTs = ScadaTime.NowMs()
            });
            await db.SaveChangesAsync();
        }

        var ledger = new LocalCommandLedger(factory);
        var control = new FakeControl();
        var tag = new Tag { Id = 7, DeviceId = 3, Name = "valve" };
        var ctx = new CollectorCommandContext(id, 1, "op");
        var role = new SwitchableNodeRole { IsActive = false, Generation = 1 };
        using var reconciler = new LocalCommandLedgerReconciler(ledger, NullLogger<LocalCommandLedgerReconciler>.Instance, role);
        await reconciler.StartAsync(default);
        try
        {
            // 备机阶段不收口、也不下发控制。
            var standby = await ledger.ExecuteAsync(control, 3, tag, 1, ctx, default);
            Assert.False(standby.Success);
            Assert.Equal(GatewayCommandOutcome.Unknown, standby.Outcome);
            Assert.Equal(0, control.Writes);

            // 主备切换：本机升为主机（代次 +1），上一代主机遗留的 Running 命令收口为 Unknown。
            role.IsActive = true;
            role.Generation = 2;
            var deadline = DateTime.UtcNow.AddSeconds(8);
            while (DateTime.UtcNow < deadline)
            {
                await using var probe = factory.CreateDbContext();
                if (await probe.LocalControlCommands.AsNoTracking().AnyAsync(x => x.Id == id && x.State == "Unknown")) break;
                await Task.Delay(100);
            }

            await using (var verify = factory.CreateDbContext())
            {
                var row = await verify.LocalControlCommands.AsNoTracking().SingleAsync(x => x.Id == id);
                Assert.Equal("Unknown", row.State);
                using var resultJson = System.Text.Json.JsonDocument.Parse(row.ResultJson!);
                Assert.Contains("不会自动重发", resultJson.RootElement.GetProperty("message").GetString()!);
            }

            var replay = await ledger.ExecuteAsync(control, 3, tag, 1, ctx, default);
            Assert.False(replay.Success);
            Assert.Equal(GatewayCommandOutcome.Unknown, replay.Outcome);
            Assert.Contains("结果未知", replay.Message);
            Assert.Contains("不会自动重发", replay.Message);
            Assert.Equal(0, control.Writes);

            // 再次切换代次也不会把已收口的命令重新下发。
            role.Generation = 3;
            await Task.Delay(1200);
            Assert.Equal(0, control.Writes);
        }
        finally { await reconciler.StopAsync(default); }
    }

    [Fact]
    public async Task NewlyExecutedCommandOnNewPrimaryIsNotReconciledOrReplayedAfterGenerationChange()
    {
        await using var connection = TestRuntime.Open();
        var factory = TestRuntime.Factory(connection);
        var ledger = new LocalCommandLedger(factory);
        var control = new FakeControl();
        var tag = new Tag { Id = 7, DeviceId = 3, Name = "valve" };
        var id = Guid.NewGuid();
        var ctx = new CollectorCommandContext(id, 1, "op");
        var role = new SwitchableNodeRole { IsActive = true, Generation = 1 };
        using var reconciler = new LocalCommandLedgerReconciler(ledger, NullLogger<LocalCommandLedgerReconciler>.Instance, role);
        await reconciler.StartAsync(default);
        try
        {
            var first = await ledger.ExecuteAsync(control, 3, tag, 1, ctx, default);
            Assert.True(first.Success);
            Assert.Equal(1, control.Writes);

            role.Generation = 2;
            await Task.Delay(1200);
            var replay = await ledger.ExecuteAsync(control, 3, tag, 1, ctx, default);
            Assert.True(replay.Success);
            Assert.Equal(GatewayCommandOutcome.Confirmed, replay.Outcome);
            Assert.Equal(1, control.Writes);
        }
        finally { await reconciler.StopAsync(default); }
    }

    private sealed class SwitchableNodeRole : INodeRole
    {
        public bool IsActive { get; set; }
        public long Generation { get; set; }
    }

    private sealed class FakeControl : ICollectorControl
    {
        public int Writes;
        public int TextWrites;
        public TaskCompletionSource? TextGate;
        public TaskCompletionSource? TextStarted;
        public IReadOnlyList<CollectorDeviceStatus> GetStatuses() => [];
        public void RequestReload() { }
        public Task<CommandExecutionResult> WriteAsync(int deviceId, Tag tag, double value, CancellationToken cancellationToken = default)
        {
            Writes++;
            return Task.FromResult(new CommandExecutionResult(true, "ok", Outcome: GatewayCommandOutcome.Confirmed));
        }
        public async Task<CommandExecutionResult> WriteTextIdentifiedAsync(int deviceId, Tag tag, string text, CollectorCommandContext context, CancellationToken cancellationToken = default)
        {
            TextStarted?.TrySetResult();
            if (TextGate is { } gate) await gate.Task;
            TextWrites++;
            return new CommandExecutionResult(true, "文本写入成功", Outcome: GatewayCommandOutcome.Confirmed, ReadBackText: text);
        }
    }
}
