using System.Diagnostics;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Engine.Realtime;

namespace Scada.Engine.Tests;

public sealed class RealtimeBusTests
{
    [Fact]
    public void FullSubscriberRejectsNewValuesAndCountsThemInsteadOfSilentlyEvictingQueuedData()
    {
        var bus = new RealtimeBus(); var reader = bus.Subscribe();
        for (var i = 0; i < 20_000; i++) bus.Publish(new TagValue(1, i, TagQuality.Good, ScadaTime.NowMs(), 0));
        Assert.Equal(0, bus.DroppedTotal);
        Assert.Equal(20_000, bus.Backlog);

        bus.Publish(new TagValue(1, -1, TagQuality.Good, ScadaTime.NowMs(), 0));

        Assert.Equal(1, bus.DroppedTotal);
        Assert.Equal(20_000, bus.Backlog);
        Assert.True(reader.TryRead(out var head));
        Assert.Equal(0, head.Value);
    }

    [Fact]
    public void DroppingIsCountedPerSubscriber()
    {
        var bus = new RealtimeBus(); bus.Subscribe(); bus.Subscribe();
        for (var i = 0; i < 20_001; i++) bus.Publish(new TagValue(1, i, TagQuality.Good, ScadaTime.NowMs(), 0));

        Assert.Equal(2, bus.DroppedTotal);
    }

    [Fact]
    public void HistorySubscriberWaitsBrieflyThenCountsRejectionsWithoutDroppingQueuedValues()
    {
        var bus = new RealtimeBus();
        var reader = bus.SubscribeHistory();
        var gaps = bus.SubscribeHistoryGaps();
        for (var i = 0; i < RealtimeBus.HistoryCapacity; i++) bus.Publish(new TagValue(1, i, TagQuality.Good, ScadaTime.NowMs(), 0));
        Assert.Equal(0, bus.HistoryRejected);
        Assert.Equal(0, bus.DroppedTotal);

        bus.Publish(new TagValue(1, -1, TagQuality.Good, ScadaTime.NowMs(), 0));

        Assert.Equal(1, bus.HistoryRejected);
        Assert.Equal(0, bus.DroppedTotal);
        Assert.Equal(0, bus.HistoryGapRejected);
        Assert.True(reader.TryRead(out var head));
        Assert.Equal(0, head.Value);
        Assert.True(gaps.TryRead(out var gap));
        Assert.Equal(1, gap.TagId);
        Assert.Equal(TagQuality.Uncertain, gap.Quality);
        Assert.Contains("历史写入队列已满", gap.Error);
    }

    [Fact]
    public async Task HistoryWaitDoesNotBlockThePublisherAndStillRejectsAfterTheTimeout()
    {
        using var bus = new RealtimeBus(TimeSpan.FromMilliseconds(300));
        var reader = bus.SubscribeHistory();
        var gaps = bus.SubscribeHistoryGaps();
        FillHistory(bus);

        var started = Stopwatch.GetTimestamp();
        bus.Publish(new TagValue(1, -1, TagQuality.Good, 1, 0));
        var elapsed = Stopwatch.GetElapsedTime(started);

        Assert.True(elapsed < TimeSpan.FromMilliseconds(150), elapsed.ToString());
        Assert.Equal(0, bus.HistoryRejected);
        Assert.True(await WaitUntilAsync(() => bus.HistoryRejected == 1, TimeSpan.FromSeconds(2)));
        Assert.True(reader.TryRead(out var head));
        Assert.Equal(0, head.Value);
        TagValue? gap = null;
        Assert.True(await WaitUntilAsync(() =>
        {
            if (!gaps.TryRead(out var read)) return false;
            gap = read;
            return true;
        }, TimeSpan.FromSeconds(2)));
        Assert.NotNull(gap);
        Assert.Equal(TagQuality.Uncertain, gap.Quality);
        Assert.Contains("历史写入队列已满", gap.Error);
    }

