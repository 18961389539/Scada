using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Data;
using Scada.Server.Endpoints;
using Scada.Server.Quality.Dtos;
using Scada.Server.Quality.Mappers;

namespace Scada.Server.Quality.Commands;

public static class QualityDefectCodeCommands
{
    public static async Task<IResult> CreateAsync(QualityDefectCodeRequest request,
        IDbContextFactory<ConfigDbContext> factory, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var now = ScadaTime.NowMs();
        var code = new QualityDefectCode
        {
            Code = request.Code?.Trim() ?? "", Name = request.Name?.Trim() ?? "",
            Category = request.Category?.Trim() ?? "", Enabled = request.Enabled,
            Description = request.Description?.Trim() ?? "", CreatedTs = now, UpdatedTs = now
        };
        var error = QualityValidation.DefectCode(code);
        if (error is not null) return EndpointHelpers.BadRequest(error);
        if (await db.QualityDefectCodes.AnyAsync(x => x.Code == code.Code, ct)) return EndpointHelpers.BadRequest("缺陷代码已存在");
        db.QualityDefectCodes.Add(code);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) { return EndpointHelpers.BadRequest("缺陷代码已存在"); }
        return Results.Created($"/api/quality/defect-codes/{code.Id}", QualityMapper.View(code));
    }

    public static async Task<IResult> UpdateAsync(int id, QualityDefectCodeRequest request,
        IDbContextFactory<ConfigDbContext> factory, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var code = await db.QualityDefectCodes.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (code is null) return Results.NotFound();
        code.Code = request.Code?.Trim() ?? ""; code.Name = request.Name?.Trim() ?? "";
        code.Category = request.Category?.Trim() ?? ""; code.Enabled = request.Enabled;
        code.Description = request.Description?.Trim() ?? ""; code.UpdatedTs = ScadaTime.NowMs();
        var error = QualityValidation.DefectCode(code);
        if (error is not null) return EndpointHelpers.BadRequest(error);
        if (await db.QualityDefectCodes.AnyAsync(x => x.Id != id && x.Code == code.Code, ct))
            return EndpointHelpers.BadRequest("缺陷代码已存在");
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) { return EndpointHelpers.BadRequest("缺陷代码已存在"); }
        return Results.Ok(QualityMapper.View(code));
    }

    public static async Task<IResult> DeleteAsync(int id, IDbContextFactory<ConfigDbContext> factory,
        IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var code = await db.QualityDefectCodes.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (code is null) return Results.NotFound();
        if (await runtime.QualityInspections.AnyAsync(x => x.DefectCodeId == id, ct))
            return EndpointHelpers.BadRequest("该缺陷代码已有检验记录，请停用而不是删除");
        db.QualityDefectCodes.Remove(code);
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }
}
