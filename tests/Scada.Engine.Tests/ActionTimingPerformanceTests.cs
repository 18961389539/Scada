using System.Threading.Channels;
using Microsoft.Extensions.Logging.Abstractions;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Engine.ActionTiming;

namespace Scada.Engine.Tests;

/// <summary>动作时序性能收口：高频循环不重建订阅列表、非相关测点入口过滤零分配、诊断可观测。</summary>
public sealed class ActionTimingPerformanceTests
{
    private const long T0 = 1_700_000_000_000L;

    private static ActionDefinition ClampDefinition() => new(
        "clamp", "夹具夹紧",
        new ActionCondition(1, ActionConditionOperator.Rising, 1),
        new ActionCondition(2, ActionConditionOperator.Rising, 1),
        600, 900, 1500);

    [Fact]
    public void Observe_UnrelatedTags_ArePreFilteredWithoutPerSampleAllocation()
    {
        var recorder = new ActionTimingRecorder();
        recorder.LoadDefinitions([ClampDefinition()]);

        // 20,000 个不参与任何动作定义的测点样本。
        var samples = new TagValue[20_000];
        for (var i = 0; i < samples.Length; i++)
            samples[i] = new TagValue(10_000 + i, i, TagQuality.Good, T0 + i);

        for (var i = 0; i < samples.Length; i++) recorder.Observe(samples[i]); // 预热路径
        Assert.Equal(samples.Length, recorder.FilteredSamples);
        Assert.Equal(2, recorder.TrackedTagCount);

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var round = 0; round < 5; round++)
            for (var i = 0; i < samples.Length; i++) recorder.Observe(samples[i]);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(allocated < 1024, $"非相关测点过滤路径不应逐样本分配，实际分配 {allocated} 字节");
        Assert.Equal(samples.Length * 6L, recorder.FilteredSamples);
    }

    [Fact]
    public void Observe_MatchedTagsWithoutActionBoundary_DoesNotAllocatePerSample()
    {
        var recorder = new ActionTimingRecorder();
        recorder.LoadDefinitions([ClampDefinition()]);
        var samples = new TagValue[10_000];
        for (var i = 0; i < samples.Length; i++)
            samples[i] = new TagValue(1, 0, TagQuality.Good, T0 + i);
        for (var i = 0; i < samples.Length; i++) recorder.Observe(samples[i]); // 首次进入动作状态分配一次

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < samples.Length; i++) recorder.Observe(samples[i]);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(allocated < 1024, $"参与分析的测点在未触发动作边界时不应逐样本分配，实际分配 {allocated} 字节");
        Assert.Equal(0, recorder.FilteredSamples);
        Assert.Equal(1, recorder.DefinitionCount);
    }

    [Fact]
    public void Observe_MatchedTags_StillCompleteActions()
    {
        var recorder = new ActionTimingRecorder();
        recorder.LoadDefinitions([ClampDefinition()]);
        recorder.Observe(new TagValue(1, 0, TagQuality.Good, T0));
        recorder.Observe(new TagValue(2, 0, TagQuality.Good, T0));
        recorder.Observe(new TagValue(1, 1, TagQuality.Good, T0 + 100));
        var produced = recorder.Observe(new TagValue(2, 1, TagQuality.Good, T0 + 700));

        var record = Assert.Single(produced);
        Assert.Equal(600, record.DurationMs, 3);
        Assert.Equal(0, recorder.FilteredSamples);
        Assert.Single(recorder.Analyze(T0 + 1000).RecentRecords);
    }

    [Fact]
    public async Task Service_ReadsLeaseCounterOnDiagnosticsTick_NotSubscriptionListPerSample()
    {
        await using var fixture = new ServiceFixture();

        await fixture.StartAsync();
        // 5000 个非相关测点 * 10 轮 = 50,000 条样本全部进入同一订阅。
        for (var round = 0; round < 10; round++)
            for (var tag = 10_000; tag < 15_000; tag++)
                fixture.Bus.Publish(new TagValue(tag, round, TagQuality.Good, T0 + round));

        await WaitUntilAsync(() => fixture.Service.Diagnostics().SamplesProcessed >= 50_000);
        var beforeDrop = fixture.Service.Diagnostics();
        Assert.Equal(50_000, beforeDrop.SamplesFiltered);
        Assert.Equal(10, beforeDrop.TrackedTagCount);
        Assert.Equal(5, beforeDrop.DefinitionCount);
        Assert.Equal(0, fixture.Bus.SubscriptionListReads);

        fixture.Bus.SetDropped(37);
        await WaitUntilAsync(() => fixture.Recorder.DroppedBusSamples == 37);

        var diagnostics = fixture.Service.Diagnostics();
        Assert.Equal(37, diagnostics.ReportedBusDrops);
        Assert.Equal(37, diagnostics.SubscriptionDropped);
        Assert.Equal(0, fixture.Bus.SubscriptionListReads); // 直接读租约自身，全程不重建订阅列表
        Assert.NotNull(fixture.Service.Snapshot);
        Assert.True(diagnostics.MaxObserveMs >= diagnostics.AverageObserveMs);
        Assert.True(diagnostics.MaxAnalyzeMs >= diagnostics.LastAnalyzeMs);
        Assert.True(diagnostics.PeakAllocationBytesPerSecond >= diagnostics.AllocationBytesPerSecond);
    }

    [Fact]
    public async Task Service_FallbackForLeaseWithoutCounter_StillReadsListAtLowFrequency()
    {
        await using var fixture = new ServiceFixture(useLeaseCounter: false);

        await fixture.StartAsync();
        for (var tag = 20_000; tag < 25_000; tag++)
            fixture.Bus.Publish(new TagValue(tag, 1, TagQuality.Good, T0));

        await WaitUntilAsync(() => fixture.Service.Diagnostics().SamplesProcessed >= 5_000);
        fixture.Bus.SetDropped(11);
        await WaitUntilAsync(() => fixture.Recorder.DroppedBusSamples == 11);

        // 测试替身没有实现 IRealtimeSubscription 时才退回列表，且只按诊断周期读取（远小于 5000 条样本）。
        Assert.InRange(fixture.Bus.SubscriptionListReads, 1, 20);
        Assert.Equal(11, fixture.Service.Diagnostics().ReportedBusDrops);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 10_000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition())
        {
            if (Environment.TickCount64 >= deadline) throw new TimeoutException("等待动作时序服务达到预期状态超时");
            await Task.Delay(20);
        }
    }

    private sealed class ServiceFixture : IAsyncDisposable
    {
        private readonly string _dir;

        public ServiceFixture(bool useLeaseCounter = true)
        {
            _dir = Path.Combine(Path.GetTempPath(), "scada-action-timing-perf-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            var store = new ActionTimingConfigStore(Path.Combine(_dir, "action-timing.json"));
            store.Save(ActionTimingConfigStore.Example());
            Bus = new FakeBus { UseLeaseCounter = useLeaseCounter };
            Recorder = new ActionTimingRecorder();
            Service = new ActionTimingService(
                Bus, Recorder, store,
                new ActionTimingOptions { TimeoutScanMs = 50, DiagnosticsIntervalMs = 200 },
                NullLogger<ActionTimingService>.Instance);
        }

        public FakeBus Bus { get; }
        public ActionTimingRecorder Recorder { get; }
        public ActionTimingService Service { get; }

        public Task StartAsync() => Service.StartAsync(CancellationToken.None);

        public async ValueTask DisposeAsync()
        {
            try { await Service.StopAsync(CancellationToken.None); }
            finally
            {
                Service.Dispose();
                if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
            }
        }
    }

    private sealed class FakeBus : IRealtimeBus
    {
        private readonly Channel<TagValue> _channel = Channel.CreateUnbounded<TagValue>();
        private long _dropped;
        private int _subscriptionListReads;
        private readonly Subscription _subscription;

        public FakeBus() => _subscription = new Subscription(this);

        public bool UseLeaseCounter { get; init; } = true;
        public int SubscriptionListReads => Volatile.Read(ref _subscriptionListReads);
        public long ReportedDropped => Interlocked.Read(ref _dropped);

        public int Backlog => 0;
        public long DroppedTotal => 0;

        public IReadOnlyList<RealtimeSubscriptionInfo> Subscriptions
        {
            get
            {
                Interlocked.Increment(ref _subscriptionListReads);
                return [new RealtimeSubscriptionInfo("action-timing", "Ui", 0, 1000, ReportedDropped)];
            }
        }

        public void SetDropped(long value) => Interlocked.Exchange(ref _dropped, value);
        public void Publish(TagValue value) => _channel.Writer.TryWrite(value);
        public ChannelReader<TagValue> Subscribe() => _channel.Reader;

        public IDisposable Subscribe(string name, out ChannelReader<TagValue> reader)
        {
            reader = _channel.Reader;
            return UseLeaseCounter ? _subscription : new NoopDisposable();
        }

        private sealed class Subscription(FakeBus owner) : IRealtimeSubscription
        {
            public string Name => "action-timing";
            public string Lane => "Ui";
            public int Capacity => 1000;
            public int Backlog => 0;
            public long Dropped => owner.ReportedDropped;
            public void Dispose() { }
        }

        private sealed class NoopDisposable : IDisposable
        {
            public void Dispose() { }
        }
    }
}