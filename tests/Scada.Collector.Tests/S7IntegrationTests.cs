using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Scada.Collector.S7;
using Scada.Core.Entities;
using Scada.Core.Enums;
using ProtocolType = Scada.Core.Enums.ProtocolType;

namespace Scada.Collector.Tests;

public class S7IntegrationTests
{
    [Fact]
    public async Task S7WireHandshakeGroupedReadsAndNativeBitWritesPreserveNeighbours()
    {
        await using var plc = new PlcFixture();
        var device = new Device { Id = 1, Name = "s7-test", Protocol = ProtocolType.SiemensS7, Host = "127.0.0.1", Port = plc.Port, TimeoutMs = 2000, Rack = 1, Slot = 2 };
        var real = new Tag { Id = 1, DeviceId = 1, Name = "real", Area = TagArea.DataBlock, DbNumber = 12, Address = 1, DataType = TagDataType.Float, Writable = true };
        var bit = new Tag { Id = 2, DeviceId = 1, Name = "bit", Area = TagArea.DataBlock, DbNumber = 12, Address = 5, BitOffset = 2, DataType = TagDataType.Bool, Writable = true };
        BinaryPrimitives.WriteSingleBigEndian(plc.Data(0x84, 12).AsSpan(1), 12.5f); plc.Data(0x84, 12)[5] = 0b10101010;
        await using var driver = new SiemensS7Driver(); await driver.ConnectAsync(device);
        Assert.True(driver.IsConnected); Assert.Equal(1 * 32 + 2, plc.RemoteTsap);
        var plan = new ReadPlanBuilder().Build(device, [real, bit]);
        var values = await driver.ReadAsync(device, plan);
        Assert.Equal(12.5, values[0].Value); Assert.Equal(0, values[1].Value); Assert.Equal(1, plc.ReadCount);
        await driver.WriteAsync(device, bit, 1); Assert.Equal(0b10101110, plc.Data(0x84, 12)[5]);
        Assert.Equal(1, plc.LastWriteTransport); // Native S7 bit request, not read-modify-write.
        await driver.WriteAsync(device, real, 25.25); Assert.Equal(25.25f, BinaryPrimitives.ReadSingleBigEndian(plc.Data(0x84, 12).AsSpan(1)));
        values = await driver.ReadAsync(device, plan); Assert.Equal(25.25, values[0].Value); Assert.Equal(1, values[1].Value);
        var memory = real.Clone(); memory.Id = 3; memory.Area = TagArea.Memory; memory.Address = 3; memory.DataType = TagDataType.Int16;
        await driver.WriteAsync(device, memory, -123); values = await driver.ReadAsync(device, new ReadPlanBuilder().Build(device, [memory]));
        Assert.Equal(-123, values[0].Value);
    }

