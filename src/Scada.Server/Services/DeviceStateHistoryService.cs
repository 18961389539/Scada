using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Data;

namespace Scada.Server.Services;

/// <summary>
/// 统一设备状态变更历史的持久化与查询（评审项 05）。
/// <see cref="Record"/> 由采集循环/网关状态归并同步调用：只写内存环形缓存并入队，不阻塞采集；
/// 后台按批写入运行库 DeviceStateTransitions。查询时把尚未落库的最近记录与已落库历史合并去重。
/// </summary>
public sealed class DeviceStateHistoryService : BackgroundService, IDeviceStateChangeSink
{
    public const int RecentCapacity = 2000;
    private const int BatchSize = 200;

    private readonly IDbContextFactory<RuntimeDbContext> _contexts;
    private readonly ILogger<DeviceStateHistoryService> _logger;
    private readonly Channel<DeviceStateChange> _channel = Channel.CreateBounded<DeviceStateChange>(new BoundedChannelOptions(8192)
    {
        SingleReader = true,
        SingleWriter = false,
        FullMode = BoundedChannelFullMode.DropOldest
    });
    private readonly object _gate = new();
    private readonly Queue<DeviceStateChange> _recent = new();
    private long _recentSeq;

    public DeviceStateHistoryService(IDbContextFactory<RuntimeDbContext> contexts, ILogger<DeviceStateHistoryService> logger)
    {
        _contexts = contexts;
        _logger = logger;
    }

    /// <summary>记录一条状态变更。任何异常都不能抛回采集循环/网关查询。</summary>
    public void Record(DeviceStateChange change)
    {
        var local = change with { Id = Interlocked.Increment(ref _recentSeq) };
        lock (_gate)
        {
            _recent.Enqueue(local);
            while (_recent.Count > RecentCapacity) _recent.Dequeue();
        }
        _channel.Writer.TryWrite(local);
    }

    /// <summary>进程内最近的状态变更（含尚未落库的记录），最新在前。</summary>
    public IReadOnlyList<DeviceStateChange> Recent(int? deviceId = null, int limit = 200)
    {
        var take = Math.Clamp(limit, 1, RecentCapacity);
        lock (_gate)
            return _recent.Where(x => deviceId is null || x.DeviceId == deviceId).Reverse().Take(take).ToList();
    }

    /// <summary>运行库中的历史记录（已落库），最新在前。</summary>
    public async Task<IReadOnlyList<DeviceStateChange>> QueryAsync(int? deviceId, long? fromTs, long? toTs, int limit, CancellationToken ct)
    {
        var take = Math.Clamp(limit, 1, 500);
        await using var db = await _contexts.CreateDbContextAsync(ct);
        var query = db.DeviceStateTransitions.AsNoTracking().AsQueryable();
        if (deviceId is { } id) query = query.Where(x => x.DeviceId == id);
        if (fromTs is { } from) query = query.Where(x => x.OccurredTs >= from);
        if (toTs is { } to) query = query.Where(x => x.OccurredTs <= to);
        var rows = await query.OrderByDescending(x => x.OccurredTs).ThenByDescending(x => x.Id).Take(take).ToListAsync(ct);
        return rows.Select(ToChange).ToList();
    }

    /// <summary>查询状态历史：内存最近记录与运行库历史合并去重（同一变更按设备/时间/触发/前后状态判重）。</summary>
    public async Task<IReadOnlyList<DeviceStateChange>> GetHistoryAsync(int? deviceId, int limit, CancellationToken ct)
    {
        var take = Math.Clamp(limit, 1, 500);
        var recent = Recent(deviceId, take);
        IReadOnlyList<DeviceStateChange> persisted;
        try { persisted = await QueryAsync(deviceId, null, null, take, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "读取设备状态历史（运行库）失败，仅返回进程内最近记录");
            persisted = [];
        }
        if (persisted.Count == 0) return recent;
        var seen = new HashSet<(int, long, string, DeviceState, DeviceState)>();
        foreach (var item in recent) seen.Add(Key(item));
        var merged = recent.Concat(persisted.Where(x => seen.Add(Key(x))))
            .OrderByDescending(x => x.OccurredTs).ThenByDescending(x => x.Id).Take(take).ToList();
        return merged;
    }

    private static (int, long, string, DeviceState, DeviceState) Key(DeviceStateChange x) =>
        (x.DeviceId, x.OccurredTs, x.Trigger, x.PreviousState, x.CurrentState);

    private static DeviceStateChange ToChange(DeviceStateTransition row) => new(
        row.DeviceId, row.DeviceName, row.Source, row.Trigger, row.Reason, row.PreviousState, row.CurrentState,
        row.OccurredTs, row.Error, row.RecoveryAction, row.Operator, row.Id, row.CorrelationId);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var reader = _channel.Reader;
        var pending = new List<DeviceStateChange>(BatchSize);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (pending.Count == 0 && !await reader.WaitToReadAsync(stoppingToken)) break;
                while (pending.Count < BatchSize && reader.TryRead(out var item)) pending.Add(item);
                if (pending.Count == 0) continue;
                await PersistAsync(pending, stoppingToken);
                pending.Clear();
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "设备状态变更记录落库失败（待写入 {Count} 条），1 秒后重试", pending.Count);
                try { await Task.Delay(1000, stoppingToken); }
                catch (OperationCanceledException) { break; }
            }
        }
    }

    private async Task PersistAsync(IReadOnlyCollection<DeviceStateChange> batch, CancellationToken ct)
    {
        await using var db = await _contexts.CreateDbContextAsync(ct);
        foreach (var change in batch)
        {
            db.DeviceStateTransitions.Add(new DeviceStateTransition
            {
                DeviceId = change.DeviceId,
                DeviceName = Truncate(change.DeviceName, 200),
                Source = Truncate(change.Source, 32),
                Trigger = Truncate(change.Trigger, 64),
                Reason = Truncate(change.Reason, 500),
                PreviousState = change.PreviousState,
                CurrentState = change.CurrentState,
                OccurredTs = change.OccurredTs,
                Error = TruncateNullable(change.Error, 1000),
                RecoveryAction = TruncateNullable(change.RecoveryAction, 200),
                Operator = Truncate(string.IsNullOrWhiteSpace(change.Operator) ? "system" : change.Operator, 100),
                CorrelationId = TruncateNullable(change.CorrelationId, 100)
            });
        }
        await db.SaveChangesAsync(ct);
    }

    private static string Truncate(string? value, int max) => value is null ? "" : value.Length <= max ? value : value[..max];
    private static string? TruncateNullable(string? value, int max) => value is null ? null : value.Length <= max ? value : value[..max];
}
