using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Data;

namespace Scada.Engine.Notifications;

// 通知路由配置快照加载器：一次性批量读取启用的路由、启用的通道、全部班次，
// 以及授权模型中批量构建好的测点/设备区域关系，供整轮扫描在内存中完成匹配。
// 每轮扫描调用 RefreshAsync 强制读取最新配置，因此修改通知配置后下一轮扫描立即生效。
public sealed class NotificationRoutingCache
{
    private readonly IDbContextFactory<ConfigDbContext> _factory;
    private readonly AccessModelProvider _access;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private NotificationRoutingSnapshot? _current;
    private long _generation;

    public NotificationRoutingCache(IDbContextFactory<ConfigDbContext> factory, AccessModelProvider access)
    {
        _factory = factory;
        _access = access;
    }

    // 最近一次构建的快照，供诊断/测试观察；配置变更后由下一次加载覆盖。
    public NotificationRoutingSnapshot? Current => Volatile.Read(ref _current);

    public void Invalidate()
    {
        Interlocked.Increment(ref _generation);
        Volatile.Write(ref _current, null);
    }

    // 事件触发/恢复通知：读取最新通知配置；测点/设备区域关系复用授权模型的批加载缓存。
    public Task<NotificationRoutingSnapshot> GetSnapshotAsync(CancellationToken ct = default) => LoadAsync(refreshAreas: false, ct);

    // 升级扫描：每轮扫描开始时调用一次，读取最新通知配置并刷新测点/设备区域关系（仍为整表批量读取）。
    public Task<NotificationRoutingSnapshot> RefreshAsync(CancellationToken ct = default) => LoadAsync(refreshAreas: true, ct);

    private async Task<NotificationRoutingSnapshot> LoadAsync(bool refreshAreas, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var generation = Interlocked.Read(ref _generation);
            List<NotificationRoute> routes;
            Dictionary<int, NotificationChannel> channels;
            Dictionary<int, DutyShift> shifts;
            await using (var db = await _factory.CreateDbContextAsync(ct))
            {
                routes = await db.NotificationRoutes.AsNoTracking()
                    .Where(x => x.Enabled)
                    .OrderBy(x => x.Id)
                    .ToListAsync(ct);
                if (routes.Count == 0)
                {
                    var empty = new NotificationRoutingSnapshot(routes, new Dictionary<int, NotificationChannel>(), new Dictionary<int, DutyShift>(),
                        new Dictionary<int, int[]>(), new Dictionary<int, int>(), ScadaTime.NowMs());
                    if (generation == Interlocked.Read(ref _generation)) Volatile.Write(ref _current, empty);
                    return empty;
                }
                channels = await db.NotificationChannels.AsNoTracking().Where(x => x.Enabled).ToDictionaryAsync(x => x.Id, ct);
                shifts = await db.DutyShifts.AsNoTracking().ToDictionaryAsync(x => x.Id, ct);
            }

            var model = refreshAreas ? await _access.ReloadAsync(ct) : await _access.GetAsync(ct);
            var snapshot = new NotificationRoutingSnapshot(routes, channels, shifts, model.TagAreas, model.DeviceAreas, ScadaTime.NowMs());
            if (generation == Interlocked.Read(ref _generation)) Volatile.Write(ref _current, snapshot);
            return snapshot;
        }
        finally { _gate.Release(); }
    }
}