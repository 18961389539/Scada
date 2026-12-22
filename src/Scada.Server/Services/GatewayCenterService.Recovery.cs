using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Data;

namespace Scada.Server.Services;

// 网关恢复能力：中心负载评估（用于回放调速）、异常隔离序号校验、网关恢复报告。
public sealed partial class GatewayCenterService
{
    private readonly object _serverLoadLock = new();
    private GatewayServerLoad? _cachedServerLoad;
    private long _cachedServerLoadTs;

    private async Task<GatewayServerLoad> ServerLoadAsync(CancellationToken ct)
    {
        var now = Now;
        lock (_serverLoadLock)
            if (_cachedServerLoad is not null && now >= _cachedServerLoadTs && now - _cachedServerLoadTs < 1000) return _cachedServerLoad;
        await using var runtime = await _runtime.CreateDbContextAsync(ct);
        var pending = await runtime.GatewayInbox.AsNoTracking().Where(x => x.DeadLetteredTs == null)
            .GroupBy(_ => 1).Select(g => new { Batches = g.LongCount(), Bytes = g.Sum(x => (long)x.PayloadBytes) }).FirstOrDefaultAsync(ct);
        var batches = pending?.Batches ?? 0; var bytes = pending?.Bytes ?? 0;
        var bytesRatio = bytes / (double)Math.Max(1, _settings.MaxInboxPendingBytes);
        var batchRatio = batches / 2000d;
        var score = Math.Round(Math.Clamp(Math.Max(bytesRatio, batchRatio), 0, 1), 4);
        var level = score >= 0.75 ? GatewayServerLoadLevels.Overloaded : score >= 0.3 ? GatewayServerLoadLevels.Busy : GatewayServerLoadLevels.Normal;
        var recommended = level == GatewayServerLoadLevels.Overloaded ? 5000 : level == GatewayServerLoadLevels.Busy ? 1500 : 0;
        var reserved = level == GatewayServerLoadLevels.Overloaded ? 0.9 : level == GatewayServerLoadLevels.Busy ? 0.75 : 0.5;
        var load = new GatewayServerLoad(level, score, recommended, reserved, now);
        lock (_serverLoadLock) { _cachedServerLoad = load; _cachedServerLoadTs = now; }
        return load;
    }

