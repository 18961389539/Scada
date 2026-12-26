using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Scada.Core.Security;

/// <summary>
/// 与 tools/release/runtime-trust.mjs 完全兼容的运行时包信任校验：
/// 签发者、版本、最低运行时、依赖摘要、有效期、签名、公钥轮换/吊销与禁止降级。
/// 驱动插件、行业包、脚本包共用同一声明和策略语义。
/// </summary>
public sealed record RuntimePackageTrustDeclaration(
    int SchemaVersion,
    string PackageKind,
    string PackageId,
    string Issuer,
    string Version,
    string MinimumRuntimeVersion,
    string DependencyDigest,
    string ValidFrom,
    string ValidTo,
    string KeyId,
    SortedDictionary<string, string> Files)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public string ToCanonicalJson() => JsonSerializer.Serialize(new
    {
        schemaVersion = SchemaVersion,
        packageKind = PackageKind,
        packageId = PackageId,
        issuer = Issuer,
        version = NormalizeVersion(Version),
        minimumRuntimeVersion = NormalizeVersion(MinimumRuntimeVersion),
        dependencyDigest = (DependencyDigest ?? "").ToLowerInvariant(),
        validFrom = ValidFrom,
        validTo = ValidTo,
        keyId = KeyId,
        files = Files
    }, Json);

    public static string NormalizeVersion(string? value) => (value ?? "").Trim().TrimStart('v', 'V');

    public static int CompareVersions(string? left, string? right)
    {
        var a = NormalizeVersion(left).Split(['.', '+', '-'], StringSplitOptions.RemoveEmptyEntries);
        var b = NormalizeVersion(right).Split(['.', '+', '-'], StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < Math.Max(a.Length, b.Length); i++)
        {
            var x = i < a.Length ? a[i] : "0";
            var y = i < b.Length ? b[i] : "0";
            if (x == y) continue;
            var nx = int.TryParse(x, NumberStyles.None, CultureInfo.InvariantCulture, out var ix);
            var ny = int.TryParse(y, NumberStyles.None, CultureInfo.InvariantCulture, out var iy);
            if (nx && ny) return ix.CompareTo(iy);
            if (nx != ny) return nx ? 1 : -1;
            return string.CompareOrdinal(x, y);
        }
        return 0;
    }

    public static RuntimePackageTrustDeclaration? Parse(JsonElement? element)
    {
        if (element is null || element.Value.ValueKind != JsonValueKind.Object) return null;
        var root = element.Value;
        var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (root.TryGetProperty("files", out var filesElement) && filesElement.ValueKind == JsonValueKind.Object)
            foreach (var property in filesElement.EnumerateObject())
                if (property.Value.ValueKind == JsonValueKind.String)
                    files[property.Name] = property.Value.GetString() ?? "";
        return new RuntimePackageTrustDeclaration(
            root.TryGetProperty("schemaVersion", out var sv) && sv.TryGetInt32(out var schema) ? schema : 0,
            Text(root, "packageKind"), Text(root, "packageId"), Text(root, "issuer"),
            Text(root, "version"), Text(root, "minimumRuntimeVersion"), Text(root, "dependencyDigest"),
            Text(root, "validFrom"), Text(root, "validTo"), Text(root, "keyId"), files);
    }

    private static string Text(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? "" : "";
}

