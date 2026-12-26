using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Data.RuntimeCleanup;
using Scada.Server.Auth;
using Scada.Server.Semantics;

using Scada.Engine.Spc;
using Scada.Engine.Semantics;

namespace Scada.Server.Endpoints;

public sealed record SpcChartRequest(
    string Name, bool Enabled, int AreaId, int TagId, SpcChartType ChartType, int SubgroupSize,
    int SamplingIntervalSec, int BaselineSubgroups, bool AutoLimits,
    double? CenterLine, double? UpperControlLimit, double? LowerControlLimit,
    double? SpecUpperLimit, double? SpecLowerLimit,
    bool RuleBeyond3Sigma, bool RuleTwoOfThreeBeyond2Sigma, bool RuleFourOfFiveBeyond1Sigma,
    bool RuleEightOnOneSide, bool RuleRangeBeyondLimit, string? Description, int Revision = 0,
    bool AlarmDuringBaseline = false, AlarmLevel? FormalAlarmLevel = null,
    SpcSamplingMode SamplingMode = SpcSamplingMode.Timer, int? ProductId = null, int? DeviceId = null, string? ProcessVersion = null);

public sealed record SpcBaselineView(
    long Id, int ChartId, int Revision, int? ProductId, int? DeviceId, string ProcessVersion,
    long EstablishedTs, int SubgroupCount, double CenterLine, double UpperControlLimit, double LowerControlLimit,
    double? RangeCenter, double? RangeUpperControlLimit, double? RangeLowerControlLimit, double SigmaWithin);

public sealed record SpcPieceSampleRequest(string? PieceId);

public sealed record SpcPieceSampleView(bool Accepted, string? SkipReason);

public sealed record SpcSampleView(
    long Id, long Ts, double Mean, double Range, int SubgroupSize, string ValuesJson,
    double? CenterLine, double? UpperControlLimit, double? LowerControlLimit,
    double? RangeCenter, double? RangeUpperControlLimit, double? RangeLowerControlLimit,
    string RuleCodes, double? Cp, double? Cpk,
    bool GapBefore = false, bool RangeValid = true, bool LimitsProvisional = false,
    int RuleVersion = 0, string RuleSetHash = "");

public sealed record SpcChartView(
    int Id, string Name, bool Enabled, int AreaId, int TagId, string TagName, string? Unit,
    string ChartType, int SubgroupSize, int SamplingIntervalSec, int BaselineSubgroups,
    bool AutoLimits, double? CenterLine, double? UpperControlLimit, double? LowerControlLimit,
    double? RangeCenter, double? RangeUpperControlLimit, double? RangeLowerControlLimit,
    long? LimitsEstablishedTs, bool LimitsProvisional, double? SpecUpperLimit, double? SpecLowerLimit,
    bool RuleBeyond3Sigma, bool RuleTwoOfThreeBeyond2Sigma, bool RuleFourOfFiveBeyond1Sigma,
    bool RuleEightOnOneSide, bool RuleRangeBeyondLimit, bool AlarmDuringBaseline, AlarmLevel? FormalAlarmLevel,
    string Description, int Revision, int ValidSubgroups,
    SpcSampleView? LatestSample, IReadOnlyList<string> ActiveRules, string? SkipReason = null,
    SpcSamplingMode SamplingMode = SpcSamplingMode.Timer, int? ProductId = null, int? DeviceId = null, string? ProcessVersion = null,
    int RuleVersion = 0, string RuleSetHash = "");

public sealed record SpcViolationView(
    long Id, int ChartId, long SampleId, string Rule, long Ts, int? AlarmEventId, long? RecoveredTs,
    string Message, bool IsProvisional = false);

public static class SpcEndpoints
{
    public static void MapSpcEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/spc").AddEndpointFilter<AuditFailuresFilter>().RequireAuthorization(AccessPolicies.View);

