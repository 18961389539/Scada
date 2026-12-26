using System.Buffers.Binary;
using System.Text;
using Scada.Core.Protocols;
using Scada.Protocols.Dnp3;

namespace Scada.Protocols.Tests;

public class Dnp3CodecTests
{
    [Fact]
    public void CrcMatchesPublishedCheckValue()
    {
        var payload = Encoding.ASCII.GetBytes("123456789");
        Assert.Equal(Dnp3Crc.Check123456789, Dnp3Crc.Compute(payload));
        var framed = new List<byte>();
        Dnp3Crc.Append(framed, payload);
        Assert.True(Dnp3Crc.Check(framed.ToArray()));
    }

    [Fact]
    public void LinkFrameRoundtripsAndRejectsBadCrc()
    {
        var user = "hello-dnp3"u8.ToArray();
        var frame = Dnp3Codec.BuildLink(Dnp3Codec.MasterUnconfirmed, 4, 1, user);
        ReadOnlySpan<byte> buffer = frame;
        Assert.Equal(Dnp3FrameScan.Ready, Dnp3Codec.TryReadLink(ref buffer, out var parsed, out var error));
        Assert.Null(error);
        Assert.True(buffer.IsEmpty);
        Assert.Equal(Dnp3Codec.MasterUnconfirmed, parsed.Control);
        Assert.Equal((ushort)4, parsed.Destination);
        Assert.Equal((ushort)1, parsed.Source);
        Assert.Equal(user, parsed.UserData);

        frame[9] ^= 0xFF;
        ReadOnlySpan<byte> bad = frame;
        Assert.Equal(Dnp3FrameScan.Invalid, Dnp3Codec.TryReadLink(ref bad, out _, out var crcError));
        Assert.Contains("校验", crcError);
    }

    [Fact]
    public void IntegrityAndEventRequestsContainClassObjects()
    {
        var integrity = Dnp3Codec.IntegrityRequest(3);
        Assert.Equal(1, integrity[1]);
        Assert.Equal(60, integrity[2]);
        Assert.Equal(1, integrity[3]);
        Assert.Equal(0x06, integrity[4]);

        var ev = Dnp3Codec.EventRequest(4);
        Assert.Equal(new byte[] { 60, 2, 0x06, 60, 3, 0x06, 60, 4, 0x06 }, ev[2..]);
    }

    [Fact]
    public void ParsesFlaggedBinaryAndAnalogWithTimestamp()
    {
        var ts = new DateTime(2024, 5, 1, 8, 30, 0, DateTimeKind.Utc);
        var time = Dnp3Codec.EncodeTime(ts);
        Assert.Equal(ts.ToUniversalTime(), Dnp3Codec.UnixEpoch.AddMilliseconds(
            time[0] | ((long)time[1] << 8) | ((long)time[2] << 16) | ((long)time[3] << 24) | ((long)time[4] << 32) | ((long)time[5] << 40)));

        var analog = new byte[5];
        analog[0] = Dnp3Quality.Online;
        BinaryPrimitives.WriteInt32LittleEndian(analog.AsSpan(1), 42);
        var binary = new byte[] { (byte)(Dnp3Quality.Online | Dnp3Quality.BinaryState) };
        var timed = new byte[7];
        timed[0] = (byte)(Dnp3Quality.Online | Dnp3Quality.BinaryState);
        time.CopyTo(timed.AsSpan(1));

        var app = Dnp3Codec.Response(1, [
            (1, 2, 3, binary),
            (30, 1, 10, analog),
            (2, 2, 7, timed)
        ]);
        Assert.True(Dnp3Codec.TryParseApplication(app, out var points, out var iin, out var unsolicited, out var error), error);
        Assert.Equal((ushort)0, iin);
        Assert.False(unsolicited);
        Assert.Equal(3, points.Count);

        var bi = points.Single(x => x.Kind == Dnp3ObjectKind.BinaryInput && x.Index == 3);
        Assert.Equal(1, bi.Value);
        Assert.Equal(Dnp3Quality.Online | Dnp3Quality.BinaryState, bi.Flags);

        var ai = points.Single(x => x.Kind == Dnp3ObjectKind.AnalogInput && x.Index == 10);
        Assert.Equal(42, ai.Value);
        Assert.Equal(Dnp3Quality.Online, ai.Flags);

        var ev = points.Single(x => x.Index == 7);
        Assert.NotNull(ev.SourceTs);
        Assert.Equal(new DateTimeOffset(ts).ToUnixTimeMilliseconds(), ev.SourceTs);
    }

    [Fact]
    public void ParsesPackedBinaryInputStartStop()
    {
        // g1v1, qualifier 0x00, start 0 stop 2, bits 0b0000_0101 → index 0 and 2 on.
        var app = new List<byte> { Dnp3Codec.AppControl(0), Dnp3Codec.FcResponse, 0, 0, 1, 1, 0x00, 0, 2, 0b0000_0101 };
        Assert.True(Dnp3Codec.TryParseApplication(app.ToArray(), out var points, out _, out _, out var error), error);
        Assert.Equal(3, points.Count);
        Assert.Equal(1, points.Single(x => x.Index == 0).Value);
        Assert.Equal(0, points.Single(x => x.Index == 1).Value);
        Assert.Equal(1, points.Single(x => x.Index == 2).Value);
    }

    [Fact]
    public void CrobAndAnalogOperateFramesAreBoundedRequests()
    {
        var crob = Dnp3Codec.CrobOperate(1, 5, true);
        Assert.Equal(Dnp3Codec.FcOperate, crob[1]);
        Assert.Equal(12, crob[2]);
        Assert.Equal(1, crob[3]);
        Assert.Equal(5, crob[7]);
        Assert.Equal(0x03, crob[9]);

        var ao = Dnp3Codec.AnalogOperate(2, 8, 12.5);
        Assert.Equal(41, ao[2]);
        Assert.Equal(3, ao[3]);
        Assert.Equal(8, ao[7]);
        Assert.Equal(12.5f, BinaryPrimitives.ReadSingleLittleEndian(ao.AsSpan(9, 4)));
    }

