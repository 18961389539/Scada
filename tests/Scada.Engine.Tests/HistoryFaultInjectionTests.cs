using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data;
using Scada.Data.Infrastructure;
using Scada.Engine.Aggregation;
using Scada.Engine.History;
using Scada.Engine.Maintenance;
using Scada.Engine.Realtime;
using HistoryValue = Scada.Core.Models.HistoryValue;

namespace Scada.Engine.Tests;

/// <summary>
/// P1-7 SQLite 历史库故障注入测试：磁盘满、库文件被占用、SQLite 文件损坏、进程突然终止、
/// spool 截断/校验失败、机器时间回拨、月库切换失败、聚合任务中途退出、备份过程中写入数据。
/// 所有场景都验证：不静默丢数据、损失范围可量化、恢复过程可追踪、恢复后账目与真实数据库一致。
/// </summary>
public sealed class HistoryFaultInjectionTests
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);
    private static readonly long FixedClock = new DateTimeOffset(2026, 12, 25, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();

    [Fact]
    public async Task DiskFullRaisesCriticalAlarmQuantifiesLossAndRecovers()
    {
        using var dir = new TempDir();
        var settings = BaseSettings(dir);
        settings.ArchiveBatchSize = 4;
        settings.HistoryMemoryMaxRecords = 3;
        settings.HistoryMemoryMaxBytes = 64 * 1024;
        settings.HistorySpoolMaxBytes = 512 * 1024;
        var options = Options.Create(settings);
        var root = settings.HistoryRoot;
        long diskFreeBytes = 1_000_000_000;
        var lossLog = new HistoryLossLog(Path.Combine(root, HistoryLossLog.FileName), () => 0);
        var spool = new HistorySpool(root, maxBytes: 512 * 1024, segmentBytes: 128 * 1024, minFreeMb: 1,
            freeBytesProbe: () => Volatile.Read(ref diskFreeBytes), lossLog: lossLog);
        var factory = new HistoryDbFactory(options);
        var realStore = new HistoryStore(factory, options);
        var store = new ControlledStore(realStore) { Mode = StoreFaultMode.DiskFull };
        using var bus = new RealtimeBus();
        using var writer = CreateWriter(bus, store, spool, settings, lossLog);
        var from = FixedClock + 1_000_000;
        const int total = 12;
        await writer.StartAsync(default);
        try
        {
            await Task.Delay(60);
            Volatile.Write(ref diskFreeBytes, 64 * 1024); // 低于 spool 1MB 拒收门槛，模拟空间耗尽
            for (var i = 0; i < total; i++)
                bus.Publish(new TagValue(1, i + 1, TagQuality.Good, from + i * 1000L));

            await UntilAsync(() =>
            {
                var d = writer.Diagnostics();
                return d.Accepted == total && d.Lost > 0 && d.Degraded && d.Balanced
                    && d.PendingMemoryRecords is > 0 and <= 3
                    && lossLog.Status().ActualLostSamples > 0;
            }, "磁盘写满后未进入受控降级或损失日志未落盘");
            var degraded = writer.Diagnostics();
            Assert.True(degraded.DiskFullFailures > 0, $"应识别 SQLITE_FULL/低空间拒收：{degraded}");
            Assert.Equal(0, degraded.CorruptDatabaseFailures);
            Assert.True(degraded.Lost > 0);
            Assert.True(degraded.PeakMemoryRecords <= settings.HistoryMemoryMaxRecords);
            Assert.True(degraded.Balanced);
            Assert.Equal(0, degraded.Unaccounted);
            Assert.Equal(degraded.Lost, lossLog.Status().ActualLostSamples);

            var watch = new SystemWatch(options, bus, spool, NullLogger<SystemWatch>.Instance,
                diskProbe: path => new DiskCapacity(path, 1_000_000_000, Volatile.Read(ref diskFreeBytes)),
                historyWriter: writer);
            var snapshot = watch.Evaluate();
            var alarm = snapshot.Warnings.Single(x => x.Code == "history_disk_full");
            Assert.Equal("critical", alarm.Severity);
            Assert.Contains("SQLITE_FULL", alarm.Message);
            Assert.Contains(snapshot.Warnings, x => x.Code == "history_writer_degraded");

            // 腾出空间并恢复数据库/暂存：保留在内存中的样本应落库，损失范围仍保持明确计数。
            store.Mode = StoreFaultMode.None;
            Volatile.Write(ref diskFreeBytes, 1_000_000_000);
            await UntilAsync(() =>
            {
                var d = writer.Diagnostics();
                return d.Balanced && !d.Degraded && d.PendingMemoryRecords == 0 && d.PendingSpoolRecords == 0
                    && d.Stored == d.Accepted - d.Lost;
            }, "磁盘恢复后写入器未恢复");
        }
        finally { await writer.StopAsync(default); }

        var final = writer.Diagnostics();
        Assert.True(final.Balanced, $"{final}");
        Assert.Equal(0, final.Unaccounted);
        Assert.Equal(final.Accepted, final.Stored + final.Lost);
        var losses = lossLog.DetailedSnapshot().Where(x => HistoryLossLog.IsActualLossKind(x.Kind)).ToArray();
        Assert.Equal(final.Lost, losses.Sum(x => x.Count ?? 0));
        Assert.All(losses, x => Assert.True(x.Count > 0 && x.Detail is { Length: > 0 }));
        var points = await PointsAsync(realStore, 1, from, from + total * 1000L);
        Assert.Equal(final.Stored, points.Length);
        Assert.Equal(points.Length, points.Select(x => x.Ts).Distinct().Count());
    }

    [Fact]
    public async Task BusyDatabaseSpoolsReplaysAndRecoveryIsTraceable()
    {
        using var dir = new TempDir();
        var settings = BaseSettings(dir);
        settings.ArchiveBatchSize = 4;
        settings.ArchiveRetryBaseMs = 20;
        settings.ArchiveRetryMaxMs = 80;
        var options = Options.Create(settings);
        var lossLog = new HistoryLossLog(Path.Combine(settings.HistoryRoot, HistoryLossLog.FileName), () => 0);
        var spool = new HistorySpool(settings.HistoryRoot, lossLog: lossLog);
        var realStore = new HistoryStore(new HistoryDbFactory(options), options);
        var store = new ControlledStore(realStore);
        using var bus = new RealtimeBus();
        using var writer = CreateWriter(bus, store, spool, settings, lossLog);
        var from = FixedClock + 2_000_000;
        await writer.StartAsync(default);
        try
        {
            await Task.Delay(60);
            for (var i = 0; i < 4; i++) bus.Publish(new TagValue(1, i + 1, TagQuality.Good, from + i * 1000L));
            await UntilAsync(() => writer.Diagnostics() is { Accepted: 4, Stored: 4 }, "基线样本未写入历史库");

            store.Mode = StoreFaultMode.Busy;
            for (var i = 0; i < 12; i++) bus.Publish(new TagValue(1, 100 + i, TagQuality.Good, from + (4 + i) * 1000L));
            await UntilAsync(() =>
            {
                var d = writer.Diagnostics();
                return d.Accepted == 16 && d.DbWriteFailures > 0 && d.Degraded && d.Balanced
                    && d.PendingSpoolRecords >= 12 && d.PendingMemoryRecords == 0
                    && lossLog.DetailedSnapshot().Any(x => x.Kind == HistoryGapKind.DatabaseFailure
                                                            && x.RecoveryStatus == HistoryGapRecoveryStatus.Pending);
            }, "数据库被占用期间未转入暂存或未记录待恢复事件");
            var degraded = writer.Diagnostics();
            Assert.Equal(0, degraded.DiskFullFailures);
            Assert.Equal(0, degraded.CorruptDatabaseFailures);
            Assert.Equal(0, degraded.Lost);
            Assert.Equal(0, degraded.Unaccounted);

            store.Mode = StoreFaultMode.None;
            await UntilAsync(() =>
            {
                var d = writer.Diagnostics();
                return d.Balanced && !d.Degraded && d.PendingSpoolRecords == 0 && d.PendingMemoryRecords == 0
                    && d.Stored == d.Accepted && d.Recoveries >= 1;
            }, "数据库解锁后未完成补传恢复");
            var recovered = writer.Diagnostics();
            Assert.NotNull(recovered.LastRecoveredTs);
            Assert.NotNull(recovered.LastRecoveryDurationMs);
            Assert.True(recovered.LastRecoveryDurationMs >= 0);
            var status = lossLog.Status();
            Assert.Equal(0, status.RecoveryPendingWindows);
            Assert.True(status.RecoveryCompletedWindows >= 1);
        }
        finally { await writer.StopAsync(default); }

        var points = await PointsAsync(realStore, 1, from, from + 16 * 1000L);
        Assert.Equal(16, points.Length);
        Assert.Equal(points.Length, points.Select(x => x.Ts).Distinct().Count());
        Assert.Equal(Enumerable.Range(1, 4).Select(x => (double)x), points.Take(4).Select(x => x.Value));
    }

    [Fact]
    public async Task CorruptSqliteMonthFileRaisesAlarmSpoolsAndRecoversAfterRemoval()
    {
        using var dir = new TempDir();
        var settings = BaseSettings(dir);
        settings.ArchiveBatchSize = 4;
        settings.ArchiveRetryBaseMs = 40;
        settings.ArchiveRetryMaxMs = 160;
        var options = Options.Create(settings);
        var factory = new HistoryDbFactory(options);
        var store = new HistoryStore(factory, options);
        var lossLog = new HistoryLossLog(Path.Combine(settings.HistoryRoot, HistoryLossLog.FileName), () => 0);
        var spool = new HistorySpool(settings.HistoryRoot, lossLog: lossLog);
        using var bus = new RealtimeBus();
        using var writer = CreateWriter(bus, store, spool, settings, lossLog);
        var decFrom = new DateTimeOffset(2026, 12, 10, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        var janFrom = new DateTimeOffset(2027, 1, 10, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        var janPath = factory.GetRawPath(2027, 1);
        await writer.StartAsync(default);
        try
        {
            await Task.Delay(60);
            for (var i = 0; i < 4; i++) bus.Publish(new TagValue(1, i + 1, TagQuality.Good, decFrom + i * 1000L));
            await UntilAsync(() => writer.Diagnostics() is { Accepted: 4, Stored: 4 }, "损坏前基线样本未写入历史库");

            // 真实写入非 SQLite 内容，触发 SQLITE_NOTADB（错误码 26），而不是只在内存里伪造异常。
            await File.WriteAllTextAsync(janPath, "this is deliberately corrupted sqlite history content, not a database");
            for (var i = 0; i < 4; i++) bus.Publish(new TagValue(1, 50 + i, TagQuality.Good, janFrom + i * 1000L));
            await UntilAsync(() =>
            {
                var d = writer.Diagnostics();
                return d.CorruptDatabaseFailures > 0 && d.Degraded && d.Balanced
                    && d.PendingSpoolRecords >= 4 && d.PendingMemoryRecords == 0;
            }, "损坏的 SQLite 月库未触发损坏计数/暂存保护");
            var degraded = writer.Diagnostics();
            Assert.Equal(0, degraded.DiskFullFailures);
            Assert.Equal(0, degraded.Lost);
            Assert.Equal(0, degraded.Unaccounted);
            Assert.Contains(lossLog.DetailedSnapshot(),
                x => x.Kind == HistoryGapKind.DatabaseFailure && x.RecoveryStatus == HistoryGapRecoveryStatus.Pending);

            var watch = new SystemWatch(options, bus, spool, NullLogger<SystemWatch>.Instance,
                diskProbe: path => new DiskCapacity(path, 1_000_000_000, 1_000_000_000), historyWriter: writer);
            var snapshot = watch.Evaluate();
            var alarm = snapshot.Warnings.Single(x => x.Code == "history_db_corrupt");
            Assert.Equal("critical", alarm.Severity);
            Assert.Contains("损坏", alarm.Message);
            Assert.DoesNotContain(snapshot.Warnings, x => x.Code == "history_disk_full");

            // 保留损坏文件取证后移出损坏月库（模拟运维处理），写入器应自动补传 spool 中的样本。
            factory.ReleaseFile(janPath);
            DeleteWithRetry(janPath);
            DeleteWithRetry(janPath + "-wal");
            DeleteWithRetry(janPath + "-shm");
            await UntilAsync(() =>
            {
                var d = writer.Diagnostics();
                return d.Balanced && !d.Degraded && d.PendingSpoolRecords == 0 && d.PendingMemoryRecords == 0
                    && d.Stored == 8 && d.Unaccounted == 0;
            }, "移除损坏月库后未恢复补传");
        }
        finally { await writer.StopAsync(default); }

        Assert.True(new FileInfo(janPath).Length > 0);
        var janPoints = await PointsAsync(store, 1, janFrom, janFrom + 4000);
        Assert.Equal(new[] { 50d, 51d, 52d, 53d }, janPoints.Select(x => x.Value));
        Assert.Equal(4, (await PointsAsync(store, 1, decFrom, decFrom + 4000)).Length);
        Assert.Equal(0, lossLog.Status().RecoveryPendingWindows);
        Assert.True(lossLog.Status().RecoveryCompletedWindows >= 1);
    }

    [Fact]
    public async Task SuddenTerminationDuringReplayRecoversCommittedAndUnwrittenBatchesWithoutDuplicates()
    {
        using var dir = new TempDir();
        var settings = BaseSettings(dir);
        var options = Options.Create(settings);
        var firstStore = new HistoryStore(new HistoryDbFactory(options), options);
        var firstSpool = new HistorySpool(settings.HistoryRoot);
        var batches = new[]
        {
            new[] { new HistoryValue(1, 1000, 1, TagQuality.Good), new HistoryValue(1, 1001, 2, TagQuality.Good) },
            new[] { new HistoryValue(1, 2000, 3, TagQuality.Good), new HistoryValue(1, 2001, 4, TagQuality.Good) },
            new[] { new HistoryValue(1, 3000, 5, TagQuality.Good), new HistoryValue(1, 3001, 6, TagQuality.Good) }
        };
        foreach (var batch in batches) await firstSpool.AppendAsync(batch, default);
        var segment = Assert.Single(Directory.GetFiles(firstSpool.DirectoryPath, "history-spool-*.ndjson"));
        var crashed = 0;
        firstSpool.PhaseHook = phase =>
        {
            if (phase == HistorySpool.PhaseAfterDbWrite && Interlocked.Exchange(ref crashed, 1) == 0)
                throw new HistorySpool.HistorySpoolCrashException(phase);
        };
        await Assert.ThrowsAsync<HistorySpool.HistorySpoolCrashException>(() => DrainToStoreAsync(firstSpool, firstStore));

        // 第一段已提交数据库但断点未落盘，等同进程在提交后突然终止。
        Assert.Equal(2, (await PointsAsync(firstStore, 1, 1000, 1001)).Length);
        Assert.True(File.Exists(segment));
        Assert.Equal(6, firstSpool.PendingSamples);

        // 模拟重启：全新 factory/store/spool/writer 只依赖磁盘分段、断点与数据库幂等账本。
        var restartedOptions = Options.Create(settings);
        var restartedStore = new HistoryStore(new HistoryDbFactory(restartedOptions), restartedOptions);
        var restartedSpool = new HistorySpool(settings.HistoryRoot);
        using var bus = new RealtimeBus();
        using var writer = CreateWriter(bus, restartedStore, restartedSpool, settings);
        await writer.StartAsync(default);
        try
        {
            try
            {
                await UntilAsync(() =>
                {
                    var d = writer.Diagnostics();
                    return restartedSpool.PendingSamples == 0 && restartedStore.SkippedAppliedBatches == 1
                        && d.Stored == 6 && d.Balanced && d.Unaccounted == 0 && !d.Degraded;
                }, "重启后的写入器未恢复未写入数据或幂等账本未跳过已提交批次");
            }
            catch (TimeoutException ex)
            {
                var d = writer.Diagnostics();
                throw new TimeoutException($"{ex.Message} diag={d} skipped={restartedStore.SkippedAppliedBatches} spool={restartedSpool.PendingSamples} bytes={restartedSpool.PendingBytes}");
            }
        }
        finally { await writer.StopAsync(default); }

        var points = await PointsAsync(restartedStore, 1, 1000, 3001);
        Assert.Equal(Enumerable.Range(1, 6).Select(x => (double)x), points.Select(x => x.Value));
        Assert.Equal(6, points.Length);
        Assert.Equal(0, restartedSpool.PendingBytes);
        Assert.Equal(0, restartedSpool.CorruptLines);
    }

    [Fact]
    public async Task TruncatedSpoolFileQuarantinesTailAndKeepsValidBatchesRecoverable()
    {
        using var dir = new TempDir();
        var settings = BaseSettings(dir);
        var options = Options.Create(settings);
        var lossLog = new HistoryLossLog(Path.Combine(settings.HistoryRoot, HistoryLossLog.FileName), () => 0);
        var spool = new HistorySpool(settings.HistoryRoot, lossLog: lossLog, clock: () => FixedClock);
        await spool.AppendAsync([
            new HistoryValue(1, 1000, 1, TagQuality.Good), new HistoryValue(1, 1001, 2, TagQuality.Good)
        ], default);
        await spool.AppendAsync([
            new HistoryValue(2, 2000, 10, TagQuality.Good), new HistoryValue(2, 2001, 20, TagQuality.Good)
        ], default);
        var segment = Assert.Single(Directory.GetFiles(spool.DirectoryPath, "history-spool-*.ndjson"));
        var bytes = await File.ReadAllBytesAsync(segment);
        Assert.True(bytes.Length > 32);
        await File.WriteAllBytesAsync(segment, bytes[..^12]); // 截断最后一行尾部（缺少换行且 JSON 不完整）

        var store = new HistoryStore(new HistoryDbFactory(options), options);
        await DrainToStoreAsync(spool, store);

        Assert.Equal(2, (await PointsAsync(store, 1, 1000, 1001)).Length);
        Assert.Empty(await PointsAsync(store, 2, 2000, 2001));
        Assert.Equal(0, spool.PendingSamples);
        Assert.Equal(0, spool.PendingBytes);
        Assert.Equal(1, spool.CorruptLines);
        var record = Assert.Single(spool.Quarantine.List());
        Assert.Equal(HistoryQuarantineErrorTypes.TruncatedTail, record.ErrorType);
        Assert.NotEmpty(record.RawContent);
        Assert.Contains(2, record.TagIds);
        Assert.Equal(2000, record.TimeFrom);
        Assert.Null(record.MissingSamples);
        var payload = Path.Combine(spool.Quarantine.Root, record.PayloadFile.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(payload));
        Assert.Equal(record.RawContent, await File.ReadAllTextAsync(payload));

        // 不静默丢弃：隔离窗口可追踪到具体隔离记录，重启重复扫描不会生成第二条记录。
        var gap = lossLog.DetailedSnapshot().Single(x => x.Kind == HistoryGapKind.Quarantined);
        Assert.Equal($"quarantine:{record.Id}", gap.EventId);
        Assert.Contains($"[q:{record.Id}]", gap.Detail);
        Assert.Contains("丢失样本数未知", gap.Detail);
        Assert.Null(gap.Count);

        var restarted = new HistorySpool(settings.HistoryRoot, lossLog: lossLog, clock: () => FixedClock);
        await DrainToStoreAsync(restarted, store);
        Assert.Single(restarted.Quarantine.List());
        Assert.Equal(2, (await PointsAsync(store, 1, 1000, 1001)).Length);
        Assert.Equal(0, restarted.PendingBytes);
    }

    [Fact]
    public async Task ChecksumMismatchQuarantinesTamperedBatchesQuantifiesSamplesAndAllowsRepairReimport()
    {
        using var dir = new TempDir();
        var settings = BaseSettings(dir);
        var options = Options.Create(settings);
        var lossLog = new HistoryLossLog(Path.Combine(settings.HistoryRoot, HistoryLossLog.FileName), () => 0);
        var spool = new HistorySpool(settings.HistoryRoot, lossLog: lossLog, clock: () => FixedClock);
        await spool.AppendAsync([
            new HistoryValue(1, 1000, 1, TagQuality.Good), new HistoryValue(1, 1001, 2, TagQuality.Good)
        ], default);
        await spool.AppendAsync([
            new HistoryValue(2, 2000, 10, TagQuality.Good), new HistoryValue(2, 2001, 20, TagQuality.Good),
            new HistoryValue(2, 2002, 30, TagQuality.Good)
        ], default);
        await spool.AppendAsync([new HistoryValue(1, 3000, 3, TagQuality.Good)], default);
        await spool.AppendAsync([
            new HistoryValue(3, 4000, 40, TagQuality.Good), new HistoryValue(3, 4001, 50, TagQuality.Good)
        ], default);

        var segment = Assert.Single(Directory.GetFiles(spool.DirectoryPath, "history-spool-*.ndjson"));
        var lines = await File.ReadAllLinesAsync(segment);
        Assert.Equal(4, lines.Length);
        // 第 2 批：保持合法 JSON 与 v=2，仅篡改一个样本值（sha256 未同步修改）→ 内容被修改。
        var tampered = JsonNode.Parse(lines[1])!.AsObject();
        var samplesKey = KeyIgnoreCase(tampered, "samples");
        var samples = JsonSerializer.Deserialize<HistoryValue[]>(tampered[samplesKey]!.ToJsonString(), WebJson)!;
        samples[0] = samples[0] with { Value = 999 };
        tampered[samplesKey] = JsonSerializer.SerializeToNode(samples, WebJson);
        lines[1] = tampered.ToJsonString();
        // 第 4 批：删除 sha256 字段 → 缺少有效校验和。
        var missing = JsonNode.Parse(lines[3])!.AsObject();
        missing.Remove(KeyIgnoreCase(missing, "sha256"));
        lines[3] = missing.ToJsonString();
        await File.WriteAllTextAsync(segment, string.Join("\n", lines) + "\n");

        var store = new HistoryStore(new HistoryDbFactory(options), options);
        await DrainToStoreAsync(spool, store);

        Assert.Equal(3, (await PointsAsync(store, 1, 1000, 3000)).Length); // 第 1、3 批合法，继续补传
        Assert.Empty(await PointsAsync(store, 2, 2000, 2002));
        Assert.Empty(await PointsAsync(store, 3, 4000, 4001));
        Assert.Equal(0, spool.PendingSamples);
        Assert.Equal(0, spool.PendingBytes);
        Assert.Equal(2, spool.CorruptLines);
        var records = spool.Quarantine.List();
        Assert.Equal(2, records.Count);
        var rec2 = records.Single(x => x.TagIds.Contains(2));
        var rec4 = records.Single(x => x.TagIds.Contains(3));
        Assert.Equal(HistoryQuarantineErrorTypes.ChecksumMismatch, rec2.ErrorType);
        Assert.Equal(HistoryQuarantineErrorTypes.ChecksumMismatch, rec4.ErrorType);
        Assert.Equal(3, rec2.MissingSamples);
        Assert.Equal(2, rec4.MissingSamples);
        Assert.Contains("999", rec2.RawContent);
        Assert.Contains("内容被修改或损坏", rec2.ErrorDetail);
        Assert.Contains("缺少有效校验和", rec4.ErrorDetail);
        Assert.Equal(rec2.RawContent, spool.Quarantine.ReadPayload(rec2.Id));
        Assert.Equal(rec4.RawContent, spool.Quarantine.ReadPayload(rec4.Id));

        // 隔离样本数按批次声明值精确写入损失日志，供量化丢失范围。
        var quarantineGaps = lossLog.DetailedSnapshot().Where(x => x.Kind == HistoryGapKind.Quarantined).ToArray();
        Assert.Equal(2, quarantineGaps.Length);
        Assert.Equal(5, quarantineGaps.Sum(x => x.Count ?? 0));
        Assert.Contains(quarantineGaps, x => x.Count == 3 && x.Detail!.Contains($"[q:{rec2.Id}]")
                                                              && x.Detail.Contains("隔离样本 3 条"));
        Assert.Contains(quarantineGaps, x => x.Count == 2 && x.Detail!.Contains($"[q:{rec4.Id}]")
                                                              && x.Detail.Contains("隔离样本 2 条"));

        // 重启重复扫描不会重复隔离，也不会把篡改数据写入历史库。
        var restartedSpool = new HistorySpool(settings.HistoryRoot, lossLog: lossLog, clock: () => FixedClock);
        await DrainToStoreAsync(restartedSpool, store);
        Assert.Equal(2, restartedSpool.Quarantine.List().Count);
        Assert.Equal(3, (await PointsAsync(store, 1, 1000, 3000)).Length);

        // 人工修复：坏行原内容是信封对象，需修正为合法样本数组后校验并重新导入。
        var service = new HistoryQuarantineService(restartedSpool.Quarantine, restartedSpool, lossLog, () => FixedClock);
        Assert.False(service.Validate(rec2.Id, null).Valid);
        var repaired = JsonSerializer.Serialize(new[]
        {
            new HistoryValue(2, 2000, 10, TagQuality.Good), new HistoryValue(2, 2001, 20, TagQuality.Good),
            new HistoryValue(2, 2002, 30, TagQuality.Good)
        }, WebJson);
        var validation = service.Validate(rec2.Id, repaired);
        Assert.True(validation.Valid, string.Join("；", validation.Errors));
        var reimport = await service.ReimportAsync(rec2.Id, repaired, "operator", "修复校验和失败批次", default);
        Assert.True(reimport.Ok, reimport.Message);
        Assert.Equal(3, reimport.Record!.ImportedSamples);
        Assert.Equal(HistoryQuarantineStatus.Reimported, reimport.Record.RecoveryStatus);
        Assert.DoesNotContain(lossLog.DetailedSnapshot(),
            x => x.Kind == HistoryGapKind.Quarantined && x.Detail is not null && x.Detail.Contains($"[q:{rec2.Id}]"));
        Assert.Equal(3, restartedSpool.PendingSamples);

        await DrainToStoreAsync(restartedSpool, store);
        var repairedPoints = await PointsAsync(store, 2, 2000, 2002);
        Assert.Equal(new[] { 10d, 20d, 30d }, repairedPoints.Select(x => x.Value));
        Assert.Equal(0, restartedSpool.PendingSamples);
        Assert.Equal(2, restartedSpool.Quarantine.List().Count);
        Assert.Equal(HistoryQuarantineStatus.Reimported, restartedSpool.Quarantine.Get(rec2.Id).RecoveryStatus);
    }

    [Fact]
    public async Task ClockRollbackKeepsRetriesMonotonicRaisesWarningAndRecoversWhileClockStillBehind()
    {
        using var dir = new TempDir();
        var settings = BaseSettings(dir);
        settings.ArchiveBatchSize = 4;
        settings.ArchiveRetryBaseMs = 1_000;
        settings.ArchiveRetryMaxMs = 2_000;
        var options = Options.Create(settings);
        const long start = 1_800_000_000_000L;
        var clock = new ManualClock(start);
        var lossLog = new HistoryLossLog(Path.Combine(settings.HistoryRoot, HistoryLossLog.FileName), () => 0);
        var spool = new HistorySpool(settings.HistoryRoot, lossLog: lossLog);
        var realStore = new HistoryStore(new HistoryDbFactory(options), options);
        var store = new ControlledStore(realStore) { Mode = StoreFaultMode.Busy };
        using var bus = new RealtimeBus();
        using var writer = CreateWriter(bus, store, spool, settings, lossLog, clock: () => clock.Now);
        await writer.StartAsync(default);
        try
        {
            await Task.Delay(60);
            for (var i = 0; i < 4; i++) bus.Publish(new TagValue(1, i + 1, TagQuality.Good, start + i * 1000L));
            await UntilAsync(() =>
            {
                var d = writer.Diagnostics();
                return d.Accepted == 4 && d.DbWriteFailures > 0 && d.Degraded && d.Balanced
                    && d.PendingSpoolRecords >= 4 && d.PendingMemoryRecords == 0;
            }, "时间回拨前未进入数据库故障退避与暂存");
            Assert.Equal(0, writer.Diagnostics().ClockRollbacks);

            clock.RewindBy(3_600_000); // 机器时间回拨 1 小时
            var rolled = writer.Diagnostics();
            Assert.True(rolled.ClockRollbacks >= 1, $"未检测到时间回拨：{rolled}");
            Assert.Equal(3_600_000, rolled.MaxClockRollbackMs);
            var watch = new SystemWatch(options, bus, spool, NullLogger<SystemWatch>.Instance,
                diskProbe: path => new DiskCapacity(path, 1_000_000_000, 1_000_000_000), historyWriter: writer);
            var snapshot = watch.Evaluate();
            var warning = snapshot.Warnings.Single(x => x.Code == "history_clock_rollback");
            Assert.Contains("3600", warning.Message);

            // 数据库恢复，但原始时钟仍比回拨前落后 1 小时：逻辑时钟按单调速率前进，1 秒退避到点即恢复，
            // 不会把重试推到“1 小时后”；整个过程无需等待或依赖系统时钟恢复。
            store.Mode = StoreFaultMode.None;
            var watchElapsed = Stopwatch.StartNew();
            await UntilAsync(() =>
            {
                var d = writer.Diagnostics();
                return d.Balanced && !d.Degraded && d.PendingSpoolRecords == 0 && d.Stored == 4 && d.Recoveries >= 1;
            }, "时间回拨后退避卡死或未完成补传", timeoutMs: 5_000);
            watchElapsed.Stop();
            Assert.True(clock.Now <= start - 3_500_000, "测试期间原始时钟应仍处于回拨状态");
            Assert.True(watchElapsed.ElapsedMilliseconds < 3_000, $"回拨导致恢复耗时异常：{watchElapsed.ElapsedMilliseconds} ms");
            var recovered = writer.Diagnostics();
            Assert.True(recovered.LastRecoveryDurationMs >= 800, $"恢复时长应按逻辑时钟可追踪：{recovered.LastRecoveryDurationMs}");
            var status = lossLog.Status();
            Assert.Equal(0, status.RecoveryPendingWindows);
            Assert.True(status.RecoveryCompletedWindows >= 1);
        }
        finally { await writer.StopAsync(default); }

        var points = await PointsAsync(realStore, 1, start, start + 3000);
        Assert.Equal(new[] { 1d, 2d, 3d, 4d }, points.Select(x => x.Value));
        Assert.Equal(0, spool.PendingBytes);
    }

    [Fact]
    public async Task MonthRolloverFailureKeepsFailedMonthQueuedAndReplayIsIdempotent()
    {
        using var dir = new TempDir();
        var settings = BaseSettings(dir);
        var options = Options.Create(settings);
        var factory = new HistoryDbFactory(options);
        var store = new HistoryStore(factory, options);
        var spool = new HistorySpool(settings.HistoryRoot);
        var oct = new DateTimeOffset(2026, 10, 15, 12, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        var nov = new DateTimeOffset(2026, 11, 15, 12, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        await spool.AppendAsync([
            new HistoryValue(1, oct, 10, TagQuality.Good), new HistoryValue(1, oct + 1000, 11, TagQuality.Good),
            new HistoryValue(1, nov, 20, TagQuality.Good), new HistoryValue(1, nov + 1000, 21, TagQuality.Good)
        ], default);

        // 新月份目标路径被同名目录占据：切换月份时新库创建失败，已提交月份不得被回滚或重复写入。
        var novPath = factory.GetRawPath(2026, 11);
        Directory.CreateDirectory(novPath);
        await Assert.ThrowsAnyAsync<Exception>(() => DrainToStoreAsync(spool, store));
        Assert.True(spool.PendingSamples == 4 && spool.PendingBytes > 0);
        Assert.Equal(new[] { 10d, 11d }, (await PointsAsync(store, 1, oct, oct + 1000)).Select(x => x.Value));
        Assert.Equal(0, store.SkippedAppliedBatches);

        Directory.Delete(novPath);
        var restarted = new HistorySpool(settings.HistoryRoot);
        await DrainToStoreAsync(restarted, store);
        Assert.Equal(0, restarted.PendingSamples);
        Assert.Equal(0, restarted.PendingBytes);
        Assert.Equal(1, store.SkippedAppliedBatches);
        Assert.Equal(new[] { 10d, 11d }, (await PointsAsync(store, 1, oct, oct + 1000)).Select(x => x.Value));
        Assert.Equal(new[] { 20d, 21d }, (await PointsAsync(store, 1, nov, nov + 1000)).Select(x => x.Value));
        Assert.True(File.Exists(novPath));
    }

    [Fact]
    public async Task AggregationTaskExitMidRunLeavesPendingWindowsAndRestartBackfillsWithoutDuplicates()
    {
        using var dir = new TempDir();
        var settings = BaseSettings(dir);
        settings.AggregationEnabled = true;
        settings.HistoryRetentionMonths = 24;
        var options = Options.Create(settings);
        var factory = new HistoryDbFactory(options);
        var store = new HistoryStore(factory, options);
        var start = new DateTimeOffset(2026, 10, 20, 12, 0, 0, TimeSpan.Zero);
        await store.WriteRawAsync([
            new HistoryValue(1, start.AddMinutes(1).ToUnixTimeMilliseconds(), 10, TagQuality.Good),
            new HistoryValue(1, start.AddMinutes(6).ToUnixTimeMilliseconds(), 30, TagQuality.Good)
        ], default);

        using var exit = new CancellationTokenSource();
        var controlled = new ControlledStore(store)
        {
            // 第一个 5 分钟窗口已写入聚合库后模拟进程中途退出：未确认的待办必须保留。
            AfterFiveMinuteWrite = ct =>
            {
                exit.Cancel();
                return Task.FromException(new OperationCanceledException("模拟聚合任务中途退出", ct));
            }
        };
        using (var service = new AggregationService(controlled, options, NullLogger<AggregationService>.Instance, store))
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.RunOnceAsync(start.AddHours(2), exit.Token));

        await using (var raw = factory.CreateRaw(2026, 10))
            Assert.True(await raw.PendingAggregations.CountAsync(x => x.WindowMs == 300_000) >= 2);
        await using (var agg = factory.CreateAggregate(2026))
        {
            var committed = await agg.Agg5Min.ToListAsync();
            Assert.Single(committed);
            Assert.Equal(10, committed[0].Avg);
            Assert.Equal(1, committed[0].Count);
            Assert.Empty(await agg.AggHour.ToListAsync());
        }

        using var restarted = new AggregationService(store, options, NullLogger<AggregationService>.Instance, store);
        var processed = await restarted.RunOnceAsync(start.AddHours(2), default);
        Assert.True(processed >= 3, $"重启后应补齐 2 个 5 分钟窗口与 1 个小时窗口：{processed}");
        await using (var raw = factory.CreateRaw(2026, 10))
            Assert.False(await raw.PendingAggregations.AnyAsync());
        await using (var agg = factory.CreateAggregate(2026))
        {
            var five = await agg.Agg5Min.OrderBy(x => x.Ts).ToListAsync();
            Assert.Equal(2, five.Count);
            Assert.Equal((10d, 1), (five[0].Avg, five[0].Count));
            Assert.Equal((30d, 1), (five[1].Avg, five[1].Count));
            var hour = Assert.Single(await agg.AggHour.ToListAsync());
            Assert.Equal((20d, 10d, 30d, 2), (hour.Avg, hour.Min, hour.Max, hour.Count));
        }
        Assert.Equal(0, await restarted.RunOnceAsync(start.AddHours(3), default));
    }

    [Fact]
    public async Task BackupWhileHistoryAndSpoolAreWrittenVerifiesAndRestoresConsistentData()
    {
        using var dir = new TempDir();
        var root = dir.Path;
        var configPath = Path.Combine(root, "config", "scada.db");
        var runtimePath = Path.Combine(root, "config", "runtime.db");
        var historyRoot = Path.Combine(root, "history");
        var backupRoot = Path.Combine(root, "backups");
        var reportsRoot = Path.Combine(root, "reports");
        Directory.CreateDirectory(Path.GetDirectoryName(configPath)!);
        Directory.CreateDirectory(historyRoot);
        Directory.CreateDirectory(reportsRoot);
        await using (var db = new ConfigDbContext(new DbContextOptionsBuilder<ConfigDbContext>()
                         .UseSqlite($"Data Source={configPath};Pooling=False").Options))
        {
            await db.Database.MigrateAsync();
            var area = new Area { Name = "备份故障注入区" };
            db.Areas.Add(area);
            await db.SaveChangesAsync();
            var device = new Device { Name = "备份设备", AreaId = area.Id, Protocol = ProtocolType.ModbusTcp };
            db.Devices.Add(device);
            await db.SaveChangesAsync();
            db.Tags.Add(new Tag { DeviceId = device.Id, Name = "备份测点" });
            await db.SaveChangesAsync();
        }
        await using (var runtime = new RuntimeDbContext(new DbContextOptionsBuilder<RuntimeDbContext>()
                         .UseSqlite($"Data Source={runtimePath};Pooling=False").Options))
            await runtime.Database.EnsureCreatedAsync();

        var settings = BaseSettings(dir, historyRoot);
        settings.ConfigDbPath = configPath;
        settings.RuntimeDbPath = runtimePath;
        settings.BackupRoot = backupRoot;
        settings.ReportsRoot = reportsRoot;
        var options = Options.Create(settings);
        var store = new HistoryStore(new HistoryDbFactory(options), options);
        var lossLog = new HistoryLossLog(Path.Combine(historyRoot, HistoryLossLog.FileName), () => 0);
        var spool = new HistorySpool(historyRoot, lossLog: lossLog);
        var baseTs = new DateTimeOffset(2026, 12, 10, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        var seed = Enumerable.Range(0, 200)
            .Select(i => new HistoryValue(1, baseTs + i * 1000L, i + 1, TagQuality.Good)).ToArray();
        await store.WriteRawAsync(seed, default);
        await spool.AppendAsync([new HistoryValue(1, baseTs + 300_000, 777, TagQuality.Good)], default);
        var backups = new BackupService(options, NullLogger<BackupService>.Instance, spool, history: store);

        using var cts = new CancellationTokenSource();
        long concurrentWrites = 0;
        var writeTask = Task.Run(async () =>
        {
            for (var i = 0; i < 5_000 && !cts.IsCancellationRequested; i++)
            {
                await store.WriteRawAsync([new HistoryValue(1, baseTs + 1_000_000 + i * 100L, 1000 + i, TagQuality.Good)], default);
                if (i % 25 == 0)
                    await spool.AppendAsync([new HistoryValue(1, baseTs + 2_000_000 + i * 100L, 2000 + i, TagQuality.Good)], default);
                Interlocked.Increment(ref concurrentWrites);
                await Task.Yield();
            }
        });
        BackupSummary? latest = null;
        bool overlapped = false;
        try
        {
            await UntilAsync(() => Volatile.Read(ref concurrentWrites) >= 5, "并发写入未启动");
            for (var attempt = 0; attempt < 3 && !overlapped; attempt++)
            {
                var before = Volatile.Read(ref concurrentWrites);
                latest = await backups.CreateAsync(default);
                overlapped = Volatile.Read(ref concurrentWrites) > before;
            }
            Assert.True(overlapped, "备份期间未观察到并发历史写入");
        }
        finally
        {
            cts.Cancel();
            await writeTask.WaitAsync(TimeSpan.FromSeconds(10));
        }
        var finalWrites = Volatile.Read(ref concurrentWrites);
        Assert.NotNull(latest);

        var verification = await backups.VerifyAsync(latest!.FileName, default);
        Assert.True(verification.Valid, string.Join("；", verification.Problems));
        Assert.NotNull(verification.Manifest);
        Assert.True(verification.Manifest!.HistoryFiles >= 1);

        var restored = Path.Combine(root, "restored");
        var report = await backups.RestoreAsync(latest.FileName, restored, default);
        Assert.True(report.Ok, report.Error);
        Assert.True(report.Files > 0);
        var restoredHistoryRoot = Path.Combine(restored, "history");
        var restoredRaw = Directory.GetFiles(restoredHistoryRoot, "raw_202612.db").Single();
        using (var connection = new SqliteConnection($"Data Source={restoredRaw};Mode=ReadOnly;Pooling=False"))
        {
            connection.Open();
            using var integrity = connection.CreateCommand();
            integrity.CommandText = "PRAGMA integrity_check";
            Assert.Equal("ok", Convert.ToString(integrity.ExecuteScalar()));
            using var count = connection.CreateCommand();
            count.CommandText = "SELECT COUNT(*) FROM HistoryValue";
            var rows = Convert.ToInt64(count.ExecuteScalar());
            Assert.InRange(rows, seed.Length, seed.Length + finalWrites);
        }

        // 恢复出的 spool 也必须完整、校验和有效，重新补传后能读到备份开始前已存在的暂存样本。
        var restoredSpool = new HistorySpool(restoredHistoryRoot);
        Assert.True(restoredSpool.PendingSamples >= 1);
        var restoredStore = new HistoryStore(new HistoryDbFactory(Options.Create(new ScadaSettings { HistoryRoot = restoredHistoryRoot })));
        await DrainToStoreAsync(restoredSpool, restoredStore);
        Assert.Equal(0, restoredSpool.PendingBytes);
        Assert.Equal(0, restoredSpool.CorruptLines);
        Assert.Empty(restoredSpool.Quarantine.List());
        var spooledPoint = await PointsAsync(restoredStore, 1, baseTs + 300_000, baseTs + 300_000);
        Assert.Equal(777d, Assert.Single(spooledPoint).Value);
    }

    private static ScadaSettings BaseSettings(TempDir dir, string? historyRoot = null) => new()
    {
        LocalCollectionEnabled = true,
        HistoryRoot = historyRoot ?? Path.Combine(dir.Path, "history"),
        ArchiveFlushIntervalMs = 10,
        ArchiveBatchSize = 4,
        ArchiveRetryBaseMs = 40,
        ArchiveRetryMaxMs = 160,
        ArchiveDrainBudgetMs = 200,
        HistoryMemoryMaxRecords = 10_000,
        HistoryMemoryMaxBytes = 64L * 1024 * 1024,
        HistorySpoolMaxBytes = 64L * 1024 * 1024,
        AggregationEnabled = false,
        DiskFreeWarnGb = 0,
        HistorySizeWarnGb = 0,
        HistorySpoolWarnBytes = long.MaxValue,
        BusBacklogWarn = int.MaxValue,
        HistoryCapacityWarnDays = 0,
        HistoryCapacityCriticalDays = 0
    };

    private static HistoryWriterService CreateWriter(RealtimeBus bus, IHistoryStore store, HistorySpool spool,
        ScadaSettings settings, HistoryLossLog? lossLog = null, Func<long>? clock = null)
    {
        var device = new Device { Id = 1, Name = "d1", Enabled = true, Host = "127.0.0.1", Port = 502 };
        var tag = new Tag { Id = 1, DeviceId = 1, Name = "p1", Kind = TagKind.Physical, ArchiveMode = ArchiveMode.OnChange };
        return new HistoryWriterService(bus, new RealtimeCache(), new TestSnapshot([device], [tag]), store,
            Options.Create(settings), spool, NullLogger<HistoryWriterService>.Instance, lossLog: lossLog, clock: clock);
    }

    private static async Task<HistoryPoint[]> PointsAsync(IHistoryStore store, int tagId, long from, long to)
    {
        var series = await store.QueryRawAsync([tagId], from, to, default);
        return series.SelectMany(x => x.Points).OrderBy(x => x.Ts).ToArray();
    }

    private static async Task DrainToStoreAsync(HistorySpool spool, IHistoryStore store)
    {
        await spool.DrainBatchesAsync(async batch =>
        {
            spool.PhaseHook?.Invoke(HistorySpool.PhaseBeforeDbWrite);
            if (store is IHistoryBatchWriter batchWriter)
                await batchWriter.WriteRawBatchAsync(batch.BatchId, batch.Values, default);
            else
                await store.WriteRawAsync(batch.Values, default);
            spool.PhaseHook?.Invoke(HistorySpool.PhaseAfterDbWrite);
        }, default);
    }

    private static async Task UntilAsync(Func<bool> condition, string error, int timeoutMs = 6_000)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            if (watch.ElapsedMilliseconds > timeoutMs) throw new TimeoutException(error);
            await Task.Delay(10);
        }
    }

    private static string KeyIgnoreCase(JsonObject node, string name) =>
        node.Select(x => x.Key).First(x => string.Equals(x, name, StringComparison.OrdinalIgnoreCase));

    private static void DeleteWithRetry(string path)
    {
        if (!File.Exists(path)) return;
        for (var attempt = 0; ; attempt++)
        {
            try { File.Delete(path); return; }
            catch (IOException) when (attempt < 10) { Thread.Sleep(50); }
            catch (UnauthorizedAccessException) when (attempt < 10) { Thread.Sleep(50); }
        }
    }

    private sealed class ManualClock(long now)
    {
        private long _now = now;
        public long Now => Interlocked.Read(ref _now);
        public void RewindBy(long milliseconds) => Interlocked.Add(ref _now, -milliseconds);
    }

    private sealed class TestSnapshot(IReadOnlyList<Device> devices, IReadOnlyList<Tag> tags) : IConfigSnapshot
    {
        public IReadOnlyList<Device> Devices => devices;
        public IReadOnlyList<Tag> Tags => tags;
        public IReadOnlyList<AlarmRule> AlarmRules => [];
        public int Version => 1;
        public long LoadedAt => 0;
        public Task ReloadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public bool TryGetTag(int tagId, out Tag tag)
        {
            tag = tags.FirstOrDefault(x => x.Id == tagId)!;
            return tag is not null;
        }
        public bool TryGetDevice(int deviceId, out Device device)
        {
            device = devices.FirstOrDefault(x => x.Id == deviceId)!;
            return device is not null;
        }
    }

    private enum StoreFaultMode
    {
        None,
        Busy,
        DiskFull
    }

    /// <summary>故障注入包装：写库按模式抛出真实 SqliteException；聚合写入完成后可注入进程退出。</summary>
    private sealed class ControlledStore(IHistoryStore inner) : IHistoryStore
    {
        private int _mode;
        private long _rejectedWrites;
        public StoreFaultMode Mode
        {
            get => (StoreFaultMode)Volatile.Read(ref _mode);
            set => Volatile.Write(ref _mode, (int)value);
        }
        public long RejectedWrites => Interlocked.Read(ref _rejectedWrites);
        public Func<CancellationToken, Task>? AfterFiveMinuteWrite { get; set; }

        public Task WriteRawAsync(IReadOnlyCollection<HistoryValue> values, CancellationToken cancellationToken)
        {
            var mode = Mode;
            if (mode == StoreFaultMode.Busy)
            {
                Interlocked.Increment(ref _rejectedWrites);
                throw new SqliteException("SQLite Error 5: 'database is locked'.", 5);
            }
            if (mode == StoreFaultMode.DiskFull)
            {
                Interlocked.Increment(ref _rejectedWrites);
                throw new SqliteException("SQLite Error 13: 'database or disk is full'.", 13);
            }
            return inner.WriteRawAsync(values, cancellationToken);
        }

        public async Task WriteAggregate5MinAsync(IReadOnlyCollection<AggregateValue> values, CancellationToken cancellationToken)
        {
            await inner.WriteAggregate5MinAsync(values, cancellationToken);
            if (AfterFiveMinuteWrite is { } hook)
            {
                AfterFiveMinuteWrite = null;
                await hook(cancellationToken);
            }
        }

        public Task WriteAggregateHourAsync(IReadOnlyCollection<AggregateValue> values, CancellationToken cancellationToken) =>
            inner.WriteAggregateHourAsync(values, cancellationToken);
        public Task<IReadOnlyList<HistorySeries>> QueryRawAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) =>
            inner.QueryRawAsync(tagIds, from, to, cancellationToken);
        public Task<IReadOnlyList<HistorySeries>> QueryAggregate5MinAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) =>
            inner.QueryAggregate5MinAsync(tagIds, from, to, cancellationToken);
        public Task<IReadOnlyList<HistorySeries>> QueryAggregateHourAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) =>
            inner.QueryAggregateHourAsync(tagIds, from, to, cancellationToken);
        public Task<IReadOnlyList<AggregateValue>> QueryRawAggregatesAsync(long from, long to, CancellationToken cancellationToken) =>
            inner.QueryRawAggregatesAsync(from, to, cancellationToken);
        public Task<IReadOnlyList<AggregateValue>> Query5MinAggregatesAsync(long from, long to, CancellationToken cancellationToken) =>
            inner.Query5MinAggregatesAsync(from, to, cancellationToken);
        public Task<IReadOnlyList<AggregatePoint>> QueryHourAggregatePointsAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) =>
            inner.QueryHourAggregatePointsAsync(tagIds, from, to, cancellationToken);
        public Task<IReadOnlyList<AggregatePoint>> QueryAggregatePointsAsync(IReadOnlyCollection<int> tagIds, long from, long to,
            HistoryResolution resolution, CancellationToken cancellationToken) =>
            inner.QueryAggregatePointsAsync(tagIds, from, to, resolution, cancellationToken);
    }
}
