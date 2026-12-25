using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Data;

namespace Scada.Server.Services;

/// <summary>把本节点实时连接的节点标识与最后心跳写入 RuntimeDb，供运维查询与失效连接治理。</summary>
public sealed class SessionConnectionHeartbeatWorker(
    SessionRegistry registry,
    IDbContextFactory<RuntimeDbContext> factory,
    ILogger<SessionConnectionHeartbeatWorker> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try { await SweepAsync(stoppingToken); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
                catch (Exception ex) { logger.LogWarning(ex, "实时连接心跳登记失败，下个周期重试"); }
            }
        }
        catch (OperationCanceledException) { }
    }

    public async Task<int> SweepAsync(CancellationToken cancellationToken = default)
    {
        var snapshot = registry.Snapshots();
        var node = registry.NodeId;
        var ids = snapshot.Select(x => x.ConnectionId).ToArray();
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        await db.AuthRealtimeConnections
            .Where(x => x.NodeId == node && !ids.Contains(x.ConnectionId))
            .ExecuteDeleteAsync(cancellationToken);

        var known = await db.AuthRealtimeConnections
            .Where(x => ids.Contains(x.ConnectionId))
            .Select(x => x.ConnectionId)
            .ToListAsync(cancellationToken);
        var knownSet = known.ToHashSet(StringComparer.Ordinal);
        db.AuthRealtimeConnections.AddRange(snapshot.Where(x => !knownSet.Contains(x.ConnectionId)).Select(x => new AuthRealtimeConnection
        {
            ConnectionId = x.ConnectionId,
            NodeId = x.NodeId,
            UserId = x.UserId,
            Role = x.Role,
            CredentialsVersion = x.CredentialsVersion,
            AccessSignature = x.AccessSignature,
            SessionId = x.SessionId,
            LastHeartbeatTs = x.LastHeartbeatTs
        }));
        foreach (var item in snapshot)
        {
            if (!knownSet.Contains(item.ConnectionId)) continue;
            await db.AuthRealtimeConnections.Where(x => x.ConnectionId == item.ConnectionId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.LastHeartbeatTs, item.LastHeartbeatTs)
                    .SetProperty(x => x.SessionId, item.SessionId), cancellationToken);
        }
        await db.SaveChangesAsync(cancellationToken);
        return snapshot.Count;
    }
}
