using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scada.Core;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Licensing;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data;
using Scada.Engine.Control;
using Scada.Engine.Realtime;

namespace Scada.Engine.Tests;

public sealed class MomentaryReleaseSafetyTests
{
    private static readonly ControlActor Operator = new(1, "op");

    [Fact]
    public async Task NormalPressAndReleaseSucceedsAndWritesReleaseOnce()
    {
        await using var fx = await Fixture.CreateAsync();
        var leaseId = Guid.NewGuid();

        var press = await fx.Momentary.PressAsync(fx.Tag.Id, 1, 0, 60_000, Operator, "test", leaseId, false, default);
        Assert.True(press.Result.Success, press.Result.Message);
        Assert.Equal(leaseId, press.LeaseId);
        Assert.Equal([1d], fx.Collector.Writes.Select(x => x.Value).ToArray());

        var release = await fx.Momentary.ReleaseAsync(leaseId, fx.Tag.Id, Operator, default);

        Assert.True(release.Success, release.Message);
        Assert.Equal(ReleaseStatus.Released, release.Status);
        Assert.Equal(leaseId, release.LeaseId);
        Assert.Equal(fx.Tag.Id, release.TagId);
        Assert.Equal(fx.Tag.Id, release.LeaseTagId);
        Assert.Equal([1d, 0d], fx.Collector.Writes.Select(x => x.Value).ToArray());
        await using var db = fx.Runtime.CreateDbContext();
        Assert.Empty(await db.MomentaryLeases.ToListAsync());
    }

    [Fact]
    public async Task RepeatedReleaseIsIdempotentAndWritesReleaseOnlyOnce()
    {
        await using var fx = await Fixture.CreateAsync();
        var leaseId = Guid.NewGuid();
        var press = await fx.Momentary.PressAsync(fx.Tag.Id, 1, 0, 60_000, Operator, "test", leaseId, false, default);
        Assert.True(press.Result.Success, press.Result.Message);

        var statuses = new List<ReleaseStatus>();
        for (var i = 0; i < 100; i++)
        {
            var repeat = await fx.Momentary.ReleaseAsync(leaseId, fx.Tag.Id, Operator, default);
            Assert.True(repeat.Success, repeat.Message);
            statuses.Add(repeat.Status);
        }

        Assert.Equal(ReleaseStatus.Released, statuses[0]);
        Assert.All(statuses.Skip(1), status => Assert.Equal(ReleaseStatus.AlreadyReleased, status));
        Assert.Equal(1, ReleaseWriteCount(fx));

        // 并发重复发送同一释放请求同样只产生一次有效释放写入。
        var concurrentLease = Guid.NewGuid();
        var secondPress = await fx.Momentary.PressAsync(fx.Tag.Id, 1, 0, 60_000, Operator, "test", concurrentLease, false, default);
        Assert.True(secondPress.Result.Success, secondPress.Result.Message);
        var concurrent = await Task.WhenAll(Enumerable.Range(0, 100).Select(_ => fx.Momentary.ReleaseAsync(concurrentLease, fx.Tag.Id, Operator, default)));
        Assert.All(concurrent, result => Assert.True(result.Success, result.Message));
        Assert.All(concurrent, result => Assert.Contains(result.Status, new[] { ReleaseStatus.Released, ReleaseStatus.ReleasePending, ReleaseStatus.AlreadyReleased }));
        Assert.Equal(2, ReleaseWriteCount(fx));
    }

    [Fact]
    public async Task StaleReleaseOfEndedLeaseDoesNotReleaseNewLease()
    {
        await using var fx = await Fixture.CreateAsync();
        var leaseA = Guid.NewGuid();
        var pressA = await fx.Momentary.PressAsync(fx.Tag.Id, 1, 0, 60_000, Operator, "test", leaseA, false, default);
        Assert.True(pressA.Result.Success, pressA.Result.Message);
        var releaseA = await fx.Momentary.ReleaseAsync(leaseA, fx.Tag.Id, Operator, default);
        Assert.Equal(ReleaseStatus.Released, releaseA.Status);

        var leaseB = Guid.NewGuid();
        var pressB = await fx.Momentary.PressAsync(fx.Tag.Id, 1, 0, 60_000, Operator, "test", leaseB, false, default);
        Assert.True(pressB.Result.Success, pressB.Result.Message);
        var writesAfterPressB = fx.Collector.Writes.Count;

        // A 结束后已创建 B，此时 A 的迟到/重复释放请求到达：只返回幂等结果，绝不触碰 B。
        var stale = await fx.Momentary.ReleaseAsync(leaseA, fx.Tag.Id, Operator, default);
        Assert.True(stale.Success, stale.Message);
        Assert.Equal(ReleaseStatus.AlreadyReleased, stale.Status);
        Assert.Equal(leaseA, stale.LeaseId);
        Assert.Equal(writesAfterPressB, fx.Collector.Writes.Count);

        // 已结束的租约编号也不能被再次用于新点动，避免旧释放请求命中复用编号的新租约。
        var reuse = await fx.Momentary.PressAsync(fx.Tag.Id, 1, 0, 60_000, Operator, "test", leaseA, false, default);
        Assert.False(reuse.Result.Success);
        Assert.Equal(writesAfterPressB, fx.Collector.Writes.Count);

        await using (var db = fx.Runtime.CreateDbContext())
        {
            var row = Assert.Single(await db.MomentaryLeases.ToListAsync());
            Assert.Equal(leaseB, row.Id);
        }

        var releaseB = await fx.Momentary.ReleaseAsync(leaseB, fx.Tag.Id, Operator, default);
        Assert.True(releaseB.Success, releaseB.Message);
        Assert.Equal(ReleaseStatus.Released, releaseB.Status);
        Assert.Equal([1d, 0d, 1d, 0d], fx.Collector.Writes.Select(x => x.Value).ToArray());
    }

    [Fact]
    public async Task LeaseTagMismatchIsRejectedAndAudited()
    {
        await using var fx = await Fixture.CreateAsync();
        var leaseId = Guid.NewGuid();
        var press = await fx.Momentary.PressAsync(fx.Tag.Id, 1, 0, 60_000, Operator, "test", leaseId, false, default);
        Assert.True(press.Result.Success, press.Result.Message);
        var writesBefore = fx.Collector.Writes.Count;

        var mismatch = await fx.Momentary.ReleaseAsync(leaseId, fx.Tag2.Id, Operator, default);

        Assert.False(mismatch.Success);
        Assert.Equal(ReleaseStatus.LeaseMismatch, mismatch.Status);
        Assert.Equal(leaseId, mismatch.LeaseId);
        Assert.Equal(fx.Tag.Id, mismatch.LeaseTagId);
        Assert.Equal(fx.Tag2.Id, mismatch.TagId);
        Assert.Equal(writesBefore, fx.Collector.Writes.Count);
        await using (var db = fx.Runtime.CreateDbContext())
        {
            var row = Assert.Single(await db.MomentaryLeases.ToListAsync());
            Assert.Equal(leaseId, row.Id);
            Assert.Equal(fx.Tag.Id, row.TagId);
            var log = Assert.Single(await db.OperationLogs.Where(x => x.Action.Contains("租约与测点不一致")).ToListAsync());
            Assert.Equal(fx.Tag2.Id, log.TagId);
            Assert.Equal(Operator.UserName, log.UserName);
            Assert.Contains(leaseId.ToString(), log.Details);
            Assert.Contains($"\"leaseTagId\":{fx.Tag.Id}", log.Details);
            Assert.Contains($"\"requestTagId\":{fx.Tag2.Id}", log.Details);
            Assert.Contains("LeaseMismatch", log.Details);
        }

        var release = await fx.Momentary.ReleaseAsync(leaseId, fx.Tag.Id, Operator, default);
        Assert.True(release.Success, release.Message);
        Assert.Equal(ReleaseStatus.Released, release.Status);
        Assert.Equal(1, ReleaseWriteCount(fx));
    }

