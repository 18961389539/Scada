using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data;
using Scada.Data.Infrastructure;

namespace Scada.Engine.History;

/// <summary>
/// SQLite 原始月库的归档实现。每个归档包是自描述 ZIP（manifest.json + payload.db），
/// 包内清单记录载荷 SHA-256、样本数、时间范围与来源月库；包旁 .sha256 记录归档文件哈希。
/// 恢复只依赖归档文件本身；查询按需把归档包解压到只读缓存目录，不触碰在线写入连接。
/// </summary>
public sealed class SqliteHistoryArchive : IHistoryArchive
{
    public const string PackageSuffix = ".archive.zip";
    private const int FormatVersion = 1;
    private const string ManifestEntry = "manifest.json";
    private const string PayloadEntry = "payload.db";
    private const string CleanupBackupKind = "history-precleanup";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> MaterializeLocks = new(StringComparer.OrdinalIgnoreCase);

    private readonly IHistoryDbFactory _factory;
    private readonly ScadaSettings _settings;
    private readonly IHistoryRetentionPolicy _policy;
    private readonly ILogger _logger;
    private readonly Func<DateTimeOffset> _clock;

    public SqliteHistoryArchive(
        IHistoryDbFactory factory,
        IOptions<ScadaSettings> settings,
        IHistoryRetentionPolicy policy,
        ILogger<SqliteHistoryArchive>? logger = null,
        Func<DateTimeOffset>? clock = null)
    {
        _factory = factory;
        _settings = settings.Value;
        _policy = policy;
        _logger = logger ?? NullLogger<SqliteHistoryArchive>.Instance;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public SqliteHistoryArchive(IHistoryDbFactory factory, IOptions<ScadaSettings> settings, ILogger<SqliteHistoryArchive>? logger = null)
        : this(factory, settings, new ConfigurableHistoryRetentionPolicy(settings), logger)
    {
    }

    public string ArchiveRoot => string.IsNullOrWhiteSpace(_settings.HistoryArchiveRoot)
        ? Path.Combine(_factory.HistoryRoot, "_archive")
        : _settings.HistoryArchiveRoot;

    private string PackagesRoot => Path.Combine(ArchiveRoot, "packages");
    private string CacheRoot => Path.Combine(ArchiveRoot, "cache");
    private string CleanupBackupRoot => Path.Combine(ArchiveRoot, "cleanup-backups");
    private TimeZoneInfo Zone => HistoryCalendar.Resolve(_settings.ShiftTimeZone);

    // ---------------------------------------------------------------- catalog / listing

    public async Task<HistoryArchiveCatalog> ListAsync(CancellationToken cancellationToken = default)
    {
        return await Task.Run(() => ListCore(cancellationToken), cancellationToken);
    }

    private HistoryArchiveCatalog ListCore(CancellationToken ct)
    {
        var now = _clock();
        var entries = new List<HistoryArchiveEntry>();
        long totalArchive = 0, totalOriginal = 0, totalSamples = 0;
        var complete = true;
        try
        {
            if (Directory.Exists(PackagesRoot))
            {
                foreach (var path in Directory.EnumerateFiles(PackagesRoot, "*.archive.zip").OrderBy(x => x, StringComparer.Ordinal))
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        var entry = ReadEntry(path);
                        if (entry is null) { complete = false; continue; }
                        entries.Add(entry);
                        totalArchive += entry.ArchiveBytes;
                        totalOriginal += entry.OriginalBytes;
                        totalSamples += entry.SampleCount;
                    }
                    catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
                    {
                        _logger.LogWarning(ex, "读取归档包 {File} 清单失败", path);
                        complete = false;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "扫描归档目录 {Root} 失败", PackagesRoot);
            complete = false;
        }
        return new HistoryArchiveCatalog(now, ArchiveRoot, entries, totalArchive, totalOriginal, totalSamples, complete);
    }

    private HistoryArchiveEntry? ReadEntry(string packagePath)
    {
        var fileName = Path.GetFileName(packagePath);
        var archiveId = fileName[..^PackageSuffix.Length];
        using var zip = ZipFile.OpenRead(packagePath);
        var manifest = ReadManifest(zip);
        if (manifest is null) return null;
        var info = new FileInfo(packagePath);
        var sha = ReadSidecarSha(packagePath) ?? Sha256File(packagePath);
        var verifiedAtPath = packagePath + ".verified";
        string? verifiedAt = null;
        try { if (File.Exists(verifiedAtPath)) verifiedAt = File.ReadAllText(verifiedAtPath).Trim(); }
        catch (IOException) { }
        return new HistoryArchiveEntry(
            manifest.ArchiveId,
            manifest.Kind,
            manifest.Granularity,
            fileName,
            sha,
            manifest.PayloadBytes,
            info.Length,
            manifest.SampleCount,
            manifest.FromTs,
            manifest.ToTs,
            manifest.DistinctTags,
            manifest.CreatedAt,
            manifest.SourceShard,
            manifest.FormatVersion,
            string.IsNullOrEmpty(verifiedAt) ? null : verifiedAt);
    }

    public IReadOnlyList<string> FindArchiveIdsCovering(long from, long to)
    {
        if (to < from) return [];
        var ids = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (year, month) in HistoryCalendar.MonthsOverlapping(from, to, Zone))
        {
            var id = $"raw_{year:0000}{month:00}";
            if (seen.Add(id) && File.Exists(PackagePath(id))) ids.Add(id);
        }
        // 日包按 UTC 日切分；限制扫描天数，避免异常超长区间生成海量文件名。
        var firstDay = Math.Max(0, from / 86_400_000L);
        var lastDay = Math.Max(firstDay, to / 86_400_000L);
        if (lastDay - firstDay <= 3700)
        {
            for (var day = firstDay; day <= lastDay; day++)
            {
                var date = DateTimeOffset.FromUnixTimeMilliseconds(day * 86_400_000L).UtcDateTime;
                var id = $"raw_{date:yyyyMMdd}";
                if (seen.Add(id) && File.Exists(PackagePath(id))) ids.Add(id);
            }
        }
        return ids;
    }

    // ---------------------------------------------------------------- archiving

