using Scada.Core.Entities;
using Scada.Server.Assets.Commands;
using Scada.Server.Assets.Dtos;
using Scada.Server.Assets.Queries;
using Scada.Server.Auth;
using Scada.Server.Endpoints;

namespace Scada.Server.Assets;

public static class AssetEndpointRegistration
{
    public static void MapAssetEndpoints(this IEndpointRouteBuilder app)
    {
        MapAssets(app);
        MapWorkOrders(app);
        MapSpareParts(app);
        MapMaintenancePlans(app);
    }

    private static void MapAssets(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/assets").AddEndpointFilter<AuditFailuresFilter>().RequireAuthorization(AccessPolicies.View);
        group.MapGet("", AssetQueries.ListAssetsAsync).Produces<List<Asset>>();
        group.MapPost("", AssetCommands.CreateAsync)
            .RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite().Produces<Asset>(StatusCodes.Status201Created);
        group.MapPut("/{id:int}", AssetCommands.UpdateAsync)
            .RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite().Produces<Asset>();
        group.MapDelete("/{id:int}", AssetCommands.DeleteAsync)
            .RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();
        group.MapGet("/{id:int}/maintenance", AssetQueries.GetAssetMaintenanceAsync).Produces<AssetMaintenanceView>();
    }

    private static void MapWorkOrders(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/work-orders").AddEndpointFilter<AuditFailuresFilter>().RequireAuthorization(AccessPolicies.View);
        group.MapGet("", AssetQueries.ListWorkOrdersAsync).Produces<List<MaintenanceWorkOrder>>();
        group.MapPost("", WorkOrderCommands.CreateAsync)
            .RequireAuthorization(AccessPolicies.Control).RequireControlSession().Produces<MaintenanceWorkOrder>(StatusCodes.Status201Created);
        group.MapPut("/{id:int}", WorkOrderCommands.UpdateAsync)
            .RequireAuthorization(AccessPolicies.Configure).RequireControlSession().Produces<MaintenanceWorkOrder>();
        group.MapPost("/{id:int}/status", WorkOrderCommands.ChangeStatusAsync)
            .RequireAuthorization(AccessPolicies.Control).RequireControlSession().Produces<MaintenanceWorkOrder>();
        group.MapPost("/{id:int}/parts", WorkOrderCommands.IssuePartAsync)
            .RequireAuthorization(AccessPolicies.Control).RequireControlSession().Produces<WorkOrderPartIssueResult>();
        group.MapGet("/{id:int}/review", AssetQueries.GetWorkOrderReviewAsync).Produces<WorkOrderCompletionReviewView>();
        group.MapPost("/candidates", WorkOrderCommands.CreateCandidatesAsync)
            .RequireAuthorization(AccessPolicies.Control).RequireControlSession().Produces<AlarmWorkOrderCandidateBatchResult>();
        group.MapPost("/candidates/from-alarms", WorkOrderCommands.CreateCandidatesAsync)
            .RequireAuthorization(AccessPolicies.Control).RequireControlSession().Produces<AlarmWorkOrderCandidateBatchResult>();
        group.MapGet("/candidates", AssetQueries.ListWorkOrderCandidatesAsync).Produces<List<AlarmWorkOrderCandidateView>>();
        group.MapPost("/candidates/{id:int}/convert", WorkOrderCommands.ConvertCandidateAsync)
            .RequireAuthorization(AccessPolicies.Control).RequireControlSession().Produces<AlarmWorkOrderCandidateConvertResult>();
        group.MapPost("/candidates/{id:int}/dismiss", WorkOrderCommands.DismissCandidateAsync)
            .RequireAuthorization(AccessPolicies.Control).RequireControlSession().Produces<AlarmWorkOrderCandidateView>();
        group.MapGet("/{id:int}/parts", AssetQueries.GetWorkOrderPartsAsync).Produces<List<SparePartMovement>>();
        group.MapDelete("/{id:int}", WorkOrderCommands.DeleteAsync)
            .RequireAuthorization(AccessPolicies.Configure).RequireControlSession();
    }

    private static void MapSpareParts(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/spare-parts").AddEndpointFilter<AuditFailuresFilter>().RequireAuthorization(AccessPolicies.View);
        group.MapGet("", AssetQueries.ListSparePartsAsync).Produces<List<SparePart>>();
        group.MapPost("", SparePartCommands.CreateAsync)
            .RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite().Produces<SparePart>(StatusCodes.Status201Created);
        group.MapPut("/{id:int}", SparePartCommands.UpdateAsync)
            .RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite().Produces<SparePart>();
        group.MapDelete("/{id:int}", SparePartCommands.DeleteAsync)
            .RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();
        group.MapGet("/{id:int}/movements", AssetQueries.GetSparePartMovementsAsync).Produces<List<SparePartMovement>>();
        group.MapPost("/{id:int}/movements", SparePartCommands.CreateMovementAsync)
            .RequireAuthorization(AccessPolicies.Control).MarkConfigurationWrite().Produces<SparePart>();
    }

    private static void MapMaintenancePlans(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/maintenance-plans").AddEndpointFilter<AuditFailuresFilter>().RequireAuthorization(AccessPolicies.View);
        group.MapPost("/for-asset/{assetId:int}", MaintenancePlanCommands.CreateAsync)
            .RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite().Produces<MaintenancePlan>(StatusCodes.Status201Created);
        group.MapPut("/{id:int}", MaintenancePlanCommands.UpdateAsync)
            .RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite().Produces<MaintenancePlan>();
        group.MapDelete("/{id:int}", MaintenancePlanCommands.DeleteAsync)
            .RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();
        group.MapPost("/{id:int}/order", MaintenancePlanCommands.DispatchAsync)
            .RequireAuthorization(AccessPolicies.Control).RequireControlSession().Produces<GeneratedWorkOrder>();
    }
}
