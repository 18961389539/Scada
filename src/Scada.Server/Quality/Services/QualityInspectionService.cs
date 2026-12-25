using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Server.Quality.Dtos;
using Scada.Server.Quality.Validators;

namespace Scada.Server.Quality.Services;

public sealed record QualityReferenceCheck(string? Error = null, bool Forbidden = false);

/// <summary>质量检验的业务编排，不依赖 HTTP；REST、MCP、脚本与后台任务均可直接调用。</summary>
public static class QualityInspectionService
{
    public static void AddRevision(RuntimeDbContext runtime, int inspectionId, string user, string reason, string action, object? before, object? after)
    {
        runtime.QualityInspectionRevisions.Add(new QualityInspectionRevision
        {
            InspectionId = inspectionId,
            Ts = ScadaTime.NowMs(),
            User = user,
            Reason = reason,
            Action = action,
            BeforeJson = before is null ? null : JsonSerializer.Serialize(before),
            AfterJson = after is null ? null : JsonSerializer.Serialize(after)
        });
    }

    public static async Task<QualityReferenceCheck> ValidateReferencesAsync(
        ConfigDbContext db, RuntimeDbContext runtime, AccessContext access, QualityInspectionRequest request, CancellationToken ct)
    {
        if (request.Result != QualityResult.Passed && request.DefectCodeId is null)
            return new("非合格记录必须选择缺陷代码");
        if (request.DefectCodeId is int codeId)
        {
            var code = await db.QualityDefectCodes.AsNoTracking().FirstOrDefaultAsync(x => x.Id == codeId, ct);
            if (code is null || !code.Enabled) return new("缺陷代码不存在或已停用");
        }
        if (request.DeviceId is int deviceId)
        {
            var device = await db.Devices.AsNoTracking().FirstOrDefaultAsync(x => x.Id == deviceId, ct);
            if (device is null) return new("关联设备不存在");
            if (device.AreaId != request.AreaId) return new("关联设备不属于所选区域");
        }
        if (request.TagId is int tagId)
        {
            var tag = await db.Tags.AsNoTracking().FirstOrDefaultAsync(x => x.Id == tagId, ct);
            if (tag is null) return new("关联测点不存在");
            if (!access.CanTag(Permission.View, tagId)) return new("无权读取该测点", Forbidden: true);
            if (!access.Model.AreasOfTag(tagId).Contains(request.AreaId))
                return new("关联测点不属于所选区域");
        }
        if (request.ProductId is int productId && !await db.ProductionProducts.AnyAsync(x => x.Id == productId, ct))
            return new("产品不存在");
        if (request.ProcessUnitId is int unitId)
        {
            var unit = await db.ProcessUnits.AsNoTracking().FirstOrDefaultAsync(x => x.Id == unitId, ct);
            if (unit is null) return new("过程单元不存在");
            if (unit.AreaId != request.AreaId) return new("过程单元不属于所选区域");
        }
        if (request.StandardId is int standardId)
        {
            var standard = await db.QualityStandards.AsNoTracking().FirstOrDefaultAsync(x => x.Id == standardId, ct);
            if (standard is null) return new("检验标准不存在");
            if (request.StandardVersion is int version && standard.Version != version)
                return new("检验标准版本不一致");
            if (standard.ProductId != request.ProductId || standard.ProcessUnitId != request.ProcessUnitId)
                return new("检验标准与产品/工序不一致");
            if (standard.Status == QualityStandardStatus.Draft)
                return new("检验标准尚未发布");
            if (standard.Status == QualityStandardStatus.Retired &&
                request.ExpectedVersion is null && request.RecheckOfId is null)
                return new("检验标准已停用");
        }
        if (request.SnBindingId is int bindingId)
        {
            var binding = await runtime.QualitySnBindings.AsNoTracking().FirstOrDefaultAsync(x => x.Id == bindingId, ct);
            if (binding is null || !binding.Active) return new("SN 归属不存在或已停用");
            if (!string.Equals(binding.Sn, request.Sn?.Trim(), StringComparison.Ordinal))
                return new("SN 与归属记录不一致");
            if (binding.AreaId != request.AreaId) return new("SN 归属与区域不一致");
            if (!string.IsNullOrWhiteSpace(binding.BatchNo) && !string.Equals(binding.BatchNo, request.BatchNo?.Trim(), StringComparison.Ordinal))
                return new("批次与 SN 归属不一致");
            if (!string.IsNullOrWhiteSpace(binding.Product) && !string.Equals(binding.Product, request.Product?.Trim(), StringComparison.Ordinal))
                return new("产品与 SN 归属不一致");
        }
        return new();
    }