public sealed record RuntimePackageTrustPolicy(
    bool RequireSignature,
    int RotationGraceDays,
    IReadOnlyDictionary<string, string> ActiveKeys,
    IReadOnlySet<string> RevokedKeyIds,
    IReadOnlySet<string> RevokedFingerprints,
    IReadOnlySet<string> IssuerAllowlist)
{
    public static RuntimePackageTrustPolicy Default { get; } = new(
        true, 30, new Dictionary<string, string>(StringComparer.Ordinal),
        new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.OrdinalIgnoreCase),
        new HashSet<string>(StringComparer.Ordinal));

    public static RuntimePackageTrustPolicy FromJson(JsonElement? element)
    {
        if (element is null || element.Value.ValueKind != JsonValueKind.Object) return Default;
        var root = element.Value;
        var active = new Dictionary<string, string>(StringComparer.Ordinal);
        if (root.TryGetProperty("activeKeys", out var keys) && keys.ValueKind == JsonValueKind.Object)
            foreach (var property in keys.EnumerateObject())
            {
                var pem = property.Value.ValueKind == JsonValueKind.String
                    ? property.Value.GetString()
                    : property.Value.ValueKind == JsonValueKind.Object && property.Value.TryGetProperty("publicKey", out var k)
                        ? k.GetString() : null;
                if (!string.IsNullOrWhiteSpace(pem)) active[property.Name] = pem.Trim();
            }
        return new RuntimePackageTrustPolicy(
            !root.TryGetProperty("requireSignature", out var req) || req.ValueKind != JsonValueKind.False,
            root.TryGetProperty("rotationGraceDays", out var grace) && grace.TryGetInt32(out var days) ? days : 30,
            active,
            ReadSet(root, "revokedKeys", StringComparer.Ordinal),
            ReadSet(root, "revokedFingerprints", StringComparer.OrdinalIgnoreCase),
            ReadSet(root, "issuerAllowlist", StringComparer.Ordinal));
    }

    private static HashSet<string> ReadSet(JsonElement root, string name, StringComparer comparer)
    {
        var result = new HashSet<string>(comparer);
        if (root.TryGetProperty(name, out var array) && array.ValueKind == JsonValueKind.Array)
            foreach (var item in array.EnumerateArray())
                if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                    result.Add(item.GetString()!);
        return result;
    }
}

public sealed record RuntimePackageTrustResult(
    bool Ok, IReadOnlyList<string> Reasons, string KeyId, string Fingerprint)
{
    public static RuntimePackageTrustResult Failure(params string[] reasons) => new(false, reasons, "", "");
}

public static class RuntimePackageTrustVerifier
{
    private static readonly HashSet<string> SupportedKinds = new(StringComparer.Ordinal)
    {
        "driver", "industry-pack", "script-pack", "server", "gateway", "desktop", "backup-tool"
    };

    /// <summary>计算 SPKI 公钥 SHA-256 指纹（与 Node keyFingerprint 一致）。</summary>
    public static string Fingerprint(string publicKeyPem)
    {
        using var rsa = RSA.Create();
        rsa.ImportFromPem(publicKeyPem);
        return Convert.ToHexString(SHA256.HashData(rsa.ExportSubjectPublicKeyInfo())).ToLowerInvariant();
    }

