using Scada.Collector;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;

namespace Scada.Collector.Tests;

/// <summary>
/// 通道诊断的诊断力：同一串口上一台从站响应慢、其它从站正常时，
/// 慢从站应成为“超时贡献最大的设备”，正常从站自身事务延迟仍低、只是排队变长；
/// 错误归因要把网关队列满与通讯错误分开，按扫描周期分组的实际延迟来自各档位的真实读取耗时。
/// </summary>
public sealed class ChannelDiagnosticsTests
{
    private const int SlowDeviceId = 2;

    private sealed class SlowSlaveDriver : IDeviceDriver, ITransactionGatedDriver
    {
        private readonly ManualResetEventSlim _slowEntered = new(false);
        public ITransactionGate? TransactionGate { get; set; }
        public bool IsConnected => true;
        public string? LastError => null;
        public bool WaitSlowEntered(TimeSpan timeout) => _slowEntered.Wait(timeout);

        public Task ConnectAsync(Device device, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Disconnect() { }
        public Task WriteAsync(Device device, Tag tag, double value, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public Task<IReadOnlyList<RawTagValue>> ReadAsync(Device device, ReadPlan plan, CancellationToken cancellationToken = default) =>
            Task.Run<IReadOnlyList<RawTagValue>>(() => TransactionGate!.Execute<IReadOnlyList<RawTagValue>>(device.Id, () =>
            {
                if (device.Id == SlowDeviceId)
                {
                    _slowEntered.Set();
                    Thread.Sleep(60);
                    // 模拟从站迟迟不回：读取在超时后以 TimeoutException 结束，占用总线约 60ms。
                    throw new TimeoutException("等待从站响应超时");
                }
                // 正常从站本身很快，不主动让出线程；即使整机负载高也不会被 Sleep(2) 的调度抖动放大。
                return [new(device.Id * 100, 1)];
            }, cancellationToken), cancellationToken);
    }

    [Fact]
    public async Task SlowSlaveOnSharedBusIsTimeoutContributorWhileNormalSlaveKeepsLowOwnLatency()
    {
        var registry = new ChannelRegistry();
        var driver = new SlowSlaveDriver();
        var fast = Device(1, "正常从站", station: 1, pollMs: 100, timeoutMs: 100);
        var slow = Device(SlowDeviceId, "慢从站", station: 2, pollMs: 500, timeoutMs: 100);
        var fastLease = registry.Acquire(fast, _ => driver);
        var slowLease = registry.Acquire(slow, _ => driver);
        try
        {
            await fastLease.ConnectAsync(fast);
            var slowTask = Task.Run(async () =>
            {
                for (var i = 0; i < 6; i++)
                {
                    try { await slowLease.ReadAsync(slow, Plan(slow)); }
                    catch (TimeoutException) { }
                }
            });
            Assert.True(driver.WaitSlowEntered(TimeSpan.FromSeconds(5)), "慢从站没有开始占用总线");
            var fastTask = Task.Run(async () =>
            {
                for (var i = 0; i < 8; i++) await fastLease.ReadAsync(fast, Plan(fast));
            });
            await Task.WhenAll(slowTask, fastTask);

            var bus = Assert.Single(registry.BusesOf(31));
            var stats = bus.Snapshot(id => id == SlowDeviceId ? ("慢从站", 2) : ("正常从站", 1));
            var slowMember = stats.Members.Single(x => x.DeviceId == SlowDeviceId);
            var fastMember = stats.Members.Single(x => x.DeviceId == 1);

            // 超时贡献：慢从站 6 次超时，独占全部超时占用时间，排在第一。
            Assert.Equal(6, slowMember.Transactions);
            Assert.Equal(6, slowMember.Timeouts);
            Assert.Equal(6, slowMember.Failures);
            Assert.True(slowMember.TimeoutMs >= 300, $"慢从站超时占用应接近 6×60ms，实际 {slowMember.TimeoutMs}");
            Assert.True(slowMember.BusyAvgMs >= 45, $"慢从站单次占用应约 60ms，实际 {slowMember.BusyAvgMs}");
            var top = Assert.IsType<ChannelTimeoutContributor>(stats.TopTimeoutContributor);
            Assert.Equal(SlowDeviceId, top.DeviceId);
            Assert.Equal("慢从站", top.DeviceName);
            Assert.Equal(6, top.Timeouts);
            Assert.Equal(100, top.TimeoutSharePercent, 1);
            Assert.True(top.BusySharePercent > fastMember.BusySharePercent);

            // 正常从站：自身读取耗时仍是毫秒级，没有超时；变长的是“轮询等待”，说明它在等慢从站释放总线。
            Assert.Equal(0, fastMember.Timeouts);
            Assert.Equal(0, fastMember.Failures);
            Assert.Equal(8, fastMember.Transactions);
            Assert.True(fastMember.BusyAvgMs < slowMember.BusyAvgMs / 2, $"正常从站自身事务耗时应远低于慢从站，实际 {fastMember.BusyAvgMs} vs {slowMember.BusyAvgMs}");
            Assert.True(fastMember.BusyMaxMs < slowMember.TimeoutMs, $"正常从站最长单次耗时应小于单次超时预算，实际 {fastMember.BusyMaxMs}");
            Assert.True(fastMember.WaitMaxMs >= 20, $"正常从站应排队等待过慢从站，实际最大等待 {fastMember.WaitMaxMs}");
            Assert.True(fastMember.WaitAvgMs > fastMember.BusyAvgMs, "正常从站的延迟来自排队而不是自身读取");
        }
        finally
        {
            await fastLease.DisposeAsync();
            await slowLease.DisposeAsync();
        }
    }

    [Fact]
    public void DeviceDiagnosticsSeparatesGatewayQueueFullAndRecordsScanLaneLatency()
    {
        var device = Device(1, "网关采集设备", station: 1, pollMs: 100, timeoutMs: 100);
        var tag = new Tag { Id = 11, DeviceId = 1, Name = "压力", DataType = TagDataType.Float, Kind = TagKind.Physical };
        var diagnostics = new DeviceDiagnostics(device, [tag], new ReadPlan { Blocks = [] }, 1);

        diagnostics.Polled(12, null, 100);
        diagnostics.Polled(20, null, 500);
        diagnostics.PollFailed(80, "采集持久记录失败，本轮数据不发布，稍后重试（累计 1 次）：网关持久队列已满，采集暂停；已保存数据不会被自动丢弃",
            CollectorErrorKind.Io, 500, 500);

        var snapshot = diagnostics.Snapshot(0, false);
        Assert.Equal(DeviceErrorCause.GatewayQueueFull, snapshot.CurrentErrorCause);
        var lanes = diagnostics.LatencyByInterval();
        Assert.Equal([100, 500], lanes.Select(x => x.IntervalMs));
        var lane500 = lanes.Single(x => x.IntervalMs == 500);
        Assert.Equal([20d, 80d], lane500.Durations);
        Assert.Equal(1, lane500.Failures);
        var lane100 = lanes.Single(x => x.IntervalMs == 100);
        Assert.Equal([12d], lane100.Durations);
        Assert.Equal(0, lane100.Failures);
    }

    private static Device Device(int id, string name, int station, int pollMs, int timeoutMs) => new()
    {
        Id = id, Name = name, Protocol = ProtocolType.ModbusRtu, ChannelId = 31, StationNumber = (byte)station,
        PollIntervalMs = pollMs, TimeoutMs = timeoutMs, Enabled = true
    };

    private static ReadPlan Plan(Device device) => new()
    {
        DeviceId = device.Id,
        Blocks = [new ReadBlock
        {
            Area = TagArea.HoldingRegister,
            StartAddress = 0,
            Length = 1,
            Tags = [new TagReadItem(device.Id * 100, 0, TagDataType.UInt16, ByteOrder.ABCD)]
        }]
    };
}