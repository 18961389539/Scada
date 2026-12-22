using System.Diagnostics;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Logging.Abstractions;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Engine.Realtime;

namespace Scada.Engine.Tests;

/// <summary>
/// 评审项 05：实时总线背压治理与容量配置的验收测试。
/// 覆盖容量可配置/默认值、分通道指标、阈值分级、同测点合并、拒收对账、5 秒内预警、恢复后积压下降、
/// 100 轮背压恢复内存稳定，以及旧配置缺省启动。
/// </summary>
public sealed class RealtimeBusBackpressureTests
{
    [Fact]
    public async Task DefaultsMatchHistoricalCapacitiesAndConfiguredCapacitiesDriveQueuesAndJournal()
    {
        Assert.Equal(20_000, RealtimeBus.SubscriberCapacity);
        Assert.Equal(100_000, RealtimeBus.HistoryCapacity);
        Assert.Equal(4_096, RealtimeBus.HistoryGapCapacity);
        Assert.Equal(65_536, RealtimeBus.EdgeJournalCapacity);
        Assert.Equal(4_096, RealtimeBus.HistoryDeferralCapacity);
        Assert.Equal(RealtimeBusCapacities.Default, new RealtimeBusCapacities(20_000, 100_000, 4_096, 65_536, 4_096));

        using (var defaults = new RealtimeBus())
        {
            using var uiLease = defaults.Subscribe("ui", out _);
            using var alarmLease = defaults.SubscribeAlarm(out _);
            using var historyLease = defaults.SubscribeHistory(out _);
            using var gapLease = defaults.SubscribeHistoryGaps(out _);
            Assert.Equal(20_000, ((IRealtimeSubscription)uiLease).Capacity);
            Assert.Equal(20_000, ((IRealtimeSubscription)alarmLease).Capacity);
            Assert.Equal(100_000, ((IRealtimeSubscription)historyLease).Capacity);
            Assert.Equal(4_096, ((IRealtimeSubscription)gapLease).Capacity);
            Assert.Equal(100_000 + 4_096, defaults.LaneMetrics(RealtimeLane.History).Capacity);
            Assert.Equal(65_536, defaults.LaneMetrics(RealtimeLane.Alarm).EdgeJournalCapacity);
        }

        var capacities = new RealtimeBusCapacities(Subscriber: 5, History: 7, HistoryGap: 2, EdgeJournal: 3, HistoryDeferral: 2);
        using var bus = new RealtimeBus(capacities, TimeSpan.FromSeconds(10));
        using var ui = bus.Subscribe("ui", out _);
        using var alarm = bus.SubscribeAlarm(out _);
        using var history = bus.SubscribeHistory(out _);
        using var gaps = bus.SubscribeHistoryGaps(out _);
        Assert.Equal(5, ((IRealtimeSubscription)ui).Capacity);
        Assert.Equal(5, ((IRealtimeSubscription)alarm).Capacity);
        Assert.Equal(7, ((IRealtimeSubscription)history).Capacity);
        Assert.Equal(2, ((IRealtimeSubscription)gaps).Capacity);
        // 历史通道容量 = 历史队列 7 + 缺口队列 2 + 延迟写入队列 2。
        Assert.Equal(11, bus.LaneMetrics(RealtimeLane.History).Capacity);

        for (var i = 0; i < 8; i++)
            bus.Publish(new TagValue(1, i, TagQuality.Good, i + 1));

        var uiMetrics = bus.LaneMetrics(RealtimeLane.Ui);
        Assert.Equal(5, uiMetrics.Depth);
        Assert.Equal(3, uiMetrics.Rejected);
        // 7 条进历史队列，第 8 条进入延迟写入队列等待历史侧补入。
        Assert.Equal(8, bus.LaneMetrics(RealtimeLane.History).Depth);
        Assert.Equal(0, bus.HistoryRejected);

        var alarmMetrics = bus.LaneMetrics(RealtimeLane.Alarm);
        Assert.Equal(5, alarmMetrics.Depth);
        Assert.Equal(3, alarmMetrics.Rejected);
        Assert.Equal(3, alarmMetrics.EdgeJournalCapacity);
        Assert.Equal(3, alarmMetrics.EdgeJournalDepth);
        Assert.Equal(8, bus.EdgeCount);
        Assert.Equal(5, bus.EdgeEvictedThrough);
    }

