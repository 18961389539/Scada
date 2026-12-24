namespace Scada.Server.Services;

/// <summary>
/// 成本限制（评审项 09）：AI、脚本、历史查询与报表导出的统一资源预算与配额。
/// 配置节：<c>CostControl</c>（见 appsettings.json）。所有上限都在此处集中定义，
/// 避免"AI 一处上限、导出另一处上限、脚本再写一份"的漂移。
/// </summary>
public sealed class CostControlOptions
{
    public const string SectionName = "CostControl";

    // ── 并发上限 ──
    /// <summary>单站点（本进程）全部重型任务的总并发上限。</summary>
    public int SiteMaxConcurrent { get; set; } = 6;
    /// <summary>单用户（登录用户 / API 密钥 / 来源地址）同时运行的重型任务上限。</summary>
    public int UserMaxConcurrent { get; set; } = 2;
    /// <summary>预留给高优先级任务（High）的站点槽位数；普通/后台任务不能占用这部分的最后一个槽位。</summary>
    public int HighPriorityReservedSlots { get; set; } = 1;

    /// <summary>AI 查询分区并发上限（同步 /api/ai 与 AI 诊断任务共用）。</summary>
    public int AiMaxConcurrent { get; set; } = 2;
    /// <summary>历史查询分区并发上限（同步查询与后台历史作业共用；同时受 HistoryQuery:MaxConcurrent 约束）。</summary>
    public int HistoryMaxConcurrent { get; set; } = 2;
    /// <summary>导出分区并发上限（与 QueryBudget:ExportMaxConcurrent 取更小值）。</summary>
    public int ExportMaxConcurrent { get; set; } = 1;
    /// <summary>报表生成（后台）分区并发上限。</summary>
    public int ReportMaxConcurrent { get; set; } = 1;
    /// <summary>脚本执行分区并发上限（与 CSharpScripts:WorkerCount 取更小值）。</summary>
    public int ScriptMaxConcurrent { get; set; } = 2;
    /// <summary>MES/分析查询分区并发上限（与 QueryBudget:MesMaxConcurrent 取更小值）。</summary>
    public int AnalysisMaxConcurrent { get; set; } = 2;

    // ── 时间预算 ──
    public int AiTimeoutSeconds { get; set; } = 20;
    public int HistoryTimeoutSeconds { get; set; } = 30;
    public int ExportTimeoutSeconds { get; set; } = 120;
    /// <summary>后台历史作业单次执行时间上限（秒）。</summary>
    public int HistoryJobTimeoutSeconds { get; set; } = 120;
    /// <summary>后台历史作业并发工作数（同时受 History 分区、单用户与单站点并发上限约束）。</summary>
    public int HistoryJobWorkers { get; set; } = 1;

    // ── 输出大小上限 ──
    /// <summary>单次 AI 查询响应体（JSON 序列化后）的最大字节数，超出返回 413 ai_response_limit_exceeded。</summary>
    public long AiMaxResponseBytes { get; set; } = 2 * 1024 * 1024;
    /// <summary>后台历史作业结果 JSON 大小上限（字节）。</summary>
    public long HistoryJobMaxResultBytes { get; set; } = 16 * 1024 * 1024;
    /// <summary>单次查询允许返回的最大数据点数/行数总和。</summary>
    public int MaxResultRows { get; set; } = 200_000;

    // ── 查询时间范围 / 自动转后台 ──
    /// <summary>历史查询跨度超过该天数时自动转为后台作业（返回 202 + jobId）。</summary>
    public int HistoryBackgroundThresholdDays { get; set; } = 7;
    /// <summary>按分辨率估算的源数据行数超过该值也自动转为后台作业（0 表示仅按天数判断）。</summary>
    public long HistoryBackgroundThresholdRows { get; set; } = 500_000;

    // ── 报表导出内存 ──
    /// <summary>单次报表导出的最大数据行数。</summary>
    public int ExportMaxRows { get; set; } = 20_000;
    /// <summary>单次报表导出允许占用的估算内存上限（MB）。</summary>
    public int ExportMemoryBudgetMb { get; set; } = 128;
    /// <summary>每行（6 列单元格 + 样式）的估算内存字节数，用于导出前的内存预算判断。</summary>
    public long ExportBytesPerRowEstimate { get; set; } = 6 * 1024;

    // ── 任务预算与配额 ──
    /// <summary>单用户每日可准入的重型任务总数（按 UTC 日重置，落盘持久化）。</summary>
    public int UserDailyTaskQuota { get; set; } = 1000;
    /// <summary>单用户每日 AI 调用配额（包含在任务配额之内，额外单独统计）。</summary>
    public int UserDailyAiQuota { get; set; } = 5000;
    /// <summary>单用户同时排队（等待运行）的后台作业上限。</summary>
    public int UserMaxQueuedJobs { get; set; } = 4;
    /// <summary>全站同时排队（等待运行）的后台作业上限。</summary>
    public int MaxQueuedJobs { get; set; } = 32;

    /// <summary>拒绝时返回的 Retry-After 秒数。</summary>
    public int RetryAfterSeconds { get; set; } = 5;
    /// <summary>配额计数落盘文件；留空落到配置库同目录的 cost-control/quotas.json。</summary>
    public string QuotaStatePath { get; set; } = "";

    public int LaneLimit(CostLane lane) => lane switch
    {
        CostLane.Ai => Math.Clamp(AiMaxConcurrent, 1, 64),
        CostLane.History => Math.Clamp(HistoryMaxConcurrent, 1, 64),
        CostLane.Export => Math.Clamp(ExportMaxConcurrent, 1, 32),
        CostLane.Report => Math.Clamp(ReportMaxConcurrent, 1, 32),
        CostLane.Script => Math.Clamp(ScriptMaxConcurrent, 1, 64),
        CostLane.Analysis => Math.Clamp(AnalysisMaxConcurrent, 1, 64),
        _ => 1
    };

    public int NormalizedSiteLimit => Math.Clamp(SiteMaxConcurrent, 1, 128);
    public int NormalizedUserLimit => Math.Clamp(UserMaxConcurrent, 1, 64);
    public int NormalizedReservedSlots => Math.Clamp(HighPriorityReservedSlots, 0, Math.Max(0, NormalizedSiteLimit - 1));
}