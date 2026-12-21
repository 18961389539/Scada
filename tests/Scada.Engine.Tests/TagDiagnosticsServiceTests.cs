using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Engine.Diagnostics;

namespace Scada.Engine.Tests;

public sealed class TagDiagnosticsServiceTests
{
    private const int TagId = 101;

    private static Tag PhysicalTag() => new()
    {
        Id = TagId,
        DeviceId = 7,
        Kind = TagKind.Physical,
        Name = "Station01.Pressure",
        DataType = TagDataType.Int16,
        Address = 100,
        Scale = 0.01,
        Offset = 0,
        Unit = "kPa",
        ArchiveMode = ArchiveMode.Periodic,
        ArchivePeriodSec = 10
    };

    private static Device Device() => new() { Id = 7, Name = "PLC01", Enabled = true, PollIntervalMs = 100, TimeoutMs = 1000 };

    private static TagDiagnosticsService Service(Tag tag, Device device, IRealtimeCache? cache = null, Func<long>? clock = null) =>
        new(new FakeConfig(tag, device), cache ?? new FakeCache(), clock);

    private static TagDiagnosticsSampleDraft Sample(long ts, double raw = 2536, double value = 25.36, TagQuality quality = TagQuality.Good, string? error = null,
        TagDiagnosticsFaultKind fault = TagDiagnosticsFaultKind.None, string? faultStage = null, string? rawText = null, string? text = null, double duration = 12) =>
        new(TagId, ts, duration, raw, rawText, value, text, quality, error, fault, faultStage);

    [Fact]
    public void Session_records_latest_100_samples_and_closing_releases_overhead()
    {
        var now = 1_000_000L;
        var tag = PhysicalTag();
        var device = Device();
        var svc = Service(tag, device, clock: () => now);

        Assert.False(svc.HasActiveSessions);
        svc.RecordSample(Sample(now)); // 无会话时快速旁路，不分配
        Assert.False(svc.HasActiveSessions);

        var watch = svc.OpenSession(TagId);
        Assert.True(svc.HasActiveSessions);
        Assert.True(svc.IsRecording(TagId));
        for (var i = 1; i <= 105; i++) svc.RecordSample(Sample(now + i));

        var snapshot = svc.BuildSnapshot(tag, device, new TagValue(TagId, 25.36, TagQuality.Good, now + 105), new TagDiagnosticsAlarmState(0, 0, null),
            new TagDiagnosticsArchiveContext(null, false, 0, 0, 0), 0, null, watch);
        Assert.Equal(100, snapshot.Samples.Count);
        Assert.Equal(100, snapshot.Session.SampleCount);
        Assert.Equal(105, snapshot.Samples[0].Seq);
        Assert.Equal(6, snapshot.Samples[^1].Seq);
        Assert.Equal(100, snapshot.Session.SampleCapacity);
        Assert.True(snapshot.Session.Watching);
        Assert.Equal(watch, snapshot.Session.WatchSessionId);

        Assert.True(svc.CloseSession(TagId, watch));
        Assert.False(svc.HasActiveSessions);
        Assert.Equal(0, svc.ActiveTagCount);
        Assert.False(svc.IsRecording(TagId));
        svc.RecordSample(Sample(now + 200));
        var after = svc.BuildSnapshot(tag, device, null, new TagDiagnosticsAlarmState(0, 0, null),
            new TagDiagnosticsArchiveContext(null, false, 0, 0, 0), 0, null, watch);
        Assert.False(after.Session.Active);
        Assert.False(after.Session.Recording);
        Assert.Empty(after.Samples);
    }

    [Fact]
    public void Watch_lease_expires_after_ttl_without_reopening()
    {
        var now = 2_000_000L;
        var tag = PhysicalTag();
        var svc = Service(tag, Device(), clock: () => now);
        var watch = svc.OpenSession(TagId);

        now += TagDiagnosticsLimits.WatchTtlSeconds * 1000 - 1;
        Assert.True(svc.RefreshWatch(TagId, watch));
        now += TagDiagnosticsLimits.WatchTtlSeconds * 1000;
        Assert.False(svc.RefreshWatch(TagId, watch));
        Assert.False(svc.HasActiveSessions);

        var snapshot = svc.BuildSnapshot(tag, Device(), null, new TagDiagnosticsAlarmState(0, 0, null),
            new TagDiagnosticsArchiveContext(null, false, 0, 0, 0), 0, null, watch);
        Assert.False(snapshot.Session.Active);
    }

