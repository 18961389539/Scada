using Scada.Core.Models;
using Scada.Core.Enums;
using System.Runtime.CompilerServices;

namespace Scada.Engine.History;

// 历史查询按点数预算做保峰抽稀：
//   - 模拟量：首点、末点、每个时间桶的最小值/最大值（尖峰 100% 保留），坏质量/仿真/文本点尽力保留；
//   - 数字量：状态变化点优先（值发生跳变的采样点），预算不足时每桶保留首末跳变点；
//   - 任何情况下单条曲线的返回点数都不超过分配到的预算。
public static class HistoryDownsampler
{
    /// <summary>外部 REST / 旧调用方使用的总点数默认预算。</summary>
    public const int DefaultMaxPoints = 20_000;
    /// <summary>单条曲线默认最多返回的点数（前端未提供像素宽度时的默认预算）。</summary>
    public const int DefaultMaxPointsPerSeries = 5_000;
    /// <summary>未提供像素宽度时，一次多曲线查询的默认总预算上限。</summary>
    public const int DefaultMaxTotalPoints = 50_000;
    /// <summary>提供像素宽度时，多曲线查询的总预算上限（每条曲线仍不超过 5000 点）。</summary>
    public const int MaxTotalPointsWithPixelWidth = 100_000;
    /// <summary>每条曲线至少保留首末两个点。</summary>
    public const int MinPointsPerSeries = 2;
    /// <summary>像素宽度很窄时每条曲线仍至少给这么多点，避免桶太粗丢掉峰谷。</summary>
    public const int MinPixelBudget = 64;
    /// <summary>每个绘图区像素对应的返回点数：最小值 + 最大值各一个。</summary>
    public const int PointsPerPixel = 2;

    /// <summary>
    /// 根据测点数、调用方显式预算（总点数）和图表绘图区像素宽度计算总点数预算。
    /// 显式预算优先；未提供时按像素宽度（每像素 2 点，单曲线封顶 5000）或默认每曲线 5000 点。
    /// </summary>
    public static int ResolvePointBudget(int tagCount, int requestedMaxPoints = 0, int pixelWidth = 0)
    {
        if (tagCount <= 0) return 0;
        var maxTotal = tagCount * DefaultMaxPointsPerSeries;
        var minTotal = tagCount * MinPointsPerSeries;
        if (requestedMaxPoints > 0)
            return Math.Clamp(requestedMaxPoints, Math.Min(minTotal, maxTotal), maxTotal);
        var perSeries = pixelWidth > 0
            ? Math.Clamp(pixelWidth * PointsPerPixel, Math.Min(MinPixelBudget, DefaultMaxPointsPerSeries), DefaultMaxPointsPerSeries)
            : DefaultMaxPointsPerSeries;
        var cap = pixelWidth > 0 ? MaxTotalPointsWithPixelWidth : DefaultMaxTotalPoints;
        return Math.Min(perSeries * tagCount, Math.Max(cap, minTotal));
    }

    public static async Task<(IReadOnlyList<HistorySeries> Series, bool Downsampled)> ApplyStreamingAsync(
        IAsyncEnumerable<HistoryValue> values, IReadOnlyCollection<int> tagIds,
        long from, long to, int maxPoints, CancellationToken cancellationToken = default,
        IReadOnlySet<int>? digitalTagIds = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var ids = tagIds.Distinct().ToHashSet();
        if (ids.Count == 0 || to < from) return ([], false);
        if (maxPoints / ids.Count < 2) throw new ArgumentOutOfRangeException(nameof(maxPoints));
        var target = maxPoints / ids.Count;
        var accumulators = new Dictionary<int, StreamingSeries>();
        await foreach (var value in values.WithCancellation(cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!ids.Contains(value.TagId) || value.Ts < from || value.Ts > to) continue;
            if (!accumulators.TryGetValue(value.TagId, out var accumulator))
                accumulators[value.TagId] = accumulator = new StreamingSeries(target, from, to, digitalTagIds?.Contains(value.TagId) == true);
            accumulator.Add(new HistoryPoint(value.Ts, value.Value, value.Quality, value.Text, value.Simulated));
        }
        return (accumulators.OrderBy(x => x.Key).Select(x => new HistorySeries { TagId = x.Key, Points = x.Value.Points() }).ToList(),
            accumulators.Values.Any(x => x.Downsampled));
    }

