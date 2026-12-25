using Microsoft.EntityFrameworkCore;
using Scada.Core.Configuration;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Engine.Oee;
using Scada.Engine.OeeCost;
using Scada.Server.Auth;
using Scada.Server.Oee.Validators;
using Scada.Server.Services;

namespace Scada.Server.Endpoints;

public sealed record OeeImprovementProjectRequest(
    string Name, string Type, int LineId, int? DeviceId, string? DeviceName, string? Description,
    long BaselineFrom, long BaselineTo, long AfterFrom, long AfterTo, decimal InvestmentAmount,
    string? Status = null, long? CompletedTs = null);

public sealed record OeeImprovementProjectDeleteResult(bool Deleted, int Id);
public sealed record OeeImprovementReportEnsureResult(bool Generated, string? Month);

// 生产损失金额分析 API：损失成本配置（JSON 文件）、金额/产量/时间分析、经营洞察、改善项目收益评估、
// 维修后产能恢复与月度设备改善报告。全部为分析或配置数据写入，不触碰现场控制链路。
public static class OeeLossCostEndpoints
{
    public static void MapOeeLossCostEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/oee/loss-cost").RequireAuthorization().AddEndpointFilter<AuditFailuresFilter>();

        // ---- 成本配置：默认单价 / 按产线或产品单价 / 损失归属规则 ----
        group.MapGet("/config", (OeeLossCostService svc) => Results.Ok(svc.Store.GetConfig()))
            .Produces<OeeLossCostConfig>()
            .MarkReadOnlyQuery()
            .WithSummary("Read production loss cost configuration (rates and attribution rules)");