    [Fact]
    public void Temporary_tracking_keeps_recording_after_watch_closes_and_auto_expires()
    {
        var now = 3_000_000L;
        var tag = PhysicalTag();
        var svc = Service(tag, Device(), clock: () => now);
        var watch = svc.OpenSession(TagId);
        var until = svc.StartTracking(TagId, 60);
        Assert.Equal(now + 60_000, until);

        svc.CloseSession(TagId, watch);
        Assert.True(svc.HasActiveSessions);
        Assert.True(svc.IsRecording(TagId));
        svc.RecordSample(Sample(now + 100));

        var snapshot = svc.BuildSnapshot(tag, Device(), null, new TagDiagnosticsAlarmState(0, 0, null),
            new TagDiagnosticsArchiveContext(null, false, 0, 0, 0), 0, null, null);
        Assert.False(snapshot.Session.Watching);
        Assert.True(snapshot.Session.Tracking);
        Assert.True(snapshot.Session.Recording);
        Assert.Equal(60, snapshot.Session.TrackDurationSec);
        Assert.Single(snapshot.Samples);

        now += 60_000;
        Assert.False(svc.IsRecording(TagId));
        Assert.False(svc.HasActiveSessions);
    }

    [Fact]
    public void Tracking_duration_is_clamped_and_can_be_stopped_manually()
    {
        var now = 4_000_000L;
        var svc = Service(PhysicalTag(), Device(), clock: () => now);
        Assert.Equal(now + TagDiagnosticsLimits.MaxTrackSeconds * 1000L, svc.StartTracking(TagId, 9999));
        Assert.True(svc.StopTracking(TagId));
        Assert.False(svc.HasActiveSessions);

        Assert.Equal(now + TagDiagnosticsLimits.MinTrackSeconds * 1000L, svc.StartTracking(TagId, 1));
        Assert.True(svc.HasActiveSessions);
        Assert.True(svc.StopTracking(TagId));
        Assert.False(svc.HasActiveSessions);
    }

    [Fact]
    public void Snapshot_exposes_full_chain_fields_and_archive_push_backfill()
    {
        var now = 5_000_000L;
        var tag = PhysicalTag();
        var device = Device();
        var clock = now;
        var cache = new FakeCache();
        cache.Set(new TagValue(TagId, 25.36, TagQuality.Good, now - 5, Error: null));
        var svc = Service(tag, device, cache, () => clock);
        var watch = svc.OpenSession(TagId);
        var ts = now - 5;
        svc.RecordSample(Sample(ts));
        svc.RecordArchive(TagId, ts, TagDiagnosticsArchiveStatus.Stored, ts, null);
        svc.RecordPush(TagId, ts, TagDiagnosticsPushStatus.Pushed, 2, ts, null);

        var snapshot = svc.BuildSnapshot(tag, device, cache.Get(TagId), new TagDiagnosticsAlarmState(1, 0, null),
            new TagDiagnosticsArchiveContext(ts, false, 0, 0, 0), 2,
            [new TagDiagnosticsScreenRef(3, "Main", true)], watch);

        Assert.Equal("Station01.Pressure", snapshot.TagName);
        Assert.Equal("PLC01", snapshot.DeviceName);
        Assert.Equal("HoldingRegister:100", snapshot.Address);
        Assert.Equal(2536, snapshot.RawValue);
        Assert.Equal(TagDataType.Int16.ToString(), snapshot.DataType);
        Assert.Equal(0.01, snapshot.Scale);
        Assert.Equal(0, snapshot.Offset);
        Assert.Equal(25.36, snapshot.Value);
        Assert.Equal("kPa", snapshot.Unit);
        Assert.NotNull(snapshot.ScanPeriodMs);
        Assert.Equal(12, snapshot.LastReadDurationMs);
        Assert.Equal("Good", snapshot.Quality);
        Assert.Equal(ts, snapshot.LastUpdateTs);
        Assert.Equal(ts, snapshot.LastArchiveTs);
        Assert.True(snapshot.WebPush.Subscribed);
        Assert.Equal(2, snapshot.WebPush.Subscribers);
        Assert.Equal(TagDiagnosticsPushStatus.Pushed, snapshot.WebPush.LastStatus);

        Assert.Equal(9, snapshot.Stages.Count);
        Assert.Equal(TagDiagnosticsStageKeys.PlcRaw, snapshot.Stages[0].Key);
        Assert.Equal(TagDiagnosticsStageKeys.ScreenDisplay, snapshot.Stages[^1].Key);
        Assert.Equal(TagDiagnosticsStageStatus.Ok, snapshot.Stages[0].Status);
        Assert.Equal(TagDiagnosticsStageStatus.Ok, snapshot.Stages[1].Status);
        Assert.Equal(TagDiagnosticsArchiveStatus.Stored, snapshot.Samples[0].ArchiveStatus);
        Assert.Equal(TagDiagnosticsPushStatus.Pushed, snapshot.Samples[0].PushStatus);
        Assert.Equal(2, snapshot.Samples[0].PushSubscribers);
        Assert.Equal(0, snapshot.Faults.CommunicationFailures);
        Assert.Equal(0, snapshot.Faults.ConversionFailures);
        Assert.Equal(0, snapshot.Faults.QualityAnomalies);
        Assert.Equal(0, snapshot.Faults.ArchiveFailures);
        Assert.Equal(0, snapshot.Faults.PushFailures);
    }

