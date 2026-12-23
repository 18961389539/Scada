using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Data;
using Scada.Server.Auth;
using Scada.Server.Services;

namespace Scada.Server.Endpoints;

/// <summary>B4-10 FAT/SAT 分层验收：用例运行、证据、问题复验、双签认锁定与七类材料归档。</summary>
public static class ProjectAcceptanceCaseEndpoints
{
    public static void MapProjectAcceptanceCaseEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/project-acceptance")
            .AddEndpointFilter<AuditFailuresFilter>()
            .RequireAuthorization(AccessPolicies.View);

        group.MapGet("/case-catalog", (string? phase, AcceptanceCaseService service) =>
            Results.Ok(service.Catalog(phase)))
            .Produces<IReadOnlyList<AcceptanceCaseDefinitionView>>(200).MarkReadOnlyQuery();

        group.MapGet("/case-runs", async (string? phase, AcceptanceCaseService service, CancellationToken ct) =>
            Results.Ok(await service.ListRunsAsync(phase, ct)))
            .Produces<IReadOnlyList<AcceptanceCaseRunSummary>>(200).MarkReadOnlyQuery();

        group.MapPost("/case-runs", async (AcceptanceRunCreateRequest request, HttpContext http,
            AcceptanceCaseService service, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            try
            {
                var run = await service.CreateRunAsync(request, http.User.GetUserName(), ct);
                await RecordAsync(runtimeFactory, http, "创建分层验收运行",
                    new { run.Id, run.Phase, run.Environment, run.ConfigVersion }, ct);
                return Results.Ok(run);
            }
            catch (ArgumentException ex) { return EndpointHelpers.BadRequest(ex.Message); }
        }).Produces<AcceptanceCaseRunView>(200).MarkConfigurationWrite();

        group.MapGet("/case-runs/{id}", async (string id, AcceptanceCaseService service, CancellationToken ct) =>
        {
            try { return Results.Ok(await service.GetRunAsync(id, ct)); }
            catch (KeyNotFoundException ex) { return Results.NotFound(new { error = ex.Message }); }
        }).Produces<AcceptanceCaseRunView>(200).MarkReadOnlyQuery();

        group.MapPost("/case-runs/{id}/cases/{caseKey}/record", async (string id, string caseKey,
            AcceptanceCaseRecordRequest request, HttpContext http, AcceptanceCaseService service,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            try
            {
                var run = await service.RecordCaseAsync(id, caseKey, request, http.User.GetUserName(), ct);
                await RecordAsync(runtimeFactory, http, "记录验收用例结果",
                    new { runId = id, caseKey, request.Status, request.WriteTestId }, ct);
                return Results.Ok(run);
            }
            catch (KeyNotFoundException ex) { return Results.NotFound(new { error = ex.Message }); }
            catch (ArgumentException ex) { return EndpointHelpers.BadRequest(ex.Message); }
            catch (InvalidOperationException ex) { return ApiProblem.Conflict(ex.Message); }
        }).Produces<AcceptanceCaseRunView>(200).MarkConfigurationWrite();

        group.MapPost("/case-runs/{id}/cases/{caseKey}/evidence", async (string id, string caseKey,
            AcceptanceEvidenceRequest request, HttpContext http, AcceptanceCaseService service,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            try
            {
                var run = await service.AddEvidenceAsync(id, caseKey, request, http.User.GetUserName(), ct);
                await RecordAsync(runtimeFactory, http, "上传验收用例证据",
                    new { runId = id, caseKey, request.Kind, request.FileName, request.Simulated }, ct);
                return Results.Ok(run);
            }
            catch (KeyNotFoundException ex) { return Results.NotFound(new { error = ex.Message }); }
            catch (ArgumentException ex) { return EndpointHelpers.BadRequest(ex.Message); }
            catch (InvalidOperationException ex) { return ApiProblem.Conflict(ex.Message); }
        }).Produces<AcceptanceCaseRunView>(200).MarkConfigurationWrite();

        group.MapPost("/case-runs/{id}/findings", async (string id, AcceptanceFindingCreateRequest request,
            HttpContext http, AcceptanceCaseService service, IDbContextFactory<RuntimeDbContext> runtimeFactory,
            CancellationToken ct) =>
        {
            try
            {
                var run = await service.CreateFindingAsync(id, request, http.User.GetUserName(), ct);
                await RecordAsync(runtimeFactory, http, "登记验收问题",
                    new { runId = id, request.Severity, request.Title, request.CaseId }, ct);
                return Results.Ok(run);
            }
            catch (KeyNotFoundException ex) { return Results.NotFound(new { error = ex.Message }); }
            catch (ArgumentException ex) { return EndpointHelpers.BadRequest(ex.Message); }
            catch (InvalidOperationException ex) { return ApiProblem.Conflict(ex.Message); }
        }).Produces<AcceptanceCaseRunView>(200).MarkConfigurationWrite();

