using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Security;
using Scada.Data;
using Scada.Server.Auth;
using Scada.Server.Mcp;

namespace Scada.Server.Endpoints;

/// <summary>
/// AI / MCP 调用审计回放：把统一治理信封从 OperationLog.Details 还原为可按 TraceId 串联的调用链。
/// 只读端点，权限与 /api/logs 一致；不会因为回放而重放任何控制操作。
/// </summary>
public static class AuditReplayEndpoints
{
    private const int MaxScanRows = 20_000;

    public static void MapAuditReplayEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/audit")
            .RequireAuthorization(AccessPolicies.For(AccessResource.Audit, AccessAction.List))
            .WithTags("Audit Replay");

        group.MapGet("/invocations", async (
            string? traceId, string? from, string? to, string? caller, string? tier,
            string? siteScope, bool? fieldChanged, int? page, int? pageSize,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            var toMs = EndpointHelpers.ParseTime(to, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            var fromMs = EndpointHelpers.ParseTime(from, toMs - (long)TimeSpan.FromDays(7).TotalMilliseconds);
            var currentPage = Math.Max(page ?? 1, 1);
            var size = Math.Clamp(pageSize ?? 50, 1, 200);

            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var rows = await runtime.OperationLogs.AsNoTracking()
                .Where(x => x.Ts >= fromMs && x.Ts <= toMs)
                .OrderByDescending(x => x.Ts).ThenByDescending(x => x.Id)
                .Take(MaxScanRows)
                .ToListAsync(ct);

            var items = rows.Select(Project).Where(x => x is not null).Cast<InvocationRecord>().ToList();
            if (!string.IsNullOrWhiteSpace(traceId))
                items = items.Where(x => string.Equals(x.Audit.TraceId, traceId.Trim(), StringComparison.Ordinal)).ToList();
            if (!string.IsNullOrWhiteSpace(caller))
                items = items.Where(x => x.Audit.Caller.Contains(caller.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            if (!string.IsNullOrWhiteSpace(tier))
                items = items.Where(x => string.Equals(x.Audit.Tier, tier.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            if (!string.IsNullOrWhiteSpace(siteScope))
                items = items.Where(x => string.Equals(x.Audit.SiteScope, siteScope.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            if (fieldChanged is bool changed)
                items = items.Where(x => x.Audit.FieldChanged == changed).ToList();

            var total = items.Count;
            var paged = items.Skip((currentPage - 1) * size).Take(size).ToList();
            return Results.Ok(new { total, page = currentPage, pageSize = size, scanned = rows.Count, truncated = rows.Count >= MaxScanRows, items = paged });
        });

        group.MapGet("/replay/{traceId}", async (
            string traceId,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            var id = traceId.Trim();
            if (id.Length is 0 or > 128)
                return ApiProblem.BadRequest("Invalid traceId.", code: ApiErrorCodes.InvalidTraceId);

            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var rows = await runtime.OperationLogs.AsNoTracking()
                .Where(x => x.CorrelationId == id || (x.Details != null && x.Details.Contains(id)))
                .OrderBy(x => x.Ts).ThenBy(x => x.Id)
                .Take(1000)
                .ToListAsync(ct);

            var steps = rows.Select(Project).Where(x => x is not null).Cast<InvocationRecord>()
                .Where(x => string.Equals(x.Audit.TraceId, id, StringComparison.Ordinal))
                .OrderBy(x => x.Ts).ThenBy(x => x.Id)
                .ToList();
            var summary = new
            {
                traceId = id,
                steps = steps.Count,
                tiers = steps.Select(x => x.Audit.Tier).Distinct().OrderBy(x => x).ToArray(),
                callers = steps.Select(x => x.Audit.Caller).Distinct().OrderBy(x => x).ToArray(),
                siteScopes = steps.Select(x => x.Audit.SiteScope).Distinct().OrderBy(x => x).ToArray(),
                fieldChanges = steps.Count(x => x.Audit.FieldChanged),
                firstTs = steps.Count > 0 ? steps[0].Ts : (long?)null,
                lastTs = steps.Count > 0 ? steps[^1].Ts : (long?)null
            };
            return Results.Ok(new { summary, steps });
        });
    }

    private static InvocationRecord? Project(OperationLog row)
    {
        var audit = InvocationAudit.Parse(row.Details);
        if (audit is null) return null;
        return new InvocationRecord(row.Id, row.Ts, row.Action, row.TargetType, row.Result, audit with { Ts = row.Ts });
    }

    private sealed record InvocationRecord(
        int Id, long Ts, string Action, string? TargetType, string Result, InvocationAudit Audit);
}
