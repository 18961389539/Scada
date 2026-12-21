using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Engine.Reports;
using Scada.Server.Auth;
using Scada.Server.Reports;
using Scada.Server.Services;

namespace Scada.Server.Endpoints;

public sealed record ReportTemplateRequest(string Name, ReportPeriod Period, int AreaId, string? ShiftStarts, List<ReportColumn>? Columns,
    bool ScheduleEnabled, int? ScheduleDelayMin, int? EmailChannelId, string? EmailRecipients, long Revision = 0);
public sealed record ReportGenerateRequest(long? At, string? Reason = null);
// 生成前预览：服务端解析出的目标周期起止与将产生的版本号，供确认框展示（周期与版本以服务端为准）。
// FromText/ToText 按工厂时区格式化，异地查看时与实际划界一致。
public sealed record ReportGeneratePreview(string PeriodKey, long FromTs, long ToTs, string FromText, string ToText, int Version, int ExistingVersions);
public sealed record ReportRevisionRequest(long? At, string? Reason);
public sealed record ReportRevisionPreviewRequest(long? At, string? Reason);
public sealed record ReportRevisionResult(long Id, long RunId, int Version, object Run, ReportDiff Diff);
public sealed record ReportJobRequest(int TemplateId, long? At, long? RevisionOfRunId, string? Reason);
public sealed record ReportRunRevisionJobRequest(string? Reason);
public sealed record ReportJobView(long Id, int TemplateId, string TemplateName, int AreaId, string PeriodKey, long FromTs, long ToTs,
    long? AtTs, string Trigger, int? RequestedById, string RequestedBy, long RequestedTs, string Status, int Progress, string Stage,
    int Attempts, string Error, long? RunId, long? StartedTs, long? CompletedTs, long? CancelledTs, long? RevisionOfRunId, string RevisionReason);

// 报表模板与归档：模板按区域 Configure 管理（差分审计）；生成需 Configure；查看/下载需区域 View。
// 已生成报表只追加不修改：无修改/删除接口，下载时校验 SHA256。
public static class ReportTemplateEndpoints
{
    private static object View(ReportTemplate t) => new
    {
        t.Id, t.Name, t.Period, t.AreaId, t.ShiftStarts, columns = ReportTemplates.Columns(t.ColumnsJson), t.ScheduleEnabled, t.ScheduleDelayMin,
        t.EmailChannelId, t.EmailRecipients, t.Revision, t.UpdatedTs
    };
    private static object RunView(ReportRun r) => RunView(r, null);
    private static object RunView(ReportRun r, string? approvalStatus) => new
    {
        r.Id, r.TemplateId, r.TemplateName, r.TemplateRevision, r.AreaId, r.PeriodKey, r.FromTs, r.ToTs, r.Version, r.Trigger, r.GeneratedBy, r.GeneratedTs, r.XlsxSha256, r.PdfSha256, r.PurgedTs,
        signed = r.XlsxSignature is not null && r.PdfSignature is not null, r.SignerThumbprint, r.SignerSubject, r.SignedTs, r.SignatureError, approvalStatus,
        templateVersion = r.TemplateRevision, r.CalendarVersion, r.DataCutoffTs, dataCutoffTime = r.DataCutoffTs,
        r.GapDurationMs, gapDuration = r.GapDurationMs, gapMinutes = Math.Round(r.GapDurationMs / 60_000d, 2),
        r.AggregationProgress, r.AggregationUpdatedTs, r.RevisionOfRunId, r.RevisionReason,
        isRevision = r.RevisionOfRunId is not null, hasDiff = !string.IsNullOrWhiteSpace(r.RevisionDiffJson) && r.RevisionDiffJson != "{}"
    };

    public static ReportJobView JobView(ReportJob j) => new(j.Id, j.TemplateId, j.TemplateName, j.AreaId, j.PeriodKey, j.FromTs, j.ToTs,
        j.AtTs, j.Trigger, j.RequestedById, j.RequestedBy, j.RequestedTs, j.Status.ToString(), j.Progress, j.Stage,
        j.Attempts, j.Error, j.RunId, j.StartedTs, j.CompletedTs, j.CancelledTs, j.RevisionOfRunId, j.RevisionReason);

