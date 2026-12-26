using Microsoft.AspNetCore.Http.Timeouts;
using Scada.Core.Options;
using Scada.Server.Ai;
using Scada.Server.Assets;
using Scada.Server.Auth;
using Scada.Server.Control;
using Scada.Server.Desktop;
using Scada.Server.Devices;
using Scada.Server.External.Rest;
using Scada.Server.Health;
using Scada.Server.Hmi;
using Scada.Server.Infrastructure.Query;
using Scada.Server.Licensing;
using Scada.Server.Oee;
using Scada.Server.Quality;
using Scada.Server.Recipes;
using Scada.Server.Screens;
using Scada.Server.Semantics;
using Scada.Server.Traceability;

namespace Scada.Server.Endpoints;

// 端点注册清单：集中在一处，便于核对"每个领域都挂上了"，也让 Program.cs 只剩管道与启动逻辑。
// 顺序不影响路由匹配（最小 API 按模板与方法的特异性选择），保持原来的书写顺序便于对照。
public static class EndpointRegistration
{
    public static void MapScadaEndpoints(this IEndpointRouteBuilder app, bool externalApiEnabled, ScadaSettings settings)
    {
        // 所有接口共享审计补投过滤器：端点自己开事务时，提交后、响应写出前补一次发件箱投递。
        var root = app.MapGroup("")
            .AddEndpointFilter<Auth.AuditFlushFilter>()
            .AddEndpointFilter<ApiCompatibilityFilter>();

        root.MapLicenseEndpoints();
        root.MapAuthEndpoints();
        root.MapDeviceEndpoints();
        root.MapProtocolCatalogEndpoints();
        root.MapIec61850SclEndpoints();
        root.MapChannelEndpoints();
        root.MapSimulationEndpoints();
        root.MapAssetEndpoints();
        root.MapSpcEndpoints();
        root.MapBusinessSemanticsEndpoints();
        root.MapQualityEndpoints();
        root.MapGatewayEndpoints();
        root.MapGatewayCertificateEndpoints();
        root.MapGatewayGovernanceEndpoints();
        root.MapCollectorDiagnosticEndpoints();
        root.MapDeviceStateEndpoints();
        root.MapStateMachineEndpoints();
        root.MapOpcEndpoints();
        root.MapTagEndpoints();
        root.MapTagDiagnosticsEndpoints();
        root.MapCalculatedTagEndpoints();
        root.MapCalcJobEndpoints();
        root.MapCalculationInsightEndpoints();
        root.MapSerialProfileEndpoints();
        root.MapReportTemplateEndpoints();
        root.MapProjectEndpoints();
        root.MapIndustryPackEndpoints();
        root.MapProjectCloneEndpoints();
        root.MapProjectSyncEndpoints();
        root.MapProjectLocalizationEndpoints();
        root.MapAlarmRuleEndpoints();
        root.MapRealtimeEndpoints();
        root.MapHistoryEndpoints();
        root.MapIncidentReplayEndpoints();
        root.MapReplayEndpoints();
        root.MapActionTimingEndpoints();
        root.MapActionDegradationEndpoints();
        root.MapLineTaktEndpoints();
        root.MapAlarmEndpoints();
        root.MapHandoverEndpoints();
        root.MapProjectAcceptanceEndpoints();
        root.MapProjectAcceptanceCaseEndpoints();
        root.MapDeliveryChecklistEndpoints();
        root.MapCommissioningEndpoints();
        root.MapDeliveryManualEndpoints();
        root.MapAlarmAnalyticsEndpoints();
        root.MapAlarmFloodEndpoints();
        root.MapAnnunciatorEndpoints();
        root.MapOeeEndpoints();
        root.MapOeeLossCostEndpoints();
        root.MapAlarmShelveEndpoints();
        root.MapNotificationEndpoints();
        root.MapCommandEndpoints();
        root.MapControlEndpoints();
        root.MapProcessUnitEndpoints();
        root.MapRecipeEndpoints();
        root.MapProductionBatchEndpoints();
        root.MapTraceabilityEndpoints();
        root.MapReportEndpoints();
        root.MapLogEndpoints();
        root.MapAuditReplayEndpoints();
        root.MapAuditDeadLetterEndpoints();
        root.MapCostControlEndpoints();
        root.MapUserEndpoints();
        root.MapAccessEndpoints();
        root.MapSecurityEndpoints();
        root.MapScreenEndpoints();
        root.MapHmiLibraryEndpoints();
        root.MapHmiComponentEndpoints();
        root.MapHmiLayoutEndpoints();
        root.MapKioskPlaylistEndpoints();
        root.MapDesktopClientEndpoints();

        // 客户端策略：前端据此在手机上隐藏/禁用控制入口（服务端中间件仍会强制拒绝）。
        root.MapGet("/api/client-policy", (HttpContext http, Microsoft.Extensions.Options.IOptionsMonitor<MobileOptions> mobile) =>
            Results.Ok(new { mobileControl = mobile.CurrentValue.Permits(http.User) })).RequireAuthorization();

        root.MapObjectTemplateEndpoints();
        root.MapExternalRestEndpoints();
        root.MapExternalAdminEndpoints();
        root.MapAiEndpoints();
        root.MapDiagnosisCaseEndpoints();
        root.MapDiagnosisJobEndpoints();
        root.MapBusinessScenarioEndpoints();
        root.MapProjectGenerationEndpoints();
        if (externalApiEnabled)
        {
            // 以 {documentName} 路由参数选择文档：v1（全量）、ai（只读工具）与 external-v1（仅 /api/v1）。
            root.MapOpenApi("/openapi/{documentName}.json").AllowAnonymous();
        }
        else
        {
            // 关闭外部 REST 时不暴露文档地址；显式 404，避免落入认证回退返回 401。
            root.Map("/openapi/external-v1.json", () => Results.NotFound()).AllowAnonymous();
        }

        root.MapHealthEndpoints(settings);
        root.MapConsistencyEndpoints();
        root.MapSystemHealthOverviewEndpoints();
        root.MapSystemEndpoints();
        root.MapMetricsEndpoints();
        root.MapExportEndpoints();
        root.MapMaintenanceEndpoints();
        Ha.HaEndpoints.MapHaEndpoints(root);
        // WebSocket 长连接：不能被默认读超时切断，否则实时推送每 30 秒断一次再重连。
        app.MapHub<Hubs.RealtimeHub>("/hubs/realtime").DisableRequestTimeout().MarkConfigurationWrite();
    }
}
