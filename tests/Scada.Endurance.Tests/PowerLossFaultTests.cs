using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scada.Collector;
using Scada.Collector.Simulation;
using Scada.Core;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Engine.Realtime;

namespace Scada.Endurance.Tests;

/// <summary>
/// PLC 突然断电故障注入：被断电设备连接失败并明确离线（离线报警可追踪），
/// 同站其他设备继续采集不受影响；恢复供电后无需重启自动重连并恢复出数。
/// </summary>
public sealed class PowerLossFaultTests
{
    [Fact]
    public async Task PlcPowerLossIsolatesFaultyDeviceWhileOtherDevicesContinue()
    {
        var profile = EnduranceProfile.Current;
        using var monitor = new EnduranceMonitor(nameof(PlcPowerLossIsolatesFaultyDeviceWhileOtherDevicesContinue), profile);

        const int faultyDeviceId = 1;
        var devices = new List<Device>
        {
            new() { Id = 1, Name = "PLC-1-突然断电", Enabled = true, SimulationEnabled = true, PollIntervalMs = 100, TimeoutMs = 500, AreaId = Area.DefaultId },
            new() { Id = 2, Name = "PLC-2-正常", Enabled = true, SimulationEnabled = true, PollIntervalMs = 100, TimeoutMs = 500, AreaId = Area.DefaultId },
            new() { Id = 3, Name = "PLC-3-正常", Enabled = true, SimulationEnabled = true, PollIntervalMs = 100, TimeoutMs = 500, AreaId = Area.DefaultId }
        };
        const int tagsPerDevice = 5;
        var tags = new List<Tag>();
        var id = 0;
        foreach (var device in devices)
            for (var i = 0; i < tagsPerDevice; i++)
                tags.Add(new Tag
                {
                    Id = ++id, DeviceId = device.Id, Name = $"P{device.Id}-{i}", Kind = TagKind.Physical,
                    Area = TagArea.HoldingRegister, Address = i, DataType = TagDataType.Float, MinValue = 0, MaxValue = 100,
                    ArchiveMode = ArchiveMode.None
                });
        var tagsByDevice = tags.GroupBy(t => t.DeviceId).ToDictionary(g => g.Key!.Value, g => g.Select(t => t.Id).ToArray());

        var snapshot = new EnduranceConfigSnapshot(devices, tags);
        var runtime = new SimulationRuntime();
        var power = new PowerCutController();
        var bus = new RealtimeBus();
        var cache = new RealtimeCache();
        var alarmSink = new RecordingAlarmSink();
        var settings = new ScadaSettings
        {
            LocalCollectionEnabled = true,
            CollectorWorkerStopGraceMs = 2_000,
            CollectorReconnectBaseMs = 50,
            CollectorReconnectMaxMs = 200,
            CollectorReconnectStableMs = 0
        };
        var engine = new CollectorEngine(
            snapshot,
            new PowerCutDriverFactory(new SimulationDriverFactory(runtime), power),
            new ReadPlanBuilder(),
            cache,
            bus,
            alarmSink,
            Options.Create(settings),
            NullLogger<CollectorEngine>.Instance);

        try
        {
            await engine.StartAsync(CancellationToken.None);
            await EnduranceWait.UntilAsync(
                () => engine.GetStatuses().Count == devices.Count
                    && engine.GetStatuses().All(x => x.Online)
                    && tags.All(t => cache.Get(t.Id)?.Quality == TagQuality.Good),
                TimeSpan.FromSeconds(10), "三台 PLC 首次上线", monitor);

            var cycles = profile.FaultCycles;
            var recoveredCycles = 0;
            var healthyProgressRounds = 0;
            var offlineAlarmEvents = 0;
            for (var cycle = 0; cycle < cycles; cycle++)
            {
                monitor.CheckStall();
                var healthyTags = devices.Where(d => d.Id != faultyDeviceId).SelectMany(d => tagsByDevice[d.Id]).ToArray();
                var beforeSeqs = healthyTags.ToDictionary(t => t, t => cache.Get(t)?.Sequence ?? 0);
                var alarmsBefore = alarmSink.Raised;

                // 设备 1 突然断电：连接被拒绝/读超时，设备 2、3 保持正常。
                power.Cut(faultyDeviceId);
                monitor.FaultInjected("plc-power-loss");
                await EnduranceWait.UntilAsync(
                    () => engine.GetStatuses().Single(x => x.DeviceId == faultyDeviceId).Online == false
                        && cache.Get(tagsByDevice[faultyDeviceId][0])?.Quality == TagQuality.CommFailure
                        && alarmSink.Raised > alarmsBefore,
                    TimeSpan.FromSeconds(8), $"第 {cycle + 1} 次 PLC 断电未被采集识别为离线", monitor);
                monitor.FaultTraced("plc-power-loss");

                var exitAlarms = alarmSink.Events.Where(e => e.DeviceId == faultyDeviceId).ToArray();
                Assert.True(exitAlarms.Length >= cycle + 1 && !string.IsNullOrWhiteSpace(exitAlarms[^1].Reason),
                    "PLC 断电离线报警缺少明确原因");
                offlineAlarmEvents = exitAlarms.Length;

                // 断电保持期间：其他设备继续采集、序号持续推进，不能受故障设备拖累。
                await EnduranceWait.UntilAsync(
                    () => healthyTags.All(t => (cache.Get(t)?.Sequence ?? 0) > beforeSeqs[t] + 1),
                    TimeSpan.FromSeconds(5), $"第 {cycle + 1} 次 PLC 断电期间健康设备停止采集", monitor);
                var statusesDuringOutage = engine.GetStatuses();
                Assert.All(statusesDuringOutage.Where(x => x.DeviceId != faultyDeviceId), x => Assert.True(x.Online));
                Assert.False(statusesDuringOutage.Single(x => x.DeviceId == faultyDeviceId).Online);
                healthyProgressRounds++;

                // 恢复供电：自动重连并恢复 Good 质量。
                power.Restore(faultyDeviceId);
                var recoverWatch = Stopwatch.StartNew();
                await EnduranceWait.UntilAsync(
                    () => engine.GetStatuses().Single(x => x.DeviceId == faultyDeviceId).Online
                        && tagsByDevice[faultyDeviceId].All(t => cache.Get(t)?.Quality == TagQuality.Good),
                    TimeSpan.FromSeconds(10), $"第 {cycle + 1} 次 PLC 恢复供电后未自动重连", monitor);
                recoveredCycles++;
                monitor.Counter($"第 {cycle + 1} 次复电重连耗时 ms", recoverWatch.ElapsedMilliseconds);
            }

            await EnduranceWait.WithTimeoutAsync(engine.StopAsync(CancellationToken.None), TimeSpan.FromSeconds(10), "停止采集引擎", monitor);

            monitor.Counter("故障循环次数", cycles);
            monitor.Counter("断电期间其他设备持续采集次数", healthyProgressRounds);
            monitor.Counter("已自动恢复次数", recoveredCycles);
            monitor.Counter("PLC 断电离线报警次数", offlineAlarmEvents);
            monitor.Gate("PLC断电隔离", "其他设备正常采集",
                $"{healthyProgressRounds}/{cycles} 次断电期间其他设备持续采集，{recoveredCycles}/{cycles} 次复电自动重连",
                healthyProgressRounds == cycles && recoveredCycles == cycles);
            monitor.FinishAndAssert(unexpectedDataLoss: 0, duplicateControl: 0, requireLatency: false);
            Assert.Equal(cycles, recoveredCycles);
        }
        finally
        {
            try { await engine.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10)); } catch { }
        }
    }

    private sealed class SimulationDriverFactory(SimulationRuntime runtime) : IDeviceDriverFactory
    {
        public IDeviceDriver Create(Device device) => new SimulationDeviceDriver(runtime);
    }

    /// <summary>记录哪些设备处于断电状态（true=已断电）。</summary>
    private sealed class PowerCutController
    {
        private readonly ConcurrentDictionary<int, bool> _cut = new();

        public bool IsCut(int deviceId) => _cut.TryGetValue(deviceId, out var cut) && cut;

        public void Cut(int deviceId) => _cut[deviceId] = true;

        public void Restore(int deviceId) => _cut[deviceId] = false;
    }

    private sealed class PowerCutDriverFactory(IDeviceDriverFactory inner, PowerCutController power) : IDeviceDriverFactory
    {
        public IDeviceDriver Create(Device device) => new PowerCutDriver(device.Id, inner.Create(device), power);

        public DriverCapabilities GetCapabilities(Device device) => inner.GetCapabilities(device);
    }

    /// <summary>PLC 断电模拟驱动：断电时连接被拒绝、读操作抛 IOException，恢复后走原仿真驱动。</summary>
    private sealed class PowerCutDriver(int deviceId, IDeviceDriver inner, PowerCutController power) : IDeviceDriver
    {
        public bool IsConnected => !power.IsCut(deviceId) && inner.IsConnected;

        public string? LastError => power.IsCut(deviceId) ? "PLC 突然断电：连接中断" : inner.LastError;

        public Task ConnectAsync(Device device, CancellationToken cancellationToken = default)
        {
            if (power.IsCut(deviceId)) throw new IOException("PLC 突然断电：连接被拒绝");
            return inner.ConnectAsync(device, cancellationToken);
        }

        public void Disconnect() => inner.Disconnect();

        public Task<IReadOnlyList<RawTagValue>> ReadAsync(Device device, ReadPlan plan, CancellationToken cancellationToken = default)
        {
            if (power.IsCut(deviceId)) throw new IOException("PLC 突然断电：连接中断");
            return inner.ReadAsync(device, plan, cancellationToken);
        }

        public Task WriteAsync(Device device, Tag tag, double value, CancellationToken cancellationToken = default)
        {
            if (power.IsCut(deviceId)) throw new IOException("PLC 突然断电：无法写入");
            return inner.WriteAsync(device, tag, value, cancellationToken);
        }

        public Task WriteTextAsync(Device device, Tag tag, string value, CancellationToken cancellationToken = default)
        {
            if (power.IsCut(deviceId)) throw new IOException("PLC 突然断电：无法写入");
            return inner.WriteTextAsync(device, tag, value, cancellationToken);
        }

        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }
}