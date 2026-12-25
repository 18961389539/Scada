using System.Globalization;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Engine.Control;

namespace Scada.Server.Recipes.Mappers;

public static class RecipeMapper
{
    public static string Fingerprint(RecipeTemplate template, Recipe recipe, RecipeVersion version) => BatchConfirmationStore.Fingerprint(
        template.Id.ToString(CultureInfo.InvariantCulture), version.TemplateRevision.ToString(CultureInfo.InvariantCulture),
        template.AreaId.ToString(CultureInfo.InvariantCulture), template.DualApproval ? "1" : "0", version.ParametersJson,
        recipe.Id.ToString(CultureInfo.InvariantCulture), recipe.Name, version.Version.ToString(CultureInfo.InvariantCulture),
        version.ValuesJson, version.Note, version.StagingApplyTagId?.ToString(CultureInfo.InvariantCulture) ?? "");

    public static object TemplateView(RecipeTemplate x) => new
    {
        x.Id, x.Name, x.AreaId, x.UnitId, x.Description, x.DualApproval, x.Revision, x.UpdatedTs, x.UpdatedBy,
        stagingApplyTagId = x.StagingApplyTagId,
        staging = x.StagingApplyTagId is int && RecipeService.Parameters(x).All(p => p.StagingTagId is int),
        parameters = RecipeService.Parameters(x)
    };

    public static object RecipeView(Recipe x, RecipeTemplate t, RecipeVersion? v) => new
    {
        x.Id, x.TemplateId, templateName = t.Name, t.AreaId, x.Name, x.Description, version = x.CurrentVersion,
        publishedVersion = x.PublishedVersion, versionStatus = v?.Status.ToString(), hasDraft = v?.Status == RecipeVersionStatus.Draft,
        stagingApplyTagId = v?.StagingApplyTagId,
        parameters = v is null ? [] : RecipeService.Parameters(v, t),
        x.UpdatedTs, x.UpdatedBy, values = v is null ? [] : RecipeService.Values(v), note = v?.Note, source = v?.Source
    };

    public static object VersionView(RecipeVersion v, RecipeTemplate template, int batchCount) => new
    {
        v.Version, v.Note, v.Source, status = v.Status.ToString(), v.CreatedTs, v.CreatedBy,
        v.StagingApplyTagId,
        parameters = RecipeService.Parameters(v, template), v.PublishedTs, v.PublishedBy, v.RetiredTs, v.RetiredBy,
        values = RecipeService.Values(v), batchCount
    };

    public static object DownloadView(RecipeDownload d, IReadOnlyList<RecipeDownloadVerification>? verifications = null)
    {
        var results = RecipeService.Results(d);
        var needsFieldCheck = d.Status == RecipeDownloadStatus.PartiallyApplied
            || d.Status is RecipeDownloadStatus.Failed or RecipeDownloadStatus.Aborted && d.Written > 0
            || results.Any(x => x.Status is "unknown" or "staged");
        var effective = RecipeService.IsEffective(d);
        return new
        {
            d.Id, d.RecipeId, d.RecipeName, d.Version, d.TemplateId, d.AreaId, status = d.Status.ToString(), statusLabel = RecipeService.Label(d.Status), d.RequestedBy, d.ApprovedBy, d.ApprovalId,
            d.CreatedTs, d.StartedTs, d.EndedTs, d.Written, d.Message, results,
            doneCount = results.Count(x => x.Status == "done"),
            stagedCount = results.Count(x => x.Status == "staged"),
            unknownCount = results.Count(x => x.Status == "unknown"),
            failedCount = results.Count(x => x.Status == "failed"),
            skippedCount = results.Count(x => x.Status is "skipped" or "pending"),
            groups = new
            {
                succeeded = results.Where(x => x.Status == "done"),
                staged = results.Where(x => x.Status == "staged"),
                unknown = results.Where(x => x.Status == "unknown"),
                failed = results.Where(x => x.Status == "failed"),
                notExecuted = results.Where(x => x.Status is "skipped" or "pending")
            },
            effective, effectiveTs = d.Status == RecipeDownloadStatus.Completed ? d.EndedTs : d.VerifyResolvedTs,
            staging = d.StagingApplyTagId is int applyTagId ? new
            {
                applyTagId,
                commandId = d.StagingApplyCommandId,
                readBack = d.StagingApplyReadBack,
                status = d.StagingApplyStatus,
                message = d.StagingApplyMessage
            } : null,
            needsFieldCheck,
            needsVerification = needsFieldCheck && d.VerifyResolvedTs == null,
            d.VerifyResolvedTs,
            d.VerifiedBy, d.VerifiedTs, verifyResult = d.VerifyResult.ToString(), d.VerifyNote,
            verifications = (verifications ?? []).Select(x => new { x.Id, x.Ts, x.UserName, result = x.Result.ToString(), x.Note })
        };
    }

    public static string VerifyLabel(RecipeVerifyResult result) => result switch
    {
        RecipeVerifyResult.Matched => "现场一致",
        RecipeVerifyResult.Adjusted => "已按现场处理",
        RecipeVerifyResult.Unresolved => "仍未解决",
        RecipeVerifyResult.Pending => "待核实",
        _ => "未核对"
    };
}
