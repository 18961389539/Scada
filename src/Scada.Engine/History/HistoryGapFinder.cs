using Scada.Core.Enums;
using Scada.Core.Models;

namespace Scada.Engine.History;

public static class HistoryGapFinder
{
    public static IReadOnlyList<HistoryGap> FromSeries(
        IEnumerable<HistorySeries> series, long from, long to, HistoryResolution resolution,
        IEnumerable<HistoryGap>? loss = null)
        => Analyze(series, from, to, resolution, loss).Gaps;

    /// <summary>
    /// 计算缺口与恒定保持证据。带归档语义时：
    /// - 仅变化归档（OnChange / 开关量）不再按采样间距推断 Missing，而是给出“无新采样即保持”的证据；
    /// - 设备失联窗口（来自设备离线报警）单独标为 Disconnected，趋势断线不被恒定连线掩盖；
    /// - 周期归档按 ArchivePeriodSec 推算允许的最大采样间隔。
    /// 不传归档语义时保持旧的按点间距启发式行为。
    /// </summary>
    public static HistoryGapAnalysis Analyze(
        IEnumerable<HistorySeries> series, long from, long to, HistoryResolution resolution,
        IEnumerable<HistoryGap>? loss = null,
        IReadOnlyDictionary<int, HistoryArchiveSemantics>? archive = null,
        IReadOnlyList<HistoryOfflineWindow>? offline = null)
    {
        var gaps = new List<HistoryGap>();
        var holds = new List<HistoryHoldEvidence>();
        var lossList = loss?.ToList() ?? [];

        foreach (var item in series)
        {
            HistoryArchiveSemantics? semantics = null;
            if (archive is not null && archive.TryGetValue(item.TagId, out var matched)) semantics = matched;
            var holdMode = semantics?.HoldUntilChange == true;
            var points = item.Points.OrderBy(x => x.Ts).ToList();
            var minHole = resolution switch
            {
                HistoryResolution.FiveMinute => 2 * 5 * 60_000L,
                HistoryResolution.Hour => 2 * 3_600_000L,
                _ => 0L
            };

            var hole = minHole;
            if (hole == 0 && !holdMode)
            {
                if (semantics is { ArchiveMode: ArchiveMode.Periodic, ArchivePeriodSec: > 0 })
                {
                    hole = Math.Max(2_000L, semantics.ArchivePeriodSec * 1000L * 2 + 1_000L);
                }
                else if (points.Count >= 3)
                {
                    var deltas = new List<long>();
                    for (var i = 1; i < points.Count; i++)
                    {
                        var delta = points[i].Ts - points[i - 1].Ts;
                        if (delta > 0) deltas.Add(delta);
                    }
                    deltas.Sort();
                    if (deltas.Count > 0)
                        hole = Math.Max(2_000L, deltas[deltas.Count / 2] * 3);
                }
                else hole = 15_000L;
            }

            if (points.Count == 0)
            {
                var offlineZero = OfflineForTag(semantics, offline, from, to);
                AddOfflineGaps(gaps, item.TagId, semantics, offline, from, to);
                if (holdMode && semantics?.PriorSample is { } prior && to > from)
                {
                    // 仅变化归档且区间前有最后采样：整段守恒是有效保持，除非被失联/拒收/暂存丢弃阻断。
                    var blockers = new List<(long From, long To)>();
                    blockers.AddRange(offlineZero);
                    foreach (var window in lossList)
                    {
                        if (window.TagId is int id && id != item.TagId) continue;
                        if (window.RecoveryStatus == HistoryGapRecoveryStatus.Completed) continue;
                        if (window.Kind is HistoryGapKind.Rejected or HistoryGapKind.SampleRejected or HistoryGapKind.SpoolDropped
                            or HistoryGapKind.Disconnected or HistoryGapKind.DeviceOffline or HistoryGapKind.Quarantined
                            or HistoryGapKind.DatabaseFailure or HistoryGapKind.GapMarkerRejected)
                            blockers.Add((Math.Max(window.From, from), Math.Min(window.To, to)));
                    }
                    var archiveLabelZero = semantics!.ArchiveMode.ToString();
                    foreach (var segment in Subtract(from, to, blockers))
                        if (segment.To > segment.From)
                            holds.Add(new HistoryHoldEvidence(item.TagId, segment.From, segment.To, prior.Value, prior.Ts, archiveLabelZero));
                }
                else if (to > from)
                    gaps.Add(new HistoryGap(item.TagId, from, to, HistoryGapKind.Missing, "查询区间内没有采样", semantics?.DeviceId));
                continue;
            }

            if (!holdMode)
            {
                if (points[0].Ts - from > hole)
                    gaps.Add(new HistoryGap(item.TagId, from, points[0].Ts, HistoryGapKind.Missing, null, semantics?.DeviceId));
            }

            HistoryQualityInterval? bad = null;
            (long From, long To)? sim = null;
            var badIntervals = new List<(long From, long To)>();
            var simIntervals = new List<(long From, long To)>();
            for (var i = 0; i < points.Count; i++)
            {
                var point = points[i];
                var end = i + 1 < points.Count ? points[i + 1].Ts : to;
                if (point.Simulated)
                {
                    if (sim is { } s && s.To == point.Ts) sim = (s.From, end);
                    else { FlushSim(); sim = (point.Ts, end); }
                    FlushBad();
                }
                else
                {
                    FlushSim();
                    if (point.Quality != TagQuality.Good)
                    {
                        if (bad is not null && bad.To == point.Ts && bad.Quality == point.Quality)
                            bad = bad with { To = end };
                        else
                        {
                            FlushBad();
                            bad = new HistoryQualityInterval(point.Quality, point.Ts, end);
                        }
                    }
                    else FlushBad();
                }

                if (!holdMode && i + 1 < points.Count && points[i + 1].Ts - point.Ts > hole)
                    gaps.Add(new HistoryGap(item.TagId, point.Ts, points[i + 1].Ts, HistoryGapKind.Missing, null, semantics?.DeviceId));
            }
            FlushBad();
            FlushSim();
            if (!holdMode && to - points[^1].Ts > hole)
                gaps.Add(new HistoryGap(item.TagId, points[^1].Ts, to, HistoryGapKind.Missing, null, semantics?.DeviceId));

            // 失联窗口单独成段：即使值没有变化也不允许把断线画成连续保持。
            var offlineForTag = OfflineForTag(semantics, offline, from, to);
            AddOfflineGaps(gaps, item.TagId, semantics, offline, from, to);

            if (holdMode)
            {
                var blockers = new List<(long From, long To)>();
                blockers.AddRange(badIntervals);
                blockers.AddRange(simIntervals);
                blockers.AddRange(offlineForTag);
                foreach (var window in lossList)
                {
                    if (window.TagId is int id && id != item.TagId) continue;
                    if (window.RecoveryStatus == HistoryGapRecoveryStatus.Completed) continue;
                    if (window.Kind is HistoryGapKind.Rejected or HistoryGapKind.SampleRejected or HistoryGapKind.SpoolDropped
                        or HistoryGapKind.Disconnected or HistoryGapKind.DeviceOffline or HistoryGapKind.Quarantined
                        or HistoryGapKind.DatabaseFailure or HistoryGapKind.GapMarkerRejected)
                        blockers.Add((Math.Max(window.From, from), Math.Min(window.To, to)));
                }
                if (semantics?.PriorSample is null && points[0].Ts > from)
                    blockers.Add((from, points[0].Ts));

                var archiveLabel = semantics?.ArchiveMode.ToString() ?? ArchiveMode.OnChange.ToString();
                var candidates = new List<(long From, long To, double Value, long SampleTs)>();
                if (semantics?.PriorSample is { } prior && points[0].Ts > from)
                    candidates.Add((from, points[0].Ts, prior.Value, prior.Ts));
                for (var i = 0; i < points.Count; i++)
                {
                    var point = points[i];
                    var end = i + 1 < points.Count ? points[i + 1].Ts : to;
                    if (end <= point.Ts) continue;
                    if (point.Quality != TagQuality.Good || point.Simulated) continue;
                    candidates.Add((point.Ts, end, point.Value, point.Ts));
                }
                foreach (var candidate in candidates)
                {
                    foreach (var segment in Subtract(candidate.From, candidate.To, blockers))
                    {
                        if (segment.To <= segment.From) continue;
                        holds.Add(new HistoryHoldEvidence(item.TagId, segment.From, segment.To, candidate.Value, candidate.SampleTs, archiveLabel));
                    }
                }
            }

            void FlushBad()
            {
                if (bad is null) return;
                gaps.Add(new HistoryGap(item.TagId, bad.From, bad.To, HistoryGapKind.InvalidQuality, bad.Quality.ToString(), semantics?.DeviceId));
                badIntervals.Add((bad.From, bad.To));
                bad = null;
            }

            void FlushSim()
            {
                if (sim is not { } s) return;
                gaps.Add(new HistoryGap(item.TagId, s.From, s.To, HistoryGapKind.Simulated, "仿真采样", semantics?.DeviceId));
                simIntervals.Add((s.From, s.To));
                sim = null;
            }
        }

        if (lossList.Count > 0)
        {
            foreach (var window in lossList)
            {
                if (window.To < from || window.From > to) continue;
                gaps.Add(window with
                {
                    From = Math.Max(window.From, from),
                    To = Math.Min(window.To, to)
                });
            }
        }

        return new HistoryGapAnalysis(Merge(gaps),
            holds.Where(x => x.To > x.From).OrderBy(x => x.TagId).ThenBy(x => x.From).ToList());
    }

