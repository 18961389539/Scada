using Microsoft.EntityFrameworkCore;
using Scada.Core.Security;
using Scada.Data;
using Scada.Server.Auth;
using Scada.Server.Services;

namespace Scada.Server.Endpoints;

public sealed record ConsistencyRepairRequest(string Kind);

/// <summary>跨库一致性只读检查与授权修复：修复需系统权限，动作写审计且幂等。</summary>
public static class ConsistencyEndpoints
{
    public static void MapConsistencyEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/consistency").RequireAuthorization(AccessPolicies.GlobalSystem);
        group.MapGet("/checks", CheckAll).WithName("GetConsistencyChecks");
        group.MapPost("/repair", Repair).WithName("RepairConsistency").MarkConfigurationWrite();
    }

    private static async Task<IResult> CheckAll(ConsistencyService consistency,
        IDbContextFactory<RuntimeDbContext> factory, CancellationToken cancellationToken)
    {
        var live = await consistency.CheckAllAsync(cancellationToken);
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var records = await db.ConsistencyChecks.AsNoTracking()
            .OrderBy(x => x.CheckKind).ToListAsync(cancellationToken);
        return Results.Ok(new { checks = live, records });
    }

    private static async Task<IResult> Repair(ConsistencyRepairRequest request, ConsistencyService consistency,
        CancellationToken cancellationToken)
    {
        if (!ConsistencyService.KnownKinds.Contains(request.Kind, StringComparer.Ordinal))
            return ApiProblem.FromStatus(400, "未知的一致性检查类型");
        var result = await consistency.RepairAsync(request.Kind,
            CorrelationContext.Current ?? CorrelationContext.NewId(), cancellationToken);
        return Results.Ok(result);
    }
}
