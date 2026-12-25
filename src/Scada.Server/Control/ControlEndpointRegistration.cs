using Scada.Core.Security;
using Scada.Engine.Control;
using Scada.Server.Auth;
using Scada.Server.Control.Commands;
using Scada.Server.Control.Dtos;
using Scada.Server.Control.Queries;
using Scada.Server.Endpoints;

namespace Scada.Server.Control;

public static class ControlEndpointRegistration
{
    public static void MapControlEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/control").RequireAuthorization().AddEndpointFilter<AuditFailuresFilter>();

        group.MapPost("/check", ControlSetupQueries.CheckAsync)
            .Produces<ControlCheck>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound)
            .RequireAuthorization(AccessPolicies.Control).MarkReadOnlyQuery();
        group.MapPost("/check-text", ControlSetupQueries.CheckTextAsync)
            .Produces<ControlCheck>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound)
            .RequireAuthorization(AccessPolicies.Control).MarkReadOnlyQuery();

        group.MapGet("/points", ControlSetupQueries.ListPointsAsync);
        group.MapPut("/points/{tagId:int}", ControlSetupCommands.SavePointAsync).MarkConfigurationWrite();
        group.MapDelete("/points/{tagId:int}", ControlSetupCommands.DeletePointAsync).MarkConfigurationWrite();

        group.MapGet("/modes", ControlSetupQueries.ListModesAsync);
        group.MapPut("/modes/{deviceId:int}", ControlSetupCommands.SetModeAsync)
            .RequireAuthorization(AccessPolicies.For(AccessResource.Device, AccessAction.Control)).RequireControlSession();

        group.MapGet("/lockouts", ControlSetupQueries.ListLockoutsAsync);
        group.MapPost("/lockouts", ControlSetupCommands.PlaceLockoutAsync)
            .RequireAuthorization(AccessPolicies.Control).RequireControlSession();
        group.MapPost("/lockouts/{id:int}/remove", ControlSetupCommands.RemoveLockoutAsync).RequireControlSession();

        group.MapGet("/requests", ControlRequestQueries.ListRequestsAsync);
        group.MapPost("/requests/{id:guid}/approve", ControlRequestCommands.ApproveAsync)
            .RequireAuthorization(AccessPolicies.Control).RequireControlSession();
        group.MapPost("/requests/{id:guid}/reject", ControlRequestCommands.RejectAsync)
            .RequireAuthorization(AccessPolicies.Control).RequireControlSession();

        group.MapGet("/sequences", ControlSequenceQueries.ListSequencesAsync);
        group.MapPost("/sequences/validate", ControlSequenceCommands.ValidateAsync).MarkReadOnlyQuery();
        group.MapPost("/sequences", ControlSequenceCommands.CreateAsync).MarkConfigurationWrite();
        group.MapPut("/sequences/{id:int}", ControlSequenceCommands.UpdateAsync).MarkConfigurationWrite();
        group.MapDelete("/sequences/{id:int}", ControlSequenceCommands.DeleteAsync).MarkConfigurationWrite();
        group.MapPost("/sequences/{id:int}/check-start", ControlSequenceCommands.CheckStartAsync)
            .RequireAuthorization(AccessPolicies.Control).MarkReadOnlyQuery();
        group.MapPost("/sequences/{id:int}/start", ControlSequenceCommands.StartAsync)
            .RequireAuthorization(AccessPolicies.Control).RequireControlSession();
        group.MapGet("/runs", ControlSequenceQueries.ListRunsAsync);
        group.MapGet("/runs/{id:int}", ControlSequenceQueries.GetRunAsync);
        group.MapPost("/runs/{id:int}/abort", ControlSequenceCommands.AbortAsync)
            .RequireAuthorization(AccessPolicies.Control).RequireControlSession();
        group.MapPost("/runs/{id:int}/field-check", ControlSequenceCommands.FieldCheckAsync)
            .Produces<FieldCheckResponse>(StatusCodes.Status200OK)
            .RequireAuthorization(AccessPolicies.Control).RequireControlSession();

        group.MapGet("/audit", ControlAuditQueries.AuditAsync)
            .Produces<ControlAuditPage>(200).MarkReadOnlyQuery();
        group.MapGet("/external-writes", ControlAuditQueries.ExternalWritesAsync);
        group.MapGet("/momentary-leases", ControlAuditQueries.MomentaryLeasesAsync);
    }
}