    [Fact]
    public async Task HistoryWaitAdmitsTheDeferredSampleOnceTheQueueHasRoom()
    {
        using var bus = new RealtimeBus(TimeSpan.FromSeconds(2));
        var reader = bus.SubscribeHistory();
        FillHistory(bus);

        bus.Publish(new TagValue(2, 42, TagQuality.Good, 2, 0));
        Assert.Equal(0, bus.HistoryRejected);

        TagValue? admitted = null;
        var seen = await WaitUntilAsync(() =>
        {
            while (reader.TryRead(out var value))
            {
                if (value.TagId != 2) continue;
                admitted = value;
                return true;
            }
            return false;
        }, TimeSpan.FromSeconds(3));

        Assert.True(seen);
        Assert.NotNull(admitted);
        Assert.Equal(42, admitted.Value);
        Assert.Equal(0, bus.HistoryRejected);
    }

    [Fact]
    public void FullHistoryDeferralRejectsWithoutWaitingOutTheTimeout()
    {
        using var bus = new RealtimeBus(TimeSpan.FromSeconds(5));
        bus.SubscribeHistory();
        bus.SubscribeHistoryGaps();
        FillHistory(bus);

        var started = Stopwatch.GetTimestamp();
        for (var i = 0; i < RealtimeBus.HistoryDeferralCapacity + 8; i++)
            bus.Publish(new TagValue(1, -1, TagQuality.Good, 1, 0));
        var elapsed = Stopwatch.GetElapsedTime(started);

        Assert.True(elapsed < TimeSpan.FromSeconds(1), elapsed.ToString());
        Assert.True(bus.HistoryRejected >= 1);
    }

    [Fact]
    public void LaneMetricsReportDepthOldestPendingTimeAndRejectionsSeparately()
    {
        var now = 1_000L;
        using var bus = new RealtimeBus(clock: () => now);
        using var uiLease = bus.Subscribe(out var uiReader);
        using var alarmLease = bus.SubscribeAlarm(out _);
        using var historyLease = bus.SubscribeHistory(out _);
        using var gapLease = bus.SubscribeHistoryGaps(out _);

        bus.Publish(new TagValue(1, 10, TagQuality.Good, 500));
        now = 1_750;
        bus.Publish(new TagValue(1, 11, TagQuality.Good, 750));

        var ui = bus.LaneMetrics(RealtimeLane.Ui);
        Assert.Equal(2, ui.Depth);
        Assert.Equal(1_000, ui.OldestPendingTs);
        Assert.Equal(750, ui.OldestPendingAgeMs);
        Assert.Equal(0, ui.Rejected);

        Assert.True(uiReader.TryRead(out var first));
        Assert.Equal(10, first.Value);
        var afterRead = bus.LaneMetrics(RealtimeLane.Ui);
        Assert.Equal(1, afterRead.Depth);
        Assert.Equal(1_750, afterRead.OldestPendingTs);
        Assert.Equal(0, afterRead.OldestPendingAgeMs);

        var alarm = bus.LaneMetrics(RealtimeLane.Alarm);
        Assert.Equal(2, alarm.Depth);
        Assert.Equal(1_000, alarm.OldestPendingTs);
        Assert.Equal(750, alarm.OldestPendingAgeMs);

        var history = bus.LaneMetrics(RealtimeLane.History);
        Assert.Equal(2, history.Depth); // 历史样本队列与缺口标记队列合并计量（缺口队列只在拒收时产生标记）
        Assert.Equal(1_000, history.OldestPendingTs);
        Assert.Equal(750, history.OldestPendingAgeMs);
    }

    [Fact]
    public void UiLaneCoalescesOldestSamplesAndCountsThemSeparatelyFromAlarmAndHistory()
    {
        using var bus = new RealtimeBus();
        using var lease = bus.SubscribeUi(out var reader);
        for (var i = 0; i < RealtimeBus.SubscriberCapacity + 5; i++)
            bus.Publish(new TagValue(1, i, TagQuality.Good, i));

        var ui = bus.LaneMetrics(RealtimeLane.Ui);
        Assert.Equal(RealtimeBus.SubscriberCapacity, ui.Depth);
        Assert.Equal(5, ui.Rejected);
        Assert.Equal(5, bus.DroppedTotal);
        Assert.Equal(0, bus.LaneMetrics(RealtimeLane.Alarm).Rejected);
        Assert.Equal(0, bus.LaneMetrics(RealtimeLane.History).Rejected);

        Assert.True(reader.TryRead(out var head));
        Assert.Equal(5, head.Value); // 合并中间值后保留的是队列尾部最新样本
        Assert.Equal(RealtimeBus.SubscriberCapacity - 1, bus.LaneMetrics(RealtimeLane.Ui).Depth);
    }

