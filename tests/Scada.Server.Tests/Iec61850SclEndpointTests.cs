using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Scada.Core.Protocols;

namespace Scada.Server.Tests;

public sealed class Iec61850SclEndpointTests(AuthorizationTests.Site site) : IClassFixture<AuthorizationTests.Site>
{
    private const string Sample = """
        <?xml version="1.0" encoding="UTF-8"?>
        <SCL xmlns="http://www.iec.ch/61850/2003/SCL">
          <IED name="IED1"><AccessPoint name="S1"><Server><LDevice inst="LD0">
            <LN lnClass="MMXU" inst="1" lnType="MMXU1"/>
          </LDevice></Server></AccessPoint></IED>
          <DataTypeTemplates>
            <LNodeType id="MMXU1" lnClass="MMXU"><DO name="TotW" type="MV"/></LNodeType>
            <DOType id="MV" cdc="MV"><DA name="mag" bType="Struct" type="AnalogueValue" fc="MX"/></DOType>
            <DAType id="AnalogueValue"><BDA name="f" bType="FLOAT32"/></DAType>
          </DataTypeTemplates>
        </SCL>
        """;

    [Fact]
    public async Task ParseDeclaresTheBodyLimitAndReturnsTheTruncationCount()
    {
        var endpoints = site.Services.GetRequiredService<EndpointDataSource>().Endpoints;
        var endpoint = Assert.Single(endpoints.OfType<RouteEndpoint>(), item => item.RoutePattern.RawText == "/api/protocols/iec61850/scl/parse");
        var limit = endpoint.Metadata.GetMetadata<IRequestSizeLimitMetadata>();
        Assert.NotNull(limit);
        Assert.Equal(Iec61850Scl.MaxRequestBytes, limit!.MaxRequestBodySize);

        using var anonymous = site.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsync("/api/protocols/iec61850/scl/parse", new StringContent(Sample, Encoding.UTF8, "application/xml"))).StatusCode);

        var admin = await site.ClientAsync("admin");
        var response = await admin.PostAsync("/api/protocols/iec61850/scl/parse", new StringContent(Sample, Encoding.UTF8, "application/xml"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, body.GetProperty("truncated").GetInt32());
        Assert.Contains("IED1LD0/MMXU1.MX.TotW.mag.f", body.GetProperty("attributes").EnumerateArray().Select(item => item.GetProperty("nodeId").GetString()));
    }

    [Fact]
    public async Task MalformedDtdAndDuplicateIedAreRejectedAsValidationErrors()
    {
        var admin = await site.ClientAsync("admin");
        var badDocuments = new[]
        {
            """<?xml version="1.0"?><!DOCTYPE SCL [<!ENTITY xxe SYSTEM "file:///c:/windows/win.ini">]><SCL><IED name="IED1">&xxe;</IED></SCL>""",
            "<SCL><IED name=\"IED1\"></SCL>",
            "<SCL><IED name=\"IED1\"/><IED name=\"ied1\"/></SCL>"
        };
        foreach (var xml in badDocuments)
        {
            var response = await admin.PostAsync("/api/protocols/iec61850/scl/parse", new StringContent(xml, Encoding.UTF8, "application/xml"));
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            var payload = await response.Content.ReadAsStringAsync();
            Assert.Contains("scl.parse.failed", payload);
        }
    }
}
