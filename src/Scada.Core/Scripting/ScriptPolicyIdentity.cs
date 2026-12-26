using System.Security.Cryptography;
using System.Text;

namespace Scada.Core.Scripting;

/// <summary>
/// 策略与执行器版本标识。策略版本会进入编译缓存键与运行时记录：
/// 即使源码完全不变，只调整部署策略（新增禁用 API、收窄串口/写点授权等）也会让首次调用重新校验并重新编译。
/// </summary>
public static class ScriptPolicyIdentity
{
    // 基础策略表（ScriptPolicy 的禁 API 清单）变化时必须提升此版本；与部署配置的 PolicyVersion 共同组成有效版本。
    // v3：补齐反射绕过（Type/Assembly/AppDomain/Activator/表达式树/dynamic）、
    // 文本文件 API、压缩文件 API 与外部方法声明，并加入执行前签名/审批校验。
    public const string BasePolicyVersion = "3";

    public static string Compose(string? configuredVersion, IEnumerable<string>? deniedTypes = null,
        IEnumerable<string>? deniedNamespaces = null, IEnumerable<string>? authorizedSerialProfiles = null,
        IEnumerable<int>? authorizedWriteTags = null)
    {
        var version = string.IsNullOrWhiteSpace(configuredVersion) ? "1" : configuredVersion.Trim();
        var builder = new StringBuilder();
        builder.Append(version).Append('\0').Append("base=").Append(BasePolicyVersion);
        AppendList(builder, "denyTypes", deniedTypes);
        AppendList(builder, "denyNamespaces", deniedNamespaces);
        AppendList(builder, "serials", authorizedSerialProfiles, wildcardWhenNull: true);
        AppendList(builder, "writes", authorizedWriteTags?.Select(x => x.ToString(System.Globalization.CultureInfo.InvariantCulture)), wildcardWhenNull: true);
        if (builder.Length <= 128) return builder.ToString();
        return version + ".p" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString())))[..16].ToLowerInvariant();
    }

    private static void AppendList(StringBuilder builder, string name, IEnumerable<string>? items, bool wildcardWhenNull = false)
    {
        builder.Append('|').Append(name).Append('=');
        if (items is null)
        {
            builder.Append(wildcardWhenNull ? "*" : "");
            return;
        }
        var first = true;
        foreach (var item in items.OrderBy(x => x, StringComparer.Ordinal))
        {
            if (!first) builder.Append(',');
            builder.Append(item);
            first = false;
        }
    }
}
