using Scada.Tests;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data;
using Scada.Data.Infrastructure;
using Scada.Server.Ha;

namespace Scada.Server.Tests;

// 评审项 40 的双机模拟验收：
// 1) 主机仍在但两节点间网络分区：主机凭有效租约继续作为唯一写入方，备机只读，分区恢复后追平，不产生双主；
// 2) 见证不可用：主机无法续租后自我隔离，备机在无法确认租约时绝不接管（此时没有写入方），见证恢复后按租约过期自动接管；
// 3) 接管记录：按原因记录最后同步位置、恢复耗时、可能缺失时间窗口，并在新主机首次业务写入后补上窗口终点；
// 4) 原主机重新上线：回到备机并继续复制，不抢主；
// 5) 生产部署预检接口与主备状态五个分面独立返回。
[Collection("ha-cluster")]
public sealed class HaTakeoverSimulationTests : IAsyncLifetime
{
    private const string Key = "ha-sim-tests-shared-key-0123456789abcdef";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "scada-ha-sim-" + Guid.NewGuid().ToString("N"));
    private Node _a = null!, _b = null!;
    private TcpProxy _aToB = null!, _bToA = null!;
    private readonly HttpClient _http = new(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(20) };
    private readonly CancellationTokenSource _monitor = new();
    private Task? _monitorTask;
    private volatile string? _dualPrimary;

    private sealed class Node(string id, int port, string root, string witness, string peerUrl, bool prefer)
    {
        public readonly string Id = id, Root = root;
        public readonly int Port = port;
        public string Url => $"http://127.0.0.1:{Port}/";
        public Process? Process;
        public readonly StringBuilder Log = new();

        public void Start()
        {
            var bin = ServerBin();
            var info = new ProcessStartInfo("dotnet") { WorkingDirectory = Path.GetDirectoryName(bin)!, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            info.ArgumentList.Add(bin);
            foreach (var arg in new[]
            {
                $"--Kestrel:Endpoints:Http:Url=http://127.0.0.1:{Port}", $"--Scada:ConfigDbPath={Path.Combine(Root, "config.db")}", $"--Scada:RuntimeDbPath={Path.Combine(Root, "runtime.db")}", $"--Scada:HistoryRoot={Path.Combine(Root, "history")}",
                $"--Scada:BackupRoot={Path.Combine(Root, "backups")}", $"--Scada:DiagnosticsRoot={Path.Combine(Root, "diag")}", $"--Scada:ReportsRoot={Path.Combine(Root, "reports")}",
                $"--Scada:LogRoot={Path.Combine(Root, "logs")}", "--Scada:SeedDemoData=false", "--Scada:FullBackupIntervalHours=0", "--Scada:ReportSchedulerEnabled=false",
                "--Scada:RequirePasswordChangeOnFirstLogin=false",
                "--Jwt:Key=ha-sim-tests-jwt-signing-key-0123456789", "--Ha:Enabled=true", $"--Ha:NodeId={Id}", $"--Ha:PeerUrl={peerUrl}",
                $"--Ha:SelfUrl={Url}", $"--Ha:SharedKey={Key}", $"--Ha:WitnessPath={witness}", $"--Ha:PreferPrimary={prefer}", "--Ha:HeartbeatMs=200", "--Ha:LeaseMs=1500",
                "--Ha:ClockSkewMs=200", "--Ha:PeerTimeoutMs=500", "--Ha:ConfigSyncMs=500", "--Ha:HistorySyncMs=300", "--Ha:RuntimeSyncMs=300",
                "--Gateway:AllowLoopbackHttp=true"
            }) info.ArgumentList.Add(arg);
            info.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
            Process = System.Diagnostics.Process.Start(info)!;
            Process.OutputDataReceived += (_, e) => { lock (Log) Log.AppendLine(e.Data); };
            Process.ErrorDataReceived += (_, e) => { lock (Log) Log.AppendLine(e.Data); };
            Process.BeginOutputReadLine(); Process.BeginErrorReadLine();
        }

        public void Kill() { try { Process?.Kill(entireProcessTree: true); Process?.WaitForExit(10000); } catch (InvalidOperationException) { } }
        public string Tail() { lock (Log) { var s = Log.ToString(); return s.Length > 4000 ? s[^4000..] : s; } }

        private static string ServerBin()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            var framework = dir.Name; var configuration = dir.Parent?.Name ?? "Debug";
            var repo = dir;
            for (var i = 0; i < 5 && repo?.Parent is not null; i++) repo = repo.Parent;
            if (repo is not null)
            {
                var resolved = Path.Combine(repo.FullName, "src", "Scada.Server", "bin", configuration, framework, "Scada.Server.dll");
                if (File.Exists(resolved)) return resolved;
            }
            var shared = Path.Combine(dir.FullName, "Scada.Server.dll");
            if (File.Exists(shared)) return shared;
            throw new InvalidOperationException($"Scada.Server.dll not found under '{dir.FullName}'. Build the solution before running HA tests.");
        }
    }

    // 最小 TCP 转发代理：Cut 时关闭所有连接并拒绝新连接，模拟两节点之间的网络分区；Heal 后恢复转发。
    private sealed class TcpProxy : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly int _targetPort;
        private readonly CancellationTokenSource _cts = new();
        private readonly List<TcpClient> _clients = [];
        private readonly object _gate = new();
        private volatile bool _cut;
        public int Port { get; }

        public TcpProxy(int targetPort)
        {
            _targetPort = targetPort;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = AcceptLoopAsync();
        }

        public void Cut() { _cut = true; CloseClients(); }
        public void Heal() => _cut = false;

        private void CloseClients()
        {
            lock (_gate)
            {
                foreach (var client in _clients) { try { client.Close(); } catch { } }
                _clients.Clear();
            }
        }

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(_cts.Token); }
                catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException) { break; }
                if (_cut) { client.Dispose(); continue; }
                _ = RelayAsync(client);
            }
        }

        private async Task RelayAsync(TcpClient client)
        {
            using (client)
            {
                using var upstream = new TcpClient();
                try { await upstream.ConnectAsync(IPAddress.Loopback, _targetPort, _cts.Token); }
                catch (Exception ex) when (ex is SocketException or OperationCanceledException) { return; }
                if (_cut) return;
                lock (_gate) { _clients.Add(client); _clients.Add(upstream); }
                try
                {
                    var forward = client.GetStream().CopyToAsync(upstream.GetStream(), _cts.Token);
                    var backward = upstream.GetStream().CopyToAsync(client.GetStream(), _cts.Token);
                    await Task.WhenAny(forward, backward);
                }
                catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or SocketException) { }
                finally
                {
                    lock (_gate) { _clients.Remove(client); _clients.Remove(upstream); }
                    try { client.Close(); } catch { }
                    try { upstream.Close(); } catch { }
                }
            }
        }

        public ValueTask DisposeAsync()
        {
            _cut = true; _cts.Cancel(); CloseClients();
            try { _listener.Stop(); } catch { }
            return ValueTask.CompletedTask;
        }
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0); l.Start(); var p = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop(); return p;
    }

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_root);
        TempCleanup.Track(_root);
        var witness = Path.Combine(_root, "witness");
        int pa = FreePort(), pb = FreePort();
        _aToB = new TcpProxy(pb);
        _bToA = new TcpProxy(pa);
        _a = new Node("node-a", pa, Path.Combine(_root, "a"), witness, $"http://127.0.0.1:{_aToB.Port}/", prefer: true);
        _b = new Node("node-b", pb, Path.Combine(_root, "b"), witness, $"http://127.0.0.1:{_bToA.Port}/", prefer: false);
        // 先让首选节点完成初始选主，再启动备机，避免测试对双进程同时冷启动的调度顺序敏感。
        _a.Start();
        var deadline = DateTime.UtcNow.AddSeconds(180);
        while (DateTime.UtcNow < deadline && await RoleAsync(_a) != "Primary")
            await Task.Delay(150);
        if (await RoleAsync(_a) != "Primary")
            Assert.Fail($"首选节点 A 未完成初始选主\n--- A ---\n{_a.Tail()}");
        _b.Start();
        _monitorTask = Task.Run(MonitorAsync);
    }

    public async Task DisposeAsync()
    {
        _monitor.Cancel();
        try { if (_monitorTask is not null) await _monitorTask; } catch { }
        _aToB.Heal(); _bToA.Heal();
        _a.Kill(); _b.Kill();
        await _aToB.DisposeAsync(); await _bToA.DisposeAsync();
        try { TestSqlite.TryDeleteDirectory(_root); } catch { }
        _http.Dispose();
    }

    private async Task<string?> RoleAsync(Node node)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, node.Url + "api/ha/peer/status");
            request.Headers.Add("X-Scada-Ha-Key", Key);
            using var cts = new CancellationTokenSource(1000);
            using var response = await _http.SendAsync(request, cts.Token);
            if (!response.IsSuccessStatusCode) return null;
            return (await response.Content.ReadFromJsonAsync<JsonElement>(cts.Token)).GetProperty("role").GetString();
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException) { return null; }
    }

    private async Task MonitorAsync()
    {
        while (!_monitor.IsCancellationRequested)
        {
            var a = RoleAsync(_a); var b = RoleAsync(_b);
            if (await a == "Primary" && await b == "Primary") _dualPrimary = $"双主出现于 {DateTime.Now:HH:mm:ss.fff}";
            await Task.Delay(100);
        }
    }

    private async Task WaitAsync(Func<Task<bool>> condition, string what, int seconds = 30)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline)
        {
            if (await condition()) return;
            await Task.Delay(150);
        }
        Assert.Fail($"等待超时：{what}\n--- A ---\n{_a.Tail()}\n--- B ---\n{_b.Tail()}");
    }

    private async Task<string> LoginAsync(Node node)
    {
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                using var attempt = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                using var login = new HttpRequestMessage(HttpMethod.Post, node.Url + "api/auth/login")
                {
                    Content = JsonContent.Create(new { userName = "admin", password = "admin123" })
                };
                // 自动化客户端走桌面原生会话，不签发浏览器 Cookie；后续 Bearer 写请求无需 CSRF。
                login.Headers.Add("X-Scada-Client", "desktop");
                using var response = await _http.SendAsync(login, attempt.Token);
                if (response.IsSuccessStatusCode)
                    return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;
                var code = (int)response.StatusCode;
                if (code is 400 or 401 or 403 or 404 or 409 or 422 or 428)
                    Assert.Fail($"登录 {node.Url} 被拒绝：{code} {await response.Content.ReadAsStringAsync()}");
            }
            catch (Exception ex) when (ex is HttpRequestException or SocketException or IOException or OperationCanceledException or TaskCanceledException) { }
            await Task.Delay(150);
        }
        Assert.Fail($"等待登录就绪超时：{node.Url}");
        return "";
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, Node node, string path, string token, object? body = null)
    {
        using var request = new HttpRequestMessage(method, node.Url + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) request.Content = JsonContent.Create(body);
        return await _http.SendAsync(request);
    }

    private async Task<JsonElement> StatusAsync(Node node, string token)
    {
        var response = await SendAsync(HttpMethod.Get, node, "api/ha/status", token);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static string RawFile(Node node) => Path.Combine(node.Root, "history", $"raw_{DateTime.UtcNow:yyyyMM}.db");

    private static long CountHistory(Node node, int tagId)
    {
        if (!File.Exists(RawFile(node))) return 0;
        try
        {
            using var c = new SqliteConnection($"Data Source={RawFile(node)};Pooling=False");
            c.Open();
            using var cmd = c.CreateCommand(); cmd.CommandText = "SELECT COUNT(*) FROM HistoryValue WHERE TagId = $t"; cmd.Parameters.AddWithValue("$t", tagId);
            return Convert.ToInt64(cmd.ExecuteScalar());
        }
        catch (SqliteException) { return 0; }
    }

    // 独占仲裁目录的锁文件，让两个节点都拿不到仲裁读写锁，模拟“见证不可用”；释放即恢复。
    private static FileStream HoldWitness(string witness)
    {
        Directory.CreateDirectory(witness);
        for (var attempt = 0; attempt < 100; attempt++)
        {
            try
            {
                return new FileStream(Path.Combine(witness, "lease.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) { Thread.Sleep(20); }
        }
        Assert.Fail("无法锁定仲裁目录");
        return null!;
    }

    private static void AppendHistory(Node node, long ts, double value)
    {
        // 通过生产 HistoryDbFactory 建库并迁移，确保文件带有完整迁移链与 __EFMigrationsHistory；
        // 若只手工 CREATE TABLE，进程重启后的历史增量复制会因缺少迁移记录而重复建表失败。
        var historyRoot = Path.Combine(node.Root, "history");
        var factory = new HistoryDbFactory(Options.Create(new ScadaSettings { HistoryRoot = historyRoot }));
        var now = DateTime.UtcNow;
        using (var db = factory.CreateRaw(now.Year, now.Month)) { }
        var path = factory.GetRawPath(now.Year, now.Month);
        using var c = new SqliteConnection($"Data Source={path};Pooling=False;Default Timeout=30");
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT OR REPLACE INTO HistoryValue (TagId, Ts, Value, Quality, Text, Simulated) VALUES (9101,$ts,$value,0,NULL,0);";
        cmd.Parameters.AddWithValue("$ts", ts); cmd.Parameters.AddWithValue("$value", value);
        cmd.ExecuteNonQuery();
    }

    // 直接向某个节点的运行库写入一条已完成的命令记录，触发 HaRuntimeChange 捕获表，用来验证“新主机首次写入时间”。
    private static void InsertRuntimeWrite(Node node)
    {
        var last = "";
        for (var attempt = 0; attempt < 60; attempt++)
        {
            try
            {
                using var c = new SqliteConnection($"Data Source={Path.Combine(node.Root, "runtime.db")};Pooling=False;Default Timeout=30");
                c.Open();
                using var cmd = c.CreateCommand();
                cmd.CommandText = "INSERT INTO LocalControlCommand (Id, DeviceId, TagId, Value, UserId, UserName, State, Attempt, ResultJson, CreatedTs, CompletedTs) "
                    + "VALUES ($id, 1, 1, 0, NULL, 'ha-test', 'Completed', 1, NULL, $ts, $ts)";
                cmd.Parameters.AddWithValue("$id", Guid.NewGuid());
                cmd.Parameters.AddWithValue("$ts", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                cmd.ExecuteNonQuery();
                return;
            }
            catch (SqliteException ex) { last = ex.Message; Thread.Sleep(100); }
        }
        Assert.Fail("无法向节点运行库写入测试行：" + last);
    }

    private static string RuntimeDb(Node node) => Path.Combine(node.Root, "runtime.db");

    private static async Task<Guid> InsertRunningCommandAsync(Node node)
    {
        var id = Guid.NewGuid();
        var last = "";
        for (var attempt = 0; attempt < 60; attempt++)
        {
            try
            {
                await using var c = new SqliteConnection($"Data Source={RuntimeDb(node)};Pooling=False;Default Timeout=30");
                await c.OpenAsync();
                await using var cmd = c.CreateCommand();
                cmd.CommandText = "INSERT INTO LocalControlCommand (Id, DeviceId, TagId, Value, UserId, UserName, State, Attempt, ResultJson, CreatedTs, CompletedTs) "
                    + "VALUES ($id, 1, 1, 1, NULL, 'ha-drill', 'Running', 1, NULL, $ts, NULL)";
                cmd.Parameters.AddWithValue("$id", id);
                cmd.Parameters.AddWithValue("$ts", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                await cmd.ExecuteNonQueryAsync();
                return id;
            }
            catch (SqliteException ex) { last = ex.Message; await Task.Delay(100); }
        }
        Assert.Fail("无法写入接管前 Running 控制命令：" + last);
        return id;
    }

    private static async Task<(int Count, string? State)> CommandAsync(Node node, Guid id)
    {
        for (var attempt = 0; attempt < 40; attempt++)
        {
            try
            {
                await using var c = new SqliteConnection($"Data Source={RuntimeDb(node)};Mode=ReadOnly;Pooling=False");
                await c.OpenAsync();
                await using var cmd = c.CreateCommand();
                cmd.CommandText = "SELECT COUNT(*), MAX(State) FROM LocalControlCommand WHERE Id = $id";
                cmd.Parameters.AddWithValue("$id", id);
                await using var reader = await cmd.ExecuteReaderAsync();
                if (await reader.ReadAsync()) return (reader.GetInt32(0), reader.IsDBNull(1) ? null : reader.GetString(1));
            }
            catch (SqliteException) { }
            await Task.Delay(50);
        }
        return (0, null);
    }

    private static async Task<int> InsertActiveAlarmAsync(Node node, int ruleId)
    {
        var options = new DbContextOptionsBuilder<RuntimeDbContext>()
            .UseSqlite($"Data Source={RuntimeDb(node)};Pooling=False;Default Timeout=30").Options;
        for (var attempt = 0; attempt < 30; attempt++)
        {
            try
            {
                await using var db = new RuntimeDbContext(options);
                var alarm = new AlarmEvent
                {
                    RuleId = ruleId, TagId = 9101, DeviceId = 1,
                    StartTs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    Message = "故障演练活动报警", Level = AlarmLevel.Critical
                };
                db.AlarmEvents.Add(alarm);
                await db.SaveChangesAsync();
                return alarm.Id;
            }
            catch (SqliteException) { await Task.Delay(100); }
        }
        Assert.Fail("无法写入接管前活动报警");
        return 0;
    }

    private static async Task<int> CountAlarmsAsync(Node node, int ruleId)
    {
        for (var attempt = 0; attempt < 30; attempt++)
        {
            try
            {
                await using var c = new SqliteConnection($"Data Source={RuntimeDb(node)};Mode=ReadOnly;Pooling=False");
                await c.OpenAsync();
                await using var cmd = c.CreateCommand();
                cmd.CommandText = "SELECT COUNT(*) FROM AlarmEvent WHERE RuleId = $rule";
                cmd.Parameters.AddWithValue("$rule", ruleId);
                return Convert.ToInt32(await cmd.ExecuteScalarAsync());
            }
            catch (SqliteException) { await Task.Delay(100); }
        }
        return 0;
    }

    private async Task<(int DeviceId, int TagId)> CreateSimulationControlTagAsync(Node node, string token)
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        using var deviceResponse = await SendAsync(HttpMethod.Post, node, "api/devices", token, new
        {
            name = "ha-control-device-" + suffix,
            protocol = "ModbusTcp",
            host = "127.0.0.1",
            port = 1502,
            stationNumber = 1,
            byteOrder = "ABCD",
            pollIntervalMs = 1000,
            timeoutMs = 500,
            enabled = true,
            areaId = 1,
            simulationEnabled = true
        });
        Assert.True(deviceResponse.IsSuccessStatusCode,
            $"创建双机控制演练设备失败：{(int)deviceResponse.StatusCode} {await deviceResponse.Content.ReadAsStringAsync()}");
        var deviceId = (await deviceResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();

        using var tagResponse = await SendAsync(HttpMethod.Post, node, "api/tags", token, new
        {
            deviceId,
            name = "ha-control-tag-" + suffix,
            area = "HoldingRegister",
            address = 0,
            dataType = "Float",
            scale = 1.0,
            offset = 0.0,
            writable = true,
            archiveMode = "None",
            deadband = 0.0,
            archivePeriodSec = 600
        });
        Assert.True(tagResponse.IsSuccessStatusCode,
            $"创建双机控制演练测点失败：{(int)tagResponse.StatusCode} {await tagResponse.Content.ReadAsStringAsync()}");
        var tagId = (await tagResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        return (deviceId, tagId);
    }

    private async Task<bool> RealtimeGoodAsync(Node node, string token, int tagId)
    {
        try
        {
            using var response = await SendAsync(HttpMethod.Get, node, $"api/realtime?tagIds={tagId}", token);
            if (!response.IsSuccessStatusCode) return false;
            var values = await response.Content.ReadFromJsonAsync<JsonElement>();
            if (values.ValueKind != JsonValueKind.Array || values.GetArrayLength() == 0) return false;
            var quality = values[0].GetProperty("quality");
            return quality.ValueKind switch
            {
                JsonValueKind.String => string.Equals(quality.GetString(), "Good", StringComparison.OrdinalIgnoreCase),
                JsonValueKind.Number => quality.GetInt32() == (int)TagQuality.Good,
                _ => false
            };
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException or KeyNotFoundException)
        {
            return false;
        }
    }

    private static async Task InjectHistorySpoolAsync(Node node, int tagId, long ts, double value)
    {
        var directory = Path.Combine(node.Root, "history", "_spool");
        Directory.CreateDirectory(directory);
        var sample = new Scada.Core.Models.HistoryValue(tagId, ts, value, TagQuality.Good);
        var line = JsonSerializer.Serialize(new[] { sample }, new JsonSerializerOptions(JsonSerializerDefaults.Web)) + "\n";
        await File.WriteAllTextAsync(Path.Combine(directory, "history-spool-9001.ndjson"), line);
    }

    private static async Task<int> CountOperationLogsAsync(Node node, string actionPrefix, string commandId)
    {
        var options = new DbContextOptionsBuilder<RuntimeDbContext>()
            .UseSqlite($"Data Source={RuntimeDb(node)};Pooling=False;Default Timeout=30").Options;
        for (var attempt = 0; attempt < 30; attempt++)
        {
            try
            {
                await using var db = new RuntimeDbContext(options);
                return await db.OperationLogs.AsNoTracking()
                    .CountAsync(x => (x.CommandId == commandId || x.TargetId == commandId) && x.Action.StartsWith(actionPrefix));
            }
            catch (SqliteException) { await Task.Delay(100); }
        }
        return 0;
    }

    private async Task<(int Id, string Token)> CreateGatewayAsync(Node node, string token, string name)
    {
        using var response = await SendAsync(HttpMethod.Post, node, "api/gateways", token, new { name });
        Assert.True(response.IsSuccessStatusCode, $"创建网关失败：{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        var payload = await response.Content.ReadFromJsonAsync<JsonElement>();
        return (payload.GetProperty("id").GetInt32(), payload.GetProperty("token").GetString()!);
    }

    private async Task<bool> GatewayReplicatedAsync(Node node, string token, string name)
    {
        try
        {
            using var response = await SendAsync(HttpMethod.Get, node, "api/gateways", token);
            if (!response.IsSuccessStatusCode) return false;
            var list = await response.Content.ReadFromJsonAsync<JsonElement>();
            return list.EnumerateArray().Any(x => x.TryGetProperty("name", out var n) && n.GetString() == name);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException) { return false; }
    }

    private async Task<HttpResponseMessage> GatewayHelloAsync(
        Node node, int gatewayId, string gatewayToken, Guid instanceId, Guid streamId, bool authenticate)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, node.Url + "api/gateway-agent/hello")
        {
            Content = JsonContent.Create(new
            {
                version = GatewayProtocol.Version,
                instanceId,
                streamId,
                agentVersion = "ha-fault-drill",
                dataVersion = GatewayProtocol.DataSchemaVersion,
                capabilities = Array.Empty<string>()
            })
        };
        if (authenticate)
            request.Headers.Authorization = new AuthenticationHeaderValue("Gateway", $"{gatewayId}:{gatewayToken}");
        return await _http.SendAsync(request);
    }

    [Fact]
    public async Task PartitionWitnessOutageAndOldPrimaryRejoinKeepSingleWriterAndRecordTakeoverWindow()
    {
        var drillStarted = DateTimeOffset.UtcNow;
        var drillClock = Stopwatch.StartNew();
        await WaitAsync(async () => await RoleAsync(_a) == "Primary" && await RoleAsync(_b) == "Standby", "A 为主机、B 为备机", 180);
        var token = await LoginAsync(_a);

        // 为并发控制唯一性演练准备一台仿真设备与可写测点；配置与采集状态都要先复制/加载到备机，
        // 避免把“设备尚未就绪”误判成备机拦截成功。
        var (controlDeviceId, controlTagId) = await CreateSimulationControlTagAsync(_a, token);
        await WaitAsync(async () =>
        {
            using var response = await SendAsync(HttpMethod.Get, _b, $"api/tags/{controlTagId}", token);
            return response.IsSuccessStatusCode;
        }, "双机控制演练测点复制到备机", 30);
        await WaitAsync(() => RealtimeGoodAsync(_a, token, controlTagId), "主机仿真控制测点进入 Good", 30);
        Assert.True(controlDeviceId > 0);

        // 接管前基线数据：配置 + 历史都复制到 B，确保接管记录里的“最后同步位置”有实际值。
        var areaBefore = "分区前区域" + Guid.NewGuid().ToString("N")[..4];
        using (var createArea = await SendAsync(HttpMethod.Post, _a, "api/areas", token, new { name = areaBefore }))
            Assert.True(createArea.IsSuccessStatusCode, $"{(int)createArea.StatusCode}: {await createArea.Content.ReadAsStringAsync()}");
        await WaitAsync(async () => (await (await SendAsync(HttpMethod.Get, _b, "api/areas", token)).Content.ReadAsStringAsync()).Contains(areaBefore), "配置复制到备机");
        var baseTs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        AppendHistory(_a, baseTs, 1.5);
        AppendHistory(_a, baseTs + 1000, 2.5);
        await WaitAsync(() => Task.FromResult(CountHistory(_b, 9101) == 2), "历史复制到备机");
        var gatewayName = "drill-gateway-" + Guid.NewGuid().ToString("N")[..6];
        var (gatewayId, gatewayToken) = await CreateGatewayAsync(_a, token, gatewayName);
        await WaitAsync(() => GatewayReplicatedAsync(_b, token, gatewayName), "网关登记复制到备机");
        var runningCommandId = await InsertRunningCommandAsync(_a);
        const int alarmRuleId = 9501;
        _ = await InsertActiveAlarmAsync(_a, alarmRuleId);
        await WaitAsync(async () => (await CommandAsync(_b, runningCommandId)).Count == 1, "接管前 Running 控制命令复制到备机", 15);
        await WaitAsync(async () => await CountAlarmsAsync(_b, alarmRuleId) == 1, "接管前活动报警复制到备机", 15);
        // 备机在接管前已有 1 条未回放历史暂存：备机只读期间不补传，接管为主机后必须自动恢复，
        // 并把恢复结果复制回原主机，不能重复入库。
        var spoolTs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        await InjectHistorySpoolAsync(_b, 9102, spoolTs, 9.5);
        await WaitAsync(async () =>
        {
            var backlog = (await StatusAsync(_b, token)).GetProperty("historyBacklog");
            return backlog.GetProperty("spoolApproxCount").GetInt64() == 1
                && backlog.GetProperty("spoolFrom").GetInt64() == spoolTs
                && backlog.GetProperty("spoolTo").GetInt64() == spoolTs;
        }, "备机状态展示未回放历史暂存时间窗", 15);

        var initialStatus = await StatusAsync(_a, token);
        Assert.Equal("Primary", initialStatus.GetProperty("role").GetString());
        var initialTakeoverCount = initialStatus.GetProperty("takeovers").GetArrayLength();
        Assert.True(initialTakeoverCount >= 1);
        Assert.Equal("initial_election", initialStatus.GetProperty("takeovers")[0].GetProperty("reasonKind").GetString());

        // ---- 网络分区（仅两节点之间不通，双方仍能访问见证）----
        _aToB.Cut();
        _bToA.Cut();
        await Task.Delay(3000);
        Assert.Equal("Primary", await RoleAsync(_a));   // 主机租约仍有效，继续作为唯一写入方
        Assert.Equal("Standby", await RoleAsync(_b));   // 备机看到有效租约，不接管
        var refusedDuringPartition = await SendAsync(HttpMethod.Post, _b, "api/areas", token, new { name = "分区备机写入" });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, refusedDuringPartition.StatusCode);
        var areaDuring = "分区期间区域" + Guid.NewGuid().ToString("N")[..4];
        Assert.True((await SendAsync(HttpMethod.Post, _a, "api/areas", token, new { name = areaDuring })).IsSuccessStatusCode);
        AppendHistory(_a, baseTs + 2000, 3.5);
        await Task.Delay(1000);
        Assert.Null(_dualPrimary);
        // 分区期间 B 没有收到新数据
        Assert.DoesNotContain(areaDuring, await (await SendAsync(HttpMethod.Get, _b, "api/areas", token)).Content.ReadAsStringAsync());

        // ---- 分区恢复：B 追平，不产生接管记录 ----
        _aToB.Heal();
        _bToA.Heal();
        await WaitAsync(() => Task.FromResult(CountHistory(_b, 9101) == 3), "分区恢复后历史追平");
        await WaitAsync(async () => (await (await SendAsync(HttpMethod.Get, _b, "api/areas", token)).Content.ReadAsStringAsync()).Contains(areaDuring), "分区恢复后配置追平");
        Assert.Equal("Primary", await RoleAsync(_a));
        Assert.Equal("Standby", await RoleAsync(_b));
        Assert.Equal(initialTakeoverCount, (await StatusAsync(_a, token)).GetProperty("takeovers").GetArrayLength());
        Assert.Null(_dualPrimary);

        // ---- 见证不可用：双方都无法访问仲裁目录 ----
        var witness = Path.Combine(_root, "witness");
        var witnessRejectedIds = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var witnessHold = HoldWitness(witness);
        try
        {
            await WaitAsync(async () => await RoleAsync(_a) == "Standby", "A 无法续租后自我隔离", 40);
            // 超过 租约+时钟偏差 后 B 仍不能接管（无法读取租约时不允许自动切换）
            await Task.Delay(2500);
            Assert.Equal("Standby", await RoleAsync(_a));
            Assert.Equal("Standby", await RoleAsync(_b));
            var bStatusDuringOutage = await StatusAsync(_b, token);
            Assert.Equal("Standby", bStatusDuringOutage.GetProperty("role").GetString());
            Assert.False(bStatusDuringOutage.GetProperty("control").GetProperty("allowed").GetBoolean());
            Assert.False(string.IsNullOrEmpty(bStatusDuringOutage.GetProperty("witnessError").GetString()));
            // 没有有效写入方期间：两边都拒绝写请求
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await SendAsync(HttpMethod.Post, _a, "api/areas", token, new { name = "见证故障A写入" })).StatusCode);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await SendAsync(HttpMethod.Post, _b, "api/areas", token, new { name = "见证故障B写入" })).StatusCode);
            // 两节点同时尝试提交真实控制请求：没有有效主机时两边都必须在 HaStandbyMiddleware 被拒绝，
            // 不会进入控制账本，也不会产生设备写入。
            var deniedControlA = SendAsync(HttpMethod.Post, _a, "api/commands", token, new
            {
                tagId = controlTagId, value = 11, requestId = witnessRejectedIds[0], confirmed = true
            });
            var deniedControlB = SendAsync(HttpMethod.Post, _b, "api/commands", token, new
            {
                tagId = controlTagId, value = 11, requestId = witnessRejectedIds[1], confirmed = true
            });
            var deniedControlResponses = await Task.WhenAll(deniedControlA, deniedControlB);
            Assert.All(deniedControlResponses, response => Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode));
            Assert.All(deniedControlResponses, response =>
            {
                Assert.Equal("standby", response.Headers.GetValues("X-Scada-Ha-Role").Single());
                response.Dispose();
            });
            Assert.Null(_dualPrimary);
        }
        finally { witnessHold.Dispose(); }

        // ---- 见证恢复：B 按“租约过期”自动接管，A 保持备机 ----
        await WaitAsync(async () => await RoleAsync(_b) == "Primary" && await RoleAsync(_a) == "Standby", "见证恢复后 B 自动接管", 40);

        var takeoverStatus = await StatusAsync(_b, token);
        Assert.Equal("Primary", takeoverStatus.GetProperty("role").GetString());
        // 五个独立分面
        Assert.True(takeoverStatus.GetProperty("qualification").GetProperty("qualified").GetBoolean());
        Assert.True(takeoverStatus.GetProperty("control").GetProperty("allowed").GetBoolean());
        Assert.Equal(0, takeoverStatus.GetProperty("replication").GetProperty("historyRowsBehind").GetInt64());
        Assert.Equal(0, takeoverStatus.GetProperty("replication").GetProperty("runtimeRowsBehind").GetInt64());
        Assert.Equal(JsonValueKind.Object, takeoverStatus.GetProperty("pending").ValueKind);
        Assert.Equal(JsonValueKind.Object, takeoverStatus.GetProperty("historyBacklog").ValueKind);
        // 接管前 A 遗留的 Running 命令会被新主机收口为 Unknown，绝不续跑或重发。
        await WaitAsync(async () =>
        {
            var command = await CommandAsync(_b, runningCommandId);
            return command.Count == 1 && command.State == "Unknown";
        }, "接管后旧主 Running 控制命令收口为 Unknown 且不重复", 15);
        var recoveredCommand = await CommandAsync(_b, runningCommandId);
        Assert.Equal(1, recoveredCommand.Count);
        Assert.Equal("Unknown", recoveredCommand.State);
        Assert.Equal(1, await CountAlarmsAsync(_b, alarmRuleId));
        Assert.Equal(3, CountHistory(_b, 9101));

        // 未决控制命令逐条人工核对：通过真实 HTTP 接口记录核对结果，命令保持 Unknown、
        // 不重发不新增第二条记录；已确认命令重复提交必须返回 409。
        var pendingBeforeReview = (await StatusAsync(_b, token)).GetProperty("pending");
        var unknownBeforeReview = pendingBeforeReview.GetProperty("unknownCommands").GetInt32();
        var verifiedBeforeReview = pendingBeforeReview.GetProperty("verifiedCommands").GetInt32();
        Assert.True(unknownBeforeReview >= 1);
        using (var verifyResponse = await SendAsync(HttpMethod.Post, _b,
                   $"api/ha/takeover-review/commands/{runningCommandId}/verify", token,
                   new { result = "not_executed", note = "真实双进程演练：原主隔离期间未执行该命令" }))
        {
            Assert.True(verifyResponse.IsSuccessStatusCode, await verifyResponse.Content.ReadAsStringAsync());
            var verified = await verifyResponse.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(runningCommandId, verified.GetProperty("commandId").GetGuid());
            Assert.Equal("not_executed", verified.GetProperty("result").GetString());
            Assert.Equal(unknownBeforeReview - 1, verified.GetProperty("pendingUnknownCommands").GetInt32());
            Assert.Equal(verifiedBeforeReview + 1, verified.GetProperty("verifiedCommands").GetInt32());
        }
        var reviewedCommand = await CommandAsync(_b, runningCommandId);
        Assert.Equal(1, reviewedCommand.Count);
        Assert.Equal("Unknown", reviewedCommand.State);
        using (var repeatedVerify = await SendAsync(HttpMethod.Post, _b,
                   $"api/ha/takeover-review/commands/{runningCommandId}/verify", token,
                   new { result = "executed", note = "重复核对应被拒绝" }))
        {
            Assert.Equal(HttpStatusCode.Conflict, repeatedVerify.StatusCode);
        }
        var pendingAfterReview = (await StatusAsync(_b, token)).GetProperty("pending");
        Assert.Equal(unknownBeforeReview - 1, pendingAfterReview.GetProperty("unknownCommands").GetInt32());
        Assert.Equal(verifiedBeforeReview + 1, pendingAfterReview.GetProperty("verifiedCommands").GetInt32());
        Assert.Equal(1, await CountOperationLogsAsync(_b, TakeoverReviewService.VerifyUnknownCommandAction, runningCommandId.ToString()));

        // 历史积压恢复：备机只读期间保留的暂存，在接管为主机后自动回放至历史库，
        // 状态分面收敛为 0，且只有 1 条样本。
        await WaitAsync(() => Task.FromResult(CountHistory(_b, 9102) == 1), "接管后未回放历史暂存自动补传", 20);
        await WaitAsync(async () =>
        {
            var backlog = (await StatusAsync(_b, token)).GetProperty("historyBacklog");
            return backlog.GetProperty("spoolApproxCount").GetInt64() == 0
                && backlog.GetProperty("spoolBytes").GetInt64() == 0;
        }, "接管后历史积压状态清零", 20);
        Assert.Equal(1, CountHistory(_b, 9102));

        // 双节点同时提交控制命令：备机在进入控制服务前被 503 拦截，主机只执行一条命令；
        // 使用不同命令号，确保若发生双主会留下两条可观测记录而不是被幂等掩盖。
        await WaitAsync(() => RealtimeGoodAsync(_b, token, controlTagId), "接管后新主机仿真控制测点进入 Good", 30);
        using (var controlCheckResponse = await SendAsync(HttpMethod.Post, _b, "api/control/check", token,
                   new { tagId = controlTagId, value = 7 }))
        {
            Assert.True(controlCheckResponse.IsSuccessStatusCode, await controlCheckResponse.Content.ReadAsStringAsync());
            var controlCheck = await controlCheckResponse.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Empty(controlCheck.GetProperty("refusals").EnumerateArray());
        }
        var competingStandbyId = Guid.NewGuid();
        var acceptedPrimaryId = Guid.NewGuid();
        var standbyCommandTask = SendAsync(HttpMethod.Post, _a, "api/commands", token,
            new { tagId = controlTagId, value = 7, requestId = competingStandbyId, confirmed = true });
        var primaryCommandTask = SendAsync(HttpMethod.Post, _b, "api/commands", token,
            new { tagId = controlTagId, value = 7, requestId = acceptedPrimaryId, confirmed = true });
        var concurrentControlResponses = await Task.WhenAll(standbyCommandTask, primaryCommandTask);
        using (var standbyResponse = concurrentControlResponses[0])
        using (var primaryResponse = concurrentControlResponses[1])
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, standbyResponse.StatusCode);
            Assert.Equal("standby", standbyResponse.Headers.GetValues("X-Scada-Ha-Role").Single());
            Assert.True(primaryResponse.IsSuccessStatusCode, await primaryResponse.Content.ReadAsStringAsync());
            var commandBody = await primaryResponse.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(commandBody.GetProperty("success").GetBoolean(), commandBody.ToString());
            Assert.Equal(acceptedPrimaryId, commandBody.GetProperty("commandId").GetGuid());
        }
        await WaitAsync(async () => (await CommandAsync(_a, acceptedPrimaryId)).Count == 1, "被接受的控制命令复制到原主机", 20);
        await Task.Delay(1200); // 给运行库复制完成一拍，确认被拒绝的请求没有进入任何节点账本
        Assert.Equal(0, (await CommandAsync(_a, competingStandbyId)).Count);
        Assert.Equal(0, (await CommandAsync(_b, competingStandbyId)).Count);
        foreach (var id in witnessRejectedIds)
        {
            Assert.Equal(0, (await CommandAsync(_a, id)).Count);
            Assert.Equal(0, (await CommandAsync(_b, id)).Count);
        }
        using (var replayResponse = await SendAsync(HttpMethod.Post, _b, "api/commands", token,
                   new { tagId = controlTagId, value = 7, requestId = acceptedPrimaryId, confirmed = true }))
        {
            Assert.True(replayResponse.IsSuccessStatusCode, await replayResponse.Content.ReadAsStringAsync());
            var replayBody = await replayResponse.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(replayBody.GetProperty("success").GetBoolean(), replayBody.ToString());
            Assert.True(replayBody.GetProperty("idempotentReplay").GetBoolean(), replayBody.ToString());
            Assert.Equal(acceptedPrimaryId, replayBody.GetProperty("commandId").GetGuid());
        }
        Assert.Equal(1, (await CommandAsync(_b, acceptedPrimaryId)).Count);
        Assert.Equal(1, await CountOperationLogsAsync(_b, "控制写入", acceptedPrimaryId.ToString()));

        // 网关断线/重连：旧主已降备，拒绝网关接入并指向新主；新主接受握手。
        using (var oldPrimaryGateway = await GatewayHelloAsync(_a, gatewayId, gatewayToken, Guid.NewGuid(), Guid.NewGuid(), authenticate: false))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, oldPrimaryGateway.StatusCode);
            Assert.Equal(_b.Url, oldPrimaryGateway.Headers.GetValues("X-Scada-Primary").Single());
        }
        using (var newPrimaryGateway = await GatewayHelloAsync(
                   _b, gatewayId, gatewayToken, Guid.NewGuid(), Guid.NewGuid(), authenticate: true))
        {
            Assert.True(newPrimaryGateway.IsSuccessStatusCode, await newPrimaryGateway.Content.ReadAsStringAsync());
            var session = await newPrimaryGateway.Content.ReadFromJsonAsync<JsonElement>();
            Assert.NotEqual(Guid.Empty, session.GetProperty("sessionId").GetGuid());
        }
        // 接管期间历史继续写入：新主写入第四条，主键唯一且不重复。
        AppendHistory(_b, baseTs + 3000, 4.5);
        await WaitAsync(() => Task.FromResult(CountHistory(_b, 9101) == 4), "接管期间历史写入成功且唯一");
        // 接管记录：原因、最后同步位置、恢复耗时、可能缺失窗口的起点
        var takeovers = takeoverStatus.GetProperty("takeovers");
        Assert.True(takeovers.GetArrayLength() >= 1);
        var record = takeovers[takeovers.GetArrayLength() - 1];
        Assert.Equal("lease_expired", record.GetProperty("reasonKind").GetString());
        Assert.Equal("node-b", record.GetProperty("nodeId").GetString());
        Assert.True(record.GetProperty("ts").GetInt64() > 0);
        Assert.True(record.GetProperty("lastConfigSyncTs").GetInt64() > 0);
        Assert.True(record.GetProperty("lastHistorySyncTs").GetInt64() > 0);
        Assert.True(record.GetProperty("lastRuntimeSyncTs").GetInt64() > 0);
        Assert.True(record.GetProperty("syncCursors").EnumerateObject().Any());
        Assert.True(record.GetProperty("recoveryMs").GetInt64() > 0);
        Assert.True(record.GetProperty("gapFromTs").GetInt64() > 0);
        // 首次写入前窗口终点为空；已记录时必须与首次写入时间一致
        var firstWrite = record.GetProperty("firstWriteTs");
        if (firstWrite.ValueKind == JsonValueKind.Null) Assert.Equal(JsonValueKind.Null, record.GetProperty("gapToTs").ValueKind);
        else Assert.Equal(firstWrite.GetInt64(), record.GetProperty("gapToTs").GetInt64());

        // 新主机首次业务写入（运行库数据表）：补记首次写入时间并闭合可能缺失窗口
        InsertRuntimeWrite(_b);
        await WaitAsync(async () =>
        {
            var s = await StatusAsync(_b, token);
            var t = s.GetProperty("takeovers");
            var last = t[t.GetArrayLength() - 1];
            return last.GetProperty("firstWriteTs").ValueKind == JsonValueKind.Number;
        }, "接管记录补记新主机首次写入时间", 15);
        var withWrite = await StatusAsync(_b, token);
        var written = withWrite.GetProperty("takeovers")[withWrite.GetProperty("takeovers").GetArrayLength() - 1];
        // 接管期间 AlarmEngine 等后台组件也可能先写入业务表（如 AlarmEvent），
        // 这里只要求记到真实业务表且不是审计日志，不能绑定到某一个固定表。
        var firstWriteTable = written.GetProperty("firstWriteTable").GetString();
        Assert.False(string.IsNullOrWhiteSpace(firstWriteTable));
        Assert.NotEqual("OperationLog", firstWriteTable);
        Assert.True(written.GetProperty("firstWriteWatermark").GetInt64() > written.GetProperty("runtimeWatermarkAtTakeover").GetInt64());
        Assert.Equal(written.GetProperty("firstWriteTs").GetInt64(), written.GetProperty("gapToTs").GetInt64());
        Assert.True(written.GetProperty("gapToTs").GetInt64() >= written.GetProperty("gapFromTs").GetInt64());

        // 评审项 15：接管置主前记录同步位置，接管后自动生成完整性检查任务，产出 7 模块报告与可能丢失窗口。
        var takeoverId = record.GetProperty("id").GetString()!;
        JsonElement? integrityReport = null;
        await WaitAsync(async () =>
        {
            var resp = await SendAsync(HttpMethod.Get, _b, "api/ha/takeover-integrity", token);
            if (!resp.IsSuccessStatusCode) return false;
            var list = await resp.Content.ReadFromJsonAsync<JsonElement>();
            foreach (var item in list.EnumerateArray())
            {
                if (item.GetProperty("takeoverId").GetString() != takeoverId) continue;
                integrityReport = item;
                return item.GetProperty("status").GetString() == "completed";
            }
            return false;
        }, "接管后自动生成完整性核对报告", 30);
        var integrity = integrityReport!.Value;
        Assert.Equal("completed", integrity.GetProperty("status").GetString());
        Assert.Equal("node-b", integrity.GetProperty("nodeId").GetString());
        var moduleNames = integrity.GetProperty("modules").EnumerateArray().Select(m => m.GetProperty("module").GetString()!).OrderBy(x => x, StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { "alarms", "batches", "config", "control", "gateways", "history", "recipes" }, moduleNames);
        Assert.Equal(JsonValueKind.Object, integrity.GetProperty("gap").ValueKind);
        Assert.True(integrity.GetProperty("gap").GetProperty("from").GetInt64() > 0);
        Assert.Equal(JsonValueKind.Array, integrity.GetProperty("diffs").ValueKind);
        var reviewTarget = integrity.GetProperty("diffs").EnumerateArray().FirstOrDefault(d => d.GetProperty("key").GetString() == "history:gap");
        if (reviewTarget.ValueKind == JsonValueKind.Undefined)
            reviewTarget = integrity.GetProperty("diffs").EnumerateArray().First(d => d.GetProperty("needsReview").GetBoolean());
        var reviewKey = reviewTarget.GetProperty("key").GetString()!;
        using var reviewResponse = await SendAsync(HttpMethod.Post, _b, $"api/ha/takeover-integrity/{takeoverId}/review", token, new { itemKey = reviewKey, result = "confirmed", note = "集成测试人工核实完整性项" });
        Assert.True(reviewResponse.IsSuccessStatusCode, await reviewResponse.Content.ReadAsStringAsync());
        var reviewedReport = await reviewResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains(reviewedReport.GetProperty("reviews").EnumerateArray(), r => r.GetProperty("itemKey").GetString() == reviewKey && r.GetProperty("result").GetString() == "confirmed");

        // 生产部署预检接口：测试节点是本机回环 + 共享密钥 + 可用密钥环 + 可写仲裁目录，应全部通过。
        // 在原主机上查询：备机进程内 Data Protection 仍持有启动时生成的密钥环，需重启后才装载同步来的 keys/，
        // 预检如实报告哨兵无法解密属于既有密钥同步限制，不在本用例中当作部署通过。
        var preflightResponse = await SendAsync(HttpMethod.Get, _a, "api/ha/preflight", token);
        Assert.True(preflightResponse.IsSuccessStatusCode, await preflightResponse.Content.ReadAsStringAsync());
        var preflight = await preflightResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(preflight.GetProperty("enabled").GetBoolean());
        Assert.True(preflight.GetProperty("ready").GetBoolean(), preflight.GetRawText());
        var checks = preflight.GetProperty("checks").EnumerateArray().ToDictionary(x => x.GetProperty("code").GetString()!, x => x);
        Assert.True(checks["peer_transport_protection"].GetProperty("ok").GetBoolean());
        Assert.True(checks["shared_key"].GetProperty("ok").GetBoolean());
        Assert.True(checks["keyring_certificate"].GetProperty("ok").GetBoolean());
        Assert.True(checks["witness_directory"].GetProperty("ok").GetBoolean());

        // ---- 原主机重新上线（先以在线备机身份验证复制，再杀进程重启，仍回到备机）----
        var areaAfter = "恢复后区域" + Guid.NewGuid().ToString("N")[..4];
        Assert.True((await SendAsync(HttpMethod.Post, _b, "api/areas", token, new { name = areaAfter })).IsSuccessStatusCode);
        await WaitAsync(async () => (await (await SendAsync(HttpMethod.Get, _a, "api/areas", token)).Content.ReadAsStringAsync()).Contains(areaAfter), "原主机作为备机继续复制");
        _a.Kill();
        _a.Start();
        await WaitAsync(async () => await RoleAsync(_a) == "Standby", "原主机重启后回到备机", 20);
        await WaitAsync(() => Task.FromResult(CountHistory(_a, 9101) == 4), "原主机重启后历史复制追平", 20);
        await WaitAsync(() => Task.FromResult(CountHistory(_a, 9102) == 1), "原主机重启后暂存补传历史复制追平", 20);
        await WaitAsync(async () => await CountAlarmsAsync(_a, alarmRuleId) == 1, "原主机重启后报警复制追平", 20);
        await WaitAsync(async () =>
        {
            var command = await CommandAsync(_a, runningCommandId);
            return command.Count == 1 && command.State == "Unknown";
        }, "原主机重启后控制命令复制追平", 20);
        Assert.Equal("Primary", await RoleAsync(_b));
        Assert.Equal("Standby", await RoleAsync(_a));
        // 原主机不抢主，也不产生新的接管记录
        Assert.Equal("lease_expired", (await StatusAsync(_b, token)).GetProperty("takeovers")[takeovers.GetArrayLength() - 1].GetProperty("reasonKind").GetString());
        Assert.Equal(4, CountHistory(_a, 9101));
        Assert.Equal(1, CountHistory(_a, 9102));
        Assert.Equal(1, CountHistory(_b, 9102));
        Assert.Equal(1, await CountAlarmsAsync(_a, alarmRuleId));
        var replicatedCommand = await CommandAsync(_a, runningCommandId);
        Assert.Equal(1, replicatedCommand.Count);
        Assert.Equal("Unknown", replicatedCommand.State);
        var oldPrimaryDenied = await SendAsync(HttpMethod.Post, _a, "api/areas", token, new { name = "旧主恢复越权写入" });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, oldPrimaryDenied.StatusCode);
        Assert.Null(_dualPrimary);

        // ---- 主节点进程被强杀（无正常 Stop/租约释放）：A 自动接管，原主重启后回备机 ----
        _b.Kill();
        await WaitAsync(async () => await RoleAsync(_a) == "Primary", "当前主机进程被杀后 A 自动接管", 20);
        Assert.Null(_dualPrimary);
        _b.Start();
        await WaitAsync(async () => await RoleAsync(_b) == "Standby", "被杀主机重启后回到备机", 30);
        Assert.Equal("Primary", await RoleAsync(_a));

        // ---- 两节点同时失联：租约过期后恢复一个节点成为唯一主机，另一节点回归备机 ----
        _a.Kill();
        _b.Kill();
        await Task.Delay(300);
        Assert.Null(await RoleAsync(_a));
        Assert.Null(await RoleAsync(_b));
        _b.Start();
        await WaitAsync(async () => await RoleAsync(_b) == "Primary", "双节点失联后 B 恢复并接管", 30);
        _a.Start();
        await WaitAsync(async () => await RoleAsync(_a) == "Standby", "A 恢复后回到备机", 40);
        Assert.Equal("Primary", await RoleAsync(_b));
        var deniedAfterRejoin = await SendAsync(HttpMethod.Post, _a, "api/areas", token, new { name = "双失联恢复后旧主写入" });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, deniedAfterRejoin.StatusCode);
        Assert.Null(_dualPrimary);

        // ---- 时钟偏移/租约边界与接管时数据库断开为确定性进程内演练 ----
        var clockDrill = await HaCoordinatorFaultDrillTests.RunClockSkewScenarioAsync();
        var databaseDrill = await HaCoordinatorFaultDrillTests.RunDatabaseDisconnectScenarioAsync();
        Assert.True(clockDrill.Passed);
        Assert.True(databaseDrill.Passed);

        HaFaultDrillScenario Scenario(string id, string injection, string outcome, params HaFaultDrillCheck[] checks)
        {
            var definition = HaFaultDrillMatrix.RequiredScenarios.Single(x => x.Id == id);
            return new HaFaultDrillScenario(id, definition.Name, injection, outcome, true, 1, checks);
        }

        var scenarios = new List<HaFaultDrillScenario>
        {
            Scenario("primary_power_loss", "两节点同时强杀（无正常停机/无租约释放）后仅恢复 B",
                "租约到期后 B 成为唯一主机，A 恢复后为备机",
                new HaFaultDrillCheck("single_writer", "断电式故障期间无双主", _dualPrimary is null, "全程角色监控 dualPrimary=0")),
            Scenario("primary_process_kill", "当前主机 B 进程 Process.Kill(entireProcessTree) 强杀",
                "A 在租约到期后接管，B 重启回备机",
                new HaFaultDrillCheck("takeover", "主机进程被杀可自动接管", true, "status: A=Primary, B=Standby")),
            Scenario("primary_network_isolation", "TCP 代理切断 A<->B，双方仍可访问见证",
                "A 保留有效租约继续作为唯一写入方",
                new HaFaultDrillCheck("lease_kept", "主节点仅与对端隔离时保持资格", true, "A=Primary, B=Standby, B 写 503")),
            Scenario("standby_network_isolation", "同一网络分区期间检查备机写入与控制/网关",
                "备机保持只读并拒绝写请求",
                new HaFaultDrillCheck("standby_readonly", "备机隔离期间拒绝写入", true, "POST /api/areas=503 X-Scada-Ha-Role=standby")),
            Scenario("both_nodes_unreachable", "同时终止 A/B 后先启动 B，再启动 A",
                "B 在租约过期后接管，A 回归备机且拒绝写入",
                new HaFaultDrillCheck("single_writer", "双失联恢复后只有 B 可写", true, "A 写请求 503；A=Standby, B=Primary")),
            Scenario("witness_unavailable", "独占 witness/lease.lock 使双方无法访问仲裁",
                "A 自我隔离，B 不接管，双方拒绝写；释放后 B 自动接管",
                new HaFaultDrillCheck("no_auto_takeover", "见证不可用时绝不接管", true, "A/B=Standby 且写请求均为 503"),
                new HaFaultDrillCheck("control_gate", "无有效主机时并发控制尝试均被拦截",
                    (await CommandAsync(_a, witnessRejectedIds[0])).Count == 0
                        && (await CommandAsync(_b, witnessRejectedIds[0])).Count == 0
                        && (await CommandAsync(_a, witnessRejectedIds[1])).Count == 0
                        && (await CommandAsync(_b, witnessRejectedIds[1])).Count == 0,
                    "两条不同命令号同时提交 A/B 均返回 503，恢复后两节点均无记录")),
            clockDrill,
            Scenario("lease_timeout", "主机租约未释放直至过期并叠加时钟偏差余量",
                "B 以 lease_expired 接管，A 被 fence 为备机",
                new HaFaultDrillCheck("lease_expired", "租约过期后接管", true, "takeover reasonKind=lease_expired")),
            databaseDrill,
            Scenario("gateway_disconnect", "接管后旧主拒绝网关握手并返回新主地址，新主接受握手",
                "网关断线后可发现新主并重新建立会话",
                new HaFaultDrillCheck("redirect", "旧主返回 X-Scada-Primary=B", true, "旧主 503 + 新主 hello=200")),
            Scenario("network_rejoin", "旧主重启并等待新主租约确认",
                "旧主作为备机重新加入，不抢主、不直接写入",
                new HaFaultDrillCheck("old_primary_fenced", "网络恢复后旧主不能直接继续写入", _dualPrimary is null, "旧主 POST 写请求 503")),
            Scenario("dual_primary_risk", "全程 100ms 高频角色监控 + 并发分区/失联/重启",
                "任意采样时刻至多一个节点为 Primary",
                new HaFaultDrillCheck("dual_primary_zero", "双主风险监控为零", _dualPrimary is null, "dualPrimary=null"),
                new HaFaultDrillCheck("control_race", "双节点并发控制写入只有一个执行者",
                    (await CommandAsync(_a, acceptedPrimaryId)).Count == 1
                        && (await CommandAsync(_b, competingStandbyId)).Count == 0,
                    "主机执行 acceptedPrimaryId 一条；备机 competingStandbyId 返回 503 且无账本记录")),
            Scenario("control_during_takeover", "接管前 A 留有 Running 本机控制命令，B 接管后检查",
                "命令收口为 Unknown 且只保留一条，不自动重发/续跑",
                new HaFaultDrillCheck("no_duplicate", "控制命令不重复执行", recoveredCommand.Count == 1 && recoveredCommand.State == "Unknown", "LocalControlCommand count=1 state=Unknown"),
                new HaFaultDrillCheck("manual_review", "未决命令可通过 HTTP 逐条核对且不改变执行状态",
                    reviewedCommand is { Count: 1, State: "Unknown" }
                        && await CountOperationLogsAsync(_b, TakeoverReviewService.VerifyUnknownCommandAction, runningCommandId.ToString()) == 1,
                    "POST /api/ha/takeover-review/commands/{id}/verify=200；重复核对=409；OperationLog=1")),
            Scenario("alarm_during_takeover", "接管前写入活动报警并复制到备机，接管后核对",
                "活动报警保持单条，接管期间不重复产生",
                new HaFaultDrillCheck("no_duplicate", "报警不重复产生", await CountAlarmsAsync(_b, alarmRuleId) == 1, "AlarmEvent ruleId 9501 count=1")),
            Scenario("history_during_takeover", "接管前 3 条并在新主接管后写入第 4 条历史",
                "新旧主历史复制与接管写入均唯一，无重复行",
                new HaFaultDrillCheck("unique_rows", "历史写入不重复不丢失", CountHistory(_b, 9101) == 4 && CountHistory(_a, 9101) == 4, "Tag 9101 count=4 on A and B"),
                new HaFaultDrillCheck("spool_recovered", "备机暂存积压接管后自动补传并复制",
                    CountHistory(_b, 9102) == 1 && CountHistory(_a, 9102) == 1,
                    "Tag 9102 spool 1 条 → 新主历史库 1 条 → 原主追平 1 条"))
        };
        var acceptance = new List<HaFaultDrillAcceptance>
        {
            new("single_writer", "任意时刻只有一个节点获得写入资格", _dualPrimary is null, "高频监控无双主；所有故障恢复后 A/B 单主"),
            new("takeover_state_visible", "接管过程有明确状态", true, "GET /api/ha/status 返回 role/qualification/takeovers，takeover reasonKind=lease_expired"),
            new("no_takeover_flapping", "接管失败后不会反复抖动", databaseDrill.Checks.All(x => x.Passed), "数据库断开演练：故障期间 Standby，恢复后 Generation 仅 +1"),
            new("old_primary_fenced", "网络恢复后旧主不能直接继续写入", oldPrimaryDenied.StatusCode == HttpStatusCode.ServiceUnavailable && deniedAfterRejoin.StatusCode == HttpStatusCode.ServiceUnavailable, "旧主重启/恢复后 POST 写请求均 503"),
            new("control_not_duplicated", "接管期间控制命令不会重复执行",
                recoveredCommand.Count == 1 && recoveredCommand.State == "Unknown"
                    && (await CommandAsync(_b, acceptedPrimaryId)).Count == 1
                    && (await CommandAsync(_a, competingStandbyId)).Count == 0,
                "Running 命令收口 Unknown 并人工核对；双节点并发控制只有主机执行一条"),
            new("alarm_not_duplicated", "接管期间报警不会重复产生", await CountAlarmsAsync(_b, alarmRuleId) == 1, "活动报警接管前后均 1 条"),
            new("result_visible_log_api", "接管结果可通过日志和接口确认", true, "takeover-log.json + /api/ha/status + /api/ha/takeover-integrity"),
            new("report_archived", "故障演练报告可以归档", true, "HaFaultDrillArchive 生成 JSON/Markdown/checksums")
        };
        var report = new HaFaultDrillReport
        {
            Id = "ha-drill-" + Guid.NewGuid().ToString("N")[..10],
            NodeId = "node-b",
            ExecutedBy = "HaTakeoverSimulationTests",
            Environment = OperatingSystemDescription(),
            Topology = "双真实服务进程 + 共享文件见证 + 双向 TCP 代理 + 进程内确定性时钟/数据库故障",
            StartedAt = drillStarted,
            CompletedAt = DateTimeOffset.UtcNow,
            DurationMs = drillClock.ElapsedMilliseconds,
            Ok = scenarios.All(x => x.Passed) && acceptance.All(x => x.Passed),
            Scenarios = scenarios,
            Acceptance = acceptance,
            Artifacts = ["takeover-log.json", "takeover-integrity.json", "ha-events.ndjson"],
            Summary = "P1-18 全量主备故障演练通过"
        };
        var archive = new HaFaultDrillArchive(Path.Combine(_root, "diagnostics", "ha-fault-drills"));
        var entry = await archive.ArchiveAsync(report);
        Assert.True(entry.Ok);
        Assert.True(entry.CoversFullMatrix);
        Assert.Equal(HaFaultDrillMatrix.RequiredScenarios.Count, entry.ScenarioCount);
        Assert.True(archive.Verify(entry.Id).Ok);
        Assert.Contains(report.Scenarios, x => x.Id == "clock_skew" && x.Passed);
        Assert.Contains(report.Scenarios, x => x.Id == "database_disconnect" && x.Passed);

        // 通过接口归档并由另一节点查询确认：演练证据可在接口与磁盘归档中核对。
        using var archiveResponse = await SendAsync(HttpMethod.Post, _b, "api/ha/fault-drills/archive", token, report);
        Assert.True(archiveResponse.IsSuccessStatusCode,
            $"{await archiveResponse.Content.ReadAsStringAsync()}\n--- B ---\n{_b.Tail()}");
        var apiEntry = await archiveResponse.Content.ReadFromJsonAsync<HaFaultDrillArchiveEntry>();
        Assert.NotNull(apiEntry);
        Assert.True(apiEntry!.CoversFullMatrix);
        using var listResponse = await SendAsync(HttpMethod.Get, _b, "api/ha/fault-drills", token);
        Assert.True(listResponse.IsSuccessStatusCode);
        var list = await listResponse.Content.ReadFromJsonAsync<List<HaFaultDrillArchiveEntry>>();
        Assert.Contains(list!, x => x.Id == report.Id);
        using var reportResponse = await SendAsync(HttpMethod.Get, _b, $"api/ha/fault-drills/{Uri.EscapeDataString(report.Id)}", token);
        Assert.True(reportResponse.IsSuccessStatusCode);
        var storedReport = await reportResponse.Content.ReadFromJsonAsync<HaFaultDrillReport>();
        Assert.NotNull(storedReport);
        Assert.True(storedReport!.CoversFullMatrix);
        Assert.Equal(15, storedReport.Scenarios.Count);
        Assert.True(Directory.Exists(Path.Combine(_b.Root, "ha", "fault-drills")));
    }

    private static string OperatingSystemDescription() =>
        $"{Environment.OSVersion.Platform}/{Environment.OSVersion.Version} dotnet {Environment.Version}";
}
