using System.Globalization;
using System.IO.BACnet;
using System.Text;
using System.Text.Json;
using Scada.Collector.Bacnet;
using Scada.Collector.Iec61850;
using Scada.Collector.Keyence;
using Scada.Collector.Mitsubishi;
using Scada.Collector.Mqtt;
using Scada.Collector.Omron;
using Scada.Collector.OpcDa;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Protocols;
using Scada.Tests;

namespace Scada.Collector.Tests;

/// <summary>
/// 采集侧消费 <c>tests/fixtures/protocol-samples</c> 的脱敏报文样本：断言驱动实际使用的编解码结果、
/// 错误路径与工程量换算公式（raw * scale + offset）和样本中的预期值一致。
/// 协议层（Modbus/S7/IEC 104/DNP3）样本回归见 <c>Scada.Protocols.Tests.ProtocolSampleTests</c>。
/// </summary>
public class ProtocolSampleTests
{
    // ---- 三菱 MC ----

    [Fact]
    public void McSamples_RequestResponseAndEndCodeMatchGoldenFrames()
    {
        using var document = ProtocolSamples.Load("mitsubishi-mc.json");
        var count = 0;
        foreach (var sample in document.RootElement.GetProperty("samples").EnumerateArray())
        {
            count++;
            var id = sample.GetProperty("id").GetString()!;
            var options = JsonSerializer.Deserialize<McDeviceOptions>(sample.GetProperty("options").GetRawText(), ProtocolCatalog.OptionsJson)!;
            var expect = sample.GetProperty("expect");
            var subName = expect.TryGetProperty("sub", out var subElement) ? subElement.GetString() : "Word";
            var sub = subName == "Bit" ? McFrame.SubBit : McFrame.SubWord;
            var points = sample.GetProperty("count").GetInt32();

            Assert.True(McAddress.TryParse(sample.GetProperty("device").GetString()!, out var address, out var addressError), $"{id}: {addressError}");
            var request = McFrame.Request(options, McFrame.CmdBatchRead, sub, address.Device, address.Number, points);
            if (options.Format == McFormat.Binary)
            {
                if (sample.TryGetProperty("request", out var requestElement))
                    Assert.True(ProtocolSamples.HexOf(ProtocolSamples.Hex(requestElement.GetString())) == ProtocolSamples.HexOf(request), $"{id}: 请求帧不一致");
            }
            else if (sample.TryGetProperty("requestAscii", out var requestAscii))
                Assert.True(requestAscii.GetString() == Encoding.ASCII.GetString(request), $"{id}: ASCII 请求不一致");

            var response = options.Format == McFormat.Binary
                ? ProtocolSamples.Hex(sample.GetProperty("response").GetString())
                : Encoding.ASCII.GetBytes(sample.GetProperty("responseAscii").GetString()!);

            if (expect.TryGetProperty("endCode", out var endCode))
            {
                var ex = Assert.Throws<McEndCodeException>(() => McFrame.ResponseData(options, response));
                Assert.True(ex.Code == endCode.GetInt32(), $"{id}: 结束代码应为 {endCode.GetInt32()}，实际 {ex.Code}");
                Assert.Contains(expect.GetProperty("errorContains").GetString()!, ex.Message);
                continue;
            }

            var data = McFrame.ResponseData(options, response);
            if (expect.TryGetProperty("words", out var wordsExpect))
            {
                var words = McFrame.Words(options.Format, data, wordsExpect.GetArrayLength());
                Assert.True(wordsExpect.EnumerateArray().Select(x => (int)x.GetUInt16()).SequenceEqual(words.Select(x => (int)x)), $"{id}: 字数据不一致");
                if (expect.TryGetProperty("values", out var valuesExpect))
                    foreach (var value in valuesExpect.EnumerateArray())
                    {
                        var word = words[value.GetProperty("wordIndex").GetInt32()];
                        Assert.Equal(value.GetProperty("engineering").GetDouble(), word * value.GetProperty("scale").GetDouble(), 6);
                    }
            }
            if (expect.TryGetProperty("bits", out var bitsExpect))
            {
                var bits = McFrame.Bits(options.Format, data, bitsExpect.GetArrayLength());
                Assert.True(bitsExpect.EnumerateArray().Select(x => x.GetBoolean()).SequenceEqual(bits), $"{id}: 位数据不一致");
            }
        }
        Assert.Equal(5, count);
    }

