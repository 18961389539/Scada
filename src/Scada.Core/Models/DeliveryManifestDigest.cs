using System.Security.Cryptography;
using System.Text;

namespace Scada.Core.Models;

/// <summary>
/// 交付清单的稳定内容摘要。只覆盖站点、工程、版本和内容指纹等稳定字段，
/// 按固定字段顺序与长度前缀序列化，排除生成时间、操作者等易变元数据，
/// 因此同一交付内容重复计算结果一致（B0-3）。
/// </summary>
public static class DeliveryManifestDigest
{
    /// <summary>参与摘要的稳定字段，顺序即摘要输入顺序，调整顺序会改变历史摘要。</summary>
    public static readonly IReadOnlyList<string> StableFields =
    [
        "siteId", "projectId", "productVersion", "configVersion", "configContentHash",
        "templateVersion", "brandVersion", "languagePackVersion"
    ];

    public static string Compute(
        string siteId,
        string projectId,
        string productVersion,
        string configVersion,
        string configContentHash,
        string templateVersion,
        string brandVersion,
        string languagePackVersion)
    {
        var builder = new StringBuilder();
        Append(builder, "siteId", siteId);
        Append(builder, "projectId", projectId);
        Append(builder, "productVersion", productVersion);
        Append(builder, "configVersion", configVersion);
        Append(builder, "configContentHash", configContentHash);
        Append(builder, "templateVersion", templateVersion);
        Append(builder, "brandVersion", brandVersion);
        Append(builder, "languagePackVersion", languagePackVersion);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()));
        return Convert.ToHexString(hash).ToLowerInvariant();

        // 长度前缀避免字段值中的分隔符造成拼接歧义；空值统一按空串参与摘要。
        static void Append(StringBuilder target, string name, string? value)
        {
            var text = value ?? "";
            target.Append(name).Append('=').Append(text.Length.ToString(System.Globalization.CultureInfo.InvariantCulture))
                .Append(':').Append(text).Append('\n');
        }
    }
}
