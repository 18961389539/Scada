using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Data;
using Scada.Engine.Templates;
using Scada.Server.Auth;
using Scada.Server.Services;

namespace Scada.Server.Endpoints;

public sealed record ObjectTemplateSaveRequest(string Name, int Revision, ObjectTemplateDocument Document);
public sealed record ObjectTemplatePublishRequest(int Revision);
public sealed record ObjectBindDeviceRequest(int Version, string Name, int DeviceId, int BaseAddress, string? StartAddress);

public static class ObjectTemplateEndpoints
{
    public static void MapObjectTemplateEndpoints(this IEndpointRouteBuilder app)
    {
        var templates = app.MapGroup("/api/object-templates").RequireAuthorization(AccessPolicies.GlobalConfigure);
        templates.MapGet("/examples/pump", () => Results.Ok(ObjectTemplateExamples.Pump()));
        templates.MapGet("/examples/test-bench", () => Results.Ok(ObjectTemplateExamples.TestBench()));
        templates.MapGet("", async (IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            return Results.Ok(await db.ObjectTemplates.AsNoTracking().OrderBy(x => x.Id).Select(x => new
            { x.Id, x.Name, x.Revision, x.LatestVersion, x.UpdatedTs, x.UpdatedBy, InstanceCount = db.ObjectInstances.Count(i => i.TemplateId == x.Id) }).ToListAsync(ct));
        });
        templates.MapGet("/{id:int}", async (int id, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var row = await db.ObjectTemplates.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (row is null) return Results.NotFound();
            var versions = await db.ObjectTemplateVersions.AsNoTracking().Where(x => x.TemplateId == id).OrderByDescending(x => x.Version)
                .Select(x => new { x.Version, x.CreatedTs, x.CreatedBy }).ToListAsync(ct);
            return Results.Ok(new { row.Id, row.Name, row.Revision, row.LatestVersion, Document = ObjectTemplateCodec.Parse(row.DraftJson), Versions = versions });
        });
        templates.MapGet("/{id:int}/versions/{version:int}", async (int id, int version, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var row = await db.ObjectTemplateVersions.AsNoTracking().FirstOrDefaultAsync(x => x.TemplateId == id && x.Version == version, ct);
            return row is null ? Results.NotFound() : Results.Ok(new { row.Version, Document = ObjectTemplateCodec.Parse(row.DocumentJson) });
        });
        templates.MapPost("/validate", (ObjectTemplateDocument document) =>
        {
            var migration = ObjectTemplateCodec.Migrate(document);
            return Results.Ok(new { errors = ObjectTemplateValidator.Validate(document), schemaVersion = document.SchemaVersion, migration });
        }).MarkReadOnlyQuery();
        templates.MapPost("", async (ObjectTemplateSaveRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, ObjectTemplateCommandService commands, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            return MapSave(await commands.SaveAsync(db, runtime, null, request.Name, request.Document, request.Revision, http.User.GetUserName(), http.User.GetUserId(), ct), created: true);
        }).MarkConfigurationWrite();
        templates.MapPut("/{id:int}", async (int id, ObjectTemplateSaveRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, ObjectTemplateCommandService commands, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            return MapSave(await commands.SaveAsync(db, runtime, id, request.Name, request.Document, request.Revision, http.User.GetUserName(), http.User.GetUserId(), ct));
        }).MarkConfigurationWrite();
        templates.MapPost("/{id:int}/publish", async (int id, ObjectTemplatePublishRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, ObjectTemplateCommandService commands, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var result = await commands.PublishAsync(db, runtime, id, request.Revision, http.User.GetUserName(), http.User.GetUserId(), ct);
            if (result.Success) return Results.Ok(new { result.Template!.Id, result.Template.Revision, result.Template.LatestVersion });
            return MapObjectError(result);
        }).MarkConfigurationWrite();
        templates.MapDelete("/{id:int}", async (int id, int revision, HttpContext http, IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var row = await db.ObjectTemplates.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (row is null) return Results.NotFound();
            if (row.Revision != revision) return Collision();
            if (await db.ObjectInstances.AnyAsync(x => x.TemplateId == id, ct)) return EndpointHelpers.BadRequest("仍有实例使用此模板，请先解除关联");
            db.ObjectTemplates.Remove(row);
            Audit.Enqueue(db, http, $"删除对象模板 {row.Name}", "DeviceObjectTemplate", id, null, null);
            try { await db.SaveChangesAsync(ct); } catch (DbUpdateException) { return Collision(); }
            return Results.NoContent();
        }).MarkConfigurationWrite();
        templates.MapPost("/{id:int}/instantiate/preview", (int id, ObjectBatchRequest request, ObjectTemplateService service, CancellationToken ct) =>
            Run(async () => await service.PreviewCreateAsync(id, request, ct))).MarkReadOnlyQuery();
        templates.MapPost("/{id:int}/instantiate", (int id, ObjectBatchRequest request, HttpContext http, ObjectTemplateService service, ConfigReloader reloader, CancellationToken ct) =>
            Run(async () => { var result = await service.CreateAsync(id, request, http.User.GetUserId(), http.User.GetUserName(), ct); await reloader.ReloadAsync(ct); return result; })).MarkConfigurationWrite();
        templates.MapPost("/{id:int}/bind-device/preview", (int id, ObjectBindDeviceRequest request, ObjectTemplateService service, CancellationToken ct) =>
            Run(async () => await service.PreviewBindDeviceAsync(id, request.Version, new(request.Name, request.DeviceId, request.BaseAddress, request.StartAddress), ct))).Produces<object>(200).MarkReadOnlyQuery();
        templates.MapPost("/{id:int}/bind-device", (int id, ObjectBindDeviceRequest request, HttpContext http, ObjectTemplateService service, ConfigReloader reloader, CancellationToken ct) =>
            Run(async () =>
            {
                var result = await service.CreateAsync(id, new ObjectBatchRequest(request.Version,
                    [new(request.Name, request.DeviceId, request.BaseAddress, request.StartAddress)], ReuseExistingTags: true),
                    http.User.GetUserId(), http.User.GetUserName(), ct);
                await reloader.ReloadAsync(ct);
                return result;
            })).Produces<object>(200).MarkConfigurationWrite();

        var instances = app.MapGroup("/api/object-instances").RequireAuthorization(AccessPolicies.GlobalConfigure);
        instances.MapGet("", async (int? templateId, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            return Results.Ok(await (from i in db.ObjectInstances.AsNoTracking()
                join t in db.ObjectTemplates on i.TemplateId equals t.Id
                join d in db.Devices on i.DeviceId equals d.Id
                where templateId == null || i.TemplateId == templateId
                orderby i.Id
                select new { i.Id, i.Name, i.TemplateId, TemplateName = t.Name, i.AppliedVersion, t.LatestVersion, i.DeviceId, DeviceName = d.Name, i.BaseAddress, i.StartAddress, i.ScreenId, i.Revision, i.UpdatedTs }).ToListAsync(ct));
        });
        instances.MapGet("/{id:int}", async (int id, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var row = await db.ObjectInstances.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            return row is null ? Results.NotFound() : Results.Ok(new { row.Id, row.Name, row.TemplateId, row.AppliedVersion, row.DeviceId, row.BaseAddress, row.StartAddress, row.ScreenId, row.Revision, Baseline = ObjectTemplateJson.Read<ObjectInstanceBaseline>(row.BaselineJson) });
        });
        instances.MapPost("/{id:int}/upgrade/preview", (int id, ObjectUpgradeRequest request, ObjectTemplateService service, CancellationToken ct) => Run(async () => await service.PreviewUpgradeAsync(id, request, ct))).MarkReadOnlyQuery();
        instances.MapPost("/upgrade", (ObjectUpgradeBatchRequest request, HttpContext http, ObjectTemplateService service, ConfigReloader reloader, CancellationToken ct) =>
            Run(async () => { var result = await service.UpgradeAsync(request, http.User.GetUserId(), http.User.GetUserName(), ct); await reloader.ReloadAsync(ct); return result; })).MarkConfigurationWrite();
        instances.MapDelete("/{id:int}", async (int id, int revision, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var row = await db.ObjectInstances.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (row is null) return Results.NotFound();
            if (row.Revision != revision) return Collision();
            db.ObjectInstances.Remove(row);
            Audit.Enqueue(db, http, $"解除对象模板关联 {row.Name}，保留测点、报警及面板", "DeviceObjectInstance", id, null, null);
            try { await db.SaveChangesAsync(ct); } catch (DbUpdateException) { return Collision(); }
            return Results.NoContent();
        }).MarkConfigurationWrite();
    }
    private static IResult MapSave(ObjectTemplateCommandResult result, bool created = false)
    {
        if (result.Success)
        {
            var body = new { result.Template!.Id, result.Template.Revision };
            return created ? Results.Created($"/api/object-templates/{result.Template.Id}", body) : Results.Ok(body);
        }
        return MapObjectError(result);
    }
    private static IResult MapObjectError(ObjectTemplateCommandResult result) => result.Error switch
    {
        ObjectTemplateCommandError.NotFound => Results.NotFound(),
        ObjectTemplateCommandError.Conflict or ObjectTemplateCommandError.DuplicateName => Collision(),
        ObjectTemplateCommandError.InvalidName => EndpointHelpers.BadRequest(result.Message ?? ObjectTemplateCommandService.InvalidNameMessage),
        _ => ApiProblem.BadRequest(result.Message ?? ObjectTemplateCommandService.InvalidDraftMessage, extra: [("errors", result.Errors)])
    };
    private static IResult Collision() => ApiProblem.Conflict("名称冲突或版本已变化，请重新打开并预览");
    private static async Task<IResult> Run(Func<Task<object>> action)
    {
        try { return Results.Ok(await action()); }
        catch (TemplateOperationException ex)
        {
            return ApiProblem.FromStatus(ex.Status, ex.Message, extra: [("details", ex.Details)]);
        }
        catch (DbUpdateException) { return Collision(); }
    }
}
