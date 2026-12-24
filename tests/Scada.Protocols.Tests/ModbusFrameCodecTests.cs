using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using Scada.Protocols;
using Scada.Protocols.Modbus;
using Scada.Tests;

namespace Scada.Protocols.Tests;

/// <summary>
/// 新增 Modbus 帧校验/流式扫描层与既有正常样本的对照回归：
/// 正常请求/应答解析出的地址、数量、寄存器字节、位块、异常码必须与 modbus.json 黄金期望一致。
/// </summary>
public class ModbusFrameCodecTests
{
    [Fact]
    public void Crc16AndLrc_MatchKnownGoldenFrames()
    {
        Assert.Equal(0xD5C5, ModbusFrameCodec.Crc16(ProtocolSamples.Hex("01 03 00 64 00 01")));
        Assert.Equal(0xD485, ModbusFrameCodec.Crc16(ProtocolSamples.Hex("01 03 00 64 00 02")));
        Assert.Equal(0x91, ModbusFrameCodec.Lrc(ProtocolSamples.Hex("01 03 02 30 39")));
        Assert.Equal(0x97, ModbusFrameCodec.Lrc(ProtocolSamples.Hex("01 03 00 64 00 01")));
    }

    [Fact]
    public void NormalModbusSamples_ParseToSameGoldenValues()
    {
        using var document = ProtocolSamples.Load("modbus.json");
        var checkedSamples = 0;
        foreach (var sample in document.RootElement.GetProperty("samples").EnumerateArray())
        {
            var protocol = sample.GetProperty("protocol").GetString()!;
            ModbusFrame request;
            ModbusFrame response;
            switch (protocol)
            {
                case "ModbusTcp":
                    request = ParseTcp(sample, "request", ModbusDirection.Request);
                    response = ParseTcp(sample, "response", ModbusDirection.Response);
                    break;
                case "ModbusRtu":
                case "ModbusRtuOverTcp":
                    request = ParseRtu(sample, "request", ModbusDirection.Request);
                    response = ParseRtu(sample, "response", ModbusDirection.Response);
                    break;
                case "ModbusAscii":
                    request = ParseAscii(sample, "requestText", ModbusDirection.Request);
                    response = ParseAscii(sample, "responseText", ModbusDirection.Response);
                    break;
                default:
                    continue;
            }
            AssertGoldenSample(sample, request, response);
            checkedSamples++;
        }
        Assert.True(checkedSamples >= 10, $"应回归全部正常 Modbus 样本，实际只检查了 {checkedSamples} 个");
    }

    [Fact]
    public void ScanTcp_StickyFrames_AreReturnedOneByOne()
    {
        var first = ProtocolSamples.Hex("0001 0000 0006 01 03 00 64 00 02");
        var second = ProtocolSamples.Hex("0002 0000 0006 01 03 00 C8 00 02");
        var buffer = new byte[first.Length + second.Length + 8];
        first.CopyTo(buffer, 0);
        second.CopyTo(buffer, first.Length);
        var count = first.Length + second.Length;

        Assert.Equal(ModbusScanResult.Ready, ModbusFrameCodec.ScanTcp(buffer, ref count, out var firstLength, out var error));
        Assert.Null(error);
        Assert.Equal(first.Length, firstLength);
        Assert.Equal(first, buffer.AsSpan(0, firstLength).ToArray());

        var remaining = count - firstLength;
        buffer.AsSpan(firstLength, remaining).CopyTo(buffer);
        count = remaining;
        Assert.Equal(ModbusScanResult.Ready, ModbusFrameCodec.ScanTcp(buffer, ref count, out var secondLength, out error));
        Assert.Null(error);
        Assert.Equal(second.Length, secondLength);
        Assert.Equal(second, buffer.AsSpan(0, secondLength).ToArray());

        remaining = count - secondLength;
        buffer.AsSpan(secondLength, remaining).CopyTo(buffer);
        count = remaining;
        Assert.Equal(ModbusScanResult.NeedMore, ModbusFrameCodec.ScanTcp(buffer, ref count, out _, out error));
        Assert.Null(error);
        Assert.Equal(0, count);
    }

