using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Data;
using Scada.Server.Auth;
using Scada.Server.Services;

namespace Scada.Server.Endpoints;

/// <summary>16 项标准交付检查单：自动采集、现场实测留证、原文复制、双签认锁定与离线可校验归档。</summary>
public static class DeliveryChecklistEndpoints
{
    public static void MapDeliveryChecklistEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/delivery-checklist")
            .AddEndpointFilter<AuditFailuresFilter>()
            .RequireAuthorization(AccessPolicies.View);

        group.MapGet("/catalog", (string? phase) => Results.Ok(DeliveryChecklistService.Catalog(phase)))
            .Produces<IReadOnlyList<DeliveryChecklistDefinitionView>>(200).MarkReadOnlyQuery();

        group.MapGet("/runs", async (string? phase, DeliveryChecklistService service, CancellationToken ct) =>
                Results.Ok(await service.ListAsync(phase, ct)))
            .Produces<IReadOnlyList<DeliveryChecklistRunSummary>>(200).MarkReadOnlyQuery();

        group.MapGet("/runs/{id}", async (string id, DeliveryChecklistService service, CancellationToken ct) =>
        {
            try { return Results.Ok(await service.GetAsync(id, ct)); }
            catch (KeyNotFoundException ex) { return Results.NotFound(new { error = ex.Message }); }
        }).Produces<DeliveryChecklistRunView>(200).MarkReadOnlyQuery();

        group.MapPost("/runs", async (DeliveryChecklistCreateRequest request, HttpContext http,
            DeliveryChecklistService service, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            try
            {
                var run = await service.CreateAsync(request, http.User.GetUserName(), ct);
                await RecordAsync(runtimeFactory, http, "创建交付检查单", new { run.Id, run.Phase, run.Environment, run.ConfigVersion }, ct);
                return Results.Ok(run);
            }
            catch (ArgumentException ex) { return EndpointHelpers.BadRequest(ex.Message); }
        }).Produces<DeliveryChecklistRunView>(200).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();

        group.MapPost("/runs/{id}/refresh", async (string id, HttpContext http, DeliveryChecklistService service,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            try
            {
                var run = await service.RefreshAutomaticAsync(id, http.User.GetUserName(), ct);
                await RecordAsync(runtimeFactory, http, "刷新交付检查单自动项", new { runId = id, run.Counts }, ct);
                return Results.Ok(run);
            }
            catch (KeyNotFoundException ex) { return Results.NotFound(new { error = ex.Message }); }
            catch (InvalidOperationException ex) { return ApiProblem.Conflict(ex.Message); }
        }).Produces<DeliveryChecklistRunView>(200).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();

        group.MapPost("/runs/{id}/items/{itemKey}/record", async (string id, string itemKey,
            DeliveryChecklistRecordRequest request, HttpContext http, DeliveryChecklistService service,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            try
            {
                var run = await service.RecordItemAsync(id, itemKey, request, http.User.GetUserName(), ct);
                await RecordAsync(runtimeFactory, http, "记录交付检查项", new { runId = id, itemKey, request.Status }, ct);
                return Results.Ok(run);
            }
            catch (KeyNotFoundException ex) { return Results.NotFound(new { error = ex.Message }); }
            catch (ArgumentException ex) { return EndpointHelpers.BadRequest(ex.Message); }
            catch (InvalidOperationException ex) { return ApiProblem.Conflict(ex.Message); }
        }).Produces<DeliveryChecklistRunView>(200).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();

        group.MapPost("/runs/{id}/items/{itemKey}/evidence", async (string id, string itemKey,
            AcceptanceEvidenceRequest request, HttpContext http, DeliveryChecklistService service,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            try
            {
                var run = await service.AddEvidenceAsync(id, itemKey, request, http.User.GetUserName(), ct);
                await RecordAsync(runtimeFactory, http, "上传交付检查项证据", new { runId = id, itemKey, request.Kind, request.FileName, request.Simulated }, ct);
                return Results.Ok(run);
            }
            catch (KeyNotFoundException ex) { return Results.NotFound(new { error = ex.Message }); }
            catch (ArgumentException ex) { return EndpointHelpers.BadRequest(ex.Message); }
            catch (InvalidOperationException ex) { return ApiProblem.Conflict(ex.Message); }
        }).Produces<DeliveryChecklistRunView>(200).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();

