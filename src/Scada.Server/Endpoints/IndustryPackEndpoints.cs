using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Scada.Server.Auth;
using Scada.Server.Projects;

namespace Scada.Server.Endpoints;

public sealed record IndustryPackRequest(IndustryPackManifest Manifest, string? BaseSha, string? PreviewToken = null, Dictionary<string, string>? Parameters = null);
public sealed record IndustryPackTemplateRequest(Dictionary<string, string>? Parameters, string? BaseSha = null, string? PreviewToken = null);
public sealed record IndustryPackFieldPreviewRequest(IndustryPackManifest? Manifest = null, Dictionary<string, string>? Parameters = null);
public sealed record IndustryPackBatchRequest(
    string PackId,
    IReadOnlyList<string> Targets,
    IReadOnlyDictionary<string, Dictionary<string, string>>? ParametersByTarget = null,
    IndustryPackManifest? Manifest = null);

// 行业资源包：预览与安装复用工程包事务，安装记录单独登记包版本与校验和。
// 同时提供内置行业模板目录（新建项目直接选择）与已安装包导出（拷贝到另一台电脑导入）。
public static class IndustryPackEndpoints
{
    private static readonly ConcurrentDictionary<string, BatchJob> BatchJobs = new();
    private sealed record BatchJob(string JobId, string Owner, IndustryPackBatchProgress Progress,
        IReadOnlyList<IndustryPackRollbackSnapshot> Snapshots, IndustryPackLifecyclePolicy Policy);

