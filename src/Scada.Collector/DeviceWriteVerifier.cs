using System.Diagnostics;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Observability;
using Scada.Core.Protocols;

namespace Scada.Collector;

/// <summary>
/// 写命令的回读校验：写入原始值 → 按单测点计划回读 → 质量/工程量/持久记录校验 → 发布。
/// 与协议无关；驱动只负责 Write/Read，失败分类与结果未知口径统一在这里。
/// 现场反馈受 PLC 扫描周期影响时，只在驱动声明的回读延迟窗口内做只读复核，
/// 底层写操作始终只有一次，原命令编号不变。
/// </summary>
internal sealed class DeviceWriteVerifier(
    Device device,
    IDeviceDriver driver,
    IReadPlanBuilder planBuilder,
    IRealtimeCache cache,
    ICollectorJournal? journal,
    DeviceDiagnostics diagnostics,
    Action<TagValue> publish,
    Func<Tag, double, TagQuality, long, long?, string?, string?, TagValue> snapshot,
    DriverCapabilities? capabilities = null)
{
    private const int ReadBackRecheckIntervalMs = 20;
    private readonly DriverCapabilities _capabilities = capabilities ?? DriverCapabilities.Default;

    public async Task<double> WriteAndVerifyAsync(Tag tag, double value, CancellationToken cancellationToken, Guid? commandId = null)
    {
        if (!CommandValuePolicy.TryGetRawValue(tag, value, out var expectedRaw, out var error))
            throw CommandFailure.Tag(new InvalidOperationException(error), GatewayCommandOutcome.NotSent);

        var writeStarted = Stopwatch.GetTimestamp();
        using var writeActivity = StartActivity("collector.write", "write", tag, commandId);
        try
        {
            await driver.WriteAsync(device, tag, expectedRaw, cancellationToken);
            writeActivity?.SetStatus(ActivityStatusCode.Ok);
        }
        catch (Exception ex)
        {
            writeActivity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            throw;
        }
        finally { diagnostics.Stage(CollectorStage.Transport, Stopwatch.GetElapsedTime(writeStarted).TotalMilliseconds); }

        var verifyPlan = planBuilder.Build(device, new[] { tag });
        var readbackStarted = Stopwatch.GetTimestamp();
        using var readbackActivity = StartActivity("collector.readback", "readback", tag, commandId);
        RawTagValue? feedback;
        try
        {
            feedback = await ReadBackAsync(tag, verifyPlan, expectedRaw, null, text: false, commandId, cancellationToken);
            readbackActivity?.SetStatus(ActivityStatusCode.Ok);
        }
        catch (Exception ex)
        {
            readbackActivity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            throw;
        }
        finally { diagnostics.Stage(CollectorStage.ReadBack, Stopwatch.GetElapsedTime(readbackStarted).TotalMilliseconds); }

        if (feedback is null) throw CommandFailure.Tag(new IOException("回读失败"), GatewayCommandOutcome.Unknown);
        if (feedback.Quality != TagQuality.Good || !double.IsFinite(feedback.Value))
            throw CommandFailure.Tag(new IOException($"写入已发送，回读质量无效，结果未知：{feedback.Error ?? feedback.Quality.ToString()}"), GatewayCommandOutcome.Unknown);
        var raw = feedback.Value;

        var decodeStarted = Stopwatch.GetTimestamp();
        var engineering = tag.DataType == TagDataType.Bool
            ? raw
            : raw * tag.Scale + tag.Offset;
        if (!double.IsFinite(engineering))
        {
            diagnostics.Stage(CollectorStage.Decode, Stopwatch.GetElapsedTime(decodeStarted).TotalMilliseconds);
            throw CommandFailure.Tag(new IOException("写入已发送，回读工程量无效，结果未知"), GatewayCommandOutcome.Unknown);
        }

        var ts = ScadaTime.NowMs();
        // 与轮询共用同一快照构造：数值回读同样保留仿真标记、来源、代次与序号。
        var tagValue = snapshot(tag, engineering, TagQuality.Good, ts, feedback.SourceTs, null, null);
        diagnostics.Stage(CollectorStage.Decode, Stopwatch.GetElapsedTime(decodeStarted).TotalMilliseconds);
        var accept = TagValueOrdering.ShouldAccept(cache.Get(tag.Id), tagValue);
        if (accept)
        {
            if (journal is not null)
            {
                try { await journal.AppendAsync(device.Id, new[] { tagValue }, cancellationToken); }
                catch (Exception ex) when (ex is not OperationCanceledException) { throw CommandFailure.Tag(new IOException($"写入已发送，回读已取得，但持久记录失败；请检查现场反馈：{ex.Message}", ex), GatewayCommandOutcome.Unknown); }
            }
            cache.Set(tagValue);
            diagnostics.Point(tagValue, raw);
            publish(tagValue);
        }

        if (!CommandValuePolicy.Matches(tag, expectedRaw, raw))
            throw CommandFailure.Tag(new IOException($"回读不匹配：目标 {value:0.######}，实际 {engineering:0.######}，请检查设备"), GatewayCommandOutcome.Failed);
        return engineering;
    }

    public async Task<string> WriteTextAndVerifyAsync(Tag tag, string text, CancellationToken cancellationToken, Guid? commandId = null)
    {
        var bytes = System.Text.Encoding.UTF8.GetByteCount(text);
        if (bytes > tag.TextLength)
            throw CommandFailure.Tag(new InvalidOperationException($"文本为 {bytes} 字节，超过测点长度 {tag.TextLength} 字节"), GatewayCommandOutcome.NotSent);

        var writeStarted = Stopwatch.GetTimestamp();
        using var writeActivity = StartActivity("collector.write", "write_text", tag, commandId);
        try
        {
            await driver.WriteTextAsync(device, tag, text, cancellationToken);
            writeActivity?.SetStatus(ActivityStatusCode.Ok);
        }
        catch (Exception ex)
        {
            writeActivity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            throw;
        }
        finally { diagnostics.Stage(CollectorStage.Transport, Stopwatch.GetElapsedTime(writeStarted).TotalMilliseconds); }

        var verifyPlan = planBuilder.Build(device, new[] { tag });
        var readbackStarted = Stopwatch.GetTimestamp();
        using var readbackActivity = StartActivity("collector.readback", "readback_text", tag, commandId);
        RawTagValue? feedback;
        try
        {
            feedback = await ReadBackAsync(tag, verifyPlan, null, text, text: true, commandId, cancellationToken);
            readbackActivity?.SetStatus(ActivityStatusCode.Ok);
        }
        catch (Exception ex)
        {
            readbackActivity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            throw;
        }
        finally { diagnostics.Stage(CollectorStage.ReadBack, Stopwatch.GetElapsedTime(readbackStarted).TotalMilliseconds); }

        if (feedback is null) throw CommandFailure.Tag(new IOException("回读失败"), GatewayCommandOutcome.Unknown);
        if (feedback.Quality != TagQuality.Good || feedback.Text is null)
            throw CommandFailure.Tag(new IOException($"写入已发送，回读质量无效，结果未知：{feedback.Error ?? feedback.Quality.ToString()}"), GatewayCommandOutcome.Unknown);

        var decodeStarted = Stopwatch.GetTimestamp();
        var ts = ScadaTime.NowMs();
        // 文本回读与数值回读走同一构造，仿真标记口径一致。
        var tagValue = snapshot(tag, 0, TagQuality.Good, ts, feedback.SourceTs, null, feedback.Text);
        diagnostics.Stage(CollectorStage.Decode, Stopwatch.GetElapsedTime(decodeStarted).TotalMilliseconds);
        var accept = TagValueOrdering.ShouldAccept(cache.Get(tag.Id), tagValue);
        if (accept)
        {
            if (journal is not null)
            {
                try { await journal.AppendAsync(device.Id, new[] { tagValue }, cancellationToken); }
                catch (Exception ex) when (ex is not OperationCanceledException) { throw CommandFailure.Tag(new IOException($"写入已发送，回读已取得，但持久记录失败；请检查现场反馈：{ex.Message}", ex), GatewayCommandOutcome.Unknown); }
            }
            cache.Set(tagValue);
            diagnostics.Point(tagValue, null);
            publish(tagValue);
        }

        if (!string.Equals(feedback.Text, text, StringComparison.Ordinal))
            throw CommandFailure.Tag(new IOException($"回读不匹配：目标 \"{text}\"，实际 \"{feedback.Text}\"，请检查设备"), GatewayCommandOutcome.Failed);
        return feedback.Text;
    }

    /// <summary>
    /// 写后回读：先读一次；不匹配且驱动声明了回读延迟窗口时，只在窗口内重复读取复核，
    /// 绝不再次下发写操作。复核事件沿用传入的原命令编号。
    /// </summary>
    private async Task<RawTagValue?> ReadBackAsync(
        Tag tag,
        ReadPlan verifyPlan,
        double? expectedRaw,
        string? expectedText,
        bool text,
        Guid? commandId,
        CancellationToken cancellationToken)
    {
        var windowMs = Math.Max(0, _capabilities.ReadBackDelayMs);
        var started = Stopwatch.GetTimestamp();
        var rechecks = 0;
        while (true)
        {
            var readBack = await driver.ReadAsync(device, verifyPlan, cancellationToken);
            var feedback = readBack.FirstOrDefault(x => x.TagId == tag.Id);
            if (Matches(tag, feedback, expectedRaw, expectedText, text)) return feedback;
            var elapsedMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            if (windowMs <= 0 || elapsedMs >= windowMs) return feedback;
            rechecks++;
            diagnostics.CommandReadbackRecheck(commandId, tag.Id, rechecks, elapsedMs, windowMs);
            var delayMs = (int)Math.Clamp(Math.Min(ReadBackRecheckIntervalMs, windowMs - elapsedMs), 1, ReadBackRecheckIntervalMs);
            await Task.Delay(delayMs, cancellationToken);
        }
    }

    private static bool Matches(Tag tag, RawTagValue? feedback, double? expectedRaw, string? expectedText, bool text)
    {
        if (feedback is null || feedback.Quality != TagQuality.Good) return false;
        if (text)
            return feedback.Text is not null && string.Equals(feedback.Text, expectedText, StringComparison.Ordinal);
        return double.IsFinite(feedback.Value) && expectedRaw is { } expected && CommandValuePolicy.Matches(tag, expected, feedback.Value);
    }

    private Activity? StartActivity(string name, string operation, Tag tag, Guid? commandId)
    {
        var activity = ScadaTelemetry.StartActivity(ScadaTelemetry.Collector, name, ActivityKind.Client);
        activity?.SetTag("scada.protocol", device.Protocol.ToString());
        activity?.SetTag("scada.device_id", device.Id);
        activity?.SetTag("scada.tag_id", tag.Id);
        activity?.SetTag("scada.operation", operation);
        if (commandId is { } id) activity?.SetTag("scada.command_id", id.ToString("D"));
        return activity;
    }
}