    [Fact]
    public void ScanTcp_SplitFrame_ReturnsNeedMoreUntilLastByte()
    {
        var frame = ProtocolSamples.Hex("0001 0000 0006 01 03 00 64 00 02");
        var buffer = new byte[frame.Length];
        var count = 0;
        for (var i = 0; i < frame.Length; i++)
        {
            buffer[count++] = frame[i];
            var result = ModbusFrameCodec.ScanTcp(buffer, ref count, out var frameLength, out var error);
            Assert.Null(error);
            if (i < frame.Length - 1)
            {
                Assert.Equal(ModbusScanResult.NeedMore, result);
                Assert.Equal(0, frameLength);
                Assert.Equal(i + 1, count);
            }
            else
            {
                Assert.Equal(ModbusScanResult.Ready, result);
                Assert.Equal(frame.Length, frameLength);
            }
        }
    }

    [Fact]
    public void TryParseTcp_NonZeroProtocolId_IsProtocolError()
    {
        var frame = ProtocolSamples.Hex("0001 0001 0006 01 03 00 64 00 02");
        Assert.False(ModbusFrameCodec.TryParseTcp(frame, out _, out var error, ModbusDirection.Request));
        Assert.NotNull(error);
        Assert.Equal(ProtocolErrorCategory.Protocol, error.Category);
        Assert.Equal(ProtocolErrorCode.InvalidProtocolId, error.Code);
    }

    [Fact]
    public void TransactionTracker_ClassifiesDuplicateLateUnexpectedAndTimeout()
    {
        var tracker = new ModbusTransactionTracker(timeoutMs: 500);

        var unexpected = tracker.Accept(99, 0);
        Assert.Equal(ModbusResponseDisposition.Unexpected, unexpected.Disposition);
        Assert.Equal(ProtocolErrorCategory.Communication, unexpected.Error!.Category);
        Assert.Equal(ProtocolErrorCode.UnexpectedResponse, unexpected.Error.Code);

        tracker.TrackRequest(1, 1000);
        var accepted = tracker.Accept(1, 1200);
        Assert.Equal(ModbusResponseDisposition.Accepted, accepted.Disposition);
        Assert.Null(accepted.Error);
        var duplicate = tracker.Accept(1, 1300);
        Assert.Equal(ModbusResponseDisposition.Duplicate, duplicate.Disposition);
        Assert.Equal(ProtocolErrorCategory.Communication, duplicate.Error!.Category);
        Assert.Equal(ProtocolErrorCode.DuplicateResponse, duplicate.Error.Code);

        tracker.TrackRequest(2, 1000);
        var late = tracker.Accept(2, 1600);
        Assert.Equal(ModbusResponseDisposition.Late, late.Disposition);
        Assert.Equal(ProtocolErrorCode.LateResponse, late.Error!.Code);

        tracker.TrackRequest(3, 2000);
        var expired = Assert.Single(tracker.Expire(2600));
        Assert.Equal(ProtocolErrorCategory.Communication, expired.Category);
        Assert.Equal(ProtocolErrorCode.Timeout, expired.Code);
        Assert.Empty(tracker.Expire(2700));
        var afterExpire = tracker.Accept(3, 2700);
        Assert.Equal(ModbusResponseDisposition.Late, afterExpire.Disposition);
        Assert.Equal(ProtocolErrorCode.LateResponse, afterExpire.Error!.Code);
        Assert.Equal(0, tracker.PendingCount);
    }

    [Fact]
    public void TransactionTracker_MemoryIsBounded()
    {
        var tracker = new ModbusTransactionTracker(timeoutMs: 500);
        for (var i = 0; i < ModbusTransactionTracker.MaxRememberedTransactions * 4; i++)
            tracker.TrackRequest(i % 65536, 1000 + i);
        Assert.Equal(ModbusTransactionTracker.MaxRememberedTransactions, tracker.RememberedCount);
        Assert.True(tracker.PendingCount <= ModbusTransactionTracker.MaxRememberedTransactions);
    }

