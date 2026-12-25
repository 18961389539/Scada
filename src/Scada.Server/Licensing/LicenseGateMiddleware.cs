using Scada.Core.Licensing;
using Scada.Core.Models;
using Scada.Server.Endpoints;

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

            var capabilityName = capability?.ToString() ?? "";
            var disposition = nameof(LicenseDisposition.Denied);
            var status = snapshot.Status.ToString();
            await ApiProblem.Create(
                StatusCodes.Status403Forbidden,
                ApiErrorCodes.LicenseBlocked,
                snapshot.Message,
                ScadaErrorCategory.Business,
                details: new Dictionary<string, object?>
                {
                    ["status"] = status,
                    ["capability"] = capabilityName,
                    ["disposition"] = disposition
                },
                retryable: false,
                extra:
                [
                    // 兼容旧客户端读取的顶层字段；顶层 status 保持 RFC 9457 的 HTTP 状态码，
                    // 许可状态放在 details.status 与顶层 licenseStatus。
                    ("licenseStatus", status),
                    ("capability", capabilityName),
                    ("disposition", disposition)
                ]).ExecuteAsync(context);
            return;
        }

        await next(context);
    }
}
