using Scada.Engine.Maintenance;

namespace Scada.Server.Ha;

/// <summary>
/// 主备复制通道只认证、不加密；生产环境启用 HA 且对端为非回环 HTTP 时启动安全门直接阻断。
/// 开发/运行期仍保留健康告警，便于已有测试与排障识别。
/// </summary>
public static class HaPeerTransport
{
    public const string InsecureWarningCode = "ha_peer_unencrypted";

    public const string InsecureWarningMessage =
        "主备对等连接使用未加密的 HTTP（且不是本机回环）。密钥复制通道只认证、不加密，共享密钥一旦泄露即可拉取密钥环。生产环境启用主备会拒绝启动；请配置 HTTPS 及受信任证书。";

    public static SystemWarning? InsecureWarning(HaOptions options)
    {
        if (!options.Enabled) return null;
        return IsInsecurePeer(options.PeerUrl) ? new SystemWarning(InsecureWarningCode, InsecureWarningMessage) : null;
    }

    public static bool IsInsecurePeer(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        return uri.Scheme == Uri.UriSchemeHttp && !uri.IsLoopback;
    }
}