    /// <summary>
    /// 流式按标签分组并按点数预算抽稀：输入必须按 (TagId,Ts) 有序（历史后端流契约），
    /// 遇到下一个标签时立即产出已完成的 HistorySeries，内存只保留当前标签的桶数组（O(预算)，与标签数无关）。
    /// </summary>
    public static async IAsyncEnumerable<HistorySeries> GroupAndDownsampleAsync(
        IAsyncEnumerable<HistoryValue> values, IReadOnlyCollection<int> tagIds,
        long from, long to, int maxPoints, IReadOnlySet<int>? digitalTagIds = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var ids = tagIds.Distinct().ToHashSet();
        if (ids.Count == 0 || to < from) yield break;
        if (maxPoints / ids.Count < 2) throw new ArgumentOutOfRangeException(nameof(maxPoints));
        var target = maxPoints / ids.Count;
        var currentTag = 0;
        StreamingSeries? current = null;
        await foreach (var value in values.WithCancellation(cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!ids.Contains(value.TagId) || value.Ts < from || value.Ts > to) continue;
            if (current is not null && value.TagId != currentTag)
            {
                yield return new HistorySeries { TagId = currentTag, Points = current.Points() };
                current = null;
            }
            if (current is null)
            {
                currentTag = value.TagId;
                current = new StreamingSeries(target, from, to, digitalTagIds?.Contains(value.TagId) == true);
            }
            current.Add(new HistoryPoint(value.Ts, value.Value, value.Quality, value.Text, value.Simulated));
        }
        if (current is not null) yield return new HistorySeries { TagId = currentTag, Points = current.Points() };
    }

    private sealed class StreamingSeries
    {
        private readonly int _target;
        private readonly long _from;
        private readonly long _to;
        private readonly bool _digital;
        private readonly int _buckets;
        private readonly HistoryPoint?[]? _min;
        private readonly HistoryPoint?[]? _max;
        private readonly HistoryPoint?[]? _badFirst;
        private readonly HistoryPoint?[]? _badLast;
        private readonly HistoryPoint?[]? _text;
        private readonly HistoryPoint?[]? _transFirst;
        private readonly HistoryPoint?[]? _transLast;
        private readonly List<HistoryPoint> _exact = new();
        private HistoryPoint? _first, _last, _previous;
        public bool Downsampled { get; private set; }

        public StreamingSeries(int target, long from, long to, bool digital)
        {
            _target = target;
            _from = from;
            _to = to;
            _digital = digital;
            if (digital)
            {
                _buckets = target >= 4 ? Math.Max(1, (target - 2) / 2) : 1;
                _transFirst = new HistoryPoint?[_buckets];
                _transLast = new HistoryPoint?[_buckets];
            }
            else
            {
                var reserve = target >= 6 ? Math.Max(1, target / 5) : 0;
                _buckets = Math.Max(1, (target - 2 - reserve) / 2);
                _min = new HistoryPoint?[_buckets];
                _max = new HistoryPoint?[_buckets];
                _badFirst = new HistoryPoint?[_buckets];
                _badLast = new HistoryPoint?[_buckets];
                _text = new HistoryPoint?[_buckets];
            }
        }

        private bool IsSpecial(HistoryPoint point) => point.Quality != TagQuality.Good || point.Simulated;

