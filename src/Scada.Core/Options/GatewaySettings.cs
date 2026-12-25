namespace Scada.Core.Options;

/// <summary>
/// 网关与中心之间的认证模式。
/// Transition：客户端证书与既有 Gateway 令牌并存，便于分批切换；
/// Strict：只接受已绑定且未吊销的客户端证书，令牌一律拒绝。
/// </summary>
public enum GatewayMtlsMode
{
    Transition = 0,
    Strict = 1
}

public sealed class GatewaySettings
{
    public bool AllowLoopbackHttp { get; set; }
    public int LeaseSeconds { get; set; } = 30;
    // 令牌轮换第一阶段的宽限期：新密钥签发后旧密钥在此期间继续有效，直到目标机首次用新密钥认证。
    public int KeyRotationGraceSeconds { get; set; } = 86400;
    public int CommandTimeoutMs { get; set; } = 10000;
    public int DeviceOfflineDelayMs { get; set; } = 3000;
    public int DeviceStateGraceMs { get; set; } = 15000;
    public long MaxInboxPendingBytes { get; set; } = 512L * 1024 * 1024;
    // 永久性处理失败达到该次数后转入死信，跳过该序号让后续批次继续；临时性错误只退避、不计入死信上限。
    public int MaxInboxAttempts { get; set; } = 10;
    public int InboxRetryBaseMs { get; set; } = 1000;
    public int InboxRetryMaxMs { get; set; } = 60000;
    public const int MaxPacketBytes = 16 * 1024 * 1024;

    // ── 双向 TLS（mTLS）──────────────────────────────────────────────────────
    /// <summary>认证模式；默认 Transition，令牌作为过渡方案保留。</summary>
    public GatewayMtlsMode MtlsMode { get; set; } = GatewayMtlsMode.Transition;

    /// <summary>
    /// 客户端证书根 CA（PEM，可拼接多张证书）。为空时仅按信任库中的指纹 PIN 校验，
    /// 非空时同时要求证书链可信且指纹与网关 ID 绑定。
    /// </summary>
    public string ClientCertificateCaPath { get; set; } = "";

    /// <summary>证书与网关绑定/吊销信任库文件路径；为空时取 {ConfigDbPath} 同目录的 gateway-mtls.json。</summary>
    public string MtlsTrustPath { get; set; } = "";

    /// <summary>可选独立吊销列表文件（JSON）。支持热更新，无需重启中心。</summary>
    public string RevocationListPath { get; set; } = "";

    /// <summary>
    /// 全局吊销版本号下限。任何签发版本低于此值的客户端证书立即失效；
    /// 主备节点可通过环境变量 Gateway__RevocationVersion 同步提升，作为紧急吊销开关。
    /// </summary>
    public int RevocationVersion { get; set; }

    /// <summary>是否接受可信反向代理转发的客户端证书头；需同时配置 Scada:ReverseProxy:KnownProxies。</summary>
    public bool TrustProxyClientCert { get; set; }

    /// <summary>代理转发的客户端证书头名称，内容为 Base64 编码的 DER 证书（与 nginx ssl_client_escaped_cert 配套）。</summary>
    public string ProxyClientCertHeader { get; set; } = "X-Scada-Client-Cert";

    /// <summary>网关客户端证书到期预警天数；到期前进入 /health 系统告警。</summary>
    public int CertExpiryWarnDays { get; set; } = 30;

    /// <summary>提前轮换时待生效证书的宽限秒数；首用新证书认证成功后自动转正。</summary>
    public int CertRotationGraceSeconds { get; set; } = 7 * 86400;

    // ── 远程升级/回退治理 ───────────────────────────────────────────────────
    /// <summary>中心保存网关发布包的目录；为空时取配置库同目录的 gateway-releases。</summary>
    public string ReleaseStorePath { get; set; } = "";

    /// <summary>单个网关发布包上限，默认 512 MiB。</summary>
    public long MaxReleasePackageBytes { get; set; } = 512L * 1024 * 1024;

    /// <summary>远程升级/回退操作从排队到被网关领取的最长等待秒数，超时标记 Expired。</summary>
    public int ReleaseOperationTimeoutSeconds { get; set; } = 86400;
}
