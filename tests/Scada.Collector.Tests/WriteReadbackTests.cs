using System.Collections.Concurrent;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Engine.Realtime;

namespace Scada.Collector.Tests;

public class WriteReadbackTests
{
    [Fact]
    public async Task DelayedPlcFeedbackAcrossTwoScanCyclesWritesOnceAndKeepsTheSameCommandNumber()
    {
        var driver = new ScanCycleDriver { ScanCyclesBeforeFeedback = 2 };
        await using var rig = new Rig(driver, new DriverCapabilities { ReadBackDelayMs = 500 });
        await rig.StartAsync();
        var commandId = Guid.NewGuid();

        var result = await rig.Engine.WriteIdentifiedAsync(1, rig.Tag, 20, new CollectorCommandContext(commandId, 7, "tester"));

        Assert.True(result.Success, result.Message);
        Assert.Equal(GatewayCommandOutcome.Confirmed, result.Outcome);
        Assert.Equal(20, result.ReadBack);
        Assert.Equal(commandId, result.CommandId);
        // 底层写操作只有一次：两次扫描周期里只做只读回读，不重发写。
        Assert.Equal(1, driver.WriteCount);
        Assert.Equal(200, Assert.Single(driver.WrittenValues));

        var snapshot = rig.Engine.GetDiagnostics(1)!;
        var rechecks = snapshot.Events.Where(x => x.Kind == "CommandReadbackRecheck").ToArray();
        Assert.Equal(2, rechecks.Length);
        Assert.All(rechecks, e => { Assert.Equal(commandId, e.CommandId); Assert.Equal(1, e.TagId); });
        var completed = snapshot.Events.Single(x => x.Kind == "CommandResult");
        Assert.Equal(commandId, completed.CommandId);
        Assert.Equal(1, snapshot.Metrics.CommandsSucceeded);

        var stages = Assert.IsType<CollectorStageMetrics>(snapshot.Metrics.Stages);
        Assert.True(stages.ReadbackP95Ms > 0);
        Assert.True(stages.ReadbackSamples >= 1);
        Assert.True(stages.TransportSamples >= 1);
        Assert.True(stages.DecodeSamples >= 1);
        Assert.True(stages.QueueSamples >= 1);
    }

    [Fact]
    public async Task ReadOnlyRechecksNeverRewriteWhenFeedbackNeverReachesTarget()
    {
        var driver = new ScanCycleDriver { ScanCyclesBeforeFeedback = int.MaxValue };
        await using var rig = new Rig(driver, new DriverCapabilities { ReadBackDelayMs = 120 });
        await rig.StartAsync();
        var commandId = Guid.NewGuid();

        var result = await rig.Engine.WriteIdentifiedAsync(1, rig.Tag, 20, new CollectorCommandContext(commandId, 7, "tester"));

        Assert.False(result.Success);
        Assert.Equal(GatewayCommandOutcome.Failed, result.Outcome);
        Assert.Contains("回读不匹配", result.Message);
        Assert.Equal(1, driver.WriteCount);
        var snapshot = rig.Engine.GetDiagnostics(1)!;
        var rechecks = snapshot.Events.Where(x => x.Kind == "CommandReadbackRecheck").ToArray();
        Assert.NotEmpty(rechecks);
        Assert.All(rechecks, e => Assert.Equal(commandId, e.CommandId));
        Assert.True(snapshot.Metrics.Stages!.ReadbackP95Ms >= 100);
    }

    [Fact]
    public async Task PollingAndWritesRecordAllFourStageSamples()
    {
        var driver = new ScanCycleDriver();
        await using var rig = new Rig(driver, new DriverCapabilities { ReadBackDelayMs = 200 });
        await rig.StartAsync();
        Assert.True((await rig.Engine.WriteAsync(1, rig.Tag, 20)).Success);
        var stages = rig.Engine.GetDiagnostics(1)!.Metrics.Stages!;
        Assert.True(stages.QueueSamples > 0);
        Assert.True(stages.TransportSamples > 0);
        Assert.True(stages.DecodeSamples > 0);
        Assert.True(stages.ReadbackSamples > 0);
        Assert.True(stages.TransportP95Ms > 0);
    }

