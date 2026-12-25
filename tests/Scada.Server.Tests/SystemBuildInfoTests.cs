using System.Net;
using System.Net.Http.Json;
using Scada.Core;
using Scada.Server.Licensing;

namespace Scada.Server.Tests;

public sealed class SystemBuildInfoTests : IClassFixture<AuthorizationTests.Site>
{
    private readonly AuthorizationTests.Site _site;

    public SystemBuildInfoTests(AuthorizationTests.Site site)
    {
        _site = site;
    }

    [Fact]
    public async Task BuildInfoEndpointIsAnonymousAndMatchesRuntimeManifest()
    {
        Assert.True(LicenseCapabilityMap.IsAlwaysAllowed("/api/system/build-info"));
        using var anonymous = _site.CreateClient();
        using var response = await anonymous.GetAsync("/api/system/build-info");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("1", response.Headers.GetValues("X-Scada-Api-Version").Single());
        var payload = await response.Content.ReadFromJsonAsync<BuildInfo>();
        Assert.NotNull(payload);
        Assert.Equal(BuildInfo.Current.Product, payload.Product);
        Assert.Equal(BuildInfo.Current.Version, payload.Version);
        Assert.Equal(BuildInfo.Current.Commit, payload.Commit);
        Assert.Equal(BuildInfo.Current.BuildTime, payload.BuildTime);
        Assert.Equal(BuildInfo.Current.Schema.Config, payload.Schema.Config);
        Assert.Equal(BuildInfo.Current.Schema.Runtime, payload.Schema.Runtime);
        Assert.Equal(BuildInfo.Current.Schema.History, payload.Schema.History);
    }
}
