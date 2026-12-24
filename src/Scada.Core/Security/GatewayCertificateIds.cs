using System.Formats.Asn1;
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;

namespace Scada.Core.Security;

/// <summary>网关客户端证书中的编号与用途约定，由中心校验器与网关代理共用。</summary>
public static class GatewayCertificateIds
{
    public const string GatewayUriPrefix = "scada://gateway/";
    public const string ClientAuthOid = "1.3.6.1.5.5.7.3.2";
    public const string AnyEkuOid = "2.5.29.37.0";
    private static readonly Regex CnGatewayId = new(@"(?:^|,)\s*CN\s*=\s*gateway:([1-9][0-9]*)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>从 SAN URI（scada://gateway/{id}）或 CN（gateway:{id}）提取证书声明的网关编号。</summary>
    public static int? TryExtractGatewayId(X509Certificate2 cert)
    {
        foreach (var extension in cert.Extensions)
        {
            if (extension.Oid?.Value != "2.5.29.17") continue;
            // SAN GeneralName：[6] IMPLICIT IA5String = URI。
            var reader = new AsnReader(extension.RawData, AsnEncodingRules.DER).ReadSequence();
            while (reader.HasData)
            {
                var tag = reader.PeekTag();
                if (tag.TagClass == TagClass.ContextSpecific && tag.TagValue == 6 && !tag.IsConstructed)
                {
                    var uri = reader.ReadCharacterString(UniversalTagNumber.IA5String, tag);
                    if (!uri.StartsWith(GatewayUriPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                    var tail = uri[GatewayUriPrefix.Length..].TrimEnd('/');
                    if (int.TryParse(tail, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0) return id;
                }
                else reader.ReadEncodedValue();
            }
        }
        var match = CnGatewayId.Match(cert.Subject ?? "");
        return match.Success && int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var cnId) ? cnId : null;
    }

    public static bool HasClientAuthEku(X509Certificate2 cert)
    {
        var eku = cert.Extensions.OfType<X509EnhancedKeyUsageExtension>().FirstOrDefault();
        if (eku is null) return true; // 未声明 EKU 时按传统证书处理，由绑定 PIN 兜底。
        var oids = eku.EnhancedKeyUsages;
        return oids.Count == 0 || oids.Cast<Oid>().Any(x => x.Value is ClientAuthOid or AnyEkuOid);
    }
}
