using System.Text.Json;
using Scada.Core.Enums;
using Scada.Protocols;
using Scada.Protocols.Dnp3;
using Scada.Protocols.Iec104;
using Scada.Protocols.Modbus;
using Scada.Protocols.S7;
using Scada.Tests;

namespace Scada.Protocols.Tests;

/// <summary>
/// 固定异常样本（tests/fixtures/protocol-samples/protocol-exceptions.json）的驱动：
/// 覆盖 CRC、粘包/拆包、空报文、长度错误、地址越界、非法功能码、字节序异常、极端数值、
/// 重复响应、迟到响应、超大报文 11 类场景，并断言错误分类（协议/通信/数据质量）与稳定错误码。
/// </summary>
public class ProtocolExceptionSampleTests
{
    private const string ExceptionFile = "protocol-exceptions.json";
    private static readonly string[] RequiredKinds =
    [
        "crcError", "sticky", "split", "empty", "lengthError", "addressOutOfRange",
        "illegalFunction", "byteOrder", "extremeValue", "duplicateResponse", "lateResponse", "oversized",
    ];

    [Fact]
    public void ExceptionSamples_CoverEveryRequiredScenario()
    {
        using var document = ProtocolSamples.Load(ExceptionFile);
        var kinds = document.RootElement.GetProperty("samples").EnumerateArray()
            .Select(x => x.GetProperty("kind").GetString()!)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var kind in RequiredKinds)
            Assert.Contains(kind, kinds);
    }

    [Fact]
    public void FixedExceptionSamples_MatchExpectedCategoryCodeAndBehaviour()
    {
        using var document = ProtocolSamples.Load(ExceptionFile);
        var samples = document.RootElement.GetProperty("samples").EnumerateArray().ToArray();
        Assert.NotEmpty(samples);
        foreach (var sample in samples)
        {
            var id = sample.GetProperty("id").GetString()!;
            try
            {
                RunSample(sample);
            }
            catch (Exception ex)
            {
                throw new Xunit.Sdk.XunitException($"固定异常样本 {id} 失败：{ex.GetType().Name}: {ex.Message}");
            }
        }
    }

    [Fact]
    public void NormalSamples_AreUnaffectedByExceptionHardening()
    {
        // 固定异常样本之外，正常协议样本仍全部按黄金期望解析（现有 ProtocolSampleTests 也做同样回归）。
        using var document = ProtocolSamples.Load("modbus.json");
        foreach (var sample in document.RootElement.GetProperty("samples").EnumerateArray())
        {
            var protocol = sample.GetProperty("protocol").GetString()!;
            if (protocol == "ModbusTcp")
            {
                Assert.True(ModbusFrameCodec.TryParseTcp(ProtocolSamples.Hex(sample.GetProperty("request").GetString()),
                    out var request, out var requestError, ModbusDirection.Request), requestError?.Message);
                Assert.NotNull(request);
                Assert.True(ModbusFrameCodec.TryParseTcp(ProtocolSamples.Hex(sample.GetProperty("response").GetString()),
                    out var response, out var responseError, ModbusDirection.Response), responseError?.Message);
                Assert.NotNull(response);
            }
            else if (protocol is "ModbusRtu" or "ModbusRtuOverTcp")
            {
                Assert.True(ModbusFrameCodec.TryParseRtu(ProtocolSamples.Hex(sample.GetProperty("request").GetString()),
                    out _, out var requestError, ModbusDirection.Request), requestError?.Message);
                Assert.True(ModbusFrameCodec.TryParseRtu(ProtocolSamples.Hex(sample.GetProperty("response").GetString()),
                    out _, out var responseError, ModbusDirection.Response), responseError?.Message);
            }
            else if (protocol == "ModbusAscii")
            {
                Assert.True(ModbusFrameCodec.TryParseAscii(sample.GetProperty("requestText").GetString(),
                    out _, out var requestError, ModbusDirection.Request), requestError?.Message);
                Assert.True(ModbusFrameCodec.TryParseAscii(sample.GetProperty("responseText").GetString(),
                    out _, out var responseError, ModbusDirection.Response), responseError?.Message);
            }
        }
    }

    private static void RunSample(JsonElement sample)
    {
        var protocol = sample.GetProperty("protocol").GetString()!;
        var kind = sample.GetProperty("kind").GetString()!;
        switch (kind)
        {
            case "crcError": RunCrcError(sample, protocol); break;
            case "sticky": RunSticky(sample, protocol); break;
            case "split": RunSplit(sample, protocol); break;
            case "empty": RunEmpty(sample, protocol); break;
            case "lengthError": RunLengthError(sample, protocol); break;
            case "addressOutOfRange": RunAddressOutOfRange(sample, protocol); break;
            case "illegalFunction": RunIllegalFunction(sample, protocol); break;
            case "byteOrder": RunByteOrder(sample); break;
            case "extremeValue": RunExtremeValue(sample, protocol); break;
            case "duplicateResponse":
            case "lateResponse": RunResponseScenario(sample); break;
            case "oversized": RunOversized(sample, protocol); break;
            default: throw new Xunit.Sdk.XunitException($"未知异常样本 kind={kind}");
        }
    }

    private static void RunCrcError(JsonElement sample, string protocol)
    {
        switch (protocol)
        {
            case "ModbusRtu":
                Assert.False(ModbusFrameCodec.TryParseRtu(ProtocolSamples.Hex(sample.GetProperty("response").GetString()),
                    out var rtuFrame, out var rtuError, Direction(sample)));
                Assert.Null(rtuFrame);
                AssertFault(rtuError, sample);
                break;
            case "ModbusAscii":
                Assert.False(ModbusFrameCodec.TryParseAscii(sample.GetProperty("responseText").GetString(),
                    out var asciiFrame, out var asciiError, Direction(sample)));
                Assert.Null(asciiFrame);
                AssertFault(asciiError, sample);
                break;
            case "Dnp3":
                var bytes = ProtocolSamples.Hex(sample.GetProperty("frame").GetString());
                ReadOnlySpan<byte> span = bytes;
                Assert.Equal(Dnp3FrameScan.Invalid, Dnp3Codec.TryReadLinkDetailed(ref span, out _, out var dnpError));
                AssertFault(dnpError, sample);
                break;
            default: throw new Xunit.Sdk.XunitException($"crcError 未支持的协议 {protocol}");
        }
    }

    private static void RunSticky(JsonElement sample, string protocol)
    {
        var bytes = ProtocolSamples.Hex(sample.GetProperty("framesHex").GetString());
        var expectedFrames = sample.GetProperty("expect").GetProperty("frames").GetInt32();
        switch (protocol)
        {
            case "Iec104":
            {
                var buffer = new byte[bytes.Length + 16];
                bytes.CopyTo(buffer, 0);
                var count = bytes.Length;
                var frames = 0;
                while (true)
                {
                    var scan = Iec104Codec.Scan(buffer, ref count, out var length, out var skipped);
                    if (scan == FrameScan.NeedMore) break;
                    Assert.Equal(FrameScan.Ready, scan);
                    Assert.Equal(0, skipped);
                    Assert.InRange(length, Iec104Codec.ApciLength, Iec104Codec.MaxApduLength);
                    Assert.NotNull(Iec104Codec.Decode(buffer.AsSpan(0, length)));
                    frames++;
                    var remaining = count - length;
                    buffer.AsSpan(length, remaining).CopyTo(buffer);
                    count = remaining;
                }
                Assert.Equal(0, count);
                Assert.Equal(expectedFrames, frames);
                break;
            }
            case "Dnp3":
            {
                ReadOnlySpan<byte> span = bytes;
                var frames = 0;
                while (!span.IsEmpty)
                {
                    Assert.Equal(Dnp3FrameScan.Ready, Dnp3Codec.TryReadLinkDetailed(ref span, out var frame, out var error));
                    Assert.Null(error);
                    Assert.NotEmpty(frame.UserData);
                    frames++;
                }
                Assert.Equal(expectedFrames, frames);
                break;
            }
            case "ModbusTcp":
            {
                var buffer = new byte[bytes.Length + 16];
                bytes.CopyTo(buffer, 0);
                var count = bytes.Length;
                var frames = 0;
                while (true)
                {
                    var result = ModbusFrameCodec.ScanTcp(buffer, ref count, out var length, out var error);
                    if (result == ModbusScanResult.NeedMore) break;
                    Assert.Equal(ModbusScanResult.Ready, result);
                    Assert.Null(error);
                    Assert.True(ModbusFrameCodec.TryParseTcp(buffer.AsSpan(0, length), out var parsed, out var parseError,
                        ModbusDirection.Request));
                    Assert.Null(parseError);
                    Assert.NotNull(parsed);
                    frames++;
                    var remaining = count - length;
                    buffer.AsSpan(length, remaining).CopyTo(buffer);
                    count = remaining;
                }
                Assert.Equal(0, count);
                Assert.Equal(expectedFrames, frames);
                break;
            }
            default: throw new Xunit.Sdk.XunitException($"sticky 未支持的协议 {protocol}");
        }
    }

    private static void RunSplit(JsonElement sample, string protocol)
    {
        var frame = ProtocolSamples.Hex(sample.GetProperty("frame").GetString());
        var chunkSize = sample.GetProperty("chunkSize").GetInt32();
        Assert.True(chunkSize > 0);
        var expectedLength = sample.GetProperty("expect").GetProperty("frameLength").GetInt32();
        Assert.Equal(frame.Length, expectedLength);
        switch (protocol)
        {
            case "Iec104":
            {
                var buffer = new byte[frame.Length];
                var count = 0;
                for (var offset = 0; offset < frame.Length; offset += chunkSize)
                {
                    var chunk = Math.Min(chunkSize, frame.Length - offset);
                    frame.AsSpan(offset, chunk).CopyTo(buffer.AsSpan(count));
                    count += chunk;
                    var isLast = offset + chunk >= frame.Length;
                    var scan = Iec104Codec.Scan(buffer, ref count, out var length, out var skipped);
                    Assert.Equal(0, skipped);
                    if (!isLast)
                    {
                        Assert.Equal(FrameScan.NeedMore, scan);
                        Assert.Equal(0, length);
                    }
                    else
                    {
                        Assert.Equal(FrameScan.Ready, scan);
                        Assert.Equal(expectedLength, length);
                        Assert.Equal(frame, buffer.AsSpan(0, length).ToArray());
                    }
                }
                break;
            }
            case "Dnp3":
            {
                var buffer = new byte[frame.Length];
                var count = 0;
                for (var offset = 0; offset < frame.Length; offset += chunkSize)
                {
                    var chunk = Math.Min(chunkSize, frame.Length - offset);
                    frame.AsSpan(offset, chunk).CopyTo(buffer.AsSpan(count));
                    count += chunk;
                    var isLast = offset + chunk >= frame.Length;
                    ReadOnlySpan<byte> span = buffer.AsSpan(0, count);
                    var scan = Dnp3Codec.TryReadLinkDetailed(ref span, out var parsed, out var error);
                    if (!isLast)
                    {
                        Assert.Equal(Dnp3FrameScan.NeedMore, scan);
                        Assert.Null(error);
                    }
                    else
                    {
                        Assert.Equal(Dnp3FrameScan.Ready, scan);
                        Assert.Null(error);
                        Assert.True(span.IsEmpty);
                        Assert.NotEmpty(parsed.UserData);
                    }
                }
                break;
            }
            case "ModbusTcp":
            {
                var buffer = new byte[frame.Length];
                var count = 0;
                for (var offset = 0; offset < frame.Length; offset += chunkSize)
                {
                    var chunk = Math.Min(chunkSize, frame.Length - offset);
                    frame.AsSpan(offset, chunk).CopyTo(buffer.AsSpan(count));
                    count += chunk;
                    var isLast = offset + chunk >= frame.Length;
                    var scan = ModbusFrameCodec.ScanTcp(buffer, ref count, out var length, out var error);
                    if (!isLast)
                    {
                        Assert.Equal(ModbusScanResult.NeedMore, scan);
                        Assert.Equal(0, length);
                        Assert.Null(error);
                    }
                    else
                    {
                        Assert.Equal(ModbusScanResult.Ready, scan);
                        Assert.Equal(expectedLength, length);
                        Assert.Null(error);
                    }
                }
                break;
            }
            default: throw new Xunit.Sdk.XunitException($"split 未支持的协议 {protocol}");
        }
    }

    private static void RunEmpty(JsonElement sample, string protocol)
    {
        byte[] emptyBytes = [];
        ReadOnlySpan<byte> empty = emptyBytes;
        switch (protocol)
        {
            case "Iec104":
            {
                var buffer = new byte[4];
                var count = 0;
                Assert.Equal(FrameScan.NeedMore, Iec104Codec.Scan(buffer, ref count, out _, out _));
                AssertProtocolException(() => Iec104Codec.Decode(emptyBytes), sample);
                break;
            }
            case "ModbusTcp":
                Assert.False(ModbusFrameCodec.TryParseTcp(empty, out _, out var tcpError));
                AssertFault(tcpError, sample);
                break;
            case "ModbusRtu":
                Assert.False(ModbusFrameCodec.TryParseRtu(empty, out _, out var rtuError));
                AssertFault(rtuError, sample);
                break;
            case "ModbusAscii":
                Assert.False(ModbusFrameCodec.TryParseAscii(ReadOnlySpan<char>.Empty, out _, out var asciiError));
                AssertFault(asciiError, sample);
                break;
            case "Dnp3":
                Assert.False(Dnp3Codec.TryParseApplicationDetailed(empty, out _, out _, out _, out _, out var appError));
                AssertFault(appError, sample);
                Assert.Equal(Dnp3FrameScan.NeedMore, Dnp3Codec.TryReadLinkDetailed(ref empty, out _, out var linkError));
                Assert.Null(linkError);
                break;
            case "S7":
                Assert.Equal(sample.GetProperty("expect").GetProperty("decoded").GetString(), S7StringCodec.Decode(empty));
                break;
            default: throw new Xunit.Sdk.XunitException($"empty 未支持的协议 {protocol}");
        }
    }

    private static void RunLengthError(JsonElement sample, string protocol)
    {
        switch (protocol)
        {
            case "Iec104":
                AssertProtocolException(() => Iec104Codec.Decode(ProtocolSamples.Hex(sample.GetProperty("frame").GetString())), sample);
                break;
            case "ModbusTcp":
                var tcpField = sample.TryGetProperty("frame", out _) ? "frame"
                    : sample.TryGetProperty("response", out _) ? "response" : "request";
                Assert.False(ModbusFrameCodec.TryParseTcp(ProtocolSamples.Hex(sample.GetProperty(tcpField).GetString()),
                    out _, out var tcpError, Direction(sample)));
                AssertFault(tcpError, sample);
                break;
            case "Dnp3":
                var bytes = ProtocolSamples.Hex(sample.GetProperty("frame").GetString());
                ReadOnlySpan<byte> span = bytes;
                Assert.Equal(Dnp3FrameScan.Invalid, Dnp3Codec.TryReadLinkDetailed(ref span, out _, out var dnpError));
                AssertFault(dnpError, sample);
                break;
            default: throw new Xunit.Sdk.XunitException($"lengthError 未支持的协议 {protocol}");
        }
    }

    private static void RunAddressOutOfRange(JsonElement sample, string protocol)
    {
        switch (protocol)
        {
            case "ModbusTcp":
                Assert.False(ModbusFrameCodec.TryParseTcp(ProtocolSamples.Hex(sample.GetProperty("request").GetString()),
                    out _, out var tcpError, Direction(sample)));
                AssertFault(tcpError, sample);
                break;
            case "RegisterValue":
            {
                var block = ProtocolSamples.Hex(sample.GetProperty("block").GetString());
                var dataType = ParseDataType(sample);
                var byteOrder = ParseByteOrder(sample);
                var offset = sample.GetProperty("registerOffset").GetInt32();
                Assert.False(RegisterValueCodec.TryDecodeRegisterFault(block, offset, dataType, byteOrder, out _, out var fault));
                AssertFault(fault, sample);
                break;
            }
            case "Iec104":
            {
                var asdu = new Asdu(
                    TypeId: (byte)sample.GetProperty("typeId").GetInt32(),
                    Sequence: false,
                    Cause: Iec104Types.CotSpont,
                    Negative: false,
                    Test: false,
                    Originator: 0,
                    CommonAddress: sample.GetProperty("commonAddress").GetInt32(),
                    Objects: [new InfoObject(sample.GetProperty("ioa").GetInt32(), [0])]);
                AssertProtocolException(() => Iec104Codec.EncodeAsdu(asdu), sample);
                break;
            }
            default: throw new Xunit.Sdk.XunitException($"addressOutOfRange 未支持的协议 {protocol}");
        }
    }

    private static void RunIllegalFunction(JsonElement sample, string protocol)
    {
        switch (protocol)
        {
            case "ModbusTcp":
            {
                var field = sample.TryGetProperty("request", out _) ? "request" : "response";
                Assert.False(ModbusFrameCodec.TryParseTcp(ProtocolSamples.Hex(sample.GetProperty(field).GetString()),
                    out _, out var tcpError, Direction(sample)));
                AssertFault(tcpError, sample);
                break;
            }
            case "Dnp3":
                Assert.False(Dnp3Codec.TryParseApplicationDetailed(
                    ProtocolSamples.Hex(sample.GetProperty("application").GetString()), out _, out _, out _, out _, out var dnpError));
                AssertFault(dnpError, sample);
                break;
            case "Iec104":
            {
                var apdu = Iec104Codec.Decode(ProtocolSamples.Hex(sample.GetProperty("frame").GetString()));
                Assert.NotNull(apdu.Asdu);
                Assert.True(apdu.Asdu.Unsupported);
                Assert.True(sample.GetProperty("expect").GetProperty("unsupported").GetBoolean());
                Assert.False(Iec104Codec.IsSupportedType(apdu.Asdu.TypeId));
                break;
            }
            default: throw new Xunit.Sdk.XunitException($"illegalFunction 未支持的协议 {protocol}");
        }
    }

    private static void RunByteOrder(JsonElement sample)
    {
        var block = ProtocolSamples.Hex(sample.GetProperty("block").GetString());
        var dataType = ParseDataType(sample);
        var invalidOrder = (ByteOrder)sample.GetProperty("byteOrderValue").GetInt32();
        Assert.False(RegisterValueCodec.TryDecodeRegisterFault(block, 0, dataType, invalidOrder, out _, out var fault));
        AssertFault(fault, sample);
        var exception = Assert.Throws<ProtocolFormatException>(() => RegisterValueCodec.DecodeRegister(block, 0, dataType, invalidOrder));
        Assert.Equal(ProtocolErrorCode.InvalidByteOrder, exception.Code);
    }

    private static void RunExtremeValue(JsonElement sample, string protocol)
    {
        var expect = sample.GetProperty("expect");
        switch (protocol)
        {
            case "RegisterValue":
            {
                var block = ProtocolSamples.Hex(sample.GetProperty("block").GetString());
                var dataType = ParseDataType(sample);
                var byteOrder = ParseByteOrder(sample);
                var offset = sample.TryGetProperty("registerOffset", out var offsetProperty) ? offsetProperty.GetInt32() : 0;
                Assert.True(RegisterValueCodec.TryDecodeRegisterFault(block, offset, dataType, byteOrder, out var value, out var fault));
                Assert.Null(fault);
                if (expect.TryGetProperty("nonFinite", out var nonFinite) && nonFinite.GetBoolean())
                {
                    Assert.False(double.IsFinite(value));
                    var qualityError = ProtocolErrorClassifier.ClassifyValue(value, "Modbus");
                    Assert.NotNull(qualityError);
                    Assert.Equal(expect.GetProperty("category").GetString(), qualityError.Category.ToString());
                    Assert.Equal(expect.GetProperty("code").GetString(), qualityError.Code.ToString());
                }
                else
                {
                    Assert.Equal(expect.GetProperty("value").GetDouble(), value);
                    Assert.Null(ProtocolErrorClassifier.ClassifyValue(value, "Modbus"));
                }
                break;
            }
            case "Dnp3":
            {
                Assert.True(Dnp3Codec.TryParseApplicationDetailed(
                    ProtocolSamples.Hex(sample.GetProperty("application").GetString()),
                    out var points, out _, out _, out _, out var fault));
                Assert.Null(fault);
                var point = Assert.Single(points);
                Assert.Null(point.SourceTs);
                Assert.True(expect.GetProperty("sourceTsNull").GetBoolean());
                var qualityError = ProtocolErrorClassifier.InvalidTimestamp("DNP3", "DNP3 48 位时标不可用");
                Assert.Equal(expect.GetProperty("category").GetString(), qualityError.Category.ToString());
                Assert.Equal(expect.GetProperty("code").GetString(), qualityError.Code.ToString());
                Assert.Null(Dnp3Codec.DecodeTime(ProtocolSamples.Hex("FF FF FF FF FF FF")));
                break;
            }
            case "Iec104":
            {
                var time = ProtocolSamples.Hex(sample.GetProperty("timeHex").GetString());
                Assert.Null(Iec104Codec.Cp56Ms(time, true));
                var qualityError = ProtocolErrorClassifier.InvalidTimestamp("IEC104", "IEC104 CP56Time2a 时标不可用");
                Assert.Equal(expect.GetProperty("category").GetString(), qualityError.Category.ToString());
                Assert.Equal(expect.GetProperty("code").GetString(), qualityError.Code.ToString());
                break;
            }
            case "S7":
                Assert.Equal(expect.GetProperty("decoded").GetString(),
                    S7StringCodec.Decode(ProtocolSamples.Hex(sample.GetProperty("block").GetString())));
                break;
            default: throw new Xunit.Sdk.XunitException($"extremeValue 未支持的协议 {protocol}");
        }
    }

    private static void RunResponseScenario(JsonElement sample)
    {
        var transactionId = sample.GetProperty("transactionId").GetInt32();
        var timeoutMs = sample.GetProperty("timeoutMs").GetInt64();
        var tracker = new ModbusTransactionTracker(timeoutMs);
        ModbusResponseResult? lastAccept = null;
        IReadOnlyList<ProtocolError>? lastExpire = null;
        foreach (var item in sample.GetProperty("events").EnumerateArray())
        {
            var action = item.GetProperty("action").GetString()!;
            var atMs = item.GetProperty("atMs").GetInt64();
            switch (action)
            {
                case "track":
                    tracker.TrackRequest(transactionId, atMs);
                    break;
                case "accept":
                    lastAccept = tracker.Accept(transactionId, atMs);
                    break;
                case "expire":
                    lastExpire = tracker.Expire(atMs);
                    break;
                default:
                    throw new Xunit.Sdk.XunitException($"未知事务事件 {action}");
            }
        }
        Assert.NotNull(lastAccept);
        var expect = sample.GetProperty("expect");
        Assert.Equal(expect.GetProperty("disposition").GetString(), lastAccept.Value.Disposition.ToString());
        AssertFault(lastAccept.Value.Error, sample);
        if (lastExpire is not null)
        {
            var timeout = Assert.Single(lastExpire);
            Assert.Equal(ProtocolErrorCategory.Communication, timeout.Category);
            Assert.Equal(ProtocolErrorCode.Timeout, timeout.Code);
        }
    }

    private static void RunOversized(JsonElement sample, string protocol)
    {
        switch (protocol)
        {
            case "ModbusTcp":
                Assert.False(ModbusFrameCodec.TryParseTcp(Padded(sample, "request"), out _, out var tcpError, Direction(sample)));
                AssertFault(tcpError, sample);
                break;
            case "ModbusRtu":
                Assert.False(ModbusFrameCodec.TryParseRtu(Padded(sample, "response"), out _, out var rtuError, Direction(sample)));
                AssertFault(rtuError, sample);
                break;
            case "Iec104":
            {
                var frame = Padded(sample, "frame");
                AssertProtocolException(() => Iec104Codec.Decode(frame), sample);
                // 扫描器遇到超过 255 的长度字段不能等待 257 字节卡死：丢弃这个 0x68 后继续找下一帧。
                var buffer = new byte[8];
                ProtocolSamples.Hex("68 FF 00 00").CopyTo(buffer, 0);
                var count = 4;
                Assert.Equal(FrameScan.NeedMore, Iec104Codec.Scan(buffer, ref count, out _, out var skipped));
                Assert.Equal(4, skipped);
                Assert.Equal(0, count);
                break;
            }
            case "Dnp3":
                Assert.False(Dnp3Codec.TryParseApplicationDetailed(Padded(sample, "application"), out _, out _, out _, out _, out var dnpError));
                AssertFault(dnpError, sample);
                break;
            default: throw new Xunit.Sdk.XunitException($"oversized 未支持的协议 {protocol}");
        }
    }

    private static byte[] Padded(JsonElement sample, string field)
    {
        var bytes = ProtocolSamples.Hex(sample.GetProperty(field).GetString());
        var padToLength = sample.GetProperty("padToLength").GetInt32();
        Array.Resize(ref bytes, padToLength);
        return bytes;
    }

    private static ModbusDirection Direction(JsonElement sample)
    {
        if (!sample.TryGetProperty("direction", out var property)) return ModbusDirection.Any;
        return property.GetString() switch
        {
            "Request" => ModbusDirection.Request,
            "Response" => ModbusDirection.Response,
            _ => ModbusDirection.Any,
        };
    }

    private static TagDataType ParseDataType(JsonElement sample) =>
        Enum.Parse<TagDataType>(sample.GetProperty("type").GetString()!, ignoreCase: false);

    private static ByteOrder ParseByteOrder(JsonElement sample) =>
        sample.TryGetProperty("byteOrder", out var property)
            ? Enum.Parse<ByteOrder>(property.GetString()!, ignoreCase: false)
            : (ByteOrder)sample.GetProperty("byteOrderValue").GetInt32();

    private static void AssertFault(ProtocolError? error, JsonElement sample)
    {
        Assert.NotNull(error);
        var expect = sample.GetProperty("expect");
        Assert.Equal(expect.GetProperty("category").GetString(), error.Category.ToString());
        Assert.Equal(expect.GetProperty("code").GetString(), error.Code.ToString());
        if (sample.TryGetProperty("expectErrorContains", out var contains))
            Assert.Contains(contains.GetString()!, error.Message);
    }

    private static void AssertProtocolException(Action action, JsonElement sample)
    {
        var exception = Assert.Throws<ProtocolFormatException>(action);
        var expect = sample.GetProperty("expect");
        Assert.Equal(ProtocolErrorCategory.Protocol, exception.Category);
        Assert.Equal(expect.GetProperty("category").GetString(), exception.Category.ToString());
        Assert.Equal(expect.GetProperty("code").GetString(), exception.Code.ToString());
        if (sample.TryGetProperty("expectErrorContains", out var contains))
            Assert.Contains(contains.GetString()!, exception.Message);
        Assert.Equal(exception.Category, ProtocolErrorClassifier.Classify(exception));
    }
}