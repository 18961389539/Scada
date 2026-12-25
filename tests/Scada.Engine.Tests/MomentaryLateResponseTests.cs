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
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data;
using Scada.Engine.Control;
using Scada.Engine.Realtime;

namespace Scada.Engine.Tests;

// 评审项 02：瞬时按钮按下超时后的迟到响应处理与统一租约状态机验收测试。
public sealed class MomentaryLateResponseTests
{
    private static readonly ControlActor Operator = new(1, "op");

    [Fact]
    public async Task Normal500MsPulseReceivesPressAndRelease()
    {
        await using var fx = await LateFixture.CreateAsync(devices: 1, tagsPerDevice: 1);
        var tag = fx.Tags[0];
        fx.Collector.PressDelayMs = 5;
        fx.Collector.ReleaseDelayMs = 5;
        fx.Momentary.SweepIntervalForTest = TimeSpan.FromMilliseconds(15);
        await fx.Momentary.StartAsync(CancellationToken.None);
        try
        {
            var leaseId = Guid.NewGuid();
            var pulse = await fx.Momentary.PulseAsync(tag.Id, 1, 0, 500, Operator, "test", leaseId, false, default);
            Assert.True(pulse.Result.Success, pulse.Result.Message);

            await fx.Collector.WaitForReleaseCountAsync(tag.Id, 1, TimeSpan.FromSeconds(3));
            await WaitForAsync(() => fx.Momentary.ListOpen().Count == 0, TimeSpan.FromSeconds(3), "等待脉冲租约收口");

            var writes = fx.Collector.WritesForTag(tag.Id);
            Assert.Equal([1d, 0d], writes.Select(x => x.Value).ToArray());
            Assert.All(writes, x => Assert.True(x.Success));
            Assert.True(writes[1].CompletedTs - writes[0].CompletedTs >= 430,
                $"500ms 脉冲过早释放：{writes[1].CompletedTs - writes[0].CompletedTs}ms");
            Assert.Empty(await fx.Momentary.ListPersistedAsync());
            Assert.Equal(0, await fx.CountLeaseRowsAsync());
            Assert.Empty(fx.Momentary.ListOpen());
            Assert.Empty(fx.Momentary.HealthWarnings());
        }
        finally { await fx.Momentary.StopAsync(CancellationToken.None); }
    }

