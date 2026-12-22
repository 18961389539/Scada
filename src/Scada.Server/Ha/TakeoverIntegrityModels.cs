namespace Scada.Server.Ha;

/// <summary>接管完整性核对的固定词表：模块、状态与差异级别（接口与前端按这些字符串展示）。</summary>
public static class TakeoverIntegrityKinds
{
    public const string Pending = "pending";
    public const string Running = "running";
    public const string Completed = "completed";
    public const string Failed = "failed";
    /// <summary>功能启用前的历史接管：只有接管记录与可能丢失窗口，没有模块级基线。</summary>
    public const string NotRecorded = "not_recorded";

    public const string Match = "match";
    public const string Diff = "diff";
    public const string Review = "review";
    public const string Info = "info";
    public const string Error = "error";

    public const string SeverityDiff = "diff";
    public const string SeverityReview = "review";

    public const string ModuleConfig = "config";
    public const string ModuleHistory = "history";
    public const string ModuleAlarms = "alarms";
    public const string ModuleControl = "control";
    public const string ModuleRecipes = "recipes";
    public const string ModuleBatches = "batches";
    public const string ModuleGateways = "gateways";

    public static readonly string[] Modules =
    [
        ModuleConfig, ModuleHistory, ModuleAlarms, ModuleControl, ModuleRecipes, ModuleBatches, ModuleGateways
    ];
}

/// <summary>单个核对项的“接管前基线 / 接管后观测”两列证据。</summary>
public sealed record TakeoverIntegrityFact(string Key, string Label, string? Baseline, string? Current, string Status, string? Detail = null);

/// <summary>一个业务模块的核对结果（7 个固定模块之一）。</summary>
public sealed record TakeoverIntegrityModule(string Module, string Status, string Summary, TakeoverIntegrityFact[] Facts);

/// <summary>差异报告中的一项：需要人工核实（Severity=review）或确认数据不一致（Severity=diff）。</summary>
public sealed record TakeoverIntegrityDiff(string Key, string Module, string Title, string Detail, string? Baseline, string? Current, string Severity, bool NeedsReview = true);

/// <summary>人工核实记录：confirmed（已核实无误）/ issue（确认有问题）/ ignored（已忽略）。</summary>
public sealed record TakeoverIntegrityReview(string ItemKey, string Result, string Note, string Reviewer, long Ts);

/// <summary>接管后可能丢失的数据窗口：起点/终点（毫秒）、最后同步位置与来源。</summary>
public sealed record TakeoverIntegrityGap(long? From, long? To, long? LastHistorySyncTs, long? LastRuntimeSyncTs, bool Open, string[] Sources);

public sealed record TakeoverIntegrityBaseline
{
    public long CapturedTs { get; init; }
    public Dictionary<string, string>? CaptureErrors { get; init; }
    public ConfigBaseline? Config { get; init; }
    public HistoryBaseline? History { get; init; }
    public AlarmBaseline? Alarms { get; init; }
    public ControlBaseline? Control { get; init; }
    public RecipeBaseline? Recipes { get; init; }
    public BatchBaseline? Batches { get; init; }
    public GatewayBaseline? Gateways { get; init; }
}

// ---- 各模块基线：接管前（尚未置 _primary、尚未产生业务写入）采集，用于和接管后的实际数据做差异核对 ----

public sealed record ConfigBaseline(int VersionCount, int? LatestVersionId, string? LatestVersionSha, long? LatestVersionTs, string? ConfigSha, long LastSyncTs);

public sealed record HistoryCursorBaseline(string File, string Table, long Cursor, long? LocalMaxRowId, string? TailHash, int TailRows, string? Error = null);

public sealed record HistoryLossRef(string Kind, long From, long To, string? Detail, long? Count);

