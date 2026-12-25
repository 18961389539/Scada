using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scada.Core.Entities;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;

namespace Scada.Server.Tests;

// 端到端（进程内）验证区域授权：HTTP 读写、控制、报警确认、SignalR 推送、审计差分。
public sealed class AuthorizationTests : IClassFixture<AuthorizationTests.Site>
{
    private IDbContextFactory<RuntimeDbContext> Runtime() => _site.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();

    private readonly Site _site;
    public AuthorizationTests(Site site) => _site = site;

    [Fact]
    public async Task AreaScopedUserOnlySeesOwnAreaDevicesTagsAndRealtime()
    {
        var c = await _site.ClientAsync("opA");
        var devices = await c.GetFromJsonAsync<JsonElement[]>("/api/devices");
        Assert.Equal(new[] { _site.DeviceA }, devices!.Select(x => x.GetProperty("id").GetInt32()));
        var tags = await c.GetFromJsonAsync<JsonElement[]>("/api/tags");
        var tagIds = tags!.Select(x => x.GetProperty("id").GetInt32()).ToArray();
        Assert.Contains(_site.TagA, tagIds);
        Assert.DoesNotContain(_site.TagB, tagIds);
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync($"/api/devices/{_site.DeviceB}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync($"/api/tags/{_site.TagB}")).StatusCode);

        var cache = _site.Services.GetRequiredService<IRealtimeCache>();
        cache.Set(new TagValue(_site.TagA, 1, Scada.Core.Enums.TagQuality.Good, ScadaTime.NowMs()));
        cache.Set(new TagValue(_site.TagB, 2, Scada.Core.Enums.TagQuality.Good, ScadaTime.NowMs()));
        var values = await c.GetFromJsonAsync<JsonElement[]>($"/api/realtime?tagIds={_site.TagA},{_site.TagB}");
        Assert.All(values!, v => Assert.Equal(_site.TagA, v.GetProperty("tagId").GetInt32()));
        var all = await c.GetFromJsonAsync<JsonElement[]>("/api/realtime");
        Assert.DoesNotContain(all!, v => v.GetProperty("tagId").GetInt32() == _site.TagB);
    }

    [Fact]
    public async Task CrossAreaHistoryReportAndExportAreRejected()
    {
        var c = await _site.ClientAsync("opA");
        Assert.Equal(HttpStatusCode.Forbidden, (await c.GetAsync($"/api/history?tagIds={_site.TagB}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await c.GetAsync($"/api/history?tagIds={_site.TagA},{_site.TagB}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync($"/api/history?tagIds={_site.TagA}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await c.GetAsync($"/api/reports?tagIds={_site.TagB}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await c.GetAsync($"/api/reports/export?tagIds={_site.TagB}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync($"/api/reports/export?tagIds={_site.TagA}")).StatusCode);
    }

    [Fact]
    public async Task CrossAreaControlIsRejectedAndAudited()
    {
        var c = await _site.ClientAsync("opA");
        var response = await c.PostAsJsonAsync("/api/commands", new { tagId = _site.TagB, value = 1, requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var log = await _site.LastLogAsync(x => x.UserName == "opA" && x.Action.Contains($"#{_site.TagB}"));
        Assert.NotNull(log);
        Assert.StartsWith("拒绝", log!.Result);
        // 本区域测点可以进入控制流程（设备离线，命令会失败，但不是 403）。
        var own = await c.PostAsJsonAsync("/api/commands", new { tagId = _site.TagA, value = 1, requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.OK, own.StatusCode);
    }

    [Fact]
    public async Task ViewerRoleCannotWriteConfigurationAndDenialIsAudited()
    {
        var c = await _site.ClientAsync("opA");
        var response = await c.PostAsJsonAsync("/api/tags", _site.TagBody(_site.DeviceA, "越权新增"));
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var log = await _site.LastLogAsync(x => x.UserName == "opA" && x.Action == "POST /api/tags");
        Assert.NotNull(log);
        Assert.StartsWith("拒绝", log!.Result);
    }

    [Fact]
    public async Task CustomConfigureRoleIsLimitedToItsArea()
    {
        var c = await _site.ClientAsync("cfgA");
        var ok = await c.PostAsJsonAsync("/api/tags", _site.TagBody(_site.DeviceA, "A区新增" + Guid.NewGuid().ToString("N")[..6]));
        Assert.Equal(HttpStatusCode.Created, ok.StatusCode);
        var denied = await c.PostAsJsonAsync("/api/tags", _site.TagBody(_site.DeviceB, "B区新增"));
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        // 只有配置权、没有控制/确认权。
        Assert.Equal(HttpStatusCode.Forbidden, (await c.PostAsJsonAsync("/api/commands", new { tagId = _site.TagA, value = 1, requestId = Guid.NewGuid() })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await c.PostAsync($"/api/alarms/{_site.AlarmA}/ack", null)).StatusCode);
        // 不能把本区设备移到无权区域，也不能管理用户。
        var device = await c.GetFromJsonAsync<JsonElement>($"/api/devices/{_site.DeviceA}");
        var move = await c.PutAsJsonAsync($"/api/devices/{_site.DeviceA}", _site.DeviceBody(device, _site.AreaB));
        Assert.Equal(HttpStatusCode.Forbidden, move.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await c.GetAsync("/api/users")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await c.GetAsync("/api/logs")).StatusCode);
    }

    [Fact]
    public async Task AlarmListAndAckFollowAreas()
    {
        var c = await _site.ClientAsync("opA");
        var alarms = await c.GetFromJsonAsync<JsonElement[]>("/api/alarms?activeOnly=true");
        var ids = alarms!.Select(x => x.GetProperty("id").GetInt32()).ToArray();
        Assert.Contains(_site.AlarmA, ids);
        Assert.DoesNotContain(_site.AlarmB, ids);
        Assert.Equal(HttpStatusCode.Forbidden, (await c.PostAsync($"/api/alarms/{_site.AlarmB}/ack", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await c.PostAsync($"/api/alarms/{_site.AlarmA}/ack", null)).StatusCode);
    }

    [Fact]
    public async Task CalculatedTagCannotReadAcrossAreas()
    {
        var c = await _site.ClientAsync("cfgA");
        var response = await c.PostAsJsonAsync("/api/calculated-tags", new { name = "偷看B" + Guid.NewGuid().ToString("N")[..6], expression = $"#{_site.TagB} * 2" });
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var own = await c.PostAsJsonAsync("/api/calculated-tags", new { name = "A计算" + Guid.NewGuid().ToString("N")[..6], expression = $"#{_site.TagA} * 2" });
        Assert.Equal(HttpStatusCode.Created, own.StatusCode);
    }

    [Fact]
    public async Task AdminDeviceUpdateWritesFieldDiff()
    {
        var c = await _site.ClientAsync("admin");
        var device = await c.GetFromJsonAsync<JsonElement>($"/api/devices/{_site.DeviceB}");
        var body = _site.DeviceBody(device, null, name: "B区设备-改名", pollIntervalMs: 2500);
        var response = await c.PutAsJsonAsync($"/api/devices/{_site.DeviceB}", body);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var log = await _site.LastLogAsync(x => x.TargetType == "Device" && x.TargetId == _site.DeviceB.ToString() && x.Action.StartsWith("修改设备"));
        Assert.NotNull(log);
        using var details = JsonDocument.Parse(log!.Details!);
        Assert.Equal("update", details.RootElement.GetProperty("op").GetString());
        var changes = details.RootElement.GetProperty("changes");
        Assert.Equal("B区设备", changes.GetProperty("name").GetProperty("old").GetString());
        Assert.Equal("B区设备-改名", changes.GetProperty("name").GetProperty("new").GetString());
        Assert.Equal(1000, changes.GetProperty("pollIntervalMs").GetProperty("old").GetInt32());
        Assert.False(changes.TryGetProperty("host", out _));
        // 改回，避免影响其他用例。
        await c.PutAsJsonAsync($"/api/devices/{_site.DeviceB}", _site.DeviceBody(device, null));
    }

    [Fact]
    public async Task RoleAndAssignmentChangesAreAuditedWithDiff()
    {
        var c = await _site.ClientAsync("admin");
        var role = await (await c.PostAsJsonAsync("/api/roles", new { name = "临时角色" + Guid.NewGuid().ToString("N")[..6], permissions = new[] { "View" } })).Content.ReadFromJsonAsync<JsonElement>();
        var roleId = role.GetProperty("id").GetInt32();
        var put = await c.PutAsJsonAsync($"/api/roles/{roleId}", new { name = role.GetProperty("name").GetString(), permissions = new[] { "View", "Control" } });
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        var log = await _site.LastLogAsync(x => x.TargetType == "Role" && x.TargetId == roleId.ToString() && x.Action.StartsWith("修改角色"));
        Assert.Contains("Control", log!.Details);
        var bad = await c.PostAsJsonAsync("/api/roles", new { name = "x", permissions = new[] { "Fly" } });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var failed = await _site.LastLogAsync(x => x.Action == "POST /api/roles");
        Assert.StartsWith("失败", failed!.Result);
    }

    [Fact]
    public async Task SignalRSubscriptionOnlyReceivesAuthorizedTagsAndStopsAfterRevocation()
    {
        await using var runtime = await Runtime().CreateDbContextAsync();
        var token = await _site.TokenAsync("revokeA");
        await using var connection = await ConnectAsync(token);
        var received = new List<int>();
        var alarms = new List<int>();
        connection.On<JsonElement[]>("values", list => { lock (received) received.AddRange(list.Select(x => x.GetProperty("tagId").GetInt32())); });
        connection.On<JsonElement>("alarm", a => { lock (alarms) alarms.Add(a.GetProperty("alarm").GetProperty("tagId").GetInt32()); });
        var effective = await connection.InvokeAsync<int[]>("Subscribe", new[] { _site.TagA, _site.TagB });
        Assert.Equal(new[] { _site.TagA }, effective);

        var bus = _site.Services.GetRequiredService<IRealtimeBus>();
        var notifier = _site.Services.GetRequiredService<IAlarmNotifier>();
        for (var i = 0; i < 20 && received.Count == 0; i++)
        {
            bus.Publish(new TagValue(_site.TagA, i, Scada.Core.Enums.TagQuality.Good, ScadaTime.NowMs()));
            bus.Publish(new TagValue(_site.TagB, i, Scada.Core.Enums.TagQuality.Good, ScadaTime.NowMs()));
            await Task.Delay(200);
        }

        await notifier.PublishAlarmAsync(new AlarmEvent { Id = 900001, TagId = _site.TagB, Message = "B" }, "raise");
        await notifier.PublishAlarmAsync(new AlarmEvent { Id = 900002, TagId = _site.TagA, Message = "A" }, "raise");
        await Task.Delay(1500);
        lock (received) Assert.Contains(_site.TagA, received);
        lock (received) Assert.DoesNotContain(_site.TagB, received);
        lock (alarms) Assert.Equal(new[] { _site.TagA }, alarms);

        // 撤销授权后，已有订阅不再收到推送（无需重连）。使用专属用户，避免污染其他用例共享的 watchA 授权。
        var admin = await _site.ClientAsync("admin");
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/users/{_site.RevokeUserId}/assignments", new { assignments = Array.Empty<object>() })).StatusCode);
        await Task.Delay(300);
        lock (received) received.Clear();
        for (var i = 0; i < 5; i++)
        {
            bus.Publish(new TagValue(_site.TagA, 100 + i, Scada.Core.Enums.TagQuality.Good, ScadaTime.NowMs()));
            await Task.Delay(200);
        }

        await Task.Delay(800);
        lock (received) Assert.Empty(received);
    }

    [Fact]
    public async Task SignalRSnapshotReturnsAuthorizedLatestValuesWithTimestamps()
    {
        var cache = _site.Services.GetRequiredService<IRealtimeCache>();
        var ts = ScadaTime.NowMs();
        cache.Set(new TagValue(_site.TagA, 7.5, Scada.Core.Enums.TagQuality.Good, ts));
        cache.Set(new TagValue(_site.TagB, 8.5, Scada.Core.Enums.TagQuality.Good, ts));
        var token = await _site.TokenAsync("watchA");
        await using var connection = await ConnectAsync(token);
        // 重连后重新订阅同一批测点：服务端订阅保持去重，ID 数回到原值。
        Assert.Equal(new[] { _site.TagA }, await connection.InvokeAsync<int[]>("Subscribe", new[] { _site.TagA, _site.TagB }));
        Assert.Equal(new[] { _site.TagA }, await connection.InvokeAsync<int[]>("Subscribe", new[] { _site.TagA, _site.TagB }));

        var snapshot = await connection.InvokeAsync<JsonElement[]>("Snapshot", new[] { _site.TagA, _site.TagB });
        var only = Assert.Single(snapshot);
        Assert.Equal(_site.TagA, only.GetProperty("tagId").GetInt32());
        Assert.Equal(7.5, only.GetProperty("value").GetDouble());
        Assert.Equal("Good", only.GetProperty("quality").GetString());
        Assert.Equal(ts, only.GetProperty("ts").GetInt64());
    }

    [Fact]
    public async Task SignalRSnapshotEmptyCacheReturnsEmptyCollection()
    {
        var cache = _site.Services.GetRequiredService<IRealtimeCache>();
        var previousA = cache.Get(_site.TagA);
        var previousB = cache.Get(_site.TagB);
        cache.Remove(_site.TagA);
        cache.Remove(_site.TagB);
        cache.Set(new TagValue(_site.TagB, 8.5, Scada.Core.Enums.TagQuality.Good, ScadaTime.NowMs()));
        try
        {
            var token = await _site.TokenAsync("watchA");
            await using var connection = await ConnectAsync(token);
            // 有权限但无缓存值：返回空集合而不是异常或 null；无权测点即使有缓存也不得返回。
            var snapshot = await connection.InvokeAsync<JsonElement[]>("Snapshot", new[] { _site.TagA, _site.TagB });
            Assert.Empty(snapshot);
            Assert.Empty(await connection.InvokeAsync<JsonElement[]>("Snapshot", Array.Empty<int>()));
        }
        finally
        {
            cache.Remove(_site.TagA);
            cache.Remove(_site.TagB);
            if (previousA is not null) cache.Set(previousA);
            if (previousB is not null) cache.Set(previousB);
        }
    }

    [Fact]
    public async Task SignalRSnapshotDoesNotRegressAfterReconnect()
    {
        var cache = _site.Services.GetRequiredService<IRealtimeCache>();
        var previousA = cache.Get(_site.TagA);
        var previousB = cache.Get(_site.TagB);
        try
        {
            var token = await _site.TokenAsync("watchA");
            var oldTs = ScadaTime.NowMs() - 2_000;
            await using (var oldConnection = await ConnectAsync(token))
            {
                Assert.Equal(new[] { _site.TagA }, await oldConnection.InvokeAsync<int[]>("Subscribe", new[] { _site.TagA, _site.TagB }));
                cache.Set(new TagValue(_site.TagA, 1.5, Scada.Core.Enums.TagQuality.Bad, oldTs, Source: "device:1", Sequence: 50, SourceGeneration: 100));
            }

            var newTs = ScadaTime.NowMs();
            await using var reconnected = await ConnectAsync(token);
            Assert.Equal(new[] { _site.TagA }, await reconnected.InvokeAsync<int[]>("Subscribe", new[] { _site.TagA, _site.TagB }));
            cache.Set(new TagValue(_site.TagA, 42.5, Scada.Core.Enums.TagQuality.Good, newTs, Source: "device:1", Sequence: 10, SourceGeneration: 200));

            // 旧连接迟到数据：无来源旧时间戳、旧代次、同代次旧序号、不同来源旧时间戳都不能覆盖新连接的新值，快照时间不能回退。
            cache.Set(new TagValue(_site.TagA, 2.5, Scada.Core.Enums.TagQuality.Bad, newTs - 1_000));
            cache.Set(new TagValue(_site.TagA, 3.5, Scada.Core.Enums.TagQuality.Bad, newTs + 5_000, Source: "device:1", Sequence: 99, SourceGeneration: 100));
            cache.Set(new TagValue(_site.TagA, 4.5, Scada.Core.Enums.TagQuality.Bad, newTs + 5_000, Source: "device:1", Sequence: 5, SourceGeneration: 200));
            cache.Set(new TagValue(_site.TagA, 5.5, Scada.Core.Enums.TagQuality.Bad, newTs - 1_000, Source: "device:2", Sequence: 99, SourceGeneration: 999));

            var snapshot = await reconnected.InvokeAsync<JsonElement[]>("Snapshot", new[] { _site.TagA, _site.TagB });
            var only = Assert.Single(snapshot);
            Assert.Equal(_site.TagA, only.GetProperty("tagId").GetInt32());
            Assert.Equal(42.5, only.GetProperty("value").GetDouble());
            Assert.Equal("Good", only.GetProperty("quality").GetString());
            Assert.Equal(newTs, only.GetProperty("ts").GetInt64());
        }
        finally
        {
            cache.Remove(_site.TagA);
            cache.Remove(_site.TagB);
            if (previousA is not null) cache.Set(previousA);
            if (previousB is not null) cache.Set(previousB);
        }
    }

    private async Task<HubConnection> ConnectAsync(string token)
    {
        var connection = new HubConnectionBuilder()
            .WithUrl(new Uri(_site.Server.BaseAddress, "/hubs/realtime"), o =>
            {
                o.AccessTokenProvider = () => Task.FromResult<string?>(token);
                o.HttpMessageHandlerFactory = _ => _site.Server.CreateHandler();
                o.Transports = Microsoft.AspNetCore.Http.Connections.HttpTransportType.LongPolling;
            }).Build();
        await connection.StartAsync();
        return connection;
    }

    public class Site : IAsyncLifetime, IAsyncDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "scada-authz-" + Guid.NewGuid().ToString("N"));
        private WebApplicationFactory<Program>? _factory;
        private readonly Dictionary<string, string> _tokens = new();
        public Microsoft.AspNetCore.TestHost.TestServer Server => _factory!.Server;
        public IServiceProvider Services => _factory!.Services;
        public int AreaA, AreaB, DeviceA, DeviceB, TagA, TagB, AlarmA, AlarmB, WatchUserId, RevokeUserId;

        protected virtual void ConfigureServices(IServiceCollection services) { }

        protected virtual void ConfigureSettings(IWebHostBuilder b) { }

        private WebApplicationFactory<Program> CreateFactory(Action<IWebHostBuilder>? extra = null)
        {
            return new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
            {
                b.UseEnvironment("Development");
                b.UseSetting("Scada:ConfigDbPath", Path.Combine(_root, "config.db"));
                // 显式指定运行库路径：报警、命令、收件箱都在这里，落到全局目录会让并行测试互相污染。
                b.UseSetting("Scada:RuntimeDbPath", Path.Combine(_root, "runtime.db"));
                b.UseSetting("Scada:HistoryRoot", Path.Combine(_root, "history"));
                b.UseSetting("Scada:BackupRoot", Path.Combine(_root, "backups"));
                b.UseSetting("Scada:DiagnosticsRoot", Path.Combine(_root, "diag"));
                b.UseSetting("Scada:ReportsRoot", Path.Combine(_root, "reports"));
                b.UseSetting("Scada:ReportSchedulerEnabled", "false");
                b.UseSetting("Scada:SeedDemoData", "false");
                // 用例直接用 admin/admin123 建区域与设备；强制改密会把这些准备步骤全部挡在 428。
                // 该策略由 PasswordChangeTests 单独开启验证。
                b.UseSetting("Scada:RequirePasswordChangeOnFirstLogin", "false");
                b.UseSetting("Scada:FullBackupIntervalHours", "0");
                b.UseSetting("Scada:PushIntervalMs", "100");
                // 测试宿主的请求在 CI 覆盖率插桩/机器繁忙时可能超过生产默认 30s；放宽测试宿主预算避免误报 504。
                b.UseSetting("Scada:ReadRequestTimeoutSeconds", "120");
                // 测试站点不需要 EF/托管框架的 Debug 日志；避免慢测试把测试输出和 Playwright 日志淹没。
                b.UseSetting("Serilog:MinimumLevel:Override:Microsoft.EntityFrameworkCore", "Warning");
                b.UseSetting("Serilog:MinimumLevel:Override:Microsoft.Extensions.Hosting", "Warning");
                b.UseSetting("Jwt:Key", "authorization-tests-signing-key-0123456789abcdef");
                // 进程内测试宿主只监听明文 HTTP：显式放行，避免生产配置门禁挡住 Development 测试启动。
                b.UseSetting("Security:AllowInsecureHttp", "true");
                ConfigureSettings(b);
                b.ConfigureTestServices(ConfigureServices);
                extra?.Invoke(b);
            });
        }

        /// <summary>在标准站点配置之上追加宿主配置（供不启动完整流程的轻量测试使用）。</summary>
        public WebApplicationFactory<Program> WithWebHostBuilder(Action<IWebHostBuilder> configure) =>
            CreateFactory(configure);

        /// <summary>模拟服务重启：停止宿主（数据库与目录保留），再以相同配置启动。</summary>
        public async Task RestartAsync()
        {
            if (_factory is not null) await _factory.DisposeAsync();
            TestSqlite.ClearPools(_root);
            _tokens.Clear();
            _factory = CreateFactory();
            _ = _factory.Server;
        }

        public virtual async Task InitializeAsync()
        {
            Directory.CreateDirectory(_root);
            await TestDatabaseTemplate.CopyToAsync(_root);
            _factory = CreateFactory();
            _ = _factory.Server;
            var admin = await ClientAsync("admin", "admin123");
            AreaA = await IdAsync(await admin.PostAsJsonAsync("/api/areas", new { name = "A车间" }));
            AreaB = await IdAsync(await admin.PostAsJsonAsync("/api/areas", new { name = "B车间" }));
            DeviceA = await IdAsync(await admin.PostAsJsonAsync("/api/devices", DeviceRequest("A区设备", AreaA)));
            DeviceB = await IdAsync(await admin.PostAsJsonAsync("/api/devices", DeviceRequest("B区设备", AreaB)));
            // 这两个种子测点保持地址 0：对外 Modbus/OPC 用例按 Fixed 地址断言；其余测试建点走唯一地址。
            TagA = await IdAsync(await admin.PostAsJsonAsync("/api/tags", TagBody(DeviceA, "A温度", address: 0)));
            TagB = await IdAsync(await admin.PostAsJsonAsync("/api/tags", TagBody(DeviceB, "B温度", address: 0)));
            var operate = await IdAsync(await admin.PostAsJsonAsync("/api/roles", new { name = "区域操作员", permissions = new[] { "View", "Control", "AckAlarm" } }));
            var configure = await IdAsync(await admin.PostAsJsonAsync("/api/roles", new { name = "区域配置员", permissions = new[] { "View", "Configure" } }));
            var opA = await CreateUserAsync(admin, "opA");
            var cfgA = await CreateUserAsync(admin, "cfgA");
            WatchUserId = await CreateUserAsync(admin, "watchA");
            RevokeUserId = await CreateUserAsync(admin, "revokeA");
            await Ok(await admin.PutAsJsonAsync($"/api/users/{opA}/assignments", new { assignments = new[] { new { roleId = operate, areaId = AreaA } } }));
            await Ok(await admin.PutAsJsonAsync($"/api/users/{cfgA}/assignments", new { assignments = new[] { new { roleId = configure, areaId = AreaA } } }));
            await Ok(await admin.PutAsJsonAsync($"/api/users/{WatchUserId}/assignments", new { assignments = new[] { new { roleId = operate, areaId = AreaA } } }));
            await Ok(await admin.PutAsJsonAsync($"/api/users/{RevokeUserId}/assignments", new { assignments = new[] { new { roleId = operate, areaId = AreaA } } }));

            var factory = Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();
            await using var db = await factory.CreateDbContextAsync();
            var a = new AlarmEvent { TagId = TagA, DeviceId = DeviceA, Message = "A高温", StartTs = ScadaTime.NowMs() };
            var bAlarm = new AlarmEvent { TagId = TagB, DeviceId = DeviceB, Message = "B高温", StartTs = ScadaTime.NowMs() };
            db.AlarmEvents.AddRange(a, bAlarm);
            await db.SaveChangesAsync();
            AlarmA = a.Id; AlarmB = bAlarm.Id;
        }

        private static async Task Ok(HttpResponseMessage response)
        {
            if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        }

        private static async Task<int> CreateUserAsync(HttpClient admin, string name) =>
            await IdAsync(await admin.PostAsJsonAsync("/api/users", new { userName = name, password = "secret123", displayName = name, role = "None", enabled = true }));

        private static async Task<int> IdAsync(HttpResponseMessage response)
        {
            await Ok(response);
            return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        }

        public static object DeviceRequest(string name, int area) => new
        {
            name, protocol = "ModbusTcp", host = "127.0.0.1", port = 1502, stationNumber = 1, byteOrder = "ABCD", pollIntervalMs = 1000, timeoutMs = 500, enabled = false, areaId = area
        };

        private int _nextTagAddress = 1000;

        /// <summary>同一站点会在设备上反复建点；按 64 个寄存器留槽，Float/String 等不同长度都不会互相重叠。</summary>
        public int NextTagAddress() => Interlocked.Add(ref _nextTagAddress, 64);

        public object TagBody(int deviceId, string name, int? address = null) => new
        {
            deviceId, name, area = "HoldingRegister", address = address ?? NextTagAddress(), dataType = "Float", scale = 1.0, offset = 0.0, writable = true, archiveMode = "None", deadband = 0.0, archivePeriodSec = 600
        };

        public object DeviceBody(JsonElement device, int? area, string? name = null, int? pollIntervalMs = null) => new
        {
            name = name ?? device.GetProperty("name").GetString(), protocol = device.GetProperty("protocol").GetString(), host = device.GetProperty("host").GetString(),
            port = device.GetProperty("port").GetInt32(), stationNumber = device.GetProperty("stationNumber").GetInt32(), byteOrder = device.GetProperty("byteOrder").GetString(),
            pollIntervalMs = pollIntervalMs ?? device.GetProperty("pollIntervalMs").GetInt32(), timeoutMs = device.GetProperty("timeoutMs").GetInt32(), enabled = false, areaId = area
        };

        public async Task<string> TokenAsync(string user, string password = "secret123")
        {
            if (_tokens.TryGetValue(user, out var cached)) return cached;
            using var anonymous = _factory!.CreateClient();
            var response = await anonymous.PostAsJsonAsync("/api/auth/login", new { userName = user, password });
            await Ok(response);
            var token = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;
            _tokens[user] = token;
            return token;
        }

        public HttpClient CreateClient() => _factory!.CreateClient();

        public async Task<HttpClient> ClientAsync(string user, string? password = null)
        {
            var token = await TokenAsync(user, password ?? (user == "admin" ? "admin123" : "secret123"));
            var client = _factory!.CreateClient();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return client;
        }

        public async Task<OperationLog?> LastLogAsync(Func<OperationLog, bool> predicate)
        {
            var factory = Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();
            await using var runtime = await factory.CreateDbContextAsync();
            return (await runtime.OperationLogs.AsNoTracking().OrderByDescending(x => x.Id).Take(500).ToListAsync()).FirstOrDefault(predicate);
        }

        public virtual async Task DisposeAsync()
        {
            if (_factory is not null) await _factory.DisposeAsync();
            // 宿主停止后句柄释放是异步的：给一个自适应窗口，删不掉再交给进程退出兜底。
            await TestSqlite.TryDeleteDirectoryAsync(_root);
        }

        async ValueTask IAsyncDisposable.DisposeAsync() => await DisposeAsync();
    }
}