    [Fact]
    public async Task PulseDelayedSixteenSecondsDoesNotReactivateEndedLeaseAndCompensatesRelease()
    {
        await using var fx = await LateFixture.CreateAsync(devices: 1, tagsPerDevice: 1);
        var tag = fx.Tags[0];
        fx.Collector.PressDelayMs = 16_000; // 超过 15 秒按下超时（默认 StartTimeout）
        fx.Collector.ReleaseDelayMs = 5;
        fx.Momentary.SweepIntervalForTest = TimeSpan.FromMilliseconds(20);
        await fx.Momentary.StartAsync(CancellationToken.None);
        try
        {
            var leaseId = Guid.NewGuid();
            var pulseTask = fx.Momentary.PulseAsync(tag.Id, 1, 0, 500, Operator, "16s", leaseId, false, default);
            await fx.Collector.WaitForPressStartedAsync(tag.Id, TimeSpan.FromSeconds(3));

            // 15 秒按下超时后看门狗必须先写出一次释放并终止旧租约，此时按下响应仍未返回。
            await fx.Collector.WaitForReleaseCountAsync(tag.Id, 1, TimeSpan.FromSeconds(18));
            Assert.False(pulseTask.IsCompleted, "16 秒才返回的按下响应不应在超时释放前完成");
            await WaitForDbAsync(async () => await fx.CountLeaseRowsAsync() == 0,
                TimeSpan.FromSeconds(2), "等待超时释放后旧租约行清除");
            await WaitForAsync(() => fx.Momentary.ListOpen().Count == 0, TimeSpan.FromSeconds(2), "等待超时释放后保持列表清空");

            var pulse = await pulseTask.WaitAsync(TimeSpan.FromSeconds(6));
            Assert.True(pulse.Result.Success, pulse.Result.Message);
            Assert.Contains("按下响应迟到", pulse.Result.Message);
            Assert.Contains("原租约已终止", pulse.Result.Message);
            Assert.Contains("已核对并补写释放值", pulse.Result.Message);
            Assert.Equal(leaseId, pulse.LeaseId);

            // 迟到成功响应必须使用新编号/新代次补写一次释放，且绝不把旧租约重新激活为 Active。
            await fx.Collector.WaitForReleaseCountAsync(tag.Id, 2, TimeSpan.FromSeconds(3));
            // 释放写入完成先于运行库行删除（服务先移除活动租约、随后删除行），等待行清零再断言。
            await WaitForDbAsync(async () => await fx.CountLeaseRowsAsync() == 0,
                TimeSpan.FromSeconds(2), "等待迟到补偿释放后租约行清除");
            Assert.Equal(0, await fx.CountLeaseRowsAsync());
            Assert.Empty(fx.Momentary.ListOpen());
            Assert.Empty(await fx.Momentary.ListPersistedAsync());
            Assert.DoesNotContain(fx.Momentary.ListOpen(), x => x.Id == leaseId);

            // 等待超过 500ms 脉冲宽度，确认没有因迟到响应重新激活而追加第三次释放。
            await Task.Delay(800);
            var writes = fx.Collector.WritesForTag(tag.Id);
            Assert.Equal([1d, 0d, 0d], writes.Select(x => x.Value).ToArray());
            Assert.All(writes, x => Assert.True(x.Success));
            Assert.True(writes[1].CompletedTs - writes[0].StartedTs >= 14_500,
                $"看门狗未按 15 秒按下超时释放：{writes[1].CompletedTs - writes[0].StartedTs}ms");
            Assert.True(writes[0].CompletedTs >= writes[1].CompletedTs, "迟到按下响应应在超时释放之后完成");
            Assert.True(writes[2].CompletedTs >= writes[0].CompletedTs, "补偿释放应在迟到按下响应返回后执行");
            Assert.Equal(0, await fx.CountLeaseRowsAsync());
            Assert.Empty(fx.Momentary.ListOpen());
        }
        finally { await fx.Momentary.StopAsync(CancellationToken.None); }
    }

    [Fact]
    public async Task LateSuccessWhileTimeoutReleaseInFlightChainsExtraReleaseAndNeverReactivates()
    {
        await using var fx = await LateFixture.CreateAsync(devices: 1, tagsPerDevice: 1);
        var tag = fx.Tags[0];
        fx.Collector.PressDelayMs = 1400;
        fx.Collector.ReleaseDelayMs = 1500; // 释放响应慢，确保按下响应返回时超时释放仍在途
        fx.Momentary.SweepIntervalForTest = TimeSpan.FromMilliseconds(10);
        // 按下超时留出足够余量完成点前检查与按下写入进入模拟器，确保先有按下写入再触发超时释放。
        fx.Momentary.StartTimeoutForTest = TimeSpan.FromMilliseconds(1000);
        fx.Momentary.ReleaseAttemptTimeoutForTest = TimeSpan.FromSeconds(5);
        await fx.Momentary.StartAsync(CancellationToken.None);
        try
        {
            var leaseId = Guid.NewGuid();
            var pulseTask = fx.Momentary.PulseAsync(tag.Id, 1, 0, 120, Operator, "inflight", leaseId, false, default);

            var pulse = await pulseTask.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(pulse.Result.Success, pulse.Result.Message);
            Assert.Contains("迟到", pulse.Result.Message);
            Assert.Contains("已核对并补写释放值", pulse.Result.Message);

            // 超时释放与迟到响应补写释放各一次；租约已结束且没有保持中记录。
            await fx.Collector.WaitForReleaseCountAsync(tag.Id, 2, TimeSpan.FromSeconds(3));
            var writes = fx.Collector.WritesForTag(tag.Id);
            Assert.Equal([1d, 0d, 0d], writes.Select(x => x.Value).ToArray());
            await WaitForDbAsync(async () => await fx.CountLeaseRowsAsync() == 0,
                TimeSpan.FromSeconds(2), "等待在途释放收口后租约行清除");
            Assert.Equal(0, await fx.CountLeaseRowsAsync());
            Assert.Empty(fx.Momentary.ListOpen());
            Assert.DoesNotContain(fx.Momentary.ListOpen(), x => x.Id == leaseId);

            // 等待超过脉冲宽度，确认未把已终止租约改回 Active 而再产生自动释放。
            await Task.Delay(350);
            Assert.Equal(2, fx.Collector.ReleaseWritesForTag(tag.Id).Count);
            Assert.Equal(0, await fx.CountLeaseRowsAsync());
            Assert.Empty(fx.Momentary.ListOpen());
        }
        finally { await fx.Momentary.StopAsync(CancellationToken.None); }
    }

