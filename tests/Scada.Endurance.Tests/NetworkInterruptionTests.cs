using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scada.Collector;
using Scada.Collector.Modbus;
using Scada.Collector.Simulation;
using Scada.Core;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Core.Simulation;
using Scada.Engine.Realtime;

namespace Scada.Endurance.Tests;

/// <summary>
/// 网络中断与自动重连：真实 Modbus TCP 链路断开/恢复、仿真通讯故障注入两种路径，
/// 验证采集不崩溃、设备离线可追踪、恢复后无需人工干预自动重连并继续采数。
/// </summary>
public sealed class NetworkInterruptionTests
{
    [Fact]
    public async Task ModbusLinkOutageAutoReconnectsAndResumesWithoutRestart()
    {
        var profile = EnduranceProfile.Current;
        using var temp = new TempDir("scada-endurance-net-");
        using var monitor = new EnduranceMonitor(nameof(ModbusLinkOutageAutoReconnectsAndResumesWithoutRestart), profile);
        await using var slave = new InterruptibleModbusSlave();

        var device = new Device
        {
            Id = 1,
            Name = "PLC-TCP-1",
            Enabled = true,
            Protocol = Scada.Core.Enums.ProtocolType.ModbusTcp,
            Host = "127.0.0.1",
            Port = slave.Port,
            StationNumber = 1,
            PollIntervalMs = 100,
            TimeoutMs = 800,
            AreaId = Area.DefaultId
        };
        var tags = new List<Tag>
        {
            new() { Id = 1, DeviceId = 1, Name = "Flow", Kind = TagKind.Physical, Area = TagArea.HoldingRegister, Address = 0, DataType = TagDataType.Float, ArchiveMode = ArchiveMode.None },
            new() { Id = 2, DeviceId = 1, Name = "Level", Kind = TagKind.Physical, Area = TagArea.HoldingRegister, Address = 2, DataType = TagDataType.Float, ArchiveMode = ArchiveMode.None }
        };
        var snapshot = new EnduranceConfigSnapshot([device], tags);
        var bus = new RealtimeBus();
        var probeBus = new LatencyProbeBus(bus);
        var cache = new RealtimeCache();
        var alarmSink = new RecordingAlarmSink();
        var settings = new ScadaSettings { LocalCollectionEnabled = true, CollectorWorkerStopGraceMs = 2_000 };
        var engine = new CollectorEngine(
            snapshot,
            new TcpDriverFactory(),
            new ReadPlanBuilder(),
            cache,
            probeBus,
            alarmSink,
            Options.Create(settings),
            NullLogger<CollectorEngine>.Instance);

        var stopClient = new CancellationTokenSource();
        var clientLease = probeBus.Subscribe("network-test-client", out var reader);
        var goodReceived = 0L;
        var consumer = Task.Run(async () =>
        {
            try
            {
                await foreach (var value in reader.ReadAllAsync(stopClient.Token))
                {
                    if (value.Quality != TagQuality.Good) continue;
                    Interlocked.Increment(ref goodReceived);
                    // 网络中断用例只记录总线延迟口径：发布→订阅端消费，不含采集读写耗时。
                    if (probeBus.ConsumeLatencyMs(value) is { } busLatencyMs)
                        monitor.RecordLatency(EnduranceLatencyMetric.Bus, busLatencyMs);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { monitor.TrackException(ex, "network-subscriber"); }
        });

        var recoveredCycles = 0;
        var offlineAlarms = 0;
        try
        {
            await engine.StartAsync(CancellationToken.None);
            await EnduranceWait.UntilAsync(
                () => engine.GetStatuses().Any(x => x.DeviceId == 1 && x.Online)
                    && cache.Get(1)?.Quality == TagQuality.Good
                    && cache.Get(2)?.Quality == TagQuality.Good
                    && Interlocked.Read(ref goodReceived) > 0,
                TimeSpan.FromSeconds(15), "Modbus 链路首次建立", monitor);

            for (var cycle = 0; cycle < profile.FaultCycles; cycle++)
            {
                monitor.CheckStall();
                var beforeSeq = cache.Get(1)?.Sequence ?? 0;
                var beforeGood = Interlocked.Read(ref goodReceived);
                slave.GoOffline();
                monitor.FaultInjected("modbus-link-outage");

                await EnduranceWait.UntilAsync(
                    () => engine.GetStatuses().Single(x => x.DeviceId == 1).Online == false
                        && cache.Get(1)?.Quality == TagQuality.CommFailure
                        && alarmSink.Raised >= cycle + 1,
                    TimeSpan.FromSeconds(8), $"第 {cycle + 1} 次链路中断未被采集识别", monitor);
                monitor.FaultTraced("modbus-link-outage");
                offlineAlarms = alarmSink.Raised;

                // 保持一段真实中断窗口，期间引擎不能退出/卡死。
                var holdUntil = Stopwatch.StartNew();
                while (holdUntil.ElapsedMilliseconds < 250)
                {
                    await Task.Delay(50);
                    monitor.Beat();
                }

                slave.GoOnline();
                var recoverWatch = Stopwatch.StartNew();
                var waitSeq = cache.Get(1)?.Sequence ?? beforeSeq;
                await EnduranceWait.UntilAsync(
                    () => engine.GetStatuses().Single(x => x.DeviceId == 1).Online
                        && cache.Get(1)?.Quality == TagQuality.Good
                        && (cache.Get(1)?.Sequence ?? 0) > waitSeq
                        && Interlocked.Read(ref goodReceived) > beforeGood,
                    TimeSpan.FromSeconds(15), $"第 {cycle + 1} 次链路恢复后未自动重连", monitor);
                recoveredCycles++;
                monitor.Counter($"第 {cycle + 1} 次恢复耗时 ms", recoverWatch.ElapsedMilliseconds);
            }

            await EnduranceWait.WithTimeoutAsync(engine.StopAsync(CancellationToken.None), TimeSpan.FromSeconds(15), "停止采集引擎", monitor);
            stopClient.Cancel();
            await EnduranceWait.WithTimeoutAsync(consumer, TimeSpan.FromSeconds(5), "停止订阅消费", monitor);

            monitor.Counter("故障循环次数", profile.FaultCycles);
            monitor.Counter("已自动恢复次数", recoveredCycles);
            monitor.Counter("设备离线报警次数", offlineAlarms);
            monitor.Counter("Good 样本接收数", Interlocked.Read(ref goodReceived));
            monitor.Gate("网络恢复", "自动重连", $"{recoveredCycles}/{profile.FaultCycles} 次自动恢复", recoveredCycles == profile.FaultCycles);
            monitor.FinishAndAssert(unexpectedDataLoss: recoveredCycles == profile.FaultCycles ? 0 : 1, duplicateControl: 0, requireLatency: true);
            Assert.Equal(profile.FaultCycles, offlineAlarms);
        }
        finally
        {
            stopClient.Cancel();
            try { await engine.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10)); } catch { }
            try { await consumer.WaitAsync(TimeSpan.FromSeconds(5)); } catch { }
            clientLease.Dispose();
            stopClient.Dispose();
        }
    }

