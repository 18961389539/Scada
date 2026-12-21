using Scada.Desktop.Runtime;

namespace Scada.Desktop.Tests;

public sealed class FailoverNavigationTests
{
    private const string Standby = "http://standby.local:5080";
    private const string Primary = "http://primary.local:5080";
    private const string DefaultTarget = "http://primary.local:5080/console";

    [Fact]
    public void PreservesPathQueryAndFragmentAcrossOrigins()
    {
        var next = FailoverNavigation.Resolve(
            "http://standby.local:5080/console/12?monitor=1&tab=alarms#trend-3",
            Standby, Primary, DefaultTarget);
        Assert.Equal("http://primary.local:5080/console/12?monitor=1&tab=alarms#trend-3", next);
    }

    [Fact]
    public void RestoresKioskScreenAndPlaylistViews()
    {
        Assert.Equal("http://primary.local:5080/kiosk/screens/9?monitorOnly=1",
            FailoverNavigation.Resolve("http://standby.local:5080/kiosk/screens/9?monitorOnly=1", Standby, Primary, DefaultTarget));
        Assert.Equal("http://primary.local:5080/kiosk/playlists/4",
            FailoverNavigation.Resolve("http://standby.local:5080/kiosk/playlists/4", Standby, Primary, DefaultTarget));
        Assert.Equal("http://primary.local:5080/workspace?layout=2",
            FailoverNavigation.Resolve("http://standby.local:5080/workspace?layout=2", Standby, Primary, DefaultTarget));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("about:blank")]
    [InlineData("http://standby.local:5080/")]
    [InlineData("http://standby.local:5080")]
    [InlineData("http://standby.local:5080/login")]
    [InlineData("http://standby.local:5080/login?redirect=%2Fconsole%2F12&expired=1")]
    public void FallsBackToDefaultTargetWhenCurrentLocationIsUnusable(string? current)
    {
        Assert.Equal(DefaultTarget, FailoverNavigation.Resolve(current, Standby, Primary, DefaultTarget));
    }

    [Fact]
    public void FallsBackWhenCurrentLocationBelongsToAnotherSite()
    {
        Assert.Equal(DefaultTarget, FailoverNavigation.Resolve(
            "http://other-site.local:5080/console/5?monitor=0", Standby, Primary, DefaultTarget));
    }

    [Fact]
    public void SameOriginIsAcceptedAndReloginWithoutPreviousServerKeepsCurrentPage()
    {
        Assert.Equal("http://standby.local:5080/console/5?tab=alarms",
            FailoverNavigation.Resolve("http://standby.local:5080/console/5?tab=alarms", Standby, Standby, "http://standby.local:5080/console"));

        Assert.Equal("http://primary.local:5080/console/5?x=1",
            FailoverNavigation.Resolve("http://standby.local:5080/console/5?x=1", null, Primary, DefaultTarget));
    }
}