    private sealed class Rig : IAsyncDisposable
    {
        public Tag Tag { get; } = new() { Id = 1, DeviceId = 1, Name = "Scaled", Area = TagArea.HoldingRegister, DataType = TagDataType.UInt16, Scale = .1, Writable = true };
        public ScanCycleDriver Driver { get; }
        public CollectorEngine Engine { get; }
        public Snapshot Config { get; }
        public RealtimeCache Cache { get; } = new();
        private readonly RealtimeBus _bus = new();

        public Rig(ScanCycleDriver driver, DriverCapabilities capabilities)
        {
            Driver = driver;
            Config = new Snapshot(Tag);
            Engine = new CollectorEngine(Config, new Factory(driver, capabilities), new ReadPlanBuilder(), Cache, _bus,
                new AlarmSink(), Options.Create(new ScadaSettings { CommandTimeoutMs = 2000 }), NullLogger<CollectorEngine>.Instance);
        }

        public async Task StartAsync()
        {
            await Engine.StartAsync(CancellationToken.None);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (!Engine.GetStatuses().Any(x => x.Online)) await Task.Delay(10, timeout.Token);
        }

        public async ValueTask DisposeAsync()
        {
            await Engine.StopAsync(CancellationToken.None);
            Engine.Dispose();
            _bus.Dispose();
        }
    }

    /// <summary>模拟 PLC 扫描周期：写入先暂存，接下来 N 次回读仍返回旧值，之后才反映目标值。</summary>
    private sealed class ScanCycleDriver : IDeviceDriver
    {
        public bool IsConnected { get; private set; }
        public string? LastError => null;
        public int ScanCyclesBeforeFeedback;
        public int WriteCount => WrittenValues.Count;
        public ConcurrentQueue<double> WrittenValues { get; } = new();
        private double _rawValue = 100;
        private double? _pendingRaw;
        private int _pendingReads;

        public Task ConnectAsync(Device device, CancellationToken cancellationToken = default) { IsConnected = true; return Task.CompletedTask; }
        public void Disconnect() => IsConnected = false;

        public Task<IReadOnlyList<RawTagValue>> ReadAsync(Device device, ReadPlan plan, CancellationToken cancellationToken = default)
        {
            var value = Interlocked.CompareExchange(ref _rawValue, 0, 0);
            // 值变化时写操作已记录；扫描周期未走完前仍回读到旧值。
            if (_pendingRaw is double pending)
            {
                if (_pendingReads > 0) _pendingReads--;
                else { value = pending; _rawValue = pending; _pendingRaw = null; }
            }
            IReadOnlyList<RawTagValue> readings = plan.Tags
                .Select(tag => new RawTagValue(tag.Id, value, TagQuality.Good, 1234567, null))
                .ToList();
            return Task.FromResult(readings);
        }

        public Task WriteAsync(Device device, Tag tag, double value, CancellationToken cancellationToken = default)
        {
            WrittenValues.Enqueue(value);
            _pendingRaw = value;
            _pendingReads = ScanCyclesBeforeFeedback;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() { Disconnect(); return ValueTask.CompletedTask; }
    }

    private sealed class Factory(IDeviceDriver driver, DriverCapabilities capabilities) : IDeviceDriverFactory
    {
        public IDeviceDriver Create(Device device) => driver;
        public DriverCapabilities GetCapabilities(Device device) => capabilities;
    }

    private sealed class AlarmSink : IAlarmSink
    {
        public Task<int> RaiseDeviceOfflineAsync(Device device, string? message, long ts, CancellationToken cancellationToken = default) => Task.FromResult(1);
        public Task RecoverDeviceOfflineAsync(int alarmEventId, long ts, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class Snapshot(Tag tag) : IConfigSnapshot
    {
        public Device Device { get; } = new() { Id = 1, Name = "plc", Enabled = true, PollIntervalMs = 100, TimeoutMs = 1000 };
        public IReadOnlyList<Device> Devices => [Device];
        public IReadOnlyList<Tag> Tags => [tag];
        public IReadOnlyList<AlarmRule> AlarmRules => [];
        public int Version => 1;
        public long LoadedAt => 0;
        public Task ReloadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public bool TryGetTag(int id, out Tag found) { found = tag; return id == tag.Id; }
        public bool TryGetDevice(int id, out Device found) { found = Device; return id == Device.Id; }
    }
}