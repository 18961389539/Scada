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

namespace Scada.Server.Endpoints;

public sealed record AlarmAckRequest(string? Note);
public sealed record AlarmNoteRequest(string? Note);
public sealed record AlarmSuppressRequest(string? Reason, int? Minutes = null);
public sealed record AlarmUnsuppressRequest(string? Note = null);
public sealed record AlarmEscalateRequest(string? Note = null);
public sealed record AlarmActionResponse(bool Success, object Alarm);

/// <summary>A filtered alarm page and its exact visible result count.</summary>
public sealed record AlarmPageResponse(IReadOnlyList<object> Items, int Total, int Offset, int Limit, bool Capped);

public static class AlarmEndpoints
{
    // 列表/详情对外的报警视图：在实体字段之外给出 ISA-18.2 状态。
    public static object View(AlarmEvent x, AccessContext? access = null) => new
    {
        x.Id, x.TagId, x.DeviceId, x.GatewayId, x.RuleId, x.Level, x.Category, x.Consequence, x.ResponseTimeSec,
        x.Value, x.StartTs, x.EndTs, x.EndReason, x.AckUser, x.AckTs, x.AckNote, x.Message, x.MessageEn,
        x.Shelved, x.Suppressed, x.SuppressReason, x.SuppressSource, x.SuppressedBy, x.SuppressedTs, x.SuppressUntilTs,
        x.Escalated, x.EscalatedTs, x.EscalationCount, x.OutOfService, x.MergedCount, x.FloodAreaId, x.CorrelationId,
        x.Chattering, x.FirstOut, x.FirstUp, x.Simulated,
        state = AlarmStates.Of(x),
        status = AlarmStateMachine.StatusOf(x).ToString(),
        annunciated = AlarmStates.Annunciated(x),
        areas = Areas(access, x)
    };

    // 与 CanAlarm 同一套区域：有测点用测点区域，否则用设备区域。都没有时为空，表示系统报警按「任一确认权」处理。
    private static int[] Areas(AccessContext? access, AlarmEvent alarm)
    {
        if (access is null) return [];
        if (alarm.TagId is int tagId)
            return access.Model.TagAreas.TryGetValue(tagId, out var areas) ? areas : [];
        if (alarm.DeviceId is int deviceId && access.Model.DeviceAreas.TryGetValue(deviceId, out var area))
            return [area];
        return [];
    }

    internal static AlarmQueryFilter VisibilityFilter(AccessContext access, params Permission[] permissions)
    {
        var restricted = !permissions.All(access.HasGlobal);
        return new AlarmQueryFilter(
            VisibleTagIds: restricted ? access.Model.TagAreas.Keys.Where(id => permissions.All(permission => access.CanTag(permission, id))).ToArray() : null,
            VisibleDeviceIds: restricted ? access.Model.DeviceAreas.Keys.Where(id => permissions.All(permission => access.CanDevice(permission, id))).ToArray() : null,
            IncludeSystemAlarms: permissions.All(access.HasAny));
    }

    public static void MapAlarmEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/alarms");

