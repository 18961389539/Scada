using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Protocols;

namespace Scada.Core.Tests;

public class Dnp3SpecTests
{
    private static Tag Tag(string node, TagDataType type, bool writable = false) => new()
    {
        Name = "t", Area = TagArea.Address, NodeId = node, DataType = type, Writable = writable
    };

    [Fact]
    public void AddressParseAndValidation()
    {
        Assert.True(Dnp3Address.TryParse("BI:3", out var bi, out _));
        Assert.Equal(Dnp3ObjectKind.BinaryInput, bi.Kind);
        Assert.Equal(3, bi.Index);
        Assert.Null(bi.Command);

        Assert.True(Dnp3Address.TryParse("AO:2;cmd=AO", out var ao, out _));
        Assert.Equal(Dnp3ObjectKind.AnalogOutput, ao.Kind);
        Assert.Equal(Dnp3Command.AnalogOutput, ao.Command);

        Assert.True(Dnp3Address.TryParse("bo:1;cmd=crob", out var bo, out _));
        Assert.Equal(Dnp3Command.Crob, bo.Command);

        Assert.False(Dnp3Address.TryParse("M_SP:1", out _, out var error));
        Assert.Contains("BI|AI|BO|AO", error);
        Assert.False(Dnp3Address.TryParse("BI:65536", out _, out _));
        Assert.False(Dnp3Address.TryParse("BO:1;cmd=XX", out _, out _));
        Assert.False(Dnp3Address.TryParse("BI:0;foo=1", out _, out _));

        var spec = new Dnp3Spec();
        Assert.Null(spec.ValidateTag(Tag("BI:3", TagDataType.Bool), null));
        Assert.Contains("Bool", spec.ValidateTag(Tag("BI:3", TagDataType.Float), null));
        Assert.Contains("cmd", spec.ValidateTag(Tag("BO:1", TagDataType.Bool, writable: true), null));
        Assert.Contains("可写", spec.ValidateTag(Tag("BO:1;cmd=CROB", TagDataType.Bool), null));
        Assert.Null(spec.ValidateTag(Tag("BO:1;cmd=CROB", TagDataType.Bool, writable: true), null));
        Assert.Contains("Bool", spec.ValidateTag(Tag("AO:2;cmd=AO", TagDataType.Bool, writable: true), null));
        Assert.Null(spec.ValidateTag(Tag("AI:10", TagDataType.Float), null));
        Assert.Contains("CROB", spec.ValidateTag(Tag("AI:1;cmd=CROB", TagDataType.Float, writable: true), null));
    }

    [Fact]
    public void DeviceOptionsValidation()
    {
        var spec = new Dnp3Spec();
        var device = new Device { Name = "rtu", Protocol = ProtocolType.Dnp3, Host = "127.0.0.1", Port = 20000 };
        Assert.Null(spec.ValidateDevice(device));
        device.ProtocolOptions = "{\"localAddress\":-1}";
        Assert.Contains("主站地址", spec.ValidateDevice(device));
        device.ProtocolOptions = "{\"eventIntervalSec\":86401}";
        Assert.Contains("轮询周期", spec.ValidateDevice(device));
    }

    [Fact]
    public void QualityMapsFlagsToTagQualityAndChineseDetail()
    {
        Assert.Equal((TagQuality.Good, (string?)null), Dnp3Quality.FromFlags(Dnp3Quality.Online, analog: false));
        Assert.Equal((TagQuality.CommFailure, "通信中断"), Dnp3Quality.FromFlags(Dnp3Quality.Online | Dnp3Quality.CommLost, false));
        Assert.Equal((TagQuality.Bad, "品质未在线"), Dnp3Quality.FromFlags(0, false));
        Assert.Equal((TagQuality.Uncertain, "装置重启"), Dnp3Quality.FromFlags(Dnp3Quality.Online | Dnp3Quality.Restart, false));
        Assert.Equal((TagQuality.Uncertain, "越限"), Dnp3Quality.FromFlags(Dnp3Quality.Online | Dnp3Quality.OverRange, analog: true));
        Assert.Equal((TagQuality.Uncertain, "基准错误"), Dnp3Quality.FromFlags(Dnp3Quality.Online | Dnp3Quality.ReferenceErr, analog: true));
        Assert.Equal((TagQuality.Uncertain, "远方强制"), Dnp3Quality.FromFlags(Dnp3Quality.Online | Dnp3Quality.RemoteForced, false));
        Assert.Equal((TagQuality.Uncertain, "就地强制"), Dnp3Quality.FromFlags(Dnp3Quality.Online | Dnp3Quality.LocalForced, false));
        Assert.Equal(1, Dnp3Quality.BinaryValue(Dnp3Quality.Online | Dnp3Quality.BinaryState));
        Assert.Equal(0, Dnp3Quality.BinaryValue(Dnp3Quality.Online));
    }
}
