using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;
using Npgsql;
using Scada.Core.Models;
using Scada.Core.Options;

namespace Scada.Engine.History;

public sealed record HistoryMigrationPreview(string SourceRoot, string Fingerprint, int RawShards, int AggregateShards,
    long RawRows, long Agg5MinRows, long AggHourRows, long TargetRows, bool TargetEmpty, string? EmptyReason = null)
{
    public bool CanStart => TargetEmpty && RawShards + AggregateShards > 0;
}

public sealed record HistoryMigrationReport(string RunId, string Status, string Fingerprint, long RawRows, long Agg5MinRows,
    long AggHourRows, bool Verified, string? Error = null);

/// <summary>
/// SQLite 历史文件 → PostgreSQL 后端迁移原型。只读源库，目标库必须为空（防止覆盖已有历史）；
/// 支持预览、可恢复的游标批次、独立校验与失败清理目标表。源库始终保留，不做“复制数据库文件”式迁移。
/// </summary>
public sealed class HistoryMigrationService
{
    private readonly string _sourceRoot;
    private readonly string _targetConnection;
    private readonly PostgresHistoryBackend _target;

    public HistoryMigrationService(string sourceRoot, string targetConnectionString, IOptions<ScadaSettings>? settings = null)
    {
        _sourceRoot = Path.GetFullPath(sourceRoot);
        _targetConnection = targetConnectionString;
        _target = new PostgresHistoryBackend(targetConnectionString, settings);
    }

    public async Task<HistoryMigrationPreview> PreviewAsync(CancellationToken ct = default)
    {
        var source = await ScanSourceAsync(ct);
        var targetRows = await CountTargetAsync(ct);
        var fingerprint = Fingerprint(source);
        return new HistoryMigrationPreview(_sourceRoot, fingerprint, source.Shards.Count(x => x.Kind == "raw"),
            source.Shards.Count(x => x.Kind != "raw"), source.Raw, source.Agg5, source.AggH, targetRows, targetRows == 0,
            targetRows == 0 ? null : "目标库已有历史数据；迁移工具只允许迁入空目标库");
    }

