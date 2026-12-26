using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Scada.Core.Enums;
using Scada.Core.Options;
using Scada.Core.Security;

namespace Scada.Collector.Drivers;

/// <summary>
/// 插件加载策略：默认拒绝一切外部 DLL；只有 SHA-256 在允许列表中的文件才会进入加载。
/// 覆盖内置协议还须显式声明协议名。
/// </summary>
internal sealed class DriverPluginPolicy
{
    private readonly HashSet<string> _allowedSha256;
    private readonly HashSet<ProtocolType> _overrideProtocols;
    private readonly IReadOnlySet<ProtocolType> _builtIns;
    private readonly IReadOnlyList<string> _trustedPublicKeys;
    private readonly bool _requireSignature;

    private DriverPluginPolicy(HashSet<string> allowedSha256, HashSet<ProtocolType> overrideProtocols, IReadOnlySet<ProtocolType> builtIns,
        string[] trustedPublicKeys, bool requireSignature)
    {
        _allowedSha256 = allowedSha256;
        _overrideProtocols = overrideProtocols;
        _builtIns = builtIns;
        _trustedPublicKeys = trustedPublicKeys;
        _requireSignature = requireSignature;
    }

    public bool HasAllowlist => _allowedSha256.Count > 0;
    public bool SignatureVerificationRequired => _requireSignature || _trustedPublicKeys.Count > 0;

    public static DriverPluginPolicy From(ScadaSettings settings, IReadOnlySet<ProtocolType> builtIns)
    {
        var hashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in settings.DriverPluginAllowSha256 ?? [])
        {
            var normalized = NormalizeSha256(raw);
            if (normalized.Length == 64) hashes.Add(normalized);
        }

        var overrides = new HashSet<ProtocolType>();
        foreach (var raw in settings.DriverPluginOverrideProtocols ?? [])
        {
            if (Enum.TryParse<ProtocolType>(raw.Trim(), ignoreCase: true, out var protocol))
                overrides.Add(protocol);
        }

