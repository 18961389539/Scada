using System.IO.Compression;
using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using Npgsql;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Engine.History;
using HistoryValue = Scada.Core.Models.HistoryValue;

namespace Scada.Engine.Tests;

/// <summary>
/// P1-5 PostgreSQL 历史后端生产化实库验证：月分区/索引/旧表升级、压缩归档/校验/恢复/统一查询、
/// 保留门禁（不删未归档数据）、备份校验/恢复全新库/恢复演练/过期告警。
/// 仅在设置 SCADA_TEST_POSTGRES 时执行；每个用例使用独立数据库。
/// </summary>
public sealed class PostgresHistoryProductionTests
{
    private static bool Skip => string.IsNullOrWhiteSpace(PostgresTestDatabase.BaseConnectionString);

    private static long UtcMs(int year, int month, int day, int hour = 0, int minute = 0) =>
        new DateTimeOffset(year, month, day, hour, minute, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();

    [Fact]
    public async Task SchemaCreatesMonthlyPartitionsIndexesAndUpgradesLegacyTables()
    {
        if (Skip) return;
        using var dir = new TempDir();
        var settings = PostgresHistoryTestSupport.Settings(dir.Path);
        await using var db = await PostgresTestDatabase.CreateAsync();
        var backend = PostgresHistoryTestSupport.Backend(db.ConnectionString, settings);

        Assert.True(backend.Capabilities.SupportsPartitioning);
        Assert.True(backend.Capabilities.SupportsArchive);
        Assert.True(backend.Capabilities.SupportsBackupPacking);
        Assert.True(backend.Capabilities.SupportsCompression);
        Assert.False(backend.Capabilities.SupportsReplication);
        Assert.True(backend.Capabilities.Experimental);
        var statusView = await backend.GetStatusAsync(default);
        Assert.True(statusView.Experimental);
        Assert.Equal("experimental", statusView.SupportLevel);
        Assert.Equal("postgresql", statusView.ProviderId);
        Assert.Contains(statusView.CapabilityItems, x => x.Key == "archive" && x.Supported && x.Experimental);
        Assert.Contains(statusView.CapabilityItems, x => x.Key == "partitioning" && x.Supported);
        Assert.Contains(statusView.CapabilityItems, x => x.Key == "replication" && !x.Supported);
        Assert.Equal(6, statusView.PartitionCount); // 3 张分区表 × (当月 + 下月)
        Assert.Equal("primary", statusView.Replication.Role);
        Assert.Contains(statusView.Warnings, w => w.StartsWith("pg_history_backup_missing", StringComparison.Ordinal));

        foreach (var table in new[] { "HistoryValue", "Agg5Min", "AggHour" })
            Assert.Equal("p", await PostgresHistoryTestSupport.ScalarStringAsync(db.ConnectionString,
                $"SELECT relkind::text FROM pg_class WHERE relname = '{table}'"));
        var rawIndexes = await PostgresHistoryTestSupport.ScalarStringAsync(db.ConnectionString,
            "SELECT string_agg(indexname, ',' ORDER BY indexname) FROM pg_indexes WHERE tablename = 'HistoryValue'");
        Assert.Contains("PK_HistoryValue", rawIndexes);
        Assert.Contains("IX_HistoryValue_Ts_TagId", rawIndexes);
        Assert.Contains("IX_HistoryValue_TagId_TsDesc", rawIndexes);
        foreach (var table in new[] { "Agg5Min", "AggHour" })
        {
            var indexes = await PostgresHistoryTestSupport.ScalarStringAsync(db.ConnectionString,
                $"SELECT string_agg(indexname, ',' ORDER BY indexname) FROM pg_indexes WHERE tablename = '{table}'");
            Assert.Contains($"PK_{table}", indexes);
            Assert.Contains($"IX_{table}_Ts_TagId", indexes);
        }
        // EnsureSchema 按注入时钟预建当月（2026-12）与下月（2027-01）三表分区。
        foreach (var table in new[] { "HistoryValue", "Agg5Min", "AggHour" })
            Assert.Equal(2L, await PostgresHistoryTestSupport.ScalarLongAsync(db.ConnectionString,
                $"SELECT count(*) FROM pg_class WHERE relname IN ('{table}_p202612','{table}_p202701') AND relkind = 'r'"));

        // 任意历史月份写入时自动建分区（不要求月份预先存在）。
        var mar = UtcMs(2025, 3, 15, 8, 30);
        var apr = UtcMs(2025, 4, 10, 9, 0);
        await backend.WriteRawAsync([new HistoryValue(1, mar, 1.25, TagQuality.Good), new HistoryValue(2, apr + 1000, 2.5, TagQuality.Bad)], default);
        await backend.WriteAggregate5MinAsync([new AggregateValue(1, mar, 1.0, 0.5, 1.5, 2, 0, 0)], default);
        await backend.WriteAggregateHourAsync([new AggregateValue(1, mar, 1.0, 0.5, 1.5, 2, 1, 0)], default);
        foreach (var name in new[] { "HistoryValue_p202503", "HistoryValue_p202504", "Agg5Min_p202503", "AggHour_p202503" })
            Assert.Equal("r", await PostgresHistoryTestSupport.ScalarStringAsync(db.ConnectionString,
                $"SELECT relkind::text FROM pg_class WHERE relname = '{name}'"));
        Assert.Equal(2, (await backend.QueryRawAsync([1, 2], mar - 1000, apr + 5000, default)).Sum(x => x.Points.Count));
        var part5 = await backend.QueryAggregate5MinAsync([1], mar, mar, default);
        Assert.Single(Assert.Single(part5).Points);
        var partHour = await backend.QueryAggregatePointsAsync([1], mar, mar, HistoryResolution.Hour, default);
        Assert.Equal(1, Assert.Single(partHour).BadCount);

        // 旧原型版本的普通表自动升级为月分区，保留既有数据并重建触发器。
        await using var legacyDb = await PostgresTestDatabase.CreateAsync("scada_p15_legacy");
        var feb = UtcMs(2026, 2, 3, 0, 0);
        var apr26 = UtcMs(2026, 4, 5, 0, 0);
        await using (var connection = new NpgsqlConnection(legacyDb.ConnectionString))
        {
            await connection.OpenAsync();
            await using var legacy = new NpgsqlCommand("""
                CREATE TABLE "HistoryValue" (
                    "TagId" integer NOT NULL, "Ts" bigint NOT NULL, "Value" double precision NOT NULL,
                    "Quality" integer NOT NULL, "Text" text NULL, "Simulated" boolean NOT NULL DEFAULT false,
                    PRIMARY KEY ("TagId", "Ts"));
                CREATE INDEX "IX_HistoryValue_Ts" ON "HistoryValue" ("Ts");
                CREATE TABLE "Agg5Min" (
                    "TagId" integer NOT NULL, "Ts" bigint NOT NULL, "Avg" double precision NOT NULL,
                    "Min" double precision NOT NULL, "Max" double precision NOT NULL, "Count" integer NOT NULL,
                    "BadCount" integer NOT NULL DEFAULT 0, "SimulatedCount" integer NOT NULL DEFAULT 0,
                    PRIMARY KEY ("TagId", "Ts"));
                CREATE TABLE "AggHour" (
                    "TagId" integer NOT NULL, "Ts" bigint NOT NULL, "Avg" double precision NOT NULL,
                    "Min" double precision NOT NULL, "Max" double precision NOT NULL, "Count" integer NOT NULL,
                    "BadCount" integer NOT NULL DEFAULT 0, "SimulatedCount" integer NOT NULL DEFAULT 0,
                    PRIMARY KEY ("TagId", "Ts"));
                CREATE TABLE "HistoryAppliedBatch" ("BatchId" text PRIMARY KEY, "AppliedAt" bigint NOT NULL);
                CREATE TABLE "PendingAggregation" ("WindowMs" integer NOT NULL, "Ts" bigint NOT NULL, "Revision" bigint NOT NULL, PRIMARY KEY ("WindowMs", "Ts"));
                CREATE TABLE "AggregateState" ("Resolution" integer PRIMARY KEY, "UpdatedTs" bigint NOT NULL);
                INSERT INTO "HistoryValue" ("TagId","Ts","Value","Quality","Text","Simulated") VALUES
                    (7, @feb, 7.5, 0, 'OLD', false), (7, @apr, 8.5, 0, NULL, false);
                INSERT INTO "Agg5Min" ("TagId","Ts","Avg","Min","Max","Count") VALUES (7, @feb, 7.5, 7.5, 7.5, 1);
                """, connection);
            legacy.Parameters.AddWithValue("feb", feb);
            legacy.Parameters.AddWithValue("apr", apr26);
            await legacy.ExecuteNonQueryAsync();
        }
        var legacyBackend = PostgresHistoryTestSupport.Backend(legacyDb.ConnectionString, settings);
        foreach (var table in new[] { "HistoryValue", "Agg5Min", "AggHour" })
            Assert.Equal("p", await PostgresHistoryTestSupport.ScalarStringAsync(legacyDb.ConnectionString,
                $"SELECT relkind::text FROM pg_class WHERE relname = '{table}'"));
        foreach (var name in new[] { "HistoryValue_p202602", "HistoryValue_p202604", "Agg5Min_p202602", "AggHour_p202612" })
            Assert.Equal("r", await PostgresHistoryTestSupport.ScalarStringAsync(legacyDb.ConnectionString,
                $"SELECT relkind::text FROM pg_class WHERE relname = '{name}'"));
        var legacyRaw = await legacyBackend.QueryRawAsync([7], feb, apr26, default);
        var points = Assert.Single(legacyRaw).Points;
        Assert.Equal(2, points.Count);
        Assert.Equal("OLD", points[0].Text);
        Assert.Equal(7.5, points[0].Value);
        // 旧表数据升级后触发器仍生效：新写入进入待聚合窗口。
        await legacyBackend.WriteRawAsync([new HistoryValue(7, apr26 + 1000, 9.5, TagQuality.Good)], default);
        var pending = await legacyBackend.ListPendingWindowsAsync(true, apr26 + 400_000, 10, default);
        Assert.NotEmpty(pending);
    }

    [Fact]
    public async Task ArchiveCompressesVerifiesRestoresAndStaysQueryableThroughUnifiedApi()
    {
        if (Skip) return;
        using var dir = new TempDir();
        var settings = PostgresHistoryTestSupport.Settings(dir.Path);
        await using var db = await PostgresTestDatabase.CreateAsync();
        var backend = PostgresHistoryTestSupport.Backend(db.ConnectionString, settings);

        var novFrom = UtcMs(2026, 11, 1);
        var novTo = UtcMs(2026, 12, 1) - 1;
        var decFrom = UtcMs(2026, 12, 1);
        var rawRows = new List<HistoryValue>();
        for (var i = 0; i < 400; i++)
            rawRows.Add(new HistoryValue(1, novFrom + 60_000L * i + 1000, i % 7 + 0.5, TagQuality.Good));
        rawRows.Add(new HistoryValue(1, novFrom + 500, 3.5, TagQuality.Good, Simulated: true));
        rawRows.Add(new HistoryValue(1, novFrom + 60_000L * 400 + 1000, 12.25, TagQuality.Bad));
        rawRows.Add(new HistoryValue(2, novFrom + 1000, 0, TagQuality.Good, "LOT-A"));
        rawRows.Add(new HistoryValue(2, novFrom + 70_000, 0, TagQuality.Good, "LOT-B"));
        await backend.WriteRawAsync(rawRows, default);
        await backend.WriteRawAsync([new HistoryValue(1, decFrom + 1000, 42.5, TagQuality.Good)], default);
        await backend.WriteAggregate5MinAsync([
            new AggregateValue(1, novFrom + 300_000, 11.5, 10, 13, 3, 1, 0),
            new AggregateValue(1, novFrom + 600_000, 20, 20, 20, 1, 0, 1),
            new AggregateValue(1, decFrom + 300_000, 42.5, 42.5, 42.5, 1, 0, 0)
        ], default);
        await backend.WriteAggregateHourAsync([new AggregateValue(1, novFrom, 15, 10, 20, 4, 1, 0)], default);

        var rawBefore = await backend.QueryRawAsync([1, 2], novFrom, novTo, default);
        var agg5Before = await backend.QueryAggregate5MinAsync([1], novFrom, novTo, default);
        var aggHourBefore = await backend.QueryAggregateHourAsync([1], novFrom, novTo, default);
        var aggPointsBefore = await backend.QueryAggregatePointsAsync([1], novFrom, novTo, HistoryResolution.FiveMinute, default);
        var lastBefore = await backend.LastBeforeAsync([1, 2], novTo, default);
        var streamBefore = await CollectAsync(backend.ReadAsync([1, 2], novFrom, novTo, HistoryResolution.Raw, default));
        var service = new HistoryQueryService(backend, Options.Create(settings));
        var serviceBefore = await service.QueryRawExactAsync([1, 2], novFrom, novTo, default);
        Assert.Equal(404, rawBefore.Sum(x => x.Points.Count)); // 400 正常 + 1 仿真（不同时间戳）+ 1 坏质量 + 2 文本点

        var archiveId = PostgresHistoryArchive.ArchiveIdFor(2026, 11);
        var result = await backend.Archive.ArchiveMonthAsync(2026, 11, "test");
        Assert.True(result.Ok, string.Join("；", result.Problems));
        Assert.True(result.Created);
        Assert.Equal(archiveId, result.ArchiveId);
        Assert.True(result.SampleCount > 400);
        Assert.True(result.CompressionRatio < 1d, $"压缩率应小于 1，实际 {result.CompressionRatio}");
        Assert.True(result.ArchiveBytes > 0 && result.OriginalBytes > 0);

        var filePath = Path.Combine(backend.Archive.ArchiveRoot, "postgresql-packages", archiveId + PostgresHistoryArchive.PackageSuffix);
        Assert.True(File.Exists(filePath));
        var actualFileSha = Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(filePath)));
        Assert.Equal(actualFileSha, result.Sha256);
        Assert.Equal(actualFileSha, (await File.ReadAllTextAsync(filePath + ".sha256")).Trim());

