using System.Net;
using System.Net.Sockets;
using ProtocolType = Scada.Core.Enums.ProtocolType;
using Scada.Collector.Modbus;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;

namespace Scada.Collector.Tests;

// NModbus 替换自研帧层后，RTU 与 ASCII 都能跑在任意 IStreamResource 上；
// 这里用 TCP 承载一个最小 RTU 从站，验证 RTU over TCP 驱动的读取（站号 + 字节序）与写入回读。
public class ModbusRtuOverTcpDriverTests
{
    [Fact]
    public async Task ReadsAndWritesRegistersOverTcpUsingStationAndByteOrder()
    {
        await using var slave = new RtuSlave();
        var device = Device(slave.Port);
        var tag = new Tag { Id = 9, DeviceId = 1, Name = "word", DataType = TagDataType.UInt16, Address = 10, Writable = true };
        await using var driver = new ModbusRtuOverTcpDriver();
        await driver.ConnectAsync(device);

        // 从站寄存器 10 的线缆值是大端 0x1234；BADC 字节序解析后为 0x3412。
        var values = await driver.ReadAsync(device, new ReadPlanBuilder().Build(device, [tag]));
        Assert.Equal(0x3412, Assert.Single(values).Value);
        Assert.Equal(TagQuality.Good, Assert.Single(values).Quality);
        Assert.True(driver.IsConnected);

        // 写 0x1234：按 BADC 编码后线缆值为 0x3412（字节 0x34 0x12）。
        await driver.WriteAsync(device, tag, 0x1234);
        Assert.Equal(new ushort[] { 0x3412 }, slave.Written);
    }

    [Fact]
    public async Task SlaveRejectionMarksOnlyThatBlockBadAndKeepsTheLinkUp()
    {
        await using var slave = new RtuSlave { RejectStart = 10 };
        slave.SetRegister(30, 0x5500); // 设备 ByteOrder=BADC，线缆 0x5500 解析为 0x0055
        var device = Device(slave.Port);
        var tags = new[]
        {
            new Tag { Id = 1, DeviceId = 1, Name = "rejected", DataType = TagDataType.UInt16, Address = 10 },
            new Tag { Id = 2, DeviceId = 1, Name = "healthy", DataType = TagDataType.UInt16, Address = 30 },
        };
        await using var driver = new ModbusRtuOverTcpDriver();
        await driver.ConnectAsync(device);
        var values = await driver.ReadAsync(device, new ReadPlanBuilder().Build(device, tags));

        Assert.Equal(TagQuality.Bad, values.Single(x => x.TagId == 1).Quality);
        Assert.Contains("地址 10", values.Single(x => x.TagId == 1).Error);
        Assert.Equal(TagQuality.Good, values.Single(x => x.TagId == 2).Quality);
        Assert.Equal(0x0055, values.Single(x => x.TagId == 2).Value);
        Assert.True(driver.IsConnected);
    }

    [Fact]
    public async Task DisconnectFailsReadAndReconnectRecovers()
    {
        await using var slave = new RtuSlave();
        var device = Device(slave.Port);
        var tag = new Tag { Id = 1, DeviceId = 1, Name = "word", DataType = TagDataType.UInt16, Address = 10 };
        var plan = new ReadPlanBuilder().Build(device, [tag]);
        await using var driver = new ModbusRtuOverTcpDriver();
        await driver.ConnectAsync(device);
        Assert.Equal(0x3412, Assert.Single(await driver.ReadAsync(device, plan)).Value);

        slave.DropClients();
        var broken = await Assert.ThrowsAsync<IOException>(() => driver.ReadAsync(device, plan));
        Assert.False(string.IsNullOrWhiteSpace(broken.Message));
        Assert.False(driver.IsConnected);
        Assert.False(string.IsNullOrWhiteSpace(driver.LastError));

        await driver.ConnectAsync(device);
        Assert.True(driver.IsConnected);
        Assert.Equal(0x3412, Assert.Single(await driver.ReadAsync(device, plan)).Value);
    }

    private static Device Device(int port) => new()
    {
        Id = 1, Protocol = ProtocolType.ModbusRtuOverTcp, Host = "127.0.0.1", Port = port,
        StationNumber = 4, ByteOrder = ByteOrder.BADC, TimeoutMs = 3000
    };
}