    [Fact]
    public void ConfirmUsesTheUnsolicitedSequenceWithoutTheConfirmBit()
    {
        var confirm = Dnp3Codec.Confirm(9);
        Assert.Equal(2, confirm.Length);
        Assert.Equal(Dnp3Codec.FcConfirm, confirm[1]);
        Assert.Equal(9, Dnp3Codec.ApplicationSequence(confirm[0]));
        Assert.False(Dnp3Codec.RequestsConfirm(confirm[0]));
        Assert.True((confirm[0] & 0x10) != 0);

        var requested = Dnp3Codec.AppControl(9, confirm: true, unsolicited: true);
        Assert.True(Dnp3Codec.RequestsConfirm(requested));
        Assert.Equal(9, Dnp3Codec.ApplicationSequence(requested));
    }

    [Fact]
    public void RequestErrorReadsIin2Bits()
    {
        Assert.Null(Dnp3Codec.RequestError(0x0040)); // IIN1 device trouble is not a request error
        Assert.Equal("子站否定应答（功能码不支持）", Dnp3Codec.RequestError(0x0001 << 8));
        Assert.Equal("子站否定应答（参数无效）", Dnp3Codec.RequestError(0x0004 << 8));
    }

    [Fact]
    public void ParsesCrobAndAnalogStatusAndRejectsNegativeAck()
    {
        var crob = new byte[11];
        crob[0] = 0x03; crob[1] = 1; crob[10] = 4;
        var analog = new byte[5];
        analog[4] = 6;
        var ok = Dnp3Codec.Response(1, [(12, 1, 1, crob), (41, 3, 10, analog)]);
        Assert.True(Dnp3Codec.TryParseApplication(ok, out _, out _, out _, out var acks, out var error));
        Assert.Null(error);
        Assert.Equal(2, acks.Count);
        Assert.Equal("控制对象状态为失败（不支持）", Dnp3Codec.ControlStatusError(acks[0].Status));
        Assert.Equal("控制对象状态为失败（硬件故障）", Dnp3Codec.ControlStatusError(acks[1].Status));

        var iin = new byte[] { Dnp3Codec.AppControl(1), Dnp3Codec.FcResponse, 0, 0x04 };
        Assert.True(Dnp3Codec.TryParseApplication(iin, out _, out var bits, out _, out var none, out _));
        Assert.Equal("子站否定应答（参数无效）", Dnp3Codec.RequestError(bits));
        Assert.Empty(none);
    }

    [Fact]
    public void ResponseUsesTwoOctetIndexQualifierWhenIndexExceedsOneOctet()
    {
        var analog = new byte[5];
        analog[0] = Dnp3Quality.Online;
        BinaryPrimitives.WriteInt32LittleEndian(analog.AsSpan(1), -7);
        var ack = new byte[11];
        ack[10] = 0;
        var app = Dnp3Codec.Response(3, [(30, 1, 255, analog), (30, 1, 256, analog), (12, 1, 65535, ack)]);

        // 同组只要有点号 >255，整组改用 0x28：2 字节数量 + 每对象 2 字节索引前缀。
        Assert.Equal(30, app[4]);
        Assert.Equal(1, app[5]);
        Assert.Equal(0x28, app[6]);
        Assert.Equal(2, app[7]);
        Assert.Equal(0, app[8]);
        Assert.Equal(255, app[9]);
        Assert.Equal(0, app[10]);
        Assert.Equal(0, app[16]);
        Assert.Equal(1, app[17]);
        Assert.Equal(12, app[23]);
        Assert.Equal(0x28, app[25]);
        Assert.Equal(1, app[26]);
        Assert.Equal(0, app[27]);
        Assert.Equal(0xFF, app[28]);
        Assert.Equal(0xFF, app[29]);

        Assert.True(Dnp3Codec.TryParseApplication(app, out var points, out _, out _, out var acks, out var error), error);
        Assert.Equal([255, 256], points.Select(x => x.Index).ToArray());
        Assert.All(points, p => Assert.Equal(-7, p.Value));
        Assert.Equal(65535, acks.Single().Index);
        Assert.Equal(0, acks.Single().Status);
    }

    [Fact]
    public void ResponseKeepsCompactQualifierForSmallIndexesAndRejectsOutOfRangeOrOversize()
    {
        var payload = new byte[] { (byte)(Dnp3Quality.Online | Dnp3Quality.BinaryState) };
        var app = Dnp3Codec.Response(1, [(1, 2, 3, payload), (1, 2, 7, payload)]);
        Assert.Equal(0x17, app[6]);
        Assert.Equal(2, app[7]);
        Assert.Equal(3, app[8]);
        Assert.Equal(7, app[10]);

        Assert.Throws<ArgumentOutOfRangeException>(() => Dnp3Codec.Response(1, [(1, 2, 65536, payload)]));
        Assert.Throws<ArgumentOutOfRangeException>(() => Dnp3Codec.Response(1, [(1, 2, -1, payload)]));

        // 单应用报文上限 249 字节：超过时拒绝并提示拆帧，不生成对端必然拒收的超长 APDU。
        var big = Enumerable.Range(0, 130).Select(i => ((byte)1, (byte)2, i, new byte[] { 0x81 })).ToArray();
        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => Dnp3Codec.Response(1, big));
        Assert.Contains("拆分", ex.Message);
    }
}
