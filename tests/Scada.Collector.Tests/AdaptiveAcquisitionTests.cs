using Scada.Core.Acquisition;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Core.Protocols;

namespace Scada.Collector.Tests;

public class AdaptiveAcquisitionTests
{
    [Theory]
    [InlineData(50, AcquisitionLevel.L1)]
    [InlineData(100, AcquisitionLevel.L1)]
    [InlineData(150, AcquisitionLevel.L2)]
    [InlineData(200, AcquisitionLevel.L2)]
    [InlineData(500, AcquisitionLevel.L3)]
    [InlineData(1000, AcquisitionLevel.L4)]
    [InlineData(5000, AcquisitionLevel.L5)]
    public void LevelsClassifyEffectiveInterval(int intervalMs, AcquisitionLevel expected)
        => Assert.Equal(expected, AcquisitionLevelPolicy.Classify(intervalMs));

    [Fact]
    public void CriticalDevicePromotesDeviceLevelOneStepButNeverAboveL1()
    {
        var tag = new Tag { Id = 1, Kind = TagKind.Physical, ScanRateMs = 500 };
        var normal = new Device { Id = 1, PollIntervalMs = 1000 };
        var critical = new Device { Id = 2, PollIntervalMs = 1000, Critical = true };
        Assert.Equal(AcquisitionLevel.L3, AcquisitionLevelPolicy.ForDevice(normal, [tag]));
        Assert.Equal(AcquisitionLevel.L2, AcquisitionLevelPolicy.ForDevice(critical, [tag]));
        Assert.Equal(AcquisitionLevel.L1, AcquisitionLevelPolicy.Promote(AcquisitionLevel.L1));
        Assert.Equal(AcquisitionLevel.L1, AcquisitionLevelPolicy.ForDevice(critical, [new Tag { Id = 2, ScanRateMs = 100 }]));
    }

    [Fact]
    public void HighPriorityLevelsHaveLowerThrottleCeiling()
    {
        Assert.Equal(2, AcquisitionLevelPolicy.ThrottleCeiling(AcquisitionLevel.L1, 4));
        Assert.Equal(2, AcquisitionLevelPolicy.ThrottleCeiling(AcquisitionLevel.L2, 4));
        Assert.Equal(4, AcquisitionLevelPolicy.ThrottleCeiling(AcquisitionLevel.L3, 4));
        Assert.Equal(4, AcquisitionLevelPolicy.ThrottleCeiling(AcquisitionLevel.L5, 4));
    }

    [Fact]
    public void ThrottleEscalatesOnRepeatedSlowSamplesAndRecoversWithHysteresis()
    {
        var throttle = new AdaptiveThrottle(slowRatio: 0.8, maxFactor: 4, recoverySamples: 3);
        Assert.False(throttle.RecordSuccess(90, 100)); // 第 1 次慢样本：观察
        Assert.Equal(1, throttle.Factor);
        Assert.True(throttle.RecordSuccess(90, 100)); // 第 2 次慢样本：升到 2 倍
        Assert.Equal(2, throttle.Factor);
        Assert.True(throttle.IsIsolated);
        Assert.Contains("慢设备隔离", throttle.Reason);

        // 升级后慢计数清零，需再连续 2 个慢样本才继续升到上限。
        Assert.False(throttle.RecordSuccess(95, 100));
        Assert.True(throttle.RecordSuccess(95, 100));
        Assert.Equal(4, throttle.Factor);

        // 中间带（低于慢阈值 80，但高于恢复线 48）不推进恢复，避免临界抖动。
        for (var i = 0; i < 5; i++) Assert.False(throttle.RecordSuccess(60, 100));
        Assert.Equal(4, throttle.Factor);

        // 连续 3 次快速样本才回退一级（前 2 次只累计恢复计数），逐级回到 1 倍。
        Assert.False(throttle.RecordSuccess(10, 100));
        Assert.False(throttle.RecordSuccess(10, 100));
        Assert.True(throttle.RecordSuccess(10, 100));
        Assert.Equal(2, throttle.Factor);
        Assert.False(throttle.RecordSuccess(10, 100));
        Assert.False(throttle.RecordSuccess(10, 100));
        Assert.True(throttle.RecordSuccess(10, 100));
        Assert.Equal(1, throttle.Factor);
        Assert.False(throttle.IsIsolated);
    }

