using System.Buffers.Binary;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Scada.Collector.EtherNetIp;
using Scada.Collector.Mitsubishi;
using Scada.Collector.Mqtt;
using Scada.Collector.Omron;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Protocols;
using Scada.Protocols;
using Scada.Tests;
using Scada.Protocols.Dnp3;
using Scada.Protocols.Iec104;
using Scada.Protocols.Modbus;
using Scada.Protocols.S7;

namespace Scada.ProtocolFuzz.Tests;

/// <summary>
/// 统一协议样本库验收：tests/ProtocolFixtures 中每个协议都必须覆盖
/// normal / abnormal / boundary / truncated / sticky 五类，并把样本喂给真实解析器；
/// 同时校验 tests/ProtocolCorpus 的种子语料与上限/错误分类。
/// </summary>
public sealed class ProtocolFixtureTests
{
    private static readonly string RepoRoot = ResolveRepoRoot();
    private static readonly string FixtureRoot = Path.Combine(RepoRoot, "tests", "ProtocolFixtures");
    private static readonly string CorpusRoot = Path.Combine(RepoRoot, "tests", "ProtocolCorpus");

    private sealed record SampleResult(
        bool Ok,
        string? Code = null,
        int? Frames = null,
        string? Text = null,
        IReadOnlyList<string>? Texts = null,
        double? Value = null,
        string? ExceptionName = null,
        string? Status = null);

