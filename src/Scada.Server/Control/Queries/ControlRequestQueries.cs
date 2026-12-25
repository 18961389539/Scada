using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Security;
using Scada.Data;
using Scada.Engine.Control;
using Scada.Server.Auth;
using Scada.Server.Endpoints;
using Scada.Server.Infrastructure.Authorization;
using Scada.Server.Infrastructure.Paging;
using Scada.Server.Recipes.Mappers;
using Scada.Server.Services;

namespace Scada.Server.Control.Queries;

public static class ControlRequestQueries
{
    public static async Task<IResult> ListRequestsAsync(string? status, int? take, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        ControlWorkflowService workflow, CancellationToken ct)
    {
        await workflow.ExpireAsync(ct);
        var access = await http.GetAccessAsync();
        var size = PageLimits.Resolve(access, take);
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var query = runtime.ControlRequests.AsNoTracking();
        var filteredStatus = Enum.TryParse<ControlRequestStatus>(status, true, out var s);
        if (filteredStatus) query = query.Where(x => x.Status == s);
        // 先按能看的测点、顺控区域、配方区域收窄。先截再过滤时，别的区域的新请求会把本区域的挤掉。
        if (access.AreasWith(Permission.View) is { } areas)
        {
            var allowed = areas.ToArray();
        var tagIds = TagVisibility.AllowedTagIds(access, Permission.View);
        var sequenceIds = await AreaVisibility.VisibleIds(db.ControlSequences.AsNoTracking(), access,
            x => x.AreaId, x => x.Id, Permission.View).ToArrayAsync(ct);
            var visibleDownloads = runtime.RecipeDownloads.AsNoTracking().Where(x => allowed.Contains(x.AreaId)).Select(x => x.Id);
            IQueryable<ControlRequest>? visible = null;
            void Add(IQueryable<ControlRequest> part) => visible = visible is null ? part : visible.Concat(part);
            if (tagIds.Length > 0) Add(query.Where(x => x.TagId != null && tagIds.Contains(x.TagId.Value)));
            Add(query.Where(x => x.TagId == null && x.RecipeDownloadId != null && visibleDownloads.Contains(x.RecipeDownloadId.Value)));
            Add(query.Where(x => x.TagId == null && x.RecipeDownloadId == null && x.SequenceId != null && sequenceIds.Contains(x.SequenceId.Value)));
            query = visible ?? query.Where(x => false);
        }
        // 未指定状态时，待复核单独取出。否则本区域更新的已完成请求会把还没批的挤出最近 300 条。
        List<ControlRequest> list;
        var more = false;
        if (filteredStatus)
        {
            var rows = await query.OrderByDescending(x => x.RequestedTs).Take(size + 1).ToListAsync(ct);
            more = rows.Count > size;
            list = rows.Take(size).ToList();
        }
        else
        {
            var pending = await query.Where(x => x.Status == ControlRequestStatus.Pending).OrderByDescending(x => x.RequestedTs).Take(size + 1).ToListAsync(ct);
            more = pending.Count > size;
            var rest = await query.Where(x => x.Status != ControlRequestStatus.Pending).OrderByDescending(x => x.RequestedTs).Take(size + 1).ToListAsync(ct);
            more |= rest.Count > size;
            list = pending.Concat(rest).OrderByDescending(x => x.RequestedTs).ToList();
        }
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var sequences = await db.ControlSequences.AsNoTracking().ToDictionaryAsync(x => x.Id, ct);
        var downloadIds = list.Where(x => x.RecipeDownloadId is not null).Select(x => x.RecipeDownloadId!.Value).ToList();
        var downloads = await runtime.RecipeDownloads.AsNoTracking().Where(x => downloadIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        var uid = http.User.GetUserId();
        bool Visible(ControlRequest x) => x.TagId is int t ? access.CanTag(Permission.View, t)
            : x.RecipeDownloadId is int d ? downloads.TryGetValue(d, out var dl) && access.Has(Permission.View, dl.AreaId)
            : sequences.TryGetValue(x.SequenceId ?? 0, out var q) && access.Has(Permission.View, q.AreaId);
        var items = list.Where(Visible).Select(x => new
        {
            request = x, sequenceName = x.SequenceId is int q && sequences.TryGetValue(q, out var seq) ? seq.Name : null,
            recipe = x.RecipeDownloadId is int d && downloads.TryGetValue(d, out var dl) ? RecipeMapper.DownloadView(dl) : null,
            mine = x.RequestedByUserId == uid
        }).ToList();
        sw.Stop();
        PageGovernance.Apply(http, size, items, more, queryTimeMs: sw.Elapsed.TotalMilliseconds);
        return Results.Ok(items);
    }
}
