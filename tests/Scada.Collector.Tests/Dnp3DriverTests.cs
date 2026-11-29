using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using Scada.Collector.Dnp3;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Protocols;
using Scada.Protocols.Dnp3;
using ProtocolType = Scada.Core.Enums.ProtocolType;

namespace Scada.Collector.Tests;

public class Dnp3DriverTests
{
    private static Tag T(int id, string address, TagDataType type, bool writable = false) =>
        new() { Id = id, DeviceId = 1, Name = $"t{id}", Area = TagArea.Address, NodeId = address, DataType = type, Writable = writable };

    [Fact]
    public async Task IntegrityPollMapsQualityAndSourceTimestampThenWritesCrob()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var ts = new DateTime(2024, 6, 2, 10, 0, 0, DateTimeKind.Utc);
        using var serverCts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var served = ServeAsync(listener, ts, serverCts.Token);

        await using var driver = new Dnp3Driver();
        var device = new Device
        {
            Id = 1, Name = "rtu", Protocol = ProtocolType.Dnp3, Host = "127.0.0.1", Port = port, TimeoutMs = 2000,
            ProtocolOptions = """{"clockSync":false,"eventIntervalSec":0,"integrityIntervalSec":0}"""
        };
        await driver.ConnectAsync(device);
        Assert.True(driver.IsConnected);

        var plan = new ReadPlan
        {
            DeviceId = 1,
            Tags = [T(1, "BI:3", TagDataType.Bool), T(2, "AI:10", TagDataType.Float), T(3, "BO:1;cmd=CROB", TagDataType.Bool, true)]
        };
        var values = await driver.ReadAsync(device, plan);
        var bi = values.Single(x => x.TagId == 1);
        Assert.Equal(1, bi.Value);
        Assert.Equal(TagQuality.Good, bi.Quality);
        Assert.Null(bi.Error);
        var ai = values.Single(x => x.TagId == 2);
        Assert.Equal(42, ai.Value);
        Assert.Equal(TagQuality.Good, ai.Quality);
        Assert.Equal(new DateTimeOffset(ts).ToUnixTimeMilliseconds(), ai.SourceTs);

