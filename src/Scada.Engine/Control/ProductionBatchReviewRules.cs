using Scada.Core.Entities;

namespace Scada.Engine.Control;

// 批次异常复核分类：两类异常必须走不同入口，不能把“仅配方生效”与“顺控已开工但追溯中断”混为一谈。
public static class ProductionBatchReviewRules
{
    public static bool IsTraceabilityInterruption(TraceabilityAttempt attempt) =>
        attempt.FailureKind is TraceabilityFailureKind.Interrupted
            or TraceabilityFailureKind.ReadFailed
            or TraceabilityFailureKind.PersistenceFailed;

    public static ProductionBatchReviewKind Detect(
        ProductionBatch batch,
        RecipeDownload? download,
        IReadOnlyCollection<TraceabilityAttempt> attempts)
    {
        var recipeEffective = batch.RecipeEffective || download is not null && RecipeService.IsEffective(download);
        if (recipeEffective && batch.SequenceId is not null && batch.SequenceStartedTs is null && batch.ControlSequenceRunId is null
            && batch.Status is ProductionBatchStatus.Failed or ProductionBatchStatus.NeedsConfirmation or ProductionBatchStatus.Aborted)
            return ProductionBatchReviewKind.RecipeEffectiveNotStarted;

        var started = batch.SequenceStartedTs is not null || batch.ControlSequenceRunId is not null;
        if (started && attempts.Any(IsTraceabilityInterruption))
            return ProductionBatchReviewKind.StartedTraceabilityInterrupted;
        return ProductionBatchReviewKind.None;
    }

    public static string Label(ProductionBatchReviewKind kind) => kind switch
    {
        ProductionBatchReviewKind.RecipeEffectiveNotStarted => "配方生效但未开工",
        ProductionBatchReviewKind.StartedTraceabilityInterrupted => "已开工但追溯中断",
        _ => "无"
    };
}
