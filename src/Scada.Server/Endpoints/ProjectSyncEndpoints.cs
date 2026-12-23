using System.Text;
using System.Text.Json;
using Scada.Server.Auth;
using Scada.Server.Projects;

namespace Scada.Server.Endpoints;

// 跨站同步（07）：同型号母版基线、目标站注册/快照/锁定、三方比较预览、生成离线升级包、现场应用回执确认与回执下载。
// 全部要求全局配置权限；预览只生成计划不改变站点状态，生成升级包只写待应用回执，
// 只有现场回传应用回执并校验成功才推进已应用基线与现场快照；锁定字段变化会使旧计划失效。
public static class ProjectSyncEndpoints
{
    public static void MapProjectSyncEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/project-sync").RequireAuthorization(AccessPolicies.GlobalConfigure)
            .AddEndpointFilter<AuditFailuresFilter>();

        group.MapGet("/baselines", async (string? baselineKey, ProjectSyncService service, CancellationToken ct) =>
            Results.Ok(await service.ListBaselinesAsync(baselineKey, ct))).Produces<IReadOnlyList<ProjectSyncBaselineView>>(200).MarkReadOnlyQuery();

        group.MapGet("/baselines/{id:int}", async (int id, ProjectSyncService service, CancellationToken ct) =>
        {
            var detail = await service.GetBaselineAsync(id, ct);
            return detail is null ? Results.NotFound() : Results.Ok(detail);
        }).Produces<ProjectSyncBaselineDetail>(200).MarkReadOnlyQuery();

        group.MapPost("/baselines", async (ProjectSyncBaselineRequest request, HttpContext http, ProjectSyncService service, CancellationToken ct) =>
        {
            try { return Results.Created("/api/project-sync/baselines", await service.CreateBaselineAsync(request, http.User.GetUserName(), ct)); }
            catch (ProjectException ex) { return ApiProblem.FromStatus(ex.Status, ex.Message); }
        }).Produces<ProjectSyncBaselineView>(201).MarkConfigurationWrite();

        group.MapGet("/sites", async (ProjectSyncService service, CancellationToken ct) =>
            Results.Ok(await service.ListSitesAsync(ct))).Produces<IReadOnlyList<ProjectSyncSiteView>>(200).MarkReadOnlyQuery();

        group.MapPost("/sites", async (ProjectSyncSiteRequest request, HttpContext http, ProjectSyncService service, CancellationToken ct) =>
        {
            try { return Results.Ok(await service.RegisterSiteAsync(request, http.User.GetUserName(), ct)); }
            catch (ProjectException ex) { return ApiProblem.FromStatus(ex.Status, ex.Message); }
        }).Produces<ProjectSyncSiteView>(200).MarkConfigurationWrite();

        group.MapPost("/sites/{siteId}/snapshot", async (string siteId, ProjectSyncSnapshotRequest request, HttpContext http, ProjectSyncService service, CancellationToken ct) =>
        {
            try { return Results.Ok(await service.UpdateSnapshotAsync(siteId, request, http.User.GetUserName(), ct)); }
            catch (ProjectException ex) { return ApiProblem.FromStatus(ex.Status, ex.Message); }
        }).Produces<ProjectSyncSiteView>(200).MarkConfigurationWrite();

        group.MapPut("/sites/{siteId}/locks", async (string siteId, ProjectSyncLocksRequest request, HttpContext http, ProjectSyncService service, CancellationToken ct) =>
        {
            try { return Results.Ok(await service.UpdateLocksAsync(siteId, request, http.User.GetUserName(), ct)); }
            catch (ProjectException ex) { return ApiProblem.FromStatus(ex.Status, ex.Message); }
        }).Produces<ProjectSyncSiteView>(200).MarkConfigurationWrite();

        group.MapPut("/sites/{siteId}/enabled", async (string siteId, ProjectSyncEnabledRequest request, HttpContext http, ProjectSyncService service, CancellationToken ct) =>
        {
            try { return Results.Ok(await service.SetEnabledAsync(siteId, request.Enabled, http.User.GetUserName(), ct)); }
            catch (ProjectException ex) { return ApiProblem.FromStatus(ex.Status, ex.Message); }
        }).Produces<ProjectSyncSiteView>(200).MarkConfigurationWrite();

