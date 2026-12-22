namespace Scada.Endurance.Tests;

/// <summary>
/// 档位分类与调试/正式验收区分的单元测试：防止缩短时长的调试运行被误标为正式验收。
/// </summary>
public sealed class EnduranceProfileTests
{
    [Fact]
    public void StandardOfficialScalesUseFullWallClockDurations()
    {
        Assert.Equal(TimeSpan.FromHours(8), EnduranceProfile.Create(EnduranceScale.Small).StandardDuration);
        Assert.Equal(TimeSpan.FromHours(72), EnduranceProfile.Create(EnduranceScale.Medium).StandardDuration);
        Assert.Equal(TimeSpan.FromHours(168), EnduranceProfile.Create(EnduranceScale.Large).StandardDuration);
        foreach (var scale in new[] { EnduranceScale.Small, EnduranceScale.Medium, EnduranceScale.Large })
        {
            var profile = EnduranceProfile.Create(scale);
            Assert.True(profile.FullAcceptance);
            Assert.Equal(EnduranceAcceptanceMode.Official, profile.AcceptanceMode);
            Assert.Equal("正式验收", profile.AcceptanceLabel);
            Assert.Equal(profile.StandardDuration, profile.Duration);
            Assert.Equal("", profile.OverrideSummary);
        }
    }

    [Fact]
    public void RegressionSmokeScaleIsNeverOfficialAcceptance()
    {
        var profile = EnduranceProfile.Create(EnduranceScale.Regression);
        Assert.False(profile.IsOfficialScale);
        Assert.False(profile.FullAcceptance);
        Assert.Equal(EnduranceAcceptanceMode.Regression, profile.AcceptanceMode);
        Assert.Equal("回归冒烟（非正式验收）", profile.AcceptanceLabel);
    }

    [Fact]
    public void ShortenedDurationDebugRunIsNotOfficialAcceptance()
    {
        var profile = EnduranceProfile.Create(EnduranceScale.Small, TimeSpan.FromSeconds(60));
        Assert.True(profile.IsOfficialScale);
        Assert.True(profile.DurationOverridden);
        Assert.True(profile.IsDebugOverride);
        Assert.False(profile.FullAcceptance);
        Assert.Equal(EnduranceAcceptanceMode.Debug, profile.AcceptanceMode);
        Assert.Equal("调试运行（非正式验收）", profile.AcceptanceLabel);
        Assert.Contains("运行时长覆盖为 60.0s", profile.OverrideSummary);
        Assert.Contains("8h", profile.OverrideSummary);
    }

    [Fact]
    public void DurationOverrideEvenAtOrAboveStandardStaysNonOfficialDebug()
    {
        // 只要使用了覆盖参数就不按正式验收处理，避免通过覆盖参数绕过标准窗口。
        var profile = EnduranceProfile.Create(EnduranceScale.Large, TimeSpan.FromHours(168));
        Assert.True(profile.DurationOverridden);
        Assert.False(profile.FullAcceptance);
        Assert.Equal(EnduranceAcceptanceMode.Debug, profile.AcceptanceMode);
    }

    [Fact]
    public void FaultCycleOverrideMarksRunAsDebug()
    {
        var profile = EnduranceProfile.Create(EnduranceScale.Medium, faultCyclesOverride: 1);
        Assert.True(profile.FaultCyclesOverridden);
        Assert.False(profile.FullAcceptance);
        Assert.Equal(EnduranceAcceptanceMode.Debug, profile.AcceptanceMode);
        Assert.Contains("故障注入循环覆盖为 1 次", profile.OverrideSummary);
    }
}