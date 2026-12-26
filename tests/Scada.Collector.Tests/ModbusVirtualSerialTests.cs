using NModbus;
using NModbus.IO;
using Scada.Collector.Modbus;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;

namespace Scada.Collector.Tests;

/// <summary>
/// NModbus 实际 RTU/ASCII 传输栈 + 双向虚拟串口对端。生产默认走 SerialPort（com0com/socat 暴露的虚拟串口），
/// 测试通过同一 IStreamResource 接口注入，验证打开、冷启动、读写、批量、最大地址、超时断线与重连。
/// </summary>
public sealed class ModbusVirtualSerialTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RtuAndAsciiVirtualSerialCoverReadWriteBatchMaxAddressTimeoutAndReconnect(bool ascii)
    {
        await using var harness = new VirtualModbusSerialHarness(ascii);
        harness.SetHolding(10, 0x1234);
        harness.SetHolding(65535, 0xABCD);
        for (var i = 0; i < 200; i++) harness.SetHolding((ushort)(100 + i), (ushort)(1000 + i));

        var device = new Device
        {
            Id = 1, Name = "virtual-serial", Protocol = ascii ? ProtocolType.ModbusAscii : ProtocolType.ModbusRtu,
            SerialPort = "virtual", BaudRate = 9600, DataBits = 8, StationNumber = 1, ByteOrder = ByteOrder.ABCD,
            TimeoutMs = 900
        };
        Func<Device, IModbusMaster> masterFactory = _ => harness.CreateMaster();
        await using SerialModbusDriver driver = ascii
            ? new ModbusAsciiDriver(masterFactory)
            : new ModbusRtuDriver(masterFactory);

        await driver.ConnectAsync(device);
        Assert.True(driver.IsConnected);
        var start = new Tag { Id = 1, DeviceId = 1, Name = "start", Area = TagArea.HoldingRegister, Address = 10, DataType = TagDataType.UInt16, Writable = true };
        var max = new Tag { Id = 2, DeviceId = 1, Name = "max", Area = TagArea.HoldingRegister, Address = 65535, DataType = TagDataType.UInt16 };
        var values = (await driver.ReadAsync(device, new ReadPlanBuilder().Build(device, [start, max]))).ToDictionary(x => x.TagId);
        Assert.Equal(0x1234, values[1].Value);
        Assert.Equal(0xABCD, values[2].Value);
        Assert.Null(values[1].SourceTs); // Modbus 无源时标，由采集层打本地时间戳
        Assert.Equal(TagQuality.Good, values[1].Quality);

        await driver.WriteAsync(device, start, 0x4321);
        Assert.Equal(0x4321, (await driver.ReadAsync(device, new ReadPlanBuilder().Build(device, [start]))).Single().Value);
        Assert.Equal(0x4321, harness.GetHolding(10));

        // 200 个连续保持寄存器：跨越单帧 125 寄存器上限，由读计划拆块后完整读取。
        var batch = Enumerable.Range(0, 200)
            .Select(i => new Tag { Id = 100 + i, DeviceId = 1, Name = $"b{i}", Area = TagArea.HoldingRegister, Address = (ushort)(100 + i), DataType = TagDataType.UInt16 })
            .ToArray();
        var batchValues = (await driver.ReadAsync(device, new ReadPlanBuilder().Build(device, batch))).ToDictionary(x => x.TagId);
        Assert.Equal(200, batchValues.Count);
        Assert.All(Enumerable.Range(0, 200), i => Assert.Equal(1000 + i, batchValues[100 + i].Value));
        Assert.All(batchValues.Values, value => Assert.Equal(TagQuality.Good, value.Quality));

        // 从站无响应（串口/CONNECT 超时）：读失败且驱动标记断开。
        harness.Drop();
        await Assert.ThrowsAnyAsync<Exception>(() => driver.ReadAsync(device, new ReadPlanBuilder().Build(device, [start])));
        Assert.False(driver.IsConnected);
        Assert.False(string.IsNullOrWhiteSpace(driver.LastError));

        // 虚拟串口恢复后重新连接，原寄存器值保留，读取恢复。
        await harness.RestartSlaveAsync();
        await driver.ConnectAsync(device);
        Assert.True(driver.IsConnected);
        Assert.Equal(0x4321, (await driver.ReadAsync(device, new ReadPlanBuilder().Build(device, [start]))).Single().Value);
    }
}

internal sealed class VirtualModbusSerialHarness : IAsyncDisposable
{
    private readonly bool _ascii;
    private readonly IModbusFactory _factory = new ModbusFactory();
    private readonly TestSlaveStore _store = new();
    private readonly VirtualSerialLink _link = new();
    private CancellationTokenSource _listen = new();
    private IModbusSlaveNetwork? _network;

    public VirtualModbusSerialHarness(bool ascii)
    {
        _ascii = ascii;
        StartSlave();
    }

    public void SetHolding(ushort address, ushort value) => _store.HoldingRegisters.WritePoints(address, [value]);
    public ushort GetHolding(ushort address) => _store.HoldingRegisters.ReadPoints(address, 1)[0];

    public IModbusMaster CreateMaster()
    {
        IModbusSerialTransport transport = _ascii
            ? _factory.CreateAsciiTransport(_link.Master)
            : _factory.CreateRtuTransport(_link.Master);
        return _factory.CreateMaster(transport);
    }

    public void Drop() => _link.Drop();

