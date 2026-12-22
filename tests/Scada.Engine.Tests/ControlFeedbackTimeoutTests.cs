using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Engine.Control;
using Scada.Engine.Realtime;

namespace Scada.Engine.Tests;

// 评审项 02：控制反馈超时机制验收。超时用单调时间计算，系统时间跳变不影响等待；反馈结果必须明确分类。
public sealed class ControlFeedbackTimeoutTests
{
    private sealed class Snapshot(Tag tag) : IConfigSnapshot
    {
        public IReadOnlyList<Device> Devices => [];
        public IReadOnlyList<Tag> Tags => [tag];
        public IReadOnlyList<AlarmRule> AlarmRules => [];
        public int Version => 1;
        public long LoadedAt => 0;
        public Task ReloadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public bool TryGetTag(int tagId, out Tag found)
        {
            if (tagId == tag.Id) { found = tag; return true; }
            found = null!;
            return false;
        }
        public bool TryGetDevice(int deviceId, out Device device) { device = null!; return false; }
    }

    // 可调 UTC 偏移的时钟；GetTimestamp 仍返回单调计数，用于模拟等待期间系统时间被手动前后调整。
    private sealed class OffsetTimeProvider : TimeProvider
    {
        public TimeSpan Offset { get; set; }
        public override DateTimeOffset GetUtcNow() => System.GetUtcNow() + Offset;
        public override long GetTimestamp() => System.GetTimestamp();
        public override long TimestampFrequency => System.TimestampFrequency;
    }

    private sealed class Harness
    {
        public required int TagId { get; init; }
        public required RealtimeCache Cache { get; init; }
        public required OffsetTimeProvider Clock { get; init; }
        public required ControlCommandService Service { get; init; }

        public void Set(double value, TagQuality quality = TagQuality.Good, long? ts = null, string? error = null, bool simulated = false) =>
            Cache.Set(new TagValue(TagId, value, quality, ts ?? Clock.GetUtcNow().ToUnixTimeMilliseconds(), Error: error, Simulated: simulated));
    }

    private static Harness Create(int pollMs = 20)
    {
        var tag = new Tag { Id = 1, Name = "反馈测点" };
        var config = new Snapshot(tag);
        var cache = new RealtimeCache(config);
        var clock = new OffsetTimeProvider();
        var service = new ControlCommandService(config, null!, cache, null!, null!, NullLogger<ControlCommandService>.Instance,
            Options.Create(new ScadaSettings { ControlFeedbackPollMs = pollMs, ControlRequireConfirmByDefault = false }),
            timeProvider: clock);
        return new Harness { TagId = tag.Id, Cache = cache, Clock = clock, Service = service };
    }

    [Fact]
    public async Task ThreeSecondTimeoutStaysWithin100Ms()
    {
        var h = Create();
        h.Set(0);
        var sw = Stopwatch.StartNew();
        var result = await h.Service.WaitAsync("#1 == 1", TimeSpan.FromMilliseconds(3000), CancellationToken.None);
        sw.Stop();

        Assert.Equal(ControlFeedbackStatus.Timeout, result.Status);
        Assert.False(result.Ok);
        Assert.Contains("3000 毫秒超时", result.Reason);
        Assert.InRange(result.ElapsedMs, 2900, 3100);
        Assert.True(sw.ElapsedMilliseconds >= 2900 && sw.ElapsedMilliseconds < 3500,
            $"内部计时 {result.ElapsedMs}ms，外部计时 {sw.ElapsedMilliseconds}ms，开始 {result.StartedUtc:O}，结束 {result.CompletedUtc:O}");
        Assert.True(result.CompletedUtc >= result.StartedUtc);
    }

    [Fact]
    public async Task SystemClockJumpingForwardOrBackwardDoesNotChangeWaitDuration()
    {
        var h = Create();
        h.Set(0);

        var forward = h.Service.WaitAsync("#1 == 1", TimeSpan.FromMilliseconds(600), CancellationToken.None);
        await Task.Delay(120);
        h.Clock.Offset = TimeSpan.FromHours(1);
        var forwardResult = await forward;
        Assert.Equal(ControlFeedbackStatus.Timeout, forwardResult.Status);
        Assert.InRange(forwardResult.ElapsedMs, 560, 800);

        h.Clock.Offset = TimeSpan.Zero;
        h.Set(0, ts: h.Clock.GetUtcNow().ToUnixTimeMilliseconds());
        var backward = h.Service.WaitAsync("#1 == 1", TimeSpan.FromMilliseconds(600), CancellationToken.None);
        await Task.Delay(120);
        h.Clock.Offset = TimeSpan.FromHours(-1);
        var backwardResult = await backward;
        Assert.Equal(ControlFeedbackStatus.Timeout, backwardResult.Status);
        Assert.InRange(backwardResult.ElapsedMs, 560, 800);
    }

