using System.Buffers.Binary;
using System.Diagnostics;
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

/// <summary>
/// DNP3 长连接验收：完整性召唤批量点位（多次上送，单 APDU 不超过 249 字节）、最大点号 65535、
/// 质量码/源时标、链路断开后完整性轮询失败并断开、子站重启后重新召唤刷新缓存。
/// </summary>
public class Dnp3LongConnectionTests
{
    private static readonly DateTime Ts1 = new(2024, 6, 2, 10, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Ts2 = new(2024, 6, 2, 10, 5, 0, DateTimeKind.Utc);

    private static Tag T(int id, string address, TagDataType type, bool writable = false) =>
        new() { Id = id, DeviceId = 1, Name = $"t{id}", Area = TagArea.Address, NodeId = address, DataType = type, Writable = writable };

    private static Device DeviceFor(int port, int timeoutMs = 1500, int integrityIntervalSec = 1) => new()
    {
        Id = 1, Name = "rtu", Protocol = ProtocolType.Dnp3, Host = "127.0.0.1", Port = port, TimeoutMs = timeoutMs,
        ProtocolOptions = $$"""{"clockSync":false,"eventIntervalSec":0,"integrityIntervalSec":{{integrityIntervalSec}}}"""
    };

    [Fact]
    public async Task LargeBatchAtMaximumIndexRefreshesAfterLinkLossAndStationRestart()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var serverCts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var served = ServeTwoGenerationsAsync(listener, serverCts.Token);

        await using var driver = new Dnp3Driver();
        var device = DeviceFor(port);
        await driver.ConnectAsync(device);
        Assert.True(driver.IsConnected);

        var tags = new List<Tag>();
        for (var i = 0; i < 200; i++) tags.Add(T(100 + i, $"AI:{i}", TagDataType.Int16));
        tags.Add(T(1, "AI:65535", TagDataType.Int16));
        tags.Add(T(2, "BI:65535", TagDataType.Bool));
        var plan = new ReadPlan { DeviceId = 1, Tags = tags };

        // 第 1 代数据：200 个模拟量分 10 个非请求上送帧到达，末帧正常应答里带最大点号 AI:65535 / BI:65535。
        var values = (await driver.ReadAsync(device, plan)).ToDictionary(x => x.TagId);
        for (var i = 0; i < 200; i++)
        {
            var value = values[100 + i];
            Assert.Equal(i * 3 - 100, value.Value);
            Assert.Equal(NewOffset(Ts1), value.SourceTs);
            if (i == 150)
            {
                Assert.Equal(TagQuality.Uncertain, value.Quality); // flags = ONLINE | RESTART
                Assert.Equal("装置重启", value.Error);
            }
            else
            {
                Assert.Equal(TagQuality.Good, value.Quality);
                Assert.Null(value.Error);
            }
        }
        Assert.Equal(-1234, values[1].Value);
        Assert.Equal(NewOffset(Ts1), values[1].SourceTs);
        Assert.Equal(TagQuality.Good, values[1].Quality);
        Assert.Equal(1, values[2].Value);
        Assert.Equal(TagQuality.Good, values[2].Quality);
        Assert.Null(values[2].SourceTs); // 二进制输入不带时标时由采集层打本地时间，驱动原样返回 null

        // 未上送的点保持坏质量并可解释原因。
        var missing = (await driver.ReadAsync(device, new ReadPlan { DeviceId = 1, Tags = [T(9, "AI:60000", TagDataType.Int16)] })).Single();
        Assert.Equal(TagQuality.Bad, missing.Quality);
        Assert.Contains("未上送", missing.Error);

        // 子站在完整性应答后主动断开：缓存读取仍可用，但到期的完整性轮询失败并使驱动断开。
        await Task.Delay(1200);
        var drop = await Assert.ThrowsAnyAsync<Exception>(() => driver.ReadAsync(device, plan));
        Assert.False(driver.IsConnected);
        Assert.False(string.IsNullOrWhiteSpace(driver.LastError));
        Assert.False(string.IsNullOrWhiteSpace(drop.Message));

        // 子站“重启”后重新连接：重新完整性召唤并整体刷新缓存（值、质量、时标都以新一代为准）。
        await driver.ConnectAsync(device);
        Assert.True(driver.IsConnected);
        values = (await driver.ReadAsync(device, plan)).ToDictionary(x => x.TagId);
        for (var i = 0; i < 200; i++)
        {
            var value = values[100 + i];
            Assert.Equal(i * 3 + 900, value.Value);
            Assert.Equal(TagQuality.Good, value.Quality);
            Assert.Equal(NewOffset(Ts2), value.SourceTs);
        }
        Assert.Equal(3210, values[1].Value);
        Assert.Equal(NewOffset(Ts2), values[1].SourceTs);
        Assert.Equal(0, values[2].Value);

        // 恢复后控制命令同样可用（CROB 选中/执行应答成功）。
        await driver.WriteAsync(device, T(3, "BO:1;cmd=CROB", TagDataType.Bool, true), 1);
        Assert.True(driver.IsConnected);

        driver.Disconnect();
        serverCts.Cancel();
        try { await served; } catch (OperationCanceledException) { }
    }

