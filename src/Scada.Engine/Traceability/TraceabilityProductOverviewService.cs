using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Data;

namespace Scada.Engine.Traceability;

/// <summary>
/// 单件生产全过程视图：以产品 SN 为主线，聚合产品型号、原材料批次、工站经过记录、PLC 关键参数、
/// 视觉/质量检测结果、测试数据和曲线、操作人员、配方版本、设备报警以及返工复测记录。
/// 查询全部走 Sn 前导索引，单件视图不按分页截断工站记录；原始记录与复测记录分别保留。
/// </summary>
public sealed class TraceabilityProductOverviewService(
    IDbContextFactory<RuntimeDbContext> runtimeFactory,
    IDbContextFactory<ConfigDbContext> configFactory,
    IHistoryStreamReader? history = null)
{
    private const long AlarmWindowMs = 5 * 60_000;
    private const int MaxCurvePoints = 120;
    private const int DefaultCurveWindowSec = 60;
    private const int MaxCurveWindowSec = 600;
    private const int MaxAlarmRows = 500;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };
    private static readonly string[] VisionKeywords =
        ["视觉", "vision", "ccd", "相机", "外观", "影像", "图像", "camera", "光学"];

    public async Task<TraceabilityProductOverview> GetOverviewAsync(
        string sn, IReadOnlyCollection<int>? visibleAreas, CancellationToken ct, int curveWindowSec = DefaultCurveWindowSec)
    {
        var value = sn.Trim();
        var curveWindowMs = (long)Math.Clamp(curveWindowSec, 5, MaxCurveWindowSec) * 1000L;
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        await using var config = await configFactory.CreateDbContextAsync(ct);

        var binding = await runtime.QualitySnBindings.AsNoTracking()
            .Where(row => row.Sn == value)
            .OrderByDescending(row => row.Active).ThenByDescending(row => row.UpdatedTs).ThenByDescending(row => row.Id)
            .FirstOrDefaultAsync(ct);
        if (binding is not null && !AreaVisible(binding.AreaId, visibleAreas)) binding = null;

        var recordsQuery = runtime.TraceabilityRecords.AsNoTracking().Where(row => row.Sn == value);
        var attemptsQuery = runtime.TraceabilityAttempts.AsNoTracking().Where(row => row.Sn == value);
        var inspectionsQuery = runtime.QualityInspections.AsNoTracking().Where(row => row.Sn == value);
        var manualQuery = runtime.TraceabilityManualRecords.AsNoTracking().Where(row => row.Sn == value
            && (row.Status == CorrectionApprovalStatuses.Approved || row.Status == ""));
        if (visibleAreas is not null)
        {
            var visible = visibleAreas.ToArray();
            recordsQuery = recordsQuery.Where(row => visible.Contains(row.AreaId));
            attemptsQuery = attemptsQuery.Where(row => visible.Contains(row.AreaId));
            inspectionsQuery = inspectionsQuery.Where(row => visible.Contains(row.AreaId));
            manualQuery = manualQuery.Where(row => visible.Contains(row.AreaId));
        }

        var records = await recordsQuery.OrderBy(row => row.Ts).ThenBy(row => row.Id).ToListAsync(ct);
        var attempts = await attemptsQuery.OrderBy(row => row.StartedTs).ThenBy(row => row.Id).ToListAsync(ct);
        var inspections = await inspectionsQuery.OrderBy(row => row.Ts).ThenBy(row => row.Id).ToListAsync(ct);
        var manualRecords = await manualQuery.OrderBy(row => row.Ts).ThenBy(row => row.Id).ToListAsync(ct);

        var bindingRows = await runtime.TraceabilityMaterialBindings.AsNoTracking()
            .Where(row => row.Sn == value)
            .OrderBy(row => row.BoundTs).ThenBy(row => row.Id)
            .ToListAsync(ct);
        if (visibleAreas is not null)
        {
            var visible = visibleAreas.ToArray();
            bindingRows = bindingRows.Where(row => visible.Contains(row.AreaId)).ToList();
        }
        var lotIds = bindingRows.Select(row => row.LotId).Distinct().ToArray();
        var lots = lotIds.Length == 0
            ? new Dictionary<int, TraceabilityMaterialLot>()
            : await runtime.TraceabilityMaterialLots.AsNoTracking()
                .Where(row => lotIds.Contains(row.Id)).ToDictionaryAsync(row => row.Id, ct);

        var inspectionIds = inspections.Select(row => row.Id).ToArray();
        var items = inspectionIds.Length == 0
            ? []
            : await runtime.QualityInspectionItems.AsNoTracking()
                .Where(row => inspectionIds.Contains(row.InspectionId)).OrderBy(row => row.Seq).ThenBy(row => row.Id).ToListAsync(ct);
        var itemsByInspection = items.GroupBy(row => row.InspectionId).ToDictionary(group => group.Key, group => group.ToList());
        var dispositions = inspectionIds.Length == 0
            ? []
            : await runtime.QualityDispositions.AsNoTracking()
                .Where(row => inspectionIds.Contains(row.InspectionId)).OrderBy(row => row.OpenedTs).ThenBy(row => row.Id).ToListAsync(ct);
        var dispositionIds = dispositions.Select(row => row.Id).ToArray();
        var dispositionEvents = dispositionIds.Length == 0
            ? []
            : await runtime.QualityDispositionEvents.AsNoTracking()
                .Where(row => dispositionIds.Contains(row.DispositionId)).OrderBy(row => row.Ts).ThenBy(row => row.Id).ToListAsync(ct);
        var eventsByDisposition = dispositionEvents.GroupBy(row => row.DispositionId)
            .ToDictionary(group => group.Key, group => group.ToList());

        var jobs = await config.TraceabilityJobs.AsNoTracking().ToDictionaryAsync(row => row.Id, ct);
        var parsedRecords = records.Select(row => new ParsedRecord(row, ParseValues(row.ValuesJson))).ToList();
        var parsedManual = manualRecords.Select(row => new ParsedManualRecord(row, ParseValues(row.ValuesJson))).ToList();
        var valuesByRecord = parsedRecords.ToDictionary(row => row.Record.Id, row => row.Values);

        var tagIds = parsedRecords.SelectMany(row => row.Values.Select(value => value.TagId))
            .Concat(parsedManual.SelectMany(row => row.Values.Select(value => value.TagId)))
            .Concat(records.Select(row => jobs.TryGetValue(row.JobId, out var job) ? job.TriggerTagId : 0).Where(id => id > 0))
            .Concat(inspections.Where(row => row.TagId is not null).Select(row => row.TagId!.Value))
            .Distinct().ToArray();
        var tags = tagIds.Length == 0
            ? new Dictionary<int, TagMeta>()
            : (await config.Tags.AsNoTracking().Where(row => tagIds.Contains(row.Id))
                .Select(row => new { row.Id, row.Name, row.DeviceId, row.Unit }).ToListAsync(ct))
                .ToDictionary(row => row.Id, row => new TagMeta(row.Name, row.DeviceId, row.Unit));
        var deviceIds = tags.Values.Where(row => row.DeviceId is not null).Select(row => row.DeviceId!.Value).Distinct().ToArray();
        var devices = deviceIds.Length == 0
            ? new Dictionary<int, DeviceMeta>()
            : (await config.Devices.AsNoTracking().Where(row => deviceIds.Contains(row.Id))
                .Select(row => new { row.Id, row.Name, row.AreaId }).ToListAsync(ct))
                .ToDictionary(row => row.Id, row => new DeviceMeta(row.Name, row.AreaId));
        var areas = (await config.Areas.AsNoTracking().Select(row => new { row.Id, row.Name }).ToListAsync(ct))
            .ToDictionary(row => row.Id, row => row.Name);
        var areaIds = records.Select(row => row.AreaId)
            .Concat(attempts.Select(row => row.AreaId))
            .Concat(inspections.Select(row => row.AreaId))
            .Concat(manualRecords.Select(row => row.AreaId))
            .Concat(bindingRows.Select(row => row.AreaId))
            .Distinct().ToArray();
        foreach (var areaId in areaIds)
            if (!areas.ContainsKey(areaId) && areaId > 0)
            {
                var area = await config.Areas.AsNoTracking().Where(row => row.Id == areaId)
                    .Select(row => new { row.Id, row.Name }).FirstOrDefaultAsync(ct);
                if (area is not null) areas[areaId] = area.Name;
            }

        var productIds = new List<int>();
        if (binding?.ProductId is int bindingProductId) productIds.Add(bindingProductId);
        productIds.AddRange(inspections.Where(row => row.ProductId is not null).Select(row => row.ProductId!.Value));
        var distinctProductIds = productIds.Distinct().ToArray();
        var products = distinctProductIds.Length == 0
            ? new Dictionary<int, ProductMeta>()
            : (await config.ProductionProducts.AsNoTracking().Where(row => distinctProductIds.Contains(row.Id))
                .Select(row => new { row.Id, row.Name, row.Code }).ToListAsync(ct))
                .ToDictionary(row => row.Id, row => new ProductMeta(row.Name, row.Code ?? ""));
        var standardIds = inspections.Where(row => row.StandardId is not null).Select(row => row.StandardId!.Value).Distinct().ToArray();
        var standards = standardIds.Length == 0
            ? new Dictionary<int, string>()
            : await config.QualityStandards.AsNoTracking().Where(row => standardIds.Contains(row.Id))
                .ToDictionaryAsync(row => row.Id, row => row.Name, ct);
        var defectIds = inspections.Where(row => row.DefectCodeId is not null).Select(row => row.DefectCodeId!.Value).Distinct().ToArray();
        var defects = defectIds.Length == 0
            ? new Dictionary<int, QualityDefectCode>()
            : await config.QualityDefectCodes.AsNoTracking().Where(row => defectIds.Contains(row.Id)).ToDictionaryAsync(row => row.Id, ct);
        var unitIds = inspections.Where(row => row.ProcessUnitId is not null).Select(row => row.ProcessUnitId!.Value).Distinct().ToArray();
        var processUnits = unitIds.Length == 0
            ? new Dictionary<int, string>()
            : await config.ProcessUnits.AsNoTracking().Where(row => unitIds.Contains(row.Id))
                .ToDictionaryAsync(row => row.Id, row => row.Name, ct);
        var standardItemIds = items.Where(row => row.StandardItemId is not null).Select(row => row.StandardItemId!.Value).Distinct().ToArray();
        var standardItemTagIds = standardItemIds.Length == 0
            ? new Dictionary<int, int?>()
            : await config.QualityStandardItems.AsNoTracking().Where(row => standardItemIds.Contains(row.Id))
                .ToDictionaryAsync(row => row.Id, row => (int?)row.TagId, ct);

        // 批次与配方：优先取 SN 绑定上的批次号；没有绑定时只在检验记录给出唯一批次号时关联，不按时间猜测。
        var batchNumber = binding?.BatchNo?.Trim() ?? "";
        var inspectionBatchNumbers = inspections.Where(row => !string.IsNullOrWhiteSpace(row.BatchNo))
            .Select(row => row.BatchNo.Trim()).Distinct().ToList();
        if (batchNumber.Length == 0 && inspectionBatchNumbers.Count == 1) batchNumber = inspectionBatchNumbers[0];
        ProductionBatch? batch = null;
        if (batchNumber.Length > 0)
        {
            var batchQuery = runtime.ProductionBatches.AsNoTracking().Where(row => row.BatchNumber == batchNumber);
            if (visibleAreas is not null)
            {
                var visible = visibleAreas.ToArray();
                batchQuery = batchQuery.Where(row => visible.Contains(row.AreaId));
            }
            batch = await batchQuery.OrderByDescending(row => row.StartedTs).ThenByDescending(row => row.Id).FirstOrDefaultAsync(ct);
        }
        RecipeDownload? recipeDownload = null;
        if (batch?.RecipeDownloadId is int downloadId)
            recipeDownload = await runtime.RecipeDownloads.AsNoTracking().FirstOrDefaultAsync(row => row.Id == downloadId, ct);

        var latestInspectionWithProduct = inspections.LastOrDefault(row => !string.IsNullOrWhiteSpace(row.Product));
        var productId = binding?.ProductId ?? latestInspectionWithProduct?.ProductId;
        var product = productId is int pid ? products.GetValueOrDefault(pid) : null;
        var productModel = product?.Name
            ?? FirstNonEmpty(binding?.Product, latestInspectionWithProduct?.Product, batch?.ProductName, "");
        var productCode = product?.Code ?? "";
        var unitName = batch?.UnitName ?? (binding?.ProcessUnitId is int unitId
            ? (await config.ProcessUnits.AsNoTracking().Where(row => row.Id == unitId).Select(row => row.Name).FirstOrDefaultAsync(ct) ?? "")
            : "");

        var stationLooksVision = parsedRecords.ToDictionary(
            row => row.Record.Id,
            row => IsVisionStation(row.Record.JobName, row.Values));

        var stations = parsedRecords.Select(row =>
        {
            var record = row.Record;
            jobs.TryGetValue(record.JobId, out var job);
            var triggerTagId = job?.TriggerTagId;
            string? deviceName = null;
            if (triggerTagId is int tid && tags.TryGetValue(tid, out var triggerTag)
                && triggerTag.DeviceId is int did && devices.TryGetValue(did, out var device))
                deviceName = device.Name;
            return new TraceabilityStationRecordView(
                record.Id, record.JobId, record.JobName, record.AreaId, AreaName(areas, record.AreaId),
                record.Ts, record.SampledTs, record.Outcome.ToString(), record.RunKind.ToString(),
                record.CycleNo, record.JobRevision, record.Acknowledged, record.Simulated,
                record.OriginalRecordId, null, null, ReworkRound(record, records),
                null,
                deviceName,
                row.Values.Select(value => new TraceabilityParameterView(
                    value.Name, value.TagId, value.Value, value.Unit ?? (tags.TryGetValue(value.TagId, out var tagMeta) ? tagMeta.Unit : null),
                    value.Outcome?.ToString(), value.Ts, value.Quality?.ToString(), value.Simulated ?? record.Simulated,
                    value.SourceTs)).ToList());
        }).ToList();

        // 原始记录与返工/复测记录共用原记录判定，帮 UI 明确展示“原始结果仍保留”。
        var recordById = records.ToDictionary(row => row.Id);
        stations = stations.Select(station =>
        {
            if (station.OriginalRecordId is not long originalId) return station;
            var original = recordById.GetValueOrDefault(originalId);
            return original is null ? station : station with
            {
                OriginalStationName = original.JobName,
                OriginalOutcome = original.Outcome.ToString()
            };
        }).ToList();

        var stationSummaries = records.GroupBy(row => new { row.JobId, row.JobName })
            .OrderBy(group => group.Min(row => row.Ts))
            .Select(group =>
            {
                var ordered = group.OrderBy(row => row.Ts).ThenBy(row => row.Id).ToList();
                var latest = ordered[^1];
                return new TraceabilityStationSummaryView(
                    group.Key.JobId, group.Key.JobName, ordered.Count,
                    ordered.Count(row => row.Outcome == TraceabilityOutcome.Passed),
                    ordered.Count(row => row.Outcome == TraceabilityOutcome.Failed),
                    ordered[0].Ts, latest.Ts, latest.Outcome.ToString(),
                    ordered.Select(row => row.RunKind.ToString()).Distinct().ToList());
            }).ToList();

        var attemptsView = attempts.Select(row => new TraceabilityAttemptView(
            row.Id, row.JobId, row.JobName, row.AreaId, AreaName(areas, row.AreaId), row.DeviceId,
            row.DeviceId is int did && devices.TryGetValue(did, out var dev) ? dev.Name : null,
            row.Sn ?? "", row.RawSn, row.CycleNo, row.Kind.ToString(), row.RetryOfRecordId, row.RecordId,
            row.RetryCount, row.Reason, row.StartedTs, row.ClosedTs, row.Reply, row.Acknowledged,
            row.FailureKind.ToString(), row.Error)).ToList();

        var inspectionViews = inspections.Select(row => BuildInspectionView(
            row, itemsByInspection.GetValueOrDefault(row.Id) ?? [], standardItemTagIds, standards, defects,
            areas, devices, tags, processUnits)).ToList();

        var dispositionsView = dispositions.Select(row => new TraceabilityDispositionView(
            row.Id, row.InspectionId, row.Round, row.Status.ToString(), row.Method.ToString(), row.Owner, row.Basis,
            row.OpenedTs, row.OpenedBy, row.DueTs, row.DecidedTs, row.DecidedBy, row.ClosedTs, row.ClosedBy,
            row.CloseNote, row.RecheckInspectionId,
            eventsByDisposition.GetValueOrDefault(row.Id)?.Select(ev => new TraceabilityDispositionEventView(
                ev.Id, ev.Ts, ev.User, ev.Action, ev.FromStatus.ToString(), ev.ToStatus.ToString(), ev.Basis, ev.Note)).ToList() ?? [])).ToList();

        var manualViews = parsedManual.Select(row => new TraceabilityManualRecordView(
            row.Record.Id, row.Record.OriginalRecordId, row.Record.JobId, row.Record.JobName, row.Record.AreaId,
            AreaName(areas, row.Record.AreaId), row.Record.Sn, row.Record.CycleNo, row.Record.Ts,
            row.Record.Outcome.ToString(), row.Record.Source, row.Record.Reason, row.Record.Operator,
            row.Values.Select(value => new TraceabilityParameterView(
                value.Name, value.TagId, value.Value, value.Unit, value.Outcome?.ToString(), value.Ts,
                value.Quality?.ToString(), value.Simulated ?? false, value.SourceTs)).ToList())).ToList();

        var materialViews = bindingRows.Select(row =>
        {
            var lot = lots.GetValueOrDefault(row.LotId);
            return new TraceabilityMaterialBindingView(
                row.Id, row.LotId, lot?.LotNo ?? "", lot?.MaterialCode ?? "", lot?.MaterialName ?? "",
                lot?.Supplier ?? "", row.Sn, row.AreaId, AreaName(areas, row.AreaId), row.JobId,
                string.IsNullOrWhiteSpace(row.JobName) && row.JobId is int jid && jobs.TryGetValue(jid, out var mJob)
                    ? mJob.Name : row.JobName,
                row.Quantity, row.Unit, row.Operator, row.Source, row.Note, row.BoundTs, row.CreatedBy, row.CreatedTs);
        }).ToList();

        var curves = await BuildCurvesAsync(parsedRecords, tags, curveWindowMs, ct);
        var curvesByRecord = curves.GroupBy(row => row.RecordId).ToDictionary(group => group.Key, group => group.ToList());
        var parametersByRecord = stations.ToDictionary(row => row.Id, row => row.Parameters);
        var testData = stations.Select(station => new TraceabilityTestDataView(
            station.Id, station.JobId, station.StationName, station.Ts, station.Outcome,
            parametersByRecord.GetValueOrDefault(station.Id) ?? [], curvesByRecord.GetValueOrDefault(station.Id) ?? [])).ToList();

        var visionResults = new List<TraceabilityVisionResultView>();
        foreach (var station in stations)
        {
            if (!stationLooksVision.GetValueOrDefault(station.Id)) continue;
            visionResults.Add(new TraceabilityVisionResultView(
                "Capture", station.Id, station.Ts, station.StationName, station.DeviceName, station.Outcome,
                null, station.DeviceName, null, station.Parameters, []));
        }
        visionResults.AddRange(inspectionViews.Select(view => new TraceabilityVisionResultView(
            "Inspection", view.Id, view.Ts, view.AreaName, view.DeviceName, view.Result, view.Inspector,
            view.Instrument, view.Note, [], view.Items)));
        visionResults = visionResults.OrderBy(row => row.Ts).ToList();

        var alarms = await LoadAlarmsAsync(runtime, parsedRecords, jobs, tags, devices, stations, ct);

        var recipes = new List<TraceabilityRecipeView>();
        if (batch is not null)
        {
            recipes.Add(new TraceabilityRecipeView(
                batch.RecipeDownloadId, batch.RecipeId, batch.RecipeName, batch.RecipeVersion,
                batch.RecipeEffective ? "Effective" : batch.Status.ToString(),
                recipeDownload?.RequestedBy ?? "", recipeDownload?.ApprovedBy,
                recipeDownload?.CreatedTs, recipeDownload?.StartedTs ?? batch.RecipeEffectiveTs,
                recipeDownload?.EndedTs ?? batch.EndedTs, recipeDownload?.Written ?? 0,
                recipeDownload?.Message ?? batch.Message ?? "", "Batch"));
        }
        if (recipeDownload is not null && batch?.RecipeDownloadId is not null)
        {
            // 配方下发详情由批次条目承载；保留独立记录便于前端展示下发状态与写入数量。
        }

        var operators = BuildOperators(binding, batch, recipeDownload, materialViews, manualViews,
            inspectionViews, dispositionsView, alarms, attemptsView);

        var reworkRetests = BuildReworkRetests(records, parsedRecords, stationLooksVision, inspectionViews,
            recordById, inspections);

        var eventTimes = records.Select(row => row.Ts)
            .Concat(inspections.Where(row => row.DeletedTs is null).Select(row => row.Ts))
            .Concat(manualRecords.Select(row => row.Ts))
            .Concat(attempts.Select(row => row.StartedTs))
            .Concat(bindingRows.Select(row => row.BoundTs)).ToList();
        long? firstTs = eventTimes.Count == 0 ? null : eventTimes.Min();
        long? lastTs = eventTimes.Count == 0 ? null : eventTimes.Max();

        var deletedInspectionIds = inspections.Where(row => row.DeletedTs is not null).Select(row => row.Id).ToHashSet();
        var activeInspections = inspectionViews.Where(row => !deletedInspectionIds.Contains(row.Id)).ToList();
        var finalResult = ComputeFinalResult(records, activeInspections, dispositions, areas);
        var found = binding is not null || records.Count > 0 || inspections.Count > 0 || manualRecords.Count > 0
            || bindingRows.Count > 0 || attempts.Count > 0;
        var summary = new TraceabilityOverviewSummaryView(
            finalResult,
            stationSummaries.Count,
            records.Count,
            records.Count(row => row.Outcome == TraceabilityOutcome.Passed),
            records.Count(row => row.Outcome == TraceabilityOutcome.Failed),
            records.Count(row => row.RunKind == TraceabilityRunKind.Rework),
            records.Count(row => row.RunKind == TraceabilityRunKind.Retest),
            bindingRows.Select(row => row.LotId).Distinct().Count(),
            inspectionViews.Count,
            inspectionViews.Count(row => row.RecheckOfId is not null),
            alarms.Count,
            operators.Count,
            curves.Count,
            firstTs,
            lastTs,
            records.Any(row => row.RunKind == TraceabilityRunKind.Rework),
            records.Any(row => row.RunKind == TraceabilityRunKind.Retest));

        return new TraceabilityProductOverview(
            value,
            found,
            new TraceabilityProductIdentityView(
                value, productModel, productCode, productId,
                binding?.Source ?? (inspections.Count > 0 ? inspections[0].MatchSource.ToString() : "None"),
                binding?.BatchNo ?? batchNumber, batchNumber.Length > 0 ? "Bound" : "Unbound"),
            batch is null ? null : new TraceabilityBatchView(
                batch.BatchNumber, batch.ProductName, batch.UnitName, batch.RecipeId, batch.RecipeName,
                batch.RecipeVersion, batch.Status.ToString(), batch.RecipeEffective, batch.RecipeEffectiveTs,
                batch.StartedTs, batch.EndedTs, batch.StartedBy, batch.RecipeDownloadId,
                batch.GoodCount, batch.ScrapCount, batch.ReworkCount, batch.PendingInspectionCount,
                batch.QuantityReconciled, batch.Message),
            summary,
            materialViews,
            stations,
            stationSummaries,
            attemptsView,
            inspectionViews,
            visionResults,
            testData,
            operators,
            recipes,
            alarms,
            reworkRetests,
            manualViews,
            dispositionsView);
    }

    public async Task<TraceabilityMaterialLotPage> ListLotsAsync(
        string? search, IReadOnlyCollection<int>? visibleAreas, int page, int pageSize, CancellationToken ct)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        await using var config = await configFactory.CreateDbContextAsync(ct);
        var query = runtime.TraceabilityMaterialLots.AsNoTracking();
        if (visibleAreas is not null)
        {
            var visible = visibleAreas.ToArray();
            query = query.Where(row => visible.Contains(row.AreaId));
        }
        var keyword = search?.Trim() ?? "";
        if (keyword.Length > 0)
            query = query.Where(row => row.LotNo.Contains(keyword) || row.MaterialCode.Contains(keyword)
                || row.MaterialName.Contains(keyword) || row.Supplier.Contains(keyword));
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(row => row.UpdatedTs).ThenByDescending(row => row.Id)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        var lotIds = rows.Select(row => row.Id).ToArray();
        var bindingQuery = lotIds.Length == 0
            ? []
            : await runtime.TraceabilityMaterialBindings.AsNoTracking().Where(row => lotIds.Contains(row.LotId))
                .Select(row => new { row.LotId, row.Sn, row.BoundTs, row.AreaId }).ToListAsync(ct);
        if (visibleAreas is not null)
        {
            var visible = visibleAreas.ToArray();
            bindingQuery = bindingQuery.Where(row => visible.Contains(row.AreaId)).ToList();
        }
        var stats = bindingQuery.GroupBy(row => row.LotId).ToDictionary(
            group => group.Key,
            group => new { Count = group.Select(row => row.Sn).Distinct().Count(), LastTs = group.Max(row => row.BoundTs) });
        var areaIds = rows.Select(row => row.AreaId).Distinct().ToArray();
        var areas = areaIds.Length == 0
            ? new Dictionary<int, string>()
            : await config.Areas.AsNoTracking().Where(row => areaIds.Contains(row.Id)).ToDictionaryAsync(row => row.Id, row => row.Name, ct);
        var items = rows.Select(row =>
        {
            var stat = stats.GetValueOrDefault(row.Id);
            return View(row, AreaName(areas, row.AreaId), stat?.Count ?? 0, stat?.LastTs);
        }).ToList();
        return new TraceabilityMaterialLotPage(items, total, page, pageSize);
    }

    public async Task<TraceabilityLotAffectedProductsView?> GetLotAffectedProductsAsync(
        string lotNo, IReadOnlyCollection<int>? visibleAreas, int page, int pageSize, CancellationToken ct)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var normalizedLotNo = lotNo.Trim();
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        await using var config = await configFactory.CreateDbContextAsync(ct);
        var lot = await runtime.TraceabilityMaterialLots.AsNoTracking().FirstOrDefaultAsync(row => row.LotNo == normalizedLotNo, ct);
        if (lot is null || !AreaVisible(lot.AreaId, visibleAreas)) return null;

        var bindingQuery = runtime.TraceabilityMaterialBindings.AsNoTracking().Where(row => row.LotId == lot.Id);
        if (visibleAreas is not null)
        {
            var visible = visibleAreas.ToArray();
            bindingQuery = bindingQuery.Where(row => visible.Contains(row.AreaId));
        }
        var total = await bindingQuery.Select(row => row.Sn).Distinct().CountAsync(ct);
        var pageRows = await bindingQuery.GroupBy(row => row.Sn)
            .Select(group => new
            {
                Sn = group.Key, Count = group.Count(),
                FirstTs = group.Min(row => row.BoundTs), LastTs = group.Max(row => row.BoundTs)
            })
            .OrderByDescending(row => row.LastTs).ThenBy(row => row.Sn)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        var sns = pageRows.Select(row => row.Sn).ToArray();
        var bindings = sns.Length == 0
            ? []
            : await bindingQuery.Where(row => sns.Contains(row.Sn)).OrderBy(row => row.BoundTs).ToListAsync(ct);
        var recordsQuery = runtime.TraceabilityRecords.AsNoTracking().Where(row => sns.Contains(row.Sn));
        var inspectionQuery = runtime.QualityInspections.AsNoTracking().Where(row => sns.Contains(row.Sn) && row.DeletedTs == null);
        if (visibleAreas is not null)
        {
            var visible = visibleAreas.ToArray();
            recordsQuery = recordsQuery.Where(row => visible.Contains(row.AreaId));
            inspectionQuery = inspectionQuery.Where(row => visible.Contains(row.AreaId));
        }
        var records = await recordsQuery.OrderBy(row => row.Ts).ThenBy(row => row.Id).ToListAsync(ct);
        var inspections = await inspectionQuery.OrderBy(row => row.Ts).ThenBy(row => row.Id).ToListAsync(ct);
        var snBindings = sns.Length == 0
            ? []
            : await runtime.QualitySnBindings.AsNoTracking().Where(row => sns.Contains(row.Sn))
                .OrderByDescending(row => row.Active).ThenByDescending(row => row.UpdatedTs).ToListAsync(ct);
        var snBindingBySn = snBindings.GroupBy(row => row.Sn).ToDictionary(group => group.Key, group => group.First());
        var productIds = snBindings.Where(row => row.ProductId is not null).Select(row => row.ProductId!.Value)
            .Concat(inspections.Where(row => row.ProductId is not null).Select(row => row.ProductId!.Value)).Distinct().ToArray();
        var products = productIds.Length == 0
            ? new Dictionary<int, ProductMeta>()
            : (await config.ProductionProducts.AsNoTracking().Where(row => productIds.Contains(row.Id))
                .Select(row => new { row.Id, row.Name, row.Code }).ToListAsync(ct))
                .ToDictionary(row => row.Id, row => new ProductMeta(row.Name, row.Code ?? ""));
        var lotAreaIds = new[] { lot.AreaId }.Concat(bindings.Select(row => row.AreaId)).Distinct().ToArray();
        var areas = await config.Areas.AsNoTracking().Where(row => lotAreaIds.Contains(row.Id))
            .ToDictionaryAsync(row => row.Id, row => row.Name, ct);
        var recordsBySn = records.GroupBy(row => row.Sn).ToDictionary(group => group.Key, group => group.ToList());
        var inspectionsBySn = inspections.GroupBy(row => row.Sn).ToDictionary(group => group.Key, group => group.ToList());
        var bindingsBySn = bindings.GroupBy(row => row.Sn).ToDictionary(group => group.Key, group => group.ToList());

        var items = pageRows.Select(row =>
        {
            var snRecords = recordsBySn.GetValueOrDefault(row.Sn) ?? [];
            var snInspections = inspectionsBySn.GetValueOrDefault(row.Sn) ?? [];
            var bindingRow = snBindingBySn.GetValueOrDefault(row.Sn);
            var latestInspection = snInspections.LastOrDefault();
            var product = bindingRow?.ProductId is int bindingPid ? products.GetValueOrDefault(bindingPid)
                : latestInspection?.ProductId is int inspectionPid ? products.GetValueOrDefault(inspectionPid) : null;
            var latestRecord = snRecords.LastOrDefault();
            var latestResult = latestRecord is null && latestInspection is null ? "Unknown"
                : latestInspection is not null && (latestRecord is null || latestInspection.Ts >= latestRecord.Ts)
                    ? MapQualityResult(latestInspection.Result)
                    : latestRecord!.Outcome.ToString();
            var stationNames = snRecords.Select(record => record.JobName).Distinct().ToList();
            return new TraceabilityLotAffectedProductView(
                row.Sn,
                product?.Name ?? FirstNonEmpty(bindingRow?.Product, latestInspection?.Product, ""),
                product?.Code ?? "",
                bindingRow?.BatchNo ?? latestInspection?.BatchNo ?? "",
                row.Count, row.FirstTs, row.LastTs,
                bindingsBySn.GetValueOrDefault(row.Sn)?.Select(binding => new TraceabilityLotBindingSummaryView(
                    binding.Id, binding.AreaId, AreaName(areas, binding.AreaId), binding.JobId, binding.JobName,
                    binding.Quantity, binding.Unit, binding.Operator, binding.BoundTs)).ToList() ?? [],
                stationNames, snRecords.Count, snRecords.Count(record => record.Outcome == TraceabilityOutcome.Failed),
                snInspections.Count, latestResult,
                snRecords.Any(record => record.RunKind != TraceabilityRunKind.Normal) || snInspections.Any(row => row.RecheckOfId is not null),
                snRecords.Any(record => record.Outcome == TraceabilityOutcome.Failed)
                    || snInspections.Any(inspection => inspection.Result is QualityResult.Failed or QualityResult.Scrap or QualityResult.Rework));
        }).ToList();

        var lotLastBoundTs = bindings.Count == 0 ? (long?)null : bindings.Max(row => row.BoundTs);
        return new TraceabilityLotAffectedProductsView(
            View(lot, AreaName(areas, lot.AreaId), total, lotLastBoundTs),
            total, page, pageSize, items);
    }

    public async Task<TraceabilityMaterialBindOutcome> BindMaterialLotAsync(
        TraceabilityMaterialBindInput input, Func<int, bool> canControlArea, CancellationToken ct)
    {
        var lotNo = input.LotNo.Trim();
        var sn = TraceabilityCapture.NormalizeTextSn(input.Sn.Trim()).Normalized;
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        await using var config = await configFactory.CreateDbContextAsync(ct);

        TraceabilityJob? job = null;
        if (input.JobId is int jobId)
        {
            job = await config.TraceabilityJobs.AsNoTracking().FirstOrDefaultAsync(row => row.Id == jobId, ct);
            if (job is null) return new TraceabilityMaterialBindOutcome("jobMissing", null);
        }
        var lot = await runtime.TraceabilityMaterialLots.FirstOrDefaultAsync(row => row.LotNo == lotNo, ct);
        if (lot is not null && !canControlArea(lot.AreaId))
            return new TraceabilityMaterialBindOutcome("forbidden", null);
        if (lot is null)
        {
            lot = new TraceabilityMaterialLot
            {
                AreaId = input.AreaId, LotNo = lotNo,
                MaterialCode = Clean(input.MaterialCode, 100), MaterialName = Clean(input.MaterialName, 200),
                Supplier = Clean(input.Supplier, 200), CreatedBy = Clean(input.CreatedBy, 100),
                CreatedTs = now, UpdatedTs = now
            };
            runtime.TraceabilityMaterialLots.Add(lot);
            await runtime.SaveChangesAsync(ct);
        }
        else
        {
            var changed = false;
            if (!string.IsNullOrWhiteSpace(input.MaterialCode) && lot.MaterialCode != input.MaterialCode.Trim())
            { lot.MaterialCode = Clean(input.MaterialCode, 100); changed = true; }
            if (!string.IsNullOrWhiteSpace(input.MaterialName) && lot.MaterialName != input.MaterialName.Trim())
            { lot.MaterialName = Clean(input.MaterialName, 200); changed = true; }
            if (!string.IsNullOrWhiteSpace(input.Supplier) && lot.Supplier != input.Supplier.Trim())
            { lot.Supplier = Clean(input.Supplier, 200); changed = true; }
            if (changed) { lot.UpdatedTs = now; await runtime.SaveChangesAsync(ct); }
        }

        var binding = new TraceabilityMaterialBinding
        {
            LotId = lot.Id, Sn = sn, AreaId = input.AreaId, JobId = input.JobId,
            JobName = job?.Name ?? Clean(input.StationName, 100),
            Quantity = input.Quantity, Unit = Clean(input.Unit, 20),
            Operator = Clean(string.IsNullOrWhiteSpace(input.Operator) ? input.CreatedBy : input.Operator, 100),
            Source = Clean(string.IsNullOrWhiteSpace(input.Source) ? "Manual" : input.Source, 20),
            Note = Clean(input.Note, 500), BoundTs = input.BoundTs ?? now,
            CreatedBy = Clean(input.CreatedBy, 100), CreatedTs = now
        };
        runtime.TraceabilityMaterialBindings.Add(binding);
        await runtime.SaveChangesAsync(ct);
        var areaName = await config.Areas.AsNoTracking().Where(row => row.Id == input.AreaId)
            .Select(row => row.Name).FirstOrDefaultAsync(ct) ?? "";
        return new TraceabilityMaterialBindOutcome("ok", new TraceabilityMaterialBindingView(
            binding.Id, lot.Id, lot.LotNo, lot.MaterialCode, lot.MaterialName, lot.Supplier,
            binding.Sn, binding.AreaId, areaName, binding.JobId, binding.JobName, binding.Quantity,
            binding.Unit, binding.Operator, binding.Source, binding.Note, binding.BoundTs,
            binding.CreatedBy, binding.CreatedTs));
    }

    private async Task<List<TraceabilityCurveView>> BuildCurvesAsync(
        IReadOnlyList<ParsedRecord> parsedRecords, IReadOnlyDictionary<int, TagMeta> tags,
        long curveWindowMs, CancellationToken ct)
    {
        var curves = new List<TraceabilityCurveView>();
        foreach (var parsed in parsedRecords)
        {
            var record = parsed.Record;
            if (parsed.Values.Count == 0) continue;
            var from = Math.Max(0, record.Ts - curveWindowMs);
            var to = record.Ts + 10_000;
            var tagIds = parsed.Values.Select(value => value.TagId).Distinct().ToArray();
            var samples = new List<Scada.Core.Models.HistoryValue>();
            if (history is not null)
            {
                try
                {
                    await foreach (var sample in history.ReadAsync(tagIds, from, to, HistoryResolution.Raw, ct))
                        samples.Add(sample);
                }
                catch (OperationCanceledException) { throw; }
                catch { samples.Clear(); }
            }
            var samplesByTag = samples.GroupBy(row => row.TagId)
                .ToDictionary(group => group.Key, group => group.OrderBy(row => row.Ts).ToList());
            foreach (var value in parsed.Values)
            {
                var source = samplesByTag.TryGetValue(value.TagId, out var tagSamples) ? tagSamples : [];
                var points = source.Where(sample => sample.Quality == TagQuality.Good)
                    .Select(sample => new TraceabilityCurvePoint(sample.Ts, sample.Value)).ToList();
                var fromHistory = points.Count > 0;
                if (!fromHistory && double.IsFinite(value.Value))
                    points.Add(new TraceabilityCurvePoint(value.Ts ?? record.Ts, value.Value));
                points = Downsample(points, MaxCurvePoints);
                if (points.Count == 0) continue;
                var min = points.Min(point => point.Value);
                var max = points.Max(point => point.Value);
                var avg = points.Average(point => point.Value);
                curves.Add(new TraceabilityCurveView(
                    record.Id, record.JobName, record.Ts, value.Name, value.TagId,
                    value.Unit ?? (tags.TryGetValue(value.TagId, out var tag) ? tag.Unit : null),
                    from, to, value.Value, value.Ts ?? record.Ts, min, max, avg, points.Count,
                    fromHistory ? "History" : "Capture", points));
            }
        }
        return curves;
    }

    private async Task<List<TraceabilityAlarmView>> LoadAlarmsAsync(
        RuntimeDbContext runtime, IReadOnlyList<ParsedRecord> parsedRecords,
        IReadOnlyDictionary<int, TraceabilityJob> jobs, IReadOnlyDictionary<int, TagMeta> tags,
        IReadOnlyDictionary<int, DeviceMeta> devices, IReadOnlyList<TraceabilityStationRecordView> stations,
        CancellationToken ct)
    {
        if (parsedRecords.Count == 0) return [];
        var minTs = parsedRecords.Min(row => row.Record.Ts);
        var maxTs = parsedRecords.Max(row => row.Record.Ts);
        var from = minTs - AlarmWindowMs;
        var to = maxTs + AlarmWindowMs;
        var valueTagIds = parsedRecords.SelectMany(row => row.Values.Select(value => value.TagId)).Distinct().ToArray();
        var triggerTagIds = parsedRecords.Select(row => jobs.TryGetValue(row.Record.JobId, out var job) ? job.TriggerTagId : 0)
            .Where(id => id > 0).Distinct().ToArray();
        var alarmTagIds = valueTagIds.Concat(triggerTagIds).Distinct().ToArray();
        var deviceIds = tags.Values.Where(row => row.DeviceId is not null).Select(row => row.DeviceId!.Value).Distinct().ToArray();
        var rows = new List<AlarmEvent>();
        if (alarmTagIds.Length > 0)
        {
            rows.AddRange(await runtime.AlarmEvents.AsNoTracking()
                .Where(row => row.TagId != null && alarmTagIds.Contains(row.TagId.Value) && row.StartTs >= from && row.StartTs <= to)
                .OrderBy(row => row.StartTs).ThenBy(row => row.Id).Take(MaxAlarmRows).ToListAsync(ct));
        }
        if (deviceIds.Length > 0)
        {
            rows.AddRange(await runtime.AlarmEvents.AsNoTracking()
                .Where(row => row.DeviceId != null && deviceIds.Contains(row.DeviceId.Value) && row.StartTs >= from && row.StartTs <= to)
                .OrderBy(row => row.StartTs).ThenBy(row => row.Id).Take(MaxAlarmRows).ToListAsync(ct));
        }
        var distinct = rows.GroupBy(row => row.Id).Select(group => group.First())
            .OrderBy(row => row.StartTs).ThenBy(row => row.Id).Take(MaxAlarmRows).ToList();
        var stationByRecord = stations.ToDictionary(row => row.Id, row => row.StationName);
        var recordTagSets = parsedRecords.ToDictionary(row => row.Record.Id, row => row.Values.Select(value => value.TagId).ToHashSet());
        return distinct.Select(alarm =>
        {
            long? relatedRecordId = null;
            var bestDelta = long.MaxValue;
            if (alarm.TagId is int tagId)
            {
                foreach (var parsed in parsedRecords)
                {
                    if (!recordTagSets[parsed.Record.Id].Contains(tagId)) continue;
                    var delta = Math.Abs(parsed.Record.Ts - alarm.StartTs);
                    if (delta >= bestDelta) continue;
                    bestDelta = delta;
                    relatedRecordId = parsed.Record.Id;
                }
            }
            if (relatedRecordId is null)
            {
                foreach (var parsed in parsedRecords)
                {
                    if (!jobs.TryGetValue(parsed.Record.JobId, out var job)) continue;
                    if (job.TriggerTagId != alarm.TagId && (alarm.DeviceId is null
                        || !tags.TryGetValue(job.TriggerTagId, out var triggerTag)
                        || triggerTag.DeviceId != alarm.DeviceId)) continue;
                    var delta = Math.Abs(parsed.Record.Ts - alarm.StartTs);
                    if (delta >= bestDelta) continue;
                    bestDelta = delta;
                    relatedRecordId = parsed.Record.Id;
                }
            }
            var tag = alarm.TagId is int tid ? tags.GetValueOrDefault(tid) : null;
            var device = alarm.DeviceId is int did ? devices.GetValueOrDefault(did) : null;
            return new TraceabilityAlarmView(
                alarm.Id, alarm.StartTs, alarm.EndTs, alarm.TagId, tag?.Name, alarm.DeviceId, device?.Name,
                alarm.Message, alarm.Level.ToString(), alarm.Category.ToString(), alarm.Consequence.ToString(),
                AlarmStates.Of(alarm), alarm.Value, alarm.AckUser, alarm.AckTs, alarm.AckTs is not null,
                alarm.FirstOut, alarm.FirstUp, alarm.Simulated, relatedRecordId,
                relatedRecordId is long rid ? stationByRecord.GetValueOrDefault(rid) : null);
        }).ToList();
    }

    private static List<TraceabilityOperatorView> BuildOperators(
        QualitySnBinding? binding, ProductionBatch? batch, RecipeDownload? recipeDownload,
        IReadOnlyList<TraceabilityMaterialBindingView> materials,
        IReadOnlyList<TraceabilityManualRecordView> manualRecords,
        IReadOnlyList<TraceabilityInspectionView> inspections,
        IReadOnlyList<TraceabilityDispositionView> dispositions,
        IReadOnlyList<TraceabilityAlarmView> alarms,
        IReadOnlyList<TraceabilityAttemptView> attempts)
    {
        var entries = new Dictionary<string, OperatorAccumulator>(StringComparer.OrdinalIgnoreCase);
        void Add(string? name, string role, string source, long? ts)
        {
            var cleaned = name?.Trim() ?? "";
            if (cleaned.Length == 0 || cleaned.Equals("system", StringComparison.OrdinalIgnoreCase)) return;
            if (!entries.TryGetValue(cleaned, out var item))
            {
                item = new OperatorAccumulator(cleaned);
                entries[cleaned] = item;
            }
            item.Roles.Add(role);
            item.Sources.Add(source);
            item.Events++;
            if (ts is long value)
            {
                item.FirstTs = item.FirstTs is null ? value : Math.Min(item.FirstTs.Value, value);
                item.LastTs = item.LastTs is null ? value : Math.Max(item.LastTs.Value, value);
            }
        }

        if (binding is not null) Add(binding.CreatedBy, "sn-binding", "binding", binding.CreatedTs);
        if (batch is not null) Add(batch.StartedBy, "batch-start", "batch", batch.StartedTs);
        if (recipeDownload is not null)
        {
            Add(recipeDownload.RequestedBy, "recipe-request", "recipe", recipeDownload.CreatedTs);
            Add(recipeDownload.ApprovedBy, "recipe-approve", "recipe", recipeDownload.CreatedTs);
        }
        foreach (var material in materials)
        {
            Add(material.Operator, "material", "material", material.BoundTs);
            Add(material.CreatedBy, "material-record", "material", material.CreatedTs);
        }
        foreach (var manual in manualRecords) Add(manual.Operator, "manual", "manual", manual.Ts);
        foreach (var inspection in inspections)
        {
            Add(inspection.Inspector, "inspection", "inspection", inspection.Ts);
            Add(inspection.CreatedBy, "inspection-create", "inspection", inspection.CreatedTs);
            Add(inspection.UpdatedBy, "inspection-amend", "inspection", inspection.UpdatedTs);
        }
        foreach (var disposition in dispositions)
        {
            Add(disposition.Owner, "disposition-owner", "disposition", disposition.OpenedTs);
            Add(disposition.OpenedBy, "disposition-open", "disposition", disposition.OpenedTs);
            Add(disposition.DecidedBy, "disposition-decide", "disposition", disposition.DecidedTs);
            Add(disposition.ClosedBy, "disposition-close", "disposition", disposition.ClosedTs);
            foreach (var ev in disposition.Events) Add(ev.User, $"disposition-{ev.Action}", "disposition", ev.Ts);
        }
        foreach (var alarm in alarms) Add(alarm.AckUser, "alarm-ack", "alarm", alarm.AckTs);
        return entries.Values
            .OrderBy(item => item.FirstTs ?? long.MaxValue).ThenBy(item => item.Name)
            .Select(item => new TraceabilityOperatorView(
                item.Name, item.Roles.OrderBy(role => role).ToList(), item.Sources.OrderBy(source => source).ToList(),
                item.Events, item.FirstTs, item.LastTs)).ToList();
    }

    private static List<TraceabilityReworkRetestView> BuildReworkRetests(
        IReadOnlyList<TraceabilityRecord> records, IReadOnlyList<ParsedRecord> parsedRecords,
        IReadOnlyDictionary<long, bool> visionByRecord, IReadOnlyList<TraceabilityInspectionView> inspections,
        IReadOnlyDictionary<long, TraceabilityRecord> recordById, IReadOnlyList<QualityInspection> inspectionRows)
    {
        var views = new List<TraceabilityReworkRetestView>();
        var roundsByRoot = new Dictionary<string, int>(StringComparer.Ordinal);
        int NextRound(string root)
        {
            roundsByRoot.TryGetValue(root, out var current);
            roundsByRoot[root] = current + 1;
            return current + 1;
        }
        string RootRecordOf(TraceabilityRecord record)
        {
            var current = record;
            var guard = 0;
            while (current.OriginalRecordId is long originalId && guard++ < 100)
            {
                if (!recordById.TryGetValue(originalId, out var original)) return $"r:{originalId}";
                current = original;
            }
            return $"r:{current.Id}";
        }
        foreach (var record in records.OrderBy(row => row.Ts).ThenBy(row => row.Id))
        {
            if (record.RunKind == TraceabilityRunKind.Normal) continue;
            var root = RootRecordOf(record);
            var original = record.OriginalRecordId is long originalId ? recordById.GetValueOrDefault(originalId) : null;
            views.Add(new TraceabilityReworkRetestView(
                record.RunKind == TraceabilityRunKind.Rework ? "Rework" : "Retest",
                "Capture", record.Id, record.Ts, record.JobName, record.Outcome.ToString(),
                record.OriginalRecordId, original?.Outcome.ToString(), original?.JobName,
                record.CycleNo, NextRound(root), null, null));
        }
        var inspectionById = inspectionRows.ToDictionary(row => row.Id);
        foreach (var inspection in inspections.Where(row => row.RecheckOfId is not null).OrderBy(row => row.Ts).ThenBy(row => row.Id))
        {
            var rootId = inspection.RecheckOfId!.Value;
            var original = inspectionRows.FirstOrDefault(row => row.Id == rootId);
            var guard = 0;
            while (original?.RecheckOfId is int parent && guard++ < 100)
                original = inspectionRows.FirstOrDefault(row => row.Id == parent);
            var root = $"q:{original?.Id ?? rootId}";
            views.Add(new TraceabilityReworkRetestView(
                "Recheck", "Inspection", inspection.Id, inspection.Ts, inspection.AreaName,
                inspection.Result, rootId,
                original is null ? null : MapQualityResult(original.Result), original?.Inspector,
                "", NextRound(root), inspection.Inspector, inspection.Note));
        }
        return views.OrderBy(row => row.Ts).ThenBy(row => row.Source).ThenBy(row => row.Id).ToList();
    }

    private static TraceabilityInspectionView BuildInspectionView(
        QualityInspection row, List<QualityInspectionItem> items, IReadOnlyDictionary<int, int?> standardItemTagIds,
        IReadOnlyDictionary<int, string> standards, IReadOnlyDictionary<int, QualityDefectCode> defects,
        IReadOnlyDictionary<int, string> areas, IReadOnlyDictionary<int, DeviceMeta> devices,
        IReadOnlyDictionary<int, TagMeta> tags, IReadOnlyDictionary<int, string> processUnits)
    {
        var defect = row.DefectCodeId is int defectId ? defects.GetValueOrDefault(defectId) : null;
        var device = row.DeviceId is int did ? devices.GetValueOrDefault(did) : null;
        var tag = row.TagId is int tid ? tags.GetValueOrDefault(tid) : null;
        var itemViews = items.Select(item => new TraceabilityInspectionItemView(
            item.Id, item.StandardItemId,
            item.StandardItemId is int sid ? standardItemTagIds.GetValueOrDefault(sid) : null,
            item.Seq, item.Name, item.Unit, item.Nominal, item.LowerTolerance, item.UpperTolerance,
            item.MeasuredValue, item.Passed, item.Note, item.Instrument, item.RawReading)).ToList();
        return new TraceabilityInspectionView(
            row.Id, row.Ts, row.AreaId, AreaName(areas, row.AreaId), MapQualityResult(row.Result),
            row.Result.ToString(), row.Sn, row.BatchNo, row.Product, row.Inspector, row.Instrument, row.Note,
            row.DefectCodeId, defect?.Code, defect?.Name, defect?.Category, row.ProductId, row.StandardId,
            row.StandardVersion, row.StandardId is int stdId ? standards.GetValueOrDefault(stdId) : null,
            row.RecheckOfId, row.ProcessUnitId,
            row.ProcessUnitId is int uid ? processUnits.GetValueOrDefault(uid) : null,
            row.DeviceId, device?.Name, row.TagId, tag?.Name, row.MatchSource.ToString(),
            row.SnBindingId, row.Version, row.CreatedTs, row.UpdatedTs, row.CreatedBy, row.UpdatedBy,
            row.AmendmentReason, row.DeletedTs, row.DeletedBy, row.DeleteReason, itemViews);
    }

    private static string ComputeFinalResult(
        IReadOnlyList<TraceabilityRecord> records, IReadOnlyList<TraceabilityInspectionView> activeInspections,
        IReadOnlyList<QualityDisposition> dispositions, IReadOnlyDictionary<int, string> areas)
    {
        if (dispositions.Any(row => row.Status is QualityDispositionStatus.Pending
            or QualityDispositionStatus.Rework or QualityDispositionStatus.Recheck)) return "Pending";
        var latestClosed = dispositions.Where(row => row.Status == QualityDispositionStatus.Closed)
            .OrderByDescending(row => row.ClosedTs ?? row.UpdatedTs).FirstOrDefault();
        var latestRecord = records.LastOrDefault(row => !row.Simulated) ?? records.LastOrDefault();
        var latestInspection = activeInspections.LastOrDefault();
        var latestTs = Math.Max(latestRecord?.Ts ?? long.MinValue, latestInspection?.Ts ?? long.MinValue);
        if (latestClosed is not null && (latestClosed.ClosedTs ?? latestClosed.UpdatedTs) >= latestTs)
            return latestClosed.Method == QualityDispositionMethod.Scrap ? "Scrap" : "Passed";
        if (latestRecord is null && latestInspection is null) return "Unknown";
        if (latestInspection is not null && (latestRecord is null || latestInspection.Ts >= latestRecord.Ts))
            return latestInspection.Result;
        return latestRecord!.Outcome switch
        {
            TraceabilityOutcome.Passed => "Passed",
            TraceabilityOutcome.Failed => "Failed",
            TraceabilityOutcome.Unknown => "Unknown",
            _ => "NotEvaluated"
        };
    }

    private static TraceabilityMaterialLotView View(
        TraceabilityMaterialLot row, string areaName, int affectedProducts, long? lastBoundTs) =>
        new(row.Id, row.AreaId, areaName, row.LotNo, row.MaterialCode, row.MaterialName, row.Supplier,
            row.CreatedBy, row.CreatedTs, row.UpdatedTs, affectedProducts, affectedProducts, lastBoundTs);

    private static int? ReworkRound(TraceabilityRecord record, IReadOnlyList<TraceabilityRecord> records)
    {
        if (record.RunKind == TraceabilityRunKind.Normal) return null;
        var count = 0;
        foreach (var candidate in records.OrderBy(row => row.Ts).ThenBy(row => row.Id))
        {
            if (candidate.RunKind == TraceabilityRunKind.Normal) continue;
            if (candidate.Id == record.Id) { count++; break; }
            if (SameRoot(record, candidate, records)) count++;
        }
        return Math.Max(1, count);
    }

    private static bool SameRoot(TraceabilityRecord a, TraceabilityRecord b, IReadOnlyList<TraceabilityRecord> records)
    {
        var byId = records.ToDictionary(row => row.Id);
        long RootOf(TraceabilityRecord row)
        {
            var current = row;
            var guard = 0;
            while (current.OriginalRecordId is long originalId && guard++ < 100)
            {
                if (!byId.TryGetValue(originalId, out var original)) return originalId;
                current = original;
            }
            return current.Id;
        }
        return RootOf(a) == RootOf(b);
    }

    private static bool IsVisionStation(string jobName, IReadOnlyList<TraceabilityValue> values)
    {
        if (ContainsVisionKeyword(jobName)) return true;
        return values.Any(value => ContainsVisionKeyword(value.Name));
    }

    private static bool ContainsVisionKeyword(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        return VisionKeywords.Any(keyword => text.Contains(keyword, StringComparison.OrdinalIgnoreCase));
    }

    private static string MapQualityResult(QualityResult result) => result.ToString();

    private static List<TraceabilityValue> ParseValues(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try { return JsonSerializer.Deserialize<List<TraceabilityValue>>(json, JsonOptions) ?? []; }
        catch (JsonException) { return []; }
    }

    private static List<TraceabilityCurvePoint> Downsample(List<TraceabilityCurvePoint> points, int maxPoints)
    {
        if (points.Count <= maxPoints) return points;
        var result = new List<TraceabilityCurvePoint>(maxPoints);
        var step = (points.Count - 1) / (double)(maxPoints - 1);
        for (var i = 0; i < maxPoints; i++)
            result.Add(points[(int)Math.Round(i * step)]);
        return result;
    }

    private static bool AreaVisible(int areaId, IReadOnlyCollection<int>? visibleAreas) =>
        visibleAreas is null || visibleAreas.Contains(areaId);

    private static string AreaName(IReadOnlyDictionary<int, string> areas, int areaId) =>
        areas.TryGetValue(areaId, out var name) ? name : "";

    private static string FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim() ?? "";

    private static string Clean(string? value, int maxLength)
    {
        var trimmed = value?.Trim() ?? "";
        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
    }

    private sealed record ParsedRecord(TraceabilityRecord Record, IReadOnlyList<TraceabilityValue> Values);
    private sealed record ParsedManualRecord(TraceabilityManualRecord Record, IReadOnlyList<TraceabilityValue> Values);
    private sealed record TagMeta(string Name, int? DeviceId, string? Unit);
    private sealed record DeviceMeta(string Name, int AreaId);
    private sealed record ProductMeta(string Name, string Code);

    private sealed class OperatorAccumulator(string name)
    {
        public string Name { get; } = name;
        public HashSet<string> Roles { get; } = new(StringComparer.Ordinal);
        public HashSet<string> Sources { get; } = new(StringComparer.Ordinal);
        public int Events { get; set; }
        public long? FirstTs { get; set; }
        public long? LastTs { get; set; }
    }
}