        await driver.WriteAsync(device, plan.Tags[2], 1);
        driver.Disconnect();
        serverCts.Cancel();
        await served;
    }

    [Fact]
    public async Task WriteAsyncRejectsNegativeControlStatus()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var serverCts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var served = ServeNegativeWriteAsync(listener, serverCts.Token);

        await using var driver = new Dnp3Driver();
        var device = new Device
        {
            Id = 1, Name = "rtu", Protocol = ProtocolType.Dnp3, Host = "127.0.0.1", Port = port, TimeoutMs = 2000,
            ProtocolOptions = """{"clockSync":false,"eventIntervalSec":0,"integrityIntervalSec":0}"""
        };
        await driver.ConnectAsync(device);
        var tag = T(3, "BO:1;cmd=CROB", TagDataType.Bool, true);
        var ex = await Assert.ThrowsAsync<IOException>(() => driver.WriteAsync(device, tag, 1));
        Assert.Contains("控制对象状态为失败", ex.Message);
        Assert.Contains("不支持", ex.Message);
        driver.Disconnect();
        serverCts.Cancel();
        try { await served; } catch (OperationCanceledException) { }
    }

    private static async Task ServeNegativeWriteAsync(TcpListener listener, CancellationToken ct)
    {
        try
        {
            using var client = await listener.AcceptTcpClientAsync(ct);
            using var stream = client.GetStream();
            var leftover = Array.Empty<byte>();
            var integrityDone = false;
            while (!ct.IsCancellationRequested)
            {
                Dnp3LinkFrame frame;
                try { (frame, leftover) = await ReadFrameAsync(stream, leftover, ct); }
                catch (OperationCanceledException) { return; }
                catch (IOException) { return; }
                if (!Dnp3Codec.IsUserData(frame.Control) || frame.UserData.Length < 2) continue;
                var app = frame.UserData.AsSpan(1);
                if (app.Length < 2) continue;
                var fc = app[1];
                byte[] payload;
                if (!integrityDone && fc == Dnp3Codec.FcRead)
                {
                    integrityDone = true;
                    payload = [Dnp3Codec.AppControl(app[0] & 0x0F), Dnp3Codec.FcResponse, 0, 0];
                }
                else
                {
                    var crob = new byte[11];
                    crob[0] = 0x03; crob[1] = 1; crob[10] = 4;
                    payload = Dnp3Codec.Response(app[0] & 0x0F, [(12, 1, 1, crob)]);
                }
                var user = Dnp3Codec.WrapUser(0, payload);
                var reply = Dnp3Codec.BuildLink(0x04, frame.Source, frame.Destination, user);
                await stream.WriteAsync(reply, ct);
            }
        }
        finally { listener.Stop(); }
    }

    private static async Task ServeAsync(TcpListener listener, DateTime timestamp, CancellationToken ct)
    {
        try
        {
            using var client = await listener.AcceptTcpClientAsync(ct);
            using var stream = client.GetStream();
            var leftover = Array.Empty<byte>();
            var integrityDone = false;
            while (!ct.IsCancellationRequested)
            {
                Dnp3LinkFrame frame;
                try { (frame, leftover) = await ReadFrameAsync(stream, leftover, ct); }
                catch (OperationCanceledException) { return; }
                catch (IOException) { return; }
                if (!Dnp3Codec.IsUserData(frame.Control) || frame.UserData.Length < 2)
                    continue;
                var app = frame.UserData.AsSpan(1);
                if (app.Length < 2) continue;
                var fc = app[1];
                byte[] payload;
                if (fc == Dnp3Codec.FcRead && !integrityDone)
                {
                    integrityDone = true;
                    var binary = new byte[] { (byte)(Dnp3Quality.Online | Dnp3Quality.BinaryState) };
                    var analog = new byte[11];
                    analog[0] = Dnp3Quality.Online;
                    BinaryPrimitives.WriteInt32LittleEndian(analog.AsSpan(1), 42);
                    Dnp3Codec.EncodeTime(timestamp).CopyTo(analog.AsSpan(5));
                    payload = Dnp3Codec.Response(app[0] & 0x0F, [
                        (1, 2, 3, binary),
                        (32, 3, 10, analog)
                    ]);
                }
                else
                {
                    payload = [Dnp3Codec.AppControl(app[0] & 0x0F), Dnp3Codec.FcResponse, 0, 0];
                }
                var user = Dnp3Codec.WrapUser(0, payload);
                var reply = Dnp3Codec.BuildLink(0x04, frame.Source, frame.Destination, user);
                await stream.WriteAsync(reply, ct);
            }
        }
        finally
        {
            listener.Stop();
        }
    }

    private static async Task<(Dnp3LinkFrame Frame, byte[] Leftover)> ReadFrameAsync(NetworkStream stream, byte[] leftover, CancellationToken ct)
    {
        var buffer = leftover;
        var chunk = new byte[256];
        while (true)
        {
            var scan = TryTake(ref buffer, out var frame, out var error);
            if (scan == Dnp3FrameScan.Ready) return (frame, buffer);
            if (scan == Dnp3FrameScan.Invalid) throw new IOException(error ?? "bad frame");
            var n = await stream.ReadAsync(chunk, ct);
            if (n == 0) throw new IOException("closed");
            var next = new byte[buffer.Length + n];
            buffer.CopyTo(next, 0);
            chunk.AsSpan(0, n).CopyTo(next.AsSpan(buffer.Length));
            buffer = next;
        }
    }

    private static Dnp3FrameScan TryTake(ref byte[] buffer, out Dnp3LinkFrame frame, out string? error)
    {
        ReadOnlySpan<byte> span = buffer;
        var scan = Dnp3Codec.TryReadLink(ref span, out frame, out error);
        if (scan == Dnp3FrameScan.Ready) buffer = span.ToArray();
        return scan;
    }
}
