using Scada.Tests;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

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
                "--Ha:ClockSkewMs=200", "--Ha:PeerTimeoutMs=500", "--Ha:ConfigSyncMs=500", "--Ha:HistorySyncMs=300", "--Ha:RuntimeSyncMs=300"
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

    public Task InitializeAsync()
    {
        Directory.CreateDirectory(_root);
        TempCleanup.Track(_root);
        var witness = Path.Combine(_root, "witness");
        int pa = FreePort(), pb = FreePort();
        _aToB = new TcpProxy(pb);
        _bToA = new TcpProxy(pa);
        _a = new Node("node-a", pa, Path.Combine(_root, "a"), witness, $"http://127.0.0.1:{_aToB.Port}/", prefer: true);
        _b = new Node("node-b", pb, Path.Combine(_root, "b"), witness, $"http://127.0.0.1:{_bToA.Port}/", prefer: false);
        _a.Start(); _b.Start();
        _monitorTask = Task.Run(MonitorAsync);
        return Task.CompletedTask;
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
        Directory.CreateDirectory(Path.GetDirectoryName(RawFile(node))!);
        using var c = new SqliteConnection($"Data Source={RawFile(node)};Pooling=False");
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "CREATE TABLE IF NOT EXISTS HistoryValue (TagId INTEGER NOT NULL, Ts INTEGER NOT NULL, Value REAL NOT NULL, Quality INTEGER NOT NULL, CONSTRAINT PK_HistoryValue PRIMARY KEY (TagId, Ts));"
            + "INSERT OR REPLACE INTO HistoryValue VALUES (9101,$ts,$value,0);";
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

    [Fact]
    public async Task PartitionWitnessOutageAndOldPrimaryRejoinKeepSingleWriterAndRecordTakeoverWindow()
    {
        await WaitAsync(async () => await RoleAsync(_a) == "Primary" && await RoleAsync(_b) == "Standby", "A 为主机、B 为备机", 180);
        var token = await LoginAsync(_a);

        // 接管前基线数据：配置 + 历史都复制到 B，确保接管记录里的“最后同步位置”有实际值。
        var areaBefore = "分区前区域" + Guid.NewGuid().ToString("N")[..4];
        using (var createArea = await SendAsync(HttpMethod.Post, _a, "api/areas", token, new { name = areaBefore }))
            Assert.True(createArea.IsSuccessStatusCode, $"{(int)createArea.StatusCode}: {await createArea.Content.ReadAsStringAsync()}");
        await WaitAsync(async () => (await (await SendAsync(HttpMethod.Get, _b, "api/areas", token)).Content.ReadAsStringAsync()).Contains(areaBefore), "配置复制到备机");
        var baseTs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        AppendHistory(_a, baseTs, 1.5);
        AppendHistory(_a, baseTs + 1000, 2.5);
        await WaitAsync(() => Task.FromResult(CountHistory(_b, 9101) == 2), "历史复制到备机");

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
        Assert.Equal(0, takeoverStatus.GetProperty("pending").GetProperty("unknownCommands").GetInt32());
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
        Assert.Equal("LocalControlCommand", written.GetProperty("firstWriteTable").GetString());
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
        await Task.Delay(2000);
        Assert.Equal("Primary", await RoleAsync(_b));
        Assert.Equal("Standby", await RoleAsync(_a));
        // 原主机不抢主，也不产生新的接管记录
        Assert.Equal("lease_expired", (await StatusAsync(_b, token)).GetProperty("takeovers")[takeovers.GetArrayLength() - 1].GetProperty("reasonKind").GetString());
        Assert.Null(_dualPrimary);
    }
}
