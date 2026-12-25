using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;

namespace Scada.Engine.History;

/// <summary>
/// PostgreSQL 历史月归档：把某个已结束 UTC 月的 HistoryValue/Agg5Min/AggHour 月分区导出为
/// 自描述压缩包（ZIP：manifest.json + 每表压缩 COPY BINARY 载荷，逐表 SHA-256/行数 + 整包 SHA-256 校验和），
/// 校验通过后移出在线月分区；统一查询通过归档只读流式合并继续可见；支持独立校验、恢复到在线/全新数据库、
/// 解包到目录与过期清理。归档状态（Verified/Restored/Corrupt）落盘在包目录 status.json。
/// </summary>
public sealed class PostgresHistoryArchive : IHistoryArchive
{
    public const string PackageSuffix = ".pgar.zip";
    public const int FormatVersion = 1;
    public const string StatusArchived = "Archived";
    public const string StatusVerified = "Verified";
    public const string StatusRestored = "Restored";
    public const string StatusCorrupt = "Corrupt";

    private sealed record ArchiveStatusRecord(
        string ArchiveId,
        string FileName,
        string Status,
        string Sha256,
        DateTimeOffset? VerifiedAt,
        DateTimeOffset? RestoredAt,
        string? Error);

    private sealed record ArchiveStatusFile(int FormatVersion, Dictionary<string, ArchiveStatusRecord> Archives);

    private static readonly Regex ArchiveIdPattern = new(@"^pg-history-(\d{4})(\d{2})(?:\.pgar\.zip)?$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly string _connectionString;
    private readonly ScadaSettings _settings;
    private readonly ILogger _logger;
    private readonly Func<DateTimeOffset> _clock;
    private readonly PostgresHistoryBackupService? _backups;
    private readonly SemaphoreSlim _mutate = new(1, 1);
    private readonly object _statusLock = new();

    public string ArchiveRoot { get; }
    private string PackagesRoot => Path.Combine(ArchiveRoot, "postgresql-packages");
    private string CleanupBackupRoot => Path.Combine(ArchiveRoot, "cleanup-backups");
    private string StatusPath => Path.Combine(PackagesRoot, "status.json");

    public PostgresHistoryArchive(string connectionString, ScadaSettings settings, ILogger? logger = null,
        Func<DateTimeOffset>? clock = null, PostgresHistoryBackupService? backups = null)
    {
        if (string.IsNullOrWhiteSpace(connectionString)) throw new ArgumentException("PostgreSQL 连接字符串不能为空", nameof(connectionString));
        _connectionString = connectionString;
        _settings = settings;
        _logger = logger ?? NullLogger.Instance;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _backups = backups;
        ArchiveRoot = string.IsNullOrWhiteSpace(settings.HistoryArchiveRoot)
            ? Path.Combine(settings.HistoryRoot, "_archive")
            : settings.HistoryArchiveRoot;
    }

    public static string ArchiveIdFor(int year, int month) => $"pg-history-{year:0000}{month:00}";

    public static bool TryParseArchiveId(string? archiveId, out int year, out int month)
    {
        year = 0;
        month = 0;
        if (string.IsNullOrWhiteSpace(archiveId)) return false;
        var match = ArchiveIdPattern.Match(archiveId.Trim());
        if (!match.Success) return false;
        year = int.Parse(match.Groups[1].Value);
        month = int.Parse(match.Groups[2].Value);
        return month is >= 1 and <= 12;
    }

    private string PackagePath(string archiveId) => Path.Combine(PackagesRoot, archiveId + PackageSuffix);

    // ---------- 状态文件 ----------

    private Dictionary<string, ArchiveStatusRecord> LoadStatusRecords()
    {
        try
        {
            if (!File.Exists(StatusPath)) return new Dictionary<string, ArchiveStatusRecord>(StringComparer.Ordinal);
            var file = JsonSerializer.Deserialize<ArchiveStatusFile>(File.ReadAllText(StatusPath), PostgresHistoryPackage.Json);
            return file?.Archives is null
                ? new Dictionary<string, ArchiveStatusRecord>(StringComparer.Ordinal)
                : new Dictionary<string, ArchiveStatusRecord>(file.Archives, StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "读取 PostgreSQL 归档状态文件失败");
            return new Dictionary<string, ArchiveStatusRecord>(StringComparer.Ordinal);
        }
    }

    private void SaveStatusRecords(Dictionary<string, ArchiveStatusRecord> records)
    {
        Directory.CreateDirectory(PackagesRoot);
        var temp = StatusPath + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(new ArchiveStatusFile(1, records), PostgresHistoryPackage.Json));
        File.Move(temp, StatusPath, overwrite: true);
    }

    private void SetStatus(ArchiveStatusRecord record)
    {
        lock (_statusLock)
        {
            var records = LoadStatusRecords();
            records[record.ArchiveId] = record;
            try { SaveStatusRecords(records); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _logger.LogWarning(ex, "写入 PostgreSQL 归档状态失败"); }
        }
    }

    // ---------- 归档目录 / 状态 ----------

