using Scada.Server.Auth;
using Scada.Server.Security;

namespace Scada.Server.Endpoints;

public static class SecurityEndpoints
{
    public static void MapSecurityEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/security").RequireAuthorization(AccessPolicies.GlobalSystem);
        group.MapGet("/diagnostics", (SecurityConfigurationReport report) => Results.Ok(report))
            .WithTags("Security")
            .WithSummary("脱敏的安全配置诊断（不含任何密钥值）")
            .Produces<SecurityConfigurationReport>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden)
            .MarkReadOnlyQuery();
    }
}