        public void Add(HistoryPoint point)
        {
            if (_first is null || point.Ts < _first.Ts) _first = point;
            if (_last is null || point.Ts > _last.Ts) _last = point;
            if (!Downsampled)
            {
                if (_exact.Count < _target) _exact.Add(point);
                else { Downsampled = true; _exact.Clear(); }
            }
            var bucket = _to <= _from ? 0 : (int)Math.Clamp((point.Ts - (double)_from) / (_to - (double)_from) * _buckets, 0, _buckets - 1);
            if (_digital)
            {
                // 数字量只在值发生跳变时记入跳变点；每个桶只留首、末两个跳变点，保证 <= 预算。
                var changed = _previous is null ? true : point.Value != _previous.Value;
                if (changed)
                {
                    _transFirst![bucket] ??= point;
                    _transLast![bucket] = point;
                }
                if (_previous is null || point.Ts >= _previous.Ts) _previous = point;
                return;
            }
            var min = _min!;
            var max = _max!;
            var badFirst = _badFirst!;
            var badLast = _badLast!;
            var text = _text!;
            if (point.Text is not null)
            {
                text[bucket] = point;
                if (IsSpecial(point))
                {
                    badFirst[bucket] ??= point;
                    badLast[bucket] = point;
                }
                return;
            }
            if (min[bucket] is not { } minimum || point.Value < minimum.Value
                || (point.Value == minimum.Value && IsSpecial(point) && !IsSpecial(minimum)))
                min[bucket] = point;
            if (max[bucket] is not { } maximum || point.Value > maximum.Value
                || (point.Value == maximum.Value && IsSpecial(point) && !IsSpecial(maximum)))
                max[bucket] = point;
            if (IsSpecial(point))
            {
                badFirst[bucket] ??= point;
                badLast[bucket] = point;
            }
        }

        public List<HistoryPoint> Points()
        {
            if (!Downsampled) return _exact.OrderBy(x => x.Ts).ToList();
            if (_target < 4) return new[] { _first!, _last! }.DistinctBy(x => x.Ts).OrderBy(x => x.Ts).ToList();

            if (_digital)
            {
                var digital = new List<HistoryPoint> { _first! };
                for (var bucket = 0; bucket < _buckets; bucket++)
                {
                    if (_transFirst![bucket] is { } firstTransition) digital.Add(firstTransition);
                    if (_transLast![bucket] is { } lastTransition && !ReferenceEquals(lastTransition, _transFirst[bucket])) digital.Add(lastTransition);
                }
                digital.Add(_last!);
                return TrimDigital(digital, _target);
            }

            var min = _min!;
            var max = _max!;
            var badFirst = _badFirst!;
            var badLast = _badLast!;
            var text = _text!;
            var protectedPoints = new List<HistoryPoint> { _first! };
            for (var bucket = 0; bucket < _buckets; bucket++)
            {
                if (min[bucket] is { } minimum) protectedPoints.Add(minimum);
                if (max[bucket] is { } maximum) protectedPoints.Add(maximum);
            }
            protectedPoints.Add(_last!);
            // 去重（同一采样点可能同时是最小值和最大值）。
            var selected = new List<HistoryPoint>();
            var selectedTs = new HashSet<long>();
            foreach (var point in protectedPoints)
                if (selectedTs.Add(point.Ts)) selected.Add(point);

            var remaining = _target - selected.Count;
            if (remaining > 0)
            {
                var extrasByBucket = new List<HistoryPoint>[_buckets];
                var hasExtras = false;
                for (var bucket = 0; bucket < _buckets; bucket++)
                {
                    var extras = new List<HistoryPoint>();
                    foreach (var candidate in new[] { text[bucket], badFirst[bucket], badLast[bucket] })
                    {
                        if (candidate is null || selectedTs.Contains(candidate.Ts) || extras.Any(x => x.Ts == candidate.Ts)) continue;
                        extras.Add(candidate);
                    }
                    extrasByBucket[bucket] = extras;
                    if (extras.Count > 0) hasExtras = true;
                }
                // 均匀分配剩余预算：按桶轮转取文本/坏质量点，避免截断集中在某一时间段。
                for (var round = 0; hasExtras && remaining > 0; round++)
                {
                    hasExtras = false;
                    for (var bucket = 0; bucket < _buckets && remaining > 0; bucket++)
                    {
                        if (round >= extrasByBucket[bucket].Count) continue;
                        hasExtras = true;
                        var candidate = extrasByBucket[bucket][round];
                        if (selectedTs.Add(candidate.Ts)) { selected.Add(candidate); remaining--; }
                    }
                }
            }
            return selected.OrderBy(x => x.Ts).ToList();
        }