        group.MapGet("/charts", async (
            HttpContext http, IDbContextFactory<ConfigDbContext> factory,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, SpcMonitorService monitor, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            await using var db = await factory.CreateDbContextAsync(ct);
            var charts = await db.SpcCharts.AsNoTracking().OrderBy(x => x.Name).ToListAsync(ct);
            charts = charts.Where(x => access.Has(Permission.View, x.AreaId) && access.CanTag(Permission.View, x.TagId)).ToList();
            if (charts.Count == 0) return Results.Ok(Array.Empty<SpcChartView>());
            var tags = await db.Tags.AsNoTracking().Where(x => charts.Select(c => c.TagId).Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var ids = charts.Select(x => x.Id).ToArray();
            var active = await runtime.SpcViolations.AsNoTracking()
                .Where(x => ids.Contains(x.ChartId) && x.RecoveredTs == null).ToListAsync(ct);
            var latestTimes = await runtime.SpcSamples.AsNoTracking()
                .Where(x => ids.Contains(x.ChartId))
                .GroupBy(x => x.ChartId)
                .Select(g => new { ChartId = g.Key, Ts = g.Max(x => x.Ts) })
                .ToListAsync(ct);
            var tsSet = latestTimes.Select(x => x.Ts).Distinct().ToArray();
            var candidates = tsSet.Length == 0
                ? new List<SpcSample>()
                : await runtime.SpcSamples.AsNoTracking()
                    .Where(x => ids.Contains(x.ChartId) && tsSet.Contains(x.Ts)).ToListAsync(ct);
            // 基线进度按累计有效子组数统计，不受当前查询时间窗口影响。
            var validCounts = await runtime.SpcSamples.AsNoTracking()
                .Where(x => ids.Contains(x.ChartId))
                .GroupBy(x => new { x.ChartId, x.Revision })
                .Select(g => new { g.Key.ChartId, g.Key.Revision, Count = g.Count() })
                .ToListAsync(ct);
            var views = charts.Select(chart =>
            {
                var latest = candidates
                    .Where(x => x.ChartId == chart.Id && x.Revision == chart.Revision)
                    .OrderByDescending(x => x.Ts).FirstOrDefault();
                var validSubgroups = validCounts
                    .FirstOrDefault(x => x.ChartId == chart.Id && x.Revision == chart.Revision)?.Count ?? 0;
                return View(chart, tags.GetValueOrDefault(chart.TagId), latest,
                    active.Where(x => x.ChartId == chart.Id && x.Revision == chart.Revision), validSubgroups);
            }).Select(v => v with { SkipReason = monitor.GetSkipReason(v.Id) }).ToList();
            return Results.Ok(views);
        });

        group.MapGet("/charts/{id:int}", async (
            int id, HttpContext http, IDbContextFactory<ConfigDbContext> factory,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, SpcMonitorService monitor, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var chart = await db.SpcCharts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (chart is null) return Results.NotFound();
            var access = await http.GetAccessAsync();
            if (!access.Has(Permission.View, chart.AreaId) || !access.CanTag(Permission.View, chart.TagId)) return Results.NotFound();
            var tag = await db.Tags.AsNoTracking().FirstOrDefaultAsync(x => x.Id == chart.TagId, ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var latest = await runtime.SpcSamples.AsNoTracking()
                .Where(x => x.ChartId == chart.Id && x.Revision == chart.Revision)
                .OrderByDescending(x => x.Ts).FirstOrDefaultAsync(ct);
            var active = await runtime.SpcViolations.AsNoTracking()
                .Where(x => x.ChartId == chart.Id && x.Revision == chart.Revision && x.RecoveredTs == null).ToListAsync(ct);
            var validSubgroups = await runtime.SpcSamples.AsNoTracking()
                .CountAsync(x => x.ChartId == chart.Id && x.Revision == chart.Revision, ct);
            return Results.Ok(View(chart, tag, latest, active, validSubgroups) with { SkipReason = monitor.GetSkipReason(chart.Id) });
        });

        group.MapGet("/charts/{id:int}/samples", async (
            int id, long? from, long? to, int? take, HttpContext http,
            IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var chart = await db.SpcCharts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (chart is null) return Results.NotFound();
            var access = await http.GetAccessAsync();
            if (!access.Has(Permission.View, chart.AreaId) || !access.CanTag(Permission.View, chart.TagId)) return Results.NotFound();
            var now = ScadaTime.NowMs();
            var start = from ?? now - 24 * 3600_000L;
            var end = to ?? now;
            if (start >= end) return EndpointHelpers.BadRequest("时间范围无效");
            if (end - start > 30L * 24 * 3600_000) return EndpointHelpers.BadRequest("时间范围不能超过 30 天");
            var limit = Math.Clamp(take ?? 800, 1, 2000);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var rows = await runtime.SpcSamples.AsNoTracking()
                .Where(x => x.ChartId == id && x.Revision == chart.Revision && x.Ts >= start && x.Ts <= end)
                .OrderByDescending(x => x.Ts).Take(limit).ToListAsync(ct);
            rows.Reverse();
            return Results.Ok(rows.Select(SampleView).ToList());
        });

        group.MapGet("/charts/{id:int}/violations", async (
            int id, long? from, long? to, bool? activeOnly, int? take, HttpContext http,
            IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var chart = await db.SpcCharts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (chart is null) return Results.NotFound();
            var access = await http.GetAccessAsync();
            if (!access.Has(Permission.View, chart.AreaId) || !access.CanTag(Permission.View, chart.TagId)) return Results.NotFound();
            var now = ScadaTime.NowMs();
            var start = from ?? now - 7L * 24 * 3600_000;
            var end = to ?? now;
            if (start >= end) return EndpointHelpers.BadRequest("时间范围无效");
            var limit = Math.Clamp(take ?? 200, 1, 500);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var query = runtime.SpcViolations.AsNoTracking()
                .Where(x => x.ChartId == id && x.Revision == chart.Revision && x.Ts >= start && x.Ts <= end);
            if (activeOnly is true) query = query.Where(x => x.RecoveredTs == null);
            var rows = await query.OrderByDescending(x => x.Ts).Take(limit).ToListAsync(ct);
            return Results.Ok(rows.Select(x => new SpcViolationView(
                x.Id, x.ChartId, x.SampleId, x.Rule.ToString(), x.Ts, x.AlarmEventId, x.RecoveredTs, x.Message, x.IsProvisional)).ToList());
        });

        group.MapPost("/charts", async (SpcChartRequest request, HttpContext http,
            IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
            BusinessSemanticsService semantics, CancellationToken ct) =>
        {
            if (await EndpointHelpers.RequireAreaAsync(http, request.AreaId, Permission.Configure, $"创建 SPC 控制图：{request.Name}") is { } denied)
                return denied;
            await using var db = await factory.CreateDbContextAsync(ct);
            var tag = await db.Tags.AsNoTracking().FirstOrDefaultAsync(x => x.Id == request.TagId, ct);
            if (tag is null) return EndpointHelpers.BadRequest("测点不存在");
            if (tag.DataType is TagDataType.Bool or TagDataType.String) return EndpointHelpers.BadRequest("布尔或字符串测点不能用于 SPC");
            var access = await http.GetAccessAsync();
            if (!access.CanTag(Permission.Configure, tag.Id)) return await Audit.ForbidAsync(http, "创建 SPC 控制图", "无权配置该测点");
            if (!access.Model.AreasOfTag(tag.Id).Contains(request.AreaId)) return EndpointHelpers.BadRequest("测点不属于所选区域");
            var now = ScadaTime.NowMs();
            var chart = new SpcChart { CreatedTs = now, Revision = 1, ConfigVersion = 1 };
            Apply(chart, request, now, http.User.GetUserName());
            var error = SpcValidation.Chart(chart);
            if (error is not null) return EndpointHelpers.BadRequest(error);
            db.SpcCharts.Add(chart);
            await db.SaveChangesAsync(ct);
            await semantics.CaptureSpcRuleVersionAsync(chart.Id, http.User.GetUserName(), "创建 SPC 控制图", ct);
            return Results.Created($"/api/spc/charts/{chart.Id}", await BuildViewAsync(db, runtimeFactory, chart, ct));
        }).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();

        group.MapPut("/charts/{id:int}", async (int id, SpcChartRequest request, HttpContext http,
            IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
            BusinessSemanticsService semantics, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var chart = await db.SpcCharts.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (chart is null) return Results.NotFound();
            if (await EndpointHelpers.RequireAreaAsync(http, chart.AreaId, Permission.Configure, $"修改 SPC 控制图 #{id}") is { } denied)
                return denied;
            if (request.AreaId != chart.AreaId &&
                await EndpointHelpers.RequireAreaAsync(http, request.AreaId, Permission.Configure, $"移动 SPC 控制图 #{id}") is { } deniedMove)
                return deniedMove;
            if (request.Revision > 0 && chart.ConfigVersion != request.Revision) return ApiProblem.Conflict("控制图已被修改，请刷新后重试");
            var tag = await db.Tags.AsNoTracking().FirstOrDefaultAsync(x => x.Id == request.TagId, ct);
            if (tag is null) return EndpointHelpers.BadRequest("测点不存在");
            if (tag.DataType is TagDataType.Bool or TagDataType.String) return EndpointHelpers.BadRequest("布尔或字符串测点不能用于 SPC");
            var access = await http.GetAccessAsync();
            if (!access.CanTag(Permission.Configure, tag.Id)) return await Audit.ForbidAsync(http, "修改 SPC 控制图", "无权配置该测点");
            if (!access.Model.AreasOfTag(tag.Id).Contains(request.AreaId)) return EndpointHelpers.BadRequest("测点不属于所选区域");
            var requestSubgroupSize = request.ChartType == SpcChartType.Individuals ? 1 : request.SubgroupSize;
            // 只有影响采样口径的变化才切换采样代次；改名、说明、启用、规则或规格限变化保留历史样本。
            var samplingChanged = chart.TagId != request.TagId || chart.ChartType != request.ChartType ||
                chart.SubgroupSize != requestSubgroupSize || chart.SamplingIntervalSec != request.SamplingIntervalSec ||
                chart.BaselineSubgroups != request.BaselineSubgroups || chart.AutoLimits != request.AutoLimits ||
                chart.SamplingMode != request.SamplingMode || chart.ProductId != request.ProductId ||
                chart.DeviceId != request.DeviceId || chart.ProcessVersion != (request.ProcessVersion?.Trim() ?? "");
            chart.ConfigVersion++;
            if (samplingChanged)
            {
                chart.Revision++;
                chart.CenterLine = null; chart.UpperControlLimit = null; chart.LowerControlLimit = null;
                chart.RangeCenter = null; chart.RangeUpperControlLimit = null; chart.RangeLowerControlLimit = null;
                chart.LimitsEstablishedTs = null;
            }
            Apply(chart, request, ScadaTime.NowMs(), http.User.GetUserName());
            var error = SpcValidation.Chart(chart);
            if (error is not null) return EndpointHelpers.BadRequest(error);
            // 审计行由 AuditInterceptor 自动写（SpcChart 实现了 IAuditedEntity）。
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { return ApiProblem.Conflict("控制图已被修改，请刷新后重试"); }
            await semantics.CaptureSpcRuleVersionAsync(chart.Id, http.User.GetUserName(), "修改 SPC 控制图", ct);
            return Results.Ok(await BuildViewAsync(db, runtimeFactory, chart, ct));
        }).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();

        group.MapPost("/charts/{id:int}/reset-limits", async (int id, HttpContext http,
            IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
            BusinessSemanticsService semantics, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var chart = await db.SpcCharts.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (chart is null) return Results.NotFound();
            if (await EndpointHelpers.RequireAreaAsync(http, chart.AreaId, Permission.Configure, $"重置 SPC 控制限 #{id}") is { } denied)
                return denied;
            var before = EndpointHelpers.JsonCopy(chart);
            chart.Revision++;
            chart.ConfigVersion++;
            chart.CenterLine = null; chart.UpperControlLimit = null; chart.LowerControlLimit = null;
            chart.RangeCenter = null; chart.RangeUpperControlLimit = null; chart.RangeLowerControlLimit = null;
            chart.LimitsEstablishedTs = null;
            chart.UpdatedTs = ScadaTime.NowMs(); chart.UpdatedBy = http.User.GetUserName();
            try
            {
                // 这是一次业务事件（重置控制限），已有专门文案；抑制拦截器，避免同一改动落两行。
                using (Scada.Core.Security.AuditContext.Suppress())
                {
                    Audit.Enqueue(db, http, $"重置 SPC 控制限：{chart.Name}", "SpcChart", chart.Id, before, chart);
                    await db.SaveChangesAsync(ct);
                }
            }
            catch (DbUpdateConcurrencyException) { return ApiProblem.Conflict("控制图已被修改，请刷新后重试"); }
            await semantics.CaptureSpcRuleVersionAsync(chart.Id, http.User.GetUserName(), "重置 SPC 控制限", ct);
            return Results.Ok(await BuildViewAsync(db, runtimeFactory, chart, ct));
        }).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();

        group.MapGet("/charts/{id:int}/baselines", async (int id, HttpContext http,
            IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var chart = await db.SpcCharts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (chart is null) return Results.NotFound();
            var access = await http.GetAccessAsync();
            if (!access.Has(Permission.View, chart.AreaId) || !access.CanTag(Permission.View, chart.TagId)) return Results.NotFound();
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var rows = await runtime.SpcBaselines.AsNoTracking()
                .Where(x => x.ChartId == id)
                .OrderByDescending(x => x.EstablishedTs).ThenByDescending(x => x.Id)
                .Take(200).ToListAsync(ct);
            return Results.Ok(rows.Select(x => new SpcBaselineView(
                x.Id, x.ChartId, x.Revision, x.ProductId, x.DeviceId, x.ProcessVersion, x.EstablishedTs, x.SubgroupCount,
                x.CenterLine, x.UpperControlLimit, x.LowerControlLimit, x.RangeCenter, x.RangeUpperControlLimit, x.RangeLowerControlLimit,
                x.SigmaWithin)).ToList());
        }).Produces<List<SpcBaselineView>>();

        group.MapPost("/charts/{id:int}/sample", async (int id, SpcPieceSampleRequest request, HttpContext http,
            IDbContextFactory<ConfigDbContext> factory, SpcMonitorService monitor, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var chart = await db.SpcCharts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (chart is null) return Results.NotFound();
            if (await EndpointHelpers.RequireAreaAsync(http, chart.AreaId, Permission.Control, $"SPC 每件采样：{chart.Name}") is { } denied)
                return denied;
            if (chart.SamplingMode != SpcSamplingMode.PerPiece) return EndpointHelpers.BadRequest("仅每件一次采样模式支持按件触发");
            var accepted = await monitor.SamplePieceAsync(chart.Id, request.PieceId ?? "", ScadaTime.NowMs(), ct);
            return Results.Ok(new SpcPieceSampleView(accepted, monitor.GetSkipReason(chart.Id)));
        }).RequireAuthorization(AccessPolicies.Control).RequireControlSession();

        group.MapDelete("/charts/{id:int}", async (int id, HttpContext http,
            IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var chart = await db.SpcCharts.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (chart is null) return Results.NotFound();
            if (await EndpointHelpers.RequireAreaAsync(http, chart.AreaId, Permission.Configure, $"删除 SPC 控制图 #{id}") is { } denied)
                return denied;
            db.SpcCharts.Remove(chart);
            await db.SaveChangesAsync(ct);
            var cleanup = http.RequestServices.GetService<RuntimeCleanupRunner>();
            if (cleanup is not null) await cleanup.AfterDeletedAsync("SpcChart", [id], ct);
            else
            {
                await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
                await RuntimeCleanupExecutor.AfterDeletedAsync(runtime, "SpcChart", [id], ct);
            }
            return Results.NoContent();
        }).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();
    }

    private static void Apply(SpcChart chart, SpcChartRequest request, long now, string user)
    {
        chart.Name = request.Name?.Trim() ?? "";
        chart.Enabled = request.Enabled;
        chart.AreaId = request.AreaId;
        chart.TagId = request.TagId;
        chart.ChartType = request.ChartType;
        chart.SubgroupSize = request.ChartType == SpcChartType.Individuals ? 1 : request.SubgroupSize;
        chart.SamplingMode = request.SamplingMode;
        chart.SamplingIntervalSec = request.SamplingIntervalSec;
        chart.ProductId = request.ProductId;
        chart.DeviceId = request.DeviceId;
        chart.ProcessVersion = request.ProcessVersion?.Trim() ?? "";
        chart.BaselineSubgroups = request.BaselineSubgroups;
        chart.AutoLimits = request.AutoLimits;
        if (!request.AutoLimits)
        {
            chart.CenterLine = request.CenterLine;
            chart.UpperControlLimit = request.UpperControlLimit;
            chart.LowerControlLimit = request.LowerControlLimit;
        }
        chart.SpecUpperLimit = request.SpecUpperLimit;
        chart.SpecLowerLimit = request.SpecLowerLimit;
        chart.RuleBeyond3Sigma = request.RuleBeyond3Sigma;
        chart.RuleTwoOfThreeBeyond2Sigma = request.RuleTwoOfThreeBeyond2Sigma;
        chart.RuleFourOfFiveBeyond1Sigma = request.RuleFourOfFiveBeyond1Sigma;
        chart.RuleEightOnOneSide = request.RuleEightOnOneSide;
        chart.RuleRangeBeyondLimit = request.RuleRangeBeyondLimit;
        chart.AlarmDuringBaseline = request.AlarmDuringBaseline;
        chart.FormalAlarmLevel = request.FormalAlarmLevel;
        chart.Description = request.Description?.Trim() ?? "";
        chart.UpdatedTs = now;
        chart.UpdatedBy = user;
    }

    private static async Task<SpcChartView> BuildViewAsync(ConfigDbContext db,
        IDbContextFactory<RuntimeDbContext> runtimeFactory, SpcChart chart, CancellationToken ct)
    {
        var tag = await db.Tags.AsNoTracking().FirstOrDefaultAsync(x => x.Id == chart.TagId, ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var latest = await runtime.SpcSamples.AsNoTracking()
            .Where(x => x.ChartId == chart.Id && x.Revision == chart.Revision)
            .OrderByDescending(x => x.Ts).FirstOrDefaultAsync(ct);
        var active = await runtime.SpcViolations.AsNoTracking()
            .Where(x => x.ChartId == chart.Id && x.Revision == chart.Revision && x.RecoveredTs == null).ToListAsync(ct);
        var validSubgroups = await runtime.SpcSamples.AsNoTracking()
            .CountAsync(x => x.ChartId == chart.Id && x.Revision == chart.Revision, ct);
        return View(chart, tag, latest, active, validSubgroups);
    }

    private static SpcChartView View(SpcChart chart, Tag? tag, SpcSample? latest,
        IEnumerable<SpcViolation> active, int validSubgroups) =>
        new(chart.Id, chart.Name, chart.Enabled, chart.AreaId, chart.TagId,
            tag?.Name ?? $"#{chart.TagId}", tag?.Unit, chart.ChartType.ToString(), chart.SubgroupSize,
            chart.SamplingIntervalSec, chart.BaselineSubgroups, chart.AutoLimits,
            chart.CenterLine, chart.UpperControlLimit, chart.LowerControlLimit,
            chart.RangeCenter, chart.RangeUpperControlLimit, chart.RangeLowerControlLimit,
            chart.LimitsEstablishedTs, chart.AutoLimits && chart.LimitsEstablishedTs is null,
            chart.SpecUpperLimit, chart.SpecLowerLimit, chart.RuleBeyond3Sigma, chart.RuleTwoOfThreeBeyond2Sigma,
            chart.RuleFourOfFiveBeyond1Sigma, chart.RuleEightOnOneSide, chart.RuleRangeBeyondLimit,
            chart.AlarmDuringBaseline, chart.FormalAlarmLevel,
            chart.Description, chart.ConfigVersion, validSubgroups,
            latest is null ? null : SampleView(latest),
            active.OrderBy(x => x.Rule).Select(x => x.Rule.ToString()).Distinct().ToList(),
            null, chart.SamplingMode, chart.ProductId, chart.DeviceId, chart.ProcessVersion,
            chart.ConfigVersion, BusinessSemanticsHash.SpcRuleHash(chart));

    private static SpcSampleView SampleView(SpcSample sample) =>
        new(sample.Id, sample.Ts, sample.Mean, sample.Range, sample.SubgroupSize, sample.ValuesJson,
            sample.CenterLine, sample.UpperControlLimit, sample.LowerControlLimit,
            sample.RangeCenter, sample.RangeUpperControlLimit, sample.RangeLowerControlLimit,
            sample.RuleCodes, sample.Cp, sample.Cpk,
            sample.GapBefore, sample.RangeValid, sample.LimitsProvisional, sample.RuleVersion, sample.RuleSetHash);
}
