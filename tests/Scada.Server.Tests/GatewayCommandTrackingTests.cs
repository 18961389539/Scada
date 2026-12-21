using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Server.Services;

namespace Scada.Server.Tests;

public partial class GatewayCenterTests
{
    private static AccessContext TrackingAccess(Rig rig, int? userId, Permission permissions = Permission.View | Permission.Control)
    {
        var tags = new Dictionary<int, int[]> { [rig.TagId] = [1] };
        if (rig.TextTagId > 0) tags[rig.TextTagId] = [1];
        var grants = userId is int id
            ? new Dictionary<int, IReadOnlyList<AccessGrant>> { [id] = [new AccessGrant(permissions, null)] }
            : new Dictionary<int, IReadOnlyList<AccessGrant>>();
        var model = new AccessModel(new Dictionary<int, int> { [rig.DeviceId] = 1 }, tags, grants, rig.Clock.Now);
        return model.For(userId);
    }

    private static AccessContext TrackingAdminAccess(Rig rig)
    {
        var model = new AccessModel(new Dictionary<int, int> { [rig.DeviceId] = 1 },
            new Dictionary<int, int[]> { [rig.TagId] = [1] }, new Dictionary<int, IReadOnlyList<AccessGrant>>(), rig.Clock.Now);
        return new AccessContext(null, [new AccessGrant(Permission.Configure, null)], model);
    }

    [Fact]
    public async Task GatewayNumericCommandUsesPersistentIdentityAndUnifiedQuery()
    {
        await using var rig = await Rig.CreateAsync(); await rig.EnableCommandsAsync();
        var id = Guid.NewGuid(); var actor = new CollectorCommandContext(id, rig.OperatorId, "operator");
        var first = rig.Service.ExecuteCommandAsync(rig.DeviceId, rig.TagId, 42, actor, default);
        var duplicate = rig.Service.ExecuteCommandAsync(rig.DeviceId, rig.TagId, 42, actor, default);
        var offered = await rig.Service.CommandOffersAsync(rig.Caller, rig.Session.SessionId, default);
        Assert.Equal(id, Assert.Single(offered.Commands).Id);
        var grant = await rig.Service.AuthorizeCommandAsync(rig.Caller, rig.Session.SessionId, id, default);
        await rig.Service.ReceiveCommandResultAsync(rig.Caller, rig.Session.SessionId,
            new(id, rig.Stream, grant.ExecutionToken, new(GatewayCommandOutcome.Confirmed, "写入及回读成功", 42)), default);
        Assert.True((await first.WaitAsync(TimeSpan.FromSeconds(5))).Success);
        Assert.True((await duplicate.WaitAsync(TimeSpan.FromSeconds(5))).Success);

        var valueConflict = await rig.Service.ExecuteCommandAsync(rig.DeviceId, rig.TagId, 43, actor, default);
        Assert.False(valueConflict.Success); Assert.Equal(GatewayCommandOutcome.NotSent, valueConflict.Outcome); Assert.Contains("不一致", valueConflict.Message);
        var operatorConflict = await rig.Service.ExecuteCommandAsync(rig.DeviceId, rig.TagId, 42, new(id, rig.OperatorId + 77, "other"), default);
        Assert.False(operatorConflict.Success); Assert.Equal(GatewayCommandOutcome.NotSent, operatorConflict.Outcome); Assert.Contains("不一致", operatorConflict.Message);
        var replayBeforeRestart = await rig.Service.ExecuteCommandAsync(rig.DeviceId, rig.TagId, 42, new(id, rig.OperatorId, "operator"), default);
        Assert.True(replayBeforeRestart.Success);

        // 重启模拟：新服务实例不重复下发，统一查询返回网关表里的持久结果与最终反馈。
        var rebuilt = rig.MakeService(rig.History);
        try
        {
            var tracking = new CommandTrackingService(rig.Runtime, rebuilt);
            var access = TrackingAccess(rig, rig.OperatorId);
            var status = await tracking.GetAsync(id, access, default);
            Assert.NotNull(status);
            Assert.Equal("Gateway", status!.Source);
            Assert.Equal(CommandPayloadTypes.Number, status.PayloadType);
            Assert.Equal("Completed", status.State);
            Assert.Equal(GatewayCommandOutcome.Confirmed, status.Result!.Outcome);
            Assert.Equal(42, status.Result.ReadBack);
            Assert.False(status.ManualCheckRequired);
            Assert.Contains(status.Feedback, x => x.Action.StartsWith("受理远程命令"));
            Assert.Contains(status.Feedback, x => x.Action.StartsWith("远程命令回执"));
            Assert.Null(await tracking.GetAsync(id, TrackingAccess(rig, rig.OperatorId + 77), default));
            Assert.NotNull(await tracking.GetAsync(id, TrackingAdminAccess(rig), default));

            var replay = await rebuilt.ExecuteCommandAsync(rig.DeviceId, rig.TagId, 42, actor, default);
            Assert.True(replay.Success); Assert.Equal(id, replay.CommandId);
            Assert.Empty((await rebuilt.CommandOffersAsync(rig.Caller, rig.Session.SessionId, default)).Commands);
            await using var runtime = rig.Runtime.CreateDbContext();
            Assert.Equal(1, await runtime.GatewayCommands.CountAsync(x => x.Id == id));
        }
        finally { rebuilt.Dispose(); }
    }

