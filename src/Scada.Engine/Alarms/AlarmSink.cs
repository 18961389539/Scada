using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Data;

namespace Scada.Engine.Alarms;

public sealed class AlarmSink : IAlarmSink
{
    private const string DeviceOfflinePrefix = "设备离线：";
    // 同一设备的离线报警“升起/恢复”串行执行：采集循环自动重连、网关健康归并与旧 worker 的迟到回调
    // 可能同时到达，若各自查到“没有活动报警”就会重复建事件。按设备加锁后再查一次活动事件，保证一个离线区间只有一条报警。
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, SemaphoreSlim> DeviceOfflineGates = new();

    private readonly IDbContextFactory<RuntimeDbContext> _contextFactory;
    private readonly IAlarmNotifier _notifier;
    private readonly ILogger<AlarmSink> _logger;
    private readonly DeviceAlarmOccupancy? _occupancy;

    public AlarmSink(
        IDbContextFactory<RuntimeDbContext> contextFactory,
        IAlarmNotifier notifier,
        ILogger<AlarmSink> logger,
        DeviceAlarmOccupancy? occupancy = null)
    {
        _contextFactory = contextFactory;
        _notifier = notifier;
        _logger = logger;
        _occupancy = occupancy;
    }

    public async Task<int> RaiseDeviceOfflineAsync(
        Device device,
        string? reason,
        long ts,
        CancellationToken cancellationToken = default)
    {
        var gate = DeviceOfflineGates.GetOrAdd(device.Id, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            await using var db = await _contextFactory.CreateDbContextAsync(cancellationToken);
            // 幂等：自动重连、进程重启或采集任务重建期间，只要该设备已有未结束的设备离线报警就复用它。
            // 同一个离线区间（重连多次失败）只保留一条活动报警；恢复后再次离线才开启新的事件。
            var existing = await db.AlarmEvents.AsNoTracking()
                .Where(x => x.DeviceId == device.Id && x.EndTs == null && x.Category == AlarmCategory.Diagnostic && x.Message.StartsWith(DeviceOfflinePrefix))
                .OrderBy(x => x.Id)
                .Select(x => (int?)x.Id)
                .FirstOrDefaultAsync(cancellationToken);
            if (existing is { } existingId)
            {
                // 同一离线区间重复触发合并到既有未关闭记录，只累加合并次数并留痕，不重复创建报警。
                var open = await db.AlarmEvents.FirstAsync(x => x.Id == existingId, cancellationToken);
                open.MergedCount++;
                db.AlarmActivities.Add(new AlarmActivity
                {
                    AlarmEventId = existingId, Ts = ts, Action = "merge",
                    Note = "重复设备离线触发已合并到未关闭报警"
                });
                await db.SaveChangesAsync(cancellationToken);
                return existingId;
            }

            var alarm = new AlarmEvent
            {
                DeviceId = device.Id,
                Level = AlarmLevel.Warning,
                // 系统级通信报警归入诊断类别，避免污染工艺报警的类别统计。
                Category = AlarmCategory.Diagnostic,
                Consequence = AlarmConsequence.Minor,
                Value = 0,
                StartTs = ts,
                // 设备名在这里补，调用方只负责给原因；历史实现把设备名留给调用方，采集侧漏写后通知里就没了主语。
                Message = AlarmMessageBuilder.DeviceOffline(device, reason),
                MessageEn = AlarmMessageBuilder.DeviceOfflineEn(device, reason),
                Simulated = device.SimulationEnabled
                    || (!string.IsNullOrWhiteSpace(reason) && reason.Contains("仿真", StringComparison.Ordinal)),
            };
            db.AlarmEvents.Add(alarm);
            await AlarmEventOutboxWriter.AddAsync(db, alarm, "raise", cancellationToken: cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            _occupancy?.Add(alarm.DeviceId, alarm.Simulated);
            await NotifySafeAsync(alarm, "raise", cancellationToken);
            return alarm.Id;
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task RecoverDeviceOfflineAsync(int alarmEventId, long ts, CancellationToken cancellationToken = default)
    {
        await using var db = await _contextFactory.CreateDbContextAsync(cancellationToken);
        var alarm = await db.AlarmEvents.FirstOrDefaultAsync(x => x.Id == alarmEventId, cancellationToken);
        if (alarm is null || alarm.EndTs is not null)
        {
            return;
        }

        alarm.EndTs = ts;
        await AlarmEventOutboxWriter.AddAsync(db, alarm, "recover", cancellationToken: cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        _occupancy?.Remove(alarm.DeviceId, alarm.Simulated);
        await NotifySafeAsync(alarm, "recover", cancellationToken);
    }

    public async Task RecoverOpenDeviceOfflineAsync(int deviceId, long ts, CancellationToken cancellationToken = default)
    {
        var gate = DeviceOfflineGates.GetOrAdd(deviceId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            await using var db = await _contextFactory.CreateDbContextAsync(cancellationToken);
            var alarms = await db.AlarmEvents
                .Where(x => x.DeviceId == deviceId && x.EndTs == null && x.Category == AlarmCategory.Diagnostic && x.Message.StartsWith(DeviceOfflinePrefix))
                .ToListAsync(cancellationToken);
            if (alarms.Count == 0) return;
            foreach (var alarm in alarms) alarm.EndTs = ts;
            await AlarmEventOutboxWriter.AddRangeAsync(db, alarms.Select(alarm => (alarm, "recover")), cancellationToken: cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            foreach (var alarm in alarms) _occupancy?.Remove(alarm.DeviceId, alarm.Simulated);
            foreach (var alarm in alarms) await NotifySafeAsync(alarm, "recover", cancellationToken);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task NotifySafeAsync(AlarmEvent alarm, string action, CancellationToken cancellationToken)
    {
        try
        {
            await _notifier.PublishAlarmAsync(alarm, action, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "设备离线报警推送失败");
        }
    }
}

public sealed class NullAlarmNotifier : IAlarmNotifier
{
    public Task PublishAlarmAsync(AlarmEvent alarm, string action, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;
}