    private static List<(long From, long To)> OfflineForTag(
        HistoryArchiveSemantics? semantics, IReadOnlyList<HistoryOfflineWindow>? offline, long from, long to)
    {
        var result = new List<(long From, long To)>();
        if (semantics?.DeviceId is not int deviceId || offline is null) return result;
        foreach (var window in offline)
        {
            if (window.DeviceId != deviceId) continue;
            var start = Math.Max(window.From, from);
            var end = Math.Min(window.To, to);
            if (end > start) result.Add((start, end));
        }
        return result;
    }

    private static void AddOfflineGaps(
        List<HistoryGap> gaps, int tagId, HistoryArchiveSemantics? semantics, IReadOnlyList<HistoryOfflineWindow>? offline,
        long from, long to)
    {
        if (semantics?.DeviceId is not int deviceId || offline is null) return;
        foreach (var window in offline)
        {
            if (window.DeviceId != deviceId) continue;
            var start = Math.Max(window.From, from);
            var end = Math.Min(window.To, to);
            if (end <= start) continue;
            gaps.Add(new HistoryGap(tagId, start, end, HistoryGapKind.DeviceOffline,
                window.Detail ?? "设备失联，期间没有采样", deviceId, $"offline:{deviceId}:{window.From}"));
        }
    }

