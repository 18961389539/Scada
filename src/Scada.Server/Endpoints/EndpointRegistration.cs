using Microsoft.AspNetCore.Http.Timeouts;
using Scada.Core.Options;
using Scada.Server.Ai;
using Scada.Server.Auth;
using Scada.Server.Desktop;
using Scada.Server.External.Rest;
using Scada.Server.Health;
using Scada.Server.Licensing;

namespace Scada.Server.Endpoints;

// 端点注册清单：集中在一处，便于核对"每个领域都挂上了"，也让 Program.cs 只剩管道与启动逻辑。
// 顺序不影响路由匹配（最小 API 按模板与方法的特异性选择），保持原来的书写顺序便于对照。
public static class EndpointRegistration
{
    public static void MapScadaEndpoints(this IEndpointRouteBuilder app, bool externalApiEnabled, ScadaSettings settings)
    {
        // 所有接口共享审计补投过滤器：端点自己开事务时，提交后、响应写出前补一次发件箱投递。
        var root = app.MapGroup("").AddEndpointFilter<Auth.AuditFlushFilter>();

        root.MapLicenseEndpoints();
        root.MapAuthEndpoints();
        root.MapDeviceEndpoints();
        root.MapProtocolCatalogEndpoints();
        root.MapIec61850SclEndpoints();
        root.MapChannelEndpoints();
        root.MapSimulationEndpoints();
        root.MapAssetEndpoints();
        root.MapSpcEndpoints();
        root.MapQualityEndpoints();
        root.MapGatewayEndpoints();
        root.MapGatewayCertificateEndpoints();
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
            root.MapOpenApi("/openapi/v1.json").AllowAnonymous();
            // AI 只读契约单独一份文档，方便直接把工具定义喂给模型。
            root.MapOpenApi("/openapi/ai.json").AllowAnonymous();
        }

        root.MapHealthEndpoints(settings);
        root.MapConsistencyEndpoints();
        root.MapSystemHealthOverviewEndpoints();
        root.MapMetricsEndpoints();
        root.MapMaintenanceEndpoints();
        Ha.HaEndpoints.MapHaEndpoints(root);
        // WebSocket 长连接：不能被默认读超时切断，否则实时推送每 30 秒断一次再重连。
        app.MapHub<Hubs.RealtimeHub>("/hubs/realtime").DisableRequestTimeout().MarkConfigurationWrite();
    }
}
