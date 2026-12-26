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
    private static string[] SupportedVersions => ApiLifecycle.Versions.Select(x => x.Version).ToArray();

    public async Task InvokeAsync(HttpContext context)
    {
        if (!context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
        {
            await next(context);
            return;
        }

        context.Response.Headers[ApiProblem.VersionHeader] = ApiProblem.CurrentApiVersion;
        var vary = context.Response.Headers.Vary.ToString();
        if (!vary.Contains(ApiProblem.VersionHeader, StringComparison.OrdinalIgnoreCase))
            context.Response.Headers.Vary = string.IsNullOrWhiteSpace(vary)
                ? ApiProblem.VersionHeader
                : vary + ", " + ApiProblem.VersionHeader;
        var traceId = RequestTrace.Resolve(context);
        using var traceScope = RequestTrace.Begin(traceId);
        var requested = context.Request.Headers[ApiProblem.VersionHeader].ToString().Trim();
        if (requested.Length == 0) requested = ApiProblem.CurrentApiVersion;
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var (lifecycle, resolution) = ApiLifecycle.Find(requested, today);
        if (lifecycle is null || resolution == ApiVersionResolution.Unknown)
        {
            var result = ApiProblem.Create(
                StatusCodes.Status400BadRequest,
                ApiErrorCodes.UnsupportedApiVersion,
                $"不支持的 API 版本“{requested}”；当前支持：{string.Join("、", SupportedVersions)}。",
                ScadaErrorCategory.Configuration,
                traceId: traceId);
            await result.ExecuteAsync(context);
            return;
        }
        if (resolution == ApiVersionResolution.Sunset)
        {
            var result = ApiProblem.Create(
                StatusCodes.Status410Gone,
                ApiErrorCodes.ApiVersionSunset,
                $"API 版本 {requested} 已于 {lifecycle.SunsetOn:yyyy-MM-dd} 停止支持；请升级到当前版本 {ApiProblem.CurrentApiVersion}。",
                ScadaErrorCategory.Configuration,
                traceId: traceId,
                details: new Dictionary<string, object?>
                {
                    ["version"] = requested,
                    ["sunsetOn"] = lifecycle.SunsetOn,
                    ["successor"] = lifecycle.Successor,
                    ["supportedVersions"] = ApiLifecycle.Versions.Select(v => v.Version).ToArray()
                });
            await result.ExecuteAsync(context);
            return;
        }
        if (resolution == ApiVersionResolution.Deprecated)
            ApiLifecycle.ApplyLifecycleHeaders(context.Response.Headers, lifecycle);

        await next(context);
    }
}
