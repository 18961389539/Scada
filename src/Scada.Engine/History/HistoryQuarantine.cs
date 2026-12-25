using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Scada.Core.Models;

namespace Scada.Engine.History;

/// <summary>隔离记录的恢复状态。</summary>
public static class HistoryQuarantineStatus
{
    public const string Pending = "Pending";
    public const string Reimported = "Reimported";
}

/// <summary>隔离记录的错误类型。</summary>
public static class HistoryQuarantineErrorTypes
{
    public const string TruncatedTail = "truncated_tail";
    public const string InvalidJson = "invalid_json";
    public const string EmptyBatch = "empty_batch";
    public const string LineTooLarge = "line_too_large";
    /// <summary>新版暂存信封带 SHA-256 校验和；校验失败说明内容损坏或被篡改，整行隔离而不会当作有效批次补传。</summary>
    public const string ChecksumMismatch = "checksum_mismatch";
}

/// <summary>
/// 一条历史暂存损坏隔离记录。原始损坏内容同时保存在 .corrupt 文件与 RawContent 字段中，
/// 便于现场查看、人工修复和重新导入。MissingSamples 为 null 表示无法确定丢失样本数（未知），
/// 绝不把损坏行数当作丢失样本数。
/// </summary>
public sealed record HistoryQuarantineRecord(
    string Id,
    string SourceFile,
    long SourceOffset,
    int LineNumber,
    int LineCount,
    long DiscoveredAt,
    string ErrorType,
    string? ErrorDetail,
    string RawContent,
    long? TimeFrom,
    long? TimeTo,
    int[] TagIds,
    bool Repairable,
    string? RepairHint,
    long? MissingSamples,
    string RecoveryStatus,
    string PayloadFile = "",
    string MetadataFile = "",
    long? ReimportedAt = null,
    string? ReimportedBy = null,
    long? ImportedSamples = null,
    string? Note = null);

public sealed record HistoryQuarantineSummary(
    string Id,
    string SourceFile,
    long SourceOffset,
    int LineNumber,
    int LineCount,
    long DiscoveredAt,
    string ErrorType,
    long? TimeFrom,
    long? TimeTo,
    int[] TagIds,
    bool Repairable,
    string? RepairHint,
    long? MissingSamples,
    string RecoveryStatus,
    string PayloadFile,
    long RawBytes,
    long? ReimportedAt,
    string? ReimportedBy,
    long? ImportedSamples,
    string? Note);

public sealed record HistoryQuarantineList(
    int Total,
    int Pending,
    int Reimported,
    IReadOnlyList<HistoryQuarantineSummary> Items);

public sealed record HistoryQuarantineDetail(HistoryQuarantineRecord Record, string RawContent);

public sealed record HistoryQuarantineValidationResult(
    bool Valid,
    int LineCount,
    int SampleCount,
    int[] TagIds,
    long? TimeFrom,
    long? TimeTo,
    IReadOnlyList<string> Errors);

public sealed record HistoryQuarantineReimportResult(
    bool Ok,
    HistoryQuarantineRecord? Record,
    HistoryQuarantineValidationResult Validation,
    string Message);

/// <summary>
/// 历史损坏数据隔离目录：{HistoryRoot}/_spool/quarantine/{yyyy-MM-dd}/
/// 每天目录下保存原始损坏内容 .corrupt 与元数据 .metadata.json。
/// 写入先落 .corrupt 再落 .metadata.json 并逐文件刷盘；记录 ID 由来源文件+行号+损坏内容确定，
/// 重复启动/重试不会生成相同的第二份隔离记录。
/// </summary>
public sealed class HistoryQuarantineStore
{
    public const string DirectoryName = "quarantine";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly Regex TagIdPattern = new(@"""tagId""\s*:\s*(\d+)\s*(?=[,}\]]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex TsPattern = new(@"""ts""\s*:\s*(-?\d+)\s*(?=[,}\]]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly UTF8Encoding Utf8 = new(false);

    private readonly string _root;
    private readonly object _gate = new();
    private Dictionary<string, StoredRecord>? _index;

    private sealed record StoredRecord(HistoryQuarantineRecord Record, string MetadataPath, string PayloadPath);

    public HistoryQuarantineStore(string historyRoot)
    {
        if (string.IsNullOrWhiteSpace(historyRoot)) throw new ArgumentException("历史根目录不能为空", nameof(historyRoot));
        var full = Path.GetFullPath(historyRoot);
        _root = Path.Combine(full, "_spool", DirectoryName);
    }

