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

    [Fact]
    public async Task UnsolicitedResponseIsConfirmedAndDoesNotCompleteTheWrite()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var sawConfirm = new bool[1];
        using var serverCts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var served = ServeUnsolicitedBeforeOperateAsync(listener, sawConfirm, serverCts.Token);

        await using var driver = new Dnp3Driver();
        var device = IdleDevice(port);
        await driver.ConnectAsync(device);
        await driver.WriteAsync(device, T(3, "BO:1;cmd=CROB", TagDataType.Bool, true), 1);
        var values = await driver.ReadAsync(device, new ReadPlan { DeviceId = 1, Tags = [T(1, "BI:3", TagDataType.Bool)] });
        Assert.Equal(1, values.Single().Value);
        Assert.Equal(TagQuality.Good, values.Single().Quality);

        driver.Disconnect();
        serverCts.Cancel();
        try { await served; } catch (OperationCanceledException) { }
        Assert.True(sawConfirm[0]);
    }

    [Fact]
    public async Task WriteIgnoresMismatchedSequenceAndWaitsForItsOwnResponse()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var serverCts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var served = ServeMismatchedSequenceAsync(listener, serverCts.Token);

        await using var driver = new Dnp3Driver();
        var device = IdleDevice(port);
        await driver.ConnectAsync(device);
        await driver.WriteAsync(device, T(3, "BO:1;cmd=CROB", TagDataType.Bool, true), 1);
        driver.Disconnect();
        serverCts.Cancel();
        try { await served; } catch (OperationCanceledException) { }
    }

    [Fact]
    public async Task SecondWriteStaysQueuedUntilTheFirstResponseArrives()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var seen = new int[1];
        var sequences = new List<int>();
        var sequencesGate = new object();
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var serverCts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var served = ServeHeldOperateAsync(listener, seen, sequences, sequencesGate, first, release, serverCts.Token);

        await using var driver = new Dnp3Driver();
        var device = IdleDevice(port);
        await driver.ConnectAsync(device);
        var tag = T(3, "BO:1;cmd=CROB", TagDataType.Bool, true);
        var firstWrite = driver.WriteAsync(device, tag, 1);
        var secondWrite = driver.WriteAsync(device, tag, 0);
        try
        {
            await first.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Task.Delay(200);
            Assert.Equal(1, Volatile.Read(ref seen[0]));
            release.TrySetResult();
            await Task.WhenAll(firstWrite, secondWrite);
            Assert.Equal(2, Volatile.Read(ref seen[0]));
            int[] copy;
            lock (sequencesGate) copy = sequences.ToArray();
            Assert.Equal([1, 2], copy);
        }
        finally
        {
            release.TrySetResult();
            driver.Disconnect();
            serverCts.Cancel();
            try { await served; } catch (OperationCanceledException) { }
        }
    }

    [Fact]
    public async Task NoiseBeyondTheReceiveCapFailsTheConnection()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var serverCts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var served = ServeBytesAsync(listener, new byte[Dnp3Driver.MaxReceiveBytes + 4096], serverCts.Token);

        await using var driver = new Dnp3Driver();
        var ex = await Assert.ThrowsAsync<IOException>(() => driver.ConnectAsync(IdleDevice(port, 5000)));
        Assert.Contains("接收缓冲超过上限", ex.Message);
        Assert.False(driver.IsConnected);
        serverCts.Cancel();
        try { await served; } catch (OperationCanceledException) { }
    }

    [Fact]
    public async Task ApplicationFragmentWithoutFinFailsAtTheCap()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var serverCts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var served = ServeOpenFragmentAsync(listener, serverCts.Token);

        await using var driver = new Dnp3Driver();
        var ex = await Assert.ThrowsAsync<IOException>(() => driver.ConnectAsync(IdleDevice(port, 5000)));
        Assert.Contains("应用层报文超过上限", ex.Message);
        Assert.False(driver.IsConnected);
        serverCts.Cancel();
        try { await served; } catch (OperationCanceledException) { }
    }

    private static Device IdleDevice(int port, int timeoutMs = 2000) => new()
    {
        Id = 1, Name = "rtu", Protocol = ProtocolType.Dnp3, Host = "127.0.0.1", Port = port, TimeoutMs = timeoutMs,
        ProtocolOptions = """{"clockSync":false,"eventIntervalSec":0,"integrityIntervalSec":0}"""
    };

    private static async Task ServeUnsolicitedBeforeOperateAsync(TcpListener listener, bool[] sawConfirm, CancellationToken ct)
    {
        try
        {
            using var client = await listener.AcceptTcpClientAsync(ct);
            using var stream = client.GetStream();
            var leftover = Array.Empty<byte>();
            var integrityDone = false;
            int? operateSeq = null;
            while (!ct.IsCancellationRequested)
            {
                if (await TryReadUserAsync(stream, leftover, ct) is not (var frame, var next, var app))
                    return;
                leftover = next;
                var fc = app[1];
                var seq = Dnp3Codec.ApplicationSequence(app[0]);
                if (!integrityDone && fc == Dnp3Codec.FcRead)
                {
                    integrityDone = true;
                    await ReplyAsync(stream, frame, [Dnp3Codec.AppControl(seq), Dnp3Codec.FcResponse, 0, 0], ct);
                    continue;
                }
                if (fc == Dnp3Codec.FcConfirm)
                {
                    sawConfirm[0] = Dnp3Codec.ApplicationSequence(app[0]) == 9 && (app[0] & 0x10) != 0;
                    if (operateSeq is int pending)
                        await ReplyAsync(stream, frame, [Dnp3Codec.AppControl(pending), Dnp3Codec.FcResponse, 0, 0], ct);
                    continue;
                }
                if (fc == Dnp3Codec.FcOperate && operateSeq is null)
                {
                    operateSeq = seq;
                    var binary = new byte[] { (byte)(Dnp3Quality.Online | Dnp3Quality.BinaryState) };
                    var unsolicited = Dnp3Codec.Response(9, [(1, 2, 3, binary)], unsolicited: true);
                    unsolicited[0] = Dnp3Codec.AppControl(9, confirm: true, unsolicited: true);
                    await ReplyAsync(stream, frame, unsolicited, ct);
                }
            }
        }
        finally { listener.Stop(); }
    }

    private static async Task ServeMismatchedSequenceAsync(TcpListener listener, CancellationToken ct)
    {
        try
        {
            using var client = await listener.AcceptTcpClientAsync(ct);
            using var stream = client.GetStream();
            var leftover = Array.Empty<byte>();
            var integrityDone = false;
            while (!ct.IsCancellationRequested)
            {
                if (await TryReadUserAsync(stream, leftover, ct) is not (var frame, var next, var app))
                    return;
                leftover = next;
                var fc = app[1];
                var seq = Dnp3Codec.ApplicationSequence(app[0]);
                if (!integrityDone && fc == Dnp3Codec.FcRead)
                {
                    integrityDone = true;
                    await ReplyAsync(stream, frame, [Dnp3Codec.AppControl(seq), Dnp3Codec.FcResponse, 0, 0], ct);
                    continue;
                }
                if (fc != Dnp3Codec.FcOperate) continue;
                var crob = new byte[11];
                crob[0] = 0x03; crob[1] = 1; crob[10] = 4;
                var wrong = Dnp3Codec.Response((seq + 1) & 0x0F, [(12, 1, 1, crob)]);
                await ReplyAsync(stream, frame, wrong, ct);
                await ReplyAsync(stream, frame, [Dnp3Codec.AppControl(seq), Dnp3Codec.FcResponse, 0, 0], ct);
            }
        }
        finally { listener.Stop(); }
    }

    private static async Task ServeHeldOperateAsync(
        TcpListener listener, int[] seen, List<int> sequences, object sequencesGate,
        TaskCompletionSource first, TaskCompletionSource release, CancellationToken ct)
    {
        try
        {
            using var client = await listener.AcceptTcpClientAsync(ct);
            using var stream = client.GetStream();
            var leftover = Array.Empty<byte>();
            var integrityDone = false;
            while (!ct.IsCancellationRequested)
            {
                if (await TryReadUserAsync(stream, leftover, ct) is not (var frame, var next, var app))
                    return;
                leftover = next;
                var fc = app[1];
                var seq = Dnp3Codec.ApplicationSequence(app[0]);
                if (!integrityDone && fc == Dnp3Codec.FcRead)
                {
                    integrityDone = true;
                    await ReplyAsync(stream, frame, [Dnp3Codec.AppControl(seq), Dnp3Codec.FcResponse, 0, 0], ct);
                    continue;
                }
                if (fc != Dnp3Codec.FcOperate) continue;
                var n = Interlocked.Increment(ref seen[0]);
                lock (sequencesGate) sequences.Add(seq);
                if (n == 1)
                {
                    first.TrySetResult();
                    await release.Task.WaitAsync(ct);
                }
                await ReplyAsync(stream, frame, [Dnp3Codec.AppControl(seq), Dnp3Codec.FcResponse, 0, 0], ct);
            }
        }
        finally { listener.Stop(); }
    }

    private static async Task ServeBytesAsync(TcpListener listener, byte[] payload, CancellationToken ct)
    {
        try
        {
            using var client = await listener.AcceptTcpClientAsync(ct);
            using var stream = client.GetStream();
            await stream.WriteAsync(payload, ct);
            await stream.FlushAsync(ct);
            await Task.Delay(Timeout.Infinite, ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (IOException) { }
        finally { listener.Stop(); }
    }

    private static async Task ServeOpenFragmentAsync(TcpListener listener, CancellationToken ct)
    {
        try
        {
            using var client = await listener.AcceptTcpClientAsync(ct);
            using var stream = client.GetStream();
            var frames = new List<byte>();
            for (var i = 0; i < 340; i++)
            {
                var user = new byte[201];
                user[0] = (byte)((i == 0 ? 0x80 : 0) | (i & 0x3F));
                frames.AddRange(Dnp3Codec.BuildLink(0x04, 1, 1, user));
            }
            await stream.WriteAsync(frames.ToArray(), ct);
            await stream.FlushAsync(ct);
            await Task.Delay(Timeout.Infinite, ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (IOException) { }
        finally { listener.Stop(); }
    }

    private static async Task<(Dnp3LinkFrame Frame, byte[] Leftover, byte[] App)?> TryReadUserAsync(NetworkStream stream, byte[] leftover, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            Dnp3LinkFrame frame;
            try { (frame, leftover) = await ReadFrameAsync(stream, leftover, ct); }
            catch (OperationCanceledException) { return null; }
            catch (IOException) { return null; }
            if (!Dnp3Codec.IsUserData(frame.Control) || frame.UserData.Length < 2) continue;
            var app = frame.UserData.AsSpan(1).ToArray();
            if (app.Length < 2) continue;
            return (frame, leftover, app);
        }
        return null;
    }

    private static async Task ReplyAsync(NetworkStream stream, Dnp3LinkFrame request, byte[] application, CancellationToken ct)
    {
        var user = Dnp3Codec.WrapUser(0, application);
        var reply = Dnp3Codec.BuildLink(0x04, request.Source, request.Destination, user);
        await stream.WriteAsync(reply, ct);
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
