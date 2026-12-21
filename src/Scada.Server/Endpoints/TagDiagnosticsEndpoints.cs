using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Engine.Diagnostics;
using Scada.Engine.History;
using Scada.Server.Auth;
using Scada.Server.Services;

namespace Scada.Server.Endpoints;

/// <summary>
/// 测点全链路诊断入口：统一从 /api/tags/{id}/diagnostics 打开、轮询、临时跟踪与脱敏导出。
/// 只有查看权限（Tag.Read）即可使用；会话/跟踪仅是观测旁路，不承担任何现场控制动作。
/// </summary>
public static class TagDiagnosticsEndpoints
{
    private static readonly JsonSerializerOptions ExportJson = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    public static void MapTagDiagnosticsEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/tags/{id:int}/diagnostics")
            .RequireAuthorization(AccessPolicies.For(AccessResource.Tag, AccessAction.Read));

        group.MapPost("/session", async (
            int id,
            HttpContext http,
            IDbContextFactory<ConfigDbContext> configFactory,
            IDbContextFactory<RuntimeDbContext> runtimeFactory,
            TagDiagnosticsService diagnostics,
            IConfigSnapshot config,
            IRealtimeCache cache,
            RealtimeSubscriptionStore subscriptions,
            HistoryWriterService history,
            TagUsageService usage,
            CancellationToken cancellationToken) =>
        {
            var access = await http.GetAccessAsync();
            var tag = await LoadVisibleTagAsync(configFactory, id, access, cancellationToken);
            if (tag is null) return Results.NotFound();
            var device = FindDevice(config, tag);
            var watchId = diagnostics.OpenSession(tag.Id);
            var snapshot = await BuildSnapshotAsync(tag, device, watchId, refreshScreens: true, access,
                configFactory, runtimeFactory, diagnostics, config, cache, subscriptions, history, usage, cancellationToken);
            return Results.Ok(snapshot);
        }).Produces<TagDiagnosticsSnapshot>(StatusCodes.Status200OK).Produces(StatusCodes.Status404NotFound).MarkReadOnlyQuery();

        group.MapGet("", async (
            int id,
            string? sessionId,
            HttpContext http,
            IDbContextFactory<ConfigDbContext> configFactory,
            IDbContextFactory<RuntimeDbContext> runtimeFactory,
            TagDiagnosticsService diagnostics,
            IConfigSnapshot config,
            IRealtimeCache cache,
            RealtimeSubscriptionStore subscriptions,
            HistoryWriterService history,
            TagUsageService usage,
            CancellationToken cancellationToken) =>
        {
            var access = await http.GetAccessAsync();
            var tag = await LoadVisibleTagAsync(configFactory, id, access, cancellationToken);
            if (tag is null) return Results.NotFound();
            var device = FindDevice(config, tag);
            var watchId = !string.IsNullOrEmpty(sessionId) && diagnostics.RefreshWatch(tag.Id, sessionId) ? sessionId : null;
            var snapshot = await BuildSnapshotAsync(tag, device, watchId, refreshScreens: false, access,
                configFactory, runtimeFactory, diagnostics, config, cache, subscriptions, history, usage, cancellationToken);
            return Results.Ok(snapshot);
        }).Produces<TagDiagnosticsSnapshot>(StatusCodes.Status200OK).Produces(StatusCodes.Status404NotFound);

        group.MapDelete("/session", async (
            int id,
            string? sessionId,
            HttpContext http,
            IDbContextFactory<ConfigDbContext> configFactory,
            TagDiagnosticsService diagnostics,
            CancellationToken cancellationToken) =>
        {
            var access = await http.GetAccessAsync();
            var tag = await LoadVisibleTagAsync(configFactory, id, access, cancellationToken);
            if (tag is null) return Results.NotFound();
            diagnostics.CloseSession(id, sessionId);
            return Results.NoContent();
        }).Produces(StatusCodes.Status204NoContent).Produces(StatusCodes.Status404NotFound).MarkReadOnlyQuery();

