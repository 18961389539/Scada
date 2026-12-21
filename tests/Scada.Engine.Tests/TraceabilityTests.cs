using System.Text.Json;
using System.Text;
using System.Net;
using System.Net.Sockets;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Scada.Core;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Data;
using Scada.Engine.Control;
using Scada.Engine.Realtime;
using Scada.Engine.Traceability;

namespace Scada.Engine.Tests;

public sealed class TraceabilityTests
{
    [Fact]
    public void SimulatedGoodValuesAreRejectedUnlessExplicitlyAllowed()
    {
        var official = new TagValue(1, 1, TagQuality.Good, 1);
        var simulated = new TagValue(2, 1, TagQuality.Good, 1, Simulated: true);
        TraceabilityCapture.EnsureOfficial([official], allowSimulated: false);
        var ex = Assert.Throws<InvalidOperationException>(() => TraceabilityCapture.EnsureOfficial([official, simulated], allowSimulated: false));
        Assert.Contains("仿真", ex.Message);
        TraceabilityCapture.EnsureOfficial([official, simulated], allowSimulated: true);
        Assert.Equal(2, TraceabilityCapture.FirstSimulated([official, simulated])!.TagId);
    }


    [Theory]
    [InlineData(12.3, 1, TraceabilityOutcome.Passed)]
    [InlineData(1, 12.3, TraceabilityOutcome.Failed)]
    [InlineData(1, 2, TraceabilityOutcome.Unknown)]
    public async Task InspectionOutcomesAreCapturedIndependentlyAndNeverReclassified(double passValue, double failValue, TraceabilityOutcome expected)
    {
        await using var fixture = await Fixture.CreateAsync(TraceabilitySnSource.Plc);
        await using var runtime = fixture.Runtime.CreateDbContext();
        await using (var db = fixture.Factory.CreateDbContext())
        {
            var job = await db.TraceabilityJobs.SingleAsync();
            job.FieldsJson = JsonSerializer.Serialize(new[] { new TraceabilityField("Inspection", 3, new(passValue, failValue)) }, TraceabilityService.Json);
            await db.SaveChangesAsync();
        }
        await fixture.Service.ProcessOnceAsync(default);
        await using (var db = fixture.Factory.CreateDbContext())
        {
            var record = await runtime.TraceabilityRecords.SingleAsync();
            Assert.Equal(expected, record.Outcome);
            Assert.Equal(expected, TraceabilityService.Values(record).Single().Outcome);
            Assert.True(record.Acknowledged);
            Assert.Equal([2], fixture.Collector.Replies);
            var job = await db.TraceabilityJobs.SingleAsync();
            job.FieldsJson = JsonSerializer.Serialize(new[] { new TraceabilityField("Inspection", 3, new(99, 100)) }, TraceabilityService.Json);
            await db.SaveChangesAsync();
        }
        await using var read = fixture.Factory.CreateDbContext();
        Assert.Equal(expected, (await runtime.TraceabilityRecords.SingleAsync()).Outcome);
    }

    [Fact]
    public async Task ScanLifecycleIsWrittenToDurableScanEventLog()
    {
        await using var fixture = await Fixture.CreateAsync(TraceabilitySnSource.WebScan);
        await using var runtime = fixture.Runtime.CreateDbContext();
        await fixture.Service.ScanAsync(fixture.Job.Id, "SCAN-LOG-1", default);
        var received = await runtime.TraceabilityScanEvents.SingleAsync();
        Assert.Equal(TraceabilityScanEventKind.Received, received.Kind);
        Assert.Equal("SCAN-LOG-1", received.Sn);
        await fixture.Service.ClearScanAsync(fixture.Job.Id, default);
        runtime.ChangeTracker.Clear();
        var events = await runtime.TraceabilityScanEvents.OrderBy(row => row.Id).ToListAsync();
        Assert.Equal(2, events.Count);
        Assert.Equal(TraceabilityScanEventKind.Cleared, events[1].Kind);
    }

    [Fact]
    public async Task GatewayModbusCompletesHandshakeAndOtherProtocolsStayCollectibleOnly()
    {
        await using var fixture = await Fixture.CreateAsync(TraceabilitySnSource.Plc);
        await using var runtime = fixture.Runtime.CreateDbContext();
        int gatewayId;
        await using (var db = fixture.Factory.CreateDbContext())
        {
            var gateway = new AcquisitionGateway { Name = "edge", TokenHash = "test" };
            db.Gateways.Add(gateway);
            await db.SaveChangesAsync();
            gatewayId = gateway.Id;
            var device = await db.Devices.SingleAsync();
            device.GatewayId = gatewayId;
            device.Protocol = Scada.Core.Enums.ProtocolType.OpcUa;
            await db.SaveChangesAsync();
        }
        await fixture.ReloadAsync();
        Assert.Contains(fixture.Service.Validate(fixture.Job), error => error.Contains(TraceabilityAcquisition.UnsupportedBody) && error.Contains($"经网关 #{gatewayId}"));
        await using (var db = fixture.Factory.CreateDbContext())
        {
            var device = await db.Devices.SingleAsync();
            device.Protocol = Scada.Core.Enums.ProtocolType.ModbusTcp;
            await db.SaveChangesAsync();
        }
        await fixture.ReloadAsync();
        Assert.Empty(fixture.Service.Validate(fixture.Job));
        await fixture.Service.ProcessOnceAsync(default);
        Assert.Equal([2], fixture.Collector.Replies);
    }

    [Fact]
    public async Task GenericCaptureHasNoInspectionOutcome()
    {
        await using var fixture = await Fixture.CreateAsync(TraceabilitySnSource.Plc);
        await using var runtime = fixture.Runtime.CreateDbContext();
        await fixture.Service.ProcessOnceAsync(default);
        await using var db = fixture.Factory.CreateDbContext();
        var record = await runtime.TraceabilityRecords.SingleAsync();
        Assert.Equal(TraceabilityOutcome.NotEvaluated, record.Outcome);
        Assert.All(TraceabilityService.Values(record), value => Assert.Null(value.Outcome));
        Assert.Equal([2], fixture.Collector.Replies);
    }

