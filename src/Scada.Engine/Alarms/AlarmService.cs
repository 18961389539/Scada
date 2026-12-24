using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;

namespace Scada.Engine.Alarms;

public enum AlarmListState { Active, Unack, RtnUnack, Acked, Shelved, Suppressed }

public sealed record AlarmQueryFilter(
    AlarmListState? State = null,
    AlarmLevel? Level = null,
    string? Keyword = null,
    int? TagId = null,
    int[]? VisibleTagIds = null,
    int[]? VisibleDeviceIds = null,
    bool IncludeSystemAlarms = true,
    AlarmCategory? Category = null,
    int[]? TagIds = null,
    bool TouchWindow = false,
    bool? Simulated = null);

public sealed record AlarmStateCounts(int Unack, int Acked, int RtnUnack, int Shelved, int Suppressed, int Chattering, int SimulatedUnack = 0, int SimulatedAcked = 0, int SimulatedRtnUnack = 0);

public sealed class AlarmService
{
    public const int RtnUnackRetainDays = 7;

    private readonly IDbContextFactory<RuntimeDbContext> _contextFactory;
    private readonly IAlarmNotifier _notifier;

    public AlarmService(IDbContextFactory<RuntimeDbContext> contextFactory, IAlarmNotifier notifier)
    {
        _contextFactory = contextFactory;
        _notifier = notifier;
    }

    public async Task<IReadOnlyList<AlarmEvent>> QueryAsync(
        long? from,
        long? to,
        bool activeOnly,
        int limit = 500,
        CancellationToken cancellationToken = default,
        bool unackedOnly = false,
        bool includeShelved = true,
        bool liveOnly = false,
        bool priorityFirst = false,
        int skip = 0,
        AlarmQueryFilter? filter = null)
    {
        await using var db = await _contextFactory.CreateDbContextAsync(cancellationToken);
        var query = BuildQuery(db, from, to, activeOnly, unackedOnly, includeShelved, liveOnly, filter);
        // priorityFirst：严重程度优先，再按时间。操作台横幅必须先看到仍在活动的最高等级，
        // 不能被更新的低等级报警挤出 Take 窗口。
        // 区间标记要留下「这段时间里确认或恢复」的报警。只按开始时间倒序时，更早发生、刚恢复的会被新报警挤出上限。
        var ordered = filter?.TouchWindow == true
            ? query.OrderByDescending(x =>
                (x.EndTs ?? x.StartTs) > (x.AckTs ?? x.StartTs) ? (x.EndTs ?? x.StartTs) : (x.AckTs ?? x.StartTs))
                .ThenByDescending(x => x.Id)
            : priorityFirst
                ? query.OrderByDescending(x => x.Level).ThenByDescending(x => x.StartTs).ThenByDescending(x => x.Id)
                : query.OrderByDescending(x => x.StartTs).ThenByDescending(x => x.Id);
        return await ordered
            .Skip(Math.Max(skip, 0))
            .Take(Math.Clamp(limit, 1, 5000))
            .ToListAsync(cancellationToken);
    }

    public async Task<int> CountAsync(
        long? from,
        long? to,
        bool activeOnly = false,
        CancellationToken cancellationToken = default,
        bool unackedOnly = false,
        bool includeShelved = true,
        bool liveOnly = false,
        AlarmQueryFilter? filter = null)
    {
        await using var db = await _contextFactory.CreateDbContextAsync(cancellationToken);
        return await BuildQuery(db, from, to, activeOnly, unackedOnly, includeShelved, liveOnly, filter)
            .CountAsync(cancellationToken);
    }

    public async Task<AlarmStateCounts> CountStatesAsync(AlarmQueryFilter filter, CancellationToken cancellationToken = default)
    {
        await using var db = await _contextFactory.CreateDbContextAsync(cancellationToken);
        return await BuildQuery(db, null, null, false, false, true, true, filter)
            .GroupBy(_ => 1)
            .Select(group => new AlarmStateCounts(
                group.Count(x => !x.Simulated && x.EndTs == null && x.AckTs == null && !x.Shelved && !x.Suppressed),
                group.Count(x => !x.Simulated && x.EndTs == null && x.AckTs != null && !x.Shelved && !x.Suppressed),
                group.Count(x => !x.Simulated && x.EndTs != null && x.AckTs == null && !x.Shelved && !x.Suppressed),
                group.Count(x => !x.Simulated && x.EndTs == null && x.Shelved),
                group.Count(x => !x.Simulated && x.EndTs == null && x.Suppressed),
                group.Count(x => !x.Simulated && x.EndTs == null && x.Chattering),
                group.Count(x => x.Simulated && x.EndTs == null && x.AckTs == null && !x.Shelved && !x.Suppressed),
                group.Count(x => x.Simulated && x.EndTs == null && x.AckTs != null && !x.Shelved && !x.Suppressed),
                group.Count(x => x.Simulated && x.EndTs != null && x.AckTs == null && !x.Shelved && !x.Suppressed)))
            .SingleOrDefaultAsync(cancellationToken) ?? new AlarmStateCounts(0, 0, 0, 0, 0, 0);
    }