    [Fact]
    public void AlarmOverflowRecordsMissedEdgeRangesWithTagAndTimeForAlarmEngine()
    {
        var now = 9_000L;
        using var bus = new RealtimeBus(clock: () => now);
        using var lease = bus.SubscribeAlarm(out _);
        for (var i = 0; i < RealtimeBus.SubscriberCapacity; i++)
            bus.Publish(new TagValue(1, i, TagQuality.Good, i + 1));

        now = 10_000;
        bus.Publish(new TagValue(2, 1, TagQuality.Good, 100)); // 被拒收：边沿区间开始
        now = 10_100;
        bus.Publish(new TagValue(2, 0, TagQuality.Good, 300));
        bus.Publish(new TagValue(3, 1, TagQuality.Good, 200));

        var alarm = bus.LaneMetrics(RealtimeLane.Alarm);
        Assert.Equal(RealtimeBus.SubscriberCapacity, alarm.Depth);
        Assert.Equal(3, alarm.Rejected);
        Assert.Equal(0, bus.DroppedTotal);
        Assert.Equal(0, bus.HistoryRejected);

        var edges = bus.DrainMissedEdges();
        Assert.Equal(2, edges.Count);
        Assert.Equal(new RealtimeMissedEdge(2, 100, 300, 2, 10_000), edges[0]);
        Assert.Equal(new RealtimeMissedEdge(3, 200, 200, 1, 10_100), edges[1]);
        Assert.Empty(bus.DrainMissedEdges());
    }

    [Fact]
    public void HistoryRejectionsAreCountedOnHistoryLaneOnly()
    {
        using var bus = new RealtimeBus();
        using var historyLease = bus.SubscribeHistory(out _);
        using var gapLease = bus.SubscribeHistoryGaps(out _);
        FillHistory(bus);
        bus.Publish(new TagValue(1, -1, TagQuality.Good, 1, 0));

        Assert.Equal(1, bus.HistoryRejected);
        Assert.Equal(1, bus.LaneMetrics(RealtimeLane.History).Rejected);
        Assert.Equal(0, bus.LaneMetrics(RealtimeLane.Ui).Rejected);
        Assert.Equal(0, bus.LaneMetrics(RealtimeLane.Alarm).Rejected);
        Assert.Equal(RealtimeBus.HistoryCapacity + 1, bus.LaneMetrics(RealtimeLane.History).Depth);
    }

    [Fact]
    public void AlarmSubscriptionExposesItsOwnRejectedCountSeparatelyFromOtherSubscriptions()
    {
        using var bus = new RealtimeBus();
        using var alarm = Assert.IsAssignableFrom<IRealtimeSubscription>(bus.SubscribeAlarm(out _));
        using var uiA = Assert.IsAssignableFrom<IRealtimeSubscription>(bus.Subscribe("ui-a", out _));
        using var uiB = Assert.IsAssignableFrom<IRealtimeSubscription>(bus.Subscribe("ui-b", out _));
        Assert.Equal("alarm-engine", alarm.Name);
        Assert.Equal("Alarm", alarm.Lane);
        Assert.Equal(RealtimeBus.SubscriberCapacity, alarm.Capacity);
        Assert.Equal("ui-a", uiA.Name);
        Assert.Equal("ui-b", uiB.Name);

        for (var i = 0; i < RealtimeBus.SubscriberCapacity; i++)
            bus.Publish(new TagValue(1, i, TagQuality.Good, i + 1, Source: "raw"));
        Assert.Equal(0, alarm.Dropped);
        Assert.Equal(0, uiA.Dropped);
        Assert.Equal(0, uiB.Dropped);

        bus.Publish(new TagValue(1, -1, TagQuality.Good, 99_999, Source: "raw"));

        Assert.Equal(1, alarm.Dropped);
        Assert.Equal(1, uiA.Dropped);
        Assert.Equal(1, uiB.Dropped);
        Assert.Equal(1, bus.LaneMetrics(RealtimeLane.Alarm).Rejected);
        Assert.Equal(2, bus.LaneMetrics(RealtimeLane.Ui).Rejected);
        Assert.Equal(1, bus.DrainMissedEdges().Single().Dropped);

        var subscriptions = bus.Subscriptions;
        Assert.Contains(subscriptions, x => x.Name == "alarm-engine" && x.Lane == "Alarm" && x.Dropped == 1 && x.Capacity == RealtimeBus.SubscriberCapacity);
        Assert.Contains(subscriptions, x => x.Name == "ui-a" && x.Lane == "Ui" && x.Dropped == 1);
        Assert.Contains(subscriptions, x => x.Name == "ui-b" && x.Lane == "Ui" && x.Dropped == 1);
    }