    [Fact]
    public async Task SilentStationTimesOutConnectThenRecoversWhenItStartsAnswering()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var serverCts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var served = ServeSilentThenHealthyAsync(listener, serverCts.Token);

        await using var driver = new Dnp3Driver();
        var device = DeviceFor(port, timeoutMs: 600, integrityIntervalSec: 0);

        var watch = Stopwatch.StartNew();
        var timeout = await Assert.ThrowsAsync<TimeoutException>(() => driver.ConnectAsync(device));
        watch.Stop();
        Assert.Contains("超时", timeout.Message);
        Assert.False(driver.IsConnected);
        Assert.InRange(watch.ElapsedMilliseconds, 450, 5000);

        // 同一地址下一轮重连：子站开始应答完整性召唤，读取恢复。
        await driver.ConnectAsync(device);
        Assert.True(driver.IsConnected);
        var value = (await driver.ReadAsync(device, new ReadPlan { DeviceId = 1, Tags = [T(1, "AI:65535", TagDataType.Int16), T(2, "BI:65535", TagDataType.Bool)] })).ToDictionary(x => x.TagId);
        Assert.Equal(777, value[1].Value);
        Assert.Equal(TagQuality.Good, value[1].Quality);
        Assert.Equal(NewOffset(Ts2), value[1].SourceTs);
        Assert.Equal(1, value[2].Value);