    [Fact]
    public async Task GatewayTextCommandWritesOnceRejectsConflictsAndReportsExplicitUnknown()
    {
        await using var rig = await Rig.CreateAsync(includeText: true, configure: async r =>
        {
            await using var db = r.Factory.CreateDbContext();
            var text = await db.Tags.SingleAsync(x => x.Id == r.TextTagId);
            text.Writable = true;
            await db.SaveChangesAsync();
        });
        await rig.EnableCommandsAsync();
        await rig.Service.HeartbeatAsync(rig.Caller, rig.Session.SessionId, new(rig.Revision, 0, 0, null, null,
            [new(rig.DeviceId, "remote", true, null, rig.Clock.Now, 1, 1, 0, 0)], [GatewayProtocol.TextWriteCapability]), default);

        var id = Guid.NewGuid(); var actor = new CollectorCommandContext(id, rig.OperatorId, "operator");
        var first = rig.Service.ExecuteTextCommandAsync(rig.DeviceId, rig.TextTagId, "LOT-G", actor, default);
        var duplicate = rig.Service.ExecuteTextCommandAsync(rig.DeviceId, rig.TextTagId, "LOT-G", actor, default);
        var offered = await rig.Service.CommandOffersAsync(rig.Caller, rig.Session.SessionId, default);
        Assert.Equal(id, Assert.Single(offered.Commands).Id);
        var grant = await rig.Service.AuthorizeCommandAsync(rig.Caller, rig.Session.SessionId, id, default);
        await rig.Service.ReceiveCommandResultAsync(rig.Caller, rig.Session.SessionId,
            new(id, rig.Stream, grant.ExecutionToken, new(GatewayCommandOutcome.Confirmed, "文本写入及回读成功", null, "LOT-G")), default);
        var firstResult = await first.WaitAsync(TimeSpan.FromSeconds(5));
        var duplicateResult = await duplicate.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(firstResult.Success); Assert.Equal("LOT-G", firstResult.ReadBackText);
        Assert.True(duplicateResult.Success); Assert.Equal("LOT-G", duplicateResult.ReadBackText);

        var textConflict = await rig.Service.ExecuteTextCommandAsync(rig.DeviceId, rig.TextTagId, "LOT-X", actor, default);
        Assert.False(textConflict.Success); Assert.Equal(GatewayCommandOutcome.NotSent, textConflict.Outcome); Assert.Contains("不一致", textConflict.Message);
        var operatorConflict = await rig.Service.ExecuteTextCommandAsync(rig.DeviceId, rig.TextTagId, "LOT-G", new(id, rig.OperatorId + 77, "other"), default);
        Assert.Equal(GatewayCommandOutcome.NotSent, operatorConflict.Outcome); Assert.Contains("账户或内容不一致", operatorConflict.Message);
        var tagConflict = await rig.Service.ExecuteTextCommandAsync(rig.DeviceId, rig.TagId, "LOT-G", actor, default);
        Assert.Equal(GatewayCommandOutcome.NotSent, tagConflict.Outcome);
        Assert.Empty((await rig.Service.CommandOffersAsync(rig.Caller, rig.Session.SessionId, default)).Commands);

        var rebuilt = rig.MakeService(rig.History);
        try
        {
            var tracking = new CommandTrackingService(rig.Runtime, rebuilt);
            var access = TrackingAccess(rig, rig.OperatorId);
            var status = await tracking.GetAsync(id, access, default);
            Assert.NotNull(status);
            Assert.Equal("Gateway", status!.Source);
            Assert.Equal(CommandPayloadTypes.Text, status.PayloadType);
            Assert.Equal("LOT-G", status.Text);
            Assert.Null(status.Value);
            Assert.Equal("Completed", status.State);
            Assert.Equal(GatewayCommandOutcome.Confirmed, status.Result!.Outcome);
            Assert.Equal("LOT-G", status.Result.ReadBackText);
            Assert.False(status.ManualCheckRequired);

            // 模拟“底层已写入成功但客户端没收到响应”：授权后取消，重启后查询明确未知并转人工核对，不会自动重发。
            var unknownId = Guid.NewGuid(); using var cancel = new CancellationTokenSource();
            var pending = rig.Service.ExecuteTextCommandAsync(rig.DeviceId, rig.TextTagId, "LOT-U",
                new(unknownId, rig.OperatorId, "operator"), cancel.Token);
            Assert.Equal(unknownId, Assert.Single((await rig.Service.CommandOffersAsync(rig.Caller, rig.Session.SessionId, default)).Commands).Id);
            var unknownGrant = await rig.Service.AuthorizeCommandAsync(rig.Caller, rig.Session.SessionId, unknownId, default);
            cancel.Cancel();
            var cancelled = await pending.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(cancelled.Success); Assert.Equal(GatewayCommandOutcome.Unknown, cancelled.Outcome);

            var rebuilt2 = rig.MakeService(rig.History);
            try
            {
                var tracking2 = new CommandTrackingService(rig.Runtime, rebuilt2);
                var unknown = await tracking2.GetAsync(unknownId, access, default);
                Assert.NotNull(unknown);
                Assert.Equal(GatewayCommandOutcome.Unknown, unknown!.Result!.Outcome);
                Assert.True(unknown.ManualCheckRequired);
                Assert.False(string.IsNullOrWhiteSpace(unknown.ManualCheckMessage));
                var retry = await rebuilt2.ExecuteTextCommandAsync(rig.DeviceId, rig.TextTagId, "LOT-U",
                    new(unknownId, rig.OperatorId, "operator"), default);
                Assert.False(retry.Success); Assert.Equal(GatewayCommandOutcome.Unknown, retry.Outcome);
                var conflict = await rebuilt2.ExecuteTextCommandAsync(rig.DeviceId, rig.TextTagId, "LOT-V",
                    new(unknownId, rig.OperatorId, "operator"), default);
                Assert.Equal(GatewayCommandOutcome.NotSent, conflict.Outcome); Assert.Contains("不一致", conflict.Message);
                Assert.Empty((await rebuilt2.CommandOffersAsync(rig.Caller, rig.Session.SessionId, default)).Commands);

                // 网关补发持久执行结果（迟到回执）后确认为成功，人工核对标记清除，仍只有一条命令记录。
                await rig.Service.ReceiveCommandResultAsync(rig.Caller, rig.Session.SessionId,
                    new(unknownId, rig.Stream, unknownGrant.ExecutionToken, new(GatewayCommandOutcome.Confirmed, "文本写入及回读成功", null, "LOT-U")), default);
                var refined = await tracking2.GetAsync(unknownId, access, default);
                Assert.Equal(GatewayCommandOutcome.Confirmed, refined!.Result!.Outcome);
                Assert.Equal("LOT-U", refined.Text);
                Assert.False(refined.ManualCheckRequired);
                await using var runtime = rig.Runtime.CreateDbContext();
                Assert.Equal(2, await runtime.GatewayCommands.CountAsync());
            }
            finally { rebuilt2.Dispose(); }
        }
        finally { rebuilt.Dispose(); }
    }
}