    [Fact]
    public async Task ReleaseCommunicationDropKeepsUnfinishedLeaseRetriesAndShowsClearHint()
    {
        await using var fx = await LateFixture.CreateAsync(devices: 1, tagsPerDevice: 1);
        var tag = fx.Tags[0];
        fx.Collector.ReleaseDisconnected = true; // 释放已下发但通信中断，调用超时且结果未知
        fx.Momentary.SweepIntervalForTest = TimeSpan.FromMilliseconds(20);
        fx.Momentary.ReleaseAttemptTimeoutForTest = TimeSpan.FromMilliseconds(150);
        fx.Momentary.ReleaseRetryMsForTest = 100;

        var leaseId = Guid.NewGuid();
        var press = await fx.Momentary.PressAsync(tag.Id, 1, 0, 60_000, Operator, "disconnect", leaseId, false, default);
        Assert.True(press.Result.Success, press.Result.Message);

        var failed = await fx.Momentary.ReleaseAsync(leaseId, tag.Id, Operator, default);
        Assert.False(failed.Success, failed.Message);
        Assert.Equal(ReleaseStatus.ReleaseFailed, failed.Status);
        Assert.Contains("释放未完成", failed.Message);
        Assert.Contains("将自动重试", failed.Message);
        Assert.Contains("请核对现场", failed.Message);
        Assert.Contains("确认设备已停止后再操作", failed.Message);

        // 释放失败后租约与运行库行必须保留，并显示为正在重试。
        var persisted = Assert.Single(await fx.Momentary.ListPersistedAsync());
        Assert.Equal(leaseId, persisted.Id);
        Assert.True(persisted.ReleaseRetrying);
        var open = Assert.Single(fx.Momentary.ListOpen());
        Assert.Equal(leaseId, open.Id);
        Assert.True(open.ReleaseRetrying);
        Assert.Equal(1, await fx.CountLeaseRowsAsync());
        Assert.Equal(MomentaryLeaseState.Active, open.State);
        Assert.True(fx.Momentary.GetReleaseDiagnostics().Metrics.Failed >= 1);

        // 通信恢复后看门狗持续重试直至释放成功、租约收口并清除运行库行。
        fx.Collector.ReleaseDisconnected = false;
        await fx.Momentary.StartAsync(CancellationToken.None);
        try
        {
            await WaitForAsync(() => fx.Collector.ReleaseWritesForTag(tag.Id).Any(x => x.CompletedTs > 0 && x.Success),
                TimeSpan.FromSeconds(4), "等待恢复后的释放成功");
            await WaitForDbAsync(async () => await fx.CountLeaseRowsAsync() == 0,
                TimeSpan.FromSeconds(4), "等待失败租约行清除");
            await WaitForAsync(() => fx.Momentary.ListOpen().Count == 0, TimeSpan.FromSeconds(2), "等待保持列表清空");

            var releaseWrites = fx.Collector.ReleaseWritesForTag(tag.Id);
            Assert.True(releaseWrites.Count >= 2, $"释放应持续重试，实际尝试 {releaseWrites.Count} 次");
            Assert.Contains(releaseWrites, x => x.CompletedTs > 0 && x.Outcome == GatewayCommandOutcome.Unknown);
            Assert.Contains(releaseWrites, x => x.CompletedTs > 0 && x.Success && x.Outcome == GatewayCommandOutcome.Confirmed);
            // 每次真实重试使用不同的释放命令号，避免同号去重导致重试无效。
            var retryIds = releaseWrites.Where(x => x.RequestId is not null).Select(x => x.RequestId).ToList();
            Assert.Equal(retryIds.Count, retryIds.Distinct().Count());
            Assert.Empty(await fx.Momentary.ListPersistedAsync());
            Assert.Empty(fx.Momentary.HealthWarnings());
        }
        finally { await fx.Momentary.StopAsync(CancellationToken.None); }
    }

