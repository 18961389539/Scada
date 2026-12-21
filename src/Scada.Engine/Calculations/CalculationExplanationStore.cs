using Scada.Core.Enums;
using Scada.Core.Models;

namespace Scada.Engine.Calculations;

/// <summary>
/// 计算结果解释快照的进程内保留区：每个输出测点仅保留最新一次求值，并按公式版本保留最近若干份，
/// 同时保留最近的异常求值快照，供解释页与差异排查使用。容量有界，不随采样频率无限增长。
/// </summary>
public sealed class CalculationExplanationStore
{
    private sealed class Entry
    {
        public CalculationExplanation Latest = null!;
        public readonly List<CalculationExplanation> Versions = [];
        public readonly List<CalculationExplanation> Abnormal = [];
    }

    private const int MaxVersionsPerTag = 8;
    private const int MaxAbnormalPerTag = 20;
    private const int MaxTags = 4000;

    private readonly object _gate = new();
    private readonly Dictionary<int, Entry> _entries = new();

    public void Record(CalculationExplanation explanation)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(explanation.TagId, out var entry))
            {
                if (_entries.Count >= MaxTags) EvictOldestLocked();
                entry = new Entry();
                _entries[explanation.TagId] = entry;
            }
            entry.Latest = explanation;
            var index = entry.Versions.FindIndex(x => x.FormulaVersion == explanation.FormulaVersion);
            if (index >= 0) entry.Versions[index] = explanation;
            else
            {
                entry.Versions.Add(explanation);
                if (entry.Versions.Count > MaxVersionsPerTag) entry.Versions.RemoveAt(0);
            }
            if (explanation.Quality != TagQuality.Good)
            {
                entry.Abnormal.Add(explanation);
                if (entry.Abnormal.Count > MaxAbnormalPerTag) entry.Abnormal.RemoveAt(0);
            }
        }
    }

    private void EvictOldestLocked()
    {
        var oldest = _entries.MinBy(x => x.Value.Latest.EvaluatedAtTs);
        if (oldest.Key != 0) _entries.Remove(oldest.Key);
    }

    public CalculationExplanation? Latest(int tagId)
    {
        lock (_gate) return _entries.TryGetValue(tagId, out var entry) ? entry.Latest : null;
    }

    public IReadOnlyList<CalculationExplanation> Versions(int tagId)
    {
        lock (_gate)
            return _entries.TryGetValue(tagId, out var entry)
                ? entry.Versions.OrderByDescending(x => x.FormulaVersion).ThenByDescending(x => x.EvaluatedAtTs).ToArray()
                : [];
    }

    public IReadOnlyList<CalculationExplanation> Snapshot()
    {
        lock (_gate) return _entries.Values.Select(x => x.Latest).ToArray();
    }

    public void Clear()
    {
        lock (_gate) _entries.Clear();
    }
}
