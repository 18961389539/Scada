using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Core.Security;
using Scada.Data;
using Microsoft.Extensions.Options;

namespace Scada.Server.External;

public sealed record ExternalApiKeyView(int Id, string Name, string KeyPrefix, string[] Scopes, int[]? AreaIds,
    int RateLimitPerMinute, bool Enabled, long CreatedTs, string? CreatedBy, long? LastUsedTs, long? RevokedTs, string? Notes,
    bool AreaRestrictionInvalid = false, int KeyVersion = 1, long? PreviousKeyExpiresTs = null);

public sealed record ExternalApiKeyCreated(ExternalApiKeyView Key, string Secret);
public sealed record ExternalApiKeyRotated(ExternalApiKeyView Key, string Secret, long? PreviousSecretValidUntilTs);

public sealed class ExternalApiKeyService(
    IDbContextFactory<ConfigDbContext> factory,
    AccessModelProvider access,
    IOptionsMonitor<ExternalIntegrationOptions> options,
    ILogger<ExternalApiKeyService>? logger = null)
{
    // Web 默认允许「从字符串读数字」，会让损坏的 ["1"] 被当成合法的 [1] 静默放行。
    // 区域限制是权限边界，只接受创建路径写出的规范化整数数组。
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.Strict
    };
    private readonly ConcurrentDictionary<string, (ExternalApiKey Key, long Loaded)> _byHash = new();
    private readonly ConcurrentDictionary<int, RateBucket> _rates = new();
    private static long _invalidAreaRestrictions;

    /// <summary>因区域限制配置损坏而拒绝认证的次数。审计链路上必须能看见"被拒绝"而不是静默放行。</summary>
    public static long InvalidAreaRestrictionRejections => Interlocked.Read(ref _invalidAreaRestrictions);

    public static string Hash(string secret)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(secret));
        return Convert.ToHexString(bytes);
    }

    public static string GenerateSecret(out string prefix)
    {
        var raw = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
        prefix = "scada_" + raw[..8];
        return prefix + raw[8..];
    }

    public async Task<IReadOnlyList<ExternalApiKeyView>> ListAsync(CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return (await db.ExternalApiKeys.AsNoTracking().OrderByDescending(x => x.Id).ToListAsync(ct)).Select(View).ToList();
    }

    public async Task<ExternalApiKeyCreated> CreateAsync(string name, ExternalApiScope scopes, int[]? areaIds, int? rateLimit, string? notes, string createdBy, CancellationToken ct,
        Action<ConfigDbContext, ExternalApiKey>? audit = null)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 100) throw new ArgumentException("名称须为 1～100 字");
        if (scopes == ExternalApiScope.None) throw new ArgumentException("至少选择一个权限范围");
        if (areaIds is { Length: > 0 } && areaIds.Any(a => a <= 0)) throw new ArgumentException("区域编号无效");
        var secret = GenerateSecret(out var prefix);
        var key = new ExternalApiKey
        {
            Name = name.Trim(),
            KeyPrefix = prefix,
            KeyHash = Hash(secret),
            Scopes = scopes,
            AreaIdsJson = areaIds is { Length: > 0 } ? JsonSerializer.Serialize(areaIds.Distinct().OrderBy(x => x).ToArray()) : null,
            RateLimitPerMinute = Math.Clamp(rateLimit ?? options.CurrentValue.Rest.DefaultRateLimitPerMinute, 1, 100_000),
            Enabled = true,
            CreatedTs = ScadaTime.NowMs(),
            CreatedBy = createdBy,
            Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim()[..Math.Min(notes.Trim().Length, 500)]
        };
        await using var db = await factory.CreateDbContextAsync(ct);
        if (await db.ExternalApiKeys.AnyAsync(x => x.Name == key.Name && x.RevokedTs == null, ct))
            throw new ArgumentException("同名密钥已存在");
        db.ExternalApiKeys.Add(key);
        // 审计与密钥同事务入配置库发件箱；调用方通过 lateTargetId 回填创建后的主键。
        audit?.Invoke(db, key);
        await db.SaveChangesAsync(ct);
        _byHash[key.KeyHash] = (key, ScadaTime.NowMs());
        return new(View(key), secret);
    }

    public async Task<ExternalApiKeyView?> RevokeAsync(int id, string by, CancellationToken ct, Action<ConfigDbContext, ExternalApiKey>? audit = null)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var key = await db.ExternalApiKeys.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (key is null) return null;
        if (key.RevokedTs is null)
        {
            key.RevokedTs = ScadaTime.NowMs();
            key.Enabled = false;
            key.Notes = string.IsNullOrEmpty(key.Notes) ? $"revoked by {by}" : key.Notes + $" · revoked by {by}";
            audit?.Invoke(db, key);
            await db.SaveChangesAsync(ct);
            _byHash.TryRemove(key.KeyHash, out _);
            if (!string.IsNullOrEmpty(key.PreviousKeyHash)) _byHash.TryRemove(key.PreviousKeyHash, out _);
        }
        return View(key);
    }

    public async Task<ExternalApiKeyView?> SetEnabledAsync(int id, bool enabled, CancellationToken ct, Action<ConfigDbContext, ExternalApiKey>? audit = null)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var key = await db.ExternalApiKeys.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (key is null || key.RevokedTs is not null) return null;
        key.Enabled = enabled;
        audit?.Invoke(db, key);
        await db.SaveChangesAsync(ct);
        if (!string.IsNullOrEmpty(key.PreviousKeyHash)) _byHash.TryRemove(key.PreviousKeyHash, out _);
        _byHash[key.KeyHash] = (Clone(key), ScadaTime.NowMs());
        return View(key);
    }

    /// <summary>
    /// 轮换客户端密钥：新密钥立即生效，上一把密钥在宽限期内继续可用，到期后自动失效。
    /// 仅保留最近一把旧密钥，连续轮换会覆盖未到期的上一把旧密钥。
    /// </summary>
    public async Task<ExternalApiKeyRotated?> RotateAsync(int id, int graceMinutes, string by, CancellationToken ct,
        Action<ConfigDbContext, ExternalApiKey>? audit = null)
    {
        if (graceMinutes is < 0 or > 1440) throw new ArgumentException("宽限期须在 0～1440 分钟之间");
        await using var db = await factory.CreateDbContextAsync(ct);
        var key = await db.ExternalApiKeys.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (key is null || key.RevokedTs is not null) return null;
        var oldHash = key.KeyHash;
        var secret = GenerateSecret(out var prefix);
        var now = ScadaTime.NowMs();
        key.PreviousKeyHash = graceMinutes > 0 ? oldHash : null;
        key.PreviousKeyExpiresTs = graceMinutes > 0 ? now + graceMinutes * 60_000L : null;
        key.KeyHash = Hash(secret);
        key.KeyPrefix = prefix;
        key.KeyVersion = Math.Max(1, key.KeyVersion) + 1;
        audit?.Invoke(db, key);
        await db.SaveChangesAsync(ct);
        _byHash.TryRemove(oldHash, out _);
        if (!string.IsNullOrEmpty(key.PreviousKeyHash)) _byHash.TryRemove(key.PreviousKeyHash, out _);
        _byHash.TryRemove(key.KeyHash, out _);
        return new ExternalApiKeyRotated(View(key), secret, key.PreviousKeyExpiresTs);
    }

    public async Task<ExternalApiKey?> FindBySecretAsync(string secret, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(secret) || !secret.StartsWith("scada_", StringComparison.Ordinal)) return null;
        var hash = Hash(secret.Trim());
        if (_byHash.TryGetValue(hash, out var cached))
        {
            if (ScadaTime.NowMs() - cached.Loaded < 30_000)
            {
                var hit = Accept(cached.Key, hash);
                if (hit is not null) return hit;
            }
            _byHash.TryRemove(hash, out _);
        }
        await using var db = await factory.CreateDbContextAsync(ct);
        var key = await db.ExternalApiKeys.AsNoTracking()
            .SingleOrDefaultAsync(x => x.KeyHash == hash || x.PreviousKeyHash == hash, ct);
        if (key is null) return null;
        var accepted = Accept(key, hash);
        // 仅缓存当前密钥；宽限期旧密钥每次实时读库，确保到期后立即失效而不是受缓存 TTL 延迟。
        if (accepted is not null && string.Equals(key.KeyHash, hash, StringComparison.Ordinal))
            _byHash[hash] = (Clone(key), ScadaTime.NowMs());
        return accepted;
    }

    /// <summary>
    /// 区域限制是权限边界的一部分：库里的 AreaIdsJson 一旦被写坏或还原出错，不能把它当成
    /// "未限定区域"（全厂权限）。这里直接拒绝该密钥认证，让故障可见且保持最小权限。
    /// </summary>
    private ExternalApiKey? Accept(ExternalApiKey key, string? presentedHash = null)
    {
        if (presentedHash is not null)
        {
            var current = string.Equals(key.KeyHash, presentedHash, StringComparison.Ordinal);
            var previous = !string.IsNullOrEmpty(key.PreviousKeyHash)
                && string.Equals(key.PreviousKeyHash, presentedHash, StringComparison.Ordinal)
                && key.PreviousKeyExpiresTs is long expires && expires > ScadaTime.NowMs();
            if (!current && !previous) return null;
        }
        if (!IsAreaRestrictionValid(key.AreaIdsJson))
        {
            Interlocked.Increment(ref _invalidAreaRestrictions);
            logger?.LogError("API 密钥 {KeyId}（{Name}）的区域限制配置损坏，已拒绝认证；请重新设置区域范围", key.Id, key.Name);
            return null;
        }
        return key.Enabled && key.RevokedTs is null ? key : null;
    }

    // MCP 的写授权直接以 API 密钥为准：每次请求绕过 30 秒缓存读库，
    // 这样撤销密钥、停用密钥或缩减授权范围后，下一次调用（包括旧预览的确认）立即失效。
    // 停用/吊销的密钥原样返回，由调用方识别并作废它名下的旧预览；区域配置损坏仍按认证失败处理。
    public async Task<ExternalApiKey?> FindFreshBySecretAsync(string secret, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(secret) || !secret.StartsWith("scada_", StringComparison.Ordinal)) return null;
        var hash = Hash(secret.Trim());
        await using var db = await factory.CreateDbContextAsync(ct);
        var key = await db.ExternalApiKeys.AsNoTracking()
            .SingleOrDefaultAsync(x => x.KeyHash == hash || x.PreviousKeyHash == hash, ct);
        if (key is null) return null;
        var current = string.Equals(key.KeyHash, hash, StringComparison.Ordinal);
        if (!current && (key.PreviousKeyExpiresTs is not long expires || expires <= ScadaTime.NowMs())) return null;
        if (!IsAreaRestrictionValid(key.AreaIdsJson))
        {
            Accept(key);
            return null;
        }
        if (key.Enabled && key.RevokedTs is null) _byHash[hash] = (Clone(key), ScadaTime.NowMs());
        return key;
    }

    public async Task TouchAsync(int id, CancellationToken ct)
    {
        try
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            await db.ExternalApiKeys.Where(x => x.Id == id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.LastUsedTs, ScadaTime.NowMs()), ct);
        }
        catch (Exception ex) { logger?.LogWarning(ex, "更新 API 密钥最后使用时间失败；请求不受影响"); }
    }

    public bool TryAcquire(ExternalApiKey key, out int retryAfterSec)
    {
        return TryAcquire(key, out retryAfterSec, out _, out _);
    }

    public bool TryAcquire(ExternalApiKey key, out int retryAfterSec, out int remaining, out long resetTs)
    {
        var limit = Math.Max(1, key.RateLimitPerMinute);
        var bucket = _rates.GetOrAdd(key.Id, _ => new RateBucket());
        return bucket.TryAcquire(limit, out retryAfterSec, out remaining, out resetTs);
    }

    public async Task<AccessContext> AccessForKeyAsync(ExternalApiKey key, CancellationToken ct)
    {
        var model = await access.GetAsync(ct);
        var perms = Permission.None;
        if (key.Scopes.HasFlag(ExternalApiScope.ReadTags) || key.Scopes.HasFlag(ExternalApiScope.ReadHistory) || key.Scopes.HasFlag(ExternalApiScope.ReadAlarms))
            perms |= Permission.View;
        if (key.Scopes.HasFlag(ExternalApiScope.Write))
            perms |= Permission.Control;
        // 损坏的 AreaIdsJson 会得到空数组（不是 null），于是 grants 为空 = 无任何授权。
        // 认证入口已经拒绝这类密钥，这里是给绕过 HTTP 入口的 OPC UA / TCP 会话再做一层兜底。
        var areas = ParseAreas(key.AreaIdsJson);
        var grants = areas is null
            ? new List<AccessGrant> { new(perms, null) }
            : areas.Select(a => new AccessGrant(perms, a)).ToList();
        return new AccessContext(null, grants, model);
    }

    public static ExternalApiScope ScopesFromUser(AccessContext access)
    {
        var scopes = ExternalApiScope.None;
        if (access.HasAny(Permission.View)) scopes |= ExternalApiScope.ReadTags | ExternalApiScope.ReadHistory | ExternalApiScope.ReadAlarms;
        if (access.HasAny(Permission.Control)) scopes |= ExternalApiScope.Write;
        return scopes;
    }

    public static bool HasScope(ExternalApiScope have, ExternalApiScope need) => (have & need) == need;

    /// <summary>
    /// 解析区域限制。三态必须分清：
    /// <list type="bullet">
    /// <item><c>null</c> + true → 从未限定区域（全厂权限）；</item>
    /// <item>非空数组 + true → 仅这些区域；</item>
    /// <item>空数组 + false → 配置损坏，调用方必须按"无任何区域授权"处理，绝不能当成全厂。</item>
    /// </list>
    /// </summary>
    public static bool TryParseAreas(string? json, out int[]? areas)
    {
        areas = null;
        if (string.IsNullOrWhiteSpace(json)) return true;
        try
        {
            var ids = JsonSerializer.Deserialize<int[]>(json, Json);
            // 创建路径只会写"非空、全为正数、去重排序"的数组；其它形状一律视为损坏。
            if (ids is null || ids.Length is 0 or > 1024 || ids.Any(a => a <= 0))
            {
                areas = Array.Empty<int>();
                return false;
            }
            areas = ids;
            return true;
        }
        catch (JsonException) { areas = Array.Empty<int>(); return false; }
        catch (NotSupportedException) { areas = Array.Empty<int>(); return false; }
    }

    /// <summary>损坏的配置返回空数组（= 无授权），与"未限定区域"的 null 明确区分。</summary>
    public static int[]? ParseAreas(string? json) => TryParseAreas(json, out var areas) ? areas : Array.Empty<int>();

    public static bool IsAreaRestrictionValid(string? json) => TryParseAreas(json, out _);

    public static ExternalApiKeyView View(ExternalApiKey k) => new(
        k.Id, k.Name, k.KeyPrefix,
        Enum.GetValues<ExternalApiScope>().Where(s => s != ExternalApiScope.None && s != ExternalApiScope.All && k.Scopes.HasFlag(s)).Select(s => s.ToString()).ToArray(),
        ParseAreas(k.AreaIdsJson), k.RateLimitPerMinute, k.Enabled, k.CreatedTs, k.CreatedBy, k.LastUsedTs, k.RevokedTs, k.Notes,
        !IsAreaRestrictionValid(k.AreaIdsJson), Math.Max(1, k.KeyVersion),
        k.PreviousKeyHash is not null ? k.PreviousKeyExpiresTs : null);

    private static ExternalApiKey Clone(ExternalApiKey k) => new()
    {
        Id = k.Id, Name = k.Name, KeyPrefix = k.KeyPrefix, KeyHash = k.KeyHash, Scopes = k.Scopes,
        AreaIdsJson = k.AreaIdsJson, RateLimitPerMinute = k.RateLimitPerMinute, Enabled = k.Enabled,
        CreatedTs = k.CreatedTs, CreatedBy = k.CreatedBy, LastUsedTs = k.LastUsedTs, RevokedTs = k.RevokedTs, Notes = k.Notes,
        PreviousKeyHash = k.PreviousKeyHash, PreviousKeyExpiresTs = k.PreviousKeyExpiresTs, KeyVersion = k.KeyVersion
    };

    private sealed class RateBucket
    {
        private readonly Queue<long> _hits = new();
        private readonly object _gate = new();
        public bool TryAcquire(int limitPerMinute, out int retryAfterSec, out int remaining, out long resetTs)
        {
            lock (_gate)
            {
                var now = ScadaTime.NowMs();
                var window = now - 60_000;
                while (_hits.Count > 0 && _hits.Peek() < window) _hits.Dequeue();
                if (_hits.Count >= limitPerMinute)
                {
                    retryAfterSec = Math.Max(1, (int)Math.Ceiling((_hits.Peek() + 60_000 - now) / 1000.0));
                    remaining = 0;
                    resetTs = (_hits.Peek() + 60_000 + 999) / 1000;
                    return false;
                }
                _hits.Enqueue(now);
                retryAfterSec = 0;
                remaining = Math.Max(0, limitPerMinute - _hits.Count);
                resetTs = (now + 60_000 + 999) / 1000;
                return true;
            }
        }
    }
}