    [Fact]
    public async Task RestartRecoversPersistedLeaseAndRetriesAfterTemporaryCommunicationDrop()
    {
        await using var fx = await LateFixture.CreateAsync(devices: 1, tagsPerDevice: 1);
        var tag = fx.Tags[0];
        var leaseId = Guid.NewGuid();
        await using (var db = fx.Runtime.CreateDbContext())
        {
            var now = ScadaTime.NowMs();
            var row = new MomentaryLease
            {
                Id = leaseId, TagId = tag.Id, ReleaseValue = 0, UserName = Operator.UserName, Source = "crash",
                Kind = MomentaryLeaseKind.Pulse, State = MomentaryLeaseState.Active, ReleaseId = Guid.NewGuid(),
                CreatedTs = now, StartDeadlineTs = now + 15_000, ExpiresTs = now + 30_000
            };
            MomentaryReleaseTarget.FromTag(tag)!.CopyTo(row);
            db.MomentaryLeases.Add(row);
            await db.SaveChangesAsync();
        }

        fx.Collector.ReleaseDisconnected = true;
        fx.Momentary.SweepIntervalForTest = TimeSpan.FromMilliseconds(20);
        fx.Momentary.ReleaseAttemptTimeoutForTest = TimeSpan.FromMilliseconds(150);
        fx.Momentary.RecoveryRetryMsForTest = 100;
        await fx.Momentary.StartAsync(CancellationToken.None);
        try
        {
            await fx.Collector.WaitForCompletedReleaseCountAsync(tag.Id, 1, TimeSpan.FromSeconds(3));
            Assert.Equal(1, await fx.CountLeaseRowsAsync());
            var persisted = Assert.Single(await fx.Momentary.ListPersistedAsync());
            Assert.Equal(leaseId, persisted.Id);
            Assert.True(persisted.ReleaseRetrying);

            fx.Collector.ReleaseDisconnected = false;
            await WaitForAsync(() => fx.Collector.ReleaseWritesForTag(tag.Id).Any(x => x.CompletedTs > 0 && x.Success),
                TimeSpan.FromSeconds(4), "等待重启恢复释放成功");
            await WaitForDbAsync(async () => await fx.CountLeaseRowsAsync() == 0,
                TimeSpan.FromSeconds(4), "等待遗留租约行清除");
            await WaitForAsync(() => fx.Momentary.ListOpen().Count == 0, TimeSpan.FromSeconds(2), "等待恢复租约收口");

            var releaseWrites = fx.Collector.ReleaseWritesForTag(tag.Id);
            Assert.True(releaseWrites.Count >= 2, $"恢复释放应持续重试，实际尝试 {releaseWrites.Count} 次");
            Assert.True(releaseWrites[^1].Success);
            Assert.True(fx.Momentary.GetReleaseDiagnostics().Metrics.EnqueuedRecovery >= 1);
            Assert.Empty(await fx.Momentary.ListPersistedAsync());
            Assert.Empty(fx.Momentary.HealthWarnings());
        }
        finally { await fx.Momentary.StopAsync(CancellationToken.None); }
    }

