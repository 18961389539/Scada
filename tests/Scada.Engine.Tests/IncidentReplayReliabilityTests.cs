using Microsoft.Extensions.Options;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Engine.IncidentReplay;
using Scada.Engine.Realtime;

namespace Scada.Engine.Tests;

/// <summary>
/// 故障录制可靠性验收测试：
/// - 只允许单一服务封存/保存，录制器后台循环只维护缓冲；
/// - 待保存队列持久化、保存失败自动重试、异常重启恢复、状态查询；
/// - 1000 次连续有效录制零丢失且每次只生成一个故障包；
/// - 真实后台服务双定时循环顺序覆盖。
/// </summary>
public sealed class IncidentReplayReliabilityTests
{
    private const long T0 = 1_800_500_000_000L;

    private static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "scada-incident-reliability-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static IncidentOptions FastOptions() => new()
    {
        PreRollSeconds = 1,
        PostRollSeconds = 1,
        TriggerCooldownSeconds = 0,
        MaxSamples = 200_000,
        GapIntervalFactor = 3,
        PendingRetryIntervalMs = 100,
        RecorderMaintenanceMs = 30,
        TriggerPollMs = 200
    };

    private static IncidentRecorder CreateRecorder(IncidentOptions options, Func<long> clock, IRealtimeBus? bus = null) =>
        new(bus ?? new RealtimeBus(), Options.Create(options), null, clock);

    private static IncidentTriggerService CreateService(
        IncidentRecorder recorder, IncidentSnapshotStore store, IncidentOptions options, Func<long> clock) =>
        new(recorder, new IncidentTimelineService(siteName: "可靠性验收"), store,
            new IncidentReplayService(store, options), Options.Create(options),
            runtime: null, logger: null, clock: clock);

