using System.IO.Compression;
using System.Reflection;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Versioning;
using Scada.Engine.IncidentReplay;
using Scada.Engine.Realtime;

namespace Scada.Engine.Tests;

/// <summary>
/// 故障现场回放验收测试：覆盖前 60 秒/后 120 秒、原始采样精度、只读禁止写入、
/// 缺失数据显式标记、工程版本冻结与独立离线包完整性。
/// </summary>
public sealed class IncidentReplayTests
{
    private const long T0 = 1_800_000_000_000L;

    private static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "scada-incident-replay-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static IncidentRecorder CreateRecorder(IncidentOptions options, Func<long> clock, IRealtimeBus? bus = null) =>
        new(bus ?? new RealtimeBus(), Microsoft.Extensions.Options.Options.Create(options), null, clock);

    private static void Feed(IncidentRecorder recorder, long from, long to, int stepMs, int[] tagIds,
        Func<int, long, double>? value = null, Func<long, bool>? skip = null)
    {
        for (var ts = from; ts <= to; ts += stepMs)
        {
            if (skip is not null && skip(ts)) continue;
            foreach (var tagId in tagIds)
                recorder.Publish(new IncidentSample(ts, tagId, value?.Invoke(tagId, ts) ?? tagId + ts / 1000.0,
                    TagQuality.Good, null, false, "test-plc", ts));
        }
    }

    private static IncidentCapture FeedAroundTrigger(
        IncidentRecorder recorder, IncidentTrigger trigger, long from, long to, int stepMs, int[] tagIds,
        Func<long, bool>? skip = null)
    {
        Feed(recorder, from, trigger.TriggerTs, stepMs, tagIds, skip: skip);
        var capture = recorder.BeginCapture(trigger);
        Feed(recorder, trigger.TriggerTs + stepMs, to, stepMs, tagIds, skip: skip);
        return capture;
    }

    private static async Task<IncidentPackageData> SavePackageAsync(
        IncidentSnapshotStore store, IncidentCaptureData capture,
        IncidentTimelineBuild? timeline = null, CancellationToken cancellationToken = default)
    {
        timeline ??= await new IncidentTimelineService(siteName: "验收站").BuildAsync(
            capture.WindowFromTs, capture.WindowToTs, capture.Trigger, cancellationToken);
        var id = IncidentSnapshotStore.NewId(capture.Trigger.TriggerTs);
        var manifest = new IncidentManifest(
            id, IncidentPrecision.FormatVersion, true, capture.Trigger.TriggerTs,
            capture.WindowFromTs, capture.WindowToTs, capture.Trigger, capture.Precision,
            capture.Samples.Count, capture.Samples.Select(x => x.TagId).Distinct().Count(),
            timeline.Events.Count, capture.Gaps, timeline.Sources, timeline.Engineering, "");
        var saved = await store.SaveAsync(new IncidentPackageData(manifest, capture.Samples, timeline.Events, timeline.Engineering), cancellationToken);
        return await store.LoadAsync(saved.Id, cancellationToken);
    }