// 最小 RTU 从站：处理"读保持寄存器"与"写多个寄存器"（含异常码应答），用于在无串口环境下验证 RTU over TCP 路径。
internal sealed class RtuSlave : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _cts = new();
    private readonly ushort[] _registers = new ushort[65536];
    private readonly List<TcpClient> _clients = new();
    private readonly Task _loop;

    public RtuSlave()
    {
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _registers[10] = 0x1234;
        _loop = Task.Run(AcceptAsync);
    }

    public int Port { get; }
    public int? RejectStart { get; init; }
    public ushort[] Written { get; private set; } = [];

    public void SetRegister(int address, ushort value) => _registers[address] = value;

    public void DropClients()
    {
        lock (_clients)
        {
            foreach (var client in _clients) { try { client.Close(); } catch { } }
            _clients.Clear();
        }
    }

    private async Task AcceptAsync()
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                var client = await _listener.AcceptTcpClientAsync(_cts.Token);
                lock (_clients) _clients.Add(client);
                _ = Task.Run(() => ServeClientAsync(client));
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
    }

    private async Task ServeClientAsync(TcpClient client)
    {
        try
        {
            using var _ = client;
            var stream = client.GetStream();
            var head = new byte[2];
            while (!_cts.IsCancellationRequested)
            {
                if (!await ReadExactlyAsync(stream, head, 0, 2)) return;
                var station = head[0];
                var function = head[1];
                if (function == 3)
                {
                    var rest = new byte[6];
                    if (!await ReadExactlyAsync(stream, rest, 0, 6)) return;
                    var frame = new byte[8];
                    head.CopyTo(frame, 0);
                    rest.CopyTo(frame, 2);
                    if (Crc(frame.AsSpan(0, 6)) != (ushort)(frame[6] | (frame[7] << 8))) return;
                    var start = (ushort)((frame[2] << 8) | frame[3]);
                    var count = (ushort)((frame[4] << 8) | frame[5]);
                    if (RejectStart == start)
                    {
                        await stream.WriteAsync(Append([station, (byte)(function | 0x80), 2]), _cts.Token);
                        continue;
                    }
                    var body = new byte[3 + count * 2];
                    body[0] = station; body[1] = function; body[2] = (byte)(count * 2);
                    for (var i = 0; i < count; i++)
                    { var value = _registers[start + i]; body[3 + i * 2] = (byte)(value >> 8); body[4 + i * 2] = (byte)value; }
                    await stream.WriteAsync(Append(body), _cts.Token);
                }
                else if (function == 16)
                {
                    var rest = new byte[5];
                    if (!await ReadExactlyAsync(stream, rest, 0, 5)) return;
                    var writeStart = (ushort)((rest[0] << 8) | rest[1]);
                    var writeCount = (ushort)((rest[2] << 8) | rest[3]);
                    var byteCount = rest[4];
                    var tail = new byte[byteCount + 2];
                    if (!await ReadExactlyAsync(stream, tail, 0, tail.Length)) return;
                    var payload = new byte[7 + byteCount];
                    head.CopyTo(payload, 0);
                    rest.CopyTo(payload, 2);
                    tail.AsSpan(0, byteCount).CopyTo(payload.AsSpan(7));
                    if (Crc(payload) != (ushort)(tail[byteCount] | (tail[byteCount + 1] << 8))) return;
                    var written = new ushort[writeCount];
                    for (var i = 0; i < writeCount; i++) written[i] = (ushort)((tail[i * 2] << 8) | tail[i * 2 + 1]);
                    Written = written;
                    for (var i = 0; i < writeCount; i++) _registers[writeStart + i] = written[i];
                    var echo = new byte[6];
                    head.CopyTo(echo, 0);
                    rest.AsSpan(0, 4).CopyTo(echo.AsSpan(2));
                    await stream.WriteAsync(Append(echo), _cts.Token);
                }
                else return;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception) { /* 对端断开或测试结束时的关闭忽略 */ }
    }

    private static async Task<bool> ReadExactlyAsync(NetworkStream stream, byte[] buffer, int offset, int count)
    {
        var filled = 0;
        while (filled < count)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset + filled, count - filled));
            if (read <= 0) return false;
            filled += read;
        }
        return true;
    }

    private static ushort Crc(ReadOnlySpan<byte> bytes)
    {
        ushort crc = 0xffff;
        foreach (var value in bytes) { crc ^= value; for (var i = 0; i < 8; i++) crc = (ushort)((crc >> 1) ^ ((crc & 1) == 0 ? 0 : 0xa001)); }
        return crc;
    }

    private static byte[] Append(ReadOnlySpan<byte> payload)
    {
        var crc = Crc(payload); var frame = new byte[payload.Length + 2];
        payload.CopyTo(frame); frame[payload.Length] = (byte)crc; frame[payload.Length + 1] = (byte)(crc >> 8);
        return frame;
    }

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync();
        DropClients();
        _listener.Stop();
        try { await _loop; } catch { /* 忽略关闭期异常 */ }
        _cts.Dispose();
    }
}