    [Theory]
    [InlineData(0.0, RealtimeCapacityLevel.Normal)]
    [InlineData(0.599, RealtimeCapacityLevel.Normal)]
    [InlineData(0.60, RealtimeCapacityLevel.Attention)]
    [InlineData(0.799, RealtimeCapacityLevel.Attention)]
    [InlineData(0.80, RealtimeCapacityLevel.Warning)]
    [InlineData(0.949, RealtimeCapacityLevel.Warning)]
    [InlineData(0.95, RealtimeCapacityLevel.Critical)]
    [InlineData(1.0, RealtimeCapacityLevel.Critical)]
    [InlineData(double.NaN, RealtimeCapacityLevel.Normal)]
    public void CapacityThresholdsMatchPolicy(double usage, RealtimeCapacityLevel expected) =>
        Assert.Equal(expected, RealtimeCapacityPolicy.Classify(usage));

    [Fact]
    public void LaneCapacityLevelTracksConfiguredThresholdsAtSixtyEightyAndNinetyFivePercent()
    {
        using var bus = new RealtimeBus(new RealtimeBusCapacities(20, 20, 5, 16, 5));
        using var lease = bus.Subscribe("ui", out _);
        var steps = new (int Published, RealtimeCapacityLevel Expected)[]
        {
            (11, RealtimeCapacityLevel.Normal),     // 55%
            (12, RealtimeCapacityLevel.Attention),  // 60%
            (15, RealtimeCapacityLevel.Attention),  // 75%
            (16, RealtimeCapacityLevel.Warning),    // 80%
            (18, RealtimeCapacityLevel.Warning),    // 90%
            (19, RealtimeCapacityLevel.Critical),   // 95%
            (20, RealtimeCapacityLevel.Critical)    // 100%
        };
        var published = 0;
        foreach (var (target, expected) in steps)
        {
            while (published < target)
            {
                bus.Publish(new TagValue(1, published, TagQuality.Good, published + 1));
                published++;
            }
            var metrics = bus.LaneMetrics(RealtimeLane.Ui);
            Assert.Equal(target / 20d, metrics.UsageRatio, 3);
            Assert.Equal(expected, metrics.CapacityLevel);
        }
    }

    [Fact]
    public void LaneMetricsExposeRatesOldestPendingAndEstimatedTimeToFull()
    {
        var now = 1_000L;
        using var bus = new RealtimeBus(new RealtimeBusCapacities(10, 25, 5, 16, 5), clock: () => now);
        using var uiLease = bus.Subscribe("ui", out var uiReader);

        for (var i = 0; i < 5; i++)
            bus.Publish(new TagValue(1, i, TagQuality.Good, i + 1));

        var filled = bus.LaneMetrics(RealtimeLane.Ui);
        Assert.Equal(5, filled.Depth);
        Assert.Equal(10, filled.Capacity);
        Assert.Equal(0.5, filled.UsageRatio, 3);
        Assert.Equal(5, filled.ProducedPerSecond, 3);
        Assert.Equal(0, filled.ConsumedPerSecond, 3);
        Assert.Equal(1_000, filled.OldestPendingTs);
        Assert.Equal(0, filled.OldestPendingAgeMs);
        Assert.Equal(1.0, filled.EstimatedFullSeconds!.Value, 3); // (10-5) / (5-0)

        Assert.True(uiReader.TryRead(out _));
        Assert.True(uiReader.TryRead(out _));
        var afterReads = bus.LaneMetrics(RealtimeLane.Ui);
        Assert.Equal(3, afterReads.Depth);
        Assert.Equal(5, afterReads.ProducedPerSecond, 3);
        Assert.Equal(2, afterReads.ConsumedPerSecond, 3);
        Assert.Equal(7d / 3d, afterReads.EstimatedFullSeconds!.Value, 2); // (10-3) / (5-2)

        now = 3_000;
        for (var i = 0; i < 3; i++)
            Assert.True(uiReader.TryRead(out _));
        var drained = bus.LaneMetrics(RealtimeLane.Ui);
        Assert.Equal(0, drained.Depth);
        Assert.Equal(0, drained.OldestPendingTs);
        Assert.Equal(0, drained.OldestPendingAgeMs);
        Assert.Equal(5d / 3d, drained.ProducedPerSecond, 3);
        Assert.Equal(5d / 3d, drained.ConsumedPerSecond, 3);
        Assert.Null(drained.EstimatedFullSeconds); // 净流入 ≤0 时不再预告占满时间
        Assert.Equal(RealtimeCapacityLevel.Normal, drained.CapacityLevel);
    }