    private static Dictionary<string, string> MergeParameters(
        IReadOnlyDictionary<string, Dictionary<string, string>>? byTarget, string target)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (byTarget is not null && byTarget.TryGetValue(target, out var values))
            foreach (var (key, value) in values) result[key] = value;
        return result;
    }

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

        // 生命周期声明与迁移计划：读取 template.json 固化的 lifecycle 节点。
        group.MapGet("/templates/{packId}/lifecycle", async (string packId, IndustryPackService service, CancellationToken ct) =>
        {
            var manifest = BuiltInIndustryPacks.Find(packId);
            if (manifest is null) return ApiProblem.FromStatus(404, "未找到行业模板");
            var policy = IndustryPackLifecyclePolicy.FromJson(manifest.Lifecycle);
            var installed = await service.GetInstalledManifestAsync(packId, ct);
            var fromVersion = installed?.Version ?? "0.0.0";
            List<IndustryPackMigration> plan;
            try { plan = IndustryPackMigrationPlanner.Plan(policy.Migrations, fromVersion, manifest.Version); }
            catch (ProjectException ex) { return ApiProblem.FromStatus(400, ex.Message); }
            return Results.Ok(new
            {
                packId, installedVersion = installed?.Version, targetVersion = manifest.Version,
                policy = new
                {
                    policy.ProtectedParameters, policy.ProtectedFields, policy.FieldPreviewEnabled,
                    policy.FieldPreviewIncludeFields, policy.AcceptanceChecks, policy.AcceptanceRequireAll,
                    policy.SnapshotBeforeUpgrade, policy.PreserveOverrides, policy.MaxSnapshots,
                    policy.ContinueOnFailure, policy.MaxConcurrency, policy.ProgressEvery
                },
                migrations = policy.Migrations, migrationPlan = plan
            });
        }).Produces<object>(200).MarkReadOnlyQuery();

        // 字段级变更预览：兼容性差异 + 现场覆盖项保护标记。
        group.MapPost("/templates/{packId}/field-preview", async (string packId, IndustryPackFieldPreviewRequest request,
            IndustryPackService service, CancellationToken ct) =>
        {
            var candidate = request.Manifest ?? BuiltInIndustryPacks.Find(packId);
            if (candidate is null || candidate.PackId != packId) return ApiProblem.FromStatus(404, "未找到行业模板");
            var policy = IndustryPackLifecyclePolicy.FromJson(candidate.Lifecycle);
            if (!policy.FieldPreviewEnabled) return ApiProblem.FromStatus(400, "该模板未启用字段变更预览");
            var installed = await service.GetInstalledManifestAsync(packId, ct);
            var compatibility = await service.CompatibilityAsync(candidate, ct);
            var currentPackage = installed?.Payload ?? new ProjectPackage();
            var rendered = candidate.Payload ?? new ProjectPackage();
            var overrides = IndustryPackLifecycleEngine.DetectOverrides(currentPackage, rendered, policy.ProtectedFields);
            return Results.Ok(new
            {
                compatibility,
                fields = IndustryPackLifecycleEngine.PreviewFields(compatibility, policy, overrides),
                protectedOverrides = overrides,
                continueOnFailure = policy.ContinueOnFailure
            });
        }).Produces<object>(200).MarkReadOnlyQuery();

        // 批量升级编排：逐台快照 → 预览/安装 → 自动验收；单台失败按策略继续，支持进度查询与一键回滚。
        group.MapPost("/batch-upgrade", async (IndustryPackBatchRequest request, HttpContext http,
            IndustryPackService service, CancellationToken ct) =>
        {
            try
            {
                var candidate = request.Manifest ?? BuiltInIndustryPacks.Find(request.PackId);
                if (candidate is null || candidate.PackId != request.PackId) throw new ProjectException("未找到行业模板", 404);
                if (request.Targets is null || request.Targets.Count == 0) throw new ProjectException("批量升级目标不能为空");
                if (IndustryPackService.ValidateAll(candidate) is { Valid: false } report) return ValidationProblem(report);
                var policy = IndustryPackLifecyclePolicy.FromJson(candidate.Lifecycle);
                var access = await http.GetAccessAsync();
                var userId = http.User.GetUserId();
                var userName = http.User.GetUserName();
                var installed = await service.GetInstalledManifestAsync(candidate.PackId, ct);
                var snapshots = new List<IndustryPackRollbackSnapshot>();
                var runner = new IndustryPackBatchRunner(policy);
                var jobId = Guid.NewGuid().ToString("N");
                var progress = await runner.RunAsync(
                    request.Targets,
                    async (target, token) =>
                    {
                        var targetParams = MergeParameters(request.ParametersByTarget, target);
                        var overrides = IndustryPackLifecycleEngine.DetectOverrides(
                            installed?.Payload ?? new ProjectPackage(), candidate.Payload ?? new ProjectPackage(), policy.ProtectedFields);
                        var snapshot = new IndustryPackRollbackSnapshot(target, candidate.PackId,
                            installed?.Version ?? "", candidate.Version, "",
                            installed?.Payload ?? new ProjectPackage(), overrides,
                            DateTimeOffset.UtcNow.ToString("O"), installed);
                        snapshots.Add(snapshot);
                        return snapshot;
                    },
                    async (target, token) =>
                    {
                        var parameters = MergeParameters(request.ParametersByTarget, target);
                        var preview = await service.PreviewAsync(candidate, access, userId, userName, token, parameters);
                        await service.InstallAsync(candidate, preview.BaseSha, preview.PreviewToken,
                            access, userId, userName, token, parameters);
                        return IndustryPackLifecycleEngine.VerifyAcceptance(candidate, candidate.Payload ?? new ProjectPackage(),
                            policy.AcceptanceChecks, policy.AcceptanceRequireAll);
                    },
                    async (snapshot, token) =>
                    {
                        if (snapshot.BeforeManifest is null) throw new ProjectException("缺少升级前快照，无法自动回滚");
                        var preview = await service.PreviewAsync(snapshot.BeforeManifest, access, userId, userName, token);
                        await service.InstallAsync(snapshot.BeforeManifest, preview.BaseSha, preview.PreviewToken,
                            access, userId, userName, token);
                    },
                    ct: ct);
                BatchJobs[jobId] = new BatchJob(jobId, userName, progress, snapshots, policy);
                return Results.Ok(new { jobId, progress });
            }
            catch (ProjectException ex) { return Problem(ex); }
        }).Produces<object>(200).MarkConfigurationWrite();

        group.MapGet("/batch-upgrade/{jobId}", (string jobId) =>
            BatchJobs.TryGetValue(jobId, out var job)
                ? Results.Ok(new { job.JobId, job.Owner, job.Progress })
                : ApiProblem.FromStatus(404, "未找到批量升级作业")).Produces<object>(200).MarkReadOnlyQuery();

        group.MapPost("/batch-upgrade/{jobId}/rollback", async (string jobId, HttpContext http, IndustryPackService service, CancellationToken ct) =>
        {
            if (!BatchJobs.TryGetValue(jobId, out var job)) return ApiProblem.FromStatus(404, "未找到批量升级作业");
            var restorable = job.Progress.Items.Where(x => x.Succeeded && x.Snapshot?.BeforeManifest is not null)
                .Select(x => x.Snapshot!).ToList();
            if (restorable.Count == 0) return ApiProblem.FromStatus(400, "没有可一键回滚的成功目标（缺少升级前快照）");
            var access = await http.GetAccessAsync();
            var userId = http.User.GetUserId();
            var userName = http.User.GetUserName();
            var restored = await IndustryPackBatchRunner.RollbackAsync(restorable, async (snapshot, token) =>
            {
                var oldManifest = snapshot.BeforeManifest!;
                var preview = await service.PreviewAsync(oldManifest, access, userId, userName, token);
                await service.InstallAsync(oldManifest, preview.BaseSha, preview.PreviewToken,
                    access, userId, userName, token);
            }, ct);
            return Results.Ok(new { jobId, restored, total = restorable.Count });
        }).Produces<object>(200).MarkConfigurationWrite();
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
