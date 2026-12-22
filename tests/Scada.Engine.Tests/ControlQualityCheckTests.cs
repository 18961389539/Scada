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

public class ControlQualityCheckTests
{
    private sealed class TestConfig : IConfigSnapshot
    {
        private readonly Dictionary<int, Tag> _tags = [];
        private readonly Dictionary<int, Device> _devices = [];

        public TestConfig AddDevice(Device device) { _devices[device.Id] = device; return this; }
        public TestConfig AddTag(Tag tag) { _tags[tag.Id] = tag; return this; }
        public void RemoveTag(int tagId) => _tags.Remove(tagId);

        public IReadOnlyList<Device> Devices => _devices.Values.ToList();
        public IReadOnlyList<Tag> Tags => _tags.Values.ToList();
        public IReadOnlyList<AlarmRule> AlarmRules => [];
        public int Version => 1;
        public long LoadedAt => 0;
        public Task ReloadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public bool TryGetTag(int tagId, out Tag found) => _tags.TryGetValue(tagId, out found!);
        public bool TryGetDevice(int deviceId, out Device found) => _devices.TryGetValue(deviceId, out found!);
    }

    private const long Now = 1_700_000_000_000;

    private static (TestConfig Config, RealtimeCache Cache, ControlConditionValidator Validator, Tag Tag, Device Device) CreateRig(
        bool simulationEnabled = false)
    {
        var device = new Device { Id = 10, Name = "空压站", PollIntervalMs = 5_000, SimulationEnabled = simulationEnabled };
        var tag = new Tag { Id = 1, Name = "气压正常", DeviceId = device.Id, Kind = TagKind.Physical };
        var config = new TestConfig().AddDevice(device).AddTag(tag);
        var cache = new RealtimeCache(config);
        var validator = new ControlConditionValidator(config, cache, () => Now);
        return (config, cache, validator, tag, device);
    }

    private static ControlCommandService CreateService(TestConfig config, RealtimeCache cache, long now, ControlConditionValidator? validator = null) =>
        new(config, null!, cache, null!, null!, NullLogger<ControlCommandService>.Instance,
            Options.Create(new ScadaSettings { ControlFeedbackPollMs = 20, ControlRequireConfirmByDefault = false }),
            conditionValidator: validator ?? new ControlConditionValidator(config, cache, () => now),
            timeProvider: new FixedTimeProvider(now));

