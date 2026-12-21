using Scada.Core.Options;
using Scada.Engine.Maintenance;

namespace Scada.Engine.Tests;

public sealed class RecoveryChecklistTests
{
    [Fact]
    public void BuildListsAllSevenItemsAndRemainingDeploymentWhenChecklistMissing()
    {
        using var dir = new TempDir();
        var settings = new ScadaSettings
        {
            ConfigDbPath = Path.Combine(dir.Path, "scada.db"),
            BackupRoot = Path.Combine(dir.Path, "backups"),
            ReportsRoot = Path.Combine(dir.Path, "reports")
        };

        var checklist = RecoveryChecklistBuilder.Build(settings);

        Assert.False(checklist.HasSiteChecklist);
        Assert.Equal(
            ["site-config", "credentials", "driver-packages", "gateway-identity", "databases", "archive-directories", "license"],
            checklist.Entries.Select(e => e.Key).ToArray());
        Assert.Equal("missing", checklist.Entries.Single(e => e.Key == "site-config").Status);
        Assert.Equal("missing", checklist.Entries.Single(e => e.Key == "credentials").Status);
        Assert.Equal("missing", checklist.Entries.Single(e => e.Key == "license").Status);
        Assert.Contains(checklist.RemainingDeployment, x => x.Contains("站点配置文件"));
        Assert.Contains(checklist.RemainingDeployment, x => x.Contains("许可"));
        Assert.Contains(checklist.RemainingDeployment, x => x.Contains("站点恢复清单") && x.Contains("缺失"));
    }

    [Fact]
    public void BuildMergesSiteChecklistAndReportsUnfilledFields()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, RecoveryChecklistBuilder.FileName);
        File.WriteAllText(path, """
            {
              "siteName": "一厂 1 号线",
              "siteConfigLocation": "D:\\scada\\data\\appsettings.Site.json",
              "credentialCustodian": "自动化科 张三",
              "driverPackages": "内置协议",
              "gatewayIdentity": "网关 #2 / GatewayAgent 本地配置",
              "databases": "config.db / runtime.db / history 随备份",
              "archiveDirectories": "reports 随备份；backups 本机目录",
              "licenseHandling": ""
            }
            """);
        var settings = new ScadaSettings { ConfigDbPath = Path.Combine(dir.Path, "scada.db") };

        var checklist = RecoveryChecklistBuilder.Build(settings);

        Assert.True(checklist.HasSiteChecklist);
        Assert.Equal("一厂 1 号线", checklist.SiteName);
        var credentials = checklist.Entries.Single(e => e.Key == "credentials");
        Assert.Equal("registered", credentials.Status);
        Assert.Equal("自动化科 张三", credentials.Owner);
        var license = checklist.Entries.Single(e => e.Key == "license");
        Assert.Equal("missing", license.Status);
        Assert.Contains(checklist.RemainingDeployment, x => x.Contains("未填写") && x.Contains("许可处理方式"));
        Assert.DoesNotContain(checklist.RemainingDeployment, x => x.Contains("未填写") && x.Contains("凭据保管责任人"));
    }

    [Fact]
    public void DriverPluginAndBackupPasswordAreListedWhenConfigured()
    {
        using var dir = new TempDir();
        var drivers = Path.Combine(dir.Path, "drivers");
        Directory.CreateDirectory(drivers);
        var settings = new ScadaSettings
        {
            ConfigDbPath = Path.Combine(dir.Path, "scada.db"),
            DriverPluginRoot = drivers,
            DriverPluginAllowSha256 = ["abc"],
            BackupPassword = "secret"
        };

        var checklist = RecoveryChecklistBuilder.Build(settings);

        Assert.Equal("registered", checklist.Entries.Single(e => e.Key == "driver-packages").Status);
        Assert.Contains(checklist.RemainingDeployment, x => x.Contains("驱动插件目录"));
        Assert.Contains(checklist.RemainingDeployment, x => x.Contains("备份口令"));
    }

    [Fact]
    public void UnparseableChecklistIsReportedInsteadOfThrowing()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, RecoveryChecklistBuilder.FileName);
        File.WriteAllText(path, "{ not json");
        var settings = new ScadaSettings { ConfigDbPath = Path.Combine(dir.Path, "scada.db") };

        var checklist = RecoveryChecklistBuilder.Build(settings);

        Assert.False(checklist.HasSiteChecklist);
        Assert.Contains(checklist.RemainingDeployment, x => x.Contains("无法解析"));
    }
}