using System.IO.BACnet;
using System.Text.Json;
using Scada.Collector.Bacnet;
using Scada.Collector.Iec61850;
using Scada.Collector.Opc;
using Scada.Collector.OpcDa;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Protocols;
using Scada.Tests;
using Opc.Ua;
using A_ = System.IO.BACnet.BacnetApplicationTags;

namespace Scada.Collector.Tests;

/// <summary>
/// P1-23 质量码映射契约：所有协议最终只产出 TagQuality 的四个稳定枚举值，
/// 坏/不确定/通信中断不得被静态映射伪装成 Good；协议样本中的期望质量也必须全部合法。
/// </summary>
public sealed class ProtocolQualityContractTests
{
    [Fact]
    public void TagQualityWireValuesStayStableAndExhaustive()
    {
        Assert.Equal(0, (int)TagQuality.Good);
        Assert.Equal(1, (int)TagQuality.Bad);
        Assert.Equal(2, (int)TagQuality.CommFailure);
        Assert.Equal(3, (int)TagQuality.Uncertain);
        Assert.Equal(
            [TagQuality.Good, TagQuality.Bad, TagQuality.CommFailure, TagQuality.Uncertain],
            Enum.GetValues<TagQuality>());
    }

    [Fact]
    public void OpcUaAndOpcDaMapStatusFamiliesToUnifiedQuality()
    {
        var now = DateTimeUtc.Now;
        var tag = new Tag { Id = 1, DataType = TagDataType.Float };
        Assert.Equal(TagQuality.Good, OpcUaDriver.Decode(tag,
            new DataValue(new Variant(1f), StatusCodes.Good, now)).Quality);
        Assert.Equal(TagQuality.Uncertain, OpcUaDriver.Decode(tag,
            new DataValue(new Variant(1f), StatusCodes.Uncertain, now)).Quality);
        Assert.Equal(TagQuality.Bad, OpcUaDriver.Decode(tag,
            new DataValue(new Variant(1f), StatusCodes.BadSensorFailure, now)).Quality);

        Assert.Equal(TagQuality.Good, OpcDaDriver.MapQuality(0xC0).Quality);
        Assert.Equal(TagQuality.Uncertain, OpcDaDriver.MapQuality(0xD8).Quality);
        Assert.Equal(TagQuality.Uncertain, OpcDaDriver.MapQuality(0x44).Quality);
        Assert.Equal(TagQuality.Bad, OpcDaDriver.MapQuality(0x00).Quality);
        // OPC DA 将通信故障子状态保留在错误文本中，质量族仍为 Bad（与现场样本契约一致）。
        var daCommFailure = OpcDaDriver.MapQuality(0x18);
        Assert.Equal(TagQuality.Bad, daCommFailure.Quality);
        Assert.Contains("通信故障", daCommFailure.Detail);
    }

    [Fact]
    public void Dnp3Iec61850AndBacnetQualityFlagsMapWithoutEverReturningUnknown()
    {
        Assert.Equal(TagQuality.Good, Dnp3Quality.FromFlags(Dnp3Quality.Online, analog: true).Quality);
        Assert.Equal(TagQuality.CommFailure,
            Dnp3Quality.FromFlags((byte)(Dnp3Quality.Online | Dnp3Quality.CommLost), analog: false).Quality);
        Assert.Equal(TagQuality.Bad, Dnp3Quality.FromFlags(0, analog: false).Quality);
        Assert.Equal(TagQuality.Uncertain,
            Dnp3Quality.FromFlags((byte)(Dnp3Quality.Online | Dnp3Quality.Restart), analog: false).Quality);
        Assert.Equal(TagQuality.Uncertain,
            Dnp3Quality.FromFlags((byte)(Dnp3Quality.Online | Dnp3Quality.OverRange), analog: true).Quality);
        Assert.Equal(TagQuality.Good,
            Dnp3Quality.FromFlags((byte)(Dnp3Quality.Online | Dnp3Quality.OverRange), analog: false).Quality);

        Assert.Equal(TagQuality.Good, Iec61850Driver.MapQuality(null).Quality);
        Assert.Equal(TagQuality.Good, Iec61850Driver.MapQuality(0).Quality);
        Assert.Equal(TagQuality.Bad, Iec61850Driver.MapQuality(1).Quality);
        Assert.Equal(TagQuality.Bad, Iec61850Driver.MapQuality(2).Quality);
        Assert.Equal(TagQuality.Uncertain, Iec61850Driver.MapQuality(3).Quality);
        Assert.Equal(TagQuality.Uncertain, Iec61850Driver.MapQuality(1 << 10).Quality);
        Assert.Equal(TagQuality.Uncertain, Iec61850Driver.MapQuality(1 << 11).Quality);
        Assert.Equal(TagQuality.Uncertain, Iec61850Driver.MapQuality(1 << 12).Quality);

        IList<BacnetValue> Pv(object value) => [new BacnetValue(A_.BACNET_APPLICATION_TAG_REAL, value)];
        IList<BacnetValue> Flags(string bits) =>
            [new BacnetValue(A_.BACNET_APPLICATION_TAG_BIT_STRING, BacnetBitString.Parse(bits))];
        Assert.Equal(TagQuality.Good, BacnetDriver.Map(Pv(1f), Flags("1000")).Quality);
        Assert.Equal(TagQuality.Bad, BacnetDriver.Map(Pv(1f), Flags("0100")).Quality);
        Assert.Equal(TagQuality.Uncertain, BacnetDriver.Map(Pv(1f), Flags("0010")).Quality);
        Assert.Equal(TagQuality.Uncertain, BacnetDriver.Map(Pv(1f), Flags("0001")).Quality);
        Assert.Equal(TagQuality.Bad,
            BacnetDriver.Map([new BacnetValue(A_.BACNET_APPLICATION_TAG_NULL, null)], null).Quality);
    }

    [Fact]
    public void EveryProtocolSampleFixtureQualityLabelIsAValidTagQuality()
    {
        var labels = new HashSet<string>(StringComparer.Ordinal);
        var count = 0;
        foreach (var file in ProtocolSamples.Files())
        {
            using var document = ProtocolSamples.Load(Path.GetFileName(file));
            CollectQualityLabels(document.RootElement, labels, ref count);
        }

        Assert.True(count > 0);
        Assert.All(labels, label => Assert.True(Enum.TryParse<TagQuality>(label, ignoreCase: false, out _), label));
        Assert.Equal(
            new[] { "Bad", "CommFailure", "Good", "Uncertain" },
            labels.OrderBy(x => x, StringComparer.Ordinal).ToArray());
    }

    private static void CollectQualityLabels(JsonElement element, HashSet<string> labels, ref int count)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (property.NameEquals("quality") && property.Value.ValueKind == JsonValueKind.String)
                {
                    labels.Add(property.Value.GetString()!);
                    count++;
                }
                CollectQualityLabels(property.Value, labels, ref count);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
                CollectQualityLabels(item, labels, ref count);
        }
    }
}
