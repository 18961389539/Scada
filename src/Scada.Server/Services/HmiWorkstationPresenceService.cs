using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Data;

namespace Scada.Server.Services;

/// <summary>
/// 工作站在线状态留在本节点内存。心跳是十几秒一次的高频数据，写 config.db 会在 synchronous=FULL 上抢锁，
/// 还会被主备整库复制带走。显示器名单只有和上次落盘不同、且距上次写入已超过 <see cref="DisplayPersistIntervalMs"/> 才写回。
/// </summary>
public sealed class HmiWorkstationPresenceService(
    IDbContextFactory<ConfigDbContext> factory,
    ILogger<HmiWorkstationPresenceService> logger,
    TimeProvider? time = null)
{
    public const long DisplayPersistIntervalMs = 30_000;
    private const long WarningIntervalMs = 30_000;

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly ConcurrentDictionary<int, Presence> _stations = new();
    private long _lastWarningTs;

    public async Task TouchAsync(int workstationId, CancellationToken cancellationToken, IEnumerable<HmiReportedDisplay>? displays = null, HmiWorkstationHeartbeatRequest? heartbeat = null)
    {
        if (workstationId <= 0) return;
        var now = Now();
        var state = _stations.GetOrAdd(workstationId, static _ => new Presence());
        var reported = displays is not null;
        var incoming = reported ? HmiWorkstationPresence.SerializeDisplays(displays) : null;
        bool shouldPersist;
        lock (state)
        {
            state.LastSeenTs = now;
            if (heartbeat is not null)
            {
                state.RuntimeReported = true;
                state.LoadedLayoutId = heartbeat.LayoutId;
                state.LoadedLayoutRevision = heartbeat.LoadedLayoutRevision;
                state.LoadedMonitorCount = heartbeat.LoadedMonitorCount;
                state.LoadedScreenRevisionsJson = HmiWorkstationPresence.SerializeScreenRevisions(heartbeat.LoadedScreenRevisions);
                var error = heartbeat.LoadError?.Trim();
                state.LoadError = string.IsNullOrEmpty(error) ? null : error.Length > 300 ? error[..300] : error;
                state.RuntimeReportedTs = now;
            }
            if (!reported)
                return;
            state.DisplaysReported = true;
            state.DisplaysJson = incoming;
            var changed = !state.PersistKnown || !string.Equals(state.PersistedDisplaysJson, incoming, StringComparison.Ordinal);
            var cooled = state.LastPersistTs == 0 || now - state.LastPersistTs >= DisplayPersistIntervalMs;
            shouldPersist = changed && cooled;
        }
        if (!shouldPersist) return;

        try
        {
            await using var db = await factory.CreateDbContextAsync(cancellationToken);
            var row = await db.HmiWorkstations.SingleOrDefaultAsync(x => x.Id == workstationId, cancellationToken);
            if (row is null)
            {
                _stations.TryRemove(workstationId, out _);
                return;
            }

            string? saving;
            lock (state)
            {
                saving = state.DisplaysJson;
                if (string.Equals(row.DisplaysJson, saving, StringComparison.Ordinal))
                {
                    state.PersistedDisplaysJson = row.DisplaysJson;
                    state.PersistKnown = true;
                    state.LastPersistTs = now;
                    return;
                }
                if (state.LastPersistTs != 0 && now - state.LastPersistTs < DisplayPersistIntervalMs)
                    return;
                row.DisplaysJson = saving;
            }

            await db.SaveChangesAsync(cancellationToken);
            lock (state)
            {
                state.PersistedDisplaysJson = saving;
                state.PersistKnown = true;
                state.LastPersistTs = now;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Warn(ex, workstationId);
        }
    }

    public void Forget(int workstationId) => _stations.TryRemove(workstationId, out _);

    public async Task StampAsync(ConfigDbContext db, IEnumerable<HmiWorkstation> rows, CancellationToken cancellationToken)
    {
        var list = rows as IList<HmiWorkstation> ?? rows.ToList();
        if (list.Count == 0) return;
        var layoutIds = list.Where(x => x.LayoutId is int).Select(x => x.LayoutId!.Value).Distinct().ToList();
        var layoutRows = layoutIds.Count == 0
            ? new List<LayoutRow>()
            : await db.HmiLayouts.AsNoTracking()
                .Where(x => layoutIds.Contains(x.Id))
                .Select(x => new LayoutRow(x.Id, x.PublishedName ?? x.Name, x.PublishedRevision, x.PublishedJson))
                .ToListAsync(cancellationToken);
        var layoutsById = layoutRows.ToDictionary(x => x.Id);
        var layoutDocs = new Dictionary<int, HmiLayoutDocument?>();
        var allScreenIds = new HashSet<int>();
        foreach (var layout in layoutRows)
        {
            var document = ParseLayout(layout.PublishedJson);
            layoutDocs[layout.Id] = document;
            if (document is null) continue;
            foreach (var screenId in HmiLayoutDocument.ReferencedScreenIds(document)) allScreenIds.Add(screenId);
        }
        var screenRevisions = new Dictionary<int, int>();
        if (allScreenIds.Count > 0)
        {
            var ids = allScreenIds.ToList();
            screenRevisions = await db.ProcessScreens.AsNoTracking()
                .Where(x => ids.Contains(x.Id) && x.PublishedRevision != null)
                .ToDictionaryAsync(x => x.Id, x => x.PublishedRevision!.Value, cancellationToken);
        }
        var now = Now();
        foreach (var row in list)
        {
            Apply(row);
            LayoutRow? layout = null;
            if (row.LayoutId is int lid) layoutsById.TryGetValue(lid, out layout);
            HmiWorkstationPresence.Stamp(row, layout?.Name, now);
            var document = layout is null ? null : layoutDocs.GetValueOrDefault(layout.Id);
            row.ExpectedLayoutRevision = layout?.PublishedRevision;
            row.ExpectedMonitorCount = document?.Monitors?.Count;
            if (document is not null)
            {
                var expectedScreens = new Dictionary<int, int>();
                foreach (var screenId in HmiLayoutDocument.ReferencedScreenIds(document).Distinct())
                    if (screenRevisions.TryGetValue(screenId, out var revision)) expectedScreens[screenId] = revision;
                row.ExpectedScreenRevisions = expectedScreens;
            }
            else row.ExpectedScreenRevisions = null;
            row.VersionStatus = HmiWorkstationVersion.Assess(
                row.LayoutId, row.ExpectedLayoutRevision, row.LoadedLayoutId, row.LoadedLayoutRevision,
                row.RuntimeReported, row.RuntimeLoadError, row.ExpectedMonitorCount ?? 0, row.LoadedMonitorCount,
                row.ExpectedScreenRevisions, row.LoadedScreenRevisions, row.ReportedDisplays, row.MonitorMap);
        }
    }

    private void Apply(HmiWorkstation row)
    {
        if (!_stations.TryGetValue(row.Id, out var state)) return;
        lock (state)
        {
            if (state.LastSeenTs > row.LastSeenTs) row.LastSeenTs = state.LastSeenTs;
            if (state.DisplaysReported) row.DisplaysJson = state.DisplaysJson;
            if (!state.RuntimeReported) return;
            row.RuntimeReported = true;
            row.LoadedLayoutId = state.LoadedLayoutId;
            row.LoadedLayoutRevision = state.LoadedLayoutRevision;
            row.LoadedMonitorCount = state.LoadedMonitorCount;
            row.LoadedScreenRevisions = HmiWorkstationPresence.ParseScreenRevisions(state.LoadedScreenRevisionsJson);
            row.RuntimeLoadError = state.LoadError;
            row.RuntimeReportedTs = state.RuntimeReportedTs > 0 ? state.RuntimeReportedTs : null;
        }
    }

    private static HmiLayoutDocument? ParseLayout(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return System.Text.Json.JsonSerializer.Deserialize<HmiLayoutDocument>(json, HmiWorkstationPresence.Json); }
        catch (System.Text.Json.JsonException) { return null; }
    }

    private sealed record LayoutRow(int Id, string Name, int? PublishedRevision, string? PublishedJson);

    private long Now() => _time.GetUtcNow().ToUnixTimeMilliseconds();

    private void Warn(Exception exception, int workstationId)
    {
        var now = Now();
        var previous = Interlocked.Read(ref _lastWarningTs);
        if (now - previous < WarningIntervalMs) return;
        if (Interlocked.CompareExchange(ref _lastWarningTs, now, previous) != previous) return;
        logger.LogWarning(exception, "刷新工作站在线状态失败：工作站 {WorkstationId}", workstationId);
    }

    private sealed class Presence
    {
        public long LastSeenTs;
        public bool DisplaysReported;
        public string? DisplaysJson;
        public bool PersistKnown;
        public string? PersistedDisplaysJson;
        public long LastPersistTs;
        public bool RuntimeReported;
        public int? LoadedLayoutId;
        public int? LoadedLayoutRevision;
        public int? LoadedMonitorCount;
        public string? LoadedScreenRevisionsJson;
        public string? LoadError;
        public long RuntimeReportedTs;
    }
}