        private static List<HistoryPoint> TrimDigital(List<HistoryPoint> candidates, int target)
        {
            var selected = new List<HistoryPoint>();
            var seen = new HashSet<long>();
            foreach (var point in candidates)
                if (seen.Add(point.Ts)) selected.Add(point);
            if (selected.Count <= target) return selected.OrderBy(x => x.Ts).ToList();
            // 预算不足时优先保留首末点，其次从中间均匀裁剪跳变点。
            selected.Sort((a, b) => a.Ts.CompareTo(b.Ts));
            var first = selected[0];
            var last = selected[^1];
            var middle = selected.Skip(1).Take(selected.Count - 2).ToList();
            var keepMiddle = Math.Max(0, target - 2);
            var result = new List<HistoryPoint> { first };
            if (keepMiddle > 0 && middle.Count > 0)
            {
                if (middle.Count <= keepMiddle) result.AddRange(middle);
                else
                {
                    for (var i = 0; i < keepMiddle; i++)
                    {
                        var index = (int)Math.Floor(i * (middle.Count - 1) / (double)Math.Max(1, keepMiddle - 1));
                        result.Add(middle[Math.Min(index, middle.Count - 1)]);
                    }
                }
            }
            result.Add(last);
            return result.DistinctBy(x => x.Ts).OrderBy(x => x.Ts).ToList();
        }
    }

    public static (IReadOnlyList<HistorySeries> Series, bool Downsampled) Apply(
        IReadOnlyList<HistorySeries> series,
        int maxPoints,
        IReadOnlySet<int>? digitalTagIds = null)
    {
        if (maxPoints <= 0 || series.Count == 0)
        {
            return (series, false);
        }

        var total = 0;
        foreach (var item in series)
        {
            total += item.Points.Count;
            if (total > maxPoints) break;
        }

        if (total <= maxPoints)
        {
            return (series, false);
        }

        var perSeries = Math.Max(2, maxPoints / series.Count);
        var output = new List<HistorySeries>(series.Count);
        foreach (var item in series)
        {
            var digital = digitalTagIds?.Contains(item.TagId) == true;
            output.Add(item.Points.Count <= perSeries
                ? item
                : new HistorySeries { TagId = item.TagId, Points = Downsample(item.Points, perSeries, digital) });
        }

        return (output, true);
    }

