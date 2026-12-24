using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Scada.Server.Startup;

/// <summary>服务端 OpenTelemetry 接线的公共入口，供宿主与部署诊断测试复用。</summary>
public static class ScadaTelemetryRegistration
{
    public static void AddScadaTelemetry(IServiceCollection services, IConfiguration configuration, IHostEnvironment environment) =>
        ScadaResilience.AddTelemetry(services, configuration, environment);
}
