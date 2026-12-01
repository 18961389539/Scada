using Microsoft.AspNetCore.Http;
using Scada.Server.Auth;

namespace Scada.Server.Tests;

public sealed class ClientControlPolicyTests
{
    [Theory]
    [InlineData(EndpointWriteKind.FieldControl, true)]
    [InlineData(EndpointWriteKind.Configuration, false)]
    [InlineData(EndpointWriteKind.ReadOnlyQuery, false)]
    public void IsControlRequest_ReadsEndpointMetadata(EndpointWriteKind kind, bool expected)
    {
        var http = new DefaultHttpContext();
        http.Request.Method = HttpMethods.Post;
        http.SetEndpoint(new Endpoint(_ => Task.CompletedTask, new EndpointMetadataCollection(new EndpointWriteClassification(kind)), "test"));
        Assert.Equal(expected, ClientControlPolicy.IsControlRequest(http));
    }

    [Fact]
    public void IsControlRequest_WithoutEndpoint_IsFalse()
    {
        var http = new DefaultHttpContext();
        http.Request.Method = HttpMethods.Post;
        http.Request.Path = "/api/commands";
        Assert.False(ClientControlPolicy.IsControlRequest(http));
    }

    [Fact]
    public void IsMonitorOnly_ReadsHeader()
    {
        var http = new DefaultHttpContext();
        Assert.False(ClientControlPolicy.IsMonitorOnly(http));
        http.Request.Headers[ClientControlPolicy.MonitorOnlyHeader] = "1";
        Assert.True(ClientControlPolicy.IsMonitorOnly(http));
    }
}
