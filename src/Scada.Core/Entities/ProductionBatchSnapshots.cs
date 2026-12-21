namespace Scada.Core.Entities;

// 生产批次创建时冻结的版本快照，后续主数据/配方/顺控/测点变更都不影响已开批次。
public sealed record ProductionBatchUnitSnapshot(
    int Id,
    int AreaId,
    string Name,
    string? Description,
    IReadOnlyList<string> EquipmentModules,
    long Revision,
    long UpdatedTs,
    string UpdatedBy);

public sealed record ProductionBatchRecipeSnapshot(
    int RecipeId,
    string RecipeName,
    int TemplateId,
    string TemplateName,
    long TemplateRevision,
    int Version,
    int VersionId,
    string? Note,
    string? Source,
    int? StagingApplyTagId,
    string? PublishedBy,
    long? PublishedTs,
    IReadOnlyList<RecipeParameter> Parameters,
    IReadOnlyList<RecipeValue> Values);

public sealed record ProductionBatchSequenceSnapshot(
    int Id,
    string Name,
    int AreaId,
    int? UnitId,
    string? Description,
    bool DualApproval,
    long Revision,
    IReadOnlyList<ControlSequenceStep> Steps);

// 关键测点映射条目：冻结测点编号、名称、所属设备与寻址/缩放参数，用于追溯当时的现场映射。
public sealed record ProductionBatchPointMapping(
    string Source,
    string Key,
    string Name,
    int TagId,
    string? TagName,
    int? DeviceId,
    string? DeviceName,
    string? Protocol,
    int? Address,
    string? NodeId,
    string? DataType,
    double? Scale,
    double? Offset,
    string? Unit,
    int? StagingTagId = null,
    string? StagingTagName = null);
