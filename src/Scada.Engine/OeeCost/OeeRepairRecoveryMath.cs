using Scada.Engine.Oee;

namespace Scada.Engine.OeeCost;

// 维修锚点：一次已结束的故障停机（维修从故障开始持续到事件结束）。
public sealed record OeeRepairAnchor(long EventId, int LineId, string LineName, int? DeviceId, string? DeviceName,
    string? ReasonName, long FaultStartTs, long RepairEndTs)
{
    public long RepairDurationMs => Math.Max(0, RepairEndTs - FaultStartTs);
}

// 维修后产能恢复纯计算：以故障前基准小时桶的良品产出率（件/运行小时，缺运行时长时降级为件/小时）为基准，
// 对比修复后逐小时产能，给出首小时恢复率、平均恢复率与持续达到阈值的恢复用时（按实际小时桶对齐，小时粒度上界）。
public static class OeeRepairRecoveryMath
{
    private const long HourMs = 3_600_000;
    public const int DefaultBaselineHours = 24;
    public const int DefaultPostHours = 8;
    public const double DefaultThreshold = 0.95;

    public static IReadOnlyList<OeeRepairRecoveryRow> Analyze(IReadOnlyList<OeeRepairAnchor> anchors,
        IReadOnlyList<OeeCapacityBucket> buckets, int baselineHours = DefaultBaselineHours, int postHours = DefaultPostHours,
        double threshold = DefaultThreshold)
    {
        var baseWindow = Math.Clamp(baselineHours, 1, 168);
        var postWindow = Math.Clamp(postHours, 1, 72);
        var th = Math.Clamp(threshold, 0.1, 1.5);
        var byLine = buckets.GroupBy(b => b.LineId).ToDictionary(g => g.Key, g => g.OrderBy(b => b.BucketTs).ToList());
        var rows = new List<OeeRepairRecoveryRow>();

        foreach (var anchor in anchors)
        {
            var lineBuckets = byLine.GetValueOrDefault(anchor.LineId) ?? [];
            // 基准期只用故障开始前已经完整结束的小时桶，避免把故障当小时的混合数据算进基准。
            var baseline = lineBuckets
                .Where(b => b.BucketTs >= anchor.FaultStartTs - baseWindow * HourMs && b.BucketTs + HourMs <= anchor.FaultStartTs)
                .ToList();
            var (baselineRate, basis) = Baseline(baseline);
            // 修复后只取完整落在修复结束之后的小时桶，最多观察 postWindow 个。
            var postBuckets = lineBuckets
                .Where(b => b.BucketTs >= anchor.RepairEndTs && b.BucketTs < anchor.RepairEndTs + postWindow * HourMs)
                .Take(postWindow)
                .ToList();
            var post = new List<OeeRepairRecoveryBucket>();
            foreach (var b in postBuckets)
            {
                double? rate = Rate(b, basis);
                post.Add(new OeeRepairRecoveryBucket(b.BucketTs, b.BucketTs + HourMs, Math.Round(b.GoodUnits, 2), Math.Round(b.RunMs, 1),
                    rate is null ? null : Math.Round(rate.Value, 2),
                    rate is null || baselineRate is null || baselineRate <= 0 ? null : Math.Round(rate.Value / baselineRate.Value * 100.0, 2)));
            }
            var dataBuckets = post.Where(b => b.UnitsPerHour is not null).ToList();
            var first = dataBuckets.FirstOrDefault();
            double? postAvg = null;
            if (dataBuckets.Count > 0)
            {
                var good = dataBuckets.Sum(b => b.GoodUnits);
                if (basis == "run-hour")
                {
                    var runMs = dataBuckets.Sum(b => b.RunMs);
                    if (runMs > 0) postAvg = Math.Round(good / (runMs / HourMs), 2);
                }
                else postAvg = Math.Round(good / dataBuckets.Count, 2);
            }

            long? timeToRecover = null;
            if (baselineRate is > 0 && dataBuckets.Count > 0)
            {
                for (var k = 0; k < dataBuckets.Count; k++)
                {
                    if (dataBuckets.Skip(k).All(b => b.UnitsPerHour >= th * baselineRate.Value))
                    {
                        timeToRecover = Math.Max(0, dataBuckets[k].BucketEndTs - anchor.RepairEndTs);
                        break;
                    }
                }
            }

            var status = baselineRate is null || baselineRate <= 0 || dataBuckets.Count == 0 ? "insufficient-data"
                : timeToRecover is not null ? "recovered" : "not-recovered";
            double? firstPct = first?.RecoveryPercent;
            double? avgPct = baselineRate is > 0 && postAvg is not null ? Math.Round(postAvg.Value / baselineRate.Value * 100.0, 2) : null;

            rows.Add(new OeeRepairRecoveryRow(anchor.EventId, anchor.LineId, anchor.LineName, anchor.DeviceId, anchor.DeviceName,
                anchor.ReasonName, anchor.FaultStartTs, anchor.RepairEndTs, Math.Round(anchor.RepairDurationMs / 60000.0, 2),
                baselineRate is null ? null : Math.Round(baselineRate.Value, 2),
                first?.UnitsPerHour, postAvg, firstPct, avgPct, timeToRecover, status, basis,
                timeToRecover is not null, post));
        }
        return rows.OrderByDescending(r => r.RepairEndTs).ThenByDescending(r => r.EventId).ToList();
    }

    private static (double? Rate, string Basis) Baseline(IReadOnlyList<OeeCapacityBucket> baseline)
    {
        if (baseline.Count == 0) return (null, "none");
        var runMs = baseline.Where(b => b.HasRunTime).Sum(b => b.RunMs);
        var good = baseline.Sum(b => b.GoodUnits);
        if (runMs > 0 && good > 0) return (good / (runMs / HourMs), "run-hour");
        if (good > 0) return (good / baseline.Count, "clock-hour");
        return (null, "none");
    }

    private static double? Rate(OeeCapacityBucket bucket, string basis)
    {
        if (basis == "run-hour")
            return bucket.HasRunTime && bucket.RunMs > 0 ? bucket.GoodUnits / (bucket.RunMs / HourMs) : null;
        if (basis == "clock-hour") return bucket.GoodUnits;
        return null;
    }
}