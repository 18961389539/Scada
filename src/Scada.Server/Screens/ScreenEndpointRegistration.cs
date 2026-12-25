using Scada.Server.Auth;
using Scada.Server.Endpoints;
using Scada.Server.Screens.Commands;
using Scada.Server.Screens.Dtos;
using Scada.Server.Screens.Queries;
using Scada.Core.Models;

namespace Scada.Server.Screens;

public static class ScreenEndpointRegistration
{
    public static void MapScreenEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/screens").RequireAuthorization();

        group.MapGet("", ScreenCatalogQueries.ListAsync);
        group.MapGet("/tag-index", ScreenCatalogQueries.TagIndexAsync).Produces<IReadOnlyList<ScreenTagIndexEntry>>();
        group.MapGet("/search-index", ScreenCatalogQueries.SearchIndexAsync).Produces<IReadOnlyList<ScreenSearchTermRow>>();
        group.MapGet("/folders", ScreenCatalogQueries.ListFoldersAsync).Produces<IReadOnlyList<ScreenFolderView>>();
        group.MapGet("/schema", () => Results.Text(ScreenDocumentSchema.Json, ScreenDocumentSchema.MediaType))
            .Produces<string>(200, ScreenDocumentSchema.MediaType);
        group.MapPost("/folders", ScreenFolderCommands.CreateAsync)
            .RequireAuthorization(AccessPolicies.Configure).Produces<ScreenFolderView>().MarkConfigurationWrite();
        group.MapPut("/folders/{id:int}", ScreenFolderCommands.UpdateAsync)
            .RequireAuthorization(AccessPolicies.Configure).Produces<ScreenFolderView>().Produces(StatusCodes.Status409Conflict).MarkConfigurationWrite();
        group.MapPut("/{id:int}/folder", ScreenFolderCommands.MoveScreenAsync)
            .RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();
        group.MapDelete("/folders/{id:int}", ScreenFolderCommands.DeleteFolderAsync)
            .RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();

        group.MapGet("/{id:int}", ScreenDetailQueries.GetAsync);
        group.MapGet("/{id:int}/thumbnail", ScreenDetailQueries.ThumbnailAsync);
        group.MapPost("", ScreenCommands.CreateAsync)
            .RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();
        group.MapPut("/{id:int}", ScreenCommands.SaveDraftAsync)
            .RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();
        group.MapPost("/validate", ScreenCommands.ValidateAsync)
            .RequireAuthorization(AccessPolicies.Configure).MarkReadOnlyQuery();
        group.MapGet("/{id:int}/versions", ScreenDetailQueries.ListVersionsAsync)
            .RequireAuthorization(AccessPolicies.Configure);
        group.MapGet("/{id:int}/versions/{revision:int}", ScreenDetailQueries.GetVersionAsync)
            .RequireAuthorization(AccessPolicies.Configure);
        group.MapGet("/{id:int}/usage", ScreenDetailQueries.GetUsageAsync)
            .RequireAuthorization(AccessPolicies.Configure);
        group.MapPost("/{id:int}/publish", ScreenCommands.PublishAsync)
            .RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();
        group.MapPost("/{id:int}/rollback", ScreenCommands.RollbackAsync)
            .RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();
        group.MapPost("/{id:int}/runtime-report", ScreenCommands.RuntimeReportAsync)
            .RequireAuthorization().MarkConfigurationWrite();
        group.MapDelete("/{id:int}", ScreenCommands.DeleteAsync)
            .RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();
        group.MapPost("/{id:int}/actions/{nodeId}", ScreenCommands.ExecuteActionAsync)
            .RequireAuthorization(AccessPolicies.Control).RequireControlSession();
    }
}