    // ---- 欧姆龙 FINS ----

    [Fact]
    public void FinsSamples_RequestResponseAndTcpFramingMatchGoldenFrames()
    {
        using var document = ProtocolSamples.Load("omron-fins.json");
        var count = 0;
        foreach (var sample in document.RootElement.GetProperty("samples").EnumerateArray())
        {
            count++;
            var id = sample.GetProperty("id").GetString()!;
            var operation = sample.GetProperty("operation").GetString()!;
            var expect = sample.GetProperty("expect");

            if (operation == "handshake")
            {
                var frame = FinsFrame.TcpHandshake((byte)sample.GetProperty("clientNode").GetInt32());
                Assert.True(ProtocolSamples.HexOf(ProtocolSamples.Hex(sample.GetProperty("request").GetString())) == ProtocolSamples.HexOf(frame), $"{id}: 握手帧不一致");
                var (command, error, _) = FinsFrame.TcpUnwrap(frame);
                Assert.Equal((uint)expect.GetProperty("tcpCommand").GetInt32(), command);
                Assert.Equal((uint)expect.GetProperty("tcpError").GetInt32(), error);
                continue;
            }
            if (operation == "wrap")
            {
                var finsRequest = ProtocolSamples.Hex(sample.GetProperty("finsRequest").GetString());
                var wrapped = FinsFrame.TcpWrap(finsRequest);
                Assert.True(ProtocolSamples.HexOf(ProtocolSamples.Hex(sample.GetProperty("request").GetString())) == ProtocolSamples.HexOf(wrapped), $"{id}: 封装帧不一致");
                Assert.Equal(wrapped.Length, FinsFrame.TcpLength(wrapped));
                var (command, error, payload) = FinsFrame.TcpUnwrap(wrapped);
                Assert.Equal((uint)expect.GetProperty("tcpCommand").GetInt32(), command);
                Assert.Equal((uint)expect.GetProperty("tcpError").GetInt32(), error);
                Assert.True(ProtocolSamples.HexOf(finsRequest) == ProtocolSamples.HexOf(payload), $"{id}: 负载不一致");
                continue;
            }

            var routeElement = sample.GetProperty("route");
            var route = new FinsFrame.Route(
                routeElement.GetProperty("destNetwork").GetByte(),
                routeElement.GetProperty("destNode").GetByte(),
                routeElement.GetProperty("destUnit").GetByte(),
                routeElement.GetProperty("sourceNetwork").GetByte(),
                routeElement.GetProperty("sourceNode").GetByte(),
                routeElement.TryGetProperty("sourceUnit", out var sourceUnit) ? sourceUnit.GetByte() : (byte)0);
            var sid = sample.GetProperty("sid").GetByte();
            Assert.True(FinsAddress.TryParse(sample.GetProperty("address").GetString()!, out var address, out var addressError), $"{id}: {addressError}");
            var areaCode = address.Bit is null ? address.Area.WordCode : address.Area.BitCode!.Value;
            var request = FinsFrame.Command(route, sid, FinsFrame.MemoryAreaRead, areaCode, address.Word, address.Bit ?? 0, sample.GetProperty("count").GetInt32());
            if (sample.TryGetProperty("request", out var requestElement))
                Assert.True(ProtocolSamples.HexOf(ProtocolSamples.Hex(requestElement.GetString())) == ProtocolSamples.HexOf(request), $"{id}: 请求帧不一致");

            var response = ProtocolSamples.Hex(sample.GetProperty("response").GetString());
            if (expect.TryGetProperty("endCode", out var endCode))
            {
                var ex = Assert.Throws<FinsEndCodeException>(() => FinsFrame.Response(route, sid, FinsFrame.MemoryAreaRead, response).ToArray());
                Assert.True(ex.Code == endCode.GetInt32(), $"{id}: 结束代码应为 {endCode.GetInt32()}，实际 {ex.Code}");
                Assert.Contains(expect.GetProperty("errorContains").GetString()!, ex.Message);
                continue;
            }

            var data = FinsFrame.Response(route, sid, FinsFrame.MemoryAreaRead, response);
            var countWords = expect.GetProperty("words").GetArrayLength();
            Assert.Equal(countWords * 2, data.Length);
            var words = new int[countWords];
            for (var i = 0; i < countWords; i++) words[i] = (data[i * 2] << 8) | data[i * 2 + 1];
            Assert.True(expect.GetProperty("words").EnumerateArray().Select(x => x.GetInt32()).SequenceEqual(words), $"{id}: 字数据不一致");
            foreach (var value in expect.GetProperty("values").EnumerateArray())
            {
                var word = words[value.GetProperty("wordIndex").GetInt32()];
                Assert.Equal(value.GetProperty("engineering").GetDouble(), word * value.GetProperty("scale").GetDouble(), 6);
            }
        }
        Assert.Equal(4, count);
    }