    public Task<bool> HasEligibleArchiveWorkAsync(DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        if (!_settings.HistoryArchiveEnabled) return Task.FromResult(false);
        var candidates = EligibleShards(now);
        return Task.FromResult(candidates.Count > 0);
    }

    public async Task<IReadOnlyList<HistoryArchiveResult>> ArchiveEligibleAsync(DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        if (!_settings.HistoryArchiveEnabled) return [];
        return await Task.Run(() => ArchiveEligibleCore(now, cancellationToken), cancellationToken);
    }

    private List<(int Year, int Month, string Path)> EligibleShards(DateTimeOffset now)
    {
        var result = new List<(int, int, string)>();
        if (!Directory.Exists(_factory.HistoryRoot)) return result;
        var current = HistoryCalendar.MonthOf(now.ToUnixTimeMilliseconds(), Zone);
        foreach (var path in Directory.EnumerateFiles(_factory.HistoryRoot, "raw_*.db").OrderBy(x => x, StringComparer.Ordinal))
        {
            if (!TryParseRawShard(path, out var year, out var month)) continue;
            if (year > current.Year || (year == current.Year && month >= current.Month)) continue; // 未结束的当月不归档
            // 月库按班次时区切月：结束时刻用该时区下下月 1 日 0 点换算成 UTC。
            var localEnd = new DateTime(year, month, 1, 0, 0, 0, DateTimeKind.Unspecified).AddMonths(1);
            var shardEnd = new DateTimeOffset(localEnd, Zone.GetUtcOffset(localEnd));
            if ((now - shardEnd).TotalDays < Math.Max(1, _settings.HistoryArchiveAfterDays)) continue;
            result.Add((year, month, path));
        }
        return result;
    }

    private IReadOnlyList<HistoryArchiveResult> ArchiveEligibleCore(DateTimeOffset now, CancellationToken ct)
    {
        var results = new List<HistoryArchiveResult>();
        foreach (var (year, month, path) in EligibleShards(now))
        {
            ct.ThrowIfCancellationRequested();
            if (HasPendingFiveMinute(year, month))
            {
                _logger.LogInformation("原始月库 raw_{Year}{Month:00}.db 尚有待聚合窗口，暂不归档", year, month);
                continue;
            }
            var result = ArchiveRawMonthCore(year, month, ct);
            if (result.Ok && File.Exists(path))
                _logger.LogWarning("原始月库 raw_{Year}{Month:00}.db 已归档，但移出在线库未完成", year, month);
            results.Add(result);
        }
        return results;
    }

    public Task<HistoryArchiveResult> ArchiveRawMonthAsync(int year, int month, CancellationToken cancellationToken = default)
    {
        if (month is < 1 or > 12) throw new ArgumentOutOfRangeException(nameof(month), month, "month 必须在 1～12 之间");
        return Task.Run(() => ArchiveRawMonthCore(year, month, cancellationToken), cancellationToken);
    }

