using Scada.Core.Entities;
using Scada.Server.Quality.Validators;

namespace Scada.Server.Tests.DomainRules;

public sealed class QualityInspectionRulesTests
{
    [Theory]
    [InlineData(10.0, 10.0, -0.5, 0.5, true)]
    [InlineData(10.5, 10.0, -0.5, 0.5, true)]
    [InlineData(10.51, 10.0, -0.5, 0.5, false)]
    [InlineData(9.49, 10.0, -0.5, 0.5, false)]
    [InlineData(100.0, null, null, null, true)]
    public void InTolerance_RespectsInclusiveBoundaries(double measured, double? nominal, double? lower, double? upper, bool expected) =>
        Assert.Equal(expected, QualityInspectionRules.InTolerance(measured, nominal, lower, upper));

    [Fact]
    public void RequiredItemWithoutMeasurementIsNotPassed()
    {
        Assert.False(QualityInspectionRules.EvaluateItem(required: true, measured: null, nominal: 10, lower: -1, upper: 1));
        Assert.True(QualityInspectionRules.EvaluateItem(required: false, measured: null, nominal: 10, lower: -1, upper: 1));
    }

    [Theory]
    [InlineData("", "必须填写修订或删除原因")]
    [InlineData("   ", "必须填写修订或删除原因")]
    [InlineData(" 原因 ", null)]
    public void RequireReason_TrimsAndValidates(string? reason, string? expected) =>
        Assert.Equal(expected, QualityInspectionRules.RequireReason(reason));

    [Fact]
    public void LengthLimit_IsEnforcedForReason()
    {
        Assert.NotNull(QualityInspectionRules.RequireReason(new string('a', 501)));
        Assert.Null(QualityInspectionRules.RequireReason(new string('a', 500)));
    }

    [Fact]
    public void FinalStatus_PrefersOpenDispositionThenScrapThenLatestResult()
    {
        var open = new QualityDisposition { Status = QualityDispositionStatus.Pending };
        Assert.Equal("Pending", QualityInspectionRules.ResolveFinalStatus([open], QualityResult.Passed));

        var scrap = new QualityDisposition { Status = QualityDispositionStatus.Closed, Method = QualityDispositionMethod.Scrap };
        Assert.Equal("Rejected", QualityInspectionRules.ResolveFinalStatus([scrap], QualityResult.Passed));

        var rework = new QualityDisposition { Status = QualityDispositionStatus.Closed, Method = QualityDispositionMethod.Rework };
        Assert.Equal("Released", QualityInspectionRules.ResolveFinalStatus([rework], QualityResult.Passed));
        Assert.Equal("Pending", QualityInspectionRules.ResolveFinalStatus([rework], QualityResult.Failed));
    }
}
