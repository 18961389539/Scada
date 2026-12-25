using Microsoft.EntityFrameworkCore;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Server.Auth;
using Scada.Server.Endpoints;
using Scada.Server.Quality.Dtos;
using Scada.Server.Quality.Services;
using Scada.Server.Quality.Validators;

namespace Scada.Server.Quality.Commands;

public static class DeleteQualityInspectionCommand
{
    public static Task<IResult> ExecuteAsync(int id, QualityDeleteRequest request, HttpContext http,
        IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        DeleteCoreAsync(id, request.Reason, request.ExpectedVersion, http, runtimeFactory, ct);

    public static Task<IResult> DeleteAsync(int id, string? reason, long? expectedVersion, HttpContext http,
        IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        DeleteCoreAsync(id, reason, expectedVersion, http, runtimeFactory, ct);

    private static async Task<IResult> DeleteCoreAsync(int id, string? reason, long? expectedVersion, HttpContext http,
        IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        if (QualityInspectionRules.RequireReason(reason) is { } reasonError)
            return EndpointHelpers.BadRequest(reasonError);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var inspection = await runtime.QualityInspections.IgnoreQueryFilters().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (inspection is null || inspection.DeletedTs is not null) return Results.NotFound();
        if (expectedVersion is long expected && inspection.Version != expected) return Conflict(inspection.Version);
        if (await EndpointHelpers.RequireAreaAsync(http, inspection.AreaId, Permission.Configure, $"删除质量检验 #{id}") is { } denied)
            return denied;
        var before = EndpointHelpers.JsonCopy(inspection);
        inspection.DeletedTs = ScadaTime.NowMs();
        inspection.DeletedBy = http.User.GetUserName();
        inspection.DeleteReason = reason!.Trim();
        inspection.UpdatedTs = inspection.DeletedTs.Value;
        inspection.UpdatedBy = inspection.DeletedBy;
        inspection.Version++;
        await using var transaction = await runtime.Database.BeginTransactionAsync(ct);
        try
        {
            QualityInspectionService.AddRevision(runtime, inspection.Id, inspection.DeletedBy, inspection.DeleteReason, "delete", before, inspection);
            runtime.OperationLogs.Add(Audit.Change(http, $"删除质量检验：{inspection.Sn}", "QualityInspection", inspection.Id, before, inspection));
            await runtime.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch
        {
            await transaction.RollbackAsync(ct);
            throw;
        }
        return Results.NoContent();
    }

    private static IResult Conflict(long version) =>
        ApiProblem.Conflict("记录已被他人修改，请刷新后重试", null, ApiErrorCodes.VersionConflict,
            ("currentVersion", version),
            ("details", new Dictionary<string, object?> { ["currentVersion"] = version, ["field"] = "version" }));
}
