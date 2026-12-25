using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Data;
using Scada.Engine.Calculations;
using Scada.Server.Quality.Dtos;

namespace Scada.Server.Quality.Services;

// 质量看板的唯一汇总出口：页面、导出和后续下钻都从这里取数，避免多个实现口径漂移。
public static class QualitySummaryBuilder
{
    public static async Task<QualitySummaryView> BuildAsync(
        ConfigDbContext db, RuntimeDbContext runtime, IQueryable<QualityInspection> query,
        IQueryable<QualityInspection> allScopeQuery, long from, long to, TimeZoneInfo zone,
        CancellationToken ct)
    {
        var now = ScadaTime.NowMs();
        var resultCounts = await query.GroupBy(x => x.Result)
            .Select(g => new { Result = g.Key, Count = g.Count() }).ToListAsync(ct);
        var total = resultCounts.Sum(x => x.Count);
        var passed = resultCounts.Where(x => x.Result == QualityResult.Passed).Sum(x => x.Count);
        var failed = resultCounts.Where(x => x.Result == QualityResult.Failed).Sum(x => x.Count);
        var rework = resultCounts.Where(x => x.Result == QualityResult.Rework).Sum(x => x.Count);
        var scrap = resultCounts.Where(x => x.Result == QualityResult.Scrap).Sum(x => x.Count);
        double? Rate(int count) => total > 0 ? count / (double)total : null;

        var points = await query.Select(x => new QualityMetricPoint
        {
            Id = x.Id,
            Ts = x.Ts,
            Result = x.Result,
            RecheckOfId = x.RecheckOfId,
            Sn = x.Sn,
            Product = x.Product,
            ProductId = x.ProductId,
            ProcessUnitId = x.ProcessUnitId,
            DefectCodeId = x.DefectCodeId
        }).ToListAsync(ct);

        var firstPassPoints = points.Where(x => x.RecheckOfId == null).ToList();
        var firstPassPassed = firstPassPoints.Count(x => x.Result == QualityResult.Passed);
        var firstPassTotal = firstPassPoints.Count;
        var firstPassYield = firstPassTotal > 0 ? firstPassPassed / (double)firstPassTotal : (double?)null;

        var byDay = BuildByDay(points, from, to, zone);

        var codes = await db.QualityDefectCodes.AsNoTracking().ToDictionaryAsync(x => x.Id, ct);
        // 缺陷同时给出发生次数与唯一工件数：同一 SN 多次复检失败只算一个受影响工件。
        var defectRows = points.Where(x => x.Result != QualityResult.Passed)
            .GroupBy(x => x.DefectCodeId)
            .Select(g => new
            {
                DefectCodeId = g.Key,
                Count = g.Count(),
                UniqueUnits = g.Select(UnitKey).Distinct().Count()
            })
            .OrderByDescending(g => g.Count).ToList();
        var byDefect = defectRows.Select(g =>
        {
            var code = g.DefectCodeId is int id ? codes.GetValueOrDefault(id) : null;
            return new QualityDefectPoint(g.DefectCodeId, code?.Code ?? "", code?.Name ?? "未分类",
                code?.Category ?? "", g.Count, g.UniqueUnits);
        }).ToList();

        var areas = await db.Areas.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        var areaRows = await query.GroupBy(x => x.AreaId)
            .Select(g => new
            {
                AreaId = g.Key, Total = g.Count(),
                Passed = g.Count(x => x.Result == QualityResult.Passed),
                Failed = g.Count(x => x.Result == QualityResult.Failed)
            })
            .OrderByDescending(g => g.Total).ToListAsync(ct);
        var byArea = areaRows.Select(g => new QualityAreaPoint(g.AreaId,
            areas.GetValueOrDefault(g.AreaId, $"#{g.AreaId}"), g.Total, g.Passed, g.Failed,
            g.Total > 0 ? g.Passed / (double)g.Total : null)).ToList();

        var devices = await db.Devices.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        var deviceRows = await query.Where(x => x.DeviceId != null).GroupBy(x => x.DeviceId!.Value)
            .Select(g => new
            {
                DeviceId = g.Key, Total = g.Count(),
                Passed = g.Count(x => x.Result == QualityResult.Passed),
                Failed = g.Count(x => x.Result == QualityResult.Failed)
            })
            .OrderByDescending(g => g.Total).ToListAsync(ct);
        var byDevice = deviceRows.Select(g => new QualityDevicePoint(g.DeviceId,
            devices.GetValueOrDefault(g.DeviceId, $"#{g.DeviceId}"), g.Total, g.Passed, g.Failed,
            g.Total > 0 ? g.Passed / (double)g.Total : null)).ToList();

        var processUnits = await db.ProcessUnits.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        var unitRows = await query.Where(x => x.ProcessUnitId != null).GroupBy(x => x.ProcessUnitId!.Value)
            .Select(g => new
            {
                ProcessUnitId = g.Key, Total = g.Count(),
                Passed = g.Count(x => x.Result == QualityResult.Passed),
                Failed = g.Count(x => x.Result == QualityResult.Failed)
            })
            .OrderByDescending(g => g.Total).ToListAsync(ct);
        var byProcessUnit = unitRows.Select(g => new QualityProcessUnitPoint(g.ProcessUnitId,
            processUnits.GetValueOrDefault(g.ProcessUnitId, $"#{g.ProcessUnitId}"), g.Total, g.Passed, g.Failed,
            g.Total > 0 ? g.Passed / (double)g.Total : null)).ToList();

        var inspectionIds = points.Select(x => x.Id).ToArray();
        var dispositions = inspectionIds.Length == 0
            ? []
            : await runtime.QualityDispositions.AsNoTracking()
                .Where(x => inspectionIds.Contains(x.InspectionId)).ToListAsync(ct);
        var openDispositions = dispositions.Where(x => x.Status != QualityDispositionStatus.Closed).ToList();
        var pending = openDispositions.Count;
        var overdue = openDispositions.Count(x => x.DueTs != null && x.DueTs < now);

        var allScopeInspectionIds = allScopeQuery.Select(x => x.Id);
        var allOpenQuery = runtime.QualityDispositions.AsNoTracking()
            .Where(x => x.Status != QualityDispositionStatus.Closed &&
                allScopeInspectionIds.Contains(x.InspectionId));
        var openDispositionsAll = await allOpenQuery.CountAsync(ct);
        var overdueDispositionsAll = await allOpenQuery.CountAsync(x => x.DueTs != null && x.DueTs < now, ct);

        var dispositionsByInspection = dispositions
            .GroupBy(x => x.InspectionId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.Round).First());
        var finalPassed = 0;
        var finalFailed = 0;
        var pendingUnits = 0;
        var unitGroups = points.GroupBy(UnitKey).ToList();
        foreach (var unit in unitGroups)
        {
            var latest = unit.OrderBy(x => x.Ts).ThenBy(x => x.Id).Last();
            var disposition = unit.Select(x => dispositionsByInspection.GetValueOrDefault(x.Id))
                .Where(x => x is not null)
                .OrderByDescending(x => x!.Round)
                .FirstOrDefault();
            if (latest.Result == QualityResult.Passed)
            {
                finalPassed++;
            }
            else if (disposition is { Status: QualityDispositionStatus.Closed, Method: QualityDispositionMethod.Scrap })
            {
                finalFailed++;
            }
            else
            {
                // 不合格但处置未结、尚未开单或返工中，都还不能算最终失败，单列待定件数。
                pendingUnits++;
            }
        }
        var finalSettled = finalPassed + finalFailed;
        var finalProductYield = finalSettled > 0 ? finalPassed / (double)finalSettled : (double?)null;