        var publicKeys = (settings.DriverPluginTrustedPublicKeys ?? [])
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim())
            .ToArray();
        return new DriverPluginPolicy(hashes, overrides, builtIns, publicKeys, settings.DriverPluginRequireSignature);
    }

    // 依赖程序集在首次解析时才加载，同一个 DLL 可能被多个插件重复解析。
    // 缓存键带 (大小, 修改时间)：文件被替换后自然失效。插件目录本就应该只有管理员可写，
    // 能改文件的人也已经能改主机，因此这里不为"伪造时间戳"付出每次重算的代价。
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (long Length, long Ticks, string Hash)> HashCache
        = new(StringComparer.OrdinalIgnoreCase);

    public static string FileSha256(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists) return NormalizeSha256(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))));
        var length = info.Length;
        var ticks = info.LastWriteTimeUtc.Ticks;
        if (HashCache.TryGetValue(path, out var cached) && cached.Length == length && cached.Ticks == ticks) return cached.Hash;
        var hash = NormalizeSha256(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))));
        HashCache[path] = (length, ticks, hash);
        return hash;
    }

    public static string NormalizeSha256(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var text = value.Trim();
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) text = text[2..];
        var chars = new char[text.Length];
        var n = 0;
        foreach (var c in text)
        {
            if (c is '-' or ' ' or ':') continue;
            chars[n++] = char.ToUpper(c, CultureInfo.InvariantCulture);
        }
        return new string(chars, 0, n);
    }

    public bool AllowsFile(string sha256, out string? reason)
    {
        if (_allowedSha256.Count == 0)
        {
            reason = "未配置 Scada:DriverPluginAllowSha256，默认拒绝加载未允许的插件";
            return false;
        }
        if (!_allowedSha256.Contains(sha256))
        {
            reason = $"程序集哈希 {sha256} 不在 DriverPluginAllowSha256 允许列表中";
            return false;
        }
        reason = null;
        return true;
    }

    public bool AllowsProtocol(ProtocolType protocol, out string? reason)
    {
        if (_builtIns.Contains(protocol) && !_overrideProtocols.Contains(protocol))
        {
            reason = $"覆盖内置协议 {protocol} 须在 Scada:DriverPluginOverrideProtocols 中显式声明";
            return false;
        }
        reason = null;
        return true;
    }

    /// <summary>
    /// 插件程序集签名验证：签名文件与程序集同目录、命名为 &lt;dll&gt;.sig，
    /// 内容为 RSA-SHA256 PKCS#1 v1.5 对 DLL 原始字节签名后的 Base64 文本。
    /// 未配置信任公钥且未强制签名时保留旧版白名单兼容行为。
    /// </summary>
    public bool AllowsSignature(string path, out bool verified, out string? reason)
    {
        verified = false;
        if (!SignatureVerificationRequired)
        {
            reason = null;
            return true;
        }
        if (_trustedPublicKeys.Count == 0)
        {
            reason = "要求驱动插件签名但未配置 Scada:DriverPluginTrustedPublicKeys";
            return false;
        }
        var signaturePath = path + ".sig";
        if (!File.Exists(signaturePath))
        {
            reason = $"缺少驱动插件签名文件 {Path.GetFileName(signaturePath)}";
            return false;
        }
        byte[] signature;
        try
        {
            signature = Convert.FromBase64String(File.ReadAllText(signaturePath, Encoding.ASCII).Trim());
        }
        catch (FormatException)
        {
            reason = "驱动插件签名文件不是有效的 Base64 文本";
            return false;
        }
        byte[] payload;
        try { payload = File.ReadAllBytes(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            reason = $"无法读取驱动插件文件进行签名校验：{ex.Message}";
            return false;
        }
        foreach (var pem in _trustedPublicKeys)
        {
            try
            {
                using var rsa = RSA.Create();
                rsa.ImportFromPem(pem);
                if (rsa.VerifyData(payload, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
                {
                    verified = true;
                    reason = null;
                    return true;
                }
            }
            catch (Exception ex) when (ex is CryptographicException or ArgumentException or FormatException) { }
        }
        reason = "驱动插件签名验证失败（签名不匹配或签名公钥不受信任）";
        return false;
    }

    /// <summary>
    /// 统一运行时包信任声明校验：把 Scada:DriverPluginTrustedPublicKeys 映射到
    /// runtime-trust 策略，校验签发者/有效期/最低运行时/禁止降级/吊销/逐文件哈希。
    /// </summary>
    public RuntimePackageTrustResult VerifyRuntimeTrust(
        RuntimePackageTrustDeclaration declaration, string? signature,
        IReadOnlyDictionary<string, string>? actualFileHashes,
        string installedVersion = "", string currentRuntimeVersion = "", DateTimeOffset? now = null)
    {
        var reasons = new List<string>();
        foreach (var pem in _trustedPublicKeys)
        {
            string fingerprint;
            try { fingerprint = RuntimePackageTrustVerifier.Fingerprint(pem); }
            catch (Exception ex) when (ex is CryptographicException or ArgumentException) { continue; }
            var active = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [declaration.KeyId] = pem,
                [fingerprint] = pem
            };
            var policy = new RuntimePackageTrustPolicy(SignatureVerificationRequired, 30, active,
                new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.OrdinalIgnoreCase),
                new HashSet<string>(StringComparer.Ordinal));
            var result = RuntimePackageTrustVerifier.Verify(declaration, signature, policy, actualFileHashes,
                now, installedVersion, currentRuntimeVersion);
            if (result.Ok) return result;
            reasons.AddRange(result.Reasons);
        }
        if (_trustedPublicKeys.Count == 0) reasons.Add("要求驱动插件信任声明但未配置 Scada:DriverPluginTrustedPublicKeys");
        return new RuntimePackageTrustResult(false, reasons.Distinct(StringComparer.Ordinal).ToList(), "", "");
    }
}
