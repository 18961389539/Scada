using Scada.Core;

namespace Scada.Server.Endpoints;

/// <summary>系统级只读信息：统一构建信息供前端关于页和现场版本核对使用。</summary>
public static class SystemEndpoints
{
    public static void MapSystemEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/system/build-info", () => Results.Ok(BuildInfo.Current))
            .AllowAnonymous()
            .Produces<BuildInfo>(StatusCodes.Status200OK);
        app.MapGet("/api/system/api-compatibility", () => Results.Ok(ApiCompatibility.CurrentMetadata()))
            .AllowAnonymous()
            .Produces<ApiCompatibilityMetadata>(StatusCodes.Status200OK);
    }
}