        var statuses = await backend.Archive.ListStatusesAsync(default);
        var status = Assert.Single(statuses);
        Assert.Equal(PostgresHistoryArchive.StatusVerified, status.Status);
        Assert.NotNull(status.VerifiedAt);
        var catalog = await backend.Archive.ListAsync(default);
        var entry = Assert.Single(catalog.Entries);
        Assert.Equal(result.SampleCount, entry.SampleCount);
        Assert.Equal("pg:2026-11", entry.SourceShard);
        var verified = await backend.Archive.VerifyAsync(archiveId, default);
        Assert.True(verified.Ok, string.Join("；", verified.Problems));
        Assert.True(verified.ArchiveHashOk && verified.PayloadHashOk && verified.IntegrityOk && verified.CountOk);
        Assert.Equal(result.SampleCount, verified.SampleCount);

        // 归档校验通过后在线月分区已移出。
        foreach (var name in new[] { "HistoryValue_p202611", "Agg5Min_p202611", "AggHour_p202611" })
            Assert.Equal(0L, await PostgresHistoryTestSupport.ScalarLongAsync(db.ConnectionString,
                $"SELECT count(*) FROM pg_class WHERE relname = '{name}'"));
        var decCount = await PostgresHistoryTestSupport.ScalarLongAsync(db.ConnectionString,
            $"SELECT count(*) FROM \"HistoryValue\" WHERE \"Ts\" >= {decFrom}");
        Assert.Equal(1L, decCount);

