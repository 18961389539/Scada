using Scada.Core.Entities;

namespace Scada.Server.Recipes.Dtos;

public sealed record RecipeTemplateRequest(string Name, int AreaId, string? Description, bool DualApproval, List<RecipeParameter> Parameters, long Revision = 0, int? UnitId = null, int? StagingApplyTagId = null);
public sealed record RecipeRequest(int TemplateId, string Name, string? Description, List<RecipeValue> Values, string? Note, int Version = 0);
public sealed record RecipeUploadRequest(int TemplateId, int? RecipeId, string? Name, string? Note, bool ConfirmSimulated = false);
public sealed record RecipeDownloadRequest(int Version, bool Confirmed, string? Challenge = null);
public sealed record RecipeVerifyRequest(RecipeVerifyResult Result, string? Note);

public sealed record RecipeViewResponse(
    int Id, int TemplateId, string TemplateName, int AreaId, string Name, string? Description,
    int Version, int? PublishedVersion, string? VersionStatus, bool HasDraft,
    IReadOnlyList<RecipeParameter> Parameters, long UpdatedTs, string? UpdatedBy,
    IReadOnlyList<RecipeValue> Values, string? Note, string? Source);

public sealed record RecipeDownloadViewResponse(
    int Id, int RecipeId, string RecipeName, int Version, int TemplateId, int AreaId,
    string Status, string StatusLabel, string RequestedBy, string? ApprovedBy, Guid? ApprovalId,
    long CreatedTs, long? StartedTs, long? EndedTs, int Written, string? Message,
    IReadOnlyList<RecipeParameterResult> Results, int DoneCount, int UnknownCount, int FailedCount,
    int SkippedCount, bool NeedsFieldCheck, string? VerifiedBy, long? VerifiedTs, string VerifyResult,
    string? VerifyNote, bool Effective, int StagedCount = 0);
