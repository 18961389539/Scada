using Scada.Core.Entities;

namespace Scada.Engine.Notifications;

// 一轮通知路由匹配所需的配置只读快照：启用的路由、启用的通道、班次，以及批量加载的测点/设备区域关系。
// 快照在每轮升级扫描开始时构建一次，循环内只做内存匹配，不再逐条报警查询配置库。
public sealed class NotificationRoutingSnapshot
{
    private static readonly int[] DefaultAreas = [Area.DefaultId];

    public NotificationRoutingSnapshot(
        IReadOnlyList<NotificationRoute> routes,
        IReadOnlyDictionary<int, NotificationChannel> channels,
        IReadOnlyDictionary<int, DutyShift> shifts,
        IReadOnlyDictionary<int, int[]> tagAreas,
        IReadOnlyDictionary<int, int> deviceAreas,
        long builtAtMs)
    {
        Routes = routes;
        StandardRoutes = routes.Where(x => x.Enabled && x.EscalateAfterMinutes is null).ToArray();
        EscalationRoutes = routes.Where(x => x.Enabled && x.EscalateAfterMinutes is not null).ToArray();
        Channels = channels;
        Shifts = shifts;
        TagAreas = tagAreas;
        DeviceAreas = deviceAreas;
        BuiltAtMs = builtAtMs;
    }

    // 配置库中启用的全部路由（按 Id 排序，保持与旧查询一致的匹配顺序）。
    public IReadOnlyList<NotificationRoute> Routes { get; }
    // 触发/恢复路由：启用且不是升级路由（EscalateAfterMinutes == null）。
    public IReadOnlyList<NotificationRoute> StandardRoutes { get; }
    // 升级路由：启用且 EscalateAfterMinutes != null。
    public IReadOnlyList<NotificationRoute> EscalationRoutes { get; }
    // 仅包含启用的通道，等价于旧 MatchingRoutesAsync 的 Enabled 过滤。
    public IReadOnlyDictionary<int, NotificationChannel> Channels { get; }
    public IReadOnlyDictionary<int, DutyShift> Shifts { get; }
    // 测点 -> 所需区域集合；缺失测点回退到默认区域，与 AccessModel.AreasOfTag 一致。
    public IReadOnlyDictionary<int, int[]> TagAreas { get; }
    // 设备 -> 区域；缺失设备回退到默认区域。
    public IReadOnlyDictionary<int, int> DeviceAreas { get; }
    public long BuiltAtMs { get; }

    public IReadOnlyList<NotificationRoute> RoutesFor(bool escalation) => escalation ? EscalationRoutes : StandardRoutes;

    // 报警所属区域：测点按授权模型推导（计算测点可能跨多个区域），设备按设备区域；
    // 网关级报警不属于任何区域，只走全区域路由。与 AlarmNotificationDispatcher.AreasOfAsync 保持一致。
    public int[] AreasOf(AlarmEvent alarm)
    {
        if (alarm.FloodAreaId is int floodArea) return [floodArea];
        if (alarm.TagId is int tag) return TagAreas.TryGetValue(tag, out var areas) ? areas : DefaultAreas;
        if (alarm.DeviceId is int device) return DeviceAreas.TryGetValue(device, out var area) ? [area] : DefaultAreas;
        return [];
    }
}
