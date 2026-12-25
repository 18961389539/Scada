using System.Text;

namespace Scada.Server.Security;

/// <summary>部署期密钥的逻辑名、环境变量名与密钥文件名映射。</summary>
public static class DeploymentSecrets
{
    public const string JwtKey = "Jwt:Key";
    public const string HaSharedKey = "Ha:SharedKey";
    public const string HaSharedKeyPrevious = "Ha:SharedKeyPrevious";
    public const string BackupPassword = "Scada:BackupPassword";
    public const string BackupPasswordPrevious = "Scada:BackupPasswordPrevious";
    public const string MetricsToken = "Scada:MetricsToken";
    public const string ExternalTcpCertPassword = "External:Tcp:TlsCertPassword";
    public const string ExternalOpcUaCertPassword = "External:OpcUa:ServerCertPassword";
    public const string KestrelCertPassword = "Kestrel:Certificates:Default:Password";
    public const string HistoryPostgresConnectionString = "History:PostgresConnectionString";

    public static readonly IReadOnlyList<string> All =
    [
        JwtKey,
        HaSharedKey,
        HaSharedKeyPrevious,
        BackupPassword,
        BackupPasswordPrevious,
        MetricsToken,
        ExternalTcpCertPassword,
        ExternalOpcUaCertPassword,
        KestrelCertPassword,
        HistoryPostgresConnectionString
    ];

    public static string FileName(string secretName)
    {
        var normalized = Normalize(secretName, '-').ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(normalized)) throw new ArgumentException("密钥名不能为空", nameof(secretName));
        return normalized;
    }

    public static string EnvironmentVariable(string secretName) =>
        "SCADA_SECRET_" + Normalize(secretName, '_').ToUpperInvariant();

    /// <summary>与 ASP.NET Core 配置相同的双下划线环境变量形式，兼容既有 Jwt__Key 等部署。</summary>
    public static string LegacyEnvironmentVariable(string secretName) =>
        secretName.Replace(":", "__", StringComparison.Ordinal);

    private static string Normalize(string value, char separator)
    {
        var builder = new StringBuilder(value.Length);
        var pendingSeparator = false;
        foreach (var ch in value.Trim())
        {
            if (char.IsAsciiLetterOrDigit(ch))
            {
                if (pendingSeparator && builder.Length > 0) builder.Append(separator);
                builder.Append(ch);
                pendingSeparator = false;
            }
            else
            {
                pendingSeparator = true;
            }
        }
        return builder.ToString();
    }
}
