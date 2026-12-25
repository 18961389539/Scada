using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Scada.Server.Security;

public enum SecretSource
{
    None,
    External,
    Environment,
    File,
    SiteFile,
    Configuration
}

/// <summary>一次密钥解析结果。Value 只用于启动装配，不得序列化到日志、API 或诊断包。</summary>
public sealed record SecretResolution(string Name, string? Value, SecretSource Source, string? Location = null, string? Error = null)
{
    public bool Found => Error is null && !string.IsNullOrWhiteSpace(Value);

    /// <summary>受保护的来源：外部 Secret Provider、环境变量、受限权限密钥文件/站点文件。</summary>
    public bool IsProtected => Error is null && Source is SecretSource.External or SecretSource.Environment
        or SecretSource.File or SecretSource.SiteFile;
}

public interface ISecretProvider
{
    SecretResolution? TryResolve(string name);
}

public sealed record SecretDiagnostic(string Name, bool Configured, string Source, bool Protected, string? Error)
{
    public static SecretDiagnostic From(SecretResolution resolution) => new(
        resolution.Name, resolution.Found, resolution.Source.ToString(), resolution.IsProtected, resolution.Error);
}

public static class SecretDiagnostics
{
    public static IReadOnlyList<SecretDiagnostic> Describe(SecretResolver resolver) =>
        resolver.ResolveAll().Select(SecretDiagnostic.From).ToArray();
}

/// <summary>
/// 统一密钥解析链：外部 Provider → 环境变量 → 密钥文件 → 站点配置文件 → 旧配置/命令行。
/// 后两项只用于兼容已有部署，生产环境由安全评估决定是否允许。
/// </summary>
public sealed class SecretResolver
{
    private readonly IReadOnlyList<ISecretProvider> _providers;

    public SecretResolver(IEnumerable<ISecretProvider> providers) => _providers = providers.ToArray();

    public SecretResolution Resolve(string name)
    {
        foreach (var provider in _providers)
        {
            if (provider.TryResolve(name) is { } hit) return hit;
        }
        return new SecretResolution(name, null, SecretSource.None);
    }

    public IReadOnlyList<SecretResolution> ResolveAll() => DeploymentSecrets.All.Select(Resolve).ToArray();

    /// <summary>把解析到的非空密钥写入配置覆盖，旧代码继续从 IConfiguration/Options 读取同一个值。</summary>
    public IReadOnlyDictionary<string, string?> ValueOverrides()
    {
        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in DeploymentSecrets.All)
        {
            var hit = Resolve(name);
            if (hit.Found) values[name] = hit.Value;
        }
        return values;
    }

    public static SecretResolver Create(IConfiguration configuration, string secretsDirectory, string? siteSettingsPath = null,
        IEnumerable<ISecretProvider>? externalProviders = null, Func<string, string?>? environmentLookup = null,
        IReadOnlyDictionary<string, string>? windowsCertificateThumbprints = null, string? windowsCertificateStore = null)
    {
        var providers = new List<ISecretProvider>();
        if (externalProviders is not null) providers.AddRange(externalProviders);
        providers.Add(new EnvironmentSecretProvider(environmentLookup));
        if (windowsCertificateThumbprints is { Count: > 0 })
            providers.Add(new WindowsCertificateSecretProvider(windowsCertificateThumbprints, windowsCertificateStore));
        providers.Add(new FileSecretProvider(secretsDirectory));
        if (!string.IsNullOrWhiteSpace(siteSettingsPath)) providers.Add(new SiteFileSecretProvider(siteSettingsPath, configuration));
        providers.Add(new ConfigurationSecretProvider(configuration));
        return new SecretResolver(providers);
    }

    public static string ResolveDirectory(IConfiguration configuration, string dataRoot, SecurityOptions options)
    {
        var configured = options.SecretsDirectory;
        if (string.IsNullOrWhiteSpace(configured)) configured = configuration["SCADA_SECRETS_DIR"];
        if (string.IsNullOrWhiteSpace(configured)) configured = "secrets";
        return Path.GetFullPath(Path.IsPathRooted(configured) ? configured : Path.Combine(dataRoot, configured));
    }
}

/// <summary>
/// Windows 证书存储密钥来源：把带私钥的证书按固定规则导出为 PKCS#8 Base64 密钥材料。
/// 映射键为逻辑名（Jwt:Key）或密钥文件名（jwt-key）；证书须安装在当前服务账号可读的证书存储。
/// 导出结果稳定且不含随机盐，可供同一证书的多节点共享；非 Windows 环境不启用该来源。
/// </summary>
public sealed class WindowsCertificateSecretProvider : ISecretProvider
{
    private readonly IReadOnlyDictionary<string, string> _thumbprints;
    private readonly StoreLocation _location;