    // 合格结论必须建立在“有适用标准时必检项全部实测”之上；非合格记录允许缺项，避免现场无法测量时被迫造假。
    public static async Task<string?> ValidateStandardItemsAsync(
        ConfigDbContext db, int? standardId, int? productId, int? processUnitId, QualityResult result,
        IReadOnlyList<QualityInspectionItem> rows, CancellationToken ct)
    {
        if (result != QualityResult.Passed) return null;
        QualityStandard? standard = null;
        if (standardId is int id)
        {
            standard = await db.QualityStandards.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        }
        else if (productId is int product && processUnitId is int unit)
        {
            standard = await db.QualityStandards.AsNoTracking()
                .Where(x => x.ProductId == product && x.ProcessUnitId == unit &&
                    x.Status == QualityStandardStatus.Active)
                .OrderByDescending(x => x.Version).FirstOrDefaultAsync(ct);
        }
        if (standard is null) return null;

        var rowItemIds = rows.Where(x => x.StandardItemId != null)
            .Select(x => x.StandardItemId!.Value).ToArray();
        if (rowItemIds.Length > 0)
        {
            var sources = await db.QualityStandardItems.AsNoTracking()
                .Where(x => rowItemIds.Contains(x.Id))
                .Select(x => new { x.Id, x.StandardId, x.Name }).ToListAsync(ct);
            var sourceById = sources.ToDictionary(x => x.Id);
            foreach (var row in rows.Where(x => x.StandardItemId != null))
            {
                if (!sourceById.TryGetValue(row.StandardItemId!.Value, out var source))
                    return "检验项目不存在";
                if (source.StandardId != standard.Id)
                    return $"检验项目「{source.Name}」不属于当前标准";
            }
        }

        var required = await db.QualityStandardItems.AsNoTracking()
            .Where(x => x.StandardId == standard.Id && x.Required)
            .OrderBy(x => x.Seq).ToListAsync(ct);
        if (required.Count == 0) return null;
        var measured = rows.Where(x => x.StandardItemId != null && x.MeasuredValue != null)
            .Select(x => x.StandardItemId!.Value).ToHashSet();
        var missing = required.Where(x => !measured.Contains(x.Id)).Select(x => x.Name).ToList();
        return missing.Count == 0 ? null : $"必检项未录入实测值：{string.Join("、", missing)}";
    }

