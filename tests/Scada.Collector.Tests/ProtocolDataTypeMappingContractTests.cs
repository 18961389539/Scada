using System.Text;
using Opc.Ua;
using Scada.Collector.Common;
using Scada.Collector.Opc;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Protocols;

namespace Scada.Collector.Tests;

/// <summary>
/// P1-23 协议数据类型映射：多字编解码、OPC UA 值/目录类型和 IEC 61850 SCL bType
/// 均映射到唯一且稳定的 <see cref="TagDataType"/>，不支持的类型明确拒绝而非误映射。
/// </summary>
public sealed class ProtocolDataTypeMappingContractTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WordCodecMapsEveryNumericTypeWithGoldenWords(bool lowWordFirst)
    {
        var cases = new (TagDataType Type, double Value, ushort[] HighWordFirst, ushort[] LowWordFirst)[]
        {
            (TagDataType.Bool, 1, [0x0001], [0x0001]),
            (TagDataType.Int16, -12345, [0xCFC7], [0xCFC7]),
            (TagDataType.UInt16, 4660, [0x1234], [0x1234]),
            (TagDataType.Int32, -1234567, [0xFFED, 0x2979], [0x2979, 0xFFED]),
            (TagDataType.UInt32, 305_419_896, [0x1234, 0x5678], [0x5678, 0x1234]),
            (TagDataType.Float, 103, [0x42CE, 0x0000], [0x0000, 0x42CE]),
            (TagDataType.Double, 123456.789,
                [0x40FE, 0x240C, 0x9FBE, 0x76C9],
                [0x76C9, 0x9FBE, 0x240C, 0x40FE])
        };

        foreach (var item in cases)
        {
            var expected = lowWordFirst ? item.LowWordFirst : item.HighWordFirst;
            Assert.Equal(item.LowWordFirst.Length, WordCodec.WordCount(item.Type));
            Assert.Equal(expected, WordCodec.Encode(item.Value, item.Type, lowWordFirst));
            Assert.Equal(item.Value, WordCodec.Decode(expected, item.Type, lowWordFirst), 6);
        }
    }

    [Fact]
    public void WordCodecRejectsStringAndUnsupportedTypesAndShortPayloads()
    {
        Assert.Throws<InvalidOperationException>(() => WordCodec.Encode(1, TagDataType.String, lowWordFirst: true));
        Assert.Throws<InvalidOperationException>(() => WordCodec.Decode([1], TagDataType.String, lowWordFirst: true));
        Assert.Throws<IOException>(() => WordCodec.Decode([1], TagDataType.Float, lowWordFirst: true));
        Assert.Throws<IOException>(() => WordCodec.Decode([], TagDataType.Bool, lowWordFirst: false));
    }

    [Fact]
    public void OpcUaDecodeMapsEverySupportedTagDataTypeAndRejectsMismatches()
    {
        var timestamp = DateTimeUtc.Now;
        var mapped = new (TagDataType Type, Variant Raw, double Value, string? Text)[]
        {
            (TagDataType.Bool, new Variant(true), 1, null),
            (TagDataType.Int16, new Variant((short)-123), -123, null),
            (TagDataType.UInt16, new Variant((ushort)65000), 65000, null),
            (TagDataType.Int32, new Variant(-123456), -123456, null),
            (TagDataType.UInt32, new Variant(4_000_000_000u), 4_000_000_000, null),
            (TagDataType.Float, new Variant(12.5f), 12.5, null),
            (TagDataType.Double, new Variant(123.456), 123.456, null),
            (TagDataType.String, new Variant("LOT-9"), 0, "LOT-9")
        };

        foreach (var item in mapped)
        {
            var tag = new Tag { Id = 1, DataType = item.Type };
            var result = OpcUaDriver.Decode(tag, new DataValue(item.Raw, StatusCodes.Good, timestamp));
            Assert.Equal(TagQuality.Good, result.Quality);
            if (item.Type == TagDataType.String)
                Assert.Equal(item.Text, result.Text);
            else
                Assert.Equal(item.Value, result.Value, 6);
        }

        var floatTag = new Tag { Id = 1, DataType = TagDataType.Float };
        Assert.Equal(TagQuality.Bad, OpcUaDriver.Decode(floatTag,
            new DataValue(new Variant("12.5"), StatusCodes.Good, timestamp)).Quality);
        Assert.Equal(TagQuality.Bad, OpcUaDriver.Decode(new Tag { Id = 1, DataType = TagDataType.Int32 },
            new DataValue(new Variant(12.5d), StatusCodes.Good, timestamp)).Quality);
        Assert.Equal(TagQuality.Bad, OpcUaDriver.Decode(new Tag { Id = 1, DataType = TagDataType.Double },
            new DataValue(new Variant(double.NaN), StatusCodes.Good, timestamp)).Quality);
        Assert.Equal(TagQuality.Uncertain, OpcUaDriver.Decode(floatTag,
            new DataValue(new Variant(1f), StatusCodes.Uncertain, timestamp)).Quality);
        Assert.Equal(TagQuality.Bad, OpcUaDriver.Decode(floatTag,
            new DataValue(new Variant(1f), StatusCodes.BadSensorFailure, timestamp)).Quality);
    }

    [Fact]
    public void OpcCatalogMapsOnlySupportedPrimitiveDataTypes()
    {
        var expected = new Dictionary<NodeId, TagDataType>
        {
            [DataTypeIds.Boolean] = TagDataType.Bool,
            [DataTypeIds.Int16] = TagDataType.Int16,
            [DataTypeIds.UInt16] = TagDataType.UInt16,
            [DataTypeIds.Int32] = TagDataType.Int32,
            [DataTypeIds.UInt32] = TagDataType.UInt32,
            [DataTypeIds.Float] = TagDataType.Float,
            [DataTypeIds.Double] = TagDataType.Double,
            [DataTypeIds.String] = TagDataType.String
        };
        foreach (var pair in expected)
            Assert.Equal(pair.Value, OpcCatalogSession.MapType(pair.Key));

        foreach (var unsupported in new[]
                 {
                     DataTypeIds.SByte, DataTypeIds.Byte, DataTypeIds.Int64, DataTypeIds.UInt64,
                     DataTypeIds.DateTime, DataTypeIds.Guid
                 })
            Assert.Null(OpcCatalogSession.MapType(unsupported));
    }

    [Fact]
    public void Iec61850SclMapsAllSupportedBTypesAndDropsUnsupportedOnes()
    {
        var cases = new (string BType, TagDataType Expected)[]
        {
            ("BOOLEAN", TagDataType.Bool),
            ("INT8", TagDataType.Int32), ("INT16", TagDataType.Int32), ("INT32", TagDataType.Int32),
            ("INT8U", TagDataType.Int32), ("INT16U", TagDataType.Int32), ("INT32U", TagDataType.Int32),
            ("INT24", TagDataType.Int32), ("INT24U", TagDataType.Int32), ("Enum", TagDataType.Int32),
            ("Dbpos", TagDataType.Int32), ("Check", TagDataType.Int32), ("Quality", TagDataType.Int32),
            ("INT64", TagDataType.Double), ("INT64U", TagDataType.Double), ("FLOAT64", TagDataType.Double),
            ("FLOAT32", TagDataType.Float),
            ("VisString32", TagDataType.String), ("VisString64", TagDataType.String),
            ("VisString65", TagDataType.String), ("VisString129", TagDataType.String),
            ("VisString255", TagDataType.String), ("Unicode255", TagDataType.String),
            ("Octet64", TagDataType.String)
        };

        var das = new StringBuilder();
        for (var i = 0; i < cases.Length; i++)
            das.Append($"<DA name=\"v{i}\" bType=\"{cases[i].BType}\" fc=\"MX\"/>");
        das.Append("<DA name=\"unsupported\" bType=\"Timestamp\" fc=\"MX\"/>");
        var xml = $$"""
            <?xml version="1.0" encoding="UTF-8"?>
            <SCL xmlns="http://www.iec.ch/61850/2003/SCL">
              <IED name="IED1"><AccessPoint name="S1"><Server><LDevice inst="LD0">
                <LN lnClass="GGIO" inst="1" lnType="T1"/>
              </LDevice></Server></AccessPoint></IED>
              <DataTypeTemplates>
                <LNodeType id="T1" lnClass="GGIO"><DO name="D" type="D1"/></LNodeType>
                <DOType id="D1" cdc="SPS">{{das}}</DOType>
              </DataTypeTemplates>
            </SCL>
            """;

        Assert.True(Iec61850Scl.TryParse(xml, out var document, out var error), error);
        Assert.Equal(cases.Length, document.Attributes.Count);
        var actual = document.Attributes.ToDictionary(x => x.Path, x => x.DataType);
        for (var i = 0; i < cases.Length; i++)
            Assert.Equal(cases[i].Expected, actual[$"D.v{i}"]);
        Assert.DoesNotContain("D.unsupported", actual.Keys);
    }
}
