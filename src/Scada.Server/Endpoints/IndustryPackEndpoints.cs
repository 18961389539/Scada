using System.Text;
using System.Text.Json;
using Scada.Server.Auth;
using Scada.Server.Projects;

namespace Scada.Server.Endpoints;

public sealed record IndustryPackRequest(IndustryPackManifest Manifest, string? BaseSha, string? PreviewToken = null, Dictionary<string, string>? Parameters = null);
public sealed record IndustryPackTemplateRequest(Dictionary<string, string>? Parameters, string? BaseSha = null, string? PreviewToken = null);

// 行业资源包：预览与安装复用工程包事务，安装记录单独登记包版本与校验和。
// 同时提供内置行业模板目录（新建项目直接选择）与已安装包导出（拷贝到另一台电脑导入）。
public static class IndustryPackEndpoints
{
    public static void MapIndustryPackEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/industry-packs").RequireAuthorization(AccessPolicies.GlobalConfigure);
        group.MapGet("", async (IndustryPackService service, CancellationToken ct) => Results.Ok(await service.ListAsync(ct))).Produces<object>(200);
        group.MapGet("/templates", async (IndustryPackService service, CancellationToken ct) => Results.Ok(await service.ListTemplatesAsync(ct))).Produces<object>(200)
            .MarkReadOnlyQuery();
        group.MapGet("/templates/{packId}", (string packId) =>
        {
            var manifest = BuiltInIndustryPacks.Find(packId);
            return manifest is null ? ApiProblem.FromStatus(404, "未找到行业模板") : Results.Ok(manifest);
        }).Produces<IndustryPackManifest>(200);
        group.MapPost("/templates/{packId}/preview", async (string packId, IndustryPackTemplateRequest request, HttpContext http, IndustryPackService service, CancellationToken ct) =>
        {
            try
            {
                var manifest = BuiltInIndustryPacks.Find(packId) ?? throw new ProjectException("未找到行业模板", 404);
                var result = await service.PreviewAsync(manifest, await http.GetAccessAsync(), http.User.GetUserId(), http.User.GetUserName(), ct, request.Parameters);
                return Results.Ok(View(result));
            }
            catch (ProjectException ex) { return ApiProblem.FromStatus(ex.Status, ex.Message); }
        }).Produces<object>(200).MarkReadOnlyQuery();
        group.MapPost("/templates/{packId}/install", async (string packId, IndustryPackTemplateRequest request, HttpContext http, IndustryPackService service, CancellationToken ct) =>
        {
            try
            {
                var manifest = BuiltInIndustryPacks.Find(packId) ?? throw new ProjectException("未找到行业模板", 404);
                var result = await service.InstallAsync(manifest, request.BaseSha, request.PreviewToken,
                    await http.GetAccessAsync(), http.User.GetUserId(), http.User.GetUserName(), ct, request.Parameters);
                return Results.Ok(View(result));
            }
            catch (ProjectException ex) { return ApiProblem.FromStatus(ex.Status, ex.Message); }
        }).Produces<object>(200).MarkConfigurationWrite();
        group.MapPost("/preview", async (IndustryPackRequest request, HttpContext http, IndustryPackService service, CancellationToken ct) =>
        {
            try
            {
                var result = await service.PreviewAsync(request.Manifest, await http.GetAccessAsync(), http.User.GetUserId(), http.User.GetUserName(), ct, request.Parameters);
                return Results.Ok(View(result));
            }
            catch (ProjectException ex) { return ApiProblem.FromStatus(ex.Status, ex.Message); }
        }).Produces<object>(200).MarkReadOnlyQuery();
        group.MapPost("/install", async (IndustryPackRequest request, HttpContext http, IndustryPackService service, CancellationToken ct) =>
        {
            try
            {
                var result = await service.InstallAsync(request.Manifest, request.BaseSha, request.PreviewToken,
                    await http.GetAccessAsync(), http.User.GetUserId(), http.User.GetUserName(), ct, request.Parameters);
                return Results.Ok(View(result));
            }
            catch (ProjectException ex) { return ApiProblem.FromStatus(ex.Status, ex.Message); }
        }).Produces<object>(200).MarkConfigurationWrite();
        group.MapGet("/{packId}/export", async (string packId, string? version, IndustryPackService service, CancellationToken ct) =>
        {
            try
            {
                var manifest = await service.ExportAsync(packId, version, ct);
                var json = JsonSerializer.Serialize(manifest, ProjectFormat.Pretty);
                return Results.File(Encoding.UTF8.GetBytes(json), "application/json", $"{manifest.PackId}-{manifest.Version}.scadapack");
            }
            catch (ProjectException ex) { return ApiProblem.FromStatus(ex.Status, ex.Message); }
        }).Produces<object>(200).MarkReadOnlyQuery();
    }

    private static object View(ProjectApplyResult result) => new
    {
        result.BaseSha, result.VersionId, result.PreviewToken,
        saved = result.VersionId is not null,
        publish = result.Publish is null ? null : new { stage = result.Publish.Stage, error = result.Publish.Error, status = result.Publish.Status },
        status = result.Publish?.Status,
        verification = result.Verification,
        pack = result.Pack,
        parameters = result.TemplateParameters,
        skipped = result.Plan.Entries.Count(x => x.Action == "skip"),
        counts = result.Plan.Entries.GroupBy(x => x.Action).ToDictionary(g => g.Key, g => g.Count()),
        entries = result.Plan.Entries.Where(x => x.Action != "unchanged").Select(x => new { x.Section, x.Key, x.Action }),
        errors = result.Errors, forbidden = result.Forbidden, warnings = result.Warnings
    };
}