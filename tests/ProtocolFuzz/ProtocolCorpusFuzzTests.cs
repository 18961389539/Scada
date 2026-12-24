using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Scada.Collector.EtherNetIp;
using Scada.Collector.Keyence;
using Scada.Collector.Mitsubishi;
using Scada.Collector.Mqtt;
using Scada.Collector.Omron;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Protocols;
using Scada.Protocols;
using Scada.Protocols.Dnp3;
using Scada.Protocols.Iec104;
using Scada.Protocols.Modbus;
using Scada.Protocols.S7;
using Scada.Tests;
using ProtocolLimits = Scada.Core.Protocols.ProtocolLimits;

namespace Scada.ProtocolFuzz.Tests;

/// <summary>
/// P1-03 验收：长度/地址/字符串上限、CRC/字节序/站号稳定错误分类，
/// 以及对一百万条随机异常报文（含语料变异）不出现未预期异常。
/// 测试时间、随机种子、语料与目标计数写入 JSON 报告。
/// </summary>
public sealed class ProtocolCorpusFuzzTests
{
    public const int DefaultIterations = 1_000_000;
    public const ulong DefaultSeed = 0x5CA1AB1E20261224UL;

    [Fact]
    public void LimitsAndErrorClassification_AreExplicitAndBounded()
    {
        Assert.False(ModbusFrameCodec.TryParseRtu(ProtocolSamples.Hex("01 03 02 30 39 6C 57"), out _, out var crc));
        Assert.Equal(ProtocolErrorCode.CrcMismatch, crc!.Code);
        Assert.Equal(ProtocolErrorCategory.Protocol, crc.Category);
        Assert.False(ModbusFrameCodec.TryParseAscii(":010302303990\r\n", out _, out var lrc));
        Assert.Equal(ProtocolErrorCode.LrcMismatch, lrc!.Code);
        Assert.False(ModbusFrameCodec.TryParseRtu(ProtocolSamples.Hex("01 03 02 30 39 6C 56"), out _, out var station,
            ModbusDirection.Response, expectedStation: 2));
        Assert.Equal(ProtocolErrorCode.StationMismatch, station!.Code);
        Assert.Equal(ProtocolErrorCategory.Protocol, station.Category);
        Assert.False(ModbusFrameCodec.TryParseTcp(ProtocolSamples.Hex("00 01 00 00 00 06 01 03 00 64 00 02"), out _, out var tcpStation,
            ModbusDirection.Request, expectedUnit: 2));
        Assert.Equal(ProtocolErrorCode.StationMismatch, tcpStation!.Code);
        Assert.Equal(ProtocolErrorCategory.Protocol, tcpStation.Category);
        Assert.False(ModbusFrameCodec.TryParseAscii(":010302303991\r\n", out _, out var asciiStation,
            ModbusDirection.Response, expectedStation: 2));
        Assert.Equal(ProtocolErrorCode.StationMismatch, asciiStation!.Code);
        Assert.Equal(ProtocolErrorCategory.Protocol, asciiStation.Category);

        Assert.False(RegisterValueCodec.TryDecodeRegisterFault([0, 0, 0x42, 0xCF], 0, TagDataType.Float,
            (ByteOrder)99, out _, out var order));
        Assert.Equal(ProtocolErrorCode.InvalidByteOrder, order!.Code);
        Assert.Equal(ProtocolErrorCategory.Protocol, order.Category);
        Assert.Throws<ProtocolFormatException>(() =>
            RegisterValueCodec.DecodeRegister([0, 0, 0x42, 0xCF], 0, TagDataType.Float, (ByteOrder)99));

        Assert.False(ModbusFrameCodec.TryParseTcp(new byte[ModbusFrameCodec.MaxTcpFrameLength + 1], out _, out var tcp));
        Assert.Equal(ProtocolErrorCode.OversizedFrame, tcp!.Code);
        Assert.False(ModbusFrameCodec.TryParseRtu(new byte[ModbusFrameCodec.MaxRtuFrameLength + 1], out _, out var rtu));
        Assert.Equal(ProtocolErrorCode.OversizedFrame, rtu!.Code);
        Assert.False(ModbusFrameCodec.TryParseAscii(new string('0', ModbusFrameCodec.MaxAsciiFrameLength + 1), out _, out var ascii));
        Assert.Equal(ProtocolErrorCode.OversizedFrame, ascii!.Code);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            RegisterValueCodec.EncodeString("x", ProtocolLimits.MaxModbusStringBytes + 1));
        var oversizeString = Assert.Throws<ProtocolFormatException>(() =>
            RegisterValueCodec.DecodeString(new byte[4], 0, ProtocolLimits.MaxModbusStringBytes + 1));
        Assert.Equal(ProtocolErrorCode.OversizedFrame, oversizeString.Code);
        Assert.Throws<ArgumentOutOfRangeException>(() => S7StringCodec.Encode("x", S7StringCodec.MaxLength + 1));
        Assert.Equal(S7StringCodec.MaxLength + S7StringCodec.HeaderLength, S7StringCodec.Encode("A", S7StringCodec.MaxLength).Length);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            Dnp3Codec.BuildLink(0x44, 1, 2, new byte[Dnp3Codec.MaxUserData + 1]));
        Assert.False(Dnp3Codec.TryParseApplicationDetailed(new byte[Dnp3Codec.MaxApplicationLength + 1],
            out _, out _, out _, out _, out var dnpOversize));
        Assert.Equal(ProtocolErrorCode.OversizedFrame, dnpOversize!.Code);
        var iecOversize = Assert.Throws<ProtocolFormatException>(() => Iec104Codec.Decode(new byte[Iec104Codec.MaxApduLength + 1]));
        Assert.Equal(ProtocolErrorCode.OversizedFrame, iecOversize.Code);
        var tooManyObjects = new Asdu(1, false, 3, false, false, 0, 1,
            Enumerable.Range(0, 128).Select(i => new InfoObject(i, [0])).ToList());
        Assert.Equal(ProtocolErrorCode.QuantityOutOfRange,
            Assert.Throws<ProtocolFormatException>(() => Iec104Codec.EncodeAsdu(tooManyObjects)).Code);

        Assert.False(OpcNodeAddress.IsValid("ns=2;s=" + new string('a', ProtocolLimits.MaxOpcNodeIdLength)));
        Assert.True(OpcNodeAddress.IsValid("ns=2;s=" + new string('a', ProtocolLimits.MaxOpcNodeIdLength - 7)));
        Assert.False(MqttAddress.TryParse(new string('a', ProtocolLimits.MaxMqttAddressLength + 1), out _, out _));
        Assert.False(MqttAddress.TryParse(new string('a', ProtocolLimits.MaxMqttTopicLength + 1), out _, out _));
        Assert.False(MqttAddress.TryParse("a|$." + new string('b', ProtocolLimits.MaxMqttJsonPathLength), out _, out _));
        Assert.False(BacnetPointAddress.TryParse("AI:" + new string('1', 62), out _, out _));
        Assert.False(Dnp3Address.TryParse(new string('D', ProtocolLimits.MaxDnp3AddressLength + 1), out _, out _));
        Assert.False(Iec104Address.TryParse(new string('M', ProtocolLimits.MaxIec104AddressLength + 1), out _, out _));
        Assert.False(FinsAddress.TryParse(new string('D', ProtocolLimits.MaxVendorAddressLength + 1), out _, out _));
        Assert.False(McAddress.TryParse(new string('D', ProtocolLimits.MaxVendorAddressLength + 1), out _, out _));
        Assert.False(KeyenceAddress.TryParse(new string('D', ProtocolLimits.MaxVendorAddressLength + 1), TagDataType.UInt16, out _, out _));
        Assert.False(InovanceAddress.TryMap(InovanceSeries.H3U, new string('D', ProtocolLimits.MaxVendorAddressLength + 1), TagDataType.UInt16, false, out _, out _));
        Assert.False(XinjeAddress.TryMap(XinjeSeries.XC, new string('D', ProtocolLimits.MaxVendorAddressLength + 1), TagDataType.UInt16, false, out _, out _));
        var eipDevice = new Device { Id = 1, Name = "eip", Protocol = ProtocolType.EtherNetIp, Host = "127.0.0.1", Port = 44818 };
        var eipTag = new Tag { DeviceId = 1, Name = "t", Area = TagArea.Address, DataType = TagDataType.Int32,
            NodeId = new string('A', ProtocolLimits.MaxEtherNetIpTagLength + 1) };
        Assert.NotNull(new EtherNetIpSpec().ValidateTag(eipTag, eipDevice));
        Assert.False(MqttPayload.TryValue(new byte[ProtocolLimits.MaxMqttPayloadBytes + 1], null, out _, out _));
        Assert.Throws<FormatException>(() => SparkplugPayload.Decode(new byte[ProtocolLimits.MaxSparkplugPayloadBytes + 1]));
        Assert.Null(EtherNetIpIdentityReader.Parse(new byte[ProtocolLimits.MaxEtherNetIpIdentityPayloadBytes + 1]));
    }

    [Fact]
    public void Fuzz_MillionRandomMalformedPackets_NeverThrowUnexpectedly()
    {
        var iterations = ReadIterations();
        var seed = ReadSeed();
        var reportPath = Environment.GetEnvironmentVariable("SCADA_PROTOCOL_FUZZ_REPORT");
        if (string.IsNullOrWhiteSpace(reportPath)) reportPath = Path.Combine(Path.GetTempPath(), "scada-protocol-fuzz", "latest.json");
        var corpus = LoadCorpus();
        Assert.NotEmpty(corpus);

        var rng = new DeterministicRandom(seed);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var buffer = new byte[1024];
        var startedUtc = DateTimeOffset.UtcNow;
        var watch = Stopwatch.StartNew();
        var target = "";
        var iteration = 0;
        try
        {
            for (iteration = 0; iteration < iterations; iteration++)
            {
                var length = NextLength(rng);
                if (iteration % 7 == 0)
                {
                    var source = corpus[iteration % corpus.Count];
                    length = Math.Clamp(source.Length + rng.NextInt(-4, 5), 0, buffer.Length);
                    Array.Clear(buffer);
                    Array.Copy(source, buffer, Math.Min(source.Length, length));
                    if (length > 0)
                        for (var m = 0; m < 1 + rng.NextInt(0, 4); m++)
                            buffer[rng.NextInt(0, length)] ^= (byte)(1 << rng.NextInt(0, 8));
                }
                else
                {
                    for (var i = 0; i < length; i++) buffer[i] = (byte)rng.NextUInt64();
                }
                var data = buffer.AsSpan(0, length);
                var text = Encoding.Latin1.GetString(data);
                target = (iteration % 27).ToString("D2", System.Globalization.CultureInfo.InvariantCulture);
                counts[target] = counts.GetValueOrDefault(target) + 1;

                switch (iteration % 27)
                {
                    case 0:
                        _ = ModbusFrameCodec.TryParseTcp(data, out _, out _);
                        break;
                    case 1:
                        _ = ModbusFrameCodec.TryParseRtu(data, out _, out _);
                        break;
                    case 2:
                        _ = ModbusFrameCodec.TryParseAscii(text, out _, out _);
                        break;
                    case 3:
                    {
                        var copy = buffer.AsSpan().ToArray();
                        var count = length;
                        _ = ModbusFrameCodec.ScanTcp(copy, ref count, out _, out _);
                        break;
                    }
                    case 4:
                    {
                        ReadOnlySpan<byte> span = data;
                        _ = Dnp3Codec.TryReadLinkDetailed(ref span, out _, out _);
                        break;
                    }
                    case 5:
                        _ = Dnp3Codec.TryParseApplicationDetailed(data, out _, out _, out _, out _, out _);
                        break;
                    case 6:
                    {
                        var copy = buffer.AsSpan().ToArray();
                        var count = length;
                        _ = Iec104Codec.Scan(copy, ref count, out _, out _);
                        break;
                    }
                    case 7:
                        try { _ = Iec104Codec.Decode(data); } catch (ProtocolFormatException) { }
                        break;
                    case 8:
                        _ = S7StringCodec.Decode(data, rng.NextInt(-2, 260));
                        break;
                    case 9:
                    {
                        var type = (TagDataType)rng.NextInt(-1, 14);
                        var order = (ByteOrder)rng.NextInt(-1, 8);
                        var offset = rng.NextInt(-2, 200);
                        _ = RegisterValueCodec.TryDecodeRegisterFault(data, offset, type, order, out _, out _);
                        if (data.Length > 0) _ = RegisterValueCodec.TryDecodeRegisterFault(data, 0, TagDataType.Float, ByteOrder.ABCD, out _, out _);
                        break;
                    }
                    case 10:
                        _ = OpcNodeAddress.IsValid(text);
                        break;
                    case 11:
                        _ = MqttAddress.TryParse(text, out _, out _);
                        break;
                    case 12:
                        _ = MqttPayload.TryValue(data.ToArray(), rng.NextInt(0, 3) == 0 ? null : "$.a.b", out _, out _);
                        break;
                    case 13:
                        try { _ = SparkplugPayload.Decode(data); } catch (FormatException) { }
                        break;
                    case 14:
                        _ = BacnetPointAddress.TryParse(text, out _, out _);
                        break;
                    case 15:
                        _ = EtherNetIpIdentityReader.Parse(data);
                        break;
                    case 16:
                        _ = FinsAddress.TryParse(text, out _, out _);
                        break;
                    case 17:
                        try
                        {
                            _ = FinsFrame.Response(new FinsFrame.Route(0, 1, 0, 0, 10), 1, FinsFrame.MemoryAreaRead, data);
                        }
                        catch (IOException) { }
                        break;
                    case 18:
                        _ = McAddress.TryParse(text, out _, out _);
                        break;
                    case 19:
                        try { _ = McFrame.ResponseData(new McDeviceOptions { Format = McFormat.Binary }, data); } catch (IOException) { }
                        break;
                    case 20:
                        _ = KeyenceAddress.TryParse(text, (TagDataType)(rng.NextInt(0, 12)), out _, out _);
                        break;
                    case 21:
                        try { _ = KeyenceHostLink.ParseValues(text, rng.NextInt(0, 5), KeyenceDataFormat.U); } catch (IOException) { }
                        break;
                    case 22:
                        _ = InovanceAddress.TryMap((InovanceSeries)rng.NextInt(0, 5), text,
                            (TagDataType)rng.NextInt(0, 12), false, out _, out _);
                        break;
                    case 23:
                        _ = XinjeAddress.TryMap((XinjeSeries)rng.NextInt(0, 3), text,
                            (TagDataType)rng.NextInt(0, 12), false, out _, out _);
                        break;
                    case 24:
                        try { _ = ProtocolWireFraming.ScanUacp(data); } catch (FormatException) { }
                        try { _ = ProtocolWireFraming.ScanBvlc(data); } catch (FormatException) { }
                        break;
                    case 25:
                        try { _ = ProtocolWireFraming.ScanEtherNetIpEncapsulation(data); } catch (FormatException) { }
                        try { _ = ProtocolWireFraming.ScanFinsTcp(data); } catch (Exception ex) when (ex is FormatException or IOException) { }
                        break;
                    default:
                        try { _ = ProtocolWireFraming.ScanMcBinary(data); } catch (FormatException) { }
                        try { _ = ProtocolWireFraming.ExtractMqttPublishPayloads(data); } catch (FormatException) { }
                        break;
                }
            }
        }
        catch (Exception ex)
        {
            throw new Xunit.Sdk.XunitException(
                $"随机异常报文触发未预期异常：iteration={iteration}, target={target}, seed=0x{seed:X16}, " +
                $"len={buffer.Length}, ex={ex.GetType().Name}: {ex.Message}");
        }
        watch.Stop();
        var report = new
        {
            randomSeed = $"0x{seed:X16}",
            iterations,
            durationMs = watch.ElapsedMilliseconds,
            startedAtUtc = startedUtc.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            corpusSeeds = corpus.Count,
            targets = counts.OrderBy(x => x.Key).ToDictionary(x => x.Key, x => x.Value),
            status = "passed"
        };
        var fullReport = Path.GetFullPath(reportPath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullReport)!);
        File.WriteAllText(fullReport, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        Assert.True(File.Exists(fullReport));
        Assert.True(watch.ElapsedMilliseconds >= 0);
        Assert.Equal(Math.Min(27, iterations), counts.Count);
    }

    private static int ReadIterations()
    {
        var text = Environment.GetEnvironmentVariable("SCADA_PROTOCOL_FUZZ_ITERATIONS");
        return int.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var value) && value > 0
            ? Math.Min(value, 10_000_000) : DefaultIterations;
    }

    private static ulong ReadSeed()
    {
        var text = Environment.GetEnvironmentVariable("SCADA_PROTOCOL_FUZZ_SEED")?.Trim();
        if (string.IsNullOrEmpty(text)) return DefaultSeed;
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return ulong.TryParse(text[2..], System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var hex) ? hex : throw new FormatException("SCADA_PROTOCOL_FUZZ_SEED 无效");
        return ulong.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var dec) ? dec : throw new FormatException("SCADA_PROTOCOL_FUZZ_SEED 无效");
    }

    private static int NextLength(DeterministicRandom rng) => (rng.NextInt(0, 100)) switch
    {
        < 15 => 0,
        < 45 => rng.NextInt(1, 12),
        < 80 => rng.NextInt(12, 96),
        < 96 => rng.NextInt(96, 300),
        _ => rng.NextInt(256, 1024)
    };

    private static List<byte[]> LoadCorpus()
    {
        var root = typeof(ProtocolCorpusFuzzTests).Assembly.GetCustomAttributes<System.Reflection.AssemblyMetadataAttribute>()
            .FirstOrDefault(x => x.Key == "RepoRoot")?.Value;
        if (string.IsNullOrEmpty(root))
        {
            var current = new DirectoryInfo(AppContext.BaseDirectory);
            while (current is not null && !Directory.Exists(Path.Combine(current.FullName, "tests", "ProtocolCorpus"))) current = current.Parent;
            root = current?.FullName ?? throw new DirectoryNotFoundException("找不到 tests/ProtocolCorpus");
        }
        var path = Path.Combine(root, "tests", "ProtocolCorpus", "seeds.txt");
        return File.ReadAllLines(path).Select(line => line.Split('|')).Select(parts => ProtocolSamples.Hex(parts[3])).ToList();
    }

    private sealed class DeterministicRandom(ulong seed)
    {
        private ulong _state = seed == 0 ? 0x9E3779B97F4A7C15UL : seed;
        public ulong NextUInt64()
        {
            _state += 0x9E3779B97F4A7C15UL;
            var z = _state;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }
        public int NextInt(int minInclusive, int maxExclusive) =>
            maxExclusive <= minInclusive ? minInclusive : (int)(minInclusive + (long)(NextUInt64() % (ulong)(maxExclusive - minInclusive)));
    }
}