    [Fact]
    public void EdgeJournalRecordsOnlyStateChangesAndReplaysByIndexWithEvictionWindow()
    {
        using var bus = new RealtimeBus(edgeCapacity: 4);
        Assert.True(bus.SupportsEdgeReplay);

        bus.Publish(new TagValue(1, 10, TagQuality.Good, 100));
        bus.Publish(new TagValue(1, 10, TagQuality.Good, 200)); // 仅时间戳推进：不是边沿
        bus.Publish(new TagValue(1, double.NaN, TagQuality.Good, 300));
        bus.Publish(new TagValue(1, double.NaN, TagQuality.Good, 400)); // NaN 同值重复：不振荡
        bus.Publish(new TagValue(1, 10, TagQuality.Bad, 500));
        bus.Publish(new TagValue(1, 10, TagQuality.Bad, 600, Text: "T"));
        bus.Publish(new TagValue(1, 10, TagQuality.Bad, 700, Text: "T", Simulated: true));

        Assert.Equal(5, bus.EdgeCount);
        Assert.Equal(5, bus.LatestEdgeIndexForTag(1));
        var replay = bus.ReadEdgesSince(0, 10);
        Assert.Equal(new long[] { 2, 3, 4, 5 }, replay.Edges.Select(x => x.Index));
        Assert.Equal(new long[] { 300, 500, 600, 700 }, replay.Edges.Select(x => x.Value.Ts));
        Assert.Equal(TagQuality.Bad, replay.Edges[1].Value.Quality);
        Assert.Equal("T", replay.Edges[2].Value.Text);
        Assert.True(replay.Edges[3].Value.Simulated);
        Assert.Equal(1, replay.EvictedThrough);
        Assert.Empty(bus.ReadEdgesSince(5, 10).Edges);

        bus.Publish(new TagValue(1, 20, TagQuality.Good, 800)); // 第 6 条：容量 4，序号 1..2 被覆盖
        var evicted = bus.ReadEdgesSince(0, 10);
        Assert.Equal(2, evicted.EvictedThrough);
        Assert.Equal(6, evicted.LatestIndex);
        Assert.Equal(new long[] { 3, 4, 5, 6 }, evicted.Edges.Select(x => x.Index));
        Assert.Equal(2, bus.EdgeEvictedThrough);

        var windowed = bus.ReadEdgesSince(0, 2);
        Assert.Equal(1, windowed.RequestedFrom);
        Assert.Equal(2, windowed.EvictedThrough);
        Assert.Equal(new long[] { 3, 4 }, windowed.Edges.Select(x => x.Index));
        Assert.Equal(new long[] { 3, 4, 5, 6 }, bus.ReadEdgesSince(1, 10).Edges.Select(x => x.Index));
    }

    private static void FillHistory(RealtimeBus bus)
    {
        for (var i = 0; i < RealtimeBus.HistoryCapacity; i++)
            bus.Publish(new TagValue(1, i, TagQuality.Good, 1, 0));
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
