using System.Threading.Channels;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scada.Collector.Simulation;
using Scada.Core.Acquisition;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Engine.History;
using Scada.Engine.Realtime;

namespace Scada.Collector.Tests;

// 08 仿真及正式数据隔离：仿真写入回读在下一轮轮询前也必须保留 Simulated，
// 缓存/总线/历史口径一致；切换为同数值的真实采集时发布条件要比较 Simulated。
public sealed class SimulationIsolationTests
{
    [Fact]
    public async Task SimulatedWriteReadbackBeforeNextPoll_StaysSimulatedInCacheBusJournalAndHistory()
    {
        var device = new Device
        {
            Id = 1, Name = "sim", Enabled = true, PollIntervalMs = 5000, TimeoutMs = 1000,
            SimulationEnabled = true, SimulationOptions = "{\"waveform\":\"Constant\"}"
        };
        var tag = new Tag
        {
            Id = 1, DeviceId = 1, Name = "value", Kind = TagKind.Physical, Area = TagArea.HoldingRegister,
            Address = 1, DataType = TagDataType.Float, Writable = true, ArchiveMode = ArchiveMode.OnChange,
            MinValue = 0, MaxValue = 100
        };
        var config = new FixedConfig(device, tag);
        var cache = new RealtimeCache();
        using var bus = new RealtimeBus();
        var journal = new CaptureJournal();
        var store = new CaptureHistoryStore();
        var historyRoot = Path.Combine(Path.GetTempPath(), "scada-sim-history-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(historyRoot);
        using var writer = new HistoryWriterService(bus, cache, config, store,
            Options.Create(new ScadaSettings { ArchiveFlushIntervalMs = 100 }), new HistorySpool(historyRoot),
            NullLogger<HistoryWriterService>.Instance);
        var engine = new CollectorEngine(config, new SimulationFactory(new SimulationRuntime()), new ReadPlanBuilder(),
            cache, bus, new NoopAlarmSink(), Options.Create(new ScadaSettings { CommandTimeoutMs = 1000 }),
            NullLogger<CollectorEngine>.Instance, journal);
        try
        {
            using var live = bus.Subscribe(out var liveReader);
            await writer.StartAsync(CancellationToken.None);
            await engine.StartAsync(CancellationToken.None);
            try
            {
                await WaitUntilAsync(() => engine.GetStatuses().Any(x => x.Online) && cache.Get(1)?.Simulated == true,
                    "仿真设备上线并产出带仿真标记的样本");
                Assert.Equal(50, cache.Get(1)!.Value, 3);
                while (liveReader.TryRead(out _)) { }

                var result = await engine.WriteAsync(1, tag, 42);
                Assert.True(result.Success, result.Message);
                Assert.Equal(GatewayCommandOutcome.Confirmed, result.Outcome);
                Assert.Equal(42, result.ReadBack!.Value, 3);

                // 轮询周期 5 秒：以下检查全部发生在下一次轮询之前。
                var cached = cache.Get(1)!;
                Assert.Equal(42, cached.Value, 3);
                Assert.True(cached.Simulated);

                var published = await ReadUntilAsync(liveReader, v => v.TagId == 1 && Math.Abs(v.Value - 42) < 1e-6,
                    "仿真回读样本出现在实时总线");
                Assert.True(published.Simulated);
                Assert.Equal(TagQuality.Good, published.Quality);

                var recorded = journal.Items.Where(v => v.TagId == 1 && Math.Abs(v.Value - 42) < 1e-6).ToList();
                var journalValue = Assert.Single(recorded);
                Assert.True(journalValue.Simulated);

                await WaitUntilAsync(() => store.Values.Any(v => v.TagId == 1 && Math.Abs(v.Value - 42) < 1e-6),
                    "仿真回读样本进入历史写盘");
                var rows = store.Values.Where(v => v.TagId == 1).OrderBy(v => v.Ts).ToList();
                Assert.NotEmpty(rows);
                Assert.All(rows, row => Assert.True(row.Simulated));

                // 正式统计口径（均值/极值/GoodSamples）增量为零，只累计仿真时长。
                var series = new HistorySeries
                {
                    TagId = 1,
                    Points = rows.Select(v => new HistoryPoint(v.Ts, v.Value, v.Quality, v.Text, v.Simulated)).ToList()
                };
                var analysis = Assert.Single(HistoryAnalysis.Analyze([series], rows[0].Ts, rows[^1].Ts + 1));
                Assert.Equal(0, analysis.GoodSamples);
                Assert.Equal(0, analysis.GoodMs);
                Assert.Null(analysis.TimeWeightedAvg);
                Assert.Null(analysis.Min);
                Assert.Null(analysis.Max);
                Assert.True(analysis.SimulatedMs > 0);
            }
            finally
            {
                await engine.StopAsync(CancellationToken.None);
                engine.Dispose();
                await writer.StopAsync(CancellationToken.None);
            }
        }
        finally
        {
            try { Directory.Delete(historyRoot, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task SimulatedTextWriteReadback_KeepsSimulatedFlagInCacheBusAndJournal()
    {
        var device = new Device { Id = 1, Name = "sim-text", Enabled = true, PollIntervalMs = 5000, TimeoutMs = 1000, SimulationEnabled = true };
        var tag = new Tag
        {
            Id = 2, DeviceId = 1, Name = "recipe", Kind = TagKind.Physical, Area = TagArea.HoldingRegister,
            DataType = TagDataType.String, Writable = true, TextLength = 32
        };
        var config = new FixedConfig(device, tag);
        var cache = new RealtimeCache();
        using var bus = new RealtimeBus();
        var journal = new CaptureJournal();
        var driver = new TextDriver();
        var engine = new CollectorEngine(config, new SingleDriverFactory(driver), new ReadPlanBuilder(), cache, bus,
            new NoopAlarmSink(), Options.Create(new ScadaSettings { CommandTimeoutMs = 1000 }),
            NullLogger<CollectorEngine>.Instance, journal);
        using var live = bus.Subscribe(out var liveReader);
        await engine.StartAsync(CancellationToken.None);
        try
        {
            await WaitUntilAsync(() => engine.GetStatuses().Any(x => x.Online) && cache.Get(2)?.Text == "ready",
                "仿真字符串设备上线");
            while (liveReader.TryRead(out _)) { }

            var result = await engine.WriteTextAsync(1, tag, "hello");
            Assert.True(result.Success, result.Message);
            Assert.Equal("hello", result.ReadBackText);

            var cached = cache.Get(2)!;
            Assert.Equal("hello", cached.Text);
            Assert.True(cached.Simulated);

            var published = await ReadUntilAsync(liveReader, v => v.TagId == 2 && v.Text == "hello",
                "字符串回读样本出现在实时总线");
            Assert.True(published.Simulated);

            var recorded = journal.Items.Where(v => v.TagId == 2 && v.Text == "hello").ToList();
            Assert.True(Assert.Single(recorded).Simulated);
        }
        finally
        {
            await engine.StopAsync(CancellationToken.None);
            engine.Dispose();
        }
    }

    [Fact]
    public async Task SwitchingToRealAtSameValue_PublishesImmediatelyWithoutSimulatedFlag()
    {
        var device = new Device { Id = 1, Name = "switch", Enabled = true, PollIntervalMs = 100, TimeoutMs = 1000, SimulationEnabled = true };
        var tag = new Tag { Id = 1, DeviceId = 1, Name = "value", Kind = TagKind.Physical, Area = TagArea.HoldingRegister, DataType = TagDataType.UInt16 };
        var config = new FixedConfig(device, tag);
        var cache = new RealtimeCache();
        using var bus = new RealtimeBus();
        var driver = new TextDriver { Number = 77 };
        // 不随 Version 重建 worker，确保验证的是同一 worker 内“值相同但仿真标记变化”的发布条件。
        var engine = new CollectorEngine(config, new SingleDriverFactory(driver), new ReadPlanBuilder(), cache, bus,
            new NoopAlarmSink(), Options.Create(new ScadaSettings { CommandTimeoutMs = 1000 }),
            NullLogger<CollectorEngine>.Instance, paths: new IdentityPaths());
        using var live = bus.Subscribe(out var liveReader);
        await engine.StartAsync(CancellationToken.None);
        try
        {
            await WaitUntilAsync(() => cache.Get(1) is { Simulated: true, Value: 77 }, "仿真采样进入缓存");
            while (liveReader.TryRead(out _)) { }

            device.SimulationEnabled = false;
            var published = await ReadUntilAsync(liveReader, v => v.TagId == 1 && !v.Simulated && v.Value == 77,
                "同数值切换到真实采集后发布非仿真样本");
            Assert.False(published.Simulated);
            Assert.Equal(77, published.Value);

            var cached = cache.Get(1)!;
            Assert.False(cached.Simulated);
            Assert.Equal(77, cached.Value);
        }
        finally
        {
            await engine.StopAsync(CancellationToken.None);
            engine.Dispose();
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string what, int timeoutMs = 5000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition())
        {
            if (Environment.TickCount64 >= deadline) throw new TimeoutException($"等待超时：{what}");
            await Task.Delay(10);
        }
    }

    private static async Task<TagValue> ReadUntilAsync(ChannelReader<TagValue> reader, Func<TagValue, bool> match, string what, int timeoutMs = 3000)
    {
        using var cts = new CancellationTokenSource(timeoutMs);
        try
        {
            while (await reader.WaitToReadAsync(cts.Token))
            {
                while (reader.TryRead(out var value))
                {
                    if (match(value)) return value;
                }
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
        }
        throw new TimeoutException($"等待超时：{what}");
    }

    private sealed class FixedConfig(Device device, Tag tag) : IConfigSnapshot
    {
        public IReadOnlyList<Device> Devices => [device];
        public IReadOnlyList<Tag> Tags => [tag];
        public IReadOnlyList<AlarmRule> AlarmRules => [];
        public int Version => 1;
        public long LoadedAt => 0;
        public Task ReloadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public bool TryGetTag(int tagId, out Tag found) { found = tag; return tagId == tag.Id; }
        public bool TryGetDevice(int deviceId, out Device found) { found = device; return deviceId == device.Id; }
    }

    // 原样返回配置里的 Device 实例，模拟同一 worker 存活期间设备仿真开关被关闭。
    private sealed class IdentityPaths : IDeviceAcquisitionPaths
    {
        public DeviceAcquisitionRoute Resolve(Device device) => DeviceAcquisitionRules.PrimaryOf(device);
        public Device Apply(Device device) => device;
        public bool HasStandby(Device device) => false;
        public AcquisitionPathKind Current(int deviceId) => AcquisitionPathKind.Primary;
        public int CurrentPathId(int deviceId) => 0;
        public event Action<int, AcquisitionPathKind, string>? PathChanged { add { } remove { } }
    }

    private sealed class SimulationFactory(SimulationRuntime runtime) : IDeviceDriverFactory
    {
        public IDeviceDriver Create(Device device) => new SimulationDeviceDriver(runtime);
    }

    private sealed class SingleDriverFactory(IDeviceDriver driver) : IDeviceDriverFactory
    {
        public IDeviceDriver Create(Device device) => driver;
    }

    private sealed class TextDriver : IDeviceDriver
    {
        public double Number { get; set; } = 42;
        public bool IsConnected { get; private set; }
        public string? LastError => null;
        private string _text = "ready";

        public Task ConnectAsync(Device device, CancellationToken cancellationToken = default)
        {
            IsConnected = true;
            return Task.CompletedTask;
        }

        public void Disconnect() => IsConnected = false;

        public Task<IReadOnlyList<RawTagValue>> ReadAsync(Device device, ReadPlan plan, CancellationToken cancellationToken = default)
        {
            IReadOnlyList<RawTagValue> values = plan.Tags
                .Select(tag => tag.DataType == TagDataType.String
                    ? new RawTagValue(tag.Id, 0, TagQuality.Good, null, null, _text)
                    : new RawTagValue(tag.Id, Number))
                .ToList();
            return Task.FromResult(values);
        }

        public Task WriteAsync(Device device, Tag tag, double value, CancellationToken cancellationToken = default)
        {
            Number = value;
            return Task.CompletedTask;
        }

        public Task WriteTextAsync(Device device, Tag tag, string value, CancellationToken cancellationToken = default)
        {
            _text = value;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            IsConnected = false;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class CaptureJournal : ICollectorJournal
    {
        public List<TagValue> Items { get; } = [];

        public Task AppendAsync(int deviceId, IReadOnlyList<TagValue> values, CancellationToken cancellationToken = default)
        {
            lock (Items) Items.AddRange(values);
            return Task.CompletedTask;
        }
    }

    private sealed class CaptureHistoryStore : IHistoryStore
    {
        public List<HistoryValue> Values { get; } = [];

        public Task WriteRawAsync(IReadOnlyCollection<HistoryValue> values, CancellationToken cancellationToken)
        {
            lock (Values) Values.AddRange(values);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<HistorySeries>> QueryRawAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<HistorySeries>>([]);
        public Task WriteAggregate5MinAsync(IReadOnlyCollection<AggregateValue> values, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task WriteAggregateHourAsync(IReadOnlyCollection<AggregateValue> values, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<IReadOnlyList<HistorySeries>> QueryAggregate5MinAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<HistorySeries>>([]);
        public Task<IReadOnlyList<HistorySeries>> QueryAggregateHourAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<HistorySeries>>([]);
        public Task<IReadOnlyList<AggregateValue>> QueryRawAggregatesAsync(long from, long to, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<AggregateValue>>([]);
        public Task<IReadOnlyList<AggregateValue>> Query5MinAggregatesAsync(long from, long to, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<AggregateValue>>([]);
        public Task<IReadOnlyList<AggregatePoint>> QueryHourAggregatePointsAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<AggregatePoint>>([]);
        public Task<IReadOnlyList<AggregatePoint>> QueryAggregatePointsAsync(IReadOnlyCollection<int> tagIds, long from, long to, HistoryResolution resolution, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<AggregatePoint>>([]);
    }

    private sealed class NoopAlarmSink : IAlarmSink
    {
        public Task<int> RaiseDeviceOfflineAsync(Device device, string? reason, long ts, CancellationToken cancellationToken = default) => Task.FromResult(1);
        public Task RecoverDeviceOfflineAsync(int alarmEventId, long ts, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}