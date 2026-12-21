using Scada.Core.Models;

namespace Scada.Core.Tests;

public sealed class DeviceErrorCauseTests
{
    [Theory]
    [InlineData("网关持久队列已满，采集暂停；已保存数据不会被自动丢弃", DeviceErrorCause.GatewayQueueFull)]
    [InlineData("采集持久记录失败，本轮数据不发布，稍后重试（累计 2 次）：网关持久队列已满，采集暂停", DeviceErrorCause.GatewayQueueFull)]
    [InlineData("网关命令日志已满，拒绝新命令；已有执行记录不会被自动覆盖", DeviceErrorCause.GatewayQueueFull)]
    [InlineData("中心持久收件箱已满，请保留网关数据并稍后重试", DeviceErrorCause.GatewayQueueFull)]
    [InlineData("等待网关确认当前配置", DeviceErrorCause.ConfigurationMismatch)]
    [InlineData("命令与当前可写配置不一致，未下发", DeviceErrorCause.ConfigurationMismatch)]
    [InlineData("采集配置正在重新加载，请稍后重试", DeviceErrorCause.ConfigurationMismatch)]
    [InlineData("设备配置已变化，请刷新后重试", DeviceErrorCause.ConfigurationMismatch)]
    [InlineData("地址格式无效", DeviceErrorCause.ConfigurationMismatch)]
    [InlineData("等待 PLC 响应超时", DeviceErrorCause.Communication)]
    [InlineData("连接 10.0.0.5:502 被拒绝", DeviceErrorCause.Communication)]
    [InlineData("网关未连接或租约已过期", DeviceErrorCause.Communication)]
    [InlineData("设备离线或等待重连，无法下发", DeviceErrorCause.Communication)]
    [InlineData("采集日志写入失败：磁盘空间不足", DeviceErrorCause.Storage)]
    [InlineData("未知状态", DeviceErrorCause.Other)]
    public void MessagesAreSeparatedIntoOperatorCauses(string message, DeviceErrorCause expected)
        => Assert.Equal(expected, DeviceErrorClassifier.Classify(message));

    [Fact]
    public void EmptyIsNoneAndNamesAreStable()
    {
        Assert.Equal(DeviceErrorCause.None, DeviceErrorClassifier.Classify((string?)null));
        Assert.Equal(DeviceErrorCause.None, DeviceErrorClassifier.Classify("  "));
        Assert.Equal("communication", DeviceErrorClassifier.NameOf(DeviceErrorCause.Communication));
        Assert.Equal("gateway_queue_full", DeviceErrorClassifier.NameOf(DeviceErrorCause.GatewayQueueFull));
        Assert.Equal("configuration_mismatch", DeviceErrorClassifier.NameOf(DeviceErrorCause.ConfigurationMismatch));
        Assert.Equal("none", DeviceErrorClassifier.NameOf(DeviceErrorCause.None));
    }

    [Fact]
    public void ExceptionsPreferGatewayQueueAndConfigurationOverCommunication()
    {
        Assert.Equal(DeviceErrorCause.GatewayQueueFull, DeviceErrorClassifier.Classify(new IOException("采集批次失败", new TimeoutException("网关持久队列已满"))));
        Assert.Equal(DeviceErrorCause.Communication, DeviceErrorClassifier.Classify(new TimeoutException("读取超时")));
        Assert.Equal(DeviceErrorCause.ConfigurationMismatch, DeviceErrorClassifier.Classify(new FormatException("地址格式无效")));
        Assert.Equal(DeviceErrorCause.ConfigurationMismatch, DeviceErrorClassifier.Classify(new NotSupportedException("此协议不支持该数据类型")));
        Assert.Equal(DeviceErrorCause.ConfigurationMismatch, DeviceErrorClassifier.Classify(CollectorErrorKind.Configuration, "配置项无效"));
        Assert.Equal(DeviceErrorCause.GatewayQueueFull, DeviceErrorClassifier.Classify(CollectorErrorKind.Timeout, "网关持久队列已满"));
    }

    [Fact]
    public void ScanCycleLatencyGroupsActualDurationsByPollInterval()
    {
        var lanes = new[]
        {
            new ChannelScanCycleLane(1, "快站", 100, [4, 5, 6, 20], 0),
            new ChannelScanCycleLane(2, "慢站", 500, [80, 120, 320], 1),
            new ChannelScanCycleLane(3, "同档站", 100, [8, 10], 0),
        };

        var groups = ChannelScanCycleLatencyBuilder.Build(lanes);

        Assert.Equal([100, 500], groups.Select(x => x.IntervalMs));
        var fast = groups[0];
        Assert.Equal(2, fast.DeviceCount);
        Assert.Equal(6, fast.Samples);
        Assert.Equal(8.8, fast.AvgMs);
        Assert.Equal(20, fast.P95Ms);
        Assert.Equal(20, fast.MaxMs);
        // 同档位内按 P95 降序：快站 P95=20，同档站 P95=10。
        Assert.Equal([1, 3], fast.Members.Select(x => x.DeviceId));

        var slow = groups[1];
        Assert.Equal(1, slow.DeviceCount);
        Assert.Equal(3, slow.Samples);
        Assert.Equal(1, slow.Failures);
        Assert.Equal(173.3, slow.AvgMs);
        Assert.Equal(320, slow.P95Ms);
        Assert.Empty(ChannelScanCycleLatencyBuilder.Build([]));
    }
}