using System.Text.Json.Nodes;
using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Security;
using Scada.Data;

namespace Scada.Server.Mcp;

/// <summary>
/// MCP 统一区域边界。匿名/未绑定 API Key 的受信 LAN 调用保持原有全厂只读语义；
/// 一旦携带外部 API Key 且该 Key 配置了 AreaIds，所有读取、分析、资源与写入都必须限制在该区域集合内。
/// 区域配置损坏（解析为空数组）一律按无授权拒绝，绝不回退成全厂权限。
/// </summary>
internal static class McpAccess
{
    public static McpCallerIdentity? CurrentCaller(HttpContext? http) =>
        http?.Items.TryGetValue(McpCallerIdentity.ItemKey, out var item) == true ? item as McpCallerIdentity : null;

    public static bool IsAreaRestricted(McpCallerIdentity? caller) =>
        caller is { Authenticated: true, AreaIds: not null };

    public static async Task<AccessContext> ResolveAsync(HttpContext? http, Permission permission, CancellationToken ct)
    {
        if (http is null) throw new McpToolException(McpErrorCodes.Internal, "MCP request context is unavailable.");
        var model = await http.RequestServices.GetRequiredService<AccessModelProvider>().GetAsync(ct);
        var caller = CurrentCaller(http);
        if (caller is null || !caller.Authenticated)
            return new AccessContext(null, [new AccessGrant(permission, null)], model);
        if (caller.AreaIds is { Length: 0 })
            throw new McpToolException(McpErrorCodes.Forbidden,
                "API key has no authorized areas (area restriction is empty or invalid).");
        var grants = caller.AreaIds is null
            ? [new AccessGrant(permission, null)]
            : caller.AreaIds.Select(area => new AccessGrant(permission, area)).ToArray();
        return new AccessContext(null, grants, model);
    }

    public static IReadOnlySet<int>? VisibleAreas(AccessContext access) => access.AreasWith(Permission.View);

    public static void RequireTag(AccessContext access, int tagId, Permission permission = Permission.View)
    {
        if (!access.CanTag(permission, tagId))
            throw new McpToolException(McpErrorCodes.Forbidden, "Requested tag is outside the caller's authorized area scope.");
    }

    public static void RequireTags(AccessContext access, IEnumerable<int> tagIds, Permission permission = Permission.View)
    {
        if (tagIds.Any(id => !access.CanTag(permission, id)))
            throw new McpToolException(McpErrorCodes.Forbidden, "One or more requested tags are outside the caller's authorized area scope.");
    }

    public static void RequireDevice(AccessContext access, int deviceId, Permission permission = Permission.View)
    {
        if (!access.CanDevice(permission, deviceId))
            throw new McpToolException(McpErrorCodes.Forbidden, "Requested device is outside the caller's authorized area scope.");
    }

    public static void RequireArea(AccessContext access, int areaId, Permission permission = Permission.View)
    {
        if (!access.Has(permission, areaId))
            throw new McpToolException(McpErrorCodes.Forbidden, "Requested area is outside the caller's authorized area scope.");
    }

