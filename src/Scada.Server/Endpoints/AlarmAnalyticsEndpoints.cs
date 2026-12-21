using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Core.Security;
using Scada.Data;
using Scada.Engine.Alarms;
using Scada.Server.Auth;
using Scada.Server.Localization;
using Scada.Server.Reports;
using Scada.Server.Services;

namespace Scada.Server.Endpoints;

public sealed record AlarmThresholdsRequest(AlarmAnalyticsThresholds Thresholds, long Revision = 0);
public sealed record AlarmRollupRebuildRequest(int Days);
public sealed record AlarmVerifyDelta(int Total, int Critical, int Fleeting, int ChatterEpisodes);
public sealed record AlarmVerifyResponse(
    int RuleId, long BeforeFrom, long BeforeTo, long AfterFrom, long AfterTo,
    AlarmVerifyRange Before, AlarmVerifyRange After, AlarmVerifyDelta Delta);

// 报警统计分析：查看需 View（结果只含有权查看区域的报警）；阈值修改、预聚合重算需全局配置权限并记差分审计。
public static class AlarmAnalyticsEndpoints
{
    public const long MaxRangeMs = 366 * AlarmAnalyticsService.DayMs;

    // 过滤：可见性（区域授权）+ 指定区域 + 等级 + 规则 + 类别。
    public static Func<AlarmSample, bool> Include(AccessContext access, int? areaId, IReadOnlySet<int>? levels, IReadOnlySet<int>? rules, IReadOnlySet<int>? categories)
    {
        var model = access.Model;
        bool InArea(AlarmSample s, int area) =>
            s.TagId is int t ? model.AreasOfTag(t).Contains(area)
            : s.DeviceId is int d ? model.DeviceAreas.GetValueOrDefault(d, Area.DefaultId) == area
            : area == Area.DefaultId;
        var cache = new Dictionary<(int?, int?, int?), bool>();
        return s =>
        {
            if (levels is { Count: > 0 } && !levels.Contains((int)s.Level)) return false;
            if (rules is { Count: > 0 } && (s.RuleId is not int r || !rules.Contains(r))) return false;
            if (categories is { Count: > 0 } && !categories.Contains((int)s.Category)) return false;
            if (areaId is int a && !InArea(s, a)) return false;
            var key = (s.TagId, s.DeviceId, s.GatewayId);
            if (!cache.TryGetValue(key, out var ok))
                cache[key] = ok = EndpointHelpers.CanAlarm(access, Permission.View, new AlarmEvent { TagId = s.TagId, DeviceId = s.DeviceId, GatewayId = s.GatewayId });
            return ok;
        };
    }

    // 注意：不能用 EndpointHelpers.ParseIds —— 它会过滤 <= 0，而 AlarmLevel.Info = 0 是合法等级值，
    // 导致「只筛选提示级」被当成「不筛选」返回全部数据。
    private static HashSet<int>? Set(string? csv) => string.IsNullOrWhiteSpace(csv)
        ? null
        : csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(x => int.TryParse(x, out var value) ? value : -1)
            .Where(value => value >= 0)
            .ToHashSet();

    // 类别允许传名称或数字，兼容前端枚举字符串与脚本里的数字。
    private static HashSet<int>? CategorySet(string? csv) => string.IsNullOrWhiteSpace(csv)
        ? null
        : csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(x => int.TryParse(x, out var value) ? value
                : Enum.TryParse<AlarmCategory>(x, true, out var category) ? (int)category : -1)
            .Where(value => value >= 0 && Enum.IsDefined((AlarmCategory)value))
            .ToHashSet();