    private sealed class FixedTimeProvider(long unixMs) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.FromUnixTimeMilliseconds(unixMs);
        public override long GetTimestamp() => Stopwatch.GetTimestamp();
        public override long TimestampFrequency => Stopwatch.Frequency;
    }

    [Fact]
    public void DescribeQuality_ExplainsCommFailureAndBad()
    {
        var missing = ControlCommandService.DescribeQuality(null);
        Assert.Null(missing.Quality);
        Assert.Equal("尚无采样值", missing.Reason);
        Assert.Null(ControlCommandService.QualityRefusal(null));

        var good = new TagValue(1, 12, TagQuality.Good, 1);
        Assert.Equal(TagQuality.Good, ControlCommandService.DescribeQuality(good).Quality);
        Assert.Null(ControlCommandService.QualityRefusal(good));

        var comm = new TagValue(1, 12, TagQuality.CommFailure, 1, Error: "本机已停采");
        Assert.Equal("通讯中断（本机已停采）", ControlCommandService.DescribeQuality(comm).Reason);
        Assert.Equal("测点通讯中断（本机已停采），不能下发", ControlCommandService.QualityRefusal(comm));

        var bad = new TagValue(1, 12, TagQuality.Bad, 1);
        Assert.Equal("质量无效", ControlCommandService.DescribeQuality(bad).Reason);
        Assert.Equal("测点质量无效，不能下发", ControlCommandService.QualityRefusal(bad));
    }

    [Fact]
    public void SimulatedGood_IsNotOfficialCurrent_UnlessTargetDeviceIsSimulated()
    {
        var live = new Device { Name = "泵", SimulationEnabled = false };
        var drill = new Device { Name = "泵", SimulationEnabled = true };
        var simulated = new TagValue(1, 12, TagQuality.Good, 1, Simulated: true);
        var official = new TagValue(1, 12, TagQuality.Good, 1);

        Assert.Null(ControlCommandService.UsableCurrentValue(simulated, live));
        Assert.Equal(12, ControlCommandService.UsableCurrentValue(simulated, drill));
        Assert.Equal(12, ControlCommandService.UsableCurrentValue(official, live));
        Assert.Equal("当前值为仿真，不能作为正式当前值", ControlCommandService.DescribeQuality(simulated, live).Reason);
        Assert.Null(ControlCommandService.DescribeQuality(simulated, live).Quality);
        Assert.Equal(TagQuality.Good, ControlCommandService.DescribeQuality(simulated, drill).Quality);
        Assert.Null(ControlCommandService.QualityRefusal(simulated));
    }

    [Fact]
    public void ConditionValidator_AcceptsFreshGoodData_AndReusesTagFreshnessLimit()
    {
        var (_, cache, validator, tag, device) = CreateRig();
        var staleAfter = TagFreshness.StaleAfterMs(tag, device);
        Assert.Equal(15_000, staleAfter);
        cache.Set(new TagValue(tag.Id, 1, TagQuality.Good, Now - 1_000));

        var ok = validator.Validate(tag.Id);
        Assert.True(ok.Ok);
        Assert.Equal(1, ok.Value);
        Assert.Equal(staleAfter, ok.StaleAfterMs);
        Assert.Equal(ControlConditionFailure.None, ok.Failure);

        // 恰好等于有效期边界仍有效，超过 1ms 即过期。
        cache.Set(new TagValue(tag.Id, 1, TagQuality.Good, Now - staleAfter));
        Assert.True(validator.Validate(tag.Id).Ok);

        cache.Set(new TagValue(tag.Id, 1, TagQuality.Good, Now - staleAfter - 1));
        var stale = validator.Validate(tag.Id);
        Assert.False(stale.Ok);
        Assert.Equal(ControlConditionFailure.Stale, stale.Failure);
    }

    [Fact]
    public void ConditionValidator_RejectsStaleGoodData_WithNameTimeTimeoutAndReason()
    {
        var (_, cache, validator, tag, device) = CreateRig();
        var staleAfter = TagFreshness.StaleAfterMs(tag, device);
        cache.Set(new TagValue(tag.Id, 1, TagQuality.Good, Now - staleAfter - 5_000));

        var result = validator.Validate(tag.Id);

        Assert.False(result.Ok);
        Assert.Equal(ControlConditionFailure.Stale, result.Failure);
        Assert.Equal("气压正常", result.TagName);
        Assert.Equal(Now - staleAfter - 5_000, result.DataTs);
        Assert.Equal(staleAfter, result.StaleAfterMs);
        Assert.Contains("气压正常", result.Reason);
        Assert.Contains("数据时间", result.Reason);
        Assert.Contains($"有效期 {staleAfter} 毫秒", result.Reason);
        Assert.Contains("已超时 5000 毫秒", result.Reason);
        Assert.Contains("数据已过期", result.Reason);
    }

    [Fact]
    public void ConditionValidator_RejectsDeletedTag_EvenWhenCacheStillHoldsGoodValue()
    {
        var (config, cache, validator, tag, _) = CreateRig();
        cache.Set(new TagValue(tag.Id, 1, TagQuality.Good, Now));
        config.RemoveTag(tag.Id);

        var result = validator.Validate(tag.Id);

        Assert.False(result.Ok);
        Assert.Equal(ControlConditionFailure.TagMissing, result.Failure);
        Assert.Contains($"#{tag.Id}", result.Reason);
        Assert.Contains("不存在或已删除", result.Reason);
    }

    [Fact]
    public void ConditionValidator_RejectsMissingNoValueBadAndUncertain()
    {
        var (config, cache, validator, tag, _) = CreateRig();
        var noValue = validator.Validate(tag.Id);
        Assert.Equal(ControlConditionFailure.NoValue, noValue.Failure);
        Assert.Contains("无有效值", noValue.Reason);

        cache.Set(new TagValue(tag.Id, 1, TagQuality.Bad, Now, Error: "通道故障"));
        var bad = validator.Validate(tag.Id);
        Assert.Equal(ControlConditionFailure.QualityBad, bad.Failure);
        Assert.Contains("Bad", bad.Reason);
        Assert.Contains("通道故障", bad.Reason);
        Assert.Contains("无有效值", bad.Reason);

        cache.Set(new TagValue(tag.Id, 1, TagQuality.Uncertain, Now));
        var uncertain = validator.Validate(tag.Id);
        Assert.Equal(ControlConditionFailure.QualityUncertain, uncertain.Failure);
        Assert.Contains("Uncertain", uncertain.Reason);

        Assert.Equal(ControlConditionFailure.TagMissing, validator.Validate(999).Failure);
        _ = config;
    }

    [Fact]
    public void ConditionValidator_RejectsFutureTimestamp_OutsideTolerance()
    {
        var (_, cache, validator, tag, _) = CreateRig();

        cache.Set(new TagValue(tag.Id, 1, TagQuality.Good, Now + ControlConditionValidator.FutureTimestampToleranceMs));
        Assert.True(validator.Validate(tag.Id).Ok);

        cache.Set(new TagValue(tag.Id, 1, TagQuality.Good, Now + 5_000));
        var future = validator.Validate(tag.Id);

        Assert.False(future.Ok);
        Assert.Equal(ControlConditionFailure.FutureTimestamp, future.Failure);
        Assert.Contains("时间戳异常超前", future.Reason);
        Assert.Contains("超前当前时间 5000 毫秒", future.Reason);
        Assert.Contains("数据时间", future.Reason);
    }

    [Fact]
    public void ConditionValidator_RejectsSimulatedData_UnlessSimulationExplicitlyAllowed()
    {
        var (_, cache, validator, tag, _) = CreateRig(simulationEnabled: false);
        cache.Set(new TagValue(tag.Id, 1, TagQuality.Good, Now, Simulated: true));

        var simulated = validator.Validate(tag.Id);
        Assert.False(simulated.Ok);
        Assert.Equal(ControlConditionFailure.Simulated, simulated.Failure);
        Assert.Contains("气压正常", simulated.Reason);
        Assert.Contains("为仿真值", simulated.Reason);
        Assert.Contains("无法判定", simulated.Reason);
        Assert.True(validator.Validate(tag.Id, allowSimulated: true).Ok);

        // 目标设备本身处于仿真模式时，其仿真值在明确允许的场景（仿真联锁/仿真顺控）可用。
        var (driveConfig, driveCache, driveValidator, driveTag, _) = CreateRig(simulationEnabled: true);
        driveCache.Set(new TagValue(driveTag.Id, 1, TagQuality.Good, Now));
        Assert.Equal(ControlConditionFailure.Simulated, driveValidator.Validate(driveTag.Id).Failure);
        Assert.True(driveValidator.Validate(driveTag.Id, allowSimulated: true).Ok);
        _ = driveConfig;
    }

    [Fact]
    public void ConditionValidator_RejectsNaNInfinityAndNegativeInfinity()
    {
        var (_, cache, validator, tag, _) = CreateRig();

        foreach (var (value, label) in new[] { (double.NaN, "NaN"), (double.PositiveInfinity, "Infinity"), (double.NegativeInfinity, "-Infinity") })
        {
            cache.Set(new TagValue(tag.Id, value, TagQuality.Good, Now));
            var result = validator.Validate(tag.Id);
            Assert.False(result.Ok);
            Assert.Equal(ControlConditionFailure.NonFinite, result.Failure);
            Assert.Contains("数值无效", result.Reason);
            Assert.Contains(label, result.Reason);
            Assert.Contains("数据时间", result.Reason);
        }
    }

    [Fact]
    public void Evaluate_UsesUnifiedValidator_ForAllConditionFailures()
    {
        var (config, cache, _, tag, _) = CreateRig();
        var validator = new ControlConditionValidator(config, cache, () => Now);
        var service = CreateService(config, cache, Now, validator);
        var expression = $"#{tag.Id} > 0";

        cache.Set(new TagValue(tag.Id, 1, TagQuality.Good, Now - 20_000));
        var stale = service.Evaluate(expression);
        Assert.False(stale.Ok);
        Assert.Contains("气压正常", stale.Why);
        Assert.Contains("数据已过期", stale.Why);
        Assert.Contains("数据时间", stale.Why);
        Assert.Contains("已超时 5000 毫秒", stale.Why);

        cache.Set(new TagValue(tag.Id, 1, TagQuality.Good, Now + 10_000));
        var future = service.Evaluate(expression);
        Assert.False(future.Ok);
        Assert.Contains("时间戳异常超前", future.Why);

        cache.Set(new TagValue(tag.Id, double.NaN, TagQuality.Good, Now));
        var nonFinite = service.Evaluate(expression);
        Assert.False(nonFinite.Ok);
        Assert.Contains("数值无效", nonFinite.Why);

        cache.Set(new TagValue(tag.Id, 1, TagQuality.Uncertain, Now));
        var uncertain = service.Evaluate(expression);
        Assert.False(uncertain.Ok);
        Assert.Contains("Uncertain", uncertain.Why);

        cache.Set(new TagValue(tag.Id, 1, TagQuality.Good, Now));
        config.RemoveTag(tag.Id);
        var deleted = service.Evaluate(expression);
        Assert.False(deleted.Ok);
        Assert.Contains("不存在或已删除", deleted.Why);

        // 恢复测点后 Good 且在有效期内的数据正常参与判断。
        config.AddTag(tag);
        Assert.True(service.Evaluate(expression).Ok);

        cache.Set(new TagValue(tag.Id, 1, TagQuality.Good, Now, Simulated: true));
        var simulated = service.Evaluate(expression);
        Assert.False(simulated.Ok);
        Assert.Contains("为仿真值", simulated.Why);
    }

    [Fact]
    public void TryEvaluate_ReturnsNullAndReason_WhenConditionDataIsStaleOrMissing()
    {
        var (config, cache, _, tag, _) = CreateRig();
        var service = CreateService(config, cache, Now);
        var expression = $"#{tag.Id} == 1";

        cache.Set(new TagValue(tag.Id, 1, TagQuality.Good, Now - 60_000));
        var (staleValue, staleWhy) = service.TryEvaluate(expression);
        Assert.Null(staleValue);
        Assert.Contains("数据已过期", staleWhy);
        Assert.Contains("气压正常", staleWhy);

        cache.Set(new TagValue(tag.Id, 1, TagQuality.Good, Now));
        Assert.True(service.TryEvaluate(expression).Value);

        config.RemoveTag(tag.Id);
        var (missingValue, missingWhy) = service.TryEvaluate(expression);
        Assert.Null(missingValue);
        Assert.Contains("不存在或已删除", missingWhy);
    }

    [Fact]
    public async Task WaitAsync_FeedbackWithStaleGoodData_ReturnsStaleImmediately()
    {
        var (config, cache, _, tag, _) = CreateRig();
        var service = CreateService(config, cache, Now);
        cache.Set(new TagValue(tag.Id, 1, TagQuality.Good, Now - 60_000));

        var sw = Stopwatch.StartNew();
        var result = await service.WaitAsync($"#{tag.Id} == 1", TimeSpan.FromSeconds(5), CancellationToken.None);
        sw.Stop();

        Assert.Equal(ControlFeedbackStatus.Stale, result.Status);
        Assert.True(result.Indeterminate);
        Assert.Contains("数据已过期", result.Reason);
        Assert.Contains("气压正常", result.Reason);
        Assert.True(sw.ElapsedMilliseconds < 1_000);

        cache.Set(new TagValue(tag.Id, 1, TagQuality.Good, Now));
        var ok = await service.WaitAsync($"#{tag.Id} == 1", TimeSpan.FromSeconds(1), CancellationToken.None);
        Assert.Equal(ControlFeedbackStatus.Success, ok.Status);
        Assert.True(ok.Ok);
    }
}
