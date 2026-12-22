using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Engine.Alarms;
using Scada.Server.Auth;
using Scada.Server.Services;

namespace Scada.Server.Endpoints;

public sealed record DeviceDependencyRequest(
    int UpstreamDeviceId, int DownstreamDeviceId, string? Relation, string? Note, bool Enabled = true);

public sealed record DeviceDependencyView(
    int Id, int UpstreamDeviceId, string UpstreamDeviceName, int DownstreamDeviceId, string DownstreamDeviceName,
    string Relation, string Note, bool Enabled, long UpdatedTs, string UpdatedBy);

public sealed record MaintenanceKnowledgeRequest(
    string Title, int? DeviceId, int? RuleId, string? Keywords, string? Cause, string? Action, string? Reference, bool Enabled = true);

public sealed record MaintenanceKnowledgeView(
    int Id, string Title, int? DeviceId, string? DeviceName, int? RuleId, string? RuleMessage,
    string Keywords, string Cause, string Action, string Reference, bool Enabled, long UpdatedTs, string UpdatedBy);

/// <summary>
/// 报警洪水分析与根因定位接口：
/// 分析结果只读派生，保留全部原始报警并按设备/时间/关联组筛选；
/// 设备上下游依赖与维修知识由配置权限维护，写入走配置审计（MarkConfigurationWrite + IAuditedEntity）。
/// </summary>
public static class AlarmFloodEndpoints
{
    public static void MapAlarmFloodEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/alarms");

        group.MapGet("/flood-analysis", async (string? from, string? to, int? deviceId, string? groupId, int? windowMinutes, bool? includeSimulated,
            HttpContext http, AlarmFloodAnalysisService analysis, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            var now = ScadaTime.NowMs();
            var toMs = EndpointHelpers.ParseTime(to, now);
            var fromMs = EndpointHelpers.ParseTime(from, toMs - AlarmAnalyticsService.DayMs);
            if (toMs <= fromMs) return EndpointHelpers.BadRequest("结束时间须晚于开始时间");
            if (toMs - fromMs > AlarmAnalyticsEndpoints.MaxRangeMs) return EndpointHelpers.BadRequest("洪水分析区间不能超过 366 天");
            if (windowMinutes is < 1 or > 120) return EndpointHelpers.BadRequest("关联时间窗须在 1～120 分钟之间");
            if (deviceId is int device && !access.CanDevice(Permission.View, device)) return Results.NotFound();
            var filter = AlarmAnalyticsEndpoints.QueryFilter(access, null, null, null, null);
            var result = await analysis.AnalyzeAsync(
                new AlarmFloodAnalysisQuery(fromMs, toMs, deviceId, groupId, windowMinutes ?? 10, includeSimulated == true, filter), ct);
            return Results.Ok(result);
        }).Produces<AlarmFloodAnalysisResult>().RequireAuthorization(AccessPolicies.View).WithQueryBudget(QueryBudgetLane.Mes);

