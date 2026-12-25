using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Scada.Tests;

namespace Scada.Server.Tests;

/// <summary>
/// P0-03 真实 HTTPS 主备演练：两节点以自签证书 + 精确 SHA-256 指纹校验对等 HTTPS，
/// 完成选主、主机被杀后的自动接管、旧主机重启回备机。证明密钥环同步通道不依赖明文 HTTP。
/// </summary>
[Collection("ha-cluster")]
public sealed class HaHttpsClusterTests : IAsyncLifetime
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "scada-ha-https-" + Guid.NewGuid().ToString("N"));
    private readonly string _sharedKey = Convert.ToHexString(SHA256.HashData("ha-https-cluster-tests"u8));
    private readonly HttpClient _http;
    private Node _a = null!, _b = null!;
    private string _certificatePath = "", _certificatePassword = "";
    private int _portA, _portB, _httpA, _httpB;

    public HaHttpsClusterTests()
    {
        _http = new HttpClient(new HttpClientHandler { UseProxy = false, ServerCertificateCustomValidationCallback = (_, cert, _, _) => cert is not null })
        {
            Timeout = TimeSpan.FromSeconds(10)
        };
    }

    private sealed record CertificateInfo(string Path, string Password, string Pin);

    private sealed class Node(string id, int httpsPort, int httpPort, int peerHttpsPort, string root, string witness, string sharedKey,
        string certificatePath, CertificateInfo certificate, bool prefer)
    {
        public Process? Process;
        public readonly StringBuilder Log = new();
        public string Url => $"https://127.0.0.1:{httpsPort}/";

        public void Start()
        {
            var info = new ProcessStartInfo("dotnet")
            {
                WorkingDirectory = AppContext.BaseDirectory, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false
            };
            info.ArgumentList.Add(ServerBin());
            foreach (var arg in new[]
            {
                $"--Kestrel:Endpoints:Https:Url=https://127.0.0.1:{httpsPort}",
                $"--Kestrel:Endpoints:Http:Url=http://127.0.0.1:{httpPort}",
                $"--Scada:ConfigDbPath={Path.Combine(root, "config.db")}", $"--Scada:RuntimeDbPath={Path.Combine(root, "runtime.db")}",
                $"--Scada:HistoryRoot={Path.Combine(root, "history")}", $"--Scada:BackupRoot={Path.Combine(root, "backups")}",
                $"--Scada:DiagnosticsRoot={Path.Combine(root, "diag")}", $"--Scada:ReportsRoot={Path.Combine(root, "reports")}",
                $"--Scada:LogRoot={Path.Combine(root, "logs")}", "--Scada:SeedDemoData=false", "--Scada:FullBackupIntervalHours=0",
                "--Scada:ReportSchedulerEnabled=false", "--Scada:RequirePasswordChangeOnFirstLogin=false",
                $"--Jwt:Key={Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("jwt:" + id)))}",
                "--Ha:Enabled=true", $"--Ha:NodeId={id}", $"--Ha:PeerUrl=https://127.0.0.1:{peerHttpsPort}/", $"--Ha:SelfUrl=https://127.0.0.1:{httpsPort}/",
                $"--Ha:SharedKey={sharedKey}", $"--Ha:WitnessPath={witness}", $"--Ha:PeerCertificateSha256={certificate.Pin}",
                $"--Ha:PreferPrimary={prefer}", "--Ha:HeartbeatMs=200", "--Ha:LeaseMs=1500", "--Ha:ClockSkewMs=200",
                "--Ha:PeerTimeoutMs=1000", "--Ha:ConfigSyncMs=500", "--Ha:HistorySyncMs=300", "--Ha:RuntimeSyncMs=300",
                $"--Kestrel:Certificates:Default:Path={certificatePath}"
            }) info.ArgumentList.Add(arg);
            info.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
            info.Environment["Kestrel__Certificates__Default__Password"] = certificate.Password;
            Process = System.Diagnostics.Process.Start(info)!;
            Process.OutputDataReceived += (_, e) => { lock (Log) Log.AppendLine(e.Data); };
            Process.ErrorDataReceived += (_, e) => { lock (Log) Log.AppendLine(e.Data); };
            Process.BeginOutputReadLine(); Process.BeginErrorReadLine();
        }

        public void Kill()
        {
            try { Process?.Kill(entireProcessTree: true); Process?.WaitForExit(10000); } catch (InvalidOperationException) { }
        }

        public string Tail() { lock (Log) { var text = Log.ToString(); return text.Length > 5000 ? text[^5000..] : text; } }

        private static string ServerBin()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            var configuration = dir.Parent?.Name ?? "Release";
            var repo = dir;
            for (var i = 0; i < 5 && repo?.Parent is not null; i++) repo = repo.Parent;
            if (repo is not null)
            {
                var resolved = Path.Combine(repo.FullName, "src", "Scada.Server", "bin", configuration, dir.Name, "Scada.Server.dll");
                if (File.Exists(resolved)) return resolved;
            }
            return Path.Combine(dir.FullName, "Scada.Server.dll");
        }
    }

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_root);
        TempCleanup.Track(_root);
        _certificatePassword = Convert.ToHexString(SHA256.HashData("ha-https-cert-test"u8));
        var cert = CreateCertificate(_root, _certificatePassword);
        _certificatePath = cert.Path;
        _portA = FreePort(); _portB = FreePort(); _httpA = FreePort(); _httpB = FreePort();
        var witness = Path.Combine(_root, "witness");
        var certInfo = new CertificateInfo(cert.Path, cert.Password, cert.Pin);
        _a = new Node("node-a", _portA, _httpA, _portB, Path.Combine(_root, "a"), witness, _sharedKey, cert.Path, certInfo, true);
        _b = new Node("node-b", _portB, _httpB, _portA, Path.Combine(_root, "b"), witness, _sharedKey, cert.Path, certInfo, false);
        _a.Start(); _b.Start();
        await WaitUntilAsync(async () => await RoleAsync(_a) == "Primary" && await RoleAsync(_b) == "Standby", "HTTPS 双节点完成选主");
    }

    public Task DisposeAsync()
    {
        _a?.Kill(); _b?.Kill();
        TestSqlite.TryDeleteDirectory(_root);
        _http.Dispose();
        return Task.CompletedTask;
    }

    [Fact]
    public async Task HttpsClusterFailsOverAndOldPrimaryRejoinsAsStandby()
    {
        _a.Kill();
        await WaitUntilAsync(async () => await RoleAsync(_b) == "Primary", "HTTPS 备机在主机退出后接管", 30);

        _a.Start();
        await WaitUntilAsync(async () => await RoleAsync(_a) == "Standby" && await RoleAsync(_b) == "Primary", "旧主机重启后回到备机", 40);
        Assert.DoesNotContain(_sharedKey, _a.Tail(), StringComparison.Ordinal);
        Assert.DoesNotContain(_sharedKey, _b.Tail(), StringComparison.Ordinal);
    }

    private async Task<string?> RoleAsync(Node node)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, node.Url + "api/ha/peer/status");
            request.Headers.Add("X-Scada-Ha-Key", _sharedKey);
            using var cts = new CancellationTokenSource(1500);
            using var response = await _http.SendAsync(request, cts.Token);
            if (!response.IsSuccessStatusCode) return null;
            return (await response.Content.ReadFromJsonAsync<JsonElement>(cts.Token)).GetProperty("role").GetString();
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or TaskCanceledException) { return null; }
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition, string what, int seconds = 45)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline)
        {
            if (await condition()) return;
            await Task.Delay(250);
        }
        throw new TimeoutException("等待超时：" + what);
    }

    private static CertificateInfo CreateCertificate(string root, string password)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=127.0.0.1", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(san.Build());
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        var path = Path.Combine(root, "peer-test.pfx");
        File.WriteAllBytes(path, cert.Export(X509ContentType.Pfx, password));
        return new CertificateInfo(path, password, Convert.ToHexString(SHA256.HashData(cert.RawData)));
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop(); return port;
    }
}
