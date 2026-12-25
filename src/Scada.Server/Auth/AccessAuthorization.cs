using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Data.Auditing;
using Scada.Server.Endpoints;

namespace Scada.Server.Auth;

// 策略名：Perm:X 表示“至少在一个区域有 X”，Global:X 表示“全部区域都有 X”。区域级细判在端点内完成。
public static class AccessPolicies
{
    public static string Any(Permission permission) => "Perm:" + permission;
    public static string Global(Permission permission) => "Global:" + permission;

    // 统一权限矩阵对应的授权策略：矩阵决定资源×动作需要哪个权限位和作用域，端点只声明资源与动作。
    public static string For(AccessResource resource, AccessAction action)
    {
        var cell = PermissionMatrix.Require(resource, action);
        return cell.Scope == AccessScope.Global ? Global(cell.Permission) : Any(cell.Permission);
    }

    public const string View = "Perm:View";
    public const string Control = "Perm:Control";
    public const string AckAlarm = "Perm:AckAlarm";
    public const string Configure = "Perm:Configure";
    public const string GlobalConfigure = "Global:Configure";
    public const string GlobalManageUsers = "Global:ManageUsers";
    public const string GlobalSystem = "Global:System";

    public static void Register(AuthorizationOptions options)
    {
        foreach (var permission in Permissions.Each)
        {
            options.AddPolicy(Any(permission), p => p.RequireAuthenticatedUser().AddRequirements(new PermissionRequirement(permission, false)));
            options.AddPolicy(Global(permission), p => p.RequireAuthenticatedUser().AddRequirements(new PermissionRequirement(permission, true)));
        }
    }
}

public sealed record PermissionRequirement(Permission Permission, bool Global) : IAuthorizationRequirement;

public sealed class PermissionHandler(AccessModelProvider provider) : AuthorizationHandler<PermissionRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, PermissionRequirement requirement)
    {
        var access = context.Resource is HttpContext http ? await http.GetAccessAsync() : await provider.ForUserAsync(context.User.GetUserId());
        if (requirement.Global ? access.HasGlobal(requirement.Permission) : access.HasAny(requirement.Permission))
            context.Succeed(requirement);
    }
}

// 被策略拒绝的写操作写入审计（读操作拒绝只返回 403，避免刷屏）。
// 403 必须带具体原因：默认真空响应会让前端只能显示“保存失败/操作失败”。
public sealed class AuditingAuthorizationResultHandler : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler _default = new();

    public async Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult)
    {
        if (!authorizeResult.Forbidden)
        {
            await _default.HandleAsync(next, context, policy, authorizeResult);
            return;
        }

        var reason = Reason(policy);
        if (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method))
        {
            try
            {
                var factory = context.RequestServices.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();
                await Audit.DeniedAsync(factory, context, $"{context.Request.Method} {context.Request.Path}", reason, CancellationToken.None);
            }
            // 审计库不可用时仍要返回 403，但失败本身要可见：记错误日志并计数。
            catch (Exception ex) { AuditFailures.Report(context.RequestServices, "authorization-middleware", ex); }
        }

        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        var requirement = policy.Requirements.OfType<PermissionRequirement>().FirstOrDefault();
        var details = new Dictionary<string, object?>();
        if (requirement is not null)
        {
            details["permission"] = requirement.Permission.ToString();
            details["global"] = requirement.Global;
        }
        await ApiProblem.Create(
            StatusCodes.Status403Forbidden,
            ApiErrorCodes.Forbidden,
            reason,
            ScadaErrorCategory.Business,
            details: details,
            retryable: false).ExecuteAsync(context);
    }

    private static string Reason(AuthorizationPolicy policy)
    {
        var requirement = policy.Requirements.OfType<PermissionRequirement>().FirstOrDefault();
        if (requirement is null) return "当前账号无权执行该操作，请联系管理员授权";
        var label = Label(requirement.Permission);
        return requirement.Global ? $"需要全部区域的{label}权限，请联系管理员授权" : $"需要至少一个区域的{label}权限，请联系管理员授权";
    }

    private static string Label(Permission permission) => permission switch
    {
        Permission.View => "查看",
        Permission.Control => "控制",
        Permission.AckAlarm => "报警确认",
        Permission.Configure => "配置",
        Permission.ManageUsers => "用户管理",
        Permission.System => "系统管理",
        _ => "访问"
    };
}

public static class AccessHttpExtensions
{
    private const string ItemKey = "scada.access";

    public static async Task<AccessContext> GetAccessAsync(this HttpContext http)
    {
        if (http.Items.TryGetValue(ItemKey, out var cached) && cached is AccessContext context) return context;
        // API 密钥认证已在 handler 里按密钥区域范围构造 AccessContext。
        if (http.Items.TryGetValue(Scada.Server.External.ApiKeyAuthenticationHandler.AccessItemKey, out var external)
            && external is AccessContext keyAccess)
        {
            http.Items[ItemKey] = keyAccess;
            return keyAccess;
        }
        var provider = http.RequestServices.GetRequiredService<AccessModelProvider>();
        context = await provider.ForUserAsync(http.User.GetUserId(), http.RequestAborted);
        http.Items[ItemKey] = context;
        return context;
    }
}

// 审计：记录配置变更的字段差分，以及失败/被拒绝的操作。
public static class Audit
{
    public static string Diff(object? before, object? after) => AuditDiff.Compute(before, after);