    /// <summary>从 [from, to) 中扣除阻断区间，返回仍可信的连续保持段。</summary>
    private static IEnumerable<(long From, long To)> Subtract(long from, long to, IReadOnlyList<(long From, long To)> blockers)
    {
        if (to <= from) yield break;
        var cursor = from;
        foreach (var blocker in blockers.Where(b => b.To > b.From).OrderBy(b => b.From).ThenBy(b => b.To))
        {
            var start = Math.Max(blocker.From, from);
            var end = Math.Min(blocker.To, to);
            if (end <= cursor) continue;
            if (start >= to) break;
            if (start > cursor) yield return (cursor, Math.Min(start, to));
            cursor = Math.Max(cursor, end);
            if (cursor >= to) yield break;
        }
        if (cursor < to) yield return (cursor, to);
    }

    /// <summary>
    /// 聚合窗口上的仿真计数：仅仿真窗口不输出数值点，由这里生成仿真缺口。
    /// </summary>
    public static IReadOnlyList<HistoryGap> FromSimulatedAggregates(
        IEnumerable<AggregatePoint> points, long from, long to, HistoryResolution resolution)
    {
        var window = resolution switch
        {
            HistoryResolution.Hour => 3_600_000L,
            HistoryResolution.FiveMinute => 5 * 60_000L,
            _ => 0L
        };
        if (window <= 0) return [];
        var gaps = new List<HistoryGap>();
        foreach (var point in points)
        {
            if (point.SimulatedCount <= 0) continue;
            var start = Math.Max(point.Ts, from);
            var end = Math.Min(point.Ts + window, to);
            if (end > start)
                gaps.Add(new HistoryGap(point.TagId, start, end, HistoryGapKind.Simulated, "仿真采样"));
        }
        return Merge(gaps);
    }

    public static IReadOnlyList<HistoryGap> Merge(IEnumerable<HistoryGap> gaps) =>
        gaps.Where(x => x.To > x.From)
            .OrderBy(x => x.TagId ?? 0).ThenBy(x => x.From).ThenBy(x => x.Kind)
            .ToArray();
}