    [Fact]
    public void ThrottleIsCappedAndEscalatesAfterRepeatedFailures()
    {
        var throttle = new AdaptiveThrottle(0.8, 4, 2);
        Assert.False(throttle.RecordFailure(timeout: true));
        Assert.True(throttle.RecordFailure(timeout: true));
        Assert.Equal(2, throttle.Factor);
        // 每次升级后失败计数清零，再连续 2 次失败升到 4 倍上限。
        Assert.False(throttle.RecordFailure(timeout: true));
        Assert.True(throttle.RecordFailure(timeout: true));
        Assert.Equal(4, throttle.Factor);
        Assert.False(throttle.RecordFailure(timeout: true));
        Assert.False(throttle.RecordFailure(timeout: true));
        Assert.Equal(4, throttle.Factor); // 有上限，不会无限放大
    }

    [Fact]
    public void ForecasterCombinesLanePeriodsBlocksAndMeasuredCommTime()
    {
        var device = new Device { Id = 1, Name = "反应釜", Protocol = ProtocolType.ModbusTcp, PollIntervalMs = 100, ChannelId = 7 };
        Tag[] tags =
        [
            new() { Id = 1, DeviceId = 1, Kind = TagKind.Physical, Name = "联锁", Address = 0, DataType = TagDataType.Float, ScanRateMs = 100 },
            new() { Id = 2, DeviceId = 1, Kind = TagKind.Physical, Name = "温度", Address = 10, DataType = TagDataType.UInt16, ScanRateMs = 500 },
        ];
        var settings = new ScadaSettings(); // 预警 75%，饱和 100%，单块估算 5ms，固定开销 2ms
        var route = new DeviceAcquisitionRoute(0, 0, true, null, 7, "127.0.0.1", 502);
        CollectorScanLaneStats[] measured = [new(100, AcquisitionLevel.L1, 100, 105, 20, 25, 10, 0, 0)];

        var forecast = AcquisitionLoadForecaster.Forecast(device, tags, route, DriverCapabilityCatalog.For(ProtocolType.ModbusTcp),
            settings, (_, lane) => lane[0].Id == 1 ? 1 : 2, measured);

        Assert.True(forecast.BatchReadEnabled);
        Assert.Equal(AcquisitionLevel.L1, forecast.Level);
        Assert.Equal(12, forecast.PollsPerSecond, 3);       // 10 + 2
        Assert.Equal(14, forecast.TransactionsPerSecond, 3); // 10×1 + 2×2
        Assert.Equal(20, forecast.EstimatedPollMs, 3);
        Assert.Equal(22.4, forecast.UtilizationPercent, 2);  // (10×20 + 2×12) / 1000
        Assert.Equal(AcquisitionLoadGrade.Normal, forecast.Grade);
        Assert.Equal(25, forecast.MeasuredCommP95Ms, 3);
        Assert.Equal(2, forecast.Lanes.Count);
        Assert.Equal(20, forecast.Lanes[0].LoadPercent, 3);
        Assert.Equal(2.4, forecast.Lanes[1].LoadPercent, 3);
        Assert.Equal(2, forecast.Lanes[1].BlockCount);
        Assert.Equal(100, forecast.Lanes[0].RecommendedIntervalMs);
    }

    [Fact]
    public void ForecasterWarnsSaturatedLaneAndRecommendsLadderInterval()
    {
        var device = new Device { Id = 2, Name = "快线", Protocol = ProtocolType.ModbusTcp, PollIntervalMs = 100 };
        Tag[] tags = [new() { Id = 1, DeviceId = 2, Kind = TagKind.Physical, DataType = TagDataType.UInt16, ScanRateMs = 100 }];
        var settings = new ScadaSettings();
        CollectorScanLaneStats[] measured = [new(100, AcquisitionLevel.L1, 100, 100, 105, 110, 3, 0, 0)];
        var forecast = AcquisitionLoadForecaster.Forecast(device, tags, null, DriverCapabilityCatalog.For(ProtocolType.ModbusTcp),
            settings, (_, _) => 1, measured);
        Assert.Equal(AcquisitionLoadGrade.Saturated, forecast.Grade);
        Assert.Equal(105, forecast.Lanes[0].LoadPercent, 2);
        Assert.Equal(200, forecast.Lanes[0].RecommendedIntervalMs);
        Assert.Contains(forecast.Recommendations, x => x.Contains("建议放宽至 200ms"));
        Assert.Equal(200, AcquisitionLoadForecaster.RecommendInterval(100, 95, 75));
        Assert.Equal(100, AcquisitionLoadForecaster.RecommendInterval(100, 20, 75));
        Assert.Equal(2000, AcquisitionLoadForecaster.RecommendInterval(500, 800, 75));
    }

