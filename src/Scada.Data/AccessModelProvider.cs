using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Security;

namespace Scada.Data;

// 授权模型缓存：以配置库的版本号为准，变更时主动失效并版本化重建。
// SemaphoreSlim 只有用到 AvailableWaitHandle 才分配内核句柄；本类只用 WaitAsync/Release，
// 没有需要释放的非托管资源，CA1001 在这里是误报。
[SuppressMessage("Microsoft.Usage", "CA1001:Types that own disposable fields should be disposable", Justification = "SemaphoreSlim 仅使用 WaitAsync/Release，不分配等待句柄")]
public sealed class AccessModelProvider
{
    /// <summary>无版本源（自定义加载器）时的兼容兜底 TTL；有版本源时由版本号驱动，不再按 3 秒重复读库。</summary>
    public static readonly TimeSpan Ttl = TimeSpan.FromSeconds(3);

    /// <summary>热路径与后台监听的默认版本检查周期：200ms 检查 + 构建耗时 &lt; 1s 满足跨节点生效门槛。</summary>
    public static readonly TimeSpan DefaultVersionCheckInterval = TimeSpan.FromMilliseconds(200);

    private readonly Func<CancellationToken, Task<AccessModel>> _loader;
    private readonly IAuthorizationVersionSource? _versionSource;
    private readonly IAuthorizationChangePublisher[] _publishers;
    private readonly ILogger<AccessModelProvider>? _logger;
    private readonly string _siteId;
    private readonly TimeSpan _versionCheckInterval;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private CacheEntry? _entry;
    private long _knownVersion;
    private AuthorizationVersionSnapshot _knownSnapshot = AuthorizationVersionSnapshot.Empty;
    private long _generation;
    private long _lastVersionCheckMs;
    private string _lastInvalidationReason = "none";
    private bool _degraded;
    private long _hits;
    private long _misses;
    private long _rebuilds;
    private long _invalidations;
    private long _versionChecks;
    private long _versionCheckFailures;
    private long _failClosedCount;
    private double _maxBuildDurationMs;

    public AccessModelProvider(
        IDbContextFactory<ConfigDbContext> factory,
        IAuthorizationVersionSource? versionSource = null,
        IEnumerable<IAuthorizationChangePublisher>? publishers = null,
        ILogger<AccessModelProvider>? logger = null,
        string? siteId = null,
        TimeSpan? versionCheckInterval = null)
        : this(
            async ct =>
            {
                await using var db = await factory.CreateDbContextAsync(ct);
                return await BuildAsync(db, ct);
            },
            versionSource ?? new ConfigDbAuthorizationVersionSource(factory),
            publishers,
            logger,
            siteId,
            versionCheckInterval)
    {
    }

    // 测试或特殊宿主可直接提供模型加载器；不传版本源时沿用 Ttl 语义。
    public AccessModelProvider(
        Func<CancellationToken, Task<AccessModel>> loader,
        IAuthorizationVersionSource? versionSource = null,
        IEnumerable<IAuthorizationChangePublisher>? publishers = null,
        ILogger<AccessModelProvider>? logger = null,
        string? siteId = null,
        TimeSpan? versionCheckInterval = null)
    {
        _loader = loader;
        _versionSource = versionSource;
        _publishers = publishers?.ToArray() ?? [];
        _logger = logger;
        _siteId = string.IsNullOrWhiteSpace(siteId) ? "default" : siteId.Trim();
        _versionCheckInterval = versionCheckInterval is { } interval && interval > TimeSpan.Zero
            ? interval
            : DefaultVersionCheckInterval;
    }

    public long Generation => Interlocked.Read(ref _generation);
    public string SiteId => _siteId;

    public string CurrentCacheKey => CacheKey(_siteId, CurrentVersion().Version);

    private AuthorizationVersionSnapshot CurrentVersion()
    {
        var active = Volatile.Read(ref _entry);
        if (active is not null) return active.Version;
        return Interlocked.Read(ref _knownVersion) > 0
            ? Volatile.Read(ref _knownSnapshot)
            : AuthorizationVersionSnapshot.Empty;
    }

