using Scada.Server.Auth;
using Scada.Server.Endpoints;
using Scada.Server.Recipes.Commands;
using Scada.Server.Recipes.Queries;

namespace Scada.Server.Recipes;

public static class RecipeEndpointRegistration
{
    public static void MapRecipeEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/recipes").RequireAuthorization().AddEndpointFilter<AuditFailuresFilter>();

        group.MapGet("/templates", RecipeQueries.ListTemplatesAsync);
        group.MapPost("/templates", RecipeTemplateCommands.CreateAsync).MarkConfigurationWrite();
        group.MapPut("/templates/{id:int}", RecipeTemplateCommands.UpdateAsync).MarkConfigurationWrite();
        group.MapDelete("/templates/{id:int}", RecipeTemplateCommands.DeleteAsync)
            .MarkConfigurationWrite().Produces(StatusCodes.Status200OK, contentType: "application/json");

        group.MapGet("/", RecipeQueries.ListRecipesAsync);
        group.MapGet("/{id:int}", RecipeQueries.GetRecipeAsync);
        group.MapPost("/", RecipeCommands.CreateAsync).MarkConfigurationWrite();
        group.MapPut("/{id:int}", RecipeCommands.UpdateAsync).MarkConfigurationWrite();
        group.MapDelete("/{id:int}", RecipeCommands.DeleteAsync)
            .MarkConfigurationWrite().Produces(StatusCodes.Status200OK, contentType: "application/json");
        group.MapGet("/{id:int}/versions", RecipeQueries.ListVersionsAsync);
        group.MapPost("/{id:int}/versions/{version:int}/publish", RecipeCommands.PublishAsync)
            .MarkConfigurationWrite().Produces<Dictionary<string, object?>>();
        group.MapPost("/{id:int}/retire", RecipeCommands.RetireAsync)
            .MarkConfigurationWrite().Produces<Dictionary<string, object?>>();
        group.MapPost("/{id:int}/versions/{version:int}/restore", RecipeCommands.RestoreAsync)
            .MarkConfigurationWrite().Produces<Dictionary<string, object?>>();
        group.MapGet("/compare", RecipeQueries.CompareAsync);
        group.MapPost("/upload", RecipeCommands.UploadAsync).RequireControlSession();

        group.MapPost("/{id:int}/check", RecipeDownloadCommands.CheckAsync)
            .RequireAuthorization(AccessPolicies.Control).MarkReadOnlyQuery();
        group.MapPost("/{id:int}/download", RecipeDownloadCommands.DownloadAsync)
            .RequireAuthorization(AccessPolicies.Control).RequireControlSession();
        group.MapGet("/downloads", RecipeDownloadQueries.ListDownloadsAsync);
        group.MapGet("/downloads/{id:int}", RecipeDownloadQueries.GetDownloadAsync)
            .Produces<Dictionary<string, object?>>();
        group.MapPost("/downloads/{id:int}/verify", RecipeDownloadCommands.VerifyAsync)
            .RequireAuthorization(AccessPolicies.Control).MarkConfigurationWrite().Produces<Dictionary<string, object?>>();
        group.MapPost("/downloads/{id:int}/recheck", RecipeDownloadCommands.RecheckAsync)
            .RequireAuthorization(AccessPolicies.Control).MarkConfigurationWrite().Produces<Dictionary<string, object?>>();
        group.MapPost("/downloads/{id:int}/abort", RecipeDownloadCommands.AbortAsync)
            .RequireAuthorization(AccessPolicies.Control).RequireControlSession().Produces<Dictionary<string, object?>>();
    }
}
