using Scada.Core.Entities;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Server.Auth;

namespace Scada.Server.Endpoints;

public sealed record RealtimeFreshness(int TagId, long StaleAfterMs);

public static class RealtimeEndpoints
{
    public static void MapRealtimeEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/realtime", async (
            string? tagIds,
            HttpContext http,
            IRealtimeCache cache) =>
        {
            var access = await http.GetAccessAsync();
            var ids = EndpointHelpers.ParseIds(tagIds);
            var values = ids.Length == 0
                ? cache.Snapshot().Values.OrderBy(x => x.TagId).ToList()
                : cache.GetMany(ids);
            // 无权区域的测点直接过滤，不返回也不报错，避免泄露存在性。
            return Results.Ok(values.Where(x => access.CanTag(Permission.View, x.TagId)).ToList());
        });

        app.MapGet("/api/realtime/freshness", async (
            string? tagIds,
            HttpContext http,
            IConfigSnapshot config) =>
        {
            var access = await http.GetAccessAsync();
            var ids = EndpointHelpers.ParseIds(tagIds);
            var tags = ids.Length == 0
                ? config.Tags
                : ids.Select(id => config.TryGetTag(id, out var tag) ? tag : null).OfType<Tag>().ToList();
            var rows = new List<RealtimeFreshness>();
            foreach (var tag in tags)
            {
                if (!access.CanTag(Permission.View, tag.Id)) continue;
                Device? device = null;
                if (tag.DeviceId is int deviceId)
                {
                    if (!config.TryGetDevice(deviceId, out var found)) continue;
                    device = found;
                }
                rows.Add(new(tag.Id, TagFreshness.StaleAfterMs(tag, device)));
            }
            return Results.Ok(rows);
        }).Produces<List<RealtimeFreshness>>(StatusCodes.Status200OK);
    }
}
