using Scada.Tests;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;
using Scada.Core.Options;
using Scada.Data.Infrastructure;

namespace Scada.Server.Tests;

// 主备集成测试：在本机以两个独立进程启动两个中心实例（各自的数据目录、共享仲裁目录），
// 验证选主、备机只读/不接网关、配置与历史复制、手动切换、主机被杀后自动接管、原主机重启后回到备机，且全程无双主。
[Collection("ha-cluster")]
public sealed class HaClusterTests : IAsyncLifetime
{
    private const string Key = "ha-cluster-tests-shared-key-0123456789abcdef";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "scada-ha-" + Guid.NewGuid().ToString("N"));
    private Node _a = null!, _b = null!;
    // 必须绕过系统代理：环境里设了 HTTP_PROXY 时，.NET 会把 127.0.0.1 的请求也发给代理，
    // 两个节点的请求会被代理串到一起（曾出现 A 的 URL 返回 B 的自报身份），HA 用例因此假失败。
    private readonly HttpClient _http = new(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(20) };
    private CancellationTokenSource _monitor = new();
    private Task? _monitorTask;
    private volatile string? _dualPrimary;

    private sealed class Node(string id, int port, int peerPort, string root, string witness, bool prefer)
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
                // 两个真实实例用出厂口令登录后直接建区域；强制改密会挡在 428（策略由 PasswordChangeTests 覆盖）。
                "--Scada:RequirePasswordChangeOnFirstLogin=false",
                "--Jwt:Key=ha-cluster-tests-jwt-signing-key-0123456789", "--Ha:Enabled=true", $"--Ha:NodeId={Id}", $"--Ha:PeerUrl=http://127.0.0.1:{peerPort}/",
                $"--Ha:SelfUrl={Url}", $"--Ha:SharedKey={Key}", $"--Ha:WitnessPath={witness}", $"--Ha:PreferPrimary={prefer}", "--Ha:HeartbeatMs=200", "--Ha:LeaseMs=1500",
                "--Ha:ClockSkewMs=200", "--Ha:PeerTimeoutMs=500", "--Ha:ConfigSyncMs=500", "--Ha:HistorySyncMs=300", "--Ha:RuntimeSyncMs=300", "--Ha:RuntimeSyncMs=300"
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
            var dir = new DirectoryInfo(AppContext.BaseDirectory); // tests/Scada.Server.Tests/bin/<cfg>/net10.0/
            var framework = dir.Name; var configuration = dir.Parent?.Name ?? "Debug";
            // 常规布局：从测试输出目录回溯五级即仓库根；自定义 OutDir 时层数不够，必须容忍没有祖先。
            var repo = dir;
            for (var i = 0; i < 5 && repo?.Parent is not null; i++) repo = repo.Parent;
            if (repo is not null)
            {
                var resolved = Path.Combine(repo.FullName, "src", "Scada.Server", "bin", configuration, framework, "Scada.Server.dll");
                if (File.Exists(resolved)) return resolved;
            }
            // 共享产物目录（-p:OutDir=...）：服务端程序集与测试程序集在同一目录。
            var shared = Path.Combine(dir.FullName, "Scada.Server.dll");
            if (File.Exists(shared)) return shared;
            throw new InvalidOperationException(
                $"Scada.Server.dll not found next to the test assembly ('{dir.FullName}') nor under the repository. Build the solution before running HA tests.");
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
        _a = new Node("node-a", pa, pb, Path.Combine(_root, "a"), witness, true);
        _b = new Node("node-b", pb, pa, Path.Combine(_root, "b"), witness, false);
        _a.Start(); _b.Start();
        _monitorTask = Task.Run(MonitorAsync);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        _monitor.Cancel();
        try { if (_monitorTask is not null) await _monitorTask; } catch { }
        _a.Kill(); _b.Kill();
        TestSqlite.TryDeleteDirectory(_root);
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

    // 失败诊断：直接取两节点自报的身份与角色，避免只看到一条 503 无从判断是连错了端口还是角色真的切换了。
    private async Task<string> StatusAsync(Node node)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, node.Url + "api/ha/peer/status");
            request.Headers.Add("X-Scada-Ha-Key", Key);
            using var cts = new CancellationTokenSource(2000);
            using var response = await _http.SendAsync(request, cts.Token);
            var body = await response.Content.ReadAsStringAsync(cts.Token);
            return $"{(int)response.StatusCode} {body}";
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException) { return ex.Message; }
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
        // 只重试连接/启动暂态（连不上、超时、5xx/429）。认证类 4xx 立即失败，避免把错误口令或强制改密重试成“偶发失败”。
        var deadline = DateTime.UtcNow.AddSeconds(30);
        Exception? lastError = null;
        HttpResponseMessage? last = null;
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
                last = await _http.SendAsync(login, attempt.Token);
                if (last.IsSuccessStatusCode)
                    return (await last.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;
                var code = (int)last.StatusCode;
                if (code is 400 or 401 or 403 or 404 or 409 or 422 or 428)
                    Assert.Fail($"登录 {node.Url} 被拒绝：{code} {await last.Content.ReadAsStringAsync()}\n{node.Tail()}");
            }
            catch (Exception ex) when (ex is HttpRequestException or SocketException or IOException or OperationCanceledException or TaskCanceledException)
            {
                lastError = ex;
            }
            await Task.Delay(150);
        }
        var detail = last is null ? lastError?.Message ?? "无响应" : $"{(int)last.StatusCode} {await last.Content.ReadAsStringAsync()}";
        Assert.Fail($"等待登录就绪超时：{node.Url} => {detail}\n{node.Tail()}");
        return "";
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, Node node, string path, string token, object? body = null)
    {
        using var request = new HttpRequestMessage(method, node.Url + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) request.Content = JsonContent.Create(body);
        return await _http.SendAsync(request);
    }

    private static List<string> Audit(Node node, string like)
    {
        // 这个辅助方法既用于最终断言也用于轮询等待：轮询时对方可能正好在写库，
        // 读一次失败不该让用例变红，返回空集下次再读即可。
        try
        {
            using var c = new SqliteConnection($"Data Source={Path.Combine(node.Root, "runtime.db")};Mode=ReadOnly;Pooling=False");
            c.Open();
            using var cmd = c.CreateCommand(); cmd.CommandText = "SELECT Action || '｜' || Result FROM OperationLog WHERE Action LIKE $p ORDER BY Id";
            cmd.Parameters.AddWithValue("$p", like);
            using var r = cmd.ExecuteReader(); var list = new List<string>(); while (r.Read()) list.Add(r.GetString(0)); return list;
        }
        catch (SqliteException) { return []; }
    }

    private static string RawFile(Node node) => Path.Combine(node.Root, "history", $"raw_{DateTime.UtcNow:yyyyMM}.db");

    private static long CountHistory(Node node, int tagId)
    {
        if (!File.Exists(RawFile(node))) return 0;
        using var c = new SqliteConnection($"Data Source={RawFile(node)};Pooling=False");
        c.Open();
        using var cmd = c.CreateCommand(); cmd.CommandText = "SELECT COUNT(*) FROM HistoryValue WHERE TagId = $t"; cmd.Parameters.AddWithValue("$t", tagId);
        try { return Convert.ToInt64(cmd.ExecuteScalar()); } catch (SqliteException) { return 0; }
    }

    [Fact]
    public async Task TwoInstancesElectReplicateSwitchOverAndFailOverWithoutDualPrimary()
    {
        await WaitAsync(async () => await RoleAsync(_a) == "Primary" && await RoleAsync(_b) == "Standby", "A 为主机、B 为备机");

        // 配置复制：主机上的变更出现在备机；两节点共用 Jwt 密钥，主机签发的令牌在备机可用。
        var token = await LoginAsync(_a);
        var area = "复制区域" + Guid.NewGuid().ToString("N")[..4];
        // 失败时带上状态码与两个节点的日志：这两个进程是独立启动的，只看断言无法区分 401/403/503。
        var created = await SendAsync(HttpMethod.Post, _a, "api/areas", token, new { name = area });
        Assert.True(created.IsSuccessStatusCode,
            $"POST api/areas => {(int)created.StatusCode} {await created.Content.ReadAsStringAsync()}\n" +
            $"A={_a.Url} {await StatusAsync(_a)}\nB={_b.Url} {await StatusAsync(_b)}");
        await WaitAsync(async () => (await (await SendAsync(HttpMethod.Get, _b, "api/areas", token)).Content.ReadAsStringAsync()).Contains(area), "配置复制到备机");

        // 备机只读，不接网关，并告知主机地址。
        var refused = await SendAsync(HttpMethod.Post, _b, "api/areas", token, new { name = "备机写入" });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, refused.StatusCode);
        Assert.Equal("standby", refused.Headers.GetValues("X-Scada-Ha-Role").Single());
        var gateway = await _http.PostAsJsonAsync(_b.Url + "api/gateway-agent/hello", new { });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, gateway.StatusCode);
        Assert.Equal(_a.Url, gateway.Headers.GetValues("X-Scada-Primary").Single());
        var control = await SendAsync(HttpMethod.Post, _b, "api/control/check", token, new { tagId = 1, value = 1 });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, control.StatusCode);

        // 历史复制：写入主机的原始历史库，备机按 rowid 增量追上。
        var historyRoot = Path.Combine(_a.Root, "history");
        var historyFactory = new HistoryDbFactory(Options.Create(new ScadaSettings { HistoryRoot = historyRoot }));
        var historyNow = DateTime.UtcNow;
        using (var db = historyFactory.CreateRaw(historyNow.Year, historyNow.Month)) { }
        var historyPath = historyFactory.GetRawPath(historyNow.Year, historyNow.Month);
        using (var c = new SqliteConnection($"Data Source={historyPath};Pooling=False;Default Timeout=30"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            var ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            cmd.CommandText = $"INSERT INTO HistoryValue (TagId, Ts, Value, Quality, Text, Simulated) VALUES (9001,{ts},1.5,0,NULL,0),(9001,{ts + 1000},2.5,0,NULL,0),(9001,{ts + 2000},3.5,0,NULL,0);";
            cmd.ExecuteNonQuery();
        }
        await WaitAsync(() => Task.FromResult(CountHistory(_b, 9001) == 3), "历史复制到备机");

        // 手动切换：A 交给 B；B 接管并记审计，A 成为备机。
        var bad = await SendAsync(HttpMethod.Post, _a, "api/ha/switchover", token, new { reason = "" });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var switched = await SendAsync(HttpMethod.Post, _a, "api/ha/switchover", token, new { reason = "计划检修" });
        // 切换由 A 转发给 B 执行，失败时只看到 A 的错误消息不够：把两边日志一起打出来。
        Assert.True(switched.IsSuccessStatusCode,
            $"{await switched.Content.ReadAsStringAsync()}\n--- A ---\n{_a.Tail()}\n--- B ---\n{_b.Tail()}");
        await WaitAsync(async () => await RoleAsync(_b) == "Primary" && await RoleAsync(_a) == "Standby", "手动切换后 B 为主机");
        // 角色先翻转、审计行是随后异步落的（PromoteAsync 里 _primary 在 AuditAsync 之前置位），
        // 而且是经运行库复制到对端，所以这两条要等，不能角色一变就断言。
        await WaitAsync(() => Task.FromResult(Audit(_b, "主备手动切换%").Exists(x => x.Contains("计划检修"))), "B 收到切换原因审计");
        await WaitAsync(() => Task.FromResult(Audit(_b, "主备切换：本机成为主机%").Exists(x => x.Contains("手动切换") && x.Contains("admin"))), "B 记录接管审计");
        Assert.Equal(3, CountHistory(_b, 9001));

        // 新主机上的变更反向复制到 A。
        var area2 = "切换后区域" + Guid.NewGuid().ToString("N")[..4];
        Assert.True((await SendAsync(HttpMethod.Post, _b, "api/areas", token, new { name = area2 })).IsSuccessStatusCode);
        await WaitAsync(async () => (await (await SendAsync(HttpMethod.Get, _a, "api/areas", token)).Content.ReadAsStringAsync()).Contains(area2), "配置反向复制到 A");

        // 主机进程被强杀：租约过期后 A 自动接管并记审计。
        _b.Kill();
        await WaitAsync(async () => await RoleAsync(_a) == "Primary", "B 被杀后 A 自动接管", 20);
        await WaitAsync(() => Task.FromResult(Audit(_a, "主备切换：本机成为主机%").Exists(x => x.Contains("自动切换"))), "A 记录自动接管审计");
        Assert.True((await SendAsync(HttpMethod.Post, _a, "api/areas", token, new { name = "接管后可写" + Guid.NewGuid().ToString("N")[..4] })).IsSuccessStatusCode);

        // 原主机重启：租约在 A 手里，B 回到备机并继续复制，不抢主。
        _b.Start();
        await WaitAsync(async () => await RoleAsync(_b) == "Standby", "B 重启后为备机");
        await Task.Delay(3000);
        Assert.Equal("Primary", await RoleAsync(_a));
        Assert.Equal("Standby", await RoleAsync(_b));

        // 状态接口（系统权限）与指标。
        var status = await (await SendAsync(HttpMethod.Get, _a, "api/ha/status", token)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Primary", status.GetProperty("role").GetString());
        Assert.True(status.GetProperty("events").GetArrayLength() > 0);
        // 评审项 40：主机资格/控制许可/复制延迟/未决命令/未回放历史五个独立分面与接管记录。
        Assert.True(status.GetProperty("qualification").GetProperty("qualified").GetBoolean());
        Assert.True(status.GetProperty("control").GetProperty("allowed").GetBoolean());
        Assert.True(status.GetProperty("replication").GetProperty("historyRowsBehind").GetInt64() >= 0);
        Assert.Equal(JsonValueKind.Object, status.GetProperty("pending").ValueKind);
        Assert.Equal(JsonValueKind.Object, status.GetProperty("historyBacklog").ValueKind);
        var takeovers = status.GetProperty("takeovers");
        Assert.True(takeovers.GetArrayLength() >= 1);
        var lastTakeover = takeovers[takeovers.GetArrayLength() - 1];
        Assert.Equal("lease_expired", lastTakeover.GetProperty("reasonKind").GetString());
        Assert.True(lastTakeover.GetProperty("lastConfigSyncTs").GetInt64() > 0);
        // A 在切换前一直是主机、切换后尚未完成一次历史同步就被 B 强杀，lastHistorySyncTs 可以为 0；
        // 备机身份接管的完整三项时间戳由 HaTakeoverSimulationTests 覆盖。
        Assert.True(lastTakeover.GetProperty("lastRuntimeSyncTs").GetInt64() > 0);
        Assert.True(lastTakeover.GetProperty("recoveryMs").GetInt64() >= 0);
        Assert.True(lastTakeover.GetProperty("gapFromTs").GetInt64() > 0);
        // 手动切换的接管记录也按原因保存，且重启后仍可查询。
        var bStatus = await (await SendAsync(HttpMethod.Get, _b, "api/ha/status", token)).Content.ReadFromJsonAsync<JsonElement>();
        var manual = bStatus.GetProperty("takeovers").EnumerateArray().Single(x => x.GetProperty("reasonKind").GetString() == "manual_switchover");
        Assert.True(manual.GetProperty("lastHistorySyncTs").GetInt64() > 0);
        Assert.True(manual.GetProperty("gapFromTs").GetInt64() > 0);
        Assert.Equal("Standby", bStatus.GetProperty("role").GetString());
        Assert.False(bStatus.GetProperty("control").GetProperty("allowed").GetBoolean());
        var metrics = await (await SendAsync(HttpMethod.Get, _a, "metrics", token)).Content.ReadAsStringAsync();
        Assert.Contains("scada_ha_primary{node=\"node-a\"} 1", metrics);
        Assert.Null(_dualPrimary);
    }
}