    private HistoryArchiveResult ArchiveRawMonthCore(int year, int month, CancellationToken ct)
    {
        var archiveId = $"raw_{year:0000}{month:00}";
        var shardName = $"raw_{year:0000}{month:00}.db";
        var sourcePath = _factory.GetRawPath(year, month);
        if (!File.Exists(sourcePath))
        {
            var existing = TryReadExisting(PackagePath(archiveId), expectedSamples: -1, sourceShard: shardName, ignoreCount: true);
            return existing ?? Failure(archiveId, shardName, "原始月库不存在，且没有可用的归档包");
        }

        Directory.CreateDirectory(PackagesRoot);
        var workDir = Path.Combine(Path.GetTempPath(), "scada-archive-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workDir);
        try
        {
            var snapshot = Path.Combine(workDir, "snapshot.db");
            // 用 SQLite 在线备份拿一致快照：即使月库仍有连接读取 WAL，也得到完整页视图。
            CopyDatabase(sourcePath, snapshot);
            var stats = ReadRawStats(snapshot, null, null);
            if (stats.Count == 0)
            {
                // 空月库：没有可归档样本，直接移出在线库即可（不留无意义归档包）。
                return TryDeleteActiveShard(year, month, sourcePath, out var emptyError)
                    ? new HistoryArchiveResult(archiveId, shardName, true, false, 0, 0, 1d, string.Empty, 0, 0,
                        ["原始月库没有样本，未生成归档包"])
                    : Failure(archiveId, shardName, emptyError);
            }
            var granularity = _settings.HistoryArchiveGranularity;
            var result = granularity == HistoryArchiveGranularity.Day
                ? ArchiveAsDays(archiveId, shardName, snapshot, stats, workDir, ct)
                : ArchiveAsMonth(archiveId, shardName, snapshot, stats, ct);
            if (!result.Ok) return result; // 归档/校验失败：在线月库原样保留
            if (!TryDeleteActiveShard(year, month, sourcePath, out var error))
            {
                _logger.LogWarning("归档包 {ArchiveId} 已校验通过，但移出在线月库失败：{Error}", archiveId, error);
                return result with { Problems = result.Problems.Concat([error]).ToArray() };
            }
            return result;
        }
        finally
        {
            TryDeleteDirectory(workDir);
        }
    }

    private HistoryArchiveResult ArchiveAsMonth(string archiveId, string shardName, string snapshot, RawShardStats stats, CancellationToken ct)
    {
        var packagePath = PackagePath(archiveId);
        var existing = TryReadExisting(packagePath, stats.Count, shardName);
        if (existing is not null) return existing with { Created = false };
        return WritePackage(packagePath, archiveId, "raw", "month", shardName, stats.MinTs, stats.MaxTs, stats, snapshot, ct);
    }

    private HistoryArchiveResult ArchiveAsDays(string monthArchiveId, string shardName, string snapshot, RawShardStats monthStats, string workDir, CancellationToken ct)
    {
        var days = ReadRawDayBuckets(snapshot);
        var problems = new List<string>();
        var packages = new List<HistoryArchiveResult>();
        long original = 0, archive = 0, samples = 0;
        foreach (var day in days)
        {
            ct.ThrowIfCancellationRequested();
            var dayStart = day.Day * 86_400_000L;
            var date = DateTimeOffset.FromUnixTimeMilliseconds(dayStart).UtcDateTime;
            var archiveId = $"raw_{date:yyyyMMdd}";
            var packagePath = PackagePath(archiveId);
            var stats = new RawShardStats(day.Count, day.MinTs, day.MaxTs, day.Tags);
            var existing = TryReadExisting(packagePath, stats.Count, shardName);
            if (existing is not null)
            {
                packages.Add(existing with { Created = false });
                original += existing.OriginalBytes;
                archive += existing.ArchiveBytes;
                samples += existing.SampleCount;
                continue;
            }
            var dayPayload = Path.Combine(workDir, archiveId + ".db");
            BuildDayPayload(snapshot, dayPayload, dayStart, dayStart + 86_400_000L);
            var written = WritePackage(packagePath, archiveId, "raw", "day", shardName, day.MinTs, day.MaxTs, stats, dayPayload, ct);
            packages.Add(written);
            original += written.OriginalBytes;
            archive += written.ArchiveBytes;
            samples += written.SampleCount;
            if (!written.Ok) problems.AddRange(written.Problems);
        }
        var ok = problems.Count == 0 && packages.Count > 0 && packages.All(x => x.Ok);
        var compositeSha = CompositeSha(packages);
        return new HistoryArchiveResult(
            packages.Count == 1 ? packages[0].ArchiveId : monthArchiveId,
            packages.Count == 1 ? packages[0].FileName : $"{monthArchiveId}:{packages.Count}day",
            ok,
            packages.Any(x => x.Created),
            original,
            archive,
            original > 0 ? (double)archive / original : 1d,
            compositeSha,
            samples,
            packages.Count,
            problems);
    }

    private HistoryArchiveResult WritePackage(
        string packagePath, string archiveId, string kind, string granularity, string sourceShard,
        long fromTs, long toTs, RawShardStats stats, string payloadPath, CancellationToken ct)
    {
        var payloadBytes = new FileInfo(payloadPath).Length;
        var payloadSha = Sha256File(payloadPath);
        var manifest = new HistoryArchiveManifest(FormatVersion, archiveId, kind, granularity, sourceShard,
            fromTs, toTs, stats.Count, stats.Tags, payloadBytes, payloadSha, _clock());
        var tempZip = packagePath + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            using (var zip = ZipFile.Open(tempZip, ZipArchiveMode.Create))
            {
                AddTextEntry(zip, ManifestEntry, JsonSerializer.SerializeToUtf8Bytes(manifest, Json), CompressionLevel.Optimal);
                AddFileEntry(zip, PayloadEntry, payloadPath, CompressionLevel.Optimal);
            }
            ct.ThrowIfCancellationRequested();
            var archiveSha = Sha256File(tempZip);
            var archiveBytes = new FileInfo(tempZip).Length;
            var sidecar = packagePath + ".sha256";
            File.Move(tempZip, packagePath, overwrite: true);
            File.WriteAllText(sidecar, archiveSha + "  " + Path.GetFileName(packagePath) + "\n");
            var verify = VerifyFile(packagePath);
            if (!verify.Ok)
            {
                TryDelete(packagePath);
                TryDelete(sidecar);
                return new HistoryArchiveResult(archiveId, Path.GetFileName(packagePath), false, false,
                    payloadBytes, archiveBytes, payloadBytes > 0 ? (double)archiveBytes / payloadBytes : 1d,
                    archiveSha, stats.Count, 1, verify.Problems);
            }
            File.WriteAllText(packagePath + ".verified", _clock().ToString("O", CultureInfo.InvariantCulture));
            return new HistoryArchiveResult(archiveId, Path.GetFileName(packagePath), true, true, payloadBytes, archiveBytes,
                payloadBytes > 0 ? (double)archiveBytes / payloadBytes : 1d, archiveSha, stats.Count, 1, []);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            TryDelete(tempZip);
            _logger.LogError(ex, "写入归档包 {ArchiveId} 失败", archiveId);
            return Failure(archiveId, Path.GetFileName(packagePath), ex.Message);
        }
    }

