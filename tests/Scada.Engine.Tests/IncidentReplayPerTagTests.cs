using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Data;
using Scada.Engine.IncidentReplay;
using Scada.Engine.Realtime;

namespace Scada.Engine.Tests;

/// <summary>
/// 评审项 4 验收：不同采样周期测点的独立录制画像（配置周期/实际周期/最大间隔/抖动/缺口/过期状态/可信度），
/// 以及报警轮询的（时间戳 + 事件 ID）复合游标与触发合并记录。
/// </summary>
public sealed class IncidentReplayPerTagTests
{
    private const long T0 = 1_800_000_000_000L;

    private static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "scada-incident-pertag-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static IncidentRecorder CreateRecorder(
        IncidentOptions options, Func<long> clock, IReadOnlyDictionary<int, int>? configuredPeriods = null) =>
        new(new RealtimeBus(), Microsoft.Extensions.Options.Options.Create(options), null, clock,
            configuredPeriods: configuredPeriods);

    private static async Task<IncidentPackageData> SavePackageAsync(
        IncidentSnapshotStore store, IncidentCaptureData capture, CancellationToken cancellationToken = default)
    {
        var timeline = await new IncidentTimelineService(siteName: "验收站").BuildAsync(
            capture.WindowFromTs, capture.WindowToTs, capture.Trigger, capture.MergedTriggers, cancellationToken);
        var id = IncidentSnapshotStore.NewId(capture.Trigger.TriggerTs);
        var manifest = new IncidentManifest(
            id, IncidentPrecision.FormatVersion, true, capture.Trigger.TriggerTs,
            capture.WindowFromTs, capture.WindowToTs, capture.Trigger, capture.Precision,
            capture.Samples.Count, capture.Samples.Select(x => x.TagId).Distinct().Count(),
            timeline.Events.Count, capture.Gaps, timeline.Sources, timeline.Engineering, "")
        {
            TagProfiles = capture.TagProfiles,
            MergedTriggers = capture.MergedTriggers
        };
        var saved = await store.SaveAsync(
            new IncidentPackageData(manifest, capture.Samples, timeline.Events, timeline.Engineering), cancellationToken);
        return await store.LoadAsync(saved.Id, cancellationToken);
    }

    [Fact]
    public async Task PerTagSamplingProfilesDetectFastTagGapWithoutMisjudgingSlowTagAsStale()
    {
        var dir = NewTempDir();
        try
        {
            var options = new IncidentOptions();
            // 26ms 级混合周期：20ms 气体到位、50ms 伺服、5000ms 能耗；覆盖窗口起点前 60 秒到后 120 秒。
            var configured = new Dictionary<int, int> { [1] = 20, [2] = 50, [6] = 5000 };
            var recorder = CreateRecorder(options, () => T0, configured);
            var trigger = new IncidentTrigger(IncidentTriggerKinds.Manual, T0, "多周期测点验收", "张工");
            var from = trigger.TriggerTs - 60_000;
            var to = trigger.TriggerTs + 120_000;

            // 高频测点 #1 在 T0-5000 ~ T0-4000 之间中断 1 秒；期间 #2（50ms）持续有采样，
            // 按旧的全局时间点检测完全看不出 #1 的中断。用 10ms 主网格保证 20/50/5000ms 均落在整数步上。
            void Feed(long ts)
            {
                var inFastGap = ts >= T0 - 5_000 && ts < T0 - 4_000;
                if ((ts - from) % 20 == 0 && !inFastGap)
                    recorder.Publish(new IncidentSample(ts, 1, ts / 1000.0, TagQuality.Good));
                if ((ts - from) % 50 == 0)
                    recorder.Publish(new IncidentSample(ts, 2, ts / 1000.0, TagQuality.Good));
                if ((ts - from) % 5000 == 0)
                    recorder.Publish(new IncidentSample(ts, 6, ts / 1000.0, TagQuality.Good));
            }

            for (var ts = from; ts <= trigger.TriggerTs; ts += 10) Feed(ts);
            var capture = recorder.BeginCapture(trigger);
            for (var ts = trigger.TriggerTs + 10; ts <= to; ts += 10) Feed(ts);

            var data = recorder.SealCapture(capture)!;
            var profiles = data.TagProfiles.ToDictionary(p => p.TagId);
            Assert.Equal(3, profiles.Count);

            var fast = profiles[1];
            Assert.Equal(20, fast.ConfiguredPeriodMs);
            Assert.Equal(20, fast.ActualPeriodMs);
            Assert.Equal(20, fast.ActualMinIntervalMs);
            Assert.Equal(1020, fast.ActualMaxIntervalMs);
            Assert.Equal(0, fast.SamplingJitterMs);
            Assert.Equal(60, fast.StaleAfterMs);
            Assert.True(fast.GapCount >= 1);
            Assert.True(fast.EstimatedMissingSamples >= 49);
            Assert.Equal(IncidentTagProfile.Fresh, fast.StaleState);
            Assert.True(fast.CredibilityScore < 1.0);
            Assert.Contains(fast.CredibilityReasons!, r => r.Contains("数据缺口"));
            Assert.Equal(IncidentCredibilityGrades.High, fast.CredibilityGrade);

            var servo = profiles[2];
            Assert.Equal(50, servo.ConfiguredPeriodMs);
            Assert.Equal(50, servo.ActualPeriodMs);
            Assert.Equal(0, servo.GapCount);
            Assert.Equal(150, servo.StaleAfterMs);
            Assert.Equal(IncidentCredibilityGrades.High, servo.CredibilityGrade);
            Assert.Equal(1.0, servo.CredibilityScore);

            var energy = profiles[6];
            Assert.Equal(5000, energy.ConfiguredPeriodMs);
            Assert.Equal(5000, energy.ActualPeriodMs);
            Assert.Equal(5000, energy.ActualMaxIntervalMs);
            Assert.Equal(0, energy.GapCount);
            Assert.Equal(15000, energy.StaleAfterMs);
            Assert.Equal(IncidentTagProfile.Fresh, energy.StaleState);
            Assert.Equal(1.0, energy.CredibilityScore);

            // 缺口按测点归属：#1 中断 1020ms（> 20ms×3），#2/#6 无缺口，且不会产生跨测点混合的全局间隔缺口。
            var gap = Assert.Single(data.Gaps, g => g.Reason == IncidentTagMetrics.GapInterval);
            Assert.Equal(1, gap.TagId);
            Assert.Equal(T0 - 5_020, gap.FromTs);
            Assert.Equal(T0 - 4_000, gap.ToTs);
            Assert.DoesNotContain(data.Gaps, g => g.Reason is IncidentTagMetrics.GapWindowStart or IncidentTagMetrics.GapWindowEnd);

            var store = new IncidentSnapshotStore(dir);
            var package = await SavePackageAsync(store, data);
            Assert.Equal(3, package.Manifest.TagProfiles.Count);
            var replay = new IncidentReplayService(store, options);

            // 回放帧在 T0-4500：高频 #1 已超过自己的 60ms 阈值 → stale；
            // 低频 #6 距上次 5000ms 采样 500ms，远小于自己的 15000ms 阈值 → observed（旧全局中位间隔会误报 stale）。
            var frame = await replay.FrameAtAsync(package.Manifest.Id, T0 - 4_500, default);
            var fastItem = Assert.Single(frame.Items, i => i.TagId == 1);
            var servoItem = Assert.Single(frame.Items, i => i.TagId == 2);
            var energyItem = Assert.Single(frame.Items, i => i.TagId == 6);
            Assert.Equal(IncidentFrameItem.Stale, fastItem.State);
            Assert.Equal(60, fastItem.StaleAfterMs);
            Assert.Equal(520, fastItem.AgeMs);
            Assert.Equal(IncidentCredibilityGrades.High, fastItem.CredibilityGrade);
            Assert.Equal(IncidentFrameItem.Observed, servoItem.State);
            Assert.Equal(IncidentFrameItem.Observed, energyItem.State);
            Assert.Equal(15000, energyItem.StaleAfterMs);
            Assert.Equal(500, energyItem.AgeMs);
            Assert.Equal(5000, energyItem.ActualPeriodMs);
            Assert.Equal(3, frame.TagProfiles.Count);
            Assert.Contains(frame.ActiveGaps, g => g.TagId == 1 && g.Reason == IncidentTagMetrics.GapInterval);

            var trends = await replay.TrendsAsync(package.Manifest.Id, [1], default);
            Assert.Equal(20, Assert.Single(trends.Series).Profile!.ConfiguredPeriodMs);
            Assert.Contains(trends.Gaps, g => g.TagId == 1);
            Assert.DoesNotContain(trends.Gaps, g => g.TagId == 2 || g.TagId == 6);

            var report = IncidentReportBuilder.Build(package);
            Assert.Contains("逐测点采样周期、缺口与可信度", report);
            Assert.Contains("| #1 |", report);
            Assert.Contains("| #6 |", report);
            Assert.Contains("sampling-interval-gap", report);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void TagPeriodCatalogResolvesConfiguredPeriodsFromScanRateAndDeviceDefaults()
    {
        var devicePollMs = new Dictionary<int, int> { [1] = 100, [2] = 500 };
        var tags = new[]
        {
            new IncidentTagPeriodCatalog.TagPeriodConfig(1, TagKind.Physical, 1, 20, 1000),
            new IncidentTagPeriodCatalog.TagPeriodConfig(2, TagKind.Physical, 1, null, 1000),
            new IncidentTagPeriodCatalog.TagPeriodConfig(3, TagKind.Physical, 2, 200, 1000),
            new IncidentTagPeriodCatalog.TagPeriodConfig(4, TagKind.Calculated, null, null, 250),
            new IncidentTagPeriodCatalog.TagPeriodConfig(5, TagKind.Physical, 99, 20, 1000),
            new IncidentTagPeriodCatalog.TagPeriodConfig(6, TagKind.Physical, 1, 0, 1000)
        };
        var periods = IncidentTagPeriodCatalog.ResolvePeriods(devicePollMs, tags);
        Assert.Equal(20, periods[1]);
        Assert.Equal(100, periods[2]);
        Assert.Equal(200, periods[3]);
        Assert.Equal(250, periods[4]);
        Assert.False(periods.ContainsKey(5));
        Assert.Equal(100, periods[6]);
    }

    [Fact]
    public async Task AlarmPollingUsesTimestampAndIdCursorAndKeepsMergedTriggerRecords()
    {
        await using var connection = TestRuntime.Open();
        var runtime = TestRuntime.Factory(connection);
        var dir = NewTempDir();
        try
        {
            var now = T0;
            var options = new IncidentOptions { TriggerCooldownSeconds = 30 };
            var recorder = CreateRecorder(options, () => now);
            var store = new IncidentSnapshotStore(dir);
            var replay = new IncidentReplayService(store, options);
            var service = new IncidentTriggerService(recorder, new IncidentTimelineService(siteName: "验收站"),
                store, replay, Microsoft.Extensions.Options.Options.Create(options), runtime, null, () => now);

            // 首次轮询只初始化游标（起点 T0），不补触发历史事件。
            await service.PollEventsAsync();
            await using (var db = await runtime.CreateDbContextAsync())
            {
                db.AlarmEvents.AddRange(
                    new AlarmEvent { Level = AlarmLevel.Critical, StartTs = T0 + 500, Message = "同毫秒报警A", TagId = 11, DeviceId = 1 },
                    new AlarmEvent { Level = AlarmLevel.Critical, StartTs = T0 + 500, Message = "同毫秒报警B", TagId = 12, DeviceId = 1 },
                    new AlarmEvent { Level = AlarmLevel.Critical, StartTs = T0 + 500, Message = "同毫秒报警C", TagId = 13, DeviceId = 1 });
                db.DowntimeEvents.AddRange(
                    new DowntimeEvent { LineId = 1, StartTs = T0 + 500, State = LineState.Stopped, Note = "同毫秒停机1", CreatedBy = "system" },
                    new DowntimeEvent { LineId = 1, StartTs = T0 + 500, State = LineState.Stopped, Note = "同毫秒停机2", CreatedBy = "system" });
                await db.SaveChangesAsync();
            }

            now = T0 + 1_000;
            await service.PollEventsAsync();
            var capture = Assert.Single(recorder.SnapshotActiveCaptures());
            Assert.Equal("同毫秒报警A", capture.Trigger.Reason);
            Assert.Equal(4, capture.Merged.Count);
            Assert.Equal(2, capture.Merged.Count(m => m.Kind == IncidentTriggerKinds.Alarm));
            Assert.Equal(2, capture.Merged.Count(m => m.Kind == IncidentTriggerKinds.Downtime));

            // 同一毫秒内迟到写入、ID 更大的报警：旧游标（只比 StartTs）会永久跳过，复合游标必须能继续取到。
            int lateId;
            await using (var db = await runtime.CreateDbContextAsync())
            {
                var late = new AlarmEvent { Level = AlarmLevel.Critical, StartTs = T0 + 500, Message = "同毫秒迟到报警", TagId = 14, DeviceId = 1 };
                db.AlarmEvents.Add(late);
                await db.SaveChangesAsync();
                lateId = late.Id;
            }
            await service.PollEventsAsync();
            Assert.Single(recorder.SnapshotActiveCaptures());
            Assert.Contains(recorder.SnapshotActiveCaptures()[0].Merged, m => m.AlarmEventId == lateId);

            // 窗口结束后封存落盘：合并记录随 manifest / 时间线保留，不静默丢弃。
            now = T0 + 200_000;
            var manifests = await service.AdvanceAsync();
            var manifest = Assert.Single(manifests);
            Assert.Equal(5, manifest.MergedTriggers.Count);
            var persisted = await store.LoadAsync(manifest.Id);
            Assert.Equal(5, persisted.Manifest.MergedTriggers.Count);
            Assert.Equal(5, persisted.Timeline.Count(e => e.Kind == "trigger-merged"));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task SameMillisecondAlarmsWithZeroCooldownEachTriggerSeparateCapture()
    {
        await using var connection = TestRuntime.Open();
        var runtime = TestRuntime.Factory(connection);
        var dir = NewTempDir();
        try
        {
            var now = T0;
            var options = new IncidentOptions { TriggerCooldownSeconds = 0 };
            var recorder = CreateRecorder(options, () => now);
            var store = new IncidentSnapshotStore(dir);
            var replay = new IncidentReplayService(store, options);
            var service = new IncidentTriggerService(recorder, new IncidentTimelineService(siteName: "验收站"),
                store, replay, Microsoft.Extensions.Options.Options.Create(options), runtime, null, () => now);

            await service.PollEventsAsync();
            await using (var db = await runtime.CreateDbContextAsync())
            {
                db.AlarmEvents.AddRange(
                    new AlarmEvent { Level = AlarmLevel.Critical, StartTs = T0 + 500, Message = "同毫秒报警1", TagId = 1 },
                    new AlarmEvent { Level = AlarmLevel.Critical, StartTs = T0 + 500, Message = "同毫秒报警2", TagId = 2 });
                await db.SaveChangesAsync();
            }

            now = T0 + 1_000;
            await service.PollEventsAsync();
            var captures = recorder.SnapshotActiveCaptures();
            Assert.Equal(2, captures.Count);
            Assert.Equal(2, captures.Select(c => c.Trigger.AlarmEventId).Distinct().Count());
            Assert.All(captures, c => Assert.Empty(c.Merged));

            // 再次轮询不得重复触发已经越过的同毫秒事件。
            await service.PollEventsAsync();
            Assert.Equal(2, recorder.SnapshotActiveCaptures().Count);
        }
        finally { Directory.Delete(dir, true); }
    }
}