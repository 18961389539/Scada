using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Data;

namespace Scada.Engine.Alarms;

public sealed class AlarmSink : IAlarmSink
{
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
        await using var db = await _contextFactory.CreateDbContextAsync(cancellationToken);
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
        await using var db = await _contextFactory.CreateDbContextAsync(cancellationToken);
        var alarms = await db.AlarmEvents
            .Where(x => x.DeviceId == deviceId && x.EndTs == null && x.Category == AlarmCategory.Diagnostic && x.Message.StartsWith("设备离线："))
            .ToListAsync(cancellationToken);
        if (alarms.Count == 0) return;
        foreach (var alarm in alarms) alarm.EndTs = ts;
        await AlarmEventOutboxWriter.AddRangeAsync(db, alarms.Select(alarm => (alarm, "recover")), cancellationToken: cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        foreach (var alarm in alarms) _occupancy?.Remove(alarm.DeviceId, alarm.Simulated);
        foreach (var alarm in alarms) await NotifySafeAsync(alarm, "recover", cancellationToken);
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
