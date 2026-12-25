using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Scada.Core.Models;

namespace Scada.Engine.History;

// 历史写入的落盘暂存：写库失败先把批次追加到磁盘分段，恢复后按原序补传，整段补传成功才删除。
// 分段轮转便于满盘/损坏尾部隔离；默认满盘拒收，可选丢弃最旧完整段。
// 一致性设计：分段文件名带稳定不可复用编号；每个批次行带稳定 BatchId（旧版原始数组行按内容派生）；
// 每批提交后原子持久化补传断点（.checkpoint.json，含 .bak 备份），断点持久化成功后才扣减内存待补传计数；
// 数据库侧用 BatchId 账本与样本同事务写入，覆盖“已提交但断点未更新”的崩溃重放。补传期间不重写原始分段，
// 原始文件在整段补传成功删除前始终完整可恢复。
public sealed class HistorySpool
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly Regex SegmentName = new(@"^history-spool-(\d+)(?:-[0-9a-fA-F]{8})?\.ndjson$", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public const string LegacyFileName = "history-spool.ndjson";
    public const string SegmentPrefix = "history-spool-";
    public const string SegmentSuffix = ".ndjson";
    public const int DefaultMaxBatchBytes = 8 * 1024 * 1024;

    internal const string PhaseBeforeDbWrite = "before-db-write";
    internal const string PhaseAfterDbWrite = "after-db-write";
    internal const string PhaseBeforeProgressCommit = "before-progress-commit";
    internal const string PhaseBeforeFileDelete = "before-file-delete";

    /// <summary>测试用：在指定持久化阶段模拟进程突然终止（抛出后不做任何清理）。</summary>
    internal Action<string>? PhaseHook { get; set; }
    /// <summary>测试用：为指定分段路径注入删除失败异常。</summary>
    internal Func<string, Exception?>? DeleteFaultInjector { get; set; }

    internal sealed class HistorySpoolCrashException(string phase)
        : Exception($"模拟历史暂存进程中断：{phase}")
    {
        public string Phase { get; } = phase;
    }

    private readonly string _historyRoot;
    private readonly string _directory;
    private readonly long _maxBytes;
    private readonly long _segmentBytes;
    private readonly int _maxBatchBytes;
    private readonly long _minFreeMb;
    private readonly Func<long?>? _freeBytesProbe;
    private readonly bool _dropOldestOnFull;
    private readonly HistoryLossLog? _lossLog;
    private readonly HistoryQuarantineStore _quarantine;
    private readonly Func<long> _clock;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    // 串行化补传/备份/待补传描述；补传期间只在短临界区持有 _gate，实时写入 AppendAsync 不会被长时间阻塞。
    private readonly SemaphoreSlim _drainGate = new(1, 1);
    private string? _drainingPath;
    private long _dropped, _spilled, _corrupt, _pruneFailures, _isolateFailures;
    private long _deleteFailures, _reconcileCorrections;
    private volatile string? _lastDeleteError;
    // 待补传样本数（约等于，损坏行不计）：首次查询扫描分段，此后随写入/断点持久化增量维护。
    // -1 表示未知，下次 PendingSamples 会扫描；淘汰分段或合入目录时重置为未知；定期对账按磁盘纠正。
    private long _pendingSamples = -1;
    private string? _activePath;
    private int _nextSequence = 1;

    public HistorySpool(
        string historyRoot,
        long maxBytes = 256L * 1024 * 1024,
        long segmentBytes = 16L * 1024 * 1024,
        long minFreeMb = 0,
        bool dropOldestOnFull = false,
        Func<long?>? freeBytesProbe = null,
        HistoryLossLog? lossLog = null,
        HistoryQuarantineStore? quarantine = null,
        Func<long>? clock = null,
        int maxBatchBytes = DefaultMaxBatchBytes,
        ILogger<HistorySpool>? logger = null)
    {
        if (string.IsNullOrWhiteSpace(historyRoot)) throw new ArgumentException("历史根目录不能为空", nameof(historyRoot));
        if (maxBytes < 512) throw new ArgumentOutOfRangeException(nameof(maxBytes));
        if (segmentBytes < 64) throw new ArgumentOutOfRangeException(nameof(segmentBytes));
        if (maxBatchBytes < 256) throw new ArgumentOutOfRangeException(nameof(maxBatchBytes));
        _historyRoot = Path.GetFullPath(historyRoot);
        _directory = Path.Combine(_historyRoot, "_spool");
        _maxBytes = maxBytes;
        // 单段不超过总上限，便于测试只调 maxBytes 时仍可用。
        _segmentBytes = Math.Min(segmentBytes, maxBytes);
        _maxBatchBytes = maxBatchBytes;
        // 拒收门槛（MB）：只有可用空间低于该值才拒绝落盘；与告警阈值 DiskFreeWarnGb 相互独立。
        _minFreeMb = Math.Max(0, minFreeMb);
        _freeBytesProbe = freeBytesProbe;
        _dropOldestOnFull = dropOldestOnFull;
        _lossLog = lossLog;
        _quarantine = quarantine ?? new HistoryQuarantineStore(_historyRoot);
        _clock = clock ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        _logger = logger ?? NullLogger<HistorySpool>.Instance;
        DiscoverState();
    }

    private sealed record SpoolEnvelope(int V, string Id, HistoryValue[] Samples, string? Sha256 = null);
    private sealed record ParsedSpoolLine(string BatchId, HistoryValue[]? Samples, string? ErrorType, string? ErrorDetail,
        int PendingSamples = 1, int? KnownSamples = null);

    // 兼容旧测试：指向遗留单文件路径（可能不存在）；运行时以分段为准。
    public string FilePath => Path.Combine(_directory, LegacyFileName);
    public string DirectoryPath => _directory;
    public int MaxBatchBytes => _maxBatchBytes;
    public HistoryQuarantineStore Quarantine => _quarantine;
    public long DroppedBatches => Interlocked.Read(ref _dropped);
    public long SpilledBatches => Interlocked.Read(ref _spilled);
    public long CorruptLines => Interlocked.Read(ref _corrupt);
    // 淘汰旧分段时删除失败（文件被读者/杀软占用）的次数。持续增长说明暂存永远降不下来，
    // 光看 PendingBytes 只会看到"一直很满"，看不出原因是删不掉。
    public long PruneFailures => Interlocked.Read(ref _pruneFailures);
    // 损坏数据隔离失败（隔离目录不可写、截断/改写失败等）的次数：原始损坏内容保留在暂存文件中等待重试。
    public long IsolateFailures => Interlocked.Read(ref _isolateFailures);
    /// <summary>已完成补传的分段删除失败次数（文件被占用等）；失败会记录告警并在后续周期继续重试，不阻塞其他分段。</summary>
    public long DeleteFailures => Interlocked.Read(ref _deleteFailures);
    public string? LastDeleteError => _lastDeleteError;
    /// <summary>定期/主动对账发现内存待补传计数与磁盘实际积压不一致并校正的次数。</summary>
    public long PendingReconcileCorrections => Interlocked.Read(ref _reconcileCorrections);
    public int QuarantineRecordCount
    {
        get
        {
            try { return _quarantine.List().Count; }
            catch { return 0; }
        }
    }
    public int QuarantinePendingCount
    {
        get
        {
            try { return _quarantine.List().Count(x => !x.RecoveryStatus.Equals(HistoryQuarantineStatus.Reimported, StringComparison.OrdinalIgnoreCase)); }
            catch { return 0; }
        }
    }
    public int SegmentCount
    {
        get
        {
            try { return ListPendingFiles().Count; }
            catch { return 0; }
        }
    }

    public long PendingBytes
    {
        get
        {
            try
            {
                return ListPendingFiles().Sum(EffectivePendingBytes);
            }
            catch { return 0; }
        }
    }

    // 待补传样本数（约等于；首次调用扫描分段，后续增量维护）。用于写入对账与健康指标，避免每次健康检查都读全部文件。
    public long PendingSamples
    {
        get
        {
            var known = Interlocked.Read(ref _pendingSamples);
            if (known >= 0) return known;
            _gate.Wait();
            try
            {
                EnsurePendingSamplesLocked();
                return Interlocked.Read(ref _pendingSamples);
            }
            finally { _gate.Release(); }
        }
    }

    /// <summary>
    /// 按磁盘实际积压（分段文件 + 断点）重新统计待补传样本数，校正内存增量计数；
    /// 发现偏差时记录告警并累加 <see cref="PendingReconcileCorrections"/>。
    /// </summary>
    public HistorySpoolReconcileResult ReconcilePendingCounts()
    {
        _drainGate.Wait();
        try
        {
            _gate.Wait();
            try
            {
                DiscoverState();
                var disk = ComputePendingLocked();
                var before = Interlocked.Read(ref _pendingSamples);
                var corrected = before >= 0 && before != disk.ApproxCount;
                if (corrected)
                {
                    var corrections = Interlocked.Increment(ref _reconcileCorrections);
                    _logger.LogWarning(
                        "历史暂存待补传计数与磁盘不一致，已按磁盘校正：内存 {MemoryBefore} 条，磁盘 {DiskSamples} 条（{DiskSegments} 个分段，{DiskBytes} 字节，第 {CorrectionCount} 次校正）",
                        before, disk.ApproxCount, disk.Segments, disk.Bytes, corrections);
                }
                Interlocked.Exchange(ref _pendingSamples, disk.ApproxCount);
                return new HistorySpoolReconcileResult(before, disk.ApproxCount, disk.Bytes, disk.Segments, corrected);
            }
            finally { _gate.Release(); }
        }
        finally { _drainGate.Release(); }
    }

    private void EnsurePendingSamplesLocked()
    {
        if (Interlocked.Read(ref _pendingSamples) >= 0) return;
        var pending = ComputePendingLocked();
        Interlocked.Exchange(ref _pendingSamples, pending.ApproxCount);
    }

    private HistorySpoolPending ComputePendingLocked()
    {
        var files = ListPendingFiles();
        long bytes = 0, count = 0, from = long.MaxValue, to = long.MinValue;
        foreach (var path in files)
        {
            bytes += EffectivePendingBytes(path);
            var checkpoint = HistorySpoolCheckpoint.TryLoad(path);
            var startOffset = checkpoint?.NextOffset ?? 0;
            var startLine = checkpoint?.NextLineNumber ?? 1;
            try
            {
                // 从断点偏移开始按有界缓冲逐行扫描，避免把大文件整体读入内存或重复扫描已补传前缀。
                using var reader = new HistorySpoolReader(path, startOffset, startLine, _maxBatchBytes, useAsync: false);
                while (true)
                {
                    var line = reader.ReadLine();
                    if (line is null) break;
                    if (line.IsBlank) continue;
                    if (line.TooLarge)
                    {
                        // 超长行无法解析，按损坏行计入大约条数（与 InspectPendingLine 的 JsonException 分支一致）。
                        count++;
                        continue;
                    }
                    // 每行是一批样本的 JSON 数组（AppendAsync 一次写入一批），大约条数按样本计，不是按行计。
                    InspectPendingLine(line.Bytes, ref count, ref from, ref to);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }
        }
        return new HistorySpoolPending(files.Count, bytes, count,
            count == 0 || from == long.MaxValue ? null : from,
            count == 0 || to == long.MinValue ? null : to);
    }

    // recordDrop=false 供 HistoryWriterService 使用：暂存拒收后样本仍可能留在内存重试，
    // 由写入服务在真正溢出/丢弃时统一记录（避免「暂存已记丢、内存后来补写」的重复计数）。
    public async Task AppendAsync(IReadOnlyCollection<HistoryValue> batch, CancellationToken cancellationToken, bool recordDrop = true)
    {
        if (batch.Count == 0) return;
        // 每个批次在首次落盘时生成稳定编号，后续重启、备份恢复、主备合并都沿用该编号用于数据库幂等账本。
        var line = SerializeEnvelope(Guid.NewGuid().ToString("N"), batch);
        var lineBytes = Encoding.UTF8.GetByteCount(line);
        if (lineBytes > _maxBatchBytes)
        {
            if (recordDrop)
            {
                Interlocked.Increment(ref _dropped);
                RecordDrop(batch, "单批超过最大字节上限");
            }
            throw new IOException($"历史暂存单批 {lineBytes} 字节超过单批上限 {_maxBatchBytes} 字节，{batch.Count} 条未能落盘");
        }
        var bytes = lineBytes + 1;
        await _gate.WaitAsync(cancellationToken);
        try
        {
            Directory.CreateDirectory(_directory);
            DiscoverState();

            if (IsDiskCriticallyLow())
            {
                if (recordDrop)
                {
                    Interlocked.Increment(ref _dropped);
                    RecordDrop(batch, "磁盘可用空间低于拒收门槛");
                }
                throw new IOException($"历史根目录可用空间低于拒收门槛 {_minFreeMb} MB，本批次 {batch.Count} 条未能落盘");
            }

            var pending = PendingBytesLocked();
            if (pending + bytes > _maxBytes)
            {
                if (_dropOldestOnFull && TryDropOldestCompleteSegment(bytes, pending))
                    pending = PendingBytesLocked();

                if (pending + bytes > _maxBytes)
                {
                    if (recordDrop)
                    {
                        Interlocked.Increment(ref _dropped);
                        RecordDrop(batch, "暂存已达上限");
                    }
                    throw new IOException($"历史暂存已达上限（{_maxBytes} 字节），本批次 {batch.Count} 条未能落盘");
                }
            }

            var target = EnsureActiveSegment(bytes);
            var current = File.Exists(target) ? new FileInfo(target).Length : 0;
            var payload = Encoding.UTF8.GetBytes(line + "\n");
            await using var stream = new FileStream(target, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read);
            stream.Position = current;
            try
            {
                await stream.WriteAsync(payload, cancellationToken);
                stream.Flush(true);
            }
            catch
            {
                stream.SetLength(current);
                stream.Flush(true);
                throw;
            }

            Interlocked.Increment(ref _spilled);
            var knownPending = Interlocked.Read(ref _pendingSamples);
            if (knownPending >= 0) Interlocked.Exchange(ref _pendingSamples, knownPending + batch.Count);
            if (current + bytes >= _segmentBytes) _activePath = null;
        }
        finally { _gate.Release(); }
    }

    // 将待补传内容按序合并到单一 NDJSON（备份互斥测试与扁平快照仍可用）。
    // 已记录断点的前缀不再复制，快照只包含尚未补传的剩余完整批次。
    public async Task<bool> CopyToAsync(string target, CancellationToken cancellationToken)
    {
        await _drainGate.WaitAsync(cancellationToken);
        try
        {
            await _gate.WaitAsync(cancellationToken);
            try
            {
                var files = ListPendingFiles();
                if (files.Count == 0) return false;
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(target))!);
                await using var destination = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                foreach (var path in files)
                    await CopyRemainingForSnapshotAsync(path, destination, cancellationToken);
                destination.Flush(true);
                return true;
            }
            finally { _gate.Release(); }
        }
        finally { _drainGate.Release(); }
    }

    // 备份：把整个 _spool 目录（分段 + 遗留单文件，不含 .corrupt/.tmp/.checkpoint）拷到目标目录。
    public async Task<IReadOnlyList<string>> CopyDirectoryToAsync(string targetDirectory, CancellationToken cancellationToken)
    {
        await _drainGate.WaitAsync(cancellationToken);
        try
        {
            await _gate.WaitAsync(cancellationToken);
            try
            {
                var files = ListPendingFiles();
                if (files.Count == 0) return Array.Empty<string>();
                Directory.CreateDirectory(targetDirectory);
                var copied = new List<string>();
                foreach (var path in files)
                {
                    var name = Path.GetFileName(path);
                    var destination = Path.Combine(targetDirectory, name);
                    await using (var dest = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        await CopyRemainingAsync(path, dest, cancellationToken);
                        dest.Flush(true);
                    }

                    copied.Add(destination);
                }

                return copied;
            }
            finally { _gate.Release(); }
        }
        finally { _drainGate.Release(); }
    }

    // 扁平快照输出旧版样本数组行（供只认数组格式的外部恢复/测试读取），内部保留稳定 BatchId 的备份仍走原样拷贝。
    private async Task CopyRemainingForSnapshotAsync(string path, Stream destination, CancellationToken cancellationToken)
    {
        if (!File.Exists(path)) return;
        var (offset, lineNumber) = await ResolveResumeAsync(path, cancellationToken);
        await using var reader = new HistorySpoolReader(path, offset, lineNumber, _maxBatchBytes, useAsync: true);
        while (true)
        {
            var line = await reader.ReadLineAsync(cancellationToken);
            if (line is null) break;
            if (line.IsBlank || line.TooLarge) continue;
            var parsed = ParseSpoolLine(line.Bytes, tooLarge: false, line.ByteLength, _maxBatchBytes);
            if (parsed.Samples is null) continue;
            var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(parsed.Samples, Json) + "\n");
            await destination.WriteAsync(bytes, cancellationToken);
        }
    }

    private static async Task CopyRemainingAsync(string path, Stream destination, CancellationToken cancellationToken)
    {
        var offset = await ResolveResumeOffsetAsync(path, cancellationToken);
        await using var source = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
            64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (offset > 0) source.Seek(offset, SeekOrigin.Begin);
        await source.CopyToAsync(destination, 64 * 1024, cancellationToken);
    }

    private static async Task<(long Offset, int LineNumber)> ResolveResumeAsync(string path, CancellationToken cancellationToken)
    {
        var checkpoint = HistorySpoolCheckpoint.TryLoad(path);
        if (checkpoint is null || checkpoint.NextOffset <= 0) return (0, 1);
        return await checkpoint.MatchesFileAsync(path, cancellationToken)
            ? (checkpoint.NextOffset, checkpoint.NextLineNumber)
            : (0, 1);
    }

    private static async Task<long> ResolveResumeOffsetAsync(string path, CancellationToken cancellationToken)
        => (await ResolveResumeAsync(path, cancellationToken)).Offset;

    public HistorySpoolPending DescribePending()
    {
        _gate.Wait();
        try
        {
            DiscoverState();
            var pending = ComputePendingLocked();
            Interlocked.Exchange(ref _pendingSamples, pending.ApproxCount);
            return pending;
        }
        finally { _gate.Release(); }
    }

    public async Task<int> MergeFromDirectoryAsync(string sourceDirectory, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(sourceDirectory) || !Directory.Exists(sourceDirectory)) return 0;
        await _drainGate.WaitAsync(cancellationToken);
        try
        {
            await _gate.WaitAsync(cancellationToken);
            try
            {
                DiscoverState();
                Directory.CreateDirectory(_directory);
                var imported = 0;
                foreach (var file in Directory.EnumerateFiles(sourceDirectory, "*", SearchOption.TopDirectoryOnly)
                             .Where(IsSpoolDataFile)
                             .OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var dest = SegmentPath(_nextSequence++);
                    File.Copy(file, dest);
                    imported++;
                }
                DiscoverState();
                Interlocked.Exchange(ref _pendingSamples, -1);
                return imported;
            }
            finally { _gate.Release(); }
        }
        finally { _drainGate.Release(); }
    }

    private static bool IsSpoolDataFile(string path)
    {
        var name = Path.GetFileName(path);
        return string.Equals(name, LegacyFileName, StringComparison.OrdinalIgnoreCase)
            || (name.StartsWith(SegmentPrefix, StringComparison.OrdinalIgnoreCase)
                && name.EndsWith(SegmentSuffix, StringComparison.OrdinalIgnoreCase)
                && SegmentName.IsMatch(name));
    }

    // 暂存一行可能是带稳定批次编号的信封对象，也可能是旧版样本数组或误写入的单条对象。
    // 无法解析的行仍计入大约条数，但不扩大时间窗。
    private static void InspectPendingLine(ReadOnlyMemory<byte> utf8Json, ref long count, ref long from, ref long to)
    {
        try
        {
            using var doc = JsonDocument.Parse(utf8Json);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in root.EnumerateArray())
                {
                    count++;
                    ApplyTimestamp(ReadTimestamp(item), ref from, ref to);
                }
                return;
            }

            if (root.ValueKind == JsonValueKind.Object &&
                TryGetPropertyIgnoreCase(root, "samples", out var samples) &&
                samples.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in samples.EnumerateArray())
                {
                    count++;
                    ApplyTimestamp(ReadTimestamp(item), ref from, ref to);
                }
                return;
            }

            count++;
            ApplyTimestamp(ReadTimestamp(root), ref from, ref to);
        }
        catch (JsonException)
        {
            count++;
        }
    }

    private static void ApplyTimestamp(long? ts, ref long from, ref long to)
    {
        if (ts is not long value) return;
        if (value < from) from = value;
        if (value > to) to = value;
    }

    private static long? ReadTimestamp(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;
        foreach (var name in new[] { "ts", "Ts" })
        {
            if (element.TryGetProperty(name, out var ts) && ts.TryGetInt64(out var value))
                return value;
        }
        return null;
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement element, string name, out JsonElement value)
    {
        if (element.TryGetProperty(name, out value)) return true;
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    private const int EnvelopeVersion = 2;
    private const int ChecksumHexLength = 64;

    private static string SerializeEnvelope(string batchId, IReadOnlyCollection<HistoryValue> batch)
    {
        var samples = batch as HistoryValue[] ?? batch.ToArray();
        var checksum = ComputeChecksum(batchId, samples);
        return JsonSerializer.Serialize(new SpoolEnvelope(EnvelopeVersion, batchId, samples, checksum), Json);
    }

    /// <summary>
    /// 暂存批次内容校验和（P1-7）：对批次 ID 与每个样本的固定二进制字段做 SHA-256，不依赖 JSON 属性顺序/空白/大小写。
    /// 新版信封 v=2 写入 sha256；解析时重算不一致即整行隔离，绝不当作有效样本补传。
    /// </summary>
    internal static string ComputeChecksum(string batchId, IReadOnlyList<HistoryValue> samples)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var scratch = new byte[8];
        void AppendInt(int value) { BinaryPrimitives.WriteInt32LittleEndian(scratch[..4], value); hash.AppendData(scratch[..4]); }
        void AppendLong(long value) { BinaryPrimitives.WriteInt64LittleEndian(scratch, value); hash.AppendData(scratch); }
        void AppendText(string? value)
        {
            if (value is null) { AppendInt(-1); return; }
            var bytes = Encoding.UTF8.GetBytes(value);
            AppendInt(bytes.Length);
            hash.AppendData(bytes);
        }
        AppendText(batchId);
        AppendInt(samples.Count);
        foreach (var sample in samples)
        {
            AppendInt(sample.TagId);
            AppendLong(sample.Ts);
            AppendLong(BitConverter.DoubleToInt64Bits(sample.Value));
            AppendInt((int)sample.Quality);
            AppendText(sample.Text);
            hash.AppendData([sample.Simulated ? (byte)1 : (byte)0]);
        }
        return Convert.ToHexStringLower(hash.GetCurrentHash());
    }

    // 旧版原始数组行没有显式批次编号：按行内容派生确定性编号，保证重读/重启后仍能命中数据库账本。
    // 同一行内容重复出现视为同一批次重放；同测点同时间的合法新采样位于不同批次行，编号不同，不会被误判。
    private static string LegacyBatchId(ReadOnlySpan<byte> bytes)
    {
        var hash = SHA256.HashData(bytes);
        return "legacy-" + Convert.ToHexString(hash)[..24].ToLowerInvariant();
    }

    private static ParsedSpoolLine ParseSpoolLine(byte[] bytes, bool tooLarge, long byteLength, int maxBatchBytes)
    {
        if (tooLarge)
        {
            return new ParsedSpoolLine(
                LegacyBatchId(bytes.AsSpan()),
                null,
                HistoryQuarantineErrorTypes.LineTooLarge,
                $"单行 {byteLength} 字节超过单批上限 {maxBatchBytes} 字节，未整行载入；仅保留前 {bytes.Length} 字节预览");
        }

        try
        {
            using var doc = JsonDocument.Parse(bytes);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Array)
            {
                var legacy = root.Deserialize<HistoryValue[]>(Json);
                var error = ValidateBatch(legacy);
                return error is null
                    ? new ParsedSpoolLine(LegacyBatchId(bytes), legacy, null, null)
                    : new ParsedSpoolLine(LegacyBatchId(bytes), null, error.Value.Type, error.Value.Detail);
            }

            if (root.ValueKind == JsonValueKind.Object &&
                TryGetPropertyIgnoreCase(root, "samples", out var samplesElement) &&
                samplesElement.ValueKind == JsonValueKind.Array)
            {
                var samples = samplesElement.Deserialize<HistoryValue[]>(Json);
                var error = ValidateBatch(samples);
                if (error is not null)
                    return new ParsedSpoolLine(LegacyBatchId(bytes), null, error.Value.Type, error.Value.Detail);
                var batchId = TryGetPropertyIgnoreCase(root, "id", out var idElement) &&
                              idElement.ValueKind == JsonValueKind.String &&
                              !string.IsNullOrWhiteSpace(idElement.GetString())
                    ? idElement.GetString()!
                    : LegacyBatchId(bytes);
                var version = 1;
                if (TryGetPropertyIgnoreCase(root, "v", out var versionElement) && versionElement.TryGetInt32(out var parsedVersion))
                    version = parsedVersion;
                if (version >= 2)
                {
                    var hasId = TryGetPropertyIgnoreCase(root, "id", out var idElement2) &&
                                idElement2.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(idElement2.GetString());
                    var storedChecksum = TryGetPropertyIgnoreCase(root, "sha256", out var shaElement) && shaElement.ValueKind == JsonValueKind.String
                        ? shaElement.GetString()
                        : null;
                    var actualChecksum = hasId && storedChecksum is { Length: ChecksumHexLength }
                        ? ComputeChecksum(batchId, samples!)
                        : null;
                    if (actualChecksum is null || !string.Equals(actualChecksum, storedChecksum, StringComparison.OrdinalIgnoreCase))
                    {
                        return new ParsedSpoolLine(
                            LegacyBatchId(bytes),
                            null,
                            HistoryQuarantineErrorTypes.ChecksumMismatch,
                            $"暂存批次校验和失败（v={version}，声明样本 {samples!.Length} 条；" +
                            $"{(storedChecksum is { Length: ChecksumHexLength } ? "内容被修改或损坏" : "缺少有效校验和")}），整行隔离不补传",
                            PendingSamples: samples.Length,
                            KnownSamples: samples.Length);
                    }
                }
                return new ParsedSpoolLine(batchId, samples, null, null);
            }

            if (root.ValueKind == JsonValueKind.Object &&
                TryGetPropertyIgnoreCase(root, "tagId", out _) &&
                TryGetPropertyIgnoreCase(root, "ts", out _))
            {
                var single = root.Deserialize<HistoryValue>(Json);
                if (single is not null)
                    return new ParsedSpoolLine(LegacyBatchId(bytes), [single], null, null);
            }

            return new ParsedSpoolLine(
                LegacyBatchId(bytes), null, HistoryQuarantineErrorTypes.InvalidJson, "暂存行既不是样本数组也不是批次对象");
        }
        catch (JsonException ex)
        {
            return new ParsedSpoolLine(LegacyBatchId(bytes), null, HistoryQuarantineErrorTypes.InvalidJson, ex.Message);
        }
    }

    private static (string Type, string Detail)? ValidateBatch(HistoryValue[]? batch)
    {
        if (batch is null || batch.Length == 0)
            return (HistoryQuarantineErrorTypes.EmptyBatch, "样本数组为空");
        if (batch.Any(x => x is null))
            return (HistoryQuarantineErrorTypes.InvalidJson, "样本数组包含空元素");
        return null;
    }
    // 按写入顺序流式补传：逐行有界读取、逐批确认并落断点；任一批次写失败立即停止，
    // 未确认行仍留在原分段文件中，下一轮从断点继续。补传期间不长时间持有 _gate，实时写入仍可落盘。
    // timeBudget 限制单次排空时长：到点停在已完成的批次之间，断点已保存，不当作失败。
    public Task DrainAsync(Func<IReadOnlyCollection<HistoryValue>, Task> write, CancellationToken cancellationToken, TimeSpan? timeBudget = null) =>
        DrainBatchesAsync(batch => write(batch.Values), cancellationToken, timeBudget);

    /// <summary>逐批补传并携带稳定批次编号；writer 应把 batchId 一并持久化以支持跨进程幂等重放。</summary>
    public async Task DrainBatchesAsync(Func<HistorySpoolBatch, Task> write, CancellationToken cancellationToken, TimeSpan? timeBudget = null)
    {
        var budget = timeBudget is { } value && value > TimeSpan.Zero ? value : Timeout.InfiniteTimeSpan;
        await _drainGate.WaitAsync(cancellationToken);
        try
        {
            // 预算只约束实际补传阶段：等锁与列目录不计入，且每轮至少尝试一批，避免高负载下零进度空转。
            var watch = budget == Timeout.InfiniteTimeSpan ? null : System.Diagnostics.Stopwatch.StartNew();
            var attemptedAny = false;
            var failed = false;
            Exception? failure = null;
            // 本轮内删除失败（被占用）的分段：已推进到文件末尾断点，先跳过并继续处理其他分段，避免同轮无限重试。
            var deferredDeletes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            while (true)
            {
                List<string> files;
                await _gate.WaitAsync(cancellationToken);
                try
                {
                    DiscoverState();
                    EnsurePendingSamplesLocked();
                    files = ListPendingFiles();
                }
                finally { _gate.Release(); }
                if (files.Count == 0) break;
                if (files.All(deferredDeletes.Contains)) break;

                var stop = false;
                foreach (var path in files)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (deferredDeletes.Contains(path)) continue;
                    if (failed) { stop = true; break; }
                    if (watch is not null && attemptedAny && watch.Elapsed >= budget) { stop = true; break; }

                    await _gate.WaitAsync(cancellationToken);
                    try
                    {
                        if (!File.Exists(path)) continue;
                        _drainingPath = path;
                    }
                    finally { _gate.Release(); }

                    DrainFileOutcome outcome;
                    try
                    {
                        outcome = await DrainFileAsync(path, write, cancellationToken, watch, budget);
                    }
                    finally
                    {
                        await _gate.WaitAsync(CancellationToken.None);
                        try
                        {
                            if (string.Equals(_drainingPath, path, StringComparison.OrdinalIgnoreCase)) _drainingPath = null;
                        }
                        finally { _gate.Release(); }
                    }

                    if (outcome.Attempted) attemptedAny = true;
                    if (outcome.Failure is not null)
                    {
                        failed = true;
                        failure = outcome.Failure;
                        stop = true;
                        break;
                    }
                    if (outcome.Deferred)
                    {
                        deferredDeletes.Add(path);
                        continue;
                    }
                    if (outcome.Stop)
                    {
                        stop = true;
                        break;
                    }
                }

                if (failed || stop) break;
                // 快照内分段全部补完后再看一眼目录：补传期间实时追加滚动出的新段会被继续排空。
            }

            await _gate.WaitAsync(CancellationToken.None);
            try { DiscoverState(); }
            finally { _gate.Release(); }
            if (failed) throw new IOException("历史暂存仍有待补传批次", failure);
        }
        finally { _drainGate.Release(); }
    }

    private enum SegmentCompletion { Deleted, Grew, Busy, Invalid }

    private sealed record DrainFileOutcome(bool Attempted, bool Stop, Exception? Failure, bool Deferred = false);

    // 单个分段的补传断点写入器：每批在数据库提交后立即持久化断点，成功后才推进内存断点；
    // 持久化失败时保持原断点并让本轮失败，绝不提前扣减待补传计数。
    private sealed class DrainCheckpoint
    {
        private readonly HistorySpool _spool;
        private readonly string _path;
        private int _fingerprintLength = -1;
        private string _fingerprint = string.Empty;
        private bool _everSaved;

        public DrainCheckpoint(HistorySpool spool, string path, HistorySpoolCheckpoint? loaded, long offset, int lineNumber)
        {
            _spool = spool;
            _path = path;
            Offset = offset;
            LineNumber = lineNumber;
            if (loaded is null) return;
            _fingerprintLength = loaded.FingerprintLength;
            _fingerprint = loaded.Fingerprint ?? string.Empty;
            Batches = loaded.ReplayedBatches;
            Samples = loaded.ReplayedSamples;
            _everSaved = true;
        }

        public long Offset { get; private set; }
        public int LineNumber { get; private set; }
        public long Batches { get; private set; }
        public long Samples { get; private set; }
        public bool EverSaved => _everSaved;

        /// <summary>候选推进到指定位置并立即落盘；只有落盘成功才提交内存状态。返回 false 表示断点写入失败。</summary>
        public bool TryConfirmAndSave(long offset, int lineNumber, long samplesDelta = 0, long batchesDelta = 0)
        {
            if (offset < Offset) return true;
            return TryPersist(offset, lineNumber, Batches + batchesDelta, Samples + samplesDelta);
        }

        /// <summary>把当前内存断点立即落盘（用于退出前/预算暂停）；返回 false 表示断点写入失败。</summary>
        public bool SaveNow() => TryPersist(Offset, LineNumber, Batches, Samples);

        private bool TryPersist(long nextOffset, int nextLine, long nextBatches, long nextSamples)
        {
            if (_everSaved && nextOffset == Offset && nextLine == LineNumber && nextBatches == Batches && nextSamples == Samples)
                return true;
            if (_fingerprintLength < 0)
                (_fingerprintLength, _fingerprint) = HistorySpoolCheckpoint.ComputeFingerprint(_path);
            long fileLength;
            try { fileLength = File.Exists(_path) ? new FileInfo(_path).Length : nextOffset; }
            catch { fileLength = nextOffset; }
            var record = new HistorySpoolCheckpoint(
                Path.GetFileName(_path), nextOffset, nextLine, fileLength,
                Math.Max(0, _fingerprintLength), _fingerprint ?? string.Empty,
                nextBatches, nextSamples, _spool._clock());
            if (!HistorySpoolCheckpoint.TrySave(_path, record,
                    beforeCommit: () => _spool.PhaseHook?.Invoke(PhaseBeforeProgressCommit)))
                return false;
            Offset = nextOffset;
            LineNumber = nextLine;
            Batches = nextBatches;
            Samples = nextSamples;
            _everSaved = true;
            return true;
        }
    }

    private async Task<DrainFileOutcome> DrainFileAsync(
        string path,
        Func<HistorySpoolBatch, Task> write,
        CancellationToken cancellationToken,
        System.Diagnostics.Stopwatch? watch,
        TimeSpan budget)
    {
        if (!File.Exists(path))
        {
            HistorySpoolCheckpoint.TryDelete(path);
            return new DrainFileOutcome(false, Stop: false, Failure: null);
        }

        var loaded = HistorySpoolCheckpoint.TryLoad(path);
        long startOffset = 0;
        int startLine = 1;
        HistorySpoolCheckpoint? resumed = null;
        if (loaded is not null)
        {
            if (await loaded.MatchesFileAsync(path, cancellationToken))
            {
                startOffset = loaded.NextOffset;
                startLine = loaded.NextLineNumber;
                resumed = loaded;
            }
            else
            {
                HistorySpoolCheckpoint.TryDelete(path);
                // 断点失效（源文件被替换/截断）：待补传样本数需要重新扫描。
                Interlocked.Exchange(ref _pendingSamples, -1);
            }
        }

        var attempted = false;
        var failed = false;
        Exception? failure = null;
        var budgetStopped = false;
        var deferredDelete = false;
        var completed = false;
        var aborted = false;

        // 尾部截断先处理：只有原始残片可靠写入隔离目录后才截断源文件；隔离失败源文件保持原样。
        var tail = await HistorySpoolReader.FindTruncatedTailAsync(path, startOffset, startLine, _maxBatchBytes, cancellationToken);
        if (tail is not null)
        {
            if (!tail.Empty)
            {
                var detail = "文件尾部截断（缺少换行或 JSON 不完整）";
                if (tail.TooLarge)
                    detail += $"；尾行 {tail.RawLength} 字节超过单批上限 {_maxBatchBytes} 字节，仅保留前 {tail.Bytes.Length} 字节预览";
                var record = HistoryQuarantineStore.CreateRecord(
                    path, tail.Offset, tail.LineNumber, 1, _clock(),
                    HistoryQuarantineErrorTypes.TruncatedTail, detail, Encoding.UTF8.GetString(tail.Bytes));
                try
                {
                    var saved = _quarantine.Save(record);
                    RecordQuarantineGaps(saved);
                    Interlocked.Increment(ref _corrupt);
                    TruncateTo(path, tail.Offset);
                    AdjustPendingSamples(-1);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException and not HistorySpoolCrashException)
                {
                    Interlocked.Increment(ref _isolateFailures);
                    return new DrainFileOutcome(attempted, Stop: true,
                        Failure: new IOException($"历史暂存损坏尾部隔离失败，原始文件保持不变：{Path.GetFileName(path)}", ex));
                }
            }
            else
            {
                TruncateTo(path, tail.Offset);
            }

            if (startOffset > tail.Offset)
            {
                // 文件被截断到断点之前：断点失效，从头开始并重新统计待补传样本数。
                startOffset = 0;
                startLine = 1;
                resumed = null;
                HistorySpoolCheckpoint.TryDelete(path);
                Interlocked.Exchange(ref _pendingSamples, -1);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        var state = new DrainCheckpoint(this, path, resumed, startOffset, startLine);
        var pendingCorrupt = new List<HistorySpoolLine>();
        long pendingCorruptSamples = 0;
        string? pendingErrorType = null;
        string? pendingErrorDetail = null;

        Exception ProgressFailure() => new IOException($"历史暂存补传进度持久化失败，批次将在下次启动时幂等重放：{Path.GetFileName(path)}");

        async ValueTask<bool> FlushCorruptAsync()
        {
            if (pendingCorrupt.Count == 0) return true;
            var group = pendingCorrupt.ToArray();
            pendingCorrupt.Clear();
            var corruptSamples = pendingCorruptSamples;
            pendingCorruptSamples = 0;
            var errorType = pendingErrorType ?? HistoryQuarantineErrorTypes.InvalidJson;
            var errorDetail = pendingErrorDetail;
            pendingErrorType = null;
            pendingErrorDetail = null;
            var first = group[0];
            var rawGroup = string.Join("\n", group.Select(x => x.GetText()));
            var record = HistoryQuarantineStore.CreateRecord(
                path, first.Offset, first.LineNumber, group.Length, _clock(), errorType, errorDetail, rawGroup,
                missingSamples: errorType == HistoryQuarantineErrorTypes.ChecksumMismatch ? corruptSamples : null);
            try
            {
                var saved = _quarantine.Save(record);
                RecordQuarantineGaps(saved);
                var last = group[^1];
                if (!state.TryConfirmAndSave(last.NextOffset, last.LineNumber + 1))
                {
                    failed = true;
                    failure ??= ProgressFailure();
                    return false;
                }
                Interlocked.Add(ref _corrupt, group.Length);
                // PendingSamples 估算在 InspectPendingLine 中按信封 samples 数计；校验和失败行也按声明样本数扣减，
                // 避免隔离后待补传计数残留虚假积压。旧式损坏行按每行 1 条估算。
                AdjustPendingSamples(-Math.Max(1, corruptSamples));
                return true;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException and not HistorySpoolCrashException)
            {
                // 隔离目录不可写：原始损坏行与后续内容都留在分段文件中，断点不越过该组，等待下一轮重试。
                Interlocked.Increment(ref _isolateFailures);
                failed = true;
                failure ??= new IOException($"历史暂存损坏行隔离失败，原始损坏内容保留在暂存文件中：{Path.GetFileName(path)}", ex);
                return false;
            }
        }

        HistorySpoolReader? reader = null;
        try
        {
            reader = new HistorySpoolReader(path, startOffset, startLine, _maxBatchBytes, useAsync: true);
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                HistorySpoolLine? line;
                try
                {
                    line = await reader.ReadLineAsync(cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (IOException ex)
                {
                    failed = true;
                    failure = ex;
                    break;
                }

                if (line is null)
                {
                    if (pendingCorrupt.Count > 0 && !await FlushCorruptAsync()) break;
                    if (failed) break;
                    if (!state.TryConfirmAndSave(reader.Position, reader.NextLineNumber))
                    {
                        failed = true;
                        failure ??= ProgressFailure();
                        break;
                    }
                    var resumeOffset = reader.Position;
                    var resumeLine = reader.NextLineNumber;
                    // 先关闭读句柄再校验/删除文件，避免 Windows 上 delete-pending 文件阻塞新一轮 AppendAsync 重建同名段。
                    await reader.DisposeAsync();
                    reader = null;
                    var completion = await TryCompleteSegmentAsync(path, resumeOffset);
                    if (completion == SegmentCompletion.Deleted)
                    {
                        completed = true;
                        break;
                    }
                    if (completion == SegmentCompletion.Grew)
                    {
                        // 补传期间活跃分段被实时追加：预算内继续追读；否则保存断点留待下一轮。
                        if (watch is not null && attempted && watch.Elapsed >= budget)
                        {
                            budgetStopped = true;
                            break;
                        }
                        reader = new HistorySpoolReader(path, resumeOffset, resumeLine, _maxBatchBytes, useAsync: true);
                        continue;
                    }
                    if (completion == SegmentCompletion.Busy)
                    {
                        // 文件暂时删不掉（被占用）：断点已在末尾，本段先跳过，继续处理其他分段，后续周期重试删除。
                        deferredDelete = true;
                        break;
                    }
                    // 文件在补传期间被外部截短或删除：断点作废，下一轮从头扫描。
                    HistorySpoolCheckpoint.TryDelete(path);
                    Interlocked.Exchange(ref _pendingSamples, -1);
                    budgetStopped = true;
                    break;
                }

                if (line.IsBlank)
                {
                    if (!await FlushCorruptAsync()) break;
                    if (!state.TryConfirmAndSave(line.NextOffset, line.LineNumber + 1))
                    {
                        failed = true;
                        failure ??= ProgressFailure();
                        break;
                    }
                    continue;
                }
                if (failed) break;
                if (watch is not null && attempted && watch.Elapsed >= budget)
                {
                    // 预算用完：先结算已发现的损坏行，当前及后续行仍留在原分段文件中，断点停在当前行之前。
                    if (!await FlushCorruptAsync()) break;
                    budgetStopped = true;
                    break;
                }

                attempted = true;
                var parsed = line.IsTail
                    ? new ParsedSpoolLine(
                        LegacyBatchId(line.Bytes),
                        null,
                        HistoryQuarantineErrorTypes.TruncatedTail,
                        "文件尾部截断（缺少换行或 JSON 不完整）")
                    : ParseSpoolLine(line.Bytes, line.TooLarge, line.ByteLength, _maxBatchBytes);

                if (parsed.Samples is null)
                {
                    var errorType = parsed.ErrorType ?? HistoryQuarantineErrorTypes.InvalidJson;
                    if (pendingCorrupt.Count > 0 && !string.Equals(pendingErrorType, errorType, StringComparison.Ordinal))
                    {
                        if (!await FlushCorruptAsync()) break;
                    }
                    if (failed) break;
                    pendingErrorType ??= errorType;
                    pendingErrorDetail ??= parsed.ErrorDetail;
                    pendingCorrupt.Add(line);
                    pendingCorruptSamples += parsed.PendingSamples;
                    continue;
                }

                if (!await FlushCorruptAsync()) break;

                var batch = parsed.Samples;
                try
                {
                    await write(new HistorySpoolBatch(parsed.BatchId, Path.GetFileName(path), line.LineNumber, batch));
                    if (!state.TryConfirmAndSave(line.NextOffset, line.LineNumber + 1, samplesDelta: batch.Length, batchesDelta: 1))
                    {
                        failed = true;
                        failure ??= ProgressFailure();
                        break;
                    }
                    // 只有断点已原子落盘后才扣减内存待补传计数，避免“计数已减、进度未存”的统计漂移。
                    AdjustPendingSamples(-batch.Length);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (HistorySpoolCrashException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    failed = true;
                    failure = ex;
                    // 断点停留在当前行之前，当前及后续行原样留在分段文件中。
                    break;
                }
            }
        }
        catch (HistorySpoolCrashException)
        {
            aborted = true;
            throw;
        }
        finally
        {
            if (reader is not null) await reader.DisposeAsync();
            if (!completed && !aborted && !failed && !deferredDelete)
            {
                // 正常退出/预算暂停时补齐最后进度；失败不吞掉，避免留下与磁盘积压不符的内存计数。
                if (!state.SaveNow())
                {
                    failed = true;
                    failure ??= ProgressFailure();
                }
            }
        }

        if (failed) return new DrainFileOutcome(attempted, Stop: true, failure);
        if (budgetStopped) return new DrainFileOutcome(attempted, Stop: true, Failure: null);
        if (deferredDelete) return new DrainFileOutcome(attempted, Stop: false, Failure: null, Deferred: true);
        return new DrainFileOutcome(attempted, Stop: false, Failure: null);
    }

    private async Task<SegmentCompletion> TryCompleteSegmentAsync(string path, long expectedOffset)
    {
        await _gate.WaitAsync(CancellationToken.None);
        try
        {
            if (!File.Exists(path))
            {
                HistorySpoolCheckpoint.TryDelete(path);
                return SegmentCompletion.Deleted;
            }
            long length;
            try { length = new FileInfo(path).Length; }
            catch (IOException) { return SegmentCompletion.Invalid; }
            if (length == expectedOffset)
            {
                PhaseHook?.Invoke(PhaseBeforeFileDelete);
                if (!TryDeleteFile(path)) return SegmentCompletion.Busy;
                HistorySpoolCheckpoint.TryDelete(path);
                if (_activePath is not null && string.Equals(_activePath, path, StringComparison.OrdinalIgnoreCase))
                    _activePath = null;
                return SegmentCompletion.Deleted;
            }
            return length > expectedOffset ? SegmentCompletion.Grew : SegmentCompletion.Invalid;
        }
        finally { _gate.Release(); }
    }

    private void AdjustPendingSamples(long delta)
    {
        var known = Interlocked.Read(ref _pendingSamples);
        while (known >= 0)
        {
            var next = Math.Max(0, known + delta);
            var seen = Interlocked.CompareExchange(ref _pendingSamples, next, known);
            if (seen == known) break;
            known = seen;
        }
    }

    private static void TruncateTo(string path, long length)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.Read);
        stream.SetLength(length);
        stream.Flush(true);
    }

    private void RecordQuarantineGaps(HistoryQuarantineRecord record)
    {
        if (_lossLog is null || record.TimeFrom is not long timeFrom) return;
        var timeTo = record.TimeTo ?? timeFrom;
        var linesText = record.LineCount > 1
            ? string.Create(CultureInfo.InvariantCulture, $"第 {record.LineNumber}–{record.LineNumber + record.LineCount - 1} 行（{record.LineCount} 行）")
            : string.Create(CultureInfo.InvariantCulture, $"第 {record.LineNumber} 行");
        var knownSamples = record.MissingSamples;
        var detail = knownSamples is long count
            ? $"[q:{record.Id}] 历史暂存 {record.SourceFile} {linesText} 损坏已隔离（{record.ErrorType}），隔离样本 {count} 条（按批次声明值，待人工核查/修复后可重新导入）；隔离记录见 {record.PayloadFile}"
            : $"[q:{record.Id}] 历史暂存 {record.SourceFile} {linesText} 损坏已隔离（{record.ErrorType}），丢失样本数未知；隔离记录见 {record.PayloadFile}";
        if (detail.Length > 480) detail = detail[..480];
        if (record.TagIds.Length > 0)
        {
            foreach (var tagId in record.TagIds)
                _lossLog.Record(HistoryGapKind.Quarantined, timeFrom, timeTo, tagId, detail, count: knownSamples,
                    eventId: $"quarantine:{record.Id}", rangeConfidence: HistoryGapRangeConfidence.Estimated);
        }
        else
        {
            _lossLog.Record(HistoryGapKind.Quarantined, timeFrom, timeTo, null, detail, count: knownSamples,
                eventId: $"quarantine:{record.Id}", rangeConfidence: HistoryGapRangeConfidence.Estimated);
        }
    }

    private void DiscoverState()
    {
        if (!Directory.Exists(_directory))
        {
            _activePath = null;
            _nextSequence = 1;
            return;
        }

        var max = 0;
        string? latestPath = null;
        foreach (var path in Directory.EnumerateFiles(_directory, SegmentPrefix + "*" + SegmentSuffix))
        {
            var name = Path.GetFileName(path);
            var match = SegmentName.Match(name);
            if (!match.Success) continue;
            if (!int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var seq)) continue;
            if (seq > max || (seq == max && string.CompareOrdinal(name, Path.GetFileName(latestPath)) > 0))
            {
                max = seq;
                latestPath = path;
            }
        }

        _nextSequence = max + 1;
        if (latestPath is not null)
        {
            try
            {
                var length = new FileInfo(latestPath).Length;
                _activePath = length < _segmentBytes ? latestPath : null;
            }
            catch { _activePath = null; }
        }
        else _activePath = null;
    }

    private bool IsDrainingPath(string path) =>
        _drainingPath is not null && string.Equals(path, _drainingPath, StringComparison.OrdinalIgnoreCase);

    private string EnsureActiveSegment(long upcomingBytes)
    {
        if (_activePath is not null && File.Exists(_activePath))
        {
            // 正在补传读取的分段保持不可变：实时写入滚动到新段，避免边读边写导致读到半行或误截断。
            if (IsDrainingPath(_activePath))
            {
                _activePath = null;
            }
            else
            {
                var length = new FileInfo(_activePath).Length;
                // 段已满，或本批次放不下且段内已有数据：滚动到新段。单批超过段上限时仍写入当前/新段。
                if (length >= _segmentBytes)
                    _activePath = null;
                else if (length > 0 && length + upcomingBytes > _segmentBytes && upcomingBytes <= _segmentBytes)
                    _activePath = null;
                else
                    return _activePath;
            }
        }

        var legacy = Path.Combine(_directory, LegacyFileName);
        if (File.Exists(legacy) && !IsDrainingPath(legacy))
        {
            var length = new FileInfo(legacy).Length;
            if (length < _segmentBytes && (length + upcomingBytes <= _segmentBytes || upcomingBytes > _segmentBytes))
            {
                _activePath = legacy;
                return _activePath;
            }
        }

        var path = SegmentPath(_nextSequence++);
        _activePath = path;
        return path;
    }

    // 段号单调递增且文件名带一次性随机后缀：删除旧段后重启不会复用旧路径，已落盘断点/备份不会和同名新段混淆。
    private string SegmentPath(int sequence) =>
        Path.Combine(_directory, SegmentPrefix + sequence.ToString("D6", CultureInfo.InvariantCulture) +
            "-" + Guid.NewGuid().ToString("N")[..8] + SegmentSuffix);

    private List<string> ListPendingFiles()
    {
        var result = new List<string>();
        if (!Directory.Exists(_directory)) return result;

        var legacy = Path.Combine(_directory, LegacyFileName);
        if (File.Exists(legacy)) result.Add(legacy);

        var segments = new List<(int Seq, string Name, string Path)>();
        foreach (var path in Directory.EnumerateFiles(_directory, SegmentPrefix + "*" + SegmentSuffix))
        {
            var name = Path.GetFileName(path);
            var match = SegmentName.Match(name);
            if (!match.Success) continue;
            if (!int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var seq)) continue;
            segments.Add((seq, name, path));
        }

        segments.Sort((a, b) =>
        {
            var bySeq = a.Seq.CompareTo(b.Seq);
            return bySeq != 0 ? bySeq : string.CompareOrdinal(a.Name, b.Name);
        });
        foreach (var item in segments) result.Add(item.Path);
        return result;
    }

    private long PendingBytesLocked() => ListPendingFiles().Sum(EffectivePendingBytes);

    // 一个分段尚未补传的字节数：文件长度减去已确认断点偏移。断点失效或损坏时按整文件计。
    private static long EffectivePendingBytes(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) return 0L;
            var length = info.Length;
            var checkpoint = HistorySpoolCheckpoint.TryLoad(path);
            if (checkpoint is null) return length;
            return Math.Max(0L, length - Math.Clamp(checkpoint.NextOffset, 0L, length));
        }
        catch
        {
            return 0L;
        }
    }

    private bool TryDropOldestCompleteSegment(long neededBytes, long pending)
    {
        var files = ListPendingFiles();
        foreach (var path in files)
        {
            if (_activePath is not null && string.Equals(path, _activePath, StringComparison.OrdinalIgnoreCase))
                continue;
            // 正在被补传读取的分段不淘汰，避免边读边删或断点文件成为孤儿。
            if (_drainingPath is not null && string.Equals(path, _drainingPath, StringComparison.OrdinalIgnoreCase))
                continue;

            try
            {
                var length = EffectivePendingBytes(path);
                if (length <= 0) continue;
                if (!TryDeleteFile(path))
                {
                    Interlocked.Increment(ref _pruneFailures);
                    continue;
                }
                HistorySpoolCheckpoint.TryDelete(path);
                Interlocked.Exchange(ref _pendingSamples, -1);
                Interlocked.Increment(ref _dropped);
                var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                _lossLog?.Record(HistoryGapKind.SpoolDropped, now - 1, now,
                    detail: $"丢弃暂存分段 {Path.GetFileName(path)}",
                    eventId: $"spool-segment:{now}:{Path.GetFileName(path)}",
                    rangeConfidence: HistoryGapRangeConfidence.Estimated);
                pending -= length;
                if (pending + neededBytes <= _maxBytes) return true;
            }
            // 删除失败（文件被读者占用等）：少扣这部分 pending，让下一轮再尝试淘汰。
            catch { Interlocked.Increment(ref _pruneFailures); }
        }

        return pending + neededBytes <= _maxBytes;
    }

    public long MinFreeMb => _minFreeMb;

    private void RecordDrop(IReadOnlyCollection<HistoryValue> batch, string reason)
    {
        if (batch.Count == 0) return;
        var from = batch.Min(x => x.Ts);
        var to = batch.Max(x => x.Ts);
        _lossLog?.Record(HistoryGapKind.SpoolDropped, from, to, detail: $"{reason}，{batch.Count} 条", count: batch.Count,
            eventId: $"spool-drop:{from}:{to}:{batch.Count}", rangeConfidence: HistoryGapRangeConfidence.Exact);
    }


    private bool IsDiskCriticallyLow()
    {
        if (_minFreeMb <= 0) return false;
        try
        {
            long? free;
            if (_freeBytesProbe is not null) free = _freeBytesProbe();
            else
            {
                var root = Path.GetPathRoot(_historyRoot);
                if (string.IsNullOrEmpty(root)) return false;
                free = new DriveInfo(root).AvailableFreeSpace;
            }
            if (free is null || free <= 0) return false;
            return free.Value < _minFreeMb * 1024L * 1024L;
        }
        // 探测失败按“磁盘不紧张”处理（fail-open）：宁可继续缓冲，也不因拿不到空间信息而丢数据；
        // 真写不进去时仍有写入失败的重试与丢弃保护兜底。
        catch
        {
            return false;
        }
    }

    private bool TryDeleteFile(string path)
    {
        try
        {
            var injected = DeleteFaultInjector?.Invoke(path);
            if (injected is not null) throw injected;
            if (File.Exists(path)) File.Delete(path);
            return true;
        }
        catch (FileNotFoundException) { return true; }
        catch (DirectoryNotFoundException) { return true; }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _lastDeleteError = ex.Message;
            var failures = Interlocked.Increment(ref _deleteFailures);
            _logger.LogWarning(ex,
                "历史暂存分段已完成补传但删除失败（累计 {FailureCount} 次），原始文件保留并将在后续周期重试删除：{Segment}",
                failures, Path.GetFileName(path));
            return false;
        }
    }
}

public sealed record HistorySpoolPending(int Segments, long Bytes, long ApproxCount, long? From, long? To);

public sealed record HistorySpoolReconcileResult(
    long MemorySamplesBefore, long DiskSamples, long DiskBytes, int DiskSegments, bool Corrected);

/// <summary>补传回调收到的单个批次：稳定批次编号 + 分段/行位置 + 样本。</summary>
public sealed record HistorySpoolBatch(string BatchId, string SegmentId, int LineNumber, HistoryValue[] Values);