    private static List<HistoryPoint> Downsample(List<HistoryPoint> points, int target, bool digital)
    {
        var last = points.Count - 1;
        if (target <= 3)
        {
            return points.Count <= 1 ? points.ToList() : [points[0], points[last]];
        }
        if (digital) return DownsampleDigital(points, target);

        var reserve = target >= 6 ? Math.Max(1, target / 5) : 0;
        var buckets = Math.Max(1, (target - 2 - reserve) / 2);
        var firstTs = points[0].Ts;
        var span = points[last].Ts - firstTs;
        var width = span <= 0 ? 1.0 : span / (double)buckets;
        var minIndex = new int[buckets];
        var maxIndex = new int[buckets];
        var textIndex = new int[buckets];
        var badFirst = new int[buckets];
        var badLast = new int[buckets];
        Array.Fill(minIndex, -1);
        Array.Fill(maxIndex, -1);
        Array.Fill(textIndex, -1);
        Array.Fill(badFirst, -1);
        Array.Fill(badLast, -1);

        static bool IsSpecial(HistoryPoint point) => point.Quality != TagQuality.Good || point.Simulated;
        int BucketOf(HistoryPoint point) => (int)Math.Clamp((point.Ts - firstTs) / width, 0, buckets - 1);

        for (var i = 1; i < last; i++)
        {
            var point = points[i];
            var bucket = BucketOf(point);
            // 坏质量/仿真点单独保留，不能因为值不是极值而被抽稀掉；该桶的坏质量首尾用于画出虚线/点线断段。
            if (IsSpecial(point))
            {
                if (badFirst[bucket] < 0) badFirst[bucket] = i;
                badLast[bucket] = i;
            }
            if (point.Text is not null) { textIndex[bucket] = i; continue; }
            if (minIndex[bucket] < 0 || point.Value < points[minIndex[bucket]].Value
                || (point.Value == points[minIndex[bucket]].Value && IsSpecial(point) && !IsSpecial(points[minIndex[bucket]])))
                minIndex[bucket] = i;
            if (maxIndex[bucket] < 0 || point.Value > points[maxIndex[bucket]].Value
                || (point.Value == points[maxIndex[bucket]].Value && IsSpecial(point) && !IsSpecial(points[maxIndex[bucket]])))
                maxIndex[bucket] = i;
        }

        var selected = new SortedSet<int> { 0, last };
        foreach (var index in minIndex) if (index > 0) selected.Add(index);
        foreach (var index in maxIndex) if (index > 0) selected.Add(index);

        var remaining = target - selected.Count;
        if (remaining > 0)
        {
            var extrasByBucket = new List<int>[buckets];
            var hasExtras = false;
            for (var bucket = 0; bucket < buckets; bucket++)
            {
                var extras = new List<int>();
                foreach (var index in new[] { textIndex[bucket], badFirst[bucket], badLast[bucket] })
                {
                    if (index > 0 && !selected.Contains(index) && !extras.Contains(index)) extras.Add(index);
                }
                extrasByBucket[bucket] = extras;
                if (extras.Count > 0) hasExtras = true;
            }
            for (var round = 0; hasExtras && remaining > 0; round++)
            {
                hasExtras = false;
                for (var bucket = 0; bucket < buckets && remaining > 0; bucket++)
                {
                    if (round >= extrasByBucket[bucket].Count) continue;
                    hasExtras = true;
                    if (selected.Add(extrasByBucket[bucket][round])) remaining--;
                }
            }
        }
        return selected.Select(index => points[index]).ToList();
    }

    private static List<HistoryPoint> DownsampleDigital(List<HistoryPoint> points, int target)
    {
        var last = points.Count - 1;
        // 状态变化点：首点 + 值发生跳变的点。
        var transitions = new List<int> { 0 };
        for (var i = 1; i <= last; i++)
            if (points[i].Value != points[i - 1].Value) transitions.Add(i);
        var candidates = new List<int>(transitions);
        // 末点即使没有跳变也保留，阶梯线才能把当前状态延续到查询区间末尾。
        if (candidates[^1] != last) candidates.Add(last);
        if (candidates.Count <= target)
            return candidates.Distinct().OrderBy(index => index).Select(index => points[index]).ToList();

        var buckets = Math.Max(1, (target - 2) / 2);
        var firstTs = points[0].Ts;
        var span = points[last].Ts - firstTs;
        var width = span <= 0 ? 1.0 : span / (double)buckets;
        var firstTransition = new int[buckets];
        var lastTransition = new int[buckets];
        Array.Fill(firstTransition, -1);
        Array.Fill(lastTransition, -1);
        foreach (var index in transitions)
        {
            if (index <= 0 || index >= last) continue;
            var bucket = (int)Math.Clamp((points[index].Ts - firstTs) / width, 0, buckets - 1);
            if (firstTransition[bucket] < 0) firstTransition[bucket] = index;
            lastTransition[bucket] = index;
        }
        var selected = new SortedSet<int> { 0, last };
        foreach (var bucket in Enumerable.Range(0, buckets).OrderBy(bucket => bucket))
        {
            if (firstTransition[bucket] > 0) selected.Add(firstTransition[bucket]);
            if (lastTransition[bucket] > 0) selected.Add(lastTransition[bucket]);
        }
        while (selected.Count > target)
        {
            // 超出预算时从后往前去掉非首末的跳变点；首末点始终保留。
            var removable = selected.Where(index => index != 0 && index != last).DefaultIfEmpty(-1).Max();
            if (removable < 0) break;
            selected.Remove(removable);
        }
        return selected.Select(index => points[index]).ToList();
    }
}