public sealed record TraceabilityProductOverview(
    string Sn, bool Found, TraceabilityProductIdentityView Product, TraceabilityBatchView? Batch,
    TraceabilityOverviewSummaryView Summary, IReadOnlyList<TraceabilityMaterialBindingView> MaterialLots,
    IReadOnlyList<TraceabilityStationRecordView> Stations, IReadOnlyList<TraceabilityStationSummaryView> StationSummaries,
    IReadOnlyList<TraceabilityAttemptView> Attempts, IReadOnlyList<TraceabilityInspectionView> Inspections,
    IReadOnlyList<TraceabilityVisionResultView> VisionResults, IReadOnlyList<TraceabilityTestDataView> TestData,
    IReadOnlyList<TraceabilityOperatorView> Operators, IReadOnlyList<TraceabilityRecipeView> Recipes,
    IReadOnlyList<TraceabilityAlarmView> Alarms, IReadOnlyList<TraceabilityReworkRetestView> ReworkRetests,
    IReadOnlyList<TraceabilityManualRecordView> ManualRecords, IReadOnlyList<TraceabilityDispositionView> Dispositions);

public sealed record TraceabilityProductIdentityView(
    string Sn, string ProductModel, string ProductCode, int? ProductId, string SnSource, string BindingBatchNo, string BatchStatus);

