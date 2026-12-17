using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Data;

namespace Scada.Engine.Traceability;

public sealed record TraceabilityHistoryBinding(string Sn, string BatchNo, string Product, bool Active, string Source, int AreaId);
public sealed record TraceabilityHistoryBatch(string State, string Reason, string? BatchNumber, string? UnitName,
    string? RecipeName, int? RecipeVersion, string? Status, long? StartedTs, long? EndedTs);
public sealed record TraceabilityHistoryEvent(string Type, long Ts, string Title, string? Detail, long? RecordId, Guid? AttemptId,
    int? InspectionId, int? DispositionId, int JobId, string JobName, TraceabilityOutcome? Outcome, string? RunKind,
    string? FailureKind, string? Status, string? Source);
public sealed record TraceabilityDiagnosis(string State, string Reason, long? LastEventTs, string? LastEventTitle,
    string? LastEventDetail, int? JobId, string? JobName, string? SuggestedArea, string? SuggestedSignal);
public sealed record TraceabilityHistoryResponse(string Sn, TraceabilityHistoryBinding? Binding, TraceabilityHistoryBatch Batch,
    IReadOnlyList<TraceabilityHistoryEvent> Events, bool Truncated, TraceabilityDiagnosis Diagnosis);

public sealed class TraceabilityHistoryService(IDbContextFactory<RuntimeDbContext> runtimeFactory,
    IDbContextFactory<ConfigDbContext> configFactory)
{
    public const int MaxEvents = 500;

    private sealed record JobInfo(string Name, int AreaId, string Signal);

    public async Task<TraceabilityHistoryResponse> GetAsync(string sn, long? from, long? to, IReadOnlyCollection<int> areas,
        CancellationToken ct)
    {
        var value = sn.Trim();
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var bindingRow = await runtime.QualitySnBindings.AsNoTracking().SingleOrDefaultAsync(row => row.Sn == value, ct);
        var binding = bindingRow is not null && areas.Contains(bindingRow.AreaId)
            ? new TraceabilityHistoryBinding(bindingRow.Sn, bindingRow.BatchNo, bindingRow.Product, bindingRow.Active,
                bindingRow.Source, bindingRow.AreaId)
            : null;
        var batch = await ResolveBatchAsync(runtime, binding, ct);

        var records = await runtime.TraceabilityRecords.AsNoTracking()
            .Where(row => row.Sn == value && areas.Contains(row.AreaId)
                && (from == null || row.Ts >= from) && (to == null || row.Ts <= to))
            .ToListAsync(ct);
        var attempts = await runtime.TraceabilityAttempts.AsNoTracking()
            .Where(row => row.Sn == value && areas.Contains(row.AreaId)
                && (from == null || row.StartedTs >= from) && (to == null || row.StartedTs <= to)
                && (row.Reply != 2 || row.Error != null))
            .ToListAsync(ct);
        var inspections = await runtime.QualityInspections.AsNoTracking()
            .Where(row => row.Sn == value && areas.Contains(row.AreaId)
                && (from == null || row.Ts >= from) && (to == null || row.Ts <= to))
            .ToListAsync(ct);
        var inspectionIds = inspections.Select(row => (long)row.Id).ToList();
        var dispositions = inspectionIds.Count == 0
            ? []
            : await runtime.QualityDispositions.AsNoTracking()
                .Where(row => inspectionIds.Contains(row.InspectionId))
                .ToListAsync(ct);
        var manual = await runtime.TraceabilityManualRecords.AsNoTracking()
            .Where(row => row.Sn == value && areas.Contains(row.AreaId)
                && (from == null || row.Ts >= from) && (to == null || row.Ts <= to))
            .ToListAsync(ct);
        var now = ScadaTime.NowMs();
        var pending = await runtime.TraceabilityPendingScans.AsNoTracking()
            .Where(row => row.Sn == value && row.ExpiresTs > now).ToListAsync(ct);
        var scanEvents = await runtime.TraceabilityScanEvents.AsNoTracking()
            .Where(row => row.Sn == value && areas.Contains(row.AreaId)
                && (from == null || row.Ts >= from) && (to == null || row.Ts <= to))
            .ToListAsync(ct);

        await using var db = await configFactory.CreateDbContextAsync(ct);
        var jobRows = await db.TraceabilityJobs.AsNoTracking().ToListAsync(ct);
        var tagRows = await db.Tags.AsNoTracking().ToDictionaryAsync(row => row.Id, ct);
        var deviceRows = await db.Devices.AsNoTracking().ToDictionaryAsync(row => row.Id, ct);
        var jobInfo = new Dictionary<int, JobInfo>();
        foreach (var job in jobRows)
            if (tagRows.TryGetValue(job.TriggerTagId, out var trigger) && trigger.DeviceId is int deviceId
                && deviceRows.TryGetValue(deviceId, out var device) && areas.Contains(device.AreaId))
                jobInfo[job.Id] = new JobInfo(job.Name, device.AreaId, $"触发点 #{job.TriggerTagId}（{trigger.Name}）");

        var events = new List<TraceabilityHistoryEvent>(records.Count + attempts.Count + inspections.Count
            + dispositions.Count + manual.Count + scanEvents.Count);
        events.AddRange(records.Select(row => new TraceabilityHistoryEvent("capture", row.Ts, row.JobName,
            $"结果 {row.Outcome}，{(row.Acknowledged ? "PLC 已确认" : "等待 PLC 确认")}", row.Id, null, null, null,
            row.JobId, row.JobName, row.Outcome, row.RunKind.ToString(), null,
            row.Acknowledged ? "Acknowledged" : "AwaitingReply", null)));
        events.AddRange(attempts.Select(row => new TraceabilityHistoryEvent("captureFailure", row.StartedTs, row.JobName,
            row.Error ?? "采集异常", null, row.Id, null, null, row.JobId, row.JobName, null, null, row.FailureKind.ToString(),
            row.Reply == 0 && row.ClosedTs == null ? "AwaitingPlc" : "Failed", null)));
        events.AddRange(scanEvents.Where(row => jobInfo.ContainsKey(row.JobId)).Select(row => new TraceabilityHistoryEvent("scan",
            row.Ts, jobInfo[row.JobId].Name, $"{ScanEventLabel(row.Kind)}{(string.IsNullOrWhiteSpace(row.Detail) ? "" : "：" + row.Detail)}",
            null, null, null, null, row.JobId, jobInfo[row.JobId].Name, null, row.RunKind.ToString(), null,
            row.Kind.ToString(), "Scanner")));
        events.AddRange(inspections.Select(row => new TraceabilityHistoryEvent("inspection", row.Ts, "质量检验",
            $"{row.Result}，检验员 {row.Inspector}，标准版本 {row.StandardVersion?.ToString() ?? "-"}", null, null, row.Id, null,
            0, "", MapInspectionOutcome(row.Result), null, null, row.Result.ToString(), null)));
        events.AddRange(dispositions.Select(row => new TraceabilityHistoryEvent("disposition",
            row.DecidedTs ?? row.ClosedTs ?? row.OpenedTs, "不合格处置",
            $"{row.Status}，方式 {row.Method}，责任 {row.Owner}", null, null, null, row.Id, 0, "",
            null, null, null, row.Status.ToString(), null)));
        events.AddRange(manual.Select(row => new TraceabilityHistoryEvent("manual", row.Ts, "人工补录",
            $"{row.Reason}（{row.Operator}）", row.Id, null, null, null, row.JobId, row.JobName, row.Outcome, null, null,
            row.Source, row.Source)));
        var ordered = events.OrderBy(row => row.Ts).ThenBy(row => row.Type).ToList();
        var truncated = ordered.Count > MaxEvents;
        if (truncated) ordered = ordered.TakeLast(MaxEvents).ToList();
        var diagnosis = Diagnose(value, records, attempts, pending, ordered, jobInfo, areas.Count,
            await db.Areas.CountAsync(ct));
        return new TraceabilityHistoryResponse(value, binding, batch, ordered, truncated, diagnosis);
    }

    private static TraceabilityDiagnosis Diagnose(string sn, IReadOnlyList<TraceabilityRecord> records,
        IReadOnlyList<TraceabilityAttempt> attempts, IReadOnlyList<TraceabilityPendingScan> pending,
        IReadOnlyList<TraceabilityHistoryEvent> events, IReadOnlyDictionary<int, JobInfo> jobInfo, int visibleAreas, int totalAreas)
    {
        TraceabilityDiagnosis Result(string state, string reason, long? ts, string? title, string? detail,
            int? jobId, string? area, string? signal)
            => new(state, reason, ts, title, detail, jobId, jobId is int id && jobInfo.TryGetValue(id, out var job) ? job.Name : null,
                area, signal);

        var latestRecord = records.OrderByDescending(row => row.Ts).FirstOrDefault();
        if (latestRecord is not null)
        {
            var info = jobInfo.GetValueOrDefault(latestRecord.JobId);
            if (!latestRecord.Acknowledged)
                return Result("SavedAwaitingPlc", "采集记录已保存，但 PLC 尚未确认。请检查触发点应答与 PLC 通讯。",
                    latestRecord.Ts, "采集已保存", $"任务 {latestRecord.JobName} 等待 PLC 确认", latestRecord.JobId,
                    info?.Signal, info?.Signal);
            return Result("RecordFound", "已找到该 SN 的采集记录。", latestRecord.Ts, "采集记录",
                $"任务 {latestRecord.JobName}，结果 {latestRecord.Outcome}", latestRecord.JobId, info?.Signal, null);
        }
        var duplicate = attempts.Where(row => row.FailureKind == TraceabilityFailureKind.Duplicate)
            .OrderByDescending(row => row.StartedTs).FirstOrDefault();
        if (duplicate is not null)
            return Result("DuplicateBlocked",
                $"该 SN 在 {duplicate.WindowDays ?? 0} 天窗口内已采集过，本次重码被拦截（应答 PLC 3）。",
                duplicate.StartedTs, "重码拦截", duplicate.Error, duplicate.JobId,
                jobInfo.GetValueOrDefault(duplicate.JobId)?.Signal, null);
        var pendingRow = pending.OrderByDescending(row => row.ExpiresTs).FirstOrDefault();
        if (pendingRow is not null)
        {
            var info = jobInfo.GetValueOrDefault(pendingRow.JobId);
            var received = events.Where(row => row.Type == "scan" && row.Status == nameof(TraceabilityScanEventKind.Received)
                && row.JobId == pendingRow.JobId).OrderByDescending(row => row.Ts).FirstOrDefault();
            return Result("ScanReceivedNotTriggered", "已收到扫码，但还没有等到触发点上升沿。请检查触发点、PLC 程序与绑定任务。",
                received?.Ts, "扫码已接收", received?.Detail, pendingRow.JobId, info?.Signal, info?.Signal);
        }
        var latestAttempt = attempts.OrderByDescending(row => row.StartedTs).FirstOrDefault();
        if (latestAttempt is not null)
        {
            var info = jobInfo.GetValueOrDefault(latestAttempt.JobId);
            return Result("CaptureFailed", $"采集失败：{latestAttempt.Error ?? latestAttempt.FailureKind.ToString()}",
                latestAttempt.StartedTs, "采集失败", latestAttempt.Error, latestAttempt.JobId, info?.Signal, info?.Signal);
        }
        if (visibleAreas < totalAreas)
            return Result("UnableToDetermine", "当前账号只可见部分区域，无法确认其他区域是否收到该 SN。",
                null, null, null, null, null, "请让有全部区域查看权限的人员复查");
        var last = events.LastOrDefault();
        return Result("NoScanReceived", "没有收到该 SN 的任何扫码、采集或检验记录。请确认扫码枪连接到正确工位，或该 SN 是否属于本系统。",
            last?.Ts, last?.Title, last?.Detail, null, "先核对扫码工位与 SN 标签", null);
    }

    private static string ScanEventLabel(TraceabilityScanEventKind kind) => kind switch
    {
        TraceabilityScanEventKind.Received => "扫码到达",
        TraceabilityScanEventKind.Triggered => "触发采集",
        TraceabilityScanEventKind.Expired => "扫码过期",
        TraceabilityScanEventKind.Cleared => "人工清除",
        TraceabilityScanEventKind.Rejected => "扫码被拒",
        _ => kind.ToString()
    };

    private static async Task<TraceabilityHistoryBatch> ResolveBatchAsync(RuntimeDbContext runtime,
        TraceabilityHistoryBinding? binding, CancellationToken ct)
    {
        if (binding is null || string.IsNullOrWhiteSpace(binding.BatchNo))
            return new("Unbound", "SN 未绑定批次号", null, null, null, null, null, null, null);
        var matches = await runtime.ProductionBatches.AsNoTracking()
            .Where(row => row.BatchNumber == binding.BatchNo).ToListAsync(ct);
        if (matches.Count == 1)
        {
            var batch = matches[0];
            return new("Bound", "SN 归属批次号与生产批次唯一精确匹配", batch.BatchNumber, batch.UnitName,
                batch.RecipeName, batch.RecipeVersion, batch.Status.ToString(), batch.StartedTs, batch.EndedTs);
        }
        return matches.Count == 0
            ? new("NotFound", "SN 归属批次号在生产批次中不存在", binding.BatchNo, null, null, null, null, null, null)
            : new("Ambiguous", "SN 归属批次号匹配到多条生产批次", binding.BatchNo, null, null, null, null, null, null);
    }

    private static TraceabilityOutcome MapInspectionOutcome(QualityResult result) => result switch
    {
        QualityResult.Passed => TraceabilityOutcome.Passed,
        QualityResult.Failed => TraceabilityOutcome.Failed,
        _ => TraceabilityOutcome.Unknown
    };
}