using Scada.Core.Entities;
using Scada.Data.Auditing;
using Scada.Server.Auth;

namespace Scada.Server.Endpoints;

/// <summary>
/// 审计隔离区运维接口：损坏审计的原始载荷属于敏感审计数据，只允许具备全局系统管理权限的账号查看与重放，
/// 不接入普通操作日志查询（/api/logs 只读 OperationLog，看不到隔离区原始载荷）。
/// </summary>
public static class AuditDeadLetterEndpoints
{
    public static void MapAuditDeadLetterEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/audit-dead-letters").RequireAuthorization(AccessPolicies.GlobalSystem);

        group.MapGet("", async (bool? includeResolved, int? take, AuditDeadLetterService service, CancellationToken ct) =>
        {
            var items = await service.ListAsync(includeResolved ?? false, take ?? 50, ct);
            return Results.Ok(items);
        }).WithName("ListAuditDeadLetters")
            .WithSummary("List quarantined corrupt audit records (system administrators only)")
            .Produces<IReadOnlyList<AuditDeadLetter>>().Produces(403).MarkReadOnlyQuery();

        group.MapPost("/{id:long}/replay", async (long id, AuditDeadLetterReplayRequest? request, AuditDeadLetterService service, CancellationToken ct) =>
        {
            var result = await service.ReplayAsync(id, request?.Payload, ct);
            return result.Outcome switch
            {
                AuditDeadLetterReplayOutcome.Replayed => Results.Ok(result),
                AuditDeadLetterReplayOutcome.NotFound => ApiProblem.NotFound("审计隔离记录不存在", code: "audit_dead_letter_not_found"),
                AuditDeadLetterReplayOutcome.AlreadyResolved => ApiProblem.Conflict("审计隔离记录已处理，无需重复重放", code: "audit_dead_letter_resolved"),
                AuditDeadLetterReplayOutcome.InvalidPayload => ApiProblem.BadRequest(
                    "修复后的审计载荷仍无法解析，请核对操作日志 JSON", code: "audit_dead_letter_invalid_payload", extra: ("error", result.Error)),
                _ => ApiProblem.InternalError("审计隔离记录重放失败")
            };
        }).WithName("ReplayAuditDeadLetter")
            .WithSummary("Repair and replay one quarantined audit record with the original outbox row as idempotency key")
            .Produces<AuditDeadLetterReplayResult>().ProducesProblems(400, 403, 404, 409).MarkConfigurationWrite();
    }
}

/// <summary>修复重放请求体：payload 为空时尝试重放原始载荷；修复后的载荷必须能解析为 OperationLog。</summary>
public sealed record AuditDeadLetterReplayRequest(string? Payload);