    private static IQueryable<AlarmEvent> BuildQuery(
        RuntimeDbContext db,
        long? from,
        long? to,
        bool activeOnly,
        bool unackedOnly,
        bool includeShelved,
        bool liveOnly,
        AlarmQueryFilter? filter)
    {
        var query = db.AlarmEvents.AsNoTracking();
        // liveOnly：活动的，或已恢复但未确认的（ISA-18.2 RTN Unack），即仍需操作员关注的报警。
        // 状态变化事件（开始即结束）不算待确认报警；恢复未确认只保留 7 天，避免旧库遗留记录淹没实时视图。
        if (liveOnly)
        {
            var since = ScadaTime.NowMs() - (long)TimeSpan.FromDays(RtnUnackRetainDays).TotalMilliseconds;
            query = query.Where(x => x.EndTs == null || (x.AckTs == null && x.EndTs >= since && x.EndTs != x.StartTs));
        }

        if (unackedOnly)
        {
            query = query.Where(x => x.AckTs == null);
        }

        if (!includeShelved)
        {
            query = query.Where(x => !x.Shelved);
        }
        // TouchWindow 用开始、确认、恢复任一时刻落在区间内，不能再按开始时间裁掉更早发生、区间内才确认或恢复的报警。
        var touch = filter?.TouchWindow == true && from is not null && to is not null;
        if (!touch && from is long f)
        {
            query = query.Where(x => x.StartTs >= f);
        }

        if (!touch && to is long t)
        {
            query = query.Where(x => x.StartTs <= t);
        }

        if (!liveOnly && activeOnly)
        {
            query = query.Where(x => x.EndTs == null);
        }

        if (filter is not null)
        {
            query = filter.State switch
            {
                null => query,
                AlarmListState.Active => query.Where(x => x.EndTs == null && !x.Shelved && !x.Suppressed),
                AlarmListState.Unack => query.Where(x => x.EndTs == null && x.AckTs == null && !x.Shelved && !x.Suppressed),
                AlarmListState.RtnUnack => query.Where(x => x.EndTs != null && x.AckTs == null && !x.Shelved && !x.Suppressed),
                AlarmListState.Acked => query.Where(x => x.EndTs == null && x.AckTs != null && !x.Shelved && !x.Suppressed),
                AlarmListState.Shelved => query.Where(x => x.EndTs == null && x.Shelved),
                AlarmListState.Suppressed => query.Where(x => x.EndTs == null && x.Suppressed),
                _ => throw new ArgumentOutOfRangeException(nameof(filter))
            };
            if (filter.Level is { } level) query = query.Where(x => x.Level == level);
            if (filter.Category is { } category) query = query.Where(x => x.Category == category);
            if (filter.TagId is { } tagId) query = query.Where(x => x.TagId == tagId);
            if (filter.TagIds is { Length: > 0 } selectedTags) query = query.Where(x => x.TagId != null && selectedTags.Contains(x.TagId.Value));
            if (filter.Simulated is bool simulated) query = query.Where(x => x.Simulated == simulated);
            if (touch && from is long touchFrom && to is long touchTo)
                query = query.Where(x =>
                    (x.StartTs >= touchFrom && x.StartTs <= touchTo)
                    || (x.AckTs != null && x.AckTs >= touchFrom && x.AckTs <= touchTo)
                    || (x.EndTs != null && x.EndTs >= touchFrom && x.EndTs <= touchTo));
            foreach (var term in (filter.Keyword ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            {
                var normalized = term.ToLowerInvariant();
                // 关键词同时匹配中英文文案，英文界面可以用英文报警内容搜索。
                query = query.Where(x => x.Message.ToLower().Contains(normalized) || (x.MessageEn != null && x.MessageEn.ToLower().Contains(normalized)));
            }
            if (filter.VisibleTagIds is not null || filter.VisibleDeviceIds is not null)
            {
                var tagIds = filter.VisibleTagIds ?? [];
                var deviceIds = filter.VisibleDeviceIds ?? [];
                var includeSystem = filter.IncludeSystemAlarms;
                query = query.Where(x => x.TagId != null ? tagIds.Contains(x.TagId.Value)
                    : x.DeviceId != null ? deviceIds.Contains(x.DeviceId.Value)
                    : includeSystem);
            }
        }

        return query;
    }

    public async Task<bool> AckAsync(int id, string user, CancellationToken cancellationToken = default) =>
        await AckAsync(id, user, null, cancellationToken) is not null;

    // 确认可附备注；已确认的报警再次确认只追加备注，不改首次确认人和时间。
    public async Task<AlarmEvent?> AckAsync(int id, string user, string? note, CancellationToken cancellationToken = default)
    {
        var correlationId = CorrelationContext.Current ?? CorrelationContext.NewId();
        using var correlationScope = CorrelationContext.With(correlationId);
        await using var db = await _contextFactory.CreateDbContextAsync(cancellationToken);
        var alarm = await db.AlarmEvents.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (alarm is null)
        {
            return null;
        }

        note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        var now = ScadaTime.NowMs();
        // 确认走状态转换表：Unack→Acked、RtnUnack→Normal 为首次确认；Acked/Normal 仅追加备注。
        var decision = AlarmStateMachine.Decide(AlarmStateMachine.LifecycleOf(alarm), AlarmLifecycleEvent.Ack);
        if (!decision.Allowed) return null;
        var first = decision.From is AlarmLifecycleState.Unack or AlarmLifecycleState.RtnUnack;
        if (first)
        {
            alarm.AckUser = user;
            alarm.AckTs = now;
        }
        if (first || note is not null)
            db.AlarmActivities.Add(new AlarmActivity
            {
                AlarmEventId = id, Ts = now, User = user, Action = first ? "ack" : "comment", Note = note,
                CorrelationId = correlationId
            });
        // 报警确认单独写入操作审计（与声光试响/消音审计分开，TargetType 区分为 AlarmEvent）。
        if (first)
            db.OperationLogs.Add(new OperationLog
            {
                UserName = user, Ts = now, Action = $"报警确认 #{id}", Result = "已确认",
                TargetType = "AlarmEvent", TargetId = id.ToString(System.Globalization.CultureInfo.InvariantCulture), Details = note,
                CorrelationId = correlationId
            });
        await db.SaveChangesAsync(cancellationToken);
        if (!first) return alarm;
        try
        {
            await _notifier.PublishAlarmAsync(alarm, "ack", cancellationToken);
        }
        catch
        {
            // notification failure must not fail the ack
        }

        return alarm;
    }

    public async Task<AlarmActivity?> AddNoteAsync(int id, string user, string note, CancellationToken cancellationToken = default)
    {
        var correlationId = CorrelationContext.Current ?? CorrelationContext.NewId();
        using var correlationScope = CorrelationContext.With(correlationId);
        await using var db = await _contextFactory.CreateDbContextAsync(cancellationToken);
        if (!await db.AlarmEvents.AnyAsync(x => x.Id == id, cancellationToken)) return null;
        var activity = new AlarmActivity
        {
            AlarmEventId = id, Ts = ScadaTime.NowMs(), User = user, Action = "comment", Note = note.Trim(),
            CorrelationId = correlationId
        };
        db.AlarmActivities.Add(activity);
        await db.SaveChangesAsync(cancellationToken);
        return activity;
    }

    public async Task<(AlarmEvent Alarm, IReadOnlyList<AlarmActivity> Activities, IReadOnlyList<AlarmNotificationLog> Notifications)?> TimelineAsync(int id, CancellationToken cancellationToken = default)
    {
        await using var db = await _contextFactory.CreateDbContextAsync(cancellationToken);
        var alarm = await db.AlarmEvents.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (alarm is null) return null;
        var activities = await db.AlarmActivities.AsNoTracking().Where(x => x.AlarmEventId == id).OrderBy(x => x.Ts).ThenBy(x => x.Id).ToListAsync(cancellationToken);
        var notifications = await db.AlarmNotificationLogs.AsNoTracking().Where(x => x.AlarmEventId == id).OrderBy(x => x.Ts).ThenBy(x => x.Id).ToListAsync(cancellationToken);
        return (alarm, activities, notifications);
    }
}
