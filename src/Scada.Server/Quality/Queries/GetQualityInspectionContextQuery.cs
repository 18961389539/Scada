using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Server.Auth;
using Scada.Server.Quality.Dtos;
using Scada.Server.Quality.Policies;

namespace Scada.Server.Quality.Queries;

public static class GetQualityInspectionContextQuery
{
    public static async Task<IResult> ExecuteAsync(int id, HttpContext http, IDbContextFactory<ConfigDbContext> factory,
        IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var row = await runtime.QualityInspections.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (row is null) return Results.NotFound();
        if (!QualityAccessPolicy.CanView(await http.GetAccessAsync(), row.AreaId)) return Results.NotFound();
        var unitName = row.ProcessUnitId is int unitId
            ? await db.ProcessUnits.AsNoTracking().Where(x => x.Id == unitId).Select(x => x.Name).FirstOrDefaultAsync(ct)
            : null;
        var defect = row.DefectCodeId is int defectId
            ? await db.QualityDefectCodes.AsNoTracking().SingleOrDefaultAsync(x => x.Id == defectId, ct)
            : null;
        QualityRecipeContextView? recipe = null;
        var binding = await runtime.QualitySnBindings.AsNoTracking()
            .Where(x => x.Sn == row.Sn && x.BatchNo != "").OrderByDescending(x => x.Active).FirstOrDefaultAsync(ct);
        if (binding is not null)
        {
            var batches = await runtime.ProductionBatches.AsNoTracking()
                .Where(x => x.BatchNumber == binding.BatchNo).ToListAsync(ct);
            if (batches.Count == 1)
            {
                var batch = batches[0];
                recipe = new(batch.BatchNumber, batch.RecipeName, batch.RecipeVersion, batch.Status.ToString(),
                    batch.StartedTs, batch.EndedTs);
            }
        }
        var from = row.Ts - 10 * 60_000;
        var to = row.Ts + 10 * 60_000;
        var alarmQuery = runtime.AlarmEvents.AsNoTracking().Where(x => x.StartTs >= from && x.StartTs <= to);
        alarmQuery = row.DeviceId is int deviceId ? alarmQuery.Where(x => x.DeviceId == deviceId)
            : row.TagId is int tagId ? alarmQuery.Where(x => x.TagId == tagId)
            : alarmQuery.Where(x => false);
        var alarms = await alarmQuery.OrderBy(x => x.StartTs).Take(50).ToListAsync(ct);
        return Results.Ok(new QualityInspectionContextView(row.Id, row.Sn, row.Ts, row.ProcessUnitId, unitName,
            defect?.Code, defect?.Name, recipe,
            alarms.Select(a => new QualityAlarmContextView(a.Id, a.Message, a.Level, a.Category.ToString(), a.StartTs, a.EndTs,
                AlarmStates.Of(a))).ToList(),
            row.TagId, from, to));
    }
}
