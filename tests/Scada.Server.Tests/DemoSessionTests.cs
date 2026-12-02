using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Scada.Data;

namespace Scada.Server.Tests;

/// <summary>
/// DemoMode 下的免登录入口：只在显式打开演示模式时签发默认管理员会话，
/// 并且不会开启全局的“首登必须改密”开关。
/// </summary>
public sealed class DemoSessionTests
{
    [Fact]
    public async Task DemoSessionIsNotFoundWhenDemoModeIsOff()
    {
        await using var site = await Site.StartAsync(demoMode: false);
        using var client = site.CreateClient();
        using var response = await client.PostAsync("/api/auth/demo-session", content: null);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task DemoModeSeedsAdminWithoutForcedPasswordChange()
    {
        await using var site = await Site.StartAsync(demoMode: true, requirePasswordChange: true);
        using var client = site.CreateClient();
        using var login = await client.PostAsJsonAsync("/api/auth/login", new { userName = "admin", password = "admin123" });
        Assert.True(login.IsSuccessStatusCode, await login.Content.ReadAsStringAsync());
        var session = await login.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(session.GetProperty("user").GetProperty("mustChangePassword").GetBoolean());
        var token = session.GetProperty("token").GetString()!;

        using var authorized = site.CreateClient();
        authorized.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(HttpStatusCode.OK, (await authorized.GetAsync("/api/tags")).StatusCode);
    }

    [Fact]
    public async Task DemoSessionIssuesAdminSessionWithoutPassword()
    {
        await using var site = await Site.StartAsync(demoMode: true, requirePasswordChange: true);
        using var client = site.CreateClient();
        using var response = await client.PostAsync("/api/auth/demo-session", content: null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var session = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(string.IsNullOrWhiteSpace(session.GetProperty("token").GetString()));
        var user = session.GetProperty("user");
        Assert.Equal("admin", user.GetProperty("userName").GetString());
        Assert.Equal("Admin", user.GetProperty("role").GetString());
        Assert.False(user.GetProperty("mustChangePassword").GetBoolean());

        using var authorized = site.CreateClient();
        authorized.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.GetProperty("token").GetString());
        Assert.Equal(HttpStatusCode.OK, (await authorized.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await authorized.GetAsync("/api/tags")).StatusCode);
    }

    [Fact]
    public async Task DemoModeStartupClearsExistingAdminPasswordChangeFlag()
    {
        var root = Path.Combine(Path.GetTempPath(), "scada-demo-relax-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using (var prepared = await Site.StartAsync(demoMode: false, requirePasswordChange: true, root: root))
            {
                using var login = await prepared.CreateClient().PostAsJsonAsync("/api/auth/login", new { userName = "admin", password = "admin123" });
                var session = await login.Content.ReadFromJsonAsync<JsonElement>();
                Assert.True(session.GetProperty("user").GetProperty("mustChangePassword").GetBoolean());
            }

            await using var site = await Site.StartAsync(demoMode: true, requirePasswordChange: true, root: root);
            using var response = await site.CreateClient().PostAsync("/api/auth/demo-session", content: null);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var demo = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.False(demo.GetProperty("user").GetProperty("mustChangePassword").GetBoolean());

            using var authorized = site.CreateClient();
            authorized.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", demo.GetProperty("token").GetString());
            Assert.Equal(HttpStatusCode.OK, (await authorized.GetAsync("/api/tags")).StatusCode);
        }
        finally
        {
            TestSqlite.TryDeleteDirectory(root);
        }
    }

    private sealed class Site : IAsyncDisposable
    {
        private readonly string _root;
        private readonly bool _ownsRoot;
        private readonly WebApplicationFactory<Program> _factory;

        private Site(string root, bool ownsRoot, WebApplicationFactory<Program> factory)
        {
            _root = root;
            _ownsRoot = ownsRoot;
            _factory = factory;
        }

        public static async Task<Site> StartAsync(bool demoMode, bool requirePasswordChange = true, string? root = null)
        {
            var ownsRoot = root is null;
            root ??= Path.Combine(Path.GetTempPath(), "scada-demo-session-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.UseSetting("Scada:ConfigDbPath", Path.Combine(root, "config.db"));
                builder.UseSetting("Scada:HistoryRoot", Path.Combine(root, "history"));
                builder.UseSetting("Scada:BackupRoot", Path.Combine(root, "backups"));
                builder.UseSetting("Scada:DiagnosticsRoot", Path.Combine(root, "diag"));
                builder.UseSetting("Scada:ReportsRoot", Path.Combine(root, "reports"));
                builder.UseSetting("Scada:ReportSchedulerEnabled", "false");
                builder.UseSetting("Scada:SeedDemoData", "false");
                builder.UseSetting("Scada:DemoMode", demoMode ? "true" : "false");
                builder.UseSetting("Scada:RequirePasswordChangeOnFirstLogin", requirePasswordChange ? "true" : "false");
                builder.UseSetting("Scada:FullBackupIntervalHours", "0");
                builder.UseSetting("Jwt:Key", "demo-session-tests-signing-key-0123456789abcd");
            });
            _ = factory.Server;
            await Task.CompletedTask;
            return new Site(root, ownsRoot, factory);
        }

        public HttpClient CreateClient() => _factory.CreateClient();

        public async ValueTask DisposeAsync()
        {
            await _factory.DisposeAsync();
            TestSqlite.ClearPools(_root);
            if (_ownsRoot) TestSqlite.TryDeleteDirectory(_root);
        }
    }
}