    [Fact]
    public void FixtureLibrary_CoversEveryRequiredProtocolAndCategory()
    {
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(FixtureRoot, "manifest.json")));
        var root = manifest.RootElement;
        var requiredProtocols = root.GetProperty("requiredProtocols").EnumerateArray().Select(x => x.GetString()!).ToHashSet(StringComparer.Ordinal);
        var requiredCategories = root.GetProperty("requiredCategories").EnumerateArray().Select(x => x.GetString()!).ToHashSet(StringComparer.Ordinal);
        Assert.True(requiredProtocols.SetEquals(
        [
            "ModbusTcp", "ModbusRtu", "S7", "OpcUa", "Mqtt", "SparkplugB", "Dnp3", "Iec104",
            "BacnetIp", "EtherNetIp", "OmronFins", "MitsubishiMc", "Keyence", "Inovance", "Xinje",
        ]), "manifest.requiredProtocols 必须与 P1-03 要求的 15 个协议一致");
        Assert.True(requiredCategories.SetEquals(["normal", "abnormal", "boundary", "truncated", "sticky"]));

        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        var coverage = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var file in root.GetProperty("files").EnumerateArray().Select(x => x.GetString()!))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(FixtureRoot, file)));
            foreach (var protocol in doc.RootElement.GetProperty("protocols").EnumerateArray())
            {
                var name = protocol.GetProperty("name").GetString()!;
                if (!coverage.TryGetValue(name, out var categories)) coverage[name] = categories = new HashSet<string>(StringComparer.Ordinal);
                foreach (var sample in protocol.GetProperty("samples").EnumerateArray())
                {
                    var id = sample.GetProperty("id").GetString()!;
                    Assert.True(seenIds.Add(id), $"样本 id 重复：{id}");
                    Assert.False(string.IsNullOrWhiteSpace(sample.GetProperty("description").GetString()));
                    var category = sample.GetProperty("category").GetString()!;
                    Assert.Contains(category, requiredCategories);
                    categories.Add(category);
                }
            }
        }
        foreach (var protocol in requiredProtocols)
        {
            Assert.True(coverage.TryGetValue(protocol, out var categories), $"缺少协议样本：{protocol}");
            Assert.True(requiredCategories.SetEquals(categories!), $"{protocol} 样本分类不完整：{string.Join(",", categories!)}");
        }

        using var corpusManifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(CorpusRoot, "manifest.json")));
        var corpusRoot = corpusManifest.RootElement;
        var seedLines = File.ReadAllLines(Path.Combine(CorpusRoot, corpusRoot.GetProperty("file").GetString()!));
        Assert.NotEmpty(seedLines);
        Assert.Equal(seedLines.Length, corpusRoot.GetProperty("entryCount").GetInt32());
        Assert.Equal($"0x{ProtocolCorpusFuzzTests.DefaultSeed:X16}", corpusRoot.GetProperty("seed").GetString());
        Assert.True(corpusRoot.GetProperty("requiredProtocols").EnumerateArray().Select(x => x.GetString()!).ToHashSet(StringComparer.Ordinal)
            .SetEquals(requiredProtocols), "语料 manifest 的协议清单与样本 manifest 不一致");
        Assert.True(corpusRoot.GetProperty("requiredCategories").EnumerateArray().Select(x => x.GetString()!).ToHashSet(StringComparer.Ordinal)
            .SetEquals(requiredCategories), "语料 manifest 的分类清单与样本 manifest 不一致");
        var corpusCoverage = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var line in seedLines)
        {
            var parts = line.Split('|');
            Assert.Equal(4, parts.Length);
            Assert.NotEmpty(parts[3]);
            _ = Convert.FromHexString(parts[3]);
            Assert.Contains(parts[0], requiredProtocols);
            Assert.Contains(parts[1], requiredCategories);
            if (!corpusCoverage.TryGetValue(parts[0], out var set)) corpusCoverage[parts[0]] = set = new HashSet<string>(StringComparer.Ordinal);
            set.Add(parts[1]);
        }
        foreach (var protocol in requiredProtocols)
        {
            Assert.True(corpusCoverage.TryGetValue(protocol, out var categories), $"语料缺少协议：{protocol}");
            Assert.True(requiredCategories.SetEquals(categories!), $"{protocol} 语料分类不完整");
        }
    }

    [Fact]
    public void FixtureSamples_AreAcceptedRejectedOrBoundedByRealParsers()
    {
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(FixtureRoot, "manifest.json")));
        var executed = 0;
        foreach (var file in manifest.RootElement.GetProperty("files").EnumerateArray().Select(x => x.GetString()!))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(FixtureRoot, file)));
            foreach (var protocol in doc.RootElement.GetProperty("protocols").EnumerateArray())
            {
                var name = protocol.GetProperty("name").GetString()!;
                foreach (var sample in protocol.GetProperty("samples").EnumerateArray())
                {
                    var result = RunSample(name, sample);
                    AssertExpectation(name, sample, result);
                    executed++;
                }
            }
        }
        Assert.True(executed >= 75, $"应至少执行 75 条必需协议样本，实际 {executed}");
    }

    private static void AssertExpectation(string protocol, JsonElement sample, SampleResult result)
    {
        var id = sample.GetProperty("id").GetString()!;
        var expect = sample.GetProperty("expect");
        try
        {
            if (expect.TryGetProperty("ok", out var ok))
                Assert.Equal(ok.GetBoolean(), result.Ok);
            if (expect.TryGetProperty("code", out var code))
                Assert.Equal(code.GetString(), result.Code);
            if (expect.TryGetProperty("frames", out var frames))
                Assert.Equal(frames.GetInt32(), result.Frames ?? 0);
            if (expect.TryGetProperty("text", out var text))
                Assert.Equal(text.GetString(), result.Text);
            if (expect.TryGetProperty("texts", out var texts))
                Assert.Equal(texts.EnumerateArray().Select(x => x.GetString()!).ToArray(), result.Texts ?? []);
            if (expect.TryGetProperty("value", out var value))
                Assert.Equal(value.GetDouble(), result.Value!.Value, 6);
            if (expect.TryGetProperty("bytes", out var bytes))
                Assert.Equal(bytes.GetInt32(), (int)result.Value!.Value);
            if (expect.TryGetProperty("product", out var product))
                Assert.Equal(product.GetString(), result.Text);
            if (expect.TryGetProperty("status", out var status))
                Assert.Equal(status.GetString(), result.Status);
            if (expect.TryGetProperty("exception", out var exception))
                Assert.Equal(exception.GetString(), result.ExceptionName);
        }
        catch (Exception ex) when (ex is Xunit.Sdk.XunitException)
        {
            throw new Xunit.Sdk.XunitException($"{protocol}/{id} 样本断言失败：{ex.Message}");
        }
    }

    private static SampleResult RunSample(string protocol, JsonElement sample)
    {
        var kind = sample.TryGetProperty("kind", out var kindElement) ? kindElement.GetString()! : "";
        string Str(string name) => sample.GetProperty(name).GetString()!;
        byte[] Bytes(string name = "hex") => ProtocolSamples.Hex(sample.GetProperty(name).GetString());
        try
        {
            switch (protocol)
            {
                case "ModbusTcp":
                case "ModbusRtu":
                    return RunModbus(protocol, kind, sample);
                case "S7":
                    return RunS7(kind, sample);
                case "OpcUa":
                    if (kind == "uacp-sticky")
                        return new(true, Frames: ProtocolWireFraming.ScanUacp(Bytes("framesHex")));
                    return new(OpcNodeAddress.IsValid(Str("input")));
                case "Mqtt":
                    return RunMqtt(kind, sample);
                case "SparkplugB":
                    if (kind == "mqtt-sticky")
                        return new(true, Frames: ProtocolWireFraming.ExtractMqttPublishPayloads(Bytes("framesHex")).Count);
                    try
                    {
                        _ = SparkplugPayload.Decode(Bytes("payloadHex"));
                        return new(true);
                    }
                    catch (FormatException ex) { return new(false, ExceptionName: ex.GetType().Name); }
                case "Dnp3":
                    return RunDnp3(kind, sample);
                case "Iec104":
                    return RunIec104(kind, sample);
                case "BacnetIp":
                    if (kind == "bvlc-sticky")
                        return new(true, Frames: ProtocolWireFraming.ScanBvlc(Bytes("framesHex")));
                    return new(BacnetPointAddress.TryParse(Str("input"), out _, out _));
                case "EtherNetIp":
                    return RunEtherNetIp(kind, sample);
                case "OmronFins":
                    if (kind == "fins-tcp-sticky")
                        return new(true, Frames: ProtocolWireFraming.ScanFinsTcp(Bytes("framesHex")));
                    return new(FinsAddress.TryParse(Str("input"), out _, out _));
                case "MitsubishiMc":
                    if (kind == "mc-sticky")
                        return new(true, Frames: ProtocolWireFraming.ScanMcBinary(Bytes("framesHex")));
                    return new(McAddress.TryParse(Str("input"), out _, out _));
                case "Keyence":
                    if (kind == "keyence-sticky")
                        return new(true, Frames: ProtocolWireFraming.SplitKeyenceReplies(Str("framesText")).Count);
                    return new(KeyenceAddress.TryParse(Str("input"), Enum.Parse<TagDataType>(Str("dataType"), true), out _, out _));
                case "Inovance":
                    if (kind == "modbus-sticky")
                        return new(true, Frames: ProtocolWireFraming.ScanModbusTcp(Bytes("framesHex")));
                    return new(InovanceAddress.TryMap(Enum.Parse<InovanceSeries>(Str("series"), true), Str("input"),
                        Enum.Parse<TagDataType>(Str("dataType"), true), sample.GetProperty("writable").GetBoolean(), out _, out _));
                case "Xinje":
                    if (kind == "modbus-sticky")
                        return new(true, Frames: ProtocolWireFraming.ScanModbusTcp(Bytes("framesHex")));
                    return new(XinjeAddress.TryMap(Enum.Parse<XinjeSeries>(Str("series"), true), Str("input"),
                        Enum.Parse<TagDataType>(Str("dataType"), true), sample.GetProperty("writable").GetBoolean(), out _, out _));
                default:
                    throw new Xunit.Sdk.XunitException($"未接入样本执行器的协议：{protocol}");
            }
        }
        catch (Xunit.Sdk.XunitException) { throw; }
        catch (Exception ex)
        {
            return new(false, Code: ex is ProtocolFormatException format ? format.Code.ToString() : null, ExceptionName: ex.GetType().Name);
        }
    }

    private static SampleResult RunModbus(string protocol, string kind, JsonElement sample)
    {
        if (kind == "modbus-sticky")
        {
            var transport = sample.GetProperty("transport").GetString()!;
            return new(true, Frames: transport == "rtu"
                ? ProtocolWireFraming.ScanModbusRtu(ProtocolSamples.Hex(sample.GetProperty("framesHex").GetString()), ModbusDirection.Request)
                : ProtocolWireFraming.ScanModbusTcp(ProtocolSamples.Hex(sample.GetProperty("framesHex").GetString())));
        }
        if (kind == "byte-order")
        {
            var block = ProtocolSamples.Hex(sample.GetProperty("blockHex").GetString());
            var dataType = Enum.Parse<TagDataType>(sample.GetProperty("dataType").GetString()!, true);
            var order = (ByteOrder)sample.GetProperty("byteOrderValue").GetInt32();
            var ok = RegisterValueCodec.TryDecodeRegisterFault(block, 0, dataType, order, out _, out var fault);
            return new(ok, fault?.Code.ToString());
        }
        var direction = sample.TryGetProperty("direction", out var d) && Enum.TryParse<ModbusDirection>(d.GetString(), true, out var parsed)
            ? parsed : ModbusDirection.Any;
        int? expectedStation = sample.TryGetProperty("expectedStation", out var station) ? station.GetInt32() : null;
        var bytes = ProtocolSamples.Hex(sample.GetProperty("hex").GetString());
        var success = protocol == "ModbusTcp"
            ? ModbusFrameCodec.TryParseTcp(bytes, out _, out var error, direction, expectedStation)
            : ModbusFrameCodec.TryParseRtu(bytes, out _, out error, direction, expectedStation);
        return new(success, error?.Code.ToString());
    }

    private static SampleResult RunS7(string kind, JsonElement sample)
    {
        switch (kind)
        {
            case "s7-decode":
                return new(true, Text: S7StringCodec.Decode(ProtocolSamples.Hex(sample.GetProperty("blockHex").GetString()),
                    sample.GetProperty("maxLength").GetInt32()));
            case "s7-encode-invalid":
                try
                {
                    _ = S7StringCodec.Encode(sample.GetProperty("text").GetString()!, sample.GetProperty("maxLength").GetInt32());
                    return new(false);
                }
                catch (Exception ex) { return new(false, ExceptionName: ex.GetType().Name); }
            case "s7-roundtrip":
                var encoded = S7StringCodec.Encode(sample.GetProperty("text").GetString()!, sample.GetProperty("maxLength").GetInt32());
                return new(true, Text: S7StringCodec.Decode(encoded), Value: encoded.Length);
            case "s7-sticky":
                var texts = ProtocolWireFraming.SplitS7Strings(ProtocolSamples.Hex(sample.GetProperty("framesHex").GetString()));
                return new(true, Frames: texts.Count, Texts: texts);
            default:
                throw new Xunit.Sdk.XunitException($"未知 S7 样本 kind={kind}");
        }
    }

    private static SampleResult RunMqtt(string kind, JsonElement sample)
    {
        switch (kind)
        {
            case "mqtt-value":
                var ok = MqttPayload.TryValue(Encoding.UTF8.GetBytes(sample.GetProperty("payload").GetString()!),
                    sample.TryGetProperty("path", out var path) ? path.GetString() : null, out var value, out _);
                return new(ok, Value: value);
            case "mqtt-address":
                return new(MqttAddress.TryParse(sample.GetProperty("input").GetString()!, out _, out _));
            case "mqtt-sticky":
                return new(true, Frames: ProtocolWireFraming.ExtractMqttPublishPayloads(
                    ProtocolSamples.Hex(sample.GetProperty("framesHex").GetString())).Count);
            default:
                throw new Xunit.Sdk.XunitException($"未知 MQTT 样本 kind={kind}");
        }
    }

    private static SampleResult RunDnp3(string kind, JsonElement sample)
    {
        if (kind == "dnp3-sticky")
        {
            var bytes = ProtocolSamples.Hex(sample.GetProperty("framesHex").GetString());
            ReadOnlySpan<byte> span = bytes;
            var frames = 0;
            while (!span.IsEmpty)
            {
                if (Dnp3Codec.TryReadLinkDetailed(ref span, out _, out var error) != Dnp3FrameScan.Ready)
                    throw new FormatException(error?.Message ?? "DNP3 帧无效");
                frames++;
            }
            return new(true, Frames: frames);
        }
        var data = ProtocolSamples.Hex(sample.GetProperty("hex").GetString());
        ReadOnlySpan<byte> buffer = data;
        var scan = Dnp3Codec.TryReadLinkDetailed(ref buffer, out _, out var dnpError);
        return scan switch
        {
            Dnp3FrameScan.Ready => new(true, Frames: 1),
            Dnp3FrameScan.NeedMore => new(true, Frames: 0),
            _ => new(false, Code: dnpError?.Code.ToString())
        };
    }

    private static SampleResult RunIec104(string kind, JsonElement sample)
    {
        if (kind == "iec104-decode")
        {
            try { _ = Iec104Codec.Decode(ProtocolSamples.Hex(sample.GetProperty("hex").GetString())); return new(true); }
            catch (ProtocolFormatException ex) { return new(false, Code: ex.Code.ToString()); }
        }
        if (kind == "iec104-sticky")
        {
            var stickyBytes = ProtocolSamples.Hex(sample.GetProperty("framesHex").GetString());
            var stickyBuffer = new byte[Math.Max(600, stickyBytes.Length + 8)];
            stickyBytes.CopyTo(stickyBuffer, 0);
            var stickyCount = stickyBytes.Length;
            var stickyFrames = 0;
            while (true)
            {
                var scan = Iec104Codec.Scan(stickyBuffer, ref stickyCount, out var length, out _);
                if (scan == FrameScan.NeedMore) break;
                Assert.Equal(FrameScan.Ready, scan);
                _ = Iec104Codec.Decode(stickyBuffer.AsSpan(0, length));
                stickyBuffer.AsSpan(length, stickyCount - length).CopyTo(stickyBuffer);
                stickyCount -= length;
                stickyFrames++;
            }
            return new(stickyCount == 0, Frames: stickyFrames);
        }
        var bytes = ProtocolSamples.Hex(sample.GetProperty("hex").GetString());
        var buffer = new byte[Math.Max(600, bytes.Length + 8)];
        bytes.CopyTo(buffer, 0);
        var count = bytes.Length;
        if (kind == "iec104-scan")
            return new(true, Status: Iec104Codec.Scan(buffer, ref count, out _, out _).ToString());
        throw new Xunit.Sdk.XunitException($"未知 IEC104 样本 kind={kind}");
    }

    private static SampleResult RunEtherNetIp(string kind, JsonElement sample)
    {
        switch (kind)
        {
            case "eip-identity":
                var identity = EtherNetIpIdentityReader.Parse(ProtocolSamples.Hex(sample.GetProperty("hex").GetString()));
                return new(identity is not null, Text: identity?.ProductName);
            case "eip-tag":
                var device = new Device
                {
                    Id = 1, Name = "eip", Protocol = ProtocolType.EtherNetIp, Host = "127.0.0.1", Port = 44818
                };
                var tag = new Tag
                {
                    DeviceId = 1, Name = "tag", Area = TagArea.Address,
                    NodeId = sample.GetProperty("input").GetString()!, DataType = TagDataType.Int32
                };
                return new(new EtherNetIpSpec().ValidateTag(tag, device) is null);
            case "eip-encap-sticky":
                return new(true, Frames: ProtocolWireFraming.ScanEtherNetIpEncapsulation(
                    ProtocolSamples.Hex(sample.GetProperty("framesHex").GetString())));
            default:
                throw new Xunit.Sdk.XunitException($"未知 EtherNet/IP 样本 kind={kind}");
        }
    }

    private static string ResolveRepoRoot()
    {
        var root = typeof(ProtocolFixtureTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(x => x.Key == "RepoRoot")?.Value;
        if (!string.IsNullOrEmpty(root) && Directory.Exists(Path.Combine(root, "tests", "ProtocolFixtures"))) return root;
        for (var current = new DirectoryInfo(AppContext.BaseDirectory); current is not null; current = current.Parent)
            if (Directory.Exists(Path.Combine(current.FullName, "tests", "ProtocolFixtures"))) return current.FullName;
        throw new DirectoryNotFoundException("找不到 tests/ProtocolFixtures");
    }
}