public sealed record TraceabilityBatchView(
    string BatchNumber, string ProductName, string UnitName, int RecipeId, string RecipeName, int RecipeVersion,
    string Status, bool RecipeEffective, long? RecipeEffectiveTs, long StartedTs, long? EndedTs, string StartedBy,
    int? RecipeDownloadId, int GoodCount, int ScrapCount, int ReworkCount, int PendingInspectionCount,
    bool QuantityReconciled, string? Message);

public sealed record TraceabilityOverviewSummaryView(
    string FinalResult, int StationCount, int RecordCount, int PassedRecordCount, int FailedRecordCount,
    int ReworkCount, int RetestCount, int MaterialLotCount, int InspectionCount, int RecheckCount,
    int AlarmCount, int OperatorCount, int CurveCount, long? FirstTs, long? LastTs,
    bool HasRework, bool HasRetest);

public sealed record TraceabilityParameterView(
    string Name, int TagId, double Value, string? Unit, string? Outcome, long? Ts, string? Quality,
    bool Simulated, long? SourceTs);

public sealed record TraceabilityStationRecordView(
    long Id, int JobId, string StationName, int AreaId, string AreaName, long Ts, long? SampledTs,
    string Outcome, string RunKind, string CycleNo, long JobRevision, bool Acknowledged, bool Simulated,
    long? OriginalRecordId, string? OriginalStationName, string? OriginalOutcome, int? Round,
    string? Operator, string? DeviceName, IReadOnlyList<TraceabilityParameterView> Parameters);

