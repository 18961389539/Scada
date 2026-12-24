using Microsoft.Extensions.Logging.Abstractions;
using Scada.Core.Models;
using Scada.Server.Services;

namespace Scada.Server.Tests;

// 评审项 05：设备状态变更记录要能持久化并完整查询（原因、前后状态、时间、错误、恢复动作、操作者）。
public sealed class DeviceStateHistoryTests
{
    private static DeviceStateChange Change(int deviceId, long ts, DeviceState prev, DeviceState next, string trigger = "connect_failed", string? correlationId = null) => new(
        deviceId, "泵A", "collector", trigger, "连接超时，按退避自动重连", prev, next, ts,
        Error: "timeout", RecoveryAction: "自动重连（1000 ms 后）", Operator: "system", Id: 0, CorrelationId: correlationId);

    [Fact]
    public async Task RecordedChangesArePersistedWithAllFieldsAndMergedWithoutDuplicates()
    {
        var root = Path.Combine(Path.GetTempPath(), "scada-device-state-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var service = new DeviceStateHistoryService(TestRuntime.Factory(Path.Combine(root, "runtime.db")), NullLogger<DeviceStateHistoryService>.Instance);
        await service.StartAsync(default);
        try
        {
            var first = Change(7, 1000, DeviceState.Created, DeviceState.Connecting, "connect_start", "device-corr-1");
            var second = Change(7, 2000, DeviceState.Connecting, DeviceState.Disconnected);
            var other = Change(8, 1500, DeviceState.Created, DeviceState.Disabled, "device_disabled");
            service.Record(first);
            service.Record(second);
            service.Record(other);

            var deadline = DateTime.UtcNow.AddSeconds(8);
            IReadOnlyList<DeviceStateChange> persisted = [];
            while (DateTime.UtcNow < deadline)
            {
                persisted = await service.QueryAsync(7, null, null, 10, default);
                if (persisted.Count == 2) break;
                await Task.Delay(100);
            }

            Assert.Equal(2, persisted.Count);
            var latest = persisted[0];
            Assert.Equal(DeviceState.Connecting, latest.PreviousState);
            Assert.Equal(DeviceState.Disconnected, latest.CurrentState);
            Assert.Equal("connect_failed", latest.Trigger);
            Assert.Equal("连接超时，按退避自动重连", latest.Reason);
            Assert.Equal("timeout", latest.Error);
            Assert.Equal("自动重连（1000 ms 后）", latest.RecoveryAction);
            Assert.Equal("system", latest.Operator);
            Assert.Equal("泵A", latest.DeviceName);
            Assert.Equal("collector", latest.Source);
            Assert.Equal(2000, latest.OccurredTs);
            Assert.True(latest.Id > 0);
            Assert.Equal("device-corr-1", persisted.Single(x => x.OccurredTs == 1000).CorrelationId);

            // 进程内最近记录与已落库历史合并后不重复，且最新在前。
            var merged = await service.GetHistoryAsync(7, 50, default);
            Assert.Equal(2, merged.Count);
            Assert.Equal(new long[] { 2000, 1000 }, merged.Select(x => x.OccurredTs).ToArray());
            Assert.Equal(3, (await service.GetHistoryAsync(null, 50, default)).Count);

            // 进程内最近记录接口：按设备过滤，最新在前。
            var recent = service.Recent(7, 10);
            Assert.Equal(2, recent.Count);
            Assert.Equal(DeviceState.Connecting, recent[0].PreviousState);
        }
        finally
        {
            await service.StopAsync(default);
            await TestSqlite.TryDeleteDirectoryAsync(root);
        }
    }

    [Fact]
    public async Task RecentIsBoundedAndSurvivesDatabaseFailure()
    {
        await using var connection = TestRuntime.Open();
        var service = new DeviceStateHistoryService(TestRuntime.Factory(connection), NullLogger<DeviceStateHistoryService>.Instance);
        service.Record(Change(7, 3000, DeviceState.Disconnected, DeviceState.Disconnected, "connect_failed"));
        service.Record(Change(7, 1000, DeviceState.Created, DeviceState.Connecting, "connect_start"));
        service.Record(Change(7, 2000, DeviceState.Connecting, DeviceState.Disconnected));
        var recent = service.Recent(7, 2);
        Assert.Equal(2, recent.Count);
        Assert.Equal(2000, recent[0].OccurredTs);
        Assert.Equal(1000, recent[1].OccurredTs);
        // 服务未启动时落库未执行，历史查询仍能回退到进程内记录。
        var history = await service.GetHistoryAsync(7, 10, default);
        Assert.Equal(3, history.Count);
    }
}
