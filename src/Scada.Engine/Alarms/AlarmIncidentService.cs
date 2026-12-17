using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Data;

namespace Scada.Engine.Alarms;

public sealed record AlarmIncidentEvent(long Id, int? TagId, int? DeviceId, int? GatewayId, int? RuleId, string Message, AlarmLevel Level,
    AlarmCategory Category, long StartTs, long? EndTs, string State, bool Acknowledged, bool Recovered, bool FirstUp, bool FirstOut,
    bool Shelved, bool Suppressed, bool Simulated);
public sealed record AlarmRootCauseHint(string Code, IReadOnlyList<long> EvidenceEventIds);
public sealed record AlarmIncidentGroup(int? DeviceId, string DeviceName, long StartTs, long EndTs,
    IReadOnlyList<AlarmIncidentEvent> Events, AlarmIncidentEvent FirstEvent, AlarmRootCauseHint? RootCause);
public sealed record AlarmIncidentReport(long From, long To, int WindowMinutes, IReadOnlyList<AlarmIncidentGroup> Groups);

public sealed class AlarmIncidentService(IDbContextFactory<RuntimeDbContext> runtimeFactory, IConfigSnapshot config)
{
    public async Task<AlarmIncidentReport> GetAsync(long from, long to, int windowMinutes, IReadOnlyCollection<int>? visibleTagIds,
        IReadOnlyCollection<int>? visibleDeviceIds, bool includeSystemAlarms, CancellationToken ct)
    {
        var window = Math.Clamp(windowMinutes, 1, 120);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var query = runtime.AlarmEvents.AsNoTracking().Where(row => row.StartTs <= to && (row.EndTs == null || row.EndTs >= from));
        if (visibleTagIds is not null || visibleDeviceIds is not null)
        {
            var tags = visibleTagIds ?? Array.Empty<int>();
            var devices = visibleDeviceIds ?? Array.Empty<int>();
            query = query.Where(row =>
                row.TagId != null && tags.Contains(row.TagId.Value)
                || row.DeviceId != null && devices.Contains(row.DeviceId.Value)
                || includeSystemAlarms && row.TagId == null && row.DeviceId == null);
        }
        var rows = await query.OrderBy(row => row.StartTs).ThenBy(row => row.Id).ToListAsync(ct);
        var windowMs = window * 60_000L;
        var now = ScadaTime.NowMs();
        var groups = new List<AlarmIncidentGroup>();
        foreach (var deviceRows in rows.GroupBy(EffectiveDevice))
        {
            var ordered = deviceRows.OrderBy(row => row.StartTs).ThenBy(row => row.Id).ToList();
            var current = new List<AlarmEvent>();
            foreach (var row in ordered)
            {
                if (current.Count > 0 && row.StartTs - current[^1].StartTs > windowMs)
                {
                    groups.Add(BuildGroup(deviceRows.Key, current, windowMs, now));
                    current = [];
                }
                current.Add(row);
            }
            if (current.Count > 0) groups.Add(BuildGroup(deviceRows.Key, current, windowMs, now));
        }
        return new(from, to, window, groups.OrderByDescending(group => group.StartTs).ToList());
    }

    private int? EffectiveDevice(AlarmEvent row) =>
        row.DeviceId ?? (row.TagId is int tagId && config.TryGetTag(tagId, out var tag) ? tag.DeviceId : null);

    private AlarmIncidentGroup BuildGroup(int? deviceId, List<AlarmEvent> events, long windowMs, long now)
    {
        var mapped = events.Select(row => new AlarmIncidentEvent(row.Id, row.TagId, EffectiveDevice(row), row.GatewayId, row.RuleId,
            row.Message, row.Level, row.Category, row.StartTs, row.EndTs, AlarmStates.Of(row), row.AckTs is not null, row.EndTs is not null,
            row.FirstUp, row.FirstOut, row.Shelved, row.Suppressed, row.Simulated)).ToList();
        var first = mapped[0];
        AlarmRootCauseHint? rootCause = null;
        var diagnostic = events.FirstOrDefault(row => row.Category == AlarmCategory.Diagnostic && row.StartTs <= first.StartTs + windowMs);
        if (diagnostic is not null)
        {
            var derived = events.Count(row => row.Id != diagnostic.Id && row.Category != AlarmCategory.Diagnostic
                && row.StartTs >= diagnostic.StartTs);
            if (derived >= 2) rootCause = new("communication", [diagnostic.Id]);
        }
        var name = deviceId is int id && config.TryGetDevice(id, out var device) ? device.Name : "系统";
        return new(deviceId, name, events[0].StartTs, events.Max(row => row.EndTs ?? now), mapped, first, rootCause);
    }
}