        group.MapGet("", async (
            string? from,
            string? to,
            bool? activeOnly,
            bool? live,
            bool? unackedOnly,
            bool? includeShelved,
            bool? priorityFirst,
            int? limit,
            string? tagIds,
            bool? touch,
            HttpContext http,
            AlarmService alarmService,
            CancellationToken cancellationToken) =>
        {
            var access = await http.GetAccessAsync();
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var defaultTo = EndpointHelpers.ParseTime(to, now);
            // 实时视图（活动或未确认）默认不限时间；“恢复未确认”也必须留在实时视图里，直到有人确认。
            var realtime = activeOnly == true || live == true;
            long? toMs = realtime && string.IsNullOrWhiteSpace(to) ? null : defaultTo;
            long? fromMs = realtime && string.IsNullOrWhiteSpace(from) ? null : EndpointHelpers.ParseTime(from, defaultTo - (long)TimeSpan.FromDays(1).TotalMilliseconds);
            int[]? markerTags = null;
            if (!string.IsNullOrWhiteSpace(tagIds))
            {
                var parts = tagIds.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (parts.Length is 0 or > 50 || parts.Any(part => !int.TryParse(part, out var id) || id <= 0))
                    return EndpointHelpers.BadRequest("测点 ID 无效");
                markerTags = parts.Select(int.Parse).Distinct().ToArray();
            }
            if (touch == true && markerTags is null) return EndpointHelpers.BadRequest("按区间标记报警时必须指定测点");
            // 区域可见性条件下推到查询层：受限用户也能取满 limit，不必先多取再在内存里过滤。
            var visibility = VisibilityFilter(access, Permission.View);
            var filter = markerTags is null && touch != true
                ? visibility
                : visibility with { TagIds = markerTags, TouchWindow = touch == true };
            var take = Math.Clamp(limit ?? 500, 1, 5000);
            var alarms = await alarmService.QueryAsync(fromMs, toMs, activeOnly ?? false, take, cancellationToken, unackedOnly == true, includeShelved ?? true, live == true, priorityFirst == true, filter: filter);
            return Results.Ok(alarms.Select(x => View(x, access)).ToList());
        }).Produces<IReadOnlyList<object>>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status429TooManyRequests)
            .WithSummary("Query visible live or historical alarms");

        group.MapGet("/page", async (
            string? from,
            string? to,
            bool? live,
            bool? priorityFirst,
            string? state,
            AlarmLevel? level,
            AlarmCategory? category,
            bool? simulated,
            string? keyword,
            int? tagId,
            string? tagIds,
            int? offset,
            int? limit,
            HttpContext http,
            AlarmService alarmService,
            CancellationToken cancellationToken) =>
        {
            var access = await http.GetAccessAsync();
            AlarmListState? listState = null;
            if (state is not null)
            {
                if (!Enum.TryParse<AlarmListState>(state, true, out var parsed) || !Enum.IsDefined(parsed))
                {
                    var stateOptions = string.Join("/", Enum.GetNames<AlarmListState>());
                    return EndpointHelpers.BadRequest($"报警状态筛选无效：{state}（可选 {stateOptions}）");
                }
                listState = parsed;
            }
            if (level is not null && !Enum.IsDefined(level.Value))
            {
                var levelOptions = string.Join("/", Enum.GetNames<AlarmLevel>());
                return EndpointHelpers.BadRequest($"报警等级筛选无效：{level}（可选 {levelOptions}）");
            }
            if (category is not null && !Enum.IsDefined(category.Value))
            {
                var categoryOptions = string.Join("/", Enum.GetNames<AlarmCategory>());
                return EndpointHelpers.BadRequest($"报警类别筛选无效：{category}（可选 {categoryOptions}）");
            }
            if (tagId is <= 0) return EndpointHelpers.BadRequest("测点 ID 必须大于 0");
            int[]? markerTags = null;
            if (!string.IsNullOrWhiteSpace(tagIds))
            {
                var parts = tagIds.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                var parsed = new List<int>();
                foreach (var part in parts)
                {
                    if (!int.TryParse(part, out var id) || id <= 0)
                        return EndpointHelpers.BadRequest($"测点 ID 无效：{part}");
                    parsed.Add(id);
                }
                markerTags = parsed.Distinct().ToArray();
            }
            if (tagId is int single && single > 0)
                markerTags = (markerTags ?? []).Append(single).Distinct().ToArray();
            var defaultTo = EndpointHelpers.ParseTime(to, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            long? toMs = live == true && string.IsNullOrWhiteSpace(to) ? null : defaultTo;
            long? fromMs = live == true && string.IsNullOrWhiteSpace(from) ? null
                : EndpointHelpers.ParseTime(from, defaultTo - (long)TimeSpan.FromDays(1).TotalMilliseconds);
            if (fromMs > toMs) return EndpointHelpers.BadRequest("结束时间不能早于开始时间");
            var pageSize = Math.Clamp(limit ?? 100, 1, 500);
            var skip = Math.Max(offset ?? 0, 0);
            var filter = VisibilityFilter(access, Permission.View) with { State = listState, Level = level, Category = category, Simulated = simulated, Keyword = keyword, TagIds = markerTags };
            var total = await alarmService.CountAsync(fromMs, toMs, cancellationToken: cancellationToken, liveOnly: live == true, filter: filter);
            var items = await alarmService.QueryAsync(fromMs, toMs, false, pageSize, cancellationToken,
                liveOnly: live == true, priorityFirst: live == true && priorityFirst != false, skip: skip, filter: filter);
            return Results.Ok(new AlarmPageResponse(items.Select(x => View(x, access)).ToList(), total, skip, pageSize, false));
        })
            .WithSummary("Query a filtered live or historical alarm page")
            .WithDescription("Applies state, level, category, keyword, tag and area visibility before counting and paging. Live queries include active and recently returned unacknowledged alarms, ordered by severity then newest first unless priorityFirst=false. Historical queries use newest first.")
            .Produces<AlarmPageResponse>()
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status429TooManyRequests);

        group.MapGet("/{id:int}/timeline", async (int id, HttpContext http, AlarmService alarmService, IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            var timeline = await alarmService.TimelineAsync(id, ct);
            if (timeline is not { } t) return Results.NotFound();
            var access = await http.GetAccessAsync();
            if (!EndpointHelpers.CanAlarm(access, Permission.View, t.Alarm)) return Results.NotFound();
            // 规则上的原因/处置随详情返回，操作员不必再跳到规则页对照。
            object? guidance = null;
            if (t.Alarm.RuleId is int ruleId)
            {
                await using var db = await factory.CreateDbContextAsync(ct);
                guidance = await db.AlarmRules.AsNoTracking().Where(x => x.Id == ruleId)
                    .Select(x => new { x.Cause, x.Action, x.CauseEn, x.ActionEn }).FirstOrDefaultAsync(ct);
            }

            return Results.Ok(new { alarm = View(t.Alarm, access), activities = t.Activities, notifications = t.Notifications, guidance });
        });

        group.MapPost("/{id:int}/ack", async (
            int id,
            HttpContext http,
            AlarmService alarmService,
            IDbContextFactory<RuntimeDbContext> runtime,
            CancellationToken cancellationToken) =>
        {
            // 请求体可选：旧客户端无请求体（或任意 Content-Type）直接确认；带 JSON 时读取备注。
            var request = await ReadOptionalAsync<AlarmAckRequest>(http, cancellationToken);
            if (await RequireAlarmAsync(http, runtime, id, $"确认报警 #{id}", cancellationToken) is { } denied) return denied;
            if (request?.Note is { Length: > 1000 }) return EndpointHelpers.BadRequest("备注不能超过 1000 字");
            // 严重报警确认必须留下处理说明，避免关键报警被无记录地确认。
            await using (var db = await runtime.CreateDbContextAsync(cancellationToken))
            {
                var level = await db.AlarmEvents.AsNoTracking().Where(x => x.Id == id)
                    .Select(x => (AlarmLevel?)x.Level).FirstOrDefaultAsync(cancellationToken);
                if (level == AlarmLevel.Critical && string.IsNullOrWhiteSpace(request?.Note))
                {
                    return EndpointHelpers.BadRequest("严重报警确认必须填写处理说明");
                }
            }

            var alarm = await alarmService.AckAsync(id, http.User.GetUserName(), request?.Note, cancellationToken);
            return alarm is not null ? Results.Ok(new { success = true, alarm = View(alarm, await http.GetAccessAsync()) }) : Results.NotFound();
        }).RequireAuthorization(AccessPolicies.AckAlarm).AddEndpointFilter<AuditFailuresFilter>().RequireControlSession();

        group.MapPost("/{id:int}/notes", async (
            int id,
            AlarmNoteRequest request,
            HttpContext http,
            AlarmService alarmService,
            IDbContextFactory<RuntimeDbContext> runtime,
            CancellationToken cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(request.Note)) return EndpointHelpers.BadRequest("备注不能为空");
            if (request.Note.Length > 1000) return EndpointHelpers.BadRequest("备注不能超过 1000 字");
            if (await RequireAlarmAsync(http, runtime, id, $"报警备注 #{id}", cancellationToken) is { } denied) return denied;
            var activity = await alarmService.AddNoteAsync(id, http.User.GetUserName(), request.Note, cancellationToken);
            return activity is null ? Results.NotFound() : Results.Ok(activity);
        }).RequireAuthorization(AccessPolicies.AckAlarm).AddEndpointFilter<AuditFailuresFilter>().RequireControlSession();

        // 实时概况：各状态数量、暂挂/停用数、10 分钟洪水检测。
        group.MapGet("/summary", async (HttpContext http, AlarmService alarmService, AlarmKpiService kpi, AlarmShelfService shelf,
            AlarmFloodGuard floodGuard, IOptions<ScadaSettings> options, IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            var counts = await alarmService.CountStatesAsync(VisibilityFilter(access, Permission.View), ct);
            var ackableUnack = await alarmService.CountAsync(null, null, cancellationToken: ct, liveOnly: true,
                filter: VisibilityFilter(access, Permission.View, Permission.AckAlarm) with { State = AlarmListState.Unack, Simulated = false });
            await shelf.EnsureLoadedAsync(ct);
            await using var db = await factory.CreateDbContextAsync(ct);
            var rules = await db.AlarmRules.AsNoTracking().Select(x => new { x.Id, x.TagId, x.OutOfService }).ToListAsync(ct);
            var visibleRules = rules.Where(x => access.CanTag(Permission.View, x.TagId)).ToList();
            var visibleRuleIds = visibleRules.Select(x => x.Id).ToHashSet();
            var flood = await kpi.FloodAsync(x => EndpointHelpers.CanAlarm(access, Permission.View, x), null, ct);
            // 运行期洪水按区域统计；区域受限用户只看到自己有权查看的区域。
            var allowedAreas = access.AreasWith(Permission.View);
            var floodAreas = floodGuard.Snapshot(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
                .Where(x => x.AreaId is int area ? allowedAreas is null || allowedAreas.Contains(area) : allowedAreas is null)
                .ToList();
            var areaNames = await db.Areas.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Name, ct);
            var policy = options.Value;
            var escalated = await alarmService.CountAsync(null, null, cancellationToken: ct, liveOnly: true,
                filter: VisibilityFilter(access, Permission.View) with { State = AlarmListState.Escalated });
            var closedRecent = await alarmService.CountAsync(DateTimeOffset.UtcNow.AddDays(-1).ToUnixTimeMilliseconds(), null,
                cancellationToken: ct, filter: VisibilityFilter(access, Permission.View) with { State = AlarmListState.Closed });
            // 报警引擎诊断：订阅拒收量、边沿回放进度、监控缺口、状态转换表与最近一次主备切换。
            var alarmEngine = http.RequestServices.GetService<AlarmEngine>();
            var engineDiagnostics = alarmEngine?.Diagnostics();
            object? monitoringGaps = null;
            var runtimeFactory = http.RequestServices.GetService<IDbContextFactory<RuntimeDbContext>>();
            if (runtimeFactory is not null)
            {
                try
                {
                    await using var rdb = await runtimeFactory.CreateDbContextAsync(ct);
                    var rows = await rdb.AlarmMonitoringGaps.AsNoTracking()
                        .OrderByDescending(x => x.Id).Take(20)
                        .Select(x => new { x.Id, x.StartTs, x.EndTs, x.FromEdge, x.ToEdge, x.LostEdges, x.SubscriptionDropped, x.Reason, x.AreaIds, x.Detail, x.EndNote })
                        .ToListAsync(ct);
                    monitoringGaps = new
                    {
                        open = engineDiagnostics?.OpenGap ?? rows.Any(x => x.EndTs == null),
                        recent = rows.Select(x => new
                        {
                            x.Id, x.StartTs, x.EndTs, x.FromEdge, x.ToEdge, x.LostEdges, x.SubscriptionDropped,
                            x.Reason, x.AreaIds, x.Detail, x.EndNote, open = x.EndTs == null
                        }).ToList()
                    };
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    monitoringGaps = new { open = engineDiagnostics?.OpenGap ?? false, recent = Array.Empty<object>() };
                }
            }
            return Results.Ok(new
            {
                unack = counts.Unack,
                // 一键确认只处理有 Ack 权的报警；确认框要用这个数，不能用上面按查看权统计的 unack。
                ackableUnack,
                acked = counts.Acked,
                rtnUnack = counts.RtnUnack,
                shelved = counts.Shelved,
                suppressed = counts.Suppressed,
                chattering = counts.Chattering,
                simulatedUnack = counts.SimulatedUnack,
                simulatedAcked = counts.SimulatedAcked,
                simulatedRtnUnack = counts.SimulatedRtnUnack,
                shelvedRules = shelf.Active.Count(x => visibleRuleIds.Contains(x.RuleId)),
                outOfServiceRules = visibleRules.Count(x => x.OutOfService),
                statusCounts = new
                {
                    normal = 0,
                    active = counts.Unack,
                    acknowledged = counts.Acked,
                    shelved = counts.Shelved,
                    suppressed = counts.Suppressed,
                    escalated,
                    outOfService = visibleRules.Count(x => x.OutOfService),
                    returned = counts.RtnUnack,
                    closed = closedRecent
                },
                flood,
                floodGuard = new
                {
                    autoSuppress = policy.AlarmFloodAutoSuppress,
                    firstOut = policy.AlarmFloodFirstOut,
                    suppressMaxLevel = policy.AlarmFloodSuppressMaxLevel,
                    anyInFlood = floodAreas.Any(x => x.InFlood),
                    areas = floodAreas.Select(x => new
                    {
                        x.AreaId,
                        areaName = x.AreaId is int id ? areaNames.GetValueOrDefault(id) : null,
                        x.Count, x.Threshold, x.ExitThreshold, x.InFlood, x.WindowStartTs, x.WindowEndTs,
                        x.FloodStartTs, x.Peak, x.FirstOutEventId, x.SuppressedCount
                    })
                },
                engine = engineDiagnostics,
                monitoringGaps,
                stateMachine = new
                {
                    table = AlarmStateMachine.Table,
                    unifiedStates = Enum.GetNames<AlarmStatus>(),
                    unifiedTable = AlarmStateMachine.UnifiedTable,
                    lastRoleTransition = engineDiagnostics?.LastRoleTransition,
                    lastRoleTransitionTs = engineDiagnostics?.LastRoleTransitionTs
                }
            });
        }).RequireAuthorization(AccessPolicies.View);

        group.MapPost("/{id:int}/suppress", async (
            int id,
            AlarmSuppressRequest request,
            HttpContext http,
            AlarmService alarmService,
            IDbContextFactory<RuntimeDbContext> runtime,
            CancellationToken cancellationToken) =>
        {
            if (await RequireAlarmAsync(http, runtime, id, $"抑制报警 #{id}", cancellationToken) is { } denied) return denied;
            var result = await alarmService.SuppressAsync(id, http.User.GetUserName(), request.Reason, request.Minutes, cancellationToken);
            if (!result.Success) return result.RejectCode == "alarm.not_found" ? Results.NotFound() : EndpointHelpers.BadRequest(result.Error ?? "报警抑制失败");
            return Results.Ok(new AlarmActionResponse(true, View(result.Alarm!, await http.GetAccessAsync())));
        }).Produces<AlarmActionResponse>().RequireAuthorization(AccessPolicies.AckAlarm).AddEndpointFilter<AuditFailuresFilter>().RequireControlSession();

        group.MapPost("/{id:int}/unsuppress", async (
            int id,
            AlarmUnsuppressRequest? request,
            HttpContext http,
            AlarmService alarmService,
            IDbContextFactory<RuntimeDbContext> runtime,
            CancellationToken cancellationToken) =>
        {
            if (await RequireAlarmAsync(http, runtime, id, $"解除报警抑制 #{id}", cancellationToken) is { } denied) return denied;
            var result = await alarmService.UnsuppressAsync(id, http.User.GetUserName(), request?.Note, cancellationToken);
            if (!result.Success) return result.RejectCode == "alarm.not_found" ? Results.NotFound() : EndpointHelpers.BadRequest(result.Error ?? "解除报警抑制失败");
            return Results.Ok(new AlarmActionResponse(true, View(result.Alarm!, await http.GetAccessAsync())));
        }).Produces<AlarmActionResponse>().RequireAuthorization(AccessPolicies.AckAlarm).AddEndpointFilter<AuditFailuresFilter>().RequireControlSession();

        group.MapPost("/{id:int}/escalate", async (
            int id,
            AlarmEscalateRequest? request,
            HttpContext http,
            AlarmService alarmService,
            IDbContextFactory<RuntimeDbContext> runtime,
            CancellationToken cancellationToken) =>
        {
            if (await RequireAlarmAsync(http, runtime, id, $"升级报警 #{id}", cancellationToken) is { } denied) return denied;
            var result = await alarmService.EscalateAsync(id, http.User.GetUserName(), request?.Note, cancellationToken);
            if (!result.Success) return result.RejectCode == "alarm.not_found" ? Results.NotFound() : EndpointHelpers.BadRequest(result.Error ?? "报警升级失败");
            return Results.Ok(new AlarmActionResponse(true, View(result.Alarm!, await http.GetAccessAsync())));
        }).Produces<AlarmActionResponse>().RequireAuthorization(AccessPolicies.AckAlarm).AddEndpointFilter<AuditFailuresFilter>().RequireControlSession();

        group.MapGet("/{id:int}/related", async (
            int id,
            int? windowMinutes,
            HttpContext http,
            IDbContextFactory<RuntimeDbContext> runtime,
            AlarmIncidentService incidents,
            CancellationToken cancellationToken) =>
        {
            await using var db = await runtime.CreateDbContextAsync(cancellationToken);
            var alarm = await db.AlarmEvents.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
            if (alarm is null) return Results.NotFound();
            var access = await http.GetAccessAsync();
            if (!EndpointHelpers.CanAlarm(access, Permission.View, alarm)) return Results.NotFound();
            var related = await incidents.GetRelatedAsync(id, windowMinutes ?? 10, cancellationToken);
            return related is null ? Results.NotFound() : Results.Ok(related);
        }).Produces<AlarmRelatedReport>().RequireAuthorization(AccessPolicies.View);

        group.MapGet("/incidents", async (string? from, string? to, int? windowMinutes, HttpContext http, [Microsoft.AspNetCore.Mvc.FromServices] AlarmIncidentService incidents, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var toMs = EndpointHelpers.ParseTime(to, now);
            var fromMs = EndpointHelpers.ParseTime(from, toMs - (long)TimeSpan.FromDays(1).TotalMilliseconds);
            if (toMs - fromMs > (long)TimeSpan.FromDays(92).TotalMilliseconds) return EndpointHelpers.BadRequest("分组排查区间不能超过 92 天");
            var filter = VisibilityFilter(access, Permission.View);
            return Results.Ok(await incidents.GetAsync(fromMs, toMs, windowMinutes ?? 10, filter.VisibleTagIds,
                filter.VisibleDeviceIds, filter.IncludeSystemAlarms, ct));
        }).RequireAuthorization(AccessPolicies.View).Produces<AlarmIncidentReport>();

        group.MapGet("/kpi", async (string? from, string? to, int? top, double? standingHours, HttpContext http, AlarmKpiService kpi, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var toMs = EndpointHelpers.ParseTime(to, now);
            var fromMs = EndpointHelpers.ParseTime(from, toMs - (long)TimeSpan.FromDays(1).TotalMilliseconds);
            if (toMs - fromMs > (long)TimeSpan.FromDays(92).TotalMilliseconds) return EndpointHelpers.BadRequest("统计区间不能超过 92 天");
            return Results.Ok(await kpi.ComputeAsync(fromMs, toMs, top ?? 10, standingHours, x => EndpointHelpers.CanAlarm(access, Permission.View, x), ct));
        }).RequireAuthorization(AccessPolicies.View);
    }

    private static async Task<T?> ReadOptionalAsync<T>(HttpContext http, CancellationToken ct) where T : class
    {
        if (!http.Request.HasJsonContentType()) return null;
        try { return await http.Request.ReadFromJsonAsync<T>(ct); }
        catch (System.Text.Json.JsonException) { return null; }
    }

    private static async Task<IResult?> RequireAlarmAsync(HttpContext http, IDbContextFactory<RuntimeDbContext> runtime, int id, string action, CancellationToken ct)
    {
        await using var db = await runtime.CreateDbContextAsync(ct);
        var alarm = await db.AlarmEvents.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (alarm is null) return Results.NotFound();
        var access = await http.GetAccessAsync();
        return EndpointHelpers.CanAlarm(access, Permission.AckAlarm, alarm) ? null
            : await Audit.ForbidAsync(http, action, "无权处理该区域的报警", "Alarm", id);
    }
}