    [Fact]
    public void UiCoalescingMergesSameTagIntermediateValuesWithoutEvictingOtherTags()
    {
        using var bus = new RealtimeBus(new RealtimeBusCapacities(5, 10, 2, 16, 2));
        using var lease = bus.SubscribeUi(out var reader);
        var subscription = Assert.IsAssignableFrom<IRealtimeSubscription>(lease);

        foreach (var value in new[] { 1d, 2, 3 }) bus.Publish(new TagValue(1, value, TagQuality.Good, 1));
        foreach (var value in new[] { 10d, 20 }) bus.Publish(new TagValue(2, value, TagQuality.Good, 2));
        Assert.Equal(5, bus.LaneMetrics(RealtimeLane.Ui).Depth);

        bus.Publish(new TagValue(1, 4, TagQuality.Good, 3)); // 满：挤掉 tag1 最旧的 1，保留 tag2 的两条
        bus.Publish(new TagValue(3, 99, TagQuality.Good, 4)); // 满且队列里没有 tag3 可合并：拒收新样本

        var metrics = bus.LaneMetrics(RealtimeLane.Ui);
        Assert.Equal(5, metrics.Depth);
        Assert.Equal(2, metrics.Rejected);
        Assert.Equal(2, subscription.Dropped);
        Assert.Equal(2, bus.DroppedTotal);

        var values = new List<double>();
        while (reader.TryRead(out var value)) values.Add(value.Value);
        Assert.Equal(new[] { 2d, 3, 10, 20, 4 }, values);
        Assert.Equal(0, bus.LaneMetrics(RealtimeLane.Ui).Depth);
    }

    [Fact]
    public async Task UiCoalescingReaderSupportsAsyncWaitAndCompletion()
    {
        using var bus = new RealtimeBus(new RealtimeBusCapacities(4, 8, 2, 8, 2));
        var lease = bus.SubscribeUi(out var reader);
        var readTask = reader.ReadAsync().AsTask();
        Assert.False(readTask.IsCompleted);

        bus.Publish(new TagValue(1, 42, TagQuality.Good, 1));
        var value = await readTask.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(42, value.Value);

        var waitTask = reader.WaitToReadAsync().AsTask();
        Assert.False(waitTask.IsCompleted);
        lease.Dispose();
        Assert.False(await waitTask.WaitAsync(TimeSpan.FromSeconds(2)));
        await Assert.ThrowsAsync<ChannelClosedException>(async () => await reader.ReadAsync());
    }

