namespace Scada.Server.Configuration;

/// <summary>
/// 部署配置等级。Development/Test 允许本地临时配置；Staging/Production 启用全部安全门禁，
/// 缺少关键安全配置时在启动阶段直接失败。
/// </summary>
public enum ConfigurationLevel
{
    Development = 0,
    Test = 1,
    Staging = 2,
    Production = 3
}

public static class ConfigurationLevelResolver
{
    /// <summary>按 ASPNETCORE_ENVIRONMENT 解析配置等级；未知环境按 Production 处理（失败安全）。</summary>
    public static ConfigurationLevel Resolve(string? environmentName) =>
        environmentName?.Trim().ToLowerInvariant() switch
        {
            "development" or "dev" => ConfigurationLevel.Development,
            "test" or "testing" => ConfigurationLevel.Test,
            "staging" or "stage" => ConfigurationLevel.Staging,
            _ => ConfigurationLevel.Production
        };

    public static bool IsStrict(this ConfigurationLevel level) =>
        level is ConfigurationLevel.Staging or ConfigurationLevel.Production;

    public static bool AllowsTemporaryJwtKey(this ConfigurationLevel level) =>
        level is ConfigurationLevel.Development or ConfigurationLevel.Test;

    public static bool RequiresSecureCookiesByDefault(this ConfigurationLevel level) =>
        level.IsStrict();
}
