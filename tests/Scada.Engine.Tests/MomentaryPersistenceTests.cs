using System.Data.Common;
using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data;
using Scada.Engine.Control;
using Scada.Engine.Realtime;

namespace Scada.Engine.Tests;

// 评审项 15：点动租约持久化异常处理验收测试。
// 通过 DbCommandInterceptor 对 MomentaryLeases 表的读/增/改/删做定向故障注入，验证：
// 创建失败不按下、激活同步失败不显示正常、数据库恢复后自动对账、删除失败保留异常并重试、
// 重启识别未完成租约、数据库异常不阻止必要释放动作。
public sealed class MomentaryPersistenceTests
{
    private static readonly ControlActor Operator = new(1, "op");

    [Fact]
    public async Task LeaseCreationFailureBlocksPressCommandAndSendsNothing()
    {
        await using var fx = await FaultFixture.CreateAsync();
        fx.Interceptor.FailInserts = true;

        var press = await fx.Momentary.PressAsync(fx.Tag.Id, 1, 0, 5000, Operator, "test", Guid.NewGuid(), false, default);

        Assert.False(press.Result.Success);
        Assert.Equal(GatewayCommandOutcome.NotSent, press.Result.Outcome);
        Assert.False(press.PersistenceOk);
        Assert.Equal(MomentaryLeasePersistenceState.SyncFailed, press.PersistenceState);
        Assert.False(string.IsNullOrWhiteSpace(press.PersistenceError));
        Assert.Contains("点动租约创建失败", press.Result.Message);
        Assert.Contains("未发送按下命令", press.Result.Message);
        Assert.Empty(fx.Collector.Writes);
        Assert.Empty(fx.Momentary.ListOpen());
        Assert.Equal(0, await fx.CountLeaseRowsAsync());
        Assert.Empty(fx.Momentary.ListPersistenceIssues());

        // 数据库恢复后同一测点可正常创建租约并按下，不残留内存占位。
        fx.Interceptor.FailInserts = false;
        var leaseId = Guid.NewGuid();
        var ok = await fx.Momentary.PressAsync(fx.Tag.Id, 1, 0, 5000, Operator, "test", leaseId, false, default);
        Assert.True(ok.Result.Success, ok.Result.Message);
        Assert.True(ok.PersistenceOk);
        Assert.Equal(MomentaryLeasePersistenceState.Persisted, ok.PersistenceState);
        Assert.Equal([1d], fx.Collector.Writes.Select(x => x.Value));
        var released = await fx.Momentary.ReleaseAsync(leaseId, fx.Tag.Id, Operator, default);
        Assert.True(released.Success, released.Message);
        Assert.Equal(0, await fx.CountLeaseRowsAsync());
    }

