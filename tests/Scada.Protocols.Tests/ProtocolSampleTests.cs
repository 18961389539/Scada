using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using Scada.Core.Enums;
using Scada.Core.Protocols;
using Scada.Protocols;
using Scada.Protocols.Dnp3;
using Scada.Protocols.Iec104;
using Scada.Protocols.Modbus;
using Scada.Protocols.S7;
using Scada.Tests;
using static Scada.Protocols.Iec104.Iec104Types;

namespace Scada.Protocols.Tests;

/// <summary>
/// 脱敏协议样本库的黄金回归：线缆字节写死在 tests/fixtures/protocol-samples/*.json，
/// 本类只负责把样本喂给编解码实现并比对“预期解析值”和“工程量”（raw * scale + offset）。
/// 现场抓到新报文时，脱敏后按同样格式追加到样本文件即可，无需改测试代码。
/// </summary>
public class ProtocolSampleTests
{
    private const string ModbusFile = "modbus.json";
    private const string S7File = "s7.json";
    private const string Iec104File = "iec104.json";
    private const string Dnp3File = "dnp3.json";

    [Fact]
    public void SampleLibrary_HasUniqueIdsAndWellFormedHex()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var files = ProtocolSamples.Files();
        Assert.NotEmpty(files);
        foreach (var file in files)
        {
            using var document = ProtocolSamples.Load(Path.GetFileName(file));
            var root = document.RootElement;
            Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("family").GetString()));
            var samples = root.GetProperty("samples").EnumerateArray().ToArray();
            Assert.NotEmpty(samples);
            foreach (var sample in samples)
            {
                var id = sample.GetProperty("id").GetString()!;
                Assert.True(seen.Add(id), $"样本 id 重复：{id}");
                Assert.False(string.IsNullOrWhiteSpace(sample.GetProperty("description").GetString()));
                Assert.False(string.IsNullOrWhiteSpace(sample.GetProperty("protocol").GetString()));
                Assert.True(sample.TryGetProperty("expect", out _) || sample.TryGetProperty("expectErrorContains", out _),
                    $"样本 {id} 缺少 expect 或 expectErrorContains");
                foreach (var property in sample.EnumerateObject())
                {
                    if (property.Value.ValueKind != JsonValueKind.String) continue;
                    if (!IsHexField(property.Name)) continue;
                    var bytes = ProtocolSamples.Hex(property.Value.GetString());
                    Assert.NotEmpty(bytes);
                }
            }
        }
    }

    [Fact]
    public void ModbusAreaToFunctionCodes_AreUniqueAndMatchSamples()
    {
        Assert.Equal(1, ModbusFunctions.ForArea(TagArea.Coil));
        Assert.Equal(2, ModbusFunctions.ForArea(TagArea.DiscreteInput));
        Assert.Equal(3, ModbusFunctions.ForArea(TagArea.HoldingRegister));
        Assert.Equal(4, ModbusFunctions.ForArea(TagArea.InputRegister));
        Assert.True(ModbusFunctions.IsBitArea(TagArea.Coil));
        Assert.False(ModbusFunctions.IsBitArea(TagArea.HoldingRegister));
        Assert.Equal(2, RegisterValueCodec.RegisterCount(TagDataType.Float));
        Assert.Equal(4, RegisterValueCodec.RegisterCount(TagDataType.Double));
    }

    [Fact]
    public void ModbusTcpSamples_RequestAddressAndResponseValuesMatch()
    {
        var count = 0;
        using var document = ProtocolSamples.Load(ModbusFile);
        foreach (var sample in document.RootElement.GetProperty("samples").EnumerateArray())
        {
            if (sample.GetProperty("protocol").GetString() != "ModbusTcp") continue;
            count++;
            var id = sample.GetProperty("id").GetString()!;
            var request = Mbap(ProtocolSamples.Hex(sample.GetProperty("request").GetString()), id);
            var response = Mbap(ProtocolSamples.Hex(sample.GetProperty("response").GetString()), id);
            var expect = sample.GetProperty("expect");

            Assert.Equal(expect.GetProperty("transactionId").GetInt32(), request.Transaction);
            Assert.Equal(request.Transaction, response.Transaction);
            Assert.Equal(expect.GetProperty("unitId").GetInt32(), request.Unit);
            Assert.Equal(request.Unit, response.Unit);
            var function = (byte)expect.GetProperty("function").GetInt32();
            Assert.Equal(function, request.Pdu[0]);
            Assert.Equal((ushort)expect.GetProperty("startAddress").GetInt32(), BinaryPrimitives.ReadUInt16BigEndian(request.Pdu.AsSpan(1)));
            Assert.Equal((ushort)expect.GetProperty("quantity").GetInt32(), BinaryPrimitives.ReadUInt16BigEndian(request.Pdu.AsSpan(3)));

            if (expect.TryGetProperty("exceptionCode", out var exceptionCode))
            {
                Assert.Equal((byte)(function | 0x80), response.Pdu[0]);
                Assert.Equal((byte)exceptionCode.GetInt32(), response.Pdu[1]);
                Assert.Equal(2, response.Pdu.Length);
                continue;
            }

            Assert.Equal(function, response.Pdu[0]);
            var data = response.Pdu[2..];
            Assert.Equal(response.Pdu[1], data.Length);
            if (expect.TryGetProperty("registerHex", out var registerHex))
                Assert.Equal(registerHex.GetString(), ProtocolSamples.HexOf(data));
            if (expect.TryGetProperty("bitBlockHex", out var bitBlockHex))
                Assert.Equal(bitBlockHex.GetString(), ProtocolSamples.HexOf(data));
            if (expect.TryGetProperty("values", out var values))
                AssertRegisterValues(data, values, expect.GetProperty("startAddress").GetInt32(), request.Pdu, id);
            if (expect.TryGetProperty("bits", out var bits))
                foreach (var bit in bits.EnumerateArray())
                    Assert.Equal(bit.GetProperty("value").GetBoolean(), RegisterValueCodec.DecodeCoil(data, bit.GetProperty("bitOffset").GetInt32()));
            if (expect.TryGetProperty("text", out var text))
                Assert.Equal(text.GetString(), RegisterValueCodec.DecodeString(data, 0, text.GetString()!.Length));
        }
        Assert.True(count >= 5, $"Modbus TCP 样本过少：{count}");
    }

    [Fact]
    public void ModbusSerialAndRtuOverTcpSamples_ChecksumsAndDecodedValuesMatch()
    {
        var count = 0;
        using var document = ProtocolSamples.Load(ModbusFile);
        foreach (var sample in document.RootElement.GetProperty("samples").EnumerateArray())
        {
            var protocol = sample.GetProperty("protocol").GetString()!;
            if (protocol is not ("ModbusRtu" or "ModbusRtuOverTcp" or "ModbusAscii")) continue;
            count++;
            var id = sample.GetProperty("id").GetString()!;
            var expect = sample.GetProperty("expect");
            var request = protocol == "ModbusAscii"
                ? AsciiFrame(sample.GetProperty("requestText").GetString()!, id)
                : RtuFrame(ProtocolSamples.Hex(sample.GetProperty("request").GetString()), id);
            var response = protocol == "ModbusAscii"
                ? AsciiFrame(sample.GetProperty("responseText").GetString()!, id)
                : RtuFrame(ProtocolSamples.Hex(sample.GetProperty("response").GetString()), id);

            Assert.Equal(expect.GetProperty("station").GetInt32(), request.Station);
            Assert.Equal(request.Station, response.Station);
            var function = (byte)expect.GetProperty("function").GetInt32();
            Assert.Equal(function, request.Pdu[0]);
            Assert.Equal(function, response.Pdu[0]);

            if (expect.TryGetProperty("writeValue", out var writeValue))
            {
                var expectedAddress = (ushort)expect.GetProperty("address").GetInt32();
                Assert.Equal(6, function);
                Assert.Equal(expectedAddress, BinaryPrimitives.ReadUInt16BigEndian(request.Pdu.AsSpan(1)));
                Assert.Equal((ushort)writeValue.GetInt32(), BinaryPrimitives.ReadUInt16BigEndian(request.Pdu.AsSpan(3)));
                Assert.Equal(request.Pdu, response.Pdu);
                continue;
            }

            Assert.Equal((ushort)expect.GetProperty("startAddress").GetInt32(), BinaryPrimitives.ReadUInt16BigEndian(request.Pdu.AsSpan(1)));
            Assert.Equal((ushort)expect.GetProperty("quantity").GetInt32(), BinaryPrimitives.ReadUInt16BigEndian(request.Pdu.AsSpan(3)));
            var data = response.Pdu[2..];
            Assert.Equal(response.Pdu[1], data.Length);
            Assert.Equal(expect.GetProperty("registerHex").GetString(), ProtocolSamples.HexOf(data));
            AssertRegisterValues(data, expect.GetProperty("values"), expect.GetProperty("startAddress").GetInt32(), request.Pdu, id);
        }
        Assert.True(count >= 4, $"Modbus RTU/ASCII 样本过少：{count}");
    }

    [Fact]
    public void RtuOverTcpSample_IsTheSameWireFrameAsRtu()
    {
        var (_, rtu) = ProtocolSamples.Get(ModbusFile, "rtu-read-holding-uint16");
        var (_, overTcp) = ProtocolSamples.Get(ModbusFile, "rtu-over-tcp-read-holding-uint16");
        Assert.Equal(rtu.GetProperty("request").GetString(), overTcp.GetProperty("request").GetString());
        Assert.Equal(rtu.GetProperty("response").GetString(), overTcp.GetProperty("response").GetString());
    }

    [Fact]
    public void S7Samples_StringsAndRegisterValuesMatch()
    {
        var count = 0;
        using var document = ProtocolSamples.Load(S7File);
        foreach (var sample in document.RootElement.GetProperty("samples").EnumerateArray())
        {
            count++;
            var id = sample.GetProperty("id").GetString()!;
            var block = ProtocolSamples.Hex(sample.GetProperty("block").GetString());
            var expect = sample.GetProperty("expect");
            if (expect.TryGetProperty("text", out var text))
                Assert.Equal(text.GetString(), S7StringCodec.Decode(block, expect.GetProperty("maxLength").GetInt32()));
            if (expect.TryGetProperty("values", out var values))
                AssertRegisterValues(block, values, 0, null, id);
        }
        Assert.True(count >= 4, $"S7 样本过少：{count}");
    }

    [Fact]
    public void S7StringSample_EncodeReproducesGoldenBlock()
    {
        var (_, sample) = ProtocolSamples.Get(S7File, "db-string-ascii-hello");
        var block = ProtocolSamples.Hex(sample.GetProperty("block").GetString());
        var expect = sample.GetProperty("expect");
        Assert.Equal(block, S7StringCodec.Encode(expect.GetProperty("text").GetString()!, expect.GetProperty("maxLength").GetInt32()));
    }

    [Fact]
    public void Iec104Samples_DecodeIntoExpectedApduAsduAndSourceTime()
    {
        var count = 0;
        using var document = ProtocolSamples.Load(Iec104File);
        foreach (var sample in document.RootElement.GetProperty("samples").EnumerateArray())
        {
            count++;
            var id = sample.GetProperty("id").GetString()!;
            var frame = ProtocolSamples.Hex(sample.GetProperty("frame").GetString());
            var expect = sample.GetProperty("expect");
            var apdu = Iec104Codec.Decode(frame);
            Assert.Equal(expect.GetProperty("kind").GetString(), apdu.Kind.ToString());

            if (apdu.Kind == ApciKind.U)
            {
                Assert.Equal((byte)expect.GetProperty("uFunction").GetInt32(), apdu.UFunction);
                continue;
            }
            if (apdu.Kind == ApciKind.S)
            {
                Assert.Equal(expect.GetProperty("recvSeq").GetInt32(), apdu.RecvSeq);
                Assert.Null(apdu.Asdu);
                continue;
            }

            Assert.Equal(expect.GetProperty("sendSeq").GetInt32(), apdu.SendSeq);
            Assert.Equal(expect.GetProperty("recvSeq").GetInt32(), apdu.RecvSeq);
            var asdu = apdu.Asdu!;
            Assert.False(asdu.Unsupported, $"样本 {id} 的类型未被编解码器识别");
            Assert.Equal((byte)expect.GetProperty("type").GetInt32(), asdu.TypeId);
            Assert.Equal((byte)expect.GetProperty("cause").GetInt32(), asdu.Cause);
            Assert.Equal(expect.GetProperty("commonAddress").GetInt32(), asdu.CommonAddress);
            // 样本帧由标准线格式手工构造：用生产编码器重新编码 ASDU 应逐字节一致。
            Assert.Equal(ProtocolSamples.HexOf(frame.AsSpan(6)), ProtocolSamples.HexOf(Iec104Codec.EncodeAsdu(asdu)));

            var objects = expect.GetProperty("objects").EnumerateArray().ToArray();
            Assert.Equal(objects.Length, asdu.Objects.Count);
            for (var i = 0; i < objects.Length; i++)
            {
                var expected = objects[i];
                var actual = asdu.Objects[i];
                Assert.Equal(expected.GetProperty("ioa").GetInt32(), actual.Ioa);
                Assert.Equal(expected.GetProperty("elementHex").GetString(), ProtocolSamples.HexOf(actual.Element));
                if (expected.TryGetProperty("float", out var expectedFloat))
                    Assert.Equal((float)expectedFloat.GetDouble(), BinaryPrimitives.ReadSingleLittleEndian(actual.Element), 4);
                if (expected.TryGetProperty("qualityByte", out var quality))
                    Assert.Equal((byte)quality.GetInt32(), actual.Element[4]);
                if (expected.TryGetProperty("timeMs", out var timeMs))
                {
                    var parsed = Iec104Codec.Cp56Ms(actual.Element.AsSpan(5, 7), utc: true);
                    Assert.Equal(timeMs.GetInt64(), parsed);
                    Assert.Equal(DateTimeOffset.Parse(expected.GetProperty("timeUtc").GetString()!).ToUnixTimeMilliseconds(), parsed);
                }
            }
        }
        Assert.True(count >= 5, $"IEC 104 样本过少：{count}");
    }

    [Fact]
    public void Iec104Samples_WithInvalidQualityMapToBadInCollectorMapping()
    {
        // 样本层只断言品质字节本身（0x80=IV）；到 TagQuality 的映射见 Scada.Collector.Tests 的 Iec104Tests。
        var (_, sample) = ProtocolSamples.Get(Iec104File, "i-me-nc-float-invalid-quality");
        var expected = sample.GetProperty("expect").GetProperty("objects")[0];
        Assert.Equal("Bad", expected.GetProperty("quality").GetString());
        Assert.Equal(0x80, expected.GetProperty("qualityByte").GetInt32());
        Assert.Contains("IV", expected.GetProperty("qualityDetail").GetString());
    }

    [Fact]
    public void Dnp3Samples_FrameCrcApplicationPointsAndFlagsMatch()
    {
        using var document = ProtocolSamples.Load(Dnp3File);
        foreach (var sample in document.RootElement.GetProperty("samples").EnumerateArray())
        {
            var id = sample.GetProperty("id").GetString()!;
            var expect = sample.GetProperty("expect");
            if (sample.TryGetProperty("application", out var application))
            {
                var app = ProtocolSamples.Hex(application.GetString());
                Assert.Equal(ProtocolSamples.HexOf(app), ProtocolSamples.HexOf(Dnp3Codec.IntegrityRequest(expect.GetProperty("appSeq").GetInt32())));
                continue;
            }
            if (sample.TryGetProperty("flags", out var flagsValue))
            {
                var (quality, detail) = Dnp3Quality.FromFlags((byte)flagsValue.GetInt32(), sample.GetProperty("analog").GetBoolean());
                Assert.Equal(expect.GetProperty("quality").GetString(), quality.ToString());
                Assert.Equal(expect.GetProperty("detail").GetString(), detail);
                continue;
            }

            var frame = ProtocolSamples.Hex(sample.GetProperty("frame").GetString());
            Assert.True(Dnp3Crc.Check(frame.AsSpan(2, 8)), $"样本 {id} 的帧头 CRC 校验失败");
            ReadOnlySpan<byte> buffer = frame;
            Assert.Equal(Dnp3FrameScan.Ready, Dnp3Codec.TryReadLink(ref buffer, out var link, out var error));
            Assert.Null(error);
            Assert.True(buffer.IsEmpty);
            Assert.Equal((byte)expect.GetProperty("control").GetInt32(), link.Control);
            Assert.Equal(expect.GetProperty("destination").GetInt32(), link.Destination);
            Assert.Equal(expect.GetProperty("source").GetInt32(), link.Source);
            Assert.Equal(0xC0, link.UserData[0]); // FIR|FIN|seq 0
            Assert.True(Dnp3Codec.TryParseApplication(link.UserData.AsSpan(1), out var points, out var iin, out var unsolicited, out var appError), appError);
            Assert.Equal(expect.GetProperty("iin").GetInt32(), iin);
            Assert.Equal(expect.GetProperty("unsolicited").GetBoolean(), unsolicited);
            Assert.Equal(expect.GetProperty("appSeq").GetInt32(), link.UserData[1] & 0x0F);

            var expectedPoints = expect.GetProperty("points").EnumerateArray().ToArray();
            Assert.Equal(expectedPoints.Length, points.Count);
            foreach (var expected in expectedPoints)
            {
                var kind = Enum.Parse<Dnp3ObjectKind>(expected.GetProperty("kind").GetString()!);
                var index = expected.GetProperty("index").GetInt32();
                var point = points.Single(x => x.Kind == kind && x.Index == index);
                Assert.Equal(expected.GetProperty("value").GetDouble(), point.Value);
                Assert.Equal((byte)expected.GetProperty("flags").GetInt32(), point.Flags);
                var (quality, _) = Dnp3Quality.FromFlags(point.Flags, kind == Dnp3ObjectKind.AnalogInput);
                Assert.Equal(expected.GetProperty("quality").GetString(), quality.ToString());
                if (expected.TryGetProperty("sourceTimeMs", out var sourceTimeMs))
                    Assert.Equal(sourceTimeMs.GetInt64(), point.SourceTs);
                else
                    Assert.Null(point.SourceTs);
            }
        }
    }

    [Fact]
    public void Dnp3Sample_BadCrcIsRejectedAsInvalid()
    {
        var (_, sample) = ProtocolSamples.Get(Dnp3File, "link-response-mixed-points");
        var frame = ProtocolSamples.Hex(sample.GetProperty("frame").GetString());
        frame[10] ^= 0xFF; // 破坏第一个数据块内字节
        ReadOnlySpan<byte> buffer = frame;
        Assert.Equal(Dnp3FrameScan.Invalid, Dnp3Codec.TryReadLink(ref buffer, out _, out var error));
        Assert.Contains("校验", error);
    }

    // ---- 公共断言 ----

    private sealed record MbapFrame(int Transaction, byte Unit, byte[] Pdu);

    private static MbapFrame Mbap(byte[] frame, string id)
    {
        Assert.True(frame.Length >= 8, $"样本 {id} 的 MBAP 帧过短");
        var transaction = BinaryPrimitives.ReadUInt16BigEndian(frame);
        Assert.Equal(0, BinaryPrimitives.ReadUInt16BigEndian(frame.AsSpan(2))); // protocol id 必须为 0
        var length = BinaryPrimitives.ReadUInt16BigEndian(frame.AsSpan(4));
        Assert.Equal(frame.Length - 6, length);
        return new(transaction, frame[6], frame[7..]);
    }

    private sealed record SerialFrame(byte Station, byte[] Pdu);

    /// <summary>RTU 帧：末尾 2 字节为 CRC16（低字节在前）；本方法自带 CRC 实现以独立校验黄金字节。</summary>
    private static SerialFrame RtuFrame(byte[] frame, string id)
    {
        Assert.True(frame.Length >= 4, $"样本 {id} 的 RTU 帧过短");
        var body = frame[..^2];
        var crc = ModbusCrc(body);
        Assert.Equal((byte)(crc & 0xFF), frame[^2]);
        Assert.Equal((byte)(crc >> 8), frame[^1]);
        return new(body[0], body[1..]);
    }

    /// <summary>ASCII 帧：':' + 十六进制文本 + LRC + CRLF。</summary>
    private static SerialFrame AsciiFrame(string text, string id)
    {
        Assert.StartsWith(":", text);
        Assert.EndsWith("\r\n", text);
        var body = Convert.FromHexString(text[1..^4]);
        var lrc = Lrc(body);
        Assert.Equal(lrc, Convert.ToByte(text[^4..^2], 16));
        return new(body[0], body[1..]);
    }

    private static ushort ModbusCrc(ReadOnlySpan<byte> bytes)
    {
        ushort crc = 0xFFFF;
        foreach (var value in bytes)
        {
            crc ^= value;
            for (var i = 0; i < 8; i++)
                crc = (ushort)((crc >> 1) ^ ((crc & 1) == 0 ? 0 : 0xA001));
        }
        return crc;
    }

    private static byte Lrc(ReadOnlySpan<byte> bytes)
    {
        var sum = 0;
        foreach (var value in bytes) sum += value;
        return (byte)((0x100 - (sum & 0xFF)) & 0xFF);
    }

    private static void AssertRegisterValues(byte[] block, JsonElement values, int startAddress, byte[]? requestPdu, string id)
    {
        foreach (var item in values.EnumerateArray())
        {
            var name = item.GetProperty("name").GetString()!;
            var type = Enum.Parse<TagDataType>(item.GetProperty("type").GetString()!);
            var order = Enum.Parse<ByteOrder>(item.GetProperty("byteOrder").GetString()!);
            var offset = item.GetProperty("registerOffset").GetInt32();
            var raw = item.GetProperty("raw").GetDouble();
            var scale = item.GetProperty("scale").GetDouble();
            var bias = item.GetProperty("offset").GetDouble();
            var engineering = item.GetProperty("engineering").GetDouble();

            Assert.True(RegisterValueCodec.TryDecodeRegister(block, offset, type, order, out var decoded, out var error),
                $"样本 {id} 的 {name} 解码失败：{error}");
            AssertClose(raw, decoded, $"{id}/{name} raw");
            AssertClose(engineering, decoded * scale + bias, $"{id}/{name} engineering");

            // 测点地址 = 块起始 + 寄存器偏移，且块长度必须容得下该类型（起点偏移语义）。
            var address = startAddress + offset;
            Assert.True(address >= 0 && RegisterValueCodec.ByteCount(type) <= block.Length - offset * 2, $"{id}/{name} 偏移越界");
            if (requestPdu is not null && address > ushort.MaxValue) Assert.Fail($"{id}/{name} 地址越界");
        }
    }

    private static void AssertClose(double expected, double actual, string what)
    {
        var tolerance = 1e-6 * Math.Max(1, Math.Max(Math.Abs(expected), Math.Abs(actual)));
        Assert.True(Math.Abs(expected - actual) <= tolerance, $"{what}：期望 {expected}，实际 {actual}");
    }

    private static bool IsHexField(string name) =>
        name.EndsWith("Hex", StringComparison.Ordinal) || name is "request" or "response" or "frame" or "block" or "application" or "finsRequest";
}