    private static ModbusFrame ParseTcp(JsonElement sample, string field, ModbusDirection direction)
    {
        var bytes = ProtocolSamples.Hex(sample.GetProperty(field).GetString());
        Assert.True(ModbusFrameCodec.TryParseTcp(bytes, out var parsed, out var error, direction),
            $"{sample.GetProperty("id").GetString()} {field}: {error?.Message}");
        Assert.Null(error);
        return parsed!;
    }

    private static ModbusFrame ParseRtu(JsonElement sample, string field, ModbusDirection direction)
    {
        var bytes = ProtocolSamples.Hex(sample.GetProperty(field).GetString());
        Assert.True(ModbusFrameCodec.TryParseRtu(bytes, out var parsed, out var error, direction),
            $"{sample.GetProperty("id").GetString()} {field}: {error?.Message}");
        Assert.Null(error);
        return parsed!;
    }

    private static ModbusFrame ParseAscii(JsonElement sample, string field, ModbusDirection direction)
    {
        var text = sample.GetProperty(field).GetString()!;
        Assert.True(ModbusFrameCodec.TryParseAscii(text, out var parsed, out var error, direction),
            $"{sample.GetProperty("id").GetString()} {field}: {error?.Message}");
        Assert.Null(error);
        return parsed!;
    }

    private static void AssertGoldenSample(JsonElement sample, ModbusFrame request, ModbusFrame response)
    {
        var expect = sample.GetProperty("expect");
        var function = (byte)expect.GetProperty("function").GetInt32();
        Assert.Equal(function, request.Function);
        Assert.Equal(function, response.Function);

        if (expect.TryGetProperty("transactionId", out var transactionId))
        {
            Assert.Equal(transactionId.GetInt32(), request.TransactionId);
            Assert.Equal(transactionId.GetInt32(), response.TransactionId);
        }
        if (expect.TryGetProperty("unitId", out var unitId))
        {
            Assert.Equal((byte)unitId.GetInt32(), request.Unit);
            Assert.Equal((byte)unitId.GetInt32(), response.Unit);
        }
        if (expect.TryGetProperty("station", out var station))
        {
            Assert.Equal((byte)station.GetInt32(), request.Unit);
            Assert.Equal((byte)station.GetInt32(), response.Unit);
        }

        if (expect.TryGetProperty("startAddress", out var startAddress))
        {
            Assert.Equal(startAddress.GetInt32(), ReadUInt16BigEndian(request.Data.AsSpan(0, 2)));
            Assert.Equal(expect.GetProperty("quantity").GetInt32(), ReadUInt16BigEndian(request.Data.AsSpan(2, 2)));
        }
        if (expect.TryGetProperty("address", out var address))
        {
            Assert.Equal(address.GetInt32(), ReadUInt16BigEndian(request.Data.AsSpan(0, 2)));
            Assert.Equal(expect.GetProperty("writeValue").GetInt32(), ReadUInt16BigEndian(request.Data.AsSpan(2, 2)));
            Assert.Equal(expect.GetProperty("writeValue").GetInt32(), ReadUInt16BigEndian(response.Data.AsSpan(2, 2)));
        }

        if (expect.TryGetProperty("exceptionCode", out var exceptionCode))
        {
            Assert.True(response.IsExceptionResponse);
            Assert.Equal((byte)exceptionCode.GetInt32(), response.ExceptionCode);
            Assert.Empty(response.Data);
            return;
        }

        Assert.False(response.IsExceptionResponse);
        if (expect.TryGetProperty("registerHex", out var registerHex))
        {
            var expected = ProtocolSamples.Hex(registerHex.GetString());
            Assert.Equal((byte)expected.Length, response.Data[0]);
            Assert.Equal(expected, response.Data[1..]);
        }
        if (expect.TryGetProperty("bitBlockHex", out var bitBlockHex))
        {
            var expected = ProtocolSamples.Hex(bitBlockHex.GetString());
            Assert.Equal((byte)expected.Length, response.Data[0]);
            Assert.Equal(expected, response.Data[1..]);
        }
        if (expect.TryGetProperty("text", out var text))
        {
            Assert.Equal(Encoding.ASCII.GetBytes(text.GetString()!), response.Data[1..]);
        }
    }

    private static int ReadUInt16BigEndian(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt16BigEndian(bytes);
}