        group.MapPost("/runs/{id}/signoffs", async (string id, AcceptanceSignoffCreateRequest request,
            HttpContext http, DeliveryChecklistService service, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            try
            {
                var run = await service.AddSignoffAsync(id, request, http.User.GetUserName(), ct);
                await RecordAsync(runtimeFactory, http, "交付检查单双签认", new { runId = id, request.SignerRole, request.SignerName, request.SignerIdentity }, ct);
                return Results.Ok(run);
            }
            catch (KeyNotFoundException ex) { return Results.NotFound(new { error = ex.Message }); }
            catch (ArgumentException ex) { return EndpointHelpers.BadRequest(ex.Message); }
            catch (InvalidOperationException ex) { return ApiProblem.Conflict(ex.Message); }
        }).Produces<DeliveryChecklistRunView>(200).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();

        group.MapPost("/runs/{id}/scan", async (string id, AcceptanceScanUploadRequest request,
            HttpContext http, DeliveryChecklistService service, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            try
            {
                var run = await service.UploadScanAsync(id, request, http.User.GetUserName(), ct);
                await RecordAsync(runtimeFactory, http, "上传交付检查单签认扫描件", new { runId = id, request.FileName, request.ContentType }, ct);
                return Results.Ok(run);
            }
            catch (KeyNotFoundException ex) { return Results.NotFound(new { error = ex.Message }); }
            catch (ArgumentException ex) { return EndpointHelpers.BadRequest(ex.Message); }
            catch (InvalidOperationException ex) { return ApiProblem.Conflict(ex.Message); }
        }).Produces<DeliveryChecklistRunView>(200).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();

        group.MapPost("/runs/{id}/lock", async (string id, HttpContext http, DeliveryChecklistService service,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            try
            {
                var run = await service.LockAsync(id, http.User.GetUserName(), ct);
                await RecordAsync(runtimeFactory, http, "锁定交付检查单", new { runId = id, run.SignatureHash, run.LockedTs }, ct);
                return Results.Ok(run);
            }
            catch (KeyNotFoundException ex) { return Results.NotFound(new { error = ex.Message }); }
            catch (InvalidOperationException ex) { return ApiProblem.Conflict(ex.Message); }
        }).Produces<DeliveryChecklistRunView>(200).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();

        group.MapGet("/runs/{id}/archive", async (string id, HttpContext http, DeliveryChecklistService service,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            try
            {
                var archive = await service.BuildArchiveAsync(id, ct);
                http.Response.Headers["X-Archive-Manifest-Sha256"] = archive.ManifestSha256;
                http.Response.Headers["X-Archive-Sha256"] = archive.ArchiveSha256;
                await RecordAsync(runtimeFactory, http, "导出交付检查单归档",
                    new { runId = id, archive.ManifestSha256, archive.ArchiveSha256 }, ct);
                return Results.File(archive.Bytes, "application/zip", archive.FileName);
            }
            catch (KeyNotFoundException ex) { return Results.NotFound(new { error = ex.Message }); }
            catch (InvalidOperationException ex) { return ApiProblem.Conflict(ex.Message); }
        }).Produces<byte[]>(200, "application/zip").MarkReadOnlyQuery();
    }

    private static async Task RecordAsync(IDbContextFactory<RuntimeDbContext> factory, HttpContext http,
        string action, object details, CancellationToken ct)
    {
        try
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            db.OperationLogs.Add(new OperationLog
            {
                UserId = http.User.GetUserId(), UserName = http.User.GetUserName(), Ts = ScadaTime.NowMs(),
                Action = action, Result = "成功", TargetType = "DeliveryChecklist",
                Details = System.Text.Json.JsonSerializer.Serialize(details)
            });
            await db.SaveChangesAsync(ct);
        }
        catch
        {
            // 审计失败不反向破坏已完成的业务写入。
        }
    }
}
