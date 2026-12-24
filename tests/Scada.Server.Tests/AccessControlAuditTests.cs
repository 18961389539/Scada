using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Server.Auth;

namespace Scada.Server.Tests;

// 评审第 32 项：统一权限矩阵、共享工位会话、登出/续期/撤权即时失效、审计来源与命令号。
public sealed class AccessControlAuditTests : IClassFixture<AuthorizationTests.Site>
{
    private readonly AuthorizationTests.Site _site;
    public AccessControlAuditTests(AuthorizationTests.Site site) => _site = site;

    [Fact]
    public async Task AccessEndpointPublishesMatrixAndAreaScopedGrants()
    {
        var c = await _site.ClientAsync("opA");
        var response = await c.GetAsync("/api/auth/access");
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode && !string.IsNullOrEmpty(body),
            $"/api/auth/access 返回 {(int)response.StatusCode} ({response.Content.Headers.ContentType})，正文长度 {body.Length}: {body}");
        var access = JsonDocument.Parse(body).RootElement.Clone();

        Assert.Empty(access.GetProperty("global").EnumerateArray());
        var areas = access.GetProperty("areas").EnumerateArray().ToList();
        var areaA = Assert.Single(areas);
        Assert.Equal(_site.AreaA, areaA.GetProperty("areaId").GetInt32());
        var permissions = areaA.GetProperty("permissions").EnumerateArray().Select(x => x.GetString()).ToArray();
        Assert.Contains("View", permissions);
        Assert.Contains("Control", permissions);
        Assert.Contains("AckAlarm", permissions);
        Assert.DoesNotContain("Configure", permissions);