    // ---- 基恩士 KV 上位链路 ----

    [Fact]
    public void KeyenceSamples_CommandsRepliesAndDeviceErrorsMatchGoldenSamples()
    {
        using var document = ProtocolSamples.Load("keyence.json");
        var count = 0;
        foreach (var sample in document.RootElement.GetProperty("samples").EnumerateArray())
        {
            count++;
            var id = sample.GetProperty("id").GetString()!;
            var type = Enum.Parse<TagDataType>(sample.GetProperty("dataType").GetString()!, true);
            Assert.True(KeyenceAddress.TryParse(sample.GetProperty("address").GetString(), type, out var address, out var addressError), $"{id}: {addressError}");
            var expect = sample.TryGetProperty("expect", out var expectElement) ? expectElement : default;

            if (sample.TryGetProperty("writeValue", out var writeElement))
            {
                Assert.True(sample.GetProperty("command").GetString() == KeyenceHostLink.WriteCommand(address, [writeElement.GetDouble()]), $"{id}: 写命令不一致");
                KeyenceHostLink.EnsureOk(sample.GetProperty("reply").GetString()!);
                continue;
            }

            var countValues = sample.GetProperty("count").GetInt32();
            Assert.True(sample.GetProperty("command").GetString() == KeyenceHostLink.ReadCommand(address, countValues), $"{id}: 读命令不一致");
            var reply = sample.GetProperty("reply").GetString()!;
            if (sample.TryGetProperty("expectErrorContains", out var errorContains))
            {
                var ex = Assert.Throws<KeyenceReplyException>(() => KeyenceHostLink.ParseValues(reply, countValues, address.Format));
                Assert.Contains(errorContains.GetString()!, ex.Message);
                continue;
            }

            var values = KeyenceHostLink.ParseValues(reply, countValues, address.Format);
            var expectedValues = expect.GetProperty("values").EnumerateArray().Select(x => x.GetDouble()).ToArray();
            Assert.Equal(expectedValues.Length, values.Length);
            for (var i = 0; i < values.Length; i++) Assert.Equal(expectedValues[i], values[i], 6);
            if (expect.TryGetProperty("engineering", out var engineering))
            {
                var scale = expect.GetProperty("scale").GetDouble();
                for (var i = 0; i < values.Length; i++)
                    Assert.Equal(engineering[i].GetDouble(), values[i] * scale, 6);
            }
        }
        Assert.Equal(6, count);
    }

    // ---- 汇川 / 信捷 / 台达软元件映射 ----

