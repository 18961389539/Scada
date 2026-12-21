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

public class CollectorIsolationTests
{
    [Fact]
    public async Task StuckIoOnOneDeviceKeepsOthersCollectingAndProtectsWritesUntilOldWorkerExits()
    {
        var first = new ControllableDriver();
        var replacement = new ControllableDriver();
        var other = new ControllableDriver();
        var config = new TwoDeviceConfig();
        var factory = new PerDeviceFactory(first, replacement, other);
        var cache = new RealtimeCache();
        using var bus = new RealtimeBus();
        using var engine = new CollectorEngine(config, factory, new ReadPlanBuilder(), cache, bus, new AlarmSink(),
            Options.Create(new ScadaSettings
            {
                CommandTimeoutMs = 1000,
                CollectorWorkerStopGraceMs = 150,
                CollectorStuckIoGraceSeconds = 0
            }), NullLogger<CollectorEngine>.Instance);

        await engine.StartAsync(CancellationToken.None);
        try
        {
            await UntilAsync(() => engine.GetStatuses().Count(x => x.Online) == 2);

            // 设备 1 的驱动阻塞在 I/O 且不响应取消。
            first.BlockReads = true;
            await first.ReadBlocked.Task.WaitAsync(TimeSpan.FromSeconds(3));
            var otherReads = Volatile.Read(ref other.Reads);

            // 只改设备 1 的配置，触发该设备重建。
            config.Devices[0].PollIntervalMs = 200;
            config.CollectionVersion++;
            engine.RequestReload();
            await UntilAsync(() => engine.GetDiagnostics(1) is { State: "Stopping", ConfigurationPending: false });
            Assert.False(engine.IsDeviceQuiescent(1));

            // 旧工作实例未退出前保持写入保护：命令被拒绝，旧驱动收不到写入。
            var blockedWrite = await engine.WriteAsync(1, config.Tags[0], 20);
            Assert.False(blockedWrite.Success);
            Assert.Equal(GatewayCommandOutcome.NotSent, blockedWrite.Outcome);
            Assert.Contains("旧采集 I/O 尚未退出", blockedWrite.Message);
            Assert.Equal(0, first.WriteCount);

            // 设备 2 持续采集，并且可以正常写入。
            await UntilAsync(() => Volatile.Read(ref other.Reads) >= otherReads + 3);
            var otherWrite = await engine.WriteAsync(2, config.Tags[1], 30);
            Assert.True(otherWrite.Success, otherWrite.Message);
            Assert.Equal(1, other.WriteCount);

            // 旧任务未退出前不会创建新工作实例。
            Assert.Equal(1, factory.CreatedFor(1));

            // 释放旧 I/O：旧任务退出后才重建，新实例接手后写入保护解除。
            first.ReleaseReads.TrySetResult();
            await UntilAsync(() => engine.GetStatuses().Any(x => x.DeviceId == 1 && x.Online) && factory.CreatedFor(1) == 2, seconds: 10);
            Assert.Equal(2, factory.CreatedFor(1));
            var after = await engine.WriteAsync(1, config.Tags[0], 20);
            Assert.True(after.Success, after.Message);
            Assert.Equal(0, first.WriteCount);
            Assert.Equal(1, replacement.WriteCount);
        }
        finally
        {
            first.BlockReads = false;
            first.ReleaseReads.TrySetResult();
            await engine.StopAsync(CancellationToken.None);
        }
    }

    private static async Task UntilAsync(Func<bool> condition, int seconds = 5)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        while (!condition()) await Task.Delay(20, timeout.Token);
    }

    private sealed class TwoDeviceConfig : IConfigSnapshot
    {
        public Device Device1 { get; } = new() { Id = 1, Name = "stuck-plc", Enabled = true, PollIntervalMs = 100, TimeoutMs = 1000 };
        public Device Device2 { get; } = new() { Id = 2, Name = "healthy-plc", Enabled = true, PollIntervalMs = 100, TimeoutMs = 1000 };
        public IReadOnlyList<Device> Devices { get; }
        public IReadOnlyList<Tag> Tags { get; }
        public IReadOnlyList<AlarmRule> AlarmRules => [];
        public int Version => 1;
        public int CollectionVersion { get; set; } = 1;
        public long LoadedAt => 0;

        public TwoDeviceConfig()
        {
            Devices = [Device1, Device2];
            Tags =
            [
                new Tag { Id = 1, DeviceId = 1, Name = "t1", Area = TagArea.HoldingRegister, DataType = TagDataType.UInt16, Writable = true },
                new Tag { Id = 2, DeviceId = 2, Name = "t2", Area = TagArea.HoldingRegister, DataType = TagDataType.UInt16, Writable = true }
            ];
        }

        public Task ReloadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public bool TryGetTag(int tagId, out Tag tag) { tag = Tags.Single(x => x.Id == tagId); return true; }
        public bool TryGetDevice(int deviceId, out Device device) { device = Devices.Single(x => x.Id == deviceId); return true; }
    }

    private sealed class PerDeviceFactory(ControllableDriver first, ControllableDriver replacement, ControllableDriver other) : IDeviceDriverFactory
    {
        private readonly Dictionary<int, int> _created = new();
        public int CreatedFor(int deviceId) { lock (_created) return _created.GetValueOrDefault(deviceId); }

        public IDeviceDriver Create(Device device)
        {
            lock (_created)
            {
                var count = _created.GetValueOrDefault(device.Id) + 1;
                _created[device.Id] = count;
                if (device.Id == 1) return count == 1 ? first : replacement;
                return other;
            }
        }
    }

    private sealed class ControllableDriver : IDeviceDriver
    {
        public bool IsConnected { get; private set; }
        public string? LastError => null;
        public volatile bool BlockReads;
        public int Reads;
        public int WriteCount;
        public double RawValue = 100;
        public ConcurrentQueue<double> WrittenValues { get; } = new();
        public TaskCompletionSource ReadBlocked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseReads { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task ConnectAsync(Device device, CancellationToken cancellationToken = default) { IsConnected = true; return Task.CompletedTask; }
        public void Disconnect() => IsConnected = false;

        public async Task<IReadOnlyList<RawTagValue>> ReadAsync(Device device, ReadPlan plan, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Reads);
            if (BlockReads)
            {
                ReadBlocked.TrySetResult();
                // 模拟不响应取消的阻塞 I/O。
                await ReleaseReads.Task;
            }
            return plan.Tags.Select(tag => new RawTagValue(tag.Id, RawValue, TagQuality.Good, 1, null)).ToList();
        }

        public Task WriteAsync(Device device, Tag tag, double value, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref WriteCount);
            WrittenValues.Enqueue(value);
            RawValue = value;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() { Disconnect(); return ValueTask.CompletedTask; }
    }

    private sealed class AlarmSink : IAlarmSink
    {
        public Task<int> RaiseDeviceOfflineAsync(Device device, string? message, long ts, CancellationToken cancellationToken = default) => Task.FromResult(1);
        public Task RecoverDeviceOfflineAsync(int alarmEventId, long ts, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}