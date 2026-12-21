using System.Text.Json;
using Scada.Core.Options;
using Scada.Data;

namespace Scada.Engine.Maintenance;

// 站点维护的恢复清单（部署平面文件，不随完整备份打包）。字段均可留空，缺项会进入“仍需补齐的部署配置”。
public sealed class SiteRecoveryChecklist
{
    public string? SiteName { get; set; }
    public string? SiteConfigLocation { get; set; }
    public string? CredentialCustodian { get; set; }
    public string? DriverPackages { get; set; }
    public string? GatewayIdentity { get; set; }
    public string? Databases { get; set; }
    public string? ArchiveDirectories { get; set; }
    public string? LicenseHandling { get; set; }
    public string? LastReviewedAt { get; set; }
    public string? Notes { get; set; }
}

public sealed record RecoveryChecklistEntry(string Key, string Title, string Location, string Status, string? Owner, string? Note);

public sealed record RecoveryChecklist(
    string SiteName,
    DateTimeOffset GeneratedAt,
    bool HasSiteChecklist,
    IReadOnlyList<RecoveryChecklistEntry> Entries,
    IReadOnlyList<string> RemainingDeployment);

// 把站点恢复清单（data/recovery-checklist.json）与当前部署设置合并成一张恢复清单，
// 并列出完整备份不包含、空白目标机必须补齐的部署项。备份不打包站点文件/口令/驱动包/网关本地身份/许可。
public static class RecoveryChecklistBuilder
{
    public const string FileName = "recovery-checklist.json";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    /// <summary>默认位置：与配置库同目录（数据目录，部署平面）。离线恢复时把清单放在备份包旁即可被工具读取。</summary>
    public static string DefaultPath(ScadaSettings settings)
    {
        var dataDir = Path.GetDirectoryName(Path.GetFullPath(settings.ConfigDbPath))!;
        return Path.Combine(dataDir, FileName);
    }

