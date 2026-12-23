using Scada.Core.Models;

namespace Scada.Engine.LineTakt;

/// <summary>
/// 产线节拍瓶颈分析服务。仅维护节拍样本与工站拓扑，只读计算，不触碰 PLC 或控制链路。
/// 样本来源可由上位导入（POST /api/line-takt/samples）或由后续采集适配调用 Observe 写入；
/// 开启持久化时样本追加写入 JSONL 历史文件，重启后自动恢复并继续分析。
/// </summary>
public sealed class LineTaktService
{
    private readonly LineTaktOptions _options;
    private readonly LineTaktConfigStore _store;
    private readonly LineTaktHistoryStore? _history;
    private readonly object _gate = new();
    // 每个工站的样本按 Ts 升序且 Ts 唯一（同一工站同一时间戳只保留最后写入的一条）。
    private readonly Dictionary<string, List<StationCycleSample>> _samples = new(StringComparer.Ordinal);
    private IReadOnlyList<StationDefinition> _definitions = [];
    private long _persistedLines;
    private int _historyCorruptedLines;
    private bool _historyTruncated;

    public LineTaktService(LineTaktOptions options, LineTaktConfigStore store)
    {
        _options = options;
        _store = store;
        if (options.PersistSamples)
        {
            var path = !string.IsNullOrWhiteSpace(options.HistoryPath)
                ? options.HistoryPath!
                : Path.Combine(Path.GetDirectoryName(store.ConfigPath) ?? "data", "line-takt-samples.jsonl");
            _history = new LineTaktHistoryStore(path);
            var loaded = _history.Load(Math.Max(1, options.MaxSamplesPerStation));
            foreach (var sample in loaded.Samples)
                UpsertMemory(sample, out _, out _, out _);
            _persistedLines = loaded.ValidLines;
            _historyCorruptedLines = loaded.CorruptedLines;
            _historyTruncated = loaded.Truncated;
            if (loaded.NeedsCompaction)
            {
                var snapshot = SnapshotUnsafe();
                _history.Rewrite(snapshot);
                _persistedLines = snapshot.Length;
            }
        }
        Reload();
    }

    public LineTaktOptions Options => _options;
    public LineTaktConfigStore Store => _store;
    public string? HistoryPath => _history?.HistoryPath;
    /// <summary>历史文件加载时跳过/截断的诊断信息，用于运维排查。</summary>
    public (int CorruptedLines, bool Truncated) HistoryDiagnostics => (_historyCorruptedLines, _historyTruncated);

    public IReadOnlyList<StationDefinition> Definitions
    {
        get
        {
            ReloadIfChanged();
            lock (_gate) return _definitions;
        }
    }

    public void Reload()
    {
        lock (_gate) _definitions = _store.Load();
    }

    public void ReloadIfChanged()
    {
        if (_store.HasChanged()) Reload();
    }

    /// <summary>写入一条工站节拍样本；同工站同时间戳视为同一件，重复内容跳过、不同内容覆盖旧值。</summary>
    public void Observe(StationCycleSample sample)
    {
        if (sample is null || string.IsNullOrWhiteSpace(sample.StationId)) return;
        lock (_gate)
        {
            if (FindExistingUnsafe(sample.StationId, sample.Ts) is { } existing && Equals(existing, sample))
                return; // 完全相同的重复样本，不重复写历史
            _history?.Append([sample]);
            if (_history is not null) _persistedLines++;
            UpsertMemory(sample, out _, out _, out _);
            MaybeCompactUnsafe();
        }
    }

    /// <summary>批量写入节拍样本，返回新增/覆盖/重复/淘汰等明细；重复样本不会重复计入分析。</summary>
    public LineTaktObserveResult ObserveRange(IEnumerable<StationCycleSample> samples)
    {
        var input = samples?.Where(s => s is not null).ToArray() ?? [];
        var received = input.Length;
        var ignored = 0;
        var duplicates = 0;
        var replaced = 0;
        var imported = 0;
        var evictedTotal = 0;

        lock (_gate)
        {
            // 批内先按 (StationId, Ts) 聚合：后出现覆盖先出现；同一键的多余行（含内容不一致的行）计入重复。
            var order = new List<(string StationId, long Ts)>();
            var final = new Dictionary<(string StationId, long Ts), StationCycleSample>();
            var rowCounts = new Dictionary<(string StationId, long Ts), int>();
            foreach (var s in input)
            {
                if (string.IsNullOrWhiteSpace(s.StationId))
                {
                    ignored++;
                    continue;
                }
                var key = (s.StationId, s.Ts);
                if (!final.ContainsKey(key))
                {
                    order.Add(key);
                    rowCounts[key] = 0;
                }
                final[key] = s;
                rowCounts[key]++;
            }

            // 以“每个键的最终值”与现有存储比较，区分新增 / 净覆盖 / 无变化的重复行。
            var toPersist = new List<StationCycleSample>(order.Count);
            foreach (var key in order)
            {
                var sample = final[key];
                var rows = rowCounts[key];
                var existing = FindExistingUnsafe(key.StationId, key.Ts);
                if (existing is null)
                {
                    imported++;
                    duplicates += rows - 1;
                    toPersist.Add(sample);
                }
                else if (Equals(existing, sample))
                {
                    duplicates += rows;
                }
                else
                {
                    replaced++;
                    duplicates += rows - 1;
                    toPersist.Add(sample);
                }
            }

            // 按工站、时间戳排序后再落盘与写内存：历史文件顺序稳定，顺序导入时内存列表尾部追加为 O(1)。
            toPersist.Sort((a, b) =>
            {
                var c = string.CompareOrdinal(a.StationId, b.StationId);
                return c != 0 ? c : a.Ts.CompareTo(b.Ts);
            });

            // 先写历史再提交内存：落盘失败时内存状态保持不变。
            _history?.Append(toPersist);
            if (_history is not null) _persistedLines += toPersist.Count;

            foreach (var sample in toPersist)
            {
                UpsertMemory(sample, out _, out _, out var evicted);
                evictedTotal += evicted;
            }
            var persisted = toPersist.Count;
            MaybeCompactUnsafe();
            return new LineTaktObserveResult(
                received, imported, replaced, duplicates, ignored, persisted, evictedTotal, SampleCountUnsafe());
        }
    }

