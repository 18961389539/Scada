using Scada.Core.Entities;

namespace Scada.Engine.Notifications;

public readonly record struct NotificationRouteMatch(NotificationRoute Route, NotificationChannel Channel);

// 纯内存通知路由匹配：过滤条件与顺序与旧版逐条查库的 MatchingRoutesAsync 完全一致。
public sealed class NotificationRouteMatcher
{
    private readonly NotificationRoutingSnapshot _snapshot;
    private readonly DateTimeOffset _shiftTime;

    public NotificationRouteMatcher(NotificationRoutingSnapshot snapshot, DateTimeOffset shiftTime)
    {
        _snapshot = snapshot;
        _shiftTime = shiftTime;
    }

    public NotificationRoutingSnapshot Snapshot => _snapshot;

    public int[] AreasOf(AlarmEvent alarm) => _snapshot.AreasOf(alarm);

    public IReadOnlyList<NotificationRouteMatch> Match(AlarmEvent alarm, bool escalation)
    {
        var routes = _snapshot.RoutesFor(escalation);
        if (routes.Count == 0) return [];
        var areas = _snapshot.AreasOf(alarm);
        var matches = new List<NotificationRouteMatch>();
        foreach (var route in routes)
        {
            if (alarm.Level < route.MinLevel) continue;
            if (route.AreaId is int area && !Contains(areas, area)) continue;
            if (route.ShiftId is int shiftId && (!_snapshot.Shifts.TryGetValue(shiftId, out var shift)
                || !AlarmNotificationDispatcher.ShiftActive(shift, _shiftTime))) continue;
            if (alarm.Simulated && !route.IncludeSimulated) continue;
            if (!_snapshot.Channels.TryGetValue(route.ChannelId, out var channel)) continue;
            matches.Add(new NotificationRouteMatch(route, channel));
        }
        return matches;
    }

    private static bool Contains(int[] areas, int area)
    {
        for (var i = 0; i < areas.Length; i++)
            if (areas[i] == area) return true;
        return false;
    }
}