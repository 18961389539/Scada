using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Data;
using Scada.Server.Quality.Dtos;

namespace Scada.Server.Quality.Mappers;

public static class QualityMapper
{
    public static QualityDefectCodeView View(QualityDefectCode code) =>
        new(code.Id, code.Code, code.Name, code.Category, code.Enabled, code.Description);

    public static QualityRevisionView View(QualityInspectionRevision revision) =>
        new(revision.Id, revision.InspectionId, revision.Ts, revision.User, revision.Reason,
            revision.Action, revision.BeforeJson, revision.AfterJson);

    public static async Task<List<QualityInspectionView>> ViewManyAsync(
        ConfigDbContext db, RuntimeDbContext runtime, IReadOnlyList<QualityInspection> rows, CancellationToken ct)
    {
        if (rows.Count == 0) return [];
        var codeIds = rows.Where(x => x.DefectCodeId != null).Select(x => x.DefectCodeId!.Value).Distinct().ToArray();
        var deviceIds = rows.Where(x => x.DeviceId != null).Select(x => x.DeviceId!.Value).Distinct().ToArray();
        var tagIds = rows.Where(x => x.TagId != null).Select(x => x.TagId!.Value).Distinct().ToArray();
        var productIds = rows.Where(x => x.ProductId != null).Select(x => x.ProductId!.Value).Distinct().ToArray();
        var unitIds = rows.Where(x => x.ProcessUnitId != null).Select(x => x.ProcessUnitId!.Value).Distinct().ToArray();
        var standardIds = rows.Where(x => x.StandardId != null).Select(x => x.StandardId!.Value).Distinct().ToArray();
        var inspectionIds = rows.Select(x => x.Id).ToArray();
        var codes = await db.QualityDefectCodes.AsNoTracking().Where(x => codeIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        var devices = await db.Devices.AsNoTracking().Where(x => deviceIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        var tags = await db.Tags.AsNoTracking().Where(x => tagIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        var products = await db.ProductionProducts.AsNoTracking().Where(x => productIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        var units = await db.ProcessUnits.AsNoTracking().Where(x => unitIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        var standards = await db.QualityStandards.AsNoTracking().Where(x => standardIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        var dispositions = await runtime.QualityDispositions.AsNoTracking()
            .Where(x => inspectionIds.Contains(x.InspectionId)).ToListAsync(ct);
        var dispositionByInspection = dispositions
            .GroupBy(x => x.InspectionId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.Round).First());
        var items = await runtime.QualityInspectionItems.AsNoTracking()
            .Where(x => inspectionIds.Contains(x.InspectionId)).OrderBy(x => x.Seq).ToListAsync(ct);
        var itemsByInspection = items.GroupBy(x => x.InspectionId).ToDictionary(g => g.Key, g => g.ToList());
        var standardItemIds = items.Where(x => x.StandardItemId != null).Select(x => x.StandardItemId!.Value).Distinct().ToArray();
        var standardItems = standardItemIds.Length == 0
            ? new Dictionary<int, QualityStandardItem>()
            : await db.QualityStandardItems.AsNoTracking().Where(x => standardItemIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        return rows.Select(x =>
        {
            var code = x.DefectCodeId is int id ? codes.GetValueOrDefault(id) : null;
            var disposition = dispositionByInspection.GetValueOrDefault(x.Id);
            return new QualityInspectionView(x.Id, x.Sn, x.BatchNo, x.Product, x.AreaId, x.DeviceId, x.TagId,
                x.Result, x.DefectCodeId, code?.Code, code?.Name, code?.Category, x.Inspector, x.Ts, x.Note,
                x.CreatedBy, x.DeviceId is int device ? devices.GetValueOrDefault(device) : null,
                x.TagId is int tag ? tags.GetValueOrDefault(tag) : null,
                x.CreatedTs, x.UpdatedTs, x.UpdatedBy, x.AmendmentReason, x.DeletedTs, x.DeletedBy, x.DeleteReason,
                x.Version, x.RecheckOfId, x.ProductId,
                x.ProductId is int product ? products.GetValueOrDefault(product) : null,
                x.ProcessUnitId, x.ProcessUnitId is int unit ? units.GetValueOrDefault(unit) : null,
                x.StandardId, x.StandardVersion, x.MatchSource.ToString(), x.SnBindingId,
                disposition?.Status, disposition?.Id,
                (itemsByInspection.GetValueOrDefault(x.Id) ?? []).Select(item =>
                {
                    var standardItem = item.StandardItemId is int standardItemId
                        ? standardItems.GetValueOrDefault(standardItemId)
                        : null;
                    return new QualityInspectionItemView(item.Id, item.StandardItemId, standardItem?.TagId,
                        item.Seq, item.Name, item.Unit, item.Nominal, item.LowerTolerance, item.UpperTolerance,
                        item.MeasuredValue, item.Passed, item.Note, standardItem?.Required ?? false,
                        item.MeasuredValue != null, item.Instrument, item.RawReading);
                }).ToList(), x.Instrument, x.StandardId is int standardId ? standards.GetValueOrDefault(standardId) : null);
        }).ToList();
    }
}