    [Fact]
    public void ChannelForecastSumsMemberUtilizationAndExcludesGatewayDevices()
    {
        var settings = new ScadaSettings();
        AcquisitionLoadForecast[] devices =
        [
            Forecast(1, channel: 9, utilization: 40, grade: AcquisitionLoadGrade.Normal),
            Forecast(2, channel: 9, utilization: 80, grade: AcquisitionLoadGrade.Saturated),
            Forecast(3, channel: 9, utilization: 30, grade: AcquisitionLoadGrade.Normal, gatewayId: 5),
        ];
        var channel = AcquisitionLoadForecaster.ForecastChannel(9, devices, settings);
        Assert.Equal(2, channel.DeviceCount);
        Assert.Equal(120, channel.UtilizationPercent, 2);
        Assert.Equal(AcquisitionLoadGrade.Saturated, channel.Grade);
        Assert.Equal([2], channel.SaturatedDeviceIds);
    }

    private static AcquisitionLoadForecast Forecast(int deviceId, int? channel, double utilization, AcquisitionLoadGrade grade, int? gatewayId = null) =>
        new(deviceId, $"d{deviceId}", "ModbusTcp", channel, gatewayId, true, AcquisitionLevel.L3, 2, 3, 10, utilization, grade, 12, [], []);

    [Fact]
    public void BatchCapableModbusBridgesWorthwhileGapWhileNonBatchProtocolKeepsLegacyBlocks()
    {
        var tags = Enumerable.Range(0, 40)
            .Select(i => new Tag { Id = i + 1, DeviceId = 1, Name = $"r{i}", Area = TagArea.HoldingRegister, Address = i, DataType = TagDataType.UInt16 })
            .Append(new Tag { Id = 41, DeviceId = 1, Name = "near", Area = TagArea.HoldingRegister, Address = 53, DataType = TagDataType.UInt16 })
            .ToArray();

        var modbus = new Device { Id = 1, Protocol = ProtocolType.ModbusTcp };
        var batched = new ReadPlanBuilder().Build(modbus, tags);
        var block = Assert.Single(batched.Blocks);
        Assert.Equal(0, block.StartAddress);
        Assert.Equal(54, block.Length); // 0..53，桥接 13 个空洞寄存器（≤54×25% 与 64 上限）
        Assert.Equal(41, block.Tags.Count);
        Assert.Equal(53, block.Tags[^1].Offset);

        // BACnet 不支持批量读取且为文本地址协议：保持旧的平铺读取计划（无合并块），读取仍按 plan.Tags 逐点。
        var bacnet = new Device { Id = 2, Protocol = ProtocolType.BacnetIp };
        var legacy = new ReadPlanBuilder().Build(bacnet, tags);
        Assert.Empty(legacy.Blocks);
        Assert.Equal(41, legacy.Tags.Count);
        Assert.False(DriverCapabilityCatalog.For(ProtocolType.BacnetIp).SupportsBatchRead);
    }

    [Fact]
    public void TextAddressProtocolStaysFlatAndS7MergesSmallByteGaps()
    {
        Tag[] textTags =
        [
            new() { Id = 1, DeviceId = 1, Name = "d100", Area = TagArea.Address, NodeId = "D100", DataType = TagDataType.UInt16 },
            new() { Id = 2, DeviceId = 1, Name = "d300", Area = TagArea.Address, NodeId = "D300", DataType = TagDataType.UInt16 },
        ];
        var mc = new ReadPlanBuilder().Build(new Device { Id = 1, Protocol = ProtocolType.MitsubishiMc }, textTags);
        Assert.Empty(mc.Blocks);
        Assert.Equal(2, mc.Tags.Count);

        Tag[] s7Tags =
        [
            new() { Id = 1, DeviceId = 2, Name = "w0", Area = TagArea.DataBlock, DbNumber = 1, Address = 0, DataType = TagDataType.UInt16 },
            new() { Id = 2, DeviceId = 2, Name = "w3", Area = TagArea.DataBlock, DbNumber = 1, Address = 3, DataType = TagDataType.UInt16 },
        ];
        var s7 = new ReadPlanBuilder().Build(new Device { Id = 2, Protocol = ProtocolType.SiemensS7 }, s7Tags);
        var block = Assert.Single(s7.Blocks);
        Assert.Equal(5, block.Length); // 0..4 字节，桥接 1 个空洞字节（≤5×25%）
        Assert.Equal(3, block.Tags[1].Offset);
    }
}