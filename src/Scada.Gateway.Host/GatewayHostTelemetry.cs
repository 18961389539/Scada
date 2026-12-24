using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Configuration;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Scada.Core.Observability;
using Scada.Core.Options;

namespace Scada.Gateway.Hosting;

internal static class GatewayHostTelemetry
{
    public static void AddGatewayTelemetry(this HostApplicationBuilder builder) =>
        AddGatewayTelemetry(builder.Services, builder.Configuration, builder.Environment);

    internal static void AddGatewayTelemetry(IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        var telemetry = configuration.GetSection("Scada:Telemetry").Get<TelemetryOptions>() ?? new TelemetryOptions();
        var enabled = configuration.GetValue<bool?>("Scada:Telemetry:Enabled")
            ?? configuration.GetValue<bool?>("Telemetry:Enabled")
            ?? telemetry.Enabled;
        if (!enabled) return;
        if (string.Equals(Environment.GetEnvironmentVariable("OTEL_SDK_DISABLED"), "true", StringComparison.OrdinalIgnoreCase)) return;

        // 与 Scada.Server 共用 Scada:Telemetry 配置；保留旧的 Telemetry:* 键，
        // 避免已部署网关升级后丢失原有导出配置。
        var configured = telemetry.Endpoint;
        if (string.IsNullOrWhiteSpace(configured)) configured = configuration["Telemetry:Endpoint"];
        var endpoint = string.IsNullOrWhiteSpace(configured)
            ? Environment.GetEnvironmentVariable("OTEL_EXPORTER_OTLP_ENDPOINT")
            : configured;
        Uri? otlp = Uri.TryCreate(endpoint, UriKind.Absolute, out var parsed) ? parsed : null;
        var serviceName = configuration["Scada:Telemetry:ServiceName"];
        if (string.IsNullOrWhiteSpace(serviceName)) serviceName = configuration["Telemetry:ServiceName"];
        if (string.IsNullOrWhiteSpace(serviceName))
            serviceName = Environment.GetEnvironmentVariable("OTEL_SERVICE_NAME") ?? "scada-gateway";
        var samplingRatio = configuration.GetValue<double?>("Scada:Telemetry:SamplingRatio")
            ?? configuration.GetValue<double?>("Telemetry:SamplingRatio")
            ?? 1d;

        services.AddOpenTelemetry()
            .ConfigureResource(resource => resource
                .AddService(serviceName)
                .AddAttributes(new Dictionary<string, object>
                {
                    ["deployment.environment"] = environment.EnvironmentName
                }))
            .WithTracing(tracing =>
            {
                tracing.SetSampler(new TraceContextPreservingSampler(Math.Clamp(samplingRatio, 0d, 1d)));
                tracing.AddHttpClientInstrumentation();
                tracing.AddSource(ScadaTelemetry.CollectorSourceName);
                tracing.AddSource(ScadaTelemetry.GatewaySourceName);
                if (otlp is not null) tracing.AddOtlpExporter(exporter => exporter.Endpoint = otlp);
            })
            .WithMetrics(metrics =>
            {
                metrics.AddMeter(ScadaTelemetry.MeterNames);
                if (otlp is not null) metrics.AddOtlpExporter(exporter => exporter.Endpoint = otlp);
            });
    }

    /// <summary>采样未命中的 span 仍保留 W3C TraceId，避免持久化关联号丢失。</summary>
    private sealed class TraceContextPreservingSampler(double ratio) : Sampler
    {
        private readonly TraceIdRatioBasedSampler _inner = new(ratio);

        public override SamplingResult ShouldSample(in SamplingParameters samplingParameters)
        {
            var result = _inner.ShouldSample(in samplingParameters);
            return result.Decision == SamplingDecision.Drop
                ? new SamplingResult(SamplingDecision.RecordOnly)
                : result;
        }
    }
}