    private HistoryArchiveResult? TryReadExisting(string packagePath, long expectedSamples, string sourceShard, bool ignoreCount = false)
    {
        if (!File.Exists(packagePath)) return null;
        try
        {
            using var zip = ZipFile.OpenRead(packagePath);
            var manifest = ReadManifest(zip);
            if (manifest is null || (!ignoreCount && manifest.SampleCount != expectedSamples) || !string.Equals(manifest.SourceShard, sourceShard, StringComparison.OrdinalIgnoreCase))
                return null;
            var verify = VerifyFile(packagePath);
            if (!verify.Ok) return null;
            var info = new FileInfo(packagePath);
            var sha = ReadSidecarSha(packagePath) ?? Sha256File(packagePath);
            return new HistoryArchiveResult(manifest.ArchiveId, Path.GetFileName(packagePath), true, false,
                manifest.PayloadBytes, info.Length, manifest.PayloadBytes > 0 ? (double)info.Length / manifest.PayloadBytes : 1d,
                sha, manifest.SampleCount, 1, []);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void BuildDayPayload(string sourceSnapshot, string dayPath, long fromInclusive, long toExclusive)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dayPath, Pooling = false }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            ATTACH DATABASE $src AS src;
            CREATE TABLE HistoryValue (
                TagId INTEGER NOT NULL,
                Ts INTEGER NOT NULL,
                Value REAL NOT NULL,
                Quality INTEGER NOT NULL,
                Text TEXT NULL,
                Simulated INTEGER NOT NULL,
                CONSTRAINT PK_HistoryValue PRIMARY KEY (TagId, Ts)
            );
            CREATE INDEX IX_HistoryValue_Ts ON HistoryValue (Ts);
            INSERT INTO HistoryValue (TagId, Ts, Value, Quality, Text, Simulated)
                SELECT TagId, Ts, Value, Quality, Text, Simulated FROM src.HistoryValue WHERE Ts >= $from AND Ts < $to;
            DETACH DATABASE src;
            """;
        command.Parameters.AddWithValue("$src", sourceSnapshot);
        command.Parameters.AddWithValue("$from", fromInclusive);
        command.Parameters.AddWithValue("$to", toExclusive);
        command.ExecuteNonQuery();
    }

    private static RawShardStats ReadRawStats(string dbPath, long? from, long? to)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = from is null
            ? "SELECT COUNT(*), COALESCE(MIN(Ts), 0), COALESCE(MAX(Ts), 0), COUNT(DISTINCT TagId) FROM HistoryValue"
            : "SELECT COUNT(*), COALESCE(MIN(Ts), 0), COALESCE(MAX(Ts), 0), COUNT(DISTINCT TagId) FROM HistoryValue WHERE Ts >= $from AND Ts < $to";
        if (from is not null) command.Parameters.AddWithValue("$from", from.Value);
        if (to is not null) command.Parameters.AddWithValue("$to", to.Value);
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? new RawShardStats(reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetInt32(3))
            : new RawShardStats(0, 0, 0, 0);
    }

    private static List<RawDayBucket> ReadRawDayBuckets(string dbPath)
    {
        var result = new List<RawDayBucket>();
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        // SQLite 整数除法向下取整；对正时间戳（1970 之后）即 UTC 日序号。
        command.CommandText = "SELECT Ts / 86400000 AS Day, COUNT(*), MIN(Ts), MAX(Ts), COUNT(DISTINCT TagId) FROM HistoryValue GROUP BY Day ORDER BY Day";
        using var reader = command.ExecuteReader();
        while (reader.Read())
            result.Add(new RawDayBucket(reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3), reader.GetInt32(4)));
        return result;
    }

    // ---------------------------------------------------------------- verification

    public Task<HistoryArchiveVerification> VerifyAsync(string archiveId, CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            var path = PackagePath(archiveId);
            if (!File.Exists(path))
                return new HistoryArchiveVerification(archiveId, archiveId + PackageSuffix, false, false, false, false, false,
                    string.Empty, string.Empty, 0, ["归档包不存在"], _clock());
            return VerifyFile(path);
        }, cancellationToken);
    }

    private HistoryArchiveVerification VerifyFile(string packagePath)
    {
        var checkedAt = _clock();
        var archiveId = Path.GetFileName(packagePath);
        if (archiveId.EndsWith(PackageSuffix, StringComparison.Ordinal)) archiveId = archiveId[..^PackageSuffix.Length];
        var problems = new List<string>();
        var expectedSha = ReadSidecarSha(packagePath);
        var actualSha = Sha256File(packagePath);
        var archiveHashOk = string.IsNullOrEmpty(expectedSha) || string.Equals(expectedSha, actualSha, StringComparison.OrdinalIgnoreCase);
        if (!archiveHashOk) problems.Add($"归档文件 SHA-256 不匹配：期望 {expectedSha}，实际 {actualSha}");
        bool payloadHashOk = false, integrityOk = false, countOk = false;
        long sampleCount = 0;
        string payloadSha = string.Empty;
        string? temp = null;
        try
        {
            using var zip = ZipFile.OpenRead(packagePath);
            var manifest = ReadManifest(zip);
            if (manifest is null)
            {
                problems.Add("归档包缺少可解析的 manifest.json");
            }
            else
            {
                var payloadEntry = zip.GetEntry(PayloadEntry);
                if (payloadEntry is null)
                {
                    problems.Add("归档包缺少 payload.db");
                }
                else
                {
                    temp = Path.Combine(Path.GetTempPath(), "scada-archive-verify-" + Guid.NewGuid().ToString("N") + ".db");
                    using (var input = payloadEntry.Open())
                    using (var output = File.Create(temp))
                    using (var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
                    {
                        var buffer = new byte[81920];
                        int read;
                        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            output.Write(buffer, 0, read);
                            sha.AppendData(buffer, 0, read);
                        }
                        payloadSha = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
                    }
                    payloadHashOk = string.Equals(payloadSha, manifest.PayloadSha256, StringComparison.OrdinalIgnoreCase);
                    if (!payloadHashOk) problems.Add($"载荷 SHA-256 不匹配：清单 {manifest.PayloadSha256}，实际 {payloadSha}");
                    var integrity = CheckIntegrity(temp);
                    integrityOk = integrity.Ok;
                    if (!integrityOk) problems.Add("SQLite 完整性检查失败：" + string.Join("; ", integrity.Problems));
                    sampleCount = integrity.Count;
                    countOk = sampleCount == manifest.SampleCount;
                    if (!countOk) problems.Add($"样本数不匹配：清单 {manifest.SampleCount}，实际 {sampleCount}");
                }
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or SqliteException)
        {
            problems.Add("读取归档包失败：" + ex.Message);
        }
        finally
        {
            if (temp is not null) TryDelete(temp);
        }
        var ok = archiveHashOk && payloadHashOk && integrityOk && countOk && problems.Count == 0;
        return new HistoryArchiveVerification(archiveId, Path.GetFileName(packagePath), ok, archiveHashOk, payloadHashOk,
            integrityOk, countOk, expectedSha ?? string.Empty, actualSha, sampleCount, problems, checkedAt);
    }

    private static (bool Ok, long Count, IReadOnlyList<string> Problems) CheckIntegrity(string dbPath)
    {
        var problems = new List<string>();
        try
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            connection.Open();
            using (var check = connection.CreateCommand())
            {
                check.CommandText = "PRAGMA integrity_check";
                using var reader = check.ExecuteReader();
                while (reader.Read())
                {
                    var line = reader.GetString(0);
                    if (!string.Equals(line, "ok", StringComparison.OrdinalIgnoreCase)) problems.Add(line);
                }
            }
            using var count = connection.CreateCommand();
            count.CommandText = "SELECT COUNT(*) FROM HistoryValue";
            var rows = Convert.ToInt64(count.ExecuteScalar() ?? 0L, CultureInfo.InvariantCulture);
            return (problems.Count == 0, rows, problems);
        }
        catch (SqliteException ex)
        {
            problems.Add(ex.Message);
            return (false, 0, problems);
        }
    }

    // ---------------------------------------------------------------- restore

    public Task<HistoryArchiveRestoreResult> RestoreAsync(string archiveId, string? targetDirectory = null, bool overwrite = false,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() => RestoreCore(archiveId, targetDirectory, overwrite), cancellationToken);
    }

    private HistoryArchiveRestoreResult RestoreCore(string archiveId, string? targetDirectory, bool overwrite)
    {
        var packagePath = PackagePath(archiveId);
        if (!File.Exists(packagePath))
            return RestoreFailure(archiveId, targetDirectory ?? _factory.HistoryRoot, "归档包不存在");
        var toHistory = string.IsNullOrWhiteSpace(targetDirectory)
            || string.Equals(Path.GetFullPath(targetDirectory), Path.GetFullPath(_factory.HistoryRoot), StringComparison.OrdinalIgnoreCase);
        if (!toHistory)
            return RestoreStandalone(packagePath, targetDirectory!, overwrite);

        var verify = VerifyFile(packagePath);
        if (!verify.Ok)
            return RestoreFailure(archiveId, _factory.HistoryRoot, verify.Problems.ToArray());
        HistoryArchiveManifest? manifest;
        using (var zip = ZipFile.OpenRead(packagePath)) manifest = ReadManifest(zip);
        if (manifest is null) return RestoreFailure(archiveId, _factory.HistoryRoot, "归档包缺少清单");
        var temp = Path.Combine(Path.GetTempPath(), "scada-archive-restore-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            ExtractPayload(packagePath, temp);
            if (string.Equals(manifest.Granularity, "day", StringComparison.OrdinalIgnoreCase))
                return MergeDayIntoHistory(archiveId, manifest, temp);
            return RestoreMonthIntoHistory(archiveId, manifest, temp, overwrite);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or SqliteException)
        {
            return RestoreFailure(archiveId, _factory.HistoryRoot, ex.Message);
        }
        finally
        {
            TryDelete(temp);
        }
    }

    private HistoryArchiveRestoreResult RestoreMonthIntoHistory(string archiveId, HistoryArchiveManifest manifest, string payloadPath, bool overwrite)
    {
        var targetPath = Path.Combine(_factory.HistoryRoot, manifest.SourceShard);
        if (File.Exists(targetPath) && !overwrite)
            return RestoreFailure(archiveId, _factory.HistoryRoot, $"目标月库已存在：{manifest.SourceShard}（如需覆盖请显式确认）");
        Directory.CreateDirectory(_factory.HistoryRoot);
        _factory.ReleaseFile(targetPath);
        TryDelete(targetPath + "-wal");
        TryDelete(targetPath + "-shm");
        File.Copy(payloadPath, targetPath, overwrite: true);
        return new HistoryArchiveRestoreResult(archiveId, true, _factory.HistoryRoot, manifest.SourceShard,
            [manifest.SourceShard], manifest.SampleCount, manifest.PayloadBytes, manifest.PayloadSha256, []);
    }

    private HistoryArchiveRestoreResult MergeDayIntoHistory(string archiveId, HistoryArchiveManifest manifest, string payloadPath)
    {
        // 日包 ID 形如 raw_YYYYMMDD；合并回所属班次时区的月库。
        if (archiveId.Length < 12 || !int.TryParse(archiveId.AsSpan(4, 4), out var year) || !int.TryParse(archiveId.AsSpan(8, 2), out var month))
            return RestoreFailure(archiveId, _factory.HistoryRoot, "日包 ID 无法解析所属月份");
        var merged = MergePayloadIntoMonth(year, month, payloadPath);
        var targetPath = _factory.GetRawPath(year, month);
        return new HistoryArchiveRestoreResult(archiveId, true, _factory.HistoryRoot, Path.GetFileName(targetPath),
            [Path.GetFileName(targetPath)], merged, manifest.PayloadBytes, manifest.PayloadSha256, []);
    }

    internal long MergePayloadIntoMonth(int year, int month, string payloadPath)
    {
        using var db = _factory.CreateRaw(year, month);
        var targetPath = _factory.GetRawPath(year, month);
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = targetPath, Pooling = false, DefaultTimeout = 30 }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            ATTACH DATABASE $src AS src;
            INSERT OR IGNORE INTO HistoryValue (TagId, Ts, Value, Quality, Text, Simulated)
                SELECT TagId, Ts, Value, Quality, Text, Simulated FROM src.HistoryValue;
            SELECT changes();
            DETACH DATABASE src;
            """;
        command.Parameters.AddWithValue("$src", payloadPath);
        var inserted = Convert.ToInt64(command.ExecuteScalar() ?? 0L, CultureInfo.InvariantCulture);
        return inserted;
    }

