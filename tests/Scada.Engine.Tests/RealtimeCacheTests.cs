using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Engine.Realtime;

namespace Scada.Engine.Tests;

// 实时缓存在读取时做"配置已变"的降级判定：计算测点被停用/重算未跟上、物理测点量程变了，
// 都必须返回 Uncertain 而不是把旧值当好值推给画面与报警。
public sealed class RealtimeCacheTests
{
    private const long ConfigLoadedAt = 1_000;

    private sealed class Snapshot(params Tag[] tags) : IConfigSnapshot
    {
        public IReadOnlyList<Device> Devices => [];
        public IReadOnlyList<Tag> Tags => tags;
        public IReadOnlyList<AlarmRule> AlarmRules => [];
        public int Version => 1;
        // 注意不能叫 LoadedAt => LoadedAt：属性名会遮蔽外层常量，变成无限递归。
        public long LoadedAt => ConfigLoadedAt;
        public Task ReloadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public bool TryGetTag(int tagId, out Tag tag)
        {
            foreach (var candidate in tags)
            {
                if (candidate.Id != tagId) continue;
                tag = candidate;
                return true;
            }
            tag = null!;
            return false;
        }
        public bool TryGetDevice(int deviceId, out Device device) { device = null!; return false; }
    }

    [Fact]
    public void CalculatedTagDegradesWhenDisabledOrRevisionOrTimestampLags()
    {
        var tag = new Tag { Id = 1, Kind = TagKind.Calculated, CalculationEnabled = true, CalculationRevision = 5 };
        var cache = new RealtimeCache(new Snapshot(tag));

        cache.Set(new TagValue(1, 42, TagQuality.Good, ConfigLoadedAt + 1, DefinitionRevision: 5));
        Assert.Equal(TagQuality.Good, cache.Get(1)!.Quality);

        // 重算还没跟上新定义。
        cache.Set(new TagValue(1, 42, TagQuality.Good, ConfigLoadedAt + 1, DefinitionRevision: 4));
        var stale = cache.Get(1)!;
        Assert.Equal(TagQuality.Uncertain, stale.Quality);
        Assert.NotNull(stale.Error);

        // 值来自上一次配置加载之前。
        cache.Set(new TagValue(1, 42, TagQuality.Good, ConfigLoadedAt, DefinitionRevision: 5));
        Assert.Equal(TagQuality.Uncertain, cache.Get(1)!.Quality);

        // 计算被停用。
        tag.CalculationEnabled = false;
        cache.Set(new TagValue(1, 42, TagQuality.Good, ConfigLoadedAt + 1, DefinitionRevision: 5));
        Assert.Equal(TagQuality.Uncertain, cache.Get(1)!.Quality);
    }

    [Fact]
    public void PhysicalTagDegradesWhenRangeRevisionChanged()
    {
        var tag = new Tag { Id = 2, Kind = TagKind.Physical, CalculationRevision = 7 };
        var cache = new RealtimeCache(new Snapshot(tag));

        cache.Set(new TagValue(2, 10, TagQuality.Good, ConfigLoadedAt + 1, DefinitionRevision: 7));
        Assert.Equal(TagQuality.Good, cache.Get(2)!.Quality);

        // 量程/换算改了，旧采样不能按新量程解释。
        cache.Set(new TagValue(2, 10, TagQuality.Good, ConfigLoadedAt + 1, DefinitionRevision: 6));
        var degraded = cache.Get(2)!;
        Assert.Equal(TagQuality.Uncertain, degraded.Quality);
        Assert.Contains("量程", degraded.Error);
    }

    [Fact]
    public void ValuesWithoutRevisionAreNotDegraded()
    {
        var cache = new RealtimeCache(new Snapshot(new Tag { Id = 3, Kind = TagKind.Physical, CalculationRevision = 9 }));
        // 网关/仿真等来源不带 DefinitionRevision，保持原质量。
        cache.Set(new TagValue(3, 1, TagQuality.Good, ConfigLoadedAt + 1));
        Assert.Equal(TagQuality.Good, cache.Get(3)!.Quality);
    }