    [Fact]
    public void RejectionsOnEveryLaneAreFullyAccounted()
    {
        using var bus = new RealtimeBus(new RealtimeBusCapacities(10, 10, 3, 16, 0));
        using var uiStrict = bus.Subscribe("ui-strict", out _);
        using var uiCoalesce = bus.SubscribeUi(out _);
        using var alarm = bus.SubscribeAlarm(out _);
        using var history = bus.SubscribeHistory(out _);
        using var gaps = bus.SubscribeHistoryGaps(out _);

        for (var i = 0; i < 13; i++)
            bus.Publish(new TagValue(1, i, TagQuality.Good, i + 1));

        var ui = bus.LaneMetrics(RealtimeLane.Ui);
        Assert.Equal(6, ui.Rejected); // 严格订阅拒收 3 + 合并订阅挤掉 3
        Assert.Equal(3, ((IRealtimeSubscription)uiStrict).Dropped);
        Assert.Equal(3, ((IRealtimeSubscription)uiCoalesce).Dropped);
        Assert.Equal(6, bus.DroppedTotal);

        var alarmMetrics = bus.LaneMetrics(RealtimeLane.Alarm);
        Assert.Equal(3, alarmMetrics.Rejected);
        Assert.Equal(3, ((IRealtimeSubscription)alarm).Dropped);
        var missed = bus.DrainMissedEdges();
        Assert.Equal(3, missed.Sum(x => x.Dropped));

        Assert.Equal(3, bus.HistoryRejected);
        Assert.Equal(3, ((IRealtimeSubscription)history).Dropped);
        Assert.Equal(0, bus.HistoryGapRejected);
        Assert.Equal(0, ((IRealtimeSubscription)gaps).Dropped);
        var historyMetrics = bus.LaneMetrics(RealtimeLane.History);
        Assert.Equal(13, historyMetrics.Depth); // 10 条历史样本 + 3 条缺口标记
        Assert.Equal(13, historyMetrics.Capacity);
        Assert.Equal(3, historyMetrics.Rejected);
        // 逐通道对账：13 条发布 = 10 条历史样本（Depth 中除 3 条缺口标记外的部分）+ 3 条拒收；3 条拒收 = 3 条缺口标记入队。
        Assert.Equal(13, historyMetrics.Depth - 3 + bus.HistoryRejected);

        // 缺口队列自身溢出也必须有统计。
        using var small = new RealtimeBus(new RealtimeBusCapacities(4, 4, 1, 8, 0));
        using var smallHistory = small.SubscribeHistory(out _);
        using var smallGaps = small.SubscribeHistoryGaps(out _);
        for (var i = 0; i < 8; i++)
            small.Publish(new TagValue(1, i, TagQuality.Good, i + 1));
        Assert.Equal(4, small.HistoryRejected);
        Assert.Equal(4, ((IRealtimeSubscription)smallHistory).Dropped);
        Assert.Equal(3, small.HistoryGapRejected);
        Assert.Equal(3, ((IRealtimeSubscription)smallGaps).Dropped);
        var smallHistoryMetrics = small.LaneMetrics(RealtimeLane.History);
        Assert.Equal(7, smallHistoryMetrics.Rejected); // 4 条数据点拒收 + 3 条缺口标记溢出（历史通道含缺口队列）
        Assert.Equal(5, smallHistoryMetrics.Depth); // 4 条历史样本 + 1 条缺口标记
        Assert.Equal(12, smallHistoryMetrics.Depth + small.HistoryRejected + small.HistoryGapRejected); // 8 数据点 + 4 缺口标记
    }

    [Fact]
    public async Task DeferredHistoryQueueOverflowAndExpiryAreCounted()
    {
        using var bus = new RealtimeBus(new RealtimeBusCapacities(4, 4, 2, 8, 2), TimeSpan.FromMilliseconds(80));
        using var history = bus.SubscribeHistory(out _);
        using var gaps = bus.SubscribeHistoryGaps(out _);

        for (var i = 0; i < 4; i++) bus.Publish(new TagValue(1, i, TagQuality.Good, i + 1)); // 填满历史队列
        for (var i = 4; i < 8; i++) bus.Publish(new TagValue(1, i, TagQuality.Good, i + 1)); // 2 条进延迟写入队列，2 条立即拒收
        Assert.Equal(2, bus.HistoryRejected);
        var before = bus.LaneMetrics(RealtimeLane.History);
        Assert.Equal(4 + 2 + 2, before.Depth); // 4 历史 + 2 延迟写入 + 2 缺口标记
        Assert.Equal(4 + 2 + 2, before.Capacity);

        Assert.True(await WaitUntilAsync(() => bus.HistoryRejected == 4, TimeSpan.FromSeconds(3)));
        Assert.Equal(4, bus.HistoryRejected);
        Assert.Equal(4, ((IRealtimeSubscription)history).Dropped);
        // 延迟队列里的 2 条等待超时后被拒收，发出的 2 条缺口标记也因缺口队列已满被拒收。
        Assert.Equal(2, bus.HistoryGapRejected);
        Assert.Equal(2, ((IRealtimeSubscription)gaps).Dropped);
        var after = bus.LaneMetrics(RealtimeLane.History);
        Assert.Equal(6, after.Depth); // 4 历史 + 2 缺口标记；延迟队列已清空
        Assert.Equal(6, after.Rejected); // 4 数据点拒收 + 2 缺口标记拒收
        // 8 条数据点 + 4 条缺口标记（2 条入队 + 2 条溢出）全部有去向。
        Assert.Equal(8 + 4, after.Depth + bus.HistoryRejected + bus.HistoryGapRejected);
    }