        group.MapGet("/flood-dependencies", async (HttpContext http, IDbContextFactory<ConfigDbContext> contextFactory, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            await using var db = await contextFactory.CreateDbContextAsync(ct);
            var dependencies = await db.DeviceDependencies.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);
            var names = await db.Devices.AsNoTracking().Select(x => new { x.Id, x.Name }).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
            var visible = dependencies
                .Where(x => access.CanDevice(Permission.View, x.UpstreamDeviceId) && access.CanDevice(Permission.View, x.DownstreamDeviceId))
                .Select(x => new DeviceDependencyView(
                    x.Id, x.UpstreamDeviceId, names.GetValueOrDefault(x.UpstreamDeviceId, $"#{x.UpstreamDeviceId}"),
                    x.DownstreamDeviceId, names.GetValueOrDefault(x.DownstreamDeviceId, $"#{x.DownstreamDeviceId}"),
                    x.Relation, x.Note, x.Enabled, x.UpdatedTs, x.UpdatedBy))
                .ToList();
            return Results.Ok(visible);
        }).Produces<List<DeviceDependencyView>>().RequireAuthorization(AccessPolicies.View);

        group.MapPost("/flood-dependencies", async (DeviceDependencyRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> contextFactory, CancellationToken ct) =>
        {
            if (await EndpointHelpers.RequireDeviceAsync(http, request.UpstreamDeviceId, Permission.Configure, "新增设备依赖") is { } deniedUp) return deniedUp;
            if (await EndpointHelpers.RequireDeviceAsync(http, request.DownstreamDeviceId, Permission.Configure, "新增设备依赖") is { } deniedDown) return deniedDown;
            var relation = (request.Relation ?? "").Trim();
            var note = (request.Note ?? "").Trim();
            if (relation.Length > 64) return EndpointHelpers.BadRequest("关系说明不能超过 64 个字符");
            if (note.Length > 500) return EndpointHelpers.BadRequest("备注不能超过 500 个字符");

            await using var db = await contextFactory.CreateDbContextAsync(ct);
            if (await ValidateDependencyAsync(db, request.UpstreamDeviceId, request.DownstreamDeviceId, null, ct) is { } error)
                return EndpointHelpers.BadRequest(error);

            var entity = new DeviceDependency
            {
                UpstreamDeviceId = request.UpstreamDeviceId,
                DownstreamDeviceId = request.DownstreamDeviceId,
                Relation = relation,
                Note = note,
                Enabled = request.Enabled,
                UpdatedTs = ScadaTime.NowMs(),
                UpdatedBy = http.User.GetUserName()
            };
            db.DeviceDependencies.Add(entity);
            await db.SaveChangesAsync(ct);
            var names = await db.Devices.AsNoTracking().Where(x => x.Id == entity.UpstreamDeviceId || x.Id == entity.DownstreamDeviceId)
                .ToDictionaryAsync(x => x.Id, x => x.Name, ct);
            return Results.Created($"/api/alarms/flood-dependencies/{entity.Id}", ToView(entity, names));
        }).Produces<DeviceDependencyView>(StatusCodes.Status201Created).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();

        group.MapPut("/flood-dependencies/{id:int}", async (int id, DeviceDependencyRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> contextFactory, CancellationToken ct) =>
        {
            await using var db = await contextFactory.CreateDbContextAsync(ct);
            var entity = await db.DeviceDependencies.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (entity is null) return Results.NotFound();
            foreach (var deviceId in new[] { entity.UpstreamDeviceId, entity.DownstreamDeviceId, request.UpstreamDeviceId, request.DownstreamDeviceId }.Distinct())
            {
                if (await EndpointHelpers.RequireDeviceAsync(http, deviceId, Permission.Configure, $"修改设备依赖 #{id}") is { } denied) return denied;
            }
            var relation = (request.Relation ?? "").Trim();
            var note = (request.Note ?? "").Trim();
            if (relation.Length > 64) return EndpointHelpers.BadRequest("关系说明不能超过 64 个字符");
            if (note.Length > 500) return EndpointHelpers.BadRequest("备注不能超过 500 个字符");
            if (await ValidateDependencyAsync(db, request.UpstreamDeviceId, request.DownstreamDeviceId, id, ct) is { } error)
                return EndpointHelpers.BadRequest(error);

            entity.UpstreamDeviceId = request.UpstreamDeviceId;
            entity.DownstreamDeviceId = request.DownstreamDeviceId;
            entity.Relation = relation;
            entity.Note = note;
            entity.Enabled = request.Enabled;
            entity.UpdatedTs = ScadaTime.NowMs();
            entity.UpdatedBy = http.User.GetUserName();
            await db.SaveChangesAsync(ct);
            var names = await db.Devices.AsNoTracking().Where(x => x.Id == entity.UpstreamDeviceId || x.Id == entity.DownstreamDeviceId)
                .ToDictionaryAsync(x => x.Id, x => x.Name, ct);
            return Results.Ok(ToView(entity, names));
        }).Produces<DeviceDependencyView>(StatusCodes.Status200OK).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();

        group.MapDelete("/flood-dependencies/{id:int}", async (int id, HttpContext http, IDbContextFactory<ConfigDbContext> contextFactory, CancellationToken ct) =>
        {
            await using var db = await contextFactory.CreateDbContextAsync(ct);
            var entity = await db.DeviceDependencies.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (entity is null) return Results.NotFound();
            foreach (var deviceId in new[] { entity.UpstreamDeviceId, entity.DownstreamDeviceId }.Distinct())
            {
                if (await EndpointHelpers.RequireDeviceAsync(http, deviceId, Permission.Configure, $"删除设备依赖 #{id}") is { } denied) return denied;
            }
            db.DeviceDependencies.Remove(entity);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).Produces(StatusCodes.Status204NoContent).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();

        group.MapGet("/maintenance-knowledge", async (HttpContext http, IDbContextFactory<ConfigDbContext> contextFactory, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            await using var db = await contextFactory.CreateDbContextAsync(ct);
            var rows = await db.MaintenanceKnowledge.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);
            var deviceNames = await db.Devices.AsNoTracking().Select(x => new { x.Id, x.Name }).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
            var rules = await db.AlarmRules.AsNoTracking().Select(x => new { x.Id, x.TagId, x.Message }).ToListAsync(ct);
            var ruleById = rules.ToDictionary(x => x.Id);
            var tagAreaVisible = new Dictionary<int, bool>();
            bool CanRuleView(int? ruleId)
            {
                if (ruleId is not int rid || !ruleById.TryGetValue(rid, out var rule)) return true;
                if (!tagAreaVisible.TryGetValue(rule.TagId, out var ok))
                    tagAreaVisible[rule.TagId] = ok = access.CanTag(Permission.View, rule.TagId);
                return ok;
            }
            var views = rows
                .Where(x => x.DeviceId is int did ? access.CanDevice(Permission.View, did)
                    : x.RuleId is not null ? CanRuleView(x.RuleId)
                    : access.HasAny(Permission.View))
                .Where(x => x.DeviceId is not int did2 || access.CanDevice(Permission.View, did2))
                .Select(x => ToView(x, deviceNames, ruleById.TryGetValue(x.RuleId ?? 0, out var rule) ? rule.Message : null))
                .ToList();
            return Results.Ok(views);
        }).Produces<List<MaintenanceKnowledgeView>>().RequireAuthorization(AccessPolicies.View);

        group.MapPost("/maintenance-knowledge", async (MaintenanceKnowledgeRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> contextFactory, CancellationToken ct) =>
        {
            if (await AuthorizeKnowledgeWriteAsync(http, request.DeviceId, "新增维修知识") is { } denied) return denied;
            await using var db = await contextFactory.CreateDbContextAsync(ct);
            var normalized = NormalizeKnowledge(request);
            if (await ValidateKnowledgeAsync(db, normalized, null, ct) is { } error) return EndpointHelpers.BadRequest(error);
            normalized.UpdatedTs = ScadaTime.NowMs();
            normalized.UpdatedBy = http.User.GetUserName();
            db.MaintenanceKnowledge.Add(normalized);
            await db.SaveChangesAsync(ct);
            var names = await db.Devices.AsNoTracking().Where(x => x.Id == normalized.DeviceId).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
            var ruleMessage = normalized.RuleId is int rid ? await db.AlarmRules.AsNoTracking().Where(x => x.Id == rid).Select(x => x.Message).FirstOrDefaultAsync(ct) : null;
            return Results.Created($"/api/alarms/maintenance-knowledge/{normalized.Id}", ToView(normalized, names, ruleMessage));
        }).Produces<MaintenanceKnowledgeView>(StatusCodes.Status201Created).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();

        group.MapPut("/maintenance-knowledge/{id:int}", async (int id, MaintenanceKnowledgeRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> contextFactory, CancellationToken ct) =>
        {
            await using var db = await contextFactory.CreateDbContextAsync(ct);
            var entity = await db.MaintenanceKnowledge.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (entity is null) return Results.NotFound();
            if (await AuthorizeKnowledgeWriteAsync(http, entity.DeviceId, $"修改维修知识 #{id}") is { } oldDenied) return oldDenied;
            if (await AuthorizeKnowledgeWriteAsync(http, request.DeviceId, $"修改维修知识 #{id}") is { } denied) return denied;
            var normalized = NormalizeKnowledge(request);
            if (await ValidateKnowledgeAsync(db, normalized, id, ct) is { } error) return EndpointHelpers.BadRequest(error);
            entity.Title = normalized.Title;
            entity.DeviceId = normalized.DeviceId;
            entity.RuleId = normalized.RuleId;
            entity.Keywords = normalized.Keywords;
            entity.Cause = normalized.Cause;
            entity.Action = normalized.Action;
            entity.Reference = normalized.Reference;
            entity.Enabled = normalized.Enabled;
            entity.UpdatedTs = ScadaTime.NowMs();
            entity.UpdatedBy = http.User.GetUserName();
            await db.SaveChangesAsync(ct);
            var names = await db.Devices.AsNoTracking().Where(x => x.Id == entity.DeviceId).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
            var ruleMessage = entity.RuleId is int rid ? await db.AlarmRules.AsNoTracking().Where(x => x.Id == rid).Select(x => x.Message).FirstOrDefaultAsync(ct) : null;
            return Results.Ok(ToView(entity, names, ruleMessage));
        }).Produces<MaintenanceKnowledgeView>(StatusCodes.Status200OK).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();

        group.MapDelete("/maintenance-knowledge/{id:int}", async (int id, HttpContext http, IDbContextFactory<ConfigDbContext> contextFactory, CancellationToken ct) =>
        {
            await using var db = await contextFactory.CreateDbContextAsync(ct);
            var entity = await db.MaintenanceKnowledge.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (entity is null) return Results.NotFound();
            if (await AuthorizeKnowledgeWriteAsync(http, entity.DeviceId, $"删除维修知识 #{id}") is { } denied) return denied;
            db.MaintenanceKnowledge.Remove(entity);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).Produces(StatusCodes.Status204NoContent).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();
    }

    private static DeviceDependencyView ToView(DeviceDependency entity, IReadOnlyDictionary<int, string> names) => new(
        entity.Id, entity.UpstreamDeviceId, names.GetValueOrDefault(entity.UpstreamDeviceId, $"#{entity.UpstreamDeviceId}"),
        entity.DownstreamDeviceId, names.GetValueOrDefault(entity.DownstreamDeviceId, $"#{entity.DownstreamDeviceId}"),
        entity.Relation, entity.Note, entity.Enabled, entity.UpdatedTs, entity.UpdatedBy);

    private static MaintenanceKnowledgeView ToView(MaintenanceKnowledge entity, IReadOnlyDictionary<int, string> names, string? ruleMessage) => new(
        entity.Id, entity.Title, entity.DeviceId, entity.DeviceId is int did ? names.GetValueOrDefault(did) : null,
        entity.RuleId, ruleMessage, entity.Keywords, entity.Cause, entity.Action, entity.Reference, entity.Enabled, entity.UpdatedTs, entity.UpdatedBy);

    private static async Task<string?> ValidateDependencyAsync(ConfigDbContext db, int up, int down, int? excludeId, CancellationToken ct)
    {
        if (up == down) return "上下游设备不能相同";
        if (!await db.Devices.AnyAsync(x => x.Id == up, ct)) return "上游设备不存在";
        if (!await db.Devices.AnyAsync(x => x.Id == down, ct)) return "下游设备不存在";
        var others = await db.DeviceDependencies.AsNoTracking()
            .Where(x => x.Id != (excludeId ?? 0))
            .Select(x => new { x.UpstreamDeviceId, x.DownstreamDeviceId })
            .ToListAsync(ct);
        if (others.Any(x => x.UpstreamDeviceId == up && x.DownstreamDeviceId == down))
            return "设备依赖已存在";
        // 环检测：新增 up→down 时，如果已有 down→…→up 的路径就会成环。
        var edges = others.GroupBy(x => x.UpstreamDeviceId)
            .ToDictionary(g => g.Key, g => g.Select(x => x.DownstreamDeviceId).ToList());
        var stack = new Stack<int>();
        stack.Push(down);
        var seen = new HashSet<int>();
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            if (current == up) return "设备依赖不能形成环";
            if (!seen.Add(current)) continue;
            if (edges.TryGetValue(current, out var next))
                foreach (var n in next) stack.Push(n);
        }
        return null;
    }

    private static MaintenanceKnowledge NormalizeKnowledge(MaintenanceKnowledgeRequest request) => new()
    {
        Title = (request.Title ?? "").Trim(),
        DeviceId = request.DeviceId,
        RuleId = request.RuleId,
        Keywords = (request.Keywords ?? "").Trim(),
        Cause = (request.Cause ?? "").Trim(),
        Action = (request.Action ?? "").Trim(),
        Reference = (request.Reference ?? "").Trim(),
        Enabled = request.Enabled
    };

    private static async Task<string?> ValidateKnowledgeAsync(ConfigDbContext db, MaintenanceKnowledge entity, int? excludeId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(entity.Title)) return "维修知识标题不能为空";
        if (entity.Title.Length > 200) return "维修知识标题不能超过 200 个字符";
        if (entity.Keywords.Length > 500) return "关键词不能超过 500 个字符";
        if (entity.Cause.Length > 1000) return "原因说明不能超过 1000 个字符";
        if (entity.Action.Length > 2000) return "处理建议不能超过 2000 个字符";
        if (entity.Reference.Length > 500) return "参考资料不能超过 500 个字符";
        if (string.IsNullOrWhiteSpace(entity.Cause) && string.IsNullOrWhiteSpace(entity.Action))
            return "原因说明与处理建议至少填写一项";
        if (entity.DeviceId is null && entity.RuleId is null && AlarmFloodAnalyzer.SplitKeywords(entity.Keywords).Count == 0)
            return "维修知识至少关联设备、规则或关键词之一";
        if (entity.DeviceId is int deviceId && !await db.Devices.AnyAsync(x => x.Id == deviceId, ct))
            return "关联设备不存在";
        if (entity.RuleId is int ruleId && !await db.AlarmRules.AnyAsync(x => x.Id == ruleId, ct))
            return "关联报警规则不存在";
        _ = excludeId;
        return null;
    }

    private static async Task<IResult?> AuthorizeKnowledgeWriteAsync(HttpContext http, int? deviceId, string action)
    {
        if (deviceId is int did)
            return await EndpointHelpers.RequireDeviceAsync(http, did, Permission.Configure, action);
        var access = await http.GetAccessAsync();
        return access.HasAny(Permission.Configure) ? null : await Audit.ForbidAsync(http, action, "需要全局或区域的配置权限", "MaintenanceKnowledge", "");
    }
}