        return new QualitySummaryView(total, passed, failed, rework, scrap,
            Rate(passed), firstPassYield, Rate(passed), Rate(scrap), Rate(rework), Rate(failed + rework + scrap),
            pending, overdue, openDispositionsAll, overdueDispositionsAll,
            firstPassPassed, firstPassTotal,
            finalPassed, finalSettled, finalProductYield, pendingUnits,
            from, to, byDay, byDefect, byArea, byDevice, byProcessUnit,
            ProductionUnits: unitGroups.Count,
            FirstPassFailed: firstPassTotal - firstPassPassed,
            FinalProductFailed: finalFailed);
    }

    private static string UnitKey(QualityMetricPoint x) =>
        $"{(x.ProductId is int productId ? $"id:{productId}" : $"name:{(x.Product ?? "").Trim()}")}|{x.ProcessUnitId?.ToString() ?? ""}|{(string.IsNullOrWhiteSpace(x.Sn) ? $"#{x.Id}" : x.Sn.Trim())}";

    private static List<QualityDayPoint> BuildByDay(
        IEnumerable<QualityMetricPoint> points, long from, long to, TimeZoneInfo zone)
    {
        var groups = points.GroupBy(x => ZoneTime.DayStart(x.Ts, zone))
            .ToDictionary(g => g.Key, g => g.ToList());
        var result = new List<QualityDayPoint>();
        var lastDay = ZoneTime.DayStart(to, zone);
        for (var day = ZoneTime.DayStart(from, zone); day <= lastDay; day = ZoneTime.NextDay(day, zone))
        {
            groups.TryGetValue(day, out var bucket);
            var dayTotal = bucket?.Count ?? 0;
            var dayPassed = bucket?.Count(x => x.Result == QualityResult.Passed) ?? 0;
            var dayFailed = bucket?.Count(x => x.Result == QualityResult.Failed) ?? 0;
            var dayRework = bucket?.Count(x => x.Result == QualityResult.Rework) ?? 0;
            var dayScrap = bucket?.Count(x => x.Result == QualityResult.Scrap) ?? 0;
            var date = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(day), zone)
                .ToString("yyyy-MM-dd");
            result.Add(new QualityDayPoint(date, dayTotal, dayPassed, dayFailed, dayRework, dayScrap,
                dayTotal > 0 ? dayPassed / (double)dayTotal : null, day, ZoneTime.NextDay(day, zone) - 1));
        }
        return result;
    }

    private sealed class QualityMetricPoint
    {
        public int Id { get; set; }
        public long Ts { get; set; }
        public QualityResult Result { get; set; }
        public int? RecheckOfId { get; set; }
        public string Sn { get; set; } = "";
        public string Product { get; set; } = "";
        public int? ProductId { get; set; }
        public int? ProcessUnitId { get; set; }
        public int? DefectCodeId { get; set; }
    }
}
