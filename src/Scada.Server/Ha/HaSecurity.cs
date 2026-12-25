using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using Scada.Core.Options;
using Scada.Server.Security;

namespace Scada.Server.Ha;

/// <summary>节点共享密钥校验：轮换期同时接受当前与上一把密钥；出站只用当前密钥。</summary>
public static class HaPeerKey
{
    public static bool Matches(HaOptions options, string? presented)
    {
        if (!options.Enabled || string.IsNullOrEmpty(presented)) return false;
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(presented));
        return Same(options.SharedKey, hash) || Same(options.SharedKeyPrevious, hash);
    }

    private static bool Same(string? expected, byte[] presentedHash) =>
        !string.IsNullOrEmpty(expected)
        && CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(expected)), presentedHash);
}

/// <summary>主备对等 HTTPS 的证书校验与信任材料：系统信任、内部 CA 或精确 SHA-256 指纹，绝不跳过校验。</summary>
public static class HaPeerTls
{
    private static readonly Regex PemCertificate = new("-----BEGIN CERTIFICATE-----[\\s\\S]*?-----END CERTIFICATE-----", RegexOptions.Compiled);

    public static SocketsHttpHandler CreateHandler(HaOptions options)
    {
        var handler = new SocketsHttpHandler { AllowAutoRedirect = false };
        if (Uri.TryCreate(options.PeerUrl, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps)
        {
            var pins = LoadPin(options.PeerCertificateSha256);
            var roots = LoadRoots(options.PeerCaCertificatePath);
            if (pins is not null || roots is not null)
            {
                handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, chain, errors) =>
                {
                    using var copy = certificate is null ? null : X509CertificateLoader.LoadCertificate(certificate.GetRawCertData());
                    return ValidateServerCertificate(copy, chain, errors, pins, roots, DateTimeOffset.UtcNow);
                };
            }
        }
        return handler;
    }

    public static bool ValidateServerCertificate(X509Certificate2? certificate, X509Chain? chain, SslPolicyErrors errors,
        HaOptions options, DateTimeOffset? now = null) =>
        ValidateServerCertificate(certificate, chain, errors, LoadPin(options.PeerCertificateSha256),
            LoadRoots(options.PeerCaCertificatePath), now ?? DateTimeOffset.UtcNow);

    internal static bool ValidateServerCertificate(X509Certificate2? certificate, X509Chain? chain, SslPolicyErrors errors,
        byte[]? pin, X509Certificate2Collection? roots, DateTimeOffset now)
    {
        if (certificate is null) return false;
        if (now.UtcDateTime < certificate.NotBefore.ToUniversalTime() || now.UtcDateTime > certificate.NotAfter.ToUniversalTime()) return false;

        if (pin is not null)
        {
            var actual = SHA256.HashData(certificate.RawData);
            if (!CryptographicOperations.FixedTimeEquals(actual, pin)) return false;
        }

        if (roots is not null)
        {
            using var custom = new X509Chain();
            custom.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            custom.ChainPolicy.CustomTrustStore.AddRange(roots);
            custom.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            if (chain is not null)
            {
                // TLS 握手通常由服务端附带中间证书；重建自定义链时把它们放进 ExtraStore，根仍只信任配置的 CA。
                for (var i = 1; i < chain.ChainElements.Count; i++) custom.ChainPolicy.ExtraStore.Add(chain.ChainElements[i].Certificate);
            }
            if (!custom.Build(certificate)) return false;
            if ((errors & SslPolicyErrors.RemoteCertificateNameMismatch) != 0) return false;
            return true;
        }

        // 仅指纹固定时，指纹本身就是信任锚；系统链/名称错误不再单独阻断，但有效期与精确指纹必须同时满足。
        return pin is not null || errors == SslPolicyErrors.None;
    }

    public static void ValidateTrustConfiguration(HaOptions options)
    {
        _ = LoadPin(options.PeerCertificateSha256);
        _ = LoadRoots(options.PeerCaCertificatePath);
    }

    private static byte[]? LoadPin(string? value)
    {
        var normalized = HaOptions.NormalizeThumbprint(value);
        if (normalized.Length == 0) return null;
        if (normalized.Length != 64) throw new InvalidOperationException("Ha:PeerCertificateSha256 必须是 64 位 SHA-256 十六进制指纹");
        return Convert.FromHexString(normalized);
    }

