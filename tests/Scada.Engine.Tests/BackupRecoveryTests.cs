using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Options;
using Scada.Core.Security;
using Scada.Data;
using Scada.Data.Infrastructure;
using Scada.Engine.History;
using Scada.Engine.Maintenance;
using CoreHistoryValue = Scada.Core.Models.HistoryValue;
using DbHistoryValue = Scada.Data.HistoryValue;

namespace Scada.Engine.Tests;

public sealed class BackupRecoveryTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task BackupPackageContainsCompleteStructureChecksumsAndRestorePlan()
    {
        using var rig = new Rig();
        await rig.PrepareAsync(rich: true);

        var summary = await rig.Backups.CreateAsync(default);
        using (var zip = ZipFile.OpenRead(summary.Path))
        {
            var names = zip.Entries.Select(x => x.FullName.Replace('\\', '/')).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var expected in new[]
                     {
                         "manifest.json", "config.db", "runtime.db", "checksums.sha256", "restore-plan.json",
                         "hmi/pages.json", "hmi/resources.json", "recipes/templates.json", "recipes/recipes.json",
                         "scripts/libraries.json", "scripts/jobs.json", "certificates/references.json",
                         "configuration/alarm-rules.json", "configuration/drivers.json",
                         "configuration/protocols.json", "configuration/permissions.json",
                         "templates/project-templates.json"
                     })
                Assert.Contains(expected, names);
            Assert.Contains(names, x => x.StartsWith("history/", StringComparison.Ordinal) && x.EndsWith(".db", StringComparison.Ordinal));
        }

        var verification = await rig.Backups.VerifyAsync(summary.FileName, default);
        Assert.True(verification.Valid, string.Join("；", verification.Problems));
        var manifest = verification.Manifest!;
        Assert.Equal(BackupCompatibilityPolicy.CurrentFormatVersion, manifest.FormatVersion);
        Assert.Equal(BackupCompatibilityPolicy.Compatible, verification.Compatibility!.Status);
        Assert.NotNull(manifest.SystemVersion);
        Assert.Equal(Scada.Core.Versioning.ProductVersion.Current, manifest.SystemVersion!.Version);
        Assert.False(string.IsNullOrWhiteSpace(manifest.SystemVersion.Commit));
        Assert.NotNull(manifest.DatabaseVersions?.Config);
        Assert.NotEmpty(manifest.DatabaseVersions!.Config!.AppliedMigrations);
        Assert.Equal(1, manifest.Counts!.HmiPages);
        Assert.Equal(2, manifest.Counts.HmiResources);
        Assert.Equal(1, manifest.Counts.Recipes);
        Assert.Equal(1, manifest.Counts.Scripts);
        Assert.Equal(1, manifest.Counts.Templates);
        Assert.Equal(1, manifest.Counts.Users);
        Assert.True(manifest.Counts.CertificateReferences >= 1);

        using var zipRead = ZipFile.OpenRead(summary.Path);
        var planEntry = zipRead.GetEntry("restore-plan.json")!;
        await using (var stream = planEntry.Open())
        {
            var plan = await JsonSerializer.DeserializeAsync<BackupRestorePlan>(stream, Json);
            Assert.NotNull(plan);
            Assert.Equal(12, plan!.Steps.Count);
            Assert.Contains(plan.Steps, x => x.Key == "backup-current-environment");
            Assert.Contains(plan.Steps, x => x.Key == "health-check");
            Assert.Contains(plan.Mappings, x => x.Source == "config.db" && x.Target == "scada.db");
            Assert.Equal(manifest.Counts.HmiPages, plan.ExpectedCounts.HmiPages);
        }

        var checksumEntry = zipRead.GetEntry("checksums.sha256")!;
        using var checksumReader = new StreamReader(checksumEntry.Open());
        var lines = (await checksumReader.ReadToEndAsync()).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.NotEmpty(lines);
        Assert.All(lines, line =>
        {
            Assert.True(line.Length > 66);
            Assert.True(line[..64].All(Uri.IsHexDigit));
            Assert.Equal(' ', line[64]);
        });
        Assert.Contains(lines, x => x.EndsWith("  config.db", StringComparison.Ordinal));
        Assert.Contains(lines, x => x.EndsWith("  restore-plan.json", StringComparison.Ordinal));
        Assert.Contains(lines, x => x.EndsWith("  manifest.json", StringComparison.Ordinal));

        var preview = await rig.Backups.PlanRestoreAsync(summary.FileName, null, default);
        Assert.True(preview.Ready, string.Join("；", preview.Problems));
        Assert.Equal(12, preview.Plan!.Steps.Count);
        Assert.Equal(BackupCompatibilityPolicy.Compatible, preview.Compatibility!.Status);
    }

    [Fact]
    public async Task EmptyEnvironmentRestorePreservesHmiAlarmsRecipesScriptsAndPermissions()
    {
        using var rig = new Rig();
        await rig.PrepareAsync(rich: true);
        var backup = await rig.Backups.CreateAsync(default);
        var target = Path.Combine(rig.Root, "restored-empty");

        var report = await rig.Backups.RestoreAsync(backup.FileName, target, default);

        Assert.True(report.Ok);
        Assert.Equal(BackupRestoreStatuses.Succeeded, report.Status);
        Assert.NotNull(report.Health);
        Assert.True(report.Health!.Ok, string.Join("；", report.Health.Errors));
        Assert.Equal(12, report.Steps!.Count);
        Assert.Equal("skipped", report.Steps.Single(x => x.Key == "start-services").Status);
        Assert.True(File.Exists(report.LogPath));
        Assert.Contains(report.Health.Checks, x => x.Key == "hmi.pages" && x.Ok);
        Assert.Contains(report.Health.Checks, x => x.Key == "alarm.rules" && x.Ok);
        Assert.Contains(report.Health.Checks, x => x.Key == "recipes.versions" && x.Ok);
        Assert.Contains(report.Health.Checks, x => x.Key == "permissions.assignments" && x.Ok);
        Assert.True(File.Exists(Path.Combine(target, "hmi", "pages.json")));
        Assert.True(File.Exists(Path.Combine(target, "recipes", "recipes.json")));
        Assert.True(File.Exists(Path.Combine(target, "scripts", "jobs.json")));
        Assert.True(File.Exists(Path.Combine(target, "certificates", "references.json")));

        await using var db = OpenConfig(Path.Combine(target, "scada.db"));
        Assert.Equal("主画面", (await db.ProcessScreens.SingleAsync()).Name);
        Assert.Equal("主画面", (await db.ProcessScreens.SingleAsync()).PublishedName);
        Assert.Equal("主图库", (await db.HmiLibrary.SingleAsync()).Name);
        Assert.Equal("默认布局", (await db.HmiLayouts.SingleAsync()).Name);
        Assert.Equal("高温", (await db.AlarmRules.SingleAsync()).Message);
        Assert.Equal("配方模板", (await db.RecipeTemplates.SingleAsync()).Name);
        Assert.Equal("配方一", (await db.Recipes.SingleAsync()).Name);
        Assert.Equal("公共脚本库", (await db.ScriptLibraries.SingleAsync()).Name);
        Assert.Equal("计算脚本", (await db.CalcJobs.SingleAsync()).Name);
        Assert.Equal("设备对象模板", (await db.ObjectTemplates.SingleAsync()).Name);
        Assert.Equal("admin", (await db.Users.SingleAsync()).UserName);
        Assert.Equal("管理员角色", (await db.AccessRoles.SingleAsync()).Name);
        Assert.Single(await db.UserRoleAssignments.ToListAsync());
    }

    [Fact]
    public async Task CorruptedChecksumOrMissingRestorePlanIsRejectedBeforeTargetChanges()
    {
        using var rig = new Rig();
        await rig.PrepareAsync(rich: true);
        var backup = await rig.Backups.CreateAsync(default);

        var tamperedWork = Path.Combine(rig.Root, "tampered");
        ZipFile.ExtractToDirectory(backup.Path, tamperedWork);
        await File.AppendAllTextAsync(Path.Combine(tamperedWork, "hmi", "pages.json"), "\n");
        var tamperedName = "full_tampered_checksum.zip";
        ZipFile.CreateFromDirectory(tamperedWork, Path.Combine(rig.Backups.Root, tamperedName));

        var tampered = await rig.Backups.VerifyAsync(tamperedName, default);
        Assert.False(tampered.Valid);
        Assert.Contains(tampered.Problems, x => x.Contains("哈希不符", StringComparison.Ordinal)
                                                || x.Contains("checksums.sha256", StringComparison.Ordinal));
        var target = Path.Combine(rig.Root, "must-stay-empty");
        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Backups.RestoreAsync(tamperedName, target, default));
        Assert.False(Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any());

        var missingPlanWork = Path.Combine(rig.Root, "missing-plan");
        ZipFile.ExtractToDirectory(backup.Path, missingPlanWork);
        File.Delete(Path.Combine(missingPlanWork, "restore-plan.json"));
        var missingPlanName = "full_missing_plan.zip";
        ZipFile.CreateFromDirectory(missingPlanWork, Path.Combine(rig.Backups.Root, missingPlanName));
        var missingPlan = await rig.Backups.VerifyAsync(missingPlanName, default);
        Assert.False(missingPlan.Valid);
        Assert.Contains(missingPlan.Problems, x => x.Contains("restore-plan.json", StringComparison.Ordinal));

        var checksumWork = Path.Combine(rig.Root, "bad-checksum");
        ZipFile.ExtractToDirectory(backup.Path, checksumWork);
        var checksumPath = Path.Combine(checksumWork, "checksums.sha256");
        var text = await File.ReadAllTextAsync(checksumPath);
        await File.WriteAllTextAsync(checksumPath, "0000000000000000000000000000000000000000000000000000000000000000  config.db\n" + text);
        var checksumName = "full_bad_checksum_list.zip";
        ZipFile.CreateFromDirectory(checksumWork, Path.Combine(rig.Backups.Root, checksumName));
        var badChecksum = await rig.Backups.VerifyAsync(checksumName, default);
        Assert.False(badChecksum.Valid);
        Assert.Contains(badChecksum.Problems, x => x.Contains("checksums.sha256", StringComparison.Ordinal));
    }

    [Fact]
    public void CompatibilityPolicyRejectsNewerPackageUnknownMigrationAndAllowsForwardMigration()
    {
        var compatibleDb = new BackupDatabaseVersion(
            "config", "config.db", true, true,
            ["m1", "m2"], ["m1", "m2", "m3"], [], []);
        var compatible = BackupCompatibilityPolicy.Evaluate(
            1, "2026.12", "1.0.0", new BackupDatabaseVersions(compatibleDb, null, []), "2026.12");
        Assert.Equal(BackupCompatibilityPolicy.Compatible, compatible.Status);
        Assert.True(compatible.CanRestore);

        var forwardDb = compatibleDb with { PendingMigrations = ["m3"] };
        var forward = BackupCompatibilityPolicy.Evaluate(
            1, "2026.11", "1.0.0", new BackupDatabaseVersions(forwardDb, null, []), "2026.12");
        Assert.Equal(BackupCompatibilityPolicy.MigrateForward, forward.Status);
        Assert.True(forward.CanRestore);
        Assert.True(forward.RequiresMigration);

        var unknownDb = compatibleDb with { AppliedMigrations = ["m1", "future_migration"], UnknownMigrations = ["future_migration"] };
        var unknown = BackupCompatibilityPolicy.Evaluate(
            1, "2026.12", "1.0.0", new BackupDatabaseVersions(unknownDb, null, []), "2026.12");
        Assert.Equal(BackupCompatibilityPolicy.Incompatible, unknown.Status);
        Assert.False(unknown.CanRestore);

        var newer = BackupCompatibilityPolicy.Evaluate(
            1, "2099.01", "1.0.0", new BackupDatabaseVersions(compatibleDb, null, []), "2026.12");
        Assert.Equal(BackupCompatibilityPolicy.Incompatible, newer.Status);

        var futureFormat = BackupCompatibilityPolicy.Evaluate(
            BackupCompatibilityPolicy.CurrentFormatVersion + 1, "2026.12", "1.0.0",
            new BackupDatabaseVersions(compatibleDb, null, []), "2026.12");
        Assert.Equal(BackupCompatibilityPolicy.Incompatible, futureFormat.Status);

        var legacy = BackupCompatibilityPolicy.Evaluate(
            0, null, "1.0.0", new BackupDatabaseVersions(compatibleDb, null, []), "2026.12");
        Assert.True(legacy.LegacyPackage);
        Assert.True(legacy.CanRestore);
        Assert.Contains(legacy.Warnings, x => x.Contains("旧格式", StringComparison.Ordinal));
    }

    [Fact]
    public async Task LegacyBackupFromOlderMigrationMigratesForwardDuringRestore()
    {
        using var rig = new Rig();
        await rig.PrepareAsync(rich: false);
        var oldDir = Path.Combine(rig.Root, "legacy-source");
        Directory.CreateDirectory(oldDir);
        var oldConfig = Path.Combine(oldDir, "config.db");
        await using (var db = OpenConfig(oldConfig))
        {
            var migrations = db.Database.GetMigrations().ToList();
            Assert.True(migrations.Count > 1);
            await db.GetService<IMigrator>().MigrateAsync(migrations[^2]);
        }

        await using (var conn = new SqliteConnection($"Data Source={oldConfig};Pooling=False"))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO "Area" (Id, Name, Description, Revision) VALUES (10, '一区', '旧包区域', 1);
                INSERT INTO "Device" (Id, Name, Protocol, Host, Port, StationNumber, ByteOrder, PollIntervalMs, TimeoutMs, Enabled, AreaId)
                    VALUES (1, '旧设备', 0, '127.0.0.1', 502, 1, 0, 1000, 3000, 1, 10);
                INSERT INTO "Tag" (Id, DeviceId, AreaId, Kind, Name, Description, Area, Address, DbNumber, BitOffset, NodeId,
                    DataType, TextLength, Scale, Offset, Unit, Writable, ArchiveMode, Deadband, ArchivePeriodSec)
                    VALUES (1, 1, 10, 0, '旧测点', '旧包测点', 3, 1, 1, 0, '', 5, 0, 1.0, 0.0, '℃', 0, 1, 0.5, 600);
                INSERT INTO "AlarmRule" (Id, Key, TagId, Type, Threshold, Level, DelaySec, RecoverDeadband, Enabled, Message, Revision)
                    VALUES (1, 'legacy-high', 1, 0, 50.0, 2, 0, 1.0, 1, '旧包报警', 1);
                """;
            await cmd.ExecuteNonQueryAsync();
        }
        SqliteConnection.ClearAllPools();

        var packageDir = Path.Combine(rig.Root, "legacy-package");
        Directory.CreateDirectory(packageDir);
        var packagedConfig = Path.Combine(packageDir, "config.db");
        File.Copy(oldConfig, packagedConfig, true);
        var hash = Hash(packagedConfig);
        var manifest = new BackupManifest(
            DateTimeOffset.UtcNow, "1.0.0", "config.db", 1, 1, 1, 0,
            [new BackupFile("config.db", new FileInfo(packagedConfig).Length, hash)]);
        await File.WriteAllTextAsync(Path.Combine(packageDir, "manifest.json"), JsonSerializer.Serialize(manifest, Json));
        Directory.CreateDirectory(rig.Backups.Root);
        var legacyName = "full_legacy_forward.zip";
        ZipFile.CreateFromDirectory(packageDir, Path.Combine(rig.Backups.Root, legacyName));

        var verification = await rig.Backups.VerifyAsync(legacyName, default);
        Assert.True(verification.Valid, string.Join("；", verification.Problems));
        Assert.Equal(BackupCompatibilityPolicy.MigrateForward, verification.Compatibility!.Status);
        Assert.True(verification.Compatibility.RequiresMigration);

        var target = Path.Combine(rig.Root, "legacy-restored");
        var report = await rig.Backups.RestoreAsync(legacyName, target, default);
        Assert.True(report.Ok);
        Assert.True(report.ConfigMigrationsApplied >= 1);
        Assert.Equal(BackupCompatibilityPolicy.MigrateForward, report.Compatibility!.Status);
        Assert.True(report.Health!.Ok, string.Join("；", report.Health.Errors));

        await using var restored = OpenConfig(Path.Combine(target, "scada.db"));
        Assert.Empty(await restored.Database.GetPendingMigrationsAsync());
        Assert.Equal("旧设备", (await restored.Devices.SingleAsync()).Name);
        Assert.Equal("旧包报警", (await restored.AlarmRules.SingleAsync()).Message);
    }

    [Fact]
    public async Task FailureAfterSwitchRollsBackCurrentEnvironmentAndWritesFailureReport()
    {
        using var rig = new Rig();
        await rig.PrepareAsync(rich: true);
        var backup = await rig.Backups.CreateAsync(default);
        var target = Path.Combine(rig.Root, "existing-environment");
        var rollbackRoot = Path.Combine(rig.Root, "rollback-points");
        Directory.CreateDirectory(target);
        await File.WriteAllTextAsync(Path.Combine(target, "original.txt"), "现场原数据");

        var progress = new CallbackProgress(p =>
        {
            if (p.Order == 11 && p.Status == "running")
                throw new InvalidOperationException("测试注入健康检查失败");
        });
        var report = await rig.Backups.RestoreWithRecoveryAsync(
            backup.FileName, target,
            new RestoreExecutionOptions { RollbackRoot = rollbackRoot },
            progress, default);

        Assert.False(report.Ok);
        Assert.Equal(BackupRestoreStatuses.Failed, report.Status);
        Assert.Contains("测试注入健康检查失败", report.Error, StringComparison.Ordinal);
        Assert.True(report.RolledBack);
        Assert.NotNull(report.RollbackBackupPath);
        Assert.True(File.Exists(report.RollbackBackupPath));
        Assert.True(File.Exists(report.LogPath));
        Assert.True(File.Exists(Path.Combine(target, "original.txt")));
        Assert.False(File.Exists(Path.Combine(target, "scada.db")));
        Assert.Equal("failed", report.Steps!.Single(x => x.Order == 11).Status);
        using var rollback = ZipFile.OpenRead(report.RollbackBackupPath!);
        Assert.NotNull(rollback.GetEntry("original.txt"));
    }

    [Fact]
    public async Task RecoveryOnExistingEnvironmentKeepsRollbackPointAndRunsHealthAndStartHook()
    {
        using var rig = new Rig();
        await rig.PrepareAsync(rich: true);
        var backup = await rig.Backups.CreateAsync(default);
        var target = Path.Combine(rig.Root, "existing-environment");
        var rollbackRoot = Path.Combine(rig.Root, "rollback-points");
        Directory.CreateDirectory(target);
        await File.WriteAllTextAsync(Path.Combine(target, "old-config.txt"), "旧环境");
        var started = false;
        var progressEvents = new List<RestoreProgress>();
        var report = await rig.Backups.RestoreWithRecoveryAsync(
            backup.FileName, target,
            new RestoreExecutionOptions
            {
                RollbackRoot = rollbackRoot,
                StartServices = _ => { started = true; return Task.CompletedTask; }
            },
            new CallbackProgress(progressEvents.Add), default);

        Assert.True(report.Ok, report.Error);
        Assert.True(started);
        Assert.True(report.Health!.Ok, string.Join("；", report.Health.Errors));
        Assert.NotNull(report.RollbackBackupPath);
        Assert.True(File.Exists(report.RollbackBackupPath));
        Assert.True(File.Exists(Path.Combine(target, "scada.db")));
        Assert.False(File.Exists(Path.Combine(target, "old-config.txt")));
        Assert.Equal("succeeded", report.Steps!.Single(x => x.Key == "start-services").Status);
        Assert.Equal(12, report.Steps!.Select(x => x.Order).Distinct().Count());
        Assert.Contains(progressEvents, x => x.Key == "health-check" && x.Status == "succeeded");
        using var rollback = ZipFile.OpenRead(report.RollbackBackupPath!);
        Assert.NotNull(rollback.GetEntry("old-config.txt"));
    }

    private static ConfigDbContext OpenConfig(string path) =>
        new(new DbContextOptionsBuilder<ConfigDbContext>().UseSqlite($"Data Source={path};Pooling=False").Options);

    private static string Hash(string path) =>
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private sealed class CallbackProgress(Action<RestoreProgress> callback) : IProgress<RestoreProgress>
    {
        public void Report(RestoreProgress value) => callback(value);
    }

    private sealed class Rig : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "scada-p116-" + Guid.NewGuid().ToString("N"));
        public ScadaSettings Settings { get; private set; } = null!;
        public BackupService Backups { get; private set; } = null!;
        private string ConfigPath => Path.Combine(Root, "config", "scada.db");

        public Rig() => Directory.CreateDirectory(Root);

        public async Task PrepareAsync(bool rich)
        {
            var configDir = Path.GetDirectoryName(ConfigPath)!;
            Directory.CreateDirectory(configDir);
            Directory.CreateDirectory(Path.Combine(Root, "history"));
            Directory.CreateDirectory(Path.Combine(Root, "reports"));
            Directory.CreateDirectory(Path.Combine(Root, "opc-pki"));
            Directory.CreateDirectory(Path.Combine(configDir, "keys"));
            await File.WriteAllTextAsync(Path.Combine(configDir, "keys", "key-1.xml"), "<key />");
            await File.WriteAllTextAsync(Path.Combine(Root, "opc-pki", "issuer.der"), "dummy-cert");

            await using (var db = OpenConfig(ConfigPath))
            {
                await db.Database.MigrateAsync();
                if (rich) await SeedAsync(db);
            }
            var runtimePath = Path.Combine(configDir, "runtime.db");
            await using (var runtime = new RuntimeDbContext(new DbContextOptionsBuilder<RuntimeDbContext>()
                             .UseSqlite($"Data Source={runtimePath};Pooling=False").Options))
                await runtime.Database.EnsureCreatedAsync();

            Settings = new ScadaSettings
            {
                ConfigDbPath = ConfigPath,
                RuntimeDbPath = runtimePath,
                HistoryRoot = Path.Combine(Root, "history"),
                BackupRoot = Path.Combine(Root, "backups"),
                ReportsRoot = Path.Combine(Root, "reports"),
                OpcPkiRoot = Path.Combine(Root, "opc-pki")
            };
            var factory = new HistoryDbFactory(Options.Create(Settings));
            await using (var history = await factory.CreateRawAsync(2026, 12))
            {
                history.HistoryValues.Add(new DbHistoryValue
                {
                    TagId = 1, Ts = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds(),
                    Value = 42.5, Quality = (int)TagQuality.Good
                });
                await history.SaveChangesAsync();
            }
            var spool = new HistorySpool(Settings.HistoryRoot);
            await spool.AppendAsync(
                [new CoreHistoryValue(1, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), 1, TagQuality.Good)], default);
            Backups = new BackupService(Options.Create(Settings), NullLogger<BackupService>.Instance, spool);
        }

        private static async Task SeedAsync(ConfigDbContext db)
        {
            var area = new Area { Name = "一区", Description = "测试区域" };
            db.Areas.Add(area);
            await db.SaveChangesAsync();
            var device = new Device { Name = "1号线 PLC", AreaId = area.Id, Protocol = ProtocolType.ModbusTcp };
            db.Devices.Add(device);
            await db.SaveChangesAsync();
            var tag = new Tag { DeviceId = device.Id, Name = "温度" };
            db.Tags.Add(tag);
            await db.SaveChangesAsync();
            db.AlarmRules.Add(new AlarmRule { TagId = tag.Id, Type = AlarmRuleType.High, Threshold = 80, Level = AlarmLevel.Warning, Message = "高温" });
            db.ProcessScreens.Add(new ProcessScreen
            {
                Name = "主画面", AreaId = area.Id, PublishedName = "主画面",
                PublishedJson = "{\"v\":1}", PublishedRevision = 1, DraftJson = "{\"v\":1}"
            });
            db.HmiLibrary.Add(new HmiLibraryItem { Key = "sym-1", Name = "主图库", Kind = "symbol", Svg = "<svg />" });
            db.HmiLayouts.Add(new HmiLayout
            {
                Name = "默认布局", PublishedName = "默认布局", PublishedJson = "{\"v\":1}", PublishedRevision = 1
            });
            var template = new RecipeTemplate { Name = "配方模板", AreaId = area.Id, ParametersJson = "[]" };
            db.RecipeTemplates.Add(template);
            await db.SaveChangesAsync();
            var recipe = new Recipe { TemplateId = template.Id, Name = "配方一", CurrentVersion = 1, PublishedVersion = 1 };
            db.Recipes.Add(recipe);
            await db.SaveChangesAsync();
            db.RecipeVersions.Add(new RecipeVersion
            {
                RecipeId = recipe.Id, Version = 1, ValuesJson = "[]", ParametersJson = "[]",
                Status = RecipeVersionStatus.Published, PublishedTs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            });
            db.ScriptLibraries.Add(new ScriptLibrary { Name = "公共脚本库", Source = "double f(double x) => x;", PublishedSource = "double f(double x) => x;" });
            db.CalcJobs.Add(new CalcJob { Name = "计算脚本", Kind = CalcJobKind.Script, AreaId = area.Id, Script = "return 1;", PublishedScript = "return 1;" });
            db.ObjectTemplates.Add(new DeviceObjectTemplate { Name = "设备对象模板", DraftJson = "{}" });
            var user = new User { UserName = "admin", PasswordHash = "hash", DisplayName = "管理员", Role = UserRole.Admin };
            var role = new AccessRole { Name = "管理员角色", Permissions = Permission.All };
            db.Users.Add(user);
            db.AccessRoles.Add(role);
            await db.SaveChangesAsync();
            db.UserRoleAssignments.Add(new UserRoleAssignment { UserId = user.Id, RoleId = role.Id, AreaId = area.Id });
            await db.SaveChangesAsync();
        }

        public void Dispose()
        {
            BackupService.ClearStagingPools(Root);
            try { Directory.Delete(Root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
