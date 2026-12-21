using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Scada.Core.Models;

namespace Scada.Engine.History;

// 历史写入的落盘暂存：写库失败先把批次追加到磁盘分段，恢复后按原序补传，整段补传成功才删除。
// 分段轮转便于满盘/损坏尾部隔离；默认满盘拒收，可选丢弃最旧完整段。
public sealed class HistorySpool
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly Regex SegmentName = new(@"^history-spool-(\d+)\.ndjson$", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public const string LegacyFileName = "history-spool.ndjson";
    public const string SegmentPrefix = "history-spool-";
    public const string SegmentSuffix = ".ndjson";

    private readonly string _historyRoot;
    private readonly string _directory;
    private readonly long _maxBytes;
    private readonly long _segmentBytes;
    private readonly long _minFreeMb;
    private readonly Func<long?>? _freeBytesProbe;
    private readonly bool _dropOldestOnFull;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private long _dropped, _spilled, _corrupt, _pruneFailures, _isolateFailures;
    // 待补传样本数（约等于，损坏行不计）：首次查询扫描分段，此后随写入/补传增量维护。
    // -1 表示未知，下次 PendingSamples 会扫描；淘汰分段或合入目录时重置为未知。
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
        HistoryLossLog? lossLog = null)
    {
        if (string.IsNullOrWhiteSpace(historyRoot)) throw new ArgumentException("历史根目录不能为空", nameof(historyRoot));
        if (maxBytes < 512) throw new ArgumentOutOfRangeException(nameof(maxBytes));
        if (segmentBytes < 64) throw new ArgumentOutOfRangeException(nameof(segmentBytes));
        _historyRoot = Path.GetFullPath(historyRoot);
        _directory = Path.Combine(_historyRoot, "_spool");
        _maxBytes = maxBytes;
        // 单段不超过总上限，便于测试只调 maxBytes 时仍可用。
        _segmentBytes = Math.Min(segmentBytes, maxBytes);
        // 拒收门槛（MB）：只有可用空间低于该值才拒绝落盘；与告警阈值 DiskFreeWarnGb 相互独立。
        _minFreeMb = Math.Max(0, minFreeMb);
        _freeBytesProbe = freeBytesProbe;
        _dropOldestOnFull = dropOldestOnFull;
        _lossLog = lossLog;
        DiscoverState();
    }

    // 兼容旧测试：指向遗留单文件路径（可能不存在）；运行时以分段为准。
    public string FilePath => Path.Combine(_directory, LegacyFileName);
    public string DirectoryPath => _directory;
    public long DroppedBatches => Interlocked.Read(ref _dropped);
    private readonly HistoryLossLog? _lossLog;
    public long SpilledBatches => Interlocked.Read(ref _spilled);
    public long CorruptLines => Interlocked.Read(ref _corrupt);
    // 淘汰旧分段时删除失败（文件被读者/杀软占用）的次数。持续增长说明暂存永远降不下来，
    // 光看 PendingBytes 只会看到"一直很满"，看不出原因是删不掉。
    public long PruneFailures => Interlocked.Read(ref _pruneFailures);
    // 损坏尾部隔离失败（侧写 .corrupt 或截断失败）的次数：该段会在每轮补传时重复报错。
    public long IsolateFailures => Interlocked.Read(ref _isolateFailures);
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
                return ListPendingFiles().Sum(path =>
                {
                    try { return new FileInfo(path).Length; }
                    catch { return 0L; }
                });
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
            try { bytes += new FileInfo(path).Length; } catch { }
            IEnumerable<string> lines;
            try { lines = File.ReadLines(path); }
            catch { continue; }
            foreach (var line in lines)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                // 每行是一批样本的 JSON 数组（AppendAsync 一次写入一批），大约条数按样本计，不是按行计。
                InspectPendingLine(line, ref count, ref from, ref to);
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
        var line = JsonSerializer.Serialize(batch.ToArray(), Json);
        var bytes = Encoding.UTF8.GetByteCount(line) + 1;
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
    public async Task<bool> CopyToAsync(string target, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var files = ListPendingFiles();
            if (files.Count == 0) return false;
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(target))!);
            await using var destination = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            foreach (var path in files)
            {
                await using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                await source.CopyToAsync(destination, cancellationToken);
            }

            destination.Flush(true);
            return true;
        }
        finally { _gate.Release(); }
    }

    // 备份：把整个 _spool 目录（分段 + 遗留单文件，不含 .corrupt/.tmp）拷到目标目录。
    public async Task<IReadOnlyList<string>> CopyDirectoryToAsync(string targetDirectory, CancellationToken cancellationToken)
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
                await using (var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                await using (var dest = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    await source.CopyToAsync(dest, cancellationToken);
                    dest.Flush(true);
                }

                copied.Add(destination);
            }

            return copied;
        }
        finally { _gate.Release(); }
    }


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
        await _gate.WaitAsync(cancellationToken);
        try
        {
            DiscoverState();
            Directory.CreateDirectory(_directory);
            var imported = 0;
            foreach (var file in Directory.EnumerateFiles(sourceDirectory, "*", SearchOption.TopDirectoryOnly).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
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

    // 暂存一行是样本数组；兼容误写入的单条对象。无法解析的行仍计入大约条数，但不扩大时间窗。
    private static void InspectPendingLine(string line, ref long count, ref long from, ref long to)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in doc.RootElement.EnumerateArray())
                {
                    count++;
                    ApplyTimestamp(ReadTimestamp(item), ref from, ref to);
                }
                return;
            }

            count++;
            ApplyTimestamp(ReadTimestamp(doc.RootElement), ref from, ref to);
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
    // 按写入顺序补传；任一批次写失败立即停止，剩余批次原序写回磁盘等待下一轮。
    // timeBudget 限制单次排空时长：到点停在已完成的批次之间，剩余留在磁盘等下一周期，不当作失败。
    public async Task DrainAsync(Func<IReadOnlyCollection<HistoryValue>, Task> write, CancellationToken cancellationToken, TimeSpan? timeBudget = null)
    {
        var budget = timeBudget is { } value && value > TimeSpan.Zero ? value : Timeout.InfiniteTimeSpan;
        await _gate.WaitAsync(cancellationToken);
        try
        {
            DiscoverState();
            EnsurePendingSamplesLocked();
            var files = ListPendingFiles();
            if (files.Count == 0) return;
            // 预算只约束实际补传阶段：等锁与列目录不计入，且每轮至少尝试一批，避免高负载下零进度空转。
            var watch = budget == Timeout.InfiniteTimeSpan ? null : System.Diagnostics.Stopwatch.StartNew();
            var attemptedAny = false;
            var failed = false;
            Exception? failure = null;

            foreach (var path in files)
            {
                if (failed) break;
                if (watch is not null && attemptedAny && watch.Elapsed >= budget) break;
                attemptedAny = true;
                var (remaining, fileFailed, _, fileFailure) = await DrainFileAsync(path, write, cancellationToken, watch, budget);
                if (fileFailed)
                {
                    failed = true;
                    failure = fileFailure;
                    if (remaining.Count == 0) TryDelete(path);
                    else await RewriteFileAsync(path, remaining, cancellationToken);
                    break;
                }

                if (remaining.Count == 0) TryDelete(path);
                else await RewriteFileAsync(path, remaining, cancellationToken);
            }

            DiscoverState();
            if (failed) throw new IOException("历史暂存仍有待补传批次", failure);
        }
        finally { _gate.Release(); }
    }

    private async Task<(List<string> Remaining, bool Failed, bool Progressed, Exception? Failure)> DrainFileAsync(
        string path,
        Func<IReadOnlyCollection<HistoryValue>, Task> write,
        CancellationToken cancellationToken,
        System.Diagnostics.Stopwatch? watch = null,
        TimeSpan budget = default)
    {
        var remaining = new List<string>();
        var failed = false;
        var progressed = false;
        Exception? failure = null;
        var lines = await ReadLinesRepairingTailAsync(path, cancellationToken);
        var attemptedAny = false;
        for (var index = 0; index < lines.Count; index++)
        {
            var line = lines[index];
            if (string.IsNullOrWhiteSpace(line)) continue;
            if (failed) { remaining.Add(line); continue; }
            if (watch is not null && attemptedAny && watch.Elapsed >= budget)
            {
                // 预算用完：当前及后续行原样留在磁盘，下一次继续，不记失败。
                remaining.Add(line);
                for (var rest = index + 1; rest < lines.Count; rest++)
                    if (!string.IsNullOrWhiteSpace(lines[rest])) remaining.Add(lines[rest]);
                break;
            }
            attemptedAny = true;

            HistoryValue[]? batch;
            try { batch = JsonSerializer.Deserialize<HistoryValue[]>(line, Json); }
            catch (JsonException)
            {
                Interlocked.Increment(ref _corrupt);
                progressed = true;
                continue;
            }

            if (batch is null || batch.Length == 0)
            {
                Interlocked.Increment(ref _corrupt);
                progressed = true;
                continue;
            }

            try
            {
                await write(batch);
                var known = Interlocked.Read(ref _pendingSamples);
                if (known >= 0) Interlocked.Exchange(ref _pendingSamples, Math.Max(0, known - batch.Length));
                progressed = true;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                failed = true;
                failure = ex;
                remaining.Add(line);
            }
        }

        return (remaining, failed, progressed, failure);
    }

    private async Task<List<string>> ReadLinesRepairingTailAsync(string path, CancellationToken cancellationToken)
    {
        var raw = await File.ReadAllBytesAsync(path, cancellationToken);
        if (raw.Length == 0) return [];

        var text = Encoding.UTF8.GetString(raw);
        var endsWithNewline = text.EndsWith('\n') || text.EndsWith("\r\n", StringComparison.Ordinal);
        var parts = text.Split('\n');
        var lines = new List<string>(parts.Length);
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i].TrimEnd('\r');
            var isLast = i == parts.Length - 1;
            if (isLast && !endsWithNewline)
            {
                if (part.Length == 0) break;
                IsolateCorruptTail(path, part);
                Interlocked.Increment(ref _corrupt);
                break;
            }

            if (part.Length > 0) lines.Add(part);
        }

        return lines;
    }

    private void IsolateCorruptTail(string path, string partial)
    {
        try
        {
            var sidecar = path + ".corrupt";
            File.AppendAllText(sidecar, partial + "\n", Encoding.UTF8);
            var bytes = File.ReadAllBytes(path);
            var cut = bytes.AsSpan().LastIndexOf((byte)'\n');
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.Read);
            stream.SetLength(cut >= 0 ? cut + 1 : 0);
            stream.Flush(true);
        }
        catch
        {
            // 隔离失败时仍跳过半截行；计数让 SystemWatch 能报"这段一直修不好"。
            Interlocked.Increment(ref _isolateFailures);
        }
    }

    private static async Task RewriteFileAsync(string path, List<string> lines, CancellationToken cancellationToken)
    {
        var temp = path + ".tmp";
        await using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            foreach (var line in lines)
                await stream.WriteAsync(Encoding.UTF8.GetBytes(line + "\n"), cancellationToken);
            stream.Flush(true);
        }

        File.Move(temp, path, true);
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
        foreach (var path in Directory.EnumerateFiles(_directory, SegmentPrefix + "*" + SegmentSuffix))
        {
            var name = Path.GetFileName(path);
            var match = SegmentName.Match(name);
            if (!match.Success) continue;
            if (int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var seq) && seq > max)
                max = seq;
        }

        _nextSequence = max + 1;
        if (max > 0)
        {
            var candidate = SegmentPath(max);
            try
            {
                var length = new FileInfo(candidate).Length;
                _activePath = length < _segmentBytes ? candidate : null;
            }
            catch { _activePath = null; }
        }
        else _activePath = null;
    }

    private string EnsureActiveSegment(long upcomingBytes)
    {
        if (_activePath is not null && File.Exists(_activePath))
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

        var legacy = Path.Combine(_directory, LegacyFileName);
        if (File.Exists(legacy))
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

    private string SegmentPath(int sequence) =>
        Path.Combine(_directory, SegmentPrefix + sequence.ToString("D6", CultureInfo.InvariantCulture) + SegmentSuffix);

    private List<string> ListPendingFiles()
    {
        var result = new List<string>();
        if (!Directory.Exists(_directory)) return result;

        var legacy = Path.Combine(_directory, LegacyFileName);
        if (File.Exists(legacy)) result.Add(legacy);

        var segments = new List<(int Seq, string Path)>();
        foreach (var path in Directory.EnumerateFiles(_directory, SegmentPrefix + "*" + SegmentSuffix))
        {
            var match = SegmentName.Match(Path.GetFileName(path));
            if (!match.Success) continue;
            if (!int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var seq)) continue;
            segments.Add((seq, path));
        }

        segments.Sort((a, b) => a.Seq.CompareTo(b.Seq));
        foreach (var item in segments) result.Add(item.Path);
        return result;
    }

    private long PendingBytesLocked() =>
        ListPendingFiles().Sum(path =>
        {
            try { return new FileInfo(path).Length; }
            catch { return 0L; }
        });

    private bool TryDropOldestCompleteSegment(long neededBytes, long pending)
    {
        var files = ListPendingFiles();
        foreach (var path in files)
        {
            if (_activePath is not null && string.Equals(path, _activePath, StringComparison.OrdinalIgnoreCase))
                continue;

            try
            {
                var length = new FileInfo(path).Length;
                if (length <= 0) continue;
                File.Delete(path);
                Interlocked.Exchange(ref _pendingSamples, -1);
                Interlocked.Increment(ref _dropped);
                _lossLog?.Record(HistoryGapKind.SpoolDropped, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - 1, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), detail: $"丢弃暂存分段 {Path.GetFileName(path)}");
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
        _lossLog?.Record(HistoryGapKind.SpoolDropped, from, to, detail: $"{reason}，{batch.Count} 条");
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

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch { }
    }
}

public sealed record HistorySpoolPending(int Segments, long Bytes, long ApproxCount, long? From, long? To);