    [Fact]
    public async Task ThousandRandomDelayPulsesLeaveZeroUntrackedActiveLeases()
    {
        await using var fx = await LateFixture.CreateAsync(devices: 1, tagsPerDevice: 2);
        // 串行点动 1000 次，每次按下/释放响应延迟与脉冲宽度随机变化；直接驱动 SweepAsync 避免测试受系统计时器粒度影响。
        fx.Collector.DelaySelector = _ => Random.Shared.Next(0, 9);
        fx.Momentary.StartTimeoutForTest = TimeSpan.FromSeconds(5);
        fx.Momentary.ReleaseAttemptTimeoutForTest = TimeSpan.FromSeconds(2);
        fx.Momentary.ReleaseRetryMsForTest = 50;
        try
        {
            const int total = 1000;
            var tags = fx.Tags;
            var counts = new int[tags.Count];
            for (var i = 0; i < total; i++)
            {
                var tagIndex = Random.Shared.Next(tags.Count);
                var tag = tags[tagIndex];
                var pulseMs = Random.Shared.Next(1, 6);
                var deadline = DateTime.UtcNow.AddSeconds(15);
                while (true)
                {
                    var pulse = await fx.Momentary.PulseAsync(tag.Id, 1, 0, pulseMs, Operator, "random-delay", Guid.NewGuid(), false, default);
                    if (pulse.Result.Success) break;
                    // 上一脉冲释放已写入现场但租约收口尚在删除运行库行：稍后重试下一次按下，不产生额外写入。
                    if (!pulse.Result.Message.Contains("旧点动租约") && !pulse.Result.Message.Contains("另一次点动保持"))
                        Assert.Fail($"第 {i} 次点动失败：{pulse.Result.Message}");
                    if (DateTime.UtcNow >= deadline) Assert.Fail($"第 {i} 次点动等待租约收口超时：{pulse.Result.Message}");
                    SpinDelay(1, CancellationToken.None);
                }
                counts[tagIndex]++;
                SpinDelay(pulseMs, CancellationToken.None);
                await fx.Momentary.SweepAsync();
                await fx.Scheduler.WaitForIdleAsync(TimeSpan.FromSeconds(15));
                Assert.True(fx.Collector.CompletedReleaseCountForTag(tag.Id) >= counts[tagIndex],
                    $"测点 {tag.Id} 第 {counts[tagIndex]} 次脉冲释放未完成");
            }

            await WaitForDbAsync(async () => await fx.CountLeaseRowsAsync() == 0, TimeSpan.FromSeconds(10), "等待全部租约行清除");
            await WaitForAsync(() => fx.Momentary.ListOpen().Count == 0 && fx.Momentary.GetReleaseDiagnostics().PendingTags == 0
                && fx.Momentary.GetReleaseDiagnostics().RunningNormal == 0, TimeSpan.FromSeconds(10), "等待调度器与活动租约清零");
            await WaitForAsync(() => fx.Momentary.GetReleaseDiagnostics().Metrics.Succeeded >= total, TimeSpan.FromSeconds(10), "等待释放统计收口");

            Assert.Equal(total, counts.Sum());
            Assert.Equal(total, fx.Collector.TotalCompletedPressWrites);
            Assert.Equal(total, fx.Collector.TotalCompletedReleaseWrites);
            Assert.All(fx.Collector.CompletedWrites, x => Assert.True(x.Success));
            Assert.Equal(0, await fx.CountLeaseRowsAsync());
            Assert.Empty(await fx.Momentary.ListPersistedAsync());
            Assert.Empty(fx.Momentary.ListOpen());
            Assert.Empty(fx.Momentary.HealthWarnings());
            var diagnostics = fx.Momentary.GetReleaseDiagnostics();
            Assert.Equal(0, diagnostics.PendingTags);
            Assert.Equal(0, diagnostics.RunningNormal);
            Assert.Equal(0, diagnostics.Metrics.Failed);
            Assert.Equal(total, diagnostics.Metrics.Succeeded);
        }
        finally { await fx.Momentary.StopAsync(CancellationToken.None); }
    }

