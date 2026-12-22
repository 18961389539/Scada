using Scada.Core.Models;

namespace Scada.Gateway;

// 容量与离线时长估算的阈值：队列占用达到 WarnRatio 或按最近 15 分钟净写入速率估算的剩余离线时长
// 低于 OfflineWarnSeconds 时触发预警；磁盘可用空间先扣除 DiskReserveBytes 再参与估算。
public sealed record GatewayCapacityThresholds(double WarnRatio = 0.8, long DiskReserveBytes = 64L * 1024 * 1024, int OfflineWarnSeconds = 600)
{
    public void Validate()
    {
        if (double.IsNaN(WarnRatio) || WarnRatio is <= 0 or > 1) throw new ArgumentException("网关容量预警比例须在 0～1 之间");
        if (DiskReserveBytes < 0) throw new ArgumentException("网关磁盘预留空间不能为负数");
        if (OfflineWarnSeconds is < 1 or > 86_400) throw new ArgumentException("网关离线时长预警阈值无效");
    }
}

public sealed record GatewayFlowSummary(long WindowSeconds, long AddedBytes, long AcknowledgedBytes, int AddedBatches, int AcknowledgedBatches, long? FirstBucketTs)
{
    public long NetBytes => AddedBytes - AcknowledgedBytes;
}

public sealed record GatewayDiskSpace(long FreeBytes, long TotalBytes)
{
    public static readonly GatewayDiskSpace Unknown = new(0, 0);
    public bool Known => TotalBytes > 0;
}

// 由队列状态、最近 15 分钟净写入流量、磁盘空间、暂停区间与命令日志统计计算容量报告。
// 估算口径：净写入速率 =（窗口内新增字节 − 已确认删除字节）/ 有效窗口秒数；
// 可继续离线容量 = min(队列剩余额度, max(0, 磁盘可用 − 预留))，剩余离线秒数 = 可继续离线容量 / 净写入速率。
public static class GatewaySpoolHealthEvaluator
{
    public const int RateWindowMinutes = 15;
    public const int RateWindowSeconds = RateWindowMinutes * 60;
    public const string LimitQueue = "queue";
    public const string LimitDisk = "disk";

    public static GatewayStorageReport Evaluate(GatewaySpoolStatus status, long maxPendingBytes, GatewayFlowSummary flow,
        GatewayCommandJournalStatus commands, IReadOnlyList<GatewayPauseInterval> pauses, GatewayDiskSpace disk,
        GatewayCapacityThresholds limits, long nowMs,
        GatewayBackfillProgress? backfill = null, GatewayUploadLaneStats? uploadFlow = null,
        GatewayUploadBudgetStatus? uploadBudget = null, GatewayQuarantineStatus? quarantine = null)
    {
        ArgumentNullException.ThrowIfNull(status); ArgumentNullException.ThrowIfNull(flow);
        ArgumentNullException.ThrowIfNull(commands); ArgumentNullException.ThrowIfNull(pauses); ArgumentNullException.ThrowIfNull(disk);
        limits.Validate();
        maxPendingBytes = Math.Max(1, maxPendingBytes);
        var pending = Math.Max(0, status.PendingBytes);
        var queueRemaining = Math.Max(0, maxPendingBytes - pending);
        var queueRatio = Math.Round(Math.Min(1d, (double)pending / maxPendingBytes), 4);
        var reserve = Math.Max(0, limits.DiskReserveBytes);
        var usableDisk = disk.Known ? Math.Max(0, disk.FreeBytes - reserve) : long.MaxValue;
        var queueIsLimit = !disk.Known || queueRemaining <= usableDisk;
        var capacityBytes = queueIsLimit ? queueRemaining : usableDisk;
        var windowSeconds = flow.WindowSeconds > 0 ? flow.WindowSeconds : RateWindowSeconds;
        var netRate = Math.Round((double)flow.NetBytes / windowSeconds, 4);

        long? estimated = null;
        if (netRate > 0)
        {
            var seconds = capacityBytes / netRate;
            estimated = seconds >= 3_153_600_000d ? 3_153_600_000L : (long)Math.Floor(seconds);
        }

        var activePause = pauses.FirstOrDefault(x => x.ResumedFirstSampleTs is null);
        var reasons = new List<string>(5);
        var full = false;
        if (pending >= maxPendingBytes) { full = true; reasons.Add("spool_full"); }
        if (disk.Known && usableDisk <= 0) { full = true; reasons.Add("disk_low"); }
        if (activePause is not null) { full = true; reasons.Add("storage_pause_active"); }
        if (!full && queueRatio >= limits.WarnRatio) reasons.Add("queue_threshold");
        if (disk.Known && usableDisk < maxPendingBytes * (1 - limits.WarnRatio) && !reasons.Contains("disk_low")) reasons.Add("disk_low");
        if (estimated is long remaining && remaining <= limits.OfflineWarnSeconds && !reasons.Contains("offline_duration_low")) reasons.Add("offline_duration_low");
        var level = full ? GatewayCapacityLevels.Full : reasons.Count > 0 ? GatewayCapacityLevels.Warning : GatewayCapacityLevels.Normal;

        var pausedTotalMs = 0L;
        foreach (var pause in pauses)
            pausedTotalMs += Math.Max(0, (pause.ResumedFirstSampleTs ?? nowMs) - pause.StartTs);
        var recent = pauses.Take(20).ToArray();
        return new GatewayStorageReport(
            level,
            status.PendingBatches, status.PendingBytes, maxPendingBytes, queueRatio,
            status.OldestTs, status.OldestTs is long oldest ? Math.Max(0, nowMs - oldest) : null,
            disk.Known ? Math.Max(0, disk.FreeBytes) : 0, disk.Known ? Math.Max(0, disk.TotalBytes) : 0, reserve,
            netRate, estimated, netRate > 0 ? (queueIsLimit ? LimitQueue : LimitDisk) : null,
            windowSeconds, flow.AddedBytes, flow.AcknowledgedBytes,
            reasons, activePause, recent, pauses.Count, pausedTotalMs,
            commands, nowMs,
            queueRemaining, disk.Known ? usableDisk : 0, capacityBytes,
            backfill, uploadFlow, uploadBudget, quarantine);
    }
}