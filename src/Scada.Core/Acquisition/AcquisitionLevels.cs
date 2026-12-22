using Scada.Core.Entities;
using Scada.Core.Enums;

namespace Scada.Core.Acquisition;

/// <summary>
/// 采集等级：按设备和测点的重要程度把采集档位分为 L1～L5。
/// 等级只决定调度优先级与建议周期，真正的采集周期仍由 <see cref="Tag.ScanRateMs"/> /
/// <see cref="Device.PollIntervalMs"/> 决定——建议周期必须结合 PLC 能力、协议与现场总线负载确认，
/// 不能在采集器里硬编码覆盖用户配置。
/// </summary>
public enum AcquisitionLevel
{
    L1 = 1,
    L2 = 2,
    L3 = 3,
    L4 = 4,
    L5 = 5,
}

/// <summary>采集等级的建议配置（典型数据与周期范围）。</summary>
public sealed record AcquisitionLevelPreset(
    AcquisitionLevel Level,
    string Code,
    string TypicalData,
    int MinIntervalMs,
    int MaxIntervalMs,
    int RecommendedIntervalMs);

/// <summary>
/// 采集等级划分策略。集中在一处，诊断面板、负载预测与调度器共用同一口径：
/// L1 ≤100ms（关键状态、联锁反馈），L2 ≤200ms（设备运行状态），L3 ≤500ms（温度、压力、流量），
/// L4 ≤1000ms（产量、统计数据），其余为 L5（参数、维护信息，建议 5000ms）。
/// 设备标记为关键设备（<see cref="Device.Critical"/>）时，其设备级等级在最快测点等级上提升一档。
/// </summary>
public static class AcquisitionLevelPolicy
{
    public static readonly IReadOnlyList<AcquisitionLevelPreset> Presets =
    [
        new(AcquisitionLevel.L1, "L1", "关键状态、联锁反馈", 50, 100, 100),
        new(AcquisitionLevel.L2, "L2", "设备运行状态", 100, 200, 200),
        new(AcquisitionLevel.L3, "L3", "温度、压力、流量", 200, 500, 500),
        new(AcquisitionLevel.L4, "L4", "产量、统计数据", 500, 1000, 1000),
        new(AcquisitionLevel.L5, "L5", "参数、维护信息", 1000, 3_600_000, 5000),
    ];

    public static int RecommendedIntervalMs(AcquisitionLevel level) => level switch
    {
        AcquisitionLevel.L1 => 100,
        AcquisitionLevel.L2 => 200,
        AcquisitionLevel.L3 => 500,
        AcquisitionLevel.L4 => 1000,
        _ => 5000,
    };

    public static AcquisitionLevel Classify(int effectiveIntervalMs)
    {
        var interval = Math.Max(1, effectiveIntervalMs);
        if (interval <= 100) return AcquisitionLevel.L1;
        if (interval <= 200) return AcquisitionLevel.L2;
        if (interval <= 500) return AcquisitionLevel.L3;
        if (interval <= 1000) return AcquisitionLevel.L4;
        return AcquisitionLevel.L5;
    }

    /// <summary>测点等级：按其有效采集周期（ScanRateMs 优先，否则设备默认周期）归档。</summary>
    public static AcquisitionLevel ForTag(Device device, Tag tag) =>
        Classify(ScanCadence.Effective(device, tag));

    /// <summary>
    /// 设备等级：取所有物理测点中最快（最高优先级）的一档；没有测点时按设备默认周期归档。
    /// 关键设备再提升一档（最低 L1），让联锁/关键设备的降速顺序排在普通设备之后。
    /// </summary>
    public static AcquisitionLevel ForDevice(Device device, IEnumerable<Tag> tags)
    {
        var physical = tags.Where(x => x.Kind == TagKind.Physical).ToList();
        var level = physical.Count == 0
            ? Classify(ScanCadence.Effective(device))
            : physical.Min(tag => ForTag(device, tag));
        return device.Critical ? Promote(level) : level;
    }

    public static AcquisitionLevel ForLane(Device device, int intervalMs) =>
        device.Critical ? Promote(Classify(intervalMs)) : Classify(intervalMs);

    public static AcquisitionLevel Promote(AcquisitionLevel level) =>
        level == AcquisitionLevel.L1 ? AcquisitionLevel.L1 : level - 1;

    /// <summary>按等级判断降速时的允许倍数：高地等级（L1/L2）最多降速到 2 倍，低等级档位可以用满隔离上限。</summary>
    public static int ThrottleCeiling(AcquisitionLevel level, int maxFactor) =>
        level is AcquisitionLevel.L1 or AcquisitionLevel.L2 ? Math.Min(Math.Max(1, maxFactor), 2) : Math.Max(1, maxFactor);
}