    public string Root => _root;

    public static string ComputeId(string sourceFile, int lineNumber, string rawContent)
    {
        var key = $"{sourceFile}\n{lineNumber.ToString(CultureInfo.InvariantCulture)}\n{rawContent}";
        return Convert.ToHexString(SHA256.HashData(Utf8.GetBytes(key)))[..16].ToLowerInvariant();
    }

    public static HistoryQuarantineRecord CreateRecord(
        string sourceFile,
        long sourceOffset,
        int lineNumber,
        int lineCount,
        long discoveredAt,
        string errorType,
        string? errorDetail,
        string rawContent,
        long? missingSamples = null)
    {
        var fileName = Path.GetFileName(sourceFile);
        if (string.IsNullOrWhiteSpace(fileName)) fileName = sourceFile;
        var id = ComputeId(fileName, lineNumber, rawContent);
        var tags = new SortedSet<int>();
        foreach (Match match in TagIdPattern.Matches(rawContent))
        {
            if (int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var tagId) && tagId > 0)
                tags.Add(tagId);
        }
        var times = new List<long>();
        foreach (Match match in TsPattern.Matches(rawContent))
        {
            if (long.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ts))
                times.Add(ts);
        }
        long? from = times.Count > 0 ? times.Min() : null;
        long? to = times.Count > 0 ? times.Max() : null;
        var tagIds = tags.ToArray();
        var repairable = tagIds.Length > 0 && from is not null;
        var hint = repairable
            ? "可从损坏内容识别测点与时间，可人工修正为合法 JSON 数组后验证并重新导入"
            : "无法从损坏内容识别测点与时间，仅保留原始内容供人工核查";
        return new HistoryQuarantineRecord(
            id, fileName, sourceOffset, lineNumber, Math.Max(1, lineCount), discoveredAt, errorType, errorDetail,
            rawContent, from, to, tagIds, repairable, hint, missingSamples, HistoryQuarantineStatus.Pending);
    }

    public HistoryQuarantineRecord? Find(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        lock (_gate)
        {
            EnsureIndexLocked();
            return _index!.TryGetValue(id, out var stored) ? stored.Record : null;
        }
    }

    public HistoryQuarantineRecord Get(string id) => Find(id) ?? throw new KeyNotFoundException($"未找到历史隔离记录 {id}");

    public IReadOnlyList<HistoryQuarantineRecord> List()
    {
        lock (_gate)
        {
            EnsureIndexLocked();
            return _index!.Values.Select(x => x.Record)
                .OrderByDescending(x => x.DiscoveredAt).ThenBy(x => x.Id, StringComparer.Ordinal).ToArray();
        }
    }

    public string ReadPayload(string id)
    {
        lock (_gate)
        {
            EnsureIndexLocked();
            if (!_index!.TryGetValue(id, out var stored)) throw new KeyNotFoundException($"未找到历史隔离记录 {id}");
            if (!string.IsNullOrEmpty(stored.PayloadPath) && File.Exists(stored.PayloadPath))
            {
                try { return File.ReadAllText(stored.PayloadPath, Utf8); }
                catch (IOException) { return stored.Record.RawContent; }
                catch (UnauthorizedAccessException) { return stored.Record.RawContent; }
            }
            return stored.Record.RawContent;
        }
    }

    /// <summary>持久化一条隔离记录；若相同 ID 已存在则直接返回已有记录（不重复写文件）。</summary>
    public HistoryQuarantineRecord Save(HistoryQuarantineRecord record)
    {
        lock (_gate)
        {
            EnsureIndexLocked();
            if (_index!.TryGetValue(record.Id, out var existing)) return existing.Record;
            var discovered = DateTimeOffset.FromUnixTimeMilliseconds(record.DiscoveredAt).UtcDateTime;
            var day = discovered.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var sourceStem = Path.GetFileNameWithoutExtension(record.SourceFile);
            if (string.IsNullOrWhiteSpace(sourceStem)) sourceStem = "segment";
            var idPrefix = record.Id.Length >= 8 ? record.Id[..8] : record.Id;
            var baseName = $"{sourceStem}-L{record.LineNumber.ToString("D5", CultureInfo.InvariantCulture)}-{idPrefix}";
            var payloadRel = $"{day}/{baseName}.corrupt";
            var metaRel = $"{day}/{baseName}.metadata.json";
            var final = record with { PayloadFile = payloadRel, MetadataFile = metaRel };
            var directory = Path.Combine(_root, day);
            Directory.CreateDirectory(directory);
            var payloadPath = Path.Combine(directory, baseName + ".corrupt");
            var metadataPath = Path.Combine(directory, baseName + ".metadata.json");
            WriteDurable(payloadPath, final.RawContent);
            WriteDurable(metadataPath, JsonSerializer.Serialize(final, Json));
            _index[final.Id] = new StoredRecord(final, metadataPath, payloadPath);
            return final;
        }
    }

    public HistoryQuarantineRecord Update(HistoryQuarantineRecord record)
    {
        lock (_gate)
        {
            EnsureIndexLocked();
            if (!_index!.TryGetValue(record.Id, out var existing))
                throw new KeyNotFoundException($"未找到历史隔离记录 {record.Id}");
            WriteDurable(existing.MetadataPath, JsonSerializer.Serialize(record, Json));
            _index[record.Id] = new StoredRecord(record, existing.MetadataPath, existing.PayloadPath);
            return record;
        }
    }

    private void EnsureIndexLocked()
    {
        if (_index is not null) return;
        var index = new Dictionary<string, StoredRecord>(StringComparer.Ordinal);
        if (Directory.Exists(_root))
        {
            foreach (var metadataPath in Directory.EnumerateFiles(_root, "*.metadata.json", SearchOption.AllDirectories))
            {
                try
                {
                    var json = File.ReadAllText(metadataPath, Utf8);
                    var record = JsonSerializer.Deserialize<HistoryQuarantineRecord>(json, Json);
                    if (record is null || string.IsNullOrWhiteSpace(record.Id)) continue;
                    var directory = Path.GetDirectoryName(metadataPath)!;
                    var payloadPath = string.IsNullOrWhiteSpace(record.PayloadFile)
                        ? metadataPath[..^".metadata.json".Length] + ".corrupt"
                        : Path.Combine(_root, record.PayloadFile.Replace('/', Path.DirectorySeparatorChar));
                    if (!File.Exists(payloadPath)) payloadPath = Path.Combine(directory, Path.GetFileName(payloadPath));
                    index[record.Id] = new StoredRecord(record, metadataPath, payloadPath);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                {
                    // 损坏的隔离元数据不阻断启动；其余可读记录仍可查询与修复。
                }
            }
        }
        _index = index;
    }

    private static void WriteDurable(string path, string content)
    {
        var temp = path + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            var bytes = Utf8.GetBytes(content);
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            }
            File.Move(temp, path, true);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
        }
    }
}