    private static async Task WaitForAsync(Func<bool> condition, TimeSpan timeout, string because)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline) throw new TimeoutException(because);
            await Task.Delay(10);
        }
    }

    private static async Task WaitForDbAsync(Func<Task<bool>> condition, TimeSpan timeout, string because)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!await condition())
        {
            if (DateTime.UtcNow >= deadline) throw new TimeoutException(because);
            await Task.Delay(10);
        }
    }

    private static void SpinDelay(int delayMs, CancellationToken ct)
    {
        if (delayMs <= 0) return;
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < delayMs)
        {
            ct.ThrowIfCancellationRequested();
            Thread.SpinWait(50);
        }
    }

    private sealed class WriteRecord(int deviceId, int tagId, double value, Guid? requestId, long startedTs)
    {
        public int DeviceId { get; } = deviceId;
        public int TagId { get; } = tagId;
        public double Value { get; } = value;
        public Guid? RequestId { get; } = requestId;
        public long StartedTs { get; } = startedTs;
        public long CompletedTs { get; set; }
        public bool Success { get; set; }
        public GatewayCommandOutcome Outcome { get; set; }
        public WriteRecord Clone() => new(DeviceId, TagId, Value, RequestId, StartedTs)
        {
            CompletedTs = CompletedTs, Success = Success, Outcome = Outcome
        };
    }

    // 可注入按下延迟、释放延迟、通信断开（调用挂起直至超时）、离线未发送的可控模拟 PLC。
    private sealed class InjectableCollector : ICollectorControl
    {
        private readonly object _gate = new();
        private readonly List<WriteRecord> _writes = [];
        private TaskCompletionSource _completedSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int PressDelayMs { get; set; }
        public int ReleaseDelayMs { get; set; }
        public bool ReleaseDisconnected { get; set; }
        public bool ReleaseNotSent { get; set; }
        public Func<double, int>? DelaySelector { get; set; }

        public IReadOnlyList<WriteRecord> CompletedWrites
        {
            get { lock (_gate) return _writes.Where(x => x.CompletedTs > 0).Select(x => x.Clone()).ToArray(); }
        }

        public int TotalCompletedPressWrites
        {
            get { lock (_gate) return _writes.Count(x => x.Value != 0 && x.CompletedTs > 0); }
        }

        public int TotalCompletedReleaseWrites
        {
            get { lock (_gate) return _writes.Count(x => x.Value == 0 && x.CompletedTs > 0); }
        }

        public IReadOnlyList<WriteRecord> WritesForTag(int tagId)
        {
            lock (_gate) return _writes.Where(x => x.TagId == tagId).Select(x => x.Clone()).ToArray();
        }

        public int CompletedReleaseCountForTag(int tagId)
        {
            lock (_gate) return _writes.Count(x => x.TagId == tagId && x.Value == 0 && x.CompletedTs > 0);
        }

        public IReadOnlyList<WriteRecord> ReleaseWritesForTag(int tagId) =>
            WritesForTag(tagId).Where(x => x.Value == 0).ToArray();

        public Task WaitForPressStartedAsync(int tagId, TimeSpan timeout) =>
            WaitForAsync(() => WritesForTag(tagId).Any(x => x.Value != 0), timeout, "等待按下写入进入模拟器");

        public async Task WaitForCompletedReleaseCountAsync(int tagId, int count, TimeSpan timeout)
        {
            var deadline = DateTime.UtcNow + timeout;
            while (true)
            {
                Task signal;
                lock (_gate)
                {
                    if (_writes.Count(x => x.TagId == tagId && x.Value == 0 && x.CompletedTs > 0) >= count) return;
                    signal = _completedSignal.Task;
                }
                var remaining = deadline - DateTime.UtcNow;
                if (remaining <= TimeSpan.Zero) throw new TimeoutException($"等待测点 {tagId} 完成第 {count} 次释放写入");
                await signal.WaitAsync(remaining);
            }
        }

        public Task WaitForReleaseCountAsync(int tagId, int count, TimeSpan timeout) =>
            WaitForCompletedReleaseCountAsync(tagId, count, timeout);

        public IReadOnlyList<CollectorDeviceStatus> GetStatuses() => [];
        public void RequestReload() { }
        public Task<IReadOnlyList<TagValue>> ReadAsync(int deviceId, IReadOnlyList<int> tagIds, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<TagValue>>([]);

        public Task<CommandExecutionResult> WriteAsync(int deviceId, Tag tag, double value, CancellationToken cancellationToken = default) =>
            ExecuteWriteAsync(deviceId, tag, value, null, cancellationToken);

        public Task<CommandExecutionResult> WriteIdentifiedAsync(int deviceId, Tag tag, double value, CollectorCommandContext context, CancellationToken cancellationToken = default) =>
            ExecuteWriteAsync(deviceId, tag, value, context.RequestId, cancellationToken);

        private async Task<CommandExecutionResult> ExecuteWriteAsync(int deviceId, Tag tag, double value, Guid? requestId, CancellationToken cancellationToken)
        {
            var record = new WriteRecord(deviceId, tag.Id, value, requestId, ScadaTime.NowMs());
            int delayMs;
            bool disconnected;
            bool notSent;
            lock (_gate)
            {
                _writes.Add(record);
                delayMs = DelaySelector?.Invoke(value) ?? (value == 0 ? ReleaseDelayMs : PressDelayMs);
                disconnected = value == 0 && ReleaseDisconnected;
                notSent = value == 0 && ReleaseNotSent;
            }

            CommandExecutionResult result = new(false, "未执行", Outcome: GatewayCommandOutcome.Failed);
            try
            {
                if (notSent)
                    result = new CommandExecutionResult(false, "设备离线", Outcome: GatewayCommandOutcome.NotSent);
                else if (disconnected)
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                    result = new CommandExecutionResult(true, "ok", value);
                }
                else
                {
                    if (delayMs > 0)
                    {
                        // 随机延迟用短自旋实现，避免小延迟被 Windows 计时器粒度放大；长延迟仍由 Task.Delay 承担。
                        if (DelaySelector is not null && delayMs <= 20) SpinDelay(delayMs, cancellationToken);
                        else await Task.Delay(delayMs, cancellationToken);
                    }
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
                TaskCompletionSource signal;
                lock (_gate)
                {
                    record.CompletedTs = ScadaTime.NowMs();
                    record.Success = result.Success;
                    record.Outcome = result.Outcome ?? (result.Success ? GatewayCommandOutcome.Confirmed : GatewayCommandOutcome.Failed);
                    signal = _completedSignal;
                    _completedSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                }
                signal.TrySetResult();
            }
            return result;
        }
    }

    // 测试库关闭 fsync/使用内存回滚日志，避免 1000 次故障注入测试被测试机磁盘刷盘速度拖慢。
    private sealed class SqliteFastPragmaInterceptor : DbConnectionInterceptor
    {
        public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData) => Apply(connection);

        public override Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            Apply(connection);
            return Task.CompletedTask;
        }

        private static void Apply(DbConnection connection)
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "PRAGMA synchronous=OFF; PRAGMA temp_store=MEMORY;";
            cmd.ExecuteNonQuery();
        }
    }

    private sealed class ConfigFactory(string dbPath) : IDbContextFactory<ConfigDbContext>
    {
        private static readonly SqliteFastPragmaInterceptor Pragmas = new();
        private readonly DbContextOptions<ConfigDbContext> _options = new DbContextOptionsBuilder<ConfigDbContext>()
            .UseSqlite($"Data Source={dbPath};Pooling=False;Default Timeout=30")
            .AddInterceptors(Pragmas).Options;

        public ConfigDbContext CreateDbContext() => new(_options);
        public Task<ConfigDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
    }

    private sealed class RuntimeFactory(string dbPath) : IDbContextFactory<RuntimeDbContext>
    {
        private static readonly SqliteFastPragmaInterceptor Pragmas = new();
        private readonly DbContextOptions<RuntimeDbContext> _options = new DbContextOptionsBuilder<RuntimeDbContext>()
            .UseSqlite($"Data Source={dbPath};Pooling=False;Default Timeout=30")
            .AddInterceptors(Pragmas).Options;

        public RuntimeDbContext CreateDbContext() => new(_options);
        public Task<RuntimeDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
    }

    private sealed class LateFixture : IAsyncDisposable
    {
        public required string Root { get; init; }
        public required IDbContextFactory<RuntimeDbContext> Runtime { get; init; }
        public required InjectableCollector Collector { get; init; }
        public required List<Tag> Tags { get; init; }
        public required MomentaryReleaseScheduler Scheduler { get; init; }
        public required MomentaryControlService Momentary { get; init; }

        public static async Task<LateFixture> CreateAsync(int devices, int tagsPerDevice)
        {
            var root = Path.Combine(Path.GetTempPath(), "scada-momentary-late-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var configPath = Path.Combine(root, "config.db");
            var configFactory = new ConfigFactory(configPath);
            var deviceList = new List<Device>();
            var tags = new List<Tag>();
            await using (var db = configFactory.CreateDbContext())
            {
                await db.Database.MigrateAsync();
                db.Users.Add(new User { Id = 1, UserName = "op", Role = UserRole.Operator, Enabled = true });
                await db.SaveChangesAsync();
                for (var d = 1; d <= devices; d++)
                    deviceList.Add(new Device { Name = $"PLC-{d}", Enabled = true, AreaId = Area.DefaultId });
                db.Devices.AddRange(deviceList);
                await db.SaveChangesAsync();
                var address = 100;
                var controlPoints = new List<ControlPoint>();
                foreach (var device in deviceList)
                for (var t = 1; t <= tagsPerDevice; t++)
                {
                    var tag = new Tag { Name = $"jog-{device.Id}-{t}", DeviceId = device.Id, DataType = TagDataType.UInt16, Writable = true, Address = address++, Scale = 1 };
                    tags.Add(tag);
                }
                db.Tags.AddRange(tags);
                await db.SaveChangesAsync();
                foreach (var tag in tags) controlPoints.Add(new ControlPoint { TagId = tag.Id, RequireConfirm = false });
                db.ControlPoints.AddRange(controlPoints);
                await db.SaveChangesAsync();
            }

            var runtimePath = Path.Combine(root, "runtime.db");
            var runtime = new RuntimeFactory(runtimePath);
            await using (var db = runtime.CreateDbContext())
                await db.Database.MigrateAsync();
            foreach (var path in new[] { configPath, runtimePath })
            {
                await using var wal = new SqliteConnection($"Data Source={path};Pooling=False");
                await wal.OpenAsync();
                await using var cmd = wal.CreateCommand();
                cmd.CommandText = "PRAGMA journal_mode=WAL;";
                await cmd.ExecuteScalarAsync();
            }

            var snapshot = new ConfigSnapshot(configFactory);
            await snapshot.ReloadAsync();
            var cache = new RealtimeCache();
            var collector = new InjectableCollector();
            var commands = new ControlCommandService(
                snapshot, collector, cache, configFactory, runtime, NullLogger<ControlCommandService>.Instance,
                Options.Create(new ScadaSettings { ControlRequireConfirmByDefault = false }), role: new StandaloneNodeRole());
            var scheduler = new MomentaryReleaseScheduler();
            var momentary = new MomentaryControlService(commands, runtime, NullLogger<MomentaryControlService>.Instance, scheduler);
            return new LateFixture { Root = root, Runtime = runtime, Collector = collector, Tags = tags, Scheduler = scheduler, Momentary = momentary };
        }

        public async Task<int> CountLeaseRowsAsync()
        {
            await using var db = await Runtime.CreateDbContextAsync();
            return await db.MomentaryLeases.CountAsync();
        }

        public async Task<int> CountLeaseRowsForTagAsync(int tagId)
        {
            await using var db = await Runtime.CreateDbContextAsync();
            return await db.MomentaryLeases.CountAsync(x => x.TagId == tagId);
        }

        public async ValueTask DisposeAsync()
        {
            Momentary.Dispose();
            SqliteConnection.ClearAllPools();
            try { if (Directory.Exists(Root)) Directory.Delete(Root, true); } catch { /* 句柄释放失败不影响断言 */ }
        }
    }
}