        group.MapPost("/track", async (
            int id,
            TagDiagnosticsTrackRequest request,
            HttpContext http,
            IDbContextFactory<ConfigDbContext> configFactory,
            IDbContextFactory<RuntimeDbContext> runtimeFactory,
            TagDiagnosticsService diagnostics,
            IConfigSnapshot config,
            IRealtimeCache cache,
            RealtimeSubscriptionStore subscriptions,
            HistoryWriterService history,
            TagUsageService usage,
            CancellationToken cancellationToken) =>
        {
            var durationSec = request.DurationSec ?? TagDiagnosticsLimits.DefaultTrackSeconds;
            if (durationSec < TagDiagnosticsLimits.MinTrackSeconds || durationSec > TagDiagnosticsLimits.MaxTrackSeconds)
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["durationSec"] = [$"临时跟踪时长必须在 {TagDiagnosticsLimits.MinTrackSeconds}～{TagDiagnosticsLimits.MaxTrackSeconds} 秒之间"]
                });
            var access = await http.GetAccessAsync();
            var tag = await LoadVisibleTagAsync(configFactory, id, access, cancellationToken);
            if (tag is null) return Results.NotFound();
            var device = FindDevice(config, tag);
            diagnostics.StartTracking(tag.Id, durationSec);
            var snapshot = await BuildSnapshotAsync(tag, device, null, refreshScreens: false, access,
                configFactory, runtimeFactory, diagnostics, config, cache, subscriptions, history, usage, cancellationToken);
            return Results.Ok(snapshot);
        }).Produces<TagDiagnosticsSnapshot>(StatusCodes.Status200OK).ProducesValidationProblem().Produces(StatusCodes.Status404NotFound).MarkReadOnlyQuery();

        group.MapDelete("/track", async (
            int id,
            HttpContext http,
            IDbContextFactory<ConfigDbContext> configFactory,
            IDbContextFactory<RuntimeDbContext> runtimeFactory,
            TagDiagnosticsService diagnostics,
            IConfigSnapshot config,
            IRealtimeCache cache,
            RealtimeSubscriptionStore subscriptions,
            HistoryWriterService history,
            TagUsageService usage,
            CancellationToken cancellationToken) =>
        {
            var access = await http.GetAccessAsync();
            var tag = await LoadVisibleTagAsync(configFactory, id, access, cancellationToken);
            if (tag is null) return Results.NotFound();
            var device = FindDevice(config, tag);
            diagnostics.StopTracking(id);
            var snapshot = await BuildSnapshotAsync(tag, device, null, refreshScreens: false, access,
                configFactory, runtimeFactory, diagnostics, config, cache, subscriptions, history, usage, cancellationToken);
            return Results.Ok(snapshot);
        }).Produces<TagDiagnosticsSnapshot>(StatusCodes.Status200OK).Produces(StatusCodes.Status404NotFound).MarkReadOnlyQuery();

        group.MapGet("/export", async (
            int id,
            HttpContext http,
            IDbContextFactory<ConfigDbContext> configFactory,
            IDbContextFactory<RuntimeDbContext> runtimeFactory,
            TagDiagnosticsService diagnostics,
            IConfigSnapshot config,
            IRealtimeCache cache,
            RealtimeSubscriptionStore subscriptions,
            HistoryWriterService history,
            TagUsageService usage,
            CancellationToken cancellationToken) =>
        {
            var access = await http.GetAccessAsync();
            var tag = await LoadVisibleTagAsync(configFactory, id, access, cancellationToken);
            if (tag is null) return Results.NotFound();
            var device = FindDevice(config, tag);
            var snapshot = await BuildSnapshotAsync(tag, device, null, refreshScreens: true, access,
                configFactory, runtimeFactory, diagnostics, config, cache, subscriptions, history, usage, cancellationToken);
            var export = TagDiagnosticsService.SanitizeForExport(snapshot, ScadaTime.NowMs());
            var bytes = JsonSerializer.SerializeToUtf8Bytes(export, ExportJson);
            var fileName = $"tag-diagnostics-{tag.Id}-{DateTime.Now:yyyyMMdd-HHmmss}.json";
            return Results.File(bytes, "application/json", fileName);
        }).Produces<TagDiagnosticsExport>(StatusCodes.Status200OK, "application/json").Produces(StatusCodes.Status404NotFound);
    }

    private static async Task<Tag?> LoadVisibleTagAsync(
        IDbContextFactory<ConfigDbContext> configFactory,
        int id,
        AccessContext access,
        CancellationToken cancellationToken)
    {
        await using var db = await configFactory.CreateDbContextAsync(cancellationToken);
        var tag = await db.Tags.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id, cancellationToken);
        return tag is null || !access.CanTag(Permission.View, id) ? null : tag;
    }

    private static Device? FindDevice(IConfigSnapshot config, Tag tag) =>
        tag.DeviceId is int deviceId && config.TryGetDevice(deviceId, out var device) ? device : null;

    private static async Task<TagDiagnosticsSnapshot> BuildSnapshotAsync(
        Tag tag,
        Device? device,
        string? watchSessionId,
        bool refreshScreens,
        AccessContext access,
        IDbContextFactory<ConfigDbContext> configFactory,
        IDbContextFactory<RuntimeDbContext> runtimeFactory,
        TagDiagnosticsService diagnostics,
        IConfigSnapshot config,
        IRealtimeCache cache,
        RealtimeSubscriptionStore subscriptions,
        HistoryWriterService history,
        TagUsageService usage,
        CancellationToken cancellationToken)
    {
        var cached = cache.Get(tag.Id);

        var enabledRules = 0;
        foreach (var rule in config.AlarmRules)
            if (rule.TagId == tag.Id && rule.Enabled) enabledRules++;

        int activeAlarms;
        string? latestAlarmMessage;
        await using (var runtime = await runtimeFactory.CreateDbContextAsync(cancellationToken))
        {
            var active = await runtime.AlarmEvents.AsNoTracking()
                .Where(a => a.TagId == tag.Id && a.EndTs == null)
                .OrderByDescending(a => a.StartTs)
                .Select(a => a.Message)
                .Take(200)
                .ToListAsync(cancellationToken);
            activeAlarms = active.Count;
            latestAlarmMessage = active.FirstOrDefault();
        }
        var alarm = new TagDiagnosticsAlarmState(enabledRules, activeAlarms, latestAlarmMessage);

        var writerDiagnostics = history.Diagnostics();
        var archive = new TagDiagnosticsArchiveContext(
            history.LastArchivedTsFor(tag.Id),
            writerDiagnostics.Degraded,
            writerDiagnostics.PendingMemoryRecords,
            writerDiagnostics.PendingSpoolRecords,
            writerDiagnostics.Lost);

        IReadOnlyList<TagDiagnosticsScreenRef>? screens = null;
        if (refreshScreens || !diagnostics.HasScreenReferences(tag.Id))
        {
            await using var configDb = await configFactory.CreateDbContextAsync(cancellationToken);
            var usageView = await usage.ScanAsync(configDb, tag, access, cancellationToken);
            screens = usageView.References
                .Where(r => r.Category is "screenDraft" or "screenPublished")
                .Select(r => new TagDiagnosticsScreenRef(r.Id, r.Name, r.Category == "screenPublished"))
                .GroupBy(r => (r.ScreenId, r.Published))
                .Select(g => g.First())
                .ToList();
            diagnostics.SetScreenReferences(tag.Id, screens);
        }

        return diagnostics.BuildSnapshot(
            tag,
            device,
            cached,
            alarm,
            archive,
            subscriptions.SubscribersOf(tag.Id).Count,
            screens,
            watchSessionId);
    }
}