    public WindowsCertificateSecretProvider(IReadOnlyDictionary<string, string> thumbprints, string? location = null)
    {
        _thumbprints = new Dictionary<string, string>(thumbprints, StringComparer.OrdinalIgnoreCase);
        _location = string.Equals(location, "CurrentUser", StringComparison.OrdinalIgnoreCase)
            ? StoreLocation.CurrentUser : StoreLocation.LocalMachine;
    }

    public SecretResolution? TryResolve(string name)
    {
        var thumbprint = _thumbprints.GetValueOrDefault(name) ?? _thumbprints.GetValueOrDefault(DeploymentSecrets.FileName(name));
        if (string.IsNullOrWhiteSpace(thumbprint)) return null;
        var normalized = new string(thumbprint.Where(Uri.IsHexDigit).ToArray()).ToUpperInvariant();
        var locationLabel = "windows-cert:" + _location + ":" + normalized[..Math.Min(8, normalized.Length)];
        if (!OperatingSystem.IsWindows())
            return new SecretResolution(name, null, SecretSource.External, locationLabel, "Windows 证书存储来源只在 Windows 可用");
        if (normalized.Length != 64)
            return new SecretResolution(name, null, SecretSource.External, locationLabel, "证书指纹必须是 64 位 SHA-256 十六进制");
        try
        {
            using var store = new X509Store(StoreName.My, _location);
            store.Open(OpenFlags.OpenExistingOnly | OpenFlags.ReadOnly);
            // X509FindType.FindByThumbprint 比较的是证书的 SHA-1 指纹，而配置按安全策略只接受
            // 64 位 SHA-256。按证书原始 DER 的 SHA-256 逐张匹配，避免把 SHA-256 传给 SHA-1 查找器永远找不到。
            X509Certificate2? match = null;
            foreach (var candidate in store.Certificates)
            {
                if (match is null && string.Equals(
                        Convert.ToHexString(SHA256.HashData(candidate.RawData)), normalized, StringComparison.Ordinal))
                {
                    match = candidate;
                    continue;
                }
                candidate.Dispose();
            }
            if (match is null)
                return new SecretResolution(name, null, SecretSource.External, locationLabel, "证书存储中未找到指定指纹的证书");
            using var certificate = match;
            return new SecretResolution(name, ExportMaterial(certificate), SecretSource.External, locationLabel);
        }
        catch (Exception ex) when (ex is CryptographicException or PlatformNotSupportedException)
        {
            return new SecretResolution(name, null, SecretSource.External, locationLabel, "无法读取 Windows 证书私钥：" + ex.Message);
        }
    }

    public static string ExportMaterial(X509Certificate2 certificate)
    {
        using var rsa = certificate.GetRSAPrivateKey();
        if (rsa is not null) return Convert.ToBase64String(rsa.ExportPkcs8PrivateKey());
        using var ecdsa = certificate.GetECDsaPrivateKey();
        if (ecdsa is not null) return Convert.ToBase64String(ecdsa.ExportPkcs8PrivateKey());
        throw new CryptographicException("证书不包含受支持的 RSA/ECDSA 私钥");
    }
}

public sealed class EnvironmentSecretProvider(Func<string, string?>? lookup = null) : ISecretProvider
{
    private readonly Func<string, string?> _lookup = lookup ?? Environment.GetEnvironmentVariable;

    public SecretResolution? TryResolve(string name)
    {
        foreach (var variable in new[] { DeploymentSecrets.EnvironmentVariable(name), DeploymentSecrets.LegacyEnvironmentVariable(name) })
        {
            var value = _lookup(variable);
            if (!string.IsNullOrWhiteSpace(value))
                return new SecretResolution(name, value.Trim(), SecretSource.Environment, "env:" + variable);
        }
        return null;
    }
}

/// <summary>
/// 受保护密钥文件目录：每个逻辑密钥一个无扩展名 UTF-8 文件（如 secrets/jwt-key）。
/// Unix 上拒绝 other 任意权限、group 写/执行权限；Windows 依赖数据目录的 NTFS 继承保护。
/// </summary>
public sealed class FileSecretProvider(string directory) : ISecretProvider
{
    private const int MaxBytes = 64 * 1024;
    public string DirectoryPath { get; } = Path.GetFullPath(directory);

    public SecretResolution? TryResolve(string name)
    {
        var path = Path.Combine(DirectoryPath, DeploymentSecrets.FileName(name));
        if (!File.Exists(path)) return null;
        var location = "file:" + Path.GetFileName(path);
        var error = SecretFilePermissions.Check(path, DirectoryPath);
        if (error is not null) return new SecretResolution(name, null, SecretSource.File, location, error);
        try
        {
            var info = new FileInfo(path);
            if (info.Length > MaxBytes)
                return new SecretResolution(name, null, SecretSource.File, location, $"密钥文件超过 {MaxBytes} 字节上限");
            var value = File.ReadAllText(path, Encoding.UTF8).TrimEnd('\r', '\n');
            if (string.IsNullOrWhiteSpace(value))
                return new SecretResolution(name, null, SecretSource.File, location, "密钥文件为空");
            if (value.IndexOf('\0') >= 0)
                return new SecretResolution(name, null, SecretSource.File, location, "密钥文件包含非法 NUL 字符");
            return new SecretResolution(name, value, SecretSource.File, location);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new SecretResolution(name, null, SecretSource.File, location, "无法读取密钥文件：" + ex.Message);
        }
    }
}

