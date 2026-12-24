using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Data;
using Scada.Core.Models;
using Scada.Server.Auth;
using Scada.Server.Endpoints;

namespace Scada.Server.Services;

// 资产/工单/备件/保养计划写操作的统一并发与幂等入口。
// 1) 请求带 Idempotency-Key 时，幂等记录与业务写入共用同一个 ConfigDbContext 与 IMMEDIATE 事务：
//    业务提交就一定有记录，事务中断则两者一起回滚；重启或重试时直接重放首次响应。
// 2) 同进程内按 (作用域, Key) 使用信号量单飞，100 次并发重复请求只会有一次进入业务逻辑。
public static class IdempotentWrite
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Gates = new(StringComparer.Ordinal);
    private static readonly JsonSerializerOptions ReplayJson = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static async Task<IResult> ExecuteAsync(
        HttpContext http, IDbContextFactory<ConfigDbContext> factory, string operation,
        Func<ConfigDbContext, CancellationToken, Task<IResult>> action, CancellationToken ct)
    {
        var hasHeader = http.Request.Headers.TryGetValue("Idempotency-Key", out var headerValues);
        var key = hasHeader ? headerValues.ToString().Trim() : "";
        if (hasHeader && key.Length == 0) return ApiProblem.BadRequest("Idempotency-Key 不能为空");
        if (key.Length > 128) return ApiProblem.BadRequest("Idempotency-Key 过长（最多 128 个字符）");

        if (key.Length == 0)
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            return await action(db, ct);
        }

        var scope = $"{http.User.GetUserId() ?? 0}:{http.Request.Method}:{http.Request.Path}";
        var requestHash = await FingerprintAsync(http, ct);
        var gateKey = scope + "|" + key;
        var gate = Gates.GetOrAdd(gateKey, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var existing = await db.IdempotencyRecords.AsNoTracking()
                .SingleOrDefaultAsync(x => x.Scope == scope && x.Key == key, ct);
            if (existing is not null) return Replay(existing, requestHash);

            await using var tx = await InventoryApplicationService.BeginWriteAsync(db, ct);
            // 另一实例可能在我们等写锁期间完成了同一幂等键：拿到写锁后必须重新读一次。
            existing = await db.IdempotencyRecords.AsNoTracking()
                .SingleOrDefaultAsync(x => x.Scope == scope && x.Key == key, ct);
            if (existing is not null)
            {
                await tx.RollbackAsync(ct);
                return Replay(existing, requestHash);
            }

            var result = await action(db, ct);
            var captured = await CaptureAsync(result, http, ct);
            if (captured.StatusCode is >= 200 and < 300)
            {
                var now = ScadaTime.NowMs();
                db.IdempotencyRecords.Add(new IdempotencyRecord
                {
                    Scope = scope, Key = key, RequestHash = requestHash,
                    StatusCode = captured.StatusCode, ContentType = captured.ContentType ?? "",
                    Location = captured.Location, Body = captured.Body,
                    CreatedTs = now, ExpiresTs = now + 7L * 86_400_000L
                });
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
            }
            else
            {
                // 失败响应不缓存：同一幂等键在条件满足后可以重新执行。
                await tx.RollbackAsync(ct);
            }
            return new CapturedResult(captured, replayed: false);
        }
        finally
        {
            gate.Release();
        }
    }

    private static IResult Replay(IdempotencyRecord record, string requestHash)
    {
        if (!string.Equals(record.RequestHash, requestHash, StringComparison.Ordinal))
            return ApiProblem.Conflict("Idempotency-Key 已用于不同的请求", code: "idempotency_key_conflict");
        var body = record.Body ?? "";
        if (body.Length > 0 && !string.IsNullOrWhiteSpace(record.ContentType)
            && record.ContentType.Contains("json", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                if (JsonNode.Parse(body) is JsonObject obj && obj["reused"] is JsonValue reused
                    && reused.TryGetValue<bool>(out var wasReused) && !wasReused)
                {
                    obj["reused"] = true;
                    body = obj.ToJsonString(ReplayJson);
                }
            }
            catch (JsonException)
            {
                // 保存的是非 JSON 结果：原样重放。
            }
        }
        return new CapturedResult(new CapturedResponse(
            record.StatusCode, string.IsNullOrEmpty(record.ContentType) ? null : record.ContentType,
            record.Location, body), replayed: true);
    }

    private static async Task<string> FingerprintAsync(HttpContext http, CancellationToken ct)
    {
        var body = "";
        var stream = http.Request.Body;
        if (stream is { CanSeek: true })
        {
            var position = stream.Position;
            stream.Position = 0;
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
            body = await reader.ReadToEndAsync(ct);
            stream.Position = position;
        }
        var raw = $"{http.Request.Method}\n{http.Request.Path}{http.Request.QueryString}\n{body}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
    }

    private static async Task<CapturedResponse> CaptureAsync(IResult result, HttpContext source, CancellationToken ct)
    {
        var capture = new DefaultHttpContext
        {
            RequestServices = source.RequestServices,
            User = source.User,
            RequestAborted = ct
        };
        var buffer = new MemoryStream();
        capture.Response.Body = buffer;
        await result.ExecuteAsync(capture);
        buffer.Position = 0;
        var body = buffer.Length == 0 ? "" : await new StreamReader(buffer, Encoding.UTF8, leaveOpen: true).ReadToEndAsync(ct);
        var location = capture.Response.Headers.Location.ToString();
        return new CapturedResponse(
            capture.Response.StatusCode,
            string.IsNullOrEmpty(capture.Response.ContentType) ? null : capture.Response.ContentType,
            string.IsNullOrEmpty(location) ? null : location,
            body);
    }

    private sealed record CapturedResponse(int StatusCode, string? ContentType, string? Location, string Body);

    private sealed class CapturedResult(CapturedResponse response, bool replayed) : IResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            httpContext.Response.StatusCode = response.StatusCode;
            if (!string.IsNullOrEmpty(response.ContentType)) httpContext.Response.ContentType = response.ContentType;
            if (!string.IsNullOrEmpty(response.Location)) httpContext.Response.Headers.Location = response.Location;
            if (replayed) httpContext.Response.Headers["Idempotency-Replayed"] = "true";
            if (response.Body.Length > 0)
                await httpContext.Response.WriteAsync(response.Body, httpContext.RequestAborted);
        }
    }
}

public static class AssetWriteGuards
{
    public const string ConflictMessage = "记录已被他人修改，请刷新后重试";

    public static bool IsStale(long revision, long updatedTs, long? revision1, long? revision2, long? version, long? version2, long? expectedUpdatedTs)
    {
        if (Matches(revision, revision1) || Matches(revision, revision2) || Matches(revision, version) || Matches(revision, version2))
            return true;
        return expectedUpdatedTs is long ts && ts != 0 && ts != updatedTs;
    }

    private static bool Matches(long current, long? expected) => expected is long value && value != 0 && value != current;

    public static IResult Conflict() => ApiProblem.Conflict(ConflictMessage);

    public static IResult Conflict(string message) => ApiProblem.Conflict(message);
}