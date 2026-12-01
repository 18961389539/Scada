using System.Diagnostics;
using Scada.Core.Enums;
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