    [Fact]
    public async Task ActivationSyncFailureIsNotReportedNormalAndReconcilesAfterDatabaseRecovers()
    {
        await using var fx = await FaultFixture.CreateAsync();
        fx.Momentary.SweepIntervalForTest = TimeSpan.FromMilliseconds(15);
        fx.Momentary.PersistenceRetryMsForTest = 80;
        fx.Momentary.ReconcileIntervalMsForTest = 80;
        fx.Momentary.PersistenceOpTimeoutForTest = TimeSpan.FromSeconds(1);
        await fx.Momentary.StartAsync(CancellationToken.None);
        try
        {
            fx.Interceptor.FailUpdates = true;
            var leaseId = Guid.NewGuid();
            var press = await fx.Momentary.PressAsync(fx.Tag.Id, 1, 0, 5000, Operator, "test", leaseId, false, default);

            // 设备执行成功与持久化失败分开表达：按下确实发出了，但不能显示为完全正常。
            Assert.True(press.Result.Success, press.Result.Message);
            Assert.Equal(GatewayCommandOutcome.Confirmed, press.Result.Outcome);
            Assert.False(press.PersistenceOk);
            Assert.Equal(MomentaryLeasePersistenceState.SyncFailed, press.PersistenceState);
            Assert.False(string.IsNullOrWhiteSpace(press.PersistenceError));
            Assert.Contains("设备已按下", press.Result.Message);
            Assert.Contains("同步失败", press.Result.Message);
            Assert.Contains("后台对账", press.Result.Message);
            Assert.Equal([1d], fx.Collector.Writes.Select(x => x.Value));

            var open = Assert.Single(fx.Momentary.ListOpen());
            Assert.Equal(MomentaryLeasePersistenceState.SyncFailed, open.PersistenceState);
            Assert.Equal(MomentaryLeaseState.Active, open.State);
            Assert.False(string.IsNullOrWhiteSpace(open.PersistenceError));

            // 运行库行仍停留在 Starting（激活更新失败），列表明确标记同步失败及原因。
            var persisted = Assert.Single(await fx.Momentary.ListPersistedAsync());
            Assert.Equal(MomentaryLeaseState.Starting, persisted.State);
            Assert.Equal(MomentaryLeasePersistenceState.SyncFailed, persisted.PersistenceState);
            Assert.False(string.IsNullOrWhiteSpace(persisted.PersistenceError));

            // 健康中心：未释放告警带同步失败说明，同时单独上报持久化异常告警。
            var warnings = fx.Momentary.HealthWarnings().ToList();
            Assert.Contains(warnings, w => w.Code == MomentaryControlService.WarningCode && w.Message.Contains("同步失败"));
            Assert.Contains(warnings, w => w.Code == MomentaryControlService.PersistenceWarningCode && w.Message.Contains("同步失败"));
            var issue = Assert.Single(fx.Momentary.ListPersistenceIssues());
            Assert.Equal(MomentaryLeasePersistenceState.SyncFailed, issue.State);
            Assert.Equal(leaseId, issue.LeaseId);
            Assert.True(issue.FirstFailedTs > 0);
            Assert.True(issue.Attempts >= 1);

            // 数据库恢复后后台对账自动把行修复为 Active + 实际到期时间，状态回到已持久化，持久化告警消失。
            fx.Interceptor.FailUpdates = false;
            await WaitForAsync(() => fx.Momentary.ListOpen().Count == 1
                && fx.Momentary.ListOpen()[0].PersistenceState == MomentaryLeasePersistenceState.Persisted, TimeSpan.FromSeconds(5), "等待后台对账完成");
            open = Assert.Single(fx.Momentary.ListOpen());
            Assert.Null(open.PersistenceError);
            persisted = Assert.Single(await fx.Momentary.ListPersistedAsync());
            Assert.Equal(MomentaryLeaseState.Active, persisted.State);
            Assert.Equal(open.ExpiresTs, persisted.ExpiresTs);
            Assert.Equal(MomentaryLeasePersistenceState.Persisted, persisted.PersistenceState);
            Assert.Null(persisted.PersistenceError);
            Assert.Empty(fx.Momentary.ListPersistenceIssues());
            warnings = fx.Momentary.HealthWarnings().ToList();
            Assert.DoesNotContain(warnings, w => w.Code == MomentaryControlService.PersistenceWarningCode);

            var released = await fx.Momentary.ReleaseAsync(leaseId, fx.Tag.Id, Operator, default);
            Assert.True(released.Success, released.Message);
            Assert.Equal(MomentaryLeasePersistenceState.Persisted, released.PersistenceState);
            Assert.Equal([1d, 0d], fx.Collector.Writes.Select(x => x.Value));
            Assert.Equal(0, await fx.CountLeaseRowsAsync());
            Assert.Empty(fx.Momentary.ListOpen());
            Assert.Empty(fx.Momentary.HealthWarnings());
        }
        finally { await fx.Momentary.StopAsync(CancellationToken.None); }
    }

    [Fact]
    public async Task ActivationPendingSyncStateIsObservableUntilPersisted()
    {
        await using var fx = await FaultFixture.CreateAsync();
        fx.Momentary.PersistenceOpTimeoutForTest = TimeSpan.FromSeconds(3);
        fx.Momentary.PersistenceRetryMsForTest = 5000;
        fx.Interceptor.UpdateDelayMs = 150;

        var pressTask = fx.Momentary.PressAsync(fx.Tag.Id, 1, 0, 5000, Operator, "test", Guid.NewGuid(), false, default);
        try
        {
            await WaitForAsync(() => fx.Momentary.ListOpen().Count == 1
                && fx.Momentary.ListOpen()[0].PersistenceState == MomentaryLeasePersistenceState.PendingSync, TimeSpan.FromSeconds(3), "等待观察到待同步状态");
            var pending = Assert.Single(fx.Momentary.ListOpen());
            Assert.Equal(MomentaryLeasePersistenceState.PendingSync, pending.PersistenceState);
            Assert.Contains(fx.Momentary.HealthWarnings(), w => w.Code == MomentaryControlService.PersistenceWarningCode && w.Message.Contains("待同步"));
            var issue = Assert.Single(fx.Momentary.ListPersistenceIssues());
            Assert.Equal(MomentaryLeasePersistenceState.PendingSync, issue.State);
        }
        finally { fx.Interceptor.UpdateDelayMs = 0; }

        var press = await pressTask;
        Assert.True(press.Result.Success, press.Result.Message);
        Assert.True(press.PersistenceOk);
        Assert.Equal(MomentaryLeasePersistenceState.Persisted, press.PersistenceState);
        Assert.All(fx.Momentary.ListOpen(), x => Assert.Equal(MomentaryLeasePersistenceState.Persisted, x.PersistenceState));
        Assert.Empty(fx.Momentary.ListPersistenceIssues());
        var released = await fx.Momentary.ReleaseAsync(press.LeaseId!.Value, fx.Tag.Id, Operator, default);
        Assert.True(released.Success, released.Message);
        Assert.Empty(fx.Momentary.HealthWarnings());
    }