    [Fact]
    public async Task StoppedUiConsumerDoesNotAffectAlarmChannelConsumption()
    {
        using var bus = new RealtimeBus(new RealtimeBusCapacities(100, 100, 10, 128, 0));
        using var uiLease = bus.SubscribeUi(out _); // 界面消费者已停止：从不读取
        using var alarmLease = bus.SubscribeAlarm(out var alarmReader);

        for (var i = 0; i < 150; i++) bus.Publish(new TagValue(1, i, TagQuality.Good, i + 1));
        var drained = new List<double>();
        while (alarmReader.TryRead(out var value)) drained.Add(value.Value);
        Assert.Equal(Enumerable.Range(0, 100).Select(x => (double)x), drained);
        var alarmRejectedBefore = bus.LaneMetrics(RealtimeLane.Alarm).Rejected;
        Assert.Equal(50, alarmRejectedBefore);

        // 界面队列仍满着，报警消费者继续按顺序拿到新测点的全部样本，没有新增拒收。
        for (var i = 0; i < 20; i++) bus.Publish(new TagValue(2, 100 + i, TagQuality.Good, 1_000 + i));
        for (var i = 0; i < 20; i++)
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            var value = await alarmReader.ReadAsync(cts.Token);
            Assert.Equal(100 + i, value.Value);
        }
        Assert.Equal(alarmRejectedBefore, bus.LaneMetrics(RealtimeLane.Alarm).Rejected);
        Assert.Equal(0, bus.LaneMetrics(RealtimeLane.Alarm).Depth);

