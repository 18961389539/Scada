using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Interfaces;
using Scada.Engine.Control;
using Scada.Core.Acquisition;
using Scada.Engine.Acquisition;
using Scada.Engine.Traceability;
using Scada.Data;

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
        services.AddSingleton<ControlCommandStore>();
        services.AddSingleton(sp => new ControlExecutionGuard(
            sp.GetRequiredService<IConfigSnapshot>(),
            sp.GetRequiredService<IRealtimeCache>(),
            sp.GetRequiredService<IDbContextFactory<ConfigDbContext>>(),
            sp.GetRequiredService<IDbContextFactory<RuntimeDbContext>>(),
            sp.GetRequiredService<ControlConditionValidator>(),
            sp.GetService<INodeRole>(),
            // 延迟解析采集器，避免 ControlCommandService→协调器→LocalCommandLedger→守卫 的构造环。
            () => sp.GetService<ICollectorControl>()?.GetStatuses() ?? [],
            sp.GetService<TimeProvider>()));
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
