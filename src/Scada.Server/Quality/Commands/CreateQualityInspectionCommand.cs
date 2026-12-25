using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Server.Auth;
using Scada.Server.Endpoints;
using Scada.Server.Quality.Dtos;
using Scada.Server.Quality.Mappers;
using Scada.Server.Quality.Services;
using Scada.Server.Quality.Validators;

namespace Scada.Server.Quality.Commands;

public static class CreateQualityInspectionCommand
{
    public static async Task<IResult> ExecuteAsync(QualityInspectionRequest request, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        if (request.Result is null) return EndpointHelpers.BadRequest("请选择检验结果");
        if (await EndpointHelpers.RequireAreaAsync(http, request.AreaId, Permission.Control, "录入质量检验") is { } denied)
            return denied;
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var activeStandard = await QualityInspectionService.ResolveActiveStandardAsync(db, request.ProductId, request.ProcessUnitId, request.StandardId, ct);
        var effectiveRequest = activeStandard is null ? request
            : request with { StandardId = activeStandard.Id, StandardVersion = activeStandard.Version };
        var referenceCheck = await QualityInspectionService.ValidateReferencesAsync(
            db, runtime, await http.GetAccessAsync(), effectiveRequest, ct);
        if (referenceCheck.Forbidden)
            return await Audit.ForbidAsync(http, "质量检验关联测点", referenceCheck.Error ?? "无权读取该测点");
        if (referenceCheck.Error is not null) return EndpointHelpers.BadRequest(referenceCheck.Error);
        var now = ScadaTime.NowMs();
        var inspection = new QualityInspection
        {
            AreaId = effectiveRequest.AreaId, DeviceId = effectiveRequest.DeviceId, TagId = effectiveRequest.TagId,
            Result = effectiveRequest.Result!.Value, DefectCodeId = effectiveRequest.DefectCodeId, Ts = effectiveRequest.Ts ?? now,
            CreatedTs = now, UpdatedTs = now, CreatedBy = http.User.GetUserName(),
            Version = 1, RecheckOfId = effectiveRequest.RecheckOfId,
            ProductId = effectiveRequest.ProductId, ProcessUnitId = effectiveRequest.ProcessUnitId,
            StandardId = effectiveRequest.StandardId, StandardVersion = effectiveRequest.StandardVersion,
            MatchSource = QualityInspectionRules.ParseMatchSource(effectiveRequest.MatchSource),
            SnBindingId = effectiveRequest.SnBindingId
        };
        QualityInspectionService.Apply(inspection, effectiveRequest);
        var validation = QualityValidation.Inspection(inspection);
        if (validation is not null) return EndpointHelpers.BadRequest(validation);
        var items = await QualityInspectionService.BuildItemsAsync(db, effectiveRequest, ct);
        if (items.Error is not null) return EndpointHelpers.BadRequest(items.Error);
        if (await QualityInspectionService.ValidateStandardItemsAsync(db, effectiveRequest.StandardId, effectiveRequest.ProductId,
                effectiveRequest.ProcessUnitId, inspection.Result, items.Rows, ct) is { } standardError)
            return EndpointHelpers.BadRequest(standardError);
        if (QualityInspectionRules.HasOutOfToleranceItem(items.Rows) && inspection.Result == QualityResult.Passed)
            return EndpointHelpers.BadRequest("存在超差检验项，不能判为合格");
        await using var transaction = await runtime.Database.BeginTransactionAsync(ct);
        try
        {
            runtime.QualityInspections.Add(inspection);
            await runtime.SaveChangesAsync(ct);
            foreach (var item in items.Rows) item.InspectionId = inspection.Id;
            runtime.QualityInspectionItems.AddRange(items.Rows);
            QualityInspectionService.AddRevision(runtime, inspection.Id, inspection.CreatedBy, "", "create", null, inspection);
            runtime.OperationLogs.Add(Audit.Change(http, $"录入质量检验：{inspection.Sn}", "QualityInspection", inspection.Id, null, inspection));
            await runtime.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch
        {
            await transaction.RollbackAsync(ct);
            throw;
        }
        return Results.Created($"/api/quality/inspections/{inspection.Id}",
            (await QualityMapper.ViewManyAsync(db, runtime, [inspection], ct))[0]);
    }
}
