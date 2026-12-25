using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Scada.Core.Observability;
using Scada.Core.Security;
using Scada.Server.Logging;
using Scada.Server.Middleware;
using Scada.Server.Startup;
using Serilog.Core;
using Serilog.Events;
using Serilog.Parsing;

namespace Scada.Server.Tests;

public sealed class TelemetryTests
{
    [Fact]
    public void AddTelemetry_RegistersAllInstrumentationWithoutExporter()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Scada:Telemetry:Enabled"] = "true",
                ["Scada:Telemetry:Endpoint"] = "",
                ["Scada:Telemetry:ServiceName"] = "test-scada",
            })
            .Build();
        var services = new ServiceCollection();
        ScadaTelemetryRegistration.AddScadaTelemetry(services, configuration, new TestEnvironment());
        using var provider = services.BuildServiceProvider();

        _ = provider.GetRequiredService<TracerProvider>();
        _ = provider.GetRequiredService<MeterProvider>();
        Assert.True(ScadaTelemetry.Collector.HasListeners());
        Assert.True(ScadaTelemetry.History.HasListeners());
        Assert.True(ScadaTelemetry.Gateway.HasListeners());
        Assert.True(ScadaTelemetry.Script.HasListeners());
        Assert.True(ScadaTelemetry.Engine.HasListeners());
        using var activity = ScadaTelemetry.Collector.StartActivity("test");
        Assert.NotNull(activity);
    }

    [Fact]
    public void SamplingDropStillKeepsTraceContextForLogCorrelation()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Scada:Telemetry:Enabled"] = "true",
                ["Scada:Telemetry:Endpoint"] = "",
                ["Scada:Telemetry:SamplingRatio"] = "0",
            })
            .Build();
        var services = new ServiceCollection();
        ScadaResilience.AddTelemetry(services, configuration, new TestEnvironment());
        using var provider = services.BuildServiceProvider();
        _ = provider.GetRequiredService<TracerProvider>();
        using var parent = new Activity("request");
        parent.SetIdFormat(ActivityIdFormat.W3C);
        parent.Start();

        using var child = ScadaTelemetry.Collector.StartActivity("sampled-out");

        Assert.NotNull(child);
        Assert.Equal(parent.TraceId, child!.TraceId);
        Assert.Equal(Scada.Core.Security.CorrelationContext.CurrentTraceId, parent.TraceId.ToHexString());
    }

    [Fact]
    public async Task CorrelationMiddleware_FallsBackToCurrentTraceId()
    {
        using var activity = new Activity("control-request");
        activity.SetIdFormat(ActivityIdFormat.W3C);
        activity.Start();
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Post;
        context.Request.Path = "/api/commands";
        string? seen = null;
        var middleware = new CorrelationMiddleware(_ =>
        {
            seen = CorrelationContext.Current;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context);

        var expected = activity.TraceId.ToHexString();
        Assert.Equal(expected, seen);
        Assert.Equal(expected, context.Response.Headers[CorrelationContext.HeaderName].ToString());
    }

    [Fact]
    public void ActivityLogEnricher_WritesTraceIdAndSpanIdToSerilogEvents()
    {
        using var activity = new Activity("log-request");
        activity.SetIdFormat(ActivityIdFormat.W3C);
        activity.Start();
        var logEvent = new LogEvent(DateTimeOffset.UtcNow, LogEventLevel.Information, null, new MessageTemplate([]), []);

        new ActivityLogEnricher().Enrich(logEvent, new PropertyFactory());

        Assert.Equal(activity.TraceId.ToHexString(), Assert.IsType<ScalarValue>(logEvent.Properties["TraceId"]).Value);
        Assert.Equal(activity.SpanId.ToHexString(), Assert.IsType<ScalarValue>(logEvent.Properties["SpanId"]).Value);
    }

    [Fact]
    public void ActivityLogEnricher_UsesTheSameRequestTraceIdAsTheErrorResponse()
    {
        var traceId = ActivityTraceId.CreateRandom().ToHexString();
        var logEvent = new LogEvent(DateTimeOffset.UtcNow, LogEventLevel.Warning, null, new MessageTemplate([]), []);
        var previous = Activity.Current;
        Activity.Current = null;
        try
        {
            using var scope = RequestTrace.Begin(traceId);
            new ActivityLogEnricher().Enrich(logEvent, new PropertyFactory());
        }
        finally
        {
            Activity.Current = previous;
        }

        Assert.Equal(traceId, Assert.IsType<ScalarValue>(logEvent.Properties["TraceId"]).Value);
    }

    [Fact]
    public async Task AspNetCoreRequestsReceiveW3cTraceAndHttpClientCallsAreInstrumented()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Scada:Telemetry:Enabled"] = "true",
                ["Scada:Telemetry:Endpoint"] = "",
                ["Scada:Telemetry:SamplingRatio"] = "1",
            })
            .Build();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        ScadaResilience.AddTelemetry(builder.Services, configuration, builder.Environment);
        var app = builder.Build();
        app.MapGet("/trace-probe", () => Activity.Current?.TraceId.ToHexString() ?? "-");
        await app.StartAsync();
        try
        {
            using var client = app.GetTestClient();
            var traceId = await client.GetStringAsync("/trace-probe");
            Assert.Matches("^[0-9a-f]{32}$", traceId);
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }

        var hostBuilder = Host.CreateApplicationBuilder();
        ScadaResilience.AddTelemetry(hostBuilder.Services, configuration, hostBuilder.Environment);
        using var host = hostBuilder.Build();
        await host.StartAsync();
        try
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var receive = Task.Run(async () =>
            {
                using var tcp = await listener.AcceptTcpClientAsync();
                using var stream = tcp.GetStream();
                var buffer = new byte[4096];
                var count = await stream.ReadAsync(buffer);
                var request = Encoding.ASCII.GetString(buffer, 0, count);
                await stream.WriteAsync(Encoding.ASCII.GetBytes(
                    "HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"));
                return request;
            });
            using var api = new Activity("api-http-client-test");
            api.SetIdFormat(ActivityIdFormat.W3C);
            api.Start();
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            using var response = await http.GetAsync($"http://127.0.0.1:{port}/probe");
            var requestText = await receive.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains($"traceparent: 00-{api.TraceId.ToHexString()}-", requestText, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            await host.StopAsync();
        }
    }

    private sealed class TestEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Test";
        public string ApplicationName { get; set; } = "Scada.Server.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class PropertyFactory : ILogEventPropertyFactory
    {
        public LogEventProperty CreateProperty(string name, object? value, bool destructureObjects = false) =>
            new(name, new ScalarValue(value));
    }
}
