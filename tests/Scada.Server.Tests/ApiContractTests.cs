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
        Assert.False(body.RootElement.GetProperty("retryable").GetBoolean());
        Assert.Equal(JsonValueKind.Object, body.RootElement.GetProperty("details").ValueKind);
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
        Assert.False(body.RootElement.GetProperty("retryable").GetBoolean());
        Assert.Equal(JsonValueKind.Object, body.RootElement.GetProperty("details").ValueKind);
        var headerTrace = response.Headers.GetValues("X-Trace-Id").Single();
        Assert.Equal(headerTrace, body.RootElement.GetProperty("traceId").GetString());
    }

    [Fact]
    public async Task EmptyEndpointErrorsAndUnmatchedRoutesAreNormalized()
    {
        using var admin = await _site.ClientAsync("admin");
        using (var missing = await admin.GetAsync("/api/devices/99999999"))
        {
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
            var headerTrace = missing.Headers.GetValues("X-Trace-Id").Single();
            using var body = JsonDocument.Parse(await missing.Content.ReadAsStringAsync());
            Assert.Equal("not_found", body.RootElement.GetProperty("code").GetString());
            Assert.Equal("business", body.RootElement.GetProperty("category").GetString());
            Assert.False(body.RootElement.GetProperty("retryable").GetBoolean());
            Assert.Equal(JsonValueKind.Object, body.RootElement.GetProperty("details").ValueKind);
            Assert.Equal(headerTrace, body.RootElement.GetProperty("traceId").GetString());
        }

        using (var route = await admin.GetAsync("/api/p1-2-route-that-does-not-exist"))
        {
            Assert.Equal(HttpStatusCode.NotFound, route.StatusCode);
            using var body = JsonDocument.Parse(await route.Content.ReadAsStringAsync());
            Assert.Equal("route_not_found", body.RootElement.GetProperty("code").GetString());
            Assert.Equal("/api/p1-2-route-that-does-not-exist", body.RootElement.GetProperty("details").GetProperty("path").GetString());
        }

        using var op = await _site.ClientAsync("opA");
        using (var forbidden = await op.PostAsJsonAsync("/api/tags", _site.TagBody(_site.DeviceA, "越权")))
        {
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
            using var body = JsonDocument.Parse(await forbidden.Content.ReadAsStringAsync());
            Assert.Equal("forbidden", body.RootElement.GetProperty("code").GetString());
            Assert.False(body.RootElement.GetProperty("retryable").GetBoolean());
            Assert.Equal("Configure", body.RootElement.GetProperty("details").GetProperty("permission").GetString());
        }

        using var anonymous = _site.CreateClient();
        using (var unauthorized = await anonymous.GetAsync("/api/tags"))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
            using var body = JsonDocument.Parse(await unauthorized.Content.ReadAsStringAsync());
            Assert.Equal("unauthorized", body.RootElement.GetProperty("code").GetString());
            Assert.False(body.RootElement.GetProperty("retryable").GetBoolean());
        }
    }

    [Fact]
    public async Task InvalidLoginUsesStableCodeInsteadOfTextContract()
    {
        using var anonymous = _site.CreateClient();
        using var response = await anonymous.PostAsJsonAsync("/api/auth/login", new { userName = "admin", password = "wrong-password" });
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("invalid_credentials", body.RootElement.GetProperty("code").GetString());
        Assert.Equal("business", body.RootElement.GetProperty("category").GetString());
        Assert.False(body.RootElement.GetProperty("retryable").GetBoolean());
    }
}
