using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Engine.History;
using Scada.Server.Ha;

namespace Scada.Server.Tests;

public sealed class TakeoverReviewHistoryTests
{
    [Fact]
    public async Task SnapshotListsUnreplayedSpoolAndLossWindows()
    {
        await using var connection = TestRuntime.Open();
        var runtime = TestRuntime.Factory(connection);
        var root = Path.Combine(Path.GetTempPath(), "takeover-spool-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var spool = new HistorySpool(root);
            await spool.AppendAsync(
            [
                new HistoryValue(1, 1_000, 1.5, TagQuality.Good),
                new HistoryValue(1, 2_000, 2.5, TagQuality.Good)
            ], default);
            var loss = new HistoryLossLog();
            loss.Record(HistoryGapKind.Rejected, 1_000, 3_000, detail: "test");

            var service = new TakeoverReviewService(runtime, new StandaloneNodeRole(), spool, loss);
            var review = await service.SnapshotAsync();
            Assert.NotNull(review.UnreplayedSpool);
            Assert.True(review.UnreplayedSpool!.ApproxCount >= 2);
            Assert.Equal(1_000, review.UnreplayedSpool.From);
            Assert.Equal(2_000, review.UnreplayedSpool.To);
            Assert.Equal(1, review.LossWindows);
            Assert.Equal(1_000, review.LossOldestFrom);
            Assert.Contains(review.Items, x => x.Kind == "history-spool");
            Assert.Contains(review.Items, x => x.Kind == "history-loss");
            Assert.Contains(service.HealthWarnings(), x => x.Code == "ha_takeover_review" && x.Message.Contains("暂存") && x.Message.Contains("缺口"));
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }


    [Fact]
    public async Task SnapshotListsUnreleasedMomentaryLeases()
    {
        await using var connection = TestRuntime.Open();
        var runtime = TestRuntime.Factory(connection);
        await using (var db = runtime.CreateDbContext())
        {
            db.MomentaryLeases.Add(new MomentaryLease
            {
                Id = Guid.NewGuid(), TagId = 17, ReleaseValue = 0, UserName = "op", Source = "画面",
                Kind = MomentaryLeaseKind.Press, State = MomentaryLeaseState.Active, ReleaseId = Guid.NewGuid(),
                CreatedTs = 1_000, StartDeadlineTs = 2_000, ExpiresTs = 3_000
            });
            await db.SaveChangesAsync();
        }

        var service = new TakeoverReviewService(runtime, new StandaloneNodeRole());
        var review = await service.SnapshotAsync();
        Assert.Equal(1, review.UnreleasedMomentary);
        Assert.Contains(review.Items, x => x.Kind == "momentary" && x.Name.Contains("#17") && x.Message.Contains("未释放"));
        Assert.Contains(service.HealthWarnings(), x => x.Code == "ha_takeover_review" && x.Message.Contains("未释放点动") && x.Message.Contains("不计入官方工艺报警"));
    }

    [Fact]
    public async Task UnknownCommandVerificationIsPerItemAndNeverChangesCommandState()
    {
        await using var connection = TestRuntime.Open();
        var runtime = TestRuntime.Factory(connection);
        var id1 = Guid.NewGuid();
        var id2 = Guid.NewGuid();
        await using (var db = runtime.CreateDbContext())
        {
            db.LocalControlCommands.AddRange(
                new LocalControlCommand { Id = id1, DeviceId = 5, TagId = 9, Value = 1, UserName = "op", State = "Unknown", CreatedTs = 1_000, ResultJson = "结果未知" },
                new LocalControlCommand { Id = id2, DeviceId = 5, TagId = 10, Value = 2, UserName = "op", State = "Unknown", CreatedTs = 2_000, ResultJson = "结果未知" });
            await db.SaveChangesAsync();
        }

        var service = new TakeoverReviewService(runtime, new StandaloneNodeRole());
        var before = await service.SnapshotAsync();
        Assert.Equal(2, before.UnknownCommands);
        Assert.Equal(0, before.VerifiedCommands);

        // 非法结果或空说明不落库
        Assert.Equal(CommandReviewOutcome.InvalidRequest, (await service.VerifyUnknownCommandAsync(id1, "bogus", "note", 1, "admin")).Outcome);
        Assert.Equal(CommandReviewOutcome.InvalidRequest, (await service.VerifyUnknownCommandAsync(id1, "executed", "   ", 1, "admin")).Outcome);
        Assert.Equal(CommandReviewOutcome.NotFound, (await service.VerifyUnknownCommandAsync(Guid.NewGuid(), "executed", "note", 1, "admin")).Outcome);

        // 逐条核对第一条：确认未执行；只追加核对记录，不改命令状态，不重发
        var first = await service.VerifyUnknownCommandAsync(id1, "not_executed", "现场已断电确认未执行", 7, "admin");
        Assert.Equal(CommandReviewOutcome.Recorded, first.Outcome);
        Assert.Equal(1, first.PendingUnknownCommands);
        Assert.Equal(1, first.VerifiedCommands);
        var after = await service.SnapshotAsync();
        Assert.Equal(1, after.UnknownCommands);
        Assert.Equal(1, after.VerifiedCommands);
        Assert.DoesNotContain(after.Items, x => x.Kind == "command" && x.Id == id1.ToString());
        Assert.Contains(after.Items, x => x.Kind == "command" && x.Id == id2.ToString());
        await using (var db = runtime.CreateDbContext())
        {
            var stored = await db.LocalControlCommands.AsNoTracking().SingleAsync(x => x.Id == id1);
            Assert.Equal("Unknown", stored.State);
            var log = await db.OperationLogs.AsNoTracking().SingleAsync(x => x.Action == TakeoverReviewService.VerifyUnknownCommandAction);
            Assert.Equal("admin", log.UserName);
            Assert.Equal(7, log.UserId);
            Assert.Contains("现场已断电确认未执行", log.Result);
            Assert.Equal(id1.ToString(), log.TargetId);
        }

        // 同一命令重复确认被拒；确认记录只有一条
        var again = await service.VerifyUnknownCommandAsync(id1, "executed", "重复", 7, "admin");
        Assert.Equal(CommandReviewOutcome.AlreadyConfirmed, again.Outcome);

        // unresolved 只追加核对经过，命令仍留在未决列表；之后仍可继续核对
        var unresolved = await service.VerifyUnknownCommandAsync(id2, "unresolved", "现场暂时无法靠近", 8, "op2");
        Assert.Equal(CommandReviewOutcome.Recorded, unresolved.Outcome);
        Assert.Equal(1, unresolved.PendingUnknownCommands);
        Assert.Equal(1, unresolved.VerifiedCommands);
        var second = await service.VerifyUnknownCommandAsync(id2, "executed", "调监控确认已执行", 8, "op2");
        Assert.Equal(CommandReviewOutcome.Recorded, second.Outcome);
        Assert.Equal(0, second.PendingUnknownCommands);
        Assert.Equal(2, second.VerifiedCommands);
        var final = await service.SnapshotAsync();
        Assert.Equal(0, final.UnknownCommands);
        Assert.Equal(2, final.VerifiedCommands);
        Assert.DoesNotContain(final.Items, x => x.Kind == "command");
        Assert.DoesNotContain(service.HealthWarnings(), x => x.Code == "ha_takeover_review");
    }

    [Fact]
    public async Task SnapshotWithoutPendingHistoryIsEmpty()
    {
        await using var connection = TestRuntime.Open();
        var runtime = TestRuntime.Factory(connection);
        var review = await new TakeoverReviewService(runtime, new StandaloneNodeRole()).SnapshotAsync();
        Assert.Equal(0, review.UnknownCommands);
        Assert.Equal(0, review.LossWindows);
        Assert.True(review.UnreplayedSpool is null || review.UnreplayedSpool.ApproxCount == 0);
        Assert.Empty(review.Items);
        Assert.Empty(new TakeoverReviewService(runtime, new StandaloneNodeRole()).HealthWarnings());
    }
}
