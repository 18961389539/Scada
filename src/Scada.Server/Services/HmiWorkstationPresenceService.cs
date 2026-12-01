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

    public async Task TouchAsync(int workstationId, CancellationToken cancellationToken, IEnumerable<HmiReportedDisplay>? displays = null)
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
        var names = layoutIds.Count == 0
            ? new Dictionary<int, string>()
            : await db.HmiLayouts.AsNoTracking()
                .Where(x => layoutIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, x => x.PublishedName ?? x.Name, cancellationToken);
        var now = Now();
        foreach (var row in list)
        {
            Apply(row);
            string? layoutName = null;
            if (row.LayoutId is int lid) names.TryGetValue(lid, out layoutName);
            HmiWorkstationPresence.Stamp(row, layoutName, now);
        }
    }

    private void Apply(HmiWorkstation row)
    {
        if (!_stations.TryGetValue(row.Id, out var state)) return;
        lock (state)
        {
            if (state.LastSeenTs > row.LastSeenTs) row.LastSeenTs = state.LastSeenTs;
            if (state.DisplaysReported) row.DisplaysJson = state.DisplaysJson;
        }
    }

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
    }
}
