using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Scada.Core.Observability;
using Scada.Gateway.Hosting;

namespace Scada.Gateway.Tests;

public sealed class GatewayHostTelemetryTests
{
    [Fact]
    public void RegistersGatewayInstrumentationAndScopedOptions()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Scada:Telemetry:Enabled"] = "true",
                ["Scada:Telemetry:Endpoint"] = "",
                ["Scada:Telemetry:ServiceName"] = "scada-gateway-test",
                ["Scada:Telemetry:SamplingRatio"] = "1",
            })
            .Build();
        var services = new ServiceCollection();

        GatewayHostTelemetry.AddGatewayTelemetry(services, configuration, new TestEnvironment());
        using var provider = services.BuildServiceProvider();

        _ = provider.GetRequiredService<TracerProvider>();
        _ = provider.GetRequiredService<MeterProvider>();
        using var activity = ScadaTelemetry.Gateway.StartActivity("gateway.telemetry.test");
        Assert.NotNull(activity);
        Assert.Equal("gateway.telemetry.test", activity!.OperationName);
        using var collector = ScadaTelemetry.Collector.StartActivity("collector.telemetry.test");
        Assert.NotNull(collector);
    }

    [Theory]
    [InlineData("Scada:Telemetry:Enabled")]
    [InlineData("Telemetry:Enabled")]
    public void DisabledTelemetryDoesNotRegisterProviders(string key)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [key] = "false" })
            .Build();
        var services = new ServiceCollection();

        GatewayHostTelemetry.AddGatewayTelemetry(services, configuration, new TestEnvironment());

        Assert.DoesNotContain(services, x => x.ServiceType == typeof(TracerProvider) || x.ServiceType == typeof(MeterProvider));
    }

    private sealed class TestEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Test";
        public string ApplicationName { get; set; } = "Scada.Gateway.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
