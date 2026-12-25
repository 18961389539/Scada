using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Replay;
using Scada.Core.Versioning;
using Scada.Data;
using Scada.Engine.Replay;
using Scada.Server.Auth;

namespace Scada.Server.Endpoints;

public sealed record ReplayRecorderStatusView(long BufferedSamples, long EvictedSamples, int MaxSamples);

public sealed record ReplayCaptureRequest(
    long FromTs,
    long ToTs,
    long TimeShiftMs = 0,
    IReadOnlyList<string>? SensitiveTerms = null);

/// <summary>现场问题片段导出：录制器取窗口 → 白名单脱敏 → 生成带摘要的 .scadareplay 回放包，可在无现场配置的开发机重放。</summary>
public static class ReplayEndpoints
{
    public static void MapReplayEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/replay").RequireAuthorization(AccessPolicies.Configure);

        group.MapGet("/recorder", (ReplayTraceRecorder recorder, ReplayRecorderOptions options) =>
                Results.Ok(new ReplayRecorderStatusView(recorder.BufferedSamples, recorder.EvictedSamples, options.MaxSamples)))
            .Produces<ReplayRecorderStatusView>(200).MarkReadOnlyQuery();

        group.MapPost("/captures", async (
                ReplayCaptureRequest request,
                IDbContextFactory<ConfigDbContext> factory,
                ReplayTraceRecorder recorder,
                ReplaySanitizer sanitizer,
                IFactoryCalendar? calendar,
                CancellationToken ct) =>
            {
                var now = ScadaTime.NowMs();
                if (request.FromTs <= 0 || request.ToTs <= request.FromTs)
                    return EndpointHelpers.BadRequest("录制窗口无效：FromTs 必须早于 ToTs");
                if (request.ToTs > now + 5000)
                    return EndpointHelpers.BadRequest("录制窗口结束时间不能晚于当前时间");
                if (request.ToTs - request.FromTs > 24 * 3600_000L)
                    return EndpointHelpers.BadRequest("单次导出窗口不能超过 24 小时");
                if (Math.Abs(request.TimeShiftMs) > 10L * 365 * 24 * 3600_000L)
                    return EndpointHelpers.BadRequest("时间平移超出允许范围");

                await using var db = await factory.CreateDbContextAsync(ct);
                var devices = await db.Devices.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);
                var tags = await db.Tags.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);
                var rules = await db.AlarmRules.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);
                var latest = await db.ConfigVersions.AsNoTracking().OrderByDescending(x => x.Id)
                    .Select(x => new { x.Id, x.ContentSha256 }).FirstOrDefaultAsync(ct);
                var configuration = new ReplayConfiguration
                {
                    ProductVersion = ProductVersion.Current,
                    ConfigVersion = latest is null ? "未建立" : $"v{latest.Id}",
                    ConfigContentHash = latest?.ContentSha256 ?? "",
                    AlarmRuleVersion = ShortHash(JsonSerializer.Serialize(rules, ReplayPackageCodec.Json)),
                    CalculationVersion = ShortHash(JsonSerializer.Serialize(tags.Where(x => x.Kind == Scada.Core.Enums.TagKind.Calculated).ToList(), ReplayPackageCodec.Json)),
                    CalendarVersion = calendar?.CalendarVersion.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "default",
                    TimeZoneId = calendar?.Zone.Id ?? "UTC",
                    Devices = devices,
                    Tags = tags,
                    AlarmRules = rules
                };
                var raw = recorder.Capture($"field-{now}", configuration, request.FromTs, request.ToTs);
                if (raw.Samples.Count == 0)
                    return EndpointHelpers.BadRequest("窗口内没有录制样本；可能录制器尚未收到数据或样本已被环形缓冲淘汰");
                var sanitized = sanitizer.Sanitize(raw, new ReplaySanitizeOptions
                {
                    TimeShiftMs = request.TimeShiftMs,
                    SensitiveTerms = request.SensitiveTerms?.Where(x => !string.IsNullOrWhiteSpace(x)).ToList() ?? []
                });
                var json = ReplayPackageCodec.Serialize(sanitized.Package);
                var fileName = sanitized.Package.Manifest.PackageId + ReplayFormat.Extension;
                return Results.File(Encoding.UTF8.GetBytes(json), "application/json", fileName);
            })
            .Produces<byte[]>(200, "application/json")
            .RequireAuthorization(AccessPolicies.Configure)
            .WithSummary("Export a sanitized field capture package for deterministic offline replay")
            // 只读取录制器并导出脱敏文件，不修改配置、控制或业务状态；显式声明便于统一审计/授权策略分类。
            .MarkReadOnlyQuery();
    }

    private static string ShortHash(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant()[..16];
}
