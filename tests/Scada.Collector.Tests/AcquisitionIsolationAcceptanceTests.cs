using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Xunit.Abstractions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scada.Collector.Modbus;
using Scada.Core.Acquisition;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Core.Protocols;
using Scada.Engine.Acquisition;
using Scada.Engine.Realtime;

namespace Scada.Collector.Tests;

/// <summary>计时敏感用例独占执行，避免与其他测试类的并行负载互相干扰 P95 采样。</summary>
[CollectionDefinition("AcquisitionTiming", DisableParallelization = true)]
public sealed class AcquisitionTimingCollection;

/// <summary>
/// P1-09 数据采集自适应调度与故障隔离的验收测试：
/// 50 台设备中 1 台持续超时时其他设备 P95 采集周期增幅 ≤10%、批量读取与逐点读取一致、
/// 通信恢复自动续采、离线重连封顶、诊断可查看实际周期/超时次数/通信耗时，以及负载预测。
/// </summary>
[Collection("AcquisitionTiming")]
public class AcquisitionIsolationAcceptanceTests(ITestOutputHelper output)
{
    [Fact]
    public async Task FiftyDevicesWithOnePersistentTimeoutKeepHealthyDevicesP95WithinTenPercent()
    {
        const int healthyCount = 49;
        const int slowId = 50;
        var config = new MutableConfig();
        var drivers = new Dictionary<int, ProbeDriver>();
        for (var id = 1; id <= healthyCount; id++)
        {
            config.DeviceList.Add(new Device
            {
                Id = id, Name = $"dev{id}", Enabled = true, PollIntervalMs = 100, TimeoutMs = 500, Protocol = ProtocolType.ModbusTcp
            });
            config.TagList.Add(new Tag
            {
                Id = id, DeviceId = id, Kind = TagKind.Physical, Name = $"t{id}",
                Area = TagArea.HoldingRegister, DataType = TagDataType.UInt16
            });
            drivers[id] = new ProbeDriver(id, (_, _, plan, _) =>
            {
                IReadOnlyList<RawTagValue> values = plan.Tags.Select(tag => new RawTagValue(tag.Id, 1)).ToArray();
                return Task.FromResult(values);
            });
        }

        var slowDevice = new Device
        {
            Id = slowId, Name = "slow", Enabled = false, PollIntervalMs = 100, TimeoutMs = 120, Protocol = ProtocolType.ModbusTcp
        };
        config.DeviceList.Add(slowDevice);
        config.TagList.Add(new Tag
        {
            Id = slowId, DeviceId = slowId, Kind = TagKind.Physical, Name = "t50",
            Area = TagArea.HoldingRegister, DataType = TagDataType.UInt16
        });
        drivers[slowId] = new ProbeDriver(slowId, async (_, _, _, ct) =>
        {
            await Task.Delay(80, ct);
            throw new TimeoutException("simulated persistent timeout");
        });

        var settings = new ScadaSettings
        {
            CollectorReconnectBaseMs = 100,
            CollectorReconnectMaxMs = 400,
            CollectorReconnectStableMs = 500,
            CollectorAdaptiveSchedulingEnabled = true,
            CollectorMaxSlowdownFactor = 4,
            CollectorSlowRecoverySamples = 2,
            CollectorSlowCommRatio = 0.8,
        };
        using var bus = new RealtimeBus();
        var engine = new CollectorEngine(config, new DriverMap(drivers), new ReadPlanBuilder(), new RealtimeCache(), bus,
            new NoopAlarmSink(), Options.Create(settings), NullLogger<CollectorEngine>.Instance);
        try
        {
            await engine.StartAsync(CancellationToken.None);
            await WaitUntilAsync(() => engine.GetStatuses().Count == healthyCount && engine.GetStatuses().All(x => x.Online), 8000);

            // Windows 默认 15.6ms 定时器粒度会让 100ms 周期出现 ±15ms 的量化台阶（本身已超过 10% 判定线），
            // 测量窗口内提升到 1ms 分辨率，使 P95 反映调度隔离本身而不是系统定时器量化误差。
            var timerRaised = OperatingSystem.IsWindows() && TimeBeginPeriod(1) == 0;
            try
            {
                await MeasureIsolationAsync();
            }
            finally
            {
                if (timerRaised) TimeEndPeriod(1);
            }
            return;

            async Task MeasureIsolationAsync()
            {
                // 做 3 轮「基线（慢设备停用）→ 叠加（慢设备持续超时）」独立采样，取增幅中位数判定，
                // 抵消共享测试机瞬时 CPU 负载波动对 P95 的干扰；每轮窗口 1.8s（约 18 个采样周期）。
                var ratios = new List<double>();
                var details = new List<string>();
                for (var trial = 1; trial <= 3; trial++)
                {
                    if (slowDevice.Enabled)
                    {
                        slowDevice.Enabled = false;
                        config.BumpCollection();
                        engine.RequestReload();
                        await WaitUntilAsync(() => engine.GetStatuses().Count == healthyCount, 5000);
                        await Task.Delay(400);
                    }
                    var baselineStart = Environment.TickCount64;
                    await Task.Delay(1800);
                    var baselineEnd = Environment.TickCount64;
                    var baselineP95 = P95IntervalMs(drivers, healthyCount, baselineStart, baselineEnd);
                    Assert.True(double.IsFinite(baselineP95) && baselineP95 > 0, $"第 {trial} 轮基线 P95 应可测，实际 {baselineP95}");

                    // 第 50 台设备上线并持续超时。
                    slowDevice.Enabled = true;
                    config.BumpCollection();
                    engine.RequestReload();
                    var attemptsBefore = drivers[slowId].ReadAttempts;
                    await WaitUntilAsync(() => drivers[slowId].ReadAttempts >= attemptsBefore + 2, 5000);
                    await Task.Delay(150);

                    var activeStart = Environment.TickCount64;
                    await Task.Delay(1800);
                    var activeEnd = Environment.TickCount64;
                    var activeP95 = P95IntervalMs(drivers, healthyCount, activeStart, activeEnd);
                    var ratio = activeP95 / baselineP95;
                    ratios.Add(ratio);
                    details.Add($"第 {trial} 轮 基线 {baselineP95:0.0}ms → 叠加 {activeP95:0.0}ms（{(ratio - 1) * 100:+0.0;-0.0}%）");
                    output.WriteLine(details[^1]);
                }
                var medianRatio = ratios.OrderBy(x => x).ElementAt(ratios.Count / 2);
                Assert.True(medianRatio <= 1.10,
                    $"1 台设备持续超时后，其他 49 台设备 P95 采集周期增幅应 ≤10%（3 轮中位数）：{string.Join("；", details)}");
                Assert.All(engine.GetStatuses().Where(x => x.DeviceId <= healthyCount), status =>
                {
                    Assert.True(status.Online, $"健康设备 {status.DeviceId} 应保持在线");
                    Assert.Equal(0, status.TimeoutCount);
                });

                // 故障设备自身进入超时统计 + 封顶退避/慢设备降速隔离。
                await WaitUntilAsync(() => engine.GetDiagnostics(slowId) is { Metrics.Errors.Timeout: >= 1 } d
                    && d.ScanLanes!.Any(lane => lane.Timeouts >= 1), 3000);
                var slowDiag = engine.GetDiagnostics(slowId)!;
                Assert.Equal(0, slowDiag.Quality.Good);
                Assert.True(slowDiag.Metrics.Errors!.Timeout >= 1, $"慢设备应记录超时次数，实际 {slowDiag.Metrics.Errors.Timeout}");
                Assert.Contains(slowDiag.ScanLanes!, lane => lane.Timeouts >= 1);
                Assert.NotNull(slowDiag.Adaptive);
                Assert.True(slowDiag.Adaptive!.ThrottleFactor > 1 || slowDiag.Adaptive.NextConnectTs is not null,
                    "持续超时的设备应进入退避或慢设备隔离降速");
            }
        }
        finally
        {
            await engine.StopAsync(CancellationToken.None);
            engine.Dispose();
        }
    }

