using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using Scada.Core.Observability;

namespace Scada.Core.Tests;

public sealed class TelemetryCoreTests
{
    [Fact]
    public void CorrelationIdCanBeRestoredAsRemoteTraceParent()
    {
        var traceId = ActivityTraceId.CreateRandom();
        var correlationId = traceId.ToHexString();

        Assert.True(ScadaTelemetry.TryCorrelationContext(correlationId, out var context));
        Assert.Equal(traceId, context.TraceId);
        Assert.Equal(ActivityTraceFlags.Recorded, context.TraceFlags);
        Assert.False(ScadaTelemetry.TryCorrelationContext("not-a-trace-id", out _));
    }

    [Fact]
    public void DatabaseMetricsRecordsLowCardinalityOperationOutcomeSnapshots()
    {
        const string operation = "test.core.operation";
        DatabaseMetrics.Record(operation, true, 12.5);
        DatabaseMetrics.Record(operation, false, 7.5);

        var metric = Assert.Single(DatabaseMetrics.Snapshot(), x => x.Operation == operation);
        Assert.Equal(1, metric.Successes);
        Assert.Equal(1, metric.Failures);
        Assert.Equal(20, metric.TotalDurationMs, 6);
        Assert.Equal(7.5, metric.LastDurationMs, 6);
    }

    [Fact]
    public void ScadaMetricsAcceptsRejectionAndBacklogObservations()
    {
        ScadaMetrics.AlarmQueueRejected();
        ScadaMetrics.HistoryWriteFailed();
        ScadaMetrics.RecordGatewayBacklog(42, 3, 4096);

        Assert.True(ScadaTelemetry.CollectorSourceName.Length > 0);
        Assert.Equal("Scada.Observability", ScadaTelemetry.MeterName);
    }

    [Fact]
    public void OpenTelemetryInstrumentsExposeOperationalMetricsWithBoundedTags()
    {
        var observed = new ConcurrentBag<ObservedMetric>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, owner) =>
        {
            if (instrument.Meter.Name == ScadaTelemetry.MeterName) owner.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
            observed.Add(new(instrument.Name, value, tags.ToArray())));
        listener.SetMeasurementEventCallback<double>((instrument, value, tags, _) =>
            observed.Add(new(instrument.Name, value, tags.ToArray())));
        listener.Start();

        ScadaMetrics.AlarmQueueRejected();
        ScadaMetrics.HistoryWriteFailed();
        ScadaMetrics.RecordGatewayBacklog(424242, 3, 4096);
        const string operation = "test.observability.database";
        DatabaseMetrics.Record(operation, true, 2.5);
        DatabaseMetrics.Record(operation, false, 4.5);
        listener.RecordObservableInstruments();

        var required = new[]
        {
            "scada.alarm.queue.rejected", "scada.history.write.failures",
            "scada.gateway.backlog.batches", "scada.gateway.backlog.bytes",
            "scada.db.operations", "scada.db.failures", "scada.db.operation.duration",
        };
        foreach (var name in required)
            Assert.Contains(observed, metric => metric.Name == name);

        var backlog = Assert.Single(observed, x => x.Name == "scada.gateway.backlog.batches"
            && x.Tags.Any(tag => tag.Key == "gateway_id" && Equals(tag.Value, 424242)));
        Assert.Equal(3, backlog.Value);
        Assert.All(backlog.Tags, tag => Assert.Equal("gateway_id", tag.Key));

        var allowedLabels = new HashSet<string>(StringComparer.Ordinal) { "gateway_id", "operation", "result" };
        foreach (var metric in observed.Where(x => required.Contains(x.Name)))
        {
            Assert.All(metric.Tags, tag => Assert.Contains(tag.Key, allowedLabels));
            Assert.DoesNotContain(metric.Tags, tag => tag.Key is "tag" or "tag_name" or "point_name");
        }
    }

    private sealed record ObservedMetric(string Name, double Value, KeyValuePair<string, object?>[] Tags);
}
