using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Server.Auth;
using Scada.Server.Endpoints;
using Scada.Server.Services;

namespace Scada.Server.Middleware;

/// <summary>
/// 所有写操作统一的 Idempotency-Key 入口：
/// - 只拦截已归类为 FieldControl / Configuration 的写端点（只读计算、预览不缓存）；
/// - 幂等记录落在配置库 IdempotencyRecord（StatusCode=0 表示占位），重启与多实例共享；
/// - 同键同请求重放首次响应，同键不同请求返回 409 idempotency_key_conflict；
/// - 业务失败（非 2xx 或 success=false）释放占位，不缓存失败结果；
/// - 进程内按 (作用域, 键) 单飞，跨实例用唯一索引占位后轮询等待首个执行结果。
///
/// 已自行处理幂等语义的入口（资产/工单/库存、AI 诊断任务、MCP）不在本中间件重复包装。
/// </summary>
public sealed class UnifiedIdempotencyMiddleware(RequestDelegate next)
{
    private const long PendingTimeoutMs = 5 * 60_000L;
    private const long WaitTimeoutMs = 60_000L;
    private const int MaxStoredResponseBytes = 16 * 1024 * 1024;
    private static readonly TimeSpan ReplayTtl = TimeSpan.FromDays(7);
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Gates = new(StringComparer.Ordinal);

    private static readonly string[] SelfHandledPrefixes =
    [
        "/api/assets",
        "/api/work-orders",
        "/api/spare-parts",
        "/api/maintenance-plans",
        "/api/diagnosis/jobs",
        "/api/mcp"
    ];

    public async Task InvokeAsync(HttpContext http, IDbContextFactory<ConfigDbContext> factory,
        ILogger<UnifiedIdempotencyMiddleware> logger)
    {
        if (!ShouldHandle(http))
        {
            await next(http);
            return;
        }

        var resolved = await IdempotentWrite.ResolveHttpKeyAsync(http, http.RequestAborted);
        if (resolved is null)
        {
            await next(http);
            return;
        }

        var key = resolved.Key;
        if (key.Length == 0)
        {
            await ApiProblem.BadRequest("Idempotency-Key 不能为空", code: ApiErrorCodes.InvalidIdempotencyKey).ExecuteAsync(http);
            return;
        }
        if (key.Length > IdempotentWrite.MaxKeyLength)
        {
            await ApiProblem.BadRequest("Idempotency-Key 过长（最多 128 个字符）", code: ApiErrorCodes.InvalidIdempotencyKey).ExecuteAsync(http);
            return;
        }

        var scope = IdempotentWrite.BuildScope(http);
        var requestHash = await IdempotentWrite.FingerprintAsync(http, http.RequestAborted);
        var auditCommandId = await IdempotentWrite.ResolveAuditCommandIdAsync(http, key, http.RequestAborted)
            ?? resolved.AuditCommandId;
        using var auditScope = string.IsNullOrWhiteSpace(AuditContext.CurrentCommandId) && !string.IsNullOrWhiteSpace(auditCommandId)
            ? AuditContext.WithMetadata(null, auditCommandId)
            : null;

        var gate = Gates.GetOrAdd(scope + "|" + key, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(http.RequestAborted);
        try
        {
            var deadline = Environment.TickCount64 + WaitTimeoutMs;
            while (true)
            {
                var lookup = await LookupOrClaimAsync(factory, scope, key, requestHash, http.RequestAborted);
                if (lookup.Kind == LookupKind.Replay)
                {
                    await WriteReplayAsync(http, lookup.Record!);
                    return;
                }
                if (lookup.Kind == LookupKind.Conflict)
                {
                    await ApiProblem.Conflict("Idempotency-Key 已用于不同的请求", code: ApiErrorCodes.IdempotencyKeyConflict).ExecuteAsync(http);
                    return;
                }
                if (lookup.Kind == LookupKind.Stale)
                {
                    await DeleteStaleAsync(factory, lookup.Record!, logger);
                    continue;
                }
                if (lookup.Kind == LookupKind.Claimed) break;

                if (Environment.TickCount64 >= deadline)
                {
                    http.Response.Headers.RetryAfter = "1";
                    await ApiProblem.Conflict("相同 Idempotency-Key 的请求仍在处理中，请稍后重试",
                        code: ApiErrorCodes.IdempotencyInProgress).ExecuteAsync(http);
                    return;
                }
                await Task.Delay(40, http.RequestAborted);
            }

            var originalBody = http.Response.Body;
            await using var buffer = new MemoryStream();
            http.Response.Body = buffer;
            try
            {
                try
                {
                    await next(http);
                }
                catch
                {
                    http.Response.Body = originalBody;
                    await ReleaseClaimAsync(factory, scope, key, logger);
                    throw;
                }

                http.Response.Body = originalBody;
                var bytes = buffer.ToArray();
                var status = http.Response.StatusCode;
                var contentType = http.Response.ContentType;
                var location = http.Response.Headers.Location.ToString();
                var cacheable = status is >= 200 and < 300
                    && bytes.Length <= MaxStoredResponseBytes
                    && IsTextual(contentType)
                    && !IsBusinessFailure(bytes, contentType);
                if (cacheable)
                {
                    var body = bytes.Length == 0 ? "" : Encoding.UTF8.GetString(bytes);
                    await CompleteClaimAsync(factory, scope, key, status, contentType ?? "", location, body, logger);
                }
                else
                {
                    await ReleaseClaimAsync(factory, scope, key, logger);
                }
                if (bytes.Length > 0)
                    await originalBody.WriteAsync(bytes, http.RequestAborted);
            }
            finally
            {
                http.Response.Body = originalBody;
            }
        }
        finally
        {
            gate.Release();
        }
    }

    private static bool ShouldHandle(HttpContext http)
    {
        if (HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method)
            || HttpMethods.IsOptions(http.Request.Method) || HttpMethods.IsTrace(http.Request.Method))
            return false;
        if (!http.Request.Path.StartsWithSegments("/api")) return false;
        var path = http.Request.Path.Value ?? "";
        foreach (var prefix in SelfHandledPrefixes)
            if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
        var endpoint = http.GetEndpoint();
        if (endpoint is null) return false;
        var kind = endpoint.Metadata.GetMetadata<EndpointWriteClassification>()?.Kind;
        return kind is EndpointWriteKind.FieldControl or EndpointWriteKind.Configuration;
    }