    public async Task<HistoryMigrationReport> MigrateAsync(string runId, bool resume = false, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(runId) || runId.Length > 80 || runId.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_')))
            throw new ArgumentException("runId 须为 1～80 位字母、数字、- 或 _");
        var preview = await PreviewAsync(ct);
        var sourceScan = await ScanSourceAsync(ct);
        await EnsureRunTablesAsync(ct);
        var existing = await GetRunAsync(runId, ct);
        if (existing is not null)
        {
            if (!resume) throw new InvalidOperationException("该 runId 已存在；断点恢复须显式传 --resume");
            if (existing.Value.Fingerprint != preview.Fingerprint) throw new InvalidOperationException("源库指纹已变化，拒绝用旧运行断点恢复");
        }
        else
        {
            if (!preview.CanStart) throw new InvalidOperationException(preview.EmptyReason ?? "源库没有可迁移的历史或目标非空");
            await using var connection = new NpgsqlConnection(_targetConnection);
            await connection.OpenAsync(ct);
            await using var insert = new NpgsqlCommand("""
                INSERT INTO "HistoryMigrationRun" ("RunId","SourceRoot","Fingerprint","Status","StartedAt","FinishedAt","Error")
                VALUES (@id,@src,@fp,'Running',@at,NULL,NULL)
                """, connection);
            insert.Parameters.AddWithValue("id", runId);
            insert.Parameters.AddWithValue("src", _sourceRoot);
            insert.Parameters.AddWithValue("fp", preview.Fingerprint);
            insert.Parameters.AddWithValue("at", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            await insert.ExecuteNonQueryAsync(ct);
        }

        long raw = 0, agg5 = 0, aggH = 0;
        try
        {
            foreach (var shard in sourceScan.Shards)
            {
                foreach (var table in shard.Tables)
                {
                    for (var pass = 0; pass < 5; pass++)
                    {
                        var progress = await GetProgressAsync(runId, shard.Path, table.Name, ct);
                        if (progress.Completed) break;
                        var batch = await ReadSqliteBatchAsync(shard.Path, table, progress.LastTagId, progress.LastTs, ct);
                        if (batch.Rows.Count == 0 && batch.Aggregates.Count == 0)
                        {
                            await SaveProgressAsync(runId, shard.Path, table.Name, progress.LastTagId, progress.LastTs, true, ct);
                            break;
                        }
                        if (table.Name == "HistoryValue") await _target.WriteRawAsync(batch.Rows, ct);
                        else if (table.Name == "Agg5Min") await _target.WriteAggregate5MinAsync(batch.Aggregates, ct);
                        else await _target.WriteAggregateHourAsync(batch.Aggregates, ct);
                        var last = batch.Rows.Count > 0 ? (batch.Rows[^1].TagId, batch.Rows[^1].Ts)
                            : (batch.Aggregates[^1].TagId, batch.Aggregates[^1].Ts);
                        await SaveProgressAsync(runId, shard.Path, table.Name, last.Item1, last.Item2, batch.Exhausted, ct);
                        if (table.Name == "HistoryValue") raw += batch.Rows.Count;
                        else if (table.Name == "Agg5Min") agg5 += batch.Aggregates.Count;
                        else aggH += batch.Aggregates.Count;
                    }
                }
            }
            var (verified, verifyDetail) = await VerifyCoreAsync(ct);
            await UpdateRunAsync(runId, verified ? "Completed" : "Failed", verified ? null : verifyDetail, ct);
            if (!verified)
            {
                await TruncateTargetAsync(ct);
                await UpdateRunAsync(runId, "RolledBack", verifyDetail + "，已清理目标库", ct);
            }
            return new HistoryMigrationReport(runId, verified ? "Completed" : "RolledBack", preview.Fingerprint, raw, agg5, aggH, verified,
                verified ? null : verifyDetail + "，已清理目标库");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            try { await TruncateTargetAsync(default); await UpdateRunAsync(runId, "RolledBack", ex.Message, default); } catch { }
            return new HistoryMigrationReport(runId, "RolledBack", preview.Fingerprint, raw, agg5, aggH, false, ex.Message);
        }
    }

    public async Task<HistoryMigrationReport> VerifyAsync(string runId, CancellationToken ct = default)
    {
        var run = await GetRunAsync(runId, ct) ?? throw new InvalidOperationException("找不到迁移运行记录");
        var (verified, detail) = await VerifyCoreAsync(ct);
        return new HistoryMigrationReport(runId, verified ? "Verified" : "Mismatch", run.Fingerprint, 0, 0, 0, verified,
            verified ? null : "源历史与目标历史不一致：" + detail);
    }

    public async Task RollbackAsync(string runId, CancellationToken ct = default)
    {
        var run = await GetRunAsync(runId, ct) ?? throw new InvalidOperationException("找不到迁移运行记录");
        if (run.Status == "Completed") throw new InvalidOperationException("已完成迁移的运行需先由 DBA 确认目标库无业务写入，再手工切换；工具不自动清除已验收数据");
        await TruncateTargetAsync(ct);
        await UpdateRunAsync(runId, "RolledBack", "人工回滚", ct);
    }

    private async Task<(bool Ok, string Detail)> VerifyCoreAsync(CancellationToken ct)
    {
        var source = await ScanSourceAsync(ct);
        await using var connection = new NpgsqlConnection(_targetConnection);
        await connection.OpenAsync(ct);
        var targetRaw = await TargetCountAsync(connection, "HistoryValue", ct);
        var target5 = await TargetCountAsync(connection, "Agg5Min", ct);
        var targetH = await TargetCountAsync(connection, "AggHour", ct);
        if (source.Raw != targetRaw || source.Agg5 != target5 || source.AggH != targetH)
            return (false, $"行数不一致 源 raw={source.Raw}/agg5={source.Agg5}/aggh={source.AggH} 目标 raw={targetRaw}/agg5={target5}/aggh={targetH}");
        var targetHash = await TargetHashAsync(connection, ct);
        var ok = source.RawHash == targetHash.Raw && source.Agg5Hash == targetHash.Agg5 && source.AggHHash == targetHash.AggH;
        return (ok, ok ? "" : $"内容摘要不一致 源 raw={source.RawHash:X16}/agg5={source.Agg5Hash:X16}/aggh={source.AggHHash:X16} 目标 raw={targetHash.Raw:X16}/agg5={targetHash.Agg5:X16}/aggh={targetHash.AggH:X16}");
    }

    private static async Task<long> TargetCountAsync(NpgsqlConnection connection, string table, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand($"SELECT count(*) FROM \"{table}\"", connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync(ct));
    }

    private static async Task<(ulong Raw, ulong Agg5, ulong AggH)> TargetHashAsync(NpgsqlConnection connection, CancellationToken ct)
    {
        ulong raw = 0, a5 = 0, ah = 0;
        await using (var command = new NpgsqlCommand("""SELECT "TagId","Ts","Value","Quality","Text","Simulated" FROM "HistoryValue" ORDER BY "TagId","Ts" """, connection))
        await using (var reader = await command.ExecuteReaderAsync(ct))
            while (await reader.ReadAsync(ct))
                raw = unchecked(raw + RowHash($"R:{reader.GetInt32(0)}:{reader.GetInt64(1)}:{reader.GetDouble(2).ToString("R", CultureInfo.InvariantCulture)}:{reader.GetInt32(3)}:{(reader.GetBoolean(5) ? 1 : 0)}:{(reader.IsDBNull(4) ? "" : reader.GetString(4))}"));
        foreach (var (table, hour) in new[] { ("Agg5Min", false), ("AggHour", true) })
        {
            await using var command = new NpgsqlCommand($"""
                SELECT "TagId","Ts","Avg","Min","Max","Count","BadCount","SimulatedCount" FROM "{table}" ORDER BY "TagId","Ts"
                """, connection);
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var text = $"{(hour ? "H" : "M")}:{reader.GetInt32(0)}:{reader.GetInt64(1)}:{reader.GetDouble(2).ToString("R", CultureInfo.InvariantCulture)}:{reader.GetDouble(3).ToString("R", CultureInfo.InvariantCulture)}:{reader.GetDouble(4).ToString("R", CultureInfo.InvariantCulture)}:{reader.GetInt32(5)}:{reader.GetInt32(6)}:{reader.GetInt32(7)}";
                if (hour) ah = unchecked(ah + RowHash(text)); else a5 = unchecked(a5 + RowHash(text));
            }
        }
        return (raw, a5, ah);
    }