    private HistoryArchiveRestoreResult RestoreStandalone(string packagePath, string targetDirectory, bool overwrite)
    {
        using var zip = ZipFile.OpenRead(packagePath);
        var manifest = ReadManifest(zip);
        if (manifest is null) return RestoreFailure("unknown", targetDirectory, "归档包缺少清单");
        var name = manifest.Granularity.Equals("day", StringComparison.OrdinalIgnoreCase) && !manifest.SourceShard.Contains(Path.GetFileNameWithoutExtension(packagePath), StringComparison.OrdinalIgnoreCase)
            ? manifest.ArchiveId + ".db"
            : manifest.SourceShard;
        var temp = Path.Combine(Path.GetTempPath(), "scada-archive-restore-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            ExtractPayload(packagePath, temp);
            var check = CheckIntegrity(temp);
            if (!check.Ok) return RestoreFailure(manifest.ArchiveId, targetDirectory, check.Problems.ToArray());
            Directory.CreateDirectory(targetDirectory);
            var target = Path.Combine(targetDirectory, name);
            if (File.Exists(target) && !overwrite)
                return RestoreFailure(manifest.ArchiveId, targetDirectory, $"目标文件已存在：{name}");
            File.Copy(temp, target, overwrite: true);
            return new HistoryArchiveRestoreResult(manifest.ArchiveId, true, targetDirectory, name, [name],
                check.Count, manifest.PayloadBytes, manifest.PayloadSha256, []);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or SqliteException)
        {
            return RestoreFailure(manifest.ArchiveId, targetDirectory, ex.Message);
        }
        finally
        {
            TryDelete(temp);
        }
    }