    [Theory]
    [InlineData(TagQuality.CommFailure, "device timeout", TagDiagnosticsFaultKind.CommunicationFailure, TagDiagnosticsStageKeys.ProtocolRead)]
    [InlineData(TagQuality.Bad, "timeout reading register", TagDiagnosticsFaultKind.CommunicationFailure, TagDiagnosticsStageKeys.ProtocolRead)]
    [InlineData(TagQuality.Bad, "解码失败", TagDiagnosticsFaultKind.ConversionFailure, TagDiagnosticsStageKeys.DataTypeConversion)]
    [InlineData(TagQuality.Bad, "数值超出范围", TagDiagnosticsFaultKind.QualityAnomaly, TagDiagnosticsStageKeys.ProtocolRead)]
    [InlineData(TagQuality.Uncertain, null, TagDiagnosticsFaultKind.QualityAnomaly, TagDiagnosticsStageKeys.ProtocolRead)]
    public void Fault_classifier_distinguishes_comm_conversion_and_quality(TagQuality rawQuality, string? error,
        TagDiagnosticsFaultKind expectedFault, string expectedStage)
    {
        var tag = PhysicalTag();
        var raw = new RawTagValue(TagId, 2536, rawQuality, Error: error);
        var value = new TagValue(TagId, 25.36, rawQuality, 1000, Error: error);
        var (fault, stage) = TagDiagnosticsFaultClassifier.Classify(tag, raw, value);
        Assert.Equal(expectedFault, fault);
        Assert.Equal(expectedStage, stage);
    }