    // 把区域可见性/区域选择收敛成可下推的测点与设备集合：避免先取最近一批再在内存过滤，
    // 让其他区域的新报警占满读取额度、目标区域较早的报警被漏算。
    public static AlarmSampleFilter QueryFilter(AccessContext access, int? areaId, IReadOnlySet<int>? levels, IReadOnlySet<int>? rules, IReadOnlySet<int>? categories)
    {
        var model = access.Model;
        var visibleAreas = access.AreasWith(Permission.View);
        int[]? tagIds = null, deviceIds = null;
        var includeSystem = access.HasAny(Permission.View);
        if (visibleAreas is not null || areaId is int)
        {
            tagIds = model.TagAreas
                .Where(p => (visibleAreas is null || p.Value.All(visibleAreas.Contains)) && (areaId is not int a || p.Value.Contains(a)))
                .Select(p => p.Key).ToArray();
            deviceIds = model.DeviceAreas
                .Where(p => (visibleAreas is null || visibleAreas.Contains(p.Value)) && (areaId is not int a || p.Value == a))
                .Select(p => p.Key).ToArray();
            includeSystem = access.HasAny(Permission.View) && (areaId is not int a || a == Area.DefaultId);
        }
        return new AlarmSampleFilter(tagIds, deviceIds, includeSystem,
            levels is { Count: > 0 } ? levels.ToArray() : null,
            rules is { Count: > 0 } ? rules.ToArray() : null,
            categories is { Count: > 0 } ? categories.ToArray() : null);
    }

    private static async Task<(long From, long To, Func<AlarmSample, bool> Include, AlarmSampleFilter Query, IResult? Error)> FilterAsync(
        HttpContext http, string? from, string? to, int? areaId, string? levels, string? rules, string? categories)
    {
        var access = await http.GetAccessAsync();
        var now = ScadaTime.NowMs();
        var toMs = EndpointHelpers.ParseTime(to, now);
        var fromMs = EndpointHelpers.ParseTime(from, toMs - AlarmAnalyticsService.DayMs);
        if (toMs <= fromMs) return (0, 0, _ => false, AlarmSampleFilter.All, EndpointHelpers.BadRequest("结束时间须晚于开始时间"));
        if (toMs - fromMs > MaxRangeMs) return (0, 0, _ => false, AlarmSampleFilter.All, EndpointHelpers.BadRequest("统计区间不能超过 366 天"));
        if (areaId is int a && !access.Has(Permission.View, a)) return (0, 0, _ => false, AlarmSampleFilter.All, Results.NotFound());
        var levelSet = Set(levels); var ruleSet = Set(rules); var categorySet = CategorySet(categories);
        return (fromMs, toMs, Include(access, areaId, levelSet, ruleSet, categorySet),
            QueryFilter(access, areaId, levelSet, ruleSet, categorySet), null);
    }

    public static void MapAlarmAnalyticsEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/alarm-analytics").RequireAuthorization(AccessPolicies.View);

        group.MapGet("", async (string? from, string? to, int? areaId, string? levels, string? rules, string? categories, int? top, HttpContext http, AlarmAnalyticsService analytics, CancellationToken ct) =>
        {
            var f = await FilterAsync(http, from, to, areaId, levels, rules, categories);
            if (f.Error is not null) return f.Error;
            var th = (await analytics.GetThresholdsAsync(ct)).Thresholds;
            if (top is int n) th.TopN = Math.Clamp(n, 1, 100);
            return Results.Ok(await analytics.AnalyzeAsync(f.From, f.To, f.Include, ScadaTime.NowMs(), th, ct, f.Query));
        }).WithQueryBudget(QueryBudgetLane.Mes);

        group.MapGet("/trend", async (string? from, string? to, int? areaId, string? levels, string? rules, string? categories, HttpContext http, AlarmAnalyticsService analytics, CancellationToken ct) =>
        {
            var f = await FilterAsync(http, from, to, areaId, levels, rules, categories);
            if (f.Error is not null) return f.Error;
            var (granularity, points) = await analytics.TrendAsync(f.From, f.To, f.Include, ScadaTime.NowMs(), ct, f.Query);
            return Results.Ok(new { granularity, points });
        }).WithQueryBudget(QueryBudgetLane.Mes);

