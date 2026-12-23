using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Scada.Core.Options;
using Scada.Data;
using Scada.Engine.IncidentReplay;

namespace Scada.Engine;

public static partial class EngineServiceCollectionExtensions
{
    private static IServiceCollection AddScadaIncidentReplay(this IServiceCollection services)
    {
        services.TryAddSingleton(new IncidentOptions());
        services.AddSingleton(sp =>
        {
            var settings = sp.GetRequiredService<IOptions<ScadaSettings>>().Value;
            return new IncidentSnapshotStore(settings.HistoryRoot);
        });
        services.AddSingleton<IIncidentTagPeriodSource>(sp => new IncidentTagPeriodCatalog(
            sp.GetService<IDbContextFactory<ConfigDbContext>>(),
            sp.GetService<ILogger<IncidentTagPeriodCatalog>>()));
        services.AddSingleton<IncidentRecorder>();
        services.AddSingleton(sp =>
        {
            var settings = sp.GetRequiredService<IOptions<ScadaSettings>>().Value;
            return new IncidentTimelineService(
                sp.GetService<IDbContextFactory<ConfigDbContext>>(),
                sp.GetService<IDbContextFactory<RuntimeDbContext>>(),
                settings.SiteName);
        });
        services.AddSingleton(sp => new IncidentReplayService(
            sp.GetRequiredService<IncidentSnapshotStore>(),
            sp.GetRequiredService<IncidentOptions>()));
        services.AddSingleton(sp =>
        {
            var settings = sp.GetRequiredService<IOptions<ScadaSettings>>().Value;
            return new IncidentExportService(
                sp.GetRequiredService<IncidentSnapshotStore>(),
                sp.GetRequiredService<IncidentReplayService>(),
                settings.HistoryRoot);
        });
        services.AddSingleton<IncidentTriggerService>();
        return services;
    }
}