        group.MapPost("/case-runs/{id}/findings/{findingId:int}/retest", async (string id, int findingId,
            AcceptanceRetestCreateRequest request, HttpContext http, AcceptanceCaseService service,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            try
            {
                var run = await service.RetestFindingAsync(id, findingId, request, http.User.GetUserName(), ct);
                await RecordAsync(runtimeFactory, http, "验收问题复验",
                    new { runId = id, findingId, request.Result }, ct);
                return Results.Ok(run);
            }
            catch (KeyNotFoundException ex) { return Results.NotFound(new { error = ex.Message }); }
            catch (ArgumentException ex) { return EndpointHelpers.BadRequest(ex.Message); }
            catch (InvalidOperationException ex) { return ApiProblem.Conflict(ex.Message); }
        }).Produces<AcceptanceCaseRunView>(200).MarkConfigurationWrite();

        group.MapPost("/case-runs/{id}/signoffs", async (string id, AcceptanceSignoffCreateRequest request,
            HttpContext http, AcceptanceCaseService service, IDbContextFactory<RuntimeDbContext> runtimeFactory,
            CancellationToken ct) =>
        {
            try
            {
                var run = await service.AddSignoffAsync(id, request, http.User.GetUserName(), ct);
                await RecordAsync(runtimeFactory, http, "验收双签认",
                    new { runId = id, request.SignerRole, request.SignerName, request.SignerIdentity }, ct);
                return Results.Ok(run);
            }
            catch (KeyNotFoundException ex) { return Results.NotFound(new { error = ex.Message }); }
            catch (ArgumentException ex) { return EndpointHelpers.BadRequest(ex.Message); }
            catch (InvalidOperationException ex) { return ApiProblem.Conflict(ex.Message); }
        }).Produces<AcceptanceCaseRunView>(200).MarkConfigurationWrite();

        group.MapPost("/case-runs/{id}/scan", async (string id, AcceptanceScanUploadRequest request,
            HttpContext http, AcceptanceCaseService service, IDbContextFactory<RuntimeDbContext> runtimeFactory,
            CancellationToken ct) =>
        {
            try
            {
                var run = await service.UploadScanAsync(id, request, http.User.GetUserName(), ct);
                await RecordAsync(runtimeFactory, http, "上传纸质签认扫描件",
                    new { runId = id, request.FileName, request.ContentType }, ct);
                return Results.Ok(run);
            }
            catch (KeyNotFoundException ex) { return Results.NotFound(new { error = ex.Message }); }
            catch (ArgumentException ex) { return EndpointHelpers.BadRequest(ex.Message); }
            catch (InvalidOperationException ex) { return ApiProblem.Conflict(ex.Message); }
        }).Produces<AcceptanceCaseRunView>(200).MarkConfigurationWrite();

        group.MapPost("/case-runs/{id}/lock", async (string id, HttpContext http, AcceptanceCaseService service,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            try
            {
                var run = await service.LockAsync(id, http.User.GetUserName(), ct);
                await RecordAsync(runtimeFactory, http, "验收双签认锁定",
                    new { runId = id, run.SignatureHash, run.LockedTs }, ct);
                return Results.Ok(run);
            }
            catch (KeyNotFoundException ex) { return Results.NotFound(new { error = ex.Message }); }
            catch (ArgumentException ex) { return EndpointHelpers.BadRequest(ex.Message); }
            catch (InvalidOperationException ex) { return ApiProblem.Conflict(ex.Message); }
        }).Produces<AcceptanceCaseRunView>(200).MarkConfigurationWrite();

        group.MapGet("/case-runs/{id}/archive", async (string id, HttpContext http,
            AcceptanceCaseService service, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            try
            {
                var archive = await service.BuildArchiveAsync(id, ct);
                http.Response.Headers["X-Archive-Manifest-Sha256"] = archive.ManifestSha256;
                http.Response.Headers["X-Archive-Sha256"] = archive.ArchiveSha256;
                await RecordAsync(runtimeFactory, http, "导出验收交付归档",
                    new { runId = id, archive.ManifestSha256, archive.ArchiveSha256 }, ct);
                return Results.File(archive.Bytes, "application/zip", archive.FileName);
            }
            catch (KeyNotFoundException ex) { return Results.NotFound(new { error = ex.Message }); }
            catch (InvalidOperationException ex) { return ApiProblem.Conflict(ex.Message); }
        }).Produces<byte[]>(StatusCodes.Status200OK, "application/zip").MarkReadOnlyQuery();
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
                Action = action, Result = "成功", TargetType = "AcceptanceCaseRun",
                Details = System.Text.Json.JsonSerializer.Serialize(details)
            });
            await db.SaveChangesAsync(ct);
        }
        catch (Exception)
        {
            // 审计失败不阻断验收主流程。
        }
    }
}
