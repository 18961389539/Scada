using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Scada.Core.Entities;
using Scada.Server.Auth;
using Scada.Server.External;
using Scada.Server.External.Rest;

namespace Scada.Server.Tests;

/// <summary>
/// 浏览器会话安全契约：内存短期 Access Token + HttpOnly/Secure/SameSite Refresh Cookie +
/// 写操作 CSRF 双重提交 + 刷新令牌单轮换与重用检测；外部 REST 的独立 Bearer/API Key 不受影响。
/// </summary>
public sealed class BrowserSessionSecurityTests : IAsyncLifetime
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "scada-browser-session-" + Guid.NewGuid().ToString("N"));
    private WebApplicationFactory<Program> _factory = null!;

    public Task InitializeAsync()
    {
        Directory.CreateDirectory(_root);
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("Scada:ConfigDbPath", Path.Combine(_root, "config.db"));
            builder.UseSetting("Scada:RuntimeDbPath", Path.Combine(_root, "runtime.db"));
            builder.UseSetting("Scada:HistoryRoot", Path.Combine(_root, "history"));
            builder.UseSetting("Scada:BackupRoot", Path.Combine(_root, "backups"));
            builder.UseSetting("Scada:DiagnosticsRoot", Path.Combine(_root, "diag"));
            builder.UseSetting("Scada:ReportsRoot", Path.Combine(_root, "reports"));
            builder.UseSetting("Scada:ReportSchedulerEnabled", "false");
            builder.UseSetting("Scada:SeedDemoData", "false");
            builder.UseSetting("Scada:FullBackupIntervalHours", "0");
            builder.UseSetting("Scada:RequirePasswordChangeOnFirstLogin", "false");
            builder.UseSetting("Jwt:Key", "browser-session-tests-signing-key-0123456789");
        });
        _ = _factory.Server;
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _factory.DisposeAsync();
        TestSqlite.TryDeleteDirectory(_root);
    }

    private HttpClient Client(bool handleCookies = true) => _factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = handleCookies });

    private static async Task<JsonElement> LoginAsync(HttpClient client, string password = "admin123", bool desktop = false)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login")
        {
            Content = JsonContent.Create(new { userName = "admin", password })
        };
        if (desktop) request.Headers.Add("X-Scada-Client", "desktop");
        var response = await client.SendAsync(request);
        Assert.True(response.IsSuccessStatusCode, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static string? CookieValue(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues("Set-Cookie", out var values)
            ? values.SelectMany(v => v.Split(',', StringSplitOptions.TrimEntries))
                .FirstOrDefault(v => v.StartsWith(name + "=", StringComparison.Ordinal))?
                .Split(';', 2)[0].Split('=', 2)[1]
            : null;

    [Fact]
    public async Task BrowserLoginIssuesShortAccessTokenAndHardenedCookies()
    {
        using var client = Client();
        var before = DateTimeOffset.UtcNow;
        using var response = await client.PostAsJsonAsync("/api/auth/login", new { userName = "admin", password = "admin123" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var session = await response.Content.ReadFromJsonAsync<JsonElement>();
        var expires = session.GetProperty("expiresAt").GetDateTimeOffset();
        Assert.InRange((expires - before).TotalMinutes, 14, 16);
        var csrf = session.GetProperty("csrfToken").GetString();
        Assert.False(string.IsNullOrWhiteSpace(csrf));

        var setCookies = response.Headers.GetValues("Set-Cookie").ToArray();
        var refresh = Assert.Single(setCookies, x => x.StartsWith(RefreshTokenStore.CookieName + "=", StringComparison.Ordinal));
        Assert.Contains("httponly", refresh, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", refresh, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/api/auth", refresh, StringComparison.OrdinalIgnoreCase);
        var csrfCookie = Assert.Single(setCookies, x => x.StartsWith(RefreshTokenStore.CsrfCookieName + "=", StringComparison.Ordinal));
        Assert.Contains("samesite=strict", csrfCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(csrf!, csrfCookie, StringComparison.Ordinal);
        Assert.DoesNotContain("httponly", csrfCookie, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DesktopNativeLoginKeepsLongLivedBearerAndNoBrowserCookies()
    {
        using var client = Client();
        var before = DateTimeOffset.UtcNow;
        var session = await LoginAsync(client, desktop: true);
        Assert.InRange((session.GetProperty("expiresAt").GetDateTimeOffset() - before).TotalHours, 7.5, 8.5);
        Assert.False(session.TryGetProperty("csrfToken", out _));
    }

    [Fact]
    public async Task RefreshRotatesCookiesAndRevokesPreviousAccessToken()
    {
        using var client = Client();
        var login = await LoginAsync(client);
        var firstToken = login.GetProperty("token").GetString()!;
        var firstCsrf = login.GetProperty("csrfToken").GetString()!;
        using var firstRefresh = await client.PostAsync("/api/auth/refresh", null);
        Assert.Equal(HttpStatusCode.Forbidden, firstRefresh.StatusCode); // 缺少 CSRF 头

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/refresh");
        request.Headers.Add(RefreshTokenStore.CsrfHeaderName, firstCsrf);
        using var refreshed = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);
        var payload = await refreshed.Content.ReadFromJsonAsync<JsonElement>();
        var secondToken = payload.GetProperty("token").GetString()!;
        var secondCsrf = payload.GetProperty("csrfToken").GetString()!;
        Assert.NotEqual(firstToken, secondToken);
        Assert.NotEqual(firstCsrf, secondCsrf);
        Assert.NotNull(CookieValue(refreshed, RefreshTokenStore.CookieName));
        Assert.Contains(secondCsrf, CookieValue(refreshed, RefreshTokenStore.CsrfCookieName));

        using var old = Client(handleCookies: false);
        old.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", firstToken);
        Assert.Equal(HttpStatusCode.Unauthorized, (await old.GetAsync("/api/auth/me")).StatusCode);
        using var current = Client(handleCookies: false);
        current.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", secondToken);
        Assert.Equal(HttpStatusCode.OK, (await current.GetAsync("/api/auth/me")).StatusCode);
    }

    [Fact]
    public async Task RefreshCookieReuseRevokesTheWholeFamily()
    {
        using var client = Client();
        // 抓下第一枚 Refresh Cookie，用于模拟被窃取的旧副本重放。
        using var loginResponse = await client.PostAsJsonAsync("/api/auth/login", new { userName = "admin", password = "admin123" });
        Assert.Equal(HttpStatusCode.OK, loginResponse.StatusCode);
        var login = await loginResponse.Content.ReadFromJsonAsync<JsonElement>();
        var firstCsrf = login.GetProperty("csrfToken").GetString()!;
        var stolenRefresh = CookieValue(loginResponse, RefreshTokenStore.CookieName)!;
        Assert.False(string.IsNullOrWhiteSpace(stolenRefresh));

        using var first = new HttpRequestMessage(HttpMethod.Post, "/api/auth/refresh");
        first.Headers.Add(RefreshTokenStore.CsrfHeaderName, firstCsrf);
        using var rotated = await client.SendAsync(first);
        Assert.Equal(HttpStatusCode.OK, rotated.StatusCode);
        var payload = await rotated.Content.ReadFromJsonAsync<JsonElement>();
        var currentToken = payload.GetProperty("token").GetString()!;
        var currentCsrf = payload.GetProperty("csrfToken").GetString()!;
        var rotatedRefresh = CookieValue(rotated, RefreshTokenStore.CookieName)!;

        // 重放轮换前的旧 Refresh Cookie：检测到重用后整族吊销，连最新令牌一并失效。
        using var replay = Client(handleCookies: false);
        replay.DefaultRequestHeaders.Add("Cookie", $"{RefreshTokenStore.CookieName}={stolenRefresh}; {RefreshTokenStore.CsrfCookieName}={firstCsrf}");
        replay.DefaultRequestHeaders.Add(RefreshTokenStore.CsrfHeaderName, firstCsrf);
        Assert.Equal(HttpStatusCode.Unauthorized, (await replay.PostAsync("/api/auth/refresh", null)).StatusCode);

        using var current = Client(handleCookies: false);
        current.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", currentToken);
        Assert.Equal(HttpStatusCode.Unauthorized, (await current.GetAsync("/api/auth/me")).StatusCode);
        using var newestRefresh = Client(handleCookies: false);
        newestRefresh.DefaultRequestHeaders.Add("Cookie", $"{RefreshTokenStore.CookieName}={rotatedRefresh}; {RefreshTokenStore.CsrfCookieName}={currentCsrf}");
        newestRefresh.DefaultRequestHeaders.Add(RefreshTokenStore.CsrfHeaderName, currentCsrf);
        Assert.Equal(HttpStatusCode.Unauthorized, (await newestRefresh.PostAsync("/api/auth/refresh", null)).StatusCode);
    }

    [Fact]
    public async Task WritesRequireCsrfWhenBrowserCookiesPresentAndExternalApiKeyIsExempt()
    {
        using var client = Client();
        var login = await LoginAsync(client);
        var token = login.GetProperty("token").GetString()!;
        var csrf = login.GetProperty("csrfToken").GetString()!;

        // 浏览器 Cookie 在场，写操作缺 CSRF 头或跨来源 Origin 一律 403。
        using var missing = new HttpRequestMessage(HttpMethod.Put, "/api/auth/me/locale")
        {
            Content = JsonContent.Create(new { locale = "en-US" })
        };
        missing.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(missing)).StatusCode);

        using var badOrigin = new HttpRequestMessage(HttpMethod.Put, "/api/auth/me/locale")
        {
            Content = JsonContent.Create(new { locale = "en-US" })
        };
        badOrigin.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        badOrigin.Headers.Add(RefreshTokenStore.CsrfHeaderName, csrf);
        badOrigin.Headers.Add("Origin", "https://evil.example");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(badOrigin)).StatusCode);

        using var valid = new HttpRequestMessage(HttpMethod.Put, "/api/auth/me/locale")
        {
            Content = JsonContent.Create(new { locale = "en-US" })
        };
        valid.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        valid.Headers.Add(RefreshTokenStore.CsrfHeaderName, csrf);
        Assert.Equal(HttpStatusCode.NoContent, (await client.SendAsync(valid)).StatusCode);

        // 外部 REST 保持独立 Bearer/API Key 机制，不要求浏览器 CSRF Cookie。
        var keys = _factory.Services.GetRequiredService<ExternalApiKeyService>();
        var apiKey = await keys.CreateAsync("browser-csrf-exempt", ExternalApiScope.ReadTags, null, null, null, "test", CancellationToken.None);
        using var external = Client(handleCookies: false);
        external.DefaultRequestHeaders.Add("X-Api-Key", apiKey.Secret);
        Assert.Equal(HttpStatusCode.OK, (await external.GetAsync("/api/v1/health")).StatusCode);
    }

    [Fact]
    public async Task LogoutClearsRefreshCookieAndRevokesTheFamily()
    {
        using var client = Client();
        var login = await LoginAsync(client);
        var token = login.GetProperty("token").GetString()!;
        var csrf = login.GetProperty("csrfToken").GetString()!;

        using var logout = new HttpRequestMessage(HttpMethod.Post, "/api/auth/logout");
        logout.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        logout.Headers.Add(RefreshTokenStore.CsrfHeaderName, csrf);
        using var response = await client.SendAsync(logout);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Contains(RefreshTokenStore.CookieName + "=", string.Join(";", response.Headers.GetValues("Set-Cookie")));

        using var renew = new HttpRequestMessage(HttpMethod.Post, "/api/auth/refresh");
        renew.Headers.Add(RefreshTokenStore.CsrfHeaderName, csrf);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(renew)).StatusCode);
    }

    [Fact]
    public async Task RequireSecureCookiesMarksCookiesSecureEvenOnPlainHttp()
    {
        using var factory = _factory.WithWebHostBuilder(builder => builder.UseSetting("Jwt:RequireSecureCookies", "true"));
        using var secureClient = factory.CreateClient();
        using var response = await secureClient.PostAsJsonAsync("/api/auth/login", new { userName = "admin", password = "admin123" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var cookies = response.Headers.GetValues("Set-Cookie").ToArray();
        Assert.Contains("secure", Assert.Single(cookies, x => x.StartsWith(RefreshTokenStore.CookieName + "=", StringComparison.Ordinal)), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", Assert.Single(cookies, x => x.StartsWith(RefreshTokenStore.CsrfCookieName + "=", StringComparison.Ordinal)), StringComparison.OrdinalIgnoreCase);
    }
}
