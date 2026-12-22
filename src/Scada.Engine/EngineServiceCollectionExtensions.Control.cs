using Microsoft.Extensions.DependencyInjection;
using Scada.Engine.Control;
using Scada.Core.Acquisition;
using Scada.Engine.Acquisition;
using Scada.Engine.Traceability;

namespace Scada.Engine;

public static partial class EngineServiceCollectionExtensions
{
    private static IServiceCollection AddScadaControl(this IServiceCollection services)
    {
        services.AddSingleton<ControlConfirmationStore>();
        services.AddSingleton<BatchConfirmationStore>();
        services.AddSingleton<ControlConditionValidator>();
        services.AddSingleton<ControlAuditOutbox>();
        services.AddSingleton<ControlAuditService>();
        services.AddSingleton<ControlAuditRecoveryService>();
        services.AddSingleton<ControlCommandService>();
        services.AddSingleton<MomentaryControlService>();
        services.AddSingleton<RecipeService>();
        services.AddSingleton<TraceabilityService>();
        services.AddSingleton<TraceabilityHistoryService>();
        services.AddSingleton<TraceabilityProductOverviewService>();
        services.AddSingleton<TraceabilityScannerHost>();
        services.AddSingleton<ControlWorkflowService>();
        services.AddSingleton<ProductionBatchService>();
        services.AddSingleton<DeviceAcquisitionPathService>();
        services.AddSingleton<IDeviceAcquisitionPaths>(sp => sp.GetRequiredService<DeviceAcquisitionPathService>());
        // 采集负载预测按当前生效采集路径聚合，供诊断面板与运行健康检查查询。
        services.AddSingleton<AcquisitionLoadForecastService>();
        return services;
    }
}
