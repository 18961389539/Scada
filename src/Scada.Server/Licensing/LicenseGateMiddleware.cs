using Scada.Core.Licensing;

namespace Scada.Server.Licensing;

/// <summary>
/// 授权闸门：过期、无效或时钟异常时，除登录、授权、本地化与健康检查等恢复入口外，
/// 所有 <c>/api</c> 与 SignalR 请求按许可能力归类后交 <see cref="LicensePolicy"/> 判定。
/// 默认五类能力（监视 / 报警 / 导出 / 维护 / 写控制）全部拒绝；合同通过
/// <c>Scada:License:AllowedWhenBlocked</c> 放行的能力按 <see cref="LicenseCapabilityMap"/> 的分组放行。
/// 前端静态资源放行，否则激活页都打不开。
/// </summary>
public sealed class LicenseGateMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, LicenseService license)
    {
        var snapshot = license.Current;
        if (snapshot.Blocked
            && LicenseCapabilityMap.IsGuarded(context.Request.Path)
            && !LicenseCapabilityMap.IsAlwaysAllowed(context.Request.Path))
        {
            var capability = LicenseCapabilityMap.Classify(context);
            if (capability is { } allowed && license.Allows(allowed))
            {
                await next(context);
                return;
            }

            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(new
            {
                code = "license_blocked",
                status = snapshot.Status.ToString(),
                message = snapshot.Message,
                capability = capability?.ToString() ?? "",
                disposition = nameof(LicenseDisposition.Denied)
            });
            return;
        }

        await next(context);
    }
}