using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Scada.Collector.Observability;
using Scada.Core.Enums;

namespace Scada.Collector.Tests;

public sealed class CollectorMetricsTests
{
    [Fact]
    public void PollInstrumentsAreVisibleToAMeterListener()
    {
        long polls = 0;
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meter) =>
        {
            if (instrument.Meter.Name == "Scada.Collector") meter.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((instrument, value, _, _) =>
        {
            if (instrument.Name == "scada.collector.polls") Interlocked.Add(ref polls, value);
        });
        listener.Start();

        CollectorMetrics.Polled(ProtocolType.ModbusTcp, 12.5, 2);

        Assert.True(Interlocked.Read(ref polls) >= 1);
    }

    [Fact]
    public void PollLatencySnapshotExposesP50P95AndP99ByProtocol()
    {
        for (var i = 0; i < 20; i++)
            CollectorMetrics.Polled(ProtocolType.BacnetIp, 10 + i, 0);

        var snapshot = CollectorMetrics.Snapshot();
        var latency = Assert.Single(snapshot, x => x.Protocol == nameof(ProtocolType.BacnetIp));
        Assert.True(latency.Samples >= 20);
        Assert.True(latency.P50Ms > 0);
        Assert.True(latency.P95Ms >= latency.P50Ms);
        Assert.True(latency.P99Ms >= latency.P95Ms);
        Assert.Contains(snapshot, x => x.Protocol == "all" && x.Samples >= 20);
    }

    [Fact]
    public void PollLatencyExportsOpenTelemetryPercentilesWithProtocolOnlyLabels()
    {
        var observed = new ConcurrentBag<(string Name, double Value, KeyValuePair<string, object?>[] Tags)>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, owner) =>
        {
            if (instrument.Meter.Name == "Scada.Collector" && instrument.Name.StartsWith("scada.collector.latency.", StringComparison.Ordinal))
                owner.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<double>((instrument, value, tags, _) =>
            observed.Add((instrument.Name, value, tags.ToArray())));
        listener.Start();

        for (var i = 0; i < 20; i++)
            CollectorMetrics.Polled(ProtocolType.ModbusTcp, 15 + i, 0);
        listener.RecordObservableInstruments();

        foreach (var name in new[]
        {
            "scada.collector.latency.p50", "scada.collector.latency.p95", "scada.collector.latency.p99",
        })
        {
            var metric = Assert.Single(observed, x => x.Name == name
                && x.Tags.Any(tag => tag.Key == "protocol" && Equals(tag.Value, nameof(ProtocolType.ModbusTcp))));
            Assert.True(metric.Value >= 15);
            Assert.All(metric.Tags, tag => Assert.Equal("protocol", tag.Key));
        }
    }
}
