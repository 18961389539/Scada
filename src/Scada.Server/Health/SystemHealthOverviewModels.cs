namespace Scada.Server.Health;

// 统一运行健康中心的对外契约。字段名刻意与前端手写类型及 OpenAPI 生成物保持一致（camelCase）。
// 所有时间均为 Unix 毫秒（UTC）；每个模块单独携带采样时间，聚合结果另有生成时间。

public static class SystemHealthStatuses
{
    public const string Ok = "ok";
    public const string Warning = "warning";
    public const string Error = "error";
    public const string Timeout = "timeout";
}

public static class SystemHealthMetricKinds
{
    public const string Number = "number";
    public const string Percent = "percent";
    public const string Bytes = "bytes";
    public const string Seconds = "seconds";
    public const string Milliseconds = "milliseconds";
    public const string Timestamp = "timestamp";
    public const string Ratio = "ratio";
    public const string Text = "text";
}

public static class SystemHealthSeverities
{
    public const string Warning = "warning";
    public const string Error = "error";
}

public sealed record SystemHealthMetric(
    string Key,
    string Kind,
    double? Value = null,
    double? SecondaryValue = null,
    string? Text = null,
    string? Level = null);

public sealed record SystemHealthIssue(
    string Code,
    string Module,
    string Severity,
    string Title,
    string Cause,
    string Impact,
    string Suggestion,
    string DetailPath,
    long DetectedAt,
    string? DiagnosticDetail = null);

public sealed record SystemHealthModule(
    string Module,
    string Status,
    long SampledAt,
    long DurationMs,
    bool TimedOut,
    string DetailPath,
    IReadOnlyList<SystemHealthMetric> Metrics,
    IReadOnlyList<SystemHealthIssue> Issues);

public sealed record SystemHealthOverview(
    string Status,
    long GeneratedAt,
    int RefreshIntervalSeconds,
    int ModuleTimeoutMs,
    bool Redacted,
    string ViewerScope,
    IReadOnlyList<SystemHealthModule> Modules,
    IReadOnlyList<SystemHealthIssue> Issues);

public sealed record SystemHealthReport(
    int ReportVersion,
    long ExportedAt,
    bool Redacted,
    string ViewerScope,
    int RefreshIntervalSeconds,
    int ModuleTimeoutMs,
    SystemHealthOverview Overview);