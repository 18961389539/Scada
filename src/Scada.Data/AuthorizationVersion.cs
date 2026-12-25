using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Models;

namespace Scada.Data;

/// <summary>授权模型数据版本快照，来自配置库的单行版本表。</summary>
public sealed record AuthorizationVersionSnapshot(
    long Version,
    long ChangedAt,
    string ChangedBy,
    string ChangeType)
{
    public static AuthorizationVersionSnapshot Empty { get; } = new(0, 0, "system", "unknown");
}

/// <summary>
/// 跨进程/跨节点的版本读取入口。SQLite WAL 下单行查询不写库、不抢写锁，
/// 是所有节点（含无 Redis/无 SignalR 的 Collector/Engine 宿主）的统一兜底通道。
/// </summary>
public interface IAuthorizationVersionSource
{
    Task<AuthorizationVersionSnapshot> ReadAsync(CancellationToken cancellationToken = default);
}

public sealed class ConfigDbAuthorizationVersionSource(IDbContextFactory<ConfigDbContext> factory)
    : IAuthorizationVersionSource
{
    public async Task<AuthorizationVersionSnapshot> ReadAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var row = await db.AuthorizationModelVersions.AsNoTracking()
            .Where(x => x.Id == AuthorizationModelVersion.SingletonId)
            .Select(x => new { x.Version, x.ChangedAt, x.ChangedBy, x.ChangeType })
            .FirstOrDefaultAsync(cancellationToken);
        // 表缺失或版本行缺失必须显式失败并让调用方 fail-closed，绝不能当作“无变更”沿用旧缓存。
        return row is null
            ? throw new InvalidOperationException("授权模型版本表缺少 Id=1 的记录，无法确定权限模型是否最新")
            : new AuthorizationVersionSnapshot(row.Version, row.ChangedAt, row.ChangedBy, row.ChangeType);
    }
}

/// <summary>
/// 跨节点失效广播抽象。默认落数据库通知表；Redis Pub/Sub、SignalR 管理消息、
/// 网关广播可实现同一接口即插即用，无需改动 AccessModelProvider。
/// </summary>
public interface IAuthorizationChangePublisher
{
    Task PublishAsync(AuthorizationVersionSnapshot version, string reason, CancellationToken cancellationToken = default);
}

/// <summary>
/// 数据库通知表：每个 Version 至多一条（唯一索引 + INSERT OR IGNORE），
/// 供外部订阅者/管理端按 Version 递增顺序消费失效事件。
/// </summary>
public sealed class DatabaseAuthorizationChangePublisher(
    IDbContextFactory<ConfigDbContext> factory,
    string? sourceNodeId = null) : IAuthorizationChangePublisher
{
    public string SourceNodeId { get; } = sourceNodeId ?? $"{Environment.MachineName}:{Environment.ProcessId}";

    public async Task PublishAsync(AuthorizationVersionSnapshot version, string reason, CancellationToken cancellationToken = default)
    {
        if (version.Version <= 0) return;
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        await db.Database.ExecuteSqlRawAsync(
            "INSERT OR IGNORE INTO \"AuthorizationModelChangeEvent\" " +
            "(\"Version\", \"ChangedAt\", \"ChangedBy\", \"ChangeType\", \"SourceNodeId\") " +
            "VALUES ({0}, {1}, {2}, {3}, {4})",
            [version.Version, version.ChangedAt, Clip(version.ChangedBy, 100), Clip(reason, 64), Clip(SourceNodeId, 100)],
            cancellationToken);
    }

    private static string Clip(string? value, int max)
    {
        var text = string.IsNullOrWhiteSpace(value) ? "unknown" : value.Trim();
        return text.Length <= max ? text : text[..max];
    }
}

/// <summary>在业务写事务内标注授权变更的操作人与原因（版本递增由数据库触发器保证）。</summary>
public static class AuthorizationModelVersionStore
{
    public static async Task MarkChangeAsync(ConfigDbContext db, string actor, string? changeType = null, CancellationToken ct = default)
    {
        if (changeType is null)
        {
            // 保留触发器写入的 ChangeType（例如 UserRoleAssignment:Insert），只补记真实操作人。
            await db.Database.ExecuteSqlRawAsync(
                "UPDATE \"AuthorizationModelVersion\" SET \"ChangedAt\" = {0}, \"ChangedBy\" = {1} WHERE \"Id\" = 1",
                [ScadaTime.NowMs(), Clip(actor, 100)], ct);
        }
        else
        {
            await db.Database.ExecuteSqlRawAsync(
                "UPDATE \"AuthorizationModelVersion\" SET \"ChangedAt\" = {0}, \"ChangedBy\" = {1}, \"ChangeType\" = {2} WHERE \"Id\" = 1",
                [ScadaTime.NowMs(), Clip(actor, 100), Clip(changeType, 64)], ct);
        }
    }

    private static string Clip(string? value, int max)
    {
        var text = string.IsNullOrWhiteSpace(value) ? "system" : value.Trim();
        return text.Length <= max ? text : text[..max];
    }
}

/// <summary>授权模型缓存的可观测快照：版本、变更时间、构建耗时、项目数、命中率、失效原因。</summary>
public sealed record AccessModelCacheDiagnostics(
    string SiteId,
    string CacheKey,
    long Version,
    long ChangedAt,
    string ChangedBy,
    string ChangeType,
    double BuildDurationMs,
    double MaxBuildDurationMs,
    long ItemCount,
    long DeviceCount,
    long TagCount,
    long UserCount,
    double HitRate,
    long Hits,
    long Misses,
    long Rebuilds,
    long Invalidations,
    long VersionChecks,
    long VersionCheckFailures,
    long FailClosedCount,
    string LastInvalidationReason,
    bool Degraded,
    long Generation)
{
    public static AccessModelCacheDiagnostics Empty(string siteId) => new(
        siteId, AccessModelProvider.CacheKey(siteId, 0), 0, 0, "system", "init",
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, "none", false, 0);
}
