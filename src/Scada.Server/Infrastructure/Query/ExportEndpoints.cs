using Scada.Server.Auth;
using Scada.Server.Endpoints;

namespace Scada.Server.Infrastructure.Query;

/// <summary>后台导出任务的状态查询、结果下载与主动取消；结果与任务归属绑定，不允许跨账号下载。</summary>
public static class ExportEndpoints
{
    public static void MapExportEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/exports").RequireAuthorization();

        group.MapGet("/{id}", async (string id, HttpContext http, ExportJobService jobs, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            if (!jobs.TryGetResult(id, http, access, out var job) || job is null)
                return Results.NotFound();
            return Results.Ok(job.ToStatus());
        });

        group.MapGet("/{id}/download", async (string id, HttpContext http, ExportJobService jobs, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            if (!jobs.TryGetResult(id, http, access, out var job) || job is null)
                return Results.NotFound();
            if (job.State != "Completed") return ApiProblem.Conflict($"导出任务尚未完成（{job.State}）");
            var bytes = await jobs.ReadResultAsync(job, ct);
            return bytes is null ? Results.NotFound() : Results.File(bytes, job.ContentType, job.FileName);
        });

        group.MapDelete("/{id}", async (string id, HttpContext http, ExportJobService jobs, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            return jobs.Remove(id, http, access) ? Results.NoContent() : Results.NotFound();
        }).MarkConfigurationWrite();
    }
}
