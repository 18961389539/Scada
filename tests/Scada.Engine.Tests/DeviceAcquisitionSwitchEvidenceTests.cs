using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Scada.Core.Acquisition;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Engine.Acquisition;

namespace Scada.Engine.Tests;

/// <summary>
/// 采集切换的三条验收：切换原因带健康明细、主路径恢复不来回抖动、旧路径迟到回包不能覆盖新路径；
/// 同时核对切换证据里的旧路径最后有效值、新路径首帧与回切条件。
/// </summary>
public sealed class DeviceAcquisitionSwitchEvidenceTests
{
    private static Device Device(int id = 1, string host = "10.0.0.1", int port = 502, string? standbyHost = "10.0.0.2")
    {
        var device = new Device
        {
            Id = id, Name = "泵", Host = host, Port = port,
            FailoverHoldMs = 10_000, SwitchbackHoldMs = 30_000, Enabled = true
        };
        if (!string.IsNullOrWhiteSpace(standbyHost))
            device.AcquisitionPaths.Add(new DeviceAcquisitionPath
            {
                DeviceId = id, SortOrder = 1, Enabled = true, Host = standbyHost, Port = 502
            });
        return device;
    }

    [Fact]
    public void PrimaryRecoveryDoesNotFlapBeforeContinuousSwitchbackHold()
    {
        var device = Device();
        var state = new DeviceAcquisitionState { DeviceId = 1, ActivePath = AcquisitionPathKind.Primary };

        Assert.Null(DeviceAcquisitionPathService.Evaluate(device, state, activeHealthy: false, primaryHealthy: false, now: 1_000));
        Assert.Null(DeviceAcquisitionPathService.Evaluate(device, state, activeHealthy: false, primaryHealthy: false, now: 10_999));
        var failover = DeviceAcquisitionPathService.Evaluate(device, state, activeHealthy: false, primaryHealthy: false, now: 11_000);
        Assert.NotNull(failover);
        Assert.Equal(DeviceAcquisitionRules.LegacyStandbyPathId, failover!.Value.PathId);

        // 进入备路径：一次切换后计时归零，回切必须重新累计主路径的连续健康时间。
        state.ActivePath = AcquisitionPathKind.Standby;
        state.ActivePathId = DeviceAcquisitionRules.LegacyStandbyPathId;
        state.ActiveUnhealthySince = null;
        state.PrimaryHealthySince = null;

        Assert.Null(DeviceAcquisitionPathService.Evaluate(device, state, activeHealthy: true, primaryHealthy: true, now: 12_000));
        Assert.Equal(12_000, state.PrimaryHealthySince);
        Assert.Null(DeviceAcquisitionPathService.Evaluate(device, state, activeHealthy: true, primaryHealthy: true, now: 41_999));

        // 保持期内主路径短暂恢复又掉线一次：连续健康计时清零，不能在 42s 时切回。
        Assert.Null(DeviceAcquisitionPathService.Evaluate(device, state, activeHealthy: true, primaryHealthy: false, now: 42_000));
        Assert.Null(state.PrimaryHealthySince);
        Assert.Null(DeviceAcquisitionPathService.Evaluate(device, state, activeHealthy: true, primaryHealthy: true, now: 43_000));
        Assert.Equal(43_000, state.PrimaryHealthySince);
        Assert.Null(DeviceAcquisitionPathService.Evaluate(device, state, activeHealthy: true, primaryHealthy: true, now: 72_999));

        // 连续健康满 30s 才回切。
        var back = DeviceAcquisitionPathService.Evaluate(device, state, activeHealthy: true, primaryHealthy: true, now: 73_000);
        Assert.NotNull(back);
        Assert.Equal(DeviceAcquisitionRules.PrimaryPathId, back!.Value.PathId);
        Assert.Contains("自动切回", back.Value.Reason);

        // 切回主路径后立刻再次掉线：切到备路径的保持时间同样要重新累计，避免两个保持窗口内来回跳。
        state.ActivePath = AcquisitionPathKind.Primary;
        state.ActivePathId = DeviceAcquisitionRules.PrimaryPathId;
        state.ActiveUnhealthySince = null;
        state.PrimaryHealthySince = 73_000;
        Assert.Null(DeviceAcquisitionPathService.Evaluate(device, state, activeHealthy: false, primaryHealthy: false, now: 74_000));
        Assert.Null(DeviceAcquisitionPathService.Evaluate(device, state, activeHealthy: false, primaryHealthy: false, now: 83_999));
        var again = DeviceAcquisitionPathService.Evaluate(device, state, activeHealthy: false, primaryHealthy: false, now: 84_000);
        Assert.NotNull(again);
        Assert.Equal(DeviceAcquisitionRules.LegacyStandbyPathId, again!.Value.PathId);
    }