    public static SiteRecoveryChecklist? LoadSiteChecklist(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
        try
        {
            return JsonSerializer.Deserialize<SiteRecoveryChecklist>(File.ReadAllText(path), Json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public static RecoveryChecklist Build(ScadaSettings settings, string? checklistPath = null)
    {
        var path = checklistPath ?? DefaultPath(settings);
        var site = LoadSiteChecklist(path);
        var dataDir = Path.GetDirectoryName(Path.GetFullPath(settings.ConfigDbPath))!;
        var runtimeDb = DataServiceCollectionExtensions.ResolveRuntimePath(settings);
        var siteFile = Filled(site?.SiteConfigLocation) ? site!.SiteConfigLocation! : Path.Combine(dataDir, "appsettings.Site.json");

        var driverRoot = settings.DriverPluginRoot;
        var hasDriverRoot = !string.IsNullOrWhiteSpace(driverRoot);
        var driverStatus = !hasDriverRoot ? "not-configured"
            : Directory.Exists(driverRoot) && settings.DriverPluginAllowSha256.Length > 0 ? "registered"
            : "missing";
        var driverLocation = hasDriverRoot ? driverRoot! : "未配置外部驱动插件（仅内置协议）";

        var reportsRoot = Path.GetFullPath(settings.ReportsRoot);
        var backupRoot = Path.GetFullPath(settings.BackupRoot);
        var archiveLocation = $"报表归档 {reportsRoot}（随备份）；备份目录 {backupRoot}（本机目录，不在备份内）"
            + (string.IsNullOrWhiteSpace(settings.OpcPkiRoot) ? "" : $"；OPC PKI {settings.OpcPkiRoot}（随备份）");

        var entries = new List<RecoveryChecklistEntry>
        {
            new("site-config", "站点配置位置", siteFile, Filled(site?.SiteConfigLocation) ? "registered" : "missing", null,
                "部署平面文件，不在备份包内；目标机保留/补齐监听地址、反向代理、DataRoot、Jwt:Key、Ha 字段与 HTTPS 证书。"),
            new("credentials", "凭据保管责任人", "JWT 密钥 / Scada:BackupPassword / 报表签名证书口令 / Data Protection 密钥（keys/ 随备份）",
                Filled(site?.CredentialCustodian) ? "registered" : "missing", site?.CredentialCustodian,
                "凭据保管责任人须在站点恢复清单中登记；恢复演练与切换前核对交接人。"),
            new("driver-packages", "驱动包", driverLocation, driverStatus, site?.DriverPackages,
                hasDriverRoot
                    ? "驱动插件 DLL 与 DriverPluginAllowSha256 不在备份包内：目标机单独复制并核对 SHA-256 允许列表。"
                    : "未配置外部驱动插件目录，使用内置协议；如现场有插件，请补齐目录与允许列表。"),
            new("gateway-identity", "网关身份",
                Filled(site?.GatewayIdentity) ? site!.GatewayIdentity! : "GatewayAgent 本地配置（ServerUrl / GatewayId / Token / DataRoot）",
                Filled(site?.GatewayIdentity) ? "registered" : "manual", site?.GatewayIdentity,
                "中心侧网关登记随配置库恢复；网关本地身份配置不在备份包内。"),
            new("databases", "数据库", $"配置库 {Path.GetFullPath(settings.ConfigDbPath)}；运行库 {runtimeDb}（均随备份恢复）",
                Filled(site?.Databases) ? "registered" : "in-backup", site?.Databases,
                "配置库、运行库、历史库随完整备份恢复，还原时写入目标目录。"),
            new("archive-directories", "归档目录", archiveLocation,
                Filled(site?.ArchiveDirectories) ? "registered" : "in-backup", site?.ArchiveDirectories,
                "报表归档随备份打包，还原时按新 ReportsRoot 重写路径；备份目录与异地副本需在目标机重建。"),
            new("license", "许可处理方式", Path.Combine(dataDir, "license.json") + "（不在备份包内）",
                Filled(site?.LicenseHandling) ? "registered" : "missing", site?.LicenseHandling,
                "激活码绑定机器码：同机恢复可沿用 license.json；换机需用新机器码重新签发激活码激活，或重新开始试用。")
        };

        var remaining = new List<string>
        {
            $"站点配置文件（{siteFile}）不在备份中：目标机需补齐监听地址、反向代理、DataRoot、Jwt:Key、Ha 字段及 HTTPS 证书。"
        };
        if (!string.IsNullOrWhiteSpace(settings.BackupPassword))
            remaining.Add("备份口令（Scada:BackupPassword / BackupPasswordPrevious）不在备份中：校验与还原加密包前从凭据保管处取回。");
        if (hasDriverRoot)
            remaining.Add($"驱动插件目录（{driverRoot}）及 DriverPluginAllowSha256 允许列表不在备份中：复制驱动包并在目标机站点配置登记。");
        remaining.Add("网关本地身份（GatewayAgent 的 GatewayId / Token / ServerUrl / DataRoot）不在中心备份中：网关沿用本机配置，或在目标机重新登记并下发配置。");
        remaining.Add($"许可：{Path.Combine(dataDir, "license.json")} 不在备份中且激活码绑定机器码；目标机需用新机器码重新签发激活码激活，或重新开始试用。");

        if (site is null)
        {
            remaining.Add(File.Exists(path)
                ? $"站点恢复清单（{path}）无法解析：请按 docs/recovery-checklist.md 修正 JSON。"
                : $"站点恢复清单（{path}）缺失：请登记站点配置位置、凭据保管责任人、驱动包、网关身份、数据库、归档目录与许可处理方式。");
        }
        else
        {
            var missing = new List<string>();
            if (!Filled(site.SiteConfigLocation)) missing.Add("站点配置位置");
            if (!Filled(site.CredentialCustodian)) missing.Add("凭据保管责任人");
            if (!Filled(site.DriverPackages)) missing.Add("驱动包");
            if (!Filled(site.GatewayIdentity)) missing.Add("网关身份");
            if (!Filled(site.Databases)) missing.Add("数据库");
            if (!Filled(site.ArchiveDirectories)) missing.Add("归档目录");
            if (!Filled(site.LicenseHandling)) missing.Add("许可处理方式");
            if (missing.Count > 0)
                remaining.Add($"站点恢复清单（{path}）未填写：{string.Join("、", missing)}。");
        }

        return new RecoveryChecklist(
            Filled(site?.SiteName) ? site!.SiteName! : "",
            DateTimeOffset.UtcNow,
            site is not null,
            entries,
            remaining);
    }

    private static bool Filled(string? value) => !string.IsNullOrWhiteSpace(value);
}