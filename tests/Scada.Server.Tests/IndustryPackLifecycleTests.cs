using System.Text.Json;
using System.Text.Json.Nodes;
using Scada.Server.Projects;

namespace Scada.Server.Tests;

/// <summary>
/// 行业模板生命周期验收：迁移脚本、字段变更预览、现场覆盖项保护、
/// 升级后自动验收、批量升级进度/失败隔离与一键回滚。
/// </summary>
public sealed class IndustryPackLifecycleTests
{
    private static readonly string[] BuiltInIds =
    [
        "assembly-line", "burn-in-test", "leak-test", "test-bench",
        "tightening", "vacuum-cleaner-test", "vision-inspection"
    ];

    [Theory]
    [InlineData("assembly-line")]
    [InlineData("burn-in-test")]
    [InlineData("leak-test")]
    [InlineData("test-bench")]
    [InlineData("tightening")]
    [InlineData("vacuum-cleaner-test")]
    [InlineData("vision-inspection")]
    public void BuiltInTemplatesDeclareCompleteLifecycle(string packId)
    {
        var manifest = BuiltInIndustryPacks.Find(packId);
        Assert.NotNull(manifest);
        var policy = IndustryPackLifecyclePolicy.FromJson(manifest.Lifecycle);
        Assert.True(policy.FieldPreviewEnabled);
        Assert.Contains("deviceIp", policy.ProtectedParameters);
        Assert.Contains("plcAddress", policy.ProtectedParameters);
        Assert.Contains("devices.host", policy.ProtectedFields);
        Assert.Contains("integrity", policy.AcceptanceChecks);
        Assert.Contains("checksum", policy.AcceptanceChecks);
        Assert.True(policy.SnapshotBeforeUpgrade);
        Assert.True(policy.PreserveOverrides);
        Assert.True(policy.ContinueOnFailure);
        Assert.Equal(1, policy.MaxConcurrency);
    }

    [Fact]
    public void MigrationPlannerSelectsContinuousChainAndRejectsGaps()
    {
        var migrations = new[]
        {
            Migration("1.0.0", "1.1.0"),
            Migration("1.1.0", "1.2.0"),
            Migration("1.2.0", "2.0.0")
        };
        var plan = IndustryPackMigrationPlanner.Plan(migrations, "1.0.0", "2.0.0");
        Assert.Equal(3, plan.Count);
        Assert.Equal("2.0.0", plan[^1].ToVersion);
        Assert.Empty(IndustryPackMigrationPlanner.Plan(migrations, "2.0.0", "1.0.0"));
        var broken = new[] { Migration("1.0.0", "1.1.0"), Migration("1.2.0", "2.0.0") };
        Assert.Throws<ProjectException>(() => IndustryPackMigrationPlanner.Plan(broken, "1.0.0", "2.0.0"));
    }

    [Fact]
    public void MigrationStepsRespectProtectedOverrides()
    {
        var package = new ProjectPackage();
        package.Section("devices").Add(new ProjectItem
        {
            Key = "dev1",
            Data = new JsonObject { ["host"] = "192.168.1.50", ["oldName"] = "旧名称", ["port"] = 502 }
        });
        var steps = new[]
        {
            new IndustryPackMigrationStep("copyField", "devices.dev1.name", "devices.dev1.oldName"),
            new IndustryPackMigrationStep("renameField", "devices.dev1.portNew", "devices.dev1.port"),
            new IndustryPackMigrationStep("setDefault", "devices.dev1.station", null, JsonDocument.Parse("1").RootElement.Clone()),
            new IndustryPackMigrationStep("validate", "devices.dev1.name")
        };
        var migration = new IndustryPackMigration("1.0.0", "1.1.0", "示例迁移", steps);
        var applied = IndustryPackLifecycleEngine.ApplyMigrations(package, [migration], ["devices.host"]);
        Assert.Equal(4, applied.Count);
        var data = package.Section("devices")[0].Data;
        Assert.Equal("192.168.1.50", data["host"]!.GetValue<string>());
        Assert.Equal("旧名称", data["name"]!.GetValue<string>());
        Assert.Equal(502, data["portNew"]!.GetValue<int>());
        Assert.False(data.ContainsKey("port"));
        Assert.Equal(1, data["station"]!.GetValue<int>());
    }

    [Fact]
    public void OverrideProtectionDetectsAndRestoresFieldValues()
    {
        var current = new ProjectPackage();
        current.Section("devices").Add(new ProjectItem
        {
            Key = "dev1",
            Data = new JsonObject { ["host"] = "10.0.0.99", ["port"] = 502 }
        });
        var template = new ProjectPackage();
        template.Section("devices").Add(new ProjectItem
        {
            Key = "dev1",
            Data = new JsonObject { ["host"] = "127.0.0.1", ["port"] = 502 }
        });
        var overrides = IndustryPackLifecycleEngine.DetectOverrides(current, template, ["devices.host"]);
        var entry = Assert.Single(overrides);
        Assert.Equal("10.0.0.99", entry.ProtectedValue!.GetValue<string>());
        Assert.Equal(1, IndustryPackLifecycleEngine.RestoreOverrides(template, overrides));
        Assert.Equal("10.0.0.99", template.Section("devices")[0].Data["host"]!.GetValue<string>());
    }