    public static bool VerifySignature(RuntimePackageTrustDeclaration declaration, string? signature, string publicKeyPem)
    {
        if (string.IsNullOrWhiteSpace(signature)) return false;
        try
        {
            using var rsa = RSA.Create();
            rsa.ImportFromPem(publicKeyPem);
            if (rsa.KeySize < 2048) return false;
            var raw = Convert.FromBase64String(signature.Trim());
            return rsa.VerifyData(Encoding.UTF8.GetBytes(declaration.ToCanonicalJson()), raw,
                HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException or FormatException)
        {
            return false;
        }
    }

    public static RuntimePackageTrustResult Verify(
        RuntimePackageTrustDeclaration? declaration,
        string? signature,
        RuntimePackageTrustPolicy policy,
        IReadOnlyDictionary<string, string>? actualFileHashes,
        DateTimeOffset? now = null,
        string? installedVersion = null,
        string? currentRuntimeVersion = null,
        string? publicKeyOverride = null)
    {
        var reasons = new List<string>();
        if (declaration is null || declaration.SchemaVersion != 1)
            reasons.Add("缺少或不受支持的 runtime-package-trust.json schemaVersion");
        if (declaration is null || !SupportedKinds.Contains(declaration.PackageKind))
            reasons.Add($"非法 packageKind：{declaration?.PackageKind}");
        if (declaration is null || string.IsNullOrWhiteSpace(declaration.PackageId) || string.IsNullOrWhiteSpace(declaration.Issuer)
            || string.IsNullOrWhiteSpace(declaration.Version) || string.IsNullOrWhiteSpace(declaration.MinimumRuntimeVersion)
            || string.IsNullOrWhiteSpace(declaration.KeyId))
            reasons.Add("packageId/issuer/version/minimumRuntimeVersion/keyId 缺失");
        if (declaration is null || !System.Text.RegularExpressions.Regex.IsMatch(declaration.DependencyDigest ?? "", "^[0-9a-fA-F]{64}$"))
            reasons.Add("dependencyDigest 不是 64 位 SHA-256");

        var ts = (now ?? DateTimeOffset.UtcNow).UtcDateTime;
        if (declaration is not null)
        {
            if (!DateTimeOffset.TryParse(declaration.ValidFrom, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var from)
                || !DateTimeOffset.TryParse(declaration.ValidTo, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var to)
                || from >= to)
                reasons.Add("validFrom/validTo 无效");
            else if (ts < from.UtcDateTime) reasons.Add($"包尚未生效（validFrom={declaration.ValidFrom}）");
            else if (ts > to.UtcDateTime) reasons.Add($"包已过期（validTo={declaration.ValidTo}）");

            if (!string.IsNullOrWhiteSpace(currentRuntimeVersion) &&
                RuntimePackageTrustDeclaration.CompareVersions(currentRuntimeVersion, declaration.MinimumRuntimeVersion) < 0)
                reasons.Add($"运行时 {currentRuntimeVersion} 低于包要求 {declaration.MinimumRuntimeVersion}");
            if (!string.IsNullOrWhiteSpace(installedVersion) &&
                RuntimePackageTrustDeclaration.CompareVersions(declaration.Version, installedVersion) < 0)
                reasons.Add($"禁止降级安装：候选 {declaration.Version} 低于已安装 {installedVersion}");
            if (policy.IssuerAllowlist.Count > 0 && !policy.IssuerAllowlist.Contains(declaration.Issuer))
                reasons.Add($"签发者不在信任列表：{declaration.Issuer}");
        }

        var matchedKey = "";
        var fingerprint = "";
        if (policy.RevokedKeyIds.Contains(declaration?.KeyId ?? ""))
            reasons.Add($"签发密钥已吊销：{declaration?.KeyId}");
        if (!string.IsNullOrWhiteSpace(publicKeyOverride))
        {
            try
            {
                fingerprint = Fingerprint(publicKeyOverride);
                if (policy.RevokedFingerprints.Contains(fingerprint)) reasons.Add("提供的公钥指纹已在吊销列表");
            }
            catch (Exception ex) when (ex is CryptographicException or ArgumentException) { reasons.Add("提供的公钥无效"); }
        }
        if (policy.RequireSignature)
        {
            if (string.IsNullOrWhiteSpace(signature)) reasons.Add("缺少 runtime-package-trust.sig 签名");
            else if (declaration is not null)
            {
                var candidates = new List<string>();
                if (!string.IsNullOrWhiteSpace(publicKeyOverride)) candidates.Add(publicKeyOverride);
                else if (policy.ActiveKeys.TryGetValue(declaration.KeyId, out var pem)) candidates.Add(pem);
                else reasons.Add($"keyId {declaration.KeyId} 不在当前信任策略的 activeKeys 中（须完成公钥轮换登记）");
                foreach (var pem in candidates)
                {
                    try
                    {
                        var fp = Fingerprint(pem);
                        if (policy.RevokedFingerprints.Contains(fp)) { reasons.Add("验签公钥指纹已吊销"); continue; }
                        if (VerifySignature(declaration, signature, pem)) { matchedKey = declaration.KeyId; fingerprint = fp; break; }
                    }
                    catch (Exception ex) when (ex is CryptographicException or ArgumentException) { }
                }
                if (string.IsNullOrEmpty(matchedKey)) reasons.Add("签名验证失败（错误公钥、清单被修改或密钥已吊销）");
            }
        }

        if (declaration is not null && actualFileHashes is not null)
        {
            foreach (var (name, expected) in declaration.Files)
            {
                if (!actualFileHashes.TryGetValue(name, out var actual))
                { reasons.Add($"缺少文件 {name}"); continue; }
                if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                    reasons.Add($"SHA-256 不匹配 {name}");
            }
            foreach (var name in actualFileHashes.Keys)
                if (!declaration.Files.ContainsKey(name)) reasons.Add($"清单外文件 {name}");
            if (declaration.Files.TryGetValue("dependencies.json", out var depHash) &&
                !string.Equals(depHash, declaration.DependencyDigest, StringComparison.OrdinalIgnoreCase))
                reasons.Add("dependencyDigest 与 dependencies.json 的 SHA-256 不一致");
        }
        return new RuntimePackageTrustResult(reasons.Count == 0, reasons, matchedKey, fingerprint);
    }
}
