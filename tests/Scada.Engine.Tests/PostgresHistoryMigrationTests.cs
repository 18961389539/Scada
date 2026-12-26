using Microsoft.Extensions.Options;
using Npgsql;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data.Infrastructure;
using Scada.Engine.History;
using HistoryValue = Scada.Core.Models.HistoryValue;

namespace Scada.Engine.Tests;

/// <summary>仅在 CI 的 PostgreSQL 服务容器（SCADA_TEST_POSTGRES）中执行。</summary>
[Collection("postgres-shared")]
public sealed class PostgresHistoryMigrationTests
{
    [Fact]
    public async Task PreviewMigrateVerifyAndRollbackPrototypeAgainstPostgres()
    {
        var connection = Environment.GetEnvironmentVariable("SCADA_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) return;
        using var dir = new TempDir();
        var settings = Options.Create(new ScadaSettings { HistoryRoot = dir.Path, ShiftTimeZone = "UTC" });
        var sqlite = new HistoryStore(new HistoryDbFactory(settings), settings);
        var ts = new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        await sqlite.WriteRawAsync([
            new HistoryValue(1, ts, 10.5, TagQuality.Good),
            new HistoryValue(1, ts + 300_000, 11.5, TagQuality.Good),
            new HistoryValue(2, ts, 0, TagQuality.Good, "LOT-X")
        ], default);
        await sqlite.WriteAggregate5MinAsync([new AggregateValue(1, ts, 10.5, 10.5, 10.5, 1, 0, 0)], default);
        await sqlite.WriteAggregateHourAsync([new AggregateValue(1, ts, 10.5, 10.5, 10.5, 1, 0, 0)], default);

        await using (var db = new NpgsqlConnection(connection))
        {
            await db.OpenAsync();
            await using var reset = new NpgsqlCommand("""
                DROP TABLE IF EXISTS "HistoryMigrationRun", "HistoryMigrationProgress";
                DROP TABLE IF EXISTS "HistoryValue", "Agg5Min", "AggHour", "HistoryAppliedBatch", "PendingAggregation", "AggregateState";
                """, db);
            await reset.ExecuteNonQueryAsync();
        }

        var migration = new HistoryMigrationService(dir.Path, connection, settings);
        var preflight = await migration.PreflightAsync();
        Assert.True(preflight.CanStart, string.Join("；", preflight.Checks.Where(c => c.Status == "fail").Select(c => $"{c.Code}: {c.Detail}")));
        Assert.True(preflight.TargetServerMajor >= 14);
        Assert.True(preflight.TargetEmpty);
        Assert.Contains(preflight.Checks, c => c.Code == "source-readable" && c.Status == "pass");
        Assert.Contains(preflight.Checks, c => c.Code == "target-server-version" && c.Status is "pass" or "warn");
        Assert.Contains(preflight.Checks, c => c.Code == "target-privileges" && c.Status == "pass");
        Assert.Contains(preflight.Checks, c => c.Code == "target-empty" && c.Status == "pass");
        Assert.True(preflight.EstimatedTargetBytes > 0);
        var preview = await migration.PreviewAsync();
        Assert.True(preview.CanStart, preview.EmptyReason);
        Assert.Equal(3, preview.RawRows);
        Assert.Equal(1, preview.Agg5MinRows);
        Assert.Equal(1, preview.AggHourRows);
        Assert.Equal(1, preview.RawShards);

        var runId = "ci-" + Guid.NewGuid().ToString("N")[..8];
        var report = await migration.MigrateAsync(runId);
        Assert.True(report.Status == "Completed", report.Error);
        Assert.True(report.Verified);
        Assert.NotNull(report.ServerVersion);
        Assert.Equal(preflight.TargetServerMajor, report.ServerMajor);
        Assert.Equal(preview.Fingerprint, report.Fingerprint);
        Assert.Equal(report.SourceRows, report.TargetRows);
        var evidence = migration.CreateEvidence(report);
        Assert.True(evidence.Ok, string.Join("；", evidence.Problems ?? []));
        Assert.Equal(PostgresProductionReadiness.GateMigration, evidence.Gate);
        Assert.Equal(report.SourceRows ?? 0, (long)evidence.Metrics["sourceRows"]);
        Assert.Equal(0, evidence.Metrics["mismatchCount"]);
        Assert.Equal("Completed", evidence.Facts["status"]);
        Assert.Equal("true", evidence.Facts["verified"]);
        Assert.True(evidence.Metrics["durationSeconds"] > 0);

        var verify = await migration.VerifyAsync(runId);
        Assert.True(verify.Verified, verify.Error);
        var verifyEvidence = migration.CreateEvidence(verify);
        Assert.True(verifyEvidence.Ok, string.Join("；", verifyEvidence.Problems ?? []));
        Assert.Equal("Completed", verifyEvidence.Facts["status"]);

        // 目标库已有数据后预检必须给出阻断项（与 MigrateAsync 拒绝覆盖一致）。
        var preflightAfter = await migration.PreflightAsync();
        Assert.False(preflightAfter.CanStart);
        Assert.Contains(preflightAfter.Checks, c => c.Code == "target-empty" && c.Status == "fail");

        // 目标库已有数据时普通新运行必须拒绝，避免覆盖现场历史。
        await Assert.ThrowsAsync<InvalidOperationException>(() => migration.MigrateAsync(runId + "b"));

        // 断点恢复：模拟首行已写入目标、进度停在第一条后中断；--resume 必须从游标继续并最终通过校验。
        await using (var db = new NpgsqlConnection(connection))
        {
            await db.OpenAsync();
            await using var seedPartial = new NpgsqlCommand("""
                TRUNCATE TABLE "HistoryValue", "Agg5Min", "AggHour", "PendingAggregation", "AggregateState", "HistoryAppliedBatch";
                INSERT INTO "HistoryMigrationRun" ("RunId","SourceRoot","Fingerprint","Status","StartedAt","FinishedAt","Error")
                VALUES ('resume-test', @src, @fp, 'Running', 0, NULL, 'simulated interruption');
                INSERT INTO "HistoryMigrationProgress" ("RunId","Shard","TableName","LastTagId","LastTs","Completed","UpdatedAt")
                VALUES ('resume-test', 'raw_202603.db', 'HistoryValue', 1, @ts, false, 0);
                """, db);
            seedPartial.Parameters.AddWithValue("ts", ts);
            seedPartial.Parameters.AddWithValue("src", dir.Path);
            seedPartial.Parameters.AddWithValue("fp", preview.Fingerprint);
            await seedPartial.ExecuteNonQueryAsync();
        }
        // 月分区表按写入时间自动建分区：用后端写入首行（2026-03），保证分区存在后再做断点续传校验。
        await new PostgresHistoryBackend(connection, settings).WriteRawAsync([new HistoryValue(1, ts, 10.5, TagQuality.Good)], default);
        var resumed = await migration.MigrateAsync("resume-test", resume: true);
        Assert.True(resumed.Status == "Completed" && resumed.Verified, resumed.Error);
        Assert.True((await migration.VerifyAsync("resume-test")).Verified);

        // 未完成运行可以回滚清理目标；已完成运行不得被工具自动清除。
        await using (var db = new NpgsqlConnection(connection))
        {
            await db.OpenAsync();
            await using var rollbackRun = new NpgsqlCommand("""
                INSERT INTO "HistoryMigrationRun" ("RunId","SourceRoot","Fingerprint","Status","StartedAt","FinishedAt","Error")
                VALUES ('rollback-test', @src, @fp, 'Failed', 0, NULL, 'simulated') ON CONFLICT ("RunId") DO NOTHING
                """, db);
            rollbackRun.Parameters.AddWithValue("src", dir.Path);
            rollbackRun.Parameters.AddWithValue("fp", preview.Fingerprint);
            await rollbackRun.ExecuteNonQueryAsync();
        }
        await migration.RollbackAsync("rollback-test");
        await using (var db = new NpgsqlConnection(connection))
        {
            await db.OpenAsync();
            await using var count = new NpgsqlCommand("""SELECT count(*) FROM "HistoryValue" """, db);
            Assert.Equal(0L, Convert.ToInt64(await count.ExecuteScalarAsync()));
        }
        await Assert.ThrowsAsync<InvalidOperationException>(() => migration.RollbackAsync(runId));
    }
}
