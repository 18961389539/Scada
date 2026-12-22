using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Options;
using Scada.Data;
using Scada.Engine.History;
using Scada.Server.Ha;

namespace Scada.Server.Tests;

// 评审项 15：接管后完整性核对。覆盖 7 个模块的基线采集、自动核对、差异报告、可能丢失窗口、人工核实与持久化，
// 并确认核对过程绝不改动结果未知的控制命令（不自动续跑/不重发）。
public sealed class TakeoverIntegrityTests : IAsyncLifetime
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "scada-integrity-" + Guid.NewGuid().ToString("N"));
    private string _configPath = "", _runtimePath = "", _historyRoot = "", _stateDir = "";
    private FileFactory<ConfigDbContext> _config = null!;
    private FileFactory<RuntimeDbContext> _runtime = null!;

    private sealed class FileFactory<T>(string path) : IDbContextFactory<T> where T : DbContext
    {
        private readonly DbContextOptions<T> _options = new DbContextOptionsBuilder<T>().UseSqlite($"Data Source={path};Pooling=False").Options;
        public T CreateDbContext() => (T)Activator.CreateInstance(typeof(T), _options)!;
        public Task<T> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
    }

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_root);
        _configPath = Path.Combine(_root, "config.db");
        _runtimePath = Path.Combine(_root, "runtime.db");
        _historyRoot = Path.Combine(_root, "history");
        _stateDir = Path.Combine(_root, "ha");
        Directory.CreateDirectory(_historyRoot);
        Directory.CreateDirectory(_stateDir);
        _config = new FileFactory<ConfigDbContext>(_configPath);
        _runtime = new FileFactory<RuntimeDbContext>(_runtimePath);
        await using (var config = _config.CreateDbContext()) await config.Database.MigrateAsync();
        await using (var runtime = _runtime.CreateDbContext()) await runtime.Database.MigrateAsync();
    }

    public Task DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_root, true); } catch { }
        return Task.CompletedTask;
    }

    private sealed record Seeded(HaTakeoverRecord Takeover, Guid UnknownCommand, Guid UnfinishedCommand, int AlarmId, int BatchId, int RecipeDownloadId);

    private async Task<Seeded> SeedAsync()
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var streamId = Guid.NewGuid();
        var unknownId = Guid.NewGuid();
        var unfinishedId = Guid.NewGuid();
        await using (var config = _config.CreateDbContext())
        {
            var unit = new ProcessUnit { AreaId = Area.DefaultId, Name = "单元A", UpdatedBy = "admin", UpdatedTs = now - 30_000 };
            config.ProcessUnits.Add(unit);
            await config.SaveChangesAsync();
            var template = new RecipeTemplate { Name = "模板A", AreaId = Area.DefaultId, UnitId = unit.Id, UpdatedTs = now - 30_000, UpdatedBy = "admin" };
            config.RecipeTemplates.Add(template);
            await config.SaveChangesAsync();
            config.ConfigVersions.Add(new ConfigVersion { Kind = "manual", ContentSha256 = new string('a', 64), CreatedTs = now - 10_000, CreatedBy = "admin" });
            config.Recipes.Add(new Recipe { TemplateId = template.Id, Name = "配方A", CurrentVersion = 2, PublishedVersion = 2, UpdatedTs = now - 20_000 });
            config.Gateways.Add(new AcquisitionGateway { Name = "GW1", Enabled = true });
            await config.SaveChangesAsync();
        }
        int alarmId, batchId, downloadId;
        await using (var runtime = _runtime.CreateDbContext())
        {
            var alarm = new AlarmEvent { TagId = 10, StartTs = now - 1000, Message = "高温", Level = Scada.Core.Enums.AlarmLevel.Critical };
            runtime.AlarmEvents.Add(alarm);
            runtime.AlarmEvents.Add(new AlarmEvent { TagId = 11, StartTs = now - 2000, AckTs = now - 500, AckUser = "admin", Message = "已确认报警" });
            runtime.LocalControlCommands.Add(new LocalControlCommand { Id = unknownId, DeviceId = 1, TagId = 101, State = "Unknown", UserName = "admin", CreatedTs = now - 3000 });
            runtime.LocalControlCommands.Add(new LocalControlCommand { Id = unfinishedId, DeviceId = 1, TagId = 102, State = "Running", UserName = "admin", CreatedTs = now - 2000 });
            runtime.ControlSequenceRuns.Add(new ControlSequenceRun
            {
                SequenceId = 1, SequenceName = "顺控A", Status = ControlRunStatus.Failed, StartedTs = now - 5000, EndedTs = now - 4000,
                Message = "主备切换：顺控中断（结果未知）", StepsJson = "[]"
            });
            var download = new RecipeDownload { RecipeId = 1, RecipeName = "配方A", Version = 2, Status = RecipeDownloadStatus.Running, CreatedTs = now - 2000 };
            runtime.RecipeDownloads.Add(download);
            var batch = new ProductionBatch { BatchNumber = "B001", Status = ProductionBatchStatus.Running, GoodCount = 10, ScrapCount = 1, ReworkCount = 0, PendingInspectionCount = 2, StartedTs = now - 5000 };
            runtime.ProductionBatches.Add(batch);
            runtime.GatewayStreams.Add(new GatewayDataStream { GatewayId = 1, StreamId = streamId, ReceivedThrough = 100, ProcessedThrough = 100 });
            await runtime.SaveChangesAsync();
            alarmId = alarm.Id; batchId = batch.Id; downloadId = download.Id;
        }
        // 历史分片：raw_202612.db / HistoryValue 三行（rowid 1..3）
        Directory.CreateDirectory(_historyRoot);
        using (var c = new SqliteConnection($"Data Source={Path.Combine(_historyRoot, "raw_202612.db")};Pooling=False"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "CREATE TABLE HistoryValue (TagId INTEGER NOT NULL, Ts INTEGER NOT NULL, Value REAL NOT NULL, Quality INTEGER NOT NULL, Text TEXT NULL, Simulated INTEGER NOT NULL DEFAULT 0);"
                + "CREATE TABLE HistoryValueRewrite (Id INTEGER PRIMARY KEY AUTOINCREMENT, TagId INTEGER NOT NULL, Ts INTEGER NOT NULL);"
                + "INSERT INTO HistoryValue (TagId, Ts, Value, Quality) VALUES (1, 1000, 1.5, 0), (1, 2000, 2.5, 0), (1, 3000, 3.5, 0);";
            cmd.ExecuteNonQuery();
        }
        var configSha = BackupAndHash(_configPath, Path.Combine(_root, "baseline-config-snapshot.db"));
        var record = new HaTakeoverRecord
        {
            Ts = now, NodeId = "node-b", Term = 2, ReasonKind = "lease_expired", Reason = "租约过期自动接管",
            LastConfigSyncTs = now - 1000, LastHistorySyncTs = now - 1500, LastRuntimeSyncTs = now - 800,
            HistoryRowsBehind = 0, ConfigSha = configSha,
            SyncCursors = new Dictionary<string, long>(StringComparer.Ordinal)
            {
                ["raw_202612.db|HistoryValue"] = 3,
                ["agg_2026.db|HistoryValue"] = 5,
                ["runtime"] = 42
            },
            RuntimeWatermarkAtTakeover = 42,
            GapFromTs = now - 1500
        };
        var stored = new HaTakeoverJournal(_stateDir).Record(record);
        return new Seeded(stored, unknownId, unfinishedId, alarmId, batchId, downloadId);
    }

    private TakeoverIntegrityService CreateService(TakeoverIntegrityJournal journal, HaTakeoverJournal takeovers) =>
        new(_config, _runtime, journal, Options.Create(new HaOptions { StateDir = _stateDir, NodeId = "node-b" }),
            Options.Create(new ScadaSettings { ConfigDbPath = _configPath, RuntimeDbPath = _runtimePath, HistoryRoot = _historyRoot }),
            replication: null, takeovers: takeovers, historyLoss: null, spool: null);

    private static TakeoverIntegrityModule Module(TakeoverIntegrityReport report, string module) =>
        report.Modules.Single(m => m.Module == module);

    private static string BackupAndHash(string sourcePath, string targetPath)
    {
        using (var from = new SqliteConnection($"Data Source={sourcePath};Pooling=False"))
        using (var to = new SqliteConnection($"Data Source={targetPath};Pooling=False"))
        {
            from.Open();
            to.Open();
            from.BackupDatabase(to);
            using var cmd = to.CreateCommand();
            cmd.CommandText = "PRAGMA journal_mode=DELETE";
            cmd.ExecuteNonQuery();
        }
        return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(targetPath))).ToLowerInvariant();
    }

    [Fact]
    public async Task TakeoverCheck_CoversAllModules_ReportsGap_AndRecordsManualReview()
    {
        var seeded = await SeedAsync();
        var journal = new TakeoverIntegrityJournal(_stateDir).Load();
        var service = CreateService(journal, new HaTakeoverJournal(_stateDir).Load());

        var task = await service.CreateTaskAsync(seeded.Takeover);
        Assert.Equal(TakeoverIntegrityKinds.Pending, task.Status);
        Assert.NotNull(task.Baseline);
        Assert.Single(service.PendingReports);
        Assert.NotNull(task.Gap);
        Assert.Equal(seeded.Takeover.GapFromTs, task.Gap!.From);
        Assert.True(task.Gap.Open);

        var completed = await service.RunPendingAsync();
        Assert.Equal(1, completed);
        var report = service.GetReport(seeded.Takeover.Id)!;
        Assert.Equal(TakeoverIntegrityKinds.Completed, report.Status);
        Assert.Equal(TakeoverIntegrityKinds.Modules.OrderBy(x => x, StringComparer.Ordinal), report.Modules.Select(m => m.Module).OrderBy(x => x, StringComparer.Ordinal));
        Assert.DoesNotContain(report.Modules, m => m.Status == TakeoverIntegrityKinds.Error);
        Assert.Equal(TakeoverIntegrityKinds.Match, Module(report, TakeoverIntegrityKinds.ModuleConfig).Status);
        Assert.Equal(TakeoverIntegrityKinds.Match, Module(report, TakeoverIntegrityKinds.ModuleAlarms).Status);
        Assert.Equal(TakeoverIntegrityKinds.Match, Module(report, TakeoverIntegrityKinds.ModuleGateways).Status);
        Assert.Equal(TakeoverIntegrityKinds.Review, Module(report, TakeoverIntegrityKinds.ModuleHistory).Status);
        Assert.Equal(TakeoverIntegrityKinds.Review, Module(report, TakeoverIntegrityKinds.ModuleControl).Status);
        Assert.Equal(TakeoverIntegrityKinds.Review, Module(report, TakeoverIntegrityKinds.ModuleRecipes).Status);
        Assert.Equal(TakeoverIntegrityKinds.Review, Module(report, TakeoverIntegrityKinds.ModuleBatches).Status);

        // 可能丢失窗口 + 7 个模块的关键待核实项
        Assert.Contains(report.Diffs, d => d.Key == "history:gap" && d.Severity == TakeoverIntegrityKinds.SeverityReview);
        Assert.Contains(report.Diffs, d => d.Key == "history:cursor:agg_2026.db|HistoryValue" && d.Severity == TakeoverIntegrityKinds.SeverityReview);
        Assert.Contains(report.Diffs, d => d.Key == $"control:unknown:{seeded.UnknownCommand}");
        Assert.Contains(report.Diffs, d => d.Key == $"recipes:download:{seeded.RecipeDownloadId}");
        Assert.Contains(report.Diffs, d => d.Key == $"batches:status:{seeded.BatchId}");
        Assert.Contains(report.Diffs, d => d.Key == "control:sequence:1");
        Assert.NotNull(report.Gap);
        Assert.Equal(seeded.Takeover.GapFromTs, report.Gap!.From);
        Assert.True(report.Gap.Open);
        Assert.Contains("takeover-window", report.Gap.Sources);

        // 未知控制命令保持 Unknown：核对过程不得自动续跑或重发
        await using (var db = _runtime.CreateDbContext())
        {
            Assert.Equal("Unknown", (await db.LocalControlCommands.AsNoTracking().SingleAsync(x => x.Id == seeded.UnknownCommand)).State);
            Assert.Equal("Running", (await db.LocalControlCommands.AsNoTracking().SingleAsync(x => x.Id == seeded.UnfinishedCommand)).State);
        }

        // 人工核实：记录结果与说明，并写运行库审计日志
        var key = $"control:unknown:{seeded.UnknownCommand}";
        var (outcome, updated, _) = await service.ReviewAsync(seeded.Takeover.Id, key, "confirmed", "现场已确认设备未动作", 7, "张工");
        Assert.Equal(TakeoverIntegrityReviewOutcome.Recorded, outcome);
        Assert.NotNull(updated);
        Assert.Contains(updated!.Reviews, r => r.ItemKey == key && r.Result == "confirmed" && r.Reviewer == "张工");
        Assert.Equal(TakeoverIntegrityReviewOutcome.InvalidRequest, (await service.ReviewAsync(seeded.Takeover.Id, key, "maybe", "x", 7, "张工")).Outcome);
        Assert.Equal(TakeoverIntegrityReviewOutcome.InvalidRequest, (await service.ReviewAsync(seeded.Takeover.Id, key, "confirmed", "   ", 7, "张工")).Outcome);
        Assert.Equal(TakeoverIntegrityReviewOutcome.ItemNotFound, (await service.ReviewAsync(seeded.Takeover.Id, "control:unknown:not-exist", "confirmed", "x", 7, "张工")).Outcome);
        await using (var db = _runtime.CreateDbContext())
        {
            var log = await db.OperationLogs.AsNoTracking().SingleAsync(x => x.Action == TakeoverIntegrityService.ReviewAction);
            Assert.Equal(TakeoverIntegrityService.ReviewTargetType, log.TargetType);
            Assert.Contains(key, log.TargetId);
        }

        // 重载持久化日志后仍可查询完整报告与核实记录
        var reloaded = new TakeoverIntegrityJournal(_stateDir).Load().Find(seeded.Takeover.Id)!;
        Assert.Equal(7, reloaded.Modules.Length);
        Assert.Contains(reloaded.Reviews, r => r.ItemKey == key && r.Result == "confirmed");
        var warnings = service.HealthWarnings().ToArray();
        Assert.Contains(warnings, w => w.Code == "ha_takeover_integrity");
    }

    [Fact]
    public async Task TakeoverCheck_ReportsSevenModuleDiffs_WhenPostTakeoverDataDiverges()
    {
        var seeded = await SeedAsync();
        var service = CreateService(new TakeoverIntegrityJournal(_stateDir).Load(), new HaTakeoverJournal(_stateDir).Load());
        await service.CreateTaskAsync(seeded.Takeover); // 基线已在置主前采集，任务待执行

        // 模拟接管后数据与接管前基线不一致（数据丢失 / 状态回退 / 未知命令被续跑 / 历史被改写 / 配置变更）
        await using (var db = _runtime.CreateDbContext())
        {
            db.AlarmEvents.Remove(await db.AlarmEvents.SingleAsync(x => x.Id == seeded.AlarmId));
            var unknown = await db.LocalControlCommands.SingleAsync(x => x.Id == seeded.UnknownCommand);
            unknown.State = "Running";
            var batch = await db.ProductionBatches.SingleAsync(x => x.Id == seeded.BatchId);
            batch.GoodCount = 4;
            var stream = await db.GatewayStreams.SingleAsync(x => x.GatewayId == 1);
            stream.ProcessedThrough = 90;
            await db.SaveChangesAsync();
        }
        await using (var db = _config.CreateDbContext())
        {
            var recipe = await db.Recipes.SingleAsync();
            recipe.CurrentVersion = 1;
            db.ConfigVersions.Add(new ConfigVersion { Kind = "manual", ContentSha256 = new string('b', 64), CreatedTs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() });
            await db.SaveChangesAsync();
        }
        using (var c = new SqliteConnection($"Data Source={Path.Combine(_historyRoot, "raw_202612.db")};Pooling=False"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "UPDATE HistoryValue SET Value = 9.5 WHERE TagId = 1 AND Ts = 3000";
            cmd.ExecuteNonQuery();
        }

        var report = (await service.RunAsync(seeded.Takeover.Id))!;
        Assert.Equal(TakeoverIntegrityKinds.Completed, report.Status);
        foreach (var module in TakeoverIntegrityKinds.Modules)
            Assert.NotEqual(TakeoverIntegrityKinds.Match, Module(report, module).Status);
        Assert.DoesNotContain(report.Modules, m => m.Status == TakeoverIntegrityKinds.Error);

        Assert.Contains(report.Diffs, d => d.Key == "config:version" && d.Severity == TakeoverIntegrityKinds.SeverityDiff);
        Assert.Contains(report.Diffs, d => d.Key == "config:sha" && d.Severity == TakeoverIntegrityKinds.SeverityDiff);
        Assert.Contains(report.Diffs, d => d.Key == "history:cursor:raw_202612.db|HistoryValue" && d.Severity == TakeoverIntegrityKinds.SeverityDiff);
        Assert.Contains(report.Diffs, d => d.Key == $"alarms:missing:{seeded.AlarmId}" && d.Severity == TakeoverIntegrityKinds.SeverityDiff);
        Assert.Contains(report.Diffs, d => d.Key == $"control:unknown-changed:{seeded.UnknownCommand}" && d.Severity == TakeoverIntegrityKinds.SeverityDiff);
        Assert.Contains(report.Diffs, d => d.Key == "recipes:version:1" && d.Severity == TakeoverIntegrityKinds.SeverityDiff);
        Assert.Contains(report.Diffs, d => d.Key == $"batches:quantity:{seeded.BatchId}" && d.Severity == TakeoverIntegrityKinds.SeverityDiff);
        Assert.Contains(report.Diffs, d => d.Key == "batches:quantity-total" && d.Severity == TakeoverIntegrityKinds.SeverityDiff);
        Assert.Contains(report.Diffs, d => d.Key.StartsWith("gateways:stream:1:", StringComparison.Ordinal) && d.Severity == TakeoverIntegrityKinds.SeverityDiff);
    }

    [Fact]
    public async Task ListReports_IncludesLegacyTakeoverWithoutRecordedCheck()
    {
        var seeded = await SeedAsync(); // 只有接管记录，没有完整性核对报告（功能启用前的历史接管）
        var service = CreateService(new TakeoverIntegrityJournal(_stateDir).Load(), new HaTakeoverJournal(_stateDir).Load());
        var list = service.ListReports();
        var legacy = Assert.Single(list);
        Assert.Equal(seeded.Takeover.Id, legacy.TakeoverId);
        Assert.Equal(TakeoverIntegrityKinds.NotRecorded, legacy.Status);
        Assert.NotNull(legacy.Gap);
        Assert.Equal(seeded.Takeover.GapFromTs, legacy.Gap!.From);
        Assert.Null(await service.RunAsync(seeded.Takeover.Id));
        Assert.Equal(TakeoverIntegrityReviewOutcome.NotFound,
            (await service.ReviewAsync(seeded.Takeover.Id, "history:gap", "confirmed", "x", 1, "admin")).Outcome);
    }

    [Fact]
    public void HistoryReplicaPosition_TracksTailHashCoverageAndRewriteStream()
    {
        using var c = new SqliteConnection("Data Source=:memory:");
        c.Open();
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "CREATE TABLE HistoryValue (TagId INTEGER NOT NULL, Ts INTEGER NOT NULL, Value REAL NOT NULL, Quality INTEGER NOT NULL);"
                + "CREATE TABLE HistoryValueRewrite (Id INTEGER PRIMARY KEY AUTOINCREMENT, TagId INTEGER NOT NULL, Ts INTEGER NOT NULL);"
                + "INSERT INTO HistoryValue (TagId, Ts, Value, Quality) VALUES (1, 10, 1.0, 0), (1, 20, 2.0, 0), (1, 30, 3.0, 0);";
            cmd.ExecuteNonQuery();
        }
        var p1 = SqliteHistoryReplica.Position(c, "raw_202612.db", "HistoryValue", 3);
        Assert.Equal(3, p1.MaxRowId);
        Assert.Equal(3, p1.TailRows);
        Assert.Equal(64, p1.TailHash.Length);
        var p2 = SqliteHistoryReplica.Position(c, "raw_202612.db", "HistoryValue", 2);
        Assert.Equal(3, p2.MaxRowId);
        Assert.Equal(2, p2.TailRows);
        Assert.NotEqual(p1.TailHash, p2.TailHash);

        // 游标之后新增的行不进入游标处摘要，但会推进最大 rowid（覆盖判断）
        Exec(c, "INSERT INTO HistoryValue (TagId, Ts, Value, Quality) VALUES (1, 40, 4.0, 0);");
        var p3 = SqliteHistoryReplica.Position(c, "raw_202612.db", "HistoryValue", 3);
        Assert.Equal(4, p3.MaxRowId);
        Assert.Equal(p1.TailHash, p3.TailHash);

        // 游标前一行被改写 → 摘要变化
        Exec(c, "UPDATE HistoryValue SET Value = 9.0 WHERE TagId = 1 AND Ts = 30;");
        var p4 = SqliteHistoryReplica.Position(c, "raw_202612.db", "HistoryValue", 3);
        Assert.NotEqual(p1.TailHash, p4.TailHash);

        // 改写流：按改写序号游标，JOIN 当前行状态；超过游标的改写不进入摘要
        Exec(c, "INSERT INTO HistoryValueRewrite (TagId, Ts) VALUES (1, 20);");
        var r1 = SqliteHistoryReplica.Position(c, "raw_202612.db", SqliteHistoryReplica.RewriteTable, 1);
        Assert.Equal(1, r1.MaxRowId);
        Assert.Equal(1, r1.TailRows);
        Exec(c, "UPDATE HistoryValue SET Value = 8.0 WHERE TagId = 1 AND Ts = 20;");
        var r2 = SqliteHistoryReplica.Position(c, "raw_202612.db", SqliteHistoryReplica.RewriteTable, 1);
        Assert.NotEqual(r1.TailHash, r2.TailHash);
        Exec(c, "INSERT INTO HistoryValueRewrite (TagId, Ts) VALUES (1, 10);");
        var r3 = SqliteHistoryReplica.Position(c, "raw_202612.db", SqliteHistoryReplica.RewriteTable, 1);
        Assert.Equal(2, r3.MaxRowId);
        Assert.Equal(r2.TailHash, r3.TailHash);
    }

    private static void Exec(SqliteConnection c, string sql)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }
}