    [Fact]
    public void FailoverReasonCarriesActiveHealthDetail()
    {
        var device = Device();
        var state = new DeviceAcquisitionState { DeviceId = 1, ActivePath = AcquisitionPathKind.Primary };
        var detail = "（良好 1/3 点，最后有效值 12000 毫秒前）";

        Assert.Null(DeviceAcquisitionPathService.Evaluate(device, state, activeHealthy: false, primaryHealthy: false, now: 1_000));
        var result = DeviceAcquisitionPathService.Evaluate(device, state, activeHealthy: false, primaryHealthy: false, now: 11_000, healthDetail: detail);

        Assert.NotNull(result);
        Assert.Contains("超过 10000 毫秒", result!.Value.Reason);
        Assert.Contains("良好 1/3 点", result.Value.Reason);
        Assert.Contains("最后有效值 12000 毫秒前", result.Value.Reason);
        Assert.Contains("切到第 1 条备路径", result.Value.Reason);
    }

    [Fact]
    public async Task SwitchEvidenceShowsOldLastValidFirstFrameAndBlocksStaleOldPathReply()
    {
        using var connection = TestRuntime.Open();
        var factory = TestRuntime.Factory(connection);
        var device = Device();
        var tag = new Tag { Id = 9, DeviceId = device.Id, Name = "频率", Unit = "Hz", DataType = TagDataType.Float, Kind = TagKind.Physical };
        var snapshot = new PathSnapshot(device) { Tags = [tag] };
        var cache = new OrderedCache();
        var oldGeneration = SourceGeneration.Next();
        cache.Set(TagValueFactory.DevicePoint(tag, device.Id, oldGeneration, 5, 50.0, TagQuality.Good, 1_000));
        var service = new DeviceAcquisitionPathService(factory, snapshot, cache, NullLogger<DeviceAcquisitionPathService>.Instance, new MutableRole());
        await service.LoadAsync(CancellationToken.None);

        await service.SwitchManualAsync(device.Id, AcquisitionPathKind.Standby, "主路检修", "engineer", CancellationToken.None);

        // 旧路径最后有效值：切换前缓存里的 Good 值被快照下来。
        var evidence = Assert.IsType<AcquisitionSwitchEvidence>(service.SwitchEvidence(device.Id));
        Assert.Equal(DeviceAcquisitionRules.PrimaryPathId, evidence.FromPathId);
        Assert.Equal(DeviceAcquisitionRules.LegacyStandbyPathId, evidence.ToPathId);
        Assert.Equal("主路径", evidence.FromLabel);
        Assert.Equal("第 1 条备路径", evidence.ToLabel);
        Assert.Equal("主路检修", evidence.Reason);
        Assert.Equal("engineer", evidence.ChangedBy);
        Assert.True(evidence.ManualLock);
        var lastValid = Assert.IsType<AcquisitionOldPathLastValid>(evidence.OldPathLastValid);
        Assert.Equal(1, lastValid.GoodCount);
        Assert.Equal(1, lastValid.TotalCount);
        Assert.Equal(1_000, lastValid.LastGoodTs);
        var lastValue = Assert.Single(lastValid.Values);
        Assert.Equal("频率", lastValue.Name);
        Assert.Equal(50.0, lastValue.Value);
        Assert.Equal("Hz", lastValue.Unit);
        Assert.Equal(TagQuality.Good, lastValue.Quality);

        // 切换后：值变为不确定态，代次换成屏障（大于旧 worker 代次，保留序号）。
        var uncertain = cache.Get(tag.Id)!;
        Assert.Equal(TagQuality.Uncertain, uncertain.Quality);
        Assert.Equal(50.0, uncertain.Value);
        Assert.Equal(5, uncertain.Sequence);
        Assert.Equal(evidence.BarrierGeneration, uncertain.SourceGeneration);
        Assert.True(evidence.BarrierGeneration > oldGeneration);

        // 旧路径迟到回包（同旧代次、序号更新、时间戳更新）不能覆盖不确定态，更不能覆盖新路径的值。
        cache.Set(TagValueFactory.DevicePoint(tag, device.Id, oldGeneration, 6, 99.0, TagQuality.Good, evidence.ChangedTs + 20));
        var afterStale = cache.Get(tag.Id)!;
        Assert.Equal(TagQuality.Uncertain, afterStale.Quality);
        Assert.Equal(50.0, afterStale.Value);

        // 新路径 worker 拿到大于屏障的代次，首帧被记录并带出接管耗时。
        var newGeneration = SourceGeneration.Next();
        Assert.True(newGeneration > evidence.BarrierGeneration);
        var firstFrameTs = evidence.ChangedTs + 350;
        cache.Set(TagValueFactory.DevicePoint(tag, device.Id, newGeneration, 1, 51.5, TagQuality.Good, firstFrameTs));

        var updated = Assert.IsType<AcquisitionSwitchEvidence>(service.SwitchEvidence(device.Id));
        var firstFrame = Assert.IsType<AcquisitionNewPathFirstFrame>(updated.NewPathFirstFrame);
        Assert.Equal(firstFrameTs, firstFrame.Ts);
        Assert.Equal(350, firstFrame.LatencyMs);
        Assert.Equal(1, firstFrame.GoodCount);
        Assert.Equal(1, firstFrame.TotalCount);
        Assert.Equal(51.5, Assert.Single(firstFrame.Values).Value);
        Assert.Equal(51.5, cache.Get(tag.Id)!.Value);
        Assert.Equal(TagQuality.Good, cache.Get(tag.Id)!.Quality);

        // 旧路径回包即便在新路径首帧之后到达，也仍然被屏障挡住。
        cache.Set(TagValueFactory.DevicePoint(tag, device.Id, oldGeneration, 7, 77.0, TagQuality.Good, firstFrameTs + 10));
        Assert.Equal(51.5, cache.Get(tag.Id)!.Value);
        Assert.Equal(TagQuality.Good, cache.Get(tag.Id)!.Quality);

        // 回切条件：人工切到备路径被锁定，需先恢复自动回切；解锁后主路径连续健康满保持时间才可回切。
        await using (var db = await factory.CreateDbContextAsync())
        {
            var state = await db.DeviceAcquisitionStates.SingleAsync(x => x.DeviceId == device.Id);
            Assert.True(state.ManualLock);
            var locked = Assert.IsType<AcquisitionSwitchbackCondition>(service.SwitchbackCondition(device, state));
            Assert.False(locked.OnPrimary);
            Assert.False(locked.AutoSwitchbackAllowed);
            Assert.True(locked.ManualLock);
            Assert.Equal(30_000, locked.HoldMs);
            Assert.Null(locked.EligibleAtTs);

            state.ManualLock = false;
            var waiting = Assert.IsType<AcquisitionSwitchbackCondition>(service.SwitchbackCondition(device, state));
            Assert.True(waiting.AutoSwitchbackAllowed);
            Assert.Null(waiting.PrimaryHealthySince);
            Assert.Null(waiting.EligibleAtTs);

            state.PrimaryHealthySince = 20_000;
            var eligible = Assert.IsType<AcquisitionSwitchbackCondition>(service.SwitchbackCondition(device, state));
            Assert.Equal(20_000, eligible.PrimaryHealthySince);
            Assert.Equal(50_000, eligible.EligibleAtTs);
        }
    }