    [Fact]
    public void CacheRejectsPreviousGenerationAndDuplicatesButAllowsSequenceGaps()
    {
        var tag = new Tag { Id = 5, Kind = TagKind.Physical, DataType = TagDataType.Float, Unit = "MPa", CalculationRevision = 4 };
        var cache = new RealtimeCache(new Snapshot(tag));
        var oldGeneration = SourceGeneration.Next();
        var newGeneration = SourceGeneration.Next();
        Assert.True(newGeneration > oldGeneration);

        cache.Set(TagValueFactory.DevicePoint(tag, 3, newGeneration, 1, 22, TagQuality.Good, ConfigLoadedAt + 100));
        // 上一代迟到值：采样时间与序号都更大也不能覆盖新代次的当前值。
        cache.Set(TagValueFactory.DevicePoint(tag, 3, oldGeneration, 999, 11, TagQuality.Good, ConfigLoadedAt + 200));
        Assert.Equal(22, cache.Get(5)!.Value);
        Assert.Equal(newGeneration, cache.Get(5)!.SourceGeneration);

        // 序号跳号合法（1 → 7）。
        cache.Set(TagValueFactory.DevicePoint(tag, 3, newGeneration, 7, 23, TagQuality.Good, ConfigLoadedAt + 150));
        Assert.Equal(23, cache.Get(5)!.Value);
        Assert.Equal(7, cache.Get(5)!.Sequence);

        // 旧序号与同序号旧时间/重复样本都不覆盖。
        cache.Set(TagValueFactory.DevicePoint(tag, 3, newGeneration, 3, 30, TagQuality.Good, ConfigLoadedAt + 160));
        cache.Set(TagValueFactory.DevicePoint(tag, 3, newGeneration, 7, 31, TagQuality.Good, ConfigLoadedAt + 150));
        Assert.Equal(23, cache.Get(5)!.Value);

        // 配置修订变化导致的读取降级仍保留来源、代次与序号。
        cache.Set(TagValueFactory.DevicePoint(tag, 3, newGeneration, 8, 24, TagQuality.Good, ConfigLoadedAt + 300));
        tag.CalculationRevision = 5;
        var degraded = cache.Get(5)!;
        Assert.Equal(TagQuality.Uncertain, degraded.Quality);
        Assert.Equal("device:3", degraded.Source);
        Assert.Equal(newGeneration, degraded.SourceGeneration);
        Assert.Equal(8, degraded.Sequence);
    }

    [Fact]
    public void StaleOldGenerationSampleFromOldConnectionDoesNotOverwriteNewValue()
    {
        var cache = new RealtimeCache();
        // 旧连接样本：来源 device:1，代次 100，序号 50。
        cache.Set(new TagValue(7, 1.5, TagQuality.Bad, 1_000, Source: "device:1", Sequence: 50, SourceGeneration: 100));
        // 重连后的新连接：同来源、更高代次、序号从 1 重新开始、采样时间也更新。
        cache.Set(new TagValue(7, 42.5, TagQuality.Good, 2_000, Source: "device:1", Sequence: 1, SourceGeneration: 200));

        // 旧连接迟到的样本即使时间戳与序号更大，也不能覆盖新连接的值或让时间回退。
        cache.Set(new TagValue(7, 3.5, TagQuality.Bad, 9_000, Source: "device:1", Sequence: 999, SourceGeneration: 100));
        // 同代次旧序号与不同来源旧时间戳同样不能覆盖。
        cache.Set(new TagValue(7, 4.5, TagQuality.Bad, 9_000, Source: "device:1", Sequence: 0, SourceGeneration: 200));
        cache.Set(new TagValue(7, 5.5, TagQuality.Bad, 1_500, Source: "device:2", Sequence: 999, SourceGeneration: 999));

        var current = cache.Get(7)!;
        Assert.Equal(42.5, current.Value);
        Assert.Equal(TagQuality.Good, current.Quality);
        Assert.Equal(2_000, current.Ts);
    }

    [Fact]
    public void ConstantValueStaysFreshWhileSamplingAdvancesAndExpiresAfterSamplingFreezes()
    {
        var device = new Device { Id = 1, PollIntervalMs = 1000 };
        var tag = new Tag { Id = 6, DeviceId = 1, DataType = TagDataType.Float, ScanRateMs = 1000 };
        var start = 1_000_000L;
        TagValue current = default!;
        // 温度保持恒定 10 分钟：值、质量、文本全部相同，只有采样时间戳随每次采样推进。
        for (var second = 0; second <= 600; second++)
            current = new TagValue(6, 25.0, TagQuality.Good, start + second * 1000L);

        var now = start + 600_000;
        Assert.False(TagFreshness.IsStale(current, now, tag, device));
        Assert.Equal(TagQuality.Good, TagFreshness.Apply(current, now, tag, device).Quality);

        // 之后冻结采样：缓存里仍是同一份样本，超过 TagFreshness 的过期窗口即标为过期。
        var frozenAt = current.Ts;
        var staleAfter = TagFreshness.StaleAfterMs(tag, device);
        Assert.True(TagFreshness.IsStale(current, frozenAt + staleAfter + 1, tag, device));
        Assert.Equal(TagQuality.Bad, TagFreshness.Apply(current, frozenAt + staleAfter + 1, tag, device).Quality);
    }

    [Fact]
    public void SnapshotAndGetManyAgreeWithGet()
    {
        var cache = new RealtimeCache(new Snapshot(new Tag { Id = 1, Kind = TagKind.Calculated, CalculationRevision = 1 }));
        cache.Set(new TagValue(1, 1, TagQuality.Good, ConfigLoadedAt + 1, DefinitionRevision: 1));
        cache.Set(new TagValue(2, 2, TagQuality.Bad, ConfigLoadedAt + 1));
        cache.Set(new TagValue(3, 3, TagQuality.Good, ConfigLoadedAt + 1));

        var snapshot = cache.Snapshot();
        Assert.Equal(3, snapshot.Count);
        foreach (var (id, value) in snapshot) Assert.Equal(cache.Get(id)!.Quality, value.Quality);

        var many = cache.GetMany([1, 2, 3, 999]);
        Assert.Equal(3, many.Count);
        Assert.Equal([1, 2, 3], many.Select(x => x.TagId));
    }
}