    [Fact]
    public void Fault_classifier_returns_none_for_good_and_detects_conversion_variants()
    {
        var tag = PhysicalTag();
        var good = new RawTagValue(TagId, 2536, TagQuality.Good);
        Assert.Equal((TagDiagnosticsFaultKind.None, (string?)null), TagDiagnosticsFaultClassifier.Classify(tag, good, new TagValue(TagId, 25.36, TagQuality.Good, 1)));

        var missingRaw = new TagValue(TagId, 0, TagQuality.Bad, 1, Error: "读取失败");
        Assert.Equal(TagDiagnosticsFaultKind.CommunicationFailure, TagDiagnosticsFaultClassifier.Classify(tag, null, missingRaw).Fault);

        var badComm = new RawTagValue(TagId, 0, TagQuality.CommFailure, Error: "断线");
        Assert.Equal(TagDiagnosticsFaultKind.CommunicationFailure, TagDiagnosticsFaultClassifier.Classify(tag, badComm, new TagValue(TagId, 0, TagQuality.CommFailure, 1)).Fault);

        var stringTag = PhysicalTag();
        stringTag.DataType = TagDataType.String;
        var emptyStringRaw = new RawTagValue(TagId, 0, TagQuality.Good, Text: null);
        Assert.Equal(TagDiagnosticsFaultKind.ConversionFailure, TagDiagnosticsFaultClassifier.Classify(stringTag, emptyStringRaw, new TagValue(TagId, 0, TagQuality.Bad, 1)).Fault);

        var nonFinite = new TagValue(TagId, double.NaN, TagQuality.Bad, 1, Error: TagDiagnosticsFaultClassifier.NonFiniteEngineeringError);
        var (fault, stage) = TagDiagnosticsFaultClassifier.Classify(tag, good, nonFinite);
        Assert.Equal(TagDiagnosticsFaultKind.ConversionFailure, fault);
        Assert.Equal(TagDiagnosticsStageKeys.ScaleOffset, stage);
    }

    [Fact]
    public void Snapshot_reports_archive_and_push_failures_separately()
    {
        var now = 6_000_000L;
        var tag = PhysicalTag();
        var svc = Service(tag, Device(), clock: () => now);
        var watch = svc.OpenSession(TagId);
        var ts = now - 5;
        svc.RecordSample(Sample(ts));
        svc.RecordArchive(TagId, ts, TagDiagnosticsArchiveStatus.Failed, null, "disk full 10.0.0.5");
        svc.RecordPush(TagId, ts, TagDiagnosticsPushStatus.Failed, 1, null, "hub send failed");

        var snapshot = svc.BuildSnapshot(tag, Device(), new TagValue(TagId, 25.36, TagQuality.Good, ts), new TagDiagnosticsAlarmState(0, 0, null),
            new TagDiagnosticsArchiveContext(null, false, 0, 0, 0), 1, null, watch);
        Assert.Equal(1, snapshot.Faults.ArchiveFailures);
        Assert.Equal(1, snapshot.Faults.PushFailures);
        Assert.Contains(snapshot.Faults.Active, x => x.Kind == TagDiagnosticsFaultKind.ArchiveFailure && x.Stage == TagDiagnosticsStageKeys.HistoryArchive);
        Assert.Contains(snapshot.Faults.Active, x => x.Kind == TagDiagnosticsFaultKind.PushFailure && x.Stage == TagDiagnosticsStageKeys.WebPush);
        Assert.Equal(TagDiagnosticsStageStatus.Error, snapshot.Stages.Single(x => x.Key == TagDiagnosticsStageKeys.HistoryArchive).Status);
        Assert.Equal(TagDiagnosticsStageStatus.Error, snapshot.Stages.Single(x => x.Key == TagDiagnosticsStageKeys.WebPush).Status);
        Assert.Equal(TagDiagnosticsArchiveStatus.Failed, snapshot.Samples[0].ArchiveStatus);
        Assert.Equal(TagDiagnosticsPushStatus.Failed, snapshot.Samples[0].PushStatus);
    }

    [Fact]
    public void Calculated_tag_skips_plc_stages()
    {
        var now = 7_000_000L;
        var tag = new Tag { Id = TagId, Kind = TagKind.Calculated, Name = "Calc.Total", Expression = "#101 * 2", CalculationIntervalMs = 500 };
        var svc = Service(tag, Device(), clock: () => now);
        var watch = svc.OpenSession(TagId);
        var snapshot = svc.BuildSnapshot(tag, null, new TagValue(TagId, 50.72, TagQuality.Good, now), new TagDiagnosticsAlarmState(0, 0, null),
            new TagDiagnosticsArchiveContext(null, false, 0, 0, 0), 0, null, watch);
        Assert.Equal(TagDiagnosticsStageStatus.Skipped, snapshot.Stages[0].Status);
        Assert.Equal(TagDiagnosticsStageStatus.Skipped, snapshot.Stages[1].Status);
        Assert.Equal(TagDiagnosticsStageStatus.Skipped, snapshot.Stages[2].Status);
        Assert.Equal(TagDiagnosticsStageStatus.Skipped, snapshot.Stages[3].Status);
        Assert.Equal("#101 * 2", snapshot.Expression);
        Assert.Equal(500, snapshot.ScanPeriodMs);
    }

