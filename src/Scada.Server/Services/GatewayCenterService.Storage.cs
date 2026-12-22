using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Data;

using static Scada.Server.Services.GatewayRules;

namespace Scada.Server.Services;

public sealed record GatewayBatchTraceInfo(int GatewayId, Guid StreamId, long Sequence, int DeviceId, int PayloadBytes,
    long SubmittedTs, long ReceivedTs, long? HistoryCompletedTs, long? DeadLetteredTs, string? Failure);

// 网关容量报告、批次三阶段轨迹与离线查询。
// 报告随心跳覆盖保存；轨迹只是最近 24 小时的展示台账，不参与收件去重与序号推进。
public sealed partial class GatewayCenterService
{
    private const long TraceRetentionMs = 86_400_000;
    private readonly ConcurrentDictionary<int, long> _tracePruneDue = new();

    private static bool ValidStorageReport(GatewayStorageReport? report, long now)
    {
        if (report is null) return true; // 旧版网关不上报容量，保持最近一次已有报告。
        if (report.Level is not (GatewayCapacityLevels.Normal or GatewayCapacityLevels.Warning or GatewayCapacityLevels.Full)
            || report.PendingBatches < 0 || report.PendingBytes < 0 || report.MaxPendingBytes <= 0 || report.QueueUsageRatio is < 0 or > 1.0001
            || !double.IsFinite(report.QueueUsageRatio) || report.OldestPendingTs is < 1 || report.OldestPendingAgeMs is < 0
            || report.DiskFreeBytes < 0 || report.DiskTotalBytes < 0 || report.DiskReserveBytes < 0
            || !double.IsFinite(report.NetBytesPerSecond) || Math.Abs(report.NetBytesPerSecond) > 1e12
            || report.EstimatedOfflineSeconds is < 0 || report.LimitSource is not null and not ("queue" or "disk")
            || report.WindowSeconds is < 1 or > 86_400 || report.WindowAddedBytes < 0 || report.WindowAcknowledgedBytes < 0
            || report.PauseCount < 0 || report.PausedTotalMs < 0 || report.Reasons is null || report.Reasons.Count > 16
            || report.Reasons.Any(x => string.IsNullOrWhiteSpace(x) || x.Length > 40)
            || report.RecentPauses is null || report.RecentPauses.Count > 20 || report.RecentPauses.Any(x => !ValidPause(x))
            || report.ActivePause is not null && (!ValidPause(report.ActivePause) || report.ActivePause.ResumedFirstSampleTs is not null)
            || report.CommandJournal is null || report.CommandJournal.Total < 0 || report.CommandJournal.Unreported < 0
            || report.CommandJournal.Limit is < 1 or > 1_000_000 || report.CommandJournal.Unreported > report.CommandJournal.Total
            || report.UpdatedTs > now + 3_600_000
            || report.RemainingQueueBytes < 0 || report.RemainingDiskBytes < 0 || report.RemainingCapacityBytes < 0
            || !ValidBackfill(report.Backfill) || !ValidUploadFlow(report.UploadFlow)
            || !ValidUploadBudget(report.UploadBudget) || !ValidQuarantine(report.Quarantine))
            return false;
        return true;
    }

    private static bool ValidPause(GatewayPauseInterval pause) =>
        pause.Id >= 0 && pause.StartTs >= 1 && (pause.ResumedFirstSampleTs is null || pause.ResumedFirstSampleTs >= pause.StartTs) && pause.PendingBytesAtStart >= 0
        && pause.PendingBatchesAtStart >= 0 && !string.IsNullOrWhiteSpace(pause.Reason) && pause.Reason.Length <= 40;

    private void SaveStorageReport(RuntimeDbContext runtime, int gatewayId, GatewayStorageReport report)
    {
        var normalized = report with { UpdatedTs = Now };
        var json = JsonSerializer.Serialize(normalized, GatewayProtocol.Json);
        var row = runtime.GatewayStorageReports.Find(gatewayId);
        if (row is null) runtime.GatewayStorageReports.Add(new GatewayStorageReportRow { GatewayId = gatewayId, ReportJson = json, UpdatedTs = Now });
        else { row.ReportJson = json; row.UpdatedTs = Now; }
    }