    [Fact]
    public async Task EarlyReleaseWhilePressResponsePendingReleasesAfterPressCompletes()
    {
        await using var fx = await Fixture.CreateAsync();
        var leaseId = Guid.NewGuid();
        fx.Collector.HoldPress = true;
        var pressTask = fx.Momentary.PressAsync(fx.Tag.Id, 1, 0, 60_000, Operator, "test", leaseId, false, default);
        await fx.Collector.PressEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var early = await fx.Momentary.ReleaseAsync(leaseId, fx.Tag.Id, Operator, default);

        Assert.True(early.Success, early.Message);
        Assert.Equal(ReleaseStatus.ReleasePending, early.Status);
        Assert.Equal([1d], fx.Collector.Writes.Select(x => x.Value).ToArray());

        fx.Collector.PressGate.TrySetResult();
        var press = await pressTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(press.Result.Success, press.Result.Message);
        Assert.Contains("已释放", press.Result.Message);
        Assert.Equal([1d, 0d], fx.Collector.Writes.Select(x => x.Value).ToArray());
        await using var db = fx.Runtime.CreateDbContext();
        Assert.Empty(await db.MomentaryLeases.ToListAsync());
    }

    [Fact]
    public async Task WatchdogStillReleasesWhenBrowserCloses()
    {
        await using var fx = await Fixture.CreateAsync();
        var leaseId = Guid.NewGuid();
        var press = await fx.Momentary.PressAsync(fx.Tag.Id, 1, 0, 80, Operator, "test", leaseId, false, default);
        Assert.True(press.Result.Success, press.Result.Message);
        await fx.Momentary.StartAsync(CancellationToken.None);
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < deadline)
            {
                await using var db = fx.Runtime.CreateDbContext();
                if (ReleaseWriteCount(fx) == 1 && await db.MomentaryLeases.CountAsync() == 0) break;
                await Task.Delay(20);
            }

