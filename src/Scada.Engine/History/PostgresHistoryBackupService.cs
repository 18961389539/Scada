using System.Data;
using System.IO.Compression;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Scada.Core.Models;
using Scada.Engine.Maintenance;
using Scada.Core.Options;

namespace Scada.Engine.History;

/// <summary>
/// PostgreSQL 历史库逻辑备份/校验/恢复与恢复演练：
/// - 备份文件 .pgbak 是自描述 ZIP：manifest.json + 各表经压缩的 COPY BINARY 载荷 + 载荷 SHA-256 与行数；
/// - 独立 <c>.sha256</c> 校验和文件用于识别整包被替换/损坏；
/// - 恢复只接受全新数据库（或显式 overwrite），恢复后逐表复核行数与载荷 SHA-256；
/// - 恢复演练自动创建临时数据库、恢复、复核并删除临时库；
/// - state.json 记录最近一次成功备份、校验与演练时间，用于 UI/健康告警判断备份过期。
/// </summary>
public sealed class PostgresHistoryBackupService
{
    public const string BackupSuffix = ".pgbak";
    public const string SidecarSuffix = ".sha256";
    public const string StateFileName = "state.json";
    public const int FormatVersion = 1;

    private readonly string _connectionString;
    private readonly ScadaSettings _settings;
    private readonly ILogger _logger;
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _stateLock = new();
    private PostgresHistoryMaintenanceState _state;

    public string BackupRoot { get; }

    public PostgresHistoryBackupService(string connectionString, ScadaSettings settings, ILogger? logger = null, Func<DateTimeOffset>? clock = null)
    {
        if (string.IsNullOrWhiteSpace(connectionString)) throw new ArgumentException("PostgreSQL 连接字符串不能为空", nameof(connectionString));
        _connectionString = connectionString;
        _settings = settings;
        _logger = logger ?? NullLogger.Instance;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        BackupRoot = Path.Combine(_settings.BackupRoot, "postgresql-history");
        _state = LoadState();
    }

    public PostgresHistoryMaintenanceState State
    {
        get { lock (_stateLock) return _state; }
    }

    private string StatePath => Path.Combine(BackupRoot, StateFileName);

