using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using System.Text.Json.Serialization;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Engine.Alarms;
using Scada.Server.Auth;
using Scada.Server.Services;

namespace Scada.Server.Endpoints;

public static class EndpointHelpers
{
    private static readonly JsonSerializerOptions CopyOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    // 审计留痕用的实体快照：按运行时类型序列化，枚举转字符串、放宽中文转义。
    public static JsonElement JsonCopy<T>(T value) => JsonSerializer.SerializeToElement(value, value!.GetType(), CopyOptions);

    public static IResult BadRequest(string message) => ApiProblem.BadRequest(message);

    /// <summary>
    /// 校验失败中的单条问题。与 <see cref="ValidationIssue"/> 相比多一个 <c>Row</c>，
    /// 用于批量建点/导入时定位到具体行。
    /// </summary>
    public sealed record ApiIssue(string Code, string? Field, string Message, int? Row = null);

    /// <summary>字段名统一转成前端使用的 camelCase（<c>Name</c> → <c>name</c>）。</summary>
    public static ApiIssue Issue(string code, string? field, string message, int? row = null) =>
        new(code, field is null ? null : JsonNamingPolicy.CamelCase.ConvertName(field), message, row);

    /// <summary>
    /// 统一的 400 响应：<c>message</c> 保留首条文案供旧调用方与日志使用，
    /// <c>issues</c> 供前端按字段标红、按错误码本地化。
    /// </summary>
    public static IResult ValidationProblem(IReadOnlyList<ApiIssue> issues, string? message = null)
    {
        if (issues.Count == 0) return BadRequest(message ?? "请求无效");
        var details = new Dictionary<string, object?>
        {
            ["issueCount"] = issues.Count,
            ["field"] = issues.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x.Field))?.Field,
            ["issueCodes"] = issues.Select(x => x.Code).Distinct(StringComparer.Ordinal).Take(10).ToArray()
        };
        return ApiProblem.ValidationFailed(issues, message ?? issues[0].Message, details);
    }

    public static ApiIssue ToApiIssue(this ValidationIssue issue, int? row = null) =>
        Issue(issue.Code, issue.Field, issue.Message, row);

    // 列表仍返回数组。满页时用响应头告诉界面还有更早的，以及下一页从哪个编号接着取。
    public static void MarkPage(HttpContext http, bool more, long? next)
    {
        http.Response.Headers["X-Scada-More"] = more ? "1" : "0";
        if (more && next is long cursor)
            http.Response.Headers["X-Scada-Next"] = cursor.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    // 稳定翻页游标：把排序键（时间戳 + 主键/编号）编码成不透明 Base64Url 字符串。
    // 键集条件 (Ts, Id) < (cursorTs, cursorId) 不随新数据插入或旧数据删除而漂移，不能退回 offset。
    public static string EncodeCursor(long ts, string id) =>
        Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{ts}|{id}"))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static bool TryDecodeCursor(string? cursor, out long ts, out string id)
    {
        ts = 0;
        id = string.Empty;
        if (string.IsNullOrWhiteSpace(cursor)) return false;
        try
        {
            var padded = cursor.Replace('-', '+').Replace('_', '/');
            padded = padded.PadRight(padded.Length + (4 - padded.Length % 4) % 4, '=');
            var text = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(padded));
            var split = text.IndexOf('|');
            if (split <= 0 || split == text.Length - 1) return false;
            if (!long.TryParse(text.AsSpan(0, split), System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out ts) || ts < 0) return false;
            id = text[(split + 1)..];
            return id.Length > 0;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    public static bool TryDecodeLongCursor(string? cursor, out long ts, out long id)
    {
        id = 0;
        return TryDecodeCursor(cursor, out ts, out var text)
            && long.TryParse(text, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out id)
            && id > 0;
    }

    public static bool TryDecodeGuidCursor(string? cursor, out long ts, out Guid id)
    {
        id = Guid.Empty;
        return TryDecodeCursor(cursor, out ts, out var text) && Guid.TryParse(text, out id) && id != Guid.Empty;
    }

    public static void MarkCursorPage(HttpContext http, bool more, string? nextCursor)
    {
        http.Response.Headers["X-Scada-More"] = more ? "1" : "0";
        if (more && !string.IsNullOrEmpty(nextCursor))
            http.Response.Headers["X-Scada-Next"] = nextCursor;
    }

    public static int ResolvePageSize(int? pageSize, int? limit, int fallback = 50, int max = 200)
    {
        var requested = pageSize ?? limit ?? fallback;
        return Math.Clamp(requested, 1, max);
    }

    public static IResult InvalidCursor() => ApiProblem.BadRequest("分页游标无效，请从第一页重新查询", code: "invalid_cursor");

    // 端点把底层异常转成“暂不可用”前先落日志，避免服务端无迹可查。
    internal static void LogFailure(HttpContext http, string category, Exception exception, LogLevel level = LogLevel.Error) =>
        http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(category)
            .Log(level, exception, "Request failed {Method} {Path}", http.Request.Method, http.Request.Path);

    public static long ParseTime(string? value, long fallback)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        if (long.TryParse(value, out var ms))
        {
            return ms;
        }

        return DateTimeOffset.TryParse(value, out var parsed) ? parsed.ToUnixTimeMilliseconds() : fallback;
    }

    public static int[] ParseIds(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return Array.Empty<int>();
        }

        return value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(x => int.TryParse(x, out var id) ? id : 0)
            .Where(x => x > 0)
            .Distinct()
            .ToArray();
    }

    public static string? ValidateDevice(Device device, Scada.Core.Options.ScadaSettings? settings = null, Scada.Core.Interfaces.IProtocolDriverAvailability? drivers = null) => ConfigurationValidator.Device(device, settings, drivers);

    public static string? ValidateTag(Tag tag) => ConfigurationValidator.Tag(tag);

    // 报警规则的字段映射与校验实现已移到 AlarmRuleCommandService（写入的唯一落地点）。
    // 保留这两个转发是因为 MCP 配置工具与工程导入仍按旧入口调用；三处都迁移后可以删掉。
    public static string? ValidateAlarmRule(AlarmRule rule) => AlarmRuleCommandService.Validate(rule);

    public static Task<string?> ValidateAlarmRuleTargetAsync(ConfigDbContext db, AlarmRule rule, int? excludeRuleId, CancellationToken ct)
        => AlarmRuleCommandService.ValidateTargetAsync(db, rule, excludeRuleId, ct);

    // 显式请求的测点必须全部有权限，否则整体 403（读请求不写审计）。
    public static async Task<IResult?> RequireTagsAsync(HttpContext http, IEnumerable<int> tagIds, Permission permission, string action)
    {
        var access = await http.GetAccessAsync();
        var denied = tagIds.Where(id => !access.CanTag(permission, id)).ToArray();
        return denied.Length == 0 ? null : await Audit.ForbidAsync(http, action, $"无权访问测点：{string.Join(",", denied.Take(20))}", "Tag", string.Join(",", denied.Take(20)));
    }

    public static async Task<IResult?> RequireDeviceAsync(HttpContext http, int deviceId, Permission permission, string action)
    {
        var access = await http.GetAccessAsync();
        return access.CanDevice(permission, deviceId) ? null : await Audit.ForbidAsync(http, action, "无权操作该设备所在区域", "Device", deviceId);
    }

    public static async Task<IResult?> RequireAreaAsync(HttpContext http, int areaId, Permission permission, string action)
    {
        var access = await http.GetAccessAsync();
        return access.Has(permission, areaId) ? null : await Audit.ForbidAsync(http, action, $"无权操作区域 #{areaId}", "Area", areaId);
    }

    // 统一权限矩阵入口：端点声明资源与动作，由矩阵决定权限位与作用域，避免各处散落硬编码的 Permission.X。
    public static async Task<IResult?> RequireTagsAsync(HttpContext http, IEnumerable<int> tagIds, AccessResource resource, AccessAction action, string auditAction)
    {
        var access = await http.GetAccessAsync();
        var denied = tagIds.Where(id => !access.AllowsTag(resource, action, id)).ToArray();
        return denied.Length == 0 ? null : await Audit.ForbidAsync(http, auditAction, $"无权访问测点：{string.Join(",", denied.Take(20))}", "Tag", string.Join(",", denied.Take(20)));
    }

    public static async Task<IResult?> RequireDeviceAsync(HttpContext http, int deviceId, AccessResource resource, AccessAction action, string auditAction)
    {
        var access = await http.GetAccessAsync();
        return access.AllowsDevice(resource, action, deviceId) ? null : await Audit.ForbidAsync(http, auditAction, "无权操作该设备所在区域", "Device", deviceId);
    }

    public static async Task<IResult?> RequireAreaAsync(HttpContext http, int areaId, AccessResource resource, AccessAction action, string auditAction)
    {
        var access = await http.GetAccessAsync();
        return access.Allows(resource, action, areaId) ? null : await Audit.ForbidAsync(http, auditAction, $"无权操作区域 #{areaId}", "Area", areaId);
    }

    public static bool CanAlarm(AccessContext access, Permission permission, AlarmEvent alarm) =>
        alarm.TagId is int tagId ? access.CanTag(permission, tagId)
        : alarm.DeviceId is int deviceId ? access.CanDevice(permission, deviceId)
        : access.HasAny(permission);
}