    private void SetKnownVersion(AuthorizationVersionSnapshot snapshot)
    {
        Volatile.Write(ref _knownSnapshot, snapshot);
        Interlocked.Exchange(ref _knownVersion, snapshot.Version);
    }

    /// <summary>版本化缓存键格式：AccessModel:{siteId}:{version}。</summary>
    public static string CacheKey(string siteId, long version) =>
        $"AccessModel:{(string.IsNullOrWhiteSpace(siteId) ? "default" : siteId)}:{version.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>本地主动失效（同节点写操作完成后调用，避免等待下一个版本检查周期）。</summary>
    public void Invalidate() => Invalidate("manual");

    public void Invalidate(string reason)
    {
        Interlocked.Increment(ref _generation);
        Interlocked.Increment(ref _invalidations);
        Volatile.Write(ref _lastInvalidationReason, string.IsNullOrWhiteSpace(reason) ? "manual" : reason);
        Volatile.Write(ref _entry, null);
        Interlocked.Exchange(ref _lastVersionCheckMs, 0);
        _logger?.LogInformation("授权模型缓存失效 Site={SiteId} Reason={Reason} Generation={Generation} PreviousKey={CacheKey}",
            _siteId, reason, Generation, CurrentCacheKey);
    }

    /// <summary>
    /// 响应外部版本变化：失效旧模型、广播失效事件并立即后台重建，使请求不会撞上重建等待。
    /// 返回 true 表示确实观测到了新版本。
    /// </summary>
    public async Task<bool> ApplyExternalVersionAsync(
        AuthorizationVersionSnapshot snapshot,
        string? reason = null,
        CancellationToken cancellationToken = default)
    {
        if (_versionSource is null || snapshot.Version <= Interlocked.Read(ref _knownVersion)) return false;

        Interlocked.Exchange(ref _lastVersionCheckMs, ScadaTime.NowMs());
        var label = string.IsNullOrWhiteSpace(reason) ? snapshot.ChangeType : reason;
        Invalidate(label);
        SetKnownVersion(snapshot);
        PublishAsync(snapshot, label);
        try
        {
            await RebuildAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex)
        {
            // RebuildAsync 内部已经 fail-closed；这里只兜底异常冒泡，不能停掉后台监听。
            _logger?.LogWarning(ex, "授权模型版本 {Version} 预重建失败，后续请求将按安全降级处理", snapshot.Version);
        }
        return true;
    }

    public async Task<AccessModel> GetAsync(CancellationToken ct = default)
    {
        var entry = Volatile.Read(ref _entry);
        if (_versionSource is not null)
        {
            var now = ScadaTime.NowMs();
            var last = Interlocked.Read(ref _lastVersionCheckMs);
            if (Volatile.Read(ref _degraded))
            {
                // 版本不可验证时绝不放行旧模型；仅在达到检查周期后尝试恢复。
                if (now - last >= _versionCheckInterval.TotalMilliseconds &&
                    Interlocked.CompareExchange(ref _lastVersionCheckMs, now, last) == last)
                {
                    var recovered = await TryReadVersionAsync(ct);
                    if (recovered is null) return FailClosed("version-source-unavailable");
                    Volatile.Write(ref _degraded, false);
                    SetKnownVersion(recovered);
                    Invalidate($"recovered:{recovered.Version}");
                    entry = null;
                }
                else return FailClosed("version-source-unavailable");
            }
            else if (entry is not null && now - last < _versionCheckInterval.TotalMilliseconds)
            {
                Interlocked.Increment(ref _hits);
                return entry.Model;
            }
            else if (Interlocked.CompareExchange(ref _lastVersionCheckMs, now, last) == last)
            {
                // 由单个请求做轻量单行版本检查；其它并发请求直接使用当前缓存，避免高并发排队。
                var current = await TryReadVersionAsync(ct);
                if (current is null) return FailClosed("version-source-unavailable");
                if (current.Version > Interlocked.Read(ref _knownVersion))
                {
                    SetKnownVersion(current);
                    Invalidate($"version:current");
                    PublishAsync(current, "version:current");
                }
                else
                {
                    SetKnownVersion(current);
                    if (entry is not null)
                    {
                        Interlocked.Increment(ref _hits);
                        return entry.Model;
                    }
                }
            }
            else if (entry is not null)
            {
                Interlocked.Increment(ref _hits);
                return entry.Model;
            }
        }
        else if (entry is not null && ScadaTime.NowMs() - entry.BuiltAtMs < Ttl.TotalMilliseconds)
        {
            Interlocked.Increment(ref _hits);
            return entry.Model;
        }

        return await GetOrRebuildAsync(ct);
    }