    private static long[] ParseSkippedSequences(string? header)
    {
        if (string.IsNullOrWhiteSpace(header)) return [];
        var parts = header.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length > 1000) throw new GatewayRequestException(400, "隔离序号列表过长");
        var result = new long[parts.Length];
        for (var i = 0; i < parts.Length; i++)
        {
            if (!long.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value < 1)
                throw new GatewayRequestException(400, "隔离序号列表无效");
            if (i > 0 && value <= result[i - 1]) throw new GatewayRequestException(400, "隔离序号须严格递增");
            result[i] = value;
        }
        return result;
    }

    private static bool SkippedMatchesRange(long[] skipped, long from, long to) =>
        skipped.Length > 0 && to >= from && skipped[0] == from && skipped[^1] == to && skipped.Length == to - from + 1;

    private void RecordFailoverGapAudit(RuntimeDbContext runtime, int gatewayId, long from, long to)
    {
        _logger.LogWarning("主备切换后网关 {Gateway} 数据流序号跳跃：{From} → {To}", gatewayId, from, to);
        runtime.OperationLogs.Add(new() { UserName = "system", Ts = Now, Result = "成功", Action = $"主备切换后网关 #{gatewayId} 数据序号接续：{from}～{to} 由原主机接收" });
    }

    private void RecordQuarantineSkipAudit(RuntimeDbContext runtime, int gatewayId, long from, long to)
    {
        _logger.LogWarning("网关 {Gateway} 隔离异常数据包并显式跳过序号：{From} → {To}", gatewayId, from, to);
        runtime.OperationLogs.Add(new() { UserName = "system", Ts = Now, Result = "成功", Action = $"网关 #{gatewayId} 异常数据包已隔离，显式跳过序号：{from}～{to}" });
    }

    private static bool ValidBackfill(GatewayBackfillProgress? progress) =>
        progress is null || (GatewayRecoveryStates.IsValid(progress.State)
            && progress.InitialPendingBatches >= 0 && progress.InitialPendingBytes >= 0 && progress.TotalBatches >= 0 && progress.TotalBytes >= 0
            && progress.RecoveredBatches >= 0 && progress.RecoveredBytes >= 0 && progress.PendingBatches >= 0 && progress.PendingBytes >= 0
            && double.IsFinite(progress.ProgressRatio) && progress.ProgressRatio is >= 0 and <= 1.0001
            && double.IsFinite(progress.ThroughputBytesPerSecond) && progress.ThroughputBytesPerSecond is >= 0 and <= 1e12
            && double.IsFinite(progress.ThroughputBatchesPerSecond) && progress.ThroughputBatchesPerSecond is >= 0 and <= 1e9
            && progress.RemainingSeconds is null or (>= 0 and <= 3_153_600_000)
            && progress.EstimatedCompletionTs is null or >= 1
            && progress.ThroughputSource is "measured" or "budget" or "none"
            && progress.StartedTs is null or >= 1 && progress.CompletedTs is null or >= 1 && progress.LastAckTs is null or >= 1);

    private static bool ValidUploadFlow(GatewayUploadLaneStats? flow) =>
        flow is null || (flow.WindowSeconds is >= 1 and <= 3600 && flow.RealtimeBatches >= 0 && flow.RealtimeBytes >= 0
            && flow.BackfillBatches >= 0 && flow.BackfillBytes >= 0 && flow.FirstBucketTs is null or >= 1);

    private static bool ValidUploadBudget(GatewayUploadBudgetStatus? budget) =>
        budget is null || (budget.RealtimeIntervalMs is >= 0 and <= 60000 && budget.BackfillIntervalMs is >= 0 and <= 600000
            && budget.BackfillBytesPerSecond is >= 0 and <= (1L << 40)
            && budget.EffectiveBackfillIntervalMs is >= 0 and <= 600000 && budget.EffectiveBackfillBytesPerSecond is >= 0 and <= (1L << 40)
            && GatewayServerLoadLevels.IsValid(budget.CenterLoadLevel)
            && double.IsFinite(budget.CenterLoadScore) && budget.CenterLoadScore is >= 0 and <= 1
            && double.IsFinite(budget.BackfillThrottleFactor) && budget.BackfillThrottleFactor is >= 0 and <= 1.0001
            && budget.RealtimeReservedSharePercent is >= 0 and <= 100 && budget.ThrottledWaitMs >= 0 && budget.CenterLoadUpdatedTs >= 0);

    private static bool ValidQuarantine(GatewayQuarantineStatus? quarantine) =>
        quarantine is null || (quarantine.OpenCount >= 0 && quarantine.TotalCount >= 0 && quarantine.OpenCount <= quarantine.TotalCount
            && quarantine.OldestOpenTs is null or >= 1);

    public async Task<GatewayRecoveryReport> GetRecoveryReportAsync(int gatewayId, CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var gateway = await db.Gateways.AsNoTracking().SingleOrDefaultAsync(x => x.Id == gatewayId, ct)
            ?? throw new GatewayRequestException(404, "网关不存在");
        await using var runtime = await _runtime.CreateDbContextAsync(ct);
        var reportRow = await runtime.GatewayStorageReports.AsNoTracking().SingleOrDefaultAsync(x => x.GatewayId == gatewayId, ct);
        GatewayStorageReport? storage = null;
        if (reportRow is not null)
        {
            try { storage = JsonSerializer.Deserialize<GatewayStorageReport>(reportRow.ReportJson, GatewayProtocol.Json); }
            catch (JsonException) { /* 损坏的历史报告按未上报处理。 */ }
        }
        var now = Now;
        var centerPendingBatches = await runtime.GatewayInbox.CountAsync(x => x.GatewayId == gatewayId && x.DeadLetteredTs == null, ct);
        var centerPendingBytes = await runtime.GatewayInbox.Where(x => x.GatewayId == gatewayId && x.DeadLetteredTs == null)
            .SumAsync(x => (long?)x.PayloadBytes, ct) ?? 0;
        var deadBatches = await runtime.GatewayInbox.CountAsync(x => x.GatewayId == gatewayId && x.DeadLetteredTs != null, ct);
        var deadBytes = await runtime.GatewayInbox.Where(x => x.GatewayId == gatewayId && x.DeadLetteredTs != null)
            .SumAsync(x => (long?)x.PayloadBytes, ct) ?? 0;
        var traceCutoff = now - TraceRetentionMs;
        var traces = await runtime.GatewayBatchTraces.AsNoTracking()
            .Where(x => x.GatewayId == gatewayId && x.ReceivedTs >= traceCutoff)
            .Select(x => new { x.HistoryCompletedTs, x.DeadLetteredTs }).ToListAsync(ct);
        var recentReceived = (long)traces.Count;
        var recentCompleted = (long)traces.Count(x => x.HistoryCompletedTs is not null);
        var recentDead = (long)traces.Count(x => x.DeadLetteredTs is not null);

        var connected = gateway.Enabled && gateway.SessionId is not null && gateway.LeaseUntilTs > now;
        var backfill = storage?.Backfill;
        var pendingBatches = storage?.PendingBatches ?? Math.Max(0, gateway.PendingBatches);
        var pendingBytes = storage?.PendingBytes ?? Math.Max(0, gateway.PendingBytes);
        var state = backfill?.State ?? (pendingBatches == 0 ? GatewayRecoveryStates.Idle
            : connected ? GatewayRecoveryStates.Recovering : GatewayRecoveryStates.Waiting);
        var remainingQueueBytes = storage?.RemainingQueueBytes ?? 0;
        var remainingDiskBytes = storage?.RemainingDiskBytes ?? 0;
        var remainingCapacityBytes = storage?.RemainingCapacityBytes ?? 0;
        var quarantine = storage?.Quarantine;

        var notes = new List<string>(6);
        if (pendingBatches > 0)
        {
            var progressText = backfill is not null && backfill.TotalBatches > 0
                ? $"，已恢复 {backfill.RecoveredBatches}/{backfill.TotalBatches} 批（{backfill.ProgressRatio * 100:0.0}%）" : "";
            notes.Add($"待补传 {pendingBatches} 批（{FormatBytes(pendingBytes)}）{progressText}。");
        }
        else
        {
            var doneText = backfill is { State: GatewayRecoveryStates.Completed }
                ? $"最近一轮恢复已完成 {backfill.RecoveredBatches} 批（{FormatBytes(backfill.RecoveredBytes)}）。" : "";
            notes.Add($"当前无待补传数据。{doneText}");
        }
        if (backfill?.RemainingSeconds is long eta && eta > 0)
        {
            var completion = backfill.EstimatedCompletionTs is long ts
                ? $"，预计完成 {DateTimeOffset.FromUnixTimeMilliseconds(ts).UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)} UTC" : "";
            var source = backfill.ThroughputSource == "budget" ? "（按补传预算估算）" : "（按最近实测确认吞吐）";
            notes.Add($"预计恢复剩余 {FormatDuration(eta)}{completion}{source}。");
        }
        else if (pendingBatches > 0) notes.Add("暂无可用的确认吞吐，未估算恢复完成时间。");
        if (storage is not null)
        {
            notes.Add($"剩余暂存预测：可继续离线约 {FormatDuration(storage.EstimatedOfflineSeconds)}；剩余容量 {FormatBytes(remainingCapacityBytes)}（队列 {FormatBytes(remainingQueueBytes)}，磁盘 {FormatBytes(remainingDiskBytes)}）。");
            if (storage.UploadBudget is { } budget)
                notes.Add($"上传预算：实时 {budget.RealtimeIntervalMs} ms/批；历史补传基准 {budget.BackfillIntervalMs} ms/批、生效 {budget.EffectiveBackfillIntervalMs} ms/批，补传字节预算 {FormatBytes(budget.EffectiveBackfillBytesPerSecond)}/s；中心负载 {budget.CenterLoadLevel}（{budget.CenterLoadScore.ToString("0.00", CultureInfo.InvariantCulture)}）{(budget.BackfillThrottled ? "，补传已降速" : "")}。");
        }
        notes.Add($"异常隔离：网关本地待处理 {quarantine?.OpenCount ?? 0} 个（累计 {quarantine?.TotalCount ?? 0} 个），中心死信 {deadBatches} 批（{FormatBytes(deadBytes)}）。");
        notes.Add($"最近 24 小时：中心收件 {recentReceived} 批，历史完成 {recentCompleted} 批，转死信 {recentDead} 批。");

        return new GatewayRecoveryReport(gateway.Id, gateway.Name, gateway.Enabled, connected, gateway.ActiveStreamId, state,
            pendingBatches, pendingBytes,
            backfill?.InitialPendingBatches ?? 0, backfill?.InitialPendingBytes ?? 0,
            backfill?.TotalBatches ?? pendingBatches, backfill?.TotalBytes ?? pendingBytes,
            backfill?.RecoveredBatches ?? 0, backfill?.RecoveredBytes ?? 0,
            backfill?.ProgressRatio ?? 0,
            backfill?.ThroughputBytesPerSecond ?? 0, backfill?.ThroughputBatchesPerSecond ?? 0,
            backfill?.RemainingSeconds, backfill?.EstimatedCompletionTs,
            remainingQueueBytes, remainingDiskBytes, remainingCapacityBytes,
            storage?.EstimatedOfflineSeconds, storage?.LimitSource,
            storage?.ActivePause is not null, storage?.PauseCount, storage?.PausedTotalMs,
            quarantine?.OpenCount ?? 0, quarantine?.TotalCount ?? 0, quarantine?.OldestOpenTs,
            centerPendingBatches, centerPendingBytes, deadBatches, deadBytes,
            recentReceived, recentCompleted, recentDead,
            storage?.UploadBudget, storage?.UploadFlow, backfill, storage, now, notes);
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024L * 1024) return $"{(bytes / 1024d).ToString("0.0", CultureInfo.InvariantCulture)} KiB";
        if (bytes < 1024L * 1024 * 1024) return $"{(bytes / (1024d * 1024)).ToString("0.0", CultureInfo.InvariantCulture)} MiB";
        return $"{(bytes / (1024d * 1024 * 1024)).ToString("0.00", CultureInfo.InvariantCulture)} GiB";
    }

    private static string FormatDuration(long? seconds)
    {
        if (seconds is null) return "未知";
        var total = Math.Max(0, seconds.Value);
        if (total < 60) return $"{total} 秒";
        var days = total / 86400; var hours = total % 86400 / 3600; var minutes = total % 3600 / 60;
        if (days > 0) return $"{days} 天 {hours} 小时";
        if (hours > 0) return $"{hours} 小时 {minutes} 分钟";
        return $"{minutes} 分钟";
    }
}