using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Data;

namespace Scada.Engine.Alarms;

/// <summary>
/// 报警事件发件箱写入助手：与报警状态变更共用同一个 <see cref="RuntimeDbContext"/>，
/// 调用方在同一次 SaveChanges 中同时提交报警行、处理活动与事件行，保证不会出现“报警已落库但事件缺失”的窗口。
/// </summary>
public static class AlarmEventOutboxWriter
{
    public static bool IsPersistentAction(string action) =>
        action is "raise" or "recover" or "suppress" or "unsuppress" or "unshelve" or "change";

    public static async Task<AlarmEventOutbox?> AddAsync(
        RuntimeDbContext db,
        AlarmEvent alarm,
        string action,
        long? now = null,
        CancellationToken cancellationToken = default)
    {
        var added = await AddRangeAsync(db, [(alarm, action)], now, cancellationToken);
        return added.Count == 0 ? null : added[0];
    }

    /// <summary>
    /// 批量追加事件行（如洪水抑制、网关离线批量恢复）。已有报警的 EventVersion 按 (AlarmEventId, EventVersion) 递增，
    /// 新报警使用导航关系，由同一次 SaveChanges 先插入报警再回填 AlarmEventId。
    /// </summary>
    public static async Task<IReadOnlyList<AlarmEventOutbox>> AddRangeAsync(
        RuntimeDbContext db,
        IEnumerable<(AlarmEvent Alarm, string Action)> items,
        long? now = null,
        CancellationToken cancellationToken = default)
    {
        var accepted = items.Where(x => x.Alarm is not null && IsPersistentAction(x.Action)).ToList();
        if (accepted.Count == 0) return [];

        var ts = now ?? ScadaTime.NowMs();
        var existingIds = accepted.Where(x => x.Alarm.Id > 0).Select(x => x.Alarm.Id).Distinct().ToList();
        var versions = new Dictionary<int, int>();
        foreach (var chunk in existingIds.Chunk(500))
        {
            var rows = await db.AlarmEventOutbox.AsNoTracking()
                .Where(x => chunk.Contains(x.AlarmEventId))
                .GroupBy(x => x.AlarmEventId)
                .Select(g => new { g.Key, Max = g.Max(x => x.EventVersion) })
                .ToListAsync(cancellationToken);
            foreach (var row in rows) versions[row.Key] = row.Max;
        }

        var localVersions = new Dictionary<AlarmEvent, int>(ReferenceEqualityComparer.Instance);
        foreach (var entry in db.ChangeTracker.Entries<AlarmEventOutbox>().Where(e => e.State == EntityState.Added))
        {
            if (entry.Entity.AlarmEventId > 0)
            {
                versions[entry.Entity.AlarmEventId] = Math.Max(versions.GetValueOrDefault(entry.Entity.AlarmEventId), entry.Entity.EventVersion);
            }
            else if (entry.Entity.Event is not null)
            {
                localVersions[entry.Entity.Event] = Math.Max(localVersions.GetValueOrDefault(entry.Entity.Event), entry.Entity.EventVersion);
            }
        }

        var result = new List<AlarmEventOutbox>(accepted.Count);
        foreach (var (alarm, action) in accepted)
        {
            int version;
            if (alarm.Id > 0)
            {
                version = versions.GetValueOrDefault(alarm.Id) + 1;
                versions[alarm.Id] = version;
            }
            else
            {
                // 新报警尚未分配编号，同批同对象的事件按已跟踪的 Added 行顺延版本。
                version = localVersions.GetValueOrDefault(alarm) + 1;
                localVersions[alarm] = version;
            }

            var entry = new AlarmEventOutbox
            {
                EventId = Guid.NewGuid().ToString("N"),
                Action = action,
                CreatedTs = ts,
                Status = AlarmEventOutboxStatus.Pending,
                Attempts = 0,
                NextAttemptTs = ts,
                EventVersion = version
            };
            if (alarm.Id > 0) entry.AlarmEventId = alarm.Id;
            else entry.Event = alarm;
            db.AlarmEventOutbox.Add(entry);
            result.Add(entry);
        }
        return result;
    }
}