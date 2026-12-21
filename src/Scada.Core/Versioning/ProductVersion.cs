namespace Scada.Core.Versioning;

/// <summary>产品版本标识：行业包最低产品版本等兼容判断统一引用这里。</summary>
public static class ProductVersion
{
    public const string Current = "2026.12";

    public static bool IsCompatible(string? minimumVersion)
    {
        if (string.IsNullOrWhiteSpace(minimumVersion)) return true;
        if (!AppVersionRule.TryParse(minimumVersion, out var minimum)) return false;
        if (!AppVersionRule.TryParse(Current, out var current)) return true;
        return current >= minimum;
    }
}