    // 绕过 TTL/版本检查间隔立即重载并回填缓存：用于需要确保拿到最新设备/测点区域关系的场景。
    public async Task<AccessModel> ReloadAsync(CancellationToken ct = default)
    {
        var version = await TryReadVersionAsync(ct);
        if (version is null)
        {
            Volatile.Write(ref _degraded, true);
            return FailClosed("version-source-unavailable");
        }
        Volatile.Write(ref _degraded, false);
        SetKnownVersion(version);
        Interlocked.Exchange(ref _lastVersionCheckMs, ScadaTime.NowMs());
        return await RebuildAsync(ct, version);
    }

    public async Task<AccessContext> ForUserAsync(int? userId, CancellationToken ct = default) => (await GetAsync(ct)).For(userId);

    public AccessModelCacheDiagnostics Diagnostics()
    {
        var entry = Volatile.Read(ref _entry);
        var version = CurrentVersion();
        var hits = Interlocked.Read(ref _hits);
        var misses = Interlocked.Read(ref _misses);
        return new AccessModelCacheDiagnostics(
            _siteId,
            CacheKey(_siteId, version.Version),
            version.Version,
            version.ChangedAt,
            version.ChangedBy,
            version.ChangeType,
            entry?.BuildDurationMs ?? 0,
            Interlocked.Exchange(ref _maxBuildDurationMs, Volatile.Read(ref _maxBuildDurationMs)),
            entry?.ItemCount ?? 0,
            entry?.DeviceCount ?? 0,
            entry?.TagCount ?? 0,
            entry?.UserCount ?? 0,
            hits + misses == 0 ? 1 : (double)hits / (hits + misses),
            hits,
            misses,
            Interlocked.Read(ref _rebuilds),
            Interlocked.Read(ref _invalidations),
            Interlocked.Read(ref _versionChecks),
            Interlocked.Read(ref _versionCheckFailures),
            Interlocked.Read(ref _failClosedCount),
            Volatile.Read(ref _lastInvalidationReason),
            Volatile.Read(ref _degraded),
            Interlocked.Read(ref _generation));
    }