    /// <summary>
    /// 写工具执行前的统一区域校验：在生成预览和确认执行之前各执行一次，
    /// 防止区域受限密钥通过主数据、生产记录、工程发布或现场控制工具越权操作其他区域。
    /// </summary>
    public static async Task AssertWriteAllowedAsync(IServiceProvider services, string tool, JsonObject args,
        McpCallerIdentity caller, CancellationToken ct)
    {
        if (!caller.Authenticated || caller.AreaIds is null) return;
        if (caller.AreaIds.Length == 0)
            throw new McpToolException(McpErrorCodes.Forbidden, "API key has no authorized areas.");
        var allowed = caller.AreaIds.ToHashSet();
        var config = services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
        var runtime = services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();
        var model = await services.GetRequiredService<AccessModelProvider>().GetAsync(ct);

        [DoesNotReturn] void Deny(string what) => throw new McpToolException(McpErrorCodes.Forbidden,
            $"API key area restriction does not allow {what}.");
        void AllowArea(int? areaId, string what)
        {
            if (areaId is not int area || !allowed.Contains(area)) Deny(what);
        }
        void AllowTag(int tagId, string what)
        {
            if (!model.TagAreas.TryGetValue(tagId, out var areas) || areas.Length == 0 || areas.Any(a => !allowed.Contains(a)))
                Deny(what);
        }

        await using var db = await config.CreateDbContextAsync(ct);
        await using var runtimeDb = await runtime.CreateDbContextAsync(ct);
        switch (tool)
        {
            case "create_area":
                Deny("creating a global area");
                break;
            case "update_area":
            case "delete_area":
                AllowArea(IntArg(args, "areaId"), tool);
                break;
            case "create_device":
                AllowArea(IntArg(args, "areaId") ?? Area.DefaultId, "creating a device in this area");
                break;
            case "update_device":
                {
                    var id = IntArg(args, "deviceId");
                    var existing = id is int deviceId ? await db.Devices.AsNoTracking().Where(x => x.Id == deviceId)
                        .Select(x => new { x.AreaId }).SingleOrDefaultAsync(ct) : null;
                    if (existing is null) Deny("updating a device outside the authorized areas");
                    AllowArea(existing.AreaId, "updating a device outside the authorized areas");
                    if (args.TryGetPropertyValue("areaId", out var node) && node is not null)
                        AllowArea(IntArg(args, "areaId"), "moving a device outside the authorized areas");
                    break;
                }
            case "delete_device":
                {
                    var id = IntArg(args, "deviceId");
                    var existing = id is int deviceId ? await db.Devices.AsNoTracking().Where(x => x.Id == deviceId)
                        .Select(x => new { x.AreaId }).SingleOrDefaultAsync(ct) : null;
                    AllowArea(existing?.AreaId, "deleting a device outside the authorized areas");
                    break;
                }
            case "create_tag":
                {
                    if (args.TryGetPropertyValue("deviceId", out var deviceNode) && deviceNode is not null)
                    {
                        var id = IntArg(args, "deviceId");
                        var area = id is int deviceId ? await db.Devices.AsNoTracking().Where(x => x.Id == deviceId)
                            .Select(x => (int?)x.AreaId).SingleOrDefaultAsync(ct) : null;
                        AllowArea(area, "creating a tag for a device outside the authorized areas");
                    }
                    if (args.TryGetPropertyValue("areaId", out var areaNode) && areaNode is not null)
                        AllowArea(IntArg(args, "areaId"), "creating a tag in this area");
                    break;
                }
            case "update_tag":
                {
                    var id = IntArg(args, "tagId");
                    if (id is not int tagId) Deny("updating a tag outside the authorized areas");
                    AllowTag(tagId, "updating a tag outside the authorized areas");
                    if (args.TryGetPropertyValue("deviceId", out var deviceNode) && deviceNode is not null)
                    {
                        var deviceRow = IntArg(args, "deviceId") is int deviceId
                            ? await db.Devices.AsNoTracking().Where(x => x.Id == deviceId).Select(x => new { x.AreaId }).SingleOrDefaultAsync(ct)
                            : null;
                        AllowArea(deviceRow?.AreaId, "moving a tag to a device outside the authorized areas");
                    }
                    if (args.TryGetPropertyValue("areaId", out var areaNode) && areaNode is not null)
                        AllowArea(IntArg(args, "areaId"), "moving a tag outside the authorized areas");
                    break;
                }
            case "delete_tag":
                {
                    var id = IntArg(args, "tagId");
                    if (id is not int tagId) Deny("deleting a tag outside the authorized areas");
                    AllowTag(tagId, "deleting a tag outside the authorized areas");
                    break;
                }
            case "create_alarm_rule":
                {
                    var id = IntArg(args, "tagId");
                    if (id is not int tagId) Deny("creating an alarm rule outside the authorized areas");
                    AllowTag(tagId, "creating an alarm rule outside the authorized areas");
                    break;
                }
            case "update_alarm_rule":
            case "delete_alarm_rule":
                {
                    var id = IntArg(args, "ruleId");
                    var rule = id is int ruleId ? await db.AlarmRules.AsNoTracking().Where(x => x.Id == ruleId)
                        .Select(x => new { x.TagId }).SingleOrDefaultAsync(ct) : null;
                    if (rule is null) Deny($"{tool} outside the authorized areas");
                    AllowTag(rule.TagId, $"{tool} outside the authorized areas");
                    if (tool == "update_alarm_rule" && args.TryGetPropertyValue("tagId", out var tagNode) && tagNode is not null)
                    {
                        var newTag = IntArg(args, "tagId");
                    if (newTag is int newTagId) AllowTag(newTagId, "moving an alarm rule outside the authorized areas");
                    else Deny("moving an alarm rule outside the authorized areas");
                    }
                    break;
                }
            case "confirm_downtime":
                {
                    var id = LongArg(args, "downtimeId");
                    var downtime = id is long downtimeId
                        ? await runtimeDb.DowntimeEvents.AsNoTracking().Where(x => x.Id == downtimeId)
                            .Select(x => new { x.LineId }).SingleOrDefaultAsync(ct)
                        : null;
                    var lineArea = downtime is not null
                        ? await db.ProductionLines.AsNoTracking().Where(x => x.Id == downtime.LineId).Select(x => (int?)x.AreaId).SingleOrDefaultAsync(ct)
                        : null;
                    AllowArea(lineArea, "confirming downtime outside the authorized areas");
                    break;
                }
            case "save_report_template":
                {
                    if (IntArg(args, "templateId") is int templateId)
                    {
                        var existingArea = await db.ReportTemplates.AsNoTracking().Where(x => x.Id == templateId)
                            .Select(x => (int?)x.AreaId).SingleOrDefaultAsync(ct);
                        AllowArea(existingArea, "updating a report template outside the authorized areas");
                    }
                    AllowArea(IntArg(args, "areaId"), "saving a report template outside the authorized areas");
                    break;
                }
            case "generate_report":
                {
                    var templateId = IntArg(args, "templateId");
                    var area = templateId is int tid ? await db.ReportTemplates.AsNoTracking().Where(x => x.Id == tid)
                        .Select(x => (int?)x.AreaId).SingleOrDefaultAsync(ct) : null;
                    AllowArea(area, "generating a report outside the authorized areas");
                    break;
                }
            case "create_screen":
                AllowArea(IntArg(args, "areaId"), "creating a global or out-of-scope screen");
                break;
            case "save_screen_draft":
                {
                    var screenId = IntArg(args, "screenId");
                    var existing = screenId is int id ? await db.ProcessScreens.AsNoTracking().Where(x => x.Id == id)
                        .Select(x => new { x.AreaId }).SingleOrDefaultAsync(ct) : null;
                    if (existing is null) Deny("saving a screen outside the authorized areas");
                    AllowArea(existing.AreaId, "saving a screen outside the authorized areas");
                    if (BoolArg(args, "clearArea") == true) Deny("turning a screen into a global screen");
                    if (args.TryGetPropertyValue("areaId", out var areaNode) && areaNode is not null)
                        AllowArea(IntArg(args, "areaId"), "moving a screen outside the authorized areas");
                    break;
                }
            case "publish_screen":
                {
                    var screenId = IntArg(args, "screenId");
                    var area = screenId is int id ? await db.ProcessScreens.AsNoTracking().Where(x => x.Id == id)
                        .Select(x => x.AreaId).SingleOrDefaultAsync(ct) : null;
                    AllowArea(area, "publishing a screen outside the authorized areas");
                    break;
                }
            case "save_hmi_layout":
            case "publish_hmi_layout":
            case "save_object_template":
            case "publish_object_template":
                Deny($"restricted key use of global engineering tool {tool}");
                break;
            case "acknowledge_alarm":
            case "annotate_alarm":
                {
                    var alarmId = IntArg(args, "alarmId");
                    var alarm = alarmId is int id
                        ? await runtimeDb.AlarmEvents.AsNoTracking().Where(x => x.Id == id)
                            .Select(x => new { x.TagId, x.DeviceId }).SingleOrDefaultAsync(ct)
                        : null;
                    if (alarm is null) Deny("handling an alarm outside the authorized areas");
                    if (alarm.TagId is int tagId) AllowTag(tagId, "handling an alarm outside the authorized areas");
                    else if (alarm.DeviceId is int deviceId)
                    {
                        var area = await db.Devices.AsNoTracking().Where(x => x.Id == deviceId).Select(x => (int?)x.AreaId).SingleOrDefaultAsync(ct);
                        AllowArea(area, "handling an alarm outside the authorized areas");
                    }
                    else Deny("handling a system alarm from a restricted API key");
                    break;
                }
            case "shelve_alarm_rule":
            case "unshelve_alarm_rule":
                {
                    var ruleId = IntArg(args, "ruleId");
                    var rule = ruleId is int id ? await db.AlarmRules.AsNoTracking().Where(x => x.Id == id)
                        .Select(x => new { x.TagId }).SingleOrDefaultAsync(ct) : null;
                    if (rule is null) Deny("changing an alarm rule outside the authorized areas");
                    AllowTag(rule.TagId, "changing an alarm rule outside the authorized areas");
                    break;
                }
            case "check_tag_write":
            case "write_tag_value":
            case "write_tag_text":
                {
                    var tagId = IntArg(args, "tagId");
                    if (tagId is not int id) Deny("writing a tag outside the authorized areas");
                    AllowTag(id, "writing a tag outside the authorized areas");
                    break;
                }
            case "start_control_sequence":
                {
                    var sequenceId = IntArg(args, "sequenceId");
                    var area = sequenceId is int id ? await db.ControlSequences.AsNoTracking().Where(x => x.Id == id)
                        .Select(x => (int?)x.AreaId).SingleOrDefaultAsync(ct) : null;
                    AllowArea(area, "starting a sequence outside the authorized areas");
                    break;
                }
            case "abort_control_sequence":
                {
                    var runId = IntArg(args, "runId");
                    var area = runId is int id
                        ? await runtimeDb.ControlSequenceRuns.AsNoTracking().Where(x => x.Id == id)
                            .Select(x => (int?)x.AreaId).SingleOrDefaultAsync(ct)
                        : null;
                    AllowArea(area, "aborting a sequence outside the authorized areas");
                    break;
                }
            case "check_recipe_download":
            case "apply_recipe":
                {
                    var recipeId = IntArg(args, "recipeId");
                    var area = recipeId is int id
                        ? await (from recipe in db.Recipes.AsNoTracking()
                                 join template in db.RecipeTemplates.AsNoTracking() on recipe.TemplateId equals template.Id
                                 where recipe.Id == id
                                 select (int?)template.AreaId).SingleOrDefaultAsync(ct)
                        : null;
                    AllowArea(area, "downloading a recipe outside the authorized areas");
                    break;
                }
            case "set_device_control_mode":
            case "reconnect_device":
                {
                    var deviceId = IntArg(args, "deviceId");
                    var area = deviceId is int id ? await db.Devices.AsNoTracking().Where(x => x.Id == id)
                        .Select(x => (int?)x.AreaId).SingleOrDefaultAsync(ct) : null;
                    AllowArea(area, "changing a device outside the authorized areas");
                    break;
                }
            case "place_control_lockout":
                {
                    if (IntArg(args, "deviceId") is int deviceId)
                    {
                        var area = await db.Devices.AsNoTracking().Where(x => x.Id == deviceId)
                            .Select(x => (int?)x.AreaId).SingleOrDefaultAsync(ct);
                        AllowArea(area, "placing a lockout outside the authorized areas");
                    }
                    else if (IntArg(args, "tagId") is int tagId) AllowTag(tagId, "placing a lockout outside the authorized areas");
                    break;
                }
            case "remove_control_lockout":
                {
                    var lockoutId = IntArg(args, "lockoutId");
                    var row = lockoutId is int id
                        ? await runtimeDb.ControlLockouts.AsNoTracking().Where(x => x.Id == id)
                            .Select(x => new { x.DeviceId, x.TagId }).SingleOrDefaultAsync(ct)
                        : null;
                    if (row?.TagId is int tagId) AllowTag(tagId, "removing a lockout outside the authorized areas");
                    else if (row?.DeviceId is int deviceId)
                    {
                        var area = await db.Devices.AsNoTracking().Where(x => x.Id == deviceId).Select(x => (int?)x.AreaId).SingleOrDefaultAsync(ct);
                        AllowArea(area, "removing a lockout outside the authorized areas");
                    }
                    else Deny("removing a lockout outside the authorized areas");
                    break;
                }
            default:
                Deny($"restricted key use of {tool}");
                break;
        }
    }

    private static int? IntArg(JsonObject args, string name) =>
        args.TryGetPropertyValue(name, out var node) && node is JsonValue value && value.TryGetValue<int>(out var number)
            ? number
            : null;

    private static long? LongArg(JsonObject args, string name)
    {
        if (!args.TryGetPropertyValue(name, out var node) || node is not JsonValue value) return null;
        if (value.TryGetValue<long>(out var number)) return number;
        if (value.TryGetValue<int>(out var integer)) return integer;
        return null;
    }

    private static bool? BoolArg(JsonObject args, string name) =>
        args.TryGetPropertyValue(name, out var node) && node is JsonValue value && value.TryGetValue<bool>(out var flag)
            ? flag : null;
}