    [Fact]
    public void Export_sanitizes_network_identifiers_text_values_and_watch_session()
    {
        var now = 8_000_000L;
        var tag = PhysicalTag();
        tag.Name = "Station01.Pressure";
        tag.Description = "probe at 192.168.10.25 mac AA:BB:CC:DD:EE:FF";
        var clock = now;
        var svc = Service(tag, Device(), clock: () => clock);
        var watch = svc.OpenSession(TagId);
        var ts = now - 5;
        svc.RecordSample(Sample(ts, rawText: "secret-code-1234", text: "payload-secret", error: "connect 10.20.30.40 failed", fault: TagDiagnosticsFaultKind.CommunicationFailure, faultStage: TagDiagnosticsStageKeys.ProtocolRead));
        svc.RecordArchive(TagId, ts, TagDiagnosticsArchiveStatus.Failed, null, "io error at 2001:db8:85a3::8a2e:370:7334");
        svc.RecordPush(TagId, ts, TagDiagnosticsPushStatus.Failed, 1, null, "send failed to fe80::1ff:fe23:4567:890a");

        var snapshot = svc.BuildSnapshot(tag, Device(), null, new TagDiagnosticsAlarmState(1, 1, "password=hunter2"),
            new TagDiagnosticsArchiveContext(null, false, 0, 0, 0), 1, null, watch);
        var export = TagDiagnosticsService.SanitizeForExport(snapshot, now);

        Assert.True(export.Redacted);
        Assert.Equal(now, export.ExportedTs);
        Assert.True(export.SchemaVersion >= 1);
        Assert.Null(export.Snapshot.Session.WatchSessionId);
        Assert.Equal("***", export.Snapshot.Samples[0].RawText);
        Assert.Equal("***", export.Snapshot.Samples[0].Text);
        Assert.DoesNotContain("10.20.30.40", export.Snapshot.Samples[0].Error);
        Assert.DoesNotContain("192.168.10.25", export.Snapshot.Description);
        Assert.DoesNotContain("AA:BB:CC:DD:EE:FF", export.Snapshot.Description);
        Assert.DoesNotContain("2001:db8", export.Snapshot.Samples[0].ArchiveError);
        Assert.DoesNotContain("fe80::", export.Snapshot.Samples[0].PushError);
        Assert.DoesNotContain("hunter2", export.Snapshot.Alarm.LatestMessage);
        Assert.DoesNotContain("10.20.30.40", export.Snapshot.Error ?? "");
        Assert.Contains("***", export.Snapshot.Description);
    }

    private sealed class FakeConfig(Tag tag, Device device) : IConfigSnapshot
    {
        public IReadOnlyList<Device> Devices { get; } = [device];
        public IReadOnlyList<Tag> Tags { get; } = [tag];
        public IReadOnlyList<AlarmRule> AlarmRules { get; } = [];
        public int Version => 1;
        public long LoadedAt => 0;
        public Task ReloadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public bool TryGetTag(int tagId, out Tag t) { t = Tags.FirstOrDefault(x => x.Id == tagId)!; return t is not null; }
        public bool TryGetDevice(int deviceId, out Device d) { d = Devices.FirstOrDefault(x => x.Id == deviceId)!; return d is not null; }
    }

    private sealed class FakeCache : IRealtimeCache
    {
        private readonly Dictionary<int, TagValue> _values = [];
        public void Set(TagValue value) => _values[value.TagId] = value;
        public void Remove(int tagId) => _values.Remove(tagId);
        public TagValue? Get(int tagId) => _values.GetValueOrDefault(tagId);
        public IReadOnlyList<TagValue> GetMany(IEnumerable<int> tagIds) => tagIds.Where(_values.ContainsKey).Select(id => _values[id]).ToArray();
        public IReadOnlyDictionary<int, TagValue> Snapshot() => _values;
    }
}