        var matrix = access.GetProperty("matrix").EnumerateArray().ToList();
        Assert.Equal(PermissionMatrix.Cells.Length, matrix.Count);
        Assert.Contains(matrix, x =>
            x.GetProperty("resource").GetString() == "Tag"
            && x.GetProperty("action").GetString() == "Export"
            && x.GetProperty("permission").GetString() == "Configure"
            && x.GetProperty("scope").GetString() == "Area");
        Assert.Contains(matrix, x =>
            x.GetProperty("resource").GetString() == "Audit"
            && x.GetProperty("action").GetString() == "List"
            && x.GetProperty("permission").GetString() == "System"
            && x.GetProperty("scope").GetString() == "Global");
    }

    [Fact]
    public async Task SharedWorkstationLoginIssuesShortSessionAndRefreshKeepsItShort()
    {
        var before = DateTimeOffset.UtcNow;
        var shared = await FreshLoginAsync("opA", "secret123", sharedWorkstation: true);
        Assert.InRange((shared.ExpiresAt - before).TotalMinutes, 25, 32);

        var regular = await FreshLoginAsync("opA", "secret123", sharedWorkstation: false);
        Assert.InRange((regular.ExpiresAt - before).TotalHours, 7.5, 8.5);

        // 续期不能把公共工位的短会话升级成 8 小时长会话，且旧令牌立即作废。
        using var client = AuthedClient(shared.Token);
        var refreshedResponse = await client.PostAsync("/api/auth/refresh", null);
        Assert.Equal(HttpStatusCode.OK, refreshedResponse.StatusCode);
        var refreshed = await refreshedResponse.Content.ReadFromJsonAsync<JsonElement>();
        var newToken = refreshed.GetProperty("token").GetString()!;
        var newExpires = refreshed.GetProperty("expiresAt").GetDateTimeOffset();
        Assert.InRange((newExpires - DateTimeOffset.UtcNow).TotalMinutes, 24, 32);

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/auth/me")).StatusCode);
        using var renewed = AuthedClient(newToken);
        Assert.Equal(HttpStatusCode.OK, (await renewed.GetAsync("/api/auth/me")).StatusCode);

        var log = await _site.LastLogAsync(x => x.UserName == "opA" && x.Action == "登录（公共工位）");
        Assert.NotNull(log);
        Assert.Equal("成功", log!.Result);
        Assert.Equal("User", log.TargetType);
        Assert.StartsWith("http", log.Source);

        // 带公共工位请求头登录会在审计里留下来源与目标对象。
        var refreshAgain = await renewed.PostAsync("/api/auth/refresh", null);
        Assert.Equal(HttpStatusCode.OK, refreshAgain.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await renewed.GetAsync("/api/auth/me")).StatusCode);
    }

    [Fact]
    public async Task LogoutRevokesTokenAndDisconnectsExistingRealtimeConnection()
    {
        var fresh = await FreshLoginAsync("watchA", "secret123");
        await using var connection = await ConnectAsync(fresh.Token);
        var received = new List<int>();
        connection.On<JsonElement[]>("values", list =>
        {
            lock (received) received.AddRange(list.Select(v => v.GetProperty("tagId").GetInt32()));
        });
        Assert.Equal(new[] { _site.TagA }, await connection.InvokeAsync<int[]>("Subscribe", new[] { _site.TagA }));

        var closed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        connection.Closed += _ => { closed.TrySetResult(true); return Task.CompletedTask; };

        using var client = AuthedClient(fresh.Token);
        var logout = await client.PostAsync("/api/auth/logout", null);
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);

        // 旧令牌立即 401，旧实时连接立即断开，之后的推送不再送达。
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/auth/me")).StatusCode);
        Assert.True(ReferenceEquals(closed.Task, await Task.WhenAny(closed.Task, Task.Delay(5000))), "登出后旧实时连接应立即断开");

        lock (received) received.Clear();
        var bus = _site.Services.GetRequiredService<IRealtimeBus>();
        for (var i = 0; i < 5; i++)
        {
            bus.Publish(new TagValue(_site.TagA, 500 + i, TagQuality.Good, ScadaTime.NowMs()));
            await Task.Delay(100);
        }
        await Task.Delay(400);
        lock (received) Assert.Empty(received);

        var audit = await _site.LastLogAsync(x => x.UserName == "watchA" && x.Action == "退出登录");
        Assert.NotNull(audit);
        Assert.Equal("成功", audit!.Result);
        Assert.StartsWith("http", audit.Source);
    }

    [Fact]
    public async Task RevokingAssignmentsDisconnectsOldConnectionAndRemovesAccessImmediately()
    {
        var admin = await _site.ClientAsync("admin");
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var roleResponse = await admin.PostAsJsonAsync("/api/roles", new { name = "撤权角色" + suffix, permissions = new[] { "View", "Control" } });
        roleResponse.EnsureSuccessStatusCode();
        var roleId = (await roleResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        var userName = "revoke" + suffix;
        var userResponse = await admin.PostAsJsonAsync("/api/users", new { userName, password = "secret123", displayName = userName, role = "None", enabled = true });
        userResponse.EnsureSuccessStatusCode();
        var userId = (await userResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        var assign = await admin.PutAsJsonAsync($"/api/users/{userId}/assignments", new { assignments = new[] { new { roleId, areaId = _site.AreaA } } });
        assign.EnsureSuccessStatusCode();

        var fresh = await FreshLoginAsync(userName, "secret123");
        await using var connection = await ConnectAsync(fresh.Token);
        var received = new List<int>();
        connection.On<JsonElement[]>("values", list =>
        {
            lock (received) received.AddRange(list.Select(v => v.GetProperty("tagId").GetInt32()));
        });
        Assert.Equal(new[] { _site.TagA }, await connection.InvokeAsync<int[]>("Subscribe", new[] { _site.TagA, _site.TagB }));

        var closed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        connection.Closed += _ => { closed.TrySetResult(true); return Task.CompletedTask; };

        var revoked = await admin.PutAsJsonAsync($"/api/users/{userId}/assignments", new { assignments = Array.Empty<object>() });
        Assert.Equal(HttpStatusCode.OK, revoked.StatusCode);

        // 撤权后旧连接立即断开，旧令牌的权限视图立即为空，且不能继续读取受保护资源。
        Assert.True(ReferenceEquals(closed.Task, await Task.WhenAny(closed.Task, Task.Delay(5000))), "撤权后旧实时连接应立即断开");
        lock (received) received.Clear();
        var bus = _site.Services.GetRequiredService<IRealtimeBus>();
        bus.Publish(new TagValue(_site.TagA, 901, TagQuality.Good, ScadaTime.NowMs()));
        bus.Publish(new TagValue(_site.TagB, 902, TagQuality.Good, ScadaTime.NowMs()));
        await Task.Delay(500);
        lock (received) Assert.Empty(received);

        using var client = AuthedClient(fresh.Token);
        var accessResponse = await client.GetAsync("/api/auth/access");
        Assert.True(accessResponse.IsSuccessStatusCode, $"/api/auth/access 返回 {(int)accessResponse.StatusCode}: {await accessResponse.Content.ReadAsStringAsync()}");
        var access = await accessResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Empty(access.GetProperty("global").EnumerateArray());
        Assert.Empty(access.GetProperty("areas").EnumerateArray());
        var devices = await client.GetFromJsonAsync<JsonElement>("/api/devices");
        Assert.Empty(devices.EnumerateArray());
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/logs")).StatusCode);

        var audit = await _site.LastLogAsync(x => x.Action == $"修改用户授权：{userName}");
        Assert.NotNull(audit);
        Assert.Equal("admin", audit!.UserName);
        Assert.Equal("UserAssignments", audit.TargetType);
        Assert.Equal(userId.ToString(), audit.TargetId);
    }

    [Fact]
    public async Task AuditRecordsActorSourceReasonTargetDiffAndCommandId()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];

        // 1) 自动审计（配置拦截器）：来源含客户端地址/工位，带原因、命令号、目标对象和前后值。
        var cfg = await _site.ClientAsync("cfgA");
        var tagName = "审计来源" + suffix;
        using var create = new HttpRequestMessage(HttpMethod.Post, "/api/tags")
        {
            Content = JsonContent.Create(_site.TagBody(_site.DeviceA, tagName))
        };
        create.Headers.Add("X-Scada-Reason", "季度巡检");
        create.Headers.Add("X-Scada-Command-Id", "cmd-" + suffix);
        create.Headers.Add("X-Scada-Workstation", "WS-07");
        var createdResponse = await cfg.SendAsync(create);
        Assert.Equal(HttpStatusCode.Created, createdResponse.StatusCode);
        var tagId = (await createdResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();

        var createLog = await _site.LastLogAsync(x => x.CommandId == "cmd-" + suffix);
        Assert.NotNull(createLog);
        Assert.Equal("cfgA", createLog!.UserName);
        Assert.Equal("http", (createLog.Source ?? string.Empty).Split(':')[0]);
        Assert.Contains("WS-07", createLog.Source);
        Assert.Equal("季度巡检", createLog.Reason);
        Assert.Equal("Tag", createLog.TargetType);
        Assert.Equal(tagId.ToString(), createLog.TargetId);
        Assert.NotNull(createLog.Details);
        Assert.Contains(tagName, createLog.Details);

        // 2) 控制命令：请求号作为命令号写入统一审计，带操作者、来源与原因。
        var op = await _site.ClientAsync("opA");
        var requestId = Guid.NewGuid();
        using var command = new HttpRequestMessage(HttpMethod.Post, "/api/commands")
        {
            Content = JsonContent.Create(new { tagId = _site.TagA, value = 1, requestId })
        };
        command.Headers.Add("X-Scada-Reason", "联调测试");
        var commandResponse = await op.SendAsync(command);
        Assert.Equal(HttpStatusCode.OK, commandResponse.StatusCode);

        var commandLog = await _site.LastLogAsync(x => x.CommandId == requestId.ToString());
        Assert.NotNull(commandLog);
        Assert.Equal("opA", commandLog!.UserName);
        Assert.Equal("联调测试", commandLog.Reason);
        Assert.Equal("Control", commandLog.TargetType);
        Assert.Equal(_site.TagA.ToString(), commandLog.TargetId);
        Assert.Equal("1", commandLog.NewValue);
        Assert.StartsWith("http", commandLog.Source);

        // 3) 拒绝操作同样记录来源、原因与命令号，便于追查“谁试图做了什么”。
        using var denied = new HttpRequestMessage(HttpMethod.Post, "/api/tags")
        {
            Content = JsonContent.Create(_site.TagBody(_site.DeviceA, "越权" + suffix))
        };
        denied.Headers.Add("X-Scada-Reason", "尝试越权");
        denied.Headers.Add("X-Scada-Command-Id", "deny-" + suffix);
        var deniedResponse = await op.SendAsync(denied);
        Assert.Equal(HttpStatusCode.Forbidden, deniedResponse.StatusCode);

        var deniedLog = await _site.LastLogAsync(x => x.CommandId == "deny-" + suffix);
        Assert.NotNull(deniedLog);
        Assert.Equal("opA", deniedLog!.UserName);
        Assert.StartsWith("拒绝", deniedLog.Result);
        Assert.Equal("尝试越权", deniedLog.Reason);
        Assert.StartsWith("http", deniedLog.Source);
    }

    private async Task<(string Token, DateTimeOffset ExpiresAt)> FreshLoginAsync(string user, string password, bool sharedWorkstation = false)
    {
        using var anonymous = _site.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login")
        {
            Content = JsonContent.Create(new { userName = user, password })
        };
        if (sharedWorkstation) request.Headers.Add("X-Scada-Shared-Workstation", "1");
        // 本用例验证桌面原生会话的共享工位短会话与 Bearer 续期语义；
        // 浏览器会话走短期 Access Token + HttpOnly Refresh Cookie（见 BrowserSessionSecurityTests）。
        request.Headers.Add("X-Scada-Client", "desktop");
        var response = await anonymous.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return (body.GetProperty("token").GetString()!, body.GetProperty("expiresAt").GetDateTimeOffset());
    }

    private HttpClient AuthedClient(string token)
    {
        var client = _site.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private async Task<HubConnection> ConnectAsync(string token)
    {
        var connection = new HubConnectionBuilder()
            .WithUrl(new Uri(_site.Server.BaseAddress, "/hubs/realtime"), o =>
            {
                o.AccessTokenProvider = () => Task.FromResult<string?>(token);
                o.HttpMessageHandlerFactory = _ => _site.Server.CreateHandler();
                o.Transports = HttpTransportType.LongPolling;
            }).Build();
        await connection.StartAsync();
        return connection;
    }
}