    [Fact]
    public async Task ActivationSyncFailureStillLetsWatchdogReleaseAtExpiry()
    {
        await using var fx = await FaultFixture.CreateAsync();
        fx.Momentary.SweepIntervalForTest = TimeSpan.FromMilliseconds(15);
        fx.Momentary.PersistenceRetryMsForTest = 60;
        fx.Momentary.PersistenceOpTimeoutForTest = TimeSpan.FromSeconds(1);
        await fx.Momentary.StartAsync(CancellationToken.None);
        try
        {
            fx.Interceptor.FailUpdates = true;
            var leaseId = Guid.NewGuid();
            var pulse = await fx.Momentary.PulseAsync(fx.Tag.Id, 1, 0, 160, Operator, "test", leaseId, false, default);
            Assert.True(pulse.Result.Success, pulse.Result.Message);
            Assert.Equal(MomentaryLeasePersistenceState.SyncFailed, pulse.PersistenceState);

            // 数据库更新仍失败时，脉冲到期仍必须由看门狗写出释放，不能被持久化异常阻止。
            await fx.Collector.WaitForReleaseAsync(fx.Tag.Id, TimeSpan.FromSeconds(4));
            await WaitForAsync(() => fx.Momentary.ListOpen().Count == 0, TimeSpan.FromSeconds(3), "等待脉冲释放从内存结束");
            Assert.Equal([1d, 0d], fx.Collector.Writes.Select(x => x.Value));
            await WaitForAsync(async () => await fx.CountLeaseRowsAsync() == 0, TimeSpan.FromSeconds(3), "等待租约行清理");
            await WaitForAsync(() => fx.Momentary.ListPersistenceIssues().Count == 0, TimeSpan.FromSeconds(3), "等待对账问题清零");
            Assert.Empty(fx.Momentary.HealthWarnings());
        }
        finally { await fx.Momentary.StopAsync(CancellationToken.None); }
    }