        // 归档后统一 API（IHistoryBackend / HistoryQueryService）仍返回与归档前一致的结果。
        AssertSeriesEqual(rawBefore, await backend.QueryRawAsync([1, 2], novFrom, novTo, default));
        AssertSeriesEqual(agg5Before, await backend.QueryAggregate5MinAsync([1], novFrom, novTo, default));
        AssertSeriesEqual(aggHourBefore, await backend.QueryAggregateHourAsync([1], novFrom, novTo, default));
        Assert.Equal(aggPointsBefore, await backend.QueryAggregatePointsAsync([1], novFrom, novTo, HistoryResolution.FiveMinute, default));
        Assert.Equal(lastBefore, await backend.LastBeforeAsync([1, 2], novTo, default));
        Assert.Equal(streamBefore, await CollectAsync(backend.ReadAsync([1, 2], novFrom, novTo, HistoryResolution.Raw, default)));
        AssertSeriesEqual(serviceBefore, await service.QueryRawExactAsync([1, 2], novFrom, novTo, default));
        var archivedRaw = await backend.QueryRawAsync([1], novFrom, novTo, default);
        Assert.Contains(archivedRaw.Single().Points, p => p.Quality == TagQuality.Bad && Math.Abs(p.Value - 12.25) < 1e-9);
        Assert.Equal(archivedRaw.Single().Points.Count, (await CollectAsync(backend.ReadAsync([1], novFrom, novTo, HistoryResolution.Raw, default))).Count);

