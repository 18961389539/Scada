using System.Security.Cryptography;
using System.Text;
using Scada.Core.Security;
using System.Text.Json;

namespace Scada.Core.Scripting;

/// <summary>
/// 发布脚本的审批清单与 RSA-SHA256 签名。签名覆盖发布版本、脚本/库哈希、白名单、审批人与审批时间；
/// 运行前重新计算哈希并验证签名，修改数据库中的已发布源码或审批字段都会导致验证失败。
/// </summary>
public sealed record ScriptPublicationManifest(
    int JobId, long Revision, string ScriptHash, string LibraryHash,
    string ReadTags, string WriteTags, string Libraries, string LibraryVersions,
    string Approver, long ApprovedTs)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public string ToCanonicalJson() => JsonSerializer.Serialize(new
    {
        jobId = JobId,
        revision = Revision,
        scriptHash = ScriptHash,
        libraryHash = LibraryHash,
        readTags = ReadTags,
        writeTags = WriteTags,
        libraries = Libraries,
        libraryVersions = LibraryVersions,
        approver = Approver,
        approvedTs = ApprovedTs
    }, Json);
}

public static class ScriptPublicationSignature
{
    public const string ApprovalStatusApproved = "Approved";
    public const string ApprovalStatusPending = "Pending";
    public const string DefaultSigningKeyId = "script-signing";

    public static string Sign(ScriptPublicationManifest manifest, string privateKeyPem)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        if (string.IsNullOrWhiteSpace(privateKeyPem)) throw new ArgumentException("脚本签名私钥为空。", nameof(privateKeyPem));
        var payload = Encoding.UTF8.GetBytes(manifest.ToCanonicalJson());
        using var rsa = RSA.Create();
        rsa.ImportFromPem(privateKeyPem);
        if (rsa.KeySize < 2048) throw new CryptographicException("脚本签名 RSA 密钥长度不得小于 2048 位。");
        return Convert.ToBase64String(rsa.SignData(payload, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
    }

    public static bool Verify(ScriptPublicationManifest manifest, string? signature, IEnumerable<string>? trustedPublicKeys)
    {
        if (string.IsNullOrWhiteSpace(signature) || trustedPublicKeys is null) return false;
        byte[] raw;
        try { raw = Convert.FromBase64String(signature); }
        catch (FormatException) { return false; }
        var payload = Encoding.UTF8.GetBytes(manifest.ToCanonicalJson());
        foreach (var pem in trustedPublicKeys)
        {
            if (string.IsNullOrWhiteSpace(pem)) continue;
            try
            {
                using var rsa = RSA.Create();
                rsa.ImportFromPem(pem);
                if (rsa.KeySize >= 2048 && rsa.VerifyData(payload, raw, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
                    return true;
            }
            catch (Exception exception) when (exception is CryptographicException or ArgumentException or FormatException) { }
        }
        return false;
    }

    public static string PublicKeyFromPrivate(string privateKeyPem)
    {
        using var rsa = RSA.Create();
        rsa.ImportFromPem(privateKeyPem);
        return rsa.ExportSubjectPublicKeyInfoPem();
    }

    public static ScriptPublicationManifest ManifestFor(CSharpScriptRequest request) => new(
        request.JobId, request.ScriptRevision, request.ScriptHash, request.LibraryHash,
        request.ApprovedReadTags, request.ApprovedWriteTags, request.ApprovedLibraries,
        request.LibraryVersions, request.ApprovedBy, request.ApprovedTs);

    public static bool VerifyRequest(CSharpScriptRequest request, IEnumerable<string>? trustedPublicKeys)
    {
        if (!request.RequireSignedExecution) return true;
        if (!string.Equals(request.ApprovalStatus, ApprovalStatusApproved, StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(request.ApprovedBy) || request.ApprovedTs <= 0
            || request.JobId <= 0 || request.ScriptRevision <= 0
            || string.IsNullOrWhiteSpace(request.ScriptHash)
            || !string.Equals(ScriptAuditDigest.HashText(request.Source), request.ScriptHash, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(ScriptAuditDigest.HashText(request.LibrarySource ?? ""), request.LibraryHash, StringComparison.OrdinalIgnoreCase))
            return false;
        var approvedReads = ParseIds(request.ApprovedReadTags);
        var approvedWrites = ParseIds(request.ApprovedWriteTags);
        if ((request.Inputs?.Keys ?? Enumerable.Empty<int>()).Any(id => !approvedReads.Contains(id))
            || !approvedWrites.SetEquals(request.WritableTags ?? []))
            return false;
        return Verify(ManifestFor(request), request.ScriptSignature, trustedPublicKeys);
    }

    /// <summary>
    /// 独立脚本包 ZIP 的统一信任声明校验（与 tools/release/runtime-trust.mjs 兼容）。
    /// 数据库中的脚本审批签名仍由 VerifyRequest 负责，两者签名对象不同、互不干扰。
    /// </summary>
    public static RuntimePackageTrustResult VerifyWithTrustDeclaration(
        JsonElement? declarationElement, string? signature, RuntimePackageTrustPolicy policy,
        IReadOnlyDictionary<string, string>? actualFileHashes,
        DateTimeOffset? now = null, string? installedVersion = null, string? currentRuntimeVersion = null)
    {
        var declaration = RuntimePackageTrustDeclaration.Parse(declarationElement);
        return RuntimePackageTrustVerifier.Verify(declaration, signature, policy, actualFileHashes,
            now, installedVersion, currentRuntimeVersion);
    }

    private static HashSet<int> ParseIds(string? text)
    {
        var result = new HashSet<int>();
        foreach (var token in (text ?? "").Split([',', ';', ' ', '\t', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (int.TryParse(token, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var id) && id > 0)
                result.Add(id);
        return result;
    }
}
