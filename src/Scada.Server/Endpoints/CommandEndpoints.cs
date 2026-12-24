using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Engine.Control;
using Scada.Server.Auth;
using Scada.Server.Services;

namespace Scada.Server.Endpoints;

public sealed record CommandRequest(int TagId, double Value = 0, Guid? RequestId = null, bool Confirmed = false, string? Text = null,
    Guid? CommandId = null);
public sealed record CommandResultResponse(bool Success, string Message, double? ReadBack, string? ReadBackText, Guid? CommandId,
    GatewayCommandOutcome? Outcome, bool Pending, Guid? ApprovalId, IReadOnlyList<string>? Refusals,
    string? ErrorCode = null, string? CorrelationId = null);

public static class CommandEndpoints
{
    public static void MapCommandEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/commands", async (
            CommandRequest request,
            HttpContext http,
            ControlCommandService commandService,
            CancellationToken cancellationToken) =>
        {
            if (request.TagId <= 0) return EndpointHelpers.BadRequest("请指定测点");
            Guid? resolved = request.RequestId == Guid.Empty || request.CommandId == Guid.Empty
                ? null
                : IdempotentWrite.ResolveCommandId(http, request.RequestId, request.CommandId);
            if (resolved is not Guid requestId || requestId == Guid.Empty)
                return EndpointHelpers.BadRequest("请提供命令号，重复提交须使用同一命令号");

            // 命令号贯穿权限拒绝、控制流程与审计记录，审计可以按命令号关联到实际操作者。
            using var commandScope = string.IsNullOrWhiteSpace(Scada.Core.Security.AuditContext.CurrentCommandId)
                ? Scada.Core.Security.AuditContext.WithMetadata(null, requestId.ToString())
                : null;
            if (!(await http.GetAccessAsync()).AllowsTag(AccessResource.Control, AccessAction.Control, request.TagId))
                return await Audit.ForbidAsync(http, request.Text is null ? $"控制命令：测点 #{request.TagId} = {request.Value}" : $"控制命令：测点 #{request.TagId} 写入文本", "无权控制该区域的测点", "Tag", request.TagId);

            var result = await commandService.SubmitAsync(new ControlSubmission(request.TagId, request.Value, ControlEndpoints.Actor(http), ControlOrigin.Operator,
                "实时监视", request.Confirmed, requestId, Text: request.Text), cancellationToken);

            return Results.Ok(new CommandResultResponse(
                result.Success, result.Message, result.ReadBack, result.ReadBackText,
                result.CommandId, result.Outcome, result.Pending, result.ApprovalId, result.Refusals,
                result.ErrorCode, result.CorrelationId));
        }).Produces<CommandResultResponse>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden,
                StatusCodes.Status409Conflict, StatusCodes.Status429TooManyRequests)
            .RequireAuthorization(AccessPolicies.For(AccessResource.Control, AccessAction.Control)).RequireControlSession();
        app.MapGet("/api/commands/{id:guid}", async (Guid id, HttpContext http, CommandTrackingService tracking, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            var status = await tracking.GetAsync(id, await http.GetAccessAsync(), ct);
            return status is null ? Results.NotFound() : Results.Ok(status);
        }).Produces<CommandTrackingStatus>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound)
            .RequireAuthorization(AccessPolicies.Control);

        app.MapGet("/api/commands", async (string? correlationId, HttpContext http, CommandTrackingService tracking, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            if (string.IsNullOrWhiteSpace(correlationId) || correlationId.Trim().Length > Scada.Core.Security.CorrelationContext.MaxLength)
                return EndpointHelpers.BadRequest("请提供有效的 CorrelationId");
            var trace = await tracking.TraceAsync(correlationId, await http.GetAccessAsync(), ct);
            return trace is null ? Results.NotFound() : Results.Ok(trace);
        }).Produces<CommandTraceStatus>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound)
            .RequireAuthorization(AccessPolicies.Control);

        app.MapGet("/api/commands/trace/{correlationId}", async (string correlationId, HttpContext http, CommandTrackingService tracking, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            if (string.IsNullOrWhiteSpace(correlationId) || correlationId.Length > Scada.Core.Security.CorrelationContext.MaxLength)
                return EndpointHelpers.BadRequest("请提供有效的 CorrelationId");
            var trace = await tracking.TraceAsync(correlationId, await http.GetAccessAsync(), ct);
            return trace is null ? Results.NotFound() : Results.Ok(trace);
        }).Produces<CommandTraceStatus>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound)
            .RequireAuthorization(AccessPolicies.Control);
    }
}
