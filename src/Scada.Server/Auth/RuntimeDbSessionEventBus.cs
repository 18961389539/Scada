using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Data;
using Scada.Server.Ha;

namespace Scada.Server.Auth;

/// <summary>节点间撤销事件总线首版：RuntimeDb 表 + 2 秒轮询，无需额外消息中间件。</summary>
public sealed class RuntimeDbSessionEventBus(
    IDbContextFactory<RuntimeDbContext> factory,
    IOptions<HaOptions>? haOptions = null,
    TimeProvider? clock = null) : ISessionEventBus
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public string NodeId { get; } = !string.IsNullOrWhiteSpace(haOptions?.Value.NodeId)
        ? haOptions.Value.NodeId
        : "standalone-" + Environment.MachineName;

    public async Task PublishUserRevocationAsync(int userId, CancellationToken cancellationToken = default)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        db.AuthSessionRevocationEvents.Add(new AuthSessionRevocationEvent
        {
            NodeId = NodeId,
            Kind = "user",
            Target = userId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            CreatedTs = _clock.GetUtcNow().ToUnixTimeMilliseconds()
        });
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task PublishSessionRevocationsAsync(IEnumerable<string> sessionIds, CancellationToken cancellationToken = default)
    {
        var ids = sessionIds.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.Ordinal).ToArray();
        if (ids.Length == 0) return;
        var now = _clock.GetUtcNow().ToUnixTimeMilliseconds();
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        db.AuthSessionRevocationEvents.AddRange(ids.Select(id => new AuthSessionRevocationEvent
        {
            NodeId = NodeId,
            Kind = "session",
            Target = id,
            CreatedTs = now
        }));
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<SessionRevocationNotice>> ReadAfterAsync(long afterId, CancellationToken cancellationToken = default)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        return await db.AuthSessionRevocationEvents.AsNoTracking()
            .Where(x => x.Id > afterId)
            .OrderBy(x => x.Id)
            .Take(200)
            .Select(x => new SessionRevocationNotice(x.Id, x.Kind, x.Target, x.NodeId, x.CreatedTs))
            .ToListAsync(cancellationToken);
    }
}