    [Fact]
    public async Task PreRoll60sAndPostRoll120sKeepOriginalSampleTimestampsWithoutInterpolation()
    {
        var dir = NewTempDir();
        try
        {
            var options = new IncidentOptions();
            var clock = new Func<long>(() => T0);
            var recorder = CreateRecorder(options, clock);
            var capture = FeedAroundTrigger(recorder,
                new IncidentTrigger(IncidentTriggerKinds.Manual, T0, "主轴停机", "张工"),
                T0 - 60_000, T0 + 120_000, 200, [1, 2, 3]);
            var data = recorder.SealCapture(capture)!;

            Assert.Equal(T0 - 60_000, data.WindowFromTs);
            Assert.Equal(T0 + 120_000, data.WindowToTs);
            Assert.Equal(901 * 3, data.Samples.Count);
            Assert.Equal(200, data.Precision.ActualMedianIntervalMs);
            Assert.Equal(200, data.Precision.ActualMinIntervalMs);
            Assert.Equal(200, data.Precision.ActualMaxIntervalMs);
            Assert.Equal("original-sample-timestamp", data.Precision.TimestampSource);
            Assert.False(data.Precision.Interpolated);
            Assert.All(data.Samples, s => Assert.Equal(0, (s.Ts - (T0 - 60_000)) % 200));

            var store = new IncidentSnapshotStore(dir);
            var package = await SavePackageAsync(store, data);
            var replay = new IncidentReplayService(store, options);
            var frame = await replay.FrameAtAsync(package.Manifest.Id, T0, default);
            Assert.True(frame.ReadOnly);
            Assert.Equal(3, frame.Items.Count);
            Assert.All(frame.Items, i => Assert.Equal(IncidentFrameItem.Observed, i.State));
            Assert.All(frame.Items, i => Assert.True(i.SampleTs <= T0));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task ReplayIsStructurallyReadOnlyAndSupportsSpeedsSeekAndSampleStepping()
    {
        var dir = NewTempDir();
        try
        {
            var options = new IncidentOptions();
            var recorder = CreateRecorder(options, () => T0);
            var capture = FeedAroundTrigger(recorder,
                new IncidentTrigger(IncidentTriggerKinds.Manual, T0, "气密测试失败"),
                T0 - 60_000, T0 + 120_000, 200, [7]);
            var store = new IncidentSnapshotStore(dir);
            var package = await SavePackageAsync(store, recorder.SealCapture(capture)!);
            var replay = new IncidentReplayService(store, options);

            // 结构性只读证据：回放服务只接受故障包存储与选项，不注入总线/控制/命令写入依赖。
            var ctorTypes = typeof(IncidentReplayService).GetConstructors().Single().GetParameters()
                .Select(p => p.ParameterType).ToArray();
            Assert.Equal([typeof(IncidentSnapshotStore), typeof(IncidentOptions)], ctorTypes);
            Assert.True(replay.ReadOnly);
            Assert.Equal([0.1, 0.5, 1.0, 5.0], replay.SupportedSpeeds);
            Assert.True(IncidentReplayService.IsSupportedSpeed(0.1));
            Assert.True(IncidentReplayService.IsSupportedSpeed(5));
            Assert.False(IncidentReplayService.IsSupportedSpeed(2));

            var frame = await replay.FrameAtAsync(package.Manifest.Id, T0 + 1000, default);
            Assert.True(frame.ReadOnly);
            var next = await replay.StepAsync(package.Manifest.Id, T0 + 1000, +1, default);
            var prev = await replay.StepAsync(package.Manifest.Id, next!.Value, -1, default);
            Assert.Equal(T0 + 1000, prev);
            Assert.Equal(T0 + 1200, next);
            Assert.Equal(T0 + 100_000, IncidentReplayService.AdvancePlayback(T0, 20_000, 5, T0 - 60_000, T0 + 120_000));

            var trends = await replay.TrendsAsync(package.Manifest.Id, [7], default);
            Assert.True(trends.ReadOnly);
            Assert.Single(trends.Series);
            Assert.Equal(901, trends.Series[0].Samples.Count);
            Assert.False(trends.Precision.Interpolated);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task MissingSamplesAndUnavailableSourcesAreExplicitlyMarked()
    {
        var dir = NewTempDir();
        try
        {
            var options = new IncidentOptions();
            var recorder = CreateRecorder(options, () => T0);
            var capture = FeedAroundTrigger(recorder,
                new IncidentTrigger(IncidentTriggerKinds.Manual, T0, "通讯中断"),
                T0 - 59_000, T0 + 120_000, 200, [11],
                skip: ts => ts is >= T0 - 10_000 and <= T0 - 8_000); // 2 秒采样中断
            var captureData = recorder.SealCapture(capture)!;
            Assert.Contains(captureData.Gaps, g => g.Reason == "sampling-interval-gap");

            var timeline = await new IncidentTimelineService(siteName: "验收站").BuildAsync(
                captureData.WindowFromTs, captureData.WindowToTs, captureData.Trigger, default);
            Assert.NotEmpty(timeline.Sources);
            Assert.All(timeline.Sources, s => Assert.False(s.Available));
            Assert.Contains(timeline.Events, e => e.MissingEvidence);

            var store = new IncidentSnapshotStore(dir);
            var package = await SavePackageAsync(store, captureData, timeline);
            var replay = new IncidentReplayService(store, options);
            var frame = await replay.FrameAtAsync(package.Manifest.Id, T0 - 9_000, default);
            Assert.Equal(IncidentFrameItem.Stale, frame.Items[0].State);
            Assert.NotEmpty(frame.ActiveGaps);
            Assert.Contains(frame.ActiveGaps, g => g.Reason == "sampling-interval-gap");
            var frameBeforeFirst = await replay.FrameAtAsync(package.Manifest.Id, T0 - 60_000, default);
            Assert.Equal(IncidentFrameItem.Missing, frameBeforeFirst.Items[0].State);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task EngineeringVersionAndRecipeContextAreFrozenWithPackage()
    {
        var dir = NewTempDir();
        try
        {
            var options = new IncidentOptions();
            var recorder = CreateRecorder(options, () => T0);
            var capture = FeedAroundTrigger(recorder,
                new IncidentTrigger(IncidentTriggerKinds.Alarm, T0, "过压报警", null, 42),
                T0 - 1000, T0 + 1000, 200, [1]);
            var captureData = recorder.SealCapture(capture)!;
            var engineering = new IncidentEngineeringSnapshot(
                ProductVersion.Current, "一号装配线", 17, "abc123def456", "发布配方 v3", T0 - 60_000,
                [new IncidentRecipeSnapshot(3, "拧紧配方", 9, "3", new Dictionary<string, string> { ["torque"] = "12.5" })],
                [new IncidentScreenSnapshot(2, "工位总览", 8, "5")],
                [new IncidentDeviceSnapshot(1, "PLC-01", "ModbusTcp", "10.0.0.1:502", true, null)]);
            var timeline = new IncidentTimelineBuild(
                [new IncidentTimelineEvent(T0, "alarm", "alarm-engine", "[Critical] 过压报警", "首发", 1, 1, "42")],
                [new IncidentSourceStatus("engineering-snapshot", true)], engineering);
            var store = new IncidentSnapshotStore(dir);
            var package = await SavePackageAsync(store, captureData, timeline);

            Assert.Equal(ProductVersion.Current, package.Manifest.Engineering.ProductVersion);
            Assert.Equal(17, package.Manifest.Engineering.ConfigVersionId);
            Assert.Equal("abc123def456", package.Manifest.Engineering.ConfigContentSha256);
            Assert.Equal("12.5", package.Manifest.Engineering.Recipes[0].Parameters["torque"]);
            Assert.Equal("5", package.Manifest.Engineering.Screens[0].Revision);
            Assert.Equal("alarm", package.Timeline[0].Kind);
            Assert.True(package.Manifest.ReadOnly);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task OfflineExportIsSelfContainedAndDetectsTamperedSamples()
    {
        var dir = NewTempDir();
        try
        {
            var options = new IncidentOptions();
            var recorder = CreateRecorder(options, () => T0);
            var capture = FeedAroundTrigger(recorder,
                new IncidentTrigger(IncidentTriggerKinds.Manual, T0, "离线包验收", "李工"),
                T0 - 1000, T0 + 1000, 200, [1, 2]);
            var store = new IncidentSnapshotStore(dir);
            var package = await SavePackageAsync(store, recorder.SealCapture(capture)!);
            var replay = new IncidentReplayService(store, options);
            var exporter = new IncidentExportService(store, replay, dir);
            var zipPath = await exporter.ExportAsync(package.Manifest.Id, default);

            using (var zip = ZipFile.OpenRead(zipPath))
            {
                var names = zip.Entries.Select(e => e.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var required in new[] { "manifest.json", "samples.json", "timeline.json", "context.json", "report.md", "viewer.html", "checksums.sha256", "README.txt" })
                    Assert.Contains(required, names);
                using var reader = new StreamReader(zip.GetEntry("viewer.html")!.Open());
                var html = await reader.ReadToEndAsync();
                Assert.DoesNotContain("http://", html);
                Assert.DoesNotContain("https://", html);
                Assert.Contains("0.1", html);
                Assert.Contains("0.5", html);
                Assert.Contains("禁止向真实 PLC 写入", html);
                Assert.Contains(package.Manifest.Id, html);
            }

            var samplesPath = Path.Combine(store.PackageDirectory(package.Manifest.Id), "samples.json");
            await File.WriteAllTextAsync(samplesPath, "[]");
            await Assert.ThrowsAsync<IncidentIntegrityException>(() => store.LoadAsync(package.Manifest.Id, default));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void TriggerCooldownAndRingCapacityEvictionAreExplicit()
    {
        var dir = NewTempDir();
        try
        {
            var now = T0;
            var options = new IncidentOptions { MaxSamples = 100, TriggerCooldownSeconds = 30 };
            var bus = new RealtimeBus();
            var recorder = CreateRecorder(options, () => now, bus);
            var store = new IncidentSnapshotStore(dir);
            var replay = new IncidentReplayService(store, options);
            var trigger = new IncidentTriggerService(recorder,
                new IncidentTimelineService(siteName: "验收站"), store, replay,
                Microsoft.Extensions.Options.Options.Create(options), runtime: null, logger: null, clock: () => now);

            var first = trigger.TriggerManual("第一次停机", "王工");
            Assert.Equal("recording", first!.Status);
            Assert.Null(trigger.TriggerManual("冷却期内重复触发", "王工"));

            now += 31_000;
            var second = trigger.TriggerManual("第二次停机", "王工");
            Assert.Equal("recording", second!.Status);

            // 超过环形缓冲容量，淘汰必须留下显式缺口，不能静默丢弃。
            var capture = recorder.BeginCapture(new IncidentTrigger(IncidentTriggerKinds.Manual, now, "容量测试"));
            for (var i = 0; i < 150; i++)
                recorder.Publish(new IncidentSample(now - 50_000 + i, 1, i, TagQuality.Good));
            var data = recorder.SealCapture(capture)!;
            Assert.Contains(data.Gaps, g => g.Reason == "ring-buffer-capacity");
            Assert.True(recorder.RingEvictions >= 50);
        }
        finally { Directory.Delete(dir, true); }
    }
}