    [Fact]
    public void AcceptanceChecksPassForValidPackageAndFailForBrokenReference()
    {
        var package = new ProjectPackage();
        package.Section("tags").Add(new ProjectItem { Key = "T1", Data = new JsonObject { ["name"] = "温度" } });
        package.Section("alarmRules").Add(new ProjectItem { Key = "A1", Data = new JsonObject { ["alarmTagRef"] = "T1" } });
        package.Section("screens").Add(new ProjectItem { Key = "S1", Data = new JsonObject { ["name"] = "画面" } });
        var manifest = new IndustryPackManifest { PackId = "demo", Version = "1.0.0", Checksum = IndustryPackService.Checksum(package) };
        var checks = new[] { "integrity", "checksum", "dependencies", "tag-bindings", "alarm-bindings", "screen-bindings" };
        var ok = IndustryPackLifecycleEngine.VerifyAcceptance(manifest, package, checks, true);
        Assert.True(ok.AllPassed);

        package.Section("alarmRules")[0].Data["alarmTagRef"] = "MISSING";
        manifest.Checksum = IndustryPackService.Checksum(package);
        var bad = IndustryPackLifecycleEngine.VerifyAcceptance(manifest, package, checks, true);
        Assert.False(bad.AllPassed);
        Assert.Contains(bad.Items, x => x.Check == "tag-bindings" && !x.Ok);
    }

    [Fact]
    public async Task BatchUpgradeContinuesAfterSingleFailureAndRestoresOnFailure()
    {
        var policy = IndustryPackLifecyclePolicy.Default with { ContinueOnFailure = true, SnapshotBeforeUpgrade = true };
        var runner = new IndustryPackBatchRunner(policy);
        var progressReports = new List<IndustryPackBatchProgress>();
        var rolledBack = new List<string>();
        var progress = await runner.RunAsync(
            ["dev-1", "dev-2", "dev-3"],
            (target, _) => Task.FromResult(new IndustryPackRollbackSnapshot(target, "demo", "1.0.0", "1.1.0",
                "sha", new ProjectPackage(), [], DateTimeOffset.UtcNow.ToString("O"))),
            (target, _) => target == "dev-2"
                ? throw new ProjectException("单台升级失败")
                : Task.FromResult(new IndustryPackAcceptanceResult(true, [new IndustryPackAcceptanceItem("checksum", true, "ok")])),
            (snapshot, _) => { rolledBack.Add(snapshot.TargetId); return Task.CompletedTask; },
            progressReports.Add);

        Assert.Equal(3, progress.Total);
        Assert.Equal(2, progress.Succeeded);
        Assert.Equal(1, progress.Failed);
        Assert.Equal(100, progress.Percent);
        Assert.True(progress.Finished);
        Assert.Equal(["dev-2"], rolledBack);
        Assert.Equal(3, progressReports.Count);
        Assert.Contains(progress.Items, x => !x.Succeeded && x.RolledBack && x.Error!.Contains("单台升级失败"));

        var restored = await IndustryPackBatchRunner.RollbackAsync(
            progress.Items.Where(x => x.Succeeded && x.Snapshot is not null).Select(x => x.Snapshot!).ToList(),
            (snapshot, _) => { rolledBack.Add("rollback:" + snapshot.TargetId); return Task.CompletedTask; });
        Assert.Equal(2, restored);
        Assert.Contains("rollback:dev-1", rolledBack);
        Assert.Contains("rollback:dev-3", rolledBack);
    }

    [Fact]
    public void FieldPreviewMarksProtectedOverrides()
    {
        var installed = new IndustryPackManifest { PackId = "demo", Version = "1.0.0" };
        installed.Parameters.Add(new IndustryPackParameter { Key = "deviceIp", Label = "设备 IP", Default = "10.0.0.1" });
        var candidate = new IndustryPackManifest { PackId = "demo", Version = "1.1.0" };
        candidate.Parameters.Add(new IndustryPackParameter { Key = "deviceIp", Label = "设备 IP 地址", Default = "10.0.0.2" });
        candidate.Payload = new ProjectPackage();
        candidate.Payload.Section("tags").Add(new ProjectItem { Key = "T1", Data = new JsonObject { ["name"] = "温度" } });
        var compatibility = IndustryPackCompatibility.Compare(installed, candidate);
        var policy = IndustryPackLifecyclePolicy.Default with { ProtectedParameters = ["deviceIp"] };
        var fields = IndustryPackLifecycleEngine.PreviewFields(compatibility, policy, []);
        var ip = Assert.Single(fields, x => x.Field == "parameters.deviceIp");
        Assert.True(ip.ProtectedOverride);
        Assert.Contains("10.0.0.1", ip.Before);
        Assert.Contains("10.0.0.2", ip.After);
    }

    private static IndustryPackMigration Migration(string from, string to) =>
        new(from, to, $"{from}->{to}", [new IndustryPackMigrationStep("validate", "devices.*.name", Description: "名称必填")]);
}
