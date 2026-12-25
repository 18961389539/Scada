using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Engine.Oee;
using Scada.Server.Oee.Dtos;
using Scada.Server.Oee.Validators;

namespace Scada.Server.Tests.DomainRules;

public sealed class OeeRulesTests
{
    [Fact]
    public void LineRequiresNameAndCapacity()
    {
        var valid = new ProductionLineRequest("L1", 1, null, null, null, null, null, null, null, 1.0, null, null, true);
        Assert.Null(OeeRules.ValidateLine(valid));
        Assert.Contains("名称", OeeRules.ValidateLine(valid with { Name = " " }));
        Assert.Contains("节拍", OeeRules.ValidateLine(valid with { IdealCycleSec = 0, RatedUnitsPerHour = null }));
        Assert.Contains("计数器", OeeRules.ValidateLine(valid with { CounterModulus = 1 }));
    }

    [Fact]
    public void ConfirmedDowntimeRequiresReasonAndPositiveRange()
    {
        var request = new DowntimeEventRequest(1, 1000, 2000, null, LineState.Stopped, null, Confirmed: true);
        Assert.Equal(OeeRules.ConfirmedReasonRequired, OeeRules.RequireConfirmedReason(request));
        Assert.Null(OeeRules.RequireConfirmedReason(request with { ReasonId = 2 }));
        Assert.Null(OeeRules.RequireConfirmedReason(request with { Confirmed = false }));
        Assert.NotNull(OeeRules.ValidateDowntimeTime(2000, 2000));
        Assert.Null(OeeRules.ValidateDowntimeTime(2000, null));
    }

    [Fact]
    public void QueryRangeCannotExceed366Days()
    {
        var now = 1_000_000_000L;
        Assert.Null(OeeRules.ValidateDowntimeQuery(now - OeeRules.MaxRangeMs, now));
        Assert.Contains("366", OeeRules.ValidateDowntimeQuery(now - OeeRules.MaxRangeMs - 1, now));
        Assert.NotNull(OeeRules.ValidateDowntimeQuery(now, now));
    }

    [Fact]
    public void CountCorrectionValidationRequiresReasonAndEndAfterStart()
    {
        var valid = new CountCorrectionRequest(1, null, 100, 200, 1, 0, 0, "盘点差异");
        Assert.Null(OeeRules.ValidateCountCorrection(valid));
        Assert.NotNull(OeeRules.ValidateCountCorrection(valid with { PeriodTo = 100 }));
        Assert.NotNull(OeeRules.ValidateCountCorrection(valid with { Reason = " " }));
    }
}
