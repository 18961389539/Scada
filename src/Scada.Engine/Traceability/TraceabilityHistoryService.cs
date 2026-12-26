using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Data;

namespace Scada.Engine.Traceability;

public sealed record TraceabilityHistoryBinding(string Sn, string BatchNo, string Product, bool Active, string Source, int AreaId);
public sealed record TraceabilityHistoryBatch(string State, string Reason, string? BatchNumber, string? UnitName,
    string? RecipeName, int? RecipeVersion, string? Status, long? StartedTs, long? EndedTs);
public sealed record TraceabilityHistoryEvent(string EventKey, string Type, long Ts, string Title, string? Detail, long? RecordId,
    Guid? AttemptId, int? InspectionId, int? DispositionId, int JobId, string JobName, TraceabilityOutcome? Outcome,
    string? RunKind, string? FailureKind, string? Status, string? Source);
public sealed record TraceabilityDiagnosisFact(string Kind, string State, string? JobName, long Ts, string? Title, string? Detail,
    TraceabilityOutcome? Outcome);
public sealed record TraceabilityDiagnosis(string State, string Reason, long? LastEventTs, string? LastEventTitle,
    string? LastEventDetail, int? JobId, string? JobName, string? SuggestedArea, string? SuggestedSignal,
    IReadOnlyList<TraceabilityDiagnosisFact> Facts);
public sealed record TraceabilityHistoryPage(bool HasMore, long? NextBeforeTs, string? NextBeforeType, string? NextBeforeEventKey,
    long? RangeStartTs, long? RangeEndTs, int Limit);
public sealed record TraceabilityHistoryResponse(string Sn, TraceabilityHistoryBinding? Binding, TraceabilityHistoryBatch Batch,
    IReadOnlyList<TraceabilityHistoryEvent> Events, TraceabilityHistoryPage Page, TraceabilityDiagnosis Diagnosis);

public sealed class TraceabilityHistoryService(IDbContextFactory<RuntimeDbContext> runtimeFactory,
    IDbContextFactory<ConfigDbContext> configFactory)
{
    public const int DefaultPageSize = 100;
    public const int MaxPageSize = 500;

    private sealed record JobInfo(string Name, int AreaId, string Signal);

    public async Task<TraceabilityHistoryResponse> GetAsync(string sn, long? from, long? to, IReadOnlyCollection<int> areas,
        CancellationToken ct, long? beforeTs = null, string? beforeType = null, string? beforeEventKey = null, int? limit = null)
    {
        var value = sn.Trim();
        var pageSize = Math.Clamp(limit ?? DefaultPageSize, 1, MaxPageSize);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var bindingRow = await runtime.QualitySnBindings.AsNoTracking().SingleOrDefaultAsync(row => row.Sn == value, ct);
        var binding = bindingRow is not null && areas.Contains(bindingRow.AreaId)
            ? new TraceabilityHistoryBinding(bindingRow.Sn, bindingRow.BatchNo, bindingRow.Product, bindingRow.Active,
                bindingRow.Source, bindingRow.AreaId)
            : null;
        var batch = await ResolveBatchAsync(runtime, binding, ct);

        // 每个事件源只按时间倒序取当前页所需数量，不再把整个 SN 的全部历史读入内存后再截断。
        var records = await runtime.TraceabilityRecords.AsNoTracking()
            .Where(row => row.Sn == value && areas.Contains(row.AreaId)
                && (from == null || row.Ts >= from) && (to == null || row.Ts <= to)
                && (beforeTs == null || row.Ts <= beforeTs))
            .OrderByDescending(row => row.Ts).ThenByDescending(row => row.Id).Take(pageSize + 2).ToListAsync(ct);
        var attempts = await runtime.TraceabilityAttempts.AsNoTracking()
            .Where(row => row.Sn == value && areas.Contains(row.AreaId)
                && (from == null || row.StartedTs >= from) && (to == null || row.StartedTs <= to)
                && (beforeTs == null || row.StartedTs <= beforeTs)
                && (row.Reply != 2 || row.Error != null || row.Kind != TraceabilityAttemptKind.Capture ||
                    row.RetryOfRecordId != null || row.RetryOfAttemptId != null || row.RetryCount > 0))
            .OrderByDescending(row => row.StartedTs).Take(pageSize + 2).ToListAsync(ct);
        var inspections = await runtime.QualityInspections.AsNoTracking()
            .Where(row => row.Sn == value && areas.Contains(row.AreaId)
                && (from == null || row.Ts >= from) && (to == null || row.Ts <= to)
                && (beforeTs == null || row.Ts <= beforeTs))
            .OrderByDescending(row => row.Ts).ThenByDescending(row => row.Id).Take(pageSize + 2).ToListAsync(ct);
        var inspectionIds = inspections.Select(row => (long)row.Id).ToList();
        var dispositions = inspectionIds.Count == 0
            ? []
            : await runtime.QualityDispositions.AsNoTracking()
                .Where(row => inspectionIds.Contains(row.InspectionId))
                .ToListAsync(ct);
        var manual = await runtime.TraceabilityManualRecords.AsNoTracking()
            .Where(row => row.Sn == value && areas.Contains(row.AreaId)
                && (from == null || row.Ts >= from) && (to == null || row.Ts <= to)
                && (beforeTs == null || row.Ts <= beforeTs)
                && (row.Status == CorrectionApprovalStatuses.Approved || row.Status == ""))
            .OrderByDescending(row => row.Ts).ThenByDescending(row => row.Id).Take(pageSize + 2).ToListAsync(ct);
        var now = ScadaTime.NowMs();
        var pending = await runtime.TraceabilityPendingScans.AsNoTracking()
            .Where(row => row.Sn == value && row.ExpiresTs > now).ToListAsync(ct);
        var scanEvents = await runtime.TraceabilityScanEvents.AsNoTracking()
            .Where(row => row.Sn == value && areas.Contains(row.AreaId)
                && (from == null || row.Ts >= from) && (to == null || row.Ts <= to)
                && (beforeTs == null || row.Ts <= beforeTs))
            .OrderByDescending(row => row.Ts).ThenByDescending(row => row.Id).Take(pageSize + 2).ToListAsync(ct);

        await using var db = await configFactory.CreateDbContextAsync(ct);
        var jobRows = await db.TraceabilityJobs.AsNoTracking().ToListAsync(ct);
        var triggerIds = jobRows.Select(job => job.TriggerTagId).Distinct().ToList();
        var tagRows = triggerIds.Count == 0
            ? new Dictionary<int, Tag>()
            : await db.Tags.AsNoTracking().Where(tag => triggerIds.Contains(tag.Id)).ToDictionaryAsync(row => row.Id, ct);
        var deviceIds = tagRows.Values.Where(tag => tag.DeviceId is int).Select(tag => tag.DeviceId!.Value).Distinct().ToList();
        var deviceRows = deviceIds.Count == 0
            ? new Dictionary<int, Device>()
            : await db.Devices.AsNoTracking().Where(device => deviceIds.Contains(device.Id)).ToDictionaryAsync(row => row.Id, ct);
        var jobInfo = new Dictionary<int, JobInfo>();
        foreach (var job in jobRows)
            if (tagRows.TryGetValue(job.TriggerTagId, out var trigger) && trigger.DeviceId is int deviceId
                && deviceRows.TryGetValue(deviceId, out var device) && areas.Contains(device.AreaId))
                jobInfo[job.Id] = new JobInfo(job.Name, device.AreaId, $"触发点 #{job.TriggerTagId}（{trigger.Name}）");

        var events = new List<TraceabilityHistoryEvent>(records.Count + attempts.Count + inspections.Count
            + dispositions.Count + manual.Count + scanEvents.Count);
        events.AddRange(records.Select(row => new TraceabilityHistoryEvent($"record:{row.Id}", "capture", row.Ts, row.JobName,
            $"结果 {row.Outcome}，{(row.Acknowledged ? "PLC 已确认" : "等待 PLC 确认")}" +
            (string.IsNullOrEmpty(row.CycleNo) ? "" : $"，循环 {row.CycleNo}") +
            (string.IsNullOrEmpty(row.RawSn) || row.RawSn == row.Sn ? "" : $"，原始 SN {row.RawSn}"), row.Id, null, null, null,
            row.JobId, row.JobName, row.Outcome, row.RunKind.ToString(), null,
            row.Acknowledged ? "Acknowledged" : "AwaitingReply", null)));
        events.AddRange(attempts.Select(row => new TraceabilityHistoryEvent($"attempt:{row.Id}", "captureFailure", row.StartedTs,
            row.JobName, row.Error ?? row.Reason ?? "采集异常", null, row.Id, null, null, row.JobId, row.JobName, null, null,
            row.FailureKind.ToString(), row.Reply == 0 && row.ClosedTs == null ? "AwaitingPlc" : "Failed", null)));
        events.AddRange(scanEvents.Select(row => new TraceabilityHistoryEvent($"scan:{row.Id}", "scan", row.Ts, row.JobName,
            $"{ScanEventLabel(row.Kind)}{(string.IsNullOrWhiteSpace(row.Detail) ? "" : "：" + row.Detail)}",
            null, null, null, null, row.JobId, row.JobName, null, row.RunKind.ToString(), null,
            row.Kind.ToString(), "Scanner")));
        events.AddRange(inspections.Select(row => new TraceabilityHistoryEvent($"inspection:{row.Id}", "inspection", row.Ts, "质量检验",
            $"{row.Result}，检验员 {row.Inspector}，标准版本 {row.StandardVersion?.ToString() ?? "-"}", null, null, row.Id, null,
            0, "", MapInspectionOutcome(row.Result), null, null, row.Result.ToString(), null)));
        events.AddRange(dispositions.Select(row => new TraceabilityHistoryEvent($"disposition:{row.Id}", "disposition",
            row.DecidedTs ?? row.ClosedTs ?? row.OpenedTs, "不合格处置",
            $"{row.Status}，方式 {row.Method}，责任 {row.Owner}", null, null, null, row.Id, 0, "",
            null, null, null, row.Status.ToString(), null)));
        events.AddRange(manual.Select(row => new TraceabilityHistoryEvent($"manual:{row.Id}", "manual", row.Ts, "人工补录",
            $"{row.Reason}（{row.Operator}）", row.Id, null, null, null, row.JobId, row.JobName, row.Outcome, null, null,
            row.Source, row.Source)));

        var ordered = events.OrderBy(row => row.Ts).ThenBy(row => row.Type, StringComparer.Ordinal)
            .ThenBy(row => row.EventKey, StringComparer.Ordinal).ToList();
        if (beforeTs is long cursorTs)
        {
            bool IsBeforeCursor(TraceabilityHistoryEvent row)
            {
                if (row.Ts != cursorTs) return row.Ts < cursorTs;
                if (beforeType is null || beforeEventKey is null) return false;
                var typeCompare = string.CompareOrdinal(row.Type, beforeType);
                return typeCompare < 0 || typeCompare == 0 && string.CompareOrdinal(row.EventKey, beforeEventKey) < 0;
            }
            ordered = ordered.Where(IsBeforeCursor).ToList();
        }
        var hasMore = ordered.Count > pageSize;
        var pageEvents = hasMore ? ordered.TakeLast(pageSize).ToList() : ordered;
        var oldest = pageEvents.FirstOrDefault();
        var page = new TraceabilityHistoryPage(hasMore,
            hasMore && oldest is not null ? oldest.Ts : null,
            hasMore && oldest is not null ? oldest.Type : null,
            hasMore && oldest is not null ? oldest.EventKey : null,
            oldest?.Ts, pageEvents.LastOrDefault()?.Ts, pageSize);

        // 诊断始终描述该 SN 的最新状态，不随“加载更早”的游标回退。
        var latestRecords = beforeTs is null ? records.Take(3).ToList() : await runtime.TraceabilityRecords.AsNoTracking()
            .Where(row => row.Sn == value && areas.Contains(row.AreaId) && (from == null || row.Ts >= from) && (to == null || row.Ts <= to))
            .OrderByDescending(row => row.Ts).ThenByDescending(row => row.Id).Take(3).ToListAsync(ct);
        var latestAttempts = beforeTs is null ? attempts.Take(3).ToList() : await runtime.TraceabilityAttempts.AsNoTracking()
            .Where(row => row.Sn == value && areas.Contains(row.AreaId) && (from == null || row.StartedTs >= from) && (to == null || row.StartedTs <= to)
                && (row.Reply != 2 || row.Error != null || row.Kind != TraceabilityAttemptKind.Capture ||
                    row.RetryOfRecordId != null || row.RetryOfAttemptId != null || row.RetryCount > 0))
            .OrderByDescending(row => row.StartedTs).Take(3).ToListAsync(ct);
        var latestInspections = beforeTs is null ? inspections.Take(3).ToList() : await runtime.QualityInspections.AsNoTracking()
            .Where(row => row.Sn == value && areas.Contains(row.AreaId) && (from == null || row.Ts >= from) && (to == null || row.Ts <= to))
            .OrderByDescending(row => row.Ts).ThenByDescending(row => row.Id).Take(3).ToListAsync(ct);
        var latestManual = beforeTs is null ? manual.Take(3).ToList() : await runtime.TraceabilityManualRecords.AsNoTracking()
            .Where(row => row.Sn == value && areas.Contains(row.AreaId) && (from == null || row.Ts >= from) && (to == null || row.Ts <= to)
                && (row.Status == CorrectionApprovalStatuses.Approved || row.Status == ""))
            .OrderByDescending(row => row.Ts).ThenByDescending(row => row.Id).Take(3).ToListAsync(ct);
        var latestScanEvents = beforeTs is null ? scanEvents.Take(50).ToList() : await runtime.TraceabilityScanEvents.AsNoTracking()
            .Where(row => row.Sn == value && areas.Contains(row.AreaId) && (from == null || row.Ts >= from) && (to == null || row.Ts <= to))
            .OrderByDescending(row => row.Ts).ThenByDescending(row => row.Id).Take(50).ToListAsync(ct);
        var diagnosis = Diagnose(latestRecords, latestAttempts, pending, latestInspections, latestManual, latestScanEvents,
            ordered, jobInfo, areas.Count, await db.Areas.CountAsync(ct));
        return new TraceabilityHistoryResponse(value, binding, batch, pageEvents, page, diagnosis);
    }

    private static TraceabilityDiagnosis Diagnose(IReadOnlyList<TraceabilityRecord> records,
        IReadOnlyList<TraceabilityAttempt> attempts, IReadOnlyList<TraceabilityPendingScan> pending,
        IReadOnlyList<QualityInspection> inspections, IReadOnlyList<TraceabilityManualRecord> manual,
        IReadOnlyList<TraceabilityScanEvent> scanEvents, IReadOnlyList<TraceabilityHistoryEvent> events,
        IReadOnlyDictionary<int, JobInfo> jobInfo, int visibleAreas, int totalAreas)
    {
        TraceabilityDiagnosis Result(string state, string reason, long? ts, string? title, string? detail,
            int? jobId, string? area, string? signal, IReadOnlyList<TraceabilityDiagnosisFact> facts)
            => new(state, reason, ts, title, detail, jobId, jobId is int id && jobInfo.TryGetValue(id, out var job) ? job.Name : null,
                area, signal, facts);

        var facts = BuildFacts(records, attempts, inspections, manual);
        var latestRecord = records.OrderByDescending(row => row.Ts).FirstOrDefault();
        var latestAttempt = attempts.OrderByDescending(row => row.StartedTs).FirstOrDefault();
        var recordIsLatest = latestRecord is not null
            && (latestAttempt is null || latestRecord.Ts >= latestAttempt.StartedTs);

        var pendingRow = pending.Where(row => jobInfo.ContainsKey(row.JobId)).OrderByDescending(row => row.ExpiresTs).FirstOrDefault();
        if (pendingRow is not null)
        {
            var info = jobInfo.GetValueOrDefault(pendingRow.JobId);
            var received = scanEvents.Where(row => row.Kind == TraceabilityScanEventKind.Received
                && row.JobId == pendingRow.JobId).OrderByDescending(row => row.Ts).FirstOrDefault();
            var latestCaptureTs = Math.Max(latestRecord?.Ts ?? long.MinValue, latestAttempt?.StartedTs ?? long.MinValue);
            // 当前仍有效的待用 SN 代表“本次扫码尚未触发”，其时间晚于任何已发生的采集事实时优先显示。
            if (received is null || received.Ts >= latestCaptureTs)
                return Result("ScanReceivedNotTriggered", "已收到扫码，但还没有等到触发点上升沿。请检查触发点、PLC 程序与绑定任务。",
                    received?.Ts, "扫码已接收", received?.Detail, pendingRow.JobId, info?.Signal, info?.Signal, facts);
        }

        if (recordIsLatest)
        {
            var record = latestRecord!;
            var info = jobInfo.GetValueOrDefault(record.JobId);
            if (!record.Acknowledged)
                return Result("SavedAwaitingPlc", "采集记录已保存，但 PLC 尚未确认。请检查触发点应答与 PLC 通讯。",
                    record.Ts, "采集已保存", $"任务 {record.JobName} 等待 PLC 确认", record.JobId,
                    info?.Signal, info?.Signal, facts);
            return Result("RecordFound", "已找到该 SN 的采集记录。", record.Ts, "采集记录",
                $"任务 {record.JobName}，结果 {record.Outcome}", record.JobId, info?.Signal, null, facts);
        }

        if (latestAttempt is not null)
        {
            var info = jobInfo.GetValueOrDefault(latestAttempt.JobId);
            if (latestAttempt.FailureKind == TraceabilityFailureKind.Duplicate)
                return Result("DuplicateBlocked",
                    $"该 SN 在 {latestAttempt.WindowDays ?? 0} 天窗口内已采集过，本次重码被拦截（应答 PLC 3）。",
                    latestAttempt.StartedTs, "重码拦截", latestAttempt.Error, latestAttempt.JobId,
                    info?.Signal, null, facts);
            return Result("CaptureFailed", $"采集失败：{latestAttempt.Error ?? latestAttempt.FailureKind.ToString()}",
                latestAttempt.StartedTs, "采集失败", latestAttempt.Error, latestAttempt.JobId, info?.Signal, info?.Signal, facts);
        }

        var partialAreaHint = visibleAreas < totalAreas ? " 当前账号只可见部分区域，其他区域可能还有自动采集记录。" : "";
        if (inspections.Count > 0 || manual.Count > 0)
        {
            var last = facts.FirstOrDefault();
            return Result("HistoryOnly", $"该 SN 有质量检验或人工补录履历，但未找到自动采集记录。{partialAreaHint}",
                last?.Ts, last?.Title, last?.Detail, null, "先核对扫码工位与 SN 标签", null, facts);
        }
        if (scanEvents.Count > 0)
        {
            var latestScan = scanEvents.OrderByDescending(row => row.Ts).First();
            var info = jobInfo.GetValueOrDefault(latestScan.JobId);
            return Result("ScanWithoutCapture", $"收到过该 SN 的扫码记录，但没有生成自动采集记录。请检查扫码后的 PLC 触发与采集任务。{partialAreaHint}",
                latestScan.Ts, "扫码记录", ScanEventLabel(latestScan.Kind), latestScan.JobId, info?.Signal, info?.Signal, facts);
        }
        if (visibleAreas < totalAreas)
            return Result("UnableToDetermine", "当前账号只可见部分区域，无法确认其他区域是否收到该 SN。",
                null, null, null, null, null, "请让有全部区域查看权限的人员复查", facts);
        var lastEvent = events.LastOrDefault();
        return Result("NoScanReceived", "没有收到该 SN 的任何扫码、采集或检验记录。请确认扫码枪连接到正确工位，或该 SN 是否属于本系统。",
            lastEvent?.Ts, lastEvent?.Title, lastEvent?.Detail, null, "先核对扫码工位与 SN 标签", null, facts);
    }

    private static IReadOnlyList<TraceabilityDiagnosisFact> BuildFacts(IReadOnlyList<TraceabilityRecord> records,
        IReadOnlyList<TraceabilityAttempt> attempts, IReadOnlyList<QualityInspection> inspections,
        IReadOnlyList<TraceabilityManualRecord> manual)
    {
        var facts = new List<TraceabilityDiagnosisFact>();
        facts.AddRange(records.Select(row => new TraceabilityDiagnosisFact("capture",
            row.Acknowledged ? "Acknowledged" : "AwaitingReply", row.JobName, row.Ts, "采集记录",
            $"结果 {row.Outcome}", row.Outcome)));
        facts.AddRange(attempts.Select(row => new TraceabilityDiagnosisFact("captureFailure",
            row.FailureKind == TraceabilityFailureKind.Duplicate ? "Duplicate"
                : row.Reply == 0 && row.ClosedTs == null ? "AwaitingPlc" : "Failed",
            row.JobName, row.StartedTs, "采集异常", row.Error ?? row.FailureKind.ToString(), null)));
        facts.AddRange(inspections.Select(row => new TraceabilityDiagnosisFact("inspection", row.Result.ToString(),
            null, row.Ts, "质量检验", $"检验员 {row.Inspector}", MapInspectionOutcome(row.Result))));
        facts.AddRange(manual.Select(row => new TraceabilityDiagnosisFact("manual", row.Source, row.JobName,
            row.Ts, "人工补录", row.Reason, row.Outcome)));
        return facts.OrderByDescending(row => row.Ts).Take(3).ToList();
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