    private static void Feed(IncidentRecorder recorder, long from, long to, int stepMs, params int[] tagIds)
    {
        for (var ts = from; ts <= to; ts += stepMs)
            foreach (var tagId in tagIds)
                recorder.Publish(new IncidentSample(ts, tagId, tagId * 10 + (ts - from) / 100.0,
                    TagQuality.Good, null, false, "test-plc", ts));
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition, int timeoutMs)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (await condition()) return;
            await Task.Delay(25);
        }
        Assert.True(await condition(), $"Condition not met within {timeoutMs}ms");
    }

    [Fact]
    public async Task ThousandConsecutiveRecordings_ZeroLostPackages_ExactlyOnePackageEach()
    {
        var dir = NewTempDir();
        try
        {
            var options = FastOptions();
            long now = T0;
            var recorder = CreateRecorder(options, () => now);
            var store = new IncidentSnapshotStore(dir);
            var trigger = CreateService(recorder, store, options, () => now);

            const int total = 1000;
            for (var i = 0; i < total; i++)
            {
                now = T0 + i * 10_000L;
                Feed(recorder, now - 1000, now, 250, 1, 2);
                var accepted = trigger.TriggerManual($"连续故障 #{i}", "验收员");
                Assert.NotNull(accepted);
                Assert.Equal(IncidentTaskStatuses.Recording, accepted!.Status);
                Assert.StartsWith("cap-", accepted.CaptureId);
                Feed(recorder, now + 250, now + 1000, 250, 1, 2);

                now += 1000;
                recorder.Maintain(now);
                var saved = await trigger.AdvanceAsync();
                Assert.Single(saved);
            }

            var manifests = await store.ListAsync();
            Assert.Equal(total, manifests.Count);
            Assert.Equal(total, manifests.Select(x => x.Id).Distinct(StringComparer.Ordinal).Count());
            var byReason = manifests.GroupBy(x => x.Trigger.Reason, StringComparer.Ordinal).ToArray();
            Assert.Equal(total, byReason.Length);
            Assert.All(byReason, g => Assert.Single(g));

            var overview = await trigger.QueryTasksAsync(limit: 5000);
            Assert.Equal(total, overview.Total);
            Assert.Equal(total, overview.Saved);
            Assert.Equal(0, overview.Recording);
            Assert.Equal(0, overview.PendingSave);
            Assert.Equal(0, overview.Interrupted);
            Assert.Equal(total, overview.Tasks.Select(x => x.IncidentId).Distinct(StringComparer.Ordinal).Count());

            var pendingDir = Path.Combine(store.Root, ".tasks", "pending");
            Assert.True(!Directory.Exists(pendingDir) || !Directory.EnumerateFiles(pendingDir, "*.json").Any());
            Assert.Equal(0, recorder.ActiveCaptures);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task DiskWriteFailureKeepsPendingTask_RetriesAutomatically_AndRecoversAfterDiskReturns()
    {
        var dir = NewTempDir();
        try
        {
            var options = FastOptions();
            long now = T0;
            var recorder = CreateRecorder(options, () => now);
            var store = new IncidentSnapshotStore(dir);
            var trigger = CreateService(recorder, store, options, () => now);

            // 用普通文件占住故障包暂存目录，模拟磁盘写入失败（真实文件系统异常路径）。
            var blocker = Path.Combine(store.Root, ".staging");
            await File.WriteAllTextAsync(blocker, "simulated-disk-failure");

            Feed(recorder, T0 - 1000, T0, 200, 1);
            var accepted = trigger.TriggerManual("磁盘写入失败演练", "验收员")!;
            Feed(recorder, T0 + 200, T0 + 1000, 200, 1);
            now = T0 + 1000;

            var first = await trigger.AdvanceAsync();
            Assert.Empty(first);
            Assert.Empty(await store.ListAsync());

            var pendingTask = await trigger.GetTaskAsync(accepted.CaptureId);
            Assert.NotNull(pendingTask);
            Assert.Equal(IncidentTaskStatuses.PendingSave, pendingTask!.Status);
            Assert.True(pendingTask.Attempts >= 1);
            Assert.False(string.IsNullOrWhiteSpace(pendingTask.LastError));
            Assert.False(string.IsNullOrWhiteSpace(pendingTask.IncidentId));
            Assert.True(pendingTask.NextRetryTs > now);
            Assert.Equal(1, (await trigger.QueryTasksAsync()).PendingSave);

            // 待保存原始捕获已经落盘，重试间隔未到时不重复尝试。
            var pendingDir = Path.Combine(store.Root, ".tasks", "pending");
            Assert.Single(Directory.GetFiles(pendingDir, "*.json"));
            Assert.Empty(await trigger.AdvanceAsync());
            Assert.Equal(pendingTask.Attempts, (await trigger.GetTaskAsync(accepted.CaptureId))!.Attempts);

            // 磁盘恢复后自动重试成功，故障包只生成一份。
            File.Delete(blocker);
            now += 5000;
            var recovered = await trigger.AdvanceAsync();
            var manifest = Assert.Single(recovered);
            Assert.Equal(pendingTask.IncidentId, manifest.Id);
            Assert.Single(await store.ListAsync());

            var savedTask = await trigger.GetTaskAsync(accepted.CaptureId);
            Assert.Equal(IncidentTaskStatuses.Saved, savedTask!.Status);
            Assert.Equal(manifest.Id, savedTask.IncidentId);
            Assert.NotNull(savedTask.SavedTs);
            Assert.Null(savedTask.LastError);
            Assert.Null(savedTask.NextRetryTs);
            Assert.True(savedTask.Attempts >= 1);
            Assert.Empty(Directory.GetFiles(pendingDir, "*.json"));
            Assert.Equal(1, (await trigger.QueryTasksAsync()).Saved);

            // 再次推进不会重复生成故障包。
            Assert.Empty(await trigger.AdvanceAsync());
            Assert.Single(await store.ListAsync());

            var replay = new IncidentReplayService(store, options);
            var package = await replay.LoadAsync(manifest.Id, default);
            Assert.Equal(11, package.Samples.Count);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task ServiceRestart_RecoversPendingQueue_MarksInterruptedRecording_AndNeverDuplicatesSavedPackage()
    {
        var dir = NewTempDir();
        try
        {
            var options = FastOptions();
            long now = T0;
            var recorder1 = CreateRecorder(options, () => now);
            var store = new IncidentSnapshotStore(dir);
            var service1 = CreateService(recorder1, store, options, () => now);

            // 第一段：录制到窗口结束后磁盘写入失败，形成状态为 pending-save 的待保存任务。
            var blocker = Path.Combine(store.Root, ".staging");
            await File.WriteAllTextAsync(blocker, "simulated-disk-failure");
            Feed(recorder1, T0 - 1000, T0, 200, 1);
            var pendingAccepted = service1.TriggerManual("重启前已封存待保存", "验收员")!;
            Feed(recorder1, T0 + 200, T0 + 1000, 200, 1);
            now = T0 + 1000;
            Assert.Empty(await service1.AdvanceAsync());
            var beforeRestart = await service1.QueryTasksAsync(limit: 100);
            Assert.Contains(beforeRestart.Tasks, x => x.CaptureId == pendingAccepted.CaptureId && x.Status == IncidentTaskStatuses.PendingSave);

            // 第二段：另起一次录制，窗口尚未结束（服务异常退出时仍处于 recording）。
            now = T0 + 1500;
            Feed(recorder1, now - 1000, now, 200, 2);
            var interruptedAccepted = service1.TriggerManual("异常重启时仍在录制", "验收员")!;
            Feed(recorder1, now + 200, now + 400, 200, 2);
            Assert.Equal(IncidentTaskStatuses.Recording, (await service1.GetTaskAsync(interruptedAccepted.CaptureId))!.Status);

            // 模拟异常重启：同一历史目录，新进程/新录制器（内存状态全部丢失），磁盘恢复。
            File.Delete(blocker);
            var restartedNow = T0 + 10_000;
            var recorder2 = CreateRecorder(options, () => restartedNow);
            var service2 = CreateService(recorder2, store, options, () => restartedNow);

            var recovered = await service2.AdvanceAsync();
            var savedManifest = Assert.Single(recovered);
            var savedTask = await service2.GetTaskAsync(pendingAccepted.CaptureId);
            Assert.Equal(IncidentTaskStatuses.Saved, savedTask!.Status);
            Assert.Equal(savedManifest.Id, savedTask.IncidentId);

            var oldTask = await service2.GetTaskAsync(interruptedAccepted.CaptureId);
            Assert.NotNull(oldTask);
            Assert.Equal(IncidentTaskStatuses.Interrupted, oldTask!.Status);
            Assert.False(string.IsNullOrWhiteSpace(oldTask.LastError));
            Assert.Single(await store.ListAsync());

            // 模拟“故障包已保存但待保存文件未来得及确认/删除”的崩溃窗口：按确定性编号幂等收口，不生成第二个包。
            var captureId = "cap-recovery-idempotency";
            var incidentId = IncidentSnapshotStore.NewIdForCapture(T0, captureId);
            var data = new IncidentCaptureData(
                new IncidentTrigger(IncidentTriggerKinds.Manual, T0, "已保存未确认", "验收员"),
                T0 - 1000, T0 + 1000,
                [new IncidentSample(T0, 1, 1, TagQuality.Good)],
                [], new IncidentPrecision(), captureId);
            await service2.CompleteCaptureAsync(data, incidentId);
            var taskStore = new IncidentTaskStore(Path.Combine(store.Root, ".tasks"));
            taskStore.MarkPending(captureId, incidentId, data, T0 + 1000);
            taskStore.SavePending(new IncidentPendingCapture(captureId, incidentId, data, 1, "simulated crash before ack", null, T0 + 1000));

            var service3 = CreateService(CreateRecorder(options, () => T0 + 20_000), store, options, () => T0 + 20_000);
            var afterCrashWindow = await service3.AdvanceAsync();
            var idempotent = Assert.Single(afterCrashWindow);
            Assert.Equal(incidentId, idempotent.Id);
            Assert.Equal(2, (await store.ListAsync()).Count);
            var ackTask = await service3.GetTaskAsync(captureId);
            Assert.Equal(IncidentTaskStatuses.Saved, ackTask!.Status);
            Assert.Equal(incidentId, ackTask.IncidentId);
            Assert.Empty(Directory.GetFiles(Path.Combine(store.Root, ".tasks", "pending"), "*.json"));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task RealBackgroundServices_RecorderTicksBeforeTriggerTick_KeepCaptureUntilSingleOwnerSeals()
    {
        var dir = NewTempDir();
        var options = new IncidentOptions
        {
            PreRollSeconds = 1,
            PostRollSeconds = 1,
            TriggerCooldownSeconds = 0,
            PendingRetryIntervalMs = 100,
            RecorderMaintenanceMs = 30,
            TriggerPollMs = 2000
        };
        long now = T0;
        Func<long> clock = () => Volatile.Read(ref now);
        var bus = new RealtimeBus(clock: clock);
        var recorder = new IncidentRecorder(bus, Options.Create(options), null, clock);
        var store = new IncidentSnapshotStore(dir);
        var replay = new IncidentReplayService(store, options);
        var trigger = new IncidentTriggerService(recorder, new IncidentTimelineService(siteName: "后台集成验收"),
            store, replay, Options.Create(options), runtime: null, logger: null, clock: clock);

        await recorder.StartAsync(CancellationToken.None);
        await trigger.StartAsync(CancellationToken.None);
        try
        {
            await Task.Delay(120);
            for (var ts = T0 - 1000; ts <= T0; ts += 200)
                bus.Publish(new TagValue(1, ts, TagQuality.Good, ts));
            await WaitUntilAsync(() => Task.FromResult(recorder.BufferedSamples >= 6), 3000);

            var accepted = trigger.TriggerManual("真实后台双循环顺序", "集成验收")!;
            Assert.Equal(IncidentTaskStatuses.Recording, accepted.Status);
            for (var ts = T0 + 200; ts <= T0 + 1000; ts += 200)
                bus.Publish(new TagValue(1, ts, TagQuality.Good, ts));
            await WaitUntilAsync(() => Task.FromResult(recorder.BufferedSamples >= 11), 3000);
            await Task.Delay(150);

            // 时钟推进到窗口结束之后：录制器 30ms 维护循环会先执行多次；
            // 旧实现中它会调用 Advance() 抢先封存并把捕获移出活动列表，触发服务的循环随后拿不到数据。
            Volatile.Write(ref now, T0 + 1000);
            await Task.Delay(450);

            Assert.Equal(1, recorder.ActiveCaptures);
            var during = await trigger.QueryTasksAsync();
            var recordingTask = Assert.Single(during.Tasks);
            Assert.Equal(accepted.CaptureId, recordingTask.CaptureId);
            Assert.Equal(IncidentTaskStatuses.Recording, recordingTask.Status);
            Assert.Empty(await store.ListAsync());

            // 触发服务的下一个真实周期（2000ms 定时器）负责封存、入队、保存；只生成一个故障包。
            await WaitUntilAsync(async () =>
            {
                var task = await trigger.GetTaskAsync(accepted.CaptureId);
                return task?.Status == IncidentTaskStatuses.Saved && (await store.ListAsync()).Count == 1;
            }, 6000);

            var manifest = Assert.Single(await store.ListAsync());
            Assert.Equal(IncidentTriggerKinds.Manual, manifest.Trigger.Kind);
            Assert.Equal(T0 - 1000, manifest.WindowFromTs);
            Assert.Equal(T0 + 1000, manifest.WindowToTs);
            Assert.True(manifest.SampleCount >= 11);
            var savedTask = await trigger.GetTaskAsync(accepted.CaptureId);
            Assert.Equal(IncidentTaskStatuses.Saved, savedTask!.Status);
            Assert.Equal(manifest.Id, savedTask.IncidentId);
            Assert.Equal(0, recorder.ActiveCaptures);

            // 再串行推进一次封存/保存，确认幂等且无重复故障包。
            Assert.Empty(await trigger.AdvanceAsync());
            Assert.Single(await store.ListAsync());
        }
        finally
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await trigger.StopAsync(cts.Token);
            await recorder.StopAsync(cts.Token);
            Directory.Delete(dir, true);
        }
    }
}