    private sealed class MutableRole : INodeRole
    {
        public bool IsActive => true;
        public long Generation { get; private set; }
        public void Bump() => Generation++;
    }

    private sealed class PathSnapshot(params Device[] devices) : IConfigSnapshot
    {
        public IReadOnlyList<Device> Devices { get; } = devices;
        public IReadOnlyList<Tag> Tags { get; set; } = [];
        public IReadOnlyList<Tag> TagsOfDevice(int deviceId) => Tags.Where(x => x.DeviceId == deviceId).ToList();
        public IReadOnlyList<AlarmRule> AlarmRules { get; } = [];
        public int Version => 1;
        public long LoadedAt => 0;
        public Task ReloadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public bool TryGetTag(int tagId, out Tag tag) { tag = null!; return false; }
        public bool TryGetDevice(int deviceId, out Device device)
        {
            device = Devices.FirstOrDefault(x => x.Id == deviceId)!;
            return device is not null;
        }
    }

    /// <summary>与真实 RealtimeCache 同样按 TagValueOrdering 决定是否接受。</summary>
    private sealed class OrderedCache : IRealtimeCache
    {
        private readonly Dictionary<int, TagValue> _values = new();
        public void Set(TagValue value)
        {
            if (!TagValueOrdering.ShouldAccept(_values.GetValueOrDefault(value.TagId), value)) return;
            _values[value.TagId] = value;
        }
        public TagValue? Get(int tagId) => _values.GetValueOrDefault(tagId);
        public IReadOnlyList<TagValue> GetMany(IEnumerable<int> tagIds) => tagIds.Select(Get).OfType<TagValue>().ToList();
        public IReadOnlyDictionary<int, TagValue> Snapshot() => new Dictionary<int, TagValue>(_values);
    }
}