    [Fact]
    public async Task DeleteFailureKeepsIssueAndRetriesCleanupAfterDatabaseRecovers()
    {
        await using var fx = await FaultFixture.CreateAsync();
        fx.Momentary.SweepIntervalForTest = TimeSpan.FromMilliseconds(15);
        fx.Momentary.PersistenceRetryMsForTest = 80;
        fx.Momentary.ReconcileIntervalMsForTest = 80;
        fx.Momentary.PersistenceOpTimeoutForTest = TimeSpan.FromSeconds(1);
        await fx.Momentary.StartAsync(CancellationToken.None);
        try
        {
            var leaseId = Guid.NewGuid();
            var press = await fx.Momentary.PressAsync(fx.Tag.Id, 1, 0, 5000, Operator, "test", leaseId, false, default);
            Assert.True(press.PersistenceOk);

            fx.Interceptor.FailDeletes = true;
            var released = await fx.Momentary.ReleaseAsync(leaseId, fx.Tag.Id, Operator, default);
            // 设备释放成功，不因删除运行库记录失败而变成释放失败；持久化结果单独标记为待清理。
            Assert.True(released.Success, released.Message);
            Assert.Equal(ReleaseStatus.Released, released.Status);
            Assert.Equal(MomentaryLeasePersistenceState.ReleasedRowCleanupPending, released.PersistenceState);
            Assert.False(string.IsNullOrWhiteSpace(released.PersistenceError));
            Assert.Contains("租约记录删除失败", released.Message);
            Assert.Equal([1d, 0d], fx.Collector.Writes.Select(x => x.Value));
            Assert.Empty(fx.Momentary.ListOpen());

            var persisted = Assert.Single(await fx.Momentary.ListPersistedAsync());
            Assert.Equal(MomentaryLeasePersistenceState.ReleasedRowCleanupPending, persisted.PersistenceState);
            Assert.False(string.IsNullOrWhiteSpace(persisted.PersistenceError));
            var issue = Assert.Single(fx.Momentary.ListPersistenceIssues());
            Assert.Equal(MomentaryLeasePersistenceState.ReleasedRowCleanupPending, issue.State);
            Assert.Equal(leaseId, issue.LeaseId);
            Assert.False(string.IsNullOrWhiteSpace(issue.Error));
            Assert.True(issue.FirstFailedTs > 0);
            var warning = Assert.Single(fx.Momentary.HealthWarnings(), w => w.Code == MomentaryControlService.CleanupWarningCode);
            Assert.Contains($"#{fx.Tag.Id}", warning.Message);
            Assert.Contains(issue.Error!, warning.Message);

            // 残留行未清理前阻止同测点新按下（旧行占用），且不发送任何按下命令。
            var blocked = await fx.Momentary.PressAsync(fx.Tag.Id, 1, 0, 5000, Operator, "test", Guid.NewGuid(), false, default);
            Assert.False(blocked.Result.Success);
            Assert.Contains("旧点动租约", blocked.Result.Message);
            Assert.Equal(1, fx.Collector.Writes.Count(x => x.Value != 0));

            // 删除持续失败期间后台反复重试，异常信息保留、次数递增、首次失败时间不变。
            await WaitForAsync(() =>
            {
                var current = fx.Momentary.ListPersistenceIssues().SingleOrDefault();
                return current is { Attempts: >= 2 } && !string.IsNullOrWhiteSpace(current.Error) && current.FirstFailedTs == issue.FirstFailedTs;
            }, TimeSpan.FromSeconds(4), "等待后台清理重试");

            // 数据库恢复后自动清理残留行，异常信息与告警随之清除，同测点恢复可按下。
            fx.Interceptor.FailDeletes = false;
            await WaitForAsync(() => fx.Momentary.ListPersistenceIssues().Count == 0, TimeSpan.FromSeconds(5), "等待残留记录清理完成");
            Assert.Equal(0, await fx.CountLeaseRowsAsync());
            Assert.Empty(fx.Momentary.HealthWarnings());

            var retryId = Guid.NewGuid();
            var again = await fx.Momentary.PressAsync(fx.Tag.Id, 1, 0, 5000, Operator, "test", retryId, false, default);
            Assert.True(again.Result.Success, again.Result.Message);
            Assert.True(again.PersistenceOk);
            var finalRelease = await fx.Momentary.ReleaseAsync(retryId, fx.Tag.Id, Operator, default);
            Assert.True(finalRelease.Success, finalRelease.Message);
            Assert.Equal(0, await fx.CountLeaseRowsAsync());
        }
        finally { await fx.Momentary.StopAsync(CancellationToken.None); }
    }

