using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Scada.Core.Options;
using Scada.Engine.ActionTiming;

namespace Scada.Engine;

public static partial class EngineServiceCollectionExtensions
{
    private static IServiceCollection AddScadaActionTiming(this IServiceCollection services)
    {
        services.TryAddSingleton(new ActionTimingOptions());
        services.TryAddSingleton(new ActionPredictionOptions());
        services.AddSingleton(sp =>
        {
            var options = sp.GetRequiredService<ActionTimingOptions>();
            var settings = sp.GetRequiredService<IOptions<ScadaSettings>>().Value;
            var path = string.IsNullOrWhiteSpace(options.ConfigPath)
                ? Path.Combine(Path.GetDirectoryName(settings.ConfigDbPath) ?? "data", "action-timing.json")
                : options.ConfigPath;
            return new ActionTimingConfigStore(path);
        });
        services.AddSingleton(sp =>
        {
            var options = sp.GetRequiredService<ActionTimingOptions>();
            var settings = sp.GetRequiredService<IOptions<ScadaSettings>>().Value;
            var basePath = string.IsNullOrWhiteSpace(options.ConfigPath)
                ? Path.GetDirectoryName(settings.ConfigDbPath) ?? "data"
                : Path.GetDirectoryName(options.ConfigPath) ?? "data";
            return new ActionBaselineService(
                Path.Combine(basePath, "action-baselines.json"),
                sp.GetRequiredService<ActionPredictionOptions>());
        });
        services.AddSingleton<ActionTimingRecorder>();
        services.AddSingleton<ActionTimingService>();
        services.AddSingleton<ActionDegradationService>();
        services.AddSingleton<ActionPredictionService>();
        return services;
    }
}