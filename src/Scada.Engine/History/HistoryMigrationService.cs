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

/// <summary>迁移预检的单项检查：Status 为 pass / warn / fail。</summary>
public sealed record HistoryMigrationCheck(string Code, string Status, string Detail);

/// <summary>
/// SQLite → PostgreSQL 迁移预检结果：源可读性/指纹、目标服务器版本与权限、目标是否为空、源 WAL 状态与容量估算。
/// CanStart=false 时 MigrateAsync 一定拒绝开始（与 PreviewAsync 的目标非空拒绝一致）。
/// </summary>
public sealed record HistoryMigrationPreflight(
    string SourceRoot,
    string TargetDatabase,
    string TargetServerVersion,
    int TargetServerMajor,
    bool ServerVersionSupported,
    int RawShards,
    int AggregateShards,
    long RawRows,
    long Agg5MinRows,
    long AggHourRows,
    long TargetRows,
    bool TargetEmpty,
    string Fingerprint,
    long SourceBytes,
    long EstimatedTargetBytes,
    int ActiveWalShards,
    IReadOnlyList<HistoryMigrationCheck> Checks,
    bool CanStart);

public sealed record HistoryMigrationReport(string RunId, string Status, string Fingerprint, long RawRows, long Agg5MinRows,
    long AggHourRows, bool Verified, string? Error = null,
    string? ServerVersion = null, int? ServerMajor = null, long? SourceRows = null, long? TargetRows = null,
    long DurationMs = 0, bool Resumed = false, string? SourceRoot = null, string? TargetDatabase = null,
    DateTimeOffset? StartedAtUtc = null, DateTimeOffset? FinishedAtUtc = null);