        group.MapGet("/events", async (string? from, string? to, int? areaId, string? levels, string? rules, string? categories, string? source, string? kind, string? ids, int? limit, bool? includeSimulated,
            HttpContext http, AlarmAnalyticsService analytics, CancellationToken ct) =>
        {
            var f = await FilterAsync(http, from, to, areaId, levels, rules, categories);
            if (f.Error is not null) return f.Error;
            var idSet = Set(ids);
            if (idSet is { Count: > 2000 }) return EndpointHelpers.BadRequest("一次最多查询 2000 条报警");
            var page = await analytics.EventsAsync(f.From, f.To, f.Include, source, kind, idSet, limit ?? 500, ct, includeSimulated == true, f.Query);
            return Results.Ok(new { total = page.Total, returned = page.Returned, partial = page.Partial, items = page.Items.Select(x => new { x.Id, x.RuleId, x.TagId, x.DeviceId, x.GatewayId, x.Level, x.Category, x.StartTs, x.EndTs, x.AckTs, x.AckUser, x.Shelved, x.Suppressed, x.Chattering, x.Message, x.Source, x.Simulated }) });
        }).WithQueryBudget(QueryBudgetLane.Mes);

        // 治理效果验证：同一规则、区域与筛选条件下比较两个等长时段（抖动次数是否下降、严重报警是否仍报出）。
        // 事件复盘：返回原始事件/活动时间线，以及按首发事件与同设备趋势解释的报警群。
        group.MapGet("/review", async (string? from, string? to, int? areaId, string? levels, string? rules, string? categories,
            int? gapMinutes, int? bucketMinutes, bool? includeSimulated, HttpContext http, AlarmAnalyticsService analytics, CancellationToken ct) =>
        {
            var f = await FilterAsync(http, from, to, areaId, levels, rules, categories);
            if (f.Error is not null) return f.Error;
            if (f.To - f.From > 31 * AlarmAnalyticsService.DayMs) return EndpointHelpers.BadRequest("复盘区间不能超过 31 天");
            if (gapMinutes is < 1 or > 120) return EndpointHelpers.BadRequest("报警群间隔须在 1～120 分钟之间");
            if (bucketMinutes is < 1 or > 1440) return EndpointHelpers.BadRequest("趋势桶粒度须在 1～1440 分钟之间");
            var result = await analytics.ReviewAsync(f.From, f.To, f.Include, ScadaTime.NowMs(), ct, f.Query, includeSimulated == true,
                gapMinutes ?? 5, bucketMinutes);
            return Results.Ok(result);
        }).Produces<AlarmReviewResult>();

        group.MapGet("/verify", async (int? ruleId, string? beforeFrom, string? beforeTo, string? afterFrom, string? afterTo,
            int? areaId, string? levels, string? rules, string? categories, HttpContext http, AlarmAnalyticsService analytics, CancellationToken ct) =>
        {
            if (ruleId is not int rid || rid <= 0) return EndpointHelpers.BadRequest("请选择要验证的报警规则");
            var now = ScadaTime.NowMs();
            var bFrom = EndpointHelpers.ParseTime(beforeFrom, now - AlarmAnalyticsService.DayMs);
            var bTo = EndpointHelpers.ParseTime(beforeTo, now);
            var aFrom = EndpointHelpers.ParseTime(afterFrom, now - AlarmAnalyticsService.DayMs);
            var aTo = EndpointHelpers.ParseTime(afterTo, now);
            if (bTo <= bFrom || aTo <= aFrom) return EndpointHelpers.BadRequest("治理前后时段无效");
            if (bTo - bFrom != aTo - aFrom) return EndpointHelpers.BadRequest("治理前后时段长度必须相同");
            if (bTo - bFrom > 31 * AlarmAnalyticsService.DayMs) return EndpointHelpers.BadRequest("单个比较时段不能超过 31 天");
            var access = await http.GetAccessAsync();
            if (areaId is int a && !access.Has(Permission.View, a)) return Results.NotFound();
            if (!(await analytics.LoadRulesAsync(ct)).ContainsKey(rid)) return Results.NotFound();
            var levelSet = Set(levels); var ruleSet = Set(rules); var categorySet = CategorySet(categories);
            var include = Include(access, areaId, levelSet, ruleSet, categorySet);
            var query = QueryFilter(access, areaId, levelSet, ruleSet, categorySet);
            var result = await analytics.VerifyRuleAsync(rid, bFrom, bTo, aFrom, aTo, include, ct, query);
            return Results.Ok(new AlarmVerifyResponse(
                result.RuleId, result.Before.From, result.Before.To, result.After.From, result.After.To,
                result.Before, result.After,
                new AlarmVerifyDelta(
                    result.After.Total - result.Before.Total,
                    result.After.Critical - result.Before.Critical,
                    result.After.Fleeting - result.Before.Fleeting,
                    result.After.ChatterEpisodes - result.Before.ChatterEpisodes)));
        }).Produces<AlarmVerifyResponse>();