    public static async Task<(List<QualityInspectionItem> Rows, string? Error)> BuildItemsAsync(
        ConfigDbContext db, QualityInspectionRequest request, CancellationToken ct)
    {
        var requestedItems = request.Items ?? [];
        if (requestedItems.Count == 0 && request.StandardId is null) return ([], null);
        var itemIds = requestedItems.Where(x => x.StandardItemId != null)
            .Select(x => x.StandardItemId!.Value).Distinct().ToArray();
        if (itemIds.Length != requestedItems.Count(x => x.StandardItemId != null))
            return ([], "检验项目重复");
        var standardItems = new Dictionary<int, QualityStandardItem>();
        if (request.StandardId is int selectedStandardId)
        {
            standardItems = await db.QualityStandardItems.AsNoTracking()
                .Where(x => x.StandardId == selectedStandardId).ToDictionaryAsync(x => x.Id, ct);
        }
        else if (itemIds.Length > 0)
        {
            standardItems = await db.QualityStandardItems.AsNoTracking()
                .Where(x => itemIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        }
        var rows = new List<QualityInspectionItem>();
        var seq = 0;
        foreach (var item in requestedItems)
        {
            seq++;
            var source = item.StandardItemId is int id ? standardItems.GetValueOrDefault(id) : null;
            if (item.StandardItemId is not null && source is null) return ([], "检验项目不存在");
            if (source is not null && request.StandardId is int standardId && source.StandardId != standardId)
                return ([], "检验项目不属于所选标准");
            var instrument = item.Instrument?.Trim() ?? request.Instrument?.Trim() ?? "";
            if (instrument.Length > 100) return ([], "检验仪器过长（最多 100 个字符）");
            var rawReading = item.RawReading ?? request.RawReading;
            if (rawReading is double rawValue && (double.IsNaN(rawValue) || double.IsInfinity(rawValue)))
                return ([], "原始读数无效");
            var measuredValue = item.MeasuredValue ?? rawReading;
            if (measuredValue is double measured && (double.IsNaN(measured) || double.IsInfinity(measured)))
                return ([], "实测值无效");
            var row = new QualityInspectionItem
            {
                StandardItemId = item.StandardItemId,
                Seq = source?.Seq ?? item.Seq ?? seq,
                Name = source?.Name ?? item.Name?.Trim() ?? "",
                Unit = source?.Unit ?? item.Unit?.Trim() ?? "",
                Nominal = source?.Nominal ?? item.Nominal,
                LowerTolerance = source?.LowerTolerance ?? item.LowerTolerance,
                UpperTolerance = source?.UpperTolerance ?? item.UpperTolerance,
                MeasuredValue = measuredValue,
                RawReading = rawReading,
                Instrument = instrument,
                Note = item.Note?.Trim() ?? ""
            };
            if (row.Name.Length == 0) return ([], "检验项目名称不能为空");
            row.Passed = QualityInspectionRules.EvaluateItem(
                source?.Required ?? false, row.MeasuredValue, row.Nominal, row.LowerTolerance, row.UpperTolerance);
            rows.Add(row);
        }
        if (request.StandardId is int appendStandardId)
        {
            // 可选项目没测也要留下“未测”记录，避免报告里看起来像“通过”。
            var used = rows.Where(x => x.StandardItemId != null)
                .Select(x => x.StandardItemId!.Value).ToHashSet();
            var defaultInstrument = request.Instrument?.Trim() ?? "";
            foreach (var source in standardItems.Values
                         .Where(x => x.StandardId == appendStandardId && !used.Contains(x.Id))
                         .OrderBy(x => x.Seq))
            {
                rows.Add(new QualityInspectionItem
                {
                    StandardItemId = source.Id, Seq = source.Seq, Name = source.Name, Unit = source.Unit,
                    Nominal = source.Nominal, LowerTolerance = source.LowerTolerance,
                    UpperTolerance = source.UpperTolerance, MeasuredValue = null, RawReading = null,
                    Instrument = defaultInstrument, Note = "",
                    Passed = !source.Required
                });
            }
        }
        return (rows, null);
    }

    public static async Task<QualityStandard?> ResolveActiveStandardAsync(
        ConfigDbContext db, int? productId, int? processUnitId, int? requestedStandardId, CancellationToken ct)
    {
        if (requestedStandardId is not null || productId is not int product || processUnitId is not int unit) return null;
        return await db.QualityStandards.AsNoTracking()
            .Where(x => x.ProductId == product && x.ProcessUnitId == unit &&
                x.Status == QualityStandardStatus.Active)
            .OrderByDescending(x => x.Version).FirstOrDefaultAsync(ct);
    }

    public static void Apply(QualityInspection inspection, QualityInspectionRequest request)
    {
        inspection.Sn = request.Sn?.Trim() ?? "";
        inspection.BatchNo = request.BatchNo?.Trim() ?? "";
        inspection.Product = request.Product?.Trim() ?? "";
        inspection.Inspector = request.Inspector?.Trim() ?? "";
        inspection.Instrument = request.Instrument is null ? inspection.Instrument : request.Instrument.Trim();
        inspection.Note = request.Note?.Trim() ?? "";
    }
}