    [DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
    private static extern uint TimeBeginPeriod(uint uPeriod);

    [DllImport("winmm.dll", EntryPoint = "timeEndPeriod")]
    private static extern uint TimeEndPeriod(uint uPeriod);

    [Fact]
    public async Task BatchReadResultsMatchPointByPointReadsForModbus()
    {
        await using var server = new ModbusTcpDriverTests.FakeModbusServer(80);
        for (var i = 0; i < 20; i++) server.WriteFloat(i * 2, 100f + i * 1.25f);
        server.WriteRegister(53, 4242);

        var device = new Device
        {
            Id = 1, Protocol = ProtocolType.ModbusTcp, Host = "127.0.0.1", Port = server.Port, TimeoutMs = 2000, PollIntervalMs = 100
        };
        var tags = new List<Tag>();
        for (var i = 0; i < 20; i++)
            tags.Add(new Tag
            {
                Id = i + 1, DeviceId = 1, Name = $"f{i}", Area = TagArea.HoldingRegister,
                Address = i * 2, DataType = TagDataType.Float
            });
        tags.Add(new Tag
        {
            Id = 21, DeviceId = 1, Name = "u53", Area = TagArea.HoldingRegister, Address = 53, DataType = TagDataType.UInt16
        });

        var builder = new ReadPlanBuilder();
        var mergedPlan = builder.Build(device, tags);
        var block = Assert.Single(mergedPlan.Blocks);
        Assert.Equal(0, block.StartAddress);
        Assert.Equal(54, block.Length); // 连续 40 个寄存器 + 桥接 13 个空洞寄存器 + 地址 53

        await using var driver = new ModbusTcpDriver(NullLogger<ModbusTcpDriver>.Instance);
        await driver.ConnectAsync(device);
        var batch = (await driver.ReadAsync(device, mergedPlan)).ToDictionary(x => x.TagId);

        var single = new Dictionary<int, RawTagValue>();
        foreach (var tag in tags)
        {
            var plan = builder.Build(device, [tag]);
            var values = await driver.ReadAsync(device, plan);
            var value = Assert.Single(values);
            single[value.TagId] = value;
        }

        Assert.Equal(tags.Count, batch.Count);
        foreach (var tag in tags)
        {
            Assert.Equal(single[tag.Id].Quality, batch[tag.Id].Quality);
            Assert.Equal(single[tag.Id].Value, batch[tag.Id].Value, 6);
            Assert.Equal(single[tag.Id].Text, batch[tag.Id].Text);
            Assert.Null(batch[tag.Id].Error);
        }
        Assert.Equal(TagQuality.Good, batch[1].Quality);
        Assert.Equal(100f, batch[1].Value, 3);
        Assert.Equal(100f + 19 * 1.25f, batch[20].Value, 3);
        Assert.Equal(4242, batch[21].Value);
    }

    [Fact]
    public async Task AcquisitionResumesAutomaticallyAfterCommunicationRecovers()
    {
        var config = new MutableConfig();
        var device = new Device { Id = 1, Name = "dev", Enabled = true, PollIntervalMs = 100, TimeoutMs = 200 };
        config.DeviceList.Add(device);
        var tag = new Tag { Id = 1, DeviceId = 1, Kind = TagKind.Physical, Name = "t", Area = TagArea.HoldingRegister, DataType = TagDataType.UInt16 };
        config.TagList.Add(tag);
        var driver = new ProbeDriver(1, (_, _, _, _) =>
        {
            IReadOnlyList<RawTagValue> values = [new RawTagValue(1, 7)];
            return Task.FromResult(values);
        }) { FailReads = true };
        var settings = new ScadaSettings
        {
            CollectorReconnectBaseMs = 80, CollectorReconnectMaxMs = 240, CollectorReconnectStableMs = 400
        };
        using var bus = new RealtimeBus();
        var cache = new RealtimeCache();
        var engine = new CollectorEngine(config, new DriverMap(new Dictionary<int, ProbeDriver> { [1] = driver }),
            new ReadPlanBuilder(), cache, bus, new NoopAlarmSink(), Options.Create(settings), NullLogger<CollectorEngine>.Instance);
        try
        {
            await engine.StartAsync(CancellationToken.None);
            await WaitUntilAsync(() => engine.GetDiagnostics(1) is { State: "Offline" }, 4000);
            Assert.NotEqual(TagQuality.Good, cache.Get(1)?.Quality);

            // 通信恢复：不调用 RequestReconnect，采集任务按退避自动重连并恢复合格值。
            driver.FailReads = false;
            await WaitUntilAsync(() => engine.GetDiagnostics(1) is { State: "Online" }
                && cache.Get(1) is { Quality: TagQuality.Good } value && Math.Abs(value.Value - 7) < 0.001, 6000);
            Assert.True(driver.ConnectAttempts >= 2, $"应自动重连，实际连接尝试 {driver.ConnectAttempts} 次");
            var recovered = engine.GetDiagnostics(1)!;
            Assert.Null(recovered.Metrics.NextRetryTs);
            Assert.Equal(0, recovered.Metrics.ConsecutiveFailures);
            Assert.Equal(TagQuality.Good, Assert.Single(recovered.Points).Quality);
        }
        finally
        {
            await engine.StopAsync(CancellationToken.None);
            engine.Dispose();
        }
    }

    [Fact]
    public async Task OfflineDeviceReconnectIsCappedAndNotAcceleratedByRepeatedRequests()
    {
        var config = new MutableConfig();
        config.DeviceList.Add(new Device { Id = 1, Name = "offline", Enabled = true, PollIntervalMs = 100, TimeoutMs = 400 });
        var tag = new Tag { Id = 1, DeviceId = 1, Kind = TagKind.Physical, Name = "t", Area = TagArea.HoldingRegister, DataType = TagDataType.UInt16 };
        config.TagList.Add(tag);
        var driver = new ProbeDriver(1, (_, _, _, _) => Task.FromResult<IReadOnlyList<RawTagValue>>([new RawTagValue(1, 1)]))
        {
            FailConnections = true
        };
        var settings = new ScadaSettings
        {
            CollectorReconnectBaseMs = 100, CollectorReconnectMaxMs = 400, CollectorReconnectStableMs = 500
        };
        using var bus = new RealtimeBus();
        var engine = new CollectorEngine(config, new DriverMap(new Dictionary<int, ProbeDriver> { [1] = driver }),
            new ReadPlanBuilder(), new RealtimeCache(), bus, new NoopAlarmSink(), Options.Create(settings), NullLogger<CollectorEngine>.Instance);
        try
        {
            await engine.StartAsync(CancellationToken.None);
            await WaitUntilAsync(() => driver.ConnectAttempts >= 1, 3000);

            // 退避期间持续尝试写、即时读取与探针：都不得绕过退避期限触发额外重连。
            for (var i = 0; i < 20; i++)
            {
                var write = await engine.WriteAsync(1, tag, 1);
                Assert.False(write.Success);
                await Assert.ThrowsAnyAsync<IOException>(() => engine.ReadAsync(1, [1]));
                await Task.Delay(30);
            }
            await Task.Delay(1200);

            var attempts = driver.ConnectAttempts;
            var attemptsWindow = driver.ConnectTimestamps.ToArray();
            Assert.InRange(attempts, 2, 10);
            // 后续连接间隔应随封顶退避拉长到接近上限，而不是保持最小间隔。
            var gaps = attemptsWindow.Zip(attemptsWindow.Skip(1), (a, b) => b - a).ToArray();
            Assert.True(gaps.Length >= 2, $"离线期间应有多次封顶重连尝试，实际 {attempts} 次");
            Assert.All(gaps.Skip(Math.Min(2, gaps.Length - 1)), gap => Assert.True(gap >= 200, $"封顶退避后的重连间隔过短：{gap}ms"));
            var snapshot = engine.GetDiagnostics(1)!;
            Assert.NotNull(snapshot.Adaptive);
            Assert.InRange(snapshot.Adaptive!.ReconnectBackoffMs, 0, 400);
            Assert.NotNull(snapshot.Adaptive.NextConnectTs);
            Assert.True(snapshot.Adaptive.NextConnectTs >= snapshot.CapturedTs);
            Assert.True(snapshot.Metrics.ConnectFailures >= 1);
        }
        finally
        {
            await engine.StopAsync(CancellationToken.None);
            engine.Dispose();
        }
    }

    [Fact]
    public async Task DiagnosticsExposeActualCycleTimeoutCountAndCommunicationTime()
    {
        var config = new MutableConfig();
        config.DeviceList.Add(new Device { Id = 1, Name = "diag", Enabled = true, PollIntervalMs = 100, TimeoutMs = 200 });
        config.TagList.Add(new Tag { Id = 1, DeviceId = 1, Kind = TagKind.Physical, Name = "t", Area = TagArea.HoldingRegister, DataType = TagDataType.UInt16 });
        var driver = new ProbeDriver(1, (_, _, _, _) => Task.FromResult<IReadOnlyList<RawTagValue>>([new RawTagValue(1, 5)]))
        {
            ReadDelayMs = 15
        };
        using var bus = new RealtimeBus();
        var engine = new CollectorEngine(config, new DriverMap(new Dictionary<int, ProbeDriver> { [1] = driver }),
            new ReadPlanBuilder(), new RealtimeCache(), bus, new NoopAlarmSink(), Options.Create(new ScadaSettings()), NullLogger<CollectorEngine>.Instance);
        try
        {
            await engine.StartAsync(CancellationToken.None);
            await WaitUntilAsync(() => engine.GetDiagnostics(1) is { State: "Online" } d && d.Metrics.PollSuccesses >= 5, 5000);

            var snapshot = engine.GetDiagnostics(1)!;
            var lane = Assert.Single(snapshot.ScanLanes!);
            Assert.Equal(100, lane.TargetIntervalMs);
            Assert.Equal(AcquisitionLevel.L1, lane.Level);
            Assert.True(lane.Successes >= 4, $"成功样本数 {lane.Successes}");
            Assert.True(lane.ActualIntervalAvgMs > 60 && lane.ActualIntervalAvgMs < 300, $"实际采集周期均值 {lane.ActualIntervalAvgMs:0.0}ms");
            Assert.True(lane.ActualIntervalP95Ms >= lane.ActualIntervalAvgMs - 0.001);
            Assert.True(lane.CommAvgMs >= 10, $"通信耗时均值 {lane.CommAvgMs:0.0}ms 应覆盖 15ms 延迟");
            Assert.True(lane.CommP95Ms >= lane.CommAvgMs - 0.001);
            Assert.Equal(0, lane.Timeouts);
            Assert.NotNull(snapshot.Adaptive);
            Assert.NotNull(snapshot.LoadForecast);
            var forecastLane = Assert.Single(snapshot.LoadForecast!.Lanes);
            Assert.Equal(100, forecastLane.TargetIntervalMs);
            Assert.True(forecastLane.EstimatedPollMs >= 10, "负载预测应使用实测通信耗时");

            var status = Assert.Single(engine.GetStatuses());
            Assert.True(status.ActualCycleMs > 0);
            Assert.Equal(0, status.TimeoutCount);

            // 读超时后：超时次数、设备级统计与退避状态都可见。
            driver.TimeoutReads = true;
            await WaitUntilAsync(() => engine.GetDiagnostics(1) is { Metrics.Errors.Timeout: >= 1 } d && d.ScanLanes!.Any(x => x.Timeouts >= 1), 3000);
            await WaitUntilAsync(() => Assert.Single(engine.GetStatuses()).TimeoutCount >= 1, 3000);
            var offline = engine.GetDiagnostics(1)!;
            Assert.Equal(TagQuality.CommFailure, Assert.Single(offline.Points).Quality);
            Assert.NotNull(offline.Adaptive!.NextConnectTs);
            Assert.True(offline.Adaptive.ReconnectBackoffMs > 0);
        }
        finally
        {
            await engine.StopAsync(CancellationToken.None);
            engine.Dispose();
        }
    }

    [Fact]
    public void LoadForecastServiceAggregatesDevicesAndSharedChannel()
    {
        var config = new MutableConfig();
        config.DeviceList.Add(new Device { Id = 1, Name = "d1", Protocol = ProtocolType.ModbusTcp, PollIntervalMs = 100, ChannelId = 5 });
        config.DeviceList.Add(new Device { Id = 2, Name = "d2", Protocol = ProtocolType.ModbusTcp, PollIntervalMs = 100, ChannelId = 5 });
        config.TagList.Add(new Tag { Id = 1, DeviceId = 1, Kind = TagKind.Physical, Name = "a", Address = 0, DataType = TagDataType.UInt16 });
        config.TagList.Add(new Tag { Id = 2, DeviceId = 2, Kind = TagKind.Physical, Name = "b", Address = 0, DataType = TagDataType.UInt16 });
        var settings = new ScadaSettings
        {
            CollectorLoadBlockEstimateMs = 5, CollectorLoadPollOverheadMs = 2,
            CollectorLoadWarnPercent = 75, CollectorLoadSaturatedPercent = 100
        };
        var service = new AcquisitionLoadForecastService(config, Options.Create(settings), new ReadPlanBuilder());

        var overview = service.GetOverview();

        Assert.Equal(2, overview.DeviceCount);
        var channel = Assert.Single(overview.Channels);
        Assert.Equal(5, channel.ChannelId);
        Assert.Equal(2, channel.DeviceCount);
        // 每台：100ms 周期、1 个读块 → 2ms 固定 + 5ms/块 = 7ms/轮 → 7% 占用；同通道相加 14%。
        Assert.Equal(14, channel.UtilizationPercent, 2);
        Assert.Equal(20, channel.TransactionsPerSecond, 2);
        var device = service.GetDevice(1)!;
        Assert.Equal(7, device.UtilizationPercent, 2);
        Assert.True(device.BatchReadEnabled);
        Assert.Equal(AcquisitionLevel.L1, device.Level);
        Assert.Equal(5, device.ChannelId);
        Assert.Single(device.Lanes);
        Assert.Null(service.GetDevice(999));
    }

    private static double P95IntervalMs(Dictionary<int, ProbeDriver> drivers, int healthyCount, long windowStart, long windowEnd)
    {
        var intervals = new List<double>();
        for (var id = 1; id <= healthyCount; id++)
        {
            var timestamps = drivers[id].ReadTimestamps.ToArray()
                .Where(ts => ts >= windowStart && ts <= windowEnd)
                .ToArray();
            for (var i = 1; i < timestamps.Length; i++) intervals.Add(timestamps[i] - timestamps[i - 1]);
        }
        if (intervals.Count == 0) return 0;
        intervals.Sort();
        return intervals[(int)Math.Ceiling(intervals.Count * 0.95) - 1];
    }

    private static async Task WaitUntilAsync(Func<bool> predicate, int timeoutMs)
    {
        using var timeout = new CancellationTokenSource(timeoutMs);
        while (!predicate()) await Task.Delay(15, timeout.Token);
    }

    private sealed class MutableConfig : IConfigSnapshot
    {
        public List<Device> DeviceList { get; } = [];
        public List<Tag> TagList { get; } = [];
        public IReadOnlyList<Device> Devices => DeviceList;
        public IReadOnlyList<Tag> Tags => TagList;
        public IReadOnlyList<AlarmRule> AlarmRules => [];
        public int Version { get; private set; } = 1;
        public int CollectionVersion { get; private set; }
        public long LoadedAt => 0;
        public void BumpCollection() { Version++; CollectionVersion++; }
        public Task ReloadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public bool TryGetTag(int tagId, out Tag tag)
        {
            tag = TagList.FirstOrDefault(x => x.Id == tagId)!;
            return tag is not null;
        }
        public bool TryGetDevice(int deviceId, out Device device)
        {
            device = DeviceList.FirstOrDefault(x => x.Id == deviceId)!;
            return device is not null;
        }
    }

    private sealed class DriverMap(Dictionary<int, ProbeDriver> drivers) : IDeviceDriverFactory
    {
        public IDeviceDriver Create(Device device) => drivers[device.Id];
        public DriverCapabilities GetCapabilities(Device device) => DriverCapabilityCatalog.For(device.Protocol);
    }

    private sealed class NoopAlarmSink : IAlarmSink
    {
        public Task<int> RaiseDeviceOfflineAsync(Device device, string? message, long ts, CancellationToken cancellationToken = default) => Task.FromResult(1);
        public Task RecoverDeviceOfflineAsync(int alarmEventId, long ts, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class ProbeDriver(
        int deviceId,
        Func<ProbeDriver, Device, ReadPlan, CancellationToken, Task<IReadOnlyList<RawTagValue>>> read) : IDeviceDriver
    {
        public int DeviceId => deviceId;
        public bool IsConnected { get; private set; }
        public string? LastError => null;
        public volatile bool FailConnections;
        public volatile bool FailReads;
        public volatile bool TimeoutReads;
        public int ReadDelayMs;
        public int ConnectAttempts;
        public int ReadAttempts;
        public ConcurrentQueue<long> ConnectTimestamps { get; } = new();
        public ConcurrentQueue<long> ReadTimestamps { get; } = new();

        public Task ConnectAsync(Device device, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref ConnectAttempts);
            ConnectTimestamps.Enqueue(Environment.TickCount64);
            if (FailConnections) throw new IOException("simulated offline");
            IsConnected = true;
            return Task.CompletedTask;
        }

        public void Disconnect() => IsConnected = false;

        public async Task<IReadOnlyList<RawTagValue>> ReadAsync(Device device, ReadPlan plan, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref ReadAttempts);
            ReadTimestamps.Enqueue(Environment.TickCount64);
            if (ReadDelayMs > 0) await Task.Delay(ReadDelayMs, cancellationToken);
            if (TimeoutReads) throw new TimeoutException("simulated read timeout");
            if (FailReads) throw new IOException("simulated read failure");
            return await read(this, device, plan, cancellationToken);
        }

        public Task WriteAsync(Device device, Tag tag, double value, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() { Disconnect(); return ValueTask.CompletedTask; }
    }
}