public sealed record HistoryBaseline(
    long LastSyncTs,
    long RowsBehind,
    long? GapFromTs,
    Dictionary<string, long> Cursors,
    HistoryCursorBaseline[] CursorChecks,
    int LossWindows,
    long? LossOldestFrom,
    HistoryLossRef[] LossItems,
    long SpoolApproxCount,
    long SpoolBytes,
    long? SpoolFrom,
    long? SpoolTo);

public sealed record AlarmRef(int Id, bool Acked, long StartTs);

public sealed record AlarmBaseline(int ActiveCount, int ActiveUnacked, int ActiveAcked, AlarmRef[] Active, bool Truncated);

public sealed record ControlCommandRef(Guid Id, string State, int DeviceId, int TagId);

public sealed record ControlSequenceRef(int Id, string Name);

public sealed record ControlBaseline(
    int UnfinishedCount,
    ControlCommandRef[] Unfinished,
    int UnknownCount,
    ControlCommandRef[] Unknown,
    int RunningSequences,
    ControlSequenceRef[] RunningSequenceRuns,
    int InterruptedSequences,
    ControlSequenceRef[] InterruptedSequenceRuns,
    int UnreleasedMomentary);

public sealed record RecipeVersionRef(int RecipeId, string Name, int CurrentVersion, int? PublishedVersion);

public sealed record RecipeDownloadRef(int Id, string RecipeName, int Version, int Status);

public sealed record RecipeBaseline(
    int RecipeCount,
    int PublishedCount,
    string Digest,
    RecipeVersionRef[] Recipes,
    RecipeDownloadRef[] PendingDownloads);

public sealed record BatchRef(int Id, string BatchNumber, int Status, int Good, int Scrap, int Rework, int PendingInspection, bool ReviewResolved);

public sealed record BatchBaseline(
    int TotalCount,
    long GoodTotal,
    long ScrapTotal,
    long ReworkTotal,
    long PendingInspectionTotal,
    BatchRef[] TrackedBatches);

public sealed record GatewayRef(int Id, string Name);

public sealed record GatewayStreamRef(int GatewayId, Guid StreamId, long ReceivedThrough, long ProcessedThrough);

public sealed record GatewayBaseline(
    int GatewayCount,
    GatewayRef[] Gateways,
    GatewayStreamRef[] Streams,
    long InboxPending,
    long InboxDeadLettered);

/// <summary>一次接管的完整性核对任务与差异报告（持久化在 StateDir/takeover-integrity.json）。</summary>
public sealed record TakeoverIntegrityReport
{
    public string TakeoverId { get; init; } = "";
    public string NodeId { get; init; } = "";
    public long TakeoverTs { get; init; }
    public long CreatedTs { get; init; }
    public long? StartedTs { get; init; }
    public long? CompletedTs { get; init; }
    public string Status { get; init; } = TakeoverIntegrityKinds.Pending;
    public string? Error { get; init; }
    public int RunCount { get; init; }
    public TakeoverIntegrityBaseline? Baseline { get; init; }
    public TakeoverIntegrityGap? Gap { get; init; }
    public TakeoverIntegrityModule[] Modules { get; init; } = [];
    public TakeoverIntegrityDiff[] Diffs { get; init; } = [];
    public TakeoverIntegrityReview[] Reviews { get; init; } = [];
    public string? Summary { get; init; }
}

/// <summary>人工核实接口的返回结果分类。</summary>
public enum TakeoverIntegrityReviewOutcome
{
    Recorded = 0,
    NotFound = 1,
    ItemNotFound = 2,
    InvalidRequest = 3
}

/// <summary>主备状态目录定位：与 HaCoordinator 使用同一规则，保证多个日志/报告文件落在同一目录。</summary>
public static class HaPaths
{
    public static string ResolveStateDir(HaOptions options, Scada.Core.Options.ScadaSettings settings)
    {
        if (!string.IsNullOrWhiteSpace(options.StateDir)) return Path.GetFullPath(options.StateDir);
        var configPath = Path.GetFullPath(settings.ConfigDbPath);
        return Path.Combine(Path.GetDirectoryName(configPath) ?? ".", "ha");
    }
}