    private async Task<AccessModel> GetOrRebuildAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var entry = Volatile.Read(ref _entry);
            if (_versionSource is null && entry is not null && ScadaTime.NowMs() - entry.BuiltAtMs < Ttl.TotalMilliseconds)
            {
                Interlocked.Increment(ref _hits);
                return entry.Model;
            }
            if (_versionSource is not null && entry is not null &&
                entry.Version.Version == Interlocked.Read(ref _knownVersion) &&
                ScadaTime.NowMs() - Interlocked.Read(ref _lastVersionCheckMs) < _versionCheckInterval.TotalMilliseconds)
            {
                Interlocked.Increment(ref _hits);
                return entry.Model;
            }
            var version = _versionSource is null ? null : await TryReadVersionAsync(ct);
            if (_versionSource is not null && version is null)
            {
                Interlocked.Increment(ref _misses);
                Volatile.Write(ref _degraded, true);
                return FailClosed("version-source-unavailable");
            }
            Volatile.Write(ref _degraded, false);
            if (version is not null)
            {
                SetKnownVersion(version);
                Interlocked.Exchange(ref _lastVersionCheckMs, ScadaTime.NowMs());
            }
            return await BuildAndCacheAsync(version, ct);
        }
        finally { _gate.Release(); }
    }

    private async Task<AccessModel> RebuildAsync(CancellationToken ct, AuthorizationVersionSnapshot? version = null)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var current = version ?? (_versionSource is null ? null : await TryReadVersionAsync(ct));
            if (_versionSource is not null && current is null)
            {
                Interlocked.Increment(ref _misses);
                Volatile.Write(ref _degraded, true);
                return FailClosed("version-source-unavailable");
            }
            Volatile.Write(ref _degraded, false);
            if (current is not null)
            {
                SetKnownVersion(current);
                Interlocked.Exchange(ref _lastVersionCheckMs, ScadaTime.NowMs());
            }
            return await BuildAndCacheAsync(current, ct, force: true);
        }
        finally { _gate.Release(); }
    }

    private async Task<AccessModel> BuildAndCacheAsync(
        AuthorizationVersionSnapshot? version,
        CancellationToken ct,
        bool force = false)
    {
        var existing = Volatile.Read(ref _entry);
        if (!force && existing is not null &&
            (version is null || existing.Version.Version == version.Version) &&
            ScadaTime.NowMs() - existing.BuiltAtMs < Ttl.TotalMilliseconds &&
            (_versionSource is null || version is not null))
        {
            Interlocked.Increment(ref _hits);
            return existing.Model;
        }

        // 版本前后各校验一次：构建期间若发生授权写入，版本号必然推进，本次结果不得回填缓存。
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var before = version ?? (version = await TryReadVersionAsync(ct));
            var sw = Stopwatch.StartNew();
            var model = await _loader(ct);
            sw.Stop();
            var after = _versionSource is null ? null : await TryReadVersionAsync(ct);
            if (after is null)
            {
                Interlocked.Increment(ref _misses);
                Volatile.Write(ref _degraded, true);
                return FailClosed("version-changed-during-build");
            }
            if (_versionSource is not null && before is not null && after.Version != before.Version)
            {
                // 并发写入：更新观测版本，重读一次；连续三次竞争则本次不缓存并失效，下次请求重建。
                SetKnownVersion(after);
                version = after;
                Invalidate($"version-race:{before.Version}->{after.Version}");
                continue;
            }

            var effective = after ?? before ?? AuthorizationVersionSnapshot.Empty;
            var entry = new CacheEntry(
                model,
                effective,
                sw.Elapsed.TotalMilliseconds,
                ScadaTime.NowMs(),
                CacheKey(_siteId, effective.Version),
                model.DeviceAreas.Count,
                model.TagAreas.Count,
                model.UserGrants.Count);
            Volatile.Write(ref _entry, entry);
            SetKnownVersion(effective);
            Interlocked.Exchange(ref _lastVersionCheckMs, entry.BuiltAtMs);
            Interlocked.Increment(ref _rebuilds);
            Interlocked.Increment(ref _misses);
            var max = Volatile.Read(ref _maxBuildDurationMs);
            while (entry.BuildDurationMs > max)
            {
                var observed = Interlocked.CompareExchange(ref _maxBuildDurationMs, entry.BuildDurationMs, max);
                if (observed == max) break;
                max = observed;
            }
            _logger?.LogInformation("授权模型缓存已构建 Site={SiteId} Key={CacheKey} Version={Version} " +
                "DurationMs={DurationMs:F1} Devices={Devices} Tags={Tags} Users={Users} ChangedAt={ChangedAt} ChangeType={ChangeType}",
                _siteId, entry.Key, effective.Version, entry.BuildDurationMs, entry.DeviceCount,
                entry.TagCount, entry.UserCount, effective.ChangedAt, effective.ChangeType);
            return model;
        }

        Interlocked.Increment(ref _misses);
        Invalidate("version-race-exhausted");
        return FailClosed("version-race-exhausted");
    }

    private async Task<AuthorizationVersionSnapshot?> TryReadVersionAsync(CancellationToken ct)
    {
        if (_versionSource is null) return null;
        Interlocked.Increment(ref _versionChecks);
        try
        {
            return await _versionSource.ReadAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            Interlocked.Increment(ref _versionCheckFailures);
            _logger?.LogError(ex, "授权模型版本读取失败 Site={SiteId}，按 fail-closed 拒绝授权", _siteId);
            return null;
        }
    }

    private AccessModel FailClosed(string reason)
    {
        Interlocked.Increment(ref _failClosedCount);
        Volatile.Write(ref _degraded, true);
        Volatile.Write(ref _lastInvalidationReason, reason);
        // 空模型没有任何授权（包括全局授权），保证版本不可验证时权限绝不放大。
        return AccessModel.Build([], [], [], [], [], ScadaTime.NowMs());
    }

    private void PublishAsync(AuthorizationVersionSnapshot version, string reason)
    {
        if (_publishers.Length == 0 || version.Version <= 0) return;
        foreach (var publisher in _publishers)
        {
            _ = Task.Run(async () =>
            {
                try { await publisher.PublishAsync(version, reason); }
                catch (Exception ex) { _logger?.LogWarning(ex, "授权模型失效广播失败 Publisher={Publisher} Version={Version}", publisher.GetType().Name, version.Version); }
            });
        }
    }

    private sealed record CacheEntry(
        AccessModel Model,
        AuthorizationVersionSnapshot Version,
        double BuildDurationMs,
        long BuiltAtMs,
        string Key,
        long DeviceCount,
        long TagCount,
        long UserCount)
    {
        public long ItemCount => DeviceCount + TagCount + UserCount;
    }

    public static async Task<AccessModel> BuildAsync(ConfigDbContext db, CancellationToken ct)
    {
        var devices = await db.Devices.AsNoTracking().Select(x => new { x.Id, x.AreaId }).ToListAsync(ct);
        var tags = await db.Tags.AsNoTracking().Select(x => new { x.Id, x.Kind, x.DeviceId, x.AreaId }).ToListAsync(ct);
        var deps = await db.TagDependencies.AsNoTracking().Select(x => new { x.TagId, x.InputTagId }).ToListAsync(ct);
        var users = await db.Users.AsNoTracking().Select(x => new { x.Id, x.Role, x.Enabled }).ToListAsync(ct);
        var assignments = await (from a in db.UserRoleAssignments.AsNoTracking()
                                 join r in db.AccessRoles.AsNoTracking() on a.RoleId equals r.Id
                                 select new { a.UserId, r.Permissions, a.AreaId }).ToListAsync(ct);
        return AccessModel.Build(
            devices.Select(x => (x.Id, x.AreaId)),
            tags.Select(x => (x.Id, x.Kind, x.DeviceId, x.AreaId)),
            deps.Select(x => (x.TagId, x.InputTagId)),
            users.Select(x => (x.Id, x.Role, x.Enabled)),
            assignments.Select(x => (x.UserId, x.Permissions, x.AreaId)),
            ScadaTime.NowMs());
    }

    // 执行时复核（例如网关授权下发、OPC 导入落库）：直接查库，不走缓存。
    public static async Task<bool> UserHasAsync(ConfigDbContext db, int userId, Permission permission, int areaId, CancellationToken ct)
    {
        var user = await db.Users.AsNoTracking().Where(x => x.Id == userId).Select(x => new { x.Role, x.Enabled }).FirstOrDefaultAsync(ct);
        if (user is null || !user.Enabled) return false;
        if ((Permissions.ForBuiltIn(user.Role) & permission) == permission) return true;
        var grants = await (from a in db.UserRoleAssignments.AsNoTracking()
                            join r in db.AccessRoles.AsNoTracking() on a.RoleId equals r.Id
                            where a.UserId == userId && (a.AreaId == null || a.AreaId == areaId)
                            select r.Permissions).ToListAsync(ct);
        return grants.Any(p => (p & permission) == permission);
    }

    public static async Task<bool> UserHasForDeviceAsync(ConfigDbContext db, int userId, Permission permission, int deviceId, CancellationToken ct)
    {
        var area = await db.Devices.AsNoTracking().Where(x => x.Id == deviceId).Select(x => (int?)x.AreaId).FirstOrDefaultAsync(ct);
        return area is int a && await UserHasAsync(db, userId, permission, a, ct);
    }
}