    [Fact]
    public async Task SimulationCommFailureExpiresAndRecoversWhileOtherDevicesContinue()
    {
        var profile = EnduranceProfile.Current;
        using var monitor = new EnduranceMonitor(nameof(SimulationCommFailureExpiresAndRecoversWhileOtherDevicesContinue), profile);
        var devices = new List<Device>
        {
            new() { Id = 1, Name = "SIM-1", Enabled = true, SimulationEnabled = true, PollIntervalMs = 100, TimeoutMs = 1000, AreaId = Area.DefaultId },
            new() { Id = 2, Name = "SIM-2", Enabled = true, SimulationEnabled = true, PollIntervalMs = 100, TimeoutMs = 1000, AreaId = Area.DefaultId }
        };
        var tags = new List<Tag>();
        var id = 0;
        foreach (var device in devices)
            for (var i = 0; i < 5; i++)
                tags.Add(new Tag { Id = ++id, DeviceId = device.Id, Name = $"S{device.Id}-{i}", Kind = TagKind.Physical, Area = TagArea.HoldingRegister, Address = i, DataType = TagDataType.Float, MinValue = 0, MaxValue = 100, ArchiveMode = ArchiveMode.None });

        var snapshot = new EnduranceConfigSnapshot(devices, tags);
        var runtime = new SimulationRuntime();
        var bus = new RealtimeBus();
        var cache = new RealtimeCache();
        var alarmSink = new RecordingAlarmSink();
        var engine = new CollectorEngine(
            snapshot, new SimulationDriverFactory(runtime), new ReadPlanBuilder(), cache, bus, alarmSink,
            Options.Create(new ScadaSettings { LocalCollectionEnabled = true, CollectorWorkerStopGraceMs = 2_000 }),
            NullLogger<CollectorEngine>.Instance);

        try
        {
            await engine.StartAsync(CancellationToken.None);
            await EnduranceWait.UntilAsync(
                () => engine.GetStatuses().Count == 2 && engine.GetStatuses().All(x => x.Online) && cache.Get(1)?.Quality == TagQuality.Good,
                TimeSpan.FromSeconds(10), "仿真设备首次上线", monitor);

            var healthySeqBefore = cache.Get(6)?.Sequence ?? 0;
            runtime.InjectFault(deviceId: 1, SimulationFaultKind.CommFailure, durationSec: 1);
            monitor.FaultInjected("sim-comm-failure");

            await EnduranceWait.UntilAsync(
                () => engine.GetStatuses().Single(x => x.DeviceId == 1).Online == false
                    && cache.Get(1)?.Quality == TagQuality.CommFailure
                    && alarmSink.Raised == 1,
                TimeSpan.FromSeconds(5), "仿真通讯故障未被识别", monitor);
            monitor.FaultTraced("sim-comm-failure");

            // 故障设备离线期间，其他设备继续采集，互不影响。
            await EnduranceWait.UntilAsync(() => (cache.Get(6)?.Sequence ?? 0) > healthySeqBefore + 1, TimeSpan.FromSeconds(5), "健康设备在故障期间停止采集", monitor);
            Assert.True(engine.GetStatuses().Single(x => x.DeviceId == 2).Online);

            var recoverWatch = Stopwatch.StartNew();
            await EnduranceWait.UntilAsync(
                () => engine.GetStatuses().Single(x => x.DeviceId == 1).Online
                    && cache.Get(1)?.Quality == TagQuality.Good,
                TimeSpan.FromSeconds(10), "仿真故障到期后未自动恢复", monitor);

            monitor.Counter("故障设备离线报警", alarmSink.Raised);
            monitor.Counter("故障到期恢复耗时 ms", recoverWatch.ElapsedMilliseconds);
            monitor.Gate("网络恢复", "自动重连", $"故障到期后 {recoverWatch.ElapsedMilliseconds} ms 自动恢复", true);
            await EnduranceWait.WithTimeoutAsync(engine.StopAsync(CancellationToken.None), TimeSpan.FromSeconds(10), "停止采集引擎", monitor);
            monitor.FinishAndAssert(unexpectedDataLoss: 0, duplicateControl: 0, requireLatency: false);
        }
        finally
        {
            try { await engine.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10)); } catch { }
        }
    }

    private sealed class TcpDriverFactory : IDeviceDriverFactory
    {
        public IDeviceDriver Create(Device device) => new ModbusTcpDriver(NullLogger<ModbusTcpDriver>.Instance);
    }

    private sealed class SimulationDriverFactory(SimulationRuntime runtime) : IDeviceDriverFactory
    {
        public IDeviceDriver Create(Device device) => new SimulationDeviceDriver(runtime);
    }

    /// <summary>
    /// 可中断的 Modbus TCP 从站：GoOffline 停止监听并断开所有连接（模拟网络/链路故障），
    /// GoOnline 在原端口重新监听；每次读保持寄存器返回递增的有效浮点值。
    /// </summary>
    private sealed class InterruptibleModbusSlave : IAsyncDisposable
    {
        private readonly object _gate = new();
        private readonly List<TcpClient> _clients = [];
        private TcpListener? _listener;
        private CancellationTokenSource? _cts;
        private Task? _acceptLoop;
        private int _valueSeed;
        private volatile bool _online;

        public InterruptibleModbusSlave()
        {
            Start(0);
        }

        public int Port { get; private set; }

        public void GoOffline()
        {
            _online = false;
            lock (_gate)
            {
                try { _cts?.Cancel(); } catch { }
                try { _listener?.Stop(); } catch { }
                _listener = null;
                foreach (var client in _clients)
                {
                    try { client.Close(); } catch { }
                }
                _clients.Clear();
            }
        }

        public void GoOnline()
        {
            if (_online) return;
            Start(Port);
        }

        private void Start(int port)
        {
            TcpListener listener;
            lock (_gate)
            {
                listener = new TcpListener(IPAddress.Loopback, port);
                listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                listener.Start();
                Port = ((IPEndPoint)listener.LocalEndpoint).Port;
                _listener = listener;
                _cts = new CancellationTokenSource();
                _online = true;
                _acceptLoop = Task.Run(() => AcceptLoopAsync(listener, _cts.Token));
            }
        }

        private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await listener.AcceptTcpClientAsync(ct); }
                catch (OperationCanceledException) { break; }
                catch (ObjectDisposedException) { break; }
                catch (SocketException) { break; }
                lock (_gate) _clients.Add(client);
                _ = Task.Run(() => ServeAsync(client, ct));
            }
        }

        private async Task ServeAsync(TcpClient client, CancellationToken ct)
        {
            try
            {
                using var stream = client.GetStream();
                var header = new byte[12];
                while (!ct.IsCancellationRequested)
                {
                    if (!await ReadExactAsync(stream, header, ct)) break;
                    var transactionId = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(0, 2));
                    var protocolId = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(2, 2));
                    var length = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(4, 2));
                    var unitId = header[6];
                    var function = header[7];
                    if (protocolId != 0 || function != 3) break;
                    var quantity = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(10, 2));
                    var byteCount = quantity * 2;
                    var response = new byte[9 + byteCount];
                    BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(0, 2), transactionId);
                    BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(2, 2), 0);
                    BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(4, 2), (ushort)(3 + byteCount));
                    response[6] = unitId;
                    response[7] = 3;
                    response[8] = (byte)byteCount;
                    var seed = Interlocked.Increment(ref _valueSeed);
                    for (var i = 0; i + 1 < quantity; i += 2)
                    {
                        var value = (seed % 1000) * 0.25f + (i / 2) * 0.5f;
                        var bits = BitConverter.SingleToInt32Bits(value);
                        BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(9 + i * 2, 2), (ushort)(bits >> 16));
                        BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(11 + i * 2, 2), (ushort)bits);
                    }
                    await stream.WriteAsync(response, ct);
                    await stream.FlushAsync(ct);
                }
            }
            catch (OperationCanceledException) { }
            catch (IOException) { }
            catch (SocketException) { }
            catch (ObjectDisposedException) { }
            finally
            {
                lock (_gate) _clients.Remove(client);
                client.Dispose();
            }
        }

        private static async Task<bool> ReadExactAsync(NetworkStream stream, byte[] buffer, CancellationToken ct)
        {
            var read = 0;
            while (read < buffer.Length)
            {
                var n = await stream.ReadAsync(buffer.AsMemory(read, buffer.Length - read), ct);
                if (n <= 0) return false;
                read += n;
            }
            return true;
        }

        public ValueTask DisposeAsync()
        {
            GoOffline();
            return ValueTask.CompletedTask;
        }
    }
}