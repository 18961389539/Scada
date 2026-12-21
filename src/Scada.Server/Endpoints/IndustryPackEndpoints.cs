using Scada.Server.Auth;
using Scada.Server.Projects;

namespace Scada.Server.Endpoints;

public sealed record IndustryPackRequest(IndustryPackManifest Manifest, string? BaseSha, string? PreviewToken = null);

// 行业资源包：预览与安装复用工程包事务，安装记录单独登记包版本与校验和。
public static class IndustryPackEndpoints
{
    public static void MapIndustryPackEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/industry-packs").RequireAuthorization(AccessPolicies.GlobalConfigure);
        group.MapGet("", async (IndustryPackService service, CancellationToken ct) => Results.Ok(await service.ListAsync(ct))).Produces<object>(200);
        group.MapPost("/preview", async (IndustryPackRequest request, HttpContext http, IndustryPackService service, CancellationToken ct) =>
        {
            try
            {
                var result = await service.PreviewAsync(request.Manifest, await http.GetAccessAsync(), http.User.GetUserId(), http.User.GetUserName(), ct);
                return Results.Ok(View(result));
            }
            catch (ProjectException ex) { return ApiProblem.FromStatus(ex.Status, ex.Message); }
        }).Produces<object>(200).MarkReadOnlyQuery();
        group.MapPost("/install", async (IndustryPackRequest request, HttpContext http, IndustryPackService service, CancellationToken ct) =>
        {
            try
            {
                var result = await service.InstallAsync(request.Manifest, request.BaseSha, request.PreviewToken,
                    await http.GetAccessAsync(), http.User.GetUserId(), http.User.GetUserName(), ct);
                return Results.Ok(View(result));
            }
            catch (ProjectException ex) { return ApiProblem.FromStatus(ex.Status, ex.Message); }
        }).Produces<object>(200).MarkConfigurationWrite();
    }

    private static object View(ProjectApplyResult result) => new
    {
        result.BaseSha, result.VersionId, result.PreviewToken,
        saved = result.VersionId is not null,
        publish = result.Publish is null ? null : new { stage = result.Publish.Stage, error = result.Publish.Error, status = result.Publish.Status },
        status = result.Publish?.Status,
        verification = result.Verification,
        pack = result.Pack,
        counts = result.Plan.Entries.GroupBy(x => x.Action).ToDictionary(g => g.Key, g => g.Count()),
        entries = result.Plan.Entries.Where(x => x.Action != "unchanged").Select(x => new { x.Section, x.Key, x.Action }),
        errors = result.Errors, forbidden = result.Forbidden, warnings = result.Warnings
    };
}