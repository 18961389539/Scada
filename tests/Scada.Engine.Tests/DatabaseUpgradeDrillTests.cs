using Microsoft.Data.Sqlite;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Options;
using Scada.Data;
using Scada.Data.Infrastructure;
using Scada.Engine.Maintenance;

namespace Scada.Engine.Tests;

/// <summary>
/// 评审项 41 的升级与恢复演练验收：
/// 取“最早仍受支持版本”（基线迁移）与“上一正式版本”（今天之前的一个迁移检查点）两套脱敏库，
/// 各自升级到当前迁移链，逐一核对设备、测点、用户区域、报警规则、画面版本、未完命令与指定历史片段；
/// 再执行完整备份 → 校验 → 恢复演练 → 还原到空目录，核对同一份清单。
/// </summary>
public sealed class DatabaseUpgradeDrillTests
{
    private const long SegmentStart = 1_792_540_800_000; // 2026-10-20T08:00:00Z 附近的固定历史片段起点

    [Theory]
    [InlineData("earliest")]
    [InlineData("older")]
    [InlineData("previous")]
    public async Task UpgradeAndRestoreDrillPreservesTheAcceptanceChecklist(string checkpoint)
    {
        var root = Path.Combine(Path.GetTempPath(), "scada-upgrade-drill-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var configPath = Path.Combine(root, "scada.db");
            var runtimePath = Path.Combine(root, "runtime.db");
            var historyRoot = Path.Combine(root, "history");
            var backupRoot = Path.Combine(root, "backups");
            var settings = new ScadaSettings
            {
                ConfigDbPath = configPath,
                RuntimeDbPath = runtimePath,
                HistoryRoot = historyRoot,
                BackupRoot = backupRoot,
                SeedDemoData = false,
                RequirePasswordChangeOnFirstLogin = false,
            };

            var (configCheckpoint, configCount) = await PrepareOldConfigAsync(configPath, checkpoint);
            var (runtimeCheckpoint, runtimeCount) = await PrepareOldRuntimeAsync(runtimePath, checkpoint);
            await SeedOldDataAsync(configPath, runtimePath, settings);

            // 1. 按真实启动路径升级：配置库、运行库、历史库都要过迁移，并各自留下迁移前回滚点。
            using (var services = BuildServices(settings))
            {
                await DatabaseInitializer.InitializeAsync(services);
            }

            await using (var config = OpenConfig(configPath))
                Assert.Empty(await config.Database.GetPendingMigrationsAsync());
            await using (var runtime = OpenRuntime(runtimePath))
                Assert.Empty(await runtime.Database.GetPendingMigrationsAsync());
            var journal = JsonSerializer.Deserialize<DatabaseUpgradeJournal>(
                await File.ReadAllTextAsync(Path.Combine(backupRoot, "upgrade-journal.json")),
                new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
            Assert.Equal(UpgradeStatuses.Completed, journal.Status);
            Assert.Equal(DatabaseUpgradeContract.RpoSeconds, journal.RpoSeconds);
            Assert.Equal(DatabaseUpgradeContract.RtoSeconds, journal.RtoSeconds);
            Assert.True(journal.AutoRollbackTargetSeconds <= 300, "自动回滚目标必须 ≤ 5 分钟");
            Assert.Equal(2, journal.Backups.Count(x => x.Database is "runtime" or "config"));
            Assert.All(journal.Backups, x =>
            {
                Assert.True(x.Verified);
                DatabaseInitializer.VerifyBackupFile(x.BackupPath);
            });
            Assert.Contains(journal.Plan, x => x.Database == "config" && x.PendingCount > 0);
            Assert.Contains(journal.Plan, x => x.Database == "runtime" && x.PendingCount > 0);
            Assert.Contains(journal.Events, x => x.Stage == "plan");
            Assert.Contains(journal.Events, x => x.Stage == "backup");
            Assert.Contains(journal.Events, x => x.Stage == "completed");
            await using (var runtime = OpenRuntime(runtimePath))
                Assert.Contains(await runtime.OperationLogs.AsNoTracking().ToListAsync(), x => x.Action == "数据库升级完成");

            await VerifyChecklistAsync(configPath, runtimePath, Path.Combine(historyRoot, "raw_202610.db"));
            await VerifySchemaAndRelationsAsync(configPath, runtimePath, Path.Combine(historyRoot, "raw_202610.db"));

            var configBackups = Directory.GetFiles(backupRoot, "pre-migrate-config-*.db");
            var runtimeBackups = Directory.GetFiles(backupRoot, "pre-migrate-runtime-*.db");
            Assert.Single(configBackups);
            Assert.Single(runtimeBackups);
            // 回滚点必须是“升级前的库”：旧数据在，且迁移记录停在升级前的检查点。
            await AssertRollbackPointAsync(configBackups[0], runtimeBackups[0], configCheckpoint, runtimeCheckpoint, configCount, runtimeCount);

            // 2. 完整备份 → 校验 → 恢复演练 → 还原到空目录 → 核对同一份清单。
            var backups = new BackupService(Options.Create(settings), NullLogger<BackupService>.Instance);
            var created = await backups.CreateAsync(CancellationToken.None);
            var verification = await backups.VerifyAsync(created.FileName, CancellationToken.None);
            Assert.True(verification.Valid, string.Join("；", verification.Problems));
            Assert.Equal(1, verification.Manifest!.Devices);
            Assert.Equal(1, verification.Manifest.Tags);
            Assert.Equal(1, verification.Manifest.AlarmRules);
            Assert.True(verification.Manifest.HistoryFiles >= 1);

            var drill = await backups.DrillAsync(created.FileName, CancellationToken.None);
            Assert.True(drill.Ok, string.Join("；", drill.Problems));
            Assert.Equal(1, drill.Devices);
            Assert.Equal(1, drill.Tags);

            var restoredRoot = Path.Combine(root, "restored");
            var report = await backups.RestoreAsync(created.FileName, restoredRoot, CancellationToken.None);
            Assert.Equal(1, report.Devices);
            Assert.Equal(1, report.Tags);
            Assert.Equal(1, report.AlarmRules);
            var restoredConfig = Path.Combine(restoredRoot, "scada.db");
            var restoredRuntime = Path.Combine(restoredRoot, "runtime.db");
            var restoredHistory = Path.Combine(restoredRoot, "history", "raw_202610.db");
            await VerifyChecklistAsync(restoredConfig, restoredRuntime, restoredHistory);
            await VerifySchemaAndRelationsAsync(restoredConfig, restoredRuntime, restoredHistory);

            // 3. 恢复后再次启动：必须幂等、无待迁移，且清单与 schema 关系仍一致。
            var restartSettings = new ScadaSettings
            {
                ConfigDbPath = restoredConfig,
                RuntimeDbPath = restoredRuntime,
                HistoryRoot = Path.Combine(restoredRoot, "history"),
                BackupRoot = Path.Combine(root, "backups-restarted"),
                SeedDemoData = false,
                RequirePasswordChangeOnFirstLogin = false,
            };
            using (var services = BuildServices(restartSettings))
                await DatabaseInitializer.InitializeAsync(services);
            await using (var config = OpenConfig(restoredConfig))
                Assert.Empty(await config.Database.GetPendingMigrationsAsync());
            await using (var runtime = OpenRuntime(restoredRuntime))
                Assert.Empty(await runtime.Database.GetPendingMigrationsAsync());
            await VerifyChecklistAsync(restoredConfig, restoredRuntime, restoredHistory);
            await VerifySchemaAndRelationsAsync(restoredConfig, restoredRuntime, restoredHistory);
        }
        finally
        {
            BackupService.ClearStagingPools(root);
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    private static async Task<(string Checkpoint, int AppliedCount)> PrepareOldConfigAsync(string path, string checkpoint)
    {
        await using var db = OpenConfig(path);
        var migrations = db.Database.GetMigrations().ToList();
        var target = PickCheckpoint(migrations, checkpoint);
        var index = migrations.IndexOf(target);
        await db.GetService<IMigrator>().MigrateAsync(target);
        var applied = (await db.Database.GetAppliedMigrationsAsync()).ToList();
        Assert.Equal(index + 1, applied.Count);
        Assert.True(index + 1 < migrations.Count, "检查点必须是仍有待升级迁移的旧版本");
        return (target, applied.Count);
    }

    private static async Task<(string Checkpoint, int AppliedCount)> PrepareOldRuntimeAsync(string path, string checkpoint)
    {
        await using var db = OpenRuntime(path);
        var migrations = db.Database.GetMigrations().ToList();
        var target = PickCheckpoint(migrations, checkpoint);
        var index = migrations.IndexOf(target);
        await db.GetService<IMigrator>().MigrateAsync(target);
        var applied = (await db.Database.GetAppliedMigrationsAsync()).ToList();
        Assert.Equal(index + 1, applied.Count);
        Assert.True(index + 1 < migrations.Count, "检查点必须是仍有待升级迁移的旧版本");
        return (target, applied.Count);
    }

    // 上一正式版本按评审当天（2026-12-20）之前最后一个迁移检查点取；基线迁移是最早仍受支持版本。
    private static string PickCheckpoint(List<string> migrations, string checkpoint)
    {
        Assert.True(migrations.Count >= 2, "迁移链至少需要两条才能做升级演练");
        return checkpoint == "earliest"
            ? migrations[0]
            : checkpoint == "older"
                ? migrations[Math.Max(0, migrations.FindLastIndex(x => string.CompareOrdinal(x, "20261220") < 0) - 5)]
                : migrations.Last(x => string.CompareOrdinal(x, "20261220") < 0);
    }

    private static async Task SeedOldDataAsync(string configPath, string runtimePath, ScadaSettings settings)
    {
        // 用显式列名的原始 SQL 写入旧结构：后续迁移新增的列由迁移自己补默认值/空值，不能依赖当前 EF 模型。
        await using (var config = OpenConfig(configPath))
        {
            await ExecuteScriptAsync(config, """
                INSERT INTO "Area" (Id, Name, Description, Revision) VALUES (10, '脱敏一区', '升级演练区域', 3);
                INSERT INTO "AccessRole" (Id, Name, Description, Permissions) VALUES (11, '区域操作员', '只能操作脱敏一区', 7);
                INSERT INTO "User" (Id, UserName, PasswordHash, DisplayName, Role, Enabled, MustChangePassword)
                    VALUES (12, 'drill_op', 'not-a-real-hash', '演练操作员', 0, 1, 0);
                INSERT INTO "UserRoleAssignment" (Id, UserId, RoleId, AreaId) VALUES (13, 12, 11, 10);
                INSERT INTO "Device" (Id, Name, Protocol, Host, Port, StationNumber, ByteOrder, PollIntervalMs, TimeoutMs, Enabled, AreaId)
                    VALUES (20, '脱敏设备 A', 0, '10.0.0.1', 502, 1, 0, 1000, 3000, 1, 10);
                INSERT INTO "Tag" (Id, DeviceId, AreaId, Kind, Name, Description, Area, Address, DbNumber, BitOffset, NodeId,
                    DataType, TextLength, Scale, Offset, Unit, Writable, ArchiveMode, Deadband, ArchivePeriodSec)
                    VALUES (21, 20, 10, 0, '出口温度', '升级演练测点', 3, 100, 1, 0, '', 5, 0, 1.0, 0.0, '℃', 0, 1, 0.5, 600);
                INSERT INTO "AlarmRule" (Id, Key, TagId, Type, Threshold, Level, DelaySec, RecoverDeadband, Enabled, Message, Revision)
                    VALUES (30, 'drill-high', 21, 0, 50.0, 2, 0, 1.0, 1, '出口温度高', 2);
                INSERT INTO "ProcessScreen" (Id, AreaId, FolderId, Name, DraftJson, PublishedName, PublishedJson, Revision, PublishedRevision,
                    DraftDirty, UpdatedTs, UpdatedBy)
                    VALUES (40, 10, NULL, '脱敏画面', '{"v":2,"nodes":[]}', '脱敏画面', '{"v":2,"nodes":[]}', 2, 2, 0, 1000, 'drill_op');
                INSERT INTO "ProcessScreenVersion" (Id, ScreenId, Revision, Name, DocumentJson, PublishedTs, PublishedBy, Note, Kind)
                    VALUES (41, 40, 1, '脱敏画面', '{"v":1}', 900, 'drill_op', '旧版', 'publish');
                INSERT INTO "ProcessScreenVersion" (Id, ScreenId, Revision, Name, DocumentJson, PublishedTs, PublishedBy, Note, Kind)
                    VALUES (42, 40, 2, '脱敏画面', '{"v":2}', 1000, 'drill_op', '当前', 'publish');
                INSERT INTO "HmiLayout" (Id, Name, DocumentJson, Revision, UpdatedTs, UpdatedBy, PublishedName, PublishedJson,
                    PublishedRevision, PublishedTs, PublishedBy)
                    VALUES (50, '脱敏布局', '{"v":2,"screens":[]}', 2, 1000, 'drill_op', '脱敏布局', '{"v":2,"screens":[]}', 2, 1000, 'drill_op');
                INSERT INTO "HmiLayoutVersion" (Id, LayoutId, Revision, Name, DocumentJson, PublishedTs, PublishedBy, Note, Kind)
                    VALUES (51, 50, 1, '脱敏布局', '{"v":1}', 900, 'drill_op', '旧版', 'publish');
                INSERT INTO "HmiLayoutVersion" (Id, LayoutId, Revision, Name, DocumentJson, PublishedTs, PublishedBy, Note, Kind)
                    VALUES (52, 50, 2, '脱敏布局', '{"v":2}', 1000, 'drill_op', '当前', 'publish');
                """);
        }

        await using (var runtime = OpenRuntime(runtimePath))
        {
            await ExecuteScriptAsync(runtime, """
                INSERT INTO "ControlRequests" (Id, Kind, TagId, Value, Source, RequestedByUserId, RequestedBy, RequestedTs, ExpiresTs, Status)
                    VALUES ('11111111-1111-1111-1111-111111111111', 'command', 21, 42.5, 'desktop', 12, 'drill_op', 1000, 2000, 0);
                INSERT INTO "ControlRequests" (Id, Kind, TagId, Value, Source, RequestedByUserId, RequestedBy, RequestedTs, ExpiresTs, Status)
                    VALUES ('22222222-2222-2222-2222-222222222222', 'command', 21, 7.5, 'desktop', 12, 'drill_op', 1001, 2001, 6);
                INSERT INTO "LocalControlCommand" (Id, DeviceId, TagId, Value, UserId, UserName, State, Attempt, CreatedTs)
                    VALUES ('33333333-3333-3333-3333-333333333333', 20, 21, 3.5, 12, 'drill_op', 'Pending', 1, 1000);
                """);
        }

        // 历史库按月分文件：写一段指定时间窗内的原始采样，再放一条窗外样本确认查询边界。
        var historyFactory = new HistoryDbFactory(Options.Create(settings));
        await using (var history = historyFactory.CreateRaw(2026, 10))
        {
            history.HistoryValues.AddRange(
                new HistoryValue { TagId = 21, Ts = SegmentStart - 1000, Value = 9.5, Quality = 0 },
                new HistoryValue { TagId = 21, Ts = SegmentStart, Value = 12.5, Quality = 0 },
                new HistoryValue { TagId = 21, Ts = SegmentStart + 1000, Value = 13.5, Quality = 0 },
                new HistoryValue { TagId = 21, Ts = SegmentStart + 2000, Value = 14.5, Quality = 0 },
                new HistoryValue { TagId = 22, Ts = SegmentStart + 1000, Value = 99.0, Quality = 0 });
            await history.SaveChangesAsync();
        }
    }

    private static async Task VerifyChecklistAsync(string configPath, string runtimePath, string historyPath)
    {
        await using (var config = OpenConfig(configPath))
        {
            // 设备
            var device = await config.Devices.SingleAsync(x => x.Id == 20);
            Assert.Equal("脱敏设备 A", device.Name);
            Assert.Equal("10.0.0.1", device.Host);
            Assert.Equal(502, device.Port);
            Assert.Equal(10, device.AreaId);
            Assert.True(device.Enabled);

            // 测点
            var tag = await config.Tags.SingleAsync(x => x.Id == 21);
            Assert.Equal("出口温度", tag.Name);
            Assert.Equal(20, tag.DeviceId);
            Assert.Equal(10, tag.AreaId);
            Assert.Equal(TagArea.HoldingRegister, tag.Area);
            Assert.Equal(100, tag.Address);
            Assert.Equal(TagDataType.Float, tag.DataType);
            Assert.Equal(1.0, tag.Scale);
            Assert.Equal("℃", tag.Unit);
            Assert.Equal(ArchiveMode.OnChange, tag.ArchiveMode);

            // 用户区域
            var user = await config.Users.SingleAsync(x => x.Id == 12);
            Assert.Equal("drill_op", user.UserName);
            var role = await config.AccessRoles.SingleAsync(x => x.Id == 11);
            Assert.Equal("区域操作员", role.Name);
            var assignment = await config.UserRoleAssignments.SingleAsync(x => x.UserId == 12);
            Assert.Equal(11, assignment.RoleId);
            Assert.Equal(10, assignment.AreaId);

            // 报警规则
            var rule = await config.AlarmRules.SingleAsync(x => x.Id == 30);
            Assert.Equal(21, rule.TagId);
            Assert.Equal(50.0, rule.Threshold);
            Assert.Equal(2, (int)rule.Level);
            Assert.Equal("出口温度高", rule.Message);
            Assert.True(rule.Enabled);

            // 画面版本（流程画面 + 运行布局）
            var screen = await config.ProcessScreens.SingleAsync(x => x.Id == 40);
            Assert.Equal(2, screen.PublishedRevision);
            Assert.Equal("{\"v\":2,\"nodes\":[]}", screen.PublishedJson);
            var screenVersions = await config.ProcessScreenVersions.Where(x => x.ScreenId == 40).OrderBy(x => x.Revision).ToListAsync();
            Assert.Equal([1, 2], screenVersions.Select(x => x.Revision));
            Assert.Equal(["{\"v\":1}", "{\"v\":2}"], screenVersions.Select(x => x.DocumentJson));
            var layout = await config.HmiLayouts.SingleAsync(x => x.Id == 50);
            Assert.Equal(2, layout.PublishedRevision);
            var layoutVersions = await config.HmiLayoutVersions.Where(x => x.LayoutId == 50).OrderBy(x => x.Revision).ToListAsync();
            Assert.Equal([1, 2], layoutVersions.Select(x => x.Revision));
            Assert.Equal(["{\"v\":1}", "{\"v\":2}"], layoutVersions.Select(x => x.DocumentJson));
        }

        await using (var runtime = OpenRuntime(runtimePath))
        {
            // 未完命令：待审批 + 执行中各一条，以及本机命令的 Pending 状态
            var pending = await runtime.ControlRequests.SingleAsync(x => x.Id == Guid.Parse("11111111-1111-1111-1111-111111111111"));
            Assert.Equal(ControlRequestStatus.Pending, pending.Status);
            Assert.Equal(42.5, pending.Value);
            Assert.Equal(12, pending.RequestedByUserId);
            var executing = await runtime.ControlRequests.SingleAsync(x => x.Id == Guid.Parse("22222222-2222-2222-2222-222222222222"));
            Assert.Equal(ControlRequestStatus.Executing, executing.Status);
            Assert.Equal(7.5, executing.Value);
            var local = await runtime.LocalControlCommands.SingleAsync(x => x.Id == Guid.Parse("33333333-3333-3333-3333-333333333333"));
            Assert.Equal("Pending", local.State);
            Assert.Equal(1, local.Attempt);
            Assert.Null(local.CompletedTs);
        }

        // 指定历史片段：只返回该测点、该时间窗内的三条样本，窗外与其它测点不混入。
        await using var historyDb = OpenHistory(historyPath);
        var segment = await historyDb.HistoryValues.AsNoTracking()
            .Where(x => x.TagId == 21 && x.Ts >= SegmentStart && x.Ts <= SegmentStart + 2000)
            .OrderBy(x => x.Ts)
            .Select(x => new { x.Ts, x.Value })
            .ToListAsync();
        Assert.Equal([12.5, 13.5, 14.5], segment.Select(x => x.Value));
        Assert.Equal([SegmentStart, SegmentStart + 1000, SegmentStart + 2000], segment.Select(x => x.Ts));
        Assert.Equal(4, await historyDb.HistoryValues.CountAsync(x => x.TagId == 21));
    }

    /// <summary>
    /// 核对索引、默认值、触发器、记录数量与关键业务关系；供合成检查点与真实版本样本共用。
    /// </summary>
    private static async Task VerifySchemaAndRelationsAsync(string configPath, string runtimePath, string historyPath)
    {
        Assert.Equal("ok", await ScalarAsync(configPath, "PRAGMA integrity_check"));
        Assert.Equal("ok", await ScalarAsync(runtimePath, "PRAGMA integrity_check"));
        Assert.Equal("ok", await ScalarAsync(historyPath, "PRAGMA integrity_check"));

        // 索引与默认值：升级不能丢失关键索引或改写已有列默认值。
        Assert.True(int.Parse((await ScalarAsync(configPath, "SELECT COUNT(*) FROM sqlite_master WHERE type='index'"))!) > 0);
        var deviceDefaults = await ScalarAsync(configPath,
            "SELECT group_concat(dflt_value, '|') FROM pragma_table_info('Device') WHERE dflt_value IS NOT NULL");
        Assert.False(string.IsNullOrEmpty(deviceDefaults), "Device 表默认值定义丢失");
        Assert.True(int.Parse((await ScalarAsync(historyPath, "SELECT COUNT(*) FROM sqlite_master WHERE type='trigger'"))!) >= 2,
            "历史库触发器丢失");

        // 关键业务关系：孤儿数为 0。
        foreach (var (child, column, parent) in new[]
        {
            ("Device", "AreaId", "Area"), ("Tag", "DeviceId", "Device"), ("Tag", "AreaId", "Area"),
            ("AlarmRule", "TagId", "Tag"), ("UserRoleAssignment", "UserId", "User"),
            ("UserRoleAssignment", "RoleId", "AccessRole"), ("UserRoleAssignment", "AreaId", "Area"),
            ("ProcessScreenVersion", "ScreenId", "ProcessScreen"), ("HmiLayoutVersion", "LayoutId", "HmiLayout")
        })
        {
            Assert.Equal("0", await ScalarAsync(configPath,
                $"SELECT COUNT(*) FROM \"{child}\" c LEFT JOIN \"{parent}\" p ON c.\"{column}\" = p.\"Id\" " +
                $"WHERE c.\"{column}\" IS NOT NULL AND p.\"Id\" IS NULL"));
        }
        Assert.Equal("2", await ScalarAsync(runtimePath, "SELECT COUNT(*) FROM \"ControlRequests\""));
        Assert.Equal("1", await ScalarAsync(runtimePath, "SELECT COUNT(*) FROM \"LocalControlCommand\""));
        Assert.Equal("4", await ScalarAsync(historyPath, "SELECT COUNT(*) FROM \"HistoryValue\" WHERE \"TagId\" = 21"));
    }

    /// <summary>
    /// 使用 compatibility.json 中已登记的 N-2 / N-1 真实版本脱敏库执行升级、回滚点、备份恢复与恢复后再次启动。
    /// 样本未归档时明确跳过，绝不以合成检查点替代真实版本验收。
    /// </summary>
    [Fact(Skip = "真实 N-1/N-2 正式版本与脱敏样本尚未归档；就绪后移除 Skip 并执行真实版本验收")]
    public async Task UpgradeFromRegisteredRealVersionFixturesDrill()
    {
        var repoRoot = new DirectoryInfo(AppContext.BaseDirectory);
        while (repoRoot is not null && !Directory.Exists(Path.Combine(repoRoot.FullName, ".git")))
            repoRoot = repoRoot.Parent;
        Assert.NotNull(repoRoot);
        var matrixPath = Path.Combine(repoRoot.FullName, "tools", "migration-baseline", "compatibility.json");
        using var matrix = JsonDocument.Parse(await File.ReadAllTextAsync(matrixPath));
        var releases = matrix.RootElement.GetProperty("formalReleases").EnumerateArray().ToList();
        Assert.True(releases.Count >= 2, "真实 N-1/N-2 正式版本尚未登记（formalReleases < 2），禁止用合成检查点替代真实版本验收");

        var fixtureRoot = Path.Combine(repoRoot.FullName, "docs", "quality", "fixtures");
        foreach (var release in releases.TakeLast(2))
        {
            var version = release.GetProperty("version").GetString()!;
            var expectedSha = release.GetProperty("fixtureSha256").GetString()!;
            var zip = Path.Combine(fixtureRoot, version + "-sanitized.zip");
            Assert.True(File.Exists(zip), $"真实版本 {version} 脱敏样本缺失：{zip}");

            using var sha256 = SHA256.Create();
            await using (var stream = File.OpenRead(zip))
                Assert.Equal(expectedSha, Convert.ToHexString(await sha256.ComputeHashAsync(stream)).ToLowerInvariant());

            var root = Path.Combine(Path.GetTempPath(), "scada-real-fixture-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                ZipFile.ExtractToDirectory(zip, root);
                using var fixtureManifest = JsonDocument.Parse(
                    await File.ReadAllTextAsync(Path.Combine(root, "fixture-manifest.json")));
                Assert.Equal(release.GetProperty("commit").GetString(), fixtureManifest.RootElement.GetProperty("commit").GetString());
                foreach (var context in new[] { "Config", "Runtime", "History" })
                {
                    var expectedMigration = release.GetProperty("migrations").GetProperty(context).GetString();
                    var expectedHash = release.GetProperty("modelHashes").GetProperty(context).GetString();
                    Assert.Equal(expectedHash, fixtureManifest.RootElement.GetProperty("modelHashes").GetProperty(context).GetString());
                    if (context == "History") continue;
                    var dbFile = context == "Config" ? "config/scada.db" : "runtime/runtime.db";
                    Assert.Equal(expectedMigration, fixtureManifest.RootElement.GetProperty("databases")
                        .GetProperty(dbFile).GetProperty("lastMigration").GetString());
                }

                var configPath = Path.Combine(root, "config", "scada.db");
                var runtimePath = Path.Combine(root, "runtime", "runtime.db");
                var historyRoot = Path.Combine(root, "history");
                var backupRoot = Path.Combine(root, "backups");
                var settings = new ScadaSettings
                {
                    ConfigDbPath = configPath,
                    RuntimeDbPath = runtimePath,
                    HistoryRoot = historyRoot,
                    BackupRoot = backupRoot,
                    SeedDemoData = false,
                    RequirePasswordChangeOnFirstLogin = false,
                };
                using (var services = BuildServices(settings))
                    await DatabaseInitializer.InitializeAsync(services);
                await using (var config = OpenConfig(configPath))
                    Assert.Empty(await config.Database.GetPendingMigrationsAsync());
                await using (var runtime = OpenRuntime(runtimePath))
                    Assert.Empty(await runtime.Database.GetPendingMigrationsAsync());
                var journal = JsonSerializer.Deserialize<DatabaseUpgradeJournal>(
                    await File.ReadAllTextAsync(Path.Combine(backupRoot, "upgrade-journal.json")),
                    new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
                Assert.Equal(UpgradeStatuses.Completed, journal.Status);
                Assert.Equal(DatabaseUpgradeContract.RpoSeconds, journal.RpoSeconds);
                Assert.True(journal.AutoRollbackTargetSeconds <= 300);
                Assert.All(journal.Backups, x =>
                {
                    Assert.True(x.Verified);
                    DatabaseInitializer.VerifyBackupFile(x.BackupPath);
                });

                var historyFile = Directory.GetFiles(historyRoot, "raw_*.db").FirstOrDefault()
                    ?? Directory.GetFiles(historyRoot, "*.db").First();
                await VerifyChecklistAsync(configPath, runtimePath, historyFile);
                await VerifySchemaAndRelationsAsync(configPath, runtimePath, historyFile);

                var backups = new BackupService(Options.Create(settings), NullLogger<BackupService>.Instance);
                var created = await backups.CreateAsync(CancellationToken.None);
                Assert.True((await backups.VerifyAsync(created.FileName, CancellationToken.None)).Valid);
                var restoredRoot = Path.Combine(root, "restored");
                await backups.RestoreAsync(created.FileName, restoredRoot, CancellationToken.None);
                var restoredConfig = Path.Combine(restoredRoot, "scada.db");
                var restoredRuntime = Path.Combine(restoredRoot, "runtime.db");
                var restoredHistory = Directory.GetFiles(Path.Combine(restoredRoot, "history"), "*.db").First();
                var restartSettings = new ScadaSettings
                {
                    ConfigDbPath = restoredConfig,
                    RuntimeDbPath = restoredRuntime,
                    HistoryRoot = Path.Combine(restoredRoot, "history"),
                    BackupRoot = Path.Combine(root, "backups-restarted"),
                    SeedDemoData = false,
                    RequirePasswordChangeOnFirstLogin = false,
                };
                using (var services = BuildServices(restartSettings))
                    await DatabaseInitializer.InitializeAsync(services);
                await using (var config = OpenConfig(restoredConfig))
                    Assert.Empty(await config.Database.GetPendingMigrationsAsync());
                await VerifyChecklistAsync(restoredConfig, restoredRuntime, restoredHistory);
                await VerifySchemaAndRelationsAsync(restoredConfig, restoredRuntime, restoredHistory);
            }
            finally
            {
                BackupService.ClearStagingPools(root);
                try { Directory.Delete(root, recursive: true); } catch (IOException) { }
            }
        }
    }

    private static async Task AssertRollbackPointAsync(
        string configBackup, string runtimeBackup, string configCheckpoint, string runtimeCheckpoint, int configCount, int runtimeCount)
    {
        // 回滚点是旧结构库，不能拿当前 EF 模型去查（模型里新增的列还不存在），直接读迁移记录与种子行。
        Assert.Equal(configCount.ToString(), await ScalarAsync(configBackup, "SELECT COUNT(*) FROM __EFMigrationsHistory"));
        Assert.Equal(configCheckpoint, await ScalarAsync(configBackup, "SELECT MigrationId FROM __EFMigrationsHistory ORDER BY MigrationId DESC LIMIT 1"));
        Assert.Equal("脱敏设备 A", await ScalarAsync(configBackup, "SELECT Name FROM \"Device\" WHERE Id = 20"));
        Assert.Equal("2", await ScalarAsync(configBackup, "SELECT COUNT(*) FROM \"ProcessScreenVersion\" WHERE ScreenId = 40"));

        Assert.Equal(runtimeCount.ToString(), await ScalarAsync(runtimeBackup, "SELECT COUNT(*) FROM __EFMigrationsHistory"));
        Assert.Equal(runtimeCheckpoint, await ScalarAsync(runtimeBackup, "SELECT MigrationId FROM __EFMigrationsHistory ORDER BY MigrationId DESC LIMIT 1"));
        Assert.Equal("2", await ScalarAsync(runtimeBackup, "SELECT COUNT(*) FROM \"ControlRequests\""));
        Assert.Equal("1", await ScalarAsync(runtimeBackup, "SELECT COUNT(*) FROM \"LocalControlCommand\""));
    }

    private static async Task<string?> ScalarAsync(string databasePath, string sql)
    {
        await using var connection = new SqliteConnection($"Data Source={databasePath};Mode=ReadOnly;Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToString(await command.ExecuteScalarAsync());
    }

    private static ServiceProvider BuildServices(ScadaSettings settings) =>
        new ServiceCollection()
            .AddSingleton<IDbContextFactory<ConfigDbContext>>(new ConfigFileFactory(settings.ConfigDbPath))
            .AddSingleton<IDbContextFactory<RuntimeDbContext>>(new RuntimeFileFactory(settings.RuntimeDbPath))
            .AddSingleton<IConfigSnapshot, ConfigSnapshot>()
            .AddSingleton<IOptions<ScadaSettings>>(Options.Create(settings))
            .BuildServiceProvider();

    private static async Task ExecuteScriptAsync(DbContext db, string sql)
    {
        // 直接走连接执行：种子 SQL 里的 JSON 文本含花括号，不能被 EF 的字符串格式化当成占位符。
        await db.Database.OpenConnectionAsync();
        try
        {
            await using var command = db.Database.GetDbConnection().CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync();
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    private static ConfigDbContext OpenConfig(string path) =>
        new(new DbContextOptionsBuilder<ConfigDbContext>().UseSqlite($"Data Source={path};Pooling=False").Options);

    private static RuntimeDbContext OpenRuntime(string path) =>
        new(new DbContextOptionsBuilder<RuntimeDbContext>().UseSqlite($"Data Source={path};Pooling=False").Options);

    private static HistoryDbContext OpenHistory(string path) =>
        new(new DbContextOptionsBuilder<HistoryDbContext>().UseSqlite($"Data Source={path};Pooling=False").Options);

    private sealed class ConfigFileFactory(string path) : IDbContextFactory<ConfigDbContext>
    {
        private readonly DbContextOptions<ConfigDbContext> _options =
            new DbContextOptionsBuilder<ConfigDbContext>().UseSqlite($"Data Source={path};Pooling=False").Options;
        public ConfigDbContext CreateDbContext() => new(_options);
    }

    private sealed class RuntimeFileFactory(string path) : IDbContextFactory<RuntimeDbContext>
    {
        private readonly DbContextOptions<RuntimeDbContext> _options =
            new DbContextOptionsBuilder<RuntimeDbContext>().UseSqlite($"Data Source={path};Pooling=False").Options;
        public RuntimeDbContext CreateDbContext() => new(_options);
    }
}