/// <summary>
/// SQLite 历史文件 → PostgreSQL 后端迁移工具（生产演练用）。只读源库，目标库必须为空（防止覆盖已有历史）；
/// 支持预检、预览、可恢复的游标批次（--resume）、独立校验与显式回滚。源库始终保留，不做“复制数据库文件”式迁移。
/// 迁移完成并通过 verify 后可经 CreateEvidence 写入 sqlite-migration 生产准入证据。
/// </summary>
public sealed class HistoryMigrationService
{
    /// <summary>PostgreSQL 分区表/归档/备份实现使用 pg_partition_tree(12+)、DROP DATABASE ... WITH (FORCE)(13+)，要求 14+；当前充分验证主版本为 16。</summary>
    public const int MinimumSupportedMajor = 14;
    public const int ValidatedMajor = 16;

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
        return await BuildPreviewAsync(source, ct);
    }

    private async Task<HistoryMigrationPreview> BuildPreviewAsync(SourceScan source, CancellationToken ct)
    {
        var targetRows = await CountTargetAsync(ct);
        var fingerprint = Fingerprint(source);
        return new HistoryMigrationPreview(_sourceRoot, fingerprint, source.Shards.Count(x => x.Kind == "raw"),
            source.Shards.Count(x => x.Kind != "raw"), source.Raw, source.Agg5, source.AggH, targetRows, targetRows == 0,
            targetRows == 0 ? null : "目标库已有历史数据；迁移工具只允许迁入空目标库");
    }

    /// <summary>
    /// 迁移前预检（只读）：源目录/分片可读性、WAL 活跃告警、源指纹、容量估算、目标服务器版本与建表权限、目标是否为空。
    /// 任何 fail 都会令 CanStart=false；warn 表示可继续但需现场确认。CLI `preflight` 输出本结果并可写 --report。
    /// </summary>
    public async Task<HistoryMigrationPreflight> PreflightAsync(CancellationToken ct = default)
    {
        var checks = new List<HistoryMigrationCheck>();
        var rawShards = 0;
        var aggShards = 0;
        long sourceBytes = 0;
        var activeWal = 0;
        var sourceExists = Directory.Exists(_sourceRoot);
        if (!sourceExists)
        {
            checks.Add(new("source-present", "fail", $"源历史目录不存在：{_sourceRoot}"));
        }
        else
        {
            foreach (var (kind, path) in EnumerateKnownShards())
            {
                if (kind == "raw") rawShards++; else aggShards++;
                var file = new FileInfo(path);
                sourceBytes += file.Length;
                var wal = new FileInfo(path + "-wal");
                if (wal.Exists && wal.Length > 0) activeWal++;
            }
            checks.Add(rawShards + aggShards > 0
                ? new("source-present", "pass", $"发现 {rawShards} 个原始月库、{aggShards} 个聚合年库，共 {sourceBytes} 字节")
                : new("source-present", "fail", "源目录没有符合 raw_YYYYMM.db / agg_YYYY.db 命名的历史库分片"));
            checks.Add(activeWal > 0
                ? new("source-quiesced", "warn", $"发现 {activeWal} 个非空 -wal 文件：源库可能仍有写入；请在停机或停止历史写入并完成 checkpoint 后迁移，否则末尾校验会因源变化失败并回滚")
                : new("source-quiesced", "pass", "未发现活跃的 -wal 文件；迁移期间仍须保持源历史库只读"));
        }

        SourceScan? source = null;
        if (sourceExists)
        {
            try
            {
                source = await ScanSourceAsync(ct);
                checks.Add(new("source-readable", "pass",
                    $"源历史可读：原始 {source.Raw} 行、5 分钟聚合 {source.Agg5} 行、小时聚合 {source.AggH} 行；指纹 {Fingerprint(source)}"));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                checks.Add(new("source-readable", "fail", "读取源 SQLite 历史失败：" + ex.Message));
            }
        }

        var connected = false;
        var targetRows = 0L;
        var targetEmpty = false;
        var serverVersion = "";
        var serverMajor = 0;
        var database = "";
        var serverSupported = false;
        try
        {
            var info = await ReadTargetInfoAsync(ct);
            connected = true;
            serverVersion = info.Version;
            serverMajor = info.Major;
            database = info.Database;
            serverSupported = serverMajor >= MinimumSupportedMajor;
            checks.Add(new("target-connect", "pass", $"目标 PostgreSQL {info.Version} 数据库 {info.Database} 可连接"));
            checks.Add(serverSupported
                ? new("target-server-version", serverMajor == ValidatedMajor ? "pass" : "warn",
                    serverMajor == ValidatedMajor
                        ? $"PostgreSQL {info.Version} 属当前已验证主版本 {ValidatedMajor}"
                        : $"PostgreSQL {info.Version} 满足最低版本 {MinimumSupportedMajor}，但当前只对主版本 {ValidatedMajor} 做过完整验证；其它主版本须另行完成迁移/双写/容量演练")
                : new("target-server-version", "fail", $"PostgreSQL {info.Version} 低于最低支持主版本 {MinimumSupportedMajor}"));
            var canCreate = await HasSchemaCreatePrivilegeAsync(ct);
            checks.Add(canCreate
                ? new("target-privileges", "pass", "当前账号拥有目标 schema 的 CREATE 权限（迁移需自动建月分区）")
                : new("target-privileges", "fail", "当前账号缺少目标 schema 的 CREATE 权限，无法自动建分区；请授予建表权限或改用具备权限的迁移账号"));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            checks.Add(new("target-connect", "fail", "连接目标 PostgreSQL 失败：" + ex.Message));
        }

        if (connected)
        {
            try
            {
                targetRows = await CountTargetAsync(ct);
                targetEmpty = targetRows == 0;
                checks.Add(targetEmpty
                    ? new("target-empty", "pass", "目标历史表为空，可迁入")
                    : new("target-empty", "fail", $"目标库已有 {targetRows} 行历史数据；迁移工具只允许迁入空目标库，拒绝覆盖"));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                checks.Add(new("target-empty", "fail", "读取目标历史表行数失败：" + ex.Message));
            }
        }

        var fingerprint = source is null ? "" : Fingerprint(source);
        var estimated = sourceBytes * 2;
        if (source is not null)
            checks.Add(new("target-space-plan", "pass",
                $"源库 {sourceBytes} 字节；按 2× 估算目标在线数据约 {estimated} 字节（含索引/分区/TOAST，实际以固定机标定为准），另需 WAL/备份/恢复临时空间"));

        var canStart = source is not null && connected && serverSupported && targetEmpty && rawShards + aggShards > 0 &&
                       checks.All(c => c.Status != "fail");
        return new HistoryMigrationPreflight(_sourceRoot, database, serverVersion, serverMajor, serverSupported,
            rawShards, aggShards, source?.Raw ?? 0, source?.Agg5 ?? 0, source?.AggH ?? 0, targetRows, targetEmpty,
            fingerprint, sourceBytes, estimated, activeWal, checks, canStart);
    }

    public async Task<HistoryMigrationReport> MigrateAsync(string runId, bool resume = false, CancellationToken ct = default, Action<string>? progress = null)
    {
        if (string.IsNullOrWhiteSpace(runId) || runId.Length > 80 || runId.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_')))
            throw new ArgumentException("runId 须为 1～80 位字母、数字、- 或 _");
        var sourceScan = await ScanSourceAsync(ct);
        var preview = await BuildPreviewAsync(sourceScan, ct);
        var sourceRows = sourceScan.Raw + sourceScan.Agg5 + sourceScan.AggH;
        var startedAt = DateTimeOffset.UtcNow;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        progress?.Invoke($"run={runId} 源分片={sourceScan.Shards.Count} 源行={sourceRows} 目标空={preview.TargetEmpty} resume={resume}");
        await EnsureRunTablesAsync(ct);
        var existing = await GetRunAsync(runId, ct);
        var resumed = existing is not null;
        if (existing is not null)
        {
            if (!resume) throw new InvalidOperationException("该 runId 已存在；断点恢复须显式传 --resume");
            if (existing.Value.Fingerprint != preview.Fingerprint) throw new InvalidOperationException("源库指纹已变化，拒绝用旧运行断点恢复");
            if (existing.Value.Status == "RolledBack")
                throw new InvalidOperationException("该运行已回滚/因校验不一致清理目标库，不能断点恢复；请使用新的 --run-id 重新开始");
            if (existing.Value.Status == "Completed")
            {
                var (okCompleted, detailCompleted) = await VerifyCoreAsync(ct);
                return await BuildReportAsync(runId, okCompleted ? "Completed" : "Mismatch", preview.Fingerprint, 0, 0, 0,
                    okCompleted, okCompleted ? null : detailCompleted, startedAt, watch, true, sourceRows, ct);
            }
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
            insert.Parameters.AddWithValue("at", startedAt.ToUnixTimeMilliseconds());
            await insert.ExecuteNonQueryAsync(ct);
        }

        long raw = 0, agg5 = 0, aggH = 0;
        try
        {
            foreach (var shard in sourceScan.Shards)
            {
                foreach (var table in shard.Tables)
                {
                    var reportedTable = false;
                    for (var pass = 0; pass < 5; pass++)
                    {
                        var cursor = await GetProgressAsync(runId, shard.Path, table.Name, ct);
                        if (cursor.Completed) break;
                        if (!reportedTable)
                        {
                            progress?.Invoke($"{Path.GetFileName(shard.Path)}/{table.Name} 从 TagId={cursor.LastTagId},Ts={cursor.LastTs} 继续");
                            reportedTable = true;
                        }
                        var batch = await ReadSqliteBatchAsync(shard.Path, table, cursor.LastTagId, cursor.LastTs, ct);
                        if (batch.Rows.Count == 0 && batch.Aggregates.Count == 0)
                        {
                            await SaveProgressAsync(runId, shard.Path, table.Name, cursor.LastTagId, cursor.LastTs, true, ct);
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
                        progress?.Invoke($"{Path.GetFileName(shard.Path)}/{table.Name} 批次 {(batch.Rows.Count > 0 ? batch.Rows.Count : batch.Aggregates.Count)} 行；本次累计 raw={raw} agg5={agg5} aggH={aggH}");
                    }
                }
            }
            var (verified, verifyDetail) = await VerifyCoreAsync(ct);
            progress?.Invoke($"校验结果 verified={verified}{(string.IsNullOrEmpty(verifyDetail) ? "" : "：" + verifyDetail)}");
            await UpdateRunAsync(runId, verified ? "Completed" : "Failed", verified ? null : verifyDetail, ct);
            if (!verified)
            {
                await TruncateTargetAsync(ct);
                await UpdateRunAsync(runId, "RolledBack", verifyDetail + "，已清理目标库", ct);
            }
            return await BuildReportAsync(runId, verified ? "Completed" : "RolledBack", preview.Fingerprint, raw, agg5, aggH, verified,
                verified ? null : verifyDetail + "，已清理目标库", startedAt, watch, resumed, sourceRows, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // 保留已写入数据与游标进度：进程/数据库故障后可用 --resume 继续；需要清理时显式 rollback。
            try { await UpdateRunAsync(runId, "Failed", ex.Message, default); } catch { }
            return await BuildReportAsync(runId, "Failed", preview.Fingerprint, raw, agg5, aggH, false,
                ex.Message + "；已保留进度与目标数据，可用 --resume 继续或 rollback 清理", startedAt, watch, resumed, sourceRows, ct);
        }
    }

    public async Task<HistoryMigrationReport> VerifyAsync(string runId, CancellationToken ct = default)
    {
        var run = await GetRunAsync(runId, ct) ?? throw new InvalidOperationException("找不到迁移运行记录");
        var (verified, detail) = await VerifyCoreAsync(ct);
        var sourceRows = 0L;
        try
        {
            var source = await ScanSourceAsync(ct);
            sourceRows = source.Raw + source.Agg5 + source.AggH;
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { detail = (string.IsNullOrEmpty(detail) ? "" : detail + "；") + "读取源失败：" + ex.Message; }
        var startedAt = DateTimeOffset.FromUnixTimeMilliseconds(run.StartedAt);
        var finishedAt = run.FinishedAt is long finished ? DateTimeOffset.FromUnixTimeMilliseconds(finished) : DateTimeOffset.UtcNow;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        return await BuildReportAsync(runId, verified ? "Verified" : "Mismatch", run.Fingerprint, 0, 0, 0, verified,
            verified ? null : "源历史与目标历史不一致：" + detail, startedAt, watch, false, sourceRows, ct, finishedAt);
    }

    public async Task RollbackAsync(string runId, CancellationToken ct = default)
    {
        var run = await GetRunAsync(runId, ct) ?? throw new InvalidOperationException("找不到迁移运行记录");
        if (run.Status == "Completed") throw new InvalidOperationException("已完成迁移的运行需先由 DBA 确认目标库无业务写入，再手工切换；工具不自动清除已验收数据");
        await TruncateTargetAsync(ct);
        await UpdateRunAsync(runId, "RolledBack", "人工回滚", ct);
    }

    /// <summary>把已通过 verify 的迁移报告转换为 sqlite-migration 准入证据；未完成/校验失败的报告写 ok=false 供审计。</summary>
    public PostgresAdmissionEvidence CreateEvidence(HistoryMigrationReport report, DateTimeOffset? now = null)
    {
        var finished = report.FinishedAtUtc ?? now ?? DateTimeOffset.UtcNow;
        var started = report.StartedAtUtc ?? finished.AddSeconds(-Math.Max(0.001, report.DurationMs / 1000d));
        if (started > finished) started = finished;
        var accepted = report.Status is "Completed" or "Verified";
        var ok = accepted && report.Verified;
        var sourceRows = report.SourceRows ?? report.RawRows + report.Agg5MinRows + report.AggHourRows;
        var targetRows = report.TargetRows ?? 0;
        var metrics = new Dictionary<string, double>
        {
            ["sourceRows"] = sourceRows,
            ["targetRows"] = targetRows,
            ["mismatchCount"] = ok && sourceRows == targetRows ? 0 : 1,
            ["durationSeconds"] = Math.Max(0.001, report.DurationMs / 1000d)
        };
        var facts = new Dictionary<string, string>
        {
            ["backend"] = PostgresProductionReadiness.ProviderId,
            ["status"] = accepted ? "Completed" : report.Status,
            ["verified"] = report.Verified ? "true" : "false",
            ["runId"] = report.RunId,
            ["fingerprint"] = report.Fingerprint,
            ["resumed"] = report.Resumed ? "true" : "false",
            ["sourceRoot"] = report.SourceRoot ?? _sourceRoot,
            ["serverVersion"] = report.ServerVersion ?? ""
        };
        var problems = new List<string>();
        if (!ok) problems.Add(report.Error ?? "migration-not-verified");
        return new PostgresAdmissionEvidence(
            PostgresProductionReadiness.EvidenceSchemaVersion,
            PostgresProductionReadiness.GateMigration,
            PostgresProductionReadiness.ProviderId,
            report.ServerMajor ?? 0,
            report.ServerVersion ?? "",
            ok,
            started,
            finished,
            metrics,
            facts,
            problems);
    }

    private async Task<HistoryMigrationReport> BuildReportAsync(string runId, string status, string fingerprint, long raw, long agg5,
        long aggH, bool verified, string? error, DateTimeOffset startedAt, System.Diagnostics.Stopwatch watch, bool resumed,
        long sourceRows, CancellationToken ct, DateTimeOffset? finishedAt = null)
    {
        int? major = null;
        string? version = null, database = null;
        try
        {
            var info = await ReadTargetInfoAsync(ct);
            major = info.Major; version = info.Version; database = info.Database;
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { /* 报告仍可生成，缺少服务器信息时证据不会通过门禁 */ }
        long? targetRows = null;
        try { targetRows = await CountTargetAsync(ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { }
        var finished = finishedAt ?? DateTimeOffset.UtcNow;
        var duration = Math.Max(0, (long)(finished - startedAt).TotalMilliseconds);
        return new HistoryMigrationReport(runId, status, fingerprint, raw, agg5, aggH, verified, error,
            version, major, sourceRows > 0 ? sourceRows : null, targetRows, duration, resumed, _sourceRoot, database,
            startedAt, finished);
    }

    private async Task<(int Major, string Version, string Database)> ReadTargetInfoAsync(CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(_targetConnection);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand(
            "SELECT current_setting('server_version_num')::int, current_setting('server_version'), current_database()", connection);
        await using var reader = await command.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        return (reader.GetInt32(0) / 10000, reader.GetString(1), reader.GetString(2));
    }

    private async Task<bool> HasSchemaCreatePrivilegeAsync(CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(_targetConnection);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand("SELECT COALESCE(has_schema_privilege(current_schema()::text, 'CREATE'), false)", connection);
        return (bool)(await command.ExecuteScalarAsync(ct) ?? false);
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

    private IEnumerable<(string Kind, string Path)> EnumerateKnownShards()
    {
        var rawRegex = new System.Text.RegularExpressions.Regex(@"^raw_(\d{6})\.db$");
        var aggRegex = new System.Text.RegularExpressions.Regex(@"^agg_(\d{4})\.db$");
        foreach (var (kind, path) in EnumerateShards())
        {
            var name = Path.GetFileName(path);
            if (kind == "raw" ? rawRegex.IsMatch(name) : aggRegex.IsMatch(name)) yield return (kind, path);
        }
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

    private async Task<(string Status, string Fingerprint, long StartedAt, long? FinishedAt)?> GetRunAsync(string runId, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(_targetConnection);
        await connection.OpenAsync(ct);
        try
        {
            await using var command = new NpgsqlCommand("""SELECT "Status","Fingerprint","StartedAt","FinishedAt" FROM "HistoryMigrationRun" WHERE "RunId"=@id""", connection);
            command.Parameters.AddWithValue("id", runId);
            await using var reader = await command.ExecuteReaderAsync(ct);
            return await reader.ReadAsync(ct)
                ? (reader.GetString(0), reader.GetString(1), reader.GetInt64(2), reader.IsDBNull(3) ? null : reader.GetInt64(3))
                : null;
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