    [Fact]
    public async Task S7RejectsPlcErrorsAndTimedOutReadsCanReconnect()
    {
        await using var plc = new PlcFixture();
        var device = new Device { Id = 1, Name = "s7-test", Protocol = ProtocolType.SiemensS7, Host = "127.0.0.1", Port = plc.Port, TimeoutMs = 2000 };
        var tag = new Tag { Id = 1, DeviceId = 1, Name = "real", Area = TagArea.DataBlock, DataType = TagDataType.Float };
        var plan = new ReadPlanBuilder().Build(device, [tag]);
        await using var driver = new SiemensS7Driver(); await driver.ConnectAsync(device);
        plc.FailNextRead = true;
        var rejected = await Assert.ThrowsAsync<IOException>(() => driver.ReadAsync(device, plan));
        Assert.Contains("Object does not exist", rejected.Message); Assert.False(driver.IsConnected); Assert.False(plc.FailNextRead);
        await driver.ConnectAsync(device); plc.DropNextRead = true;
        var shortRead = device.Clone(); shortRead.TimeoutMs = 500;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<Exception>(() => driver.ReadAsync(shortRead, plan)); Assert.False(driver.IsConnected);
        Assert.False(plc.DropNextRead); Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3));
        await driver.ConnectAsync(device); Assert.Single(await driver.ReadAsync(device, plan)); Assert.True(driver.IsConnected);
    }

    [Fact]
    public async Task S7LargeBatchCoversMaximumDbAndAddressWritesAndRecoversAfterTimeoutDrop()
    {
        await using var plc = new PlcFixture();
        var device = new Device { Id = 1, Name = "s7-batch", Protocol = ProtocolType.SiemensS7, Host = "127.0.0.1", Port = plc.Port, TimeoutMs = 2500, Rack = 0, Slot = 1 };
        var tags = new List<Tag>();
        var nextId = 1;

        // DB100：120 个连续 UInt16（240 字节），超过单次协商 PDU 载荷，读计划必须拆块后完整读回。
        var db100 = plc.Data(0x84, 100);
        for (var i = 0; i < 120; i++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(db100.AsSpan(i * 2), (ushort)(1000 + i));
            tags.Add(new Tag { Id = nextId++, DeviceId = 1, Name = $"w{i}", Area = TagArea.DataBlock, DbNumber = 100, Address = i * 2, DataType = TagDataType.UInt16 });
        }
        // DB200：5 个字节里的 40 个位点（覆盖字节内每一位与跨字节边界）。
        var db200 = plc.Data(0x84, 200);
        for (var byteIndex = 0; byteIndex < 5; byteIndex++) db200[byteIndex] = (byte)(0b1010_0101 ^ byteIndex);
        for (var i = 0; i < 40; i++)
            tags.Add(new Tag { Id = nextId++, DeviceId = 1, Name = $"b{i}", Area = TagArea.DataBlock, DbNumber = 200, Address = i / 8, BitOffset = i % 8, DataType = TagDataType.Bool });
        // DB300：10 个 REAL。
        var db300 = plc.Data(0x84, 300);
        for (var i = 0; i < 10; i++)
        {
            BinaryPrimitives.WriteSingleBigEndian(db300.AsSpan(i * 4), i + 0.5f);
            tags.Add(new Tag { Id = nextId++, DeviceId = 1, Name = $"f{i}", Area = TagArea.DataBlock, DbNumber = 300, Address = i * 4, DataType = TagDataType.Float });
        }
        // 最大 DB 号 65535：地址上界附近的字 DBW65532（占 65532–65533）与位 DBX65534.7。
        // 注：S7-300/400 的 DB 最大 65534 字节；S7.Net 0.20.0 对字节 65535 的位写地址编码多进 1 位（0x08FFFF），
        // 属于库缺陷，因此最大位地址取库与 PLC 共同支持的最后一个字节 65534。
        var dbMax = plc.Data(0x84, 65535);
        BinaryPrimitives.WriteUInt16BigEndian(dbMax.AsSpan(65532), 0xBEEF);
        dbMax[65534] = 0b0111_1111;
        var maxWord = new Tag { Id = 9001, DeviceId = 1, Name = "maxWord", Area = TagArea.DataBlock, DbNumber = 65535, Address = 65532, DataType = TagDataType.UInt16, Writable = true };
        var maxBit = new Tag { Id = 9002, DeviceId = 1, Name = "maxBit", Area = TagArea.DataBlock, DbNumber = 65535, Address = 65534, BitOffset = 7, DataType = TagDataType.Bool, Writable = true };
        var memory = new Tag { Id = 9003, DeviceId = 1, Name = "m10", Area = TagArea.Memory, Address = 10, DataType = TagDataType.Int16 };
        tags.Add(maxWord); tags.Add(maxBit); tags.Add(memory);
        BinaryPrimitives.WriteInt16BigEndian(plc.Data(0x83, 0).AsSpan(10), -123);

        await using var driver = new SiemensS7Driver();
        await driver.ConnectAsync(device);
        Assert.True(driver.IsConnected);
        var plan = new ReadPlanBuilder().Build(device, tags);
        var values = (await driver.ReadAsync(device, plan)).ToDictionary(x => x.TagId);

        Assert.Equal(tags.Count, values.Count);
        for (var i = 0; i < 120; i++) Assert.Equal(1000 + i, values[1 + i].Value);
        for (var i = 0; i < 40; i++) Assert.Equal((db200[i / 8] >> (i % 8)) & 1, values[121 + i].Value);
        for (var i = 0; i < 10; i++) Assert.Equal(i + 0.5, values[161 + i].Value);
        Assert.Equal(0xBEEF, values[9001].Value);
        Assert.Equal(0, values[9002].Value);
        Assert.Equal(-123, values[9003].Value);
        Assert.All(values.Values, v =>
        {
            Assert.Equal(TagQuality.Good, v.Quality);
            Assert.Null(v.SourceTs); // S7 报文不携带源时标，由采集层打本地时间戳
        });

        // 最大 DB 号/最大地址可写；位写使用原生位操作，不能覆盖同字节的相邻位。
        await driver.WriteAsync(device, maxWord, 0x1234);
        Assert.Equal(0x1234, BinaryPrimitives.ReadUInt16BigEndian(dbMax.AsSpan(65532)));
        await driver.WriteAsync(device, maxBit, 1);
        Assert.Equal(0xFF, dbMax[65534]);
        var readBack = (await driver.ReadAsync(device, new ReadPlanBuilder().Build(device, [maxWord, maxBit, memory]))).ToDictionary(x => x.TagId);
        Assert.Equal(0x1234, readBack[9001].Value);
        Assert.Equal(1, readBack[9002].Value);
        Assert.True(driver.IsConnected);

        // 丢一帧 → 读超时 → 驱动断开；重连后同一套批量点位完整恢复且保持已写入的值。
        var shortTimeout = device.Clone(); shortTimeout.TimeoutMs = 700;
        plc.DropNextRead = true;
        await Assert.ThrowsAnyAsync<Exception>(() => driver.ReadAsync(shortTimeout, plan));
        Assert.False(driver.IsConnected);
        await driver.ConnectAsync(device);
        Assert.True(driver.IsConnected);
        values = (await driver.ReadAsync(device, plan)).ToDictionary(x => x.TagId);
        Assert.Equal(tags.Count, values.Count);
        Assert.Equal(1000, values[1].Value);
        Assert.Equal(0x1234, values[9001].Value);
        Assert.Equal(1, values[9002].Value);
        Assert.All(values.Values, v => Assert.Equal(TagQuality.Good, v.Quality));
    }

    // Small wire-level PLC fixture: real TCP, TPKT/COTP setup and S7 read/write PDUs.
    // It intentionally fragments responses and checks the client's requested areas/offsets.
    private sealed class PlcFixture : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _accept;
        private readonly ConcurrentBag<Task> _clients = [];
        private readonly ConcurrentDictionary<(byte, int), byte[]> _areas = new();
        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
        public int ReadCount; public int LastWriteTransport; public int RemoteTsap;
        public bool FailNextRead; public bool DropNextRead;
        public byte[] Data(byte area, int db) => _areas.GetOrAdd((area, db), _ => new byte[65536]);
        public PlcFixture() { _listener.Start(); _accept = AcceptAsync(); }
        private async Task AcceptAsync()
        {
            try { while (!_stop.IsCancellationRequested) _clients.Add(HandleAsync(await _listener.AcceptTcpClientAsync(_stop.Token))); }
            catch (OperationCanceledException) { }
        }
        private async Task HandleAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    var stream = client.GetStream(); var request = await PacketAsync(stream);
                    RemoteTsap = request[18];
                    var cotp = request.ToArray(); cotp[5] = 0xd0; await stream.WriteAsync(cotp, _stop.Token);
                    request = await PacketAsync(stream);
                    await SendAsync(stream, [0x32, 3, 0, 0, request[11], request[12], 0, 8, 0, 0, 0, 0, 0xf0, 0, 0, 1, 0, 1, 0, 240]);
                    while (!_stop.IsCancellationRequested)
                    {
                        request = await PacketAsync(stream); var s7 = request[7..];
                        var function = s7[10]; var transport = s7[15]; var count = BinaryPrimitives.ReadUInt16BigEndian(s7.AsSpan(16));
                        var db = BinaryPrimitives.ReadUInt16BigEndian(s7.AsSpan(18)); var area = s7[20];
                        var bitAddress = s7[21] * 65536 + s7[22] * 256 + s7[23]; var offset = bitAddress / 8;
                        var data = Data(area, db); var reference = s7[4..6];
                        if (function == 4)
                        {
                            Interlocked.Increment(ref ReadCount);
                            if (DropNextRead) { DropNextRead = false; continue; }
                            var code = FailNextRead ? (byte)0x0a : (byte)0xff; FailNextRead = false;
                            var length = count + 4;
                            var response = new byte[18 + count];
                            new byte[] { 0x32, 3, 0, 0, reference[0], reference[1], 0, 2, (byte)(length >> 8), (byte)length, 0, 0, 4, 1, code, 4, (byte)(count * 8 >> 8), (byte)(count * 8) }.CopyTo(response, 0);
                            data.AsSpan(offset, count).CopyTo(response.AsSpan(18)); await SendAsync(stream, response);
                        }
                        else if (function == 5)
                        {
                            LastWriteTransport = transport;
                            if (transport == 1) { var mask = (byte)(1 << (bitAddress % 8)); data[offset] = s7[28] == 0 ? (byte)(data[offset] & ~mask) : (byte)(data[offset] | mask); }
                            else s7.AsSpan(28, count).CopyTo(data.AsSpan(offset));
                            await SendAsync(stream, [0x32, 3, 0, 0, reference[0], reference[1], 0, 2, 0, 1, 0, 0, 5, 1, 0xff]);
                        }
                        else throw new IOException("Unexpected fixture function");
                    }
                }
                catch (Exception ex) when (ex is IOException or OperationCanceledException or SocketException) { }
            }
        }
        private async Task<byte[]> PacketAsync(NetworkStream stream)
        {
            var header = new byte[4]; await stream.ReadExactlyAsync(header, _stop.Token);
            var length = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(2)); var bytes = new byte[length]; header.CopyTo(bytes, 0);
            await stream.ReadExactlyAsync(bytes.AsMemory(4), _stop.Token); return bytes;
        }
        private async Task SendAsync(NetworkStream stream, byte[] payload)
        {
            var bytes = new byte[7 + payload.Length]; bytes[0] = 3; BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(2), (ushort)bytes.Length);
            bytes[4] = 2; bytes[5] = 0xf0; bytes[6] = 0x80; payload.CopyTo(bytes, 7);
            await stream.WriteAsync(bytes.AsMemory(0, 3), _stop.Token); await stream.WriteAsync(bytes.AsMemory(3), _stop.Token);
        }
        public async ValueTask DisposeAsync()
        { _stop.Cancel(); _listener.Stop(); await _accept; await Task.WhenAll(_clients); _stop.Dispose(); }
    }
}