        group.MapGet("/export", async (string? format, string? from, string? to, int? areaId, string? levels, string? rules, string? categories, int? top,
            HttpContext http, AlarmAnalyticsService analytics, IOptions<ScadaSettings> options, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            var pdf = string.Equals(format, "pdf", StringComparison.OrdinalIgnoreCase);
            if (!pdf && !string.Equals(format ?? "xlsx", "xlsx", StringComparison.OrdinalIgnoreCase)) return EndpointHelpers.BadRequest("格式须为 xlsx 或 pdf");
            var f = await FilterAsync(http, from, to, areaId, levels, rules, categories);
            if (f.Error is not null) return f.Error;
            var th = (await analytics.GetThresholdsAsync(ct)).Thresholds;
            if (top is int n) th.TopN = Math.Clamp(n, 1, 100);
            var report = await analytics.AnalyzeAsync(f.From, f.To, f.Include, ScadaTime.NowMs(), th, ct, f.Query);
            var locale = Localizer.RequestLocale(http);
            var title = Localizer.T("报警统计分析", locale);
            var sections = AlarmAnalyticsExport.Sections(report, analytics.Zone, locale);
            var stamp = ReportExcel.Local(ScadaTime.NowMs(), analytics.Zone);
            var bytes = pdf ? AlarmAnalyticsExport.Pdf(title, sections, options.Value.ReportFontPath, Localizer.T($"生成于 {stamp}", locale)) : AlarmAnalyticsExport.Xlsx(title, sections);
            await using (var db = await factory.CreateDbContextAsync(ct))
            {
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
                runtime.OperationLogs.Add(new OperationLog
                {
                    UserId = http.User.GetUserId(), UserName = http.User.GetUserName(), Ts = ScadaTime.NowMs(), Action = "导出报警统计分析", Result = "成功", TargetType = "AlarmAnalytics",
                    Details = System.Text.Json.JsonSerializer.Serialize(new { format = pdf ? "pdf" : "xlsx", from = f.From, to = f.To, areaId, levels, rules, categories })
                });
                await db.SaveChangesAsync(ct);
                await runtime.SaveChangesAsync(ct);
            }
            var name = $"alarm-analytics-{DateTimeOffset.FromUnixTimeMilliseconds(f.From):yyyyMMdd}-{DateTimeOffset.FromUnixTimeMilliseconds(f.To):yyyyMMdd}";
            return pdf ? Results.File(bytes, "application/pdf", name + ".pdf")
                : Results.File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", name + ".xlsx");
        }).WithQueryBudget(QueryBudgetLane.Export)
            .Produces(StatusCodes.Status200OK, contentType: "application/pdf")
            .Produces(StatusCodes.Status200OK, contentType: "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet")
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden,
                StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable, StatusCodes.Status504GatewayTimeout);

        group.MapGet("/thresholds", async (AlarmAnalyticsService analytics, CancellationToken ct) =>
        {
            var (thresholds, revision) = await analytics.GetThresholdsAsync(ct);
            return Results.Ok(new { thresholds, revision, defaults = analytics.Defaults() });
        });

        group.MapPut("/thresholds", async (AlarmThresholdsRequest request, HttpContext http, AlarmAnalyticsService analytics, AlarmRollupService rollup,
            IOptions<ScadaSettings> options, IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            if (request.Thresholds is null) return EndpointHelpers.BadRequest("阈值不能为空");
            if (request.Thresholds.Validate() is string error) return EndpointHelpers.BadRequest(error);
            await using var db = await factory.CreateDbContextAsync(ct);
            var row = await db.AlarmAnalyticsConfigs.SingleOrDefaultAsync(x => x.Id == 1, ct);
            if ((row?.Revision ?? 0) != request.Revision) return ApiProblem.Conflict("阈值已被他人修改，请刷新后重试");
            var before = analytics.Parse(row?.ThresholdsJson);
            if (row is null) { row = new AlarmAnalyticsConfig { Id = 1, Revision = 0 }; db.AlarmAnalyticsConfigs.Add(row); }
            row.ThresholdsJson = AlarmAnalyticsService.Serialize(request.Thresholds);
            row.Revision++; row.UpdatedTs = ScadaTime.NowMs(); row.UpdatedBy = http.User.GetUserName();
            Audit.Enqueue(db, http, "修改报警分析阈值", "AlarmAnalytics", 1, before, request.Thresholds);
            await db.SaveChangesAsync(ct);
            // 瞬时报警秒数影响预聚合中的瞬时计数：重算小时保留期内的预聚合。
            if (before.FleetingSec != request.Thresholds.FleetingSec)
                await rollup.RequestRebuildAsync(ScadaTime.NowMs() - options.Value.AlarmRollupHourlyRetentionDays * AlarmAnalyticsService.DayMs, ct);
            return Results.Ok(new { thresholds = request.Thresholds, revision = row.Revision });
        }).RequireAuthorization(AccessPolicies.GlobalConfigure).AddEndpointFilter<AuditFailuresFilter>().MarkConfigurationWrite();

        group.MapGet("/rollups", async (IDbContextFactory<RuntimeDbContext> factory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var state = await db.AlarmRollupStates.AsNoTracking().FirstOrDefaultAsync(x => x.Id == 1, ct);
            return Results.Ok(new
            {
                watermarkTs = state?.WatermarkTs, lastRunTs = state?.LastRunTs, rebuildFromTs = state?.RebuildFromTs, lastError = state?.LastError,
                hourlyRows = await db.AlarmRollups.CountAsync(x => x.Granularity == AlarmRollup.Hour, ct),
                dailyRows = await db.AlarmRollups.CountAsync(x => x.Granularity == AlarmRollup.Day, ct)
            });
        });

        group.MapPost("/rollups/rebuild", async (AlarmRollupRebuildRequest request, HttpContext http, AlarmRollupService rollup, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            if (request.Days is < 1 or > 3660) return EndpointHelpers.BadRequest("回补天数须为 1～3660");
            var fromTs = ScadaTime.NowMs() - request.Days * AlarmAnalyticsService.DayMs;
            await rollup.RequestRebuildAsync(fromTs, ct);
            await using (var db = await factory.CreateDbContextAsync(ct))
            {
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
                runtime.OperationLogs.Add(Audit.Change(http, $"重算报警预聚合：最近 {request.Days} 天", "AlarmAnalytics", 1, null, new { days = request.Days, fromTs }));
                await db.SaveChangesAsync(ct);
                await runtime.SaveChangesAsync(ct);
            }
            // 立即执行一轮（同一时刻只有一轮在跑）。
            var written = await rollup.RunOnceAsync(ScadaTime.NowMs(), ct);
            return Results.Ok(new { written });
        }).RequireAuthorization(AccessPolicies.GlobalConfigure).AddEndpointFilter<AuditFailuresFilter>().MarkConfigurationWrite();
    }
}
