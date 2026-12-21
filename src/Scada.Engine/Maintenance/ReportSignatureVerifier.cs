using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;

namespace Scada.Engine.Maintenance;

/// <summary>CMS 分离签名检查结果（不含“是否为当前在线证书”判断，由在线 ReportSigner 补上）。</summary>
public sealed record ReportSignatureCheck(
    bool Present, bool Valid, string? Error, string? Subject, string? Thumbprint, long? SigningTs, bool ChainTrusted, bool SelfSigned);

// 报表归档与电子签名审批使用的 PKCS#7/CMS 分离签名验证（SHA-256）。
// 在线验证（ReportSigner）与无服务环境的恢复演练/离线抽查共用这一实现，保证两边判定一致。
public static class ReportSignatureVerifier
{
    public static ReportSignatureCheck Verify(byte[] content, string? signature, string? expectedThumbprint)
    {
        if (string.IsNullOrEmpty(signature)) return new(false, false, "未签名", null, null, null, false, false);
        try
        {
            var cms = new SignedCms(new ContentInfo(content), detached: true);
            cms.Decode(Convert.FromBase64String(signature));
            var info = cms.SignerInfos.Count == 1 ? cms.SignerInfos[0] : throw new CryptographicException("签名者数量不为 1");
            info.CheckSignature(verifySignatureOnly: true);
            var cert = info.Certificate ?? throw new CryptographicException("签名中缺少证书");
            long? signingTs = null;
            foreach (var attr in info.SignedAttributes)
                if (attr.Oid.Value == "1.2.840.113549.1.9.5")
                    signingTs = new DateTimeOffset(new Pkcs9SigningTime(attr.Values[0].RawData).SigningTime.ToUniversalTime(), TimeSpan.Zero).ToUnixTimeMilliseconds();
            var selfSigned = cert.SubjectName.RawData.AsSpan().SequenceEqual(cert.IssuerName.RawData);
            var chainTrusted = false;
            // 只验证证书链（含吊销）是否受信；失败仅让 chainTrusted 为 false，签名有效性已在上面验证通过。
            // 系统自签名证书走到这里必然不受信，属预期的正常结果，不返回错误。
            try { info.CheckSignature(verifySignatureOnly: false); chainTrusted = true; } catch (CryptographicException) { }
            if (expectedThumbprint is not null && !string.Equals(expectedThumbprint, cert.Thumbprint, StringComparison.OrdinalIgnoreCase))
                return new(true, false, "签名证书与归档记录不一致", cert.Subject, cert.Thumbprint, signingTs, chainTrusted, selfSigned);
            return new(true, true, null, cert.Subject, cert.Thumbprint, signingTs, chainTrusted, selfSigned);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            return new(true, false, "签名无效或内容已被修改：" + ex.Message, null, null, null, false, false);
        }
    }
}