    [Fact]
    public void SoftElementSamples_MapToModbusAreasAndRejectOutOfRange()
    {
        using var document = ProtocolSamples.Load("soft-elements.json");
        var count = 0;
        foreach (var sample in document.RootElement.GetProperty("samples").EnumerateArray())
        {
            count++;
            var id = sample.GetProperty("id").GetString()!;
            var vendor = sample.GetProperty("vendor").GetString()!;
            var series = sample.GetProperty("series").GetString()!;
            var nodeId = sample.GetProperty("nodeId").GetString()!;
            var type = Enum.Parse<TagDataType>(sample.GetProperty("dataType").GetString()!, true);
            var writable = sample.GetProperty("writable").GetBoolean();
            var expect = sample.GetProperty("expect");
            var ok = expect.GetProperty("ok").GetBoolean();

            bool mapped;
            int area, address, length;
            int? bit;
            string? error;
            switch (vendor)
            {
                case "Inovance":
                {
                    mapped = InovanceAddress.TryMap(Enum.Parse<InovanceSeries>(series, true), nodeId, type, writable, out var point, out error);
                    (area, address, length, bit) = ((int)point.Area, point.Address, point.Length, point.Bit);
                    break;
                }
                case "Xinje":
                {
                    mapped = XinjeAddress.TryMap(Enum.Parse<XinjeSeries>(series, true), nodeId, type, writable, out var point, out error);
                    (area, address, length, bit) = ((int)point.Area, point.Address, point.Length, point.Bit);
                    break;
                }
                case "Delta":
                {
                    mapped = DeltaAddress.TryMap(Enum.Parse<DeltaSeries>(series, true), nodeId, type, writable, out var point, out error);
                    (area, address, length, bit) = ((int)point.Area, point.Address, point.Length, point.Bit);
                    break;
                }
                default:
                    Assert.Fail($"{id}: 未知厂商 {vendor}");
                    return;
            }

            Assert.True(mapped == ok, $"{id}: 映射结果应为 {ok}，错误={error}");
            if (!ok)
            {
                Assert.Contains(expect.GetProperty("errorContains").GetString()!, error);
                continue;
            }
            Assert.True(expect.GetProperty("area").GetString() == ((TagArea)area).ToString(), $"{id}: 区域应为 {expect.GetProperty("area").GetString()}，实际 {(TagArea)area}");
            Assert.True(expect.GetProperty("address").GetInt32() == address, $"{id}: 地址应为 {expect.GetProperty("address").GetInt32()}，实际 {address}");
            Assert.True(expect.GetProperty("length").GetInt32() == length, $"{id}: 长度应为 {expect.GetProperty("length").GetInt32()}，实际 {length}");
            var expectedBit = expect.GetProperty("bit");
            Assert.True((expectedBit.ValueKind == JsonValueKind.Null ? (int?)null : expectedBit.GetInt32()) == bit, $"{id}: 位号不一致");
        }
        Assert.Equal(41, count);
    }

    // ---- MQTT / Sparkplug B ----

    [Fact]
    public void MqttAndSparkplugSamples_DecodeValuesTimestampsAndWritePayloads()
    {
        using var document = ProtocolSamples.Load("mqtt-sparkplug.json");
        var done = new HashSet<string>();
        foreach (var sample in document.RootElement.GetProperty("samples").EnumerateArray())
        {
            var id = sample.GetProperty("id").GetString()!;
            done.Add(id);
            var protocol = sample.GetProperty("protocol").GetString()!;
            if (protocol == "SparkplugB")
            {
                var payload = SparkplugPayload.Decode(ProtocolSamples.Hex(sample.GetProperty("payloadHex").GetString()));
                var sparkExpect = sample.GetProperty("expect");
                Assert.True(payload.Timestamp == (ulong)sparkExpect.GetProperty("timestamp").GetInt64(), $"{id}: timestamp 不一致");
                Assert.True(payload.Seq == (ulong)sparkExpect.GetProperty("seq").GetInt64(), $"{id}: seq 不一致");
                var metrics = sparkExpect.GetProperty("metrics").EnumerateArray().ToArray();
                Assert.Equal(metrics.Length, payload.Metrics.Count);
                for (var i = 0; i < metrics.Length; i++)
                {
                    var m = payload.Metrics[i];
                    var e = metrics[i];
                    Assert.True(e.GetProperty("name").GetString() == m.Name, $"{id}: 测点名不一致");
                    Assert.True(e.GetProperty("alias").GetInt64() == (long)m.Alias!.Value, $"{id}: alias 不一致");
                    Assert.True(Enum.Parse<SparkplugDataType>(e.GetProperty("dataType").GetString()!, true) == m.DataType, $"{id}: 数据类型不一致");
                    Assert.Equal(e.GetProperty("value").GetDouble(), m.Value!.Value, 6);
                    if (e.TryGetProperty("timestamp", out var tsExpect))
                        Assert.True(m.Timestamp == (ulong)tsExpect.GetInt64(), $"{id}: 指标时间戳不一致");
                }
                continue;
            }

            if (sample.TryGetProperty("writeValue", out var writeValue))
            {
                var type = Enum.Parse<TagDataType>(sample.GetProperty("writeType").GetString()!, true);
                string? writePath = sample.GetProperty("writePath").GetString();
                var bytes = MqttPayload.Encode(writeValue.GetDouble(), type, writePath);
                Assert.True(sample.GetProperty("expect").GetProperty("encodedText").GetString() == Encoding.UTF8.GetString(bytes), $"{id}: 写入载荷编码不一致");
                continue;
            }

            Assert.True(MqttAddress.TryParse(sample.GetProperty("address").GetString()!, out var address, out var addressError), $"{id}: {addressError}");
            var payloadBytes = Encoding.UTF8.GetBytes(sample.GetProperty("payload").GetString()!);
            if (sample.TryGetProperty("expectErrorContains", out var errorContains))
            {
                Assert.False(MqttPayload.TryValue(payloadBytes, address.Path, out _, out var error), id);
                Assert.Contains(errorContains.GetString()!, error);
                continue;
            }
            Assert.True(MqttPayload.TryValue(payloadBytes, address.Path, out var value, out var valueError), $"{id}: {valueError}");
            var mqttExpect = sample.GetProperty("expect");
            Assert.Equal(mqttExpect.GetProperty("value").GetDouble(), value, 6);
            var actualTs = MqttPayload.Timestamp(payloadBytes, address.TimestampPath);
            long? expectedTs = mqttExpect.TryGetProperty("timestampMs", out var tsValue) && tsValue.ValueKind == JsonValueKind.Number ? tsValue.GetInt64() : null;
            Assert.True(expectedTs == actualTs, $"{id}: 源时间戳不一致");
        }
        Assert.Equal(7, done.Count);
    }

