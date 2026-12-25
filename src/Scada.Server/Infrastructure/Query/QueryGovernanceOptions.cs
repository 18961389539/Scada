namespace Scada.Server.Infrastructure.Query;

public sealed class QueryGovernanceOptions
{
    public const string SectionName = "Scada:QueryGovernance";

    /// <summary>单响应体软上限：超过即写告警日志、累加 Prometheus/OTel 指标。</summary>
    public int ResponseSizeLimitBytes { get; set; } = 2 * 1024 * 1024;

    /// <summary>慢查询日志阈值（毫秒）。</summary>
    public int SlowQueryThresholdMs { get; set; } = 2000;

    /// <summary>同步导出的最大行数；超过时自动转入后台任务。</summary>
    public int SyncExportMaxRows { get; set; } = 5000;

    /// <summary>后台导出的硬上限（含 10 万条验收场景）。</summary>
    public int MaxExportRows { get; set; } = 100_000;

    /// <summary>后台导出结果保留分钟数。</summary>
    public int ExportRetentionMinutes { get; set; } = 30;

    /// <summary>后台导出单任务超时分钟数。</summary>
    public int ExportTimeoutMinutes { get; set; } = 15;

    /// <summary>后台导出每批读取行数，短事务、分片让出线程。</summary>
    public int ExportChunkSize { get; set; } = 500;
}
