using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Engine.Alarms;

namespace Scada.Engine.Tests;

public class AlarmSinkTests
{
    [Fact]
    public async Task RaiseDeviceOffline_MarksSimulatedWhenDeviceOrReasonIsDrill()
    {
        await using var runtimeConnection = TestRuntime.Open();
        var runtime = TestRuntime.Factory(runtimeConnection);
        var sink = new AlarmSink(runtime, new NullAlarmNotifier(), NullLogger<AlarmSink>.Instance);

        var officialId = await sink.RaiseDeviceOfflineAsync(new Device { Id = 1, Name = "泵A" }, "超时", 1000);
        var simulatedDeviceId = await sink.RaiseDeviceOfflineAsync(new Device { Id = 2, Name = "泵B", SimulationEnabled = true }, "超时", 2000);
        var simulatedReasonId = await sink.RaiseDeviceOfflineAsync(new Device { Id = 3, Name = "泵C" }, "仿真故障：通信中断", 3000);

        await using var db = runtime.CreateDbContext();
        var official = await db.AlarmEvents.FindAsync(officialId);
        var byDevice = await db.AlarmEvents.FindAsync(simulatedDeviceId);
        var byReason = await db.AlarmEvents.FindAsync(simulatedReasonId);
        Assert.NotNull(official); Assert.False(official!.Simulated);
        Assert.Equal(AlarmCategory.Diagnostic, official.Category);
        Assert.Equal(AlarmLevel.Warning, official.Level);
        Assert.NotNull(byDevice); Assert.True(byDevice!.Simulated);
        Assert.Equal(AlarmCategory.Diagnostic, byDevice.Category);
        Assert.NotNull(byReason); Assert.True(byReason!.Simulated);
    }

    // 评审项 05：自动重连期间反复失败不能刷出重复的离线报警，同一离线区间只保留一条活动报警。
    [Fact]
    public async Task RaiseDeviceOffline_RepeatedFailuresReuseOneOpenAlarm()
    {
        await using var runtimeConnection = TestRuntime.Open();
        var runtime = TestRuntime.Factory(runtimeConnection);
        var sink = new AlarmSink(runtime, new NullAlarmNotifier(), NullLogger<AlarmSink>.Instance);
        var device = new Device { Id = 1, Name = "泵A" };

        var first = await sink.RaiseDeviceOfflineAsync(device, "连接超时", 1000);
        var second = await sink.RaiseDeviceOfflineAsync(device, "连接超时", 2000);
        var third = await sink.RaiseDeviceOfflineAsync(device, "设备未连接", 3000);

        Assert.Equal(first, second);
        Assert.Equal(first, third);
        await using var db = runtime.CreateDbContext();
        var alarms = await db.AlarmEvents.Where(x => x.DeviceId == 1 && x.Category == AlarmCategory.Diagnostic).ToListAsync();
        var only = Assert.Single(alarms);
        Assert.Equal(first, only.Id);
        Assert.Null(only.EndTs);
        Assert.StartsWith("设备离线：", only.Message);

        // 恢复后再次离线属于新的离线区间，才允许产生新报警。
        await sink.RecoverOpenDeviceOfflineAsync(1, 5000);
        var reopened = await sink.RaiseDeviceOfflineAsync(device, "连接超时", 6000);
        Assert.NotEqual(first, reopened);
        await using var verify = runtime.CreateDbContext();
        var all = await verify.AlarmEvents.Where(x => x.DeviceId == 1 && x.Category == AlarmCategory.Diagnostic).OrderBy(x => x.Id).ToListAsync();
        Assert.Equal(2, all.Count);
        Assert.Equal(5000, all[0].EndTs);
        Assert.Null(all[1].EndTs);
    }

    [Fact]
    public async Task RaiseDeviceOffline_ConcurrentReconnectsOnlyCreateOneAlarmPerDevice()
    {
        await using var runtimeConnection = TestRuntime.Open();
        var runtime = TestRuntime.Factory(runtimeConnection);
        var sink = new AlarmSink(runtime, new NullAlarmNotifier(), NullLogger<AlarmSink>.Instance);
        var device = new Device { Id = 9, Name = "泵Z" };

        var ids = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Task.Run(() => sink.RaiseDeviceOfflineAsync(device, "连接超时", 1000 + i))));

        Assert.Single(ids.Distinct());
        await using var db = runtime.CreateDbContext();
        Assert.Equal(1, await db.AlarmEvents.CountAsync(x => x.DeviceId == 9 && x.Category == AlarmCategory.Diagnostic && x.EndTs == null));
    }
}