    [Fact]
    public async Task ExpiredPendingScanIsWrittenToScanEventLog()
    {
        await using var fixture = await Fixture.CreateAsync(TraceabilitySnSource.WebScan);
        await using (var db = fixture.Factory.CreateDbContext())
        {
            var job = await db.TraceabilityJobs.SingleAsync();
            job.ScanExpirySeconds = 1;
            await db.SaveChangesAsync();
        }
        fixture.Collector.Trigger(0);
        await fixture.Service.ScanAsync(fixture.Job.Id, "EXPIRE-1", default);
        await Task.Delay(1200);
        await fixture.Service.ProcessOnceAsync(default);
        await using var runtime = fixture.Runtime.CreateDbContext();
        var events = await runtime.TraceabilityScanEvents.Where(row => row.Sn == "EXPIRE-1").OrderBy(row => row.Id).ToListAsync();
        Assert.Equal([TraceabilityScanEventKind.Received, TraceabilityScanEventKind.Expired], events.Select(row => row.Kind));
        Assert.Empty(await runtime.TraceabilityPendingScans.ToListAsync());
    }

    [Fact]
    public async Task RejectsAmbiguousAndDuplicateInspectionMappings()
    {
        await using var fixture = await Fixture.CreateAsync(TraceabilitySnSource.Plc);
        await using var runtime = fixture.Runtime.CreateDbContext();
        fixture.Job.FieldsJson = JsonSerializer.Serialize(new[] { new TraceabilityField("Inspection", 3, new(1, 1)) }, TraceabilityService.Json);
        Assert.Contains(fixture.Service.Validate(fixture.Job), error => error.Contains("检验结果字段"));
        fixture.Job.FieldsJson = JsonSerializer.Serialize(new[]
        {
            new TraceabilityField("First", 3, new(1, 2)), new TraceabilityField("Second", 4, new(1, 2))
        }, TraceabilityService.Json);
        Assert.Contains(fixture.Service.Validate(fixture.Job), error => error.Contains("检验结果字段"));
    }

    [Theory]
    [InlineData(TraceabilityScanTerminator.CrLf, "\r\n")]
    [InlineData(TraceabilityScanTerminator.Lf, "\n")]
    [InlineData(TraceabilityScanTerminator.Cr, "\r")]
    public async Task ScannerFramesHandleSplitAndCombinedPackets(TraceabilityScanTerminator terminator, string suffix)
    {
        await using var stream = new FragmentedStream(Encoding.UTF8.GetBytes($"SN001{suffix}{suffix}SN002{suffix}partial"));
        var received = new List<string>();
        await TraceabilityScannerConnection.ReadFramesAsync(stream, new() { Terminator = terminator }, sn => { received.Add(sn); return Task.CompletedTask; }, default);
        Assert.Equal(["SN001", "SN002"], received);
    }

