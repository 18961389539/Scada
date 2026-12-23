using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Scada.Core.Options;
using Scada.Engine.LineTakt;

namespace Scada.Engine;

public static partial class EngineServiceCollectionExtensions
{
    private static IServiceCollection AddScadaLineTakt(this IServiceCollection services)
    {
        services.TryAddSingleton(sp =>
        {
            var settings = sp.GetRequiredService<IOptions<ScadaSettings>>().Value;
            // 周期分析（班次/日/月）默认沿用工厂 OEE 的班次时区；为空时由分析逻辑回退系统本地时区。
            return new LineTaktOptions { TimeZoneId = settings.ShiftTimeZone };
        });
        services.AddSingleton(sp =>
        {
            var options = sp.GetRequiredService<LineTaktOptions>();
            var settings = sp.GetRequiredService<IOptions<ScadaSettings>>().Value;
            var path = string.IsNullOrWhiteSpace(options.ConfigPath)
                ? Path.Combine(Path.GetDirectoryName(settings.ConfigDbPath) ?? "data", "line-takt.json")
                : options.ConfigPath;
            return new LineTaktConfigStore(path);
        });
        services.AddSingleton<LineTaktService>();
        return services;
    }
}