    private async Task<SourceScan> ScanSourceAsync(CancellationToken ct)
    {
        var scan = new SourceScan();
        foreach (var (kind, path) in EnumerateShards())
        {
            ct.ThrowIfCancellationRequested();
            var regex = kind == "raw" ? new System.Text.RegularExpressions.Regex(@"^raw_(\d{6})\.db$") : new System.Text.RegularExpressions.Regex(@"^agg_(\d{4})\.db$");
            if (!regex.IsMatch(Path.GetFileName(path))) continue;
            var tables = kind == "raw" ? ["HistoryValue"] : new[] { "Agg5Min", "AggHour" };
            var definitions = tables.Select(name => new SourceTable(name, kind == "raw" ? "raw" : name, name == "HistoryValue" ? "raw" : name == "Agg5Min" ? "agg5" : "aggh")).ToArray();
            scan.Shards.Add(new SourceShard(kind, path, definitions));
            await using var connection = new SqliteConnection($"Data Source={path};Mode=ReadOnly;Pooling=False");
            await connection.OpenAsync(ct);
            foreach (var table in definitions)
            {
                if (!await TableExistsAsync(connection, table.Name, ct)) continue;
                await using var command = connection.CreateCommand();
                command.CommandText = table.Name == "HistoryValue"
                    ? """SELECT "TagId","Ts","Value","Quality","Text","Simulated" FROM "HistoryValue" ORDER BY "TagId","Ts" """
                    : $"""SELECT "TagId","Ts","Avg","Min","Max","Count","BadCount","SimulatedCount" FROM "{table.Name}" ORDER BY "TagId","Ts" """;
                await using var reader = await command.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                {
                    if (table.Name == "HistoryValue")
                    {
                        scan.Raw++;
                        scan.RawHash = unchecked(scan.RawHash + RowHash($"R:{reader.GetInt32(0)}:{reader.GetInt64(1)}:{reader.GetDouble(2).ToString("R", CultureInfo.InvariantCulture)}:{reader.GetInt32(3)}:{(reader.GetBoolean(5) ? 1 : 0)}:{(reader.IsDBNull(4) ? "" : reader.GetString(4))}"));
                    }
                    else
                    {
                        var text = $"{(table.Name == "AggHour" ? "H" : "M")}:{reader.GetInt32(0)}:{reader.GetInt64(1)}:{reader.GetDouble(2).ToString("R", CultureInfo.InvariantCulture)}:{reader.GetDouble(3).ToString("R", CultureInfo.InvariantCulture)}:{reader.GetDouble(4).ToString("R", CultureInfo.InvariantCulture)}:{reader.GetInt32(5)}:{reader.GetInt32(6)}:{reader.GetInt32(7)}";
                        if (table.Name == "AggHour") { scan.AggH++; scan.AggHHash = unchecked(scan.AggHHash + RowHash(text)); }
                        else { scan.Agg5++; scan.Agg5Hash = unchecked(scan.Agg5Hash + RowHash(text)); }
                    }
                }
            }
        }
        return scan;
    }

