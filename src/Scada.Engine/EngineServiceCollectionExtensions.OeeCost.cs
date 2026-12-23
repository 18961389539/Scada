using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Scada.Core.Options;
using Scada.Engine.OeeCost;

namespace Scada.Engine;

public static partial class EngineServiceCollectionExtensions
{
    private static IServiceCollection AddScadaOeeLossCost(this IServiceCollection services)
    {
        services.AddSingleton(sp =>
        {
            var settings = sp.GetRequiredService<IOptions<ScadaSettings>>().Value;
            var dir = Path.GetDirectoryName(settings.ConfigDbPath) ?? "data";
            return new OeeLossCostStore(Path.Combine(dir, "oee-loss-cost.json"));
        });
        services.AddSingleton<OeeLossCostService>();
        services.AddSingleton<OeeImprovementReportWorker>();
        return services;
    }
}