        var ui = bus.LaneMetrics(RealtimeLane.Ui);
        Assert.Equal(100, ui.Depth);
        Assert.Equal(70, ui.Rejected); // 前 50 次同测点合并 + 后 20 次队列中无该测点可合并而拒收
    }

    [Fact]
    public async Task CapacityWarningAppearsWithinFiveSecondsAboveEightyPercentAndClearsOnRecovery()
    {
        using var bus = new RealtimeBus(new RealtimeBusCapacities(100, 100, 10, 128, 0));
        using var uiLease = bus.Subscribe("ui", out var uiReader);
        using var monitor = new RealtimeBusCapacityMonitor(bus, NullLogger<RealtimeBusCapacityMonitor>.Instance);
        await monitor.StartAsync(default);
        try
        {
            for (var i = 0; i < 79; i++) bus.Publish(new TagValue(1, i, TagQuality.Good, i + 1));
            Assert.Equal(RealtimeCapacityLevel.Attention, bus.LaneMetrics(RealtimeLane.Ui).CapacityLevel);
            Assert.Equal(0, monitor.Evaluate());
            Assert.Empty(RealtimeBusCapacityMonitor.SnapshotWarnings(bus));

            var watch = Stopwatch.StartNew();
            bus.Publish(new TagValue(1, 79, TagQuality.Good, 80));
            bus.Publish(new TagValue(1, 80, TagQuality.Good, 81)); // 81/100 = 81%
            while (monitor.Alerts.All(x => x.Lane != RealtimeLane.Ui) && watch.ElapsedMilliseconds < 5_000)
                await Task.Delay(20);
            watch.Stop();
            Assert.True(watch.ElapsedMilliseconds < 5_000, $"预警耗时 {watch.ElapsedMilliseconds} ms 超过 5 秒");

            var alert = Assert.Single(monitor.Alerts);
            Assert.Equal(RealtimeLane.Ui, alert.Lane);
            Assert.Equal(RealtimeCapacityLevel.Warning, alert.Level);
            Assert.Equal(81, alert.Depth);
            Assert.Equal(100, alert.Capacity);
            Assert.Equal(0.81, alert.UsageRatio, 3);
            Assert.True(alert.DetectedAtMs > 0);
            Assert.Contains("81.0%", alert.Message);

            var warning = Assert.Single(RealtimeBusCapacityMonitor.SnapshotWarnings(bus));
            Assert.Equal("bus_capacity_ui_warning", warning.Code);
            Assert.Contains("Ui", warning.Message);

            for (var i = 81; i < 95; i++) bus.Publish(new TagValue(1, i, TagQuality.Good, i + 1)); // 95%
            Assert.Equal(1, monitor.Evaluate());
            alert = Assert.Single(monitor.Alerts);
            Assert.Equal(RealtimeCapacityLevel.Critical, alert.Level);
            Assert.Equal("bus_capacity_ui_critical", Assert.Single(RealtimeBusCapacityMonitor.SnapshotWarnings(bus)).Code);

            while (uiReader.TryRead(out _)) { }
            Assert.Equal(0, monitor.Evaluate());
            Assert.Empty(monitor.Alerts);
            Assert.Empty(RealtimeBusCapacityMonitor.SnapshotWarnings(bus));
            Assert.Equal(RealtimeCapacityLevel.Normal, bus.LaneMetrics(RealtimeLane.Ui).CapacityLevel);
            Assert.True(monitor.Evaluations >= 3);
        }
        finally
        {
            await monitor.StopAsync(default);
        }
    }

    [Fact]
    public void BacklogDeclinesAfterConsumerResumesAndReturnsToNormalLevel()
    {
        using var bus = new RealtimeBus(new RealtimeBusCapacities(10, 10, 2, 16, 0));
        using var uiLease = bus.Subscribe("ui", out var uiReader);
        using var historyLease = bus.SubscribeHistory(out var historyReader);
        using var gapLease = bus.SubscribeHistoryGaps(out var gapReader);

        for (var i = 0; i < 14; i++) bus.Publish(new TagValue(1, i, TagQuality.Good, i + 1));
        var ui = bus.LaneMetrics(RealtimeLane.Ui);
        Assert.Equal(10, ui.Depth);
        Assert.Equal(RealtimeCapacityLevel.Critical, ui.CapacityLevel);
        Assert.Equal(4, ui.Rejected);
        var history = bus.LaneMetrics(RealtimeLane.History);
        Assert.Equal(12, history.Depth); // 10 历史 + 2 缺口标记
        Assert.Equal(12, history.Capacity);
        Assert.Equal(RealtimeCapacityLevel.Critical, history.CapacityLevel);
        Assert.Equal(6, history.Rejected); // 4 数据点 + 2 缺口标记溢出

        var previous = bus.Backlog;
        for (var i = 1; i <= 3; i++)
        {
            Assert.True(uiReader.TryRead(out _));
            var backlog = bus.Backlog;
            Assert.True(backlog < previous, $"第 {i} 次消费后积压未下降：{previous} -> {backlog}");
            previous = backlog;
        }
        ui = bus.LaneMetrics(RealtimeLane.Ui);
        Assert.Equal(7, ui.Depth);
        Assert.Equal(0.7, ui.UsageRatio, 3);
        Assert.Equal(RealtimeCapacityLevel.Attention, ui.CapacityLevel);

        for (var i = 1; i <= 2; i++)
        {
            Assert.True(uiReader.TryRead(out _));
            var backlog = bus.Backlog;
            Assert.True(backlog < previous, $"第 {i + 3} 次消费后积压未下降：{previous} -> {backlog}");
            previous = backlog;
        }
        ui = bus.LaneMetrics(RealtimeLane.Ui);
        Assert.Equal(5, ui.Depth);
        Assert.Equal(0.5, ui.UsageRatio, 3);
        Assert.Equal(RealtimeCapacityLevel.Normal, ui.CapacityLevel);

        while (historyReader.TryRead(out _)) { }
        history = bus.LaneMetrics(RealtimeLane.History);
        Assert.Equal(2, history.Depth); // 只剩缺口标记
        Assert.True(history.Depth < 12);
        while (gapReader.TryRead(out _)) { }
        history = bus.LaneMetrics(RealtimeLane.History);
        Assert.Equal(0, history.Depth);
        Assert.Equal(0, history.UsageRatio);
        Assert.Equal(RealtimeCapacityLevel.Normal, history.CapacityLevel);
        Assert.Equal(6, history.Rejected); // 恢复不影响累计拒收统计
        Assert.Equal(5, bus.Backlog); // 界面通道还剩 5 条未读
        while (uiReader.TryRead(out _)) { }
        Assert.Equal(0, bus.Backlog);
    }

    [Fact]
    public void HundredBacklogRecoveryCyclesDoNotLeakMemory()
    {
        using var bus = new RealtimeBus(new RealtimeBusCapacities(200, 300, 40, 256, 0));
        using var uiLease = bus.SubscribeUi(out var uiReader);
        using var alarmLease = bus.SubscribeAlarm(out var alarmReader);
        using var historyLease = bus.SubscribeHistory(out var historyReader);
        using var gapLease = bus.SubscribeHistoryGaps(out var gapReader);
        var initialSubscriptions = bus.Subscriptions.Count;
        long growth = 0;
        var cyclesRun = 0;
        // 同一测试进程内其它用例并行分配的对象会影响一次 GC 活内存读数；
        // 读数超阈值时再跑一轮，仍持续增长才判失败（真泄漏两轮都会增长）。
        for (var attempt = 0; attempt < 2; attempt++)
        {
            long baseline = 0;
            for (var cycle = 0; cycle < 100; cycle++)
            {
                for (var i = 0; i < 260; i++)
                    bus.Publish(new TagValue((i % 7) + 1, (cyclesRun + cycle) * 1000 + i, TagQuality.Good, i + 1));
                while (uiReader.TryRead(out _)) { }
                while (alarmReader.TryRead(out _)) { }
                while (historyReader.TryRead(out _)) { }
                while (gapReader.TryRead(out _)) { }
                Assert.Equal(0, bus.Backlog);
                if (cycle == 4) baseline = SnapshotMemory();
            }
            cyclesRun += 100;
            growth = SnapshotMemory() - baseline;
            if (growth < 8 * 1024 * 1024) break;
        }
        Assert.True(growth < 8 * 1024 * 1024, $"100 轮背压/恢复后内存持续增长 {growth / 1024.0 / 1024.0:F2} MB");
        Assert.Equal(initialSubscriptions, bus.Subscriptions.Count);
        Assert.Equal(60L * cyclesRun, bus.DroppedTotal);
        Assert.Equal(60L * cyclesRun, bus.LaneMetrics(RealtimeLane.Alarm).Rejected);
        Assert.Equal(0, bus.HistoryRejected);
        Assert.Equal(256, bus.LaneMetrics(RealtimeLane.Alarm).EdgeJournalDepth);
    }

    [Fact]
    public void LegacySettingsWithoutNewCapacityKeysUseHistoricalDefaultsAndClampInvalidValues()
    {
        var legacy = JsonSerializer.Deserialize<ScadaSettings>("""{"SiteName":"old-project"}""",
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        Assert.Equal(20_000, legacy.RealtimeBusSubscriberCapacity);
        Assert.Equal(100_000, legacy.RealtimeBusHistoryCapacity);
        Assert.Equal(4_096, legacy.RealtimeBusHistoryGapCapacity);
        Assert.Equal(65_536, legacy.RealtimeBusEdgeJournalCapacity);
        Assert.Equal(4_096, legacy.RealtimeBusHistoryDeferralCapacity);
        Assert.Empty(ScadaSettingsValidation.Validate(legacy));

        using var bus = new RealtimeBus(
            new RealtimeBusCapacities(
                legacy.RealtimeBusSubscriberCapacity,
                legacy.RealtimeBusHistoryCapacity,
                legacy.RealtimeBusHistoryGapCapacity,
                legacy.RealtimeBusEdgeJournalCapacity,
                legacy.RealtimeBusHistoryDeferralCapacity),
            TimeSpan.FromMilliseconds(legacy.RealtimeBusHistoryWaitMs));
        using var uiLease = bus.Subscribe("ui", out var reader);
        using var historyLease = bus.SubscribeHistory(out _);
        Assert.Equal(RealtimeBus.SubscriberCapacity, ((IRealtimeSubscription)uiLease).Capacity);
        Assert.Equal(RealtimeBus.HistoryCapacity, ((IRealtimeSubscription)historyLease).Capacity);
        bus.Publish(new TagValue(1, 1, TagQuality.Good, 1));
        Assert.True(reader.TryRead(out _));

        // 超出范围的配置值在构造总线时兜底为 1，不因旧配置或手写错误导致启动失败。
        var clamped = new RealtimeBusCapacities(0, -1, 0, 0, 0).Clamped();
        Assert.Equal(new RealtimeBusCapacities(1, 1, 1, 1, 1), clamped);
        using var fallback = new RealtimeBus(new RealtimeBusCapacities(0, -5, 0, 0, 0));
        using var fallbackUi = fallback.Subscribe("ui", out var fallbackReader);
        Assert.Equal(1, ((IRealtimeSubscription)fallbackUi).Capacity);
        fallback.Publish(new TagValue(1, 1, TagQuality.Good, 1));
        Assert.True(fallbackReader.TryRead(out _));
    }

    private static long SnapshotMemory()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        return GC.GetTotalMemory(true);
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = Stopwatch.GetTimestamp() + (long)(timeout.TotalSeconds * Stopwatch.Frequency);
        while (!condition())
        {
            if (Stopwatch.GetTimestamp() >= deadline) return false;
            await Task.Delay(15);
        }
        return true;
    }
}