    // ---- BACnet/IP ----

    [Fact]
    public void BacnetSamples_AddressParseAndStatusFlagsQualityMapping()
    {
        using var document = ProtocolSamples.Load("bacnet.json");
        var count = 0;
        foreach (var sample in document.RootElement.GetProperty("samples").EnumerateArray())
        {
            count++;
            var id = sample.GetProperty("id").GetString()!;
            if (sample.TryGetProperty("expectErrorContains", out var errorContains))
            {
                Assert.False(BacnetPointAddress.TryParse(sample.GetProperty("address").GetString()!, out _, out var error), id);
                Assert.Contains(errorContains.GetString()!, error);
                continue;
            }
            if (sample.TryGetProperty("address", out var addressElement))
            {
                Assert.True(BacnetPointAddress.TryParse(addressElement.GetString()!, out var parsed, out var addressError), $"{id}: {addressError}");
                var expect = sample.GetProperty("expect");
                Assert.True(expect.GetProperty("kind").GetString() == parsed.Kind.ToString(), $"{id}: 对象类型不一致");
                Assert.True(expect.GetProperty("instance").GetUInt32() == parsed.Instance, $"{id}: 实例号不一致");
                var priority = expect.GetProperty("priority");
                Assert.True((priority.ValueKind == JsonValueKind.Null ? (int?)null : priority.GetInt32()) == parsed.Priority, $"{id}: 写优先级不一致");
                Assert.True(expect.GetProperty("isBinary").GetBoolean() == parsed.IsBinary, $"{id}: IsBinary 不一致");
                Assert.True(expect.GetProperty("isCommandable").GetBoolean() == parsed.IsCommandable, $"{id}: IsCommandable 不一致");
                continue;
            }

            var expectFlags = sample.GetProperty("expect");
            var present = (float)sample.GetProperty("presentValue").GetDouble();
            var pv = new List<BacnetValue> { new(BacnetApplicationTags.BACNET_APPLICATION_TAG_REAL, present) };
            var flags = new List<BacnetValue> { new(BacnetApplicationTags.BACNET_APPLICATION_TAG_BIT_STRING, BacnetBitString.Parse(sample.GetProperty("flags").GetString()!)) };
            var (value, quality, errorText) = BacnetDriver.Map(pv, flags);
            Assert.Equal(expectFlags.GetProperty("value").GetDouble(), value, 6);
            Assert.True(expectFlags.GetProperty("quality").GetString() == quality.ToString(), $"{id}: 品质应为 {expectFlags.GetProperty("quality").GetString()}，实际 {quality}");
            if (expectFlags.TryGetProperty("errorContains", out var mappedError))
                Assert.Contains(mappedError.GetString()!, errorText);
            else
                Assert.Null(errorText);
        }
        Assert.Equal(9, count);
    }

    // ---- OPC DA ----