    private static async Task<Dictionary<int, GatewayStorageReport>> LoadStorageReportsAsync(RuntimeDbContext runtime, CancellationToken ct)
    {
        var rows = await runtime.GatewayStorageReports.AsNoTracking().ToListAsync(ct);
        var result = new Dictionary<int, GatewayStorageReport>();
        foreach (var row in rows)
        {
            try
            {
                var report = JsonSerializer.Deserialize<GatewayStorageReport>(row.ReportJson, GatewayProtocol.Json);
                if (report is not null) result[row.GatewayId] = report;
            }
            catch (JsonException) { /* 损坏的历史报告不影响网关列表，按未上报处理。 */ }
        }
        return result;
    }

    private void RecordAcceptedTrace(RuntimeDbContext runtime, int gatewayId, GatewayTelemetry packet, int payloadBytes, long now)
    {
        runtime.GatewayBatchTraces.Add(new GatewayBatchTrace
        {
            GatewayId = gatewayId, StreamId = packet.StreamId, Sequence = packet.Sequence, DeviceId = packet.DeviceId,
            PayloadBytes = payloadBytes, SubmittedTs = packet.CreatedTs, ReceivedTs = now
        });
        var due = _tracePruneDue.GetOrAdd(gatewayId, 0);
        if (now >= due && _tracePruneDue.TryUpdate(gatewayId, now + 60_000, due))
            runtime.GatewayBatchTraces.Where(x => x.GatewayId == gatewayId && x.ReceivedTs < now - TraceRetentionMs).ExecuteDelete();
    }

    private static void MarkTraceCompleted(RuntimeDbContext runtime, GatewayInboxBatch batch, long now)
    {
        var trace = runtime.GatewayBatchTraces.Find(batch.GatewayId, batch.StreamId, batch.Sequence);
        if (trace is null) return;
        trace.HistoryCompletedTs = now; trace.Failure = null;
    }

    private static void MarkTraceDeadLettered(RuntimeDbContext runtime, GatewayInboxBatch batch, long now, string? error)
    {
        var trace = runtime.GatewayBatchTraces.Find(batch.GatewayId, batch.StreamId, batch.Sequence);
        if (trace is null) return;
        trace.DeadLetteredTs = now; trace.Failure = error is null ? null : error[..Math.Min(500, error.Length)];
    }

    private static void MarkTraceRetryFailure(RuntimeDbContext runtime, GatewayInboxBatch batch, string? error)
    {
        var trace = runtime.GatewayBatchTraces.Find(batch.GatewayId, batch.StreamId, batch.Sequence);
        if (trace is not null) trace.Failure = error is null ? null : error[..Math.Min(500, error.Length)];
    }

    private static void MarkTraceReplayed(RuntimeDbContext runtime, GatewayInboxBatch batch, long now)
    {
        var trace = runtime.GatewayBatchTraces.Find(batch.GatewayId, batch.StreamId, batch.Sequence);
        if (trace is null) return;
        trace.HistoryCompletedTs = now; trace.Failure = null;
    }

    public async Task<IReadOnlyList<GatewayBatchTraceInfo>> ListBatchTracesAsync(int gatewayId, int take, CancellationToken ct)
    {
        take = Math.Clamp(take, 1, 200);
        await using var db = await _factory.CreateDbContextAsync(ct);
        if (!await db.Gateways.AnyAsync(x => x.Id == gatewayId, ct)) throw new GatewayRequestException(404, "网关不存在");
        await using var runtime = await _runtime.CreateDbContextAsync(ct);
        return await runtime.GatewayBatchTraces.AsNoTracking().Where(x => x.GatewayId == gatewayId)
            .OrderByDescending(x => x.ReceivedTs).ThenByDescending(x => x.Sequence).Take(take)
            .Select(x => new GatewayBatchTraceInfo(x.GatewayId, x.StreamId, x.Sequence, x.DeviceId, x.PayloadBytes,
                x.SubmittedTs, x.ReceivedTs, x.HistoryCompletedTs, x.DeadLetteredTs, x.Failure)).ToListAsync(ct);
    }
}