    private static X509Certificate2Collection? LoadRoots(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var full = Path.GetFullPath(path);
        if (!File.Exists(full)) throw new InvalidOperationException("主备对等 HTTPS 根证书文件不存在：" + full);
        var text = File.ReadAllText(full);
        var collection = new X509Certificate2Collection();
        var matches = PemCertificate.Matches(text);
        if (matches.Count > 0)
        {
            foreach (Match match in matches) collection.Add(X509Certificate2.CreateFromPem(match.Value));
        }
        else
        {
            collection.Add(X509CertificateLoader.LoadCertificateFromFile(full));
        }
        if (collection.Count == 0) throw new InvalidOperationException("主备对等 HTTPS 根证书文件为空：" + full);
        return collection;
    }
}

/// <summary>
/// 生产 HA 安全评估：把对等明文、普通配置密钥、缺失见证和目录权限问题汇总为启动错误。
/// 与 HaPreflight 共用规则，但启动门不创建目录、不修改配置，避免“带病启动后再告警”。
/// </summary>
public static class HaSecurityInspector
{
    public static IReadOnlyList<SecurityCheck> Inspect(HaOptions options, ScadaSettings settings, SecretResolver secrets,
        SecurityOptions security, bool production)
    {
        var checks = new List<SecurityCheck>();
        if (!options.Enabled) return checks;
        try { options.Validate(); }
        catch (InvalidOperationException ex)
        {
            checks.Add(new("ha_options_invalid", SecuritySeverity.Error, false, ex.Message, "修正 Ha 配置后重启"));
            return checks;
        }

        if (HaPeerTransport.IsInsecurePeer(options.PeerUrl))
        {
            checks.Add(production
                ? new("ha_peer_transport", SecuritySeverity.Error, false,
                    "生产环境 Ha:PeerUrl 为非回环明文 HTTP，密钥环与设备凭据可能在链路上被窃取",
                    "为对等节点配置 HTTPS（配置内部 CA Ha:PeerCaCertificatePath 或精确指纹 Ha:PeerCertificateSha256）")
                : new("ha_peer_transport", SecuritySeverity.Warning, false, "开发环境主备对等连接使用非回环明文 HTTP", "生产前改用 HTTPS"));
        }
        else if (Uri.TryCreate(options.PeerUrl, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps)
        {
            try
            {
                HaPeerTls.ValidateTrustConfiguration(options);
                checks.Add(new("ha_peer_transport", SecuritySeverity.Info, true, "主备对等连接使用 HTTPS"));
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or CryptographicException)
            {
                checks.Add(new("ha_peer_tls_trust", SecuritySeverity.Error, false, ex.Message,
                    "修正 Ha:PeerCaCertificatePath / Ha:PeerCertificateSha256 后重启"));
            }
        }

        AddKeySourceCheck(checks, "ha_shared_key_source", DeploymentSecrets.HaSharedKey, options.SharedKey, secrets, security, production, required: true);
        AddKeySourceCheck(checks, "ha_shared_key_previous_source", DeploymentSecrets.HaSharedKeyPrevious, options.SharedKeyPrevious, secrets, security, production, required: false);

        if (production && options.AutoFailover && string.IsNullOrWhiteSpace(options.WitnessPath))
        {
            checks.Add(new("ha_witness_missing", SecuritySeverity.Error, false,
                "生产环境开启自动切换但未配置第三方仲裁目录 Ha:WitnessPath；仅靠应用心跳无法防止网络分区双主",
                "配置独立于两节点的共享仲裁目录并验证原子锁语义，或关闭 AutoFailover 仅手工切换"));
        }

        var dataDir = Path.GetDirectoryName(Path.GetFullPath(settings.ConfigDbPath))!;
        var keysDir = Path.Combine(dataDir, "keys");
        var stateDir = Path.GetFullPath(options.StateDir ?? Path.Combine(dataDir, "ha"));
        AddDirectoryCheck(checks, "ha_keys_permissions", keysDir, ownerOnly: true, production, "密钥目录");
        AddDirectoryCheck(checks, "ha_state_permissions", stateDir, ownerOnly: true, production, "主备状态目录");
        if (!string.IsNullOrWhiteSpace(options.WitnessPath))
            AddWitnessChecks(checks, Path.GetFullPath(options.WitnessPath), production);
        return checks;
    }

    private static void AddKeySourceCheck(List<SecurityCheck> checks, string code, string logicalName, string? value,
        SecretResolver secrets, SecurityOptions security, bool production, bool required)
    {
        var resolved = secrets.Resolve(logicalName);
        if (string.IsNullOrWhiteSpace(value)) return;
        if (resolved.Error is not null)
        {
            checks.Add(new(code, SecuritySeverity.Error, false, $"{logicalName} 来源不可用：{resolved.Error}",
                "修正密钥文件权限后重启"));
        }
        else if (resolved.IsProtected)
        {
            checks.Add(new(code, SecuritySeverity.Info, true, $"{logicalName} 来源：{resolved.Source}"));
        }
        else if (security.AllowLegacyConfigSecrets || !production)
        {
            checks.Add(new(code, SecuritySeverity.Warning, false, $"{logicalName} 仍来自普通配置或命令行",
                "迁移到环境变量或受限权限密钥文件"));
        }
        else if (required)
        {
            checks.Add(new(code, SecuritySeverity.Error, false, $"{logicalName} 来自普通配置，生产环境要求受保护来源",
                "通过 SCADA_SECRET_HA_SHARED_KEY 或受限权限的 secrets/ha-shared-key 提供"));
        }
    }

    private static void AddDirectoryCheck(List<SecurityCheck> checks, string code, string path, bool ownerOnly, bool production, string label)
    {
        if (!Directory.Exists(path))
        {
            checks.Add(new(code, SecuritySeverity.Info, true, $"{label}尚未创建，将在启动时以受限权限创建"));
            return;
        }
        if (OperatingSystem.IsWindows()) return;
        try
        {
            var mode = File.GetUnixFileMode(path);
            var forbidden = UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute
                | (ownerOnly ? UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute : 0);
            var ok = (mode & forbidden) == 0;
            checks.Add(ok
                ? new(code, SecuritySeverity.Info, true, $"{label}权限受限（{mode}）")
                : new(code, production ? SecuritySeverity.Error : SecuritySeverity.Warning, false,
                    $"{label}权限过宽（{mode}）：{path}", "收紧为仅服务账号可访问，例如目录 chmod 700、私钥文件 chmod 600"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            checks.Add(new(code, SecuritySeverity.Error, false, $"无法检查{label}权限：{ex.Message}", "检查目录属主与权限"));
        }
    }

    private static void AddWitnessChecks(List<SecurityCheck> checks, string witnessPath, bool production)
    {
        if (!Directory.Exists(witnessPath)) return;
        if (new DirectoryInfo(witnessPath).Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            checks.Add(new("ha_witness_permissions", SecuritySeverity.Error, false, "仲裁目录是符号链接/重解析点，拒绝使用", "改为明确的实体目录"));
            return;
        }
        if (OperatingSystem.IsWindows()) return;
        try
        {
            var mode = File.GetUnixFileMode(witnessPath);
            var ok = (mode & UnixFileMode.OtherWrite) == 0;
            checks.Add(ok
                ? new("ha_witness_permissions", SecuritySeverity.Info, true, "仲裁目录不可被其他用户写入")
                : new("ha_witness_permissions", production ? SecuritySeverity.Error : SecuritySeverity.Warning, false,
                    $"仲裁目录可被任意用户写入（{mode}）：{witnessPath}", "取消 other 写权限并交由专用服务账号管理"));
            foreach (var name in new[] { "lease.json", "lease.lock" })
            {
                var path = Path.Combine(witnessPath, name);
                if (!File.Exists(path)) continue;
                if (new FileInfo(path).Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    checks.Add(new("ha_witness_permissions", SecuritySeverity.Error, false, $"仲裁文件 {name} 是符号链接/重解析点，拒绝使用", "删除并让仲裁重新创建实体租约文件"));
                    continue;
                }
                var fileMode = File.GetUnixFileMode(path);
                if ((fileMode & UnixFileMode.OtherWrite) != 0)
                    checks.Add(new("ha_witness_permissions", production ? SecuritySeverity.Error : SecuritySeverity.Warning, false,
                        $"仲裁文件 {name} 可被任意用户改写", "取消 other 写权限"));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            checks.Add(new("ha_witness_permissions", SecuritySeverity.Error, false, $"无法检查仲裁目录权限：{ex.Message}", "检查目录属主与权限"));
        }
    }
}
