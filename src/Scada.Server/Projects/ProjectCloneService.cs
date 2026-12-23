using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;

namespace Scada.Server.Projects;

/// <summary>
/// 从模板新建工程（01 工程模板复制）：填写目标站差异参数 → 渲染模板 → 安全裁剪（新设备停用、脚本调度停用、
/// 写测点关闭、凭据/角色不复制）→ 复用工程包事务预览/提交 → 记录源模板版本与对象映射供后续同步使用。
/// </summary>
public sealed class ProjectCloneService(ProjectService projects, IDbContextFactory<ConfigDbContext> factory)
{
    private sealed record PreviewContext(
        IndustryPackManifest Manifest,
        Dictionary<string, string> Parameters,
        ProjectClonePrepared Prepared,
        ProjectApplyResult DryRun);

    private static async Task<PreviewContext> BuildAsync(
        string packId,
        IReadOnlyDictionary<string, string>? parameters,
        AccessContext access,
        int? userId,
        string userName,
        ProjectService projects,
        CancellationToken ct)
    {
        var manifest = BuiltInIndustryPacks.Find(packId) ?? throw new ProjectException("未找到行业模板", 404);
        if (IndustryPackService.Validate(manifest) is string invalid) throw new ProjectException(invalid);
        var values = IndustryPackService.ResolveParameters(manifest, parameters);
        var rendered = IndustryPackService.RenderPayload(manifest.Payload!, values, manifest.Parameters);
        var prepared = ProjectClonePlanner.Prepare(rendered, manifest.Payload!);
        var result = await projects.RunAsync(prepared.Payload, false, ConflictResolution.Skip, null, null, null, true,
            access, userId, userName, $"预览从模板新建工程：{manifest.Name} {manifest.Version}", ct);
        return new PreviewContext(manifest, values, prepared, result);
    }

    private static ProjectClonePreview BuildPreview(PreviewContext ctx)
    {
        var actionByKey = new Dictionary<(string Section, string Key), string>();
        foreach (var entry in ctx.DryRun.Plan.Entries)
        {
            actionByKey.TryAdd((entry.Section, entry.FinalKey), entry.Action);
            if (entry.Key != entry.FinalKey) actionByKey.TryAdd((entry.Section, entry.Key), entry.Action);
        }
        var reviewByKey = ctx.Prepared.ManualReviews
            .GroupBy(review => (review.Section, review.Key))
            .ToDictionary(group => group.Key, group => (IReadOnlyList<string>)group.Select(review => $"{review.Field}：{review.Reason}").ToList());
        var mappings = ctx.Prepared.Objects.Select(item =>
        {
            var action = actionByKey.TryGetValue((item.Section, item.TargetKey), out var raw) ? raw : "unknown";
            var reviews = reviewByKey.TryGetValue((item.Section, item.TargetKey), out var list) ? list : [];
            return new ProjectCloneMapping(item.Section, item.SectionLabel, item.SourceKey, item.TargetKey,
                action, ProjectClonePlanner.ActionLabel(action), item.Areas, reviews);
        }).ToList();
        var errors = ctx.DryRun.Errors.ToList();
        if (mappings.Any(mapping => mapping.Action == "unknown"))
            errors.Add("部分模板对象未能在目标站生成导入动作，请检查模板结构");
        var warnings = ctx.DryRun.Warnings.ToList();
        if (ctx.Prepared.ManualReviews.Count > 0)
            warnings.Add("模板包含脚本或动态地址，已列入人工复核清单，启用前请确认");
        if (ctx.Prepared.PendingBindings.Count > 0)
            warnings.Add("模板包含待绑定项（凭据或未绑定占位符），提交后需在目标站补全");
        var summary = new ProjectCloneSummary(
            mappings.Count,
            mappings.Count(mapping => mapping.Action == "add"),
            mappings.Count(mapping => mapping.Action == "unchanged"),
            mappings.Count(mapping => ProjectClonePlanner.IsConflict(mapping.Action)),
            ctx.Prepared.ExcludedSections.Sum(item => item.Count),
            ctx.Prepared.PendingBindings.Count,
            ctx.Prepared.ManualReviews.Count);
        var ready = errors.Count == 0 && ctx.DryRun.Forbidden.Count == 0 && summary.Conflicts == 0
            && !string.IsNullOrWhiteSpace(ctx.DryRun.PreviewToken);
        return new ProjectClonePreview(
            ctx.Manifest.PackId, ctx.Manifest.Name, ctx.Manifest.Version, ctx.Manifest.Source ?? "",
            ctx.Manifest.Payload is null ? "" : IndustryPackService.Checksum(ctx.Manifest.Payload),
            ctx.Parameters, ctx.DryRun.BaseSha, ctx.DryRun.PreviewToken, mappings, summary,
            ctx.Prepared.PendingBindings.ToList(), ctx.Prepared.ExternalConnections.ToList(),
            ctx.Prepared.ExcludedSections.ToList(), ctx.Prepared.Safety,
            warnings, errors, ctx.DryRun.Forbidden.ToList(), ready);
    }