    public sealed record SourceTable(string Name, string Kind, string Group);
    public sealed record SourceShard(string Kind, string Path, IReadOnlyList<SourceTable> Tables);
    private sealed class SourceScan
    {
        public List<SourceShard> Shards { get; } = [];
        public long Raw, Agg5, AggH;
        public ulong RawHash, Agg5Hash, AggHHash;
        public ulong Hash => unchecked(RawHash + Agg5Hash + AggHHash);
    }

    private IEnumerable<(string Kind, string Path)> EnumerateShards()
    {
        if (!Directory.Exists(_sourceRoot)) return [];
        return Directory.EnumerateFiles(_sourceRoot, "*.db").OrderBy(x => x, StringComparer.Ordinal)
            .Select(path => (Path.GetFileName(path).StartsWith("raw_", StringComparison.Ordinal) ? "raw" : "agg", path));
    }

    private static string Fingerprint(SourceScan scan) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        $"{scan.Raw}:{scan.Agg5}:{scan.AggH}:{scan.Hash}")));

    private static ulong RowHash(string canonical)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        return BitConverter.ToUInt64(bytes, 0);
    }

    private async Task<long> CountTargetAsync(CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(_targetConnection);
        await connection.OpenAsync(ct);
        return await TargetCountAsync(connection, "HistoryValue", ct) + await TargetCountAsync(connection, "Agg5Min", ct) + await TargetCountAsync(connection, "AggHour", ct);
    }

    private async Task EnsureRunTablesAsync(CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(_targetConnection);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand("""
            CREATE TABLE IF NOT EXISTS "HistoryMigrationRun" (
                "RunId" text PRIMARY KEY, "SourceRoot" text NOT NULL, "Fingerprint" text NOT NULL, "Status" text NOT NULL,
                "StartedAt" bigint NOT NULL, "FinishedAt" bigint NULL, "Error" text NULL);
            CREATE TABLE IF NOT EXISTS "HistoryMigrationProgress" (
                "RunId" text NOT NULL, "Shard" text NOT NULL, "TableName" text NOT NULL, "LastTagId" integer NOT NULL,
                "LastTs" bigint NOT NULL, "Completed" boolean NOT NULL, "UpdatedAt" bigint NOT NULL,
                PRIMARY KEY ("RunId", "Shard", "TableName"));
            """, connection);
        await command.ExecuteNonQueryAsync(ct);
    }

    private async Task<(string Status, string Fingerprint)?> GetRunAsync(string runId, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(_targetConnection);
        await connection.OpenAsync(ct);
        try
        {
            await using var command = new NpgsqlCommand("""SELECT "Status","Fingerprint" FROM "HistoryMigrationRun" WHERE "RunId"=@id""", connection);
            command.Parameters.AddWithValue("id", runId);
            await using var reader = await command.ExecuteReaderAsync(ct);
            return await reader.ReadAsync(ct) ? (reader.GetString(0), reader.GetString(1)) : null;
        }
        catch (PostgresException ex) when (ex.SqlState == "42P01") { return null; }
    }

    private async Task<(int LastTagId, long LastTs, bool Completed)> GetProgressAsync(string runId, string shard, string table, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(_targetConnection);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand("""
            SELECT "LastTagId","LastTs","Completed" FROM "HistoryMigrationProgress" WHERE "RunId"=@r AND "Shard"=@s AND "TableName"=@t
            """, connection);
        command.Parameters.AddWithValue("r", runId); command.Parameters.AddWithValue("s", Path.GetFileName(shard)); command.Parameters.AddWithValue("t", table);
        await using var reader = await command.ExecuteReaderAsync(ct);
        // 历史 TagId 均为正整数；用 0/0 作初始游标，避免 SQLite 参数把 Int32.MinValue/long.MinValue 当成特殊默认值。
        return await reader.ReadAsync(ct) ? (reader.GetInt32(0), reader.GetInt64(1), reader.GetBoolean(2)) : (0, 0L, false);
    }

    private async Task SaveProgressAsync(string runId, string shard, string table, int tag, long ts, bool completed, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(_targetConnection);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand("""
            INSERT INTO "HistoryMigrationProgress" ("RunId","Shard","TableName","LastTagId","LastTs","Completed","UpdatedAt")
            VALUES (@r,@s,@t,@tag,@ts,@done,@at)
            ON CONFLICT ("RunId","Shard","TableName") DO UPDATE SET "LastTagId"=excluded."LastTagId","LastTs"=excluded."LastTs",
                "Completed"=excluded."Completed","UpdatedAt"=excluded."UpdatedAt"
            """, connection);
        command.Parameters.AddWithValue("r", runId); command.Parameters.AddWithValue("s", Path.GetFileName(shard)); command.Parameters.AddWithValue("t", table);
        command.Parameters.AddWithValue("tag", tag); command.Parameters.AddWithValue("ts", ts); command.Parameters.AddWithValue("done", completed);
        command.Parameters.AddWithValue("at", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task<bool> TableExistsAsync(SqliteConnection connection, string table, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name=$name";
        command.Parameters.AddWithValue("$name", table);
        return await command.ExecuteScalarAsync(ct) is not null;
    }

    private sealed record Batch(List<HistoryValue> Rows, List<AggregateValue> Aggregates, bool Exhausted);

    private static async Task<Batch> ReadSqliteBatchAsync(string path, SourceTable table, int afterTag, long afterTs, CancellationToken ct)
    {
        await using var connection = new SqliteConnection($"Data Source={path};Mode=ReadOnly;Pooling=False");
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        var rows = new List<HistoryValue>();
        var aggregates = new List<AggregateValue>();
        if (table.Name == "HistoryValue")
        {
            command.CommandText = """
                SELECT "TagId","Ts","Value","Quality","Text","Simulated" FROM "HistoryValue"
                WHERE "TagId" > $tag OR ("TagId" = $tag AND "Ts" > $ts) ORDER BY "TagId","Ts" LIMIT 5001
                """;
            command.Parameters.AddWithValue("$tag", afterTag); command.Parameters.AddWithValue("$ts", afterTs);
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                rows.Add(new HistoryValue(reader.GetInt32(0), reader.GetInt64(1), reader.GetDouble(2), (Core.Enums.TagQuality)reader.GetInt32(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4), reader.GetBoolean(5)));
            var exhausted = rows.Count <= 5000;
            if (!exhausted) rows.RemoveAt(5000);
            return new Batch(rows, [], exhausted);
        }
        command.CommandText = $"""
            SELECT "TagId","Ts","Avg","Min","Max","Count","BadCount","SimulatedCount" FROM "{table.Name}"
            WHERE ("TagId", "Ts") > ($tag, $ts) ORDER BY "TagId","Ts" LIMIT 5001
            """;
        command.Parameters.AddWithValue("$tag", afterTag); command.Parameters.AddWithValue("$ts", afterTs);
        await using (var reader = await command.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
                aggregates.Add(new AggregateValue(reader.GetInt32(0), reader.GetInt64(1), reader.GetDouble(2), reader.GetDouble(3), reader.GetDouble(4),
                    reader.GetInt32(5), reader.GetInt32(6), reader.GetInt32(7)));
        }
        var aggDone = aggregates.Count <= 5000;
        if (!aggDone) aggregates.RemoveAt(5000);
        return new Batch([], aggregates, aggDone);
    }

    private async Task TruncateTargetAsync(CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(_targetConnection);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand("""
            TRUNCATE TABLE "HistoryValue", "Agg5Min", "AggHour", "PendingAggregation", "AggregateState", "HistoryAppliedBatch"
            """, connection);
        await command.ExecuteNonQueryAsync(ct);
    }

    private async Task UpdateRunAsync(string runId, string status, string? error, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(_targetConnection);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand("""
            UPDATE "HistoryMigrationRun" SET "Status"=@status,"FinishedAt"=@at,"Error"=@error WHERE "RunId"=@id
            """, connection);
        command.Parameters.AddWithValue("status", status); command.Parameters.AddWithValue("at", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("error", (object?)error ?? DBNull.Value); command.Parameters.AddWithValue("id", runId);
        await command.ExecuteNonQueryAsync(ct);
    }
}