    public HistoryArchiveRestoreResult RestoreFile(string archiveFilePath, string targetDirectory, bool overwrite = false)
    {
        if (!File.Exists(archiveFilePath)) return RestoreFailure("unknown", targetDirectory, "归档文件不存在");
        if (string.IsNullOrWhiteSpace(targetDirectory)) return RestoreFailure("unknown", targetDirectory, "目标目录不能为空");
        try
        {
            using var zip = ZipFile.OpenRead(archiveFilePath);
            var manifestEntry = zip.GetEntry(ManifestEntry);
            if (manifestEntry is null) return RestoreFailure("unknown", targetDirectory, "归档文件缺少 manifest.json");
            using var doc = JsonDocument.Parse(manifestEntry.Open());
            if (doc.RootElement.TryGetProperty("files", out var filesElement) && filesElement.ValueKind == JsonValueKind.Array)
                return RestoreCleanupBackupFile(archiveFilePath, zip, doc.RootElement, targetDirectory, overwrite);
            if (zip.GetEntry(PayloadEntry) is null) return RestoreFailure("unknown", targetDirectory, "归档文件缺少 payload.db");
            return RestoreStandalone(archiveFilePath, targetDirectory, overwrite);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            return RestoreFailure("unknown", targetDirectory, ex.Message);
        }
    }

    // ---------------------------------------------------------------- cleanup pre-backup

    public Task<HistoryCleanupBackupInfo?> CreateCleanupBackupAsync(HistoryRetentionPreview preview, CancellationToken cancellationToken = default)
    {
        return Task.Run(() => CreateCleanupBackupCore(preview, cancellationToken), cancellationToken);
    }