    public int SampleCount
    {
        get { lock (_gate) return SampleCountUnsafe(); }
    }

    /// <summary>按时间窗口生成只读瓶颈分析报告；from/to 为 null 时使用全部内存样本，from/to 均为闭区间端点。</summary>
    public LineTaktReport Analyze(long? from = null, long? to = null, long? generatedTs = null)
    {
        ReloadIfChanged();
        var now = generatedTs ?? ScadaTime.NowMs();
        IReadOnlyList<StationDefinition> defs;
        StationCycleSample[] snapshot;
        lock (_gate)
        {
            defs = _definitions;
            snapshot = SnapshotUnsafe();
        }
        return LineTaktMath.Analyze(defs, snapshot, from, to, now, _options);
    }

    /// <summary>按班次/日/月分桶分析时间范围（跨班次、跨日、跨月），与总体分析共用同一过滤与去重口径。</summary>
    public LineTaktPeriodReport AnalyzeByPeriod(
        long? from = null,
        long? to = null,
        string? granularity = LineTaktGranularity.Day,
        IReadOnlyList<LineTaktShiftDefinition>? shifts = null,
        string? timeZoneId = null,
        long? generatedTs = null)
    {
        ReloadIfChanged();
        var now = generatedTs ?? ScadaTime.NowMs();
        IReadOnlyList<StationDefinition> defs;
        StationCycleSample[] snapshot;
        lock (_gate)
        {
            defs = _definitions;
            snapshot = SnapshotUnsafe();
        }
        return LineTaktPeriodMath.Analyze(defs, snapshot, from, to, granularity,
            timeZoneId ?? _options.TimeZoneId, shifts, now, _options);
    }

    /// <summary>对给定工站拓扑与样本做纯内存试算，不改变任何服务状态；与在线分析共用同一时间范围过滤与统计管线。</summary>
    public static LineTaktReport AnalyzeOffline(
        IReadOnlyList<StationDefinition> definitions,
        IReadOnlyList<StationCycleSample> samples,
        long? from = null,
        long? to = null,
        long? generatedTs = null,
        LineTaktOptions? options = null)
    {
        var opt = options ?? new LineTaktOptions();
        var now = generatedTs ?? ScadaTime.NowMs();
        return LineTaktMath.Analyze(definitions, samples, from, to, now, opt);
    }

    /// <summary>离线周期分析（跨班次/跨日/跨月），不改变任何服务状态。</summary>
    public static LineTaktPeriodReport AnalyzeOfflineByPeriod(
        IReadOnlyList<StationDefinition> definitions,
        IReadOnlyList<StationCycleSample> samples,
        long? from = null,
        long? to = null,
        string? granularity = LineTaktGranularity.Day,
        IReadOnlyList<LineTaktShiftDefinition>? shifts = null,
        string? timeZoneId = null,
        long? generatedTs = null,
        LineTaktOptions? options = null)
    {
        var opt = options ?? new LineTaktOptions();
        var now = generatedTs ?? ScadaTime.NowMs();
        return LineTaktPeriodMath.Analyze(definitions, samples, from, to, granularity,
            timeZoneId ?? opt.TimeZoneId, shifts, now, opt);
    }

    private StationCycleSample? FindExistingUnsafe(string stationId, long ts)
    {
        if (!_samples.TryGetValue(stationId, out var list)) return null;
        var idx = FindByTs(list, ts);
        return idx >= 0 ? list[idx] : null;
    }

    private void UpsertMemory(StationCycleSample sample, out bool inserted, out bool replaced, out int evicted)
    {
        inserted = false;
        replaced = false;
        evicted = 0;
        if (!_samples.TryGetValue(sample.StationId, out var list))
            _samples[sample.StationId] = list = [];
        var idx = FindByTs(list, sample.Ts);
        if (idx >= 0)
        {
            if (Equals(list[idx], sample)) return;
            list[idx] = sample;
            replaced = true;
            return;
        }
        inserted = true;
        list.Insert(~idx, sample);
        var max = Math.Max(1, _options.MaxSamplesPerStation);
        if (list.Count > max)
        {
            evicted = list.Count - max;
            list.RemoveRange(0, evicted);
        }
    }

    private void MaybeCompactUnsafe()
    {
        if (_history is null) return;
        var live = SampleCountUnsafe();
        if (_persistedLines <= Math.Max(1024L, live * 2L)) return;
        var snapshot = SnapshotUnsafe();
        _history.Rewrite(snapshot);
        _persistedLines = snapshot.Length;
    }

    private StationCycleSample[] SnapshotUnsafe() => _samples.Values.SelectMany(x => x).ToArray();

    private int SampleCountUnsafe() => _samples.Values.Sum(x => x.Count);

    /// <summary>按 Ts 二分查找；找到返回下标，未找到返回插入点的按位取反（与 List.BinarySearch 约定一致）。</summary>
    private static int FindByTs(List<StationCycleSample> list, long ts)
    {
        int lo = 0, hi = list.Count - 1;
        while (lo <= hi)
        {
            var mid = lo + (hi - lo) / 2;
            var midTs = list[mid].Ts;
            if (midTs == ts) return mid;
            if (midTs < ts) lo = mid + 1; else hi = mid - 1;
        }
        return ~lo;
    }
}