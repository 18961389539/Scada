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

public static class UpdateQualityInspectionCommand
{
    public static async Task<IResult> ExecuteAsync(int id, QualityInspectionRequest request, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        if (request.Result is null) return EndpointHelpers.BadRequest("请选择检验结果");
        if (request.ExpectedVersion is null) return EndpointHelpers.BadRequest("缺少记录版本号，请刷新后重试");
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var inspection = await runtime.QualityInspections.IgnoreQueryFilters().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (inspection is null) return Results.NotFound();
        if (await EndpointHelpers.RequireAreaAsync(http, inspection.AreaId, Permission.Configure, $"修改质量检验 #{id}") is { } denied)
            return denied;
        if (request.AreaId != inspection.AreaId &&
            await EndpointHelpers.RequireAreaAsync(http, request.AreaId, Permission.Configure, $"移动质量检验 #{id}") is { } deniedMove)
            return deniedMove;
        if (inspection.DeletedTs is not null) return Results.NotFound();
        if (inspection.Version != request.ExpectedVersion.Value)
            return Conflict(inspection.Version);
        if (QualityInspectionRules.RequireReason(request.AmendmentReason) is { } reasonError)
            return EndpointHelpers.BadRequest(reasonError);
        var activeStandard = await QualityInspectionService.ResolveActiveStandardAsync(db, request.ProductId, request.ProcessUnitId, request.StandardId, ct);
        var effectiveRequest = activeStandard is null ? request
            : request with { StandardId = activeStandard.Id, StandardVersion = activeStandard.Version };
        var referenceCheck = await QualityInspectionService.ValidateReferencesAsync(
            db, runtime, await http.GetAccessAsync(), effectiveRequest, ct);
        if (referenceCheck.Forbidden)
            return await Audit.ForbidAsync(http, "质量检验关联测点", referenceCheck.Error ?? "无权读取该测点");
        if (referenceCheck.Error is not null) return EndpointHelpers.BadRequest(referenceCheck.Error);
        var existingItems = await runtime.QualityInspectionItems.AsNoTracking()
            .Where(x => x.InspectionId == id).OrderBy(x => x.Seq).ToListAsync(ct);
        (List<Scada.Core.Entities.QualityInspectionItem> Rows, string? Error) items;
        if (effectiveRequest.Items is null) items = (existingItems, null);
        else items = await QualityInspectionService.BuildItemsAsync(db, effectiveRequest, ct);
        if (items.Error is not null) return EndpointHelpers.BadRequest(items.Error);
        if (await QualityInspectionService.ValidateStandardItemsAsync(db, effectiveRequest.StandardId, effectiveRequest.ProductId,
                effectiveRequest.ProcessUnitId, effectiveRequest.Result!.Value, items.Rows, ct) is { } standardError)
            return EndpointHelpers.BadRequest(standardError);
        if (QualityInspectionRules.HasOutOfToleranceItem(items.Rows) && effectiveRequest.Result!.Value == QualityResult.Passed)
            return EndpointHelpers.BadRequest("存在超差检验项，不能判为合格");
        var before = EndpointHelpers.JsonCopy(inspection);
        QualityInspectionService.Apply(inspection, effectiveRequest);
        inspection.AreaId = effectiveRequest.AreaId; inspection.DeviceId = effectiveRequest.DeviceId; inspection.TagId = effectiveRequest.TagId;
        inspection.Result = effectiveRequest.Result!.Value; inspection.DefectCodeId = effectiveRequest.DefectCodeId;
        inspection.Ts = effectiveRequest.Ts ?? inspection.Ts; inspection.UpdatedTs = ScadaTime.NowMs();
        inspection.UpdatedBy = http.User.GetUserName();
        inspection.AmendmentReason = effectiveRequest.AmendmentReason!.Trim();
        inspection.ProductId = effectiveRequest.ProductId; inspection.ProcessUnitId = effectiveRequest.ProcessUnitId;
        inspection.StandardId = effectiveRequest.StandardId; inspection.StandardVersion = effectiveRequest.StandardVersion;
        inspection.MatchSource = QualityInspectionRules.ParseMatchSource(effectiveRequest.MatchSource);
        inspection.SnBindingId = effectiveRequest.SnBindingId;
        inspection.Version++;
        var validation = QualityValidation.Inspection(inspection);
        if (validation is not null) return EndpointHelpers.BadRequest(validation);
        await using var transaction = await runtime.Database.BeginTransactionAsync(ct);
        try
        {
            if (effectiveRequest.Items is not null)
            {
                var existing = await runtime.QualityInspectionItems.Where(x => x.InspectionId == id).ToListAsync(ct);
                runtime.QualityInspectionItems.RemoveRange(existing);
                foreach (var item in items.Rows) item.InspectionId = id;
                runtime.QualityInspectionItems.AddRange(items.Rows);
            }
            QualityInspectionService.AddRevision(runtime, inspection.Id, inspection.UpdatedBy, inspection.AmendmentReason, "update", before, inspection);
            runtime.OperationLogs.Add(Audit.Change(http, $"修改质量检验：{inspection.Sn}", "QualityInspection", inspection.Id, before, inspection));
            await runtime.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            await transaction.RollbackAsync(ct);
            return Conflict(inspection.Version);
        }
        catch
        {
            await transaction.RollbackAsync(ct);
            throw;
        }
        return Results.Ok((await QualityMapper.ViewManyAsync(db, runtime, [inspection], ct))[0]);
    }

    private static IResult Conflict(long version) =>
        ApiProblem.Conflict("记录已被他人修改，请刷新后重试", null, ApiErrorCodes.VersionConflict,
            ("currentVersion", version),
            ("details", new Dictionary<string, object?> { ["currentVersion"] = version, ["field"] = "version" }));
}
