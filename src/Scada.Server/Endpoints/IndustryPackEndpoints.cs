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
        // 安装前完整校验：返回全部错误与警告，而不是只抛出第一条错误；只读、不安装任何内容。
        group.MapPost("/validate", (IndustryPackRequest request) =>
            Results.Ok(ValidationView(IndustryPackService.ValidateAll(request.Manifest))))
            .Produces<object>(200).MarkReadOnlyQuery();
        group.MapPost("/templates/{packId}/validate", (string packId) =>
        {
            var manifest = BuiltInIndustryPacks.Find(packId);
            return manifest is null
                ? ApiProblem.FromStatus(404, "未找到行业模板")
                : Results.Ok(ValidationView(IndustryPackService.ValidateAll(manifest)));
        }).Produces<object>(200).MarkReadOnlyQuery();
        // 升级前兼容性差异：已安装版本 → 候选版本的参数、对象与依赖差异，存在阻断项时前端禁止安装。
        group.MapGet("/templates/{packId}/upgrade-diff", async (string packId, IndustryPackService service, CancellationToken ct) =>
        {
            var manifest = BuiltInIndustryPacks.Find(packId);
            if (manifest is null) return ApiProblem.FromStatus(404, "未找到行业模板");
            return Results.Ok(await service.CompatibilityAsync(manifest, ct));
        }).Produces<object>(200).MarkReadOnlyQuery();
        group.MapPost("/compatibility", async (IndustryPackRequest request, IndustryPackService service, CancellationToken ct) =>
        {
            if (request.Manifest is null)
                return ApiProblem.FromStatus(400, "资源包清单无效", "validation_failed", new[] { "资源包清单无效" }, ("errors", new[] { "资源包清单无效" }));
            return Results.Ok(await service.CompatibilityAsync(request.Manifest, ct));
        }).Produces<object>(200).MarkReadOnlyQuery();
        group.MapPost("/templates/{packId}/preview", async (string packId, IndustryPackTemplateRequest request, HttpContext http, IndustryPackService service, CancellationToken ct) =>
        {
            try
            {
                var manifest = BuiltInIndustryPacks.Find(packId) ?? throw new ProjectException("未找到行业模板", 404);
                if (IndustryPackService.ValidateAll(manifest) is { Valid: false } report) return ValidationProblem(report);
                var result = await service.PreviewAsync(manifest, await http.GetAccessAsync(), http.User.GetUserId(), http.User.GetUserName(), ct, request.Parameters);
                return Results.Ok(View(result));
            }
            catch (ProjectException ex) { return Problem(ex); }
        }).Produces<object>(200).MarkReadOnlyQuery();
        group.MapPost("/templates/{packId}/install", async (string packId, IndustryPackTemplateRequest request, HttpContext http, IndustryPackService service, CancellationToken ct) =>
        {
            try
            {
                var manifest = BuiltInIndustryPacks.Find(packId) ?? throw new ProjectException("未找到行业模板", 404);
                if (IndustryPackService.ValidateAll(manifest) is { Valid: false } report) return ValidationProblem(report);
                var result = await service.InstallAsync(manifest, request.BaseSha, request.PreviewToken,
                    await http.GetAccessAsync(), http.User.GetUserId(), http.User.GetUserName(), ct, request.Parameters);
                return Results.Ok(View(result));
            }
            catch (ProjectException ex) { return Problem(ex); }
        }).Produces<object>(200).MarkConfigurationWrite();
        group.MapPost("/preview", async (IndustryPackRequest request, HttpContext http, IndustryPackService service, CancellationToken ct) =>
        {
            try
            {
                if (IndustryPackService.ValidateAll(request.Manifest) is { Valid: false } report) return ValidationProblem(report);
                var result = await service.PreviewAsync(request.Manifest, await http.GetAccessAsync(), http.User.GetUserId(), http.User.GetUserName(), ct, request.Parameters);
                return Results.Ok(View(result));
            }
            catch (ProjectException ex) { return Problem(ex); }
        }).Produces<object>(200).MarkReadOnlyQuery();
        group.MapPost("/install", async (IndustryPackRequest request, HttpContext http, IndustryPackService service, CancellationToken ct) =>
        {
            try
            {
                if (IndustryPackService.ValidateAll(request.Manifest) is { Valid: false } report) return ValidationProblem(report);
                var result = await service.InstallAsync(request.Manifest, request.BaseSha, request.PreviewToken,
                    await http.GetAccessAsync(), http.User.GetUserId(), http.User.GetUserName(), ct, request.Parameters);
                return Results.Ok(View(result));
            }
            catch (ProjectException ex) { return Problem(ex); }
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

    private static object ValidationView(IndustryPackValidationResult report) => new
    {
        report.Valid, report.Errors, report.Warnings, report.Checks
    };

    private static IResult ValidationProblem(IndustryPackValidationResult report) =>
        ApiProblem.FromStatus(400, report.Errors.FirstOrDefault() ?? "资源包校验失败", "validation_failed",
            report.Errors, ("errors", report.Errors), ("warnings", report.Warnings), ("checks", report.Checks));

    private static IResult Problem(ProjectException ex) =>
        ApiProblem.FromStatus(ex.Status, ex.Message, ex.Status == 400 ? "bad_request" : null, new[] { ex.Message }, ("errors", new[] { ex.Message }));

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