        // 幂等：再次归档同月返回 Ok 且 Created=false。
        var again = await backend.Archive.ArchiveMonthAsync(2026, 11, "test");
        Assert.True(again.Ok, string.Join("；", again.Problems));
        Assert.False(again.Created);
        // 未结束月份拒绝归档。
        var current = await backend.Archive.ArchiveMonthAsync(2026, 12, "test");
        Assert.False(current.Ok);
        Assert.Contains(current.Problems, p => p.Contains("尚未结束", StringComparison.Ordinal));

        // 整包篡改必须被校验和发现。
        var originalBytes = await File.ReadAllBytesAsync(filePath);
        var tamper = originalBytes.ToArray();
        tamper[tamper.Length / 2] ^= 0x5A;
        await File.WriteAllBytesAsync(filePath, tamper);
        var corrupted = await backend.Archive.VerifyAsync(archiveId, default);
        Assert.False(corrupted.Ok);
        Assert.False(corrupted.ArchiveHashOk);
        Assert.Contains(await backend.Archive.ListStatusesAsync(default), x => x.Status == PostgresHistoryArchive.StatusCorrupt);
        await File.WriteAllBytesAsync(filePath, originalBytes);
        var recovered = await backend.Archive.VerifyAsync(archiveId, default);
        Assert.True(recovered.Ok, string.Join("；", recovered.Problems));
        Assert.Equal(PostgresHistoryArchive.StatusVerified, (await backend.Archive.ListStatusesAsync(default)).Single().Status);

        // 恢复到在线库：该月当前无在线数据，应恢复并逐表回验行数与载荷 SHA-256；重复恢复默认拒绝覆盖，overwrite=true 可覆盖。
        var restoreOnline = await backend.Archive.RestoreToDatabaseAsync(archiveId, null, overwrite: false, default);
        Assert.True(restoreOnline.Ok, string.Join("；", restoreOnline.Problems));
        Assert.Equal(3, restoreOnline.Tables.Count);
        Assert.All(restoreOnline.Tables, t => Assert.True(t.RowCountOk && t.ChecksumOk, t.Table));
        Assert.Equal(PostgresHistoryArchive.StatusRestored, (await backend.Archive.ListStatusesAsync(default)).Single().Status);
        AssertSeriesEqual(rawBefore, await backend.QueryRawAsync([1, 2], novFrom, novTo, default));
        var duplicate = await backend.Archive.RestoreToDatabaseAsync(archiveId, null, overwrite: false, default);
        Assert.False(duplicate.Ok);
        Assert.Contains(duplicate.Problems, p => p.Contains("拒绝覆盖", StringComparison.Ordinal));
        var overwritten = await backend.Archive.RestoreToDatabaseAsync(archiveId, null, overwrite: true, default);
        Assert.True(overwritten.Ok, string.Join("；", overwritten.Problems));
        AssertSeriesEqual(rawBefore, await backend.QueryRawAsync([1, 2], novFrom, novTo, default));
        Assert.Equal(lastBefore, await backend.LastBeforeAsync([1, 2], novTo, default));

