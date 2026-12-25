using Scada.Core.Entities;
using Scada.Server.Traceability.Dtos;
using Scada.Server.Traceability.Validators;

namespace Scada.Server.Tests.DomainRules;

public sealed class TraceabilityRulesTests
{
    private static TraceabilityManualRecordRequest Valid() => new(
        " SN-001 ", 1, 1_700_000_000_000, [new TraceabilityValue("温度", 10, 25.4, "℃", TraceabilityOutcome.Passed)],
        TraceabilityOutcome.Passed, "Manual", "现场补录");

    [Fact]
    public void ValidManualRecordPassesWithoutHttp()
    {
        Assert.Null(TraceabilityRules.ValidateManual(Valid()));
    }

    [Fact]
    public void ManualRecordRejectsMissingReasonInvalidSourceAndBadValues()
    {
        Assert.Contains("原因", TraceabilityRules.ValidateManual(Valid() with { Reason = " " }));
        Assert.Contains("来源", TraceabilityRules.ValidateManual(Valid() with { Source = "Unknown" }));
        Assert.Contains("时间", TraceabilityRules.ValidateManual(Valid() with { Ts = 0 }));
        Assert.Contains("采集值", TraceabilityRules.ValidateManual(Valid() with
        {
            Values = [new TraceabilityValue("温度", 10, double.NaN, "℃")]
        }));
        Assert.Contains("SN", TraceabilityRules.ValidateManual(Valid() with { Sn = "" }));
    }
}
