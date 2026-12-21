using Scada.Core.Entities;

namespace Scada.Server.Endpoints;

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