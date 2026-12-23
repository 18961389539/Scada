using System.Text.Json;

namespace Scada.Server.Generation;

/// <summary>支持的批量生成输入类型。</summary>
public static class GenerationSourceKinds
{
    public const string PlcVariables = "plcVariables";
    public const string PointTable = "pointTable";
    public const string OpcNodes = "opcNodes";
    public const string Bom = "bom";
    public const string IoList = "ioList";
    public const string AlarmList = "alarmList";
    public const string ProcessFlow = "processFlow";

    public static readonly string[] All = [PlcVariables, PointTable, OpcNodes, Bom, IoList, AlarmList, ProcessFlow];

    public static bool IsKnown(string? value) => value is not null && All.Contains(value);

    public static string Label(string kind) => kind switch
    {
        PlcVariables => "PLC 变量表",
        PointTable => "Excel 点位表",
        OpcNodes => "OPC UA 节点",
        Bom => "设备 BOM",
        IoList => "IO 分配表",
        AlarmList => "报警清单",
        ProcessFlow => "工艺流程表",
        _ => kind
    };
}

public sealed record GenerationTemplate(
    string Kind,
    string Label,
    string FileName,
    IReadOnlyList<string> Headers,
    IReadOnlyList<string> SampleRow,
    string Hint);

public sealed record GenerationSourceSummary(
    string FileName,
    string Kind,
    string Label,
    int Rows,
    int Accepted,
    int Warnings,
    int Errors);

public sealed record GenerationFieldChange(string Field, string? Old, string? New);

public sealed record GenerationDiffEntry(
    string Section,
    string Key,
    string Action,
    IReadOnlyList<GenerationFieldChange> Changes,
    string? Note = null);

public sealed record GenerationSectionDiff(
    string Section,
    string Label,
    int Add,
    int Update,
    int Rename,
    int Skip,
    int Unchanged,
    int Total,
    IReadOnlyList<GenerationDiffEntry> Entries,
    bool Truncated = false);

public sealed record GenerationConflict(
    string Code,
    string Severity,
    string Target,
    string Message,
    string? FileName = null,
    int? Row = null);

public sealed record GenerationCounts(
    int Devices,
    int Assets,
    int Tags,
    int AlarmRules,
    int Screens,
    int MaintenancePlans,
    int TestCases);

public sealed record GenerationActionCounts(int Add, int Update, int Rename, int Skip, int Unchanged);

public sealed record GenerationPreview(
    string Token,
    long ExpiresAt,
    string BaseFingerprint,
    bool CanApply,
    GenerationCounts Planned,
    GenerationActionCounts Actions,
    IReadOnlyList<GenerationSourceSummary> Sources,
    IReadOnlyList<GenerationSectionDiff> Sections,
    IReadOnlyList<GenerationConflict> Conflicts,
    IReadOnlyList<string> Warnings,
    bool Truncated);

public sealed record GenerationApplyRequest(string Token, string? Reason = null);

public sealed record GenerationRollbackRequest(string? Reason = null);

public sealed record GenerationBatchView(
    string Id,
    long CreatedTs,
    string CreatedBy,
    string Note,
    string Strategy,
    GenerationCounts Planned,
    GenerationActionCounts Actions,
    int? VersionBeforeId,
    int? VersionAfterId,
    bool RuntimeReloaded,
    string? ReloadWarning,
    long? RolledBackTs,
    string? RolledBackBy,
    int? RollbackVersionId);

public sealed record GenerationApplyResult(GenerationBatchView Batch, IReadOnlyList<string> Warnings);

internal sealed class GenerationBatch
{
    public string Id { get; set; } = "";
    public long CreatedTs { get; set; }
    public string CreatedBy { get; set; } = "";
    public string Note { get; set; } = "";
    public string Strategy { get; set; } = "";
    public GenerationCounts Planned { get; set; } = new(0, 0, 0, 0, 0, 0, 0);
    public GenerationActionCounts Actions { get; set; } = new(0, 0, 0, 0, 0);
    public int? VersionBeforeId { get; set; }
    public int? VersionAfterId { get; set; }
    public bool RuntimeReloaded { get; set; }
    public string? ReloadWarning { get; set; }
    public long? RolledBackTs { get; set; }
    public string? RolledBackBy { get; set; }
    public int? RollbackVersionId { get; set; }
    public GenerationBatchBackup Backup { get; set; } = new();

    public GenerationBatchView ToView() => new(
        Id, CreatedTs, CreatedBy, Note, Strategy, Planned, Actions, VersionBeforeId, VersionAfterId,
        RuntimeReloaded, ReloadWarning, RolledBackTs, RolledBackBy, RollbackVersionId);
}

internal sealed class GenerationBatchBackup
{
    public Dictionary<string, List<int>> CreatedIds { get; set; } = new();
    public Dictionary<string, List<JsonElement>> UpdatedBefore { get; set; } = new();
}

public sealed class GenerationInputFile
{
    public string FileName { get; init; } = "";
    public byte[] Content { get; init; } = [];
    public string? KindHint { get; init; }
}

internal sealed class RawRow
{
    public string FileName { get; init; } = "";
    public int Row { get; init; }
    public string Kind { get; init; } = "";
    public Dictionary<string, string> Fields { get; init; } = new(StringComparer.Ordinal);

    public string Get(string field) => Fields.TryGetValue(field, out var value) ? value.Trim() : "";

    public bool Has(string field) => Fields.TryGetValue(field, out var value) && !string.IsNullOrWhiteSpace(value);
}

internal sealed class ParsedSources
{
    public List<GenerationSourceSummary> Summaries { get; } = [];
    public List<RawRow> Points { get; } = [];
    public List<RawRow> Bom { get; } = [];
    public List<RawRow> Alarms { get; } = [];
    public List<RawRow> Flow { get; } = [];
    public List<GenerationConflict> Conflicts { get; } = [];
    public List<string> Warnings { get; } = [];
}

internal sealed class GenerationConflictException(string message, int status = 400) : Exception(message)
{
    public int Status { get; } = status;
}

/// <summary>批量生成预览在内存中的短期状态：只保存解析结果与摘要，不保存用户上传的原始文件。</summary>
internal sealed class GenerationPreviewState
{
    public int Owner { get; init; }
    public long ExpiresAt { get; init; }
    public string Strategy { get; init; } = "skip";
    public string Fingerprint { get; init; } = "";
    public ParsedSources Sources { get; init; } = new();
    public string Note { get; init; } = "";
}

internal sealed class GenerationParserException(string message) : Exception(message);
