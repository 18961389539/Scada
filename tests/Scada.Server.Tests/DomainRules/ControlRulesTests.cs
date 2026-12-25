using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Server.Control.Dtos;
using Scada.Server.Control.Validators;

namespace Scada.Server.Tests.DomainRules;

public sealed class ControlRulesTests
{
    [Fact]
    public void ModeSwitchRequiresValidModeAndReason()
    {
        Assert.Null(ControlRules.ValidateModeRequest(DeviceControlMode.Local, "现场检修"));
        Assert.Contains("原因", ControlRules.ValidateModeRequest(DeviceControlMode.Local, " "));
        Assert.Contains("模式无效", ControlRules.ValidateModeRequest((DeviceControlMode)999, "检修"));
    }

    [Fact]
    public void PointRulesRejectStringLimitsAndInvertedRange()
    {
        var stringTag = new Tag { Id = 1, Kind = TagKind.Physical, DataType = TagDataType.String, Writable = true };
        var numericTag = new Tag { Id = 2, Kind = TagKind.Physical, DataType = TagDataType.Float, Writable = true };
        var request = new ControlPointRequest(true, false, false, 120, null, null, 0, 100, 10, null, 1000);

        Assert.Contains("字符串", ControlRules.ValidatePointRequest(request, stringTag, _ => true));
        Assert.Null(ControlRules.ValidatePointRequest(request, numericTag, _ => true));

        var inverted = request with { LimitMin = 10, LimitMax = 5 };
        Assert.Contains("下限", ControlRules.ValidatePointRequest(inverted, numericTag, _ => true));
    }

    [Fact]
    public void ExternalWriteDetails_RecognizesExternalAndMcpSources()
    {
        Assert.True(ControlRules.TryReadExternalWrite("""{"origin":"External","source":"外部 TCP"}""", out var origin, out var source));
        Assert.Equal("External", origin);
        Assert.Equal("外部 TCP", source);
        Assert.True(ControlRules.TryReadExternalWrite("""{"origin":"Http","source":"MCP tool"}""", out _, out _));
        Assert.False(ControlRules.TryReadExternalWrite("not-json", out _, out _));
    }
}