/// <summary>隔离记录的查询、修复校验与重新导入。</summary>
public sealed class HistoryQuarantineService(
    HistoryQuarantineStore store,
    HistorySpool spool,
    HistoryLossLog? lossLog = null,
    Func<long>? clock = null)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly Func<long> _clock = clock ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

    public HistoryQuarantineStore Store => store;

    public HistoryQuarantineList List(string? status = null)
    {
        var all = store.List();
        var normalized = string.IsNullOrWhiteSpace(status) ? null : status.Trim();
        if (normalized is not null && !normalized.Equals(HistoryQuarantineStatus.Pending, StringComparison.OrdinalIgnoreCase)
                                       && !normalized.Equals(HistoryQuarantineStatus.Reimported, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("状态只能是 Pending 或 Reimported", nameof(status));
        var filtered = normalized is null
            ? all
            : all.Where(x => x.RecoveryStatus.Equals(normalized, StringComparison.OrdinalIgnoreCase)).ToArray();
        var items = filtered.Select(ToSummary).ToArray();
        return new HistoryQuarantineList(
            all.Count,
            all.Count(x => !x.RecoveryStatus.Equals(HistoryQuarantineStatus.Reimported, StringComparison.OrdinalIgnoreCase)),
            all.Count(x => x.RecoveryStatus.Equals(HistoryQuarantineStatus.Reimported, StringComparison.OrdinalIgnoreCase)),
            items);
    }

    public HistoryQuarantineDetail Get(string id)
    {
        var record = store.Get(id);
        return new HistoryQuarantineDetail(record, store.ReadPayload(id));
    }

    public HistoryQuarantineValidationResult Validate(string id, string? content)
    {
        var record = store.Get(id);
        var text = content;
        if (string.IsNullOrWhiteSpace(text)) text = store.ReadPayload(id);
        return ValidateContent(text, record.LineCount);
    }

    public async Task<HistoryQuarantineReimportResult> ReimportAsync(
        string id, string? content, string? user, string? note, CancellationToken cancellationToken = default)
    {
        var record = store.Get(id);
        if (record.RecoveryStatus.Equals(HistoryQuarantineStatus.Reimported, StringComparison.OrdinalIgnoreCase))
        {
            var validationAlready = ValidateContent(store.ReadPayload(id), record.LineCount);
            return new HistoryQuarantineReimportResult(false, record, validationAlready, "该隔离记录已重新导入，无需重复导入");
        }

        var text = content;
        if (string.IsNullOrWhiteSpace(text)) text = store.ReadPayload(id);
        var (validation, samples) = ValidateCore(text, record.LineCount);
        if (!validation.Valid || samples.Length == 0)
        {
            var message = validation.Errors.Count > 0 ? "校验未通过：" + validation.Errors[0] : "校验未通过：没有可导入的样本";
            return new HistoryQuarantineReimportResult(false, record, validation, message);
        }

        await spool.AppendAsync(samples, cancellationToken);
        var updated = store.Update(record with
        {
            RecoveryStatus = HistoryQuarantineStatus.Reimported,
            ReimportedAt = _clock(),
            ReimportedBy = string.IsNullOrWhiteSpace(user) ? null : user,
            ImportedSamples = samples.Length,
            Note = string.IsNullOrWhiteSpace(note) ? record.Note : note
        });
        lossLog?.ResolveQuarantine(record.Id);
        return new HistoryQuarantineReimportResult(true, updated, validation, $"已重新导入 {samples.Length} 条样本（先写入历史暂存，由写入服务补传入库）");
    }

    public static HistoryQuarantineValidationResult ValidateContent(string? content, int expectedLines = 0)
        => ValidateCore(content, expectedLines).Result;

    private static (HistoryQuarantineValidationResult Result, HistoryValue[] Samples) ValidateCore(string? content, int expectedLines)
    {
        var errors = new List<string>();
        var samples = new List<HistoryValue>();
        var tagIds = new SortedSet<int>();
        long? from = null, to = null;
        var lineCount = 0;
        if (string.IsNullOrWhiteSpace(content))
        {
            errors.Add("修复内容为空，无法校验");
            return (new HistoryQuarantineValidationResult(false, 0, 0, [], null, null, errors), []);
        }
        var lines = content.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].TrimEnd('\r');
            if (string.IsNullOrWhiteSpace(line)) continue;
            lineCount++;
            HistoryValue[]? batch;
            try
            {
                batch = JsonSerializer.Deserialize<HistoryValue[]>(line, Json);
            }
            catch (JsonException ex)
            {
                AddError(errors, $"第 {i + 1} 行：JSON 解析失败：{ex.Message}");
                continue;
            }
            if (batch is null || batch.Length == 0)
            {
                AddError(errors, $"第 {i + 1} 行：样本数组为空");
                continue;
            }
            if (batch.Any(x => x is null))
            {
                AddError(errors, $"第 {i + 1} 行：包含空样本");
                continue;
            }
            if (batch.Any(x => x.TagId <= 0 || x.Ts < 0))
            {
                AddError(errors, $"第 {i + 1} 行：存在无效测点编号或时间戳");
                continue;
            }
            foreach (var item in batch)
            {
                samples.Add(item);
                tagIds.Add(item.TagId);
                from = from is null ? item.Ts : Math.Min(from.Value, item.Ts);
                to = to is null ? item.Ts : Math.Max(to.Value, item.Ts);
            }
        }
        if (lineCount == 0) errors.Add("修复内容为空，无法校验");
        var valid = errors.Count == 0 && samples.Count > 0;
        return (new HistoryQuarantineValidationResult(valid, lineCount, samples.Count,
            tagIds.ToArray(), from, to, errors), samples.ToArray());
    }

    private static void AddError(List<string> errors, string message)
    {
        if (errors.Count < 50) errors.Add(message);
    }

    private static HistoryQuarantineSummary ToSummary(HistoryQuarantineRecord x) => new(
        x.Id, x.SourceFile, x.SourceOffset, x.LineNumber, x.LineCount, x.DiscoveredAt, x.ErrorType,
        x.TimeFrom, x.TimeTo, x.TagIds, x.Repairable, x.RepairHint, x.MissingSamples, x.RecoveryStatus,
        x.PayloadFile, Encoding.UTF8.GetByteCount(x.RawContent), x.ReimportedAt, x.ReimportedBy,
        x.ImportedSamples, x.Note);
}