        group.MapPut("/config", async (OeeLossCostConfig? request, HttpContext http, OeeLossCostService svc,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            if (!(await http.GetAccessAsync()).HasGlobal(Permission.Configure))
                return await Audit.ForbidAsync(http, "修改生产损失成本配置", "需全局配置权限");
            if (request is null) return EndpointHelpers.BadRequest("请求无效");
            var issues = OeeLossCostMath.ValidateConfig(request);
            if (issues.Count > 0)
                return EndpointHelpers.ValidationProblem(issues.Select(ConfigIssue).ToList());
            try
            {
                var before = svc.Store.GetConfig();
                var saved = svc.Store.SaveConfig(request, http.User.GetUserName(), ScadaTime.NowMs());
                await AuditLogAsync(http, runtimeFactory, $"修改生产损失成本配置 v{saved.Revision}", "OeeLossCostConfig", 1, before, saved, ct);
                return Results.Ok(saved);
            }
            catch (OeeLossCostRevisionException ex)
            {
                return ApiProblem.Conflict(ConfigRevision.ConflictMessage,
                    new[] { new ValidationIssue(ConfigRevision.ConflictCode, ConfigRevision.Field, ConfigRevision.ConflictMessage).ToApiIssue() },
                    extra: [("revision", ex.CurrentRevision)]);
            }
        }).Produces<OeeLossCostConfig>()
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status403Forbidden, StatusCodes.Status409Conflict)
            .MarkConfigurationWrite()
            .WithSummary("Save production loss cost configuration (defaults, line/product unit rates, attribution rules)");

        // ---- 损失金额分析（时间 / 产量 / 估算金额 + 可选对比区间） ----
        group.MapGet("/analysis", async (string? from, string? to, int? areaId, int? lineId, int? productId, int? shiftId,
            string? compareFrom, string? compareTo,
            HttpContext http, IDbContextFactory<ConfigDbContext> f, OeeLossCostService svc, CancellationToken ct) =>
        {
            var filter = await FilterAsync(http, f, from, to, areaId, lineId, ct);
            if (filter.Error is not null) return filter.Error;
            var hasCf = !string.IsNullOrWhiteSpace(compareFrom);
            var hasCt = !string.IsNullOrWhiteSpace(compareTo);
            if (hasCf != hasCt) return EndpointHelpers.BadRequest("对比区间须同时提供开始和结束时间");
            long? cf = null, cto = null;
            if (hasCf)
            {
                cf = EndpointHelpers.ParseTime(compareFrom, 0);
                cto = EndpointHelpers.ParseTime(compareTo, 0);
                if (cf <= 0 || cto <= 0 || cto <= cf || cto - cf > OeeRules.MaxRangeMs)
                    return EndpointHelpers.BadRequest("对比区间须有效且不超过 366 天");
            }
            try
            {
                var report = await svc.AnalyzeAsync(filter.From, filter.To, filter.LineIds, productId, shiftId,
                    ScadaTime.NowMs(), ct, cf, cto);
                return Results.Ok(report);
            }
            catch (ArgumentException ex)
            {
                return EndpointHelpers.BadRequest(ex.Message);
            }
        }).Produces<OeeLossCostReport>()
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound)
            .WithQueryBudget(QueryBudgetLane.Mes)
            .MarkReadOnlyQuery()
            .WithSummary("Analyze production losses in time, units and estimated amount with optional baseline comparison");

        // ---- 经营洞察：今日最大损失原因 / 本月主要停机设备 / 最有价值改善项目 ----
        group.MapGet("/insights", async (int? areaId, int? lineId, HttpContext http, IDbContextFactory<ConfigDbContext> f,
            OeeLossCostService svc, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            if (areaId is int a && !access.Has(Permission.View, a)) return Results.NotFound();
            var now = ScadaTime.NowMs();
            await using var db = await f.CreateDbContextAsync(ct);
            var visible = (await db.ProductionLines.AsNoTracking().ToListAsync(ct))
                .Where(x => access.Has(Permission.View, x.AreaId)
                            && (areaId is null || x.AreaId == areaId)
                            && (lineId is null || x.Id == lineId))
                .Select(x => x.Id).ToList();
            if (lineId is int lid && !visible.Contains(lid)) return Results.NotFound();
            return Results.Ok(await svc.InsightsAsync(now, visible, ct));
        }).Produces<OeeLossCostInsights>()
            .ProducesProblems(StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound)
            .WithQueryBudget(QueryBudgetLane.Mes)
            .MarkReadOnlyQuery()
            .WithSummary("Read today's top loss cause, this month's top downtime devices and the most valuable improvement project");

        // ---- 改善 / 改造项目：CRUD 与改造前后收益评估 ----
        group.MapGet("/projects", async (HttpContext http, IDbContextFactory<ConfigDbContext> f, OeeLossCostService svc, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            await using var db = await f.CreateDbContextAsync(ct);
            var visible = (await db.ProductionLines.AsNoTracking().ToListAsync(ct))
                .Where(x => access.Has(Permission.View, x.AreaId)).Select(x => x.Id).ToHashSet();
            var projects = svc.Store.GetProjects().Where(p => visible.Contains(p.LineId)).ToList();
            return Results.Ok(await svc.EvaluateProjectsAsync(projects, ScadaTime.NowMs(), ct));
        }).Produces<IReadOnlyList<OeeImprovementEvaluation>>()
            .MarkReadOnlyQuery()
            .WithSummary("List improvement projects with baseline-vs-after loss cost evaluation");

        group.MapPost("/projects", (OeeImprovementProjectRequest r, HttpContext http, IDbContextFactory<ConfigDbContext> f,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, OeeLossCostService svc, CancellationToken ct) =>
            SaveProjectAsync(null, r, http, f, runtimeFactory, svc, ct))
            .Produces<OeeImprovementProject>()
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status403Forbidden)
            .MarkConfigurationWrite()
            .WithSummary("Create an improvement/retrofit project for baseline-vs-after benefit evaluation");

        group.MapPut("/projects/{id:int}", (int id, OeeImprovementProjectRequest r, HttpContext http, IDbContextFactory<ConfigDbContext> f,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, OeeLossCostService svc, CancellationToken ct) =>
            SaveProjectAsync(id, r, http, f, runtimeFactory, svc, ct))
            .Produces<OeeImprovementProject>()
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound)
            .MarkConfigurationWrite()
            .WithSummary("Update an improvement/retrofit project");

        group.MapDelete("/projects/{id:int}", async (int id, HttpContext http, IDbContextFactory<ConfigDbContext> f,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, OeeLossCostService svc, CancellationToken ct) =>
        {
            var existing = svc.Store.FindProject(id);
            if (existing is null) return Results.NotFound();
            if (await RequireProjectConfigureAsync(http, f, existing.LineId, "删除改善项目", id) is { } denied) return denied;
            svc.Store.DeleteProject(id);
            await AuditLogAsync(http, runtimeFactory, $"删除改善项目 {existing.Name}", "OeeImprovementProject", id, existing, null, ct);
            return Results.Ok(new OeeImprovementProjectDeleteResult(true, id));
        }).Produces<OeeImprovementProjectDeleteResult>()
            .ProducesProblems(StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound)
            .MarkConfigurationWrite()
            .WithSummary("Delete an improvement/retrofit project");

        group.MapGet("/projects/{id:int}/evaluation", async (int id, HttpContext http, IDbContextFactory<ConfigDbContext> f,
            OeeLossCostService svc, CancellationToken ct) =>
        {
            var existing = svc.Store.FindProject(id);
            if (existing is null) return Results.NotFound();
            var access = await http.GetAccessAsync();
            await using var db = await f.CreateDbContextAsync(ct);
            var line = await db.ProductionLines.AsNoTracking().SingleOrDefaultAsync(x => x.Id == existing.LineId, ct);
            if (line is null || !access.Has(Permission.View, line.AreaId))
                return await Audit.ForbidAsync(http, "查看改善项目评估", "无该区域的查看权限", "OeeImprovementProject", id);
            return Results.Ok(await svc.EvaluateProjectAsync(existing, ScadaTime.NowMs(), ct));
        }).Produces<OeeImprovementEvaluation>()
            .ProducesProblems(StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound)
            .MarkReadOnlyQuery()
            .WithSummary("Evaluate one improvement project's baseline-vs-after loss cost and estimated benefit");

        // ---- 维修后产能恢复 ----
        group.MapGet("/repair-recovery", async (int? days, int? lineId, double? threshold, HttpContext http,
            IDbContextFactory<ConfigDbContext> f, OeeLossCostService svc, CancellationToken ct) =>
        {
            var th = threshold ?? OeeRepairRecoveryMath.DefaultThreshold;
            if (double.IsNaN(th) || th <= 0 || th > 1.5) return EndpointHelpers.BadRequest("阈值须在 0 与 1.5 之间");
            var access = await http.GetAccessAsync();
            await using var db = await f.CreateDbContextAsync(ct);
            var visible = (await db.ProductionLines.AsNoTracking().ToListAsync(ct))
                .Where(x => access.Has(Permission.View, x.AreaId)).Select(x => x.Id).ToList();
            if (lineId is int lid && !visible.Contains(lid)) return Results.NotFound();
            var rows = await svc.RepairRecoveryAsync(ScadaTime.NowMs(), days ?? 30, lineId, visible, th, ct);
            return Results.Ok(rows);
        }).Produces<IReadOnlyList<OeeRepairRecoveryRow>>()
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound)
            .WithQueryBudget(QueryBudgetLane.Mes)
            .MarkReadOnlyQuery()
            .WithSummary("Analyze post-repair capacity recovery from ended fault events (read-only)");

        // ---- 月度设备改善报告（每月自动生成 + 手动补生成） ----
        group.MapGet("/reports", (OeeLossCostService svc) => Results.Ok(svc.ListReports()))
            .Produces<IReadOnlyList<OeeImprovementReportInfo>>()
            .MarkReadOnlyQuery()
            .WithSummary("List persisted monthly equipment improvement reports");

        group.MapGet("/reports/{month}", (string month, HttpContext http, OeeLossCostService svc) =>
        {
            var record = svc.ReadReport(month);
            return record is null ? Results.NotFound() : Results.Ok(record);
        }).Produces<OeeImprovementReportRecord>()
            .ProducesProblems(StatusCodes.Status404NotFound)
            .MarkReadOnlyQuery()
            .WithSummary("Read one monthly equipment improvement report (JSON + Markdown)");

        group.MapPost("/reports/generate", async (string? month, HttpContext http, OeeLossCostService svc,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            if (!(await http.GetAccessAsync()).HasGlobal(Permission.Configure))
                return await Audit.ForbidAsync(http, "生成设备改善报告", "需全局配置权限");
            var now = ScadaTime.NowMs();
            var m = string.IsNullOrWhiteSpace(month) ? svc.PreviousMonth(now) : month.Trim();
            if (!svc.TryParseMonth(m, out _, out _)) return EndpointHelpers.BadRequest("月份格式须为 YYYY-MM");
            try
            {
                var record = await svc.GenerateMonthlyAsync(m, null, now, ct);
                await AuditLogAsync(http, runtimeFactory, $"生成设备改善报告 {m}", "OeeImprovementReport", m, null,
                    new { record.Month, record.GeneratedTs, record.Summary.EstimatedLossAmount, record.Summary.EstimatedLostUnits }, ct);
                return Results.Ok(record);
            }
            catch (ArgumentException ex)
            {
                return EndpointHelpers.BadRequest(ex.Message);
            }
        }).Produces<OeeImprovementReportRecord>()
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status403Forbidden)
            .MarkConfigurationWrite()
            .WithSummary("Generate and persist the monthly equipment improvement report for YYYY-MM (defaults to previous month)");

        // 生成/补生成默认月份（上月）报告，权限与手动生成一致。
        group.MapPost("/reports/ensure", async (HttpContext http, OeeLossCostService svc, CancellationToken ct) =>
        {
            if (!(await http.GetAccessAsync()).HasGlobal(Permission.Configure))
                return await Audit.ForbidAsync(http, "生成设备改善报告", "需全局配置权限");
            var record = await svc.EnsureMonthlyAsync(ScadaTime.NowMs(), ct);
            return Results.Ok(new OeeImprovementReportEnsureResult(record is not null, record?.Month));
        }).Produces<OeeImprovementReportEnsureResult>()
            .ProducesProblems(StatusCodes.Status403Forbidden)
            .MarkConfigurationWrite()
            .WithSummary("Generate last month's improvement report only if it does not exist and has loss data");
    }

    private static async Task<IResult> SaveProjectAsync(int? id, OeeImprovementProjectRequest? r, HttpContext http,
        IDbContextFactory<ConfigDbContext> f, IDbContextFactory<RuntimeDbContext> runtimeFactory, OeeLossCostService svc,
        CancellationToken ct)
    {
        if (r is null) return EndpointHelpers.BadRequest("请求无效");
        if (string.IsNullOrWhiteSpace(r.Name)) return EndpointHelpers.BadRequest("名称不能为空");
        var type = r.Type?.Trim().ToLowerInvariant() ?? "";
        if (!OeeImprovementProjectTypes.All.Contains(type)) return EndpointHelpers.BadRequest("项目类型无效");
        var status = string.IsNullOrWhiteSpace(r.Status) ? OeeImprovementProjectStatuses.Planned : r.Status.Trim().ToLowerInvariant();
        if (!OeeImprovementProjectStatuses.All.Contains(status)) return EndpointHelpers.BadRequest("项目状态无效");
        if (r.InvestmentAmount < 0) return EndpointHelpers.BadRequest("投资金额不能为负数");
        if (r.BaselineTo <= r.BaselineFrom) return EndpointHelpers.BadRequest("结束时间须晚于开始时间");
        if (r.BaselineTo - r.BaselineFrom > OeeRules.MaxRangeMs) return EndpointHelpers.BadRequest("统计区间不能超过 366 天");
        if (r.AfterTo <= r.AfterFrom) return EndpointHelpers.BadRequest("结束时间须晚于开始时间");
        if (r.AfterTo - r.AfterFrom > OeeRules.MaxRangeMs) return EndpointHelpers.BadRequest("统计区间不能超过 366 天");

        await using var db = await f.CreateDbContextAsync(ct);
        var line = await db.ProductionLines.AsNoTracking().SingleOrDefaultAsync(x => x.Id == r.LineId, ct);
        if (line is null) return EndpointHelpers.BadRequest("项目产线不存在");
        var action = id is null ? "新建改善项目" : "修改改善项目";
        if (await RequireProjectConfigureAsync(http, f, r.LineId, action, id) is { } denied) return denied;

        OeeImprovementProject? existing = null;
        if (id is int pid)
        {
            existing = svc.Store.FindProject(pid);
            if (existing is null) return Results.NotFound();
            if (existing.LineId != r.LineId && await RequireProjectConfigureAsync(http, f, existing.LineId, action, pid) is { } oldDenied)
                return oldDenied;
        }

        var now = ScadaTime.NowMs();
        var draft = new OeeImprovementProject(id ?? 0, Trunc(r.Name.Trim(), 100)!, type, line.Id, line.Name,
            r.DeviceId, Trunc(r.DeviceName, 100), Trunc(r.Description, 500) ?? "",
            r.BaselineFrom, r.BaselineTo, r.AfterFrom, r.AfterTo, r.InvestmentAmount, status, r.CompletedTs,
            0, "", 0, "");
        var row = id is null
            ? svc.Store.CreateProject(draft, http.User.GetUserName(), now)
            : svc.Store.UpdateProject(id.Value, draft, http.User.GetUserName(), now)!;
        await AuditLogAsync(http, runtimeFactory, $"{action} {row.Name}", "OeeImprovementProject", row.Id, existing, row, ct);
        return Results.Ok(row);
    }

    private static async Task<IResult?> RequireProjectConfigureAsync(HttpContext http, IDbContextFactory<ConfigDbContext> f,
        int lineId, string action, int? projectId)
    {
        var access = await http.GetAccessAsync();
        await using var db = await f.CreateDbContextAsync(http.RequestAborted);
        var line = await db.ProductionLines.AsNoTracking().SingleOrDefaultAsync(x => x.Id == lineId, http.RequestAborted);
        if (line is null)
            return access.HasGlobal(Permission.Configure)
                ? null
                : await Audit.ForbidAsync(http, action, "无该区域的配置权限", "OeeImprovementProject", projectId);
        return access.Has(Permission.Configure, line.AreaId)
            ? null
            : await Audit.ForbidAsync(http, action, "无该区域的配置权限", "OeeImprovementProject", projectId);
    }

    private static async Task<(long From, long To, List<int> LineIds, IResult? Error)> FilterAsync(HttpContext http,
        IDbContextFactory<ConfigDbContext> f, string? from, string? to, int? areaId, int? lineId, CancellationToken ct)
    {
        var access = await http.GetAccessAsync();
        var now = ScadaTime.NowMs();
        var toMs = EndpointHelpers.ParseTime(to, now);
        var fromMs = EndpointHelpers.ParseTime(from, toMs - OeeService.DayMs);
        if (toMs <= fromMs) return (0, 0, [], EndpointHelpers.BadRequest("结束时间须晚于开始时间"));
        if (toMs - fromMs > OeeRules.MaxRangeMs) return (0, 0, [], EndpointHelpers.BadRequest("统计区间不能超过 366 天"));
        if (areaId is int a && !access.Has(Permission.View, a)) return (0, 0, [], Results.NotFound());
        await using var db = await f.CreateDbContextAsync(ct);
        var lines = await db.ProductionLines.AsNoTracking().ToListAsync(ct);
        var visible = lines.Where(x => access.Has(Permission.View, x.AreaId)
                                       && (areaId is null || x.AreaId == areaId)
                                       && (lineId is null || x.Id == lineId)).Select(x => x.Id).ToList();
        if (lineId is int lid && !visible.Contains(lid)) return (0, 0, [], Results.NotFound());
        return (fromMs, toMs, visible, null);
    }

    private static EndpointHelpers.ApiIssue ConfigIssue(OeeLossCostConfigIssue issue) => EndpointHelpers.Issue(issue.Code, issue.Field,
        issue.Code switch
        {
            "currency_invalid" => "币种无效",
            "margin_negative" => "单位贡献利润不能为负数",
            "scrap_cost_negative" => "报废成本不能为负数",
            "reject_cost_negative" => "不良损失单价不能为负数",
            "rate_scope_missing" => "单价规则须指定产线或产品",
            "rate_value_missing" => "单价规则至少填写一项单价",
            "rate_negative" => "单价不能为负数",
            "rate_duplicate" => "单价规则重复",
            "rate_too_many" => "单价规则最多 200 条",
            "rule_match_missing" => "归属规则须填写原因代码或关键字",
            "rule_keyword_too_long" => "归属规则关键字不能超过 100 个字符",
            "rule_category_invalid" => "归属规则类别无效",
            "rule_duplicate" => "归属规则重复",
            "rule_too_many" => "归属规则最多 200 条",
            _ => "配置不合法"
        }, issue.Index);

    private static async Task AuditLogAsync(HttpContext http, IDbContextFactory<RuntimeDbContext> runtimeFactory, string action,
        string targetType, object? targetId, object? before, object? after, CancellationToken ct)
    {
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        runtime.OperationLogs.Add(Audit.Change(http, action, targetType, targetId, before, after));
        await runtime.SaveChangesAsync(ct);
    }

    private static string? Trunc(string? s, int n) => s is null ? null : s.Length <= n ? s : s[..n];
}
