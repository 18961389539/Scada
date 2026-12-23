using System.Text.Json;
using Scada.Server.Auth;
using Scada.Server.Localization;
using Scada.Server.Projects;

namespace Scada.Server.Endpoints;

public sealed record ProjectLocalizationCatalogRequest(JsonElement? Package);
public sealed record ProjectLocalizationExportRequest(string? Locale, JsonElement? Package);
public sealed record ProjectLocalizationRuntimeRequest(string? Locale, JsonElement? Package);

// 多语言文本资源（08）：目录预览、Excel 导出/导入预览（草稿）、人工审核发布、版本列表与回退、运行时资源读取。
public static class ProjectLocalizationEndpoints
{
    private const string XlsxContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    public static void MapProjectLocalizationEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/project-localization").RequireAuthorization(AccessPolicies.GlobalConfigure)
            .AddEndpointFilter<AuditFailuresFilter>();

        group.MapPost("/catalog", async (ProjectLocalizationCatalogRequest request, HttpContext http, ProjectLocalizationService service, CancellationToken ct) =>
        {
            try { return Results.Ok(await service.BuildCatalogAsync(request.Package, http.User.GetUserName(), ct)); }
            catch (ProjectException ex) { return ApiProblem.FromStatus(ex.Status, ex.Message); }
        }).Produces<ProjectTextCatalogResult>(200).MarkReadOnlyQuery();

        group.MapGet("/export", async (string? locale, HttpContext http, ProjectLocalizationService service, CancellationToken ct) =>
        {
            try
            {
                var file = await service.ExportXlsxAsync(locale, null, http.User.GetUserName(), ct);
                return Results.File(file.Bytes, XlsxContentType, file.FileName);
            }
            catch (ProjectException ex) { return ApiProblem.FromStatus(ex.Status, ex.Message); }
        }).Produces<byte[]>(200, contentType: XlsxContentType).MarkReadOnlyQuery();

        group.MapPost("/export", async (ProjectLocalizationExportRequest request, HttpContext http, ProjectLocalizationService service, CancellationToken ct) =>
        {
            try
            {
                var file = await service.ExportXlsxAsync(request.Locale, request.Package, http.User.GetUserName(), ct);
                return Results.File(file.Bytes, XlsxContentType, file.FileName);
            }
            catch (ProjectException ex) { return ApiProblem.FromStatus(ex.Status, ex.Message); }
        }).Produces<byte[]>(200, contentType: XlsxContentType).MarkReadOnlyQuery();

        group.MapPost("/import/preview", async (ProjectLocalizationImportRequest request, HttpContext http, ProjectLocalizationService service, CancellationToken ct) =>
        {
            try { return Results.Ok(await service.PreviewImportAsync(request, http.User.GetUserName(), ct)); }
            catch (ProjectException ex) { return ApiProblem.FromStatus(ex.Status, ex.Message); }
        }).Produces<ProjectLocalizationImportPreview>(200).MarkConfigurationWrite();

        group.MapGet("/versions", async (string? locale, ProjectLocalizationService service, CancellationToken ct) =>
        {
            try { return Results.Ok(await service.ListVersionsAsync(locale, ct)); }
            catch (ProjectException ex) { return ApiProblem.FromStatus(ex.Status, ex.Message); }
        }).Produces<IReadOnlyList<ProjectLocalizationVersionView>>(200).MarkReadOnlyQuery();

        group.MapGet("/versions/{id:int}", async (int id, ProjectLocalizationService service, CancellationToken ct) =>
        {
            var version = await service.GetVersionAsync(id, ct);
            return version is null ? Results.NotFound() : Results.Ok(version);
        }).Produces<ProjectLocalizationVersionView>(200).MarkReadOnlyQuery();

        group.MapPost("/versions/{id:int}/publish", async (int id, ProjectLocalizationPublishRequest request, HttpContext http, ProjectLocalizationService service, CancellationToken ct) =>
        {
            try { return Results.Ok(await service.PublishAsync(id, request, http.User.GetUserName(), ct)); }
            catch (ProjectException ex) { return ApiProblem.FromStatus(ex.Status, ex.Message); }
        }).Produces<ProjectLocalizationVersionView>(200).MarkConfigurationWrite();

        group.MapPost("/versions/{id:int}/activate", async (int id, HttpContext http, ProjectLocalizationService service, CancellationToken ct) =>
        {
            try { return Results.Ok(await service.ActivateAsync(id, http.User.GetUserName(), ct)); }
            catch (ProjectException ex) { return ApiProblem.FromStatus(ex.Status, ex.Message); }
        }).Produces<ProjectLocalizationVersionView>(200).MarkConfigurationWrite();

        group.MapGet("/runtime/{locale}", async (string locale, HttpContext http, ProjectLocalizationService service, CancellationToken ct) =>
        {
            try { return Results.Ok(await service.GetRuntimeAsync(locale, null, http.User.GetUserName(), ct)); }
            catch (ProjectException ex) { return ApiProblem.FromStatus(ex.Status, ex.Message); }
        }).Produces<ProjectLocalizationRuntimeView>(200).MarkReadOnlyQuery();

        group.MapPost("/runtime", async (ProjectLocalizationRuntimeRequest request, HttpContext http, ProjectLocalizationService service, CancellationToken ct) =>
        {
            try { return Results.Ok(await service.GetRuntimeAsync(request.Locale, request.Package, http.User.GetUserName(), ct)); }
            catch (ProjectException ex) { return ApiProblem.FromStatus(ex.Status, ex.Message); }
        }).Produces<ProjectLocalizationRuntimeView>(200).MarkReadOnlyQuery();
    }
}