    private enum LookupKind { Replay, Conflict, Claimed, Wait, Stale }
    private sealed record LookupResult(LookupKind Kind, IdempotencyRecord? Record = null);

    private static async Task<LookupResult> LookupOrClaimAsync(
        IDbContextFactory<ConfigDbContext> factory, string scope, string key, string requestHash, CancellationToken ct)
    {
        await using (var probe = await factory.CreateDbContextAsync(ct))
        {
            var existing = await probe.IdempotencyRecords.AsNoTracking()
                .SingleOrDefaultAsync(x => x.Scope == scope && x.Key == key, ct);
            if (existing is not null) return Classify(existing, requestHash);
        }

        await using var db = await factory.CreateDbContextAsync(ct);
        await using var tx = await InventoryApplicationService.BeginWriteAsync(db, ct);
        var current = await db.IdempotencyRecords.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Scope == scope && x.Key == key, ct);
        if (current is not null)
        {
            await tx.RollbackAsync(ct);
            return Classify(current, requestHash);
        }

        var now = ScadaTime.NowMs();
        db.IdempotencyRecords.Add(new IdempotencyRecord
        {
            Scope = scope,
            Key = key,
            RequestHash = requestHash,
            StatusCode = IdempotentWrite.PendingStatusCode,
            ContentType = "",
            Body = null,
            CreatedTs = now,
            ExpiresTs = now + (long)ReplayTtl.TotalMilliseconds
        });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new LookupResult(LookupKind.Claimed);
    }

    private static LookupResult Classify(IdempotencyRecord record, string requestHash)
    {
        if (!string.Equals(record.RequestHash, requestHash, StringComparison.Ordinal))
            return new LookupResult(LookupKind.Conflict);
        var now = ScadaTime.NowMs();
        if (record.StatusCode == IdempotentWrite.PendingStatusCode)
        {
            if (now - record.CreatedTs > PendingTimeoutMs)
                return new LookupResult(LookupKind.Stale, record);
            return new LookupResult(LookupKind.Wait);
        }
        if (record.ExpiresTs > 0 && record.ExpiresTs < now)
            return new LookupResult(LookupKind.Stale, record);
        return new LookupResult(LookupKind.Replay, record);
    }

    private static async Task DeleteStaleAsync(
        IDbContextFactory<ConfigDbContext> factory, IdempotencyRecord record, ILogger logger)
    {
        try
        {
            await using var db = await factory.CreateDbContextAsync(CancellationToken.None);
            await db.IdempotencyRecords
                .Where(x => x.Id == record.Id && x.StatusCode == IdempotentWrite.PendingStatusCode)
                .ExecuteDeleteAsync(CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "清理过期幂等占位失败：{Scope}/{Key}", record.Scope, record.Key);
        }
    }

    private static async Task ReleaseClaimAsync(
        IDbContextFactory<ConfigDbContext> factory, string scope, string key, ILogger logger)
    {
        for (var attempt = 0; attempt < 6; attempt++)
        {
            try
            {
                await using var db = await factory.CreateDbContextAsync(CancellationToken.None);
                await db.IdempotencyRecords
                    .Where(x => x.Scope == scope && x.Key == key && x.StatusCode == IdempotentWrite.PendingStatusCode)
                    .ExecuteDeleteAsync(CancellationToken.None);
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException && attempt < 5)
            {
                await Task.Delay(20 * (attempt + 1), CancellationToken.None);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "释放幂等占位失败：{Scope}/{Key}", scope, key);
            }
        }
    }

    private static async Task CompleteClaimAsync(
        IDbContextFactory<ConfigDbContext> factory, string scope, string key,
        int statusCode, string contentType, string location, string body, ILogger logger)
    {
        for (var attempt = 0; attempt < 8; attempt++)
        {
            try
            {
                await using var db = await factory.CreateDbContextAsync(CancellationToken.None);
                var row = await db.IdempotencyRecords
                    .SingleOrDefaultAsync(x => x.Scope == scope && x.Key == key, CancellationToken.None);
                if (row is null || row.StatusCode != IdempotentWrite.PendingStatusCode) return;
                row.StatusCode = statusCode;
                row.ContentType = contentType.Length > 200 ? contentType[..200] : contentType;
                row.Location = location.Length == 0 ? null : (location.Length > 500 ? location[..500] : location);
                row.Body = body;
                row.ExpiresTs = ScadaTime.NowMs() + (long)ReplayTtl.TotalMilliseconds;
                await db.SaveChangesAsync(CancellationToken.None);
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException && attempt < 7)
            {
                await Task.Delay(25 * (attempt + 1), CancellationToken.None);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "记录幂等结果失败：{Scope}/{Key}", scope, key);
                return;
            }
        }
    }

    private static async Task WriteReplayAsync(HttpContext http, IdempotencyRecord record)
    {
        http.Response.StatusCode = record.StatusCode;
        if (!string.IsNullOrWhiteSpace(record.ContentType)) http.Response.ContentType = record.ContentType;
        if (!string.IsNullOrWhiteSpace(record.Location)) http.Response.Headers.Location = record.Location;
        http.Response.Headers["Idempotency-Replayed"] = "true";
        http.Response.Headers["Idempotent-Replayed"] = "true";
        if (!string.IsNullOrEmpty(record.Body))
            await http.Response.WriteAsync(record.Body, Encoding.UTF8, http.RequestAborted);
    }

    private static bool IsTextual(string? contentType) =>
        string.IsNullOrWhiteSpace(contentType)
        || contentType.Contains("json", StringComparison.OrdinalIgnoreCase)
        || contentType.Contains("text", StringComparison.OrdinalIgnoreCase)
        || contentType.Contains("xml", StringComparison.OrdinalIgnoreCase)
        || contentType.Contains("x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase);

    private static bool IsBusinessFailure(byte[] bytes, string? contentType)
    {
        if (bytes.Length == 0) return false;
        if (!IsTextual(contentType) || !(contentType?.Contains("json", StringComparison.OrdinalIgnoreCase) == true || bytes[0] == (byte)'{'))
            return false;
        try
        {
            using var doc = JsonDocument.Parse(bytes);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            foreach (var property in doc.RootElement.EnumerateObject())
            {
                if (property.Name.Equals("success", StringComparison.OrdinalIgnoreCase)
                    && property.Value.ValueKind == JsonValueKind.False) return true;
                if (property.Name.Equals("ok", StringComparison.OrdinalIgnoreCase)
                    && property.Value.ValueKind == JsonValueKind.False) return true;
                if (property.Name.Equals("isError", StringComparison.OrdinalIgnoreCase)
                    && property.Value.ValueKind == JsonValueKind.True) return true;
            }
        }
        catch (JsonException) { }
        return false;
    }
}