        driver.Disconnect();
        serverCts.Cancel();
        try { await served; } catch (OperationCanceledException) { }
    }

    private static long NewOffset(DateTime ts) => new DateTimeOffset(ts).ToUnixTimeMilliseconds();

    private static async Task SendGenerationAsync(NetworkStream stream, Dnp3LinkFrame request, int seq, int generation, CancellationToken ct)
    {
        var ts = generation == 1 ? Ts1 : Ts2;
        var delta = (generation - 1) * 1000;
        var transport = 0;
        // 20 个 g32v4（flag+int16+时标 6 字节 = 9 字节）一组：5 + 180 = 185 字节，单 APDU 不超 249 字节上限。
        for (var start = 0; start < 200; start += 20)
        {
            var objects = new List<(byte Group, byte Variation, int Index, byte[] Payload)>(20);
            for (var i = start; i < start + 20; i++)
            {
                var payload = new byte[9];
                payload[0] = (byte)(Dnp3Quality.Online | (generation == 1 && i == 150 ? Dnp3Quality.Restart : 0));
                BinaryPrimitives.WriteInt16LittleEndian(payload.AsSpan(1), checked((short)(i * 3 - 100 + delta)));
                Dnp3Codec.EncodeTime(ts).CopyTo(payload.AsSpan(3));
                objects.Add((32, 4, i, payload));
            }
            var unsolicited = Dnp3Codec.Response((seq + start / 20) & 0x0F, objects, unsolicited: true);
            await SendReplyAsync(stream, request, unsolicited, transport++, ct);
        }

        // 最大点号：AI:65535 / BI:65535 需要 0x28（两字节索引前缀）。
        var maxAnalog = new byte[9];
        maxAnalog[0] = Dnp3Quality.Online;
        BinaryPrimitives.WriteInt16LittleEndian(maxAnalog.AsSpan(1), (short)(generation == 1 ? -1234 : 3210));
        Dnp3Codec.EncodeTime(ts).CopyTo(maxAnalog.AsSpan(3));
        var maxBinary = new[] { (byte)(Dnp3Quality.Online | (generation == 1 ? Dnp3Quality.BinaryState : 0)) };
        var final = Dnp3Codec.Response(seq, [(32, 4, 65535, maxAnalog), (1, 2, 65535, maxBinary)]);
        await SendReplyAsync(stream, request, final, transport, ct);
    }

    private static async Task SendReplyAsync(NetworkStream stream, Dnp3LinkFrame request, byte[] application, int transportSeq, CancellationToken ct)
    {
        var user = Dnp3Codec.WrapUser(transportSeq & 0x3F, application);
        var reply = Dnp3Codec.BuildLink(0x04, request.Source, request.Destination, user);
        await stream.WriteAsync(reply, ct);
        await stream.FlushAsync(ct);
    }

    private static async Task ServeTwoGenerationsAsync(TcpListener listener, CancellationToken ct)
    {
        try
        {
            for (var generation = 1; generation <= 2; generation++)
            {
                using var client = await listener.AcceptTcpClientAsync(ct);
                using var stream = client.GetStream();
                var leftover = Array.Empty<byte>();
                while (!ct.IsCancellationRequested)
                {
                    var request = await TryReadUserAsync(stream, leftover, ct);
                    if (request is null) break;
                    var (frame, next, app) = request.Value;
                    leftover = next;
                    var fc = app[1];
                    var seq = Dnp3Codec.ApplicationSequence(app[0]);
                    if (fc == Dnp3Codec.FcRead)
                    {
                        await SendGenerationAsync(stream, frame, seq, generation, ct);
                        // 第 1 代在完整性应答完成后主动断链，模拟现场链路/子站掉线。
                        if (generation == 1) break;
                    }
                    else if (fc == Dnp3Codec.FcOperate)
                    {
                        var index = app[7] | (app[8] << 8);
                        var ack = new byte[11];
                        ack[0] = 0x03; ack[1] = 1; ack[10] = 0; // 控制对象状态 0 = 成功
                        await SendReplyAsync(stream, frame, Dnp3Codec.Response(seq, [(12, 1, index, ack)]), 20, ct);
                    }
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        catch (SocketException) { }
        finally { listener.Stop(); }
    }

    private static async Task ServeSilentThenHealthyAsync(TcpListener listener, CancellationToken ct)
    {
        try
        {
            // 第 1 个连接：接收请求但永不回复，模拟子站死机/网络单通。
            using (var silent = await listener.AcceptTcpClientAsync(ct))
            {
                var stream = silent.GetStream();
                var leftover = Array.Empty<byte>();
                while (await TryReadUserAsync(stream, leftover, ct) is not null) { }
            }
            // 第 2 个连接：正常应答完整性召唤。
            using var client = await listener.AcceptTcpClientAsync(ct);
            using var healthy = client.GetStream();
            var buffer = Array.Empty<byte>();
            while (!ct.IsCancellationRequested)
            {
                var request = await TryReadUserAsync(healthy, buffer, ct);
                if (request is null) break;
                var (frame, next, app) = request.Value;
                buffer = next;
                if (app[1] != Dnp3Codec.FcRead) continue;
                var seq = Dnp3Codec.ApplicationSequence(app[0]);
                var analog = new byte[9];
                analog[0] = Dnp3Quality.Online;
                BinaryPrimitives.WriteInt16LittleEndian(analog.AsSpan(1), 777);
                Dnp3Codec.EncodeTime(Ts2).CopyTo(analog.AsSpan(3));
                var binary = new[] { (byte)(Dnp3Quality.Online | Dnp3Quality.BinaryState) };
                await SendReplyAsync(healthy, frame, Dnp3Codec.Response(seq, [(32, 4, 65535, analog), (1, 2, 65535, binary)]), 0, ct);
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        catch (SocketException) { }
        finally { listener.Stop(); }
    }

    private static async Task<(Dnp3LinkFrame Frame, byte[] Leftover, byte[] App)?> TryReadUserAsync(NetworkStream stream, byte[] leftover, CancellationToken ct)
    {
        var buffer = leftover;
        var chunk = new byte[256];
        while (!ct.IsCancellationRequested)
        {
            Dnp3LinkFrame frame;
            while (true)
            {
                var scan = TryTake(ref buffer, out frame);
                if (scan == Dnp3FrameScan.Ready) break;
                if (scan == Dnp3FrameScan.Invalid) return null;
                int n;
                try { n = await stream.ReadAsync(chunk, ct); }
                catch (OperationCanceledException) { return null; }
                catch (IOException) { return null; }
                if (n == 0) return null;
                var next = new byte[buffer.Length + n];
                buffer.CopyTo(next, 0);
                chunk.AsSpan(0, n).CopyTo(next.AsSpan(buffer.Length));
                buffer = next;
            }
            if (!Dnp3Codec.IsUserData(frame.Control) || frame.UserData.Length < 3) continue;
            var app = frame.UserData.AsSpan(1).ToArray();
            if (app.Length < 2) continue;
            return (frame, buffer, app);
        }
        return null;
    }

    private static Dnp3FrameScan TryTake(ref byte[] buffer, out Dnp3LinkFrame frame)
    {
        ReadOnlySpan<byte> span = buffer;
        var scan = Dnp3Codec.TryReadLink(ref span, out frame, out _);
        if (scan == Dnp3FrameScan.Ready) buffer = span.ToArray();
        return scan;
    }
}
