using Microsoft.AspNetCore.Http.Timeouts;
using Scada.Core.Security;
using Scada.Server.Auth;
using Scada.Server.Generation;
using Scada.Server.Startup;

namespace Scada.Server.Endpoints;

/// <summary>
/// 工程配置智能批量生成接口：上传 PLC 变量表/点位表/OPC 节点/BOM/IO 分配表/报警清单/工艺流程表，
/// 预览差异与冲突，应用后生成配置版本，并支持按批次回退。全部需要全局配置权限。
/// </summary>
public static class ProjectGenerationEndpoints
{
    private const long MaxFileBytes = 20 * 1024 * 1024;
    private static readonly string[] AllowedExtensions = [".xlsx", ".xlsm", ".csv", ".tsv", ".txt", ".json", ".xml"];

    public static void MapProjectGenerationEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/project-generation")
            .RequireAuthorization(AccessPolicies.Configure)
            .AddEndpointFilter<AuditFailuresFilter>()
            .WithMetadata(new RequestTimeoutAttribute(ScadaResilience.WriteTimeoutPolicy));

        group.MapGet("/templates", async (HttpContext http, ProjectGenerationService service) =>
        {
            if (await RequireGlobalConfigureAsync(http, "查看批量生成模板") is { } denied) return denied;
            return Results.Ok(service.Templates());
        }).Produces<List<GenerationTemplate>>().MarkReadOnlyQuery();

        group.MapPost("/preview", async (HttpContext http, ProjectGenerationService service, CancellationToken ct) =>
        {
            if (await RequireGlobalConfigureAsync(http, "预览工程配置批量生成") is { } denied) return denied;
            if (http.User.GetUserId() is not int owner) return EndpointHelpers.BadRequest("无法识别当前用户");
            if (!http.Request.HasFormContentType) return EndpointHelpers.BadRequest("请使用 multipart/form-data 上传输入文件");
            var form = await http.Request.ReadFormAsync(ct);
            if (form.Files.Count == 0) return EndpointHelpers.BadRequest("请至少上传一个输入文件");
            var kindsText = form["kinds"].ToString();
            var kinds = kindsText.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var files = new List<GenerationInputFile>();
            var index = 0;
            foreach (var file in form.Files)
            {
                if (file.Length == 0) return EndpointHelpers.BadRequest($"文件“{file.FileName}”为空");
                if (file.Length > MaxFileBytes) return EndpointHelpers.BadRequest($"文件“{file.FileName}”超过 20 MB");
                var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
                if (!AllowedExtensions.Contains(extension))
                    return EndpointHelpers.BadRequest($"不支持的文件类型：{file.FileName}（支持 .xlsx/.csv/.tsv/.json/.xml）");
                await using var stream = file.OpenReadStream();
                using var memory = new MemoryStream();
                await stream.CopyToAsync(memory, ct);
                var hint = index < kinds.Length && !string.Equals(kinds[index], "auto", StringComparison.OrdinalIgnoreCase)
                    ? kinds[index] : null;
                files.Add(new GenerationInputFile { FileName = Path.GetFileName(file.FileName), Content = memory.ToArray(), KindHint = hint });
                index++;
            }
            try
            {
                var preview = await service.PreviewAsync(owner, files, form["strategy"].ToString(), form["note"].ToString(), ct);
                return Results.Ok(preview);
            }
            catch (GenerationConflictException ex)
            {
                return Problem(ex.Status, ex.Message);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return EndpointHelpers.BadRequest(ex.Message);
            }
        }).Produces<GenerationPreview>().DisableAntiforgery().MarkReadOnlyQuery();

        group.MapPost("/apply", async (GenerationApplyRequest request, HttpContext http, ProjectGenerationService service, CancellationToken ct) =>
        {
            if (await RequireGlobalConfigureAsync(http, "应用工程配置批量生成") is { } denied) return denied;
            if (http.User.GetUserId() is not int owner) return EndpointHelpers.BadRequest("无法识别当前用户");
            try
            {
                var result = await service.ApplyAsync(owner, owner, http.User.GetUserName(), request.Token, request.Reason, ct);
                return Results.Ok(result);
            }
            catch (GenerationConflictException ex)
            {
                return Problem(ex.Status, ex.Message);
            }
        }).Produces<GenerationApplyResult>().MarkConfigurationWrite();

        group.MapGet("/batches", async (int? limit, HttpContext http, ProjectGenerationService service) =>
        {
            if (await RequireGlobalConfigureAsync(http, "查看批量生成批次") is { } denied) return denied;
            return Results.Ok(service.ListBatches(limit ?? 30));
        }).Produces<List<GenerationBatchView>>().MarkReadOnlyQuery();

        group.MapGet("/batches/{id}", async (string id, HttpContext http, ProjectGenerationService service) =>
        {
            if (await RequireGlobalConfigureAsync(http, "查看批量生成批次") is { } denied) return denied;
            var batch = service.GetBatch(id);
            return batch is null ? ApiProblem.NotFound("生成批次不存在") : Results.Ok(batch);
        }).Produces<GenerationBatchView>().MarkReadOnlyQuery();

        group.MapPost("/batches/{id}/rollback", async (string id, GenerationRollbackRequest? request, HttpContext http,
            ProjectGenerationService service, CancellationToken ct) =>
        {
            if (await RequireGlobalConfigureAsync(http, "回退工程配置批量生成") is { } denied) return denied;
            if (http.User.GetUserId() is not int owner) return EndpointHelpers.BadRequest("无法识别当前用户");
            try
            {
                var result = await service.RollbackAsync(id, owner, http.User.GetUserName(), request?.Reason, ct);
                return Results.Ok(result);
            }
            catch (GenerationConflictException ex)
            {
                return Problem(ex.Status, ex.Message);
            }
        }).Produces<GenerationBatchView>().MarkConfigurationWrite();
    }

    private static async Task<IResult?> RequireGlobalConfigureAsync(HttpContext http, string action)
    {
        if ((await http.GetAccessAsync()).HasGlobal(Permission.Configure)) return null;
        return await Audit.ForbidAsync(http, action, "批量生成需要全部区域的配置权限");
    }

    private static IResult Problem(int status, string message) => status switch
    {
        403 => ApiProblem.Forbidden(message),
        404 => ApiProblem.NotFound(message),
        409 => ApiProblem.Conflict(message),
        _ => ApiProblem.BadRequest(message)
    };
}