    public async Task RestartSlaveAsync()
    {
        _listen.Cancel();
        if (_network is IDisposable disposable) { try { disposable.Dispose(); } catch { } }
        _listen.Dispose();
        _listen = new CancellationTokenSource();
        _link.Reconnect();
        StartSlave();
        await Task.Yield();
    }

    private void StartSlave()
    {
        _network = _ascii
            ? _factory.CreateSlaveNetwork(_factory.CreateAsciiTransport(_link.Slave))
            : _factory.CreateSlaveNetwork(_factory.CreateRtuTransport(_link.Slave));
        _network.AddSlave(_factory.CreateSlave(1, _store));
        // NModbus 串口从站网络的首个读是同步阻塞的：放到后台线程，避免构造器卡死。
        var network = _network;
        var token = _listen.Token;
        _ = Task.Run(() => network.ListenAsync(token));
    }

    public async ValueTask DisposeAsync()
    {
        _link.Drop();
        _listen.Cancel();
        if (_network is IDisposable disposable) { try { disposable.Dispose(); } catch { } }
        _listen.Dispose();
        await Task.CompletedTask;
    }
}

internal sealed class VirtualSerialLink
{
    private readonly object _sync = new();
    private readonly Queue<byte> _masterToSlave = new();
    private readonly Queue<byte> _slaveToMaster = new();
    private bool _connected = true;

    public VirtualSerialLink()
    {
        Master = new VirtualSerialResource(this, true);
        Slave = new VirtualSerialResource(this, false);
    }

    public VirtualSerialResource Master { get; }
    public VirtualSerialResource Slave { get; }

    public void Drop()
    {
        lock (_sync)
        {
            _connected = false;
            _masterToSlave.Clear();
            _slaveToMaster.Clear();
            Monitor.PulseAll(_sync);
        }
    }

    public void Reconnect()
    {
        lock (_sync)
        {
            _connected = true;
            _masterToSlave.Clear();
            _slaveToMaster.Clear();
            Monitor.PulseAll(_sync);
        }
    }

    internal int Read(bool masterSide, byte[] buffer, int offset, int count, int timeoutMs)
    {
        lock (_sync)
        {
            var queue = masterSide ? _slaveToMaster : _masterToSlave;
            var started = Environment.TickCount64;
            while (queue.Count == 0)
            {
                if (!_connected) throw new IOException("虚拟串口已断线");
                var remaining = timeoutMs <= 0 ? 100 : timeoutMs - (int)(Environment.TickCount64 - started);
                if (timeoutMs > 0 && remaining <= 0) throw new TimeoutException("虚拟串口读取超时");
                Monitor.Wait(_sync, Math.Min(remaining <= 0 ? 100 : remaining, 100));
            }
            var n = Math.Min(count, queue.Count);
            for (var i = 0; i < n; i++) buffer[offset + i] = queue.Dequeue();
            return n;
        }
    }

    internal void Write(bool masterSide, byte[] buffer, int offset, int count)
    {
        lock (_sync)
        {
            if (!_connected) throw new IOException("虚拟串口已断线");
            var queue = masterSide ? _masterToSlave : _slaveToMaster;
            for (var i = 0; i < count; i++) queue.Enqueue(buffer[offset + i]);
            Monitor.PulseAll(_sync);
        }
    }

    internal void Discard(bool masterSide)
    {
        lock (_sync)
        {
            var queue = masterSide ? _slaveToMaster : _masterToSlave;
            queue.Clear();
        }
    }
}

internal sealed class VirtualSerialResource(VirtualSerialLink link, bool masterSide) : IStreamResource
{
    public int InfiniteTimeout => -1;
    public int ReadTimeout { get; set; } = -1;
    public int WriteTimeout { get; set; } = -1;
    public void DiscardInBuffer() => link.Discard(masterSide);
    public int Read(byte[] buffer, int offset, int count) => link.Read(masterSide, buffer, offset, count, ReadTimeout);
    public void Write(byte[] buffer, int offset, int count) => link.Write(masterSide, buffer, offset, count);
    public void Dispose() { }
}

internal sealed class TestSlaveStore : ISlaveDataStore
{
    public ArrayPointSource<bool> Coils { get; } = new(65_536);
    public ArrayPointSource<bool> Discretes { get; } = new(65_536);
    public ArrayPointSource<ushort> HoldingRegisters { get; } = new(65_536);
    public ArrayPointSource<ushort> InputRegisters { get; } = new(65_536);

    IPointSource<bool> ISlaveDataStore.CoilDiscretes => Coils;
    IPointSource<bool> ISlaveDataStore.CoilInputs => Discretes;
    IPointSource<ushort> ISlaveDataStore.HoldingRegisters => HoldingRegisters;
    IPointSource<ushort> ISlaveDataStore.InputRegisters => InputRegisters;

}

internal sealed class ArrayPointSource<T>(int length) : IPointSource<T>
{
    private readonly T[] _points = new T[length];

    public T[] ReadPoints(ushort startAddress, ushort numberOfPoints)
    {
        if (startAddress + numberOfPoints > _points.Length) throw new ArgumentOutOfRangeException(nameof(numberOfPoints));
        return _points.AsSpan(startAddress, numberOfPoints).ToArray();
    }

    public void WritePoints(ushort startAddress, T[] points)
    {
        if (startAddress + points.Length > _points.Length) throw new ArgumentOutOfRangeException(nameof(points));
        points.CopyTo(_points, startAddress);
    }
}
