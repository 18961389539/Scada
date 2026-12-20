using Scada.Core.Models;
using Scada.Server.Endpoints;

namespace Scada.Server.Middleware;

/// <summary>
/// 内部 API 的版本策略。内部 UI 的 REST 路由保持在 /api/*（不破坏现有前端与外部脚本），
/// 版本由请求头 <c>X-Scada-Api-Version</c> 声明：未声明按当前版本 1 处理；
/// 声明了不支持的版本时，在进入业务前返回 400 ProblemDetails（code=unsupported_api_version）。
/// 所有 /api 响应都会回写当前版本头，方便客户端确认服务端版本。
/// 外部集成 API 继续使用路径版本 /api/v1（见 ExternalRestEndpoints）。
/// </summary>
public sealed class ApiVersionMiddleware(RequestDelegate next)
{
    private static readonly string[] SupportedVersions = [ApiProblem.CurrentApiVersion];

    public async Task InvokeAsync(HttpContext context)
    {
        if (!context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
        {
            await next(context);
            return;
        }

        context.Response.Headers[ApiProblem.VersionHeader] = ApiProblem.CurrentApiVersion;
        var requested = context.Request.Headers[ApiProblem.VersionHeader].ToString().Trim();
        if (requested.Length > 0 && !SupportedVersions.Contains(requested, StringComparer.Ordinal))
        {
            var traceId = System.Diagnostics.Activity.Current?.TraceId.ToHexString() ?? context.TraceIdentifier;
            var result = ApiProblem.Create(
                StatusCodes.Status400BadRequest,
                "unsupported_api_version",
                $"不支持的 API 版本“{requested}”；当前支持：{string.Join("、", SupportedVersions)}。",
                ScadaErrorCategory.Configuration,
                traceId: traceId);
            await result.ExecuteAsync(context);
            return;
        }

        await next(context);
    }
}