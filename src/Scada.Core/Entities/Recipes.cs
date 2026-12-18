namespace Scada.Core.Entities;

// 配方管理：模板定义参数（绑定可写测点、单位、上下限），配方是模板的一组参数值，每次修改生成新版本（版本不可变）。
// 下发经过现场控制闭环的同一路径（ControlCommandService），先整体预检查，全部通过才开始逐个写入。

public sealed class RecipeParameter
{
    // 参数键：模板内唯一，配方值按键对应（改测点不影响已有配方）。
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public int TagId { get; set; }
    public string? Unit { get; set; }
    public double? Min { get; set; }
    public double? Max { get; set; }
    public double? DefaultValue { get; set; }
}

public class RecipeTemplate
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public int AreaId { get; set; } = Area.DefaultId;
    /// <summary>绑定的过程单元。开批须落到同一单元。</summary>
    public int? UnitId { get; set; }
    public string? Description { get; set; }
    // 整批下发需双人复核（参数测点自身要求复核时，下发也一律走复核）。
    public bool DualApproval { get; set; }
    public string ParametersJson { get; set; } = "[]";
    public long Revision { get; set; } = 1;
    public long UpdatedTs { get; set; }
    public string? UpdatedBy { get; set; }
}

public class Recipe
{
    public int Id { get; set; }
    public int TemplateId { get; set; }
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public int CurrentVersion { get; set; } = 1;
    public int? PublishedVersion { get; set; }
    public long UpdatedTs { get; set; }
    public string? UpdatedBy { get; set; }
}

public sealed class RecipeValue
{
    public string Key { get; set; } = "";
    public double Value { get; set; }
}

public enum RecipeVersionStatus { Draft = 0, Published = 1, Retired = 2 }

public class RecipeVersion
{
    public int Id { get; set; }
    public int RecipeId { get; set; }
    public int Version { get; set; }
    public string ValuesJson { get; set; } = "[]"; // RecipeValue 数组
    public string ParametersJson { get; set; } = "[]"; // 保存/发布时冻结的模板参数快照
    public long TemplateRevision { get; set; }
    public RecipeVersionStatus Status { get; set; }
    public long? PublishedTs { get; set; }
    public string? PublishedBy { get; set; }
    public long? RetiredTs { get; set; }
    public string? RetiredBy { get; set; }
    public string? Note { get; set; }
    public string Source { get; set; } = "manual"; // manual | upload | project | restore
    public long CreatedTs { get; set; }
    public string CreatedBy { get; set; } = "";
}

public enum RecipeDownloadStatus { Pending = 0, Running = 1, Completed = 2, Failed = 3, PartiallyApplied = 4, Aborted = 5, Rejected = 6 }

// Pending 表示“待核实”：现场暂时无法确认，保持问题开启，下一班可继续追加核对。
public enum RecipeVerifyResult { None = 0, Matched = 1, Adjusted = 2, Unresolved = 3, Pending = 4 }

// 一次配方下发的完整记录（逐参数结果）。
public class RecipeDownload
{
    public int Id { get; set; }
    public int RecipeId { get; set; }
    public string RecipeName { get; set; } = "";
    public int Version { get; set; }
    public int TemplateId { get; set; }
    public int AreaId { get; set; }
    public RecipeDownloadStatus Status { get; set; }
    public int? RequestedByUserId { get; set; }
    public string RequestedBy { get; set; } = "";
    public string? ApprovedBy { get; set; }
    public Guid? ApprovalId { get; set; }
    public long CreatedTs { get; set; }
    public long? StartedTs { get; set; }
    public long? EndedTs { get; set; }
    public int Written { get; set; }
    public string ResultsJson { get; set; } = "[]"; // RecipeParameterResult 数组
    public string? Message { get; set; }
    // 以下字段保留“最近一次核对”的快照；完整历史在 RecipeDownloadVerification 追加表。
    public int? VerifiedByUserId { get; set; }
    public string? VerifiedBy { get; set; }
    public long? VerifiedTs { get; set; }
    public RecipeVerifyResult VerifyResult { get; set; }
    public string? VerifyNote { get; set; }
    // 问题关闭时间：仅“现场一致/已按现场处理”会设置；未解决或待核实保持为空并继续出现在待办与交接单。
    public long? VerifyResolvedTs { get; set; }
}

// 一次人工核对记录：只追加、不覆盖；同一记录可被不同班次连续追加结论。
public class RecipeDownloadVerification
{
    public int Id { get; set; }
    public int RecipeDownloadId { get; set; }
    public long Ts { get; set; }
    public int? UserId { get; set; }
    public string UserName { get; set; } = "";
    public RecipeVerifyResult Result { get; set; }
    public string? Note { get; set; }
}

public sealed class RecipeParameterResult
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public int TagId { get; set; }
    public double Target { get; set; }
    public double? Before { get; set; }
    public double? ReadBack { get; set; }
    // pending | done | failed | unknown | skipped
    public string Status { get; set; } = "pending";
    public string? Message { get; set; }
    public long? CheckedTs { get; set; }
}
