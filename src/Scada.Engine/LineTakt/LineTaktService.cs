using Scada.Core.Models;

namespace Scada.Engine.LineTakt;

/// <summary>
/// 产线节拍瓶颈分析服务。仅维护内存节拍样本与工站拓扑，只读计算，不触碰 PLC 或控制链路。
/// 样本来源可由上位导入（POST /api/line-takt/samples）或由后续采集适配调用 Observe 写入。
/// </summary>
public sealed class LineTaktService
{
    private readonly LineTaktOptions _options;
    private readonly LineTaktConfigStore _store;
    private readonly object _gate = new();
    private readonly Dictionary<string, List<StationCycleSample>> _samples = new(StringComparer.Ordinal);
    private IReadOnlyList<StationDefinition> _definitions = [];

    public LineTaktService(LineTaktOptions options, LineTaktConfigStore store)
    {
        _options = options;
        _store = store;
        Reload();
    }

    public LineTaktOptions Options => _options;
    public LineTaktConfigStore Store => _store;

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

    /// <summary>写入一条工站节拍样本；超过窗口上限时淘汰最旧样本。</summary>
    public void Observe(StationCycleSample sample)
    {
        if (string.IsNullOrWhiteSpace(sample.StationId)) return;
        lock (_gate)
        {
            if (!_samples.TryGetValue(sample.StationId, out var list))
                _samples[sample.StationId] = list = [];
            list.Add(sample);
            var max = Math.Max(1, _options.MaxSamplesPerStation);
            if (list.Count > max)
                list.RemoveRange(0, list.Count - max);
        }
    }

    public int ObserveRange(IEnumerable<StationCycleSample> samples)
    {
        var count = 0;
        foreach (var s in samples)
        {
            Observe(s);
            count++;
        }
        return count;
    }

    public int SampleCount
    {
        get { lock (_gate) return _samples.Values.Sum(x => x.Count); }
    }

    /// <summary>按时间窗口生成只读瓶颈分析报告；from/to 为 null 时使用全部内存样本。</summary>
    public LineTaktReport Analyze(long? from = null, long? to = null, long? generatedTs = null)
    {
        ReloadIfChanged();
        var now = generatedTs ?? ScadaTime.NowMs();
        StationCycleSample[] snapshot;
        IReadOnlyList<StationDefinition> defs;
        lock (_gate)
        {
            defs = _definitions;
            snapshot = _samples.Values.SelectMany(x => x).ToArray();
        }
        var lo = from ?? long.MinValue;
        var hi = to ?? long.MaxValue;
        var filtered = from.HasValue || to.HasValue
            ? snapshot.Where(s => s.Ts >= lo && s.Ts <= hi).ToArray()
            : snapshot;
        var minTs = filtered.Length > 0 ? filtered.Min(s => s.Ts) : now;
        var maxTs = filtered.Length > 0 ? filtered.Max(s => s.Ts) : now;
        return LineTaktMath.Analyze(defs, filtered, from ?? minTs, to ?? maxTs, now, _options);
    }

    /// <summary>对给定工站拓扑与样本做纯内存试算，不改变任何服务状态。</summary>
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
        var minTs = samples.Count > 0 ? samples.Min(s => s.Ts) : now;
        var maxTs = samples.Count > 0 ? samples.Max(s => s.Ts) : now;
        return LineTaktMath.Analyze(definitions, samples, from ?? minTs, to ?? maxTs, now, opt);
    }
}