    [Fact]
    public async Task ScannerRejectsUnboundedFrames()
    {
        await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(new string('A', 1000)));
        await Assert.ThrowsAsync<IOException>(() => TraceabilityScannerConnection.ReadFramesAsync(stream, new(), _ => Task.CompletedTask, default));
    }

    [Theory]
    [InlineData(TraceabilityTcpMode.Client)]
    [InlineData(TraceabilityTcpMode.Server)]
    public async Task TcpScannerReceivesSnInBothConnectionModes(TraceabilityTcpMode mode)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        if (mode == TraceabilityTcpMode.Server) listener.Stop();
        var received = new List<string>();
        var reader = TraceabilityScannerConnection.ReceiveTcpAsync(new() { TcpMode = mode, Port = port }, _ => { },
            sn => { received.Add(sn); return Task.CompletedTask; }, timeout.Token);
        using var sender = mode == TraceabilityTcpMode.Client ? await listener.AcceptTcpClientAsync(timeout.Token) : new TcpClient();
        if (mode == TraceabilityTcpMode.Server) await sender.ConnectAsync(IPAddress.Loopback, port, timeout.Token);
        await sender.GetStream().WriteAsync(Encoding.UTF8.GetBytes("TCP-SN-001\r\n"), timeout.Token);
        sender.Client.Shutdown(SocketShutdown.Send);
        await reader;
        Assert.Equal(["TCP-SN-001"], received);
    }

    private sealed class FragmentedStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            => base.ReadAsync(buffer[..Math.Min(2, buffer.Length)], cancellationToken);
    }

    [Fact]
    public async Task ScannerHostBindsCapturesAndReleasesDisabledConnection()
    {
        await using var fixture = await Fixture.CreateAsync(TraceabilitySnSource.Tcp);
        await using var runtime = fixture.Runtime.CreateDbContext();
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var options = new TraceabilityScannerOptions { Port = ((IPEndPoint)listener.LocalEndpoint).Port };
        await using (var db = fixture.Factory.CreateDbContext())
        {
            var job = await db.TraceabilityJobs.SingleAsync();
            job.ScannerOptionsJson = JsonSerializer.Serialize(options, TraceabilityService.Json);
            await db.SaveChangesAsync();
        }
        using var host = new TraceabilityScannerHost(fixture.Factory, fixture.Service, new StandaloneNodeRole(), NullLogger<TraceabilityScannerHost>.Instance);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            await host.RefreshAsync(timeout.Token);
            using var sender = await listener.AcceptTcpClientAsync(timeout.Token);
            await sender.GetStream().WriteAsync(Encoding.UTF8.GetBytes("HOST-SN\r\n"), timeout.Token);
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(10));
            while (fixture.Service.Status(fixture.Job.Id).PendingSn is null) await timer.WaitForNextTickAsync(timeout.Token);
            Assert.Equal("connected", host.Status(fixture.Job.Id).State);
            await fixture.Service.ProcessOnceAsync(timeout.Token);
            await using var db = fixture.Factory.CreateDbContext();
            Assert.Equal("HOST-SN", (await runtime.TraceabilityRecords.SingleAsync()).Sn);
            var job = await db.TraceabilityJobs.SingleAsync();
            job.Enabled = false;
            await db.SaveChangesAsync();
            await host.RefreshAsync(timeout.Token);
            Assert.Equal("stopped", host.Status(fixture.Job.Id).State);
            Assert.Equal(0, await sender.GetStream().ReadAsync(new byte[1], timeout.Token));
        }
        finally { await host.StopAsync(default); }
    }

    [Theory]
    [InlineData(TraceabilitySnSource.Tcp)]
    [InlineData(TraceabilitySnSource.Serial)]
    public async Task RejectsInvalidScannerSettings(TraceabilitySnSource source)
    {
        await using var fixture = await Fixture.CreateAsync(source);
        await using var runtime = fixture.Runtime.CreateDbContext();
        fixture.Job.ScannerOptionsJson = JsonSerializer.Serialize(new TraceabilityScannerOptions { Port = 0, BaudRate = 0 }, TraceabilityService.Json);
        Assert.NotEmpty(fixture.Service.Validate(fixture.Job));
    }

    [Theory]
    [InlineData(TraceabilitySnFormat.AsciiLowByteFirst, 0x4241, 0x0031)]
    [InlineData(TraceabilitySnFormat.AsciiHighByteFirst, 0x4142, 0x3100)]
    public void ReadsAsciiSn(TraceabilitySnFormat format, int first, int second)
    {
        Assert.Equal("AB1", TraceabilityCapture.ReadSn([new(1, first, TagQuality.Good, 1), new(2, second, TagQuality.Good, 1)], format));
    }

    [Fact]
    public void RejectsBadSnRegister()
    {
        Assert.Throws<InvalidOperationException>(() => TraceabilityCapture.ReadSn([new(1, 123, TagQuality.Bad, 1)], TraceabilitySnFormat.Numeric));
    }

    [Fact]
    public async Task RepliesTwoOnlyAfterCommit()
    {
        var events = new List<string>();
        var result = await TraceabilityCapture.RunAsync(
            _ => Task.FromResult(new TraceabilityRecord { Sn = "SN001" }),
            (_, _) => { events.Add("commit"); return Task.CompletedTask; },
            (code, _) => { events.Add($"reply:{code}"); return Task.CompletedTask; }, default);
        Assert.Equal(["commit", "reply:2"], events);
        Assert.NotNull(result.Record);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RepliesThreeWhenReadOrCommitFails(bool readFails)
    {
        var replies = new List<int>();
        var result = await TraceabilityCapture.RunAsync(
            _ => readFails ? Task.FromException<TraceabilityRecord>(new IOException("read failed")) : Task.FromResult(new TraceabilityRecord { Sn = "SN001" }),
            (_, _) => Task.FromException(new IOException("commit failed")),
            (code, _) => { replies.Add(code); return Task.CompletedTask; }, default);
        Assert.Equal([3], replies);
        Assert.Null(result.Record);
        Assert.NotNull(result.Error);
    }

    [Fact]
    public async Task FailedSuccessReplyDoesNotSendThree()
    {
        var replies = new List<int>();
        var result = await TraceabilityCapture.RunAsync(
            _ => Task.FromResult(new TraceabilityRecord { Sn = "SN001" }),
            (_, _) => Task.CompletedTask,
            (code, _) => { replies.Add(code); throw new IOException("disconnected"); }, default);
        Assert.Equal([2], replies);
        Assert.NotNull(result.Record);
        Assert.Null(result.Error);
        Assert.NotNull(result.ReplyError);
    }

    [Fact]
    public async Task MissingSnIsNeverStored()
    {
        var stored = false;
        var result = await TraceabilityCapture.RunAsync(
            _ => Task.FromResult(new TraceabilityRecord()),
            (_, _) => { stored = true; return Task.CompletedTask; },
            (_, _) => Task.CompletedTask, default);
        Assert.False(stored);
        Assert.Equal(3, result.Reply);
    }

    [Theory]
    [InlineData(TraceabilitySnSource.Plc)]
    [InlineData(TraceabilitySnSource.WebScan)]
    [InlineData(TraceabilitySnSource.Tcp)]
    [InlineData(TraceabilitySnSource.Serial)]
    public async Task ServiceCapturesBothSnSourcesAndConsumesScanOnce(TraceabilitySnSource source)
    {
        await using var fixture = await Fixture.CreateAsync(source);
        await using var runtime = fixture.Runtime.CreateDbContext();
        if (source == TraceabilitySnSource.WebScan) await fixture.Service.ScanAsync(fixture.Job.Id, "QR-SN-001", default);
        if (source is TraceabilitySnSource.Tcp or TraceabilitySnSource.Serial)
            await fixture.Service.ReceiveScannerAsync(fixture.Job.Id, "QR-SN-001", source, fixture.Job.Revision, default);
        await fixture.Service.ProcessOnceAsync(default);
        await fixture.Service.ProcessOnceAsync(default);
        await using var db = fixture.Factory.CreateDbContext();
        var record = await runtime.TraceabilityRecords.SingleAsync();
        Assert.Equal(source == TraceabilitySnSource.Plc ? "12345" : "QR-SN-001", record.Sn);
        Assert.Equal(2, TraceabilityService.Values(record).Count);
        Assert.True(record.Acknowledged);
        Assert.Equal([2], fixture.Collector.Replies);
        Assert.Null(fixture.Service.Status(fixture.Job.Id).PendingSn);
        if (source != TraceabilitySnSource.Plc)
        {
            fixture.Collector.Trigger(1);
            await fixture.Service.ProcessOnceAsync(default);
            Assert.Equal([2, 3], fixture.Collector.Replies);
            Assert.Equal(1, await runtime.TraceabilityRecords.CountAsync());
        }
    }

    [Fact]
    public async Task SimulatedValuesAreRejectedByDefaultAndDoNotReplySuccess()
    {
        await using var fixture = await Fixture.CreateAsync(TraceabilitySnSource.Plc);
        fixture.Collector.Simulated = true;
        await fixture.Service.ProcessOnceAsync(default);
        await using var runtime = fixture.Runtime.CreateDbContext();
        Assert.Empty(await runtime.TraceabilityRecords.ToListAsync());
        Assert.Equal([3], fixture.Collector.Replies);
    }

    [Fact]
    public async Task AllowedSimulatedCaptureIsMarked()
    {
        await using var fixture = await Fixture.CreateAsync(TraceabilitySnSource.Plc);
        await using (var db = fixture.Factory.CreateDbContext())
        {
            var job = await db.TraceabilityJobs.SingleAsync();
            job.AllowSimulated = true;
            await db.SaveChangesAsync();
        }
        fixture.Collector.Simulated = true;
        await fixture.Service.ProcessOnceAsync(default);
        await using var runtime = fixture.Runtime.CreateDbContext();
        var record = await runtime.TraceabilityRecords.SingleAsync();
        Assert.True(record.Simulated);
        Assert.Equal([2], fixture.Collector.Replies);
    }

    [Theory]
    [InlineData(TraceabilitySnSource.Tcp)]
    [InlineData(TraceabilitySnSource.Serial)]
    public async Task ScannerRejectsWrongSourceStaleRevisionAndOverwrite(TraceabilitySnSource source)
    {
        await using var fixture = await Fixture.CreateAsync(source);
        await using var runtime = fixture.Runtime.CreateDbContext();
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Service.ScanAsync(fixture.Job.Id, "WEB", default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Service.ReceiveScannerAsync(fixture.Job.Id, "STALE", source, fixture.Job.Revision + 1, default));
        var wrongSource = source == TraceabilitySnSource.Tcp ? TraceabilitySnSource.Serial : TraceabilitySnSource.Tcp;
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Service.ReceiveScannerAsync(fixture.Job.Id, "WRONG", wrongSource, fixture.Job.Revision, default));
        await fixture.Service.ReceiveScannerAsync(fixture.Job.Id, "FIRST", source, fixture.Job.Revision, default);
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Service.ReceiveScannerAsync(fixture.Job.Id, "SECOND", source, fixture.Job.Revision, default));
        Assert.Equal("FIRST", fixture.Service.Status(fixture.Job.Id).PendingSn);
    }

    [Fact]
    public async Task RestartRetriesReplyWithoutReadingOrInsertingAgain()
    {
        await using var fixture = await Fixture.CreateAsync(TraceabilitySnSource.Plc);
        await using var runtime = fixture.Runtime.CreateDbContext();
        fixture.Collector.FailReply = true;
        await fixture.Service.ProcessOnceAsync(default);
        Assert.Equal(1, fixture.Collector.Captures);
        fixture.Collector.FailReply = false;
        await fixture.NewService().ProcessOnceAsync(default);
        await using var db = fixture.Factory.CreateDbContext();
        Assert.Equal(1, fixture.Collector.Captures);
        Assert.Single(await runtime.TraceabilityRecords.ToListAsync());
        Assert.True((await runtime.TraceabilityRecords.SingleAsync()).Acknowledged);
        Assert.Equal([2, 2], fixture.Collector.Replies);
    }

    [Fact]
    public void TextSnKeepsRawAndNormalizedAndPrefersTextPathForLeadingZerosOrLongValues()
    {
        var registers = new[]
        {
            new TagValue(2, 0x3030, TagQuality.Good, ScadaTime.NowMs()),
            new TagValue(5, 0x3130, TagQuality.Good, ScadaTime.NowMs()),
            new TagValue(6, 0x3332, TagQuality.Good, ScadaTime.NowMs())
        };
        var ascii = TraceabilityCapture.ReadSnResult(registers, TraceabilitySnFormat.AsciiLowByteFirst);
        Assert.Equal("000123", ascii.Raw);
        Assert.Equal("000123", ascii.Normalized);
        Assert.Equal("Text", ascii.Path);
        Assert.Equal("000123", TraceabilityCapture.ReadSn(registers, TraceabilitySnFormat.AsciiLowByteFirst));

        var spaced = TraceabilityCapture.NormalizeTextSn("  000123  ");
        Assert.Equal("  000123  ", spaced.Raw);
        Assert.Equal("000123", spaced.Normalized);
        Assert.Equal("Text", spaced.Path);
        var longSn = new string('9', 24);
        var longResult = TraceabilityCapture.NormalizeTextSn(longSn);
        Assert.Equal(longSn, longResult.Raw);
        Assert.Equal(longSn, longResult.Normalized);
        Assert.True(TraceabilityCapture.PreferTextPath("000123"));
        Assert.True(TraceabilityCapture.PreferTextPath(longSn));
        Assert.False(TraceabilityCapture.PreferTextPath("123"));
        Assert.Equal("123", TraceabilityCapture.FormatCycleNo(123));
    }

    [Fact]
    public async Task SameCycleRetryAfterReplyTimeoutReusesRecordAndReworkNewCycleAppends()
    {
        await using var fixture = await Fixture.CreateAsync(TraceabilitySnSource.WebScan);
        fixture.Collector.Trigger(1);
        await using var runtime = fixture.Runtime.CreateDbContext();
        fixture.Collector.FailReply = true;
        var scan = await fixture.Service.ScanAsync(fixture.Job.Id, "000123", TraceabilityRunKind.Normal, null, "CYC-100", default);
        Assert.Equal("CYC-100", scan.CycleNo);
        Assert.Equal("000123", scan.RawSn);
        await fixture.Service.ProcessOnceAsync(default);
        Assert.Equal(1, fixture.Collector.Captures);
        await using (var verify = fixture.Runtime.CreateDbContext())
        {
            var record = await verify.TraceabilityRecords.SingleAsync();
            Assert.Equal("000123", record.Sn);
            Assert.Equal("000123", record.RawSn);
            Assert.Equal("000123", record.NormalizedSn);
            Assert.Equal("Text", record.SnPath);
            Assert.Equal("CYC-100", record.CycleNo);
            Assert.False(record.Acknowledged);
            var attempt = await verify.TraceabilityAttempts.SingleAsync();
            Assert.Equal("CYC-100", attempt.CycleNo);
            Assert.Equal("000123", attempt.RawSn);
            Assert.Equal("000123", attempt.NormalizedSn);
            Assert.False(attempt.Acknowledged);
            Assert.Contains("回写应答超时", attempt.Error);
            Assert.Contains("首次入库后回写应答超时", attempt.Reason);
        }

        // 首次入库后回写超时：同循环重试不再采集/入库，找回原记录并留下第二次尝试。
        fixture.Collector.FailReply = false;
        await fixture.Service.ProcessOnceAsync(default);
        await using (var verify = fixture.Runtime.CreateDbContext())
        {
            var record = await verify.TraceabilityRecords.SingleAsync();
            Assert.True(record.Acknowledged);
            Assert.Equal("CYC-100", record.CycleNo);
            var attempts = await verify.TraceabilityAttempts.ToListAsync();
            Assert.Equal(2, attempts.Count);
            var first = attempts.Single(row => row.Kind == TraceabilityAttemptKind.Capture);
            var retry = attempts.Single(row => row.Kind == TraceabilityAttemptKind.ReplyRetry);
            Assert.Contains("回写应答超时", first.Error);
            Assert.Equal(record.Id, retry.RetryOfRecordId);
            Assert.Equal(first.Id, retry.RetryOfAttemptId);
            Assert.Equal(record.Id, retry.RecordId);
            Assert.Equal("CYC-100", retry.CycleNo);
            Assert.Contains("同循环重试", retry.Reason);
            Assert.True(retry.Acknowledged);
        }
        Assert.Equal(1, fixture.Collector.Captures);

        // 原记录已关闭后再次收到相同循环号：仍找回原记录，作为 Retry 尝试留痕，不追加记录。
        fixture.Collector.Trigger(1);
        await fixture.Service.ScanAsync(fixture.Job.Id, "000123", TraceabilityRunKind.Normal, null, "CYC-100", default);
        await fixture.Service.ProcessOnceAsync(default);
        await using (var verify = fixture.Runtime.CreateDbContext())
        {
            Assert.Single(await verify.TraceabilityRecords.ToListAsync());
            var retry = await verify.TraceabilityAttempts.SingleAsync(row => row.Kind == TraceabilityAttemptKind.Retry);
            Assert.Contains("相同循环", retry.Reason);
            Assert.Equal(2, retry.Reply);
            Assert.True(retry.Acknowledged);
        }
        Assert.Equal(1, fixture.Collector.Captures);

        // 返工新循环：追加新记录，并保留原始记录关联。
        long originalId;
        await using (var verify = fixture.Runtime.CreateDbContext())
            originalId = (await verify.TraceabilityRecords.SingleAsync()).Id;
        fixture.Collector.Trigger(1);
        await fixture.Service.ScanAsync(fixture.Job.Id, "000123", TraceabilityRunKind.Rework, originalId, "CYC-101", default);
        await fixture.Service.ProcessOnceAsync(default);
        await using (var verify = fixture.Runtime.CreateDbContext())
        {
            var records = await verify.TraceabilityRecords.OrderBy(row => row.Id).ToListAsync();
            Assert.Equal(2, records.Count);
            var rework = records[1];
            Assert.Equal("000123", rework.Sn);
            Assert.Equal("000123", rework.RawSn);
            Assert.Equal("000123", rework.NormalizedSn);
            Assert.Equal("Text", rework.SnPath);
            Assert.Equal("CYC-101", rework.CycleNo);
            Assert.Equal(TraceabilityRunKind.Rework, rework.RunKind);
            Assert.Equal(originalId, rework.OriginalRecordId);
            var reworkAttempt = await verify.TraceabilityAttempts.SingleAsync(row => row.CycleNo == "CYC-101");
            Assert.Equal(TraceabilityAttemptKind.Rework, reworkAttempt.Kind);
            Assert.Contains("返工新循环", reworkAttempt.Reason);
            Assert.True(reworkAttempt.Acknowledged);
        }
        Assert.Equal(2, fixture.Collector.Captures);
    }

    [Fact]
    public async Task RepeatedReplyRetryRecordsAttemptAndRetryReasons()
    {
        await using var fixture = await Fixture.CreateAsync(TraceabilitySnSource.WebScan);
        fixture.Collector.Trigger(1);
        fixture.Collector.FailReply = true;
        await fixture.Service.ScanAsync(fixture.Job.Id, "000123", TraceabilityRunKind.Normal, null, "CYC-200", default);
        await fixture.Service.ProcessOnceAsync(default);
        await fixture.Service.ProcessOnceAsync(default);
        await using (var verify = fixture.Runtime.CreateDbContext())
        {
            var attempts = await verify.TraceabilityAttempts.ToListAsync();
            Assert.Equal(2, attempts.Count);
            var retry = attempts.Single(row => row.Kind == TraceabilityAttemptKind.ReplyRetry);
            Assert.Equal(1, retry.RetryCount);
            Assert.Contains("第 1 次重试失败", retry.Reason);
            Assert.False(retry.Acknowledged);
            Assert.NotNull(retry.Error);
        }

        fixture.Collector.FailReply = false;
        await fixture.Service.ProcessOnceAsync(default);
        await using (var verify = fixture.Runtime.CreateDbContext())
        {
            var record = await verify.TraceabilityRecords.SingleAsync();
            Assert.True(record.Acknowledged);
            var attempts = await verify.TraceabilityAttempts.ToListAsync();
            Assert.Equal(2, attempts.Count);
            var retry = attempts.Single(row => row.Kind == TraceabilityAttemptKind.ReplyRetry);
            Assert.True(retry.Acknowledged);
            Assert.Equal(2, retry.RetryCount);
            Assert.Contains("第 2 次重试", retry.Reason);
            Assert.Null(retry.Error);
        }
        Assert.Equal(1, fixture.Collector.Captures);
    }

    [Fact]
    public async Task PlcCycleTagAssociatesWholeCycleAndDistinguishesRetryFromNewCycle()
    {
        await using var fixture = await Fixture.CreateAsync(TraceabilitySnSource.Plc);
        await using (var db = fixture.Factory.CreateDbContext())
        {
            var job = await db.TraceabilityJobs.SingleAsync();
            job.CycleTagId = 5;
            await db.SaveChangesAsync();
        }
        await fixture.ReloadAsync();
        await using var runtime = fixture.Runtime.CreateDbContext();
        fixture.Collector.CycleNo = 77;
        await fixture.Service.ProcessOnceAsync(default);
        await using (var verify = fixture.Runtime.CreateDbContext())
        {
            var record = await verify.TraceabilityRecords.SingleAsync();
            Assert.Equal("12345", record.Sn);
            Assert.Equal("12345", record.RawSn);
            Assert.Equal("Numeric", record.SnPath);
            Assert.Equal("77", record.CycleNo);
            var attempt = await verify.TraceabilityAttempts.SingleAsync();
            Assert.Equal("77", attempt.CycleNo);
            Assert.Equal(record.Id, attempt.RecordId);
        }

        // 同一循环号再次触发：找回原记录，不重复入库。
        fixture.Collector.Trigger(1);
        await fixture.Service.ProcessOnceAsync(default);
        await using (var verify = fixture.Runtime.CreateDbContext())
        {
            Assert.Single(await verify.TraceabilityRecords.ToListAsync());
            var attempts = await verify.TraceabilityAttempts.OrderBy(row => row.StartedTs).ThenBy(row => row.Kind).ToListAsync();
            Assert.Equal(2, attempts.Count);
            var retry = attempts.Single(row => row.Kind == TraceabilityAttemptKind.Retry);
            Assert.Equal("77", retry.CycleNo);
            Assert.Equal(2, retry.Reply);
            Assert.Contains("相同循环", retry.Reason);
        }
        Assert.Equal(1, fixture.Collector.Captures);

        // 新循环号：追加新记录。
        fixture.Collector.CycleNo = 78;
        fixture.Collector.Trigger(1);
        await fixture.Service.ProcessOnceAsync(default);
        await using (var verify = fixture.Runtime.CreateDbContext())
        {
            var records = await verify.TraceabilityRecords.OrderBy(row => row.Id).ToListAsync();
            Assert.Equal(2, records.Count);
            Assert.Equal("78", records[1].CycleNo);
        }
        Assert.Equal(2, fixture.Collector.Captures);
    }

    [Fact]
    public async Task DatabaseCommitFailureRepliesThreeAndStoresNoProductionRecord()
    {
        await using var fixture = await Fixture.CreateAsync(TraceabilitySnSource.Plc);
        await using var runtime = fixture.Runtime.CreateDbContext();
        fixture.Failure.Enabled = true;
        await fixture.Service.ProcessOnceAsync(default);
        await using var db = fixture.Factory.CreateDbContext();
        Assert.Equal([3], fixture.Collector.Replies);
        Assert.Empty(await runtime.TraceabilityRecords.ToListAsync());
        Assert.Equal(3, (await runtime.TraceabilityAttempts.SingleAsync()).Reply);
    }

    [Fact]
    public async Task InvalidDataRepliesThree()
    {
        await using var fixture = await Fixture.CreateAsync(TraceabilitySnSource.Plc);
        await using var runtime = fixture.Runtime.CreateDbContext();
        fixture.Collector.BadData = true;
        await fixture.Service.ProcessOnceAsync(default);
        Assert.Equal([3], fixture.Collector.Replies);
        await using var db = fixture.Factory.CreateDbContext();
        Assert.Empty(await runtime.TraceabilityRecords.ToListAsync());
    }

    [Fact]
    public async Task DuplicateSnWithinWindowRepliesThreeAndStoresNoRecord()
    {
        await using var fixture = await Fixture.CreateAsync(TraceabilitySnSource.Plc);
        await using var runtime = fixture.Runtime.CreateDbContext();
        await using (var db = fixture.Factory.CreateDbContext())
        {
            var job = await db.TraceabilityJobs.SingleAsync();
            job.DuplicateCheckEnabled = true;
            await db.SaveChangesAsync();
        }
        await fixture.Service.ProcessOnceAsync(default);
        fixture.Collector.Trigger(1);
        await fixture.Service.ProcessOnceAsync(default);
        await using var read = fixture.Factory.CreateDbContext();
        Assert.Equal([2, 3], fixture.Collector.Replies);
        Assert.Single(await runtime.TraceabilityRecords.ToListAsync());
        var failed = await runtime.TraceabilityAttempts.SingleAsync(attempt => attempt.Error != null);
        Assert.Contains("重码", failed.Error);
    }

    [Fact]
    public async Task DuplicateSnOlderThanWindowIsAccepted()
    {
        await using var fixture = await Fixture.CreateAsync(TraceabilitySnSource.Plc);
        await using var runtime = fixture.Runtime.CreateDbContext();
        await using (var db = fixture.Factory.CreateDbContext())
        {
            var job = await db.TraceabilityJobs.SingleAsync();
            job.DuplicateCheckEnabled = true;
            await db.SaveChangesAsync();
        }
        await fixture.Service.ProcessOnceAsync(default);
        await using (var db = fixture.Factory.CreateDbContext())
        {
            var record = await runtime.TraceabilityRecords.SingleAsync();
            record.Ts = ScadaTime.NowMs() - TraceabilityService.DefaultDuplicateCheckWindowDays * 24L * 60 * 60 * 1000 - 1000;
            await runtime.SaveChangesAsync();
            Assert.Single(await runtime.TraceabilityRecords.ToListAsync());
        }
        fixture.Collector.Trigger(1);
        await fixture.Service.ProcessOnceAsync(default);
        await using var read = fixture.Factory.CreateDbContext();
        Assert.Equal([2, 2], fixture.Collector.Replies);
        Assert.Equal(2, await runtime.TraceabilityRecords.CountAsync());
    }

    [Fact]
    public async Task DuplicateSnIsAcceptedWhenCheckIsDisabled()
    {
        await using var fixture = await Fixture.CreateAsync(TraceabilitySnSource.Plc);
        await using var runtime = fixture.Runtime.CreateDbContext();
        await fixture.Service.ProcessOnceAsync(default);
        fixture.Collector.Trigger(1);
        await fixture.Service.ProcessOnceAsync(default);
        await using var db = fixture.Factory.CreateDbContext();
        Assert.Equal([2, 2], fixture.Collector.Replies);
        Assert.Equal(2, await runtime.TraceabilityRecords.CountAsync());
    }

    [Fact]
    public async Task ScanSourcesAreMutuallyExclusiveAndPendingSnCannotBeOverwritten()
    {
        await using var fixture = await Fixture.CreateAsync(TraceabilitySnSource.WebScan);
        await using var runtime = fixture.Runtime.CreateDbContext();
        await fixture.Service.ScanAsync(fixture.Job.Id, "FIRST", default);
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Service.ScanAsync(fixture.Job.Id, "SECOND", default));
        fixture.Job.SnTagIdsJson = "[2]";
        Assert.Contains(fixture.Service.Validate(fixture.Job), error => error.Contains("不能同时配置"));
        fixture.Job.SnSource = TraceabilitySnSource.Plc;
        fixture.Job.SnTagIdsJson = "[1]";
        Assert.NotEmpty(fixture.Service.Validate(fixture.Job));
    }

    [Fact]
    public async Task ReplyGoesThroughControlLoopWithServiceCommandId()
    {
        await using var fixture = await Fixture.CreateAsync(TraceabilitySnSource.Plc);
        await fixture.Service.ProcessOnceAsync(default);
        Assert.Equal([2], fixture.Collector.Replies);
        var context = Assert.Single(fixture.Collector.WriteContexts);
        Assert.True(context.Service);
        Assert.Equal("traceability", context.UserName);
        await using var runtime = fixture.Runtime.CreateDbContext();
        var attempt = await runtime.TraceabilityAttempts.SingleAsync();
        Assert.Equal(TraceabilityService.TraceabilityCommandId(attempt.Id, 2), context.RequestId);
        Assert.True(await runtime.OperationLogs.AnyAsync(log => log.Action.StartsWith("控制写入") && log.UserName == "traceability"));
    }

    [Fact]
    public async Task ReplyIsRefusedAndAuditedWhenDeviceIsLocal()
    {
        await using var fixture = await Fixture.CreateAsync(TraceabilitySnSource.Plc);
        int deviceId;
        await using (var db = fixture.Factory.CreateDbContext())
            deviceId = await db.Devices.Select(x => x.Id).SingleAsync();
        await using (var runtime = fixture.Runtime.CreateDbContext())
        {
            runtime.DeviceControlStates.Add(new DeviceControlState
            {
                DeviceId = deviceId, Mode = DeviceControlMode.Local, Reason = "现场", ChangedTs = ScadaTime.NowMs(), ChangedBy = "tech"
            });
            await runtime.SaveChangesAsync();
        }
        await fixture.Service.ProcessOnceAsync(default);
        Assert.Empty(fixture.Collector.Replies);
        var status = fixture.Service.Status(fixture.Job.Id);
        Assert.Equal("awaitingReply", status.State);
        Assert.Contains("就地", status.Error);
        await using var logs = fixture.Runtime.CreateDbContext();
        Assert.True(await logs.OperationLogs.AnyAsync(log => log.Action.StartsWith("控制被拒绝") && log.UserName == "traceability"));
        Assert.False(await logs.TraceabilityAttempts.AnyAsync(attempt => attempt.Acknowledged));
    }

    [Fact]
    public async Task ReplyIsRefusedAndAuditedWhenLockoutIsActive()
    {
        await using var fixture = await Fixture.CreateAsync(TraceabilitySnSource.Plc);
        int deviceId;
        await using (var db = fixture.Factory.CreateDbContext())
            deviceId = await db.Devices.Select(x => x.Id).SingleAsync();
        await using (var runtime = fixture.Runtime.CreateDbContext())
        {
            runtime.ControlLockouts.Add(new ControlLockout
            {
                DeviceId = deviceId, Kind = ControlLockoutKind.NoOperate, Reason = "检修挂牌", PlacedBy = "tech", PlacedTs = ScadaTime.NowMs()
            });
            await runtime.SaveChangesAsync();
        }
        await fixture.Service.ProcessOnceAsync(default);
        Assert.Empty(fixture.Collector.Replies);
        var status = fixture.Service.Status(fixture.Job.Id);
        Assert.Equal("awaitingReply", status.State);
        Assert.Contains("挂牌", status.Error);
        await using var logs = fixture.Runtime.CreateDbContext();
        Assert.True(await logs.OperationLogs.AnyAsync(log => log.Action.StartsWith("控制被拒绝") && log.UserName == "traceability"));
    }

    [Fact]
    public async Task MissingSnAttemptIsClassifiedAndKeepsJobSnapshot()
    {
        await using var fixture = await Fixture.CreateAsync(TraceabilitySnSource.WebScan);
        await using var runtime = fixture.Runtime.CreateDbContext();
        await fixture.Service.ProcessOnceAsync(default);
        var attempt = await runtime.TraceabilityAttempts.SingleAsync();
        Assert.Equal(TraceabilityFailureKind.MissingSn, attempt.FailureKind);
        Assert.Equal(3, attempt.Reply);
        Assert.Null(attempt.Sn);
        Assert.Equal("station", attempt.JobName);
        Assert.Equal(Area.DefaultId, attempt.AreaId);
        Assert.NotNull(attempt.DeviceId);
    }

    [Fact]
    public async Task DuplicateAttemptKeepsOriginalRecordReferenceAndWindow()
    {
        await using var fixture = await Fixture.CreateAsync(TraceabilitySnSource.Plc);
        await using var runtime = fixture.Runtime.CreateDbContext();
        await using (var db = fixture.Factory.CreateDbContext())
        {
            var job = await db.TraceabilityJobs.SingleAsync();
            job.DuplicateCheckEnabled = true;
            await db.SaveChangesAsync();
        }
        await fixture.Service.ProcessOnceAsync(default);
        var first = await runtime.TraceabilityRecords.SingleAsync();
        fixture.Collector.Trigger(1);
        await fixture.Service.ProcessOnceAsync(default);
        var failed = await runtime.TraceabilityAttempts.SingleAsync(attempt => attempt.FailureKind == TraceabilityFailureKind.Duplicate);
        Assert.Equal(first.Id, failed.DuplicateOfRecordId);
        Assert.Equal(TraceabilityService.DefaultDuplicateCheckWindowDays, failed.WindowDays);
        Assert.Equal("12345", failed.Sn);
    }

    [Fact]
    public async Task ReworkRequiresMatchingOriginalAndBypassesDuplicateCheck()
    {
        await using var fixture = await Fixture.CreateAsync(TraceabilitySnSource.WebScan);
        await using var runtime = fixture.Runtime.CreateDbContext();
        await using (var db = fixture.Factory.CreateDbContext())
        {
            var job = await db.TraceabilityJobs.SingleAsync();
            job.DuplicateCheckEnabled = true;
            await db.SaveChangesAsync();
        }
        await fixture.Service.ScanAsync(fixture.Job.Id, "REWORK-1", default);
        await fixture.Service.ProcessOnceAsync(default);
        var first = await runtime.TraceabilityRecords.SingleAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Service.ScanAsync(fixture.Job.Id, "REWORK-1", TraceabilityRunKind.Rework, null, default));
        await fixture.Service.ScanAsync(fixture.Job.Id, "REWORK-1", default);
        fixture.Collector.Trigger(1);
        await fixture.Service.ProcessOnceAsync(default);
        Assert.Equal(3, (await runtime.TraceabilityAttempts.OrderByDescending(attempt => attempt.StartedTs).FirstAsync()).Reply);
        await fixture.Service.ScanAsync(fixture.Job.Id, "REWORK-1", TraceabilityRunKind.Rework, first.Id, default);
        fixture.Collector.Trigger(1);
        await fixture.Service.ProcessOnceAsync(default);
        var records = await runtime.TraceabilityRecords.OrderBy(record => record.Id).ToListAsync();
        Assert.Equal(2, records.Count);
        Assert.Equal(TraceabilityRunKind.Rework, records[1].RunKind);
        Assert.Equal(first.Id, records[1].OriginalRecordId);
    }

    [Fact]
    public async Task CaptureCarriesRevisionSourceSamplingTimeAndPointQuality()
    {
        await using var fixture = await Fixture.CreateAsync(TraceabilitySnSource.Plc);
        await using var runtime = fixture.Runtime.CreateDbContext();
        await fixture.Service.ProcessOnceAsync(default);
        var record = await runtime.TraceabilityRecords.SingleAsync();
        Assert.Equal(1, record.JobRevision);
        Assert.Equal(TraceabilitySnSource.Plc, record.SnSource);
        Assert.NotNull(record.SampledTs);
        Assert.All(TraceabilityService.Values(record), value =>
        {
            Assert.NotNull(value.Ts);
            Assert.Equal(TagQuality.Good, value.Quality);
            Assert.False(value.Simulated);
        });
    }

        private sealed class CommitFailure : SaveChangesInterceptor
    {
        public bool Enabled { get; set; }
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Enabled && eventData.Context!.ChangeTracker.Entries<TraceabilityRecord>().Any(entry => entry.State == EntityState.Added))
                throw new IOException("Database commit failed.");
            return ValueTask.FromResult(result);
        }
    }

    private sealed class Factory(SqliteConnection connection) : IDbContextFactory<ConfigDbContext>
    {
        public ConfigDbContext CreateDbContext() => new(new DbContextOptionsBuilder<ConfigDbContext>().UseSqlite(connection).Options);
    }

    private sealed class RuntimeFactory(string path, CommitFailure failure) : IDbContextFactory<RuntimeDbContext>
    {
        public CommitFailure Failure => failure;
        public RuntimeDbContext CreateDbContext() => new(new DbContextOptionsBuilder<RuntimeDbContext>().UseSqlite($"Data Source={path};Pooling=False").AddInterceptors(failure).Options);
        public Task<RuntimeDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
    }

    private sealed class FakeCollector(RealtimeCache cache) : ICollectorControl
    {
        public bool FailReply { get; set; }
        public bool BadData { get; set; }
        public bool Simulated { get; set; }
        public double CycleNo { get; set; } = 1001;
        public int Captures { get; private set; }
        public List<int> Replies { get; } = [];
        public List<CollectorCommandContext> WriteContexts { get; } = [];
        private double _trigger = 1;
        public void Trigger(double value) { _trigger = value; cache.Set(new(1, value, TagQuality.Good, ScadaTime.NowMs())); }
        public IReadOnlyList<CollectorDeviceStatus> GetStatuses() => [];
        public void RequestReload() { }
        public Task<IReadOnlyList<TagValue>> ReadAsync(int deviceId, IReadOnlyList<int> tagIds, CancellationToken cancellationToken = default)
        {
            if (tagIds.Count > 1) Captures++;
            return Task.FromResult<IReadOnlyList<TagValue>>(tagIds.Select(id => new TagValue(id,
                id == 1 ? _trigger : id == 2 ? 12345 : id == 3 ? 12.3 : id == 4 ? 220 : CycleNo,
                BadData && id == 3 ? TagQuality.Bad : TagQuality.Good, ScadaTime.NowMs(), Simulated: Simulated)).ToArray());
        }
        public Task<CommandExecutionResult> WriteAsync(int deviceId, Tag tag, double value, CancellationToken cancellationToken = default)
            => WriteIdentifiedAsync(deviceId, tag, value, new CollectorCommandContext(null, null, "test"), cancellationToken);

        public Task<CommandExecutionResult> WriteIdentifiedAsync(int deviceId, Tag tag, double value, CollectorCommandContext context, CancellationToken cancellationToken = default)
        {
            WriteContexts.Add(context);
            Replies.Add((int)value);
            if (FailReply) return Task.FromResult(new CommandExecutionResult(false, "Reply failed."));
            Trigger(value);
            return Task.FromResult(new CommandExecutionResult(true, "ok", value));
        }
    }

    private sealed class Fixture(string root, SqliteConnection connection, Factory factory, IDbContextFactory<RuntimeDbContext> runtime, ConfigSnapshot config, RealtimeCache cache, FakeCollector collector, TraceabilityJob job) : IAsyncDisposable
    {
        public Factory Factory => factory;
        public IDbContextFactory<RuntimeDbContext> Runtime => runtime;
        public CommitFailure Failure => ((RuntimeFactory)runtime).Failure;
        public FakeCollector Collector => collector;
        public TraceabilityJob Job => job;
        public Task ReloadAsync() => config.ReloadAsync();
        public TraceabilityService Service { get; private set; } = null!;
        public TraceabilityService NewService()
        {
            var commands = new ControlCommandService(config, collector, cache, factory, runtime, NullLogger<ControlCommandService>.Instance, role: new StandaloneNodeRole());
            return new(factory, runtime, config, cache, collector, commands, new StandaloneNodeRole(), NullLogger<TraceabilityService>.Instance);
        }
        public static async Task<Fixture> CreateAsync(TraceabilitySnSource source)
        {
            var root = Path.Combine(Path.GetTempPath(), "scada-trace-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var connection = new SqliteConnection($"Data Source={Path.Combine(root, "scada.db")};Pooling=False");
            await connection.OpenAsync();
            var factory = new Factory(connection);
            var runtimePath = Path.Combine(root, "runtime.db");
            TestRuntime.Factory(runtimePath);
            var runtime = new RuntimeFactory(runtimePath, new CommitFailure());
            await using var db = factory.CreateDbContext();
            await db.Database.MigrateAsync();
            var device = new Device { Name = "PLC", Enabled = true, AreaId = Area.DefaultId };
            db.Devices.Add(device); await db.SaveChangesAsync();
            var tags = Enumerable.Range(1, 5).Select(id => new Tag { Id = id, Name = $"point-{id}", DeviceId = device.Id, DataType = TagDataType.UInt16, Writable = id == 1 }).ToArray();
            db.Tags.AddRange(tags); await db.SaveChangesAsync();
            var job = new TraceabilityJob { Name = "station", Enabled = true, TriggerTagId = 1, SnSource = source,
                SnTagIdsJson = source == TraceabilitySnSource.Plc ? "[2]" : "[]",
                FieldsJson = JsonSerializer.Serialize(new[] { new TraceabilityField("Current", 3), new TraceabilityField("Voltage", 4) }, TraceabilityService.Json) };
            db.TraceabilityJobs.Add(job); await db.SaveChangesAsync();
            var snapshot = new ConfigSnapshot(factory); await snapshot.ReloadAsync();
            var cache = new RealtimeCache();
            var collector = new FakeCollector(cache); collector.Trigger(1);
            var fixture = new Fixture(root, connection, factory, runtime, snapshot, cache, collector, job);
            fixture.Service = fixture.NewService();
            return fixture;
        }
        public async ValueTask DisposeAsync()
        {
            Service.Dispose();
            await connection.DisposeAsync();
            SqliteConnection.ClearAllPools();
            try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { /* 句柄释放失败不影响断言 */ }
        }
    }
}
