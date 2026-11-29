using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Data;

namespace Scada.Server.Services;

public static class HmiWorkstationPresenceService
{
    public static async Task TouchAsync(
        IDbContextFactory<ConfigDbContext> factory,
        int workstationId,
        CancellationToken cancellationToken,
        IEnumerable<HmiReportedDisplay>? displays = null)
    {
        if (workstationId <= 0) return;
        try
        {
            await using var db = await factory.CreateDbContextAsync(cancellationToken);
            var row = await db.HmiWorkstations.SingleOrDefaultAsync(x => x.Id == workstationId, cancellationToken);
            if (row is null) return;
            row.LastSeenTs = ScadaTime.NowMs();
            if (displays is not null)
                row.DisplaysJson = HmiWorkstationPresence.SerializeDisplays(displays);
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (Exception)
        {
            // 在线状态失败不能阻断桌面心跳或控制台操作。
        }
    }

    public static async Task StampAsync(ConfigDbContext db, IEnumerable<HmiWorkstation> rows, CancellationToken cancellationToken)
    {
        var list = rows as IList<HmiWorkstation> ?? rows.ToList();
        if (list.Count == 0) return;
        var layoutIds = list.Where(x => x.LayoutId is int).Select(x => x.LayoutId!.Value).Distinct().ToList();
        var names = layoutIds.Count == 0
            ? new Dictionary<int, string>()
            : await db.HmiLayouts.AsNoTracking()
                .Where(x => layoutIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, x => x.PublishedName ?? x.Name, cancellationToken);
        var now = ScadaTime.NowMs();
        foreach (var row in list)
        {
            string? layoutName = null;
            if (row.LayoutId is int lid) names.TryGetValue(lid, out layoutName);
            HmiWorkstationPresence.Stamp(row, layoutName, now);
        }
    }
}