    private PostgresHistoryMaintenanceState LoadState()
    {
        try
        {
            if (!File.Exists(StatePath)) return new PostgresHistoryMaintenanceState();
            return JsonSerializer.Deserialize<PostgresHistoryMaintenanceState>(File.ReadAllText(StatePath), PostgresHistoryPackage.Json)
                ?? new PostgresHistoryMaintenanceState();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "读取 PostgreSQL 历史备份状态失败");
            return new PostgresHistoryMaintenanceState();
        }
    }

    private void UpdateState(Func<PostgresHistoryMaintenanceState, PostgresHistoryMaintenanceState> update)
    {
        lock (_stateLock)
        {
            _state = update(_state);
            try
            {
                Directory.CreateDirectory(BackupRoot);
                var temp = StatePath + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(_state, PostgresHistoryPackage.Json));
                File.Move(temp, StatePath, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "写入 PostgreSQL 历史备份状态失败");
            }
        }
    }

    private string ResolveBackupPath(string fileNameOrPath)
    {
        var path = Path.IsPathRooted(fileNameOrPath) ? fileNameOrPath : Path.Combine(BackupRoot, fileNameOrPath);
        var full = Path.GetFullPath(path);
        if (!string.Equals(Path.GetFileName(full), Path.GetFileName(fileNameOrPath), StringComparison.Ordinal)
            && Path.IsPathRooted(fileNameOrPath)) return full;
        var root = Path.GetFullPath(BackupRoot);
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase) && !Path.IsPathRooted(fileNameOrPath))
            throw new ArgumentException("备份文件名非法", nameof(fileNameOrPath));
        return full;
    }

    /// <summary>创建一次带校验的 PostgreSQL 历史库逻辑备份；targetDirectory 为空时写入默认备份目录并更新状态。</summary>
    public async Task<PostgresBackupResult> CreateBackupAsync(string? targetDirectory = null, string? prefix = null,
        bool updateState = true, CancellationToken ct = default)
    {
        var directory = targetDirectory ?? BackupRoot;
        Directory.CreateDirectory(directory);
        var now = _clock();
        var backupId = $"{prefix ?? "pg-history"}-{now.UtcDateTime:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid().ToString("N")[..6]}";
        var fileName = backupId + BackupSuffix;
        var finalPath = Path.Combine(directory, fileName);
        var tempPath = finalPath + ".tmp";
        var tables = new List<PostgresBackupTableResult>();
        string serverVersion;
        string? sourceDatabase;
        try
        {
            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.OpenAsync(ct);
            sourceDatabase = new NpgsqlConnectionStringBuilder(_connectionString).Database;
            serverVersion = connection.PostgreSqlVersion.ToString();
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
            await using (var readOnly = new NpgsqlCommand("SET TRANSACTION READ ONLY", connection, transaction))
                await readOnly.ExecuteNonQueryAsync(ct);
            await using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 64 * 1024, useAsync: true))
            await using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: false))
            {
                foreach (var def in PostgresHistorySchema.AllTables)
                {
                    ct.ThrowIfCancellationRequested();
                    var months = new List<string>();
                    if (def.Partitioned)
                    {
                        var partitions = await PostgresHistorySchema.ListPartitionsAsync(connection, transaction, def.Name, exactRows: false, ct);
                        months.AddRange(partitions.Select(p => $"{p.FromMonth.Year:0000}-{p.FromMonth.Month:00}").Distinct().OrderBy(x => x, StringComparer.Ordinal));
                    }
                    var export = await PostgresHistoryPackage.ExportTableToZipAsync(connection, transaction, def, zip,
                        PostgresHistoryPackage.CopyEntryName(def.Name), null, null, ct);
                    tables.Add(new PostgresBackupTableResult(def.Name, export.RowCount, export.PayloadBytes, export.Sha256, months));
                }
                var manifest = new PostgresHistoryBackupManifest(FormatVersion, backupId, "history-logical-backup", "postgresql",
                    now, sourceDatabase, serverVersion, tables.Sum(x => x.RowCount), tables);
                var manifestEntry = zip.CreateEntry(PostgresHistoryPackage.ManifestEntry, CompressionLevel.Optimal);
                await using var manifestStream = manifestEntry.Open();
                await JsonSerializer.SerializeAsync(manifestStream, manifest, PostgresHistoryPackage.Json, ct);
            }
            await transaction.CommitAsync(ct);
            File.Move(tempPath, finalPath, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            throw;
        }
        var sha = await PostgresHistoryPackage.ComputeFileSha256Async(finalPath, ct);
        await PostgresHistoryPackage.WriteAtomicTextAsync(finalPath + SidecarSuffix, sha, ct);
        var bytes = new FileInfo(finalPath).Length;
        // 备份任务在宣称成功前先做一次完整离线复核（整包哈希 + 表载荷哈希/行数 + COPY 结构）。
        var verify = await VerifyBackupCoreAsync(finalPath, ct);
        if (!verify.Ok)
        {
            var problems = string.Join("；", verify.Problems);
            UpdateState(s => s with
            {
                LastBackupVerifiedAt = _clock(), LastBackupVerifyOk = false, LastBackupVerifyError = problems
            });
            throw new InvalidDataException("PostgreSQL 历史备份自检失败：" + problems);
        }
        var finished = _clock();
        if (updateState)
        {
            UpdateState(s => s with
            {
                LastSuccessfulBackupAt = finished,
                LastBackupFileName = fileName,
                LastBackupSha256 = sha,
                LastBackupBytes = bytes,
                LastBackupTotalRows = tables.Sum(x => x.RowCount),
                LastBackupVerifiedAt = finished,
                LastBackupVerifyOk = true,
                LastBackupVerifyError = null
            });
        }
        _logger.LogInformation("PostgreSQL 历史库备份完成：{File}，{Rows} 行，{Bytes} 字节，SHA-256 {Sha}",
            fileName, tables.Sum(x => x.RowCount), bytes, sha);
        return new PostgresBackupResult(backupId, fileName, finalPath, sha, bytes, now, tables.Sum(x => x.RowCount), tables);
    }

    public async Task<PostgresBackupVerification> VerifyBackupAsync(string fileNameOrPath, bool updateState = true, CancellationToken ct = default)
    {
        var path = ResolveBackupPath(fileNameOrPath);
        var verification = await VerifyBackupCoreAsync(path, ct);
        if (updateState)
        {
            UpdateState(s => s with
            {
                LastBackupVerifiedAt = _clock(),
                LastBackupVerifyOk = verification.Ok,
                LastBackupVerifyError = verification.Ok ? null : string.Join("；", verification.Problems)
            });
        }
        return verification;
    }

    /// <summary>静态离线校验：供完整备份演练在解包目录里校验历史 .pgbak 文件，不访问源库。</summary>
    public static async Task<PostgresBackupVerification> VerifyFileAsync(string filePath, CancellationToken ct = default)
        => await VerifyBackupCoreAsync(Path.GetFullPath(filePath), ct);

    private static async Task<PostgresBackupVerification> VerifyBackupCoreAsync(string fullPath, CancellationToken ct)
    {
        var checkedAt = DateTimeOffset.UtcNow;
        var problems = new List<string>();
        var tables = new List<PostgresBackupTableVerification>();
        if (!File.Exists(fullPath))
        {
            problems.Add("备份文件不存在");
            return new PostgresBackupVerification(Path.GetFileName(fullPath), fullPath, false, false, false, tables, problems, "", null, checkedAt);
        }
        var actualSha = await PostgresHistoryPackage.ComputeFileSha256Async(fullPath, ct);
        string? expectedSha = null;
        bool fileHashOk = true;
        var sidecar = fullPath + SidecarSuffix;
        if (File.Exists(sidecar))
        {
            expectedSha = (await File.ReadAllTextAsync(sidecar, ct)).Trim().ToLowerInvariant();
            fileHashOk = string.Equals(expectedSha, actualSha, StringComparison.OrdinalIgnoreCase);
            if (!fileHashOk) problems.Add($"整包 SHA-256 不匹配：清单 {expectedSha}，实际 {actualSha}");
        }
        var manifestOk = false;
        PostgresHistoryBackupManifest? manifest = null;
        try
        {
            await using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, useAsync: true);
            await using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
            manifest = await PostgresHistoryPackage.ReadZipJsonAsync<PostgresHistoryBackupManifest>(zip, PostgresHistoryPackage.ManifestEntry, ct);
            if (manifest is null)
            {
                problems.Add("备份包缺少可解析的 manifest.json");
            }
            else
            {
                if (manifest.FormatVersion != FormatVersion) problems.Add($"不支持的备份格式版本：{manifest.FormatVersion}");
                if (!string.Equals(manifest.Provider, "postgresql", StringComparison.OrdinalIgnoreCase)) problems.Add("备份提供方不是 postgresql");
                if (!string.Equals(manifest.Kind, "history-logical-backup", StringComparison.Ordinal)) problems.Add("备份包类型不符");
                var manifestTables = manifest.Tables.ToDictionary(x => x.Table, StringComparer.Ordinal);
                foreach (var def in PostgresHistorySchema.AllTables)
                {
                    if (!manifestTables.TryGetValue(def.Name, out var entryMeta))
                    {
                        problems.Add($"备份清单缺少表 {def.Name}");
                        tables.Add(new PostgresBackupTableVerification(def.Name, false, false, -1, 0, 0, "", "", ["清单缺少该表"]));
                        continue;
                    }
                    var entry = zip.GetEntry(PostgresHistoryPackage.CopyEntryName(def.Name));
                    if (entry is null)
                    {
                        problems.Add($"备份包缺少载荷条目 {PostgresHistoryPackage.CopyEntryName(def.Name)}");
                        tables.Add(new PostgresBackupTableVerification(def.Name, false, false, entryMeta.RowCount, 0, 0, entryMeta.PayloadSha256, "", ["缺少载荷条目"]));
                        continue;
                    }
                    var tableProblems = new List<string>();
                    try
                    {
                        await using var entryStream = entry.Open();
                        await using var hashing = new HashingReadStream(entryStream);
                        var rows = await PostgresCopyBinary.CountRowsAsync(hashing, ct);
                        var hash = hashing.Sha256Hex;
                        var hashOk = string.Equals(hash, entryMeta.PayloadSha256, StringComparison.OrdinalIgnoreCase);
                        var countOk = rows == entryMeta.RowCount;
                        var bytesOk = hashing.Bytes == entryMeta.PayloadBytes;
                        if (!hashOk) tableProblems.Add($"载荷 SHA-256 不匹配：清单 {entryMeta.PayloadSha256}，实际 {hash}");
                        if (!countOk) tableProblems.Add($"行数不匹配：清单 {entryMeta.RowCount}，实际 {rows}");
                        if (!bytesOk) tableProblems.Add($"载荷字节数不匹配：清单 {entryMeta.PayloadBytes}，实际 {hashing.Bytes}");
                        tables.Add(new PostgresBackupTableVerification(def.Name, hashOk, countOk && bytesOk, entryMeta.RowCount, rows,
                            hashing.Bytes, entryMeta.PayloadSha256, hash, tableProblems));
                        problems.AddRange(tableProblems.Select(p => $"{def.Name}: {p}"));
                    }
                    catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or IOException or NpgsqlException)
                    {
                        tableProblems.Add("载荷损坏：" + ex.Message);
                        problems.Add($"{def.Name}: 载荷损坏：{ex.Message}");
                        tables.Add(new PostgresBackupTableVerification(def.Name, false, false, entryMeta.RowCount, 0, 0, entryMeta.PayloadSha256, "", tableProblems));
                    }
                }
                manifestOk = tables.Count == PostgresHistorySchema.AllTables.Length
                    && tables.All(t => t.HashOk && t.CountOk)
                    && !problems.Any(p => p.StartsWith("清单缺少", StringComparison.Ordinal) || p.Contains("manifest", StringComparison.OrdinalIgnoreCase));
                if (manifest.TotalRows != manifest.Tables.Sum(x => x.RowCount))
                    problems.Add($"清单总行数不一致：声明 {manifest.TotalRows}，分表合计 {manifest.Tables.Sum(x => x.RowCount)}");
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or JsonException or NpgsqlException)
        {
            problems.Add("备份包无法读取：" + ex.Message);
        }
        var ok = fileHashOk && manifestOk && problems.Count == 0;
        return new PostgresBackupVerification(Path.GetFileName(fullPath), fullPath, ok, fileHashOk, manifestOk, tables, problems,
            actualSha, expectedSha, checkedAt);
    }

    /// <summary>
    /// 把备份文件恢复到目标数据库。目标不是全新数据库（存在任一历史表数据）时默认拒绝；
    /// overwrite=true 时会删除目标库的 6 张历史表后重建（仅限维护窗口显式使用）。
    /// </summary>
    public async Task<PostgresRestoreResult> RestoreAsync(string fileNameOrPath, string targetConnectionString, bool overwrite = false, CancellationToken ct = default)
    {
        var started = DateTimeOffset.UtcNow;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var path = ResolveBackupPath(fileNameOrPath);
        var targetBuilder = new NpgsqlConnectionStringBuilder(targetConnectionString);
        var targetDatabase = targetBuilder.Database ?? "";
        var problems = new List<string>();
        var tableChecks = new List<PostgresRestoreTableVerification>();
        PostgresBackupVerification verification;
        try { verification = await VerifyBackupCoreAsync(path, ct); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or NpgsqlException)
        {
            problems.Add("备份校验异常：" + ex.Message);
            return new PostgresRestoreResult(Path.GetFileName(path), false, targetDatabase, started, DateTimeOffset.UtcNow, sw.ElapsedMilliseconds, tableChecks, problems);
        }
        if (!verification.Ok)
        {
            problems.Add("备份校验失败，拒绝恢复：" + string.Join("；", verification.Problems));
            return new PostgresRestoreResult(Path.GetFileName(path), false, targetDatabase, started, DateTimeOffset.UtcNow, sw.ElapsedMilliseconds, tableChecks, problems);
        }
        PostgresHistoryBackupManifest? manifest;
        await using (var zipStream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, useAsync: true))
        await using (var zipRead = new ZipArchive(zipStream, ZipArchiveMode.Read, leaveOpen: false))
            manifest = await PostgresHistoryPackage.ReadZipJsonAsync<PostgresHistoryBackupManifest>(zipRead, PostgresHistoryPackage.ManifestEntry, ct);
        if (manifest is null)
        {
            problems.Add("备份清单无法读取");
            return new PostgresRestoreResult(Path.GetFileName(path), false, targetDatabase, started, DateTimeOffset.UtcNow, sw.ElapsedMilliseconds, tableChecks, problems);
        }
        try
        {
            await using var connection = new NpgsqlConnection(targetConnectionString);
            await connection.OpenAsync(ct);
            await using (var zipRead = new ZipArchive(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, useAsync: true), ZipArchiveMode.Read))
            await using (var transaction = await connection.BeginTransactionAsync(ct))
            {
                var existing = await ListExistingHistoryTablesAsync(connection, transaction, ct);
                if (existing.Count > 0)
                {
                    var nonEmpty = new List<string>();
                    foreach (var table in existing)
                    {
                        await using var probe = new NpgsqlCommand($"SELECT EXISTS (SELECT 1 FROM {PostgresHistorySchema.Quote(table)} LIMIT 1)", connection, transaction);
                        if ((bool)(await probe.ExecuteScalarAsync(ct))!) nonEmpty.Add(table);
                    }
                    if (nonEmpty.Count > 0 && !overwrite)
                    {
                        await transaction.RollbackAsync(ct);
                        problems.Add("目标数据库不是全新数据库，已拒绝恢复：" + string.Join("、", nonEmpty) + " 已有数据（如需覆盖请显式 overwrite）");
                        return new PostgresRestoreResult(Path.GetFileName(path), false, targetDatabase, started, DateTimeOffset.UtcNow, sw.ElapsedMilliseconds, tableChecks, problems);
                    }
                    await DropHistoryTablesAsync(connection, transaction, ct);
                }
                await PostgresHistorySchema.EnsureSchemaInTransactionAsync(connection, transaction, createTriggers: false, ensureCurrentPartitions: true, ct);
                var months = manifest.Tables.SelectMany(t => t.Months)
                    .Select(m => m.Split('-'))
                    .Where(parts => parts.Length == 2 && int.TryParse(parts[0], out _) && int.TryParse(parts[1], out _))
                    .Select(parts => (Year: int.Parse(parts[0]), Month: int.Parse(parts[1]))).Distinct().ToArray();
                foreach (var def in PostgresHistorySchema.PartitionedTables)
                    await PostgresHistorySchema.EnsurePartitionsAsync(connection, transaction, def.Name, months, ct);
                foreach (var def in PostgresHistorySchema.AllTables)
                {
                    var entryStream = PostgresHistoryPackage.OpenEntryStream(zipRead, PostgresHistoryPackage.CopyEntryName(def.Name))
                        ?? throw new InvalidDataException($"备份缺少表载荷 {def.Name}");
                    await using (entryStream)
                        await PostgresHistoryPackage.ImportEntryAsync(connection, transaction, def.Name, def.ColumnsCsv, entryStream, ct);
                }
                await PostgresHistorySchema.EnsureTriggersAsync(connection, transaction, ct);
                await transaction.CommitAsync(ct);
            }
            // 恢复后复核：逐表行数与规范化 COPY BINARY 载荷 SHA-256 均必须与备份清单一致。
            var manifestTables = manifest.Tables.ToDictionary(x => x.Table, StringComparer.Ordinal);
            foreach (var def in PostgresHistorySchema.AllTables)
            {
                var expected = manifestTables[def.Name];
                await using var count = new NpgsqlCommand($"SELECT count(*) FROM {PostgresHistorySchema.Quote(def.Name)}", connection);
                var actualRows = Convert.ToInt64(await count.ExecuteScalarAsync(ct));
                var actualHash = await PostgresHistoryPackage.ExportSha256Async(connection, null, def, null, null, ct);
                var rowOk = actualRows == expected.RowCount;
                var hashOk = string.Equals(actualHash, expected.PayloadSha256, StringComparison.OrdinalIgnoreCase);
                tableChecks.Add(new PostgresRestoreTableVerification(def.Name, expected.RowCount, actualRows, rowOk, expected.PayloadSha256, actualHash, hashOk));
                if (!rowOk) problems.Add($"{def.Name}: 恢复后行数不一致（期望 {expected.RowCount}，实际 {actualRows}）");
                if (!hashOk) problems.Add($"{def.Name}: 恢复后校验和与备份清单不一致");
            }
            sw.Stop();
            var ok = problems.Count == 0 && tableChecks.All(x => x.RowCountOk && x.ChecksumOk);
            return new PostgresRestoreResult(Path.GetFileName(path), ok, targetDatabase, started, DateTimeOffset.UtcNow, sw.ElapsedMilliseconds, tableChecks, problems);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            problems.Add("恢复失败：" + ex.Message);
            sw.Stop();
            return new PostgresRestoreResult(Path.GetFileName(path), false, targetDatabase, started, DateTimeOffset.UtcNow, sw.ElapsedMilliseconds, tableChecks, problems);
        }
    }

    private static async Task<List<string>> ListExistingHistoryTablesAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            SELECT table_name FROM information_schema.tables
            WHERE table_schema = 'public' AND table_name = ANY(@names)
            ORDER BY table_name
            """, connection, transaction);
        command.Parameters.AddWithValue("names", PostgresHistorySchema.AllTables.Select(x => x.Name).ToArray());
        var result = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) result.Add(reader.GetString(0));
        return result;
    }

    private static async Task DropHistoryTablesAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken ct)
    {
        // 分区父表 DROP 会级联删除子分区与其上的触发器克隆。
        await using var command = new NpgsqlCommand("""
            DROP TABLE IF EXISTS "HistoryValue", "Agg5Min", "AggHour", "HistoryAppliedBatch", "PendingAggregation", "AggregateState";
            """, connection, transaction);
        await command.ExecuteNonQueryAsync(ct);
    }

    /// <summary>恢复演练：自动创建临时库 → 恢复 → 校验 → 删除临时库；结果写入 state.json。</summary>
    public async Task<PostgresRestoreDrillResult> RunRestoreDrillAsync(string fileNameOrPath, CancellationToken ct = default)
    {
        var path = ResolveBackupPath(fileNameOrPath);
        var started = System.Diagnostics.Stopwatch.StartNew();
        var tempDb = "scada_pg_drill_" + Guid.NewGuid().ToString("N")[..10];
        var adminBuilder = new NpgsqlConnectionStringBuilder(_connectionString) { Database = "postgres", Pooling = false };
        var targetBuilder = new NpgsqlConnectionStringBuilder(_connectionString) { Database = tempDb, Pooling = false };
        var problems = new List<string>();
        PostgresRestoreResult? restore = null;
        var created = false;
        try
        {
            await using (var admin = new NpgsqlConnection(adminBuilder.ConnectionString))
            {
                await admin.OpenAsync(ct);
                await using var create = new NpgsqlCommand($"CREATE DATABASE {PostgresHistorySchema.Quote(tempDb)}", admin);
                await create.ExecuteNonQueryAsync(ct);
                created = true;
            }
            restore = await RestoreAsync(path, targetBuilder.ConnectionString, overwrite: false, ct);
            if (!restore.Ok) problems.AddRange(restore.Problems);
            if (restore.Tables.Count != PostgresHistorySchema.AllTables.Length) problems.Add("恢复演练复核表数量不完整");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            problems.Add("恢复演练异常：" + ex.Message);
        }
        finally
        {
            if (created)
            {
                try
                {
                    NpgsqlConnection.ClearPool(new NpgsqlConnection(targetBuilder.ConnectionString));
                    await using var admin = new NpgsqlConnection(adminBuilder.ConnectionString);
                    await admin.OpenAsync(ct);
                    await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS {PostgresHistorySchema.Quote(tempDb)} WITH (FORCE)", admin);
                    await drop.ExecuteNonQueryAsync(ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "删除恢复演练临时库 {Db} 失败", tempDb);
                }
            }
        }
        started.Stop();
        var ok = restore?.Ok == true && problems.Count == 0;
        var finished = _clock();
        UpdateState(s => s with
        {
            LastRestoreDrillAt = finished,
            LastRestoreDrillOk = ok,
            LastRestoreDrillDatabase = tempDb,
            LastRestoreDrillDurationMs = started.ElapsedMilliseconds,
            LastRestoreDrillError = ok ? null : string.Join("；", problems)
        });
        return new PostgresRestoreDrillResult(Path.GetFileName(path), ok, tempDb, started.ElapsedMilliseconds, restore, problems, finished);
    }

    public IReadOnlyList<PostgresBackupFileView> ListBackupFiles()
    {
        var result = new List<PostgresBackupFileView>();
        if (!Directory.Exists(BackupRoot)) return result;
        foreach (var file in new DirectoryInfo(BackupRoot).EnumerateFiles("*" + BackupSuffix).OrderByDescending(f => f.LastWriteTimeUtc))
        {
            long totalRows = 0;
            var createdAt = new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero);
            string? problem = null;
            try
            {
                using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
                var entry = zip.GetEntry(PostgresHistoryPackage.ManifestEntry);
                if (entry is not null)
                {
                    using var manifestStream = entry.Open();
                    var manifest = JsonSerializer.Deserialize<PostgresHistoryBackupManifest>(manifestStream, PostgresHistoryPackage.Json);
                    if (manifest is not null) { totalRows = manifest.TotalRows; createdAt = manifest.CreatedAt; }
                }
                else problem = "缺少 manifest.json";
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException)
            {
                problem = "备份文件无法读取：" + ex.Message;
            }
            var sidecar = file.FullName + SidecarSuffix;
            var sha = "";
            if (File.Exists(sidecar))
            {
                try { sha = File.ReadAllText(sidecar).Trim().ToLowerInvariant(); }
                catch (IOException) { problem ??= "校验和文件无法读取"; }
            }
            else problem ??= "缺少校验和文件";
            result.Add(new PostgresBackupFileView(file.Name, file.Length, sha, createdAt, totalRows,
                Verified: problem is null && sha.Length == 64, problem));
        }
        return result;
    }

    public async Task<PostgresBackupStatusView> GetStatusAsync(DateTimeOffset? now = null, CancellationToken ct = default)
    {
        var at = now ?? _clock();
        var state = State;
        var files = ListBackupFiles();
        var age = state.LastSuccessfulBackupAt is { } last ? at - last : (TimeSpan?)null;
        var overdue = _settings.FullBackupIntervalHours > 0 && age is { } a && a > TimeSpan.FromHours(_settings.FullBackupIntervalHours);
        var expired = _settings.BackupRetentionDays > 0 && age is { } e && e > TimeSpan.FromDays(_settings.BackupRetentionDays);
        var warnings = BuildWarningMessages(state, overdue, expired, at);
        await Task.CompletedTask;
        return new PostgresBackupStatusView(
            state.LastSuccessfulBackupAt, state.LastBackupFileName, state.LastBackupSha256, state.LastBackupBytes, state.LastBackupTotalRows,
            state.LastBackupVerifiedAt, state.LastBackupVerifyOk,
            state.LastRestoreDrillAt, state.LastRestoreDrillOk, state.LastRestoreDrillDatabase, state.LastRestoreDrillDurationMs, state.LastRestoreDrillError,
            age is { } value ? Math.Round(Math.Max(0, value.TotalHours), 2) : null,
            overdue, expired, files.Count, files.Sum(x => x.Bytes), files, warnings);
    }

    /// <summary>健康聚合用纯内存告警（不扫描磁盘，符合 IHealthContributor 无 IO 约定）。</summary>
    public IReadOnlyList<SystemWarning> Warnings(DateTimeOffset now)
    {
        var state = State;
        var age = state.LastSuccessfulBackupAt is { } last ? now - last : (TimeSpan?)null;
        var overdue = _settings.FullBackupIntervalHours > 0 && age is { } a && a > TimeSpan.FromHours(_settings.FullBackupIntervalHours);
        var expired = _settings.BackupRetentionDays > 0 && age is { } e && e > TimeSpan.FromDays(_settings.BackupRetentionDays);
        var messages = BuildWarningMessages(state, overdue, expired, now);
        return messages.Select(m =>
        {
            var split = m.IndexOf(':');
            var code = split > 0 ? m[..split] : "pg_history_backup";
            var text = split > 0 ? m[(split + 1)..].Trim() : m;
            var severity = code is "pg_history_backup_expired" or "pg_history_backup_verify_failed" or "pg_history_restore_drill_failed" ? "critical" : "warning";
            return new SystemWarning(code, text, severity);
        }).ToArray();
    }

    private static List<string> BuildWarningMessages(PostgresHistoryMaintenanceState state, bool overdue, bool expired, DateTimeOffset now)
    {
        var warnings = new List<string>();
        if (state.LastSuccessfulBackupAt is null)
        {
            warnings.Add("pg_history_backup_missing: 尚未记录成功的 PostgreSQL 历史库备份，请立即在维护中心创建备份或等待定时备份");
        }
        else
        {
            var age = now - state.LastSuccessfulBackupAt.Value;
            if (overdue) warnings.Add($"pg_history_backup_overdue: 最近一次成功备份已超过约定间隔（{age.TotalHours:0.#} 小时）");
            if (expired) warnings.Add($"pg_history_backup_expired: 最近一次成功备份已超过保留期 {state.LastSuccessfulBackupAt:yyyy-MM-dd HH:mm} UTC，备份文件已过期");
        }
        if (state.LastBackupVerifyOk == false)
            warnings.Add("pg_history_backup_verify_failed: 最近一次备份校验失败：" + (state.LastBackupVerifyError ?? "未知原因"));
        if (state.LastRestoreDrillOk == false)
            warnings.Add("pg_history_restore_drill_failed: 最近一次恢复演练失败：" + (state.LastRestoreDrillError ?? "未知原因"));
        return warnings;
    }
}
