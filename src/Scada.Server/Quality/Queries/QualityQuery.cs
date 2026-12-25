using Scada.Core.Entities;

namespace Scada.Server.Quality.Queries;

public sealed record QualityFilter(
    string? Search, string? Sn, string? BatchNo, string? Product, QualityResult? Result,
    int? DefectCodeId, int? AreaId, int? DeviceId, int? ProductId, int? ProcessUnitId,
    long From, long To, bool IncludeDeleted = false, QualityDispositionStatus? DispositionStatus = null,
    bool AllTime = false);

public static class QualityQuery
{
    public static IQueryable<QualityInspection> Apply(IQueryable<QualityInspection> query, QualityFilter filter)
    {
        if (!filter.AllTime) query = query.Where(x => x.Ts >= filter.From && x.Ts <= filter.To);
        if (filter.AreaId is int area) query = query.Where(x => x.AreaId == area);
        if (filter.DeviceId is int device) query = query.Where(x => x.DeviceId == device);
        if (filter.Result is QualityResult result) query = query.Where(x => x.Result == result);
        if (filter.DefectCodeId is int defect) query = query.Where(x => x.DefectCodeId == defect);
        if (filter.ProductId is int productId) query = query.Where(x => x.ProductId == productId);
        if (filter.ProcessUnitId is int unitId) query = query.Where(x => x.ProcessUnitId == unitId);
        if (!string.IsNullOrWhiteSpace(filter.Sn)) query = query.Where(x => x.Sn == filter.Sn.Trim());
        if (!string.IsNullOrWhiteSpace(filter.BatchNo)) query = query.Where(x => x.BatchNo == filter.BatchNo.Trim());
        if (!string.IsNullOrWhiteSpace(filter.Product)) query = query.Where(x => x.Product == filter.Product.Trim());
        var keyword = filter.Search?.Trim();
        if (keyword is { Length: > 0 })
            query = query.Where(x => (x.Sn + " " + x.BatchNo + " " + x.Product + " " + x.Inspector + " " + x.Note).Contains(keyword));
        return query;
    }

    public static QualityFilter From(
        string? search, string? sn, string? batchNo, string? product, QualityResult? result, int? defectCodeId,
        int? areaId, int? deviceId, int? productId, int? processUnitId, long? from, long? to,
        bool? includeDeleted, QualityDispositionStatus? dispositionStatus, long now, bool allTime = false)
    {
        var start = from ?? now - 7L * 24 * 3600_000;
        var end = to ?? now;
        return new QualityFilter(search, sn, batchNo, product, result, defectCodeId, areaId, deviceId,
            productId, processUnitId, start, end, includeDeleted == true, dispositionStatus, allTime);
    }
}
