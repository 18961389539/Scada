using Scada.Engine.Traceability;
using Scada.Server.Auth;
using Scada.Server.Endpoints;
using Scada.Server.Services;
using Scada.Server.Traceability.Commands;
using Scada.Server.Traceability.Dtos;
using Scada.Server.Traceability.Queries;

namespace Scada.Server.Traceability;

public static class TraceabilityEndpointRegistration
{
    public static void MapTraceabilityEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/traceability").RequireAuthorization().AddEndpointFilter<AuditFailuresFilter>();
        group.MapGet("/jobs", TraceabilityJobQueries.ListJobsAsync);
        group.MapGet("/pending-scans", TraceabilityJobQueries.ListPendingScansAsync)
            .Produces<IReadOnlyList<TraceabilityPendingScanResponse>>();
        group.MapPost("/jobs", TraceabilityJobCommands.CreateAsync)
            .RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();
        group.MapPut("/jobs/{id:int}", TraceabilityJobCommands.UpdateAsync)
            .RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();
        group.MapPost("/jobs/{id:int}/scan", TraceabilityJobCommands.ScanAsync)
            .RequireAuthorization(AccessPolicies.Control).RequireControlSession();
        group.MapDelete("/jobs/{id:int}/scan", TraceabilityJobCommands.ClearScanAsync)
            .RequireAuthorization(AccessPolicies.Control).RequireControlSession();

        group.MapGet("/records", TraceabilityRecordQueries.ListRecordsAsync)
            .WithName("GetTraceabilityRecords")
            .WithSummary("Query permitted captures by SN, time, job and saved inspection outcome. Use the opaque cursor for stable paging.")
            .WithQueryBudget(QueryBudgetLane.Mes)
            .Produces<TraceabilityRecordPageResponse>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden,
                StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);
        group.MapGet("/attempts", TraceabilityRecordQueries.ListAttemptsAsync)
            .WithName("GetTraceabilityAttempts")
            .WithSummary("Query failed capture attempts and PLC-pending attempts without a stored record. Use the opaque cursor for stable paging.")
            .WithQueryBudget(QueryBudgetLane.Mes)
            .Produces<TraceabilityAttemptPageResponse>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden,
                StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);
        group.MapGet("/jobs/{id:int}/versions", TraceabilityJobQueries.ListJobVersionsAsync)
            .RequireAuthorization(AccessPolicies.Configure)
            .Produces<IReadOnlyList<TraceabilityJobVersionResponse>>();
        group.MapGet("/sn/{sn}/history", TraceabilityJobQueries.GetHistoryAsync)
            .WithName("GetTraceabilityHistory")
            .WithSummary("Build a product history for one SN from captures, failures, inspections and dispositions.")
            .Produces<TraceabilityHistoryResponse>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden);
        group.MapPost("/manual-records", TraceabilityManualRecordCommands.CreateAsync)
            .RequireAuthorization(AccessPolicies.Control).MarkConfigurationWrite()
            .Produces<TraceabilityManualRecordResponse>();
        group.MapPost("/manual-records/{id:long}/approve", TraceabilityManualRecordCommands.ApproveAsync)
            .RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite()
            .Produces<TraceabilityManualRecordResponse>();
        group.MapPost("/manual-records/{id:long}/reject", TraceabilityManualRecordCommands.RejectAsync)
            .RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite()
            .Produces<TraceabilityManualRecordResponse>();
        group.MapGet("/manual-records", TraceabilityRecordQueries.ListManualRecordsAsync)
            .WithName("GetTraceabilityManualRecords")
            .WithSummary("Query manual traceability records, which never overwrite automatic captures. Use the opaque cursor for stable paging.")
            .WithQueryBudget(QueryBudgetLane.Mes)
            .Produces<TraceabilityManualRecordPageResponse>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden,
                StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

        group.MapTraceabilityOverviewEndpoints();
    }
}
