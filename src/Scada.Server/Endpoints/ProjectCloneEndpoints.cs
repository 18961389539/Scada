using Scada.Server.Auth;
using Scada.Server.Projects;

namespace Scada.Server.Endpoints;

// 工程模板复制：预览目标站差异、安全默认值与对象映射；提交时同样先复核冲突与越权，
// 再走既有工程包事务保存版本与快照。
public static class ProjectCloneEndpoints
{
    public static void MapProjectCloneEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/project-clone").RequireAuthorization(AccessPolicies.GlobalConfigure);
        group.MapPost("/preview", async (ProjectCloneRequest request, HttpContext http, ProjectCloneService service, CancellationToken ct) =>
        {
            try
            {
                var preview = await service.PreviewAsync(request, await http.GetAccessAsync(), http.User.GetUserId(), http.User.GetUserName(), ct);
                return Results.Ok(preview);
            }
            catch (ProjectException ex) { return ApiProblem.FromStatus(ex.Status, ex.Message); }
        }).Produces<ProjectClonePreview>(200).MarkReadOnlyQuery();

        group.MapPost("/commit", async (ProjectCloneRequest request, HttpContext http, ProjectCloneService service, CancellationToken ct) =>
        {
            try
            {
                var result = await service.CommitAsync(request, await http.GetAccessAsync(), http.User.GetUserId(), http.User.GetUserName(), ct);
                return Results.Ok(result);
            }
            catch (ProjectException ex) { return ApiProblem.FromStatus(ex.Status, ex.Message); }
        }).Produces<ProjectCloneCommitResult>(200).MarkConfigurationWrite();
    }
}