    public async Task<PostgresHistoryArchiveManifest?> ReadManifestAsync(string archiveIdOrFileName, CancellationToken ct = default)
    {
        var path = ResolvePackagePath(archiveIdOrFileName);
        if (!File.Exists(path)) return null;
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, useAsync: true);
            await using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
            return await PostgresHistoryPackage.ReadZipJsonAsync<PostgresHistoryArchiveManifest>(zip, PostgresHistoryPackage.ManifestEntry, ct);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException)
        {
            _logger.LogWarning(ex, "读取 PostgreSQL 归档清单失败：{Archive}", archiveIdOrFileName);
            return null;
        }
    }

    private string ResolvePackagePath(string archiveIdOrFileName)
    {
        var name = Path.GetFileName(archiveIdOrFileName.Trim());
        if (!name.EndsWith(PackageSuffix, StringComparison.OrdinalIgnoreCase)) name += PackageSuffix;
        if (!TryParseArchiveId(name, out _, out _)) throw new ArgumentException("归档 ID 非法：" + archiveIdOrFileName, nameof(archiveIdOrFileName));
        var full = Path.GetFullPath(Path.Combine(PackagesRoot, name));
        var root = Path.GetFullPath(PackagesRoot);
        if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("归档路径非法");
        return full;
    }

    public async Task<IReadOnlyList<PostgresArchiveStatusInfo>> ListStatusesAsync(CancellationToken ct = default)
    {
        var result = new List<PostgresArchiveStatusInfo>();
        if (!Directory.Exists(PackagesRoot)) return result;
        Dictionary<string, ArchiveStatusRecord> records;
        lock (_statusLock) records = LoadStatusRecords();
        foreach (var file in new DirectoryInfo(PackagesRoot).EnumerateFiles("*" + PackageSuffix).OrderBy(f => f.Name, StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            var archiveId = file.Name[..^PackageSuffix.Length];
            var manifest = await ReadManifestAsync(archiveId, ct);
            var sidecarPath = file.FullName + ".sha256";
            var sha = File.Exists(sidecarPath) ? (await File.ReadAllTextAsync(sidecarPath, ct)).Trim().ToLowerInvariant() : "";
            records.TryGetValue(archiveId, out var record);
            var status = record?.Status ?? (manifest is null ? StatusCorrupt : StatusArchived);
            var error = record?.Error;
            if (File.Exists(sidecarPath) && record is not null && !string.Equals(record.Sha256, sha, StringComparison.OrdinalIgnoreCase))
            {
                status = StatusCorrupt;
                error = "归档文件校验和与状态登记不一致";
            }
            if (manifest is null && error is null) error = "归档包缺少可解析清单";
            result.Add(new PostgresArchiveStatusInfo(
                archiveId, file.Name, status, file.FullName, sha, file.Length,
                manifest?.Tables.Sum(x => x.PayloadBytes) ?? 0,
                manifest?.TotalRows ?? 0,
                manifest?.CreatedAt ?? new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero),
                record?.VerifiedAt, record?.RestoredAt, error));
        }
        return result;
    }

    /// <summary>扫描所有归档包并映射为 IHistoryArchive 的目录条目（供分层容量/维护接口共用）。</summary>
    public async Task<HistoryArchiveCatalog> ListAsync(CancellationToken cancellationToken = default)
    {
        var entries = new List<HistoryArchiveEntry>();
        if (Directory.Exists(PackagesRoot))
        {
            foreach (var info in await ListStatusesAsync(cancellationToken))
            {
                var manifest = await ReadManifestAsync(info.ArchiveId, cancellationToken);
                if (manifest is null) continue;
                entries.Add(new HistoryArchiveEntry(
                    manifest.ArchiveId, manifest.Kind, manifest.Granularity, info.FileName, info.Sha256,
                    info.OriginalBytes, info.ArchiveBytes, manifest.TotalRows, manifest.FromTs, manifest.ToTs,
                    (int)manifest.DistinctTags, manifest.CreatedAt, $"pg:{manifest.Year:0000}-{manifest.Month:00}",
                    manifest.FormatVersion, info.VerifiedAt?.ToString("O"), info.RestoredAt?.ToString("O")));
            }
        }
        return new HistoryArchiveCatalog(_clock(), ArchiveRoot, entries, entries.Sum(x => x.ArchiveBytes),
            entries.Sum(x => x.OriginalBytes), entries.Sum(x => x.SampleCount), true);
    }

    public IReadOnlyList<string> FindArchiveIdsCovering(long from, long to)
    {
        if (to < from || !Directory.Exists(PackagesRoot)) return [];
        var result = new List<string>();
        foreach (var (year, month) in PostgresHistorySchema.MonthsBetween(from, to))
        {
            var id = ArchiveIdFor(year, month);
            if (File.Exists(PackagePath(id))) result.Add(id);
        }
        return result;
    }

    public async Task<List<(HistoryArchiveEntry Entry, PostgresHistoryArchiveManifest Manifest, string FilePath)>> FindEntriesCoveringAsync(long from, long to, CancellationToken ct = default)
    {
        var result = new List<(HistoryArchiveEntry Entry, PostgresHistoryArchiveManifest Manifest, string FilePath)>();
        if (to < from) return result;
        var catalog = await ListAsync(ct);
        foreach (var entry in catalog.Entries)
        {
            if (entry.FromTs > to || entry.ToTs <= from) continue;
            var manifest = await ReadManifestAsync(entry.ArchiveId, ct);
            if (manifest is null) continue;
            result.Add((entry, manifest, PackagePath(entry.ArchiveId)));
        }
        return result.OrderBy(x => x.Entry.FromTs).ToList();
    }

    // ---------- 校验 ----------

    public async Task<HistoryArchiveVerification> VerifyAsync(string archiveId, CancellationToken cancellationToken = default)
    {
        var path = ResolvePackagePath(archiveId);
        var verification = await VerifyCoreAsync(path, cancellationToken);
        var id = Path.GetFileName(path)[..^PackageSuffix.Length];
        if (File.Exists(path))
        {
            var now = _clock();
            SetStatus(new ArchiveStatusRecord(id, Path.GetFileName(path), verification.Ok ? StatusVerified : StatusCorrupt,
                verification.ActualSha256, verification.Ok ? now : null, null, verification.Ok ? null : string.Join("；", verification.Problems)));
        }
        return verification;
    }

    private async Task<HistoryArchiveVerification> VerifyCoreAsync(string fullPath, CancellationToken ct)
    {
        var checkedAt = _clock();
        var fileName = Path.GetFileName(fullPath);
        var archiveId = fileName.EndsWith(PackageSuffix, StringComparison.OrdinalIgnoreCase) ? fileName[..^PackageSuffix.Length] : fileName;
        var problems = new List<string>();
        if (!File.Exists(fullPath))
        {
            problems.Add("归档包不存在");
            return new HistoryArchiveVerification(archiveId, fileName, false, false, false, false, false, "", "", 0, problems, checkedAt);
        }
        var actualSha = await PostgresHistoryPackage.ComputeFileSha256Async(fullPath, ct);
        var sidecarPath = fullPath + ".sha256";
        var expectedSha = File.Exists(sidecarPath) ? (await File.ReadAllTextAsync(sidecarPath, ct)).Trim().ToLowerInvariant() : "";
        var archiveHashOk = expectedSha.Length == 64 && string.Equals(expectedSha, actualSha, StringComparison.OrdinalIgnoreCase);
        if (!archiveHashOk) problems.Add(expectedSha.Length == 64
            ? $"归档文件 SHA-256 不匹配：清单 {expectedSha}，实际 {actualSha}"
            : "缺少归档文件校验和（.sha256）");
        bool payloadHashOk = false, countOk = false, integrityOk = false;
        long sampleCount = 0;
        try
        {
            await using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, useAsync: true);
            await using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
            var manifest = await PostgresHistoryPackage.ReadZipJsonAsync<PostgresHistoryArchiveManifest>(zip, PostgresHistoryPackage.ManifestEntry, ct);
            if (manifest is null)
            {
                problems.Add("归档包缺少可解析的 manifest.json");
            }
            else
            {
                integrityOk = true;
                if (manifest.FormatVersion != FormatVersion) { integrityOk = false; problems.Add($"不支持的归档格式版本：{manifest.FormatVersion}"); }
                if (!string.Equals(manifest.Provider, "postgresql", StringComparison.OrdinalIgnoreCase)) { integrityOk = false; problems.Add("归档提供方不是 postgresql"); }
                if (!string.Equals(manifest.ArchiveId, archiveId, StringComparison.Ordinal)) { integrityOk = false; problems.Add($"清单归档 ID 与文件名不一致：{manifest.ArchiveId} != {archiveId}"); }
                if (!TryParseArchiveId(manifest.ArchiveId, out var my, out var mm) || my != manifest.Year || mm != manifest.Month)
                { integrityOk = false; problems.Add("清单月份与归档 ID 不一致"); }
                var expectedBounds = PostgresHistorySchema.MonthBounds(manifest.Year, manifest.Month);
                if (manifest.FromTs != expectedBounds.FromTs || manifest.ToTs != expectedBounds.ToTs)
                { integrityOk = false; problems.Add("清单时间边界与月份不一致"); }
                var manifestTables = manifest.Tables.ToDictionary(x => x.Table, StringComparer.Ordinal);
                payloadHashOk = true;
                countOk = true;
                long sumRows = 0, sumBytes = 0;
                foreach (var def in PostgresHistorySchema.PartitionedTables)
                {
                    if (!manifestTables.TryGetValue(def.Name, out var meta))
                    {
                        integrityOk = payloadHashOk = countOk = false;
                        problems.Add($"归档清单缺少表 {def.Name}");
                        continue;
                    }
                    var expectedEntry = PostgresHistoryPackage.CopyEntryName(def.Name);
                    if (!string.Equals(meta.Entry, expectedEntry, StringComparison.Ordinal))
                    { integrityOk = false; problems.Add($"{def.Name} 载荷条目名不符：{meta.Entry}"); }
                    var entry = zip.GetEntry(expectedEntry);
                    if (entry is null)
                    {
                        integrityOk = payloadHashOk = countOk = false;
                        problems.Add($"归档包缺少载荷条目 {expectedEntry}");
                        continue;
                    }
                    try
                    {
                        await using var entryStream = entry.Open();
                        await using var hashing = new HashingReadStream(entryStream);
                        var rows = await PostgresCopyBinary.CountRowsAsync(hashing, ct);
                        sumRows += rows;
                        sumBytes += hashing.Bytes;
                        var hashOk = string.Equals(hashing.Sha256Hex, meta.Sha256, StringComparison.OrdinalIgnoreCase);
                        var rowOk = rows == meta.RowCount;
                        var bytesOk = hashing.Bytes == meta.PayloadBytes;
                        if (!hashOk) { payloadHashOk = false; problems.Add($"{def.Name} 载荷 SHA-256 不匹配：清单 {meta.Sha256}，实际 {hashing.Sha256Hex}"); }
                        if (!rowOk) { countOk = false; problems.Add($"{def.Name} 行数不匹配：清单 {meta.RowCount}，实际 {rows}"); }
                        if (!bytesOk) { integrityOk = false; problems.Add($"{def.Name} 载荷字节数不匹配：清单 {meta.PayloadBytes}，实际 {hashing.Bytes}"); }
                    }
                    catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or IOException)
                    {
                        integrityOk = payloadHashOk = countOk = false;
                        problems.Add($"{def.Name} 载荷损坏：{ex.Message}");
                    }
                }
                sampleCount = manifest.TotalRows;
                if (sumRows != manifest.TotalRows) { countOk = false; problems.Add($"归档总行数不一致：清单 {manifest.TotalRows}，实际 {sumRows}"); }
                int expectedTableCount = PostgresHistorySchema.PartitionedTables.Length;
                if (manifest.Tables.Count != expectedTableCount) { integrityOk = false; problems.Add($"归档清单表数量异常：{manifest.Tables.Count}"); }
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException)
        {
            integrityOk = false;
            problems.Add("归档包无法读取：" + ex.Message);
        }
        var ok = archiveHashOk && payloadHashOk && countOk && integrityOk && problems.Count == 0;
        return new HistoryArchiveVerification(archiveId, fileName, ok, archiveHashOk, payloadHashOk, integrityOk, countOk,
            expectedSha, actualSha, sampleCount, problems, checkedAt);
    }

    // ---------- 归档创建 ----------

    public async Task<HistoryArchiveResult> ArchiveMonthAsync(int year, int month, string? createdBy = null, CancellationToken ct = default)
    {
        var (fromTs, toTs) = PostgresHistorySchema.MonthBounds(year, month);
        var archiveId = ArchiveIdFor(year, month);
        await _mutate.WaitAsync(ct);
        try
        {
            var now = _clock();
            if (toTs > now.ToUnixTimeMilliseconds())
                return ArchiveFailure(archiveId, $"只能归档已结束的 UTC 月：{year:0000}-{month:00} 尚未结束");
            var path = PackagePath(archiveId);
            if (File.Exists(path))
            {
                var existingVerify = await VerifyCoreAsync(path, ct);
                if (!existingVerify.Ok)
                    return ArchiveFailure(archiveId, "已存在的归档包校验失败：" + string.Join("；", existingVerify.Problems));
                var manifest = await ReadManifestAsync(archiveId, ct);
                if (manifest is null) return ArchiveFailure(archiveId, "已存在的归档包缺少可解析清单");
                var (onlineRows, _, _) = await CountOnlineMonthAsync(fromTs, toTs, ct);
                if (onlineRows > 0)
                    return ArchiveFailure(archiveId, $"归档 {archiveId} 已存在，但在线分区仍有 {onlineRows} 行（可能为归档后迟到数据），拒绝覆盖");
                SetStatus(new ArchiveStatusRecord(archiveId, Path.GetFileName(path), StatusVerified, existingVerify.ActualSha256, now, null, null));
                return ExistingResult(manifest, existingVerify.ActualSha256, new FileInfo(path).Length);
            }
            Directory.CreateDirectory(PackagesRoot);
            var tempPath = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
            var tables = new List<PostgresArchiveTableManifest>();
            long totalRows = 0;
            long distinctTags = 0;
            try
            {
                await using (var connection = new NpgsqlConnection(_connectionString))
                {
                    await connection.OpenAsync(ct);
                    await using var transaction = await connection.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
                    await using (var readOnly = new NpgsqlCommand("SET TRANSACTION READ ONLY", connection, transaction))
                        await readOnly.ExecuteNonQueryAsync(ct);
                    await using (var tagsCommand = new NpgsqlCommand($"SELECT count(DISTINCT \"TagId\") FROM \"HistoryValue\" WHERE \"Ts\" >= {fromTs} AND \"Ts\" < {toTs}", connection, transaction))
                        distinctTags = Convert.ToInt64(await tagsCommand.ExecuteScalarAsync(ct));
                    await using (var totalCommand = new NpgsqlCommand($"""
                        SELECT (SELECT count(*) FROM "HistoryValue" WHERE "Ts" >= {fromTs} AND "Ts" < {toTs})
                             + (SELECT count(*) FROM "Agg5Min" WHERE "Ts" >= {fromTs} AND "Ts" < {toTs})
                             + (SELECT count(*) FROM "AggHour" WHERE "Ts" >= {fromTs} AND "Ts" < {toTs})
                        """, connection, transaction))
                        totalRows = Convert.ToInt64(await totalCommand.ExecuteScalarAsync(ct));
                    if (totalRows == 0)
                    {
                        await transaction.RollbackAsync(ct);
                        return ArchiveFailure(archiveId, $"UTC 月 {year:0000}-{month:00} 没有可归档的在线历史数据");
                    }
                    await using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 64 * 1024, useAsync: true))
                    await using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: false))
                    {
                        foreach (var def in PostgresHistorySchema.PartitionedTables)
                        {
                            ct.ThrowIfCancellationRequested();
                            var export = await PostgresHistoryPackage.ExportTableToZipAsync(connection, transaction, def, zip,
                                PostgresHistoryPackage.CopyEntryName(def.Name), fromTs, toTs, ct);
                            tables.Add(new PostgresArchiveTableManifest(def.Name, PostgresHistoryPackage.CopyEntryName(def.Name),
                                export.RowCount, export.PayloadBytes, export.Sha256));
                        }
                        var manifest = new PostgresHistoryArchiveManifest(FormatVersion, archiveId, "history-month", "month", "postgresql",
                            year, month, fromTs, toTs, totalRows, distinctTags, tables, now, createdBy);
                        var manifestEntry = zip.CreateEntry(PostgresHistoryPackage.ManifestEntry, CompressionLevel.Optimal);
                        await using var manifestStream = manifestEntry.Open();
                        await JsonSerializer.SerializeAsync(manifestStream, manifest, PostgresHistoryPackage.Json, ct);
                    }
                    await transaction.CommitAsync(ct);
                }
                File.Move(tempPath, path, overwrite: false);
            }
            catch
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                throw;
            }
            var fileSha = await PostgresHistoryPackage.ComputeFileSha256Async(path, ct);
            await PostgresHistoryPackage.WriteAtomicTextAsync(path + ".sha256", fileSha, ct);
            var selfCheck = await VerifyCoreAsync(path, ct);
            if (!selfCheck.Ok)
            {
                SetStatus(new ArchiveStatusRecord(archiveId, Path.GetFileName(path), StatusCorrupt, fileSha, null, null, string.Join("；", selfCheck.Problems)));
                try { File.Delete(path); File.Delete(path + ".sha256"); } catch { }
                return ArchiveFailure(archiveId, "归档包自检失败：" + string.Join("；", selfCheck.Problems));
            }
            SetStatus(new ArchiveStatusRecord(archiveId, Path.GetFileName(path), StatusVerified, fileSha, _clock(), null, null));
            var dropped = await DropOnlineMonthAsync(year, month, ct);
            if (!dropped)
                return ArchiveFailure(archiveId, "归档包已生成并校验，但在线月分区移除失败，请检查数据库权限后重试或人工清理");
            var archiveBytes = new FileInfo(path).Length;
            var originalBytes = tables.Sum(x => x.PayloadBytes);
            _logger.LogInformation("PostgreSQL 历史归档完成：{ArchiveId}，{Rows} 行，压缩 {Original} -> {Archive} 字节，SHA-256 {Sha}",
                archiveId, totalRows, originalBytes, archiveBytes, fileSha);
            return new HistoryArchiveResult(archiveId, Path.GetFileName(path), true, true, originalBytes, archiveBytes,
                originalBytes > 0 ? (double)archiveBytes / originalBytes : 1d, fileSha, totalRows, 1, []);
        }
        finally { _mutate.Release(); }
    }

    private static HistoryArchiveResult ArchiveFailure(string archiveId, params string[] problems) =>
        new(archiveId, archiveId + PackageSuffix, false, false, 0, 0, 1d, "", 0, 0, problems);

    public Task<HistoryArchiveResult> ArchiveRawMonthAsync(int year, int month, CancellationToken cancellationToken = default)
        => ArchiveMonthAsync(year, month, createdBy: null, cancellationToken);

    private static HistoryArchiveResult ExistingResult(PostgresHistoryArchiveManifest manifest, string sha, long fileBytes)
    {
        var original = manifest.Tables.Sum(x => x.PayloadBytes);
        return new HistoryArchiveResult(manifest.ArchiveId, manifest.ArchiveId + PackageSuffix, true, false, original, fileBytes,
            original > 0 ? (double)fileBytes / original : 1d, sha, manifest.TotalRows, 1, []);
    }

    private async Task<(long Rows, long RawRows, long DistinctTags)> CountOnlineMonthAsync(long fromTs, long toTs, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(ct);
        long total = 0, raw = 0;
        foreach (var def in PostgresHistorySchema.PartitionedTables)
        {
            await using var command = new NpgsqlCommand($"SELECT count(*) FROM {PostgresHistorySchema.Quote(def.Name)} WHERE \"Ts\" >= {fromTs} AND \"Ts\" < {toTs}", connection);
            var count = Convert.ToInt64(await command.ExecuteScalarAsync(ct));
            total += count;
            if (def.Name == PostgresHistorySchema.HistoryValue) raw = count;
        }
        return (total, raw, 0);
    }

    private async Task<bool> DropOnlineMonthAsync(int year, int month, CancellationToken ct)
    {
        var archiveId = ArchiveIdFor(year, month);
        var path = PackagePath(archiveId);
        if (!File.Exists(path) || !File.Exists(path + ".sha256")) return false;
        var verify = await VerifyCoreAsync(path, ct);
        if (!verify.Ok) return false;
        var (fromTs, toTs) = PostgresHistorySchema.MonthBounds(year, month);
        try
        {
            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.OpenAsync(ct);
            await using var transaction = await connection.BeginTransactionAsync(ct);
            var partitions = await PostgresHistorySchema.ListAllPartitionsAsync(connection, transaction, exactRows: false, ct);
            foreach (var partition in partitions.Where(p => p.FromTs == fromTs && p.ToTs == toTs))
                await PostgresHistorySchema.DropPartitionAsync(connection, transaction, partition, ct);
            await transaction.CommitAsync(ct);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "移除已归档的 PostgreSQL 月分区失败：{Year}-{Month}", year, month);
            return false;
        }
    }

    public async Task<IReadOnlyList<HistoryArchiveResult>> ArchiveEligibleAsync(DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var result = new List<HistoryArchiveResult>();
        // 与 SQLite 归档一致：至少给已结束月留 1 天缓冲后再自动归档。
        var afterDays = Math.Max(1, _settings.HistoryArchiveAfterDays);
        var cutoffMs = now.AddDays(-afterDays).ToUnixTimeMilliseconds();
        var candidates = new SortedSet<(int Year, int Month)>();
        try
        {
            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);
            var partitions = await PostgresHistorySchema.ListPartitionsAsync(connection, null, PostgresHistorySchema.HistoryValue, exactRows: false, cancellationToken);
            foreach (var partition in partitions)
            {
                if (partition.ToTs > cutoffMs) continue;
                candidates.Add(partition.FromMonth);
            }
            foreach (var (year, month) in candidates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_settings.AggregationEnabled)
                {
                    var (fromTs, toTs) = PostgresHistorySchema.MonthBounds(year, month);
                    await using var pending = new NpgsqlCommand($"SELECT count(*) FROM \"PendingAggregation\" WHERE \"WindowMs\" = 300000 AND \"Ts\" >= {fromTs} AND \"Ts\" < {toTs}", connection);
                    if (Convert.ToInt64(await pending.ExecuteScalarAsync(cancellationToken)) > 0)
                    {
                        _logger.LogInformation("PostgreSQL 历史月 {Year}-{Month} 尚有待聚合窗口，本轮不自动归档", year, month);
                        continue;
                    }
                }
                result.Add(await ArchiveMonthAsync(year, month, createdBy: "auto", cancellationToken));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "扫描 PostgreSQL 可归档月份失败");
            result.Add(ArchiveFailure("scan", "扫描可归档月份失败：" + ex.Message));
        }
        return result;
    }

    public async Task<HistoryArchivePruneResult> PruneAsync(DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        await _mutate.WaitAsync(cancellationToken);
        try
        {
            if (_settings.HistoryArchiveRetentionMonths <= 0 || !Directory.Exists(PackagesRoot))
                return new HistoryArchivePruneResult(0, 0, []);
            var cutoff = now.AddMonths(-_settings.HistoryArchiveRetentionMonths);
            var removed = new List<string>();
            long freed = 0;
            var statuses = await ListStatusesAsync(cancellationToken);
            foreach (var info in statuses)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (info.CreatedAt >= cutoff) continue;
                try
                {
                    freed += info.ArchiveBytes;
                    File.Delete(info.FilePath);
                    var sidecar = info.FilePath + ".sha256";
                    if (File.Exists(sidecar)) File.Delete(sidecar);
                    removed.Add(info.ArchiveId);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _logger.LogWarning(ex, "删除过期 PostgreSQL 归档失败：{Archive}", info.ArchiveId);
                }
            }
            if (removed.Count > 0)
            {
                lock (_statusLock)
                {
                    var records = LoadStatusRecords();
                    foreach (var id in removed) records.Remove(id);
                    try { SaveStatusRecords(records); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _logger.LogWarning(ex, "写入 PostgreSQL 归档状态失败"); }
                }
            }
            return new HistoryArchivePruneResult(removed.Count, freed, removed);
        }
        finally { _mutate.Release(); }
    }

    // ---------- 归档只读流（统一查询合并用） ----------

    public async IAsyncEnumerable<HistoryValue> ReadRawRowsAsync(string archiveId, IReadOnlyCollection<int>? tagIds, long from, long to,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var path = ResolvePackagePath(archiveId);
        if (!File.Exists(path)) yield break;
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, useAsync: true);
        await using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
        var entry = zip.GetEntry(PostgresHistoryPackage.CopyEntryName(PostgresHistorySchema.HistoryValue));
        if (entry is null) yield break;
        await using var entryStream = entry.Open();
        await foreach (var row in PostgresCopyBinary.ReadHistoryValueRowsAsync(entryStream, tagIds, from, to, ct).WithCancellation(ct))
            yield return row;
    }

    public async IAsyncEnumerable<AggregatePoint> ReadAggregateRowsAsync(string archiveId, string table, IReadOnlyCollection<int>? tagIds,
        long from, long to, [EnumeratorCancellation] CancellationToken ct)
    {
        var path = ResolvePackagePath(archiveId);
        if (!File.Exists(path)) yield break;
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, useAsync: true);
        await using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
        var entry = zip.GetEntry(PostgresHistoryPackage.CopyEntryName(table));
        if (entry is null) yield break;
        await using var entryStream = entry.Open();
        await foreach (var row in PostgresCopyBinary.ReadAggregateRowsAsync(entryStream, tagIds, from, to, ct).WithCancellation(ct))
            yield return row;
    }

    // ---------- 归档恢复 ----------

    /// <summary>把归档月恢复到在线库（targetConnectionString 为空）或指定数据库；默认拒绝覆盖该月已有在线数据。</summary>
    public async Task<PostgresArchiveRestoreReport> RestoreToDatabaseAsync(string archiveId, string? targetConnectionString = null,
        bool overwrite = false, CancellationToken cancellationToken = default)
    {
        var path = ResolvePackagePath(archiveId);
        var id = Path.GetFileName(path)[..^PackageSuffix.Length];
        var started = _clock();
        var problems = new List<string>();
        var checks = new List<PostgresRestoreTableVerification>();
        var targetCs = targetConnectionString ?? _connectionString;
        var targetDb = new NpgsqlConnectionStringBuilder(targetCs).Database ?? "";
        var verify = await VerifyCoreAsync(path, cancellationToken);
        if (!verify.Ok)
        {
            problems.Add("归档校验失败，拒绝恢复：" + string.Join("；", verify.Problems));
            return new PostgresArchiveRestoreReport(id, false, targetDb, checks, 0, verify.ActualSha256, problems, started);
        }
        PostgresHistoryArchiveManifest? manifest;
        await using (var zipStream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, useAsync: true))
        await using (var zipRead = new ZipArchive(zipStream, ZipArchiveMode.Read, leaveOpen: false))
            manifest = await PostgresHistoryPackage.ReadZipJsonAsync<PostgresHistoryArchiveManifest>(zipRead, PostgresHistoryPackage.ManifestEntry, cancellationToken);
        if (manifest is null)
        {
            problems.Add("归档清单无法读取");
            return new PostgresArchiveRestoreReport(id, false, targetDb, checks, 0, verify.ActualSha256, problems, started);
        }
        try
        {
            await using var connection = new NpgsqlConnection(targetCs);
            await connection.OpenAsync(cancellationToken);
            await using (var zipStream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, useAsync: true))
            await using (var zipRead = new ZipArchive(zipStream, ZipArchiveMode.Read, leaveOpen: false))
            await using (var transaction = await connection.BeginTransactionAsync(cancellationToken))
            {
                var existingTables = await ListHistoryTablesAsync(connection, transaction, cancellationToken);
                if (existingTables.Count == 0)
                {
                    await PostgresHistorySchema.EnsureSchemaInTransactionAsync(connection, transaction, createTriggers: false, ensureCurrentPartitions: true, cancellationToken);
                }
                else
                {
                    await PostgresHistorySchema.EnsureSchemaInTransactionAsync(connection, transaction, createTriggers: false, ensureCurrentPartitions: false, cancellationToken);
                    var (existingRows, _, _) = await CountMonthRowsAsync(connection, transaction, manifest.FromTs, manifest.ToTs, cancellationToken);
                    if (existingRows > 0 && !overwrite)
                    {
                        await transaction.RollbackAsync(cancellationToken);
                        problems.Add($"目标数据库 {targetDb} 的 {manifest.Year:0000}-{manifest.Month:00} 已有 {existingRows} 行在线数据，拒绝覆盖（如需覆盖请显式 overwrite）");
                        return new PostgresArchiveRestoreReport(id, false, targetDb, checks, 0, verify.ActualSha256, problems, started);
                    }
                    if (existingRows > 0)
                    {
                        foreach (var def in PostgresHistorySchema.PartitionedTables)
                        {
                            await using var delete = new NpgsqlCommand($"DELETE FROM {PostgresHistorySchema.Quote(def.Name)} WHERE \"Ts\" >= {manifest.FromTs} AND \"Ts\" < {manifest.ToTs}", connection, transaction);
                            await delete.ExecuteNonQueryAsync(cancellationToken);
                        }
                    }
                }
                await PostgresHistorySchema.DropDataTriggersAsync(connection, transaction, cancellationToken);
                await PostgresHistorySchema.EnsurePartitionsAsync(connection, transaction, PostgresHistorySchema.HistoryValue, [(manifest.Year, manifest.Month)], cancellationToken);
                await PostgresHistorySchema.EnsurePartitionsAsync(connection, transaction, PostgresHistorySchema.Agg5Min, [(manifest.Year, manifest.Month)], cancellationToken);
                await PostgresHistorySchema.EnsurePartitionsAsync(connection, transaction, PostgresHistorySchema.AggHour, [(manifest.Year, manifest.Month)], cancellationToken);
                foreach (var table in manifest.Tables)
                {
                    var def = PostgresHistorySchema.FindTable(table.Table) ?? throw new InvalidDataException("归档清单包含未知表 " + table.Table);
                    var entryStream = PostgresHistoryPackage.OpenEntryStream(zipRead, table.Entry) ?? throw new InvalidDataException("归档缺少表载荷 " + table.Entry);
                    await using (entryStream)
                        await PostgresHistoryPackage.ImportEntryAsync(connection, transaction, def.Name, def.ColumnsCsv, entryStream, cancellationToken);
                }
                await PostgresHistorySchema.EnsureTriggersAsync(connection, transaction, cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            long restoredRows = 0;
            foreach (var table in manifest.Tables)
            {
                var def = PostgresHistorySchema.FindTable(table.Table)!;
                await using var count = new NpgsqlCommand($"SELECT count(*) FROM {PostgresHistorySchema.Quote(def.Name)} WHERE \"Ts\" >= {manifest.FromTs} AND \"Ts\" < {manifest.ToTs}", connection);
                var actualRows = Convert.ToInt64(await count.ExecuteScalarAsync(cancellationToken));
                var actualHash = await PostgresHistoryPackage.ExportSha256Async(connection, null, def, manifest.FromTs, manifest.ToTs, cancellationToken);
                var rowOk = actualRows == table.RowCount;
                var hashOk = string.Equals(actualHash, table.Sha256, StringComparison.OrdinalIgnoreCase);
                checks.Add(new PostgresRestoreTableVerification(def.Name, table.RowCount, actualRows, rowOk, table.Sha256, actualHash, hashOk));
                restoredRows += actualRows;
                if (!rowOk) problems.Add($"{def.Name}: 归档恢复后行数不一致（期望 {table.RowCount}，实际 {actualRows}）");
                if (!hashOk) problems.Add($"{def.Name}: 归档恢复后载荷 SHA-256 不一致");
            }
            var ok = problems.Count == 0 && checks.All(c => c.RowCountOk && c.ChecksumOk);
            if (ok)
            {
                var existing = LoadStatusRecords().GetValueOrDefault(id);
                SetStatus(new ArchiveStatusRecord(id, Path.GetFileName(path), StatusRestored, verify.ActualSha256,
                    existing?.VerifiedAt ?? _clock(), _clock(), null));
            }
            return new PostgresArchiveRestoreReport(id, ok, targetDb, checks, restoredRows, verify.ActualSha256, problems, _clock());
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            problems.Add("归档恢复失败：" + ex.Message);
            return new PostgresArchiveRestoreReport(id, false, targetDb, checks, 0, verify.ActualSha256, problems, _clock());
        }
    }

    private static async Task<List<string>> ListHistoryTablesAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            SELECT table_name FROM information_schema.tables
            WHERE table_schema = 'public' AND table_name = ANY(@names)
            """, connection, transaction);
        command.Parameters.AddWithValue("names", PostgresHistorySchema.AllTables.Select(x => x.Name).ToArray());
        var result = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) result.Add(reader.GetString(0));
        return result;
    }

    private static async Task<(long Rows, long RawRows, long DistinctTags)> CountMonthRowsAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, long fromTs, long toTs, CancellationToken ct)
    {
        long total = 0, raw = 0;
        foreach (var def in PostgresHistorySchema.PartitionedTables)
        {
            await using var command = new NpgsqlCommand($"SELECT count(*) FROM {PostgresHistorySchema.Quote(def.Name)} WHERE \"Ts\" >= {fromTs} AND \"Ts\" < {toTs}", connection, transaction);
            var count = Convert.ToInt64(await command.ExecuteScalarAsync(ct));
            total += count;
            if (def.Name == PostgresHistorySchema.HistoryValue) raw = count;
        }
        return (total, raw, 0);
    }

    /// <summary>把归档包内容解出到目录（manifest + 各表压缩载荷），用于离线排查/独立恢复。</summary>
    public async Task<(bool Ok, string[] Files, IReadOnlyList<string> Problems)> ExtractToDirectoryAsync(string archiveIdOrFileName, string targetDirectory, bool overwrite, CancellationToken ct = default)
    {
        var path = ResolvePackagePath(archiveIdOrFileName);
        var problems = new List<string>();
        var files = new List<string>();
        var verify = await VerifyCoreAsync(path, ct);
        if (!verify.Ok)
        {
            problems.Add("归档校验失败：" + string.Join("；", verify.Problems));
            return (false, [], problems);
        }
        try
        {
            Directory.CreateDirectory(targetDirectory);
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, useAsync: true);
            await using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
            foreach (var entry in zip.Entries)
            {
                var name = entry.FullName.Replace('\\', '/');
                if (name.Contains("..", StringComparison.Ordinal) || name.StartsWith('/')) continue;
                var target = Path.GetFullPath(Path.Combine(targetDirectory, name));
                var rootFull = Path.GetFullPath(targetDirectory) + Path.DirectorySeparatorChar;
                if (!target.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase)) continue;
                if (File.Exists(target) && !overwrite)
                {
                    problems.Add("目标文件已存在：" + name);
                    continue;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                await using var entryStream = entry.Open();
                await using var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024, useAsync: true);
                await entryStream.CopyToAsync(output, ct);
                files.Add(target);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            problems.Add("解包失败：" + ex.Message);
        }
        return (problems.Count == 0, files.ToArray(), problems);
    }

    public async Task<HistoryArchiveRestoreResult> RestoreAsync(string archiveId, string? targetDirectory = null, bool overwrite = false,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(targetDirectory))
        {
            var report = await RestoreToDatabaseAsync(archiveId, null, overwrite, cancellationToken);
            var restoredFiles = report.Tables.Select(t => t.Table).ToArray();
            return new HistoryArchiveRestoreResult(report.ArchiveId, report.Ok,
                "postgresql:" + report.TargetDatabase, report.ArchiveId + PackageSuffix, restoredFiles,
                report.RestoredRows, 0, report.FileSha256, report.Problems);
        }
        var (ok, files, problems) = await ExtractToDirectoryAsync(archiveId, targetDirectory, overwrite, cancellationToken);
        return new HistoryArchiveRestoreResult(archiveId, ok, targetDirectory, Path.GetFileName(files.FirstOrDefault() ?? archiveId),
            files.Select(Path.GetFileName).ToArray()!, 0, files.Sum(f => new FileInfo(f).Length), "", problems);
    }

    public HistoryArchiveRestoreResult RestoreFile(string archiveFilePath, string targetDirectory, bool overwrite = false)
    {
        var fileName = Path.GetFileName(archiveFilePath);
        if (!TryParseArchiveId(fileName, out _, out _))
            return new HistoryArchiveRestoreResult(fileName, false, targetDirectory, fileName, [], 0, 0, "",
                ["不是 PostgreSQL 历史归档包：" + fileName]);
        var copyDir = Path.Combine(targetDirectory, ".incoming-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(copyDir);
        var staged = Path.Combine(copyDir, fileName);
        File.Copy(archiveFilePath, staged, overwrite: true);
        // 独立恢复文件：不依赖归档根目录，直接用文件所在目录做校验定位。
        var sidecarSource = archiveFilePath + ".sha256";
        if (File.Exists(sidecarSource)) File.Copy(sidecarSource, staged + ".sha256", overwrite: true);
        try
        {
            var verify = VerifyCoreAsync(staged, CancellationToken.None).GetAwaiter().GetResult();
            if (!verify.Ok)
                return new HistoryArchiveRestoreResult(fileName[..^PackageSuffix.Length], false, targetDirectory, fileName, [], 0, 0, verify.ActualSha256,
                    ["归档校验失败：" + string.Join("；", verify.Problems)]);
            var result = ExtractStagedAsync(staged, targetDirectory, overwrite).GetAwaiter().GetResult();
            return new HistoryArchiveRestoreResult(fileName[..^PackageSuffix.Length], result.Ok, targetDirectory, fileName,
                result.Files.Select(Path.GetFileName).ToArray()!, 0, result.Files.Sum(f => new FileInfo(f).Length), verify.ActualSha256, result.Problems);
        }
        finally
        {
            try { Directory.Delete(copyDir, true); } catch { }
        }
    }

    private static async Task<(bool Ok, string[] Files, IReadOnlyList<string> Problems)> ExtractStagedAsync(string stagedPath, string targetDirectory, bool overwrite)
    {
        var problems = new List<string>();
        var files = new List<string>();
        try
        {
            Directory.CreateDirectory(targetDirectory);
            await using var stream = new FileStream(stagedPath, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, useAsync: true);
            await using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
            foreach (var entry in zip.Entries)
            {
                var name = entry.FullName.Replace('\\', '/');
                if (name.Contains("..", StringComparison.Ordinal) || name.StartsWith('/')) continue;
                var target = Path.GetFullPath(Path.Combine(targetDirectory, name));
                if (!target.StartsWith(Path.GetFullPath(targetDirectory) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
                if (File.Exists(target) && !overwrite) { problems.Add("目标文件已存在：" + name); continue; }
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                await using var input = entry.Open();
                await using var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024, useAsync: true);
                await input.CopyToAsync(output);
                files.Add(target);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException) { problems.Add("解包失败：" + ex.Message); }
        return (problems.Count == 0, files.ToArray(), problems);
    }

    public Task<string?> ResolveReadablePathAsync(string archiveId, CancellationToken cancellationToken = default) =>
        Task.FromResult<string?>(null);

    public HistoryArchiveMeasure MeasureArchive()
    {
        try
        {
            if (!Directory.Exists(PackagesRoot)) return new HistoryArchiveMeasure(0, 0, true);
            long bytes = 0;
            var files = 0;
            foreach (var file in new DirectoryInfo(PackagesRoot).EnumerateFiles("*" + PackageSuffix))
            {
                bytes += file.Length;
                files++;
            }
            return new HistoryArchiveMeasure(bytes, files, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "统计 PostgreSQL 归档占用失败");
            return new HistoryArchiveMeasure(0, 0, false);
        }
    }

    // ---------- 清理前快照备份（PG 清理仅删已归档数据；该能力供维护中心统一调用） ----------

    public async Task<HistoryCleanupBackupInfo?> CreateCleanupBackupAsync(HistoryRetentionPreview preview, CancellationToken cancellationToken = default)
    {
        if (_backups is null) return null;
        Directory.CreateDirectory(CleanupBackupRoot);
        var result = await _backups.CreateBackupAsync(CleanupBackupRoot, "pg-precleanup", updateState: false, cancellationToken);
        return new HistoryCleanupBackupInfo(result.FileName, result.FilePath, result.Bytes, result.Sha256, result.Tables.Count, result.TotalRows, result.CreatedAt);
    }

    public Task<int> PruneCleanupBackupsAsync(CancellationToken cancellationToken = default)
    {
        var keep = Math.Max(0, _settings.HistoryCleanupBackupKeep);
        var removed = 0;
        if (!Directory.Exists(CleanupBackupRoot)) return Task.FromResult(0);
        var files = new DirectoryInfo(CleanupBackupRoot).EnumerateFiles("*" + PostgresHistoryBackupService.BackupSuffix)
            .OrderByDescending(f => f.LastWriteTimeUtc).ToList();
        foreach (var file in files.Skip(keep))
        {
            try
            {
                file.Delete();
                var sidecar = file.FullName + PostgresHistoryBackupService.SidecarSuffix;
                if (File.Exists(sidecar)) File.Delete(sidecar);
                removed++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _logger.LogWarning(ex, "删除旧清理前备份失败"); }
        }
        return Task.FromResult(removed);
    }

    public IReadOnlyList<HistoryCleanupBackupInfo> ListCleanupBackups()
    {
        var result = new List<HistoryCleanupBackupInfo>();
        if (!Directory.Exists(CleanupBackupRoot)) return result;
        foreach (var file in new DirectoryInfo(CleanupBackupRoot).EnumerateFiles("*" + PostgresHistoryBackupService.BackupSuffix).OrderByDescending(f => f.LastWriteTimeUtc))
        {
            long rows = 0;
            var fileCount = 0;
            var createdAt = new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero);
            try
            {
                using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
                var entry = zip.GetEntry(PostgresHistoryPackage.ManifestEntry);
                if (entry is not null)
                {
                    using var manifestStream = entry.Open();
                    var manifest = JsonSerializer.Deserialize<PostgresHistoryBackupManifest>(manifestStream, PostgresHistoryPackage.Json);
                    if (manifest is not null) { rows = manifest.TotalRows; fileCount = manifest.Tables.Count; createdAt = manifest.CreatedAt; }
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException) { continue; }
            var sha = File.Exists(file.FullName + PostgresHistoryBackupService.SidecarSuffix)
                ? File.ReadAllText(file.FullName + PostgresHistoryBackupService.SidecarSuffix).Trim().ToLowerInvariant() : "";
            result.Add(new HistoryCleanupBackupInfo(file.Name, file.FullName, file.Length, sha, fileCount, rows, createdAt));
        }
        return result;
    }
}