    public async Task<ProjectClonePreview> PreviewAsync(
        ProjectCloneRequest request, AccessContext access, int? userId, string userName, CancellationToken ct)
    {
        var ctx = await BuildAsync(request.PackId, request.Parameters, access, userId, userName, projects, ct);
        return BuildPreview(ctx);
    }

    public async Task<ProjectCloneCommitResult> CommitAsync(
        ProjectCloneRequest request, AccessContext access, int? userId, string userName, CancellationToken ct)
    {
        var ctx = await BuildAsync(request.PackId, request.Parameters, access, userId, userName, projects, ct);
        var preview = BuildPreview(ctx);
        if (preview.Errors.Count > 0) throw new ProjectException(string.Join("；", preview.Errors), 400);
        if (preview.Forbidden.Count > 0)
            throw new ProjectException("当前账号无权复制模板中的部分对象：" + string.Join("；", preview.Forbidden), 403);
        if (preview.Summary.Conflicts > 0)
            throw new ProjectException(
                $"目标站已存在 {preview.Summary.Conflicts} 项冲突对象（如工站名称重复），请调整参数或清理目标站后重新预览", 409);
        if (string.IsNullOrWhiteSpace(request.BaseSha) || string.IsNullOrWhiteSpace(request.PreviewToken))
            throw new ProjectException("请先预览再提交（缺少 baseSha 或预览凭据）", 400);

        var result = await projects.RunAsync(ctx.Prepared.Payload, false, ConflictResolution.Skip, null,
            request.BaseSha, request.PreviewToken, false, access, userId, userName,
            $"从模板新建工程：{ctx.Manifest.Name} {ctx.Manifest.Version}", ct);
        if (result.Errors.Count > 0)
            return new ProjectCloneCommitResult(result, null, preview.Mappings, preview.Safety);

        int? recordId = null;
        if (result.VersionId is not null)
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var record = new ProjectCloneRecord
            {
                PackId = ctx.Manifest.PackId,
                PackVersion = ctx.Manifest.Version,
                PackSource = ctx.Manifest.Source ?? "",
                PackChecksum = IndustryPackService.Checksum(ctx.Manifest.Payload!),
                ParametersJson = JsonSerializer.Serialize(ctx.Parameters, ProjectFormat.Json),
                MappingJson = JsonSerializer.Serialize(preview.Mappings, ProjectFormat.Json),
                SafetyJson = JsonSerializer.Serialize(preview.Safety, ProjectFormat.Json),
                VersionId = result.VersionId,
                Operator = userName,
                CreatedTs = ScadaTime.NowMs(),
                Notes = $"{ctx.Manifest.Name} {ctx.Manifest.Version} → 目标站新建（配置版本 #{result.VersionId}）"
            };
            db.ProjectCloneRecords.Add(record);
            await db.SaveChangesAsync(ct);
            recordId = record.Id;
        }
        return new ProjectCloneCommitResult(result, recordId, preview.Mappings, preview.Safety);
    }
}