    public static void MapReportTemplateEndpoints(this IEndpointRouteBuilder app)
    {
        var templates = app.MapGroup("/api/report-templates").RequireAuthorization().AddEndpointFilter<AuditFailuresFilter>();
        templates.MapGet("", async (HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            await using var db = await factory.CreateDbContextAsync(ct);
            return Results.Ok((await db.ReportTemplates.AsNoTracking().OrderBy(x => x.Name).ToListAsync(ct)).Where(x => access.Has(Permission.View, x.AreaId)).Select(View));
        });
        templates.MapPost("", (ReportTemplateRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, ReportTemplateCommandService commands, CancellationToken ct) =>
            SaveAsync(null, request, http, factory, runtimeFactory, commands, ct)).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();
        templates.MapPut("/{id:int}", (int id, ReportTemplateRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, ReportTemplateCommandService commands, CancellationToken ct) =>
            SaveAsync(id, request, http, factory, runtimeFactory, commands, ct)).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();
        templates.MapDelete("/{id:int}", async (int id, long revision, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var template = await db.ReportTemplates.SingleOrDefaultAsync(x => x.Id == id, ct);
            if (template is null) return Results.NotFound();
            if (!(await http.GetAccessAsync()).Has(Permission.Configure, template.AreaId))
                return await Audit.ForbidAsync(http, $"删除报表模板 #{id}", "无权配置该区域的报表", "ReportTemplate", id);
            if (template.Revision != revision) return ApiProblem.Conflict("模板已被修改，请重新读取后核对");
            db.ReportTemplates.Remove(template); await db.SaveChangesAsync(ct);
            return Results.NoContent(); // 已生成报表保留
        }).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();
        templates.MapPost("/{id:int}/generate", async (int id, ReportGenerateRequest? request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, ReportArchiveService archive, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var template = await db.ReportTemplates.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
            if (template is null) return Results.NotFound();
            if (!(await http.GetAccessAsync()).Has(Permission.Configure, template.AreaId))
                return await Audit.ForbidAsync(http, $"生成报表 #{id}", "无权生成该区域的报表", "ReportTemplate", id);
            // 默认生成上一个完整周期。
            var at = request?.At ?? ReportPeriods.Previous(template.Period, template.ShiftStarts, ScadaTime.NowMs(), archive.Zone).From;
            var reason = request?.Reason?.Trim() ?? "";
            var (periodKey, _, _) = ReportPeriods.Range(template.Period, template.ShiftStarts, at, archive.Zone);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var baseRun = await runtime.ReportRuns.AsNoTracking().Where(x => x.TemplateId == id && x.PeriodKey == periodKey)
                .OrderByDescending(x => x.Version).FirstOrDefaultAsync(ct);
            if (baseRun is not null && (reason.Length > 0 || await runtime.ReportApprovals.AnyAsync(
                a => a.RunId == baseRun.Id && a.Step == "approve" && a.Decision == "approved", ct)))
            {
                // 已批准归档在补传后重新生成：若区间数据已变化，自动转为修订版并保留原版与签批。
                var revisionReason = reason.Length > 0 ? reason : "补传或数据更新导致归档区间发生变化";
                try
                {
                    if (reason.Length == 0)
                    {
                        var preview = await archive.PreviewRevisionAsync(baseRun, revisionReason, ct);
                        if (!preview.HasChanges)
                        {
                            var plain = await archive.GenerateAsync(template, at, "manual", http.User.GetUserId(), http.User.GetUserName(), ct);
                            return Results.Created($"/api/report-runs/{plain.Id}", RunView(plain));
                        }
                    }
                    var (run, diff) = await archive.GenerateRevisionAsync(baseRun, revisionReason, http.User.GetUserId(), http.User.GetUserName(), ct);
                    return Results.Created($"/api/report-runs/{run.Id}", new ReportRevisionResult(run.Id, run.Id, run.Version, RunView(run), diff));
                }
                catch (ReportRevisionException ex) { return EndpointHelpers.BadRequest(ex.Message); }
            }
            try
            {
                var run = await archive.GenerateAsync(template, at, "manual", http.User.GetUserId(), http.User.GetUserName(), ct);
                return Results.Created($"/api/report-runs/{run.Id}", RunView(run));
            }
            catch (ReportTemplateException ex) { return EndpointHelpers.BadRequest(ex.Message); }
        }).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();
        // 生成前预览：目标周期（默认上一个完整周期）的起止与将产生的版本号由服务端解析并返回，
        // 避免前端用“页面已加载的归档数”推断，异地/分页场景下与实际归档不一致。
        templates.MapGet("/{id:int}/generate-preview", async (int id, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, ReportArchiveService archive, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var template = await db.ReportTemplates.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
            if (template is null) return Results.NotFound();
            if (!(await http.GetAccessAsync()).Has(Permission.Configure, template.AreaId))
                return await Audit.ForbidAsync(http, $"预览生成报表 #{id}", "无权生成该区域的报表", "ReportTemplate", id);
            var (key, from, to) = ReportPeriods.Previous(template.Period, template.ShiftStarts, ScadaTime.NowMs(), archive.Zone);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var existing = await runtime.ReportRuns.AsNoTracking().Where(x => x.TemplateId == id && x.PeriodKey == key).MaxAsync(x => (int?)x.Version, ct) ?? 0;
            return Results.Ok(new ReportGeneratePreview(key, from, to, LocalText(from, archive.Zone), LocalText(to, archive.Zone), existing + 1, existing));
        }).RequireAuthorization(AccessPolicies.Configure).Produces<ReportGeneratePreview>();

        // 模板周期修订预览/生成：补传后重新计算并与该周期最新归档比较，生成修订版而不覆盖原版。
        templates.MapPost("/{id:int}/revision-preview", async (int id, ReportRevisionPreviewRequest? request, HttpContext http,
            IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
            ReportArchiveService archive, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var template = await db.ReportTemplates.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
            if (template is null) return Results.NotFound();
            if (!(await http.GetAccessAsync()).Has(Permission.View, template.AreaId))
                return await Audit.ForbidAsync(http, $"预览修订报表 #{id}", "无权查看该区域的报表", "ReportTemplate", id);
            var at = request?.At ?? ReportPeriods.Previous(template.Period, template.ShiftStarts, ScadaTime.NowMs(), archive.Zone).From;
            var (key, _, _) = ReportPeriods.Range(template.Period, template.ShiftStarts, at, archive.Zone);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var baseRun = await runtime.ReportRuns.AsNoTracking().Where(x => x.TemplateId == id && x.PeriodKey == key)
                .OrderByDescending(x => x.Version).FirstOrDefaultAsync(ct);
            if (baseRun is null) return EndpointHelpers.BadRequest("该周期尚无归档报表，无法预览修订");
            try { return Results.Ok(await archive.PreviewRevisionAsync(baseRun, request?.Reason, ct)); }
            catch (ReportRevisionException ex) { return EndpointHelpers.BadRequest(ex.Message); }
            catch (ReportTemplateException ex) { return EndpointHelpers.BadRequest(ex.Message); }
        }).Produces<ReportDiff>().MarkReadOnlyQuery();

        templates.MapPost("/{id:int}/revisions", async (int id, ReportRevisionRequest? request, HttpContext http,
            IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
            ReportArchiveService archive, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var template = await db.ReportTemplates.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
            if (template is null) return Results.NotFound();
            if (!(await http.GetAccessAsync()).Has(Permission.Configure, template.AreaId))
                return await Audit.ForbidAsync(http, $"修订报表 #{id}", "无权修订该区域的报表", "ReportTemplate", id);
            var reason = request?.Reason?.Trim() ?? "";
            if (reason.Length == 0) return EndpointHelpers.BadRequest("请填写修订理由");
            var at = request?.At ?? ReportPeriods.Previous(template.Period, template.ShiftStarts, ScadaTime.NowMs(), archive.Zone).From;
            var (key, _, _) = ReportPeriods.Range(template.Period, template.ShiftStarts, at, archive.Zone);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var baseRun = await runtime.ReportRuns.AsNoTracking().Where(x => x.TemplateId == id && x.PeriodKey == key)
                .OrderByDescending(x => x.Version).FirstOrDefaultAsync(ct);
            if (baseRun is null) return EndpointHelpers.BadRequest("该周期尚无归档报表，无法生成修订版");
            try
            {
                var (run, diff) = await archive.GenerateRevisionAsync(baseRun, reason, http.User.GetUserId(), http.User.GetUserName(), ct);
                return Results.Created($"/api/report-runs/{run.Id}", new ReportRevisionResult(run.Id, run.Id, run.Version, RunView(run), diff));
            }
            catch (ReportRevisionException ex) { return EndpointHelpers.BadRequest(ex.Message); }
            catch (ReportTemplateException ex) { return EndpointHelpers.BadRequest(ex.Message); }
        }).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite().Produces<ReportRevisionResult>(StatusCodes.Status201Created);

        // 大报表作业：入队后立即返回作业号，由后台队列串行执行；支持进度查询、取消与重试。
        templates.MapPost("/{id:int}/jobs", async (int id, ReportJobRequest? request, HttpContext http,
            IDbContextFactory<ConfigDbContext> factory, ReportJobService jobs, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var template = await db.ReportTemplates.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
            if (template is null) return Results.NotFound();
            if (!(await http.GetAccessAsync()).Has(Permission.Configure, template.AreaId))
                return await Audit.ForbidAsync(http, $"排队生成报表 #{id}", "无权生成该区域的报表", "ReportTemplate", id);
            var job = await jobs.EnqueueAsync(template, request?.At, "manual", http.User.GetUserId(), http.User.GetUserName(), ct,
                request?.RevisionOfRunId, request?.Reason);
            return Results.Accepted($"/api/report-jobs/{job.Id}", JobView(job));
        }).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite().Produces<ReportJobView>(StatusCodes.Status202Accepted);

        var runs = app.MapGroup("/api/report-runs").RequireAuthorization();
        runs.MapGet("", async (int? templateId, int? take, long? before, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var query = runtime.ReportRuns.AsNoTracking();
            if (templateId is int t) query = query.Where(x => x.TemplateId == t);
            if (access.AreasWith(Permission.View) is { } areas) { var allowed = areas.ToArray(); query = query.Where(x => allowed.Contains(x.AreaId)); }
            if (before is long cursor) query = query.Where(x => x.Id < cursor);
            var pageSize = Math.Clamp(take ?? 200, 1, 1000);
            var visible = await query.OrderByDescending(x => x.Id).Take(pageSize + 1).ToListAsync(ct);
            var more = visible.Count > pageSize;
            if (more) visible.RemoveAt(visible.Count - 1);
            EndpointHelpers.MarkPage(http, more, visible.Count > 0 ? visible[^1].Id : null);
            var ids = visible.Select(x => x.Id).ToList();
            var approvals = (await runtime.ReportApprovals.AsNoTracking().Where(x => ids.Contains(x.RunId)).ToListAsync(ct)).ToLookup(x => x.RunId);
            return Results.Ok(visible.Select(r => RunView(r, ReportSigningEndpoints.Status([.. approvals[r.Id]]))));
        });
        runs.MapGet("/{id:long}", async (long id, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var run = await runtime.ReportRuns.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
            if (run is null || !(await http.GetAccessAsync()).Has(Permission.View, run.AreaId)) return Results.NotFound();
            var table = JsonNode.Parse(run.DataJson) ?? new JsonObject();
            ReportNumbers.ApplyDisplay(table);
            return Results.Ok(new { run = RunView(run), table = JsonSerializer.Deserialize<JsonElement>(table.ToJsonString()) });
        });
        runs.MapGet("/{id:long}/download", async (long id, string? format, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, ReportArchiveService archive, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var run = await runtime.ReportRuns.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
            if (run is null || !(await http.GetAccessAsync()).Has(Permission.View, run.AreaId)) return Results.NotFound();
            if (run.PurgedTs is not null) return ApiProblem.FromStatus(410, "归档文件已按保留期删除，仅保留记录与数据快照");
            var pdf = string.Equals(format, "pdf", StringComparison.OrdinalIgnoreCase);
            var (bytes, exists, hashOk, signature) = await archive.ReadCheckedAsync(run, pdf ? "pdf" : "xlsx", ct);
            if (bytes is null)
            {
                var reason = !exists ? "归档文件缺失" : !hashOk ? "SHA256 校验不一致" : "数字签名无效：" + signature.Error;
                await Audit.FailedAsync(runtimeFactory, http, $"下载报表 #{id}", reason, ct, "ReportRun", id);
                return ApiProblem.FromStatus(409, reason + "，可能已被篡改");
            }
            // 验证结果随响应头返回（未签名的旧报表照常下载，但标明 unsigned）。
            http.Response.Headers["X-Report-Signature"] = signature.Present ? "valid" : "unsigned";
            return Results.File(bytes, pdf ? "application/pdf" : "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                FileName(run, pdf ? "pdf" : "xlsx"));
        });
        // 修订预览：按原归档的模板快照与周期重新计算，只返回差异，不写文件、不改动原版。
        async Task<IResult> PreviewRevision(long id, string? reason, HttpContext http,
            IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
            ReportArchiveService archive, CancellationToken ct)
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var run = await runtime.ReportRuns.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
            if (run is null || !(await http.GetAccessAsync()).Has(Permission.View, run.AreaId)) return Results.NotFound();
            try { return Results.Ok(await archive.PreviewRevisionAsync(run, reason, ct)); }
            catch (ReportRevisionException ex) { return EndpointHelpers.BadRequest(ex.Message); }
            catch (ReportTemplateException ex) { return EndpointHelpers.BadRequest(ex.Message); }
        }
        runs.MapGet("/{id:long}/revision-preview", async (long id, string? reason, HttpContext http,
            IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
            ReportArchiveService archive, CancellationToken ct) =>
            await PreviewRevision(id, reason, http, factory, runtimeFactory, archive, ct)).Produces<ReportDiff>();
        runs.MapPost("/{id:long}/revision-preview", async (long id, ReportRevisionPreviewRequest? request, HttpContext http,
            IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
            ReportArchiveService archive, CancellationToken ct) =>
            await PreviewRevision(id, request?.Reason, http, factory, runtimeFactory, archive, ct)).Produces<ReportDiff>().MarkReadOnlyQuery();

        // 生成修订版：保留原归档文件与原签批；修订版为同周期下一版本，拥有独立文件、签名与签批记录。
        runs.MapPost("/{id:long}/revisions", async (long id, ReportRevisionRequest? request, HttpContext http,
            IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
            ReportArchiveService archive, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var baseRun = await runtime.ReportRuns.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
            if (baseRun is null) return Results.NotFound();
            if (!(await http.GetAccessAsync()).Has(Permission.Configure, baseRun.AreaId))
                return await Audit.ForbidAsync(http, $"生成报表修订版 #{id}", "无权修订该区域的报表", "ReportRun", id);
            var reason = request?.Reason?.Trim() ?? "";
            if (reason.Length == 0) return EndpointHelpers.BadRequest("请填写修订理由");
            try
            {
                var (run, diff) = await archive.GenerateRevisionAsync(baseRun, reason, http.User.GetUserId(), http.User.GetUserName(), ct);
                return Results.Created($"/api/report-runs/{run.Id}", new ReportRevisionResult(run.Id, run.Id, run.Version, RunView(run), diff));
            }
            catch (ReportRevisionException ex) { return EndpointHelpers.BadRequest(ex.Message); }
            catch (ReportTemplateException ex) { return EndpointHelpers.BadRequest(ex.Message); }
        }).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite().Produces<ReportRevisionResult>(StatusCodes.Status201Created);

        runs.MapGet("/{id:long}/diff", async (long id, long? baseId, HttpContext http,
            IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var current = await runtime.ReportRuns.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
            var access = await http.GetAccessAsync();
            if (current is null || !access.Has(Permission.View, current.AreaId)) return Results.NotFound();
            var targetBaseId = baseId ?? current.RevisionOfRunId;
            if (targetBaseId is not long bid) return EndpointHelpers.BadRequest("该报表没有可对比的基准版本");
            var baseRun = await runtime.ReportRuns.AsNoTracking().SingleOrDefaultAsync(x => x.Id == bid, ct);
            if (baseRun is null || !access.Has(Permission.View, baseRun.AreaId)) return Results.NotFound();
            return Results.Ok(ReportDiffBuilder.BuildBetween(baseRun, current, current.RevisionReason));
        }).Produces<ReportDiff>();

        runs.MapPost("/{id:long}/revision-jobs", async (long id, ReportRunRevisionJobRequest? request, HttpContext http,
            IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
            ReportJobService jobs, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var baseRun = await runtime.ReportRuns.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
            if (baseRun is null) return Results.NotFound();
            if (!(await http.GetAccessAsync()).Has(Permission.Configure, baseRun.AreaId))
                return await Audit.ForbidAsync(http, $"排队生成报表修订版 #{id}", "无权修订该区域的报表", "ReportRun", id);
            var reason = request?.Reason?.Trim() ?? "";
            if (reason.Length == 0) return EndpointHelpers.BadRequest("请填写修订理由");
            var template = ReportArchiveService.TemplateFromRun(baseRun);
            var job = await jobs.EnqueueAsync(template, baseRun.FromTs, "revision", http.User.GetUserId(), http.User.GetUserName(), ct, baseRun.Id, reason);
            return Results.Accepted($"/api/report-jobs/{job.Id}", JobView(job));
        }).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite().Produces<ReportJobView>(StatusCodes.Status202Accepted);

        ReportSigningEndpoints.Map(runs);

        // 报表作业：查询进度、取消与重试。
        var jobsGroup = app.MapGroup("/api/report-jobs").RequireAuthorization().AddEndpointFilter<AuditFailuresFilter>();
        jobsGroup.MapGet("", async (int? templateId, string? status, HttpContext http,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var query = runtime.ReportJobs.AsNoTracking();
            if (templateId is int tid) query = query.Where(x => x.TemplateId == tid);
            if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<ReportJobStatus>(status, true, out var st)) query = query.Where(x => x.Status == st);
            if (access.AreasWith(Permission.View) is { } areas) { var allowed = areas.ToArray(); query = query.Where(x => allowed.Contains(x.AreaId)); }
            var rows = await query.OrderByDescending(x => x.Id).Take(200).ToListAsync(ct);
            return Results.Ok(rows.Select(JobView));
        }).Produces<List<ReportJobView>>();
        jobsGroup.MapGet("/{id:long}", async (long id, HttpContext http, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var job = await runtime.ReportJobs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
            if (job is null || !(await http.GetAccessAsync()).Has(Permission.View, job.AreaId)) return Results.NotFound();
            return Results.Ok(JobView(job));
        }).Produces<ReportJobView>();
        jobsGroup.MapPost("", async (ReportJobRequest request, HttpContext http,
            IDbContextFactory<ConfigDbContext> factory, ReportJobService jobs, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var template = await db.ReportTemplates.AsNoTracking().SingleOrDefaultAsync(x => x.Id == request.TemplateId, ct);
            if (template is null) return Results.NotFound();
            if (!(await http.GetAccessAsync()).Has(Permission.Configure, template.AreaId))
                return await Audit.ForbidAsync(http, $"排队生成报表 #{template.Id}", "无权生成该区域的报表", "ReportTemplate", template.Id);
            var job = await jobs.EnqueueAsync(template, request.At, "manual", http.User.GetUserId(), http.User.GetUserName(), ct,
                request.RevisionOfRunId, request.Reason);
            return Results.Accepted($"/api/report-jobs/{job.Id}", JobView(job));
        }).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite().Produces<ReportJobView>(StatusCodes.Status202Accepted);
        jobsGroup.MapPost("/{id:long}/cancel", async (long id, HttpContext http,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, ReportJobService jobs, CancellationToken ct) =>
        {
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var job = await runtime.ReportJobs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
            if (job is null) return Results.NotFound();
            if (!(await http.GetAccessAsync()).Has(Permission.Configure, job.AreaId))
                return await Audit.ForbidAsync(http, $"取消报表作业 #{id}", "无权取消该区域的报表作业", "ReportJob", id);
            var (updated, error) = await jobs.CancelAsync(id, ct);
            if (updated is null) return Results.NotFound();
            if (error is not null) return ApiProblem.Conflict(error);
            return Results.Ok(JobView(updated));
        }).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite().Produces<ReportJobView>();
        jobsGroup.MapPost("/{id:long}/retry", async (long id, HttpContext http,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, ReportJobService jobs, CancellationToken ct) =>
        {
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var job = await runtime.ReportJobs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
            if (job is null) return Results.NotFound();
            if (!(await http.GetAccessAsync()).Has(Permission.Configure, job.AreaId))
                return await Audit.ForbidAsync(http, $"重试报表作业 #{id}", "无权重试该区域的报表作业", "ReportJob", id);
            var (updated, error) = await jobs.RetryAsync(id, ct);
            if (updated is null) return Results.NotFound();
            if (error is not null) return ApiProblem.Conflict(error);
            return Results.Ok(JobView(updated));
        }).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite().Produces<ReportJobView>();
    }

    internal static string FileName(ReportRun run, string ext) => $"{run.TemplateName}_{run.PeriodKey.Replace(':', '-').Replace(' ', '_')}_v{run.Version}.{ext}";

    // 周期起止按工厂时区、中性数字格式呈现，异地查看时与后端划界一致。
    private static string LocalText(long ts, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(ts), zone).ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);

    private static async Task<IResult> SaveAsync(int? id, ReportTemplateRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, ReportTemplateCommandService commands, CancellationToken ct)
    {
        var access = await http.GetAccessAsync();
        var action = id is null ? $"创建报表模板：{request.Name}" : $"修改报表模板 #{id}";
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        if (id is int current)
        {
            var existing = await db.ReportTemplates.AsNoTracking().SingleOrDefaultAsync(x => x.Id == current, ct);
            if (existing is null) return Results.NotFound();
            if (!access.Has(Permission.Configure, existing.AreaId)) return await Audit.ForbidAsync(http, action, "无权配置该区域的报表", "ReportTemplate", current);
        }
        if (!access.Has(Permission.Configure, request.AreaId)) return await Audit.ForbidAsync(http, action, $"无权配置区域 #{request.AreaId}", "Area", request.AreaId);
        var columns = request.Columns ?? [];
        // 列引用的测点须可查看；计算任务须存在且其区域可查看。
        var hidden = columns.Where(c => c.TagId is int t && c.Kind <= ReportColumnKind.TagSum && !access.CanTag(Permission.View, t)).Select(c => c.TagId!.Value).Distinct().ToArray();
        if (hidden.Length > 0) return await Audit.ForbidAsync(http, action, $"引用了无权查看的测点：{string.Join(",", hidden)}", "ReportTemplate", id);
        foreach (var column in columns.Where(c => c.Kind == ReportColumnKind.CalcSnapshot))
        {
            if (column.JobId is not int jobId) continue;
            var job = await db.CalcJobs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == jobId, ct);
            if (job is not null && !access.Has(Permission.View, job.AreaId))
                return await Audit.ForbidAsync(http, action, $"无权查看计算任务 #{job.Id}", "ReportTemplate", id);
        }
        var result = await commands.SaveAsync(db, runtime, id, request.Name, request.Period, request.AreaId, request.ShiftStarts, columns,
            request.ScheduleEnabled, request.ScheduleDelayMin, request.EmailChannelId, request.EmailRecipients, request.Revision,
            http.User.GetUserName(), http.User.GetUserId(), ct);
        if (result.Success)
            return result.Created ? Results.Created($"/api/report-templates/{result.Template!.Id}", View(result.Template)) : Results.Ok(View(result.Template!));
        return result.Error switch
        {
            ReportTemplateCommandError.NotFound => Results.NotFound(),
            ReportTemplateCommandError.Conflict or ReportTemplateCommandError.DuplicateName => ApiProblem.Conflict(result.Message!),
            _ => EndpointHelpers.BadRequest(result.Message ?? "报表模板无效")
        };
    }
}
