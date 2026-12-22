using Scada.Core.Models;

namespace Scada.Gateway.Hosting;

public sealed class GatewayAgentOptions
{
    public string ServerUrl { get; set; } = "";
    // 主备中心的另一节点地址。连接失败或对端答复“备机”（HTTP 503）时轮换到下一个地址。
    public string[] FailoverServerUrls { get; set; } = [];
    public int GatewayId { get; set; }
    public string Token { get; set; } = "";
    public string DataRoot { get; set; } = "data/gateway";
    public string ServiceName { get; set; } = "ScadaGateway";
    public bool AllowLoopbackHttp { get; set; }
    public int HttpTimeoutMs { get; set; } = 5000;
    public int HeartbeatIntervalMs { get; set; } = 5000;
    public int ConfigurationPollMs { get; set; } = 5000;
    // 遥测上传的最小发送间隔；上传任务独立限速，不占用心跳与配置同步周期。
    public int TelemetryUploadIntervalMs { get; set; } = 100;
    // 历史补传的独立资源预算：首次积压包落盘时间超过 BackfillThresholdMs 即按补传限速，
    // 不占用实时上传的发送间隔预算；中心负载升高时按其回执继续放慢。
    public int BackfillUploadIntervalMs { get; set; } = 250;
    public long BackfillBytesPerSecond { get; set; } = 1024L * 1024;
    public int BackfillThresholdMs { get; set; } = 15000;
    public int RetryDelayMs { get; set; } = 1000;
    public long MaxPendingBytes { get; set; } = 256L * 1024 * 1024;
    // 容量预警：队列占用比例达到阈值、磁盘扣掉预留后不足或剩余可离线时长低于阈值时上报 Warning/Full。
    public double CapacityWarnRatio { get; set; } = 0.8;
    public long DiskReserveBytes { get; set; } = 64L * 1024 * 1024;
    public int OfflineWarnSeconds { get; set; } = 600;
    public int CommandTimeoutMs { get; set; } = 5000;
    public Uri Server { get; private set; } = null!;
    public IReadOnlyList<Uri> Servers { get; private set; } = [];
    private int _current;
    public Uri CurrentServer => Servers.Count == 0 ? Server : Servers[Volatile.Read(ref _current) % Servers.Count];
    public bool HasFailover => Servers.Count > 1;
    public GatewayCapacityThresholds Thresholds() => new(CapacityWarnRatio, DiskReserveBytes, OfflineWarnSeconds);
    public GatewayUploadBudgetOptions UploadBudget() => new(TelemetryUploadIntervalMs, BackfillUploadIntervalMs, BackfillBytesPerSecond, BackfillThresholdMs);
    public Uri Rotate() { Interlocked.Increment(ref _current); return CurrentServer; }
    public void Validate()
    {
        if (!Uri.TryCreate(ServerUrl, UriKind.Absolute, out var server)) throw new ArgumentException("请配置 GatewayAgent:ServerUrl");
        Server = GatewayHttp.Server(server, AllowLoopbackHttp); ServerUrl = Server.AbsoluteUri;
        var servers = new List<Uri> { Server };
        foreach (var url in FailoverServerUrls ?? [])
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var other)) throw new ArgumentException("GatewayAgent:FailoverServerUrls 含无效地址");
            other = GatewayHttp.Server(other, AllowLoopbackHttp);
            if (!servers.Contains(other)) servers.Add(other);
        }
        Servers = servers;
        if (GatewayId < 1 || string.IsNullOrEmpty(Token) || Token.Length is < 40 or > 256 || Token.Any(x => !char.IsAsciiLetterOrDigit(x) && x is not ('-' or '_')))
            throw new ArgumentException("请配置有效的网关编号与密钥");
        if (string.IsNullOrEmpty(ServiceName) || ServiceName.Length > 80 || !char.IsAsciiLetter(ServiceName[0]) || ServiceName.Any(x => !char.IsAsciiLetterOrDigit(x) && x is not ('-' or '_')))
            throw new ArgumentException("网关服务名称无效");
        if (string.IsNullOrWhiteSpace(DataRoot) || MaxPendingBytes < 1024 || HttpTimeoutMs is < 100 or > 60000 || HeartbeatIntervalMs is < 500 or > 10000
            || ConfigurationPollMs is < 500 or > 60000 || TelemetryUploadIntervalMs is < 10 or > 60000 || RetryDelayMs is < 100 or > 30000 || CommandTimeoutMs is < 100 or > 120000
            || BackfillUploadIntervalMs is < 10 or > 60000 || BackfillBytesPerSecond is < 0 or > (1L << 40) || BackfillThresholdMs is < 1000 or > 86_400_000
            || double.IsNaN(CapacityWarnRatio) || CapacityWarnRatio is <= 0 or > 1 || DiskReserveBytes < 0 || OfflineWarnSeconds is < 1 or > 86_400)
            throw new ArgumentException("网关目录、容量或时间参数无效");
        DataRoot = Path.GetFullPath(DataRoot, AppContext.BaseDirectory);
    }
}