    [Fact]
    public void OpcDaSamples_QualityTimestampAndErrorsMatchExpectedMapping()
    {
        using var document = ProtocolSamples.Load("opc.json");
        var count = 0;
        var tag = new Tag { Id = 1, DataType = TagDataType.Float };
        foreach (var sample in document.RootElement.GetProperty("samples").EnumerateArray())
        {
            count++;
            var id = sample.GetProperty("id").GetString()!;
            var expect = sample.GetProperty("expect");
            var quality = (short)sample.GetProperty("quality").GetInt32();

            if (!sample.TryGetProperty("value", out _) && !expect.TryGetProperty("sourceTimeMs", out _))
            {
                var (mappedQuality, detail) = OpcDaDriver.MapQuality(quality);
                Assert.True(expect.GetProperty("quality").GetString() == mappedQuality.ToString(), $"{id}: 品质不一致");
                var expectedDetail = expect.GetProperty("detail");
                Assert.True(expectedDetail.ValueKind == JsonValueKind.Null ? detail is null : expectedDetail.GetString() == detail, $"{id}: 品质明细不一致");
                continue;
            }

            object? raw = sample.GetProperty("value").ValueKind == JsonValueKind.Null ? null : sample.GetProperty("value").GetDouble();
            var timestamp = sample.TryGetProperty("timestampUtc", out var utc)
                ? DateTime.Parse(utc.GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal)
                : sample.TryGetProperty("timestampLocal", out var local)
                    ? DateTime.Parse(local.GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.None)
                    : DateTime.UnixEpoch;
            var sampleValue = new OpcDaSample(raw, quality, timestamp, sample.TryGetProperty("error", out var err) ? err.GetInt32() : 0);
            var mapped = OpcDaDriver.Map(tag, sampleValue, timestampsUtc: false);
            if (expect.TryGetProperty("errorContains", out var errorContains))
            {
                Assert.Equal(TagQuality.Bad, mapped.Quality);
                Assert.Contains(errorContains.GetString()!, mapped.Error);
                continue;
            }
            Assert.True(expect.GetProperty("quality").GetString() == mapped.Quality.ToString(), $"{id}: 品质不一致");
            if (expect.TryGetProperty("raw", out var rawExpect))
            {
                Assert.Equal(rawExpect.GetDouble(), mapped.Value, 6);
                if (sample.TryGetProperty("scale", out var scale))
                    Assert.Equal(expect.GetProperty("engineering").GetDouble(), mapped.Value * scale.GetDouble(), 6);
            }
            var expectedTs = expect.GetProperty("sourceTimeMs");
            Assert.True((expectedTs.ValueKind == JsonValueKind.Null ? (long?)null : expectedTs.GetInt64()) == mapped.SourceTs, $"{id}: 源时间不一致");
        }
        Assert.Equal(9, count);
    }

    // ---- IEC 61850 ----

    [Fact]
    public void Iec61850Samples_ReferenceParseAndQualityMapping()
    {
        using var document = ProtocolSamples.Load("iec61850.json");
        var count = 0;
        foreach (var sample in document.RootElement.GetProperty("samples").EnumerateArray())
        {
            count++;
            var id = sample.GetProperty("id").GetString()!;
            var expect = sample.TryGetProperty("expect", out var expectElement) ? expectElement : default;
            if (sample.TryGetProperty("reference", out var referenceElement))
            {
                if (sample.TryGetProperty("expectErrorContains", out var errorContains))
                {
                    Assert.False(Iec61850Reference.TryParse(referenceElement.GetString()!, out _, out var error), id);
                    Assert.Contains(errorContains.GetString()!, error);
                    continue;
                }
                Assert.True(Iec61850Reference.TryParse(referenceElement.GetString()!, out var reference, out var parseError), $"{id}: {parseError}");
                Assert.True(expect.GetProperty("logicalDevice").GetString() == reference.LogicalDevice, $"{id}: LD 不一致");
                Assert.True(expect.GetProperty("logicalNode").GetString() == reference.LogicalNode, $"{id}: LN 不一致");
                Assert.True(expect.GetProperty("fc").GetString() == reference.Fc, $"{id}: FC 不一致");
                Assert.True(expect.GetProperty("path").GetString() == reference.Path, $"{id}: 路径不一致");
                Assert.True(expect.GetProperty("mmsItem").GetString() == reference.MmsItem, $"{id}: MMS 变量名不一致");
                continue;
            }

            var q = sample.GetProperty("quality");
            ushort? quality = q.ValueKind == JsonValueKind.Null ? null : (ushort)q.GetInt32();
            var (mapped, detail) = Iec61850Driver.MapQuality(quality);
            Assert.True(expect.GetProperty("quality").GetString() == mapped.ToString(), $"{id}: 品质不一致");
            var expectedDetail = expect.GetProperty("detail");
            Assert.True(expectedDetail.ValueKind == JsonValueKind.Null ? detail is null : expectedDetail.GetString() == detail, $"{id}: 品质明细不一致");
        }
        Assert.Equal(11, count);
    }
}