    [Fact]
    public async Task DatabaseOutageDoesNotBlockManualOrWatchdogRelease()
    {
        await using var fx = await FaultFixture.CreateAsync();
        fx.Momentary.SweepIntervalForTest = TimeSpan.FromMilliseconds(15);
        fx.Momentary.PersistenceRetryMsForTest = 80;
        fx.Momentary.PersistenceOpTimeoutForTest = TimeSpan.FromSeconds(1);
        await fx.Momentary.StartAsync(CancellationToken.None);
        try
        {
            var leaseId = Guid.NewGuid();
            var press = await fx.Momentary.PressAsync(fx.Tag.Id, 1, 0, 5000, Operator, "test", leaseId, false, default);
            Assert.True(press.PersistenceOk);

            // 运行库全部异常时手动释放：设备释放照常完成，响应不被数据库拖住，残留清理问题被保留。
            fx.Interceptor.SetAllFailed(true);
            var stopwatch = Stopwatch.StartNew();
            var released = await fx.Momentary.ReleaseAsync(leaseId, fx.Tag.Id, Operator, default);
            stopwatch.Stop();
            Assert.True(released.Success, released.Message);
            Assert.Equal(ReleaseStatus.Released, released.Status);
            Assert.Equal(MomentaryLeasePersistenceState.ReleasedRowCleanupPending, released.PersistenceState);
            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(2), $"释放被数据库异常拖慢 {stopwatch.ElapsedMilliseconds}ms");
            Assert.Equal([1d, 0d], fx.Collector.Writes.Where(x => x.TagId == fx.Tag.Id).Select(x => x.Value));
            Assert.Empty(fx.Momentary.ListOpen());
            var issue = Assert.Single(fx.Momentary.ListPersistenceIssues());
            Assert.Equal(MomentaryLeasePersistenceState.ReleasedRowCleanupPending, issue.State);
            Assert.Contains(fx.Momentary.HealthWarnings(), w => w.Code == MomentaryControlService.CleanupWarningCode);

            // 数据库仍不可用时，新按下在创建租约阶段被阻止，绝不发送按下命令。
            var blocked = await fx.Momentary.PressAsync(fx.Tag.Id, 1, 0, 5000, Operator, "test", Guid.NewGuid(), false, default);
            Assert.False(blocked.Result.Success);
            Assert.Equal(GatewayCommandOutcome.NotSent, blocked.Result.Outcome);
            Assert.Contains("点动租约创建失败", blocked.Result.Message);
            Assert.Equal(1, fx.Collector.Writes.Count(x => x.TagId == fx.Tag.Id && x.Value != 0));

            // 数据库恢复后残留行自动清理。
            fx.Interceptor.SetAllFailed(false);
            await WaitForAsync(() => fx.Momentary.ListPersistenceIssues().Count == 0, TimeSpan.FromSeconds(5), "等待数据库恢复后清理残留行");
            Assert.Equal(0, await fx.CountLeaseRowsAsync());

            // 看门狗释放：脉冲到期时数据库再次不可用，释放写入仍按期完成。
            var pulseId = Guid.NewGuid();
            var pulse = await fx.Momentary.PulseAsync(fx.Tag.Id, 1, 0, 150, Operator, "test", pulseId, false, default);
            Assert.True(pulse.Result.Success, pulse.Result.Message);
            fx.Interceptor.SetAllFailed(true);
            await fx.Collector.WaitForReleaseAsync(fx.Tag.Id, TimeSpan.FromSeconds(4), completedCount: 2);
            await WaitForAsync(() => fx.Momentary.ListOpen().Count == 0, TimeSpan.FromSeconds(3), "等待脉冲租约从内存结束");
            Assert.Equal([1d, 0d, 1d, 0d], fx.Collector.Writes.Where(x => x.TagId == fx.Tag.Id).Select(x => x.Value));
            await WaitForAsync(() =>
            {
                var current = fx.Momentary.ListPersistenceIssues().SingleOrDefault();
                return current is not null && current.LeaseId == pulseId && current.State == MomentaryLeasePersistenceState.ReleasedRowCleanupPending;
            }, TimeSpan.FromSeconds(3), "等待脉冲释放的残留清理问题被保留");
        }
        finally
        {
            fx.Interceptor.SetAllFailed(false);
            await fx.Momentary.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task RestartRecognizesIncompleteStartingLeaseAndReleasesIt()
    {
        await using var fx = await FaultFixture.CreateAsync();
        // 模拟上次进程：激活更新失败后进程退出，运行库留下 State=Starting 的未完成租约行。
        var leaseId = Guid.NewGuid();
        await using (var db = await fx.Runtime.CreateDbContextAsync())
        {
            var now = ScadaTime.NowMs();
            var row = new MomentaryLease
            {
                Id = leaseId, TagId = fx.Tag.Id, ReleaseValue = 0, UserId = Operator.UserId, UserName = Operator.UserName,
                Source = "test", Kind = MomentaryLeaseKind.Press, State = MomentaryLeaseState.Starting,
                CreatedTs = now - 30_000, StartDeadlineTs = now - 20_000, ExpiresTs = 0
            };
            MomentaryReleaseTarget.FromTag(fx.Tag)!.CopyTo(row);
            db.MomentaryLeases.Add(row);
            await db.SaveChangesAsync();
        }

        // 新进程启动：恢复释放先阻塞在设备写入上，期间可观察它被识别为“未完成租约 + 释放待确认”。
        fx.Collector.HoldReleases = true;
        var restarted = new MomentaryControlService(fx.Commands, fx.Runtime, NullLogger<MomentaryControlService>.Instance);
        restarted.SweepIntervalForTest = TimeSpan.FromMilliseconds(15);
        await restarted.StartAsync(CancellationToken.None);
        try
        {
            await WaitForAsync(() => restarted.ListOpen().Count == 1, TimeSpan.FromSeconds(4), "等待重启恢复接手未完成租约");
            var open = Assert.Single(restarted.ListOpen());
            Assert.Equal(leaseId, open.Id);
            Assert.Equal(MomentaryLeaseState.Starting, open.State);
            Assert.Equal(MomentaryLeasePersistenceState.ReleasePending, open.PersistenceState);
            Assert.Contains(restarted.HealthWarnings(), w => w.Code == MomentaryControlService.WarningCode && w.Message.Contains($"#{fx.Tag.Id}"));

            var persisted = Assert.Single(await restarted.ListPersistedAsync());
            Assert.Equal(MomentaryLeasePersistenceState.ReleasePending, persisted.PersistenceState);

            fx.Collector.HoldReleases = false;
            await fx.Collector.WaitForReleaseAsync(fx.Tag.Id, TimeSpan.FromSeconds(4));
            await WaitForAsync(() => restarted.ListOpen().Count == 0, TimeSpan.FromSeconds(3), "等待恢复释放完成");
            await WaitForAsync(async () => await fx.CountLeaseRowsAsync() == 0, TimeSpan.FromSeconds(3), "等待租约行删除");
            Assert.Single(fx.Collector.Writes, x => x.TagId == fx.Tag.Id && x.Value == 0);
            Assert.Empty(restarted.HealthWarnings());
            Assert.Empty(restarted.ListPersistenceIssues());
        }
        finally
        {
            fx.Collector.HoldReleases = false;
            await restarted.StopAsync(CancellationToken.None);
            restarted.Dispose();
        }
    }

    [Fact]
    public async Task StartupRecoveryRetriesAfterDatabaseBecomesReadable()
    {
        await using var fx = await FaultFixture.CreateAsync();
        var leaseId = Guid.NewGuid();
        await using (var db = await fx.Runtime.CreateDbContextAsync())
        {
            var now = ScadaTime.NowMs();
            var row = new MomentaryLease
            {
                Id = leaseId, TagId = fx.Tag.Id, ReleaseValue = 0, UserId = Operator.UserId, UserName = Operator.UserName,
                Source = "test", Kind = MomentaryLeaseKind.Press, State = MomentaryLeaseState.Starting,
                CreatedTs = now - 30_000, StartDeadlineTs = now - 20_000, ExpiresTs = now - 10_000
            };
            MomentaryReleaseTarget.FromTag(fx.Tag)!.CopyTo(row);
            db.MomentaryLeases.Add(row);
            await db.SaveChangesAsync();
        }

        fx.Interceptor.FailReaders = true;
        fx.Momentary.RecoveryRetryMsForTest = 80;
        fx.Momentary.SweepIntervalForTest = TimeSpan.FromMilliseconds(15);
        await fx.Momentary.StartAsync(CancellationToken.None);
        try
        {
            await Task.Delay(120);
            Assert.Empty(fx.Collector.Writes);
            Assert.Empty(fx.Momentary.ListOpen());

            fx.Interceptor.FailReaders = false;
            await fx.Collector.WaitForReleaseAsync(fx.Tag.Id, TimeSpan.FromSeconds(4));
            await WaitForAsync(async () => await fx.CountLeaseRowsAsync() == 0, TimeSpan.FromSeconds(3), "等待启动恢复重试完成");
            Assert.Single(fx.Collector.Writes, x => x.TagId == fx.Tag.Id && x.Value == 0);
            Assert.Empty(fx.Momentary.HealthWarnings());
            Assert.Empty(fx.Momentary.ListPersistenceIssues());
        }
        finally { await fx.Momentary.StopAsync(CancellationToken.None); }
    }

    private static async Task WaitForAsync(Func<bool> condition, TimeSpan timeout, string what)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return;
            await Task.Delay(10);
        }
        throw new TimeoutException(what);
    }

    private static async Task WaitForAsync(Func<Task<bool>> condition, TimeSpan timeout, string what)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (await condition()) return;
            await Task.Delay(10);
        }
        throw new TimeoutException(what);
    }

    private sealed record TestWrite(int TagId, double Value, long Ts);

    private sealed class RecordingCollector : ICollectorControl
    {
        private readonly object _gate = new();
        private readonly List<TestWrite> _writes = [];
        private TaskCompletionSource _releaseSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private TaskCompletionSource _releaseGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _holdReleases;

        public bool HoldReleases
        {
            get { lock (_gate) return _holdReleases; }
            set
            {
                TaskCompletionSource? release = null;
                lock (_gate)
                {
                    _holdReleases = value;
                    if (!value)
                    {
                        release = _releaseGate;
                        _releaseGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    }
                }
                release?.TrySetResult();
            }
        }

        public IReadOnlyList<TestWrite> Writes
        {
            get { lock (_gate) return _writes.ToArray(); }
        }

        public Task WaitForReleaseAsync(int tagId, TimeSpan timeout, int completedCount = 1)
        {
            var deadline = DateTime.UtcNow + timeout;
            lock (_gate)
            {
                if (_writes.Count(x => x.TagId == tagId && x.Value == 0) >= completedCount) return Task.CompletedTask;
            }
            return WaitLoopAsync();
            async Task WaitLoopAsync()
            {
                while (true)
                {
                    Task signal;
                    lock (_gate)
                    {
                        if (_writes.Count(x => x.TagId == tagId && x.Value == 0) >= completedCount) return;
                        signal = _releaseSignal.Task;
                    }
                    var remaining = deadline - DateTime.UtcNow;
                    if (remaining <= TimeSpan.Zero) throw new TimeoutException($"等待测点 {tagId} 第 {completedCount} 次释放写入超时");
                    await signal.WaitAsync(remaining);
                }
            }
        }

        public IReadOnlyList<CollectorDeviceStatus> GetStatuses() => [];
        public void RequestReload() { }
        public Task<IReadOnlyList<TagValue>> ReadAsync(int deviceId, IReadOnlyList<int> tagIds, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<TagValue>>([]);

        public Task<CommandExecutionResult> WriteAsync(int deviceId, Tag tag, double value, CancellationToken cancellationToken = default) =>
            ExecuteAsync(tag, value, cancellationToken);

        public Task<CommandExecutionResult> WriteIdentifiedAsync(int deviceId, Tag tag, double value, CollectorCommandContext context, CancellationToken cancellationToken = default) =>
            ExecuteAsync(tag, value, cancellationToken);

        private async Task<CommandExecutionResult> ExecuteAsync(Tag tag, double value, CancellationToken cancellationToken)
        {
            Task? gate = null;
            var record = new TestWrite(tag.Id, value, ScadaTime.NowMs());
            lock (_gate)
            {
                _writes.Add(record);
                if (value == 0 && _holdReleases) gate = _releaseGate.Task;
            }
            try
            {
                if (gate is not null) await gate.WaitAsync(cancellationToken);
                return new CommandExecutionResult(true, "ok", value, GatewayCommandOutcome.Confirmed);
            }
            catch (OperationCanceledException)
            {
                return new CommandExecutionResult(false, "通信超时，结果未知", Outcome: GatewayCommandOutcome.Unknown);
            }
            finally
            {
                TaskCompletionSource signal;
                lock (_gate)
                {
                    signal = _releaseSignal;
                    _releaseSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                }
                signal.TrySetResult();
            }
        }
    }

    // 只针对 MomentaryLeases 表的定向故障注入：按 SQL 语句类型拦截，不干扰审计与配置表。
    private sealed class LeaseFaultInterceptor : DbCommandInterceptor
    {
        public volatile bool FailReaders;
        public volatile bool FailInserts;
        public volatile bool FailUpdates;
        public volatile bool FailDeletes;
        public volatile int UpdateDelayMs;

        public void SetAllFailed(bool value)
        {
            FailReaders = value;
            FailInserts = value;
            FailUpdates = value;
            FailDeletes = value;
        }

        private static SqliteException Locked() => new("SQLite Error 5: 'database is locked'.", 5);

        private async ValueTask<bool> ShouldFailAsync(DbCommand command, string kind, CancellationToken ct)
        {
            var sql = command.CommandText;
            if (!sql.Contains("MomentaryLeases", StringComparison.OrdinalIgnoreCase)) return false;
            if (kind == "UPDATE" && UpdateDelayMs > 0) await Task.Delay(UpdateDelayMs, ct);
            return kind switch
            {
                "SELECT" => FailReaders,
                "INSERT" => FailInserts,
                "UPDATE" => FailUpdates,
                "DELETE" => FailDeletes,
                _ => false
            };
        }

        private static string KindOf(DbCommand command)
        {
            var sql = command.CommandText.TrimStart();
            if (sql.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase)) return "SELECT";
            if (sql.StartsWith("INSERT", StringComparison.OrdinalIgnoreCase)) return "INSERT";
            if (sql.StartsWith("UPDATE", StringComparison.OrdinalIgnoreCase)) return "UPDATE";
            if (sql.StartsWith("DELETE", StringComparison.OrdinalIgnoreCase)) return "DELETE";
            return "";
        }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (await ShouldFailAsync(command, KindOf(command), cancellationToken)) throw Locked();
            return result;
        }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (await ShouldFailAsync(command, KindOf(command), cancellationToken)) throw Locked();
            return result;
        }

        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            if (ShouldFailAsync(command, KindOf(command), CancellationToken.None).GetAwaiter().GetResult()) throw Locked();
            return result;
        }

        public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
        {
            if (ShouldFailAsync(command, KindOf(command), CancellationToken.None).GetAwaiter().GetResult()) throw Locked();
            return result;
        }
    }

    private sealed class FaultRuntimeFactory(DbContextOptions<RuntimeDbContext> options) : IDbContextFactory<RuntimeDbContext>
    {
        public RuntimeDbContext CreateDbContext() => new(options);
        public Task<RuntimeDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
    }

    private sealed class ConfigFactory(string dbPath) : IDbContextFactory<ConfigDbContext>
    {
        private readonly DbContextOptions<ConfigDbContext> _options = new DbContextOptionsBuilder<ConfigDbContext>()
            .UseSqlite($"Data Source={dbPath};Pooling=False;Default Timeout=30").Options;

        public ConfigDbContext CreateDbContext() => new(_options);
        public Task<ConfigDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
    }

    private sealed class FaultFixture : IAsyncDisposable
    {
        public required string Root { get; init; }
        public required LeaseFaultInterceptor Interceptor { get; init; }
        public required IDbContextFactory<RuntimeDbContext> Runtime { get; init; }
        public required RecordingCollector Collector { get; init; }
        public required Tag Tag { get; init; }
        public required ControlCommandService Commands { get; init; }
        public required MomentaryControlService Momentary { get; init; }

        public static async Task<FaultFixture> CreateAsync()
        {
            var root = Path.Combine(Path.GetTempPath(), "scada-momentary-persist-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var configFactory = new ConfigFactory(Path.Combine(root, "config.db"));
            var device = new Device { Name = "PLC", Enabled = true, AreaId = Area.DefaultId };
            var tag = new Tag { Name = "jog", DeviceId = 0, DataType = TagDataType.UInt16, Writable = true, Address = 100, Scale = 1 };
            await using (var db = configFactory.CreateDbContext())
            {
                await db.Database.MigrateAsync();
                db.Users.Add(new User { Id = 1, UserName = "op", Role = UserRole.Operator, Enabled = true });
                await db.SaveChangesAsync();
                db.Devices.Add(device);
                await db.SaveChangesAsync();
                tag.DeviceId = device.Id;
                db.Tags.Add(tag);
                await db.SaveChangesAsync();
                db.ControlPoints.Add(new ControlPoint { TagId = tag.Id, RequireConfirm = false });
                await db.SaveChangesAsync();
            }

            var runtimePath = Path.Combine(root, "runtime.db");
            var interceptor = new LeaseFaultInterceptor();
            var runtimeOptions = new DbContextOptionsBuilder<RuntimeDbContext>()
                .UseSqlite($"Data Source={runtimePath};Pooling=False;Default Timeout=30")
                .AddInterceptors(interceptor).Options;
            using (var migrate = new RuntimeDbContext(runtimeOptions)) await migrate.Database.MigrateAsync();
            await using (var wal = new SqliteConnection($"Data Source={runtimePath};Pooling=False"))
            {
                await wal.OpenAsync();
                await using var cmd = wal.CreateCommand();
                cmd.CommandText = "PRAGMA journal_mode=WAL;";
                await cmd.ExecuteScalarAsync();
            }
            var runtime = new FaultRuntimeFactory(runtimeOptions);

            var snapshot = new ConfigSnapshot(configFactory);
            await snapshot.ReloadAsync();
            var cache = new RealtimeCache();
            var collector = new RecordingCollector();
            var commands = new ControlCommandService(
                snapshot, collector, cache, configFactory, runtime, NullLogger<ControlCommandService>.Instance,
                Options.Create(new ScadaSettings { ControlRequireConfirmByDefault = false }), role: new StandaloneNodeRole());
            var momentary = new MomentaryControlService(commands, runtime, NullLogger<MomentaryControlService>.Instance);
            return new FaultFixture
            {
                Root = root, Interceptor = interceptor, Runtime = runtime, Collector = collector, Tag = tag, Commands = commands, Momentary = momentary
            };
        }

        public async Task<int> CountLeaseRowsAsync()
        {
            await using var db = await Runtime.CreateDbContextAsync();
            return await db.MomentaryLeases.CountAsync();
        }

        public async ValueTask DisposeAsync()
        {
            Interceptor.SetAllFailed(false);
            Momentary.Dispose();
            SqliteConnection.ClearAllPools();
            try { if (Directory.Exists(Root)) Directory.Delete(Root, true); } catch { /* 句柄释放失败不影响断言 */ }
        }
    }
}