/// <summary>
/// 兼容既有 appsettings.Site.json。只有文件权限足够收紧时才视为受保护来源；
/// 新部署推荐使用环境变量或 secrets/ 文件。
/// </summary>
public sealed class SiteFileSecretProvider : ISecretProvider
{
    private readonly string _path;
    private readonly IConfiguration? _effectiveConfiguration;
    private readonly JsonNode? _root;
    private readonly string? _error;

    public SiteFileSecretProvider(string path, IConfiguration? effectiveConfiguration = null)
    {
        _path = Path.GetFullPath(path);
        _effectiveConfiguration = effectiveConfiguration;
        // 路径可能来自显式配置但文件尚未创建；此时不提供任何密钥，也不阻断后续 Provider。
        if (!File.Exists(_path)) return;
        var permissionError = SecretFilePermissions.CheckPublicFile(_path, Path.GetDirectoryName(_path)!);
        if (permissionError is not null) { _error = permissionError; return; }
        try { _root = JsonNode.Parse(File.ReadAllText(_path, Encoding.UTF8)); }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            _error = "站点配置文件无法解析：" + ex.Message;
        }
    }

    public SecretResolution? TryResolve(string name)
    {
        if (_error is not null) return new SecretResolution(name, null, SecretSource.SiteFile, "site:" + Path.GetFileName(_path), _error);
        if (_root is null) return null;
        var value = Lookup(_root, name);
        if (string.IsNullOrWhiteSpace(value)) return null;
        // 命令行、环境变量等更高优先级来源覆盖了站点文件时，不能把最终值误标为受保护的站点来源。
        var effective = _effectiveConfiguration?[name];
        if (!string.IsNullOrWhiteSpace(effective) && !string.Equals(effective, value, StringComparison.Ordinal)) return null;
        return new SecretResolution(name, value, SecretSource.SiteFile, "site:" + Path.GetFileName(_path));
    }

    private static string? Lookup(JsonNode? node, string name)
    {
        // 推荐配置节嵌套；同时兼容 {"Jwt:Key": "..."} 这种平铺写法。
        if (node is JsonObject flat && flat.TryGetPropertyValue(name, out var direct) && Scalar(direct) is { } flatValue) return flatValue;
        var current = node;
        foreach (var segment in name.Split(':'))
        {
            if (current is not JsonObject obj) return null;
            JsonNode? next = null;
            foreach (var property in obj)
            {
                if (string.Equals(property.Key, segment, StringComparison.OrdinalIgnoreCase))
                {
                    next = property.Value;
                    break;
                }
            }
            if (next is null) return null;
            current = next;
        }
        return Scalar(current);
    }

    private static string? Scalar(JsonNode? node) => node switch
    {
        JsonValue value when value.TryGetValue<string>(out var text) => text,
        JsonValue value when value.TryGetValue<long>(out var number) => number.ToString(System.Globalization.CultureInfo.InvariantCulture),
        _ => null
    };
}

public sealed class ConfigurationSecretProvider(IConfiguration configuration) : ISecretProvider
{
    public SecretResolution? TryResolve(string name)
    {
        var value = configuration[name];
        return string.IsNullOrWhiteSpace(value)
            ? null
            : new SecretResolution(name, value, SecretSource.Configuration, "config:" + name);
    }
}

internal static class SecretFilePermissions
{
    private const UnixFileMode ForbiddenFileBits = UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute
        | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute;
    private const UnixFileMode ForbiddenDirectoryBits = UnixFileMode.GroupWrite | UnixFileMode.OtherWrite;

    public static string? Check(string file, string directory)
    {
        if (!OperatingSystem.IsWindows())
        {
            try
            {
                var fileMode = File.GetUnixFileMode(file);
                if ((fileMode & ForbiddenFileBits) != 0)
                    return $"密钥文件权限过宽（{fileMode}），要求仅属主可写且其他用户无权限，例如 chmod 600";
                var directoryMode = File.GetUnixFileMode(directory);
                if ((directoryMode & ForbiddenDirectoryBits) != 0)
                    return $"密钥目录权限过宽（{directoryMode}），要求同组与其他用户不可写，例如 chmod 700";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return "无法检查密钥文件权限：" + ex.Message;
            }
        }
        return null;
    }

    public static string? CheckPublicFile(string file, string directory) => Check(file, directory);
}
