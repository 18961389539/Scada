using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Scada.Server.Tests;

/// <summary>
/// R1-2 回归：内部 API 的版本头（X-Scada-Api-Version）与统一 ProblemDetails 错误体。
/// 统一错误体必须保留旧的 message 字段，前端与既有调用方不需要同步升级。
/// </summary>
public sealed class ApiContractTests : IClassFixture<AuthorizationTests.Site>
{
    private readonly AuthorizationTests.Site _site;
    public ApiContractTests(AuthorizationTests.Site site) => _site = site;

    [Fact]
    public async Task ApiVersionHeaderIsAdvertisedAndUnsupportedVersionIsRejected()
    {
        using var client = _site.CreateClient();

        using var ok = await client.GetAsync("/api/health/live");
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal("1", ok.Headers.GetValues("X-Scada-Api-Version").Single());

        using var acceptedRequest = new HttpRequestMessage(HttpMethod.Get, "/api/health/live");
        acceptedRequest.Headers.Add("X-Scada-Api-Version", "1");
        using var accepted = await client.SendAsync(acceptedRequest);
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);

        using var rejectedRequest = new HttpRequestMessage(HttpMethod.Get, "/api/health/live");
        rejectedRequest.Headers.Add("X-Scada-Api-Version", "99");
        using var rejected = await client.SendAsync(rejectedRequest);
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Equal("application/problem+json", rejected.Content.Headers.ContentType?.MediaType);

        using var body = JsonDocument.Parse(await rejected.Content.ReadAsStringAsync());
        Assert.Equal(400, body.RootElement.GetProperty("status").GetInt32());
        Assert.Equal("unsupported_api_version", body.RootElement.GetProperty("code").GetString());
        Assert.Equal("configuration", body.RootElement.GetProperty("category").GetString());
        Assert.False(string.IsNullOrWhiteSpace(body.RootElement.GetProperty("title").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(body.RootElement.GetProperty("traceId").GetString()));
    }

    [Fact]
    public async Task ValidationErrorUsesProblemDetailsAndKeepsLegacyMessageField()
    {
        using var admin = await _site.ClientAsync("admin");
        using var response = await admin.PostAsJsonAsync("/api/areas", new { name = "" });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(400, body.RootElement.GetProperty("status").GetInt32());
        Assert.Equal("bad_request", body.RootElement.GetProperty("code").GetString());
        Assert.Equal("business", body.RootElement.GetProperty("category").GetString());
        var message = body.RootElement.GetProperty("message").GetString();
        Assert.False(string.IsNullOrWhiteSpace(message));
        Assert.Equal(message, body.RootElement.GetProperty("title").GetString());
        Assert.Equal(message, body.RootElement.GetProperty("detail").GetString());
    }
}