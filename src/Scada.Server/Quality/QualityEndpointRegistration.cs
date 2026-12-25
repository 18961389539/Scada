using Microsoft.AspNetCore.Http.Timeouts;
using Scada.Server.Auth;
using Scada.Server.Endpoints;
using Scada.Server.Quality.Commands;
using Scada.Server.Quality.Dtos;
using Scada.Server.Quality.Queries;
using Scada.Server.Services;

namespace Scada.Server.Quality;

public static class QualityEndpointRegistration
{
    public static void MapQualityEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/quality").AddEndpointFilter<AuditFailuresFilter>()
            .RequireAuthorization(AccessPolicies.View);

        MapDefectCodes(group);
        MapInspections(group);
        QualitySnBindingEndpoints.Map(group);
        QualityDispositionEndpoints.Map(group);
        QualityStandardEndpoints.Map(group);
    }

    private static void MapDefectCodes(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/defect-codes");
        group.MapGet("", QualityDefectCodeQueries.ListAsync);
        group.MapPost("", QualityDefectCodeCommands.CreateAsync)
            .RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();
        group.MapPut("/{id:int}", QualityDefectCodeCommands.UpdateAsync)
            .RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();
        group.MapDelete("/{id:int}", QualityDefectCodeCommands.DeleteAsync)
            .RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();
    }

    private static void MapInspections(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/inspections");
        group.MapGet("", ListQualityInspectionsQuery.ExecuteAsync)
            .WithQueryBudget(QueryBudgetLane.Mes)
            .Produces<QualityInspectionPageResponse>();
        group.MapGet("/trace", GetQualitySnTraceQuery.ExecuteAsync).Produces<QualitySnTraceView>();
        app.MapGet("/sn-trace", GetQualitySnTraceQuery.ExecuteAsync).Produces<QualitySnTraceView>();
        group.MapGet("/{id:int}/context", GetQualityInspectionContextQuery.ExecuteAsync)
            .Produces<QualityInspectionContextView>();
        app.MapGet("/summary", GetQualitySummaryQuery.ExecuteAsync)
            .WithQueryBudget(QueryBudgetLane.Mes).Produces<QualitySummaryView>();
        app.MapGet("/export", ExportQualityInspectionsQuery.ExecuteAsync)
            .WithQueryBudget(QueryBudgetLane.Export)
            .Produces(StatusCodes.Status200OK, contentType: "application/pdf")
            .Produces(StatusCodes.Status200OK, contentType: "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet")
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden,
                StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable, StatusCodes.Status504GatewayTimeout);
        group.MapPost("", CreateQualityInspectionCommand.ExecuteAsync)
            .RequireAuthorization(AccessPolicies.Control).RequireControlSession();
        group.MapPut("/{id:int}", UpdateQualityInspectionCommand.ExecuteAsync)
            .RequireAuthorization(AccessPolicies.Configure).RequireControlSession();
        group.MapGet("/{id:int}/revisions", QualityQueries.ListRevisionsAsync);
        group.MapPost("/{id:int}/delete", DeleteQualityInspectionCommand.ExecuteAsync)
            .RequireAuthorization(AccessPolicies.Configure).RequireControlSession();
        group.MapDelete("/{id:int}", DeleteQualityInspectionCommand.DeleteAsync)
            .RequireAuthorization(AccessPolicies.Configure).RequireControlSession();
    }
}
