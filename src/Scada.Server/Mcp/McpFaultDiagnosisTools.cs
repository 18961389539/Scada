using System.ComponentModel;
using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Server;
using Scada.Core.Entities;
using Scada.Core.Security;
using Scada.Data;
using Scada.Server.Ai;
using Scada.Server.External;

namespace Scada.Server.Mcp;

/// <summary>
/// 设备故障诊断助手 MCP 工具（评审项 23）。全部只读：不调用任何控制/写入工具，不修改 PLC。
/// 每个工具返回 AiFaultDiagnosisReport 固定六段结构；数据不足时显式返回 canDetermine=false 与“无法判断”。
/// 使用 API 密钥调用时沿袭密钥的读取范围与区域限制；区域配置损坏/为空按无授权拒绝，绝不提升为全厂权限。
/// </summary>
[McpServerToolType]
public sealed class McpFaultDiagnosisTools(
    AccessModelProvider accessModels,
    IServiceProvider services,
    McpQueryBudget queryBudget)
{
    private static string? Ms(long? value) => value?.ToString(CultureInfo.InvariantCulture);

    private async Task<AccessContext> ResolveAccessAsync(ExternalApiScope required, CancellationToken ct)
    {
        var http = services.GetService<IHttpContextAccessor>()?.HttpContext;
        McpCallerIdentity? caller = null;
        if (http?.Items.TryGetValue(McpCallerIdentity.ItemKey, out var item) == true) caller = item as McpCallerIdentity;
        var model = await accessModels.GetAsync(ct);

        // 未携带 API 密钥的受信 LAN 调用沿用既有 MCP 只读模型（与 McpQueryTools/McpAnalysisTools 一致）。
        if (caller is null || !caller.Authenticated)
            return new AccessContext(null, [new AccessGrant(Permission.View, null)], model);

        if (!ExternalApiKeyService.HasScope(caller.ExternalScopes, required))
            throw new McpToolException(McpErrorCodes.Forbidden,
                $"API key lacks required read scope for this diagnosis tool: {required}.");
        if (caller.AreaIds is { Length: 0 })
            throw new McpToolException(McpErrorCodes.Forbidden,
                "API key has no authorized areas (area restriction is empty or invalid); diagnosis access denied.");

        AccessGrant[] grants = caller.AreaIds is null
            ? [new AccessGrant(Permission.View, null)]
            : caller.AreaIds.Select(a => new AccessGrant(Permission.View, a)).ToArray();
        return new AccessContext(null, grants, model);
    }

    private static AiFaultDiagnosisReport Unwrap(AiFaultDiagnosisResult result) => result.Report ?? throw new McpToolException(
        result.Status switch
        {
            400 => McpErrorCodes.InvalidArgument,
            403 => McpErrorCodes.Forbidden,
            404 => McpErrorCodes.NotFound,
            _ => McpErrorCodes.Internal
        }, result.Error ?? "诊断失败");

    private Task<AiFaultDiagnosisReport> RunAsync(AiFaultDiagnosisRequest request, ExternalApiScope required, CancellationToken ct) =>
        queryBudget.RunAsync(async innerCt =>
        {
            var access = await ResolveAccessAsync(required, innerCt);
            return Unwrap(await AiFaultDiagnosis.RunAsync(request, access, services, innerCt));
        }, ct);

    [McpServerTool(Name = "diagnose_downtime", ReadOnly = true, Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Read-only downtime diagnosis (停机分析): why a station/line stopped frequently in [from,to) (epoch ms) or date yyyy-MM-dd. Default window: today 00:00 to now. Returns the fixed six-section structure: findings, evidence (every number has raw DowntimeEvent references), possibleCauses ranked by recorded reason count/duration, confirmations, checkSteps, dataSourcesAndTimeRange. Insufficient data yields canDetermine=false. Never writes to PLC.")]
    public Task<AiFaultDiagnosisReport> DiagnoseDowntime(CancellationToken cancellationToken,
        int? lineId = null, int? areaId = null, string? lineKeyword = null, long? from = null, long? to = null,
        string? date = null, int top = 5)
        => RunAsync(new AiFaultDiagnosisRequest(AiFaultDiagnosisKinds.Downtime, null, lineId, areaId, lineKeyword, Ms(from), Ms(to), date, Top: top),
            ExternalApiScope.ReadHistory, cancellationToken);

    [McpServerTool(Name = "diagnose_output", ReadOnly = true, Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Read-only output comparison diagnosis (产量分析): compares a shift/period (shift+date or from/to) against a baseline (compareShift+date or compareFrom/compareTo) using official OEE KPIs per line. Explains the good-count gap by downtime, run time, planned time and reject/scrap with ideal-cycle impact ranking. Fixed six-section structure with evidence, raw records and explicit insufficient-data verdict. Never writes to PLC.")]
    public Task<AiFaultDiagnosisReport> DiagnoseOutput(CancellationToken cancellationToken,
        int? lineId = null, int? areaId = null, string? lineKeyword = null,
        long? from = null, long? to = null, long? compareFrom = null, long? compareTo = null,
        string? date = null, string? shift = null, string? compareShift = null, int? shiftId = null, int? compareShiftId = null,
        int top = 5)
        => RunAsync(new AiFaultDiagnosisRequest(AiFaultDiagnosisKinds.Output, null, lineId, areaId, lineKeyword,
                Ms(from), Ms(to), date, shift, compareShift, shiftId, compareShiftId, Ms(compareFrom), Ms(compareTo), Top: top),
            ExternalApiScope.ReadHistory, cancellationToken);

    [McpServerTool(Name = "diagnose_alarms", ReadOnly = true, Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Read-only alarm frequency analysis (报警分析): most frequent fault/alarm in [from,to) (epoch ms) or date yyyy-MM-dd; default last 7 days. Simulated/drill alarms are excluded from ranking; suppressed/shelved/chattering counts are reported. Fixed six-section structure with raw AlarmEvent references; rule Cause/Action is labelled unverified. Never writes to PLC.")]
    public Task<AiFaultDiagnosisReport> DiagnoseAlarms(CancellationToken cancellationToken,
        int? areaId = null, int? deviceId = null, long? from = null, long? to = null, string? date = null, int top = 10)
        => RunAsync(new AiFaultDiagnosisRequest(AiFaultDiagnosisKinds.Alarm, null, null, areaId, null, Ms(from), Ms(to), date,
                DeviceId: deviceId, Top: top),
            ExternalApiScope.ReadAlarms, cancellationToken);

    [McpServerTool(Name = "diagnose_device_communication", ReadOnly = true, Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Read-only communication quality diagnosis (设备分析): ranks enabled visible devices from the current collector status snapshot using a deterministic score (offline 10000 + commFailures*10 + timeouts*5 + reconnects*2 + latency penalty 0..100 + error 5). Returns the worst device and ranked score contributors as possible causes, with raw status fields and confirmations. Never writes to PLC.")]
    public Task<AiFaultDiagnosisReport> DiagnoseDeviceCommunication(CancellationToken cancellationToken,
        int? areaId = null, int? deviceId = null, int top = 5)
        => RunAsync(new AiFaultDiagnosisRequest(AiFaultDiagnosisKinds.Device, null, AreaId: areaId, DeviceId: deviceId, Top: top),
            ExternalApiScope.ReadTags, cancellationToken);

    [McpServerTool(Name = "diagnose_parameter_correlation", ReadOnly = true, Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Read-only parameter correlation analysis (参数分析): computes Pearson correlation between per-bucket NG rate (non-Passed quality inspections) and per-bucket mean of Good non-simulated history for 1-10 numeric tags (tagIds) over [from,to) (max 31 days), default 7 days, bucketMinutes 5..1440 (default 60, max 400 buckets). Requires at least 6 paired buckets; otherwise returns canDetermine=false. Correlation is not causation. Never writes to PLC.")]
    public Task<AiFaultDiagnosisReport> DiagnoseParameterCorrelation(CancellationToken cancellationToken,
        int[]? tagIds = null, int? deviceId = null, int? areaId = null, long? from = null, long? to = null,
        string? date = null, int bucketMinutes = 60, int top = 5)
        => RunAsync(new AiFaultDiagnosisRequest(AiFaultDiagnosisKinds.Parameter, null, AreaId: areaId, From: Ms(from), To: Ms(to),
                Date: date, DeviceId: deviceId, TagIds: tagIds, Top: top, BucketMinutes: bucketMinutes),
            ExternalApiScope.ReadHistory, cancellationToken);

    [McpServerTool(Name = "suggest_maintenance", ReadOnly = true, Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Read-only maintenance suggestion (维护建议): finds production lines (confirmed Fault downtime events) and devices (non-simulated alarm events) whose fault frequency rose in [from,to) versus the previous equal-length window (or explicit compareFrom/compareTo), default last 7 days vs previous 7 days. Fixed six-section structure with evidence, ranked causes, confirmations and check steps. Never writes to PLC.")]
    public Task<AiFaultDiagnosisReport> SuggestMaintenance(CancellationToken cancellationToken,
        int? areaId = null, int? lineId = null, string? lineKeyword = null,
        long? from = null, long? to = null, long? compareFrom = null, long? compareTo = null, int top = 5)
        => RunAsync(new AiFaultDiagnosisRequest(AiFaultDiagnosisKinds.Maintenance, null, lineId, areaId, lineKeyword,
                Ms(from), Ms(to), CompareFrom: Ms(compareFrom), CompareTo: Ms(compareTo), Top: top),
            ExternalApiScope.ReadHistory, cancellationToken);

    [McpServerTool(Name = "generate_daily_report", ReadOnly = true, Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Read-only daily production & exception report (自动日报): for date yyyy-MM-dd or [from,to) (default yesterday local day), aggregates official OEE output/time per visible line, confirmed/unconfirmed downtime, non-simulated alarms and quality NG rate. Fixed six-section structure; every number cites raw records; missing production data yields canDetermine=false and an explicit cannot-determine statement. Never writes to PLC.")]
    public Task<AiFaultDiagnosisReport> GenerateDailyReport(CancellationToken cancellationToken,
        string? date = null, long? from = null, long? to = null, int? areaId = null)
        => RunAsync(new AiFaultDiagnosisRequest(AiFaultDiagnosisKinds.DailyReport, null, AreaId: areaId, From: Ms(from), To: Ms(to), Date: date),
            ExternalApiScope.ReadHistory | ExternalApiScope.ReadAlarms, cancellationToken);

    [McpServerTool(Name = "ask_fault_diagnosis", ReadOnly = true, Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Read-only natural-language entry for the equipment fault diagnosis assistant. Deterministic routing for questions like 为什么今天3号工站频繁停机？ / 为什么夜班比白班少生产200件？ / 最近一周出现最多的故障是什么？ / 哪台设备通信质量最差？ / 不良率变化与哪些参数有关？ / 哪些设备的故障频率正在上升？ / 生成昨天的生产和异常报告. Returns the same fixed six-section diagnosis report. Never writes to PLC.")]
    public Task<AiFaultDiagnosisReport> AskFaultDiagnosis(string question, CancellationToken cancellationToken)
        => queryBudget.RunAsync(async innerCt =>
        {
            var access = await ResolveAccessAsync(ExternalApiScope.ReadHistory | ExternalApiScope.ReadAlarms | ExternalApiScope.ReadTags, innerCt);
            return Unwrap(await AiFaultDiagnosis.AskAsync(question, access, services, innerCt));
        }, cancellationToken);
}