    private HistoryCleanupBackupInfo? CreateCleanupBackupCore(HistoryRetentionPreview preview, CancellationToken ct)
    {
        var rawFiles = preview.RawFiles?.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray() ?? [];
        var aggFiles = preview.AggregateFilesToChange?.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray() ?? [];
        if (rawFiles.Length == 0 && aggFiles.Length == 0) return null;
        Directory.CreateDirectory(CleanupBackupRoot);
        var now = _clock();
        var fileName = $"history-precleanup-{now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}.zip";
        var finalPath = Path.Combine(CleanupBackupRoot, fileName);
        var tempZip = finalPath + ".tmp";
        var workDir = Path.Combine(Path.GetTempPath(), "scada-precleanup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workDir);
        try
        {
            var files = new List<CleanupBackupFile>();
            long totalRows = 0;
            using (var zip = ZipFile.Open(tempZip, ZipArchiveMode.Create))
            {
                foreach (var name in rawFiles)
                {
                    ct.ThrowIfCancellationRequested();
                    var source = Path.Combine(_factory.HistoryRoot, name);
                    if (!File.Exists(source)) continue;
                    var snapshot = Path.Combine(workDir, name);
                    CopyDatabase(source, snapshot);
                    var rows = CountTable(snapshot, "HistoryValue");
                    files.Add(new CleanupBackupFile(name, new FileInfo(snapshot).Length, Sha256File(snapshot), rows));
                    totalRows += rows;
                    AddFileEntry(zip, name, snapshot, CompressionLevel.Optimal);
                }
                foreach (var name in aggFiles)
                {
                    ct.ThrowIfCancellationRequested();
                    var source = Path.Combine(_factory.HistoryRoot, name);
                    if (!File.Exists(source)) continue;
                    var snapshot = Path.Combine(workDir, name);
                    CopyDatabase(source, snapshot);
                    var rows = CountTable(snapshot, "Agg5Min") + CountTable(snapshot, "AggHour");
                    files.Add(new CleanupBackupFile(name, new FileInfo(snapshot).Length, Sha256File(snapshot), rows));
                    totalRows += rows;
                    AddFileEntry(zip, name, snapshot, CompressionLevel.Optimal);
                }
                var manifest = new CleanupBackupManifest(CleanupBackupKind, now, files, totalRows);
                AddTextEntry(zip, ManifestEntry, JsonSerializer.SerializeToUtf8Bytes(manifest, Json), CompressionLevel.Optimal);
            }
            var bytes = new FileInfo(tempZip).Length;
            var sha = Sha256File(tempZip);
            File.Move(tempZip, finalPath, overwrite: true);
            return new HistoryCleanupBackupInfo(fileName, finalPath, bytes, sha, files.Count, totalRows, now);
        }
        finally
        {
            TryDelete(tempZip);
            TryDeleteDirectory(workDir);
        }
    }

    private HistoryArchiveRestoreResult RestoreCleanupBackupFile(string archiveFilePath, ZipArchive zip, JsonElement root, string targetDirectory, bool overwrite)
    {
        var problems = new List<string>();
        var restored = new List<string>();
        long bytes = 0, rows = 0;
        if (!root.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array)
            return RestoreFailure("cleanup-backup", targetDirectory, "清理前备份清单无效");
        Directory.CreateDirectory(targetDirectory);
        foreach (var item in files.EnumerateArray())
        {
            var name = item.GetProperty("name").GetString();
            var expected = item.GetProperty("sha256").GetString() ?? string.Empty;
            var expectedRows = item.TryGetProperty("rows", out var r) ? r.GetInt64() : 0;
            if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                problems.Add("清单包含无效文件名");
                continue;
            }
            var entry = zip.GetEntry(name);
            if (entry is null) { problems.Add($"备份包缺少 {name}"); continue; }
            var target = Path.Combine(targetDirectory, name);
            if (File.Exists(target) && !overwrite) { problems.Add($"目标文件已存在：{name}"); continue; }
            var temp = Path.Combine(Path.GetTempPath(), "scada-restore-cleanup-" + Guid.NewGuid().ToString("N") + ".db");
            try
            {
                string actualSha;
                using (var input = entry.Open())
                using (var output = File.Create(temp))
                using (var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
                {
                    var buffer = new byte[81920];
                    int read;
                    while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        output.Write(buffer, 0, read);
                        sha.AppendData(buffer, 0, read);
                    }
                    actualSha = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
                }
                if (!string.Equals(actualSha, expected, StringComparison.OrdinalIgnoreCase))
                {
                    problems.Add($"{name} SHA-256 不匹配");
                    continue;
                }
                var table = name.StartsWith("agg_", StringComparison.OrdinalIgnoreCase) ? "Agg5Min" : "HistoryValue";
                using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = temp, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()))
                {
                    connection.Open();
                    using var check = connection.CreateCommand();
                    check.CommandText = "PRAGMA integrity_check";
                    var checkResult = Convert.ToString(check.ExecuteScalar(), CultureInfo.InvariantCulture);
                    if (!string.Equals(checkResult, "ok", StringComparison.OrdinalIgnoreCase))
                    {
                        problems.Add($"{name} 完整性检查失败：{checkResult}");
                        continue;
                    }
                }
                File.Move(temp, target, overwrite: true);
                restored.Add(name);
                bytes += new FileInfo(target).Length;
                rows += expectedRows;
            }
            finally
            {
                TryDelete(temp);
            }
        }
        var archiveSha = Sha256File(archiveFilePath);
        return new HistoryArchiveRestoreResult("cleanup-backup", problems.Count == 0 && restored.Count > 0, targetDirectory,
            restored.FirstOrDefault() ?? string.Empty, restored, rows, bytes, archiveSha, problems);
    }

    public Task<int> PruneCleanupBackupsAsync(CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            var keep = Math.Max(1, _settings.HistoryCleanupBackupKeep);
            var backups = ListCleanupBackups();
            var removed = 0;
            foreach (var backup in backups.Skip(keep))
            {
                if (TryDelete(backup.FullPath)) removed++;
            }
            return removed;
        }, cancellationToken);
    }

    public IReadOnlyList<HistoryCleanupBackupInfo> ListCleanupBackups()
    {
        var result = new List<HistoryCleanupBackupInfo>();
        if (!Directory.Exists(CleanupBackupRoot)) return result;
        foreach (var path in Directory.EnumerateFiles(CleanupBackupRoot, "history-precleanup-*.zip"))
        {
            try
            {
                var info = new FileInfo(path);
                result.Add(new HistoryCleanupBackupInfo(info.Name, info.FullName, info.Length,
                    ReadSidecarSha(path) ?? string.Empty, 0, 0,
                    new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return result.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.FileName, StringComparer.Ordinal).ToArray();
    }

    // ---------------------------------------------------------------- prune

    public Task<HistoryArchivePruneResult> PruneAsync(DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            var cutoff = _policy.ArchiveCutoff(now);
            if (cutoff is null || !Directory.Exists(PackagesRoot)) return new HistoryArchivePruneResult(0, 0, []);
            var removed = new List<string>();
            long freed = 0;
            foreach (var path in Directory.EnumerateFiles(PackagesRoot, "*.archive.zip").OrderBy(x => x, StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    using var zip = ZipFile.OpenRead(path);
                    var manifest = ReadManifest(zip);
                    if (manifest is null || manifest.CreatedAt >= cutoff.Value) continue;
                    var bytes = new FileInfo(path).Length;
                    if (TryDelete(path))
                    {
                        TryDelete(path + ".sha256");
                        TryDelete(path + ".verified");
                        TryDelete(Path.Combine(CacheRoot, manifest.ArchiveId + ".db"));
                        TryDelete(Path.Combine(CacheRoot, manifest.ArchiveId + ".db.verified"));
                        removed.Add(manifest.ArchiveId);
                        freed += bytes;
                    }
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    _logger.LogWarning(ex, "清理过期归档包 {File} 失败", path);
                }
            }
            return new HistoryArchivePruneResult(removed.Count, freed, removed);
        }, cancellationToken);
    }

    // ---------------------------------------------------------------- read-through cache

    public Task<string?> ResolveReadablePathAsync(string archiveId, CancellationToken cancellationToken = default)
    {
        return Task.Run(() => ResolveReadablePathCore(archiveId), cancellationToken);
    }

    private string? ResolveReadablePathCore(string archiveId)
    {
        var packagePath = PackagePath(archiveId);
        if (!File.Exists(packagePath)) return null;
        var cachePath = Path.Combine(CacheRoot, archiveId + ".db");
        var markerPath = cachePath + ".verified";
        HistoryArchiveManifest? manifest;
        try
        {
            using var zip = ZipFile.OpenRead(packagePath);
            manifest = ReadManifest(zip);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            throw new InvalidDataException($"归档包 {archiveId} 无法读取：{ex.Message}", ex);
        }
        if (manifest is null) throw new InvalidDataException($"归档包 {archiveId} 缺少 manifest.json");
        if (File.Exists(cachePath) && File.Exists(markerPath) && string.Equals(File.ReadAllText(markerPath).Trim(), manifest.PayloadSha256, StringComparison.OrdinalIgnoreCase))
            return cachePath;

        var gate = MaterializeLocks.GetOrAdd(cachePath, _ => new SemaphoreSlim(1, 1));
        gate.Wait();
        try
        {
            if (File.Exists(cachePath) && File.Exists(markerPath) && string.Equals(File.ReadAllText(markerPath).Trim(), manifest.PayloadSha256, StringComparison.OrdinalIgnoreCase))
                return cachePath;
            Directory.CreateDirectory(CacheRoot);
            var sidecarSha = ReadSidecarSha(packagePath);
            if (!string.IsNullOrEmpty(sidecarSha))
            {
                var actual = Sha256File(packagePath);
                if (!string.Equals(actual, sidecarSha, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"归档包 {archiveId} 文件 SHA-256 不匹配，拒绝解压");
            }
            var temp = cachePath + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
            try
            {
                using (var zip = ZipFile.OpenRead(packagePath))
                {
                    var entry = zip.GetEntry(PayloadEntry) ?? throw new InvalidDataException($"归档包 {archiveId} 缺少 payload.db");
                    using var input = entry.Open();
                    using var output = File.Create(temp);
                    using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    var buffer = new byte[81920];
                    int read;
                    while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        output.Write(buffer, 0, read);
                        sha.AppendData(buffer, 0, read);
                    }
                    var actual = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
                    if (!string.Equals(actual, manifest.PayloadSha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException($"归档包 {archiveId} 载荷 SHA-256 不匹配，拒绝解压");
                }
                File.Move(temp, cachePath, overwrite: true);
                File.WriteAllText(markerPath, manifest.PayloadSha256);
            }
            finally
            {
                TryDelete(temp);
            }
            return cachePath;
        }
        finally
        {
            gate.Release();
        }
    }

    public HistoryArchiveMeasure MeasureArchive() => MeasureArchive(ArchiveRoot);

    /// <summary>统计归档根目录下归档包与清理前快照的占用（不含可再生的解压缓存 cache/）。</summary>
    public static HistoryArchiveMeasure MeasureArchive(string archiveRoot)
    {
        long bytes = 0;
        var files = 0;
        var complete = true;
        foreach (var name in new[] { "packages", "cleanup-backups" })
        {
            var root = Path.Combine(archiveRoot, name);
            try
            {
                if (!Directory.Exists(root)) continue;
                foreach (var path in Directory.EnumerateFiles(root, "*", SearchOption.TopDirectoryOnly))
                {
                    try
                    {
                        var info = new FileInfo(path);
                        bytes += info.Length;
                        if (path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) files++;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { complete = false; }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { complete = false; }
        }
        return new HistoryArchiveMeasure(bytes, files, complete);
    }

    // ---------------------------------------------------------------- helpers

    private string PackagePath(string archiveId) => Path.Combine(PackagesRoot, archiveId + PackageSuffix);

    private static void CopyDatabase(string source, string target)
    {
        TryDelete(target);
        using var from = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = source, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        using var to = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = target, Pooling = false }.ToString());
        from.Open();
        to.Open();
        from.BackupDatabase(to);
    }

    private static string Sha256File(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var sha = SHA256.Create();
        return Convert.ToHexString(sha.ComputeHash(stream)).ToLowerInvariant();
    }

    private static string? ReadSidecarSha(string packagePath)
    {
        var sidecar = packagePath + ".sha256";
        try
        {
            if (!File.Exists(sidecar)) return null;
            var text = File.ReadAllText(sidecar).Trim();
            var space = text.IndexOf(' ');
            return space > 0 ? text[..space] : text;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static HistoryArchiveManifest? ReadManifest(ZipArchive zip)
    {
        var entry = zip.GetEntry(ManifestEntry);
        if (entry is null) return null;
        using var stream = entry.Open();
        return JsonSerializer.Deserialize<HistoryArchiveManifest>(stream, Json);
    }

    private static void AddTextEntry(ZipArchive zip, string name, byte[] bytes, CompressionLevel level)
    {
        var entry = zip.CreateEntry(name, level);
        using var stream = entry.Open();
        stream.Write(bytes, 0, bytes.Length);
    }

    private static void AddFileEntry(ZipArchive zip, string name, string path, CompressionLevel level)
    {
        var entry = zip.CreateEntry(name, level);
        using var output = entry.Open();
        using var input = File.OpenRead(path);
        input.CopyTo(output, 81920);
    }

    private static string CompositeSha(IReadOnlyList<HistoryArchiveResult> packages)
    {
        if (packages.Count == 1) return packages[0].Sha256;
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var package in packages.OrderBy(x => x.ArchiveId, StringComparer.Ordinal))
        {
            sha.AppendData(System.Text.Encoding.UTF8.GetBytes(package.ArchiveId + ":" + package.Sha256 + "\n"));
        }
        return Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
    }

    private static long CountTable(string dbPath, string table)
    {
        try
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"SELECT COUNT(*) FROM {table}";
            return Convert.ToInt64(command.ExecuteScalar() ?? 0L, CultureInfo.InvariantCulture);
        }
        catch (SqliteException) { return 0; }
    }

    private void ExtractPayload(string packagePath, string targetPath)
    {
        using var zip = ZipFile.OpenRead(packagePath);
        var manifest = ReadManifest(zip) ?? throw new InvalidDataException("归档包缺少清单");
        var entry = zip.GetEntry(PayloadEntry) ?? throw new InvalidDataException("归档包缺少 payload.db");
        string actual;
        using (var input = entry.Open())
        using (var output = File.Create(targetPath))
        using (var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
        {
            var buffer = new byte[81920];
            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                output.Write(buffer, 0, read);
                sha.AppendData(buffer, 0, read);
            }
            actual = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
        }
        if (!string.Equals(actual, manifest.PayloadSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("归档载荷 SHA-256 不匹配");
    }

    private bool HasPendingFiveMinute(int year, int month)
    {
        if (!_settings.AggregationEnabled) return false;
        try
        {
            using var db = _factory.CreateRaw(year, month);
            return db.PendingAggregations.Any(x => x.WindowMs == PendingAggregation.FiveMinuteMs);
        }
        catch (Exception ex) when (ex is SqliteException or IOException)
        {
            _logger.LogWarning(ex, "检查原始月库 raw_{Year}{Month:00}.db 待聚合窗口失败，按有未完成聚合处理", year, month);
            return true;
        }
    }

    private bool TryDeleteActiveShard(int year, int month, string path, out string error)
    {
        error = string.Empty;
        try
        {
            _factory.ReleaseFile(path);
            if (File.Exists(path)) File.Delete(path);
            TryDelete(path + "-wal");
            TryDelete(path + "-shm");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = $"移出在线月库 raw_{year:0000}{month:00}.db 失败：{ex.Message}";
            return false;
        }
    }

    private static bool TryParseRawShard(string path, out int year, out int month)
    {
        year = 0; month = 0;
        var name = Path.GetFileNameWithoutExtension(path);
        var parts = name.Split('_');
        return parts.Length == 2 && parts[1].Length == 6
            && int.TryParse(parts[1][..4], out year)
            && int.TryParse(parts[1][4..], out month)
            && month is >= 1 and <= 12;
    }

    private static HistoryArchiveResult Failure(string archiveId, string fileName, string problem) =>
        new(archiveId, fileName, false, false, 0, 0, 1d, string.Empty, 0, 0, [problem]);

    private static HistoryArchiveRestoreResult RestoreFailure(string archiveId, string targetDirectory, params string[] problems) =>
        new(archiveId, false, targetDirectory, string.Empty, [], 0, 0, string.Empty, problems);

    private static bool TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private sealed record RawShardStats(long Count, long MinTs, long MaxTs, int Tags);
    private sealed record RawDayBucket(long Day, long Count, long MinTs, long MaxTs, int Tags);
    private sealed record CleanupBackupFile(string Name, long Bytes, string Sha256, long Rows);
    private sealed record CleanupBackupManifest(string Kind, DateTimeOffset CreatedAt, IReadOnlyList<CleanupBackupFile> Files, long TotalRows);
}