public sealed record TraceabilityStationSummaryView(
    int JobId, string StationName, int Visits, int Passed, int Failed, long FirstTs, long LastTs,
    string LatestOutcome, IReadOnlyList<string> RunKinds);

public sealed record TraceabilityAttemptView(
    Guid Id, int JobId, string JobName, int AreaId, string AreaName, int? DeviceId, string? DeviceName,
    string Sn, string RawSn, string CycleNo, string Kind, long? RetryOfRecordId, long? RecordId,
    int RetryCount, string Reason, long StartedTs, long? ClosedTs, int Reply, bool Acknowledged,
    string FailureKind, string? Error);

public sealed record TraceabilityInspectionItemView(
    long Id, int? StandardItemId, int? TagId, int Seq, string Name, string Unit, double? Nominal,
    double? LowerTolerance, double? UpperTolerance, double? MeasuredValue, bool Passed, string Note,
    string Instrument, double? RawReading);

public sealed record TraceabilityInspectionView(
    int Id, long Ts, int AreaId, string AreaName, string Result, string RawResult, string Sn, string BatchNo,
    string Product, string Inspector, string Instrument, string Note, int? DefectCodeId, string? DefectCode,
    string? DefectName, string? DefectCategory, int? ProductId, int? StandardId, int? StandardVersion,
    string? StandardName, int? RecheckOfId, int? ProcessUnitId, string? ProcessUnitName, int? DeviceId,
    string? DeviceName, int? TagId, string? TagName, string MatchSource, int? SnBindingId, long Version,
    long CreatedTs, long UpdatedTs, string CreatedBy, string UpdatedBy, string AmendmentReason,
    long? DeletedTs, string? DeletedBy, string? DeleteReason, IReadOnlyList<TraceabilityInspectionItemView> Items);

public sealed record TraceabilityVisionResultView(
    string Source, long SourceId, long Ts, string StationName, string? DeviceName, string Result,
    string? Inspector, string? Instrument, string? Note,
    IReadOnlyList<TraceabilityParameterView> Parameters, IReadOnlyList<TraceabilityInspectionItemView> Items);

public sealed record TraceabilityCurvePoint(long Ts, double Value);

public sealed record TraceabilityCurveView(
    long RecordId, string StationName, long RecordTs, string Name, int TagId, string? Unit,
    long FromTs, long ToTs, double CapturedValue, long CapturedTs, double Min, double Max, double Avg,
    int PointCount, string Source, IReadOnlyList<TraceabilityCurvePoint> Points);

public sealed record TraceabilityTestDataView(
    long RecordId, int JobId, string StationName, long Ts, string Outcome,
    IReadOnlyList<TraceabilityParameterView> Parameters, IReadOnlyList<TraceabilityCurveView> Curves);

public sealed record TraceabilityOperatorView(
    string Name, IReadOnlyList<string> Roles, IReadOnlyList<string> Sources, int EventCount,
    long? FirstTs, long? LastTs);

public sealed record TraceabilityRecipeView(
    int? DownloadId, int RecipeId, string RecipeName, int Version, string Status, string RequestedBy,
    string? ApprovedBy, long? CreatedTs, long? StartedTs, long? EndedTs, int Written, string Message, string Source);