    [Fact]
    public async Task LastPollWaitDoesNotExceedRemainingTimeout()
    {
        var h = Create(pollMs: 100);
        h.Set(0);
        var sw = Stopwatch.StartNew();
        var result = await h.Service.WaitAsync("#1 == 1", TimeSpan.FromMilliseconds(120), CancellationToken.None);
        sw.Stop();

        Assert.Equal(ControlFeedbackStatus.Timeout, result.Status);
        // 若最后一次仍按完整 100ms 轮询，会在 200ms 左右才超时。
        Assert.InRange(sw.ElapsedMilliseconds, 100, 190);
    }

    [Fact]
    public async Task CancellationDuringWaitReturnsCancelledPromptly()
    {
        var h = Create();
        h.Set(0);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        var sw = Stopwatch.StartNew();
        var result = await h.Service.WaitAsync("#1 == 1", TimeSpan.FromSeconds(5), cts.Token);
        sw.Stop();

        Assert.Equal(ControlFeedbackStatus.Cancelled, result.Status);
        Assert.False(result.Ok);
        Assert.Contains("取消", result.Reason);
        Assert.True(sw.ElapsedMilliseconds < 1000);
        Assert.True(result.ElapsedMs < 1000);
    }

    [Fact]
    public async Task InvalidQualityReturnsExplicitReasonImmediately()
    {
        var h = Create();
        h.Set(0, TagQuality.Bad, error: "反馈通道故障");
        var sw = Stopwatch.StartNew();
        var result = await h.Service.WaitAsync("#1 == 1", TimeSpan.FromSeconds(5), CancellationToken.None);
        sw.Stop();

        Assert.Equal(ControlFeedbackStatus.InvalidQuality, result.Status);
        Assert.True(result.Indeterminate);
        Assert.Contains("数据质量", result.Reason);
        Assert.Contains("Bad", result.Reason);
        Assert.Contains("反馈通道故障", result.Reason);
        Assert.True(sw.ElapsedMilliseconds < 1000);
    }

    [Fact]
    public async Task StaleFeedbackReturnsStaleImmediately()
    {
        var h = Create();
        h.Set(0, TagQuality.Good, ts: h.Clock.GetUtcNow().ToUnixTimeMilliseconds() - 60_000);
        var sw = Stopwatch.StartNew();
        var result = await h.Service.WaitAsync("#1 == 1", TimeSpan.FromSeconds(5), CancellationToken.None);
        sw.Stop();

        Assert.Equal(ControlFeedbackStatus.Stale, result.Status);
        Assert.True(result.Indeterminate);
        Assert.Contains("过期", result.Reason);
        Assert.True(sw.ElapsedMilliseconds < 1000);
    }

    [Fact]
    public async Task SuccessAndUnknownAreDistinguished()
    {
        var h = Create();
        h.Set(1);
        var success = await h.Service.WaitAsync("#1 == 1", TimeSpan.FromSeconds(1), CancellationToken.None);
        Assert.Equal(ControlFeedbackStatus.Success, success.Status);
        Assert.True(success.Ok);
        Assert.Equal("", success.Reason);

        h.Set(1, simulated: true);
        var simulated = await h.Service.WaitAsync("#1 == 1", TimeSpan.FromSeconds(1), CancellationToken.None);
        Assert.Equal(ControlFeedbackStatus.Unknown, simulated.Status);
        Assert.True(simulated.Indeterminate);
        Assert.Contains("仿真值", simulated.Reason);

        var missing = await h.Service.WaitAsync("#999 == 1", TimeSpan.FromSeconds(1), CancellationToken.None);
        Assert.Equal(ControlFeedbackStatus.Unknown, missing.Status);
        Assert.Contains("不存在", missing.Reason);

        var invalid = await h.Service.WaitAsync("1 +", TimeSpan.FromSeconds(1), CancellationToken.None);
        Assert.Equal(ControlFeedbackStatus.Unknown, invalid.Status);
    }
}