using System.Text.Json;
using Microsoft.AspNetCore.Http.Timeouts;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Security;
using Scada.Data;
using Scada.Server.Auth;
using Scada.Server.Middleware;
using Scada.Server.Projects;
using static Scada.Server.Startup.ScadaResilience;

namespace Scada.Server.Endpoints;

public sealed record ProjectImportRequest(JsonElement? Package, ConflictResolution Resolution = ConflictResolution.Skip,
    Dictionary<string, ConflictResolution>? Resolutions = null, string? BaseSha = null, string? PreviewToken = null, string? Reason = null);
public sealed record ProjectSnapshotRequest(string? Note, string? Reason = null);
public sealed record ProjectRollbackRequest(string? BaseSha, string? PreviewToken = null, string? Reason = null);

// 工程管理接口：导出/导入（预览+应用）、配置版本快照、比较、回滚。全部需要配置权限；导出按调用者区域过滤，快照为全站导出（下载版本另需全局配置权限），变更写差分审计。
public static class ProjectEndpoints
{
    public static void MapProjectEndpoints(this IEndpointRouteBuilder app)
    {
        // 工程导入要在事务里跑完整套应用逻辑，回滚与导出也要搬整库；这些操作远超默认读超时。
        var group = app.MapGroup("/api/project").RequireAuthorization(AccessPolicies.Configure)
            .AddEndpointFilter<AuditFailuresFilter>()
            .WithMetadata(new RequestTimeoutAttribute(WriteTimeoutPolicy));

        group.MapGet("/export", async (HttpContext http, ProjectService service, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            var package = await service.ExportAsync((section, areas) => Can(access, Permission.Configure, section, areas), http.User.GetUserName(), ct);
            await using (var db = await factory.CreateDbContextAsync(ct))
            {
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
                runtime.OperationLogs.Add(Audit.Change(http, package.Partial ? "导出工程（按权限部分导出）" : "导出工程", "Project", null, null, new { summary = ProjectFormat.Summary(package), sha256 = ProjectFormat.ContentHash(package) }));
                await db.SaveChangesAsync(ct);
                await runtime.SaveChangesAsync(ct);
            }
            return Results.File(JsonSerializer.SerializeToUtf8Bytes(package, ProjectFormat.Pretty), "application/json", $"scada-project-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        });

        group.MapPost("/import/preview", (ProjectImportRequest request, HttpContext http, ProjectService service, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
            ImportAsync(request, true, http, service, factory, runtimeFactory, ct)).MarkReadOnlyQuery();
        group.MapPost("/import", (ProjectImportRequest request, HttpContext http, ProjectService service, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
            ImportAsync(request, false, http, service, factory, runtimeFactory, ct)).MarkConfigurationWrite();

        // 版本历史按需分页：支持版本号、说明、操作人、变更原因与时间范围检索，值班人员不必在最近 500 条里翻找。
        group.MapGet("/versions", async (int? page, int? pageSize, int? version, string? note, string? createdBy, string? reason,
            long? fromTs, long? toTs, string? kind, ConfigVersionStore versions, CancellationToken ct) =>
        {
            var result = await versions.ListAsync(new ConfigVersionQuery(version, note, createdBy, reason, fromTs, toTs, kind), page, pageSize, ct);
            return Results.Ok(new
            {
                total = result.Total, page = result.Page, pageSize = result.PageSize,
                items = result.Items.Select(x => new
                {
                    x.Id, x.Kind, x.Note, x.ChangeReason, x.PreviousVersionId, x.CreatedTs, x.CreatedBy, x.ContentSha256,
                    summary = JsonDocument.Parse(x.SummaryJson).RootElement
                })
            });
        });
        group.MapPost("/versions", async (ProjectSnapshotRequest request, HttpContext http, ProjectService service, CancellationToken ct) =>
        {
            var note = request.Note?.Trim();
            if (string.IsNullOrEmpty(note)) return EndpointHelpers.BadRequest("请填写快照说明");
            var version = await service.SnapshotAsync("manual", note, http.User.GetUserId(), http.User.GetUserName(), ct, request.Reason);
            return Results.Created($"/api/project/versions/{version.Id}", new
            {
                version.Id, version.Kind, version.Note, version.ChangeReason, version.PreviousVersionId,
                version.CreatedTs, version.CreatedBy, version.ContentSha256
            });
        }).MarkConfigurationWrite();
        group.MapGet("/versions/{id:int}/download", async (int id, ProjectService service, CancellationToken ct) =>
        {
            var version = await service.GetVersionAsync(id, ct);
            return version is null ? Results.NotFound() : Results.File(System.Text.Encoding.UTF8.GetBytes(version.PackageJson), "application/json", $"scada-version-{id}.json");
        }).RequireAuthorization(AccessPolicies.GlobalConfigure);

        group.MapGet("/diff", async (string from, string to, HttpContext http, ProjectService service, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            try
            {
                var a = await service.PackageOfAsync(from, ct); var b = await service.PackageOfAsync(to, ct);
                var plan = ProjectPlanner.Build(a, b, mirror: true, ConflictResolution.Overwrite);
                return Results.Ok(await ViewAsync(plan, null, http, factory, runtimeFactory, ct));
            }
            catch (ProjectException ex) { return ApiProblem.FromStatus(ex.Status, ex.Message); }
        });

        group.MapPost("/versions/{id:int}/rollback/preview", (int id, HttpContext http, ProjectService service, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
            RollbackAsync(id, null, null, null, true, http, service, factory, runtimeFactory, ct)).MarkReadOnlyQuery();
        group.MapPost("/versions/{id:int}/rollback", (int id, ProjectRollbackRequest request, HttpContext http, ProjectService service, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
            RollbackAsync(id, request.BaseSha, request.PreviewToken, request.Reason, false, http, service, factory, runtimeFactory, ct)).MarkConfigurationWrite();
        // 配置已保存但运行时收尾失败时，仅重试生效步骤，不重新导入。
        group.MapPost("/versions/{id:int}/publish", async (int id, ProjectService service, CancellationToken ct) =>
        {
            try { return Results.Ok(await service.RetryPublishAsync(id, ct)); }
            catch (ProjectException ex) { return ApiProblem.FromStatus(ex.Status, ex.Message); }
        }).Produces<ProjectPublishInfo>(200).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();
    }

    private static bool Can(AccessContext access, Permission permission, string section, int[] areas) =>
        section == "roles" ? access.HasGlobal(Permission.ManageUsers)
        : ProjectFormat.GlobalSections.Contains(section) || areas.Length == 0 ? access.HasGlobal(permission)
        : areas.All(a => access.Has(permission, a));

    private static async Task<IResult> ImportAsync(ProjectImportRequest request, bool dryRun, HttpContext http, ProjectService service, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        if (request.Package is not { ValueKind: JsonValueKind.Object } rawPackage) return EndpointHelpers.BadRequest("缺少工程包");
        if (!dryRun && string.IsNullOrEmpty(request.BaseSha)) return EndpointHelpers.BadRequest("请先预览再导入（缺少 baseSha）");
        if (!dryRun && string.IsNullOrEmpty(request.PreviewToken)) return EndpointHelpers.BadRequest("请先预览再导入（缺少预览凭据）");
        try
        {
            // 保留原始 JSON 交给 ProjectFormat.Parse，才能识别旧版包（缺少 format / format=0 / 旧布局 document）并记录自动兼容项。
            var package = ProjectFormat.Parse(rawPackage.GetRawText());
            var result = await service.RunAsync(package, false, request.Resolution, request.Resolutions, request.BaseSha,
                request.PreviewToken, dryRun, await http.GetAccessAsync(), http.User.GetUserId(), http.User.GetUserName(), "导入工程并发布", ct,
                changeReason: request.Reason);
            return await RespondAsync(result, dryRun, "导入工程", http, factory, runtimeFactory, ct);
        }
        catch (ProjectException ex) { return ApiProblem.FromStatus(ex.Status, ex.Message); }
    }

    private static async Task<IResult> RollbackAsync(int id, string? baseSha, string? previewToken, string? reason, bool dryRun, HttpContext http,
        ProjectService service, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        if (!dryRun && string.IsNullOrEmpty(baseSha)) return EndpointHelpers.BadRequest("请先预览影响再回滚（缺少 baseSha）");
        if (!dryRun && string.IsNullOrEmpty(previewToken)) return EndpointHelpers.BadRequest("请先预览影响再回滚（缺少预览凭据）");
        try
        {
            var version = await service.GetVersionAsync(id, ct);
            if (version is null) return Results.NotFound();
            var integrityError = ProjectService.VersionIntegrityError(version);
            var package = ProjectFormat.Parse(version.PackageJson);
            var result = await service.RunAsync(package, true, ConflictResolution.Overwrite, null, baseSha, previewToken,
                dryRun, await http.GetAccessAsync(), http.User.GetUserId(), http.User.GetUserName(), $"回滚到配置版本 #{id}", ct,
                changeReason: reason, versionIntegrityError: integrityError);
            return await RespondAsync(result, dryRun, $"回滚到配置版本 #{id}", http, factory, runtimeFactory, ct);
        }
        catch (ProjectException ex) { return ApiProblem.FromStatus(ex.Status, ex.Message); }
    }

    private static async Task<IResult> RespondAsync(ProjectApplyResult result, bool dryRun, string action, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        var view = await ViewAsync(result.Plan, result, http, factory, runtimeFactory, ct);
        if (dryRun) return Results.Ok(view);
        if (result.Forbidden.Count > 0)
        {
            await Audit.DeniedAsync(runtimeFactory, http, action, string.Join("；", result.Forbidden.Take(10)), ct, "Project");
            view["code"] = ApiErrorCodes.Forbidden;
            view["message"] = "当前账号无权执行该操作";
            view["status"] = StatusCodes.Status403Forbidden;
            view["traceId"] = RequestTrace.TraceId ?? RequestTrace.Resolve(http);
            view["category"] = Scada.Core.Models.ScadaError.NameOf(Scada.Core.Models.ScadaErrorCategory.Business);
            view["retryable"] = false;
            view["details"] = new Dictionary<string, object?> { ["action"] = action, ["forbidden"] = result.Forbidden };
            return Results.Json(view, statusCode: StatusCodes.Status403Forbidden, contentType: ApiProblem.ContentType);
        }
        if (result.Errors.Count > 0)
        {
            await Audit.FailedAsync(runtimeFactory, http, action, string.Join("；", result.Errors.Take(10)), ct, "Project");
            view["code"] = ApiErrorCodes.ValidationFailed;
            view["message"] = "请求参数校验失败";
            view["status"] = StatusCodes.Status400BadRequest;
            view["traceId"] = RequestTrace.TraceId ?? RequestTrace.Resolve(http);
            view["category"] = Scada.Core.Models.ScadaError.NameOf(Scada.Core.Models.ScadaErrorCategory.Business);
            view["retryable"] = false;
            view["details"] = new Dictionary<string, object?> { ["action"] = action, ["errors"] = result.Errors };
            return Results.Json(view, statusCode: StatusCodes.Status400BadRequest, contentType: ApiProblem.ContentType);
        }
        return Results.Ok(view);
    }

    // 只返回调用者有权查看的条目；其余计入 hidden。
    private static async Task<Dictionary<string, object?>> ViewAsync(ProjectPlan plan, ProjectApplyResult? result, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        var access = await http.GetAccessAsync();
        await using var db = await factory.CreateDbContextAsync(ct);
        var areaIds = await db.Areas.AsNoTracking().ToDictionaryAsync(x => x.Name, x => x.Id, ct);
        bool Visible(PlanEntry e)
        {
            if (e.Section == "roles") return access.HasGlobal(Permission.ManageUsers);
            if (ProjectFormat.GlobalSections.Contains(e.Section)) return access.HasGlobal(Permission.View);
            var ids = e.Areas.Select(a => areaIds.TryGetValue(a, out var id) ? id : -1).Where(x => x > 0).ToArray();
            return ids.Length == 0 ? access.HasGlobal(Permission.View) : ids.Any(a => access.Has(Permission.View, a));
        }
        var visible = plan.Entries.Where(Visible).ToList();
        var impact = result is null ? null : await ProjectImpactAnalyzer.AnalyzeAsync(db, runtimeFactory, visible, ct);
        return new Dictionary<string, object?>
        {
            ["baseSha"] = result?.BaseSha,
            ["versionId"] = result?.VersionId,
            ["saved"] = result?.VersionId is not null,
            ["previewToken"] = result?.PreviewToken,
            ["publish"] = result?.Publish is null ? null : new
            {
                stage = result.Publish.Stage, error = result.Publish.Error, status = result.Publish.Status,
                errorCode = result.Publish.ErrorCode, correlationId = result.Publish.CorrelationId
            },
            ["status"] = result?.Publish?.Status,
            ["verification"] = result?.Verification,
            ["impact"] = impact,
            ["precheck"] = result?.Precheck,
            ["changeReason"] = result?.ChangeReason,
            ["operatorName"] = result?.Operator,
            ["compatibilityUpgrades"] = result?.CompatibilityUpgrades ?? [],
            ["deletedTagReferences"] = result?.DeletedTagReferences ?? [],
            ["counts"] = visible.GroupBy(x => x.Action).ToDictionary(g => g.Key, g => g.Count()),
            ["changeRows"] = ProjectDiffRows.Build(visible),
            ["entries"] = visible.Where(x => x.Action != "unchanged").Select(x => new { x.Section, sectionLabel = ProjectFormat.SectionLabels[x.Section], x.Key, x.FinalKey, x.Action, x.Areas, x.Changes }),
            ["hidden"] = plan.Entries.Count - visible.Count,
            ["errors"] = result?.Errors ?? [],
            ["forbidden"] = result?.Forbidden ?? [],
            ["warnings"] = result?.Warnings ?? plan.Warnings
        };
    }
}
