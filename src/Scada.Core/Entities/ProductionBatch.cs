namespace Scada.Core.Entities;

// 生产批次执行与批记录（第一期）：必须绑定配方，可选顺控。
// 名称躲开网关 Inbox 的 GatewayInboxBatch，不把顺控改造成 ISA-88 单元程序。

public enum ProductionBatchStatus
{
    Starting = 0,
    Running = 1,
    Completed = 2,
    Failed = 3,
    Aborted = 4,
    NeedsConfirmation = 5
}

// 两类异常不能混在一起复核：配方已生效但顺控未开工，与顺控已开工但追溯采集中断。
public enum ProductionBatchReviewKind
{
    None = 0,
    RecipeEffectiveNotStarted = 1,
    StartedTraceabilityInterrupted = 2
}

public enum ProductionBatchReviewResult
{
    Pending = 0,
    Resolved = 1,
    Rejected = 2
}

public class ProductionBatch
{
    public int Id { get; set; }
    public string BatchNumber { get; set; } = "";
    public int AreaId { get; set; }
    public int UnitId { get; set; }
    public string UnitName { get; set; } = "";
    public long UnitRevision { get; set; }
    public string UnitSnapshotJson { get; set; } = "{}";
    // 产品名在开批时固化（当前以配方名称作为产品标识，不随配方改名变化）。
    public string ProductName { get; set; } = "";
    public int RecipeId { get; set; }
    public string RecipeName { get; set; } = "";
    public int RecipeVersion { get; set; }
    public int RecipeTemplateId { get; set; }
    public long RecipeTemplateRevision { get; set; }
    public string RecipeSnapshotJson { get; set; } = "{}";
    public int? SequenceId { get; set; }
    public string? SequenceName { get; set; }
    public long? SequenceRevision { get; set; }
    public string? SequenceSnapshotJson { get; set; }
    // 关键测点映射（配方参数/暂存区/生效信号与顺控步骤涉及测点）的冻结快照和内容版本号。
    public string KeyPointMappingJson { get; set; } = "[]";
    public string KeyPointMappingVersion { get; set; } = "";
    public bool RecipeEffective { get; set; }
    public long? RecipeEffectiveTs { get; set; }
    public long? SequenceStartedTs { get; set; }
    public int? RecipeDownloadId { get; set; }
    public int? ControlSequenceRunId { get; set; }
    public Guid? SequenceRequestId { get; set; }
    public ProductionBatchStatus Status { get; set; }
    public long StartedTs { get; set; }
    public long? EndedTs { get; set; }
    public int? StartedByUserId { get; set; }
    public string StartedBy { get; set; } = "";
    public string? Message { get; set; }
    // 批次结束后的数量核对：合格、报废、返工、待检四项分别记录，未核对不视为正常结批。
    public int GoodCount { get; set; }
    public int ScrapCount { get; set; }
    public int ReworkCount { get; set; }
    public int PendingInspectionCount { get; set; }
    public bool QuantityReconciled { get; set; }
    public string? QuantityReconciledBy { get; set; }
    public long? QuantityReconciledTs { get; set; }
    public string? QuantityNote { get; set; }
    // 最近一次人工复核记录；队列按当前异常类型与是否已解决筛选。
    public ProductionBatchReviewKind ReviewKind { get; set; }
    public bool ReviewResolved { get; set; }
    public string? ReviewResult { get; set; }
    public string? ReviewNote { get; set; }
    public string? ReviewedBy { get; set; }
    public long? ReviewedTs { get; set; }
}