        group.MapPost("/plans/preview", async (ProjectSyncPreviewRequest request, HttpContext http, ProjectSyncService service, CancellationToken ct) =>
        {
            try { return Results.Ok(await service.PreviewAsync(request, http.User.GetUserName(), ct)); }
            catch (ProjectException ex) { return ApiProblem.FromStatus(ex.Status, ex.Message); }
        }).Produces<ProjectSyncPlanView>(200).MarkReadOnlyQuery();

        group.MapGet("/plans/{planId}", async (string planId, ProjectSyncService service, CancellationToken ct) =>
        {
            var plan = await service.GetPlanAsync(planId, ct);
            return plan is null ? Results.NotFound() : Results.Ok(plan);
        }).Produces<ProjectSyncPlanView>(200).MarkReadOnlyQuery();

        group.MapPost("/plans/{planId}/publish", async (string planId, ProjectSyncPublishRequest? request, HttpContext http, ProjectSyncService service, CancellationToken ct) =>
        {
            try { return Results.Ok(await service.PublishAsync(planId, request?.Note, http.User.GetUserName(), ct)); }
            catch (ProjectException ex) { return ApiProblem.FromStatus(ex.Status, ex.Message); }
        }).Produces<ProjectSyncPublishResult>(200).MarkConfigurationWrite();

        group.MapPost("/receipts/{receiptId}/apply", async (string receiptId, ProjectSyncApplyReceiptRequest request, HttpContext http, ProjectSyncService service, CancellationToken ct) =>
        {
            try { return Results.Ok(await service.ConfirmApplyAsync(receiptId, request, http.User.GetUserName(), ct)); }
            catch (ProjectException ex) { return ApiProblem.FromStatus(ex.Status, ex.Message); }
        }).Produces<ProjectSyncApplyResult>(200).MarkConfigurationWrite();

        // 也支持直接上传现场导出的应用回执 JSON（回执号在请求体中）。
        group.MapPost("/receipts/apply", async (ProjectSyncApplyReceiptRequest request, HttpContext http, ProjectSyncService service, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.ReceiptId)) return ApiProblem.FromStatus(400, "缺少回执编号");
            try { return Results.Ok(await service.ConfirmApplyAsync(request.ReceiptId, request, http.User.GetUserName(), ct)); }
            catch (ProjectException ex) { return ApiProblem.FromStatus(ex.Status, ex.Message); }
        }).Produces<ProjectSyncApplyResult>(200).MarkConfigurationWrite();

        group.MapGet("/sites/{siteId}/receipts", async (string siteId, ProjectSyncService service, CancellationToken ct) =>
            Results.Ok(await service.ListReceiptsAsync(siteId, ct))).Produces<IReadOnlyList<ProjectSyncReceiptView>>(200).MarkReadOnlyQuery();

        group.MapGet("/receipts/{receiptId}/package", async (string receiptId, ProjectSyncService service, CancellationToken ct) =>
        {
            var found = await service.GetReceiptAsync(receiptId, ct);
            if (found is null) return Results.NotFound();
            var (receipt, _) = found.Value;
            return Results.File(Encoding.UTF8.GetBytes(receipt.PackageJson), "application/json", $"sync-receipt-{receipt.ReceiptId}.json");
        }).Produces<ProjectPackage>(200).MarkReadOnlyQuery();

        group.MapGet("/receipts/{receiptId}/snapshot", async (string receiptId, ProjectSyncService service, CancellationToken ct) =>
        {
            var found = await service.GetReceiptAsync(receiptId, ct);
            if (found is null) return Results.NotFound();
            var (_, snapshot) = found.Value;
            if (snapshot is null) return Results.NotFound();
            return Results.File(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(snapshot, ProjectFormat.Pretty)),
                "application/json", $"sync-snapshot-{receiptId}.json");
        }).Produces<ProjectPackage>(200).MarkReadOnlyQuery();
    }
}