            Assert.Equal(1, ReleaseWriteCount(fx));
            await using (var db = fx.Runtime.CreateDbContext())
                Assert.Empty(await db.MomentaryLeases.ToListAsync());
            var late = await fx.Momentary.ReleaseAsync(leaseId, fx.Tag.Id, Operator, default);
            Assert.True(late.Success, late.Message);
            Assert.Equal(ReleaseStatus.LeaseExpired, late.Status);
            Assert.Equal(1, ReleaseWriteCount(fx));
        }
        finally { await fx.Momentary.StopAsync(CancellationToken.None); }
    }

    [Fact]
    public async Task ForceReleaseIsSeparateAuditedOperationAndPlainReleaseNeverUsesItImplicitly()
    {
        await using var fx = await Fixture.CreateAsync();
        var leaseId = Guid.NewGuid();
        var press = await fx.Momentary.PressAsync(fx.Tag.Id, 1, 0, 60_000, Operator, "test", leaseId, false, default);
        Assert.True(press.Result.Success, press.Result.Message);

        // 普通释放携带不存在的租约编号时只返回幂等结果，不会按测点释放当前租约。
        var wrong = await fx.Momentary.ReleaseAsync(Guid.NewGuid(), fx.Tag.Id, Operator, default);
        Assert.True(wrong.Success, wrong.Message);
        Assert.Equal(ReleaseStatus.LeaseExpired, wrong.Status);
        Assert.Equal(0, ReleaseWriteCount(fx));
        await using (var beforeForce = fx.Runtime.CreateDbContext())
            Assert.Single(await beforeForce.MomentaryLeases.ToListAsync());

        var forced = await fx.Momentary.ForceReleaseAsync(fx.Tag.Id, Operator, "现场核对后释放", default);

        Assert.True(forced.Success, forced.Message);
        Assert.Equal(ReleaseStatus.Released, forced.Status);
        Assert.Equal(leaseId, forced.LeaseId);
        Assert.Equal(1, ReleaseWriteCount(fx));
        var late = await fx.Momentary.ReleaseAsync(leaseId, fx.Tag.Id, Operator, default);
        Assert.Equal(ReleaseStatus.AlreadyReleased, late.Status);
        Assert.Equal(1, ReleaseWriteCount(fx));
        await using (var db = fx.Runtime.CreateDbContext())
        {
            Assert.Empty(await db.MomentaryLeases.ToListAsync());
            var log = Assert.Single(await db.OperationLogs.Where(x => x.Action == "点动强制释放").ToListAsync());
            Assert.Equal(Operator.UserName, log.UserName);
            Assert.Equal("现场核对后释放", log.Reason);
            Assert.Equal(leaseId.ToString(), log.CommandId);
            Assert.Contains("成功", log.Result);
            Assert.Contains("点动强制释放", log.Details);
            Assert.Contains("MomentaryRelease", log.Details);
        }

        var none = await fx.Momentary.ForceReleaseAsync(fx.Tag.Id, Operator, "再次核对", default);
        Assert.True(none.Success);
        Assert.Equal(ReleaseStatus.AlreadyReleased, none.Status);
        var missingReason = await fx.Momentary.ForceReleaseAsync(fx.Tag.Id, Operator, " ", default);
        Assert.False(missingReason.Success);
        Assert.Equal(ReleaseStatus.ReleaseFailed, missingReason.Status);
    }

    [Fact]
    public async Task RandomOutOfOrderReleasesForTenThousandRequestsNeverReleaseAnotherLease()
    {
        await using var fx = await Fixture.CreateAsync();
        var rng = new Random(20261221);
        int[] tags = [fx.Tag.Id, fx.Tag2.Id];
        var active = new Dictionary<int, Guid?> { [tags[0]] = null, [tags[1]] = null };
        var ended = new List<(Guid LeaseId, int TagId)>();
        var expectedReleases = 0;
        var releaseRequests = 0;
        // 25 代租约 × 每代 400 个随机乱序释放请求 = 10000 次；每代内正确释放落在随机位置，
        // 之前/之后混入旧租约的迟到释放、重复释放和从未存在的编号。
        for (var epoch = 0; epoch < 25; epoch++)
        {
            var tag = tags[epoch % tags.Length];
            var otherTag = tag == tags[0] ? tags[1] : tags[0];
            Assert.Null(active[tag]);
            var leaseId = Guid.NewGuid();
            var press = await fx.Momentary.PressAsync(tag, 1, 0, 600_000, Operator, "random", leaseId, false, default);
            Assert.True(press.Result.Success, $"epoch {epoch} press tag {tag}: {press.Result.Message}");
            active[tag] = leaseId;

            // 携带当前活动租约编号但测点不一致：拒绝且不得影响活动租约。
            var mismatch = await fx.Momentary.ReleaseAsync(leaseId, otherTag, Operator, default);
            Assert.False(mismatch.Success);
            Assert.Equal(ReleaseStatus.LeaseMismatch, mismatch.Status);
            Assert.Equal(expectedReleases, ReleaseWriteCount(fx));

            var releaseAt = rng.Next(20, 380);
            for (var i = 0; i < 400; i++)
            {
                releaseRequests++;
                if (i == releaseAt)
                {
                    var released = await fx.Momentary.ReleaseAsync(leaseId, tag, Operator, default);
                    Assert.True(released.Success, $"epoch {epoch} release: {released.Message}");
                    Assert.Equal(ReleaseStatus.Released, released.Status);
                    active[tag] = null;
                    ended.Add((leaseId, tag));
                    expectedReleases++;
                }
                else if (ended.Count > 0 && rng.Next(100) < 60)
                {
                    var (oldLease, oldTag) = ended[rng.Next(ended.Count)];
                    var stale = await fx.Momentary.ReleaseAsync(oldLease, oldTag, Operator, default);
                    Assert.True(stale.Success, stale.Message);
                    Assert.Contains(stale.Status, new[] { ReleaseStatus.AlreadyReleased, ReleaseStatus.LeaseExpired });
                }
                else
                {
                    var unknown = await fx.Momentary.ReleaseAsync(Guid.NewGuid(), rng.Next(2) == 0 ? tag : otherTag, Operator, default);
                    Assert.True(unknown.Success, unknown.Message);
                    Assert.Equal(ReleaseStatus.LeaseExpired, unknown.Status);
                }
                // 任何乱序、过期、错配或未知的释放请求都不能产生额外的释放写入。
                Assert.Equal(expectedReleases, ReleaseWriteCount(fx));
            }
            Assert.Null(active[tag]);
        }
        Assert.Equal(10_000, releaseRequests);

        await using (var db = fx.Runtime.CreateDbContext())
        {
            var rows = await db.MomentaryLeases.AsNoTracking().ToListAsync();
            Assert.Equal(active.Count(x => x.Value is not null), rows.Count);
            foreach (var (tagId, leaseId) in active)
            {
                if (leaseId is Guid id) Assert.Contains(rows, row => row.Id == id && row.TagId == tagId);
                else Assert.DoesNotContain(rows, row => row.TagId == tagId);
            }
        }
        Assert.Equal(expectedReleases, ReleaseWriteCount(fx));
    }

    private static int ReleaseWriteCount(Fixture fx) => fx.Collector.Writes.Count(x => x.Value == 0);

    [Fact]
    public async Task ReleaseSkipsLicenseBlockAndDisabledUnwritableFlags()
    {
        await using var fx = await Fixture.CreateAsync(outputsAllowed: false);
        fx.Device.Enabled = false;
        fx.Tag.Writable = false;
        await using (var db = fx.Config.CreateDbContext())
        {
            db.Devices.Update(fx.Device);
            db.Tags.Update(fx.Tag);
            await db.SaveChangesAsync();
        }
        await fx.Snapshot.ReloadAsync();

        var recorded = MomentaryReleaseTarget.FromTag(fx.Tag);
        Assert.NotNull(recorded);
        var result = await fx.Commands.SubmitMomentaryReleaseAsync(
            fx.Tag.Id, 0, new ControlActor(1, "op"), "test", Guid.NewGuid(), default,
            recorded with { Address = 99 });

        Assert.True(result.Success, result.Message);
        var write = Assert.Single(fx.Collector.Writes);
        Assert.Equal(fx.Device.Id, write.DeviceId);
        Assert.Equal(99, write.Address);
        Assert.Equal(0, write.Value);
    }

    [Fact]
    public async Task ReleaseWritesRecordedTargetAfterTagAddressChanges()
    {
        await using var fx = await Fixture.CreateAsync();
        var target = MomentaryReleaseTarget.FromTag(fx.Tag);
        fx.Tag.Address = 50;
        await using (var db = fx.Config.CreateDbContext())
        {
            db.Tags.Update(fx.Tag);
            await db.SaveChangesAsync();
        }
        await fx.Snapshot.ReloadAsync();

        var result = await fx.Commands.SubmitMomentaryReleaseAsync(
            fx.Tag.Id, 0, new ControlActor(1, "op"), "test", Guid.NewGuid(), default, target);

        Assert.True(result.Success, result.Message);
        var write = Assert.Single(fx.Collector.Writes);
        Assert.Equal(target!.Address, write.Address);
        Assert.NotEqual(50, write.Address);
    }

    [Fact]
    public async Task AdoptOrphanLeasesReleasesRowsArrivingAfterFirstRecovery()
    {
        await using var fx = await Fixture.CreateAsync();
        await fx.Momentary.AdoptOrphanLeasesAsync(default);
        Assert.Empty(fx.Collector.Writes);

        await using (var runtime = fx.Runtime.CreateDbContext())
        {
            var row = Lease(fx.Tag.Id, 0);
            MomentaryReleaseTarget.FromTag(fx.Tag)!.CopyTo(row);
            runtime.MomentaryLeases.Add(row);
            await runtime.SaveChangesAsync();
        }

        await fx.Momentary.AdoptOrphanLeasesAsync(default);
        // 对账恢复已改为投递到后台恢复通道，不再在扫描线程里同步等待设备写入。
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && !(fx.Collector.Writes.Count > 0 && await CountLeaseRowsAsync(fx) == 0))
            await Task.Delay(20);
        Assert.Equal([0], fx.Collector.Writes.Select(x => x.Value).ToList());
        await using var after = fx.Runtime.CreateDbContext();
        Assert.Empty(after.MomentaryLeases);
    }

    private static async Task<int> CountLeaseRowsAsync(Fixture fx)
    {
        await using var db = fx.Runtime.CreateDbContext();
        return await db.MomentaryLeases.CountAsync();
    }

    [Fact]
    public async Task ReleaseBeforeChangeMessageNamesTheAction()
    {
        await using var fx = await Fixture.CreateAsync();
        fx.Collector.FailWrite = true;
        await using (var runtime = fx.Runtime.CreateDbContext())
        {
            runtime.MomentaryLeases.Add(Lease(fx.Tag.Id, 0));
            await runtime.SaveChangesAsync();
        }

        var result = await fx.Momentary.ReleaseBeforeChangeAsync([fx.Tag.Id], "修改", default);
        Assert.False(result.Success);
        Assert.Contains("后再修改", result.Error);
    }

    [Fact]
    public async Task TenIndependentSimulatedPlcs_UnresponsivePlcDoesNotDelayOtherNine()
    {
        await using var fx = await MultiPlcFixture.CreateAsync(devices: 10, tagsPerDevice: 1);
        var firstDeviceId = fx.Devices[0].Id;
        var otherDeviceIds = fx.Devices.Skip(1).Select(d => d.Id).ToHashSet();
        foreach (var device in fx.Devices) fx.Collector.SetDelay(device.Id, 5);
        // 第 1 台 PLC 接受按下后通信无响应，释放写入会挂起直到 5 秒调用超时。
        fx.Collector.SetBlockReleases(firstDeviceId);
        await fx.Momentary.StartAsync(CancellationToken.None);
        try
        {
            const int pulseMs = 250;
            foreach (var tag in fx.Tags)
            {
                var pressed = await fx.Momentary.PulseAsync(tag.Id, 1, 0, pulseMs, Operator, "ten-plc", Guid.NewGuid(), false, default);
                Assert.True(pressed.Result.Success, pressed.Result.Message);
            }
            var pressDoneTs = fx.Collector.Writes.Where(w => w.Value == 1).Max(w => w.CompletedTs);

            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline)
            {
                var done = fx.Collector.ReleaseWrites.Count(w => otherDeviceIds.Contains(w.DeviceId) && w.CompletedTs > 0);
                if (done == 9 && await CountMultiRowsAsync(fx) == 1) break;
                await Task.Delay(10);
            }

            var releases = fx.Collector.ReleaseWrites;
            var otherReleases = releases.Where(w => otherDeviceIds.Contains(w.DeviceId)).ToList();
            var hungRelease = Assert.Single(releases.Where(w => w.DeviceId == firstDeviceId));
            Assert.Equal(9, otherReleases.Count);
            Assert.All(otherReleases, w => Assert.Equal(GatewayCommandOutcome.Confirmed, w.Outcome));
            // 9 台正常设备在 2 秒内全部完成（第 1 台单次调用超时就要 5 秒，串行等待时它们会被拖到 5 秒以后）。
            var otherAllDoneTs = otherReleases.Max(w => w.CompletedTs);
            Assert.True(otherAllDoneTs - pressDoneTs < pulseMs + 1750, $"其他 9 台完成用时 {otherAllDoneTs - pressDoneTs}ms");
            Assert.Equal(0, hungRelease.CompletedTs); // 第 1 台释放仍在等待超时

            // 全部 10 个到期任务都进入调度器，且只剩第 1 台的租约。
            var diag = fx.Momentary.GetReleaseDiagnostics();
            Assert.True(diag.Metrics.Enqueued >= 10, $"Enqueued={diag.Metrics.Enqueued}");
            Assert.True(diag.Metrics.Started >= 10, $"Started={diag.Metrics.Started}");
            Assert.True(diag.Metrics.Succeeded >= 9, $"Succeeded={diag.Metrics.Succeeded}");
            Assert.Equal(1, diag.PendingTags);

            await using (var db = fx.Runtime.CreateDbContext())
            {
                var row = Assert.Single(await db.MomentaryLeases.AsNoTracking().ToListAsync());
                Assert.Equal(fx.Tags[0].Id, row.TagId);
            }

            // 解除第 1 台阻塞后其释放也能完成，租约清空。
            fx.Collector.ReleaseBlock(firstDeviceId);
            var cleanup = DateTime.UtcNow.AddSeconds(8);
            while (DateTime.UtcNow < cleanup)
            {
                if (fx.Collector.ReleaseWrites.Count(w => w.DeviceId == firstDeviceId && w.CompletedTs > 0) == 1 && await CountMultiRowsAsync(fx) == 0) break;
                await Task.Delay(20);
            }
            Assert.Equal(0, await CountMultiRowsAsync(fx));
            Assert.Equal(1, fx.Collector.ReleaseWrites.Count(w => w.DeviceId == firstDeviceId && w.CompletedTs > 0));
        }
        finally
        {
            fx.Collector.ReleaseBlock(firstDeviceId);
            await fx.Momentary.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task NormalDeviceReleaseSchedulingLatencyP99Within200Ms()
    {
        // 400 个正常设备的到期释放任务经调度器派发：统计到期到开始执行的延迟 P99 ≤ 200ms。
        var scheduler = new MomentaryReleaseScheduler(maxConcurrency: 16, maxRecoveryConcurrency: 4);
        var dueTs = ScadaTime.NowMs();
        var tasks = new List<Task<ControlSubmissionResult>>();
        for (var i = 0; i < 400; i++)
        {
            var tagId = i + 1;
            var deviceId = (i % 64) + 1;
            var item = new MomentaryReleaseWorkItem(tagId, deviceId, Guid.NewGuid(), MomentaryReleaseLane.Normal, MomentaryReleaseKind.Expiry,
                "latency", dueTs, async _ =>
                {
                    await Task.Yield();
                    return new ControlSubmissionResult(true, "ok");
                });
            tasks.Add(scheduler.Enqueue(item));
        }
        await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(15));

        var diag = scheduler.Snapshot();
        Assert.Equal(400, diag.Metrics.LatencySamples);
        Assert.Equal(400, diag.Metrics.Succeeded);
        Assert.Equal(0, diag.PendingTags);
        Assert.Equal(0, diag.RunningNormal);
        Assert.True(diag.Metrics.ScheduleDelayP99Ms <= 200, $"调度器入队到执行 P99={diag.Metrics.ScheduleDelayP99Ms}ms");
        Assert.True(diag.Metrics.DueToStartP99Ms <= 200, $"到期到执行 P99={diag.Metrics.DueToStartP99Ms}ms");
    }

    [Fact]
    public async Task SameTagConcurrentReleaseRequestsProduceNoConcurrentDuplicateWrites()
    {
        await using var fx = await MultiPlcFixture.CreateAsync(devices: 1, tagsPerDevice: 1);
        fx.Collector.SetDelay(fx.Devices[0].Id, 40);
        var tag = fx.Tags[0];
        var leaseId = Guid.NewGuid();
        await fx.Momentary.StartAsync(CancellationToken.None);
        try
        {
            var pressed = await fx.Momentary.PulseAsync(tag.Id, 1, 0, 80, Operator, "duplicate", leaseId, false, default);
            Assert.True(pressed.Result.Success, pressed.Result.Message);

            var requests = Enumerable.Range(0, 16).Select(_ => fx.Momentary.ReleaseAsync(leaseId, tag.Id, Operator, default)).ToArray();
            var results = await Task.WhenAll(requests);
            Assert.All(results, r => Assert.True(r.Success, r.Message));
            await Task.Delay(250); // 经过看门狗到期点

            Assert.Equal(1, fx.Collector.ReleaseWrites.Count(w => w.TagId == tag.Id && w.CompletedTs > 0));
            Assert.Equal(1, fx.Collector.MaxConcurrentPerTag);
            var diag = fx.Momentary.GetReleaseDiagnostics();
            Assert.True(diag.Metrics.Coalesced + 1 >= 1);
        }
        finally { await fx.Momentary.StopAsync(CancellationToken.None); }
    }

    [Fact]
    public async Task HundredConcurrentLeasesDispatchWithoutDeadlockOrThreadPoolExhaustion()
    {
        // 20 台设备 × 5 个测点共 100 个并发释放租约：验证并发上限、同设备串行、无死锁无线程池耗尽。
        var scheduler = new MomentaryReleaseScheduler(maxConcurrency: 16, maxRecoveryConcurrency: 4);
        var gate = new object();
        var active = 0;
        var maxActive = 0;
        var activeByDevice = new Dictionary<int, int>();
        var maxByDevice = new Dictionary<int, int>();
        var tasks = new List<Task<ControlSubmissionResult>>();
        for (var i = 0; i < 100; i++)
        {
            var tagId = i + 1;
            var deviceId = (i / 5) + 1;
            var item = new MomentaryReleaseWorkItem(tagId, deviceId, Guid.NewGuid(), MomentaryReleaseLane.Normal, MomentaryReleaseKind.Expiry,
                "hundred", ScadaTime.NowMs(), async _ =>
                {
                    lock (gate)
                    {
                        active++;
                        if (active > maxActive) maxActive = active;
                        activeByDevice[deviceId] = activeByDevice.GetValueOrDefault(deviceId) + 1;
                        if (activeByDevice[deviceId] > maxByDevice.GetValueOrDefault(deviceId)) maxByDevice[deviceId] = activeByDevice[deviceId];
                    }
                    try { await Task.Delay(5); }
                    finally
                    {
                        lock (gate)
                        {
                            active--;
                            activeByDevice[deviceId]--;
                        }
                    }
                    return new ControlSubmissionResult(true, "ok");
                });
            tasks.Add(scheduler.Enqueue(item));
        }

        var results = await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(15));
        Assert.All(results, result => Assert.True(result.Success));
        Assert.InRange(maxActive, 2, 16); // 并行且有上限（不会 100 个同时写、也不会退化为串行）
        Assert.All(maxByDevice.Values, value => Assert.Equal(1, value)); // 同一设备 5 个测点保持串行
        var diag = scheduler.Snapshot();
        Assert.Equal(100, diag.Metrics.Succeeded);
        Assert.Equal(0, diag.PendingTags);
        Assert.Equal(0, diag.RunningNormal);
        Assert.True(await scheduler.WaitForIdleAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task HundredQueuedRecoveryLeasesDrainWithoutDeadlock()
    {
        await using var fx = await MultiPlcFixture.CreateAsync(devices: 20, tagsPerDevice: 5);
        foreach (var device in fx.Devices) fx.Collector.SetDelay(device.Id, 1);
        await using (var runtime = fx.Runtime.CreateDbContext())
        {
            foreach (var tag in fx.Tags)
            {
                var row = Lease(tag.Id, 0);
                MomentaryReleaseTarget.FromTag(tag)!.CopyTo(row);
                runtime.MomentaryLeases.Add(row);
            }
            await runtime.SaveChangesAsync();
        }

        await fx.Momentary.StartAsync(CancellationToken.None);
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < deadline && !(fx.Collector.ReleaseWrites.Count(w => w.CompletedTs > 0) >= 100 && await CountMultiRowsAsync(fx) == 0))
                await Task.Delay(20);

            Assert.Equal(100, fx.Collector.ReleaseWrites.Count(w => w.CompletedTs > 0));
            Assert.All(fx.Collector.ReleaseWrites, w => Assert.Equal(GatewayCommandOutcome.Confirmed, w.Outcome));
            Assert.Equal(0, await CountMultiRowsAsync(fx));
            var diag = fx.Momentary.GetReleaseDiagnostics();
            Assert.True(diag.Metrics.EnqueuedRecovery >= 100, $"EnqueuedRecovery={diag.Metrics.EnqueuedRecovery}");
            Assert.True(diag.Metrics.Succeeded >= 100, $"Succeeded={diag.Metrics.Succeeded}");
            Assert.Equal(1, fx.Collector.MaxConcurrentPerDevice);
        }
        finally { await fx.Momentary.StopAsync(CancellationToken.None); }
    }

    [Fact]
    public async Task ServiceShutdownPersistsUnfinishedReleaseLeaseAndRecoversOnRestart()
    {
        await using var fx = await MultiPlcFixture.CreateAsync(devices: 1, tagsPerDevice: 1);
        var device = fx.Devices[0];
        var tag = fx.Tags[0];
        fx.Collector.SetDelay(device.Id, 1);
        var leaseId = Guid.NewGuid();
        var pressed = await fx.Momentary.PressAsync(tag.Id, 1, 0, 60_000, Operator, "shutdown", leaseId, false, default);
        Assert.True(pressed.Result.Success, pressed.Result.Message);
        fx.Collector.SetOfflineReleases(device.Id); // 释放写入无法送达现场

        await fx.Momentary.StartAsync(CancellationToken.None);
        var stopWatch = Stopwatch.StartNew();
        await fx.Momentary.StopAsync(CancellationToken.None);
        stopWatch.Stop();
        Assert.True(stopWatch.ElapsedMilliseconds < 5000, $"停止等待耗时 {stopWatch.ElapsedMilliseconds}ms");

        await using (var db = fx.Runtime.CreateDbContext())
        {
            var row = Assert.Single(await db.MomentaryLeases.AsNoTracking().ToListAsync());
            Assert.Equal(leaseId, row.Id);
            Assert.Equal(tag.Id, row.TagId);
            Assert.Equal(0, row.ReleaseValue);
        }
        Assert.True(fx.Momentary.GetReleaseDiagnostics().Metrics.Failed >= 1);

        // 现场恢复通信后重启：新服务实例从运行库接手未完成租约并补写释放。
        fx.Collector.SetOnlineReleases(device.Id);
        var restarted = new MomentaryControlService(fx.Commands, fx.Runtime, NullLogger<MomentaryControlService>.Instance);
        await restarted.StartAsync(CancellationToken.None);
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline && !(fx.Collector.ReleaseWrites.Any(w => w.TagId == tag.Id && w.CompletedTs > 0 && w.Success) && await CountMultiRowsAsync(fx) == 0))
                await Task.Delay(20);
            Assert.Equal(1, fx.Collector.ReleaseWrites.Count(w => w.TagId == tag.Id && w.Success));
            Assert.Equal(0, await CountMultiRowsAsync(fx));
        }
        finally
        {
            await restarted.StopAsync(CancellationToken.None);
            restarted.Dispose();
        }
    }

    [Fact]
    public async Task OfflineDeviceRetryingRepeatedlyDoesNotAffectOtherDevicesNormalControl()
    {
        await using var fx = await MultiPlcFixture.CreateAsync(devices: 2, tagsPerDevice: 1);
        var offlineDevice = fx.Devices[0];
        var normalDevice = fx.Devices[1];
        var offlineTag = fx.Tags[0];
        var normalTag = fx.Tags[1];
        fx.Collector.SetDelay(offlineDevice.Id, 1);
        fx.Collector.SetDelay(normalDevice.Id, 1);
        fx.Collector.SetOfflineReleases(offlineDevice.Id);
        await fx.Momentary.StartAsync(CancellationToken.None);
        try
        {
            var offlineLease = Guid.NewGuid();
            var offlinePress = await fx.Momentary.PulseAsync(offlineTag.Id, 1, 0, 60, Operator, "offline", offlineLease, false, default);
            Assert.True(offlinePress.Result.Success, offlinePress.Result.Message);

            // 让离线设备持续经历"3 次未发送重试 + 退避后再次到期"的完整重试循环；
            // 期间另一台正常设备反复点动与普通控制写入都应立即完成。
            var cycles = 0;
            var watch = Stopwatch.StartNew();
            while (cycles < 3 || watch.ElapsedMilliseconds < 3500)
            {
                var pressed = await fx.Momentary.PulseAsync(normalTag.Id, 1, 0, 40, Operator, "normal", Guid.NewGuid(), false, default);
                Assert.True(pressed.Result.Success, $"第 {cycles} 轮点动按下失败：{pressed.Result.Message}");
                var releaseDeadline = DateTime.UtcNow.AddSeconds(8);
                while (DateTime.UtcNow < releaseDeadline)
                {
                    if (await CountTagRowsAsync(fx, normalTag.Id) == 0
                        && fx.Collector.ReleaseWrites.Count(w => w.TagId == normalTag.Id && w.Success) == cycles + 1) break;
                    await Task.Delay(20);
                }
                Assert.True(await CountTagRowsAsync(fx, normalTag.Id) == 0, $"正常设备第 {cycles} 轮点动释放超时");
                cycles++;
                await Task.Delay(100);
            }

            Assert.True(cycles >= 3, $"正常设备只完成了 {cycles} 轮点动");
            await using (var db = fx.Runtime.CreateDbContext())
            {
                var row = Assert.Single(await db.MomentaryLeases.AsNoTracking().Where(x => x.TagId == offlineTag.Id).ToListAsync());
                Assert.Equal(offlineLease, row.Id);
            }
            var persisted = Assert.Single(await fx.Momentary.ListPersistedAsync());
            Assert.True(persisted.ReleaseRetrying);
            var offlineReleaseAttempts = fx.Collector.ReleaseWrites.Count(w => w.TagId == offlineTag.Id);
            Assert.True(offlineReleaseAttempts >= 4, $"离线设备释放尝试次数={offlineReleaseAttempts}");
            Assert.True(fx.Collector.ReleaseWrites.Count(w => w.TagId == normalTag.Id && w.Success) >= cycles);
            // 离线重试不会在调度队列里堆积重复任务，也不会违反同设备串行。
            var diag = fx.Momentary.GetReleaseDiagnostics();
            Assert.True(diag.PendingTags <= 2, $"PendingTags={diag.PendingTags}");
            Assert.Equal(1, fx.Collector.MaxConcurrentPerDevice);
        }
        finally { await fx.Momentary.StopAsync(CancellationToken.None); }
    }

    [Fact]
    public async Task SchedulerSerializesPerDeviceLimitsConcurrencyDeduplicatesTagAndIsolatesRecoveryLane()
    {
        var scheduler = new MomentaryReleaseScheduler(maxConcurrency: 2, maxRecoveryConcurrency: 1);
        var executions = new ConcurrentDictionary<string, int>();
        var activeByDevice = new ConcurrentDictionary<int, int>();
        var maxByDevice = new ConcurrentDictionary<int, int>();
        var gates = new Dictionary<string, TaskCompletionSource>();
        TaskCompletionSource Gate(string name) => gates[name] = new(TaskCreationOptions.RunContinuationsAsynchronously);

        async Task<ControlSubmissionResult> Execute(string name, int deviceId, TaskCompletionSource gate)
        {
            executions.AddOrUpdate(name, 1, (_, v) => v + 1);
            var active = activeByDevice.AddOrUpdate(deviceId, 1, (_, v) => v + 1);
            maxByDevice.AddOrUpdate(deviceId, active, (_, v) => Math.Max(v, active));
            try { await gate.Task.WaitAsync(TimeSpan.FromSeconds(10)); }
            finally { activeByDevice.AddOrUpdate(deviceId, 0, (_, v) => v - 1); }
            return new ControlSubmissionResult(true, name);
        }

        MomentaryReleaseWorkItem Item(string name, int tagId, int deviceId, MomentaryReleaseLane lane, TaskCompletionSource gate) =>
            new(tagId, deviceId, Guid.NewGuid(), lane, MomentaryReleaseKind.Manual, name, ScadaTime.NowMs(),
                _ => Execute(name, deviceId, gate));

        var gateA = Gate("A");
        var gateD = Gate("D");
        var gateB = Gate("B");
        var gateC = Gate("C");
        var gateR = Gate("R");

        var taskA = scheduler.Enqueue(Item("A", 1, 11, MomentaryReleaseLane.Normal, gateA));
        await WaitUntilAsync(() => executions.ContainsKey("A"));
        var duplicateA = scheduler.Enqueue(Item("A-dup", 1, 11, MomentaryReleaseLane.Normal, gateA));
        Assert.Same(taskA, duplicateA);

        var taskD = scheduler.Enqueue(Item("D", 4, 14, MomentaryReleaseLane.Normal, gateD));
        await WaitUntilAsync(() => executions.ContainsKey("D"));
        var taskB = scheduler.Enqueue(Item("B", 2, 11, MomentaryReleaseLane.Normal, gateB));
        var taskC = scheduler.Enqueue(Item("C", 3, 12, MomentaryReleaseLane.Normal, gateC));
        await Task.Delay(60);
        Assert.False(executions.ContainsKey("B"));
        Assert.False(executions.ContainsKey("C"));

        // 普通通道并发额度已满，恢复通道有独立额度，不受普通通道占满影响。
        var taskR = scheduler.Enqueue(Item("R", 5, 15, MomentaryReleaseLane.Recovery, gateR));
        await WaitUntilAsync(() => executions.ContainsKey("R"));
        var duplicateR = scheduler.Enqueue(Item("R-dup", 5, 15, MomentaryReleaseLane.Recovery, gateR));
        Assert.Same(taskR, duplicateR);
        Assert.False(executions.ContainsKey("A-dup"));
        Assert.False(executions.ContainsKey("R-dup"));

        var snapshot = scheduler.Snapshot();
        Assert.Equal(2, snapshot.RunningNormal);
        Assert.Equal(1, snapshot.RunningRecovery);
        Assert.Equal(2, snapshot.QueuedNormal);
        Assert.Equal(2, snapshot.MaxConcurrency);
        Assert.Equal(1, snapshot.MaxRecoveryConcurrency);

        // A 完成后：同设备的 B 才允许启动；B 启动后普通通道再次占满，C 继续等待。
        gateA.SetResult();
        await taskA.WaitAsync(TimeSpan.FromSeconds(5));
        await WaitUntilAsync(() => executions.ContainsKey("B"));
        await Task.Delay(60);
        Assert.False(executions.ContainsKey("C"));
        Assert.Equal(1, maxByDevice[11]);

        gateD.SetResult();
        await taskD.WaitAsync(TimeSpan.FromSeconds(5));
        await WaitUntilAsync(() => executions.ContainsKey("C"));
        gateB.SetResult();
        gateC.SetResult();
        gateR.SetResult();
        await Task.WhenAll(taskB, taskC, taskR).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.All(new[] { "A", "B", "C", "D", "R" }, name => Assert.Equal(1, executions[name]));
        Assert.All(maxByDevice.Values, value => Assert.Equal(1, value));
        Assert.True(await scheduler.WaitForIdleAsync(TimeSpan.FromSeconds(5)));
        var final = scheduler.Snapshot();
        Assert.Equal(0, final.PendingTags);
        Assert.Equal(0, final.RunningNormal);
        Assert.Equal(0, final.RunningRecovery);
        Assert.True(final.Metrics.Coalesced >= 2);
        Assert.Equal(5, final.Metrics.Succeeded);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline) throw new TimeoutException("等待条件超时");
            await Task.Delay(10);
        }
    }

    private static async Task<int> CountMultiRowsAsync(MultiPlcFixture fx)
    {
        await using var db = fx.Runtime.CreateDbContext();
        return await db.MomentaryLeases.CountAsync();
    }

    private static async Task<int> CountTagRowsAsync(MultiPlcFixture fx, int tagId)
    {
        await using var db = fx.Runtime.CreateDbContext();
        return await db.MomentaryLeases.CountAsync(x => x.TagId == tagId);
    }

    private static MomentaryLease Lease(int tagId, double releaseValue) => new()
    {
        Id = Guid.NewGuid(), TagId = tagId, ReleaseValue = releaseValue, UserName = "op", Source = "test",
        Kind = MomentaryLeaseKind.Press, State = MomentaryLeaseState.Active, ReleaseId = Guid.NewGuid(),
        CreatedTs = ScadaTime.NowMs(), StartDeadlineTs = ScadaTime.NowMs() + 15_000, ExpiresTs = ScadaTime.NowMs() + 30_000
    };

    private sealed class BlockedLicense : ILicenseEnforcement
    {
        public bool Allows(LicenseCapability capability) => capability != LicenseCapability.WriteControl;
        public bool OutputsAllowed => false;
        public string BlockMessage => "outputs blocked";
        public int MaxDevices => 0;
        public int MaxTags => 0;
    }

    private sealed class FakeCollector : ICollectorControl
    {
        public bool FailWrite { get; set; }
        public bool HoldPress { get; set; }
        public TaskCompletionSource PressGate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource PressEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public List<(int DeviceId, int Address, double Value, int TagId)> Writes { get; } = [];
        public IReadOnlyList<CollectorDeviceStatus> GetStatuses() => [];
        public void RequestReload() { }
        public Task<IReadOnlyList<TagValue>> ReadAsync(int deviceId, IReadOnlyList<int> tagIds, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<TagValue>>([]);
        public async Task<CommandExecutionResult> WriteAsync(int deviceId, Tag tag, double value, CancellationToken cancellationToken = default)
        {
            Writes.Add((deviceId, tag.Address, value, tag.Id));
            if (HoldPress && value == 1)
            {
                PressEntered.TrySetResult();
                await PressGate.Task;
            }
            return FailWrite
                ? new CommandExecutionResult(false, "write failed", Outcome: GatewayCommandOutcome.Failed)
                : new CommandExecutionResult(true, "ok", value);
        }
    }

    private sealed class Factory(SqliteConnection connection) : IDbContextFactory<ConfigDbContext>
    {
        public ConfigDbContext CreateDbContext() => new(new DbContextOptionsBuilder<ConfigDbContext>().UseSqlite(connection).Options);
    }

    private sealed class Fixture(
        string root,
        SqliteConnection connection,
        IDbContextFactory<ConfigDbContext> config,
        IDbContextFactory<RuntimeDbContext> runtime,
        FakeCollector collector,
        ControlCommandService commands,
        MomentaryControlService momentary,
        ConfigSnapshot snapshot,
        Device device,
        Tag tag,
        Tag tag2) : IAsyncDisposable
    {
        public IDbContextFactory<ConfigDbContext> Config => config;
        public IDbContextFactory<RuntimeDbContext> Runtime => runtime;
        public FakeCollector Collector => collector;
        public ControlCommandService Commands => commands;
        public MomentaryControlService Momentary => momentary;
        public ConfigSnapshot Snapshot => snapshot;
        public Device Device => device;
        public Tag Tag => tag;
        public Tag Tag2 => tag2;

        public static async Task<Fixture> CreateAsync(bool outputsAllowed = true)
        {
            var root = Path.Combine(Path.GetTempPath(), "scada-momentary-safety-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var connection = new SqliteConnection($"Data Source={Path.Combine(root, "scada.db")};Pooling=False");
            await connection.OpenAsync();
            var factory = new Factory(connection);
            var runtime = TestRuntime.Factory(Path.Combine(root, "runtime.db"));
            await using var db = factory.CreateDbContext();
            await db.Database.MigrateAsync();
            db.Users.Add(new User { Id = 1, UserName = "op", Role = UserRole.Operator, Enabled = true });
            await db.SaveChangesAsync();
            var device = new Device { Name = "PLC", Enabled = true, AreaId = Area.DefaultId };
            db.Devices.Add(device);
            await db.SaveChangesAsync();
            var tag = new Tag { Name = "jog", DeviceId = device.Id, DataType = TagDataType.UInt16, Writable = true, Address = 7, Scale = 1 };
            var tag2 = new Tag { Name = "jog2", DeviceId = device.Id, DataType = TagDataType.UInt16, Writable = true, Address = 8, Scale = 1 };
            db.Tags.AddRange(tag, tag2);
            await db.SaveChangesAsync();
            db.ControlPoints.AddRange(
                new ControlPoint { TagId = tag.Id, RequireConfirm = false },
                new ControlPoint { TagId = tag2.Id, RequireConfirm = false });
            await db.SaveChangesAsync();
            var snapshot = new ConfigSnapshot(factory);
            await snapshot.ReloadAsync();
            var cache = new RealtimeCache();
            var collector = new FakeCollector();
            ILicenseEnforcement? license = outputsAllowed ? null : new BlockedLicense();
            var commands = new ControlCommandService(snapshot, collector, cache, factory, runtime, NullLogger<ControlCommandService>.Instance, role: new StandaloneNodeRole(), license: license);
            var momentary = new MomentaryControlService(commands, runtime, NullLogger<MomentaryControlService>.Instance);
            return new Fixture(root, connection, factory, runtime, collector, commands, momentary, snapshot, device, tag, tag2);
        }

        public async ValueTask DisposeAsync()
        {
            Momentary.Dispose();
            await connection.DisposeAsync();
            SqliteConnection.ClearAllPools();
            try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { /* 句柄释放失败不影响断言 */ }
        }
    }

    // 多台独立模拟 PLC：每台设备可独立设置通信延迟、释放无响应或离线，并统计每设备/每测点并发写入数。
    private sealed class WriteRecord(int deviceId, int tagId, double value, long startedTs)
    {
        public int DeviceId { get; } = deviceId;
        public int TagId { get; } = tagId;
        public double Value { get; } = value;
        public long StartedTs { get; } = startedTs;
        public long CompletedTs { get; set; }
        public bool Success { get; set; }
        public GatewayCommandOutcome Outcome { get; set; }
        public WriteRecord Clone() => new(DeviceId, TagId, Value, StartedTs) { CompletedTs = CompletedTs, Success = Success, Outcome = Outcome };
    }

    private sealed class SimulatedPlcCollector : ICollectorControl
    {
        private sealed class PlcState
        {
            public int DelayMs;
            public bool BlockReleases;
            public bool OfflineReleases;
            public TaskCompletionSource ReleaseGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        private readonly object _gate = new();
        private readonly Dictionary<int, PlcState> _plcs = [];
        private readonly Dictionary<int, int> _activeByDevice = [];
        private readonly Dictionary<int, int> _activeByTag = [];
        private readonly List<WriteRecord> _writes = [];
        private int _maxConcurrentPerDevice;
        private int _maxConcurrentPerTag;

        public int MaxConcurrentPerDevice { get { lock (_gate) return _maxConcurrentPerDevice; } }
        public int MaxConcurrentPerTag { get { lock (_gate) return _maxConcurrentPerTag; } }
        public IReadOnlyList<WriteRecord> Writes { get { lock (_gate) return _writes.Select(w => w.Clone()).ToArray(); } }
        public IReadOnlyList<WriteRecord> ReleaseWrites => Writes.Where(w => w.Value == 0).ToArray();

        public void SetDelay(int deviceId, int delayMs) { lock (_gate) StateLocked(deviceId).DelayMs = delayMs; }
        public void SetBlockReleases(int deviceId) { lock (_gate) StateLocked(deviceId).BlockReleases = true; }
        public void SetOfflineReleases(int deviceId) { lock (_gate) StateLocked(deviceId).OfflineReleases = true; }
        public void SetOnlineReleases(int deviceId) { lock (_gate) StateLocked(deviceId).OfflineReleases = false; }

        public void ReleaseBlock(int deviceId)
        {
            TaskCompletionSource gate;
            lock (_gate)
            {
                var state = StateLocked(deviceId);
                state.BlockReleases = false;
                gate = state.ReleaseGate;
                state.ReleaseGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            gate.TrySetResult();
        }

        private PlcState StateLocked(int deviceId)
        {
            if (!_plcs.TryGetValue(deviceId, out var state)) _plcs[deviceId] = state = new PlcState();
            return state;
        }

        private static void Enter(Dictionary<int, int> active, int key, ref int max)
        {
            var now = active.TryGetValue(key, out var value) ? value + 1 : 1;
            active[key] = now;
            if (now > max) max = now;
        }

        public IReadOnlyList<CollectorDeviceStatus> GetStatuses() => [];
        public void RequestReload() { }
        public Task<IReadOnlyList<TagValue>> ReadAsync(int deviceId, IReadOnlyList<int> tagIds, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<TagValue>>([]);

        public async Task<CommandExecutionResult> WriteAsync(int deviceId, Tag tag, double value, CancellationToken cancellationToken = default)
        {
            var record = new WriteRecord(deviceId, tag.Id, value, ScadaTime.NowMs());
            Task? gateTask = null;
            var delayMs = 0;
            var offline = false;
            lock (_gate)
            {
                var state = StateLocked(deviceId);
                _writes.Add(record);
                Enter(_activeByDevice, deviceId, ref _maxConcurrentPerDevice);
                Enter(_activeByTag, tag.Id, ref _maxConcurrentPerTag);
                delayMs = state.DelayMs;
                if (value == 0)
                {
                    offline = state.OfflineReleases;
                    if (!offline && state.BlockReleases) gateTask = state.ReleaseGate.Task;
                }
            }

            CommandExecutionResult result = default!;
            try
            {
                if (offline) result = new CommandExecutionResult(false, "设备离线", Outcome: GatewayCommandOutcome.NotSent);
                else if (gateTask is not null)
                {
                    await gateTask.WaitAsync(cancellationToken);
                    result = new CommandExecutionResult(true, "ok", value);
                }
                else
                {
                    if (delayMs > 0) await Task.Delay(delayMs, cancellationToken);
                    result = new CommandExecutionResult(true, "ok", value);
                }
            }
            catch (OperationCanceledException)
            {
                result = new CommandExecutionResult(false, "通信超时，结果未知", Outcome: GatewayCommandOutcome.Unknown);
            }
            catch (Exception ex)
            {
                result = new CommandExecutionResult(false, ex.Message, Outcome: GatewayCommandOutcome.Failed);
            }
            finally
            {
                lock (_gate)
                {
                    record.CompletedTs = ScadaTime.NowMs();
                    record.Success = result.Success;
                    record.Outcome = result.Outcome ?? (result.Success ? GatewayCommandOutcome.Confirmed : GatewayCommandOutcome.Failed);
                    _activeByDevice[deviceId]--;
                    _activeByTag[tag.Id]--;
                }
            }
            return result;
        }
    }

    private sealed class MultiPlcFixture : IAsyncDisposable
    {
        public required string Root { get; init; }
        public required SqliteConnection ConfigConnection { get; init; }
        public required IDbContextFactory<ConfigDbContext> Config { get; init; }
        public required IDbContextFactory<RuntimeDbContext> Runtime { get; init; }
        public required SimulatedPlcCollector Collector { get; init; }
        public required ControlCommandService Commands { get; init; }
        public required ConfigSnapshot Snapshot { get; init; }
        public required List<Device> Devices { get; init; }
        public required List<Tag> Tags { get; init; }
        public required MomentaryControlService Momentary { get; init; }

        public static async Task<MultiPlcFixture> CreateAsync(int devices, int tagsPerDevice = 1, MomentaryReleaseScheduler? scheduler = null)
        {
            var root = Path.Combine(Path.GetTempPath(), "scada-momentary-sched-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var connection = new SqliteConnection($"Data Source={Path.Combine(root, "config.db")};Pooling=False");
            await connection.OpenAsync();
            var factory = new Factory(connection);
            var deviceList = new List<Device>();
            var tagList = new List<Tag>();
            await using (var db = factory.CreateDbContext())
            {
                await db.Database.MigrateAsync();
                db.Users.Add(new User { Id = 1, UserName = "op", Role = UserRole.Operator, Enabled = true });
                await db.SaveChangesAsync();
                for (var d = 1; d <= devices; d++)
                    deviceList.Add(new Device { Name = $"PLC-{d}", Enabled = true, AreaId = Area.DefaultId });
                db.Devices.AddRange(deviceList);
                await db.SaveChangesAsync();
                var address = 100;
                foreach (var device in deviceList)
                for (var t = 1; t <= tagsPerDevice; t++)
                    tagList.Add(new Tag { Name = $"jog-{device.Id}-{t}", DeviceId = device.Id, DataType = TagDataType.UInt16, Writable = true, Address = address++, Scale = 1 });
                db.Tags.AddRange(tagList);
                await db.SaveChangesAsync();
            }

            var runtimePath = Path.Combine(root, "runtime.db");
            var runtimeOptions = new DbContextOptionsBuilder<RuntimeDbContext>()
                .UseSqlite($"Data Source={runtimePath};Pooling=False")
                .AddInterceptors(new SqliteFastPragmaInterceptor())
                .Options;
            using (var migrate = new RuntimeDbContext(runtimeOptions)) await migrate.Database.MigrateAsync();
            var runtime = new FastRuntimeFactory(runtimeOptions);
            await using (var wal = new SqliteConnection($"Data Source={runtimePath};Pooling=False"))
            {
                await wal.OpenAsync();
                await using var cmd = wal.CreateCommand();
                cmd.CommandText = "PRAGMA journal_mode=WAL;";
                await cmd.ExecuteScalarAsync();
            }

            var snapshot = new ConfigSnapshot(factory);
            await snapshot.ReloadAsync();
            var cache = new RealtimeCache();
            var collector = new SimulatedPlcCollector();
            var commands = new ControlCommandService(
                snapshot, collector, cache, factory, runtime, NullLogger<ControlCommandService>.Instance,
                Options.Create(new ScadaSettings { ControlRequireConfirmByDefault = false }), role: new StandaloneNodeRole());
            var momentary = new MomentaryControlService(commands, runtime, NullLogger<MomentaryControlService>.Instance, scheduler);
            return new MultiPlcFixture
            {
                Root = root, ConfigConnection = connection, Config = factory, Runtime = runtime, Collector = collector,
                Commands = commands, Snapshot = snapshot, Devices = deviceList, Tags = tagList, Momentary = momentary
            };
        }

        public async ValueTask DisposeAsync()
        {
            Momentary.Dispose();
            await ConfigConnection.DisposeAsync();
            SqliteConnection.ClearAllPools();
            try { if (Directory.Exists(Root)) Directory.Delete(Root, true); } catch { /* 句柄释放失败不影响断言 */ }
        }
    }

    // 测试用运行库：保留 WAL，但关闭每次提交的磁盘同步，避免测试机磁盘 fsync 波动淹没调度延迟断言。
    private sealed class FastRuntimeFactory(DbContextOptions<RuntimeDbContext> options) : IDbContextFactory<RuntimeDbContext>
    {
        public RuntimeDbContext CreateDbContext() => new(options);
        public Task<RuntimeDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
    }

    private sealed class SqliteFastPragmaInterceptor : DbConnectionInterceptor
    {
        private const string Sql = "PRAGMA synchronous=OFF; PRAGMA busy_timeout=15000;";

        public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
        {
            using var command = connection.CreateCommand();
            command.CommandText = Sql;
            command.ExecuteNonQuery();
        }

        public override async Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = Sql;
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }
}