public sealed record TraceabilityAlarmView(
    int Id, long StartTs, long? EndTs, int? TagId, string? TagName, int? DeviceId, string? DeviceName,
    string Message, string Level, string Category, string Consequence, string State, double Value,
    string? AckUser, long? AckTs, bool Acknowledged, bool FirstOut, bool FirstUp, bool Simulated,
    long? RelatedRecordId, string? StationName);

public sealed record TraceabilityReworkRetestView(
    string Type, string Source, long Id, long Ts, string StationName, string Result,
    long? OriginalRecordId, string? OriginalResult, string? OriginalStationName, string CycleNo,
    int Round, string? Operator, string? Note);

public sealed record TraceabilityManualRecordView(
    long Id, long? OriginalRecordId, int JobId, string JobName, int AreaId, string AreaName, string Sn,
    string? CycleNo, long Ts, string Outcome, string Source, string Reason, string Operator,
    IReadOnlyList<TraceabilityParameterView> Parameters);

public sealed record TraceabilityDispositionEventView(
    long Id, long Ts, string User, string Action, string FromStatus, string ToStatus, string Basis, string Note);

public sealed record TraceabilityDispositionView(
    int Id, int InspectionId, int Round, string Status, string Method, string Owner, string Basis,
    long OpenedTs, string OpenedBy, long? DueTs, long? DecidedTs, string DecidedBy, long? ClosedTs,
    string ClosedBy, string CloseNote, int? RecheckInspectionId, IReadOnlyList<TraceabilityDispositionEventView> Events);

