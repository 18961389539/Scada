using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scada.Data;
using Scada.Server.Auth;
using Scada.Server.Ha;
using Scada.Server.Services;

namespace Scada.Server.Tests;

/// <summary>
/// P0-4 跨节点会话落地验收：重启持久化、双节点刷新竞争、跨节点撤销、SignalR 5 秒断开、
/// 令牌族重放、改密吊销与数据库无明文刷新令牌。
/// </summary>
public sealed class CrossNodeSessionTests
{
    private sealed class FileRuntimeFactory(string path) : IDbContextFactory<RuntimeDbContext>
    {
        public RuntimeDbContext CreateDbContext() => new(new DbContextOptionsBuilder<RuntimeDbContext>()
            .UseSqlite($"Data Source={path};Pooling=False").Options);

        public Task<RuntimeDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }

    private static string NewRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "scada-cross-node-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static void EnableWal(string runtimePath)
    {
        using var connection = new SqliteConnection($"Data Source={runtimePath};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA journal_mode=WAL; PRAGMA busy_timeout=10000;";
        command.ExecuteNonQuery();
    }

    private static WebApplicationFactory<Program> CreateHost(string root, string? nodeId = null) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("Scada:ConfigDbPath", Path.Combine(root, "config.db"));
            builder.UseSetting("Scada:RuntimeDbPath", Path.Combine(root, "runtime.db"));
            builder.UseSetting("Scada:HistoryRoot", Path.Combine(root, "history"));
            builder.UseSetting("Scada:BackupRoot", Path.Combine(root, "backups"));
            builder.UseSetting("Scada:DiagnosticsRoot", Path.Combine(root, "diag"));
            builder.UseSetting("Scada:ReportsRoot", Path.Combine(root, "reports"));
            builder.UseSetting("Scada:ReportSchedulerEnabled", "false");
            builder.UseSetting("Scada:SeedDemoData", "false");
            builder.UseSetting("Scada:FullBackupIntervalHours", "0");
            builder.UseSetting("Scada:RequirePasswordChangeOnFirstLogin", "false");
            builder.UseSetting("Jwt:Key", "cross-node-session-tests-signing-key-0123456789");
            if (!string.IsNullOrWhiteSpace(nodeId)) builder.UseSetting("Ha:NodeId", nodeId);
        });

    private static HttpClient Client(WebApplicationFactory<Program> host) =>
        host.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

    private static async Task<(string AccessToken, string Refresh, string Csrf)> LoginAsync(HttpClient client)
    {
        using var response = await client.PostAsJsonAsync("/api/auth/login", new { userName = "admin", password = "admin123" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var token = body.GetProperty("token").GetString()!;
        var csrf = body.GetProperty("csrfToken").GetString()!;
        var refresh = CookieValue(response, RefreshTokenStore.CookieName)!;
        Assert.False(string.IsNullOrWhiteSpace(refresh));
        return (token, refresh, csrf);
    }

    private static string? CookieValue(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues("Set-Cookie", out var values)
            ? values.SelectMany(v => v.Split(',', StringSplitOptions.TrimEntries))
                .FirstOrDefault(v => v.StartsWith(name + "=", StringComparison.Ordinal))?
                .Split(';', 2)[0].Split('=', 2)[1]
            : null;

    private static HttpRequestMessage RefreshRequest(string refresh, string csrf)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/refresh");
        request.Headers.Add("Cookie", $"{RefreshTokenStore.CookieName}={refresh}; {RefreshTokenStore.CsrfCookieName}={csrf}");
        request.Headers.Add(RefreshTokenStore.CsrfHeaderName, csrf);
        return request;
    }

    private static async Task<string> QueryScalarAsync(string runtimePath, string sql)
    {
        await using var connection = new SqliteConnection($"Data Source={runtimePath};Mode=ReadOnly;Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToString(await command.ExecuteScalarAsync()) ?? "";
    }

    [Fact]
    public async Task RestartPreservesValidSessionsAndRevocations()
    {
        var root = NewRoot();
        try
        {
            var first = CreateHost(root);
            _ = first.Server;
            string accessToken, refresh, csrf;
            using (var client = Client(first))
            {
                (accessToken, refresh, csrf) = await LoginAsync(client);
                using var rotated = await client.SendAsync(RefreshRequest(refresh, csrf));
                Assert.Equal(HttpStatusCode.OK, rotated.StatusCode);
                refresh = CookieValue(rotated, RefreshTokenStore.CookieName)!;
                csrf = CookieValue(rotated, RefreshTokenStore.CsrfCookieName)!;
            }
            await first.DisposeAsync();

            // 重启后刷新令牌仍可轮换（状态来自 RuntimeDb，而非进程内存）。
            var second = CreateHost(root);
            _ = second.Server;
            using (var client = Client(second))
            {
                using var rotated = await client.SendAsync(RefreshRequest(refresh, csrf));
                Assert.Equal(HttpStatusCode.OK, rotated.StatusCode);
                accessToken = (await rotated.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;
                refresh = CookieValue(rotated, RefreshTokenStore.CookieName)!;
                csrf = CookieValue(rotated, RefreshTokenStore.CsrfCookieName)!;
                using var logout = new HttpRequestMessage(HttpMethod.Post, "/api/auth/logout");
                logout.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
                using var logoutResponse = await client.SendAsync(logout);
                Assert.Equal(HttpStatusCode.NoContent, logoutResponse.StatusCode);
            }
            await second.DisposeAsync();

            // 再次重启后，已登出的 Access Token 与刷新 Cookie 都不能恢复。
            var third = CreateHost(root);
            _ = third.Server;
            using (var client = Client(third))
            {
                using var me = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me");
                me.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
                Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(me)).StatusCode);
                using var replay = await client.SendAsync(RefreshRequest(refresh, csrf));
                Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
            }
            await third.DisposeAsync();
        }
        finally { TestSqlite.TryDeleteDirectory(root); }
    }

    [Fact]
    public async Task TwoNodesRotatingSameRefreshTokenAllowExactlyOneWinner()
    {
        var root = NewRoot();
        try
        {
            var host = CreateHost(root);
            _ = host.Server;
            await host.DisposeAsync();
            var runtimePath = Path.Combine(root, "runtime.db");
            EnableWal(runtimePath);
            var factory = new FileRuntimeFactory(runtimePath);
            var nodeA = new PersistentRefreshTokenStore(factory);
            var nodeB = new PersistentRefreshTokenStore(factory);

            var issued = await nodeA.IssueAsync(1, "v1", false, TimeSpan.FromHours(1), accessSessionId: "jti-original");
            var lifetime = TimeSpan.FromHours(1);
            var results = await Task.WhenAll(
                nodeA.RotateAsync(issued.Token, lifetime),
                nodeB.RotateAsync(issued.Token, lifetime));

            Assert.Equal(1, results.Count(x => x.Issue is not null));
            var replay = results.Single(x => x.Issue is null);
            Assert.Contains("jti-original", replay.RevokedAccessSessions);

            // 竞争失败按重放处理并吊销整个家族：胜出方的新令牌立即失效。
            var winner = results.Single(x => x.Issue is not null).Issue!;
            Assert.Null(await nodeA.FindAsync(winner.Token));
            Assert.Null((await nodeB.RotateAsync(winner.Token, lifetime)).Issue);
        }
        finally { TestSqlite.TryDeleteDirectory(root); }
    }

    [Fact]
    public async Task RevocationOnNodeAInvalidatesNodeBSessionAndAbortsSignalRWithinFiveSeconds()
    {
        var root = NewRoot();
        try
        {
            var host = CreateHost(root);
            _ = host.Server;
            await host.DisposeAsync();
            var runtimePath = Path.Combine(root, "runtime.db");
            EnableWal(runtimePath);
            var factory = new FileRuntimeFactory(runtimePath);

            var busA = new RuntimeDbSessionEventBus(factory, Options.Create(new HaOptions { NodeId = "node-A" }));
            var busB = new RuntimeDbSessionEventBus(factory, Options.Create(new HaOptions { NodeId = "node-B" }));
            var registryB = new SessionRegistry("node-B");
            var aborted = false;
            registryB.Register("conn-b", 1, "Admin", "v1", () => aborted = true, sessionId: "jti-b");
            var coordinatorA = new SessionRevocationCoordinator(new PersistentRevokedSessionStore(factory), busA, new SessionRegistry("node-A"));
            var revokedB = new PersistentRevokedSessionStore(factory);
            var workerB = new SessionRevocationEventWorker(busB, registryB, factory, NullLogger<SessionRevocationEventWorker>.Instance);

            var started = System.Diagnostics.Stopwatch.StartNew();
            await coordinatorA.RevokeJtisAsync(["jti-b"]);
            // B 节点的会话校验与连接断开在 5 秒内生效。
            Assert.True(await revokedB.IsRevokedAsync("jti-b"));
            await workerB.SweepAsync();
            started.Stop();

            Assert.True(aborted, "B 节点 SignalR 连接应被跨节点撤销事件主动断开");
            Assert.True(started.Elapsed < TimeSpan.FromSeconds(5), $"撤销耗时 {started.Elapsed} 超过 5 秒");
            Assert.Equal("node-A", await QueryScalarAsync(runtimePath,
                "SELECT NodeId FROM AuthSessionRevocationEvents WHERE Target='jti-b' LIMIT 1"));
        }
        finally { TestSqlite.TryDeleteDirectory(root); }
    }

    [Fact]
    public async Task ReplayingOldTokenRevokesEntireFamilyAndNeverStoresPlaintextRefreshToken()
    {
        var root = NewRoot();
        try
        {
            var host = CreateHost(root);
            _ = host.Server;
            string refresh;
            using (var client = Client(host))
            {
                var (_, firstRefresh, csrf) = await LoginAsync(client);
                using var rotated = await client.SendAsync(RefreshRequest(firstRefresh, csrf));
                Assert.Equal(HttpStatusCode.OK, rotated.StatusCode);
                refresh = CookieValue(rotated, RefreshTokenStore.CookieName)!;
                csrf = CookieValue(rotated, RefreshTokenStore.CsrfCookieName)!;
                using var replay = await client.SendAsync(RefreshRequest(firstRefresh, csrf));
                Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
                using var newest = await client.SendAsync(RefreshRequest(refresh, csrf));
                Assert.Equal(HttpStatusCode.Unauthorized, newest.StatusCode);

                // 库中不出现任何明文刷新令牌，只保留 SHA-256 摘要。
                var runtimePath = Path.Combine(root, "runtime.db");
                foreach (var candidate in new[] { firstRefresh, refresh })
                {
                    Assert.Equal("0", await QueryScalarAsync(runtimePath,
                        $"SELECT COUNT(*) FROM AuthRefreshSessions WHERE TokenHash LIKE '%{candidate}%' OR CsrfToken LIKE '%{candidate}%'"));
                    Assert.Equal("1", await QueryScalarAsync(runtimePath,
                        $"SELECT COUNT(*) FROM AuthRefreshSessions WHERE TokenHash='{RefreshTokenStore.Hash(candidate)}'"));
                }
            }
            await host.DisposeAsync();
        }
        finally { TestSqlite.TryDeleteDirectory(root); }
    }

    [Fact]
    public async Task PasswordChangeRevokesAllUserSessionsAcrossNodes()
    {
        var root = NewRoot();
        try
        {
            var host = CreateHost(root, "node-A");
            _ = host.Server;
            string oldRefreshHash;
            using (var client = Client(host))
            {
                var (accessToken, refresh, csrf) = await LoginAsync(client);
                oldRefreshHash = RefreshTokenStore.Hash(refresh);
                using var change = new HttpRequestMessage(HttpMethod.Post, "/api/auth/password")
                {
                    Content = JsonContent.Create(new { currentPassword = "admin123", newPassword = "newpass123" })
                };
                change.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
                change.Headers.Add("Cookie", $"{RefreshTokenStore.CookieName}={refresh}; {RefreshTokenStore.CsrfCookieName}={csrf}");
                change.Headers.Add(RefreshTokenStore.CsrfHeaderName, csrf);
                using var changed = await client.SendAsync(change);
                Assert.Equal(HttpStatusCode.OK, changed.StatusCode);

                using var me = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me");
                me.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
                Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(me)).StatusCode);
                Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(RefreshRequest(refresh, csrf))).StatusCode);
            }
            await host.DisposeAsync();

            var runtimePath = Path.Combine(root, "runtime.db");
            // 改密会立即签发新浏览器会话，旧刷新令牌必须已被吊销（仅剩新会话一条活动行）。
            Assert.Equal("1", await QueryScalarAsync(runtimePath,
                "SELECT COUNT(*) FROM AuthRefreshSessions WHERE UserId=1 AND RotatedTs IS NULL AND RevokedTs IS NULL"));
            Assert.Equal("1", await QueryScalarAsync(runtimePath,
                $"SELECT COUNT(*) FROM AuthRefreshSessions WHERE TokenHash='{oldRefreshHash}' AND RevokedTs IS NOT NULL"));
        }
        finally { TestSqlite.TryDeleteDirectory(root); }
    }

    [Fact]
    public async Task SignalRConnectionHeartbeatPersistsNodeIdentityAndHeartbeat()
    {
        var root = NewRoot();
        try
        {
            var host = CreateHost(root, "node-B");
            _ = host.Server;
            await host.DisposeAsync();
            var runtimePath = Path.Combine(root, "runtime.db");
            EnableWal(runtimePath);
            var factory = new FileRuntimeFactory(runtimePath);
            var registry = new SessionRegistry("node-B");
            registry.Register("conn-b", 1, "Admin", "v1", () => { }, sessionId: "jti-b");

            var worker = new SessionConnectionHeartbeatWorker(registry, factory, NullLogger<SessionConnectionHeartbeatWorker>.Instance);
            Assert.Equal(1, await worker.SweepAsync());

            Assert.Equal("node-B", await QueryScalarAsync(runtimePath, "SELECT NodeId FROM AuthRealtimeConnections WHERE ConnectionId='conn-b'"));
            Assert.Equal("jti-b", await QueryScalarAsync(runtimePath, "SELECT SessionId FROM AuthRealtimeConnections WHERE ConnectionId='conn-b'"));
            Assert.True(long.Parse(await QueryScalarAsync(runtimePath, "SELECT LastHeartbeatTs FROM AuthRealtimeConnections WHERE ConnectionId='conn-b'")) > 0);

            registry.Touch("conn-b");
            Assert.Equal(1, await worker.SweepAsync());
        }
        finally { TestSqlite.TryDeleteDirectory(root); }
    }
}