    public static OperationLog Change(HttpContext http, string action, string targetType, object? targetId, object? before, object? after, string result = "成功",
        string? reason = null, string? commandId = null) => new()
    {
        // 身份优先取 AuditContext（中间件已按请求填好，MCP 是 mcp:lan）：
        // 这样同一个操作无论走拦截器还是手写审计，记下的操作者都一致。
        UserId = AuditContext.Current.UserId ?? http.User.GetUserId(),
        UserName = AuditContext.Current == Scada.Core.Security.AuditActor.System
            ? http.User.GetUserName()
            : AuditContext.Current.UserName,
        Ts = ScadaTime.NowMs(),
        Action = action,
        TargetType = targetType,
        TargetId = targetId?.ToString(),
        Details = Diff(before, after),
        Result = result,
        // 统一审计字段：来源（身份中间件/请求头）、原因、命令号；缺失时回落到请求级上下文。
        Source = Audit.SourceOf(http),
        Reason = Audit.Clean(reason ?? AuditContext.CurrentReason, 500),
        CommandId = Audit.Clean(commandId ?? AuditContext.CurrentCommandId, 100),
        CorrelationId = Audit.Clean(CorrelationContext.Current, 100)
    };

    /// <summary>
    /// 配置变更的手工审计：随调用方同一个 <see cref="ConfigDbContext"/> 的 SaveChanges 进入发件箱，
    /// 不再另开运行库上下文写 OperationLogs。新增实体请通过 <paramref name="lateTargetId"/> 回填主键。
    /// </summary>
    public static void Enqueue(ConfigDbContext db, HttpContext http, string action, string targetType, object? targetId, object? before, object? after,
        string result = "成功", Func<object?>? lateTargetId = null, string? reason = null, string? commandId = null) =>
        AuditOutbox.Enqueue(db, Change(http, action, targetType, targetId, before, after, result, reason, commandId), lateTargetId);

    public static async Task DeniedAsync(IDbContextFactory<RuntimeDbContext> runtimeFactory, HttpContext http, string action, string reason, CancellationToken ct, string? targetType = null, object? targetId = null)
    {
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        runtime.OperationLogs.Add(new OperationLog
        {
            UserId = http.User.GetUserId(),
            UserName = http.User.GetUserName(),
            Ts = ScadaTime.NowMs(),
            Action = action.Length > 200 ? action[..200] : action,
            TargetType = targetType,
            TargetId = targetId?.ToString(),
            Result = "拒绝：" + reason,
            Source = SourceOf(http),
            Reason = Clean(AuditContext.CurrentReason, 500),
            CommandId = Clean(AuditContext.CurrentCommandId, 100),
            CorrelationId = Clean(CorrelationContext.Current, 100)
        });
        await runtime.SaveChangesAsync(ct);
    }

    public static async Task FailedAsync(IDbContextFactory<RuntimeDbContext> runtimeFactory, HttpContext http, string action, string reason, CancellationToken ct, string? targetType = null, object? targetId = null, object? attempted = null)
    {
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        runtime.OperationLogs.Add(new OperationLog
        {
            UserId = http.User.GetUserId(),
            UserName = http.User.GetUserName(),
            Ts = ScadaTime.NowMs(),
            Action = action.Length > 200 ? action[..200] : action,
            TargetType = targetType,
            TargetId = targetId?.ToString(),
            Details = attempted is null ? null : Diff(null, attempted),
            Result = Truncate("失败：" + reason, 500),
            Source = SourceOf(http),
            Reason = Clean(AuditContext.CurrentReason, 500),
            CommandId = Clean(AuditContext.CurrentCommandId, 100),
            CorrelationId = Clean(CorrelationContext.Current, 100)
        });
        await runtime.SaveChangesAsync(ct);
    }

    // 来源：优先沿用审计身份中间件给出的来源（并补上客户端地址），没有请求身份时为 http。
    public static string SourceOf(HttpContext http)
    {
        var actor = AuditContext.Current;
        var source = actor == Scada.Core.Security.AuditActor.System ? "http" : actor.Source;
        if (string.Equals(source, "http", StringComparison.Ordinal))
        {
            var address = http.Connection.RemoteIpAddress?.ToString();
            var workstation = http.Request.Headers["X-Scada-Workstation"].ToString();
            if (!string.IsNullOrWhiteSpace(address) || !string.IsNullOrWhiteSpace(workstation))
            {
                var detail = string.IsNullOrWhiteSpace(workstation) ? address : $"{address}/{workstation}";
                source = $"{source}:{detail}";
            }
        }
        return source.Length > 100 ? source[..100] : source;
    }

    public static string Truncate(string value, int max) => value.Length > max ? value[..max] : value;

    public static string? Clean(string? value, int max) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim().Length > max ? value.Trim()[..max] : value.Trim();

    // 区域级拒绝：记审计并返回 403。
    public static async Task<IResult> ForbidAsync(HttpContext http, string action, string reason, string? targetType = null, object? targetId = null)
    {
        if (!HttpMethods.IsGet(http.Request.Method))
        {
            try
            {
                var factory = http.RequestServices.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();
                await Audit.DeniedAsync(factory, http, action, reason, CancellationToken.None, targetType, targetId);
            }
            // 同上：写审计失败不能把 403 变成 500，但失败本身要可见。
            catch (Exception ex) { AuditFailures.Report(http.RequestServices, "authorization-result", ex); }
        }

        return ApiProblem.Create(
            StatusCodes.Status403Forbidden,
            ApiErrorCodes.Forbidden,
            reason,
            ScadaErrorCategory.Business,
            details: new Dictionary<string, object?>
            {
                ["action"] = action,
                ["targetType"] = targetType,
                ["targetId"] = targetId?.ToString()
            },
            retryable: false);
    }
}