        // 独立恢复到全新数据库并按统一 API 查询。
        await using var freshDb = await PostgresTestDatabase.CreateAsync("scada_p15_fresh");
        var restoreFresh = await backend.Archive.RestoreToDatabaseAsync(archiveId, freshDb.ConnectionString, overwrite: false, default);
        Assert.True(restoreFresh.Ok, string.Join("；", restoreFresh.Problems));
        Assert.Equal(3, restoreFresh.Tables.Count);
        Assert.All(restoreFresh.Tables, t => Assert.True(t.RowCountOk && t.ChecksumOk));
        var freshBackend = PostgresHistoryTestSupport.Backend(freshDb.ConnectionString, settings);
        AssertSeriesEqual(rawBefore, await freshBackend.QueryRawAsync([1, 2], novFrom, novTo, default));
        AssertSeriesEqual(agg5Before, await freshBackend.QueryAggregate5MinAsync([1], novFrom, novTo, default));
        AssertSeriesEqual(aggHourBefore, await freshBackend.QueryAggregateHourAsync([1], novFrom, novTo, default));
        Assert.Equal(lastBefore, await freshBackend.LastBeforeAsync([1, 2], novTo, default));
    }

    [Fact]
    public async Task RetentionNeverDeletesUnarchivedDataAndCleansArchivedPartitions()
    {
        if (Skip) return;
        using var dir = new TempDir();
        var settings = PostgresHistoryTestSupport.Settings(dir.Path, s =>
        {
            s.HistoryRetentionMonths = 3; // 截止月 2026-09（UTC）
            s.Agg5MinRetentionDays = 30;  // 截止 2026-11-25
            s.AggHourRetentionDays = 0;   // 永久保留（归档仍长期可查）
            s.HistoryArchiveEnabled = false;
        });
        await using var db = await PostgresTestDatabase.CreateAsync();
        var backend = PostgresHistoryTestSupport.Backend(db.ConnectionString, settings);

        var jul = UtcMs(2026, 7, 10);
        var aug = UtcMs(2026, 8, 10);
        var nov = UtcMs(2026, 11, 15);
        var dec = UtcMs(2026, 12, 10);
        await backend.WriteRawAsync([
            new HistoryValue(1, jul + 1000, 1, TagQuality.Good), new HistoryValue(1, jul + 2000, 2, TagQuality.Good),
            new HistoryValue(1, jul + 3000, 3, TagQuality.Good), new HistoryValue(2, jul + 1000, 4, TagQuality.Good),
            new HistoryValue(1, aug + 1000, 5, TagQuality.Good), new HistoryValue(1, aug + 2000, 6, TagQuality.Good),
            new HistoryValue(1, dec + 1000, 7, TagQuality.Good)
        ], default);
        await backend.WriteAggregate5MinAsync([
            new AggregateValue(1, jul + 300_000, 1.5, 1, 2, 2, 0, 0),
            new AggregateValue(1, jul + 600_000, 3, 3, 3, 1, 0, 0),
            new AggregateValue(1, aug + 300_000, 5.5, 5, 6, 2, 0, 0),
            new AggregateValue(1, nov + 300_000, 9, 9, 9, 1, 0, 0),
            new AggregateValue(1, dec + 300_000, 7, 7, 7, 1, 0, 0)
        ], default);
        await backend.WriteAggregateHourAsync([
            new AggregateValue(1, jul, 2, 1, 3, 3, 0, 0),
            new AggregateValue(1, dec, 7, 7, 7, 1, 0, 0)
        ], default);
        var rawBefore = await backend.QueryRawAsync([1, 2], jul, jul + 86_400_000, default);

        // 归档关闭：过期数据保留为 deferred，清理不删除任何行/分区。
        var previewClosed = await backend.PreviewRetentionAsync(default);
        Assert.NotNull(previewClosed);
        Assert.Equal(0, previewClosed!.RawFilesToDelete);
        Assert.Equal(0, previewClosed.RawSamplesToDelete);
        Assert.Equal(0, previewClosed.Agg5MinRowsToDelete);
        Assert.Contains("HistoryValue_p202607", previewClosed.RawDeferredFiles);
        Assert.Contains("HistoryValue_p202608", previewClosed.RawDeferredFiles);
        Assert.Contains("Agg5Min_p202611", previewClosed.RawDeferredFiles); // 未归档的过期聚合行同样不删
        var cleanupClosed = await backend.CleanupRetentionWithReportAsync(default);
        Assert.NotNull(cleanupClosed);
        Assert.Equal(0, cleanupClosed!.RawFilesDeleted);
        Assert.Equal(0, cleanupClosed.RawSamplesDeleted);
        Assert.Equal(0, cleanupClosed.Agg5MinRowsDeleted);
        Assert.Equal(0, cleanupClosed.AggHourRowsDeleted);
        Assert.Empty(cleanupClosed.Archived ?? []);
        Assert.Equal(7L, await PostgresHistoryTestSupport.ScalarLongAsync(db.ConnectionString, "SELECT count(*) FROM \"HistoryValue\""));
        Assert.Equal(5L, await PostgresHistoryTestSupport.ScalarLongAsync(db.ConnectionString, "SELECT count(*) FROM \"Agg5Min\""));
        Assert.Equal(2L, await PostgresHistoryTestSupport.ScalarLongAsync(db.ConnectionString, "SELECT count(*) FROM \"AggHour\""));

        // 开启归档：清理自动归档过期原始月（压缩校验通过后移出三个月分区），未归档的 11 月聚合行仍保留。
        settings.HistoryArchiveEnabled = true;
        var preview = await backend.PreviewRetentionAsync(default);
        Assert.NotNull(preview);
        Assert.Equal(2, preview!.RawFilesToDelete);
        Assert.Equal(6, preview.RawSamplesToDelete);
        Assert.Contains("HistoryValue_p202607", preview.RawFiles);
        Assert.Contains("HistoryValue_p202608", preview.RawFiles);
        Assert.Equal(2, preview.RawFilesToArchive!.Count);
        Assert.Equal(3, preview.Agg5MinRowsToDelete); // 7 月 2 行 + 8 月 1 行（随归档移出）
        Assert.Equal(1, preview.AggHourRowsToDelete); // 7 月 1 行（随归档移出；12 月仍保留）
        Assert.Contains("Agg5Min_p202611", preview.RawDeferredFiles);
        var cleanup = await backend.CleanupRetentionWithReportAsync(default);
        Assert.NotNull(cleanup);
        Assert.True(cleanup!.ScanComplete);
        Assert.Empty(cleanup.FailedFiles);
        Assert.Equal(2, cleanup.RawFilesDeleted);
        Assert.Equal(6, cleanup.RawSamplesDeleted);
        Assert.Equal(3, cleanup.Agg5MinRowsDeleted);
        Assert.Equal(1, cleanup.AggHourRowsDeleted);
        Assert.True(cleanup.FreedBytes > 0);
        Assert.Equal(2, cleanup.Archived!.Count(x => x.Ok));
        foreach (var name in new[]
                 {
                     "HistoryValue_p202607", "HistoryValue_p202608", "Agg5Min_p202607", "Agg5Min_p202608", "AggHour_p202607"
                 })
            Assert.Equal(0L, await PostgresHistoryTestSupport.ScalarLongAsync(db.ConnectionString,
                $"SELECT count(*) FROM pg_class WHERE relname = '{name}'"));
        // 未归档的 11 月聚合与 12 月数据仍在在线分区。
        Assert.Equal(1L, await PostgresHistoryTestSupport.ScalarLongAsync(db.ConnectionString,
            $"SELECT count(*) FROM \"Agg5Min\" WHERE \"Ts\" >= {UtcMs(2026, 11, 1)} AND \"Ts\" < {UtcMs(2026, 12, 1)}"));
        Assert.Equal(1L, await PostgresHistoryTestSupport.ScalarLongAsync(db.ConnectionString, "SELECT count(*) FROM \"AggHour\""));
        Assert.Equal(2L, (await backend.Archive.ListStatusesAsync(default)).Count(x => x.Status == PostgresHistoryArchive.StatusVerified));

        // 归档数据仍可按统一 API 查询；原始月归档后，聚合/原始数据从归档流补全。
        AssertSeriesEqual(rawBefore, await backend.QueryRawAsync([1, 2], jul, jul + 86_400_000, default));
        var julAgg = await backend.QueryAggregatePointsAsync([1], jul, jul + 86_400_000, HistoryResolution.Hour, default);
        Assert.Single(julAgg);
        Assert.Equal(2d, julAgg[0].Avg);
        Assert.Equal(2, (await CollectAsync(backend.ReadAsync([1, 2], aug, aug + 86_400_000, HistoryResolution.Raw, default))).Count);

        // 归档后迟到的原始数据：新建在线分区行数与归档不一致，预演/清理识别为未归档并保留，绝不误删。
        var late = jul + 50_000;
        await backend.WriteRawAsync([new HistoryValue(1, late, 99, TagQuality.Good)], default);
        Assert.Equal("r", await PostgresHistoryTestSupport.ScalarStringAsync(db.ConnectionString,
            "SELECT relkind::text FROM pg_class WHERE relname = 'HistoryValue_p202607'"));
        var latePreview = await backend.PreviewRetentionAsync(default);
        Assert.NotNull(latePreview);
        Assert.Equal(0, latePreview!.RawFilesToDelete);
        Assert.Contains("HistoryValue_p202607", latePreview.RawDeferredFiles);
        var lateCleanup = await backend.CleanupRetentionWithReportAsync(default);
        Assert.NotNull(lateCleanup);
        Assert.Equal(0, lateCleanup!.RawFilesDeleted);
        Assert.Equal(1L, await PostgresHistoryTestSupport.ScalarLongAsync(db.ConnectionString,
            $"SELECT count(*) FROM \"HistoryValue\" WHERE \"Ts\" = {late}"));
        var mergedJul = await backend.QueryRawAsync([1, 2], jul, jul + 86_400_000, default);
        Assert.Contains(mergedJul.Single(s => s.TagId == 1).Points, p => p.Ts == late && p.Value == 99);
        Assert.False((await backend.Archive.ArchiveMonthAsync(2026, 7, "late")).Ok); // 归档已存在且在线有迟到数据：拒绝覆盖
    }

    [Fact]
    public async Task RetentionDefersExpiredPartitionWithPendingAggregationWindows()
    {
        if (Skip) return;
        using var dir = new TempDir();
        var settings = PostgresHistoryTestSupport.Settings(dir.Path, s =>
        {
            s.HistoryRetentionMonths = 1; // 截止月 2026-11
            s.HistoryArchiveEnabled = true;
            s.AggregationEnabled = true;
        });
        await using var db = await PostgresTestDatabase.CreateAsync();
        var backend = PostgresHistoryTestSupport.Backend(db.ConnectionString, settings);
        var oct = UtcMs(2026, 10, 15, 8, 0);
        await backend.WriteRawAsync([new HistoryValue(1, oct + 1000, 5, TagQuality.Good), new HistoryValue(1, oct + 2000, 6, TagQuality.Good)], default);
        var preview = await backend.PreviewRetentionAsync(default);
        Assert.NotNull(preview);
        Assert.Equal(0, preview!.RawFilesToDelete);
        Assert.Contains("HistoryValue_p202610", preview.RawDeferredFiles);
        Assert.True(preview.RawDeferredPendingWindows >= 1);
        var cleanup = await backend.CleanupRetentionWithReportAsync(default);
        Assert.NotNull(cleanup);
        Assert.Equal(0, cleanup!.RawFilesDeleted);
        Assert.Empty(cleanup.Archived ?? []);
        Assert.Equal(2L, await PostgresHistoryTestSupport.ScalarLongAsync(db.ConnectionString, "SELECT count(*) FROM \"HistoryValue\""));
    }

    [Fact]
    public async Task BackupVerifiesRestoresToFreshDatabaseRunsDrillAndAlertsOnExpiry()
    {
        if (Skip) return;
        using var dir = new TempDir();
        var settings = PostgresHistoryTestSupport.Settings(dir.Path, s =>
        {
            s.FullBackupIntervalHours = 168;
            s.BackupRetentionDays = 30;
        });
        await using var db = await PostgresTestDatabase.CreateAsync();
        var backend = PostgresHistoryTestSupport.Backend(db.ConnectionString, settings);
        var nov = UtcMs(2026, 11, 2, 0, 0);
        var dec = UtcMs(2026, 12, 3, 0, 0);
        await backend.WriteRawAsync([
            new HistoryValue(1, nov, 10.5, TagQuality.Good),
            new HistoryValue(1, nov + 1000, 10.75, TagQuality.Good),
            new HistoryValue(2, nov, 0, TagQuality.Good, "LOT-B1"),
            new HistoryValue(1, dec, 11.5, TagQuality.Uncertain),
            new HistoryValue(3, dec, 0, TagQuality.Bad, Simulated: true)
        ], default);
        await backend.WriteRawBatchAsync("p15-batch-1", [new HistoryValue(1, dec + 1000, 12.5, TagQuality.Good)], default);
        await backend.WriteAggregate5MinAsync([
            new AggregateValue(1, nov, 10.5, 10, 11, 2, 0, 0),
            new AggregateValue(1, dec, 11.5, 11.5, 11.5, 1, 1, 0)
        ], default);
        await backend.WriteAggregateHourAsync([new AggregateValue(1, UtcMs(2026, 11, 2, 0, 0), 10.6, 10.5, 10.75, 2, 0, 0)], default);
        var sourceRaw = await backend.QueryRawAsync([1, 2, 3], nov - 1000, dec + 5000, default);
        var sourceAgg = await backend.QueryAggregate5MinAsync([1], nov, dec, default);

        // 缺少校验和/从未备份的独立状态：应给出备份缺失告警。
        var emptySettings = PostgresHistoryTestSupport.Settings(Path.Combine(dir.Path, "empty"));
        var emptyService = new PostgresHistoryBackupService(db.ConnectionString, emptySettings, clock: () => PostgresHistoryTestSupport.FixedNow);
        Assert.Contains(emptyService.Warnings(PostgresHistoryTestSupport.FixedNow), w => w.Code == "pg_history_backup_missing");

        var backup = await backend.Backups.CreateBackupAsync(ct: default);
        Assert.True(File.Exists(backup.FilePath));
        Assert.Equal(6, backup.Tables.Count);
        Assert.Contains(backup.Tables, t => t.Table == "HistoryValue" && t.RowCount == 6 && t.Months.Contains("2026-11") && t.Months.Contains("2026-12"));
        Assert.Contains(backup.Tables, t => t.Table == "HistoryAppliedBatch" && t.RowCount == 1);
        Assert.Equal(backup.Sha256, (await File.ReadAllTextAsync(backup.FilePath + ".sha256")).Trim());
        Assert.Equal(backup.Sha256, Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(backup.FilePath))));
        Assert.Equal(PostgresHistoryTestSupport.FixedNow, backend.Backups.State.LastSuccessfulBackupAt);

        var verify = await backend.Backups.VerifyBackupAsync(backup.FilePath, updateState: false, default);
        Assert.True(verify.Ok, string.Join("；", verify.Problems));
        Assert.True(verify.FileHashOk && verify.ManifestOk);
        Assert.Equal(6, verify.Tables.Count);
        Assert.All(verify.Tables, t => Assert.True(t.HashOk && t.CountOk, t.Table));
        Assert.Equal(backup.Sha256, verify.ActualSha256);

        // 整包篡改（不改 sidecar）→ 文件校验和不匹配。
        var tamperedFile = Path.Combine(dir.Path, "tampered-file.pgbak");
        var bytes = await File.ReadAllBytesAsync(backup.FilePath);
        bytes[bytes.Length / 2] ^= 0xFF;
        await File.WriteAllBytesAsync(tamperedFile, bytes);
        await File.WriteAllTextAsync(tamperedFile + ".sha256", backup.Sha256);
        var tamperedVerify = await PostgresHistoryBackupService.VerifyFileAsync(tamperedFile, default);
        Assert.False(tamperedVerify.Ok);
        Assert.False(tamperedVerify.FileHashOk);

        // 替换 ZIP 内载荷字节并同步重算 sidecar：文件哈希通过，但表载荷哈希/行数检查必须失败。
        var payloadTampered = Path.Combine(dir.Path, "tampered-payload.pgbak");
        RewriteZipEntry(backup.FilePath, payloadTampered, "tables/HistoryValue.copy", payloadBytes =>
        {
            payloadBytes[40] ^= 0x7F;
            return payloadBytes;
        });
        await File.WriteAllTextAsync(payloadTampered + ".sha256", Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(payloadTampered))));
        var payloadVerify = await PostgresHistoryBackupService.VerifyFileAsync(payloadTampered, default);
        Assert.False(payloadVerify.Ok);
        Assert.True(payloadVerify.FileHashOk);
        Assert.False(payloadVerify.ManifestOk);
        Assert.Contains(payloadVerify.Tables, t => t.Table == "HistoryValue" && !t.HashOk);

        // 恢复到全新数据库：逐表行数与载荷 SHA-256 与备份清单一致。
        await using var targetDb = await PostgresTestDatabase.CreateAsync("scada_p15_restore");
        var restore = await backend.Backups.RestoreAsync(backup.FilePath, targetDb.ConnectionString, overwrite: false, default);
        Assert.True(restore.Ok, string.Join("；", restore.Problems));
        Assert.Equal(targetDb.Name, restore.TargetDatabase);
        Assert.Equal(6, restore.Tables.Count);
        Assert.All(restore.Tables, t =>
        {
            Assert.True(t.RowCountOk, t.Table);
            Assert.True(t.ChecksumOk, t.Table);
            Assert.Equal(t.ExpectedSha256, t.ActualSha256);
        });
        var targetBackend = PostgresHistoryTestSupport.Backend(targetDb.ConnectionString, settings);
        AssertSeriesEqual(sourceRaw, await targetBackend.QueryRawAsync([1, 2, 3], nov - 1000, dec + 5000, default));
        AssertSeriesEqual(sourceAgg, await targetBackend.QueryAggregate5MinAsync([1], nov, dec, default));
        Assert.Equal(1L, await PostgresHistoryTestSupport.ScalarLongAsync(targetDb.ConnectionString, "SELECT count(*) FROM \"HistoryAppliedBatch\""));
        Assert.Equal(dec + 1000L, await PostgresHistoryTestSupport.ScalarLongAsync(targetDb.ConnectionString, "SELECT max(\"Ts\") FROM \"HistoryValue\""));

        // 非全新数据库默认拒绝；显式 overwrite=true 可重建并再次通过校验。
        var refused = await backend.Backups.RestoreAsync(backup.FilePath, targetDb.ConnectionString, overwrite: false, default);
        Assert.False(refused.Ok);
        Assert.Contains(refused.Problems, p => p.Contains("全新数据库", StringComparison.Ordinal));
        var overwritten = await backend.Backups.RestoreAsync(backup.FilePath, targetDb.ConnectionString, overwrite: true, default);
        Assert.True(overwritten.Ok, string.Join("；", overwritten.Problems));
        Assert.Equal(6L, await PostgresHistoryTestSupport.ScalarLongAsync(targetDb.ConnectionString, "SELECT count(*) FROM \"HistoryValue\""));

        // 恢复演练：自动建临时库→恢复→校验→删除临时库，并写入状态。
        var drill = await backend.Backups.RunRestoreDrillAsync(backup.FilePath, default);
        Assert.True(drill.Ok, string.Join("；", drill.Problems));
        Assert.StartsWith("scada_pg_drill_", drill.TemporaryDatabase);
        Assert.NotNull(drill.Restore);
        Assert.True(drill.Restore!.Ok);
        Assert.True(backend.Backups.State.LastRestoreDrillOk);
        Assert.NotNull(backend.Backups.State.LastRestoreDrillAt);
        Assert.Equal(0L, await PostgresHistoryTestSupport.ScalarLongAsync(new NpgsqlConnectionStringBuilder(db.ConnectionString) { Database = "postgres", Pooling = false }.ConnectionString,
            $"SELECT count(*) FROM pg_database WHERE datname = '{drill.TemporaryDatabase}'"));

        // 最近成功备份时间 + 过期告警。
        var status = await backend.Backups.GetStatusAsync(PostgresHistoryTestSupport.FixedNow, default);
        Assert.Equal(PostgresHistoryTestSupport.FixedNow, status.LastSuccessfulBackupAt);
        Assert.Equal(backup.FileName, status.LastBackupFileName);
        Assert.Single(status.Backups);
        Assert.True(status.Backups[0].Verified);
        Assert.False(status.BackupOverdue);
        Assert.False(status.BackupExpired);
        var overdue = await backend.Backups.GetStatusAsync(PostgresHistoryTestSupport.FixedNow.AddHours(200), default);
        Assert.True(overdue.BackupOverdue);
        Assert.False(overdue.BackupExpired);
        Assert.Contains(overdue.Warnings, w => w.StartsWith("pg_history_backup_overdue", StringComparison.Ordinal));
        var expired = await backend.Backups.GetStatusAsync(PostgresHistoryTestSupport.FixedNow.AddDays(40), default);
        Assert.True(expired.BackupExpired);
        Assert.Contains(expired.Warnings, w => w.StartsWith("pg_history_backup_expired", StringComparison.Ordinal));
        var health = backend.Backups.Warnings(PostgresHistoryTestSupport.FixedNow.AddDays(40));
        Assert.Contains(health, w => w.Code == "pg_history_backup_expired" && w.Severity == "critical");

        // 纳入整库备份打包：PackBackupAsync 返回备份包与校验和文件。
        var staging = Path.Combine(dir.Path, "staging");
        var packed = await backend.PackBackupAsync(staging, default);
        Assert.Equal(2, packed.Count);
        Assert.EndsWith(".pgbak", packed[0]);
        Assert.EndsWith(".pgbak.sha256", packed[1]);
        Assert.True(File.Exists(packed[0]) && File.Exists(packed[1]));
        Assert.True((await PostgresHistoryBackupService.VerifyFileAsync(packed[0], default)).Ok);
    }

    private static async Task<long> CountTableAsync(string connectionString, string quotedTable) =>
        await PostgresHistoryTestSupport.ScalarLongAsync(connectionString, $"SELECT count(*) FROM {quotedTable}");

    private static async Task<List<HistoryValue>> CollectAsync(IAsyncEnumerable<HistoryValue> rows)
    {
        var list = new List<HistoryValue>();
        await foreach (var row in rows.WithCancellation(default)) list.Add(row);
        return list;
    }

    internal static void AssertSeriesEqual(IReadOnlyList<HistorySeries> expected, IReadOnlyList<HistorySeries> actual)
    {
        Assert.Equal(expected.Select(x => x.TagId), actual.Select(x => x.TagId));
        for (var i = 0; i < expected.Count; i++)
        {
            var a = expected[i].Points;
            var b = actual[i].Points;
            Assert.Equal(a.Count, b.Count);
            for (var j = 0; j < a.Count; j++)
            {
                Assert.Equal(a[j].Ts, b[j].Ts);
                Assert.Equal(a[j].Value, b[j].Value, 10);
                Assert.Equal(a[j].Quality, b[j].Quality);
                Assert.Equal(a[j].Text, b[j].Text);
                Assert.Equal(a[j].Simulated, b[j].Simulated);
            }
        }
    }

    private static void RewriteZipEntry(string sourceZip, string targetZip, string entryName, Func<byte[], byte[]> mutate)
    {
        using var input = new FileStream(sourceZip, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var zipIn = new ZipArchive(input, ZipArchiveMode.Read);
        using var output = new FileStream(targetZip, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        using var zipOut = new ZipArchive(output, ZipArchiveMode.Create);
        foreach (var entry in zipIn.Entries)
        {
            var created = zipOut.CreateEntry(entry.FullName, CompressionLevel.Optimal);
            using var source = entry.Open();
            using var dest = created.Open();
            if (entry.FullName == entryName)
            {
                using var ms = new MemoryStream();
                source.CopyTo(ms);
                var mutated = mutate(ms.ToArray());
                dest.Write(mutated, 0, mutated.Length);
            }
            else source.CopyTo(dest);
        }
    }
}