public sealed record TraceabilityMaterialLotView(
    int Id, int AreaId, string AreaName, string LotNo, string MaterialCode, string MaterialName,
    string Supplier, string CreatedBy, long CreatedTs, long UpdatedTs, int BindingCount,
    int AffectedProductCount, long? LastBoundTs);

public sealed record TraceabilityMaterialBindingView(
    long Id, int LotId, string LotNo, string MaterialCode, string MaterialName, string Supplier, string Sn,
    int AreaId, string AreaName, int? JobId, string JobName, double? Quantity, string Unit, string Operator,
    string Source, string Note, long BoundTs, string CreatedBy, long CreatedTs);

public sealed record TraceabilityMaterialLotPage(
    IReadOnlyList<TraceabilityMaterialLotView> Items, int Total, int Page, int PageSize);

public sealed record TraceabilityLotBindingSummaryView(
    long Id, int AreaId, string AreaName, int? JobId, string JobName, double? Quantity, string Unit,
    string Operator, long BoundTs);

public sealed record TraceabilityLotAffectedProductView(
    string Sn, string ProductModel, string ProductCode, string BatchNumber, int BindingCount,
    long FirstBoundTs, long LastBoundTs, IReadOnlyList<TraceabilityLotBindingSummaryView> Bindings,
    IReadOnlyList<string> StationNames, int RecordCount, int FailedRecordCount, int InspectionCount,
    string LatestResult, bool HasReworkRetest, bool HasFailure);

public sealed record TraceabilityLotAffectedProductsView(
    TraceabilityMaterialLotView Lot, int Total, int Page, int PageSize,
    IReadOnlyList<TraceabilityLotAffectedProductView> Items);

public sealed record TraceabilityMaterialBindInput(
    string LotNo, string Sn, int AreaId, string? MaterialCode, string? MaterialName, string? Supplier,
    int? JobId, string? StationName, double? Quantity, string? Unit, string? Operator, string? Source,
    string? Note, long? BoundTs, string CreatedBy);

public sealed record TraceabilityMaterialBindOutcome(